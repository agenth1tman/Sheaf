using Sheaf.Core.IO;
using Sheaf.Core.Notes;
using Sheaf.Platform;
using Sheaf.Shell;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>
/// What can be done to notebooks and recent files, the same from Home and from the tab that shows them all: their
/// menus, renaming, moving, and sending them to the Recycle Bin or off the Recent list.
/// </summary>
internal sealed class LibraryActions(Control owner, IShell shell)
{
    public string LibraryRoot => NotebookLibrary.Root(shell.Settings);

    /// <summary>Runs a change to the library, telling the user if the file system says no.</summary>
    public void Change(Action change, string doing)
    {
        try { change(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfSharp.Pdf.IO.PdfReaderException)
        {
            ActivityLog.Error(doing, ex);
            AskDialog.Tell(owner.FindForm(), "Couldn’t Change the Library", ex.Message);
        }
    }

    /// <summary>An open notebook keeps its file name and place while it's open; this says so and returns true.</summary>
    public bool StillOpen(ShelfItem item)
    {
        bool open = item.Kind == ShelfItem.Kinds.Notebook ? shell.IsOpen(item.Path)
            : Directory.Exists(item.Path) && Directory.EnumerateFiles(item.Path, "*.pdf").Any(shell.IsOpen);
        if (open) AskDialog.Tell(owner.FindForm(), $"{item.Title} Is Open", "Close its tab first, then try again.");
        return open;
    }

    public void ShowNotebookMenu(ShelfItem item, Control over, Point at, Action<ShelfItem> open)
    {
        var menu = Menus.Create();
        menu.Items.Add(Menus.Item("Open", () => open(item), "Enter"));
        menu.Items.Add(Menus.Item("Rename…", () => Rename(item)));
        if (item.Kind == ShelfItem.Kinds.Notebook)
        {
            var cover = new ToolStripMenuItem("Cover Colour") { Padding = new Padding(4, 6, 4, 6) };
            foreach (var (name, argb) in Notebooks.Covers)
                cover.DropDownItems.Add(Menus.Item(name, () => { if (!StillOpen(item)) Change(() => NotebookLibrary.SetCover(item.Path, argb), "changing a cover"); }, isChecked: item.Cover == argb));
            menu.Items.Add(cover);
            var move = new ToolStripMenuItem("Move To") { Padding = new Padding(4, 6, 4, 6) };
            string here = Path.GetDirectoryName(item.Path)!;
            foreach (string folder in new[] { LibraryRoot }.Concat(NotebookLibrary.Shelves(LibraryRoot)))
            {
                string name = folder == LibraryRoot ? "No Shelf" : Path.GetFileName(folder);
                var target = Menus.Item(name, () => MoveTo(item, folder));
                target.Enabled = !string.Equals(folder, here, StringComparison.OrdinalIgnoreCase);
                move.DropDownItems.Add(target);
            }
            menu.Items.Add(move);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item("Show in Folder", () => Native.ShowInExplorer(item.Path)));
        menu.Items.Add(Menus.Item("Move to Recycle Bin", () => Recycle([item]), "Del"));
        menu.Closed += (_, _) => owner.BeginInvoke(menu.Dispose);
        Menus.Show(menu, over, at);
    }

    public void MoveTo(ShelfItem item, string folder)
    {
        if (!StillOpen(item)) Change(() => NotebookLibrary.Move(item.Path, folder), "moving a notebook");
    }

    public void Rename(ShelfItem item)
    {
        if (StillOpen(item)) return;
        string what = item.Kind == ShelfItem.Kinds.Shelf ? "Shelf" : "Notebook";
        if (NameDialog.Ask(owner.FindForm(), $"Rename {what}", null, "Name", item.Title, "Rename") is not { } name || name == item.Title) return;
        Change(() =>
        {
            if (item.Kind == ShelfItem.Kinds.Shelf) NotebookLibrary.RenameShelf(item.Path, name);
            else NotebookLibrary.Rename(item.Path, name);
        }, $"renaming {item.Path}");
    }

    /// <summary>Sends notebooks or shelves to the Recycle Bin, once the user agrees; open ones stay.</summary>
    public void Recycle(IReadOnlyList<ShelfItem> items)
    {
        var going = items.Where(item => item.Kind is ShelfItem.Kinds.Notebook or ShelfItem.Kinds.Shelf).ToList();
        if (going.Count == 0 || going.Any(StillOpen)) return;
        string title, text;
        if (going.Count == 1)
        {
            ShelfItem item = going[0];
            title = $"Move {item.Title} to the Recycle Bin?";
            text = item.Kind == ShelfItem.Kinds.Shelf
                ? $"The shelf and the {Core.Words.Count(item.Count, "notebook", "notebooks")} on it go to the Recycle Bin. You can put them back from there."
                : "It goes to the Recycle Bin. You can put it back from there.";
        }
        else
        {
            title = $"Move {going.Count} Notebooks to the Recycle Bin?";
            text = "They go to the Recycle Bin. You can put them back from there.";
        }
        if (AskDialog.Ask(owner.FindForm(), title, text, "Move to Recycle Bin") != DialogResult.OK) return;
        Change(() => { foreach (ShelfItem item in going) NotebookLibrary.Recycle(item.Path); }, "recycling notebooks");
    }

    // Recent files ---------------------------------------------------------------------------------

    public void OpenRecent(HistoryEntry entry)
    {
        if (FileKinds.Of(entry.Path) == FileKind.Pdf) shell.OpenDocument(entry.Path);
        else if (Directory.Exists(entry.Path) || File.Exists(entry.Path)) Native.ShowInExplorer(entry.Path);
    }

    /// <summary>Takes files off the Recent list (every time each was used); the files themselves stay.</summary>
    public void RemoveRecent(IReadOnlyList<HistoryEntry> entries)
    {
        var paths = entries.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        History.Remove([.. History.Entries.Where(item => paths.Contains(item.Path))]);
        ScreenReader.Say(owner, entries.Count == 1 ? $"Removed {Path.GetFileName(entries[0].Path)} from Recent" : $"Removed {entries.Count} files from Recent");
    }

    public void ShowRecentMenu(IReadOnlyList<HistoryEntry> entries, Control over, Point at)
    {
        if (entries.Count == 0) return;
        var menu = Menus.Create();
        menu.Items.Add(Menus.Item(entries.Count == 1 ? "Open" : $"Open {entries.Count} Files", () => { foreach (HistoryEntry entry in entries) OpenRecent(entry); }));
        if (entries.Count == 1)
        {
            string path = entries[0].Path;
            var folder = Menus.Item("Show in Folder", () => Native.ShowInExplorer(path));
            folder.Enabled = File.Exists(path) || Directory.Exists(path);
            menu.Items.Add(folder);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item("Remove from Recent", () => RemoveRecent(entries), "Del"));
        menu.Items.Add(Menus.Item("Clear Recent", ClearRecent));
        menu.Closed += (_, _) => owner.BeginInvoke(menu.Dispose);
        Menus.Show(menu, over, at);
    }

    public void ClearRecent()
    {
        if (AskDialog.Ask(owner.FindForm(), "Clear the Recent List?", "The files themselves stay where they are.", "Clear Recent") != DialogResult.OK) return;
        History.Clear();
    }
}
