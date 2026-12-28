using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Peekie;

/// <summary>A decoded picture, already turned the right way up.</summary>
internal sealed class Picture
{
    public static int FitW = 1440, FitH = 1000;
    private const int ZoomMax = 3200, Keep = 4;
    private static readonly LinkedList<Picture> Cache = new LinkedList<Picture>();

    public string Path;
    public ImageSource Image;
    public int W, H;
    public long Size;
    public bool Whole = true, Vector, Clear;
    private DateTime _changed;

    public static Picture Get(string path)
    {
        var f = new FileInfo(path);
        lock (Cache)
        {
            var hit = Cache.FirstOrDefault(p => p.Path == path && p.Size == f.Length && p._changed == f.LastWriteTimeUtc);
            if (hit != null) { Cache.Remove(hit); Cache.AddLast(hit); return hit; }
        }
        var pic = Decode(path, FitW, FitH);
        pic.Path = path; pic.Size = f.Length; pic._changed = f.LastWriteTimeUtc;
        lock (Cache) { Cache.AddLast(pic); while (Cache.Count > Keep) Cache.RemoveFirst(); }
        return pic;
    }

    public static void Preload(string[] paths, string current) => Task.Run(() =>
    {
        foreach (string p in paths)
            try { if (Formats.IsPicture(p) && File.Exists(p) && new FileInfo(p).Length < 10 << 20) Get(p); }
            catch (Exception) { } // it will say why when it is opened
    });

    public static void Forget() { lock (Cache) Cache.Clear(); }

    public static Picture Large(string path) => Decode(path, ZoomMax, ZoomMax);

    private static Picture Decode(string path, int maxW, int maxH)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".svg" or ".svgz") return Svg.Load(path);
        if (ext is ".psd" or ".psb") return Psd.Load(path, maxW, maxH);
        using var f = Formats.Share(path);
        var d = BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        BitmapFrame frame = d.Frames[0];
        if (ext == ".ico" || ext == ".cur")
        {
            frame = d.Frames.OrderByDescending(x => x.PixelWidth).ThenByDescending(x => x.Format.BitsPerPixel).First(); // the biggest one inside
            var icon = new CachedBitmap(frame, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); icon.Freeze();
            return new Picture { Image = icon, W = icon.PixelWidth, H = icon.PixelHeight, Clear = true };
        }
        int w = frame.PixelWidth, h = frame.PixelHeight, turn = Turn(frame, ext);
        bool side = turn is 90 or 270;
        double k = Math.Min(1, side ? Math.Min((double)maxW / h, (double)maxH / w) : Math.Min((double)maxW / w, (double)maxH / h));
        bool clear = frame.Format.ToString() is string n && (n.Contains("a") && n.IndexOf("bgra", StringComparison.OrdinalIgnoreCase) >= 0 || n.StartsWith("Indexed") || n.Contains("Rgba") || n.Contains("Prgba"));

        f.Position = 0;
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (k < 1) { if (w * k > h * k) b.DecodePixelWidth = (int)Math.Round(w * k); else b.DecodePixelHeight = (int)Math.Round(h * k); }
        b.Rotation = turn == 90 ? Rotation.Rotate90 : turn == 180 ? Rotation.Rotate180 : turn == 270 ? Rotation.Rotate270 : Rotation.Rotate0;
        b.StreamSource = f;
        b.EndInit(); b.Freeze();
        return new Picture { Image = b, W = side ? h : w, H = side ? w : h, Whole = k >= 1, Clear = clear };
    }

    /// <summary>Phones save photos sideways with a note saying which way is up.</summary>
    private static int Turn(BitmapFrame frame, string ext)
    {
        if (ext is ".heic" or ".heif" or ".avif" or ".png" or ".gif" or ".bmp") return 0; // the first three are already turned by Windows
        try
        {
            object o = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation");
            return o is ushort v ? v is 6 or 5 ? 90 : v is 3 or 4 ? 180 : v is 8 or 7 ? 270 : 0 : 0;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or InvalidOperationException) { return 0; }
    }

    public static void WarmUp() => Task.Run(() =>
    {
        try
        {
            var e = new JpegBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, new byte[192], 24)));
            using var m = new MemoryStream(); e.Save(m); m.Position = 0;
            var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = m; b.EndInit();
        }
        catch (Exception) { }
    });
}

