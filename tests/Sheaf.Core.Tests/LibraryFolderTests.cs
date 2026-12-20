using Sheaf.Core.Editing;
using Sheaf.Shared;
using Xunit;

namespace Sheaf.Core.Tests;

/// <summary>Folders inside shelves: listed, counted, searched and named as places a notebook can go.</summary>
public class LibraryFolderTests
{
    static string Make(TempFolder temp, string folder, string title)
    {
        Directory.CreateDirectory(folder);
        return Core.Notes.Notebooks.Create(folder, title, LibraryShelf.Covers[0].Argb, new System.Drawing.SizeF(595, 842), unchecked((int)0xFFFFFFFF), PaperStyle.Lined, temp.File("work"));
    }

    [Fact]
    public void AShelfListsTheWayOutThenItsFoldersThenItsNotebooks()
    {
        using var temp = new TempFolder();
        string root = temp.File("library"), shelf = Path.Combine(root, "Semester 1"), folder = Path.Combine(shelf, "Calculus");
        Make(temp, shelf, "Algebra");
        Make(temp, folder, "Limits");
        var settings = new AppSettings { NotebookFolder = root };

        List<LibraryItem> onShelf = LibraryShelf.Items(settings, shelf);
        Assert.Equal([LibraryItem.Kinds.Up, LibraryItem.Kinds.Shelf, LibraryItem.Kinds.Notebook], onShelf.Select(item => item.Kind));
        Assert.Equal("All Notebooks", onShelf[0].Title);
        Assert.Equal("Calculus", onShelf[1].Title);
        Assert.Equal(1, onShelf[1].Count);

        // Inside the folder, the way out leads to its shelf.
        List<LibraryItem> inFolder = LibraryShelf.Items(settings, folder);
        Assert.Equal(LibraryItem.Kinds.Up, inFolder[0].Kind);
        Assert.Equal(shelf, inFolder[0].Path);
        Assert.Equal("Back to Semester 1", inFolder[0].Details);
        Assert.Equal("Limits", inFolder[1].Title);

        // The shelf counts the notebooks in its folders too.
        Assert.Equal(2, LibraryShelf.Items(settings).Single(item => item.Kind == LibraryItem.Kinds.Shelf).Count);
    }

    [Fact]
    public void EveryFolderAndEveryNotebookIsFoundDepthFirst()
    {
        using var temp = new TempFolder();
        string root = temp.File("library");
        string a = Path.Combine(root, "A"), a1 = Path.Combine(a, "One"), b = Path.Combine(root, "B");
        Make(temp, root, "Loose");
        Make(temp, a1, "Deep");
        Make(temp, b, "Other");
        Directory.CreateDirectory(Path.Combine(root, ".hidden"));
        File.SetAttributes(Path.Combine(root, ".hidden"), FileAttributes.Hidden | FileAttributes.Directory);

        Assert.Equal([root, a, a1, b], NotebookLibrary.Folders(root));
        Assert.Equal(["Deep", "Loose", "Other"], NotebookLibrary.AllNotebooks(root).Select(info => info.Title).Order());
        Assert.Equal(1, NotebookLibrary.CountIn(a));
        Assert.Equal(3, NotebookLibrary.CountIn(root));
    }

    [Fact]
    public void FoldersAreNamedFromTheirShelf()
    {
        using var temp = new TempFolder();
        string root = temp.File("library"), folder = Path.Combine(root, "Semester 1", "Calculus");
        Assert.Equal("No Shelf", LibraryShelf.FolderName(root, root));
        Assert.Equal("Semester 1", LibraryShelf.FolderName(root, Path.Combine(root, "Semester 1")));
        Assert.Equal("Semester 1 › Calculus", LibraryShelf.FolderName(root, folder));
        Assert.Equal(0, LibraryShelf.Depth(root, root));
        Assert.Equal(1, LibraryShelf.Depth(root, Path.Combine(root, "Semester 1")));
        Assert.Equal(2, LibraryShelf.Depth(root, folder));
        Assert.Equal("Notebooks › Semester 1 › Calculus", LibraryShelf.Where(Path.Combine(folder, "Limits.pdf"), root, temp.File("opened")));
    }

    [Fact]
    public void ANotebookMovesIntoAFolderAndOut()
    {
        using var temp = new TempFolder();
        string root = temp.File("library"), folder = Path.Combine(root, "Semester 1", "Calculus");
        string made = Make(temp, root, "Limits");
        Directory.CreateDirectory(folder);
        string moved = NotebookLibrary.Move(made, folder);
        Assert.True(File.Exists(moved));
        Assert.Equal(folder, Path.GetDirectoryName(moved));
        string back = NotebookLibrary.Move(moved, root);
        Assert.Equal(root, Path.GetDirectoryName(back));
        Assert.Equal(0, NotebookLibrary.CountIn(folder));
    }
}
