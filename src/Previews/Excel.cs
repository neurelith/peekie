using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Peekie;

/// <summary>Reads the start of each sheet and stops, so a million rows open as quickly as ten.</summary>
internal static class Excel
{
    public static Func<View> Load(string path)
    {
        var names = new List<string>(); var parts = new List<string>();
        using (var f = Formats.Share(path)) using (var z = new ZipArchive(f, ZipArchiveMode.Read))
        {
            var links = new Dictionary<string, string>();
            using (var x = PageView.Xml(z, "xl/_rels/workbook.xml.rels")) while (x != null && x.Read()) if (x.LocalName == "Relationship" && x.NodeType == XmlNodeType.Element) links[x.GetAttribute("Id") ?? ""] = x.GetAttribute("Target") ?? "";
            using (var x = PageView.Xml(z, "xl/workbook.xml"))
                while (x != null && x.Read())
                    if (x.LocalName == "sheet" && x.NodeType == XmlNodeType.Element && links.TryGetValue(x.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships") ?? x.GetAttribute("id", "http://purl.oclc.org/ooxml/officeDocument/relationships") ?? "", out string to))
                    { to = to.TrimStart('/'); if (!to.StartsWith("xl/")) to = "xl/" + to; if (z.GetEntry(to) != null) { names.Add(x.GetAttribute("name")); parts.Add(to); } }
        }
        if (parts.Count == 0) throw new Sorry("There are no sheets inside this file.");
        Table first = Sheet(path, parts[0], names.Count);
        return () => new TableView(names.ToArray(), i => Sheet(path, parts[i], names.Count), first);
    }

    private static Table Sheet(string path, string part, int sheets)
    {
        using var f = Formats.Share(path); using var z = new ZipArchive(f, ZipArchiveMode.Read);
        bool[] dates = Dates(z);
        var rows = new List<string[]>(); var shared = new List<(string[] row, int col, int id)>(); int wide = 0; bool more = false;
        using (var x = PageView.Xml(z, part))
        {
            string[] row = null; int col = 0; string type = ""; int style = 0;
            bool go = x.Read();
            while (go)
            {
                if (x.NodeType == XmlNodeType.Element && x.LocalName == "row")
                {
                    int number = int.TryParse(x.GetAttribute("r"), out int r) ? r : rows.Count + 1;
                    if (number > TableView.MaxRows + 1 || rows.Count > TableView.MaxRows) { more = true; break; }
                    while (rows.Count < number - 1) rows.Add(new string[0]);
                    row = new string[TableView.MaxCols]; col = -1; rows.Add(row);
                }
                else if (x.NodeType == XmlNodeType.Element && x.LocalName == "c" && row != null)
                {
                    string at = x.GetAttribute("r"); col = at != null ? Column(at) : col + 1; type = x.GetAttribute("t") ?? ""; style = int.TryParse(x.GetAttribute("s"), out int s) ? s : 0;
                }
                else if (x.NodeType == XmlNodeType.Element && x.LocalName is "v" or "t" && row != null)
                {
                    bool inline = x.LocalName == "t"; string v = x.ReadElementContentAsString();
                    if (col >= 0 && col < TableView.MaxCols)
                    {
                        wide = Math.Max(wide, col + 1);
                        if (inline) row[col] += v;
                        else if (type == "s") { if (int.TryParse(v, out int id)) shared.Add((row, col, id)); }
                        else row[col] = type == "b" ? v == "1" ? "yes" : "no" : type is "" or "n" ? Number(v, style < dates.Length && dates[style]) : v;
                    }
                    continue; // already standing on the next element
                }
                go = x.Read();
            }
        }
        Fill(z, shared);
        while (rows.Count > 0 && rows[rows.Count - 1].All(string.IsNullOrEmpty)) rows.RemoveAt(rows.Count - 1);
        while (rows.Count > 1 && rows[0].All(string.IsNullOrEmpty)) rows.RemoveAt(0);
        var t = new Table { Head = new string[wide] };
        for (int c = 0; c < wide; c++) t.Head[c] = rows.Count > 1 && c < rows[0].Length && !string.IsNullOrEmpty(rows[0][c]) ? rows[0][c] : Letter(c);
        t.Rows = rows.Count > 1 ? rows.Skip(1).ToList() : rows;
        t.Meta = (sheets > 1 ? Theme.Count(sheets, "sheet") + "  " : "") + Theme.Count(t.Rows.Count, "row") + (more ? " shown" : "") + "  " + Theme.Bytes(f.Length);
        return t;
    }

    /// <summary>Excel keeps every text once, in one long list. Read it only as far as this sheet needs.</summary>
    private static void Fill(ZipArchive z, List<(string[] row, int col, int id)> cells)
    {
        if (cells.Count == 0) return;
        cells.Sort((a, b) => a.id.CompareTo(b.id));
        using var x = PageView.Xml(z, "xl/sharedStrings.xml"); if (x == null) return;
        int id = -1, next = 0; var b = new StringBuilder(); bool go = x.Read(), hint = false;
        while (go && next < cells.Count)
        {
            if (x.NodeType == XmlNodeType.Element && x.LocalName == "si") { id++; b.Clear(); if (x.IsEmptyElement) while (next < cells.Count && cells[next].id <= id) next++; }
            else if (x.LocalName == "rPh") hint = x.NodeType == XmlNodeType.Element && !x.IsEmptyElement; // how to pronounce it, not part of it
            else if (x.NodeType == XmlNodeType.Element && x.LocalName == "t") { string v = x.ReadElementContentAsString(); if (!hint) b.Append(v); continue; }
            else if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "si") while (next < cells.Count && cells[next].id <= id) { cells[next].row[cells[next].col] = b.ToString(); next++; }
            go = x.Read();
        }
    }

    /// <summary>Which cell styles mean a date. In the file itself a date is only a number.</summary>
    private static bool[] Dates(ZipArchive z)
    {
        var own = new Dictionary<int, bool>(); var o = new List<bool>(); bool cells = false;
        using var x = PageView.Xml(z, "xl/styles.xml");
        while (x != null && x.Read())
        {
            if (x.LocalName == "cellXfs") cells = x.NodeType == XmlNodeType.Element;
            if (x.NodeType != XmlNodeType.Element) continue;
            if (x.LocalName == "numFmt" && int.TryParse(x.GetAttribute("numFmtId"), out int id)) own[id] = Regex.IsMatch(Regex.Replace(x.GetAttribute("formatCode") ?? "", "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", ""), "[ymdhs]", RegexOptions.IgnoreCase);
            if (cells && x.LocalName == "xf") { int.TryParse(x.GetAttribute("numFmtId"), out int n); o.Add(n is >= 14 and <= 22 or >= 45 and <= 47 || (own.TryGetValue(n, out bool d) && d)); }
        }
        return o.ToArray();
    }

    private static string Number(string v, bool date)
    {
        if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return v;
        if (date && d >= 0 && d < 2958466)
        {
            if (d < 1) return DateTime.FromOADate(d).ToString("HH:mm", CultureInfo.InvariantCulture);
            var t = DateTime.FromOADate(d); return t.ToString(d % 1 == 0 ? "d MMM yyyy" : "d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        }
        return v.IndexOf('.') >= 0 ? d.ToString("0.##########", CultureInfo.InvariantCulture) : v; // 0.30000000000000004 is 0.3
    }

    private static int Column(string at) { int c = 0; foreach (char q in at) { if (q < 'A' || q > 'Z') break; c = c * 26 + q - 'A' + 1; } return c - 1; }
    private static string Letter(int c) { string s = ""; for (c++; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s; return s; }
}
