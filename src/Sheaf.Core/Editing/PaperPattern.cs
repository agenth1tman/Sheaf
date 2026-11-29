using System.Drawing;

namespace Sheaf.Core.Editing;

/// <summary>One line or dot of a page's ruling, in page points. A dot is centred on <see cref="From"/>, <see cref="Width"/> across.</summary>
public readonly record struct PaperMark(PointF From, PointF To, float Width, int Color, bool Dot = false);

/// <summary>
/// The ruling of a blank page (lines, grids, dots, Cornell notes, music staves) as lines and dots in page points.
/// The screen and the saved PDF both draw from this, so they always match.
/// </summary>
public static class PaperPattern
{
    const float Mm = 72f / 25.4f;
    const float Thin = 0.5f, Bold = 0.9f, DotSize = 1.3f;

    public static IReadOnlyList<(string Name, PaperStyle Style)> Styles { get; } =
    [
        ("Plain", PaperStyle.Plain), ("Lined", PaperStyle.Lined), ("Narrow Lined", PaperStyle.NarrowLined), ("Grid", PaperStyle.Grid),
        ("Maths Grid", PaperStyle.MathsGrid), ("Dotted", PaperStyle.Dotted), ("Cornell Notes", PaperStyle.Cornell), ("Music", PaperStyle.Music),
    ];

    /// <summary>The usual distance between lines: 8 mm ruled, 6 mm narrow, 5 mm squares and dots, 2 mm between stave lines.</summary>
    public static float DefaultSpacing(PaperStyle style) => style switch
    {
        PaperStyle.Lined or PaperStyle.Cornell => 8 * Mm,
        PaperStyle.NarrowLined => 6 * Mm,
        PaperStyle.Grid or PaperStyle.MathsGrid or PaperStyle.Dotted => 5 * Mm,
        PaperStyle.Music => 2 * Mm,
        _ => 0,
    };

    public static float SpacingOf(PageEntry entry) => entry.PaperSpacing > 0 ? entry.PaperSpacing : DefaultSpacing(entry.Paper);

    /// <summary>The ruling's colour: the one chosen, or a soft blue-grey on light paper and a faint grey on dark.</summary>
    public static int LineColorOf(PageEntry entry)
    {
        if (entry.PaperLines != 0) return entry.PaperLines;
        Color paper = Color.FromArgb(entry.Background);
        bool dark = paper.A > 0 && paper.GetBrightness() < 0.45f;
        return dark ? unchecked((int)0xFF464A52) : unchecked((int)0xFFBECCDE);
    }

    public static IReadOnlyList<PaperMark> Marks(PageEntry entry) =>
        entry.IsBlank ? Marks(entry.Paper, SpacingOf(entry), LineColorOf(entry), entry.Width, entry.Height) : [];

    public static IReadOnlyList<PaperMark> Marks(PaperStyle style, float spacing, int color, float width, float height)
    {
        var marks = new List<PaperMark>();
        if (style == PaperStyle.Plain || spacing < 1 || width <= 0 || height <= 0) return marks;
        int strong = Stronger(color);
        void Across(float y, float from, float to, bool bold = false) => marks.Add(new(new(from, y), new(to, y), bold ? Bold : Thin, bold ? strong : color));
        void Down(float x, float from, float to, bool bold = false) => marks.Add(new(new(x, from), new(x, to), bold ? Bold : Thin, bold ? strong : color));

        switch (style)
        {
            case PaperStyle.Lined or PaperStyle.NarrowLined:
                // Room at the top for a heading, as ruled paper has.
                for (float y = 3 * spacing; y < height - spacing / 2; y += spacing) Across(y, 0, width);
                break;

            case PaperStyle.Cornell:
            {
                // A heading band, a cue column on the left, and a summary box at the foot.
                float top = 3 * spacing, summary = top + MathF.Floor((height * 0.78f - top) / spacing) * spacing, cue = MathF.Round(width * 0.3f);
                for (float y = top + spacing; y < summary; y += spacing) Across(y, 0, width);
                Across(top, 0, width, bold: true);
                Across(summary, 0, width, bold: true);
                Down(cue, top, summary, bold: true);
                break;
            }

            case PaperStyle.Grid or PaperStyle.MathsGrid:
            {
                // Centred on the page, so the margins left over are even; a maths grid has a bolder line every fifth.
                bool maths = style == PaperStyle.MathsGrid;
                float major = maths ? 5 * spacing : spacing;
                float x0 = Start(width % major / 2, spacing), y0 = Start(height % major / 2, spacing);
                float majorX = width % major / 2, majorY = height % major / 2;
                for (float x = x0; x <= width + 0.01f; x += spacing) Down(x, 0, height, maths && IsMajor(x - majorX, spacing));
                for (float y = y0; y <= height + 0.01f; y += spacing) Across(y, 0, width, maths && IsMajor(y - majorY, spacing));
                break;
            }

            case PaperStyle.Dotted:
            {
                float x0 = width % spacing / 2, y0 = height % spacing / 2;
                if (x0 < spacing / 4) x0 += spacing / 2;
                if (y0 < spacing / 4) y0 += spacing / 2;
                for (float y = y0; y < height; y += spacing)
                    for (float x = x0; x < width; x += spacing) marks.Add(new(new(x, y), new(x, y), DotSize, strong, Dot: true));
                break;
            }

            case PaperStyle.Music:
            {
                // Staves of five lines, a stave's height and a bit more between them, inside 15 mm side margins.
                float side = 15 * Mm, staff = 4 * spacing, pitch = 11 * spacing;
                for (float y = 20 * Mm; y + staff <= height - 15 * Mm; y += pitch)
                    for (int line = 0; line < 5; line++) Across(y + line * spacing, side, width - side);
                break;
            }
        }
        return marks;
    }

    // The first line at or after the page edge, in step with one at <paramref name="anchor"/>.
    static float Start(float anchor, float spacing) => anchor - MathF.Floor(anchor / spacing) * spacing;

    static bool IsMajor(float offset, float spacing) => (int)MathF.Round(offset / spacing) % 5 == 0;

    /// <summary>The colour for headings and bold lines: a little darker than light ruling, a little lighter than dark.</summary>
    static int Stronger(int argb)
    {
        Color color = Color.FromArgb(argb);
        float factor = color.GetBrightness() >= 0.5f ? 0.78f : 1.35f;
        int Channel(int value) => Math.Clamp((int)MathF.Round(value * factor), 0, 255);
        return Color.FromArgb(color.A, Channel(color.R), Channel(color.G), Channel(color.B)).ToArgb();
    }
}
