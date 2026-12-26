using System.Runtime.InteropServices;

namespace PeekieWatcher;

internal static class ExplorerResolver
{
    private static Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static Guid IidIShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid ClsidUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");

    private const int UIA_ControlTypePropertyId = 30003;
    private const int UIA_ComboBoxControlTypeId = 50003;
    private const int UIA_EditControlTypeId = 50004;
    private const int UIA_DocumentControlTypeId = 50030;

    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;

    // Owned by the single STA thread; recreated on COMException and released on shutdown.
    private static IShellWindows? _shellWindows;
    private static IUIAutomation? _uia;

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProviderCom
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig]
        int GetWindow(out IntPtr phwnd);
    }

    [ComImport]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        [DispId(1610743808)]
        int Count { get; }

        [DispId(0)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? Item([In] object index);

        [DispId(-4)]
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object _NewEnum();

        void Register([In, MarshalAs(UnmanagedType.IDispatch)] object pid, [In] int hwnd, [In] int swClass, out int plCookie);
        void RegisterPending([In] int lThreadId, [In] ref object pvarloc, [In] ref object pvarlocRoot, [In] int swClass, out int plCookie);
        void Revoke([In] int lCookie);
        void OnNavigate([In] int lCookie, [In] ref object pvarloc);
        void OnActivated([In] int lCookie, [In, MarshalAs(UnmanagedType.VariantBool)] bool fActive);

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW([In] ref object pvarloc, [In] ref object pvarlocRoot, [In] int swClass, out int pHWND, [In] int swfwOptions);

        void OnCreated([In] int lCookie, [In, MarshalAs(UnmanagedType.IUnknown)] object punk);
        void ProcessAttachDetach([In, MarshalAs(UnmanagedType.VariantBool)] bool fAttach);
    }

    [ComImport]
    [Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void _CompareElements();
        void _CompareRuntimeIds();
        void _GetRootElement();
        void _ElementFromHandle();
        void _ElementFromPoint();
        [PreserveSig]
        int GetFocusedElement([MarshalAs(UnmanagedType.Interface)] out IUIAutomationElement element);
    }

    [ComImport]
    [Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void _SetFocus();
        void _GetRuntimeId();
        void _FindFirst();
        void _FindAll();
        void _FindFirstBuildCache();
        void _FindAllBuildCache();
        void _BuildUpdatedCache();
        [PreserveSig]
        int GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object retVal);
    }

    public static void WarmUp()
    {
        try
        {
            _ = GetShellWindows();
        }
        catch
        {
            // Best-effort COM warm-up.
        }
    }

    public static void ReleaseCachedCom()
    {
        ReleaseCom(_shellWindows);
        _shellWindows = null;
        ReleaseCom(_uia);
        _uia = null;
    }

    private static IShellWindows? GetShellWindows()
    {
        if (_shellWindows != null) return _shellWindows;
        Type? swType = Type.GetTypeFromCLSID(ClsidShellWindows);
        if (swType == null) return null;
        _shellWindows = Activator.CreateInstance(swType) as IShellWindows;
        return _shellWindows;
    }

    public static bool IsFocusedElementTextInput()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IUIAutomationElement? focused = null;
            try
            {
                if (_uia == null)
                {
                    Type? uiaType = Type.GetTypeFromCLSID(ClsidUIAutomation);
                    if (uiaType == null) return false;
                    _uia = Activator.CreateInstance(uiaType) as IUIAutomation;
                }
                if (_uia == null) return false;

                if (_uia.GetFocusedElement(out focused) != 0 || focused == null) return false;

                if (focused.GetCurrentPropertyValue(UIA_ControlTypePropertyId, out object val) == 0 && val is int ct)
                {
                    return ct is UIA_EditControlTypeId or UIA_ComboBoxControlTypeId or UIA_DocumentControlTypeId;
                }
                return false;
            }
            catch (COMException) when (attempt == 0)
            {
                ReleaseCom(_uia);
                _uia = null;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseCom(focused);
            }
        }
        return false;
    }

    public static string? GetSelectedPath(IntPtr fgHwnd, IntPtr focusHwnd)
    {
        if (fgHwnd == IntPtr.Zero) return null;

        string fgClass = NativeMethods.GetWindowClassName(fgHwnd);
        if (fgClass is "CabinetWClass" or "ExploreWClass")
        {
            return GetExplorerSelectedPath(fgHwnd, focusHwnd);
        }

        if (fgClass is "Progman" or "WorkerW")
        {
            return GetDesktopSelectedPath();
        }

        return null;
    }

    private static string? GetExplorerSelectedPath(IntPtr fgHwnd, IntPtr focusHwnd)
    {
        IntPtr activeTabHwnd = FindEnclosingTabWindow(fgHwnd, focusHwnd);
        long targetHwnd = fgHwnd.ToInt64();

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                IShellWindows? shellWindows = GetShellWindows();
                if (shellWindows == null) return null;

                int count = shellWindows.Count;
                string? fallbackPath = null;

                for (int i = 0; i < count; i++)
                {
                    object? winObj = null;
                    try
                    {
                        winObj = shellWindows.Item(i);
                        if (winObj == null) continue;

                        dynamic win = winObj;
                        long winHwnd;
                        try
                        {
                            winHwnd = Convert.ToInt64(win.HWND);
                        }
                        catch
                        {
                            continue;
                        }

                        if (winHwnd != targetHwnd) continue;

                        if (activeTabHwnd != IntPtr.Zero)
                        {
                            IntPtr tabHwnd = GetTabHwndForShellWindow(winObj);
                            if (tabHwnd == activeTabHwnd)
                            {
                                return ExtractFirstSelectedPath(win);
                            }
                            if (tabHwnd == IntPtr.Zero && fallbackPath == null)
                            {
                                fallbackPath = ExtractFirstSelectedPath(win);
                            }
                        }
                        else
                        {
                            return ExtractFirstSelectedPath(win);
                        }
                    }
                    catch
                    {
                        // Ignore transient COM errors during window/tab switches.
                    }
                    finally
                    {
                        ReleaseCom(winObj);
                    }
                }

                return fallbackPath;
            }
            catch (COMException) when (attempt == 0)
            {
                ReleaseCom(_shellWindows);
                _shellWindows = null;
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private static string? GetDesktopSelectedPath()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            object? desktopWinObj = null;
            try
            {
                IShellWindows? shellWindows = GetShellWindows();
                if (shellWindows == null) return null;

                object empty1 = Type.Missing;
                object empty2 = Type.Missing;
                desktopWinObj = shellWindows.FindWindowSW(ref empty1, ref empty2, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
                if (desktopWinObj == null) return null;

                return ExtractFirstSelectedPath(desktopWinObj);
            }
            catch (COMException) when (attempt == 0)
            {
                ReleaseCom(_shellWindows);
                _shellWindows = null;
            }
            catch
            {
                return null;
            }
            finally
            {
                ReleaseCom(desktopWinObj);
            }
        }

        return null;
    }

    private static IntPtr FindEnclosingTabWindow(IntPtr fgHwnd, IntPtr focusHwnd)
    {
        IntPtr current = focusHwnd;
        for (int depth = 0; depth < 12 && current != IntPtr.Zero && current != fgHwnd; depth++)
        {
            if (NativeMethods.GetWindowClassName(current) == "ShellTabWindowClass")
            {
                return current;
            }
            current = NativeMethods.GetParent(current);
        }

        return NativeMethods.FindWindowExW(fgHwnd, IntPtr.Zero, "ShellTabWindowClass", null);
    }

    private static IntPtr GetTabHwndForShellWindow(object winObj)
    {
        if (winObj is not IServiceProviderCom sp) return IntPtr.Zero;

        IntPtr browserPtr = IntPtr.Zero;
        try
        {
            int hr = sp.QueryService(ref SidSTopLevelBrowser, ref IidIShellBrowser, out browserPtr);
            if (hr != 0 || browserPtr == IntPtr.Zero) return IntPtr.Zero;

            var browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPtr);
            try
            {
                if (browser.GetWindow(out IntPtr tabHwnd) == 0)
                {
                    return tabHwnd;
                }
            }
            finally
            {
                Marshal.ReleaseComObject(browser);
            }
        }
        catch
        {
            return IntPtr.Zero;
        }
        finally
        {
            if (browserPtr != IntPtr.Zero)
            {
                Marshal.Release(browserPtr);
            }
        }

        return IntPtr.Zero;
    }

    private static string? ExtractFirstSelectedPath(dynamic win)
    {
        object? docObj = null;
        object? itemsObj = null;
        object? itemObj = null;

        try
        {
            docObj = win.Document;
            if (docObj == null) return null;

            dynamic doc = docObj;
            itemsObj = doc.SelectedItems();
            if (itemsObj == null) return null;

            dynamic items = itemsObj;
            int count = (int)items.Count;
            if (count <= 0) return null;

            itemObj = items.Item(0);
            if (itemObj == null) return null;

            dynamic item = itemObj;
            string? path = item.Path as string;
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseCom(itemObj);
            ReleaseCom(itemsObj);
            ReleaseCom(docObj);
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try
            {
                Marshal.FinalReleaseComObject(obj);
            }
            catch
            {
                // Best effort release.
            }
        }
    }
}
