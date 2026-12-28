using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Peekie;

/// <summary>The preview window. Started hidden, shown when the listener sends a file, gone after three idle minutes.</summary>
internal sealed class Viewer : Window
{
    private readonly TextBlock _title = Label(Theme.Heavy, 15, Theme.Text), _meta = Label(Theme.Mono, 12, Theme.Dim);
    private readonly Grid _stage = new Grid();
    private readonly Footer _footer = new Footer();
    private readonly DispatcherTimer _rest = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };

    private IntPtr _hwnd;
    private View _view;
    private string _path;
    private List<string> _files = new List<string>();
    private string _folder;
    private int _at = -1, _turn, _restTicks;
    private bool _moved, _fresh, _rehearsing;
    private IntPtr _from;

    [DllImport("shcore")] private static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

    public static int Run(string path)
    {
        // Windows remembers which parts of Peekie were needed last time and prepares them on a second core.
        string notes = Path.Combine(Path.GetTempPath(), "Peekie");
        Directory.CreateDirectory(notes);
        System.Runtime.ProfileOptimization.SetProfileRoot(notes); System.Runtime.ProfileOptimization.StartProfile("view");

        // Drawing in software starts twice as fast and uses less than half the memory.
        // The graphics chip is only woken for video.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var v = new Viewer();
        app.Exit += (_, _) => v.Tell(IntPtr.Zero, v._fresh);
        app.DispatcherUnhandledException += (_, e) => e.Handled = v.Survive(e.Exception);
        v._hwnd = new WindowInteropHelper(v).EnsureHandle();
        if (path != null) v.Open(Path.GetFullPath(path), IntPtr.Zero); else v._rest.Start();
        v.Tell(v._hwnd);
        v.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(v.Rehearse));
        return app.Run();
    }

    private Viewer()
    {
        Title = "Peekie"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; ShowInTaskbar = false; Topmost = true;
        MinWidth = 460; MinHeight = 280; Width = 960; Height = 720; Background = Theme.Back; UseLayoutRounding = true; WindowStartupLocation = WindowStartupLocation.Manual;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false });

        var bar = new DockPanel { Background = Theme.Back, Height = 44, LastChildFill = true };
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { _moved = true; DragMove(); } };
        var close = Button("close", Rest); var open = Button("open", OpenOutside); var copy = Button("copy path", CopyPath);
        foreach (var b in new[] { close, open, copy }) { DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b); }
        _title.TextTrimming = TextTrimming.CharacterEllipsis; _meta.Margin = new Thickness(12, 2, 0, 0);
        _meta.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new Grid { Margin = new Thickness(16, 0, 12, 0) };
        row.SizeChanged += (_, _) => _title.MaxWidth = row.ActualWidth; // a tight window gives up the details before the name
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_meta, 1); row.Children.Add(_title); row.Children.Add(_meta);
        bar.Children.Add(row);

        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); page.RowDefinitions.Add(new RowDefinition()); page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_stage, 1); Grid.SetRow(_footer, 2);
        page.Children.Add(bar); page.Children.Add(_stage); page.Children.Add(_footer);
        Content = new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(1), Child = page };
        _footer.Jump = i => { if (i >= 0 && i < _files.Count) Open(_files[i], _from); };
        _footer.Act = OnFooterAction;
        _rest.Tick += (_, _) => Idle();
    }

    private static TextBlock Label(Typeface f, double size, Brush c) => new TextBlock { FontFamily = f.FontFamily, FontWeight = f.Weight, FontSize = size, Foreground = c, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Button(string text, Action act)
    {
        var b = Label(Theme.Bold, 13, Theme.Text);
        b.Text = text; b.Padding = new Thickness(14, 13, 14, 13); b.Background = Theme.Back; b.VerticalAlignment = VerticalAlignment.Stretch;
        b.Cursor = Cursors.Hand;
        b.MouseEnter += (_, _) => { b.Background = Theme.Accent; b.Foreground = Theme.OnAccent; };
        b.MouseLeave += (_, _) => { b.Background = Theme.Back; b.Foreground = Theme.Text; };
        b.MouseLeftButtonDown += (_, e) => { e.Handled = true; act(); };
        AutomationProperties.SetName(b, text);
        return b;
    }

    // ---- talking to the listener ----

    private void Tell(IntPtr hwnd, bool another = false) => Native.PostMessageW(Native.FindWindowW(Listener.WindowClass, null), Native.MSG_VIEWER, hwnd, (IntPtr)(another ? 1 : 0));

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        src.AddHook(OnMessage);
        int dark = Theme.Light ? 0 : 1, square = 1, still = 1;
        Native.DwmSetWindowAttribute(src.Handle, 3, ref still, 4); // no fade: the file is simply there
        Native.DwmSetWindowAttribute(src.Handle, 20, ref dark, 4);
        Native.DwmSetWindowAttribute(src.Handle, 33, ref square, 4);
        Theme.Dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
    }

    protected override void OnDpiChanged(DpiScale a, DpiScale b) { base.OnDpiChanged(a, b); Theme.Dpi = b.PixelsPerDip; }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_COPYDATA:
                var d = (Native.COPYDATA)Marshal.PtrToStructure(l, typeof(Native.COPYDATA));
                string path = Marshal.PtrToStringUni(d.data, d.bytes / 2);
                Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => Open(path, d.id)));
                handled = true; return (IntPtr)1;
            case Native.MSG_HIDE: Rest(); handled = true; break;
            case Native.MSG_QUIT: Application.Current.Shutdown(); handled = true; break;
        }
        return IntPtr.Zero;
    }

    // ---- opening ----

    public void Open(string path, IntPtr from)
    {
        EndRehearsal();
        _rest.Stop();
        _path = path; _from = from;
        int turn = ++_turn;
        PictureSize(from);
        Task<Func<View>> load = Task.Run(() => Formats.Load(path));

        // Most files are ready before the eye notices. Slow ones get a note, and the window stays alive.
        bool ready = false;
        try { ready = load.Wait(160); } catch (AggregateException) { ready = true; }
        if (ready) Put(Finish(load, path));
        else
        {
            Put(new Note("reading " + Theme.Bytes(new FileInfo(path).Length)));
            load.ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => { if (turn == _turn && IsVisible) { Put(Finish(t, path)); Preload(); } })));
        }
        Siblings(path, turn);
        if (!IsVisible) { Show(); Activate(); }
        if (ready) Preload();
    }

    private static View Finish(Task<Func<View>> t, string path)
    {
        try { return t.Result(); }
        catch (Exception e) { return Formats.Unknown(path, (e as AggregateException)?.InnerException ?? e)(); }
    }

    private void Put(View v)
    {
        Clear();
        _view = v;
        v.Changed = Refresh; v.Resized = () => Place(v);
        _title.Text = Path.GetFileName(_path.TrimEnd('\\')) is { Length: > 0 } n ? n : _path;
        Title = _title.Text + " - Peekie";
        Refresh();
        if (v is not Note || !IsVisible) Place(v);
        _stage.Children.Add(v);
    }

    /// <summary>A damaged file can fail as late as when it is drawn. Show a note about that file and keep the window.</summary>
    private bool Survive(Exception e)
    {
        if (_view is null or FileView) return false;
        Put(Formats.Unknown(_path, e)());
        return true;
    }

    private void Refresh() { _meta.Text = _view.Meta; _footer.Set(_view.Keys, _at, _files.Count); }

    private void Clear() { _stage.Children.Clear(); _view?.Close(); _view = null; }

    private Native.RECT Work(IntPtr from, out double scale)
    {
        IntPtr mon = Native.MonitorFromWindow(IsVisible || from == IntPtr.Zero ? _hwnd : from, 2);
        var info = new Native.MONITORINFO { size = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
        Native.GetMonitorInfoW(mon, ref info);
        scale = GetDpiForMonitor(mon, 0, out uint x, out _) == 0 ? x / 96.0 : 1;
        return info.work;
    }

    /// <summary>Pictures are decoded at the size they will be shown, which is much less work than decoding all of them.</summary>
    private void PictureSize(IntPtr from) { var r = Work(from, out _); Picture.FitW = (int)((r.Right - r.Left) * .86); Picture.FitH = (int)((r.Bottom - r.Top) * .86); }

    private void Place(View v)
    {
        if (_moved && IsVisible) return; // it is where the user put it
        var r = Work(_from, out double k);
        double maxW = (r.Right - r.Left) / k * .86, maxH = (r.Bottom - r.Top) / k * .86, w = v.Wanted.Width, h = v.Wanted.Height;
        double frame = 44 + Footer.Tall + 2;
        if (v.Hug) { double fit = Math.Min(1, Math.Min((maxW - 2) / w, (maxH - frame) / h)); w *= fit; h *= fit; }
        w = Math.Round(Math.Min(maxW, Math.Max(v.Hug ? 480 : 620, w + 2)) * k); h = Math.Round(Math.Min(maxH, Math.Max(v.Hug ? 360 : 300, h + frame)) * k);
        double cx = (r.Left + r.Right) / 2.0, cy = (r.Top + r.Bottom) / 2.0;
        for (int i = 0; i < 2; i++) SetWindowPos(_hwnd, IntPtr.Zero, (int)(cx - w / 2), (int)(cy - h / 2), (int)w, (int)h, 0x14); // twice, in case the first move changed the display scale
    }

    private void Siblings(string path, int turn)
    {
        string folder = Path.GetDirectoryName(path);
        if (folder != null && folder == _folder && (_at = Find(path)) >= 0) { Refresh(); return; }
        _folder = folder; _files = new List<string>(); _at = -1; Refresh();
        if (folder == null) return;
        Task.Run(() =>
        {
            var list = new List<string>();
            try { foreach (var f in new DirectoryInfo(folder).EnumerateFileSystemInfos()) if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 || string.Equals(f.FullName, path, StringComparison.OrdinalIgnoreCase)) list.Add(f.FullName); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            list.Sort(Native.StrCmpLogicalW);
            Dispatcher.BeginInvoke(new Action(() => { if (turn != _turn || !IsVisible) return; _files = list; _at = Find(_path); Refresh(); Preload(); }));
        });
    }

    private int Find(string path) => _files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));

    private void Preload() { if (_at >= 0 && _view is PictureView && !Native.LowOnMemory()) Picture.Preload(new[] { _at + 1, _at - 1, _at + 2 }.Where(i => i >= 0 && i < _files.Count).Select(i => _files[i]).ToArray(), _path); }

    private void Next(int by) { if (_files.Count > 1 && _at >= 0) Open(_files[(_at + by + _files.Count) % _files.Count], _from); }

    // ---- closing and resting ----

    private void Rest()
    {
        if (!IsVisible || _rehearsing) return;
        _turn++; Hide(); Clear();
        _moved = false; _restTicks = 0;
        _rest.Stop(); _rest.Start();
    }

    private void Idle()
    {
        if (_restTicks++ == 0) { Picture.Forget(); _files.Clear(); _folder = null; Native.Trim(); if (Native.Private() > 90 << 20) { _fresh = true; Application.Current.Shutdown(); } } // Windows keeps what video and PDF took, so start clean
        else if (_restTicks >= 6) Application.Current.Shutdown();
    }

    /// <summary>Opens once behind the curtain, so the first real file does not pay for everything .NET prepares on first use.</summary>
    private void Rehearse()
    {
        if (IsVisible) return;
        _rehearsing = true; ShowActivated = false; Curtain(1);
        _path = "peekie.cs";
        Put(new TextView(new[] { "static int Peek(string path) => 1; // warm", "" }, Lang.For(".cs"), false, 1));
        Show();
        Picture.WarmUp();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(EndRehearsal));
    }

    private void EndRehearsal()
    {
        if (!_rehearsing) return;
        _rehearsing = false; Hide(); Clear(); Curtain(0); ShowActivated = true;
    }

    private void Curtain(int on) => Native.DwmSetWindowAttribute(_hwnd, 13, ref on, 4);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { e.Cancel = true; Rest(); }

    // ---- keys ----

    private void OnFooterAction(string id, bool alt)
    {
        switch (id)
        {
            case "close": Rest(); break;
            case "prev": Next(-1); break;
            case "next": Next(1); break;
            case "open": OpenOutside(); break;
            case "w": _view?.Press(Key.W, ModifierKeys.None); break;
            case "t": _view?.Press(Key.T, ModifierKeys.None); break;
            case "ctrl a": _view?.Press(Key.A, ModifierKeys.Control); break;
            case "tab": _view?.Press(Key.Tab, alt ? ModifierKeys.Shift : ModifierKeys.None); break;
            case "k": _view?.Press(Key.K, ModifierKeys.None); break;
            case "m": _view?.Press(Key.M, ModifierKeys.None); break;
            case "0": _view?.Press(Key.D0, ModifierKeys.None); break;
            case "pgdn": _view?.Press(alt ? Key.PageUp : Key.PageDown, ModifierKeys.None); break;
            case "zoom": _view?.Press(alt ? Key.Subtract : Key.Add, ModifierKeys.None); break;
        }
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { Next(-1); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { Next(1); e.Handled = true; }
        base.OnPreviewMouseDown(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ModifierKeys mod = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F4 && mod == ModifierKeys.Alt) return;
        e.Handled = true;
        if (key is Key.Space or Key.Escape) { if (!e.IsRepeat) Rest(); }
        else if (key == Key.Enter) OpenOutside();
        else if (key == Key.C && mod == ModifierKeys.Control) { if (_view?.Copy() is { Length: > 0 } s) ToClipboard(s, "copied"); else CopyPath(); }
        else if (_view != null && _view.Press(key, mod)) { }
        else if (key is Key.Left or Key.Up) Next(-1);
        else if (key is Key.Right or Key.Down) Next(1);
        else e.Handled = key is Key.LeftAlt or Key.RightAlt; // alone, Alt would swallow the next key
    }

    private void CopyPath() => ToClipboard(_path, "path copied");
    private void ToClipboard(string s, string say)
    {
        try { Clipboard.SetDataObject(s, true); } catch (COMException) { say = "the clipboard is busy, try again"; }
        _footer.Say(say);
    }

    private void OpenOutside()
    {
        try { Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true }); Rest(); }
        catch (System.ComponentModel.Win32Exception) { _footer.Say("no app on this PC opens this file"); }
    }
}

