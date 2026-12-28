using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Peekie;

/// <summary>Asks File Explorer or the desktop which file is selected.</summary>
internal static class Selection
{
    private static object _windows;
    private static IUIAutomation _automation;

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o); }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser { [PreserveSig] int GetWindow(out IntPtr hwnd); }

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation { void _0(); void _1(); void _2(); void _3(); void _4(); [PreserveSig] int GetFocusedElement(out IUIAutomationElement e); }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement { void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); [PreserveSig] int GetCurrentPropertyValue(int id, out object value); }

    private static object New(string clsid) => Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid)));
    private static object Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
    private static object Call(object o, string name, params object[] args) => o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
    private static void Free(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); }

    /// <summary>Is the keyboard in a text box? Windows 11 draws some of these without a window of their own.</summary>
    public static bool TypingText()
    {
        IUIAutomationElement e = null;
        try
        {
            _automation ??= (IUIAutomation)New("FF48DBA4-60EF-4201-AA87-54103EEF594E");
            return _automation.GetFocusedElement(out e) == 0 && e != null && e.GetCurrentPropertyValue(30003, out object type) == 0 && type is 50003 or 50004 or 50030;
        }
        catch { _automation = null; return false; }
        finally { Free(e); }
    }

    public static string Path(IntPtr top, IntPtr focus)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                _windows ??= New("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
                return Native.ClassOf(top) is "Progman" or "WorkerW" ? Desktop() : Explorer(top, focus);
            }
            catch { Free(_windows); _windows = null; } // Explorer was restarted: ask again once
        }
        return null;
    }

    private static string Desktop()
    {
        object[] args = { 0, Type.Missing, 8, 0, 1 }; // the desktop is a hidden shell window of kind 8
        var by = new ParameterModifier(5) { [3] = true };
        object w = _windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, _windows, args, new[] { by }, null, null);
        try { return w == null ? null : First(w); } finally { Free(w); }
    }

    private static string Explorer(IntPtr top, IntPtr focus)
    {
        IntPtr tab = focus;
        while (tab != IntPtr.Zero && tab != top && Native.ClassOf(tab) != "ShellTabWindowClass") tab = Native.GetParent(tab);
        if (tab == IntPtr.Zero || tab == top) tab = Native.FindWindowExW(top, IntPtr.Zero, "ShellTabWindowClass", null);

        string backup = null;
        int count = (int)Get(_windows, "Count");
        for (int i = 0; i < count; i++)
        {
            object w = Call(_windows, "Item", i);
            if (w == null) continue;
            try
            {
                if (Convert.ToInt64(Get(w, "HWND")) != top.ToInt64()) continue;
                if (tab == IntPtr.Zero) return First(w);
                IntPtr mine = TabOf(w);
                if (mine == tab) return First(w);
                if (mine == IntPtr.Zero) backup ??= First(w);
            }
            catch (Exception e) when (e is COMException or TargetInvocationException) { } // this window is closing
            finally { Free(w); }
        }
        return backup;
    }

    private static IntPtr TabOf(object window)
    {
        Guid service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IShellBrowser).GUID;
        if (window is not IServiceProvider p || p.QueryService(ref service, ref iid, out object o) != 0) return IntPtr.Zero;
        try { return ((IShellBrowser)o).GetWindow(out IntPtr h) == 0 ? h : IntPtr.Zero; } finally { Free(o); }
    }

    private static string First(object window)
    {
        object doc = null, items = null, item = null;
        try
        {
            doc = Get(window, "Document");
            items = doc == null ? null : Call(doc, "SelectedItems");
            if (items == null) return null;
            if ((int)Get(items, "Count") > 0) item = Call(items, "Item", 0);
            else
            {
                // In a folder you just opened, the first file is outlined but not selected. Space means that one.
                item = Get(doc, "FocusedItem");
                if (item == null) return null;
                Call(doc, "SelectItem", item, 1);
            }
            return Get(item, "Path") as string;
        }
        finally { Free(item); Free(items); Free(doc); }
    }
}
