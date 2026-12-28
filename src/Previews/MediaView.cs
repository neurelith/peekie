using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Peekie;

/// <summary>Video and music. The one place where the graphics chip is used, if there is one.</summary>
internal sealed class MediaView : View
{
    private const double Bar = 46;
    private readonly MediaElement _m = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Volume = .85 };
    private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly bool _sound;
    private readonly string _size, _name;
    private bool _playing = true, _drag, _gone;
    private string _problem;

    public static Func<View> Load(string path, bool sound) { using (Formats.Share(path)) { } return () => new MediaView(path, sound); }

    private MediaView(string path, bool sound)
    {
        _sound = sound; _size = Theme.Bytes(new FileInfo(path).Length); _name = Path.GetFileNameWithoutExtension(path); Meta = _size;
        if (!sound) RenderOptions.ProcessRenderMode = RenderMode.Default;
        Wanted = sound ? new Size(640, 220) : Shape(path);
        Keys = new[] { "k", "pause", "m", "mute" };
        Children.Add(_m);
        _m.MediaOpened += (_, _) =>
        {
            if (_gone) return;
            if (!_sound && _m.NaturalVideoWidth > 0 && Math.Abs(_shape - (double)_m.NaturalVideoWidth / _m.NaturalVideoHeight) > .02) { Wanted = Fit(_m.NaturalVideoWidth, _m.NaturalVideoHeight); Resized(); }
            if (!_sound && _m.NaturalVideoWidth > 0) Meta = _m.NaturalVideoWidth + " x " + _m.NaturalVideoHeight + "  " + _size;
            Changed(); InvalidateVisual();
        };
        _m.MediaEnded += (_, _) => { _m.Position = TimeSpan.Zero; _m.Play(); };
        _m.MediaFailed += (_, e) => { _problem = "Windows cannot play this one. Press enter to open it in another app."; _clock.Stop(); InvalidateVisual(); };
        _clock.Tick += (_, _) => InvalidateVisual();
        _m.Source = new Uri(path); _m.Play(); _clock.Start();
    }

    [StructLayout(LayoutKind.Sequential)] private struct KEY { public Guid set; public int id; }
    [StructLayout(LayoutKind.Sequential)] private struct VALUE { public short type, a, b, c; public uint number; public IntPtr rest; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore { void Count(out int n); void At(int i, out KEY k); [PreserveSig] int GetValue([In] ref KEY k, out VALUE v); }
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bind, int flags, [In] ref Guid iid, out IPropertyStore store);

    /// <summary>Asks Windows for the shape of the video first, so a tall phone video does not open in a wide window and then jump.</summary>
    private Size Shape(string path)
    {
        Guid iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var s) != 0) return Fit(16, 9);
        uint Read(int id) { var k = new KEY { set = new Guid("64440491-4C8B-11D1-8B70-080036B11A03"), id = id }; return s.GetValue(ref k, out VALUE v) == 0 && v.type == 19 ? v.number : 0; }
        uint w = Read(3), h = Read(4), turn = Read(42);
        Marshal.ReleaseComObject(s);
        return w == 0 || h == 0 ? Fit(16, 9) : turn is 90 or 270 ? Fit(h, w) : Fit(w, h);
    }
    private Size Fit(double w, double h) { _shape = w / h; double k = Math.Min(1040 / w, 700 / h); return new Size(Math.Max(480, w * k), h * k + Bar); }
    private double _shape;

    private double Total => _m.NaturalDuration.HasTimeSpan ? _m.NaturalDuration.TimeSpan.TotalSeconds : 0;
    private static string Time(double s) { var t = TimeSpan.FromSeconds(s); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }

    protected override Size MeasureOverride(Size s) { _m.Measure(new Size(s.Width, Math.Max(0, s.Height - Bar))); return base.MeasureOverride(s); }
    protected override Size ArrangeOverride(Size s) { _m.Arrange(_sound ? new Rect(0, 0, 0, 0) : new Rect(0, 0, s.Width, Math.Max(0, s.Height - Bar))); return s; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, y = h - Bar, now = _m.Position.TotalSeconds, all = Total;
        dc.DrawRectangle(Theme.Back, null, new Rect(RenderSize));
        if (_problem != null || _sound)
        {
            var n = Theme.Write(_problem ?? Time(now), _problem != null ? Theme.Sans : Theme.Heavy, _problem != null ? 14 : 56, Theme.Text);
            dc.DrawText(n, new Point(_problem != null ? (w - n.Width) / 2 : 24, _problem != null ? y / 2 - 10 : y - 78));
            if (_problem == null) dc.DrawText(Theme.Write(_name, Theme.Sans, 14, Theme.Dim, w - 48), new Point(26, 22));
        }
        if (_problem != null) return;
        // the whole song or film is one line, and you can grab it anywhere
        Theme.Box(dc, Theme.Line, 24, y + 14, w - 48, 6);
        if (all > 0) { Theme.Box(dc, Theme.Accent, 24, y + 14, Math.Max(2, (w - 48) * Math.Min(1, now / all)), 6); }
        dc.DrawText(Theme.Write(_playing ? "playing" : "paused", Theme.Bold, 12, Theme.Text), new Point(24, y + 25));
        var t = Theme.Write(Time(now) + " / " + Time(all) + (_m.IsMuted ? "   muted" : "   volume " + Math.Round(_m.Volume * 100)), Theme.Mono, 12, Theme.Dim);
        dc.DrawText(t, new Point(w - 24 - t.Width, y + 25));
    }

    private void Toggle() { _playing = !_playing; if (_playing) { _m.Play(); _clock.Start(); } else { _m.Pause(); _clock.Stop(); } Keys = new[] { "k", _playing ? "pause" : "play", "m", _m.IsMuted ? "sound" : "mute" }; Changed(); InvalidateVisual(); }
    private void Seek(double x) { if (Total > 0) { _m.Position = TimeSpan.FromSeconds(Math.Max(0, Math.Min(1, (x - 24) / (ActualWidth - 48))) * Total); InvalidateVisual(); } }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        if (p.Y > ActualHeight - Bar && p.Y < ActualHeight - Bar + 26) { _drag = true; CaptureMouse(); Seek(p.X); } else Toggle();
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drag) Seek(e.GetPosition(this).X); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (_drag) { _drag = false; ReleaseMouseCapture(); } }
    protected override void OnMouseWheel(MouseWheelEventArgs e) { _m.IsMuted = false; _m.Volume = Math.Max(0, Math.Min(1, _m.Volume + e.Delta / 120.0 * .05)); InvalidateVisual(); }

    public override bool Press(Key key, ModifierKeys mod)
    {
        if (key == Key.K) Toggle();
        else if (key == Key.M) { _m.IsMuted = !_m.IsMuted; Keys = new[] { "k", _playing ? "pause" : "play", "m", _m.IsMuted ? "sound" : "mute" }; Changed(); InvalidateVisual(); }
        else if (key is Key.J or Key.L) { _m.Position += TimeSpan.FromSeconds(key == Key.L ? 10 : -10); InvalidateVisual(); }
        else return false;
        return true;
    }

    public override void Close() { _gone = true; _clock.Stop(); _m.Stop(); _m.Close(); Children.Clear(); RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; }
}
