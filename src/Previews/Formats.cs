using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Peekie;

/// <summary>Decides which preview a file gets. Runs away from the window, so reading never freezes it.</summary>
internal static class Formats
{
    private static readonly HashSet<string> Pictures = Set("png jpg jpeg jpe jfif webp bmp ico cur tif tiff heic heif avif jxl jxr svg svgz psd psb dng cr2 cr3 nef arw orf rw2 raf");
    private static readonly HashSet<string> Videos = Set("mp4 mov mkv avi webm wmv m4v mpg mpeg 3gp"), Sounds = Set("mp3 wav m4a aac flac ogg opus wma weba");
    private static readonly HashSet<string> Plain = Set("txt log srt vtt ass md5 sha256 lrc cube setting diff patch");
    private static HashSet<string> Set(string s) => new HashSet<string>(s.Split(' ').Select(x => "." + x), StringComparer.OrdinalIgnoreCase);

    /// <summary>Opens a file without locking it. You can still rename, move or delete it while you look.</summary>
    public static FileStream Share(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 14);

    public static bool IsPicture(string path) => Pictures.Contains(Path.GetExtension(path));

    public static Func<View> Load(string path)
    {
        if (Directory.Exists(path)) return TableView.Folder(path);
        if (new FileInfo(path).Length == 0) throw new Sorry("This file is empty.");
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (Pictures.Contains(ext))
        {
            try { var p = Picture.Get(path); return () => new PictureView(p); }
            catch (NotSupportedException e) { throw new Sorry(ext is ".heic" or ".heif" ? "Windows needs its free HEIF add-on from the Microsoft Store to read this photo." : "Windows cannot read this kind of picture.", e); }
        }
        if (Videos.Contains(ext)) return MediaView.Load(path, false);
        if (Sounds.Contains(ext)) return MediaView.Load(path, true);
        switch (ext)
        {
            case ".gif": return GifView.Load(path);
            case ".pdf": return PdfView.Load(path);
            case ".docx": case ".docm": return PageView.Word(path);
            case ".pptx": case ".pptm": return PageView.Slides(path);
            case ".xlsx": case ".xlsm": return Excel.Load(path);
            case ".md": case ".markdown": return PageView.Markdown(path);
            case ".ipynb": return PageView.Notebook(path);
            case ".csv": case ".tsv": return TableView.Csv(path);
            case ".zip": case ".jar": case ".apk": case ".epub": case ".vsix": case ".nupkg": return TableView.Zip(path);
            case ".ttf": case ".otf": case ".ttc": return FontView.Load(path);
        }
        if (Lang.Knows(ext) || Plain.Contains(ext)) return TextView.Load(path);
        return Guess(path);
    }

    /// <summary>No ending, or one we do not know: look at how the file begins.</summary>
    private static Func<View> Guess(string path)
    {
        var b = new byte[4096]; int n;
        using (var f = Share(path)) n = f.Read(b, 0, b.Length);
        bool Is(int at, params int[] v) => n >= at + v.Length && v.Select((x, i) => b[at + i] == x).All(x => x);
        if (Is(0, 0x47, 0x49, 0x46, 0x38)) return GifView.Load(path);
        if (Is(0, 0x89, 0x50, 0x4E, 0x47) || Is(0, 0xFF, 0xD8, 0xFF) || (Is(0, 0x52, 0x49, 0x46, 0x46) && Is(8, 0x57, 0x45, 0x42, 0x50))) { var p = Picture.Get(path); return () => new PictureView(p); }
        if (Is(0, 0x25, 0x50, 0x44, 0x46)) return PdfView.Load(path);
        bool wide = Is(0, 0xFF, 0xFE) || Is(0, 0xFE, 0xFF);
        if (wide || Array.IndexOf(b, (byte)0, 0, n) < 0) return TextView.Load(path);
        return Unknown(path, null);
    }

    public static Func<View> Unknown(string path, Exception why)
    {
        string say = why switch
        {
            null => "There is no preview for this kind of file yet.",
            FileNotFoundException or DirectoryNotFoundException => "This file is not here any more.",
            UnauthorizedAccessException => "Windows does not let Peekie read this file.",
            Sorry => why.Message,
            _ => "This file could not be read. It may be damaged or protected by a password.",
        };
        return () => new FileView(path, say);
    }
}

/// <summary>A problem we understand, in words for the person looking at the file.</summary>
internal sealed class Sorry : Exception { public Sorry(string say, Exception why = null) : base(say, why) { } }

/// <summary>What we can say about a file we cannot open: its Windows picture, size and dates.</summary>
[StructLayout(LayoutKind.Sequential)] internal struct SIZE { public int W, H; }