/// <summary>The bottom bar: where you are in the folder, and the keys drawn as clickable keys.</summary>
internal sealed class Footer : FrameworkElement
{
    public const double Tall = 38;
    public Action<int> Jump;
    public Action<string, bool> Act;
    private readonly List<(Rect Box, string Id)> _hits = new List<(Rect, string)>();
    private string[] _keys = new string[0];
    private int _at, _count, _hoverStrip = -1, _hoverHit = -1;
    private string _say;
    private Point? _mouse;
    private DispatcherTimer _quiet;

    public Footer() { Height = Tall; }
    public void Set(string[] keys, int at, int count) { _keys = keys; _at = at; _count = count; InvalidateVisual(); }

    public void Say(string s)
    {
        _say = s; InvalidateVisual();
        _quiet?.Stop();
        _quiet = new DispatcherTimer(TimeSpan.FromSeconds(1.6), DispatcherPriority.Background, (_, _) => { _quiet.Stop(); _say = null; InvalidateVisual(); }, Dispatcher);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        _hits.Clear();
        dc.DrawRectangle(Theme.Back, null, new Rect(0, 0, w, Tall));
        Theme.Box(dc, Theme.Line, 0, 3, w, 1);
        if (_at >= 0 && _count > 1)
        {
            // One step for every file. The lit one is yours.
            double step = w / _count, len = Math.Max(6, step);
            if (step >= 5) for (int i = 1; i < _count; i++) Theme.Box(dc, Theme.Line, i * step, 0, 1, 4);
            if (_hoverStrip >= 0 && _hoverStrip != _at) Theme.Box(dc, Theme.Dim, Math.Min(_hoverStrip * step, w - len), 0, len, 4);
            Theme.Box(dc, Theme.Accent, Math.Min(_at * step, w - len), 0, len, 4);
        }

        string place = _at >= 0 ? (_at + 1) + " / " + _count : "";
        var p = Theme.Write(place, Theme.Mono, 12, Theme.Text);
        dc.DrawText(p, new Point(w - p.Width - 16, 14));
        double end = w - p.Width - 32, x = 16;
        if (_say != null) { var s = Theme.Write(_say, Theme.Bold, 12.5, Theme.OnAccent); Theme.Box(dc, Theme.Accent, x, 11, s.Width + 16, 20); dc.DrawText(s, new Point(x + 8, 12)); return; }

        var all = new List<(string Key, string Label, string Id, double Gap)> { ("space", "close", "close", 20) };
        if (_count > 1) { all.Add(("←", "prev", "prev", 14)); all.Add(("→", "next", "next", 20)); }
        for (int i = 0; i + 1 < _keys.Length; i += 2) all.Add((_keys[i], _keys[i + 1], _keys[i + 1] == "zoom" ? "zoom" : _keys[i], 20));
        all.Add(("enter", "open", "open", 20));

        foreach (var item in all)
        {
            var k = Theme.Write(item.Key, Theme.Mono, 11.5, Theme.Text);
            var t = Theme.Write(item.Label, Theme.Sans, 12.5, Theme.Dim);
            double kw = Math.Max(22, k.Width + 14);
            if (x + kw + t.Width + 8 > end) break;
            var hit = new Rect(x - 3, 9, kw + 7 + t.Width + 6, Tall - 9);
            _hits.Add((hit, item.Id));
            bool hot = _mouse is Point mp && mp.Y >= 9 && hit.Contains(mp);
            if (hot)
            {
                Theme.Box(dc, Theme.Accent, x, 11, kw, 20);
                k = Theme.Write(item.Key, Theme.Mono, 11.5, Theme.OnAccent);
                t = Theme.Write(item.Label, Theme.Sans, 12.5, Theme.Text);
            }
            else
            {
                Theme.Box(dc, Theme.Line, x, 11, kw, 20);
                Theme.Box(dc, Theme.Soft, x + 1, 12, kw - 2, 16); // a key seen from the front: flat top, thicker foot
            }
            dc.DrawText(k, new Point(x + (kw - k.Width) / 2, 12.5));
            dc.DrawText(t, new Point(x + kw + 7, 12));
            x += kw + 7 + t.Width + item.Gap;
        }
    }

