using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace QuackDroid;

/// <summary>One line of what is known about a device.</summary>
/// <summary>Accent colours, shaded from one base so that text stays readable in both themes.</summary>
static class Accents
{
    public const string Windows = "Windows";
    public static readonly (string Name, string Base)[] All =
        [("Green", "#0F6B54"), ("Blue", "#1F5FBF"), ("Purple", "#6B3FB8"), ("Pink", "#B0306A"), ("Orange", "#A8500F"), ("Grey", "#4A5560"), (Windows, null)];

    public static double Contrast(Color a, Color b)
    {
        static double Channel(byte c) { var x = c / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double Light(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static Color Mix(Color a, Color b, double part) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));

    /// <summary>Moves a colour towards another until it can be read against the background.</summary>
    static Color Readable(Color c, Color towards, Color background)
    {
        for (var i = 0; i < 20 && Contrast(c, background) < 4.5; i++) c = Mix(c, towards, 0.1);
        return Contrast(c, background) < 4.5 ? towards : c;
    }

    /// <param name="page">The background the accent's text sits on.</param>
    public static (Color Accent, Color Ink, Color Selected, Color OnSoft) Shades(Color basis, bool dark, Color page)
    {
        var accent = Readable(basis, Colors.Black, Colors.White);
        var ink = dark ? Readable(basis, Colors.White, Mix(page, accent, 0.45)) : accent;
        return (accent, ink, Mix(page, accent, dark ? 0.45 : 0.16), Readable(Mix(Colors.White, accent, 0.14), Colors.White, accent));
    }
}
