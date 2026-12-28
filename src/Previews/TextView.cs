using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Peekie;

/// <summary>Plain text and code, in colour. Draws only the rows on screen, so a 2 MB log scrolls like a short note.</summary>
internal sealed class TextView : Scroller
{
    private const double Size = 13, Row = 19, Pad = 16;
    private const int MaxBytes = 2 << 20;

    private readonly string[] _lines;
    private readonly Lang _lang;
    private readonly byte[] _state; // what each line starts inside of: a comment, a long string, a tag
    private bool _wrap;
    private readonly List<int> _rowLine = new List<int>(), _rowAt = new List<int>();
    private double _char, _gutter;
    private int _aLine, _aCol, _bLine, _bCol;
    private bool _selecting;

    protected override double Step => Row;

    public TextView(string[] lines, Lang lang, bool wrap, long bytes)
    {
        _lines = lines; _lang = lang; _state = new byte[lines.Length];
        _wrap = wrap || lines.Any(l => l.Length > 2000);
        Keys = new[] { "w", _wrap ? "no wrap" : "wrap" };
        Meta = Theme.Count(lines.Length, "line") + "  " + Theme.Bytes(bytes);
        int longest = Math.Min(110, lines.Length == 0 ? 0 : lines.Max(l => l.Length)), rows = 0;
        foreach (string l in lines) { rows += 1 + (_wrap ? l.Length / 110 : 0); if (rows > 40) break; }
        Wanted = new Size(Math.Max(560, longest * 7.3 + 90), Math.Max(150, Math.Min(38, rows) * Row + Pad * 2 + 8));
        if (lang == null) return;
        byte s = 0;
        for (int i = 0; i < lines.Length; i++) { _state[i] = s; s = lang.Scan(lines[i], s, null); }
    }

    public static Func<View> Load(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string text = Read(path, out long size, out bool cut);
        if (ext is ".json" or ".jsonc" && !cut && text.Length < 400000) text = Json.Indent(text);
        return From(text, ext, size, cut);
    }

    public static Func<View> From(string text, string ext, long size, bool cut)
    {
        var lines = new List<string>(text.Length / 30 + 1);
        using (var r = new StringReader(text)) while (r.ReadLine() is string l) lines.Add(l.IndexOf('\t') >= 0 ? Tabs(l) : l);
        if (cut && lines.Count > 1) lines.RemoveAt(lines.Count - 1); // half a line
        if (cut) { lines.Add(""); lines.Add("The preview stops here, at the first " + Theme.Bytes(MaxBytes) + "."); }
        var lang = Lang.For(ext);
        string[] all = lines.ToArray();
        return () => new TextView(all, lang, lang == null, size);
    }

    private static string Tabs(string l)
    {
        var b = new StringBuilder();
        foreach (char c in l) if (c == '\t') b.Append(' ', 4 - b.Length % 4); else b.Append(c);
        return b.ToString();
    }

