using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Highlighting, underlining and striking through a PDF's own words (Comment mode): a drag runs from the word nearest
/// where it began to the word nearest where it is, in reading order, and marks them one box per line, as a reader's
/// highlighter does. Off the words a drag marks the box it covers instead. The words are in the page's own content's
/// coordinates; a mirrored page has them the other way round, so they are mirrored back to the page's frame.
/// </summary>
public static class TextMarking
{
    /// <summary>How near a word a point must be to count as on it, in points (further down or up counts double).</summary>
    const float Reach = 14;

    public static bool IsMarkTool(EditTool tool) => tool is EditTool.Highlight or EditTool.Underline or EditTool.Strikeout;

    /// <summary>
    /// Whether a pen follows a PDF's words when a stroke begins on them, as the Highlight tool does: a highlighter does
    /// (as 1.2's does), so a quick swipe across a line in Edit mode highlights its words neatly; begun off them it draws.
    /// </summary>
    public static bool FollowsWords(PageObject pen) => pen.Kind == MarkKind.Ink && pen.Pen == PenKind.Highlighter;

    /// <summary>The highlight a word-following pen makes: in its colour and opacity.</summary>
    public static PageObject HighlightFrom(PageObject pen) => new() { Kind = MarkKind.Highlight, StrokeColor = pen.StrokeColor, Opacity = pen.Opacity };

    /// <summary>The word nearest a point, within reach; -1 for none.</summary>
    public static int NearestWord(IReadOnlyList<PageWord> words, PointF point, float reach = Reach)
    {
        int best = -1;
        double bestDistance = reach;
        for (int i = 0; i < words.Count; i++)
        {
            RectangleF box = words[i].Bounds;
            double dx = Math.Max(0, Math.Max(box.Left - point.X, point.X - box.Right));
            double dy = Math.Max(0, Math.Max(box.Top - point.Y, point.Y - box.Bottom)) * 2;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < bestDistance) { bestDistance = distance; best = i; }
            if (distance == 0) break;
        }
        return best;
    }

    /// <summary>Whether a point of the page is on its text: on a word, or in the gap between two words of a line.</summary>
    public static bool IsOverText(PageEntry entry, IReadOnlyList<PageWord> words, PointF point)
    {
        PointF at = Unmirrored(entry, point);
        foreach (PageWord word in words)
            if (RectangleF.Inflate(word.Bounds, 4, 1).Contains(at)) return true;
        return false;
    }

    /// <summary>
    /// The words from the one nearest <paramref name="from"/> to the one nearest <paramref name="to"/>, in reading order;
    /// null when <paramref name="from"/> is near none. Begun on the words, the marking keeps to them however far the
    /// pointer wanders (into a margin, between lines), taking the word nearest it.
    /// </summary>
    public static List<PageWord>? WordsBetween(PageEntry entry, IReadOnlyList<PageWord> words, PointF from, PointF to)
    {
        int first = NearestWord(words, Unmirrored(entry, from));
        if (first < 0) return null;
        int last = NearestWord(words, Unmirrored(entry, to), float.MaxValue);
        if (last < 0) return null;
        if (first > last) (first, last) = (last, first);
        return [.. words.Skip(first).Take(last - first + 1)];
    }

    /// <summary>The words between two points as one box per line, in the page's frame; empty when they aren't on text.</summary>
    public static IReadOnlyList<RectangleF> LinesBetween(PageEntry entry, IReadOnlyList<PageWord> words, PointF from, PointF to) =>
        WordsBetween(entry, words, from, to) is { } between ? [.. Finders.LineBoxes(between).Select(box => PageOperations.Unmirror(entry, box))] : [];

    /// <summary>The text between two points: words joined by spaces, lines by line breaks.</summary>
    public static string TextBetween(PageEntry entry, IReadOnlyList<PageWord> words, PointF from, PointF to)
    {
        if (WordsBetween(entry, words, from, to) is not { } between) return "";
        var text = new System.Text.StringBuilder();
        PageWord? previous = null;
        foreach (PageWord word in between)
        {
            if (previous is not null)
            {
                float middle = word.Bounds.Top + word.Bounds.Height / 2, before = previous.Bounds.Top + previous.Bounds.Height / 2;
                text.Append(Math.Abs(middle - before) > Math.Min(word.Bounds.Height, previous.Bounds.Height) / 2 ? '\n' : ' ');
            }
            text.Append(word.Text);
            previous = word;
        }
        return text.ToString();
    }

    /// <summary>The words a mark covers (those whose middle lies in one of its boxes), joined by spaces, in reading order.</summary>
    public static string WordsIn(PageEntry entry, IReadOnlyList<PageWord> words, IEnumerable<RectangleF> boxes)
    {
        var inside = boxes.Select(box => PageOperations.Unmirror(entry, box)).ToList();
        return string.Join(" ", words.Where(word => inside.Any(box => box.Contains(word.Bounds.X + word.Bounds.Width / 2, word.Bounds.Y + word.Bounds.Height / 2))).Select(word => word.Text));
    }

    /// <summary>
    /// The box a drag off the words marks: from where it began to where it is, never thinner than a line of text (a
    /// flat sweep along a line underlines it rather than making a hairline box).
    /// </summary>
    public static RectangleF DraggedBox(PointF from, PointF to)
    {
        var box = RectangleF.FromLTRB(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Max(from.X, to.X), Math.Max(from.Y, to.Y));
        if (box.Height < 12) box = new RectangleF(box.X, (from.Y + to.Y) / 2 - 6, box.Width, 12);
        return box;
    }

    /// <summary>
    /// The marks a drag made, in the style of <paramref name="template"/> (a highlight, underline or strike-through):
    /// one per line box, grouped when there are several so they move, recolour and go together. None for boxes too
    /// small to be meant (a tap off the words).
    /// </summary>
    public static List<PageObject> Marks(PageObject template, IReadOnlyList<RectangleF> boxes)
    {
        var marks = new List<PageObject>();
        foreach (RectangleF box in boxes)
        {
            if (box.Width < 3 || box.Height < 3) continue;
            PageObject mark = template.Clone();
            mark.Id = Guid.NewGuid();
            mark.Comment = "";
            mark.Strokes = [];
            mark.Pressures = [];
            mark.Rotation = 0;
            mark.Bounds = box;
            marks.Add(mark);
        }
        if (marks.Count > 1)
        {
            var group = Guid.NewGuid();
            foreach (PageObject mark in marks) mark.Group = group;
        }
        return marks;
    }

    static PointF Unmirrored(PageEntry entry, PointF point) => PageOperations.Unmirror(entry, new RectangleF(point, SizeF.Empty)).Location;
}
