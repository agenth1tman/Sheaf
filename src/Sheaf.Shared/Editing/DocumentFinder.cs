using Sheaf.Core;
using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>A place on a page where the words searched for are, in page points.</summary>
public readonly record struct FoundPlace(int Page, RectangleF Box);

/// <summary>
/// Finds words in a document being edited: in its PDF pages' own text, in the handwriting read on its pages, and in
/// its text boxes. Each source file's text is read once, off the UI thread, and kept.
/// </summary>
public sealed class DocumentFinder
{
    readonly Dictionary<string, Task<List<List<PageWord>>>> _words = [];

    /// <summary>Every place <paramref name="query"/> is, in page order, top to bottom and left to right.</summary>
    public async Task<List<FoundPlace>> FindAsync(EditDocument document, string query)
    {
        var found = new List<FoundPlace>();
        query = query.Trim();
        if (query.Length == 0) return found;
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PageEntry entry = document.Pages[i];
            if (!entry.IsBlank && entry.Source >= 0 && entry.Source < document.Sources.Count)
            {
                List<List<PageWord>> words = await WordsAsync(document.Sources[entry.Source]);
                if (entry.SourcePage < words.Count)
                    found.AddRange(Finders.FindText([words[entry.SourcePage]], query).Select(match => new FoundPlace(i, PageOperations.Unmirror(entry, match.Bounds))));
            }
            found.AddRange(Finders.FindText([entry.Handwriting], query).Select(match => new FoundPlace(i, match.Bounds)));
            foreach (PageObject item in entry.Objects)
                if (item.Kind == MarkKind.Text && !item.Hidden && item.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    found.Add(new FoundPlace(i, ShapeGeometry.VisibleBounds(item)));
        }
        return [.. found.OrderBy(match => match.Page).ThenBy(match => match.Box.Top).ThenBy(match => match.Box.Left)];
    }

    /// <summary>Starts reading the text of a document's files, so the first search is quick.</summary>
    public void ReadAhead(EditDocument document)
    {
        foreach (string source in document.Pages.Where(page => !page.IsBlank && page.Source < document.Sources.Count).Select(page => document.Sources[page.Source]).Distinct())
            _ = WordsAsync(source);
    }

    /// <summary>
    /// The words of a page's own content (where its PDF has them, in its unmirrored coordinates), once they have been
    /// read; null meanwhile (the reading is started) and for blank pages. For marking text as the pointer moves, so
    /// it never waits.
    /// </summary>
    public IReadOnlyList<PageWord>? WordsOn(EditDocument document, PageEntry entry)
    {
        if (entry.IsBlank || entry.Source < 0 || entry.Source >= document.Sources.Count) return null;
        Task<List<List<PageWord>>> words = WordsAsync(document.Sources[entry.Source]);
        if (!words.IsCompletedSuccessfully) return null;
        return entry.SourcePage < words.Result.Count ? words.Result[entry.SourcePage] : [];
    }

    Task<List<List<PageWord>>> WordsAsync(string path)
    {
        if (_words.TryGetValue(path, out var words)) return words;
        return _words[path] = Task.Run(() =>
        {
            try { return Finders.ReadWords(path); }
            catch (Exception ex)
            {
                // Some files' text can't be read; their pages are still found by what was added to them.
                ActivityLog.Error($"reading the text of {Path.GetFileName(path)}", ex);
                return new List<List<PageWord>>();
            }
        });
    }
}
