using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace Peekie;

internal enum Kind { Body, H1, H2, H3, Bullet, Quote, Code, Grid, Rule, Label }

internal sealed class Para
{
    public Kind Kind; public string Text = ""; public int Level;
    public string Mark = "•";
    public List<Span> Spans = new List<Span>(); // Kind below 10 is a code colour, 11 bold, 12 italic, 13 code, 14 link
}

/// <summary>A readable page: Word files, Markdown, slides and notebooks. T switches to plain text you can select.</summary>
internal sealed class PageView : Scroller
{
    private readonly List<Para> _all;
    private readonly double[] _h;
    private readonly bool[] _known;
    private double _w, _left;
    private TextView _plain;

    protected override double Step => 24;

    public PageView(List<Para> all, string meta)
    {
        _all = all; _h = new double[all.Count]; _known = new bool[all.Count]; Meta = meta;
        Reflow(); Wanted = new Size(860, Math.Max(240, Math.Min(780, FullH))); Keys = new[] { "t", "plain text" };
    }

    private static double Size(Kind k) => k switch { Kind.H1 => 30, Kind.H2 => 22, Kind.H3 => 17, Kind.Code or Kind.Grid => 13, Kind.Label => 12, _ => 15 };
    private static double Above(Kind k) => k switch { Kind.H1 => 22, Kind.H2 => 24, Kind.H3 => 18, Kind.Code or Kind.Grid => 0, Kind.Label => 30, Kind.Bullet => 3, Kind.Rule => 18, _ => 9 };
    private static double Indent(Para p) => p.Kind == Kind.Bullet ? 22 + p.Level * 22 : p.Kind is Kind.Quote or Kind.Code ? 18 : 0;

    protected override void Reflow()
    {
        double w = Math.Max(200, Math.Min(700, Wide - 72));
        _left = Math.Max(36, (Wide - w) / 2);
        if (Math.Abs(w - _w) > .5) { _w = w; Array.Clear(_known, 0, _known.Length); }
        // Guess the height of what has not been seen yet. Measuring a whole book first would make you wait for it.
        double sum = 28;
        for (int i = 0; i < _all.Count; i++)
        {
            if (!_known[i]) { var p = _all[i]; double s = Size(p.Kind), rows = Math.Max(1, Math.Ceiling(p.Text.Length * s * .5 / (_w - Indent(p)))); _h[i] = Above(p.Kind) + rows * s * 1.6; }
            sum += _h[i];
        }
        FullH = sum + 40; FullW = 0;
    }

    private FormattedText Lay(Para p)
    {
        Typeface f = p.Kind switch { Kind.H1 or Kind.H2 or Kind.H3 => Theme.Heavy, Kind.Code or Kind.Grid or Kind.Label => Theme.Mono, _ => Theme.Sans };
        double s = Size(p.Kind);
        var t = Theme.Write(p.Text, f, s, p.Kind is Kind.Quote or Kind.Label ? Theme.Dim : Theme.Text);
        t.Trimming = TextTrimming.None; t.MaxTextWidth = Math.Max(60, _w - Indent(p));
        t.LineHeight = Math.Round(s * (p.Kind is Kind.H1 or Kind.H2 or Kind.H3 ? 1.25 : 1.6));
        foreach (var m in p.Spans)
        {
            if (m.At < 0 || m.At + m.Len > p.Text.Length || m.Len <= 0) continue;
            switch (m.Kind)
            {
                case 11: t.SetFontWeight(FontWeights.Bold, m.At, m.Len); break;
                case 12: t.SetFontStyle(FontStyles.Italic, m.At, m.Len); break;
                case 13: t.SetFontTypeface(Theme.Mono, m.At, m.Len); t.SetFontSize(s * .9, m.At, m.Len); t.SetForegroundBrush(Theme.Code[1], m.At, m.Len); break;
                case 14: t.SetTextDecorations(TextDecorations.Underline, m.At, m.Len); break;
                default: t.SetForegroundBrush(Theme.Code[m.Kind], m.At, m.Len); break;
            }
        }
        return t;
    }

