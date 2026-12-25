using System.Windows;
using System.Windows.Media;

namespace Gizmo.Themes;

/// <summary>A theme is five colours; every other shade is worked out from them.</summary>
public sealed record Theme(string Name, string Base, string Accent, string Voice, string Monitor)
{
    public const string CustomName = "My colours";

    public static readonly Theme[] All =
    {
        new("Lagoon", "#0F2B30", "#FFC24B", "#FF8370", "#6CC9F2"),
        new("Grape", "#271A3D", "#C9F27B", "#FF8FA8", "#8FC7FF"),
        new("Graphite", "#2A2C30", "#FF9A5C", "#F27D8A", "#7CC4E8"),
        new("Cherry", "#38141F", "#FFB3A1", "#FFD166", "#9AD1F5"),
        new("Midnight", "#121A33", "#7DE3D0", "#FF9B85", "#A9B8FF"),
        new("Sky", "#E9F0F7", "#2F6BED", "#D2453F", "#0C7F93"),
        new("Pistachio", "#EAF3E4", "#2E7D4F", "#C4472E", "#2C6CB0"),
        new("High contrast", "#000000", "#FFE600", "#FF9E9E", "#7FE0FF"),
    };

    public static Color Parse(string? hex, string fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(hex) ? fallback : hex); }
        catch (FormatException) { return (Color)ColorConverter.ConvertFromString(fallback); }
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    public static double Luminance(Color c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    public static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Black or white-ish ink, whichever reads better on a colour.</summary>
    public static Color InkOn(Color c)
    {
        var dark = Color.FromRgb(0x10, 0x18, 0x1C);
        return Contrast(c, dark) >= Contrast(c, Colors.White) ? dark : Colors.White;
    }

    public static Theme Pick(string name, string customBase, string customAccent) =>
        name == CustomName ? new Theme(CustomName, customBase, customAccent, "#FF8370", "#6CC9F2") : All.FirstOrDefault(t => t.Name == name) ?? All[0];

    public void Apply(ResourceDictionary r)
    {
        var ground = Parse(Base, "#0F2B30");
        var ink = InkOn(ground);
        if (ink == Colors.White) ink = Mix(Colors.White, ground, 0.05);
        var accent = Parse(Accent, "#FFC24B");
        void Set(string key, Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            r[key] = b;
        }
        bool light = Luminance(ground) > 0.4;
        Set("Base", ground);
        Set("Surface", Mix(ground, light ? Colors.White : ink, light ? 0.55 : 0.05));
        Set("Raised", Mix(ground, light ? Colors.White : ink, light ? 0.9 : 0.10));
        Set("RaisedHover", Mix(ground, ink, light ? 0.07 : 0.17));
        Set("Well", Mix(ground, light ? ink : Colors.Black, light ? 0.07 : 0.28));
        Set("Line", Mix(ground, ink, 0.2));
        Set("Text", ink);
        Set("Muted", Mix(ground, ink, 0.7));
        Set("Accent", accent);
        Set("AccentHover", Mix(accent, light ? Colors.Black : Colors.White, 0.16));
        Set("OnAccent", InkOn(accent));
        Set("Music", accent);
        // A custom background can swallow the channel colours; nudge them until they show.
        Set("Voice", Readable(Parse(Voice, "#FF8370"), ground, ink));
        Set("Monitor", Readable(Parse(Monitor, "#6CC9F2"), ground, ink));
        Set("Danger", Readable(Color.FromRgb(0xF0, 0x6A, 0x6A), ground, ink));
        r["IsLight"] = light;
    }

    private static Color Readable(Color c, Color on, Color ink)
    {
        for (int i = 0; i < 8 && Contrast(c, on) < 3; i++) c = Mix(c, ink, 0.2);
        return c;
    }
}
