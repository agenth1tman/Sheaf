using Sheaf.Core.Editing;
using Sheaf.Core.Fonts;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Which parts of the Style panel apply to what is chosen, or to the tool when nothing is: worked out here so both
/// apps and the tests agree. <see cref="Title"/> names what the panel is styling.
/// </summary>
public sealed record StyleSections(StyleFamily Family, string Title)
{
    public bool Colour { get; init; }

    /// <summary>What the colour is called: the text's, a line's, or just the colour.</summary>
    public string ColourName { get; init; } = "Colour";

    public bool Fill { get; init; }
    public bool Width { get; init; }

    /// <summary>The thinnest the width goes: only a shape can do without an outline, a line or a stroke would vanish.</summary>
    public float SmallestWidth { get; init; } = 0.5f;

    public bool Opacity { get; init; }
    public bool Corners { get; init; }
    public bool Dash { get; init; }
    public bool Ends { get; init; }
    public bool Text { get; init; }
    public bool Tint { get; init; }
    public bool Crop { get; init; }

    /// <summary>The kind of pen a shape, a line or a drawing is drawn in: a circle in pencil stays pencil.</summary>
    public bool PenKind { get; init; }

    /// <summary>How much of the circle a pie keeps.</summary>
    public bool Sweep { get; init; }

    /// <summary>True when nothing in the panel applies.</summary>
    public bool Nothing => !(Colour || Fill || Width || Opacity || Corners || Dash || Ends || Text || Tint || Crop || PenKind || Sweep);
}

public static class StyleChoices
{
    /// <summary>The widths offered for lines and strokes, in points.</summary>
    public static readonly float[] Widths = [0.5f, 0.75f, 1, 1.5f, 2, 3, 4, 6, 8, 12, 16, 24];

