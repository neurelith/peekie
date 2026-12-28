using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage.Streams;
using Size = System.Windows.Size;
using Rect = System.Windows.Rect;
using Point = System.Windows.Point;

namespace Peekie;

/// <summary>PDF pages in one long strip, drawn by the PDF reader inside Windows. Only the pages near you are kept.</summary>
internal sealed class PdfView : Scroller
{
    private const double Gap = 14;
    private readonly PdfDocument _pdf;
    private readonly IRandomAccessStream _stream;
    private readonly Size[] _size;
    private readonly bool[] _known;
    private readonly double[] _top;
    private readonly Dictionary<int, BitmapSource> _done = new Dictionary<int, BitmapSource>();
    private readonly long _bytes;
    private double _zoom = 1, _drawnAt;
    private bool _busy, _gone;

    protected override double Step => 32;

    public static Func<View> Load(string path)
    {
        IRandomAccessStream s = Open(path);
        try
        {
            PdfDocument pdf = Done(PdfDocument.LoadFromStreamAsync(s)).GetAwaiter().GetResult();
            Size first; using (var p = pdf.GetPage(0)) first = new Size(p.Size.Width, p.Size.Height);
            long size = new FileInfo(path).Length;
            return () => new PdfView(pdf, s, size, first);
        }
        catch { Marshal.ReleaseComObject(s); throw; }
    }