/// <summary>Shows a picture. The window takes its shape, so there are no empty sides.</summary>
internal class PictureView : View
{
    private static readonly Brush Check = Checks();
    protected ImageSource Image;
    private readonly Picture _pic;
    private double _zoom, _x, _y; // zoom 0 means fit
    private Point _grab;
    private bool _pan, _asked, _gone;

    public PictureView(Picture p)
    {
        _pic = p; Image = p.Image; Hug = true;
        Wanted = new Size(p.W / Theme.Dpi, p.H / Theme.Dpi);
        Meta = p.W + " x " + p.H + "  " + Theme.Bytes(p.Size);
        Keys = new[] { "wheel", "zoom", "0", "fit" };
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    private double Fit => Math.Min(Math.Min(ActualWidth / _pic.W, ActualHeight / _pic.H), 1 / Theme.Dpi);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Back, null, new Rect(RenderSize));
        double k = _zoom > 0 ? _zoom : Fit, w = _pic.W * k, h = _pic.H * k;
        Keep(w, h);
        var r = new Rect(Theme.Snap((ActualWidth - w) / 2 + _x), Theme.Snap((ActualHeight - h) / 2 + _y), w, h);
        if (_pic.Clear) { var see = Rect.Intersect(r, new Rect(RenderSize)); if (!see.IsEmpty) dc.DrawRectangle(Check, null, see); }
        dc.DrawImage(Image, r);
    }

    private void Keep(double w, double h)
    {
        double mx = Math.Max(0, (w - ActualWidth) / 2), my = Math.Max(0, (h - ActualHeight) / 2);
        _x = Math.Max(-mx, Math.Min(mx, _x)); _y = Math.Max(-my, Math.Min(my, _y));
    }

    private void ZoomTo(double k, Point at)
    {
        double old = _zoom > 0 ? _zoom : Fit, one = 1 / Theme.Dpi;
        k = Math.Max(Math.Min(Fit, one) * .5, Math.Min(one * 16, k));
        double cx = at.X - ActualWidth / 2, cy = at.Y - ActualHeight / 2;
        _x = cx - (cx - _x) * k / old; _y = cy - (cy - _y) * k / old; _zoom = k;
        Keys = new[] { Math.Round(k * Theme.Dpi * 100) + "%", "zoom", "0", "fit" }; Changed();
        if (!_pic.Whole && !_asked && k > Fit * 1.1) Sharpen();
        InvalidateVisual();
    }

    private void Sharpen()
    {
        _asked = true;
        Task.Run(() => Picture.Large(_pic.Path)).ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) Dispatcher.BeginInvoke(new Action(() => { if (_gone) return; Image = t.Result.Image; InvalidateVisual(); })); });
    }

    private void Reset() { _zoom = _x = _y = 0; Keys = new[] { "wheel", "zoom", "0", "fit" }; Changed(); InvalidateVisual(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e) => ZoomTo((_zoom > 0 ? _zoom : Fit) * Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { if (_zoom > 0) Reset(); else ZoomTo(1 / Theme.Dpi, e.GetPosition(this)); return; }
        if (_zoom <= 0) return;
        _pan = true; _grab = e.GetPosition(this); CaptureMouse(); Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_pan) return;
        Point p = e.GetPosition(this);
        _x += p.X - _grab.X; _y += p.Y - _grab.Y; _grab = p; InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (_pan) { _pan = false; ReleaseMouseCapture(); Cursor = null; } }

    public override bool Press(Key key, ModifierKeys mod)
    {
        var mid = new Point(ActualWidth / 2, ActualHeight / 2);
        if (key is Key.OemPlus or Key.Add) ZoomTo((_zoom > 0 ? _zoom : Fit) * 1.25, mid);
        else if (key is Key.OemMinus or Key.Subtract) ZoomTo((_zoom > 0 ? _zoom : Fit) / 1.25, mid);
        else if (key is Key.D0 or Key.NumPad0) Reset();
        else if (key is Key.D1 or Key.NumPad1) ZoomTo(1 / Theme.Dpi, mid);
        else return false;
        return true;
    }

    public override void Close() { _gone = true; Image = null; }

    private static Brush Checks()
    {
        int a = Theme.Light ? 0xE3DFD7 : 0x202028, b = Theme.Light ? 0xF4F1EC : 0x2A2A33;
        var px = new int[256];
        for (int i = 0; i < 256; i++) px[i] = unchecked((int)0xFF000000) | ((i / 16 / 8 + i % 16 / 8) % 2 == 0 ? a : b);
        var t = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgr32, null, px, 64);
        var brush = new ImageBrush(t) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 16, 16) };
        brush.Freeze(); return brush;
    }
}