    /// <summary>The text sizes offered, in points.</summary>
    public static readonly float[] FontSizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 36, 48, 72];

    public const float SmallestFont = 4, LargestFont = 400, LargestWidth = 24, LargestCorner = 60;

    /// <summary>
    /// The style family the panel shows: the text being typed, the chosen objects when they share one, or the tool's
    /// when nothing is chosen. Ticks and crosses are written in the text's colour (as one filling in a form writes with
    /// one pen), so their tool styles the text's colour, not the pen's.
    /// </summary>
    public static StyleFamily FamilyOf(IReadOnlyList<PageObject> selection, EditTool tool, PageObject? typing) =>
        typing is not null ? StyleFamily.Text
        : selection.Count == 0 ? IsTick(tool) ? StyleFamily.Text : ToolStyles.FamilyOf(tool)
        : selection.Select(item => ToolStyles.FamilyOf(item.Kind)).Distinct().Count() == 1 ? ToolStyles.FamilyOf(selection[0].Kind)
        : StyleFamily.None;

    /// <summary>The object whose settings the panel shows: the text being typed, the first chosen object, or the tool's style.</summary>
    public static PageObject? SourceOf(IReadOnlyList<PageObject> selection, EditTool tool, PageObject? typing, ToolStyles styles)
    {
        StyleFamily family = FamilyOf(selection, tool, typing);
        return typing ?? (selection.Count > 0 ? family == StyleFamily.None ? null : selection[0] : styles.TemplateOf(family));
    }

    /// <summary>Whether a change from the panel goes to the chosen objects too, not only to the tool's style.</summary>
    public static bool AppliesToSelection(IReadOnlyList<PageObject> selection, StyleFamily family) =>
        selection.Count > 0 && family != StyleFamily.None && selection.All(item => ToolStyles.FamilyOf(item.Kind) == family);

    /// <summary>
    /// The parts of the panel that apply; <paramref name="toolPen"/> is the pen the tool's style draws in, for when
    /// nothing is chosen.
    /// </summary>
    public static StyleSections Sections(IReadOnlyList<PageObject> selection, EditTool tool, PageObject? typing, PenKind toolPen = Core.Editing.PenKind.Pen)
    {
        StyleFamily family = FamilyOf(selection, tool, typing);
        bool chosen = selection.Count > 0 && typing is null;
        string title = typing is not null ? "Text box"
            : chosen ? selection.Count == 1 ? KindName(selection[0]) : $"{selection.Count} objects"
            : family == StyleFamily.None ? "" : ToolName(tool);
        // A tick or cross to come: only its colour (the text's) can change; it is always a plain pen.
        if (!chosen && typing is null && IsTick(tool)) return new StyleSections(family, title) { Colour = true };
        bool text = family == StyleFamily.Text, shape = family == StyleFamily.Shape, line = family == StyleFamily.Line, image = family == StyleFamily.Image;
        IEnumerable<PageObject> shown = chosen ? selection : [];
        bool plainPen = chosen ? selection.All(item => item.Pen == Core.Editing.PenKind.Pen) : toolPen == Core.Editing.PenKind.Pen;
        bool rounded = text || image || (shape && (chosen
            ? selection.All(item => item.Kind is MarkKind.Rectangle or MarkKind.Polygon or MarkKind.Star or MarkKind.Parallelogram)
            : tool is EditTool.Rectangle or EditTool.Triangle or EditTool.Star or EditTool.Parallelogram));
        return new StyleSections(family, title)
        {
            Colour = family is StyleFamily.Text or StyleFamily.Shape or StyleFamily.Line or StyleFamily.Ink or StyleFamily.Highlight
                or StyleFamily.Markup or StyleFamily.Note,
            ColourName = text ? "Text Colour" : shape || line || family == StyleFamily.Markup ? "Line Colour" : "Colour",
            Fill = text || shape,
            Width = shape || line || family is StyleFamily.Ink or StyleFamily.Markup,
            SmallestWidth = shape ? 0 : 0.5f,
            Opacity = text || shape || line || image || family is StyleFamily.Ink or StyleFamily.Highlight,
            Corners = rounded,
            // Dashes are drawn by the plain pen; a pencil or brush shape draws in passes of its own.
            Dash = (shape || line) && plainPen,
            // A line's ends belong to the line once drawn: each line tool starts from its own.
            Ends = chosen && line && shown.All(item => ShapeGeometry.IsLine(item.Kind)),
            Text = text,
            Tint = image && chosen,
            Crop = image && selection.Count == 1 && typing is null && selection[0].ImageData is { Length: > 0 },
            // The pen's kind is in the tool row too; here it also goes to shapes, lines and drawings chosen on the page.
            PenKind = shape || line || family == StyleFamily.Ink,
            Sweep = shape && (chosen ? selection.All(item => item.Kind == MarkKind.Pie) : tool == EditTool.Pie),
        };
    }

    public static string KindName(PageObject item) => item.Kind switch
    {
        MarkKind.Text => "Text box",
        MarkKind.Ink => "Drawing",
        MarkKind.Image => "Picture",
        _ => ToolStyles.Describe(item),
    };

    public static string ToolName(EditTool tool) => tool switch
    {
        EditTool.Draw => "Pen",
        EditTool.PenPath => "Path Pen",
        EditTool.SemiCircle => "Semicircle",
        EditTool.Strikeout => "Strike-through",
        EditTool.Check => "Tick",
        EditTool.Image => "Picture",
        _ => tool.ToString(),
    };

    static bool IsTick(EditTool tool) => tool is EditTool.Check or EditTool.Cross;

    /// <summary>Whether a text box is underlined all through (underlining lives in its stretches of style).</summary>
    public static bool IsUnderlined(PageObject item) => item.Spans.Count > 0 && item.Spans.All(span => span.Underline);

    /// <summary>Underlines a whole text box, or takes it off; back to one plain style, it needs no stretches.</summary>
    public static void SetUnderline(PageObject item, bool underline)
    {
        if (item.Kind != MarkKind.Text) return;
        if (item.Spans.Count == 0)
        {
            if (!underline) return;
            item.Spans = [new TextSpan { Length = item.Text.Length, Bold = item.Bold, Italic = item.Italic, Color = item.StrokeColor }];
        }
        foreach (TextSpan span in item.Spans) span.Underline = underline;
        if (!underline && item.Spans.All(span => span.Script == TextScript.Normal && span.Font.Length == 0)
            && item.Spans.Select(span => (span.Bold, span.Italic, span.Color)).Distinct().Count() == 1)
            item.Spans = [];
    }

    /// <summary>Where a whole text box sits on its line: raised or lowered when all its text is, else on the line.</summary>
    public static TextScript ScriptOf(PageObject item) =>
        item.Spans.Count > 0 && item.Spans.All(span => span.Script == item.Spans[0].Script) ? item.Spans[0].Script : TextScript.Normal;

    /// <summary>Raises or lowers a whole text box, or puts it back on the line; back to one plain style, it needs no stretches.</summary>
    public static void SetScript(PageObject item, TextScript script)
    {
        if (item.Kind != MarkKind.Text || item.Text.Length == 0) return;
        if (item.Spans.Count == 0)
        {
            if (script == TextScript.Normal) return;
            item.Spans = [new TextSpan { Length = item.Text.Length, Bold = item.Bold, Italic = item.Italic, Color = item.StrokeColor }];
        }
        // Text typed past the last stretch (an older box) is raised with the rest.
        else item.Spans = TextStyling.Stretches(item);
        foreach (TextSpan span in item.Spans) span.Script = script;
        if (script == TextScript.Normal && item.Spans.All(span => !span.Underline && span.Font.Length == 0)
            && item.Spans.Select(span => (span.Bold, span.Italic, span.Color)).Distinct().Count() == 1)
            item.Spans = [];
    }

    /// <summary>Bold or italic for a whole text box, its stretches of style included.</summary>
    public static void SetBold(PageObject item, bool bold)
    {
        item.Bold = bold;
        foreach (TextSpan span in item.Spans) span.Bold = bold;
    }

    public static void SetItalic(PageObject item, bool italic)
    {
        item.Italic = italic;
        foreach (TextSpan span in item.Spans) span.Italic = italic;
    }

    /// <summary>A colour for a whole object; a text box's stretches take it too.</summary>
    public static void SetColour(PageObject item, int argb)
    {
        item.StrokeColor = argb;
        foreach (TextSpan span in item.Spans) span.Color = argb;
    }

    /// <summary>Sets one end of a line; an arrow from before ends could be chosen becomes a line with that end.</summary>
    public static void SetEnd(PageObject item, bool start, LineEnd end)
    {
        if (!ShapeGeometry.IsLine(item.Kind)) return;
        (item.StartEnd, item.EndEnd) = ShapeGeometry.Ends(item);
        if (item.Kind == MarkKind.Arrow) item.Kind = MarkKind.Line;
        if (start) item.StartEnd = end;
        else item.EndEnd = end;
    }

    /// <summary>
    /// The families text can be set in: Sheaf's own two, then the usual document fonts this device has, and the
    /// family of the text shown when it is none of those (a font added in Sheaf 1.2, say).
    /// </summary>
    public static IReadOnlyList<string> Fonts(string? current = null)
    {
        var families = new List<string> { EmbeddedFonts.PdfFamily, EmbeddedFonts.PdfMonoFamily };
        families.AddRange(Core.Fonts.SystemFonts.DocumentFamilies.Where(family => !families.Contains(family, StringComparer.OrdinalIgnoreCase)));
        if (!string.IsNullOrWhiteSpace(current) && !families.Contains(current, StringComparer.OrdinalIgnoreCase)) families.Add(current);
        return families;
    }

    /// <summary>The next width up or down the list from <paramref name="now"/>.</summary>
    public static float Step(float now, int step, float[] steps)
    {
        int at = Array.FindIndex(steps, value => value >= now - 0.01f);
        if (at < 0) at = steps.Length;
        // Between two steps, the next one up is the one above it, not the one after that.
        else if (step > 0 && steps[at] > now + 0.01f) at--;
        return steps[Math.Clamp(at + step, 0, steps.Length - 1)];
    }

    /// <summary>
    /// Where a picture goes when cropped to <paramref name="part"/> (fractions of it): what is kept stays where it
    /// was on the page, at the same size.
    /// </summary>
    public static RectangleF Cropped(RectangleF bounds, RectangleF part) =>
        new(bounds.X + part.X * bounds.Width, bounds.Y + part.Y * bounds.Height, part.Width * bounds.Width, part.Height * bounds.Height);
}

/// <summary>
/// Changes that come one after another from the same control, a slider being dragged or a key held, make one undo
/// step: a change starts a new step unless it follows the last one from the same control within a moment.
/// </summary>
public sealed class UndoSession
{
    public const long Gap = 800;

    object? _key;
    long _at;

    public bool Starts(object key, long nowMs)
    {
        bool starts = !ReferenceEquals(key, _key) || nowMs - _at > Gap;
        _key = key;
        _at = nowMs;
        return starts;
    }

    /// <summary>Anything else changed the document, so the next change is a step of its own.</summary>
    public void End() => _key = null;
}
