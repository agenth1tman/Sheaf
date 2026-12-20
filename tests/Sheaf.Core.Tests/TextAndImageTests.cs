using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.Core.Tests;

/// <summary>Phase 12: raised and lowered words, symbols and equations typed into a box, and pictures as documents.</summary>
public class TextAndImageTests
{
    static PageObject Box(string text) => new() { Kind = MarkKind.Text, Text = text, FontSize = 12, StrokeColor = unchecked((int)0xFF000000) };

    static string Scripts(PageObject item) => string.Concat(TextLayout.Runs(item).Select(run => run.Style.Script switch
    {
        TextScript.Super => "^" + run.Text,
        TextScript.Sub => "_" + run.Text,
        TextScript.Over => "[" + run.Text,
        TextScript.Under => "/" + run.Text + "]",
        _ => run.Text,
    }));

    [Fact]
    public void ChosenWordsAreRaisedAndPutBackOnTheLine()
    {
        PageObject box = Box("x2 and H2O");
        Assert.Equal(TextScript.Super, TextStyling.ToggleScript(box, 1, 2, TextScript.Super));
        Assert.Equal(TextScript.Sub, TextStyling.ToggleScript(box, 8, 9, TextScript.Sub));
        Assert.Equal("x^2 and H_2O", Scripts(box));
        // All of it raised already: the same toggle puts it back.
        Assert.Equal(TextScript.Normal, TextStyling.ToggleScript(box, 1, 2, TextScript.Super));
        Assert.Equal("x2 and H_2O", Scripts(box));
        // Lowering text half raised and half not lowers all of it.
        Assert.Equal(TextScript.Sub, TextStyling.ToggleScript(box, 0, 2, TextScript.Sub));
        Assert.Equal("_x2 and H_2O", Scripts(box));
        TextStyling.ToggleScript(box, 0, 2, TextScript.Sub);
        TextStyling.ToggleScript(box, 8, 9, TextScript.Sub);
        // Back to one plain style, the box keeps no stretches, so Sheaf 1.2 reads it as a plain box.
        Assert.Empty(box.Spans);
    }

    [Fact]
    public void AnEquationGoesInAtTheCaretInTheSymbolFont()
    {
        PageObject box = Box("Energy:  is famous");
        TextStyling.Restyle(box, 0, box.Text.Length, span => span.Bold = true);
        int caret = TextStyling.Insert(box, 8, 0, MathText.Parse("E = mc^2"), MathText.SymbolFont);
        Assert.Equal("Energy: E = mc2 is famous", box.Text);
        Assert.Equal(15, caret);
        Assert.Equal("Energy: E = mc^2 is famous", Scripts(box));
        var runs = TextLayout.Runs(box);
        // The equation is in the symbol font and not bold; the words round it keep their own font and bold.
        Assert.All(runs.Where(run => run.Text is "E = mc" or "2"), run =>
        {
            Assert.Equal(MathText.SymbolFont, run.Style.Font);
            Assert.False(run.Style.Bold);
        });
        Assert.True(runs[0].Style.Bold);
        Assert.Null(runs[0].Style.Font);
        Assert.True(runs[^1].Style.Bold);
    }

    [Fact]
    public void AnInsertedSymbolReplacesTheChosenText()
    {
        PageObject box = Box("angle a here");
        int caret = TextStyling.Insert(box, 6, 1, [("θ", TextScript.Normal)], MathText.SymbolFont);
        Assert.Equal("angle θ here", box.Text);
        Assert.Equal(7, caret);
        Assert.Equal(MathText.SymbolFont, TextLayout.Runs(box)[1].Style.Font);
    }

    [Fact]
    public void AnInsertedFractionStacksOnThePage()
    {
        PageObject box = Box("half is ");
        TextStyling.Insert(box, box.Text.Length, 0, MathText.Parse(@"\frac{1}{2}"), MathText.SymbolFont);
        Assert.Equal("half is [1/2]", Scripts(box));
        List<TextLine> lines = TextLayout.Lay(box, 400, (text, _) => text.Length * 6, _ => 14);
        Assert.Single(lines);
        Assert.Contains(lines[0].Pieces, piece => piece.Bar);
        Assert.True(lines[0].Lead > 0);
    }

