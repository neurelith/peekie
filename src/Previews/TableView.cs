using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Peekie;

internal sealed class Table
{
    public string[] Head = new string[0];
    public List<string[]> Rows = new List<string[]>();
    public string Meta = "";
}

/// <summary>Rows and columns: spreadsheets, CSV, zip files and folders.</summary>
internal sealed class TableView : Scroller
{
    public const int MaxRows = 2000, MaxCols = 60;
    private const double Row = 26, Pad = 16, Gap = 28;
    private readonly string[] _tabs;
    private readonly Func<int, Table> _open;
    private readonly List<Rect> _tabRects = new List<Rect>();
    private Table _t;
    private double[] _w = new double[0];
    private bool[] _number = new bool[0];
    private int _tab;

    protected override double Step => Row;
    protected override double Top => Head + Row;
    private double Head => _tabs.Length > 1 ? 36 : 0;

    public TableView(Table t) : this(new string[0], _ => t, t) { }
    public TableView(string[] tabs, Func<int, Table> open, Table first)
    {
        _tabs = tabs; _open = open;
        if (tabs.Length > 1) Keys = new[] { "tab", "next sheet" };
        Set(first);
    }

    private void Set(Table t)
    {
        _t = t; Meta = t.Meta;
        _w = new double[t.Head.Length]; _number = new bool[_w.Length];
        for (int c = 0; c < _w.Length; c++)
        {
            int longest = t.Head[c].Length;
            for (int r = 0; r < Math.Min(300, t.Rows.Count); r++) if (c < t.Rows[r].Length) longest = Math.Max(longest, t.Rows[r][c]?.Length ?? 0);
            var some = t.Rows.Take(60).Where(r => c < r.Length && !string.IsNullOrEmpty(r[c])).Select(r => r[c]).ToList();
            _number[c] = some.Count > 0 && some.All(s => s.Length < 24 && double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _));
            _w[c] = Math.Min(420, Math.Max(36, longest * 7.4 + 4));
        }
        FullW = Pad * 2 + _w.Sum() + Gap * Math.Max(0, _w.Length - 1); FullH = Top + t.Rows.Count * Row + Pad;
        Wanted = new Size(Math.Max(620, Math.Min(1180, FullW)), Math.Max(170, Math.Min(720, FullH)));
    }

    private void Go(int tab)
    {
        _tab = (tab + _tabs.Length) % _tabs.Length;
        Set(_open(_tab)); ScrollTo(0, 0); Changed();
    }

    protected override void Draw(DrawingContext dc)
    {
        int first = Math.Max(0, (int)(Y / Row)), last = Math.Min(_t.Rows.Count - 1, (int)((Y + High - Top) / Row));
        dc.PushClip(new RectangleGeometry(new Rect(0, Top, Wide, Math.Max(0, High - Top))));
        for (int r = first; r <= last; r++)
        {
            double y = Top + r * Row - Y;
            Theme.Box(dc, Theme.Line, Pad, y + Row - 1, Wide - Pad * 2, 1);
            Cells(dc, _t.Rows[r], y, Theme.Sans, Theme.Text);
        }
        dc.Pop();
        Theme.Box(dc, Theme.Text, Pad, Top - 2, Wide - Pad * 2, 2);
        Cells(dc, _t.Head, Head, Theme.Bold, Theme.Text);
        if (_tabs.Length < 2) return;
        _tabRects.Clear();
        double x = Pad;
        for (int i = 0; i < _tabs.Length && x < Wide; i++)
        {
            var t = Theme.Write(_tabs[i], Theme.Bold, 12.5, i == _tab ? Theme.OnAccent : Theme.Dim);
            var box = new Rect(x, 5, t.Width + 20, 24); _tabRects.Add(box);
            if (i == _tab) Theme.Box(dc, Theme.Accent, box.X, box.Y, box.Width, box.Height);
            dc.DrawText(t, new Point(x + 10, 8)); x += box.Width + 2;
        }
    }

    private void Cells(DrawingContext dc, string[] cells, double y, Typeface f, Brush b)
    {
        double x = Pad - X;
        for (int c = 0; c < _w.Length && x < Wide; x += _w[c] + Gap, c++)
        {
            if (x + _w[c] < 0 || c >= cells.Length || string.IsNullOrEmpty(cells[c])) continue;
            string s = cells[c].Length > 200 ? cells[c].Substring(0, 200) : cells[c];
            var t = Theme.Write(s.Replace('\n', ' ').Replace('\r', ' '), f, 13, b, _w[c]);
            dc.DrawText(t, new Point(_number[c] ? x + _w[c] - t.Width : x, y + 4));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Cursor = _tabs.Length > 1 && _tabRects.Any(r => r.Contains(e.GetPosition(this))) ? Cursors.Hand : null;
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int i = _tabRects.FindIndex(r => r.Contains(e.GetPosition(this)));
        if (i >= 0) Go(i); else base.OnMouseLeftButtonDown(e);
    }

    public override bool Press(Key key, ModifierKeys mod)
    {
        if (key == Key.Tab && _tabs.Length > 1) { Go(_tab + ((mod & ModifierKeys.Shift) != 0 ? -1 : 1)); return true; }
        return base.Press(key, mod);
    }

    // ---- what goes in ----

    public static Func<View> Csv(string path)
    {
        string text = TextView.Read(path, out long size, out bool cut);
        char by = Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
        int nl = text.IndexOf('\n'); string top = nl < 0 ? text : text.Substring(0, nl);
        if (by == ',' && top.IndexOf(',') < 0) by = top.IndexOf(';') >= 0 ? ';' : top.IndexOf('\t') >= 0 ? '\t' : ',';
        var rows = Split(text, by, MaxRows + 1, out bool more);
        var t = new Table { Head = rows.Count > 0 ? rows[0].Take(MaxCols).ToArray() : new string[0] };
        if (rows.Count > 0) rows.RemoveAt(0);
        t.Rows = rows; t.Meta = Theme.Count(rows.Count, "row") + (more || cut ? " shown" : "") + "  " + Theme.Bytes(size);
        return () => new TableView(t);
    }

    /// <summary>Quoted cells may hold the separator, doubled quotes and line breaks.</summary>
    public static List<string[]> Split(string s, char by, int max, out bool more)
    {
        var rows = new List<string[]>(); var row = new List<string>(); var b = new StringBuilder(); bool q = false; more = false;
        for (int i = 0; i <= s.Length; i++)
        {
            char c = i < s.Length ? s[i] : '\n';
            if (q && i < s.Length) { if (c != '"') b.Append(c); else if (i + 1 < s.Length && s[i + 1] == '"') { b.Append('"'); i++; } else q = false; continue; }
            if (c == '"' && b.Length == 0) q = true;
            else if (c == by) { row.Add(b.ToString()); b.Clear(); }
            else if (c == '\n')
            {
                if (i == s.Length && row.Count == 0 && b.Length == 0) break;
                if (rows.Count == max) { more = true; break; }
                row.Add(b.ToString().TrimEnd('\r')); b.Clear(); rows.Add(row.ToArray()); row.Clear();
            }
            else b.Append(c);
        }
        return rows;
    }

    public static Func<View> Zip(string path)
    {
        using var f = Formats.Share(path); using var z = new ZipArchive(f, ZipArchiveMode.Read);
        long full = 0; foreach (var e in z.Entries) full += e.Length;
        var t = new Table { Head = new[] { "name", "size", "packed", "changed" }, Meta = Theme.Count(z.Entries.Count, "item") + "  " + Theme.Bytes(f.Length) + ", opens to " + Theme.Bytes(full) };
        foreach (var e in z.Entries.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).Take(MaxRows))
            t.Rows.Add(e.FullName.EndsWith("/") ? new[] { e.FullName } : new[] { e.FullName, Theme.Bytes(e.Length), Theme.Bytes(e.CompressedLength), Day(e.LastWriteTime.DateTime) });
        return () => new TableView(t);
    }

    public static Func<View> Folder(string path)
    {
        var all = new DirectoryInfo(path).EnumerateFileSystemInfos().Where(i => (i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).Take(20000).ToList();
        all.Sort((a, b) => a is DirectoryInfo != b is DirectoryInfo ? (a is DirectoryInfo ? -1 : 1) : Native.StrCmpLogicalW(a.Name, b.Name));
        long size = all.OfType<FileInfo>().Sum(i => i.Length);
        var t = new Table { Head = new[] { "name", "size", "changed" }, Meta = Theme.Count(all.Count, "item") + (size > 0 ? "  " + Theme.Bytes(size) + " in files" : "") };
        foreach (var i in all.Take(MaxRows)) t.Rows.Add(new[] { i is DirectoryInfo ? i.Name + "\\" : i.Name, i is FileInfo x ? Theme.Bytes(x.Length) : "", Day(i.LastWriteTime) });
        return () => new TableView(t);
    }

    public static string Day(DateTime d) => d.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}
