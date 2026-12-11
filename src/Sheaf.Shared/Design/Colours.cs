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
