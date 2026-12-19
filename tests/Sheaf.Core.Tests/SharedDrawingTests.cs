using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.Core.Tests;

public class SharedDrawingTests
{
    static PageEntry Page() => new() { SourcePage = -1, Width = 595, Height = 842, Paper = PaperStyle.Lined };

    /// <summary>A page with one of every kind of object, drawn to a picture of its own.</summary>
    /// <summary>
    /// A page that only gained a stroke is drawn as its earlier picture with the stroke over it (the editor does this
    /// rather than draw a dense page again): it must come out as the page drawn afresh does.
    /// </summary>
    [Fact]
    public void APictureWithAnAdditionDrawsAsThePageAfresh()
    {
        PageEntry page = Page();
        PageObject first = new() { Kind = MarkKind.Rectangle, Bounds = new RectangleF(60, 60, 200, 120), StrokeColor = unchecked((int)0xFF000000), StrokeWidth = 3, FillColor = unchecked((int)0x6000A0FF) };
        var stroke = new PageObject { Kind = MarkKind.Ink, StrokeColor = unchecked((int)0xFFE5484D), StrokeWidth = 4, Strokes = [[new(40, 100), new(160, 140), new(300, 90)]] };
        stroke.FitToStrokes();
        page.Objects.Add(first);
        using SKPicture before = PageDrawing.Record(page, null);
        page.Objects.Add(stroke);
        using SKPicture afresh = PageDrawing.Record(page, null);
        using SKPicture added = PageDrawing.RecordObjects(page, [stroke]);
        using SKPicture over = PageDrawing.Over(before, added);
        Assert.Equal(afresh.CullRect, over.CullRect);
        using SKBitmap a = Draw(afresh), b = Draw(over);
        int differ = 0;
        for (int y = 0; y < a.Height; y += 2)
            for (int x = 0; x < a.Width; x += 2)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) differ++;
        Assert.Equal(0, differ);
        // And the stroke is there, over the box.
        Assert.True(b.GetPixel(160, 140).Red > 180);

        static SKBitmap Draw(SKPicture picture)
        {
            var bitmap = new SKBitmap(595, 842);
            using var canvas = new SKCanvas(bitmap);
            canvas.DrawPicture(picture);
            return bitmap;
        }
    }

    [Fact]
    public void EveryKindOfObjectDraws()
    {
        PageEntry page = Page();
        var ink = new PageObject { Kind = MarkKind.Ink, StrokeColor = unchecked((int)0xFF2563EB), StrokeWidth = 2, Strokes = [[new(50, 50), new(120, 80), new(180, 60)]] };
        ink.FitToStrokes();
        page.Objects.AddRange(
        [
            ink,
            new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(50, 120, 100, 60), StrokeColor = unchecked((int)0xFFE5484D), StrokeWidth = 2, FillColor = 0x3000FF00 },
            new PageObject { Kind = MarkKind.Ellipse, Bounds = new RectangleF(200, 120, 100, 60), StrokeColor = unchecked((int)0xFF000000), StrokeWidth = 1 },
            new PageObject { Kind = MarkKind.Arrow, StrokeColor = unchecked((int)0xFF000000), StrokeWidth = 2, Strokes = [[new(50, 250), new(250, 300)]], Bounds = new RectangleF(50, 250, 200, 50) },
            new PageObject { Kind = MarkKind.Text, Text = "Hello from the shared painter", Bounds = new RectangleF(50, 350, 200, 40), StrokeColor = unchecked((int)0xFF000000), FontSize = 14 },
            new PageObject { Kind = MarkKind.Highlight, Bounds = new RectangleF(50, 420, 120, 16), StrokeColor = unchecked((int)0xFFFACC15) },
            new PageObject { Kind = MarkKind.Note, Bounds = new RectangleF(300, 420, 22, 22), StrokeColor = unchecked((int)0xFFFDE047) },
            new PageObject { Kind = MarkKind.Redaction, Bounds = new RectangleF(300, 500, 100, 30) },
        ]);
        using SKPicture picture = PageDrawing.Record(page, null);
        using var surface = SKSurface.Create(new SKImageInfo(595, 842));
        surface.Canvas.DrawPicture(picture);
        using SKImage shot = surface.Snapshot();
        using SKBitmap pixels = SKBitmap.FromImage(shot);
        // The ink is blue where it was drawn; the paper is white well away from everything.
        SKColor stroke = pixels.GetPixel(120, 80), paper = pixels.GetPixel(560, 30);
        Assert.True(stroke.Blue > 200 && stroke.Red < 120, $"The ink should be blue: {stroke}");
        Assert.Equal(SKColors.White, paper);
        Assert.True(PageDrawing.TextWidth(page.Objects[4]) > 100);
    }

    [Fact]
    public async Task FindLooksInTextBoxesAndHandwriting()
    {
        var document = new EditDocument();
        PageEntry first = Page(), second = Page();
        first.Objects.Add(new PageObject { Kind = MarkKind.Text, Text = "Meeting about the budget", Bounds = new RectangleF(10, 10, 200, 30) });
        second.Handwriting = [new PageWord("budget", new RectangleF(40, 400, 60, 20))];
        document.Pages.AddRange([first, second]);
        List<FoundPlace> found = await new DocumentFinder().FindAsync(document, "budget");
        Assert.Equal([0, 1], found.Select(place => place.Page));
        Assert.Empty(await new DocumentFinder().FindAsync(document, "   "));
    }

    [Fact]
    public void LibraryListsShelvesThenNotebooks()
    {
        using var temp = new TempFolder();
        string root = temp.File("library");
        Directory.CreateDirectory(Path.Combine(root, "Physics"));
        var settings = new AppSettings { NotebookFolder = root };
        Core.Notes.Notebooks.Create(root, "Chemistry", LibraryShelf.Covers[1].Argb, new SizeF(595, 842), unchecked((int)0xFFFFFFFF), PaperStyle.Grid, temp.File("work"));
        List<LibraryItem> items = LibraryShelf.Items(settings);
        Assert.Equal([LibraryItem.Kinds.Shelf, LibraryItem.Kinds.Notebook], items.Select(item => item.Kind));
        Assert.Equal("Chemistry", items[1].Title);
        Assert.StartsWith("1 page", items[1].Details);
        Assert.Equal(LibraryItem.Kinds.Up, LibraryShelf.Items(settings, Path.Combine(root, "Physics"))[0].Kind);
    }

    /// <summary>Recent files say where they are in words for the library and for files other apps handed over.</summary>
    [Fact]
    public void RecentFilesSayWhereTheyAre()
    {
        string root = Path.Combine("C:", "Users", "Ann", "Sheaf Notebooks"), opened = Path.Combine("C:", "Data", "Opened");
        Assert.Equal("Notebooks", LibraryShelf.Where(Path.Combine(root, "Maths.pdf"), root, opened));
        Assert.Equal("Notebooks › Physics", LibraryShelf.Where(Path.Combine(root, "Physics", "Waves.pdf"), root, opened));
        Assert.Equal("Opened from another app", LibraryShelf.Where(Path.Combine(opened, "Lease.pdf"), root, opened));
        Assert.Equal(Path.Combine("D:", "Work"), LibraryShelf.Where(Path.Combine("D:", "Work", "Report.pdf"), root, opened));
    }
}
