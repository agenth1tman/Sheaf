using System.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;

namespace Sheaf.Core.Tests;

public class PaperTests
{
    [Fact]
    public void EachRulingHasItsLinesWhereTheyBelong()
    {
        const float width = 595, height = 842;
        int color = unchecked((int)0xFFBECCDE);
        Assert.Empty(PaperPattern.Marks(PaperStyle.Plain, 20, color, width, height));

        // Ruled: level lines across the page, evenly spaced, with room for a heading.
        var lined = PaperPattern.Marks(PaperStyle.Lined, 20, color, width, height);
        Assert.All(lined, mark => Assert.True(mark.From.Y == mark.To.Y && mark.From.X == 0 && mark.To.X == width));
        Assert.Equal(60, lined[0].From.Y, 0.01);
        Assert.Equal(20, lined[1].From.Y - lined[0].From.Y, 0.01);
        Assert.True(lined[^1].From.Y < height);

        // A grid is centred: the margins left over at either side are equal.
        var grid = PaperPattern.Marks(PaperStyle.Grid, 20, color, width, height);
        var columns = grid.Where(mark => mark.From.X == mark.To.X).Select(mark => mark.From.X).ToList();
        Assert.Equal(columns[0], width - columns[^1], 0.01);

        // A maths grid draws every fifth line bolder.
        var maths = PaperPattern.Marks(PaperStyle.MathsGrid, 10, color, width, height).Where(mark => mark.From.X == mark.To.X).ToList();
        var bold = maths.Where(mark => mark.Width > 0.5f).Select(mark => mark.From.X).ToList();
        Assert.True(bold.Count >= 2);
        Assert.Equal(50, bold[1] - bold[0], 0.01);

        // Dots sit inside the page; Cornell has its cue column and summary line; music has staves of five.
        Assert.All(PaperPattern.Marks(PaperStyle.Dotted, 20, color, width, height), mark => Assert.True(mark.Dot && mark.From.X > 0 && mark.From.X < width));
        var cornell = PaperPattern.Marks(PaperStyle.Cornell, 20, color, width, height);
        Assert.Contains(cornell, mark => mark.From.X == mark.To.X && Math.Abs(mark.From.X - MathF.Round(width * 0.3f)) < 0.01f);
        Assert.Equal(0, PaperPattern.Marks(PaperStyle.Music, 6, color, width, height).Count % 5);
    }

    [Fact]
    public void AKeptEditableBlankPageOpensBlankWithItsPaper()
    {
        using var temp = new TempFolder();
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"));
        PageEntry page = edit.Pages[0];
        page.Background = unchecked((int)0xFFFBF6E9);
        page.Paper = PaperStyle.Cornell;
        page.PaperSpacing = 18;
        page.PaperLines = unchecked((int)0xFF8899AA);
        page.Objects.Add(new PageObject { Kind = MarkKind.Ink, Strokes = [[new PointF(100, 100), new PointF(200, 150)]], StrokeColor = Color.Black.ToArgb(), StrokeWidth = 2 });
        // A second, plain white blank page, which saves with nothing drawn on it.
        edit.Pages.Add(new PageEntry { SourcePage = -1, Width = 300, Height = 400, Rotation = 90 });
        string path = temp.File("notes.pdf");
        DocumentStore.Save(edit, path, keepEditable: true);

        EditDocument again = DocumentStore.Open(path, temp.File("again"), null);
        PageEntry first = again.Pages[0], second = again.Pages[1];
        Assert.True(first.IsBlank);
        Assert.Equal((unchecked((int)0xFFFBF6E9), PaperStyle.Cornell, 18f, unchecked((int)0xFF8899AA)), (first.Background, first.Paper, first.PaperSpacing, first.PaperLines));
        Assert.Single(first.Objects);
        Assert.True(second.IsBlank);
        Assert.Equal((300f, 400f, 90), (second.Width, second.Height, second.Rotation));

        // Changed and saved again, it carries one paper layer, not the old one under the new.
        first.Paper = PaperStyle.Grid;
        string twice = temp.File("twice.pdf");
        DocumentStore.Save(again, twice, keepEditable: true);
        Assert.Equal(PaperStyle.Grid, DocumentStore.Open(twice, temp.File("third"), null).Pages[0].Paper);
        using PdfDocument saved = PdfReader.Open(twice, PdfDocumentOpenMode.Import);
        Assert.Equal(2, saved.PageCount);
    }

    [Fact]
    public void AFlattenedBlankPageIsAnOrdinaryPage()
    {
        using var temp = new TempFolder();
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"));
        edit.Pages[0].Paper = PaperStyle.Lined;
        string path = temp.File("flat.pdf");
        DocumentStore.Save(edit, path, keepEditable: false);
        Assert.False(DocumentStore.Open(path, temp.File("again"), null).Pages[0].IsBlank);
    }

    [Theory]
    [InlineData(PaperStyle.Lined)]
    [InlineData(PaperStyle.Dotted)]
    public async Task TheRulingIsInTheSavedPdf(PaperStyle style)
    {
        using var temp = new TempFolder();
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"), 200, 200);
        edit.Pages[0].Paper = style;
        edit.Pages[0].PaperSpacing = 20;
        edit.Pages[0].PaperLines = Color.Black.ToArgb();
        string path = temp.File("ruled.pdf");
        DocumentStore.Save(edit, path, keepEditable: true);
        using var preview = await PdfPreview.OpenAsync(path);
        using Bitmap page = await preview.RenderBitmapAsync(0, 400);
        // Dark ink in many separate rows down the page: the lines, or the rows of dots.
        var rows = Enumerable.Range(0, page.Height).Select(y => Enumerable.Range(0, page.Width).Any(x => page.GetPixel(x, y).GetBrightness() < 0.6f)).ToList();
        int bands = rows.Where((ink, y) => ink && (y == 0 || !rows[y - 1])).Count();
        Assert.True(bands >= (style == PaperStyle.Lined ? 6 : 8), $"{bands} rows of ink");
    }

    [Fact]
    public void ADottedPageStaysSmall()
    {
        using var temp = new TempFolder();
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"));
        edit.Pages[0].Paper = PaperStyle.Dotted;
        string path = temp.File("dotted.pdf");
        DocumentStore.Save(edit, path, keepEditable: true);
        // About 2,300 dots on A4: kept to a few bytes each, the page is a small part of a notebook.
        Assert.True(new FileInfo(path).Length < 40_000, $"{new FileInfo(path).Length} bytes");
    }

    [Fact]
    public void APageSavedByAnOlderSheafOpensAsBefore()
    {
        using var temp = new TempFolder();
        string path = temp.File("old.pdf");
        using (var document = new PdfDocument())
        {
            document.AddPage();
            document.Save(path);
        }
        Assert.False(DocumentStore.Open(path, temp.File("work"), null).Pages[0].IsBlank);
    }
}