/// <summary>Plays a GIF by drawing each frame over the last one. One frame is in memory at a time.</summary>
internal sealed class GifView : PictureView
{
    private readonly FileStream _file;
    private readonly BitmapDecoder _gif;
    private readonly WriteableBitmap _page;
    private readonly DispatcherTimer _clock = new DispatcherTimer(DispatcherPriority.Render);
    private readonly byte[] _canvas, _before;
    private readonly int _w, _h;
    private int _i;
    private Int32Rect _last;
    private int _undo;

    public static Func<View> Load(string path)
    {
        using (var f = Formats.Share(path))
        {
            var d = BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (d.Frames.Count < 2) { var p = Picture.Get(path); return () => new PictureView(p); }
        }
        return () => new GifView(path);
    }

    private GifView(string path) : this(path, Formats.Share(path)) { }
    private GifView(string path, FileStream f) : this(path, f, BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None)) { }
    private GifView(string path, FileStream f, BitmapDecoder d) : base(new Picture { Path = path, Size = f.Length, W = Read(d.Metadata, "/logscrdesc/Width", d.Frames[0].PixelWidth), H = Read(d.Metadata, "/logscrdesc/Height", d.Frames[0].PixelHeight), Clear = true })
    {
        _file = f; _gif = d;
        _w = Read(d.Metadata, "/logscrdesc/Width", d.Frames[0].PixelWidth); _h = Read(d.Metadata, "/logscrdesc/Height", d.Frames[0].PixelHeight);
        _canvas = new byte[_w * _h * 4]; _before = new byte[_canvas.Length];
        _page = new WriteableBitmap(_w, _h, 96, 96, PixelFormats.Bgra32, null); Image = _page;
        Meta += "  " + Theme.Count(d.Frames.Count, "frame");
        _clock.Tick += (_, _) => Next();
        Next(); _clock.Start();
    }

    private static int Read(ImageMetadata m, string q, int other)
    {
        try { object o = (m as BitmapMetadata)?.GetQuery(q); return o == null ? other : Convert.ToInt32(o); } catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or IOException) { return other; }
    }

    private void Next()
    {
        BitmapFrame f = _gif.Frames[_i]; var m = f.Metadata as BitmapMetadata;
        if (_i == 0) Array.Clear(_canvas, 0, _canvas.Length);
        else if (_undo == 2) for (int y = _last.Y; y < _last.Y + _last.Height; y++) Array.Clear(_canvas, (y * _w + _last.X) * 4, _last.Width * 4);
        else if (_undo == 3) Buffer.BlockCopy(_before, 0, _canvas, 0, _canvas.Length);

        int left = Read(m, "/imgdesc/Left", 0), top = Read(m, "/imgdesc/Top", 0), wait = Read(m, "/grctlext/Delay", 10);
        _undo = Read(m, "/grctlext/Disposal", 0);
        if (_undo == 3) Buffer.BlockCopy(_canvas, 0, _before, 0, _canvas.Length);
        var px = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
        int fw = px.PixelWidth, fh = px.PixelHeight; var src = new byte[fw * fh * 4]; px.CopyPixels(src, fw * 4, 0);
        for (int y = 0; y < fh && y + top < _h; y++)
            for (int x = 0; x < fw && x + left < _w; x++)
            {
                int s = (y * fw + x) * 4; if (src[s + 3] == 0) continue;
                int t = ((y + top) * _w + x + left) * 4;
                _canvas[t] = src[s]; _canvas[t + 1] = src[s + 1]; _canvas[t + 2] = src[s + 2]; _canvas[t + 3] = 255;
            }
        _last = new Int32Rect(left, top, Math.Max(0, Math.Min(fw, _w - left)), Math.Max(0, Math.Min(fh, _h - top)));
        _page.WritePixels(new Int32Rect(0, 0, _w, _h), _canvas, _w * 4, 0);
        _i = (_i + 1) % _gif.Frames.Count;
        _clock.Interval = TimeSpan.FromMilliseconds(wait < 2 ? 100 : wait * 10); // browsers also read "no delay" as a tenth of a second
    }

    public override void Close() { _clock.Stop(); base.Close(); _file.Dispose(); }
}