    public static string Read(string path, out long size, out bool cut)
    {
        using var f = Formats.Share(path);
        size = f.Length; cut = size > MaxBytes;
        var raw = new byte[(int)Math.Min(size, MaxBytes)];
        int n = 0, r; while (n < raw.Length && (r = f.Read(raw, n, raw.Length - n)) > 0) n += r;
        if (n >= 2 && raw[0] == 0xFF && raw[1] == 0xFE) return Encoding.Unicode.GetString(raw, 2, n - 2);
        if (n >= 2 && raw[0] == 0xFE && raw[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(raw, 2, n - 2);
        int skip = n >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF ? 3 : 0;
        if (cut) while (n > 0 && (raw[n - 1] & 0xC0) == 0x80) n--; // do not end in the middle of a letter
        try { return new UTF8Encoding(false, true).GetString(raw, skip, n - skip); }
        catch (DecoderFallbackException) { return cut && n > 1 ? Encoding.UTF8.GetString(raw, skip, n - skip) : Encoding.Default.GetString(raw, skip, n - skip); } // older Windows files
    }

    // ---- layout ----

    private static int Cells(char c) => c < 0x1100 ? 1 : c >= 0x2E80 && c < 0xD7A4 || c >= 0xF900 && c < 0xFB00 || c >= 0xFF00 && c < 0xFF61 ? 2 : 1;
    private static bool Simple(string s) { foreach (char c in s) if (c > 0x24F) return false; return true; }

    protected override void Reflow()
    {
        _char = Theme.Write("0000000000", Theme.Mono, Size, Theme.Text).WidthIncludingTrailingWhitespace / 10;
        _gutter = _lang == null ? Pad : Pad + (Math.Max(2, _lines.Length.ToString().Length) + 2) * _char;
        _rowLine.Clear(); _rowAt.Clear();
        int cols = Math.Max(16, (int)((Wide - _gutter - Pad) / _char)), longest = 0;
        for (int i = 0; i < _lines.Length; i++)
        {
            _rowLine.Add(i); _rowAt.Add(0);
            string s = _lines[i];
            if (!_wrap) { longest = Math.Max(longest, s.Length); continue; }
            if (s.Length <= cols / 2) continue;
            int used = 0, space = -1, start = 0;
            for (int c = 0; c < s.Length; c++)
            {
                if (s[c] == ' ') space = c;
                used += Cells(s[c]);
                if (used <= cols || s[c] == ' ') continue;
                int at = space > start ? space + 1 : c;
                if (at <= start) at = c;
                if (char.IsLowSurrogate(s[at]) && at - 1 > start) at--;
                _rowLine.Add(i); _rowAt.Add(at);
                start = at; space = -1; used = 0; for (int q = at; q <= c; q++) used += Cells(s[q]);
            }
        }
        FullH = _rowLine.Count * Row + Pad * 2; FullW = _wrap ? 0 : _gutter + longest * _char + Pad * 2;
    }

    private int RowEnd(int row) => row + 1 < _rowLine.Count && _rowLine[row + 1] == _rowLine[row] ? _rowAt[row + 1] : _lines[_rowLine[row]].Length;

    protected override void Draw(DrawingContext dc)
    {
        int first = Math.Max(0, (int)((Y - Pad) / Row)), last = Math.Min(_rowLine.Count - 1, (int)((Y + High) / Row));
        var spans = new List<Span>(); int spansFor = -1;
        Sel(out int l0, out int c0, out int l1, out int c1);
        dc.PushClip(new RectangleGeometry(new Rect(_gutter - 2, 0, Math.Max(0, Wide - _gutter - 8), High)));
        for (int row = first; row <= last; row++)
        {
            int n = _rowLine[row], at = _rowAt[row], end = RowEnd(row);
            string line = _lines[n];
            double y = Pad + row * Row - Y, x = _gutter - X;
            bool simple = true;
            if (!_wrap && (simple = Simple(line))) { int skip = Math.Min(line.Length, (int)(X / _char)); at = skip; end = Math.Min(end, skip + (int)(Wide / _char) + 2); x += skip * _char; }
            string s = line.Substring(at, end - at);
            var t = Theme.Write(s, Theme.Mono, Size, Theme.Text);
            t.Trimming = TextTrimming.None;
            if (_lang != null && line.Length < 6000)
            {
                if (spansFor != n) { spans.Clear(); _lang.Scan(line, _state[n], spans); spansFor = n; }
                foreach (var p in spans) { int a = Math.Max(p.At, at), b = Math.Min(p.At + p.Len, end); if (b > a) t.SetForegroundBrush(Theme.Code[p.Kind], a - at, b - a); }
            }
            if (n >= l0 && n <= l1 && (l0 != l1 || c0 != c1))
            {
                int a = Math.Max(at, n == l0 ? c0 : 0), b = Math.Min(end, n == l1 ? c1 : int.MaxValue);
                if (b > a || (n < l1 && line.Length == 0)) { double xa = Edge(t, s, a - at), xb = Math.Max(xa + _char * .6, Edge(t, s, b - at)); Theme.Box(dc, Theme.Select, x + xa, y, xb - xa, Row); }
            }
            dc.DrawText(t, new Point(x, y + 1));
        }
        dc.Pop();
        if (_lang == null) return;
        for (int row = first; row <= last; row++)
        {
            if (_rowAt[row] != 0) continue;
            var t = Theme.Write((_rowLine[row] + 1).ToString(), Theme.Mono, Size - 1.5, Theme.Dim);
            dc.DrawText(t, new Point(_gutter - _char * 2 - t.Width, Pad + row * Row - Y + 2));
        }
    }

    // ---- selecting ----

    private double Edge(FormattedText t, string s, int i)
    {
        if (i <= 0) return 0;
        if (Simple(s)) return Math.Min(i, s.Length) * _char;
        return t.BuildHighlightGeometry(new Point(), 0, Math.Min(i, s.Length))?.Bounds.Right ?? 0;
    }

    private void Hit(Point p, out int line, out int col)
    {
        int row = Math.Max(0, Math.Min(_rowLine.Count - 1, (int)Math.Floor((p.Y + Y - Pad) / Row)));
        line = _rowLine[row];
        int at = _rowAt[row], end = RowEnd(row);
        double x = p.X - _gutter + X;
        string s = _lines[line].Substring(at, end - at);
        if (Simple(s)) { col = at + Math.Max(0, Math.Min(s.Length, (int)Math.Round(x / _char))); return; }
        var t = Theme.Write(s, Theme.Mono, Size, Theme.Text);
        int i = 0; while (i < s.Length && Edge(t, s, i + 1) < x + _char * .5) i++;
        col = at + i;
    }

    private void Sel(out int l0, out int c0, out int l1, out int c1)
    {
        bool swap = _bLine < _aLine || (_bLine == _aLine && _bCol < _aCol);
        (l0, c0, l1, c1) = swap ? (_bLine, _bCol, _aLine, _aCol) : (_aLine, _aCol, _bLine, _bCol);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.Handled || _lines.Length == 0) return;
        Hit(e.GetPosition(this), out _bLine, out _bCol);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) { _aLine = _bLine; _aCol = _bCol; }
        if (e.ClickCount == 2)
        {
            string s = _lines[_bLine];
            while (_aCol > 0 && (char.IsLetterOrDigit(s[_aCol - 1]) || s[_aCol - 1] == '_')) _aCol--;
            while (_bCol < s.Length && (char.IsLetterOrDigit(s[_bCol]) || s[_bCol] == '_')) _bCol++;
        }
        else { _selecting = true; CaptureMouse(); }
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Cursor = e.GetPosition(this).X < Wide - 12 ? Cursors.IBeam : Cursors.Arrow;
        if (!_selecting) { base.OnMouseMove(e); return; }
        Point p = e.GetPosition(this);
        if (p.Y < 0) ScrollTo(X, Y - Row); else if (p.Y > High) ScrollTo(X, Y + Row);
        Hit(p, out _bLine, out _bCol);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (_selecting) { _selecting = false; ReleaseMouseCapture(); } else base.OnMouseLeftButtonUp(e); }

    public override string Copy()
    {
        Sel(out int l0, out int c0, out int l1, out int c1);
        if (l0 == l1) return _lines.Length == 0 ? null : _lines[l0].Substring(c0, c1 - c0);
        var b = new StringBuilder(_lines[l0].Substring(c0)).AppendLine();
        for (int i = l0 + 1; i < l1; i++) b.AppendLine(_lines[i]);
        return b.Append(_lines[l1].Substring(0, c1)).ToString();
    }

    public override bool Press(Key key, ModifierKeys mod)
    {
        if (key == Key.W && mod == ModifierKeys.None) { _wrap = !_wrap; Keys = new[] { "w", _wrap ? "no wrap" : "wrap" }; Reflow(); ScrollTo(0, Y); Changed(); return true; }
        if (key == Key.A && mod == ModifierKeys.Control && _lines.Length > 0) { _aLine = _aCol = 0; _bLine = _lines.Length - 1; _bCol = _lines[_bLine].Length; InvalidateVisual(); return true; }
        return base.Press(key, mod);
    }
}
