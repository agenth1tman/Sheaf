using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>A row of the Comments list: a note, or a highlight, underline or strike-through, on its page.</summary>
public sealed record CommentRow(int Page, PageObject Item, string Title, string Detail);

/// <summary>
/// Notes and text marks (Comment mode). A mark made across several lines is one group, and its comment is kept on its
/// first line only, so the saved PDF has one comment for it, not one a line.
/// </summary>
public static class Comments
{
    public static bool IsComment(PageObject item) => item.IsMarkup;

    /// <summary>The object that holds the comment of what is chosen: a note, or the first line of a mark; null when it is something else.</summary>
    public static PageObject? HolderOf(IReadOnlyList<PageObject> chosen)
    {
        if (chosen.Count == 0 || !chosen.All(IsComment)) return null;
        // One note, or the lines of one mark (a group, or a single line).
        if (chosen.Count > 1 && (chosen[0].Group is not { } group || chosen.Any(item => item.Group != group))) return null;
        return chosen.FirstOrDefault(item => item.Comment.Length > 0) ?? chosen[0];
    }

    /// <summary>
    /// Sets the comment of a note or a mark: kept on <paramref name="holder"/>, taken off the other lines of its group
    /// (so it is never saved twice).
    /// </summary>
    public static void SetComment(IReadOnlyList<PageObject> objects, PageObject holder, string text)
    {
        text = text.Replace("\r\n", "\n").TrimEnd();
        holder.Comment = text;
        if (holder.Group is { } group)
            foreach (PageObject other in objects)
                if (other.Group == group && !ReferenceEquals(other, holder) && other.Comment.Length > 0) other.Comment = "";
    }

    /// <summary>
    /// Every note and mark of a document, page by page, top to bottom; a mark of several lines is one row. A mark without
    /// a comment is named by the words it marks, when <paramref name="wordsOf"/> has the page's words.
    /// </summary>
    public static List<CommentRow> Rows(EditDocument document, Func<int, IReadOnlyList<PageWord>?>? wordsOf = null)
    {
        var rows = new List<CommentRow>();
        for (int page = 0; page < document.Pages.Count; page++)
        {
            var seen = new HashSet<Guid>();
            foreach (PageObject item in document.Pages[page].Objects.Where(IsComment).OrderBy(item => item.Y).ThenBy(item => item.X))
            {
                List<PageObject> lines = [item];
                PageObject holder = item;
                if (item.Group is { } group)
                {
                    if (!seen.Add(group)) continue;
                    lines = [.. document.Pages[page].Objects.Where(other => other.Group == group)];
                    holder = lines.FirstOrDefault(other => other.Comment.Length > 0) ?? item;
                }
                string marked = holder.Comment.Length == 0 && holder.Kind != MarkKind.Note && wordsOf?.Invoke(page) is { Count: > 0 } words
                    ? TextMarking.WordsIn(document.Pages[page], words, lines.Select(line => line.Bounds)) : "";
                rows.Add(Row(page, holder, marked));
            }
        }
        return rows;
    }

    static CommentRow Row(int page, PageObject item, string marked) =>
        new(page, item, item.Comment.Length > 0 ? FirstLine(item.Comment) : marked.Length > 0 ? $"“{FirstLine(marked)}”" : ToolStyles.Describe(item), $"Page {page + 1} · {ToolStyles.Describe(item)}");

    static string FirstLine(string text)
    {
        string line = text.Split('\n')[0].Trim();
        return line.Length > 60 ? line[..60] + "…" : line;
    }
}
