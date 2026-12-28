using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using static Peekie.Native;

namespace Peekie;

/// <summary>Waits in the tray. When space is pressed on a file, it finds the file and hands it to the viewer.</summary>
internal static class Listener
{
    public const string WindowClass = "PeekieListener";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly IntPtr TimerArrow = new IntPtr(1), TimerTrim = new IntPtr(2);

    private static readonly WndProc Proc = OnMessage;
    private static readonly HookProc KeyProc = OnKey;
    private static readonly WinEventProc FocusProc = OnForeground;
    private static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    private static IntPtr _hwnd, _hook, _arrowWindow, _arrowFocus;
    private static uint _hookThread;
    private static volatile IntPtr _viewer;
    private static IntPtr _starting; // the viewer process we last started
    private static string _pending;
    private static IntPtr _pendingFrom;
    private static bool _spaceHeld;
    private static uint _lastLetter;
    private static int _lastHook;

    private static string Exe => typeof(Listener).Assembly.Location;

    public static int Run(bool hello)
    {
        TakeOverFromVersion1();
        IntPtr me = GetModuleHandleW(null);
        var cls = new WNDCLASS { proc = Proc, instance = me, name = WindowClass };
        RegisterClassW(ref cls);
        _hwnd = CreateWindowExW(0, WindowClass, "Peekie", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, me, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) return 1;

        // Keys are read on their own thread. Asking Explorer for the selected file can take a while on a slow
        // laptop, and Windows drops a keyboard hook that keeps it waiting.
        new Thread(KeyLoop, 128 * 1024) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
        SetWinEventHook(3, 3, IntPtr.Zero, FocusProc, 0, 0, 2);
        Tray(0);
        if (hello) Hello();
        SetTimer(_hwnd, TimerTrim, 1500, IntPtr.Zero);

        while (GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(ref m);

        Tray(2);
        if (IsWindow(_viewer)) PostMessageW(_viewer, MSG_QUIT, IntPtr.Zero, IntPtr.Zero);
        return 0;
    }

    // ---- keys ----

    private static void KeyLoop()
    {
        _hookThread = GetCurrentThreadId();
        Hook();
        while (GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0) if (m.message == MSG_REHOOK) Hook();
    }

    private static void Hook()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = SetWindowsHookExW(13, KeyProc, GetModuleHandleW(null), 0);
        _lastHook = Environment.TickCount;
    }

