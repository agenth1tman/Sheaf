using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>A notebook's section as the editor lists it: its name, the page it starts at, and how many pages it runs.</summary>
public readonly record struct SectionPlace(string Name, int Start, int Pages);

/// <summary>
/// A notebook's sections: named parts that start at a page and run to the next one, shown on the pages and saved as
/// the PDF's bookmarks. A section is tied to its page's id, so it follows the page when pages move; a section whose
/// page has gone is left out (saving drops it).
/// </summary>
public static class NotebookSections
{
    /// <summary>The name of the section starting at a page, or null.</summary>
    public static string? StartingAt(EditDocument document, int page) =>
        document.Notebook is { } notebook && page >= 0 && page < document.Pages.Count
            ? notebook.Sections.FirstOrDefault(section => section.PageId == document.Pages[page].Id)?.Name
            : null;

    /// <summary>The sections in page order, each with where it starts and how many pages it runs to the next.</summary>
    public static List<SectionPlace> List(EditDocument document)
    {
        if (document.Notebook is not { } notebook || notebook.Sections.Count == 0) return [];
        var index = new Dictionary<Guid, int>();
        for (int i = 0; i < document.Pages.Count; i++) index.TryAdd(document.Pages[i].Id, i);
        var starts = notebook.Sections
            .Select(section => (section.Name, Start: index.TryGetValue(section.PageId, out int at) ? at : -1))
            .Where(section => section.Start >= 0)
            .OrderBy(section => section.Start)
            .ToList();
        var list = new List<SectionPlace>(starts.Count);
        for (int i = 0; i < starts.Count; i++)
        {
            int end = i + 1 < starts.Count ? starts[i + 1].Start : document.Pages.Count;
            list.Add(new SectionPlace(starts[i].Name, starts[i].Start, end - starts[i].Start));
        }
        return list;
    }

    /// <summary>The section a page is in (the last one starting at or before it), or null before the first.</summary>
    public static SectionPlace? Of(EditDocument document, int page)
    {
        SectionPlace? found = null;
        foreach (SectionPlace section in List(document))
        {
            if (section.Start > page) break;
            found = section;
        }
        return found;
    }

    /// <summary>
    /// Starts a section at a page, or renames the one starting there; false when nothing changes (no notebook, no
    /// such page, an empty name, or the same name).
    /// </summary>
    public static bool Start(EditDocument document, int page, string name)
    {
        name = name.Trim();
        if (document.Notebook is not { } notebook || page < 0 || page >= document.Pages.Count || name.Length == 0) return false;
        Guid id = document.Pages[page].Id;
        int at = notebook.Sections.FindIndex(section => section.PageId == id);
        if (at >= 0 && notebook.Sections[at].Name == name) return false;
        if (at >= 0) notebook.Sections[at] = new NotebookSection(id, name);
        else notebook.Sections.Add(new NotebookSection(id, name));
        return true;
    }

    /// <summary>Takes away the section starting at a page; false when there is none.</summary>
    public static bool Remove(EditDocument document, int page) =>
        document.Notebook is { } notebook && page >= 0 && page < document.Pages.Count
        && notebook.Sections.RemoveAll(section => section.PageId == document.Pages[page].Id) > 0;
}
