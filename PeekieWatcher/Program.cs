using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace PeekieWatcher;

internal static class Program
{
    private const string WatcherMutexName = @"Local\PeekieWatcher_SingleInstance";
    private const string ViewerMutexName = @"Local\PeekieViewer_Running";
    private const string ViewerVisibleEventName = @"Local\PeekieViewer_Visible";
    private const string PipeName = "Peekie_IPC_v1";
    private const uint ASFW_ANY = 0xFFFFFFFF;

    private static readonly UIntPtr NavTimerId = new(1);
    private static readonly UIntPtr TrimTimerId = new(2);

    private static NativeMethods.WndProcDelegate? _wndProcDelegate;
    private static NativeMethods.LowLevelKeyboardProc? _hookDelegate;
    private static NativeMethods.WinEventDelegate? _winEventDelegate;
    private static IntPtr _hwnd = IntPtr.Zero;
    private static IntPtr _hookHandle = IntPtr.Zero;
    private static IntPtr _winEventHook = IntPtr.Zero;
    private static TrayIcon? _trayIcon;
    private static volatile bool _viewerAlive;
    private static uint _viewerPid;
    private static long _lastPrewarmTick;

    private static IntPtr _pendingNavFg = IntPtr.Zero;
    private static IntPtr _pendingNavFocus = IntPtr.Zero;

    [STAThread]
    private static int Main()
    {
        using var singleInstance = new Mutex(true, WatcherMutexName, out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        _wndProcDelegate = WndProc;
        string className = "PeekieWatcherHiddenWindow";
        IntPtr hInstance = NativeMethods.GetModuleHandleW(null);

        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = _wndProcDelegate,
            hInstance = hInstance,
            lpszClassName = className,
        };

        if (NativeMethods.RegisterClassExW(ref wc) == 0)
        {
            return 1;
        }

        // Top-level invisible window (not HWND_MESSAGE) so TrackPopupMenuEx and Shell_NotifyIcon behave properly.
        _hwnd = NativeMethods.CreateWindowExW(
            0,
            className,
            "PeekieWatcher",
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            return 1;
        }

        _trayIcon = new TrayIcon(_hwnd);

        _hookDelegate = KeyboardHookCallback;
        _hookHandle = NativeMethods.SetWindowsHookExW(NativeMethods.WH_KEYBOARD_LL, _hookDelegate, hInstance, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            _trayIcon.Dispose();
            NativeMethods.DestroyWindow(_hwnd);
            return 1;
        }

        _winEventDelegate = WinEventCallback;
        _winEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        // Trim initial startup working set after initialization settles.
        NativeMethods.SetTimer(_hwnd, TrimTimerId, 1500, IntPtr.Zero);

        while (NativeMethods.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(ref msg);
            NativeMethods.DispatchMessageW(ref msg);
        }

        if (_winEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }

        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        _trayIcon?.Dispose();
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        ExplorerResolver.ReleaseCachedCom();
        return 0;
    }

    private static void WinEventCallback(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero || _viewerAlive) return;
        string cls = NativeMethods.GetWindowClassName(hwnd);
        if (cls is "CabinetWClass" or "ExploreWClass")
        {
            NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_PREWARM, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN)
            {
                var kb = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                uint vk = kb.vkCode;
                bool isSpace = vk == NativeMethods.VK_SPACE;
                bool isArrow = vk is NativeMethods.VK_LEFT or NativeMethods.VK_UP or NativeMethods.VK_RIGHT or NativeMethods.VK_DOWN;

                // Fast-path: exit before any syscalls/GetAsyncKeyState for normal typing keys or idle arrow keys.
                if ((isSpace || (isArrow && _viewerAlive)) && (kb.flags & NativeMethods.LLKHF_INJECTED) == 0 && !NativeMethods.IsModifierKeyPressed())
                {
                    if (isSpace)
                    {
                        if (TryHandleSpaceKey())
                        {
                            return (IntPtr)1;
                        }
                    }
                    else
                    {
                        TryHandleExplorerArrowNav();
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static bool TryHandleSpaceKey()
    {
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero) return false;

        bool viewerVisible = IsViewerVisible();
        if (viewerVisible)
        {
            string fgClass = NativeMethods.GetWindowClassName(fgHwnd);
            if (fgClass.StartsWith("HwndWrapper[PeekieViewer", StringComparison.Ordinal))
            {
                NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_SPACE, fgHwnd, (IntPtr)1);
                return true;
            }

            if (IsExplorerFileListFocused(fgHwnd, out _))
            {
                NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_SPACE, fgHwnd, (IntPtr)1);
                return true;
            }

            return false;
        }

        if (IsExplorerFileListFocused(fgHwnd, out IntPtr focusHwnd))
        {
            NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_SPACE, fgHwnd, focusHwnd);
            return true;
        }