    protected override void Draw(DrawingContext dc)
    {
        double y = 28 - Y; double before = FullH;
        for (int i = 0; i < _all.Count; i++)
        {
            if (y + _h[i] < -200 && _known[i] || y + _h[i] < -2000) { y += _h[i]; continue; }
            if (y > High) break;
            var p = _all[i]; double up = Above(p.Kind), x = _left + Indent(p);
            if (p.Kind == Kind.Rule) { Theme.Box(dc, Theme.Line, _left, y + up, _w, 1); _known[i] = true; FullH += up + 10 - _h[i]; _h[i] = up + 10; y += _h[i]; continue; }
            var t = Lay(p); double h = up + Math.Max(t.Height, Size(p.Kind) * 1.4);
            if (!_known[i]) { _known[i] = true; FullH += h - _h[i]; _h[i] = h; }
            if (y + h > 0)
            {
                if (p.Kind is Kind.Quote or Kind.Code) Theme.Box(dc, p.Kind == Kind.Code ? Theme.Accent : Theme.Line, _left, y + up, 2, h - up);
                if (p.Kind == Kind.Label) Theme.Box(dc, Theme.Line, _left, y + up - 9, _w, 1);
                if (p.Kind == Kind.Bullet && p.Mark is "☐" or "☑")
                {
                    Theme.Box(dc, Theme.Dim, x - 21, y + up + 6, 12, 12);
                    Theme.Box(dc, p.Mark == "☑" ? Theme.Accent : Theme.Back, x - 20, y + up + 7, 10, 10);
                }
                else if (p.Kind == Kind.Bullet) { var b = Theme.Write(p.Mark, Theme.Sans, 15, Theme.Dim); b.LineHeight = 24; dc.DrawText(b, new Point(x - b.Width - 8, y + up)); }
                dc.DrawText(t, new Point(x, y + up));
            }
            y += h;
        }
        if (Math.Abs(before - FullH) > .5 && Y > FullH - High) Dispatcher.BeginInvoke(new Action(() => ScrollTo(X, Y)));
    }

    private string AllText() => string.Join("\r\n", _all.Select(p => p.Kind == Kind.Bullet ? new string(' ', p.Level * 2) + p.Mark + " " + p.Text : p.Text));

    public override bool Press(Key key, ModifierKeys mod)
    {
        if (key == Key.T && mod == ModifierKeys.None)
        {
            if (_plain != null) { Children.Clear(); _plain = null; Keys = new[] { "t", "plain text" }; }
            else { _plain = (TextView)TextView.From(AllText(), "", 0, false)(); Children.Add(_plain); Keys = new[] { "t", "page", "ctrl a", "select all" }; }
            Changed(); InvalidateArrange(); return true;
        }
        return _plain?.Press(key, mod) ?? base.Press(key, mod);
    }

    public override string Copy() => _plain?.Copy();
    protected override Size MeasureOverride(Size s) { _plain?.Measure(s); return base.MeasureOverride(s); }
    protected override Size ArrangeOverride(Size s) { _plain?.Arrange(new Rect(s)); return s; }

    // ---- Markdown ----

    public static Func<View> Markdown(string path)
    {
        string text = TextView.Read(path, out long size, out _);
        var all = Mark(text);
        string meta = Theme.Count(Regex.Matches(text, @"\w+").Count, "word") + "  " + Theme.Bytes(size);
        return () => new PageView(all, meta);
    }