    private static unsafe IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            KEY* k = (KEY*)l;
            int msg = (int)w;
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            if (k->vk == 0x20 && k->extra != OwnKey)
            {
                if (!down)
                {
                    bool ours = _spaceHeld; _spaceHeld = false;
                    if (ours) return (IntPtr)1;
                }
                else if (_spaceHeld) return (IntPtr)1; // holding the key must not flicker the window
                else if (k->time - _lastLetter > 900 && !ModifierDown() && OnSpace()) { _spaceHeld = true; return (IntPtr)1; }
            }
            else if (down && k->vk >= 0x30 && k->vk <= 0x5A) _lastLetter = k->time; // typing a name to jump to a file
            else if (down && k->vk >= 0x25 && k->vk <= 0x28 && Showing && FileListFocused(out IntPtr top, out IntPtr focus))
                PostMessageW(_hwnd, MSG_ARROW, top, focus);
        }
        return CallNextHookEx(_hook, code, w, l);
    }

    private static bool Showing => _viewer != IntPtr.Zero && IsWindowVisible(_viewer);

    private static bool OnSpace()
    {
        if (!FileListFocused(out IntPtr top, out IntPtr focus)) return false; // the viewer handles its own keys
        return PostMessageW(_hwnd, MSG_SPACE, top, focus);
    }

    /// <summary>True only when the list of files has the keyboard, never while a name, an address or a search is being typed.</summary>
    private static bool FileListFocused(out IntPtr top, out IntPtr focus)
    {
        focus = IntPtr.Zero;
        top = GetForegroundWindow();
        string cls = ClassOf(top);
        bool desktop = cls is "Progman" or "WorkerW";
        if (!desktop && cls is not ("CabinetWClass" or "ExploreWClass")) return false;

        var g = new GUITHREADINFO { size = Marshal.SizeOf(typeof(GUITHREADINFO)) };
        if (!GetGUIThreadInfo(GetWindowThreadProcessId(top, out _), ref g)) return false;
        focus = g.focus;
        if (desktop) return ClassOf(focus) == "SysListView32";
        if (focus == IntPtr.Zero || focus == top) return true;

        if (ClassOf(focus) is "Edit" or "RichEdit20W" or "RichEditD2DPT" or "ComboBox" or "SearchEditBoxWrapperClass" or "SysTreeView32") return false;
        bool list = false;
        IntPtr h = focus;
        for (int i = 0; i < 12 && h != IntPtr.Zero && h != top; i++, h = GetParent(h))
            switch (ClassOf(h))
            {
                case "DetailsPaneHwndHostClass": case "TravelBand": case "Address Band Root": case "UniversalSearchBand": return false;
                case "ShellTabWindowClass": case "SHELLDLL_DefView": case "DUIViewWndClassName": case "FileExplorer_FolderViewIsland": list = true; break;
            }
        return list;
    }

    private static void TypeSpace()
    {
        var i = new INPUT[2];
        i[0].type = i[1].type = 1;
        i[0].u.key = new KEYBDINPUT { vk = 0x20, extra = OwnKey };
        i[1].u.key = new KEYBDINPUT { vk = 0x20, flags = 2, extra = OwnKey };
        SendInput(2, i, Marshal.SizeOf(typeof(INPUT)));
    }

    // ---- messages ----

    private static void OnForeground(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        if (ClassOf(hwnd) is "CabinetWClass" or "ExploreWClass") PostMessageW(_hwnd, MSG_WARM, IntPtr.Zero, IntPtr.Zero);
    }

    private static IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        switch ((int)msg)
        {
            case MSG_SPACE:
                if (Showing) PostMessageW(_viewer, MSG_HIDE, IntPtr.Zero, IntPtr.Zero);
                else if (!(ClassOf(l) is "DirectUIHWND" or "SysListView32") && Selection.TypingText()) TypeSpace();
                else Show(Selection.Path(w, l), w);
                return IntPtr.Zero;
            case MSG_ARROW: // let Explorer move its selection first
                _arrowWindow = w; _arrowFocus = l;
                SetTimer(_hwnd, TimerArrow, 25, IntPtr.Zero);
                return IntPtr.Zero;
            case MSG_WARM:
                if (Environment.TickCount - _lastHook > 60000) PostThreadMessageW(_hookThread, MSG_REHOOK, IntPtr.Zero, IntPtr.Zero);
                if (!LowOnMemory()) StartViewer();
                return IntPtr.Zero;
            case MSG_VIEWER: // the viewer says hello, or goodbye with a zero
                _viewer = w;
                if (w == IntPtr.Zero)
                {
                    if (_starting != IntPtr.Zero) { CloseHandle(_starting); _starting = IntPtr.Zero; }
                    SetTimer(_hwnd, TimerTrim, 1500, IntPtr.Zero);
                    if (l != IntPtr.Zero && ClassOf(GetForegroundWindow()) is "CabinetWClass" or "ExploreWClass" && !LowOnMemory()) StartViewer();
                }
                else if (_pending != null) { string p = _pending; _pending = null; Send(p, _pendingFrom); }
                return IntPtr.Zero;
            case WM_TIMER:
                KillTimer(_hwnd, w);
                if (w == TimerTrim) Trim();
                else if (Showing && Selection.Path(_arrowWindow, _arrowFocus) is string next) Send(next, _arrowWindow);
                return IntPtr.Zero;
            case MSG_TRAY:
                if (l == IntPtr.Zero) Hello();
                else if (((int)l & 0xFFFF) is WM_RBUTTONUP or WM_LBUTTONUP) Menu();
                return IntPtr.Zero;
            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        if (msg == TaskbarCreated) Tray(0); // Explorer restarted and took our icon with it
        return DefWindowProcW(hwnd, msg, w, l);
    }

    // ---- viewer ----

    private static void Show(string path, IntPtr from)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (IsWindow(_viewer)) { Send(path, from); return; }
        _pending = path; _pendingFrom = from;
        StartViewer();
    }

    private static void StartViewer()
    {
        if (IsWindow(_viewer) || (_starting != IntPtr.Zero && WaitForSingleObject(_starting, 0) != 0)) return;
        if (_starting != IntPtr.Zero) { CloseHandle(_starting); _starting = IntPtr.Zero; }
        _viewer = IntPtr.Zero;
        var start = new STARTUPINFO { size = Marshal.SizeOf(typeof(STARTUPINFO)) };
        if (!CreateProcessW(Exe, new System.Text.StringBuilder("\"" + Exe + "\" --view"), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref start, out PROCESSINFO p)) return;
        CloseHandle(p.thread);
        _starting = p.process;
        AllowSetForegroundWindow(p.pid);
    }

    private static void Send(string path, IntPtr from)
    {
        GetWindowThreadProcessId(_viewer, out uint pid);
        AllowSetForegroundWindow(pid);
        IntPtr text = Marshal.StringToHGlobalUni(path);
        var data = new COPYDATA { id = from, bytes = path.Length * 2, data = text };
        SendMessageTimeoutW(_viewer, WM_COPYDATA, _hwnd, ref data, 2, 1500, out _);
        Marshal.FreeHGlobal(text);
    }

    // ---- tray ----

    private static NOTIFYICONDATA Icon(uint flags) => new NOTIFYICONDATA
    {
        size = Marshal.SizeOf(typeof(NOTIFYICONDATA)), hwnd = _hwnd, id = 1, flags = flags, message = MSG_TRAY,
        icon = LoadIconW(GetModuleHandleW(null), new IntPtr(32512)), tip = "Peekie: click a file, press space", info = "", infoTitle = "",
    };

    private static void Tray(uint what) { var d = Icon(7); Shell_NotifyIconW(what, ref d); }

    private static void Hello()
    {
        var d = Icon(0x10);
        d.infoTitle = "Peekie is on"; d.info = "Click a file and press space. Press space again to close it."; d.infoFlags = 0x34; d.balloon = d.icon;
        Shell_NotifyIconW(1, ref d);
    }

    private static void Menu()
    {
        IntPtr menu = CreatePopupMenu();
        AppendMenuW(menu, 1, UIntPtr.Zero, "Peekie " + Program.Version);
        AppendMenuW(menu, 0x800, UIntPtr.Zero, null);
        AppendMenuW(menu, StartsWithWindows ? 8u : 0u, new UIntPtr(1), "Start with Windows");
        AppendMenuW(menu, 0, new UIntPtr(2), "Quit");
        GetCursorPos(out POINT p);
        SetForegroundWindow(_hwnd);
        int pick = TrackPopupMenuEx(menu, 0x128, p.X, p.Y, _hwnd, IntPtr.Zero);
        DestroyMenu(menu);
        if (pick == 1) StartsWithWindows = !StartsWithWindows;
        if (pick == 2) DestroyWindow(_hwnd);
    }

    private static bool StartsWithWindows
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Peekie") is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("Peekie", "\"" + Exe + "\" --quiet"); else k.DeleteValue("Peekie", false);
        }
    }

    /// <summary>Version 1 was a program called PeekieWatcher. Close it and take its place at startup.</summary>
    private static void TakeOverFromVersion1()
    {
        if (Environment.GetEnvironmentVariable("PEEKIE_SIDE_BY_SIDE") != null) return;
        IntPtr old = FindWindowW("PeekieWatcherHiddenWindow", null);
        if (old != IntPtr.Zero) PostMessageW(old, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        if (k?.GetValue("Peekie") is string s && s.IndexOf("PeekieWatcher", StringComparison.OrdinalIgnoreCase) >= 0) StartsWithWindows = true;
    }
}
