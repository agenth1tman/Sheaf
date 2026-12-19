using System.Globalization;

namespace Sheaf.Shared.Design;

/// <summary>A colour as hue (0 to 360), saturation and value (0 to 1), the way a colour picker's square and strip show it.</summary>
public readonly record struct Hsv(double H, double S, double V)
{
    public static Hsv From(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        double h = delta == 0 ? 0 : max == r ? 60 * ((g - b) / delta % 6) : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        return new Hsv(h < 0 ? h + 360 : h, max == 0 ? 0 : delta / max, max);
    }

    /// <summary>The colour, fully opaque.</summary>
    public Color ToColor()
    {
        double h = (H % 360 + 360) % 360 / 60, s = Math.Clamp(S, 0, 1), v = Math.Clamp(V, 0, 1);
        double c = v * s, x = c * (1 - Math.Abs(h % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)h switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromArgb(Byte(r + m), Byte(g + m), Byte(b + m));
    }

    static int Byte(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);
}

/// <summary>Colours partway from one to another, as a fade between two states shows them.</summary>
public static class ColourMix
{
    /// <summary>
    /// Mixed with transparency taken into account (premultiplied), so a fade from clear to grey only gains grey: a
    /// clear colour is "nothing", not white or black. A plain mix of clear (#00FFFFFF) and dark grey passes through a
    /// light grey brighter than either end, which flashes.
    /// </summary>
    public static Color Between(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        double fa = from.A / 255.0, ta = to.A / 255.0, alpha = fa + (ta - fa) * t;
        if (alpha <= 1e-6) return Color.FromArgb(0, to.R, to.G, to.B);
        int Channel(byte f, byte c) => (int)Math.Round(Math.Clamp((f * fa + (c * ta - f * fa) * t) / alpha, 0, 255));
        return Color.FromArgb((int)Math.Round(alpha * 255), Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }
}

/// <summary>How readable one colour is on another, as WCAG measures it.</summary>
public static class Contrast
{
    /// <summary>From 1 (no difference) to 21 (black on white). Body text needs 4.5, large text and icons 3.</summary>
    public static double Ratio(Color foreground, Color background)
    {
        double a = Luminance(Over(foreground, background)), b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>A see-through colour as it looks on an opaque one.</summary>
    public static Color Over(Color top, Color under)
    {
        double t = top.A / 255.0;
        return Color.FromArgb((int)Math.Round(top.R * t + under.R * (1 - t)), (int)Math.Round(top.G * t + under.G * (1 - t)), (int)Math.Round(top.B * t + under.B * (1 - t)));
    }

    static double Luminance(Color color) => 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);

    static double Channel(byte value)
    {
        double c = value / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}

/// <summary>Colours written as hex codes (#RRGGBB), as people type them into a picker.</summary>
public static class ColourCode
{
    public static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>
    /// The colour a typed code means: six hex digits, or three as shorthand (#F80 is #FF8800), with or without the #.
    /// Null for anything else.
    /// </summary>
    public static Color? Parse(string? text)
    {
        string digits = (text ?? "").Trim().TrimStart('#');
        if (digits.Length == 3) digits = string.Concat(digits.Select(digit => $"{digit}{digit}"));
        return digits.Length == 6 && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)
            ? Color.FromArgb(255, Color.FromArgb(rgb))
            : null;
    }
}