    private int StripAt(double x) => Math.Max(0, Math.Min(_count - 1, (int)(x / Math.Max(1, ActualWidth) * _count)));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        _mouse = p;
        int strip = _count > 1 && p.Y < 9 ? StripAt(p.X) : -1;
        int hit = strip >= 0 ? -1 : _hits.FindIndex(h => h.Box.Contains(p));
        Cursor = strip >= 0 || hit >= 0 ? Cursors.Hand : null;
        if (strip != _hoverStrip || hit != _hoverHit) { _hoverStrip = strip; _hoverHit = hit; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouse = null; Cursor = null;
        if (_hoverStrip != -1 || _hoverHit != -1) { _hoverStrip = _hoverHit = -1; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        if (_count > 1 && p.Y < 9) { Jump(StripAt(p.X)); e.Handled = true; return; }
        int hit = _hits.FindIndex(h => h.Box.Contains(p));
        if (hit >= 0) { Act?.Invoke(_hits[hit].Id, false); e.Handled = true; }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        int hit = _hits.FindIndex(h => h.Box.Contains(e.GetPosition(this)));
        if (hit >= 0 && _hits[hit].Id is "zoom" or "pgdn" or "tab") { Act?.Invoke(_hits[hit].Id, true); e.Handled = true; }
    }
}

/// <summary>A short line in the middle of an empty window.</summary>
internal sealed class Note : View
{
    private readonly string _text;
    public Note(string text) { _text = text; }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Back, null, new Rect(RenderSize));
        var t = Theme.Write(_text, Theme.Mono, 13, Theme.Dim);
        dc.DrawText(t, new Point((ActualWidth - t.Width) / 2, (ActualHeight - t.Height) / 2));
    }
}