    // Windows' PDF reader wants its own kind of stream. These three calls make one, without any extra library.
    [DllImport("shlwapi", CharSet = CharSet.Unicode, PreserveSig = false)] private static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IntPtr template, out IStream s);
    [DllImport("ole32", PreserveSig = false)] private static extern void CreateStreamOnHGlobal(IntPtr mem, bool release, out IStream s);
    [DllImport("shcore", PreserveSig = false)] private static extern void CreateRandomAccessStreamOverStream(IStream s, int options, [In] ref Guid iid, [MarshalAs(UnmanagedType.IInspectable)] out object o);

    private static Task<T> Done<T>(IAsyncOperation<T> op)
    {
        var t = new TaskCompletionSource<T>();
        op.Completed = (o, s) => { if (s == AsyncStatus.Completed) t.SetResult(o.GetResults()); else t.SetException(o.ErrorCode ?? new OperationCanceledException()); };
        return t.Task;
    }
    private static Task Done(IAsyncAction op)
    {
        var t = new TaskCompletionSource<bool>();
        op.Completed = (o, s) => { if (s == AsyncStatus.Completed) t.SetResult(true); else t.SetException(o.ErrorCode ?? new OperationCanceledException()); };
        return t.Task;
    }

    private static IRandomAccessStream Over(IStream s) { Guid iid = typeof(IRandomAccessStream).GUID; CreateRandomAccessStreamOverStream(s, 0, ref iid, out object o); return (IRandomAccessStream)o; }
    private static IRandomAccessStream Open(string path) { SHCreateStreamOnFileEx(path, 0x40, 0, false, IntPtr.Zero, out IStream s); return Over(s); } // 0x40: others may still write to it

    private PdfView(PdfDocument pdf, IRandomAccessStream s, long bytes, Size first)
    {
        _pdf = pdf; _stream = s; _bytes = bytes;
        int n = (int)pdf.PageCount;
        _size = Enumerable.Repeat(first, n).ToArray(); _known = new bool[n]; _known[0] = true; _top = new double[n + 1];
        double k = Math.Min(1.35, 900 / Math.Max(1, first.Height));
        Wanted = new Size(Math.Max(700, first.Width * k + 60), first.Height * k + Gap * 2);
        Tell(0);
    }

    private double Scale => Math.Max(.05, Math.Min((Wide - 48) / _size.Max(p => p.Width), 1.6)) * _zoom;

    private void Tell(int page)
    {
        Meta = (_size.Length > 1 ? "page " + (page + 1) + " of " + _size.Length : "1 page") + "  " + Theme.Bytes(_bytes);
        Keys = new[] { "ctrl wheel", "zoom", "pgdn", "page" };
    }

    protected override void Reflow()
    {
        double y = Gap, k = Scale;
        for (int i = 0; i < _size.Length; i++) { _top[i] = y; y += _size[i].Height * k + Gap; }
        _top[_size.Length] = y; FullH = y; FullW = _size.Max(p => p.Width) * k + 48;
    }

    private int PageAt(double y) { int i = Array.BinarySearch(_top, 0, _size.Length, y); return Math.Max(0, i >= 0 ? i : ~i - 1); }

    protected override void Draw(DrawingContext dc)
    {
        double k = Scale; int a = PageAt(Y), b = Math.Min(_size.Length - 1, PageAt(Y + High));
        for (int i = a; i <= b; i++)
        {
            double w = _size[i].Width * k; var r = new Rect(Theme.Snap(Math.Max(24, (Wide - w) / 2) - X), Theme.Snap(_top[i] - Y), w, _size[i].Height * k);
            dc.DrawRectangle(Brushes.White, null, r);
            if (_done.TryGetValue(i, out var img)) dc.DrawImage(img, r);
        }
        int now = PageAt(Y + High / 2); string was = Meta; Tell(now); if (was != Meta) Dispatcher.BeginInvoke(Changed);
        Want(a, b, k);
    }

    private async void Want(int a, int b, double k)
    {
        if (_busy || _gone) return;
        if (Math.Abs(_drawnAt - k) > .001) { _drawnAt = k; _stale.UnionWith(_done.Keys); }
        int page = Enumerable.Range(a, b - a + 1).Concat(new[] { b + 1 }).Where(i => i < _size.Length && (!_done.ContainsKey(i) || _stale.Contains(i))).DefaultIfEmpty(-1).First();
        if (page < 0) return;
        _busy = true;
        try
        {
            using var p = _pdf.GetPage((uint)page);
            if (!_known[page]) { _known[page] = true; var real = new Size(p.Size.Width, p.Size.Height); if (real != _size[page]) { _size[page] = real; Reflow(); } }
            CreateStreamOnHGlobal(IntPtr.Zero, true, out IStream mem); IRandomAccessStream ras = Over(mem);
            double dots = Math.Min(k * Theme.Dpi, 4000 / Math.Max(p.Size.Width, p.Size.Height));
            await Done(p.RenderToStreamAsync(ras, new PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, p.Size.Width * dots), DestinationHeight = (uint)Math.Max(1, p.Size.Height * dots), BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.BmpEncoderId }));
            if (_gone) return;
            mem.Stat(out var stat, 1); var raw = new byte[stat.cbSize]; mem.Seek(0, 0, IntPtr.Zero); mem.Read(raw, raw.Length, IntPtr.Zero);
            Marshal.ReleaseComObject(ras); Marshal.ReleaseComObject(mem);
            var img = new BitmapImage(); img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.StreamSource = new MemoryStream(raw); img.EndInit(); img.Freeze();
            _done[page] = img; _stale.Remove(page);
            foreach (int far in _done.Keys.Where(i => i < a - 1 || i > b + 2).ToList()) _done.Remove(far);
        }
        catch (Exception) when (_gone) { } // closed while a page was being drawn
        finally { _busy = false; if (_gone) Free(); }
        if (!_gone) InvalidateVisual();
    }
    private readonly HashSet<int> _stale = new HashSet<int>();

    private void Zoom(double by)
    {
        double at = (Y + High / 2) / Math.Max(1, FullH), mid = (X + Wide / 2) / Math.Max(1, FullW);
        _zoom = by == 0 ? 1 : Math.Max(.4, Math.Min(4, _zoom * by));
        Reflow(); ScrollTo(mid * FullW - Wide / 2, at * FullH - High / 2);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e) { if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15); else base.OnMouseWheel(e); }

    public override bool Press(Key key, ModifierKeys mod)
    {
        switch (key)
        {
            case Key.PageDown: ScrollTo(X, _top[Math.Min(_size.Length - 1, PageAt(Y + Gap + 1) + 1)] - Gap); return true;
            case Key.PageUp: ScrollTo(X, _top[Math.Max(0, PageAt(Y + Gap - 1) - (Y > _top[PageAt(Y + Gap - 1)] ? 0 : 1))] - Gap); return true;
            case Key.OemPlus: case Key.Add: Zoom(1.2); return true;
            case Key.OemMinus: case Key.Subtract: Zoom(1 / 1.2); return true;
            case Key.D0: case Key.NumPad0: Zoom(0); return true;
        }
        return base.Press(key, mod);
    }

    private void Free() => Marshal.ReleaseComObject(_stream);
    public override void Close() { _gone = true; _done.Clear(); if (!_busy) Free(); }
}
