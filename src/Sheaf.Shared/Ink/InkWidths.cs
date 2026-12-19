using Sheaf.Core.Editing;

namespace Sheaf.Shared.Ink;

/// <summary>
/// What a pen's width means on a page. Ink is part of the page, as in notebook apps and Procreate: it zooms with the
/// page and keeps its weight against it whatever zoom it was written at. A width is "as it looks on an A4 page", so a
/// stroke on a bigger page is stored wider in proportion: the widest pen on a broadsheet PDF looks as bold against
/// its page as on A4, rather than a hairline. A4 and Letter are unchanged, so files from 1.2 look the same.
/// </summary>
public static class InkWidths
{
    /// <summary>A4's short side in points: the page widths are measured against.</summary>
    public const float Reference = 595;

    public const float Smallest = 0.5f, Largest = 8;

    /// <summary>How much wider than chosen a stroke is stored on a page this size.</summary>
    public static float Scale(float width, float height)
    {
        float side = Math.Min(Math.Abs(width), Math.Abs(height));
        if (side <= 0) return 1;
        float scale = side / Reference;
        // Letter (612) and A4 are the same page to the eye: within a few percent, nothing changes.
        if (scale is > 0.95f and < 1.06f) return 1;
        return Math.Clamp(scale, Smallest, Largest);
    }

    public static float Scale(PageEntry entry) => Scale(entry.Width, entry.Height);
}
