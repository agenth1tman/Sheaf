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
