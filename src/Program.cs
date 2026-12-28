using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Peekie;

/// <summary>
/// One file, two jobs. Run normally it sits in the tray and waits for the space bar.
/// It starts itself again with --view to draw previews, so none of the drawing code is in memory while it waits.
/// </summary>
internal static class Program
{
    public const string Version = "2.1";

    [STAThread]
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "";
        if (mode == "--view") return View(args);

        using var one = new Mutex(true, @"Local\Peekie.Listener", out bool first);
        if (first) return Listener.Run(mode != "--quiet");
        Native.PostMessageW(Native.FindWindowW(Listener.WindowClass, null), Native.MSG_TRAY, IntPtr.Zero, IntPtr.Zero);
        return 0;
    }

    // Kept apart so that the listener never loads WPF.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int View(string[] args) => Viewer.Run(args.Length > 1 ? args[1] : null);
}
