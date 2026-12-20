using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Styling some of a text box's words (bold one word, colour a phrase): its <see cref="PageObject.Spans"/> kept in step
/// as text is typed and deleted, and a stretch restyled. A box all of one plain style keeps no spans, only its own
/// bold, italic and colour, as Sheaf 1.2 does, so the two read each other's boxes.
/// </summary>
public static class TextStyling
{
    /// <summary>The box's stretches of style, covering all its text: its spans, or one stretch in the box's own style.</summary>
    public static List<TextSpan> Stretches(PageObject item)
    {
        var stretches = new List<TextSpan>();
        int covered = 0;
        foreach (TextSpan span in item.Spans)
        {
            if (covered >= item.Text.Length) break;
            int length = Math.Min(span.Length, item.Text.Length - covered);
            if (length <= 0) continue;
            stretches.Add(span with { Length = length });
            covered += length;
        }
        // Text typed past the last span (an older layer) is in the box's style.
        if (covered < item.Text.Length) stretches.Add(Plain(item, item.Text.Length - covered));
        return stretches;
    }

    /// <summary>The box's own style, as a stretch.</summary>
    public static TextSpan Plain(PageObject item, int length = 0) =>
        new() { Length = length, Bold = item.Bold, Italic = item.Italic, Color = item.StrokeColor };

    /// <summary>The style text typed at <paramref name="index"/> takes: that of the character before it (the first's at the start).</summary>
    public static TextSpan StyleAt(PageObject item, int index)
    {
        List<TextSpan> stretches = Stretches(item);
        int at = 0;
        foreach (TextSpan span in stretches)
        {
            // Inside a stretch or at its end: typing carries it on.
            if (index <= at + span.Length) return span with { Length = 0 };
            at += span.Length;
        }
        return (stretches.Count > 0 ? stretches[^1] : Plain(item)) with { Length = 0 };
    }

    /// <summary>
    /// Text typed or deleted: <paramref name="removed"/> characters at <paramref name="at"/> give way to
    /// <paramref name="inserted"/>, in <paramref name="style"/> (or the style of the text it follows).
    /// </summary>
    public static void Replace(PageObject item, int at, int removed, string inserted, TextSpan? style = null)
    {
        at = Math.Clamp(at, 0, item.Text.Length);
        removed = Math.Clamp(removed, 0, item.Text.Length - at);
        TextSpan typed = (style ?? StyleAt(item, at)) with { Length = inserted.Length };
        List<TextSpan> stretches = Stretches(item);
        List<TextSpan> before = Cut(stretches, 0, at), after = Cut(stretches, at + removed, item.Text.Length);
        item.Text = item.Text[..at] + inserted + item.Text[(at + removed)..];
        item.Spans = [.. before, .. typed.Length > 0 ? [typed] : Array.Empty<TextSpan>(), .. after];
        Tidy(item);
    }

    /// <summary>Changes the style of the text from <paramref name="start"/> to <paramref name="end"/>, and only that.</summary>
    public static void Restyle(PageObject item, int start, int end, Action<TextSpan> change)
    {
        (start, end) = (Math.Clamp(Math.Min(start, end), 0, item.Text.Length), Math.Clamp(Math.Max(start, end), 0, item.Text.Length));
        if (start == end) return;
        List<TextSpan> stretches = Stretches(item);
        List<TextSpan> middle = Cut(stretches, start, end);
        foreach (TextSpan span in middle) change(span);
        item.Spans = [.. Cut(stretches, 0, start), .. middle, .. Cut(stretches, end, item.Text.Length)];
        Tidy(item);
    }

    /// <summary>
    /// Raises (x²) or lowers (H₂O) the text from <paramref name="start"/> to <paramref name="end"/>, or puts it back on
    /// the line when all of it already is; the script it has now.
    /// </summary>
    public static TextScript ToggleScript(PageObject item, int start, int end, TextScript script)
    {
        TextScript to = All(item, start, end, span => span.Script == script) ? TextScript.Normal : script;
        Restyle(item, start, end, span => span.Script = to);
        return to;
    }

    /// <summary>
    /// Puts stretches of text in at <paramref name="at"/> in place of <paramref name="removed"/> characters, each on the
    /// line, raised, lowered or part of a fraction (a symbol, an equation). In a <paramref name="font"/> of their own
    /// (the symbol font) they leave the text's bold and italic behind; they keep its colour and underline. Returns
    /// where the caret goes: after them.
    /// </summary>
    public static int Insert(PageObject item, int at, int removed, IEnumerable<(string Text, TextScript Script)> runs, string? font, TextSpan? style = null)
    {
        at = Math.Clamp(at, 0, item.Text.Length);
        TextSpan here = (style ?? StyleAt(item, at)) with { Length = 0 };
        if (removed > 0) Replace(item, at, removed, "");
        foreach (var (text, script) in runs)
        {
            if (text.Length == 0) continue;
            TextSpan look = here with
            {
                Script = script,
                Font = font ?? here.Font,
                Bold = here.Bold && font is null,
                Italic = here.Italic && font is null,
            };
            Replace(item, at, 0, text, look);
            at += text.Length;
        }
        return at;
    }

    /// <summary>Whether all the text from <paramref name="start"/> to <paramref name="end"/> passes <paramref name="test"/>.</summary>
    public static bool All(PageObject item, int start, int end, Func<TextSpan, bool> test)
    {
        (start, end) = (Math.Min(start, end), Math.Max(start, end));
        if (start == end) return test(StyleAt(item, start));
        return Cut(Stretches(item), start, end).All(test);
    }

    /// <summary>The stretches lying between two places in the text, cut to fit (fresh copies).</summary>
    static List<TextSpan> Cut(List<TextSpan> stretches, int from, int to)
    {
        var cut = new List<TextSpan>();
        int at = 0;
        foreach (TextSpan span in stretches)
        {
            int start = Math.Max(at, from), end = Math.Min(at + span.Length, to);
            if (end > start) cut.Add(span with { Length = end - start });
            at += span.Length;
        }
        return cut;
    }

    static bool SameLook(TextSpan a, TextSpan b) =>
        a.Bold == b.Bold && a.Italic == b.Italic && a.Underline == b.Underline && a.Color == b.Color && a.Script == b.Script && a.Font == b.Font;

    /// <summary>
    /// Neighbours of one look become one stretch; a box all of one plain look keeps no stretches, its look becoming the
    /// box's own (an empty box keeps the look typed text will take).
    /// </summary>
    static void Tidy(PageObject item)
    {
        var tidy = new List<TextSpan>();
        foreach (TextSpan span in item.Spans.Where(span => span.Length > 0))
        {
            if (tidy.Count > 0 && SameLook(tidy[^1], span)) tidy[^1] = tidy[^1] with { Length = tidy[^1].Length + span.Length };
            else tidy.Add(span);
        }
        if (tidy is [var only] && !only.Underline && only.Script == TextScript.Normal && only.Font.Length == 0)
        {
            item.Bold = only.Bold;
            item.Italic = only.Italic;
            item.StrokeColor = only.Color;
            tidy.Clear();
        }
        item.Spans = tidy;
    }
}
