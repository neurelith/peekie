using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PeekieWatcher;

internal sealed class TrayIcon : IDisposable
{
    private const uint TrayIconId = 1;
    private const uint CmdStartup = 1001;
    private const uint CmdOpenFolder = 1002;
    private const uint CmdQuit = 1003;
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Peekie";

    private readonly IntPtr _hwnd;
    private readonly IntPtr _hIcon;
    private bool _added;
    private bool _disposed;

    public TrayIcon(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _hIcon = CreatePeekieIcon();

        var nid = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_APP_TRAY,
            hIcon = _hIcon,
            szTip = "Peekie — Press Space in File Explorer",
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        _added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref nid);
    }

    public void ShowContextMenu()
    {
        IntPtr menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            bool startupEnabled = IsStartupEnabled();
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING | NativeMethods.MF_GRAYED, UIntPtr.Zero, "Peekie ✨ (Space in Explorer)");
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenuW(
                menu,
                NativeMethods.MF_STRING | (startupEnabled ? NativeMethods.MF_CHECKED : NativeMethods.MF_UNCHECKED),
                (UIntPtr)CmdStartup,
                "Run at Windows Startup");
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, (UIntPtr)CmdOpenFolder, "Open Peekie Folder");
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, (UIntPtr)CmdQuit, "Quit Peekie");

            NativeMethods.GetCursorPos(out var pt);
            NativeMethods.SetForegroundWindow(_hwnd);
            uint cmd = NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TPM_RIGHTALIGN | NativeMethods.TPM_BOTTOMALIGN | NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON,
                pt.X,
                pt.Y,
                _hwnd,
                IntPtr.Zero);

            switch (cmd)
            {
                case CmdStartup:
                    ToggleStartup();
                    break;
                case CmdOpenFolder:
                    Process.Start(new ProcessStartInfo("explorer.exe", AppContext.BaseDirectory) { UseShellExecute = true });
                    break;
                case CmdQuit:
                    Program.RequestQuit();
                    break;
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    private static void ToggleStartup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (IsStartupEnabled())
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            else
            {
                string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PeekieWatcher.exe");
                key.SetValue(RunValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
        }
        catch
        {
            // Ignore registry failure cleanly.
        }
    }

    private static IntPtr CreatePeekieIcon()
    {
        const int size = 32;
        byte[] bgra = new byte[size * size * 4];
        byte[] mask = new byte[size * (size / 8)];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int idx = (y * size + x) * 4;
                double dx = Math.Abs(x - 15.5);
                double dy = Math.Abs(y - 15.5);
                bool inside = (dx <= 13.5 && dy <= 13.5) && !(dx > 10.0 && dy > 10.0 && (dx - 10.0) * (dx - 10.0) + (dy - 10.0) * (dy - 10.0) > 12.25);
                if (!inside)
                {
                    continue;
                }

                bool border = (dx >= 12.2 || dy >= 12.2) || (dx > 10.0 && dy > 10.0 && (dx - 10.0) * (dx - 10.0) + (dy - 10.0) * (dy - 10.0) >= 5.5);

                // Cute peeking eyes: two tall ovals side-by-side with bright irises looking slightly right.
                double leftEye = ((x - 11.2) * (x - 11.2)) / (3.1 * 3.1) + ((y - 15.5) * (y - 15.5)) / (4.7 * 4.7);
                double rightEye = ((x - 19.8) * (x - 19.8)) / (3.1 * 3.1) + ((y - 15.5) * (y - 15.5)) / (4.7 * 4.7);
                bool inEyeWhite = leftEye <= 1.0 || rightEye <= 1.0;

                double leftPupil = (x - 12.0) * (x - 12.0) + (y - 16.0) * (y - 16.0);
                double rightPupil = (x - 20.6) * (x - 20.6) + (y - 16.0) * (y - 16.0);
                bool inPupil = leftPupil <= 3.1 || rightPupil <= 3.1;

                if (inPupil)
                {
                    // Soft sky-blue iris (#66AEFF -> BGRA)
                    bgra[idx + 0] = 255;
                    bgra[idx + 1] = 174;
                    bgra[idx + 2] = 102;
                    bgra[idx + 3] = 255;
                }
                else if (inEyeWhite)
                {
                    // Crisp white sclera (#F2F7FF -> BGRA)
                    bgra[idx + 0] = 255;
                    bgra[idx + 1] = 247;
                    bgra[idx + 2] = 242;
                    bgra[idx + 3] = 255;
                }
                else if (border)
                {
                    // Soft accent border (#66AEFF -> BGRA)
                    bgra[idx + 0] = 255;
                    bgra[idx + 1] = 174;
                    bgra[idx + 2] = 102;
                    bgra[idx + 3] = 255;
                }
                else
                {
                    // Dark squircle fill (#1A1D26 -> BGRA)
                    bgra[idx + 0] = 38;
                    bgra[idx + 1] = 29;
                    bgra[idx + 2] = 26;
                    bgra[idx + 3] = 245;
                }
            }
        }

        IntPtr hColor = NativeMethods.CreateBitmap(size, size, 1, 32, bgra);
        IntPtr hMask = NativeMethods.CreateBitmap(size, size, 1, 1, mask);
        if (hColor == IntPtr.Zero || hMask == IntPtr.Zero)
        {
            if (hColor != IntPtr.Zero) NativeMethods.DeleteObject(hColor);
            if (hMask != IntPtr.Zero) NativeMethods.DeleteObject(hMask);
            return NativeMethods.LoadIconW(IntPtr.Zero, (IntPtr)32512);
        }

        try
        {
            var info = new NativeMethods.ICONINFO
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = hMask,
                hbmColor = hColor,
            };
            IntPtr hIcon = NativeMethods.CreateIconIndirect(ref info);
            return hIcon != IntPtr.Zero ? hIcon : NativeMethods.LoadIconW(IntPtr.Zero, (IntPtr)32512);
        }
        finally
        {
            NativeMethods.DeleteObject(hColor);
            NativeMethods.DeleteObject(hMask);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var nid = new NativeMethods.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = TrayIconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty,
            };
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref nid);
            _added = false;
        }

        if (_hIcon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_hIcon);
        }
    }
}
