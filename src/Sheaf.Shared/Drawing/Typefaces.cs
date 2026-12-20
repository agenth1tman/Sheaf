using Sheaf.Core.Fonts;
using SkiaSharp;

namespace Sheaf.Shared.Drawing;

/// <summary>
/// The typefaces text boxes are drawn in: Sheaf's own Geist, Geist Mono and Sacramento from the core's embedded
/// files, so a page looks the same everywhere, and other families from the system. Made once each.
/// </summary>
public static class Typefaces
{
    static readonly Dictionary<(string Family, bool Bold, bool Italic), SKTypeface> Made = [];
    static readonly Lock Gate = new();

    /// <summary>The typeface for a family; one without an italic is slanted when drawn (see <see cref="NeedsSlant"/>).</summary>
    public static SKTypeface Get(string family, bool bold, bool italic)
    {
        lock (Gate)
        {
            if (Made.TryGetValue((family, bold, italic), out SKTypeface? kept)) return kept;
            SKTypeface typeface = family switch
            {
                "Geist" => Embedded(bold ? EmbeddedFonts.Bold : EmbeddedFonts.Regular),
                "Geist Mono" => Embedded(bold ? EmbeddedFonts.MonoMedium : EmbeddedFonts.Mono),
                "Sacramento" => Embedded(EmbeddedFonts.Signature),
                _ => System(family, bold, italic),
            };
            Made[(family, bold, italic)] = typeface;
            return typeface;
        }
    }

    static readonly Dictionary<int, SKTypeface?> Fallbacks = [];

    /// <summary>
    /// How wide text is in a font, letters the font lacks measured in a system font that has them (Android has no one
    /// font with every symbol, and a box's own font may lack Greek).
    /// </summary>
    public static float Measure(SKFont font, string text)
    {
        if (font.ContainsGlyphs(text)) return font.MeasureText(text);
        float width = 0;
        foreach (var (part, typeface) in Parts(font, text))
        {
            using SKFont other = Like(font, typeface);
            width += other.MeasureText(part);
        }
        return width;
    }

    /// <summary>Draws text on its baseline, letters the font lacks in a system font that has them (as <see cref="Measure"/>).</summary>
    public static void Draw(SKCanvas canvas, string text, float x, float baseline, SKFont font, SKPaint paint)
    {
        if (font.ContainsGlyphs(text))
        {
            canvas.DrawText(text, x, baseline, font, paint);
            return;
        }
        foreach (var (part, typeface) in Parts(font, text))
        {
            using SKFont other = Like(font, typeface);
            canvas.DrawText(part, x, baseline, other, paint);
            x += other.MeasureText(part);
        }
    }

    static SKFont Like(SKFont font, SKTypeface typeface) =>
        new(typeface, font.Size) { Subpixel = font.Subpixel, Edging = font.Edging, SkewX = font.SkewX, Embolden = font.Embolden };

    /// <summary>The text in stretches, each in the font's own typeface or in one that has its letters.</summary>
    static List<(string Part, SKTypeface Typeface)> Parts(SKFont font, string text)
    {
        var parts = new List<(string, SKTypeface)>();
        var run = new System.Text.StringBuilder();
        SKTypeface? current = null;
        foreach (System.Text.Rune rune in text.EnumerateRunes())
        {
            SKTypeface typeface = font.Typeface.ContainsGlyph(rune.Value) ? font.Typeface : FallbackFor(rune.Value, font.Typeface) ?? font.Typeface;
            if (current is not null && typeface != current)
            {
                parts.Add((run.ToString(), current));
                run.Clear();
            }
            current = typeface;
            run.Append(rune.ToString());
        }
        if (current is not null && run.Length > 0) parts.Add((run.ToString(), current));
        return parts;
    }

    static SKTypeface? FallbackFor(int letter, SKTypeface like)
    {
        lock (Gate)
        {
            if (!Fallbacks.TryGetValue(letter, out SKTypeface? found))
                Fallbacks[letter] = found = SKFontManager.Default.MatchCharacter(like.FamilyName, like.FontStyle, null, letter);
            return found;
        }
    }

    /// <summary>Whether text in this typeface must be slanted to look italic, as the saved PDF slants it.</summary>
    public static bool NeedsSlant(SKTypeface typeface, bool italic) => italic && !typeface.IsItalic;

    static SKTypeface Embedded(string file) => SKTypeface.FromData(SKData.CreateCopy(EmbeddedFonts.Read(file))) ?? SKTypeface.Default;

    static SKTypeface System(string family, bool bold, bool italic)
    {
        if (Core.Fonts.SystemFonts.Find(family, bold, italic) is { } file && SKTypeface.FromFile(file.Path) is { } fromFile) return fromFile;
        var style = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        SKTypeface? named = SKTypeface.FromFamilyName(family, style);
        // A family the system doesn't have falls back to Geist rather than whatever Skia picks.
        return named is not null && named.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase) ? named : Get("Geist", bold, italic);
    }
}