        return false;
    }

    private static void TryHandleExplorerArrowNav()
    {
        if (!_viewerAlive || !IsViewerVisible()) return;

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero) return;

        if (IsExplorerFileListFocused(fgHwnd, out IntPtr focusHwnd))
        {
            NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_EXPLORER_NAV, fgHwnd, focusHwnd);
        }
    }

    internal static bool IsExplorerFileListFocused(IntPtr fgHwnd, out IntPtr focusHwnd)
    {
        focusHwnd = IntPtr.Zero;
        string fgClass = NativeMethods.GetWindowClassName(fgHwnd);
        if (fgClass is not ("CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW"))
        {
            return false;
        }

        var gui = new NativeMethods.GUITHREADINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>()
        };
        if (!NativeMethods.GetGUIThreadInfo(0, ref gui))
        {
            uint threadId = NativeMethods.GetWindowThreadProcessId(fgHwnd, out _);
            if (threadId == 0 || !NativeMethods.GetGUIThreadInfo(threadId, ref gui))
            {
                return false;
            }
        }

        if (fgClass is "Progman" or "WorkerW")
        {
            if (gui.hwndFocus == IntPtr.Zero) return false;
            if (NativeMethods.GetWindowClassName(gui.hwndFocus) != "SysListView32") return false;
            if (NativeMethods.GetWindowClassName(NativeMethods.GetParent(gui.hwndFocus)) != "SHELLDLL_DefView") return false;
            focusHwnd = gui.hwndFocus;
            return true;
        }

        if (!ClassifyExplorerFocus(fgHwnd, gui.hwndFocus))
        {
            return false;
        }

        focusHwnd = gui.hwndFocus;
        return true;
    }

    internal static bool ClassifyExplorerFocus(IntPtr fgHwnd, IntPtr focusHwnd)
    {
        if (focusHwnd == IntPtr.Zero || focusHwnd == fgHwnd)
        {
            return true;
        }

        string focusClass = NativeMethods.GetWindowClassName(focusHwnd);
        if (focusClass is "Edit" or "RichEdit20W" or "RichEditD2DPT" or "ComboBox" or "SearchEditBoxWrapperClass" or "SysTreeView32")
        {
            return false;
        }

        if (focusClass is "Microsoft.UI.Content.DesktopChildSiteBridge" or "InputSiteWindowClass" or "Windows.UI.Input.InputSite.WindowClass"
            && NativeMethods.GetParent(focusHwnd) == fgHwnd)
        {
            return false;
        }

        bool inFileView = false;
        IntPtr cur = focusHwnd;
        for (int depth = 0; depth < 10 && cur != IntPtr.Zero && cur != fgHwnd; depth++)
        {
            string curClass = NativeMethods.GetWindowClassName(cur);
            if (curClass is "DetailsPaneHwndHostClass" or "TravelBand" or "Address Band Root" or "UniversalSearchBand")
            {
                return false;
            }
            if (curClass is "ShellTabWindowClass" or "SHELLDLL_DefView" or "DUIViewWndClassName" or "FileExplorer_FolderViewIsland")
            {
                inFileView = true;
            }
            cur = NativeMethods.GetParent(cur);
        }

        return inFileView;
    }

    private static bool IsViewerRunning()
    {
        if (Mutex.TryOpenExisting(ViewerMutexName, out var mutex))
        {
            mutex.Dispose();
            _viewerAlive = true;
            return true;
        }
        _viewerAlive = false;
        return false;
    }

    private static bool IsViewerVisible()
    {
        if (EventWaitHandle.TryOpenExisting(ViewerVisibleEventName, out var ev))
        {
            using (ev)
            {
                _viewerAlive = true;
                return ev.WaitOne(0);
            }
        }
        return false;
    }

    private static bool NeedsUiaTextCheck(IntPtr focusHwnd)
    {
        if (focusHwnd == IntPtr.Zero) return true;
        string cls = NativeMethods.GetWindowClassName(focusHwnd);
        return cls is not ("DirectUIHWND" or "SysListView32");
    }

    internal static void RequestQuit()
    {
        if (IsViewerRunning())
        {
            TrySendPipeCommand("QUIT");
        }
        NativeMethods.PostQuitMessage(0);
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_APP_TRAY:
            {
                int mouseMsg = lParam.ToInt32() & 0xFFFF;
                if (mouseMsg == NativeMethods.WM_RBUTTONUP)
                {
                    _trayIcon?.ShowContextMenu();
                }
                return IntPtr.Zero;
            }
            case NativeMethods.WM_APP_SPACE:
            {
                HandleSpaceAction(wParam, lParam);
                return IntPtr.Zero;
            }
            case NativeMethods.WM_APP_EXPLORER_NAV:
            {
                _pendingNavFg = wParam;
                _pendingNavFocus = lParam;
                NativeMethods.SetTimer(_hwnd, NavTimerId, 25, IntPtr.Zero);
                return IntPtr.Zero;
            }
            case NativeMethods.WM_APP_VIEWER_EXITED:
            {
                NativeMethods.SetTimer(_hwnd, TrimTimerId, 2000, IntPtr.Zero);
                return IntPtr.Zero;
            }
            case NativeMethods.WM_APP_PREWARM:
            {
                HandlePrewarm();
                return IntPtr.Zero;
            }
            case NativeMethods.WM_TIMER:
            {
                if ((nuint)wParam == NavTimerId)
                {
                    NativeMethods.KillTimer(_hwnd, NavTimerId);
                    HandleExplorerNavTimer();
                }
                else if ((nuint)wParam == TrimTimerId)
                {
                    NativeMethods.KillTimer(_hwnd, TrimTimerId);
                    TrimMemory();
                }
                return IntPtr.Zero;
            }
            case NativeMethods.WM_DESTROY:
            {
                NativeMethods.PostQuitMessage(0);
                return IntPtr.Zero;
            }
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void HandleSpaceAction(IntPtr fgHwnd, IntPtr focusOrCloseFlag)
    {
        if (focusOrCloseFlag == (IntPtr)1)
        {
            if (IsViewerVisible() && TrySendPipeCommand("CLOSE"))
            {
                NativeMethods.SetTimer(_hwnd, TrimTimerId, 2000, IntPtr.Zero);
            }
            return;
        }

        if (NeedsUiaTextCheck(focusOrCloseFlag) && ExplorerResolver.IsFocusedElementTextInput())
        {
            NativeMethods.SendInjectedSpace();
            return;
        }

        string? selectedPath = ExplorerResolver.GetSelectedPath(fgHwnd, focusOrCloseFlag);
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        if (IsViewerRunning())
        {
            NativeMethods.AllowSetForegroundWindow(_viewerPid != 0 ? _viewerPid : ASFW_ANY);
            if (TrySendPipeCommand($"SHOW|{fgHwnd.ToInt64()}|{selectedPath}"))
            {
                return;
            }
        }

        LaunchViewer(selectedPath, fgHwnd);
    }

    private static void HandleExplorerNavTimer()
    {
        if (!IsViewerVisible() || _pendingNavFg == IntPtr.Zero) return;

        string? selectedPath = ExplorerResolver.GetSelectedPath(_pendingNavFg, _pendingNavFocus);
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            TrySendPipeCommand($"SHOW|{selectedPath}");
        }
    }

    private static void HandlePrewarm()
    {
        long now = Environment.TickCount64;
        if (now - _lastPrewarmTick < 15_000) return;
        if (IsViewerRunning()) return;

        _lastPrewarmTick = now;
        ExplorerResolver.WarmUp();
        LaunchViewerStandby();
    }

    private static bool TrySendPipeCommand(string line)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void LaunchViewerStandby()
    {
        string viewerExe = Path.Combine(AppContext.BaseDirectory, "PeekieViewer.exe");
        if (!File.Exists(viewerExe)) return;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = viewerExe,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("--standby");
            Process? proc = Process.Start(psi);
            if (proc != null)
            {
                _viewerPid = (uint)proc.Id;
                _viewerAlive = true;
                proc.EnableRaisingEvents = true;
                proc.Exited += (_, _) =>
                {
                    _viewerAlive = false;
                    _viewerPid = 0;
                    proc.Dispose();
                    if (_hwnd != IntPtr.Zero)
                    {
                        NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_VIEWER_EXITED, IntPtr.Zero, IntPtr.Zero);
                    }
                };
            }
        }
        catch
        {
            _viewerAlive = false;
        }
    }

    private static void LaunchViewer(string selectedPath, IntPtr explorerHwnd)
    {
        string viewerExe = Path.Combine(AppContext.BaseDirectory, "PeekieViewer.exe");
        if (!File.Exists(viewerExe)) return;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = viewerExe,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(selectedPath);
            psi.ArgumentList.Add(explorerHwnd.ToInt64().ToString());
            Process? proc = Process.Start(psi);
            if (proc != null)
            {
                _viewerPid = (uint)proc.Id;
                NativeMethods.AllowSetForegroundWindow(_viewerPid);
                _viewerAlive = true;
                proc.EnableRaisingEvents = true;
                proc.Exited += (_, _) =>
                {
                    _viewerAlive = false;
                    _viewerPid = 0;
                    proc.Dispose();
                    if (_hwnd != IntPtr.Zero)
                    {
                        NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_VIEWER_EXITED, IntPtr.Zero, IntPtr.Zero);
                    }
                };
            }
        }
        catch
        {
            _viewerAlive = false;
        }
    }

    private static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Forced, false);
            GC.WaitForPendingFinalizers();
            NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Non-fatal memory trim.
        }
    }
}
