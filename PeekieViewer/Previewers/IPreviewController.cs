using System.IO;
using System.Windows;
using System.Windows.Input;

namespace PeekieViewer.Previewers;

internal interface IPreviewController : IDisposable
{
    UIElement View { get; }
    string MetadataBadge { get; }
    string ExtraHint { get; }
    bool HandlesUpDownScroll { get; }
    void HandleZoom(int delta);
    bool HandleKey(Key key, ModifierKeys modifiers);
}

internal static class PreviewHelpers
{
    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = bytes;
        int unit = 0;
        while (val >= 1024 && unit < units.Length - 1)
        {
            val /= 1024.0;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{val:0.#} {units[unit]}";
    }

    public static bool IsImageExtensionOrMagic(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".ico" or ".tif" or ".tiff")
        {
            return true;
        }
        if (!string.IsNullOrEmpty(ext)) return false;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buf = new byte[12];
            int read = fs.Read(buf, 0, buf.Length);
            if (read >= 8 && buf[0] == 0x89 && buf[1] == 0x50 && buf[2] == 0x4E && buf[3] == 0x47) return true; // PNG
            if (read >= 3 && buf[0] == 0xFF && buf[1] == 0xD8 && buf[2] == 0xFF) return true; // JPEG
            if (read >= 4 && buf[0] == 0x47 && buf[1] == 0x49 && buf[2] == 0x46 && buf[3] == 0x38) return true; // GIF
            if (read >= 2 && buf[0] == 0x42 && buf[1] == 0x4D) return true; // BMP
            if (read >= 12 && buf[0] == 0x52 && buf[1] == 0x49 && buf[2] == 0x46 && buf[3] == 0x46
                && buf[8] == 0x57 && buf[9] == 0x45 && buf[10] == 0x42 && buf[11] == 0x50) return true; // WEBP
            if (read >= 4 && buf[0] == 0x00 && buf[1] == 0x00 && buf[2] == 0x01 && buf[3] == 0x00) return true; // ICO
            if (read >= 4 && ((buf[0] == 0x49 && buf[1] == 0x49 && buf[2] == 0x2A && buf[3] == 0x00)
                || (buf[0] == 0x4D && buf[1] == 0x4D && buf[2] == 0x00 && buf[3] == 0x2A))) return true; // TIFF
        }
        catch
        {
            // Ignore unreadable files.
        }

        return false;
    }

    public static bool IsVideoExtension(string ext) =>
        ext is ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".wmv" or ".m4v";

    public static bool IsAudioExtension(string ext) =>
        ext is ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".wma" or ".mpeg" or ".weba";
}