internal sealed class FileView : View
{
    private readonly string _say; private readonly string[] _facts; private readonly BitmapSource _icon;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)] private static extern void SHCreateItemFromParsingName(string path, IntPtr bind, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    public FileView(string path, string say)
    {
        _say = say; Wanted = new Size(640, 300);
        var f = new FileInfo(path); if (!f.Exists && !Directory.Exists(path)) { _facts = new string[0]; return; }
        _facts = f.Exists ? new[] { Theme.Bytes(f.Length), "changed " + TableView.Day(f.LastWriteTime), "made " + TableView.Day(f.CreationTime) } : new string[0];
        if (f.Exists) Meta = Theme.Bytes(f.Length);
        try
        {
            Guid iid = typeof(IShellItemImageFactory).GUID; SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
            if (item.GetImage(new SIZE { W = (int)(128 * Theme.Dpi), H = (int)(128 * Theme.Dpi) }, 0, out IntPtr b) == 0)
                try { _icon = Imaging.CreateBitmapSourceFromHBitmap(b, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); } finally { Native.DeleteObject(b); }
        }
        catch (Exception e) when (e is COMException or IOException or ArgumentException) { }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Back, null, new Rect(RenderSize));
        double x = 40, y = Math.Max(20, ActualHeight / 2 - 64);
        if (_icon != null) { double k = 128 / Math.Max(_icon.Width, _icon.Height); dc.DrawImage(_icon, new Rect(x, y, _icon.Width * k, _icon.Height * k)); x += 160; }
        var t = Theme.Write(_say, Theme.Bold, 16, Theme.Text); t.MaxTextWidth = Math.Max(100, ActualWidth - x - 32); t.Trimming = TextTrimming.None;
        dc.DrawText(t, new Point(x, y + 2)); y += t.Height + 14;
        foreach (string f in _facts) { dc.DrawText(Theme.Write(f, Theme.Mono, 12.5, Theme.Dim), new Point(x, y)); y += 21; }
    }
}

/// <summary>A font, set large. Drawn straight from the file, so nothing is installed.</summary>
internal sealed class FontView : Scroller
{
    private readonly GlyphTypeface _f; private readonly string _name, _letters;
    private static readonly double[] Sizes = { 64, 44, 30, 20, 14 };

    public static Func<View> Load(string path)
    {
        var f = new GlyphTypeface(new Uri(path));
        string family = f.FamilyNames.Values.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(path), face = f.FaceNames.Values.FirstOrDefault() ?? "";
        return () => new FontView(f, family + " " + face, new FileInfo(path).Length);
    }

    private FontView(GlyphTypeface f, string name, long size)
    {
        _f = f; _name = name; Meta = Theme.Count(f.GlyphCount, "glyph") + "  " + Theme.Bytes(size);
        bool latin = "Aagn".All(c => f.CharacterToGlyphMap.ContainsKey(c));
        _letters = latin ? "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!?&@#%" : string.Concat(f.CharacterToGlyphMap.Keys.Where(c => c > 0x7F && c < 0xFFFF && !char.IsSurrogate((char)c) && !char.IsControl((char)c)).Take(70).Select(c => (char)c));
        if (new[] { 'অ', 'ক', 'আ' }.All(c => f.CharacterToGlyphMap.ContainsKey(c))) _letters += "অআইউএকখগঘচছজটডতদনপবমযরলশসহ";
        if (new[] { 'अ', 'क', 'आ' }.All(c => f.CharacterToGlyphMap.ContainsKey(c))) _letters += "अआइउएकखगघचछजटडतदनपबमयरलशसह";
        _sample = latin ? "Just peeking, do not get up 0123" : _letters.Substring(0, Math.Min(14, _letters.Length));
    }
    private readonly string _sample;

    protected override void Reflow() { FullH = 1e4; FullH = Paint(null); }
    protected override void Draw(DrawingContext dc) => Paint(dc);

    private double Paint(DrawingContext dc)
    {
        double x = 32, y = 24 - Y;
        void Small(string s, double at) { dc?.DrawText(Theme.Write(s, Theme.Mono, 12, Theme.Dim), new Point(x, at)); }
        Small(_name, y); y += 30;
        foreach (double s in Sizes) { double h = Math.Max(1, _f.Height) * s; Run(dc, _sample, s, x, y + _f.Baseline * s, Wide - 48); y += h + 12; }
        y += 14; if (dc != null) Theme.Box(dc, Theme.Line, x, y, Wide - 64, 1); y += 22;
        double cell = 58; int per = Math.Max(1, (int)((Wide - 64) / cell));
        for (int i = 0; i < _letters.Length; i++)
        {
            double cx = x + i % per * cell, cy = y + i / per * cell; if (dc == null || cy > High || cy + cell < 0) continue;
            if (_f.CharacterToGlyphMap.TryGetValue(_letters[i], out ushort g)) { double w = _f.AdvanceWidths[g] * 30; Run(dc, _letters[i].ToString(), 30, cx + (cell - w) / 2, cy + 38, 1e4); }
        }
        return y + Y + Math.Ceiling(_letters.Length / (double)per) * cell + 24;
    }

    private void Run(DrawingContext dc, string s, double size, double x, double y, double max)
    {
        if (dc == null) return;
        var g = new List<ushort>(); var w = new List<double>(); double sum = 0;
        foreach (char c in s) if (_f.CharacterToGlyphMap.TryGetValue(c, out ushort id)) { double a = _f.AdvanceWidths[id] * size; if (sum + a > max) break; g.Add(id); w.Add(a); sum += a; }
        if (g.Count > 0) dc.DrawGlyphRun(Theme.Text, new GlyphRun(_f, 0, false, size, (float)Theme.Dpi, g, new Point(x, y), w, null, null, null, null, null, null));
    }
}
