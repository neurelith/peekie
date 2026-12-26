using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using PeekieViewer.Previewers;

namespace PeekieViewer;

public partial class App : Application
{
    public const string ViewerMutexName = @"Local\PeekieViewer_Running";
    public const string ViewerVisibleEventName = @"Local\PeekieViewer_Visible";
    public const string PipeName = "Peekie_IPC_v1";

    private Mutex? _runningMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--self-check", StringComparison.OrdinalIgnoreCase)))
        {
            int code = RunSelfCheck();
            Shutdown(code);
            return;
        }

        bool standby = e.Args.Any(a => string.Equals(a, "--standby", StringComparison.OrdinalIgnoreCase));
        string? initialPath = !standby && e.Args.Length > 0 ? e.Args[0] : null;
        IntPtr explorerHwnd = IntPtr.Zero;
        if (!standby && e.Args.Length > 1 && long.TryParse(e.Args[1], out long hwndVal))
        {
            explorerHwnd = new IntPtr(hwndVal);
        }

        _runningMutex = new Mutex(true, ViewerMutexName, out bool isFirst);
        if (!isFirst)
        {
            if (!standby && !string.IsNullOrWhiteSpace(initialPath))
            {
                string msg = explorerHwnd != IntPtr.Zero ? $"SHOW|{explorerHwnd.ToInt64()}|{initialPath}" : $"SHOW|{initialPath}";
                TrySendToRunningViewer(msg);
            }
            Shutdown(0);
            return;
        }

        var window = new MainWindow(initialPath, explorerHwnd, standby);
        MainWindow = window;
        if (standby)
        {
            window.ShowActivated = false;
        }
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _runningMutex?.Dispose();
        _runningMutex = null;
        base.OnExit(e);
    }

    private static int RunSelfCheck()
    {
        if (PreviewHelpers.FormatBytes(0) != "0 B") throw new InvalidOperationException("FormatBytes(0) failed");
        if (PreviewHelpers.FormatBytes(1536) != "1.5 KB") throw new InvalidOperationException("FormatBytes(1536) failed");

        var parsed = DocumentPreviewer.ParseDelimitedLine("\"a,b\",c", ',');
        if (parsed.Count != 2 || parsed[0] != "a,b" || parsed[1] != "c")
        {
            throw new InvalidOperationException("ParseDelimitedLine failed");
        }

        string tmpPath = Path.Combine(Path.GetTempPath(), $"peekie_check_{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tmpPath, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            if (!PreviewHelpers.IsImageExtensionOrMagic(tmpPath))
            {
                throw new InvalidOperationException("IsImageExtensionOrMagic(PNG) failed");
            }

            var parsedWithHwnd = PeekieViewer.MainWindow.ParseShowPayload(@"12345|C:\test\a.png");
            if (parsedWithHwnd.ExplorerHwnd != new IntPtr(12345) || parsedWithHwnd.Path != @"C:\test\a.png")
            {
                throw new InvalidOperationException("ParseShowPayload with hwnd failed");
            }

            var parsedNoHwnd = PeekieViewer.MainWindow.ParseShowPayload(@"C:\test\a.png");
            if (parsedNoHwnd.ExplorerHwnd != IntPtr.Zero || parsedNoHwnd.Path != @"C:\test\a.png")
            {
                throw new InvalidOperationException("ParseShowPayload without hwnd failed");
            }
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }

        Console.WriteLine("SELF_CHECK_OK");
        return 0;
    }

    private static void TrySendToRunningViewer(string line)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
            // Ignore if existing instance is already closing.
        }
    }
}
