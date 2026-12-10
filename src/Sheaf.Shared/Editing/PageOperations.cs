using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Changes to a document's list of pages: turning, mirroring, removing, copying and moving them, adding the next
/// sheet, and ruling and colouring blank paper. Each works on the list it is given; the editor keeps the undo step.
/// </summary>
public static class PageOperations
{
    /// <summary>A page's size as it shows, turned with it.</summary>
    public static SizeF DisplaySize(PageEntry entry) =>
        entry.Rotation is 90 or 270 ? new SizeF(entry.Height, entry.Width) : new SizeF(entry.Width, entry.Height);

    /// <summary>Where a box on a mirrored page sits on the page's own, unmirrored content.</summary>
    public static RectangleF Unmirror(PageEntry entry, RectangleF box) => new(
        entry.MirrorX ? entry.Width - box.Right : box.X, entry.MirrorY ? entry.Height - box.Bottom : box.Y, box.Width, box.Height);

    public static void Rotate(List<PageEntry> list, IReadOnlyList<int> pages, int degrees)
    {
        foreach (int i in pages) list[i].Rotation = (list[i].Rotation + degrees) % 360;
    }

    /// <summary>Mirrors pages left to right, or flips them upside down; doing it again undoes it.</summary>
    public static void Mirror(List<PageEntry> list, IReadOnlyList<int> pages, bool leftToRight)
    {
        foreach (int i in pages)
        {
            if (leftToRight) list[i].MirrorX = !list[i].MirrorX;
            else list[i].MirrorY = !list[i].MirrorY;
        }
    }

    public static void Remove(List<PageEntry> list, IReadOnlyList<int> pages)
    {
        foreach (int i in pages.OrderDescending()) list.RemoveAt(i);
    }

    /// <summary>Copies of the pages, put after the last of them; returns where the copies are.</summary>
    public static IReadOnlyList<int> Duplicate(List<PageEntry> list, IReadOnlyList<int> pages)
    {
        int at = pages.Max() + 1;
        list.InsertRange(at, pages.Select(i => CopyOf(list[i])));
        return [.. Enumerable.Range(at, pages.Count)];
    }

    /// <summary>A page and its objects as new ones, with ids of their own.</summary>
    public static PageEntry CopyOf(PageEntry entry)
    {
        PageEntry copy = entry.Clone();
        copy.Id = Guid.NewGuid();
        foreach (PageObject item in copy.Objects) item.Id = Guid.NewGuid();
        return copy;
    }

    /// <summary>Where pages dropped before <paramref name="target"/> end up; null when moving them changes nothing.</summary>
    public static int? MovedTo(IReadOnlyList<int> pages, int target)
    {
        if (pages.Count == 0) return null;
        int before = target - pages.Count(i => i < target);
        return pages.Count == 1 && pages[0] == before ? null : before;
    }

    /// <summary>Moves pages so they come before <paramref name="target"/>, in their order; returns where they are now.</summary>
    public static IReadOnlyList<int> Move(List<PageEntry> list, IReadOnlyList<int> pages, int target)
    {
        if (MovedTo(pages, target) is not { } before) return pages;
        var moving = pages.Select(i => list[i]).ToList();
        foreach (int i in pages.OrderDescending()) list.RemoveAt(i);
        list.InsertRange(before, moving);
        return [.. Enumerable.Range(before, pages.Count)];
    }

    /// <summary>A blank page to follow <paramref name="reference"/>: its size, and as the next sheet of a notebook, its colour and ruling.</summary>
    public static PageEntry NextSheet(PageEntry reference)
    {
        SizeF size = DisplaySize(reference);
        var page = new PageEntry { SourcePage = -1, Width = size.Width, Height = size.Height };
        if (reference.IsBlank) CopyPaper(reference, page);
        return page;
    }

    /// <summary>Rules a blank page with <paramref name="style"/>, keeping how far its spacing was from the usual.</summary>
    public static void Rule(PageEntry entry, PaperStyle style)
    {
        float usual = PaperPattern.DefaultSpacing(entry.Paper);
        float scale = entry.PaperSpacing > 0 && usual > 0 ? entry.PaperSpacing / usual : 1;
        entry.Paper = style;
        entry.PaperSpacing = scale == 1 ? 0 : PaperPattern.DefaultSpacing(style) * scale;
    }

    public static bool SamePaper(PageEntry a, PageEntry b) =>
        (a.Background, a.Paper, a.PaperSpacing, a.PaperLines) == (b.Background, b.Paper, b.PaperSpacing, b.PaperLines);

    public static void CopyPaper(PageEntry from, PageEntry to)
    {
        to.Background = from.Background;
        to.Paper = from.Paper;
        to.PaperSpacing = from.PaperSpacing;
        to.PaperLines = from.PaperLines;
    }
}
