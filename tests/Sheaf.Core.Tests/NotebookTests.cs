using System.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Sheaf.Core.Editing;
using Sheaf.Core.Notes;

namespace Sheaf.Core.Tests;

public class NotebookTests
{
    [Fact]
    public void ANewNotebookListsWithItsTitleCoverAndPaper()
    {
        using var temp = new TempFolder();
        int green = Notebooks.Covers[2].Argb;
        string path = Notebooks.Create(temp.File("library"), "Physics: Waves", green, new SizeF(595, 842), unchecked((int)0xFFFFFFFF), PaperStyle.Lined, temp.File("work"));
        // The colon can't be in a file name; the title keeps it.
        Assert.Equal("Physics Waves.pdf", Path.GetFileName(path));

        NotebookInfo info = Notebooks.ReadInfo(path);
        Assert.Equal((green, 1), (info.Cover, info.Pages));

        EditDocument opened = DocumentStore.Open(path, temp.File("open"), null);
        Assert.Equal("Physics: Waves", opened.Title);
        Assert.NotNull(opened.Notebook);
        Assert.True(opened.Pages[0].IsBlank);
        Assert.Equal(PaperStyle.Lined, opened.Pages[0].Paper);

        // A second notebook of the same name gets a number rather than replacing the first.
        string second = Notebooks.Create(temp.File("library"), "Physics: Waves", green, new SizeF(595, 842), unchecked((int)0xFFFFFFFF), PaperStyle.Plain, temp.File("work2"));
        Assert.Equal("Physics Waves (2).pdf", Path.GetFileName(second));
    }

    [Fact]
    public void SectionsAndTheLastPageComeBackAndAreTheBookmarks()
    {
        using var temp = new TempFolder();
        string path = Notebooks.Create(temp.File("library"), "Chemistry", Notebooks.Covers[0].Argb, new SizeF(595, 842), unchecked((int)0xFFFFFFFF), PaperStyle.Grid, temp.File("work"));
        EditDocument notebook = DocumentStore.Open(path, temp.File("open"), null);
        for (int i = 0; i < 3; i++) notebook.Pages.Add(new PageEntry { SourcePage = -1, Width = 595, Height = 842 });
        notebook.Notebook!.Sections = [new(notebook.Pages[0].Id, "Atoms"), new(notebook.Pages[2].Id, "Bonds")];
        notebook.Notebook.LastPage = 3;
        // Pages move: the section follows its page.
        (notebook.Pages[2], notebook.Pages[1]) = (notebook.Pages[1], notebook.Pages[2]);
        DocumentStore.Save(notebook, path, keepEditable: true);

        EditDocument again = DocumentStore.Open(path, temp.File("again"), null);
        Assert.Equal(3, again.Notebook!.LastPage);
        Assert.Equal([("Atoms", 0), ("Bonds", 1)], again.Notebook.Sections.Select(section => (section.Name, again.Pages.FindIndex(page => page.Id == section.PageId))));
        using PdfDocument pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        Assert.Equal(["Atoms", "Bonds"], pdf.Outlines.Select(outline => outline.Title));

        // Saved again, the bookmarks are the sections, not the old ones plus the new.
        again.Notebook.Sections.RemoveAt(0);
        DocumentStore.Save(again, path, keepEditable: true);
        using PdfDocument third = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        Assert.Equal(["Bonds"], third.Outlines.Select(outline => outline.Title));
    }

    [Fact]
    public void ATitledPdfSavesAgainAndAgain()
    {
        using var temp = new TempFolder();
        string path = temp.File("titled.pdf");
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"));
        edit.Title = "Lab Book";
        DocumentStore.Save(edit, path, keepEditable: true);
        for (int i = 0; i < 2; i++)
        {
            EditDocument again = DocumentStore.Open(path, temp.File($"again{i}"), null);
            again.Title = $"Lab Book {i}";
            DocumentStore.Save(again, path, keepEditable: true);
        }
        Assert.Equal("Lab Book 1", DocumentStore.Open(path, temp.File("last"), null).Title);
    }

    [Fact]
    public void HandwritingStoresCompactlyAndOldFilesStillOpen()
    {
        using var temp = new TempFolder();
        // A page as Sheaf 1.1 stored it: the objects as a plain string, points written out in full.
        string old = temp.File("old.pdf");
        using (var document = new PdfDocument())
        {
            PdfPage page = document.AddPage();
            page.Elements.SetString("/SheafObjects", "[{\"Kind\":5,\"Strokes\":[[{\"IsEmpty\":false,\"X\":10.5,\"Y\":20},{\"IsEmpty\":false,\"X\":30,\"Y\":40.25}]],\"StrokeWidth\":2}]");
            document.Save(old);
        }
        PageObject stroke = Assert.Single(DocumentStore.Open(old, temp.File("w1"), null).Pages[0].Objects);
        Assert.Equal([new PointF(10.5f, 20), new PointF(30, 40.25f)], stroke.Strokes[0]);

        // A page of handwriting: 180 words of 25 points each, with pressure.
        var random = new Random(3);
        EditDocument edit = DocumentStore.CreateBlank(temp.File("w2"));
        for (int word = 0; word < 180; word++)
            edit.Pages[0].Objects.Add(new PageObject
            {
                Kind = MarkKind.Ink, StrokeColor = Color.Navy.ToArgb(), StrokeWidth = 1.5f,
                Strokes = [[.. Enumerable.Range(0, 25).Select(i => new PointF(40 + word % 6 * 88 + i * 2.8f, 80 + word / 6 * 24 + (float)random.NextDouble() * 6))]],
                Pressures = [[.. Enumerable.Range(0, 25).Select(_ => (float)random.NextDouble())]],
            });
        string path = temp.File("dense.pdf");
        DocumentStore.Save(edit, path, keepEditable: true);
        Assert.True(new FileInfo(path).Length < 200_000, $"{new FileInfo(path).Length} bytes");
        EditDocument again = DocumentStore.Open(path, temp.File("w3"), null);
        Assert.Equal(180, again.Pages[0].Objects.Count);
        Assert.Equal(edit.Pages[0].Objects[7].Strokes[0][3].X, again.Pages[0].Objects[7].Strokes[0][3].X, 2);
    }

    [Fact]
    public void APageWhoseBoxIsUpsideDownOpens()
    {
        using var temp = new TempFolder();
        string path = temp.File("flipped.pdf");
        using (var document = new PdfDocument())
        {
            PdfPage page = document.AddPage();
            // Top before bottom, as some generators write it.
            page.Elements["/MediaBox"] = new PdfArray(document, new PdfInteger(0), new PdfInteger(792), new PdfInteger(612), new PdfInteger(0));
            document.Save(path);
        }
        PageEntry opened = Assert.Single(DocumentStore.Open(path, temp.File("work"), null).Pages);
        Assert.Equal((612f, 792f), (opened.Width, opened.Height));
    }

    [Fact]
    public void AnOrdinaryPdfIsNoNotebook()
    {
        using var temp = new TempFolder();
        string path = temp.File("plain.pdf");
        using (var document = new PdfDocument())
        {
            document.AddPage();
            document.AddPage();
            document.Save(path);
        }
        Assert.Null(DocumentStore.Open(path, temp.File("work"), null).Notebook);
        NotebookInfo info = Notebooks.ReadInfo(path);
        Assert.Equal(("plain", 2, Notebooks.Covers[0].Argb), (info.Title, info.Pages, info.Cover));
    }
}
