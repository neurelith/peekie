using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Peekie;

/// <summary>Colours and type. Flat fills only: they cost nothing to draw without a graphics chip.</summary>
internal static class Theme
{
    /// <summary>Follows Windows. Set PEEKIE_THEME to light or dark to choose yourself.</summary>
    public static readonly bool Light = Environment.GetEnvironmentVariable("PEEKIE_THEME") is string s ? s == "light" : Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 1;

    public static readonly Brush Back = Pick(0x0D0D11, 0xF4F1EC), Text = Pick(0xECE6DC, 0x131318), Dim = Pick(0x918D9C, 0x696573), Line = Pick(0x2B2B34, 0xD8D3CA), Soft = Pick(0x18181E, 0xEAE6DE);
    public static readonly Brush Accent = Pick(0xC6F432, 0xC6F432), OnAccent = Pick(0x131318, 0x131318), Select = Pick(0x3A4A12, 0xDDF08F);
    /// <summary>Plain, word, string, number, comment, name.</summary>
    public static readonly Brush[] Code = { Text, Pick(0xFF8A3D, 0xB23C08), Pick(0xC6F432, 0x3D6600), Pick(0xB79BFF, 0x5637D8), Pick(0x7F7B8B, 0x7A7584), Pick(0xFF7FA6, 0xB0134F) };

    public static readonly Typeface Sans = Face("Segoe UI Variable Text, Segoe UI, Nirmala UI", FontWeights.Normal), Bold = Face("Segoe UI Variable Text, Segoe UI, Nirmala UI", FontWeights.Bold);
    public static readonly Typeface Heavy = Face("Segoe UI Variable Display, Segoe UI, Nirmala UI", FontWeights.Bold), Mono = Face("Cascadia Mono, Consolas, Nirmala UI", FontWeights.Normal);
    public static readonly Typeface Italic = new Typeface(Sans.FontFamily, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);

    public static double Dpi = 1;

    private static Typeface Face(string f, FontWeight w) => new Typeface(new FontFamily(f), FontStyles.Normal, w, FontStretches.Normal);
    private static Brush Pick(int dark, int light) => Solid(Light ? light : dark);
    public static Brush Solid(int rgb) { var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }

    public static FormattedText Write(string s, Typeface face, double size, Brush c, double width = 0)
    {
        var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, c, null, TextFormattingMode.Display, Dpi) { Trimming = TextTrimming.CharacterEllipsis };
        if (width > 0) { t.MaxTextWidth = width; t.MaxLineCount = 1; }
        return t;
    }

    /// <summary>Rounds to a whole screen dot, so lines stay sharp at any display scale.</summary>
    public static double Snap(double v) => Math.Round(v * Dpi) / Dpi;
    public static void Box(DrawingContext dc, Brush b, double x, double y, double w, double h)
    {
        double l = Snap(x), t = Snap(y);
        dc.DrawRectangle(b, null, new Rect(l, t, Math.Max(1 / Dpi, Snap(x + w) - l), Math.Max(1 / Dpi, Snap(y + h) - t)));
    }

    public static string Bytes(long n)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = n; int i = 0;
        while (v >= 1024 && i < 4) { v /= 1024; i++; }
        return v.ToString(i == 0 || v >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + u[i];
    }
    public static string Count(int n, string one) => n.ToString("N0", CultureInfo.InvariantCulture) + " " + one + (n == 1 ? "" : "s");
}
