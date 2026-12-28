using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace Peekie;

/// <summary>Turns an SVG into a WPF drawing, so it stays sharp at any zoom. Covers what icons, logos and exports use. No filters, no scripts, no links followed.</summary>
internal sealed class Svg
{
    private readonly Dictionary<string, XElement> _ids = new Dictionary<string, XElement>();
    private readonly List<KeyValuePair<string, Dictionary<string, string>>> _rules = new List<KeyValuePair<string, Dictionary<string, string>>>();
    private int _deep;

    private sealed class Look : Dictionary<string, string> { public Look() { } public Look(Look o) : base(o) { } public string Get(string k, string d) => TryGetValue(k, out string v) ? v : d; }

    public static Picture Load(string path)
    {
        using Stream f = Formats.Share(path);
        using Stream s = path.EndsWith("z", StringComparison.OrdinalIgnoreCase) ? new GZipStream(f, CompressionMode.Decompress) : f;
        using var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersFromEntities = 1000000 });
        XElement root = XDocument.Load(x).Root;
        if (root == null || root.Name.LocalName != "svg") throw new Sorry("This is not an SVG picture.");
        return new Svg().Draw(root);
    }

    private Picture Draw(XElement root)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            if (e.Attribute("id") is { } id) _ids[id.Value] = e;
            if (e.Name.LocalName == "style") Rules(e.Value);
        }
        double[] box = Nums(A(root, "viewBox"));
        double w = Len(A(root, "width"), box.Length == 4 ? box[2] : 300, box.Length == 4 ? box[2] : 300), h = Len(A(root, "height"), box.Length == 4 ? box[3] : 150, box.Length == 4 ? box[3] : 150);
        if (box.Length != 4) box = new[] { 0, 0, w, h };
        if (box.Length == 4 && A(root, "width") == null && A(root, "height") is not null && box[3] > 0) w = h * box[2] / box[3];
        if (w <= 0 || h <= 0 || box[2] <= 0 || box[3] <= 0) throw new Sorry("This SVG has no size.");

        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            double k = Math.Min(w / box[2], h / box[3]);
            dc.PushTransform(new MatrixTransform(k, 0, 0, k, (w - box[2] * k) / 2 - box[0] * k, (h - box[3] * k) / 2 - box[1] * k));
            Children(dc, root, Style(root, new Look()));
        }
        var img = new DrawingImage(g); img.Freeze();
        double up = Math.Max(1, 420 / Math.Max(w, h)); // icons are tiny on paper, show them at a size you can see
        return new Picture { Image = img, W = (int)Math.Ceiling(w * up), H = (int)Math.Ceiling(h * up), Vector = true, Clear = true };
    }

    // ---- shapes ----

    private void Children(DrawingContext dc, XElement e, Look look) { foreach (var c in e.Elements()) Node(dc, c, look); }

    private void Node(DrawingContext dc, XElement e, Look from)
    {
        string name = e.Name.LocalName;
        if (name is "defs" or "style" or "title" or "desc" or "metadata" or "symbol" or "clipPath" or "mask" or "marker" or "pattern" or "linearGradient" or "radialGradient" or "filter" or "script") return;
        Look s = Style(e, from);
        if (s.Get("display", "") == "none" || _deep > 40) return;
        int pops = 0;
        if (A(e, "transform") is string t) { dc.PushTransform(new MatrixTransform(Matrix(t))); pops++; }
        double fade = Num(s.Get("opacity", "1"), 1);
        if (fade < 1) { dc.PushOpacity(fade); pops++; }
        if (Ref(s.Get("clip-path", "")) is { } clip && Clip(clip) is { } cg) { dc.PushClip(cg); pops++; }
        s.Remove("opacity"); s.Remove("clip-path");
        _deep++;
        switch (name)
        {
            case "g": case "a": case "switch": Children(dc, e, s); break;
            case "svg":
                double[] vb = Nums(A(e, "viewBox"));
                var m = System.Windows.Media.Matrix.Identity;
                if (vb.Length == 4 && vb[2] > 0 && vb[3] > 0) { double kw = Len(A(e, "width"), vb[2], vb[2]) / vb[2], kh = Len(A(e, "height"), vb[3], vb[3]) / vb[3], k = Math.Min(kw, kh); m = new Matrix(k, 0, 0, k, -vb[0] * k, -vb[1] * k); }
                m.Translate(N(e, "x"), N(e, "y"));
                dc.PushTransform(new MatrixTransform(m)); Children(dc, e, s); dc.Pop(); break;
            case "use":
                if (Link(e) is { } target)
                {
                    dc.PushTransform(new TranslateTransform(N(e, "x"), N(e, "y")));
                    if (target.Name.LocalName == "symbol")
                    {
                        double[] b = Nums(A(target, "viewBox"));
                        double k = b.Length == 4 && A(e, "width") != null ? Math.Min(N(e, "width") / b[2], Len(A(e, "height"), N(e, "width"), 1) / b[3]) : 1;
                        dc.PushTransform(new MatrixTransform(k, 0, 0, k, b.Length == 4 ? -b[0] * k : 0, b.Length == 4 ? -b[1] * k : 0));
                        Children(dc, target, Style(target, s)); dc.Pop();
                    }
                    else Node(dc, target, s);
                    dc.Pop();
                }
                break;
            case "text": Words(dc, e, s); break;
            case "image": Bitmap(dc, e); break;
            default: if (Shape(e, s) is { } g) dc.DrawGeometry(name == "line" ? null : Paint(s, "fill", "black", g), Stroke(s, g), g); break;
        }
        _deep--;
        while (pops-- > 0) dc.Pop();
    }

    private Geometry Shape(XElement e, Look s)
    {
        switch (e.Name.LocalName)
        {
            case "path": return Path(A(e, "d") ?? "", s.Get("fill-rule", "") == "evenodd");
            case "rect":
                double rx = N(e, "rx"), ry = N(e, "ry"); if (rx == 0) rx = ry; if (ry == 0) ry = rx;
                double w = N(e, "width"), h = N(e, "height");
                return w > 0 && h > 0 ? new RectangleGeometry(new Rect(N(e, "x"), N(e, "y"), w, h), Math.Min(rx, w / 2), Math.Min(ry, h / 2)) : null;
            case "circle": return new EllipseGeometry(new Point(N(e, "cx"), N(e, "cy")), N(e, "r"), N(e, "r"));
            case "ellipse": return new EllipseGeometry(new Point(N(e, "cx"), N(e, "cy")), N(e, "rx"), N(e, "ry"));
            case "line": return new LineGeometry(new Point(N(e, "x1"), N(e, "y1")), new Point(N(e, "x2"), N(e, "y2")));
            case "polyline": case "polygon":
                double[] p = Nums(A(e, "points")); if (p.Length < 4) return null;
                var g = new StreamGeometry { FillRule = s.Get("fill-rule", "") == "evenodd" ? FillRule.EvenOdd : FillRule.Nonzero };
                using (var c = g.Open()) { c.BeginFigure(new Point(p[0], p[1]), true, e.Name.LocalName == "polygon"); for (int i = 2; i + 1 < p.Length; i += 2) c.LineTo(new Point(p[i], p[i + 1]), true, true); }
                return g;
        }
        return null;
    }

    private static Geometry Path(string d, bool evenOdd)
    {
        var g = new StreamGeometry { FillRule = evenOdd ? FillRule.EvenOdd : FillRule.Nonzero };
        using var c = g.Open();
        int i = 0; char cmd = ' ', was = ' '; Point at = new Point(), start = at, hand = at; bool open = false;
        bool More() { while (i < d.Length && (d[i] <= ' ' || d[i] == ',')) i++; return i < d.Length; }
        double F()
        {
            More(); int a = i;
            if (i < d.Length && d[i] is '+' or '-') i++;
            bool dot = false;
            for (; i < d.Length; i++)
            {
                char q = d[i];
                if (q >= '0' && q <= '9') continue;
                if (q == '.' && !dot) { dot = true; continue; }
                if (q is 'e' or 'E' && i + 1 < d.Length && (char.IsDigit(d[i + 1]) || d[i + 1] is '-' or '+')) { i++; dot = true; continue; }
                break;
            }
            if (i == a) i++; // skip what makes no sense rather than loop on it
            return double.TryParse(d.Substring(a, Math.Min(i, d.Length) - a), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
        }
        bool Flag() { More(); return i < d.Length && d[i++] == '1'; } // two flags may be written as 01, without a space
        while (More())
        {
            if (char.IsLetter(d[i])) cmd = d[i++]; else if (cmd is 'z' or 'Z' or ' ') { i++; continue; } else if (cmd == 'M') cmd = 'L'; else if (cmd == 'm') cmd = 'l';
            bool rel = char.IsLower(cmd); char up = char.ToUpperInvariant(cmd);
            Point P() { double x = F(), y = F(); return rel ? new Point(at.X + x, at.Y + y) : new Point(x, y); }
            if (up != 'M' && up != 'Z' && !open) { c.BeginFigure(at, true, false); start = at; open = true; }
            switch (up)
            {
                case 'M': at = start = P(); c.BeginFigure(at, true, false); open = true; break;
                case 'L': at = P(); c.LineTo(at, true, true); break;
                case 'H': { double x = F(); at = new Point(rel ? at.X + x : x, at.Y); c.LineTo(at, true, true); break; }
                case 'V': { double y = F(); at = new Point(at.X, rel ? at.Y + y : y); c.LineTo(at, true, true); break; }
                case 'C': { Point p = P(); hand = P(); at = P(); c.BezierTo(p, hand, at, true, true); break; }
                case 'S': { Point p = was is 'C' or 'S' ? new Point(2 * at.X - hand.X, 2 * at.Y - hand.Y) : at; hand = P(); at = P(); c.BezierTo(p, hand, at, true, true); break; }
                case 'Q': hand = P(); at = P(); c.QuadraticBezierTo(hand, at, true, true); break;
                case 'T': hand = was is 'Q' or 'T' ? new Point(2 * at.X - hand.X, 2 * at.Y - hand.Y) : at; at = P(); c.QuadraticBezierTo(hand, at, true, true); break;
                case 'A': { double rx = Math.Abs(F()), ry = Math.Abs(F()), a = F(); bool big = Flag(), cw = Flag(); at = P(); if (rx == 0 || ry == 0) c.LineTo(at, true, true); else c.ArcTo(at, new Size(rx, ry), a, big, cw ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, true); break; }
                case 'Z': c.LineTo(start, true, true); at = start; open = false; break;
                default: i++; break;
            }
            was = up;
        }
        return g;
    }

    private Geometry Clip(XElement e)
    {
        var all = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var c in e.Elements()) if (Shape(c.Name.LocalName == "use" ? Link(c) ?? c : c, Style(c, new Look())) is { } g) { if (A(c, "transform") is string t) { g = g.Clone(); g.Transform = new MatrixTransform(Matrix(t)); } all.Children.Add(g); }
        return all.Children.Count > 0 && A(e, "clipPathUnits") != "objectBoundingBox" ? all : null;
    }

    private void Words(DrawingContext dc, XElement e, Look s)
    {
        double x = N(e, "x"), y = N(e, "y");
        foreach (var n in e.Nodes())
        {
            Look l = s; string text = null;
            if (n is XText t) text = t.Value;
            else if (n is XElement c && c.Name.LocalName is "tspan" or "a") { c = (XElement)n; l = Style(c, s); text = c.Value; if (A(c, "x") != null) x = N(c, "x"); if (A(c, "y") != null) y = N(c, "y"); x += N(c, "dx"); y += N(c, "dy"); }
            text = Regex.Replace(text ?? "", @"\s+", " "); if (text.Trim().Length == 0) continue;
            string w = l.Get("font-weight", "400"); double size = Len(l.Get("font-size", "16"), 16, 16);
            var weight = w is "bold" or "bolder" ? FontWeights.Bold : int.TryParse(w, out int num) ? FontWeight.FromOpenTypeWeight(Math.Max(1, Math.Min(999, num))) : FontWeights.Normal;
            string family = l.Get("font-family", "Segoe UI").Replace("sans-serif", "Segoe UI").Replace("monospace", "Consolas").Replace("'", "").Replace("\"", "");
            var face = new Typeface(new FontFamily(family), l.Get("font-style", "") == "italic" ? FontStyles.Italic : FontStyles.Normal, weight, FontStretches.Normal);
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Math.Max(.1, size), Brushes.Black, 1);
            string anchor = l.Get("text-anchor", "start"); double at = anchor == "middle" ? x - ft.Width / 2 : anchor == "end" ? x - ft.Width : x;
            var g = ft.BuildGeometry(new Point(at, y - ft.Baseline));
            dc.DrawGeometry(Paint(l, "fill", "black", g), Stroke(l, g), g);
            x += ft.WidthIncludingTrailingWhitespace;
        }
    }

    private void Bitmap(DrawingContext dc, XElement e)
    {
        string h = Href(e); int comma = h.IndexOf(',');
        if (!h.StartsWith("data:image/") || comma < 0 || h.IndexOf("base64", 0, comma, StringComparison.Ordinal) < 0 || h.StartsWith("data:image/svg")) return; // pictures from the web are never fetched
        var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = new MemoryStream(Convert.FromBase64String(h.Substring(comma + 1).Trim())); b.EndInit(); b.Freeze();
        dc.DrawImage(b, new Rect(N(e, "x"), N(e, "y"), Len(A(e, "width"), b.PixelWidth, 1), Len(A(e, "height"), b.PixelHeight, 1)));
    }

    // ---- paint ----

    private Pen Stroke(Look s, Geometry g)
    {
        Brush b = Paint(s, "stroke", "none", g); double w = Len(s.Get("stroke-width", "1"), 1, 1);
        if (b == null || w <= 0) return null;
        PenLineCap cap = s.Get("stroke-linecap", "") switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat };
        var p = new Pen(b, w) { StartLineCap = cap, EndLineCap = cap, DashCap = cap, MiterLimit = Math.Max(1, Num(s.Get("stroke-miterlimit", "4"), 4)), LineJoin = s.Get("stroke-linejoin", "") switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter } };
        double[] dash = Nums(s.Get("stroke-dasharray", ""));
        if (dash.Length > 0 && dash.Sum() > 0) p.DashStyle = new DashStyle(dash.Length % 2 == 0 ? dash.Select(d => d / w) : dash.Concat(dash).Select(d => d / w), Num(s.Get("stroke-dashoffset", "0"), 0) / w);
        return p;
    }

    private Brush Paint(Look s, string what, string other, Geometry g)
    {
        string v = s.Get(what, other).Trim(); double a = Num(s.Get(what + "-opacity", "1"), 1);
        if (Ref(v) is { } e) return Gradient(e, g, a);
        if (v.StartsWith("url(")) { int end = v.IndexOf(')'); v = end > 0 && end + 1 < v.Length ? v.Substring(end + 1).Trim() : "none"; }
        if (v == "currentColor") v = s.Get("color", "black");
        if (v is "none" or "transparent" || Colour(v) is not { } c) return null;
        c.A = (byte)(c.A * Math.Max(0, Math.Min(1, a)));
        return new SolidColorBrush(c);
    }

    private Brush Gradient(XElement e, Geometry g, double alpha)
    {
        var chain = new List<XElement>(); for (var x = e; x != null && chain.Count < 6 && !chain.Contains(x); x = Link(x)) chain.Add(x);
        string Q(string k) => chain.Select(x => A(x, k)).FirstOrDefault(v => v != null);
        double U(string k, double d) => Q(k) is string v ? v.EndsWith("%") ? Num(v.TrimEnd('%'), d * 100) / 100 : Num(v, d) : d;
        var stops = chain.Select(x => x.Elements().Where(c => c.Name.LocalName == "stop").ToList()).FirstOrDefault(l => l.Count > 0); if (stops == null) return null;
        bool user = Q("gradientUnits") == "userSpaceOnUse";
        GradientBrush b;
        if (e.Name.LocalName == "radialGradient")
        {
            double cx = U("cx", .5), cy = U("cy", .5), r = U("r", .5);
            b = new RadialGradientBrush { Center = new Point(cx, cy), RadiusX = r, RadiusY = r, GradientOrigin = new Point(U("fx", cx), U("fy", cy)) };
        }
        else if (e.Name.LocalName == "linearGradient") b = new LinearGradientBrush { StartPoint = new Point(U("x1", 0), U("y1", 0)), EndPoint = new Point(U("x2", 1), U("y2", 0)) };
        else return null;
        b.MappingMode = user ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox;
        b.SpreadMethod = Q("spreadMethod") switch { "reflect" => GradientSpreadMethod.Reflect, "repeat" => GradientSpreadMethod.Repeat, _ => GradientSpreadMethod.Pad };
        if (Q("gradientTransform") is string t) { if (user) b.Transform = new MatrixTransform(Matrix(t)); else b.RelativeTransform = new MatrixTransform(Matrix(t)); }
        foreach (var x in stops)
        {
            Look s = Style(x, new Look()); string v = s.Get("stop-color", "black"); if (v == "currentColor") v = "black";
            Color c = Colour(v) ?? Colors.Black; c.A = (byte)(c.A * Num(s.Get("stop-opacity", "1"), 1) * alpha);
            string o = A(x, "offset") ?? "0"; b.GradientStops.Add(new GradientStop(c, o.EndsWith("%") ? Num(o.TrimEnd('%'), 0) / 100 : Num(o, 0)));
        }
        return b;
    }

    private static Color? Colour(string v)
    {
        v = v.Trim();
        if (v.StartsWith("rgb"))
        {
            string[] p = v.Substring(v.IndexOf('(') + 1).TrimEnd(')').Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries); if (p.Length < 3) return null;
            byte B(string q) => (byte)Math.Max(0, Math.Min(255, q.EndsWith("%") ? Num(q.TrimEnd('%'), 0) * 2.55 : Num(q, 0)));
            return Color.FromArgb(p.Length > 3 ? (byte)(255 * Math.Max(0, Math.Min(1, p[3].EndsWith("%") ? Num(p[3].TrimEnd('%'), 100) / 100 : Num(p[3], 1)))) : (byte)255, B(p[0]), B(p[1]), B(p[2]));
        }
        if (v.StartsWith("#") && v.Length == 5) v = "#" + v[4] + v[1] + v[2] + v[3];
        if (v.StartsWith("#") && v.Length == 9) v = "#" + v.Substring(7) + v.Substring(1, 6);
        try { return (Color)ColorConverter.ConvertFromString(v); } catch (FormatException) { return null; }
    }

    // ---- reading ----

    private static readonly string[] Props = "fill stroke stroke-width stroke-linecap stroke-linejoin stroke-miterlimit stroke-dasharray stroke-dashoffset fill-opacity stroke-opacity opacity fill-rule clip-path color display font-size font-family font-weight font-style text-anchor stop-color stop-opacity".Split(' ');

    private Look Style(XElement e, Look from)
    {
        var s = new Look(from); s.Remove("opacity"); s.Remove("clip-path"); s.Remove("display");
        void Set(string k, string v) { if (v != "inherit") s[k] = v; }
        foreach (string p in Props) if (A(e, p) is string v) Set(p, v);
        if (_rules.Count > 0)
        {
            string[] mine = (A(e, "class") ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); string id = A(e, "id");
            foreach (var r in _rules) if (r.Key == e.Name.LocalName || r.Key == "*" || (r.Key[0] == '.' && mine.Contains(r.Key.Substring(1))) || (r.Key[0] == '#' && r.Key.Substring(1) == id)) foreach (var p in r.Value) Set(p.Key, p.Value);
        }
        if (A(e, "style") is string css) foreach (var p in Pairs(css)) Set(p.Key, p.Value);
        return s;
    }

    private void Rules(string css)
    {
        foreach (Match m in Regex.Matches(Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline), @"([^{}]+)\{([^{}]*)\}"))
            foreach (string sel in m.Groups[1].Value.Split(',')) if (sel.Trim().Length > 0) _rules.Add(new KeyValuePair<string, Dictionary<string, string>>(sel.Trim(), Pairs(m.Groups[2].Value)));
    }

    private static Dictionary<string, string> Pairs(string css)
    {
        var d = new Dictionary<string, string>();
        foreach (string p in css.Split(';')) { int c = p.IndexOf(':'); if (c > 0) d[p.Substring(0, c).Trim()] = p.Substring(c + 1).Replace("!important", "").Trim(); }
        return d;
    }

    private static string A(XElement e, string name) => e.Attribute(name)?.Value;
    private static double N(XElement e, string name) => Len(A(e, name), 0, 100);
    private static string Href(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value ?? "";
    private XElement Link(XElement e) { string h = Href(e); return h.StartsWith("#") && _ids.TryGetValue(h.Substring(1), out var t) ? t : null; }
    private XElement Ref(string v) { var m = Regex.Match(v, @"^url\(\s*['""]?#([^'"")]+)['""]?\s*\)"); return m.Success && _ids.TryGetValue(m.Groups[1].Value, out var e) ? e : null; }
    private static double Num(string v, double d) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : d;

    private static double Len(string v, double other, double whole)
    {
        if (v == null) return other;
        var m = Regex.Match(v.Trim(), @"^([-+.\deE]+?)(px|pt|pc|mm|cm|in|em|rem|ex|%)?$"); if (!m.Success) return other;
        double n = Num(m.Groups[1].Value, other);
        return m.Groups[2].Value switch { "pt" => n * 4 / 3, "pc" => n * 16, "mm" => n * 96 / 25.4, "cm" => n * 96 / 2.54, "in" => n * 96, "em" or "rem" => n * 16, "ex" => n * 8, "%" => n * whole / 100, _ => n };
    }

    private static double[] Nums(string s) => s == null ? new double[0] : Regex.Matches(s, @"[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?").Cast<Match>().Select(m => Num(m.Value, 0)).ToArray();

    private static Matrix Matrix(string s)
    {
        var all = System.Windows.Media.Matrix.Identity;
        foreach (Match m in Regex.Matches(s, @"(\w+)\s*\(([^)]*)\)"))
        {
            double[] v = Nums(m.Groups[2].Value); var x = System.Windows.Media.Matrix.Identity; if (v.Length == 0) continue;
            switch (m.Groups[1].Value)
            {
                case "matrix": if (v.Length == 6) x = new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]); break;
                case "translate": x.Translate(v[0], v.Length > 1 ? v[1] : 0); break;
                case "scale": x.Scale(v[0], v.Length > 1 ? v[1] : v[0]); break;
                case "rotate": if (v.Length > 2) x.RotateAt(v[0], v[1], v[2]); else x.Rotate(v[0]); break;
                case "skewX": x.Skew(v[0], 0); break;
                case "skewY": x.Skew(0, v[0]); break;
            }
            all = x * all;
        }
        return all;
    }
}
