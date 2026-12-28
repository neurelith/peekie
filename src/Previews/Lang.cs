using System;
using System.Collections.Generic;
using System.Text;

namespace Peekie;

internal struct Span { public int At, Len, Kind; }

/// <summary>Just enough grammar to colour a file: words, strings, numbers, comments and names.</summary>
internal sealed class Lang
{
    private const int Word = 1, Str = 2, Num = 3, Note = 4, Name = 5;
    private readonly HashSet<string> _words;
    private readonly string _line, _open, _close, _quotes;
    private readonly bool _markup, _long, _keys;

    private Lang(string words, string line, string open, string close, string quotes, bool markup = false, bool longStrings = false, bool keys = false, bool anyCase = false)
    {
        _words = new HashSet<string>(words.Split(' '), anyCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _line = line; _open = open; _close = close; _quotes = quotes; _markup = markup; _long = longStrings; _keys = keys;
    }

    private const string C = "abstract as async await base bool break byte case catch char class const constexpr continue default defer delegate delete do double else enum event explicit export extends extern false final finally float fn for foreach from func function get go if impl implements import in include init inline int interface internal is let long loop match mod mut namespace new nil null operator out override package params private protected pub public readonly record ref return sealed self set short signed sizeof static string struct super switch template this throw trait true try type typedef typename typeof union unsafe unsigned use using val var virtual void volatile when where while with yield undefined";
    private static readonly Dictionary<string, Lang> Map = Build();

    public static Lang For(string ext) => Map.TryGetValue(ext, out var l) ? l : null;
    public static bool Knows(string ext) => Map.ContainsKey(ext);

    private static Dictionary<string, Lang> Build()
    {
        var m = new Dictionary<string, Lang>(StringComparer.OrdinalIgnoreCase);
        void Add(string exts, Lang l) { foreach (string e in exts.Split(' ')) m["." + e] = l; }
        Add("cs c h cpp cc cxx hpp hh java kt kts swift go rs scala dart m mm glsl hlsl shader ino zig v proto", new Lang(C, "//", "/*", "*/", "\"'"));
        Add("js jsx ts tsx mjs cjs vue svelte groovy gradle php", new Lang(C + " echo elseif endif", "//", "/*", "*/", "\"'`"));
        Add("css scss less sass", new Lang("important media import from to and not only", "//", "/*", "*/", "\"'", keys: true));
        Add("py pyi pyw ipynb", new Lang("False None True and as assert async await break class continue def del elif else except finally for from global if import in is lambda nonlocal not or pass raise return self try while with yield match case print", "#", null, null, "\"'", longStrings: true));
        Add("rb pl r jl ex exs nim coffee", new Lang("begin break case class def defined do else elsif end ensure false for function if in module next nil not or and redo repeat require rescue retry return self super then true undef unless until when while yield my our sub use NULL TRUE FALSE", "#", null, null, "\"'"));
        Add("sh bash zsh fish ps1 psm1 psd1 dockerfile makefile mk cmake", new Lang("if then else elif elseif fi for foreach while do done case esac in function return exit break continue export local param begin process end try catch finally throw switch echo set cd source alias FROM RUN COPY CMD ENV ARG WORKDIR EXPOSE ENTRYPOINT", "#", "<#", "#>", "\"'"));
        Add("yml yaml toml ini cfg conf env properties editorconfig gitignore gitattributes npmrc", new Lang("true false null yes no on off", "#", null, null, "\"'", keys: true));
        Add("json jsonc jsonl ndjson webmanifest geojson", new Lang("true false null", "//", "/*", "*/", "\"", keys: true));
        Add("sql", new Lang("select from where insert into values update set delete create table alter drop index view join left right inner outer full on as and or not null is in like between group by order having limit offset union all distinct primary key foreign references default case when then else end begin commit rollback int integer text varchar char date timestamp boolean if exists with", "--", "/*", "*/", "'\"", anyCase: true));
        Add("bat cmd", new Lang("echo set if else for in do goto call exit not exist defined errorlevel pause setlocal endlocal shift start rem off on", "::", null, null, "\"", anyCase: true));
        Add("lua hs elm", new Lang("and break do else elseif end false for function goto if in local nil not or repeat return then true until while module where let import data type class instance of case", "--", null, null, "\"'"));
        Add("tex bib", new Lang("begin end", "%", null, null, ""));
        Add("html htm xml xaml svg csproj vbproj fsproj props targets config resx plist manifest xsd xsl xslt fcpxml rss atom", new Lang("", null, "<!--", "-->", "", markup: true));
        return m;
    }

    /// <summary>Colours one line. Returns what the next line starts inside of.</summary>
    public byte Scan(string s, byte st, List<Span> o)
    {
        int i = 0;
        void Put(int a, int b, int kind) { if (o != null && b > a) o.Add(new Span { At = a, Len = b - a, Kind = kind }); }
        while (i < s.Length)
        {
            int a = i;
            if (st is 1 or 2 or 3)
            {
                string end = st == 1 ? _close : st == 2 ? "\"\"\"" : "'''";
                int e = s.IndexOf(end, i, StringComparison.Ordinal);
                i = e < 0 ? s.Length : e + end.Length;
                Put(a, i, st == 1 ? Note : Str);
                if (e < 0) return st;
                st = 0; continue;
            }
            if (st == 4) // `text over many lines`
            {
                while (i < s.Length && s[i] != '`') i += s[i] == '\\' ? 2 : 1;
                bool shut = i < s.Length; i = Math.Min(s.Length, i + 1);
                Put(a, i, Str);
                if (!shut) return st;
                st = 0; continue;
            }
            if (_open != null && At(s, i, _open)) { st = 1; i += _open.Length; Put(a, i, Note); continue; }
            char c = s[i];
            if (_markup)
            {
                if (st != 5) { i = s.IndexOf('<', i); if (i < 0) return 0; if (At(s, i, _open)) continue; a = i++; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || "/?!:-_.".IndexOf(s[i]) >= 0)) i++; Put(a, i, Word); st = 5; continue; }
                if (c == '>') { Put(i, ++i, Word); st = 0; continue; }
                if (c is '"' or '\'') { int e = s.IndexOf(c, i + 1); i = e < 0 ? s.Length : e + 1; Put(a, i, Str); continue; }
                if (char.IsLetter(c)) { while (i < s.Length && (char.IsLetterOrDigit(s[i]) || ":-_.".IndexOf(s[i]) >= 0)) i++; Put(a, i, Name); continue; }
                i++; continue;
            }
            if (_line != null && At(s, i, _line) && (_line != "#" || i == 0 || s[i - 1] <= ' ') && (_line != "//" || i == 0 || s[i - 1] != ':')) { Put(i, s.Length, Note); return 0; }
            if (_long && (At(s, i, "\"\"\"") || At(s, i, "'''"))) { st = (byte)(c == '"' ? 2 : 3); i += 3; Put(a, i, Str); continue; }
            if (_quotes.IndexOf(c) >= 0)
            {
                if (c == '`') { st = 4; i++; Put(a, i, Str); continue; }
                i++; while (i < s.Length && s[i] != c) i += s[i] == '\\' ? 2 : 1;
                i = Math.Min(s.Length, i + 1);
                Put(a, i, _keys && Follows(s, i, ':') ? Name : Str); continue;
            }
            if (c >= '0' && c <= '9') { while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '.' or '_' or '%')) i++; Put(a, i, Num); continue; }
            if (char.IsLetter(c) || c is '_' or '@' or '$')
            {
                i++; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || (_keys && s[i] is '-' or '.'))) i++;
                string w = s.Substring(a, i - a);
                if (_words.Contains(w)) Put(a, i, Word);
                else if (_keys ? Follows(s, i, ':') || Follows(s, i, '=') : Follows(s, i, '(')) Put(a, i, Name);
                continue;
            }
            i++;
        }
        return st;
    }

    private static bool At(string s, int i, string what) => string.CompareOrdinal(s, i, what, 0, what.Length) == 0;
    private static bool Follows(string s, int i, char c) { while (i < s.Length && s[i] == ' ') i++; return i < s.Length && s[i] == c; }
}

internal static class Json
{
    /// <summary>Opens up JSON that was squeezed onto a few long lines. Anything else is left as it was written.</summary>
    public static string Indent(string s)
    {
        int lines = 1; foreach (char c in s) if (c == '\n') lines++;
        if (s.Length / lines < 160) return s;
        var b = new StringBuilder(s.Length * 2);
        int deep = 0; bool str = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (str) { b.Append(c); if (c == '\\' && i + 1 < s.Length) b.Append(s[++i]); else if (c == '"') str = false; continue; }
            if (c <= ' ') continue;
            if (c == '"') { str = true; b.Append(c); }
            else if (c is '{' or '[')
            {
                int n = i + 1; while (n < s.Length && s[n] <= ' ') n++;
                if (n < s.Length && s[n] is '}' or ']') { b.Append(c).Append(s[n]); i = n; }
                else b.Append(c).Append('\n').Append(' ', ++deep * 2);
            }
            else if (c is '}' or ']') b.Append('\n').Append(' ', Math.Max(0, --deep) * 2).Append(c);
            else if (c == ',') b.Append(c).Append('\n').Append(' ', Math.Max(0, deep) * 2);
            else if (c == ':') b.Append(": ");
            else b.Append(c);
        }
        return b.ToString();
    }
}
