using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Peekie;

/// <summary>One preview. It draws itself and knows its own keys.</summary>
internal abstract class View : Panel
{
    public string Meta = "";
    /// <summary>Extra keys for the bottom bar: key, meaning, key, meaning.</summary>
    public string[] Keys = new string[0];
    /// <summary>The size this file would like to have.</summary>
    public Size Wanted = new Size(960, 640);
    /// <summary>The window should hug it, as with a picture.</summary>
    public bool Hug;
    public Action Changed = () => { }, Resized = () => { };

    protected View() { ClipToBounds = true; Focusable = false; }
    public virtual bool Press(Key key, ModifierKeys mod) => false;
    public virtual string Copy() => null;
    public virtual void Close() { }
    protected override Size MeasureOverride(Size s) => new Size(double.IsInfinity(s.Width) ? 0 : s.Width, double.IsInfinity(s.Height) ? 0 : s.Height);
}

/// <summary>A view larger than its window. Only the visible part is ever drawn.</summary>
internal abstract class Scroller : View
{
    protected double X, Y, FullW, FullH;
    private const double Bar = 12;
    private bool _dragV, _dragH;
    private double _grab;

    protected double Wide => Math.Max(1, ActualWidth);
    protected double High => Math.Max(1, ActualHeight);
    protected virtual double Top => 0;
    protected virtual double Step => 19;
    protected abstract void Draw(DrawingContext dc);
    protected virtual void Reflow() { }

    protected override Size ArrangeOverride(Size s) => s;
    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); Reflow(); ScrollTo(X, Y); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Back, null, new Rect(0, 0, Wide, High));
        Draw(dc);
        if (FullH > High) { Rect t = Thumb(true); Theme.Box(dc, _dragV ? Theme.Text : Theme.Dim, t.X, t.Y, t.Width, t.Height); }
        if (FullW > Wide) { Rect t = Thumb(false); Theme.Box(dc, _dragH ? Theme.Text : Theme.Dim, t.X, t.Y, t.Width, t.Height); }
    }

    private Rect Thumb(bool v)
    {
        double full = v ? FullH : FullW, view = v ? High : Wide, room = view - (v ? Top : 0);
        double len = Math.Max(28, room * view / full), at = (full - view) <= 0 ? 0 : (room - len) * (v ? Y : X) / (full - view);
        return v ? new Rect(Wide - 6, Top + at, 4, len) : new Rect(at, High - 6, len, 4);
    }

    public void ScrollTo(double x, double y)
    {
        X = Math.Max(0, Math.Min(x, FullW - Wide)); Y = Math.Max(0, Math.Min(y, FullH - High));
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double d = -e.Delta / 120.0 * Step * 3;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) ScrollTo(X + d, Y); else ScrollTo(X, Y + d);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        _dragV = FullH > High && p.X > Wide - Bar; _dragH = !_dragV && FullW > Wide && p.Y > High - Bar;
        if (!_dragV && !_dragH) return;
        Rect t = Thumb(_dragV); double at = _dragV ? p.Y - t.Y : p.X - t.X, len = _dragV ? t.Height : t.Width;
        _grab = at >= 0 && at <= len ? at : len / 2;
        CaptureMouse(); OnMouseMove(e); e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragV && !_dragH) return;
        Point p = e.GetPosition(this); Rect t = Thumb(_dragV);
        if (_dragV) ScrollTo(X, (p.Y - _grab - Top) / Math.Max(1, High - Top - t.Height) * (FullH - High));
        else ScrollTo((p.X - _grab) / Math.Max(1, Wide - t.Width) * (FullW - Wide), Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragV && !_dragH) return;
        _dragV = _dragH = false; ReleaseMouseCapture(); InvalidateVisual();
    }

    public override bool Press(Key key, ModifierKeys mod)
    {
        switch (key)
        {
            case Key.Up: ScrollTo(X, Y - Step * 3); return true;
            case Key.Down: ScrollTo(X, Y + Step * 3); return true;
            case Key.PageUp: ScrollTo(X, Y - (High - Top) * .9); return true;
            case Key.PageDown: ScrollTo(X, Y + (High - Top) * .9); return true;
            case Key.Home: ScrollTo(0, 0); return true;
            case Key.End: ScrollTo(0, FullH); return true;
        }
        return false;
    }
}
