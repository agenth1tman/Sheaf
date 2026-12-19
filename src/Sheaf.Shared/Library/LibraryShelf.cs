using System.Globalization;
using Sheaf.Core;
using Sheaf.Core.Notes;

namespace Sheaf.Shared;

/// <summary>A tile on Home's notebook shelf: a shelf (a folder of notebooks), a notebook, or the way back out of a shelf.</summary>
public sealed record LibraryItem(LibraryItem.Kinds Kind, string Path, string Title, int Cover = 0, int Pages = 0, DateTime Modified = default, int Count = 0)
{
    public enum Kinds { Shelf, Notebook, Up }

    /// <summary>The line under a tile: a notebook's pages and when it was written in, or how many notebooks a shelf holds.</summary>
    public string Details => Kind switch
    {
        Kinds.Notebook => $"{Words.Pages(Pages)} · {LibraryShelf.When(Modified)}",
        Kinds.Shelf => Words.Count(Count, "notebook", "notebooks"),
        _ => "Back to all notebooks",
    };
}

/// <summary>What Home shows of the library and of the files opened lately, the same on every platform.</summary>
public static class LibraryShelf
{
    /// <summary>The tiles of a folder of the library: its shelves (at the top only), then its notebooks, newest first.</summary>
    public static List<LibraryItem> Items(AppSettings settings, string? shelf = null)
    {
        string root = NotebookLibrary.Root(settings);
        var items = new List<LibraryItem>();
        if (shelf is null)
            items.AddRange(NotebookLibrary.Shelves(root).Select(folder =>
                new LibraryItem(LibraryItem.Kinds.Shelf, folder, Path.GetFileName(folder), Count: NotebookLibrary.CountIn(folder))));
        else items.Add(new LibraryItem(LibraryItem.Kinds.Up, root, "All Notebooks"));
        items.AddRange(NotebookLibrary.Notebooks(shelf ?? root).Select(info =>
            new LibraryItem(LibraryItem.Kinds.Notebook, info.Path, info.Title, info.Cover, info.Pages, info.Modified)));
        return items;
    }

    /// <summary>When a notebook was last written in: the time today, "Yesterday", or the day.</summary>
    public static string When(DateTime made)
    {
        var culture = CultureInfo.CurrentCulture;
        if (made.Date == DateTime.Today) return made.ToString("HH:mm", culture);
        if (made.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        return made.ToString("d MMM", culture);
    }

    /// <summary>When a recent file was opened or made: "Today, 14:05", "Yesterday", or the day.</summary>
    public static string Opened(DateTime made)
    {
        var culture = CultureInfo.CurrentCulture;
        if (made.Date == DateTime.Today) return "Today, " + made.ToString("HH:mm", culture);
        if (made.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        return made.ToString("d MMM", culture);
    }

    /// <summary>
    /// Where a recent file is, in words: "Notebooks" (with the shelf) for the library, "Opened from another app" for
    /// the copies kept of files other apps handed over (Android), and the folder itself for anything else.
    /// </summary>
    public static string Where(string path, string notebookRoot, string openedFolder)
    {
        string folder = Path.GetDirectoryName(path) ?? "";
        if (Same(folder, openedFolder)) return "Opened from another app";
        if (Same(folder, notebookRoot)) return "Notebooks";
        if (Same(Path.GetDirectoryName(folder) ?? "", notebookRoot)) return "Notebooks › " + Path.GetFileName(folder);
        return folder;
    }

    static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The cover colours a new notebook can have, with their names: Atelier's pigments.</summary>
    public static IReadOnlyList<(string Name, int Argb)> Covers => Design.Atelier.Covers;
}