    public static List<Para> Mark(string text)
    {
        var o = new List<Para>(); string fence = null; Lang lang = null; byte st = 0; Para open = null;
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        int i = 0;
        if (lines.Length > 1 && lines[0].Trim() == "---") { int e = Array.FindIndex(lines, 1, l => l.Trim() == "---"); if (e > 0) i = e + 1; } // the settings block some sites put on top
        for (; i < lines.Length; i++)
        {
            string raw = lines[i], l = raw.Trim(); Match m;
            if (fence != null)
            {
                if (l.StartsWith(fence)) { fence = null; o.Add(new Para { Kind = Kind.Grid }); continue; }
                var c = new Para { Kind = Kind.Code, Text = raw.Replace("\t", "    ") }; if (lang != null) st = lang.Scan(c.Text, st, c.Spans); o.Add(c); continue;
            }
            if (l.StartsWith("```") || l.StartsWith("~~~")) { fence = l.Substring(0, 3); lang = Lang.For("." + Alias(l.Substring(3).Trim().Split(' ')[0])); st = 0; open = null; if (o.Count > 0) o.Add(new Para { Kind = Kind.Grid }); continue; }
            l = Regex.Replace(l, @"<!--.*?-->|</?[a-zA-Z][^>]*>", ""); // tags have nothing to show here
            if (l.Length == 0) { open = null; continue; }
            if ((m = Regex.Match(l, @"^(#{1,6})\s+(.*?)\s*#*$")).Success) { o.Add(Inline(new Para { Kind = m.Groups[1].Length == 1 ? Kind.H1 : m.Groups[1].Length == 2 ? Kind.H2 : Kind.H3 }, m.Groups[2].Value)); open = null; continue; }
            if (open != null && open.Kind == Kind.Body && Regex.IsMatch(l, @"^(=+|-{2,})$")) { open.Kind = l[0] == '=' ? Kind.H1 : Kind.H2; open = null; continue; }
            if (Regex.IsMatch(l, @"^([-*_]\s*){3,}$")) { o.Add(new Para { Kind = Kind.Rule }); open = null; continue; }
            if ((m = Regex.Match(l, @"^([-*+]|\d+[.)])\s+(.*)$")).Success)
            {
                string body = m.Groups[2].Value, mark = char.IsDigit(l[0]) ? m.Groups[1].Value : "•";
                if (body.StartsWith("[ ] ")) { mark = "☐"; body = body.Substring(4); } else if (body.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase)) { mark = "☑"; body = body.Substring(4); }
                o.Add(open = Inline(new Para { Kind = Kind.Bullet, Mark = mark, Level = Math.Min(5, raw.TakeWhile(c => c is ' ' or '\t').Sum(c => c == '\t' ? 2 : 1) / 2) }, body)); continue;
            }
            if (l[0] == '>') { o.Add(Inline(new Para { Kind = Kind.Quote }, l.TrimStart('>', ' '))); open = null; continue; }
            if (l[0] == '|') { if (!Regex.IsMatch(l, @"^[|\s:-]+$")) i = Rows(lines, i, o); open = null; continue; }
            if (open != null) { Inline(open, " " + l); continue; }
            o.Add(open = Inline(new Para(), l));
        }
        return o;
    }

    private static string Alias(string s) => s.ToLowerInvariant() switch { "csharp" => "cs", "python" => "py", "javascript" => "js", "typescript" => "ts", "shell" or "console" or "powershell" => "sh", "rust" => "rs", "golang" => "go", "ruby" => "rb", "c++" => "cpp", "markdown" => "", var x => x };

    private static int Rows(string[] lines, int i, List<Para> o)
    {
        var rows = new List<string[]>();
        for (; i < lines.Length && lines[i].TrimStart().StartsWith("|"); i++) if (!Regex.IsMatch(lines[i].Trim(), @"^[|\s:-]+$")) rows.Add(lines[i].Trim().Trim('|').Split('|').Select(c => Inline(new Para(), c.Trim()).Text).ToArray());
        int cols = rows.Max(r => r.Length); var w = Enumerable.Range(0, cols).Select(c => rows.Max(r => c < r.Length ? r[c].Length : 0)).ToArray();
        o.Add(new Para { Kind = Kind.Grid });
        foreach (var r in rows) { var p = new Para { Kind = Kind.Grid, Text = string.Join("   ", r.Select((c, n) => c.PadRight(w[n]))).TrimEnd() }; if (r == rows[0]) p.Spans.Add(new Span { At = 0, Len = p.Text.Length, Kind = 11 }); o.Add(p); }
        return i - 1;
    }

    private static readonly Regex Bits = new Regex(@"`([^`]+)`|\*\*(.+?)\*\*|__(.+?)__|\*([^*\s][^*]*)\*|(?<!\w)_([^_]+)_(?!\w)|!\[([^\]]*)\]\([^)]*\)|\[([^\]]+)\]\([^)]*\)|\\([\\`*_{}\[\]()#+.!|>~-])", RegexOptions.Compiled);

    private static Para Inline(Para p, string s, int style = 0)
    {
        int at = 0; var b = new StringBuilder(p.Text); s = System.Net.WebUtility.HtmlDecode(s);
        foreach (Match m in Bits.Matches(s))
        {
            b.Append(s, at, m.Index - at); at = m.Index + m.Length;
            int g = 1; while (!m.Groups[g].Success) g++;
            int kind = g switch { 1 => 13, 2 or 3 => 11, 4 or 5 => 12, 7 => 14, _ => 0 };
            string t = m.Groups[g].Value; if (g is 2 or 3 or 7) t = Regex.Replace(t, @"[`*]", ""); if (g == 6) t = t.Length > 0 ? "[picture: " + t + "]" : "";
            if (kind > 0) p.Spans.Add(new Span { At = b.Length, Len = t.Length, Kind = kind });
            b.Append(t);
        }
        p.Text = b.Append(s, at, s.Length - at).ToString();
        return p;
    }

    // ---- notebooks ----

    public static Func<View> Notebook(string path)
    {
        XElement root;
        using (var f = Formats.Share(path)) using (var r = JsonReaderWriterFactory.CreateJsonReader(f, new XmlDictionaryReaderQuotas { MaxStringContentLength = int.MaxValue, MaxArrayLength = int.MaxValue, MaxDepth = 256 })) root = XElement.Load(r);
        static string Joined(XElement e) => e == null ? "" : e.HasElements ? string.Concat(e.Elements().Select(x => x.Value)) : e.Value;
        var o = new List<Para>(); int n = 0; var py = Lang.For(".py");
        foreach (var c in root.Element("cells")?.Elements() ?? Enumerable.Empty<XElement>())
        {
            string src = Joined(c.Element("source")); n++;
            if (c.Element("cell_type")?.Value == "markdown") { o.AddRange(Mark(src)); continue; }
            o.Add(new Para { Kind = Kind.Label, Text = "in " + n }); byte st = 0;
            foreach (string l in src.TrimEnd().Split('\n')) { var p = new Para { Kind = Kind.Code, Text = l.TrimEnd('\r') }; st = py.Scan(p.Text, st, p.Spans); o.Add(p); }
            foreach (var x in c.Element("outputs")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                string t = Joined(x.Element("text")); if (t.Length == 0) t = Joined(x.Element("data")?.Elements().FirstOrDefault(d => (d.Attribute("item")?.Value ?? d.Name.LocalName) == "text/plain"));
                if (t.Trim().Length == 0) continue;
                o.Add(new Para { Kind = Kind.Grid }); foreach (string l in t.TrimEnd().Split('\n').Take(60)) o.Add(new Para { Kind = Kind.Code, Text = l.TrimEnd('\r'), Spans = { new Span { At = 0, Len = l.TrimEnd('\r').Length, Kind = 4 } } });
            }
        }
        string meta = Theme.Count(n, "cell") + "  " + Theme.Bytes(new FileInfo(path).Length);
        return () => new PageView(o, meta);
    }

    // ---- Word ----

    public static Func<View> Word(string path)
    {
        var o = new List<Para>(); int words = 0, letters = 0; bool cut = false;
        using (var f = Formats.Share(path)) using (var z = new ZipArchive(f, ZipArchiveMode.Read))
        using (var x = Xml(z, "word/document.xml") ?? throw new Sorry("There is no text inside this Word file."))
        {
            Para p = null; var b = new StringBuilder(); bool bold = false, slant = false, inRun = false, text = false; int runAt = 0;
            while (x.Read())
            {
                string n = x.LocalName;
                if (x.NodeType == XmlNodeType.Element)
                    switch (n)
                    {
                        case "p" when x.NamespaceURI.Contains("wordprocessingml"): p = new Para(); b.Clear(); if (x.IsEmptyElement) p = null; break;
                        case "pStyle" when p != null:
                            string s = (x.GetAttribute("val", x.NamespaceURI) ?? "").ToLowerInvariant().Replace(" ", "");
                            p.Kind = s is "title" or "heading1" ? Kind.H1 : s is "heading2" or "subtitle" ? Kind.H2 : s.StartsWith("heading") ? Kind.H3 : s.Contains("quote") ? Kind.Quote : s.StartsWith("list") ? Kind.Bullet : p.Kind; break;
                        case "ilvl" when p != null: p.Level = int.TryParse(x.GetAttribute("val", x.NamespaceURI), out int lv) ? Math.Min(5, lv) : 0; break;
                        case "numPr" when p != null && p.Kind == Kind.Body: p.Kind = Kind.Bullet; break;
                        case "r" when p != null: inRun = true; bold = slant = false; runAt = b.Length; break;
                        case "b" when inRun: bold = On(x); break;
                        case "i" when inRun: slant = On(x); break;
                        case "t" when p != null && x.NamespaceURI.Contains("wordprocessingml"): text = !x.IsEmptyElement; break;
                        case "tab" when inRun: b.Append("    "); break;
                        case "br" when inRun: b.Append('\n'); break;
                    }
                else if (x.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace) { if (text) b.Append(x.Value); }
                else if (x.NodeType == XmlNodeType.EndElement)
                    switch (n)
                    {
                        case "t": text = false; break;
                        case "r" when p != null: if (b.Length > runAt) { if (bold) p.Spans.Add(new Span { At = runAt, Len = b.Length - runAt, Kind = 11 }); if (slant) p.Spans.Add(new Span { At = runAt, Len = b.Length - runAt, Kind = 12 }); } inRun = false; break;
                        case "p" when p != null && x.NamespaceURI.Contains("wordprocessingml"): p.Text = b.ToString(); if (p.Text.Trim().Length > 0) { o.Add(p); letters += p.Text.Length; words += Regex.Matches(p.Text, @"\S+").Count; } p = null; break;
                    }
                if (letters > 600000) { cut = true; break; }
            }
        }
        string meta = Theme.Count(words, "word") + (cut ? " shown" : "") + "  " + Theme.Bytes(new FileInfo(path).Length);
        return () => new PageView(o, meta);
    }

    private static bool On(XmlReader x) => x.GetAttribute("val", x.NamespaceURI) is not ("0" or "false");

    // ---- slides ----

    public static Func<View> Slides(string path)
    {
        var o = new List<Para>(); int n = 0;
        using (var f = Formats.Share(path)) using (var z = new ZipArchive(f, ZipArchiveMode.Read))
            foreach (var e in z.Entries.Select(e => (e, m: Regex.Match(e.FullName, @"^ppt/slides/slide(\d+)\.xml$"))).Where(t => t.m.Success).OrderBy(t => int.Parse(t.m.Groups[1].Value)))
            {
                o.Add(new Para { Kind = Kind.Label, Text = "slide " + ++n }); bool first = true; var b = new StringBuilder();
                using var x = XmlReader.Create(e.e.Open());
                while (x.Read())
                {
                    if (x.NodeType == XmlNodeType.Element && x.LocalName == "t") { b.Append(x.ReadElementContentAsString()); }
                    if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "p") { if (b.ToString().Trim().Length > 0) { o.Add(new Para { Kind = first ? Kind.H2 : Kind.Body, Text = b.ToString().Trim() }); first = false; } b.Clear(); }
                }
            }
        string meta = Theme.Count(n, "slide") + ", words only  " + Theme.Bytes(new FileInfo(path).Length);
        return () => new PageView(o, meta);
    }

    public static XmlReader Xml(ZipArchive z, string name) => z.GetEntry(name) is { } e ? XmlReader.Create(e.Open(), new XmlReaderSettings { CloseInput = true, DtdProcessing = DtdProcessing.Ignore }) : null;
}