    [Fact]
    public void AWholeBoxIsRaisedAndPutBack()
    {
        PageObject box = Box("note");
        StyleChoices.SetScript(box, TextScript.Super);
        Assert.Equal(TextScript.Super, StyleChoices.ScriptOf(box));
        Assert.Equal("^note", Scripts(box));
        StyleChoices.SetScript(box, TextScript.Normal);
        Assert.Equal(TextScript.Normal, StyleChoices.ScriptOf(box));
        Assert.Empty(box.Spans);
        // Typed past its stretches (an older box): raised all through.
        box.Spans = [new TextSpan { Length = 2, Bold = true }];
        StyleChoices.SetScript(box, TextScript.Sub);
        Assert.Equal("_no_te", Scripts(box));
    }

    [Fact]
    public void TheSymbolGroupsHoldSingleCharacters()
    {
        Assert.Equal(5, MathText.SymbolGroups.Count);
        foreach (var (heading, symbols) in MathText.SymbolGroups)
        {
            Assert.False(string.IsNullOrWhiteSpace(heading));
            Assert.NotEmpty(symbols);
            Assert.All(symbols, c => Assert.False(char.IsSurrogate(c)));
        }
        Assert.Contains('α', MathText.SymbolGroups[0].Symbols);
    }

    static byte[] Picture(int width, int height, bool seeThrough, bool jpeg = false)
    {
        using SKBitmap bitmap = Pictures.New(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            if (seeThrough) canvas.DrawRect(0, 0, width / 2f, height, new SKPaint { Color = SKColors.Transparent, BlendMode = SKBlendMode.Src });
        }
        return jpeg ? Pictures.Jpeg(bitmap, 90) : Pictures.Png(bitmap);
    }

    [Fact]
    public void APictureOpensAsAPageItsOwnSize()
    {
        using var temp = new TempFolder();
        EditDocument png = ImageDocuments.FromPicture(Picture(40, 20, seeThrough: true), temp.File("a"));
        PageEntry page = png.Pages[0];
        Assert.Equal(30, page.Width, 2);
        Assert.Equal(15, page.Height, 2);
        Assert.Equal(ImageDocuments.SeeThrough, page.Background);
        PageObject picture = Assert.Single(page.Objects);
        Assert.Equal(MarkKind.Image, picture.Kind);
        Assert.Equal(new RectangleF(0, 0, 30, 15), picture.Bounds);
        Assert.Equal((40, 20), ImageDocuments.PixelSize(page));

        EditDocument jpeg = ImageDocuments.FromPicture(Picture(40, 20, seeThrough: false, jpeg: true), temp.File("b"));
        Assert.Equal(ImageDocuments.White, jpeg.Pages[0].Background);
        Assert.Throws<ToolException>(() => ImageDocuments.FromPicture([1, 2, 3, 4], temp.File("c")));
    }

    [Fact]
    public void ASeeThroughImageExportsSeeThroughAsPngAndWhiteAsJpeg()
    {
        using var temp = new TempFolder();
        EditDocument document = ImageDocuments.Blank(100, 50, ImageDocuments.SeeThrough, temp.File("blank"));
        PageEntry page = document.Pages[0];
        Assert.True(Shared.Drawing.PageDrawing.IsSeeThrough(page));
        // A red box on the right half, in points.
        page.Objects.Add(new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(45, 0, 30, 37.5f), FillColor = unchecked((int)0xFFFF0000), StrokeWidth = 0, StrokeColor = unchecked((int)0xFFFF0000) });

        using SKBitmap png = Pictures.Decode(ImageDocuments.Export(page, jpeg: false));
        Assert.Equal(100, png.Width);
        Assert.Equal(50, png.Height);
        Assert.Equal(0, png.GetPixel(10, 25).Alpha);
        SKColor inside = png.GetPixel(80, 25);
        Assert.True(inside.Red > 240 && inside.Green < 20 && inside.Alpha == 255);