/// <summary>Reads the flattened picture that Photoshop stores at the end of a PSD.</summary>
internal static class Psd
{
    public static Picture Load(string path, int maxW, int maxH)
    {
        using var f = Formats.Share(path);
        using var r = new BinaryReader(new BufferedStream(f, 1 << 16));
        if (I32(r) != 0x38425053) throw new Sorry("This is not a Photoshop file.");
        bool big = I16(r) == 2; r.BaseStream.Seek(6, SeekOrigin.Current);
        int channels = I16(r), h = I32(r), w = I32(r), depth = I16(r), mode = I16(r);
        if (depth is not (8 or 16) || mode is not (1 or 2 or 3 or 4)) throw new Sorry("This Photoshop colour mode has no preview yet.");
        byte[] palette = r.ReadBytes(I32(r));
        r.BaseStream.Seek(I32(r), SeekOrigin.Current);
        long layers = big ? ((long)I32(r) << 32) | (uint)I32(r) : (uint)I32(r);
        r.BaseStream.Seek(layers, SeekOrigin.Current);
        int packed = I16(r);
        if (packed > 1) throw new Sorry("This Photoshop file is packed in a way Peekie cannot read.");

        int use = Math.Min(channels, mode == 3 ? 3 : mode == 4 ? 4 : 1), deep = depth / 8;
        int[] len = null;
        if (packed == 1) { len = new int[channels * h]; for (int i = 0; i < len.Length; i++) len[i] = big ? I32(r) : (ushort)I16(r); }

        // Shrink while reading: each dot is the average of a small square, so a huge file needs little memory.
        int step = Math.Max(1, (int)Math.Ceiling(Math.Max((double)w / maxW, (double)h / maxH)));
        int ow = (w + step - 1) / step, oh = (h + step - 1) / step;
        var sum = new int[ow * oh * use]; var row = new byte[w * deep];
        for (int c = 0; c < use; c++)
            for (int y = 0; y < h; y++)
            {
                if (packed == 1) Unpack(r.ReadBytes(len[c * h + y]), row); else if (r.Read(row, 0, row.Length) == 0) break;
                int at = (y / step * ow) * use + c;
                if (step == 1 && deep == 1) for (int x = 0; x < w; x++) sum[at + x * use] = row[x];
                else for (int x = 0; x < w; x++) sum[at + x / step * use] += row[x * deep];
            }

        var px = new byte[ow * oh * 4];
        for (int y = 0, i = 0; y < oh; y++)
            for (int x = 0; x < ow; x++, i++)
            {
                int n = Math.Min(step, w - x * step) * Math.Min(step, h - y * step), s = i * use, d = i * 4;
                int a = sum[s] / n, g = use > 1 ? sum[s + 1] / n : a, b = use > 2 ? sum[s + 2] / n : a;
                if (mode == 2 && palette.Length >= 768) { int q = a; a = palette[q]; g = palette[q + 256]; b = palette[q + 512]; }
                if (mode == 4) { int k = use > 3 ? sum[s + 3] / n : 255; a = a * k / 255; g = g * k / 255; b = b * k / 255; } // stored inverted, so this is already light
                px[d] = (byte)b; px[d + 1] = (byte)g; px[d + 2] = (byte)a; px[d + 3] = 255;
            }
        var img = BitmapSource.Create(ow, oh, 96, 96, PixelFormats.Bgr32, null, px, ow * 4); img.Freeze();
        return new Picture { Image = img, W = w, H = h, Whole = step == 1 };
    }

    private static void Unpack(byte[] p, byte[] row)
    {
        for (int i = 0, o = 0; i < p.Length && o < row.Length;)
        {
            int n = (sbyte)p[i++];
            if (n >= 0) for (int k = 0; k <= n && i < p.Length && o < row.Length; k++) row[o++] = p[i++];
            else if (n != -128 && i < p.Length) { byte v = p[i++]; for (int k = 0; k <= -n && o < row.Length; k++) row[o++] = v; }
        }
    }

    private static int I32(BinaryReader r) { byte[] b = r.ReadBytes(4); if (b.Length < 4) throw new EndOfStreamException(); return b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]; }
    private static short I16(BinaryReader r) { byte[] b = r.ReadBytes(2); if (b.Length < 2) throw new EndOfStreamException(); return (short)(b[0] << 8 | b[1]); }
}