        using SKBitmap jpeg = Pictures.Decode(ImageDocuments.Export(page, jpeg: true));
        SKColor outside = jpeg.GetPixel(10, 25);
        Assert.True(outside.Red > 245 && outside.Green > 245 && outside.Blue > 245);
    }

    [Fact]
    public void ABlankImageTakesItsColourAndKeepsWithinItsLimits()
    {
        using var temp = new TempFolder();
        EditDocument document = ImageDocuments.Blank(20000, 0, unchecked((int)0xFF2040A0), temp.File("blank"));
        // The sides are kept between 1 pixel and the largest.
        Assert.Equal(unchecked((int)0xFF2040A0), document.Pages[0].Background);
        Assert.Equal((ImageDocuments.LargestSide, 1), ImageDocuments.PixelSize(document.Pages[0]));
        using SKBitmap drawn = ImageDocuments.Render(ImageDocuments.Blank(4, 4, unchecked((int)0xFF2040A0), temp.File("small")).Pages[0], keepSeeThrough: true);
        Assert.Equal(new SKColor(0x20, 0x40, 0xA0), drawn.GetPixel(2, 2));
    }

    [Fact]
    public void ATurnedPageExportsSideways()
    {
        using var temp = new TempFolder();
        PageEntry page = ImageDocuments.Blank(30, 10, ImageDocuments.White, temp.File("blank")).Pages[0];
        page.Rotation = 90;
        Assert.Equal((10, 30), ImageDocuments.PixelSize(page));
        using SKBitmap drawn = ImageDocuments.Render(page, keepSeeThrough: false);
        Assert.Equal(10, drawn.Width);
        Assert.Equal(30, drawn.Height);
    }

    [Fact]
    public void PicturesExportedTogetherAreNumbered()
    {
        Assert.Equal("Notes.png", ImageDocuments.NumberedName("Notes", 0, 1, jpeg: false));
        Assert.Equal("Notes 3.jpg", ImageDocuments.NumberedName("Notes", 2, 4, jpeg: true));
        Assert.True(ImageDocuments.IsPicture(@"C:\a\Photo.JPEG"));
        Assert.False(ImageDocuments.IsPicture("scan.pdf"));
        Assert.True(ImageDocuments.IsJpeg("x.jpg"));
    }

    [Fact]
    public async Task APdfsPagesExportAsPicturesAt200Dpi()
    {
        using var temp = new TempFolder();
        EditDocument document = DocumentStore.CreateBlank(temp.File("work"), 72, 144);
        document.Pages.Add(PageOperations.NextSheet(document.Pages[0]));
        document.Pages[1].Objects.Add(new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(0, 0, 72, 144), FillColor = unchecked((int)0xFF00AA00), StrokeWidth = 0 });
        string flat = temp.File("flat.pdf");
        DocumentStore.Save(document, flat, keepEditable: false);
        var made = new List<(int Index, int Count, byte[] Bytes)>();
        await ImageDocuments.ExportPagesAsync(flat, jpeg: false, (index, count, bytes) =>
        {
            made.Add((index, count, bytes));
            return Task.CompletedTask;
        });
        Assert.Equal(2, made.Count);
        Assert.All(made, page => Assert.Equal(2, page.Count));
        using SKBitmap second = Pictures.Decode(made[1].Bytes);
        Assert.Equal(200, second.Width);
        Assert.Equal(400, second.Height);
        SKColor middle = second.GetPixel(100, 200);
        Assert.True(middle.Green > 140 && middle.Red < 40);
    }

    [Fact]
    public void ANewPdfIsOneBlankPageOfThePaperChosenAndSavesAsAPdf()
    {
        // Where measures are metric A4 comes first; in the United States, Letter (and Legal).
        Assert.Equal("A4", BlankDocuments.Papers(new System.Globalization.RegionInfo("GB"))[0].Name);
        Assert.Equal(["Letter", "Legal", "A4", "A3", "A5"], BlankDocuments.Papers(new System.Globalization.RegionInfo("US")).Select(paper => paper.Name));
        var a4 = BlankDocuments.Papers(new System.Globalization.RegionInfo("DE"))[0];
        Assert.Equal((595.28f, 841.89f), (a4.Width, a4.Height));

        using var temp = new TempFolder();
        EditDocument document = BlankDocuments.Pdf(612, 792, temp.File("work"));
        PageEntry page = Assert.Single(document.Pages);
        Assert.True(page.IsBlank);
        Assert.Equal((612f, 792f), (page.Width, page.Height));
        Assert.Equal(PaperStyle.Plain, page.Paper);
        string saved = temp.File("new.pdf");
        DocumentStore.Save(document, saved, keepEditable: true);
        Assert.Equal([612.0], TestPdfs.PageWidths(saved));
    }
}
