using System.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using Sheaf.Core.Editing;
using Sheaf.Core.Pdf;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;
using Xunit;

namespace Sheaf.Core.Tests;

/// <summary>Comment mode (marks that follow the words, notes, comments) and Fill &amp; Sign (fields, signatures).</summary>
public class CommentAndSignTests
{
    // Two lines of words, as PdfPig gives them: "The quick brown" and "fox jumps".
    static readonly List<PageWord> Words =
    [
        new("The", new RectangleF(100, 100, 30, 12)), new("quick", new RectangleF(134, 100, 40, 12)), new("brown", new RectangleF(178, 100, 44, 12)),
        new("fox", new RectangleF(100, 120, 26, 12)), new("jumps", new RectangleF(130, 120, 44, 12)),
    ];

    static PageEntry Page(bool mirrored = false) => new() { Width = 400, Height = 600, MirrorX = mirrored };

    [Fact]
    public void ADragMarksTheWordsBetweenLineByLine()
    {
        IReadOnlyList<RectangleF> lines = TextMarking.LinesBetween(Page(), Words, new PointF(150, 106), new PointF(110, 126));
        Assert.Equal(2, lines.Count);
        // From "quick" to the end of the line, then "fox" alone.
        Assert.Equal(134 - 1.5f, lines[0].Left, 1);
        Assert.Equal(222 + 1.5f, lines[0].Right, 1);
        Assert.Equal(100 - 1.5f, lines[1].Left, 1);
        Assert.Equal(126 + 1.5f, lines[1].Right, 1);
        Assert.Equal("quick brown\nfox", TextMarking.TextBetween(Page(), Words, new PointF(150, 106), new PointF(110, 126)));

        // A list of comments names a mark by the words it covers.
        Assert.Equal("quick brown fox", TextMarking.WordsIn(Page(), Words, TextMarking.LinesBetween(Page(), Words, new PointF(150, 106), new PointF(110, 126))));

        // A tap on a word marks that word.
        Assert.Single(TextMarking.LinesBetween(Page(), Words, new PointF(190, 105), new PointF(190, 105)));
        // Far from any word there is nothing to follow.
        Assert.Empty(TextMarking.LinesBetween(Page(), Words, new PointF(300, 400), new PointF(320, 420)));
    }

    [Fact]
    public void AMirroredPageFindsItsWordsTheOtherWayRound()
    {
        // "quick" sits at 134-174 on the page's content; mirrored across 400 points it shows at 226-266.
        PageEntry mirrored = Page(mirrored: true);
        Assert.True(TextMarking.IsOverText(mirrored, Words, new PointF(246, 106)));
        Assert.False(TextMarking.IsOverText(mirrored, Words, new PointF(154, 106)));
        RectangleF line = Assert.Single(TextMarking.LinesBetween(mirrored, Words, new PointF(246, 106), new PointF(246, 106)));
        Assert.Equal(226 - 1.5f, line.Left, 1);
    }

    [Fact]
    public void MarksOfSeveralLinesAreOneGroupAndOffTextABox()
    {
        var template = new PageObject { Kind = MarkKind.Highlight, StrokeColor = unchecked((int)0xFFFACC15) };
        List<PageObject> marks = TextMarking.Marks(template, [new RectangleF(10, 10, 80, 14), new RectangleF(10, 30, 40, 14)]);
        Assert.Equal(2, marks.Count);
        Assert.NotNull(marks[0].Group);
        Assert.Equal(marks[0].Group, marks[1].Group);
        Assert.NotEqual(marks[0].Id, marks[1].Id);
        Assert.Null(Assert.Single(TextMarking.Marks(template, [new RectangleF(10, 10, 80, 14)])).Group);

        // A flat sweep off the words still makes a mark a line high; a tap makes none.
        RectangleF box = TextMarking.DraggedBox(new PointF(50, 300), new PointF(200, 302));
        Assert.Equal(12, box.Height, 1);
        Assert.Empty(TextMarking.Marks(template, [TextMarking.DraggedBox(new PointF(50, 300), new PointF(51, 300))]));
    }

    [Fact]
    public void AMarksCommentIsSavedOnceAsARealPdfComment()
    {
        using var temp = new TempFolder();
        EditDocument document = DocumentStore.Open(TestPdfs.WithPages(temp.File("a.pdf"), 1), temp.File("work"), null);
        var template = new PageObject { Kind = MarkKind.Highlight, StrokeColor = unchecked((int)0xFFFACC15) };
        List<PageObject> marks = TextMarking.Marks(template, [new RectangleF(100, 100, 120, 14), new RectangleF(100, 120, 60, 14)]);
        document.Pages[0].Objects.AddRange(marks);
        var note = new PageObject { Kind = MarkKind.Note, X = 300, Y = 300, Width = 22, Height = 22, StrokeColor = unchecked((int)0xFFFDE047) };
        document.Pages[0].Objects.Add(note);
        // Set on the second line, it moves to whichever line holds it and the others carry none.
        marks[1].Comment = "stale";
        PageObject holder = Comments.HolderOf(marks)!;
        Comments.SetComment(document.Pages[0].Objects, holder, "Check this\r\nagain  ");
        Comments.SetComment(document.Pages[0].Objects, note, "A note");
        Assert.Equal("Check this\nagain", holder.Comment);
        Assert.Single(marks, mark => mark.Comment.Length > 0);

        DocumentStore.Save(document, temp.File("out.pdf"), keepEditable: true);
        using (PdfDocument saved = PdfFiles.OpenForImport(temp.File("out.pdf")))
        {
            var comments = Enumerable.Range(0, saved.Pages[0].Annotations.Count).Select(i => saved.Pages[0].Annotations[i])
                .Where(a => a.Elements.GetName("/Subtype") == "/Text").Select(a => a.Elements.GetString("/Contents")).ToList();
            Assert.Equal(2, comments.Count);
            Assert.Contains("Check this\nagain", comments);
            Assert.Contains("A note", comments);
        }

        // Opened again (by either app) the marks come back grouped, with the comment; the comments aren't doubled.
        EditDocument again = DocumentStore.Open(temp.File("out.pdf"), temp.File("work2"), null);
        List<CommentRow> rows = Comments.Rows(again);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Check this", rows[0].Title);
        Assert.Equal("Page 1 · Highlight", rows[0].Detail);
        Assert.Equal("A note", rows[1].Title);
        DocumentStore.Save(again, temp.File("out2.pdf"), keepEditable: true);
        using PdfDocument twice = PdfFiles.OpenForImport(temp.File("out2.pdf"));
        Assert.Equal(2, twice.Pages[0].Annotations.Count);
    }

    [Fact]
    public void HolderOfIsOnlyForOneNoteOrOneMark()
    {
        var a = new PageObject { Kind = MarkKind.Note };
        var b = new PageObject { Kind = MarkKind.Note };
        var shape = new PageObject { Kind = MarkKind.Rectangle };
        Assert.Same(a, Comments.HolderOf([a]));
        Assert.Null(Comments.HolderOf([a, b]));
        Assert.Null(Comments.HolderOf([shape]));
        Assert.Null(Comments.HolderOf([]));
    }

    [Fact]
    public void FieldsAreFoundByATapAndFilledInPlace()
    {
        using var temp = new TempFolder();
        EditDocument document = DocumentStore.Open(TestPdfs.WithForm(temp.File("form.pdf")), temp.File("work"), null);
        PageEntry page = document.Pages[0];
        Assert.Equal(2, FormFilling.On(document, page).Count());

        // "Name" spans 100-300 across, 120-140 down; "Agree" is a 14-point box at 100, 186.
        Assert.Equal("Name", FormFilling.At(document, page, new PointF(150, 130))?.Name);
        Assert.Null(FormFilling.At(document, page, new PointF(150, 146)));
        Assert.Equal("Name", FormFilling.At(document, page, new PointF(150, 146), slack: 8)?.Name);
        FormField agree = FormFilling.At(document, page, new PointF(107, 193))!;
        Assert.Equal(FieldKind.CheckBox, agree.Kind);
        Assert.Equal(["Name", "Agree"], FormFilling.InOrder(document.Fields).Select(field => field.Name));

        // Nothing changed: Windows' engine draws the fields, so the page draws none. Android's draws none either, so the
        // page draws the empty check box (its box); the empty text field shows nothing.
        Assert.Empty(FormFilling.Drawn(document, page, engineDrawsFields: true));
        DrawnField empty = Assert.Single(FormFilling.Drawn(document, page, engineDrawsFields: false));
        Assert.Equal((FieldKind.CheckBox, "false"), (empty.Kind, empty.Value));
        document.FieldValues["Agree"] = FormFilling.Toggled(FormFilling.ValueOf(document, agree));
        Assert.Equal("true", FormFilling.ValueOf(document, agree));
        Assert.True(FormFilling.IsChanged(document, agree));
        DrawnField drawn = Assert.Single(FormFilling.Drawn(document, page, engineDrawsFields: true));
        Assert.Equal(FieldKind.CheckBox, drawn.Kind);

        // A page added to the document has no fields of its own.
        Assert.Empty(FormFilling.On(document, new PageEntry { Source = -1, Width = 595, Height = 842 }));
    }

    [Fact]
    public void AnOptionButtonIsChosenWhereItIsTappedAndSaved()
    {
        using var temp = new TempFolder();
        string source = TestPdfs.WithOptions(temp.File("options.pdf"));
        EditDocument document = DocumentStore.Open(source, temp.File("work"), null);
        PageEntry page = document.Pages[0];
        FormField leave = Assert.Single(FormFilling.On(document, page));
        Assert.Equal(FieldKind.Radio, leave.Kind);
        Assert.Equal(["Annual", "Sick", "Unpaid"], leave.Buttons.Select(button => button.Option));

        // The buttons stand at 100, 220 and 340 across, 200-214 down: each takes its own tap, and the gaps none.
        Assert.Equal("Leave", FormFilling.At(document, page, new PointF(227, 207))?.Name);
        Assert.Equal("Sick", FormFilling.OptionAt(page, leave, new PointF(227, 207)));
        Assert.Equal("Unpaid", FormFilling.OptionAt(page, leave, new PointF(340, 218), slack: 8));
        Assert.Null(FormFilling.At(document, page, new PointF(170, 207)));
        Assert.Equal(3, FormFilling.BoxesOf(page, leave).Count());

        // Chosen, every button draws: the one chosen with its dot.
        document.FieldValues["Leave"] = "Sick";
        List<DrawnField> drawn = FormFilling.Drawn(document, page, engineDrawsFields: true);
        Assert.Equal(["false", "true", "false"], drawn.Select(each => each.Value));
        Assert.All(drawn, each => Assert.Equal(FieldKind.Radio, each.Kind));
        using var bitmap = new SKBitmap(20, 20);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Gray);
            PageDrawing.DrawField(canvas, drawn[1] with { Box = new RectangleF(3, 3, 14, 14) });
        }
        Assert.True(bitmap.GetPixel(10, 10).Red < 60);       // the dot
        Assert.Equal(SKColors.White, bitmap.GetPixel(4, 4));   // white behind, so the file's own button doesn't show
        Assert.Equal(SKColors.Gray, bitmap.GetPixel(1, 1));

        // Saved, the file holds the choice and its buttons show it.
        string saved = temp.File("saved.pdf");
        DocumentStore.Save(document, saved, keepEditable: true);
        using PdfDocument pdf = PdfSharp.Pdf.IO.PdfReader.Open(saved, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Assert.Equal("Sick", Assert.Single(FormFields.Read(pdf)).Value);
    }

    [Fact]
    public void AChangedFieldIsDrawnOverThePage()
    {
        var field = new DrawnField(FieldKind.Text, "Ada Lovelace", new RectangleF(10, 10, 120, 20), Multiline: false);
        using var bitmap = new SKBitmap(140, 40);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Gray);
            PageDrawing.DrawField(canvas, field);
        }
        // White behind it, so the file's old value doesn't show, and dark letters on that.
        Assert.Equal(SKColors.White, bitmap.GetPixel(125, 12));
        bool lettered = false;
        for (int x = 12; x < 100 && !lettered; x++)
            for (int y = 12; y < 28 && !lettered; y++)
                lettered = bitmap.GetPixel(x, y).Red < 100;
        Assert.True(lettered);
        Assert.Equal(SKColors.Gray, bitmap.GetPixel(5, 5));
    }

    [Fact]
    public void TicksAndCrossesArePlainWhateverThePenInHand()
    {
        var styles = new ToolStyles(_ => 40);
        styles.Ink.Pen = PenKind.PaintBrush;
        styles.Ink.Brush = new BrushLook { Id = "paint" };
        styles.Ink.Opacity = 0.5f;
        styles.Text.StrokeColor = unchecked((int)0xFF1D4ED8);
        foreach (EditTool tool in new[] { EditTool.Check, EditTool.Cross })
        {
            PageObject mark = styles.Create(tool);
            Assert.Equal(PenKind.Pen, mark.Pen);
            Assert.Null(mark.Brush);
            Assert.Equal(1, mark.Opacity);
            Assert.Equal(unchecked((int)0xFF1D4ED8), mark.StrokeColor);
        }
    }

    [Fact]
    public void TheStylePanelForATickStylesTheTextsColourOnly()
    {
        var styles = new ToolStyles(_ => 40);
        foreach (EditTool tool in new[] { EditTool.Check, EditTool.Cross })
        {
            StyleSections sections = StyleChoices.Sections([], tool, null);
            Assert.Equal(StyleFamily.Text, sections.Family);
            Assert.True(sections.Colour);
            Assert.False(sections.Width || sections.Opacity || sections.PenKind || sections.Text || sections.Fill);
            Assert.Same(styles.Text, StyleChoices.SourceOf([], tool, null, styles));
        }
        // A tick on the page is a drawing, and styles as one.
        PageObject placed = styles.Create(EditTool.Check);
        Assert.Equal(StyleFamily.Ink, StyleChoices.Sections([placed], EditTool.Check, null).Family);
    }

    [Fact]
    public void AHighlighterPenFollowsTheWordsInItsOwnColour()
    {
        var styles = new ToolStyles(_ => 40);
        Sheaf.Shared.Ink.BrushSet.Apply(styles.Ink, Sheaf.Shared.Ink.BrushSet.ForKind(PenKind.Highlighter));
        styles.Ink.StrokeColor = unchecked((int)0xFF4ADE80);
        styles.Ink.Opacity = 0.8f;
        Assert.True(TextMarking.FollowsWords(styles.Ink));
        PageObject highlight = TextMarking.HighlightFrom(styles.Ink);
        Assert.Equal(MarkKind.Highlight, highlight.Kind);
        Assert.Equal(unchecked((int)0xFF4ADE80), highlight.StrokeColor);
        Assert.Equal(0.8f, highlight.Opacity);
        // Its marks are the Highlight tool's: begun on "quick", the two lines to "fox".
        Assert.True(TextMarking.IsOverText(Page(), Words, new PointF(150, 106)));
        Assert.False(TextMarking.IsOverText(Page(), Words, new PointF(300, 300)));
        Assert.Equal(2, TextMarking.Marks(highlight, TextMarking.LinesBetween(Page(), Words, new PointF(150, 106), new PointF(110, 126))).Count);
        // Other pens draw over words as anywhere else.
        Sheaf.Shared.Ink.BrushSet.Apply(styles.Ink, Sheaf.Shared.Ink.BrushSet.ForKind(PenKind.Pen));
        Assert.False(TextMarking.FollowsWords(styles.Ink));
    }

    [Fact]
    public void HighlightsAndNotesOfferTheirOwnColours()
    {
        Assert.Same(Shared.Design.Theme.HighlightColors, Shared.Design.Theme.ColorsFor(StyleFamily.Highlight).Colors);
        Assert.Same(Shared.Design.Theme.NoteColors, Shared.Design.Theme.ColorsFor(StyleFamily.Note).Colors);
        Assert.Same(Shared.Design.Theme.InkColors, Shared.Design.Theme.ColorsFor(StyleFamily.Ink).Colors);
        Assert.Equal(Shared.Design.Theme.HighlightColors.Length, Shared.Design.Theme.HighlightColorNames.Length);
        Assert.Equal(Shared.Design.Theme.NoteColors.Length, Shared.Design.Theme.NoteColorNames.Length);
        // The highlighter's own yellow is the first offered, as the tool starts with it.
        Assert.Equal(new ToolStyles(_ => 40).Highlight.StrokeColor, Shared.Design.Theme.HighlightColors[0].ToArgb());
    }

    [Fact]
    public void APhotographedSignatureLosesItsPaper()
    {
        // Greyish paper with a shadow down one side, and a dark blue stroke across it.
        using var photo = new SKBitmap(300, 100);
        using (var canvas = new SKCanvas(photo))
        {
            canvas.Clear(new SKColor(226, 224, 218));
            using var shadow = new SKPaint { Color = new SKColor(205, 203, 198) };
            canvas.DrawRect(0, 0, 30, 100, shadow);
            using var pen = new SKPaint { Color = new SKColor(25, 35, 90), StrokeWidth = 6, IsStroke = true };
            canvas.DrawLine(40, 70, 260, 30, pen);
        }
        using SKData jpeg = SKImage.FromBitmap(photo).Encode(SKEncodedImageFormat.Jpeg, 90);
        PageObject scan = Signatures.Picture(jpeg.ToArray())!;
        using SKBitmap lifted = SKBitmap.Decode(scan.ImageData)!;
        Assert.True(lifted.GetPixel(200, 10).Alpha < 10);   // the paper
        Assert.True(lifted.GetPixel(10, 50).Alpha < 60);    // its shadow, nearly gone
        SKColor stroke = lifted.GetPixel(150, 50);           // the ink, kept in its colour
        Assert.True(stroke.Alpha > 230);
        Assert.True(stroke.Blue > stroke.Red);

        // A picture with see-through parts of its own, or with no ink on it, is left as it was.
        using var cut = new SKBitmap(new SKImageInfo(200, 60, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(cut)) canvas.Clear(SKColors.Transparent);
        Assert.Null(Signatures.WithoutPaper(SKImage.FromBitmap(cut).Encode(SKEncodedImageFormat.Png, 100).ToArray()));
        using var blank = new SKBitmap(200, 60);
        using (var canvas = new SKCanvas(blank)) canvas.Clear(SKColors.White);
        Assert.Null(Signatures.WithoutPaper(SKImage.FromBitmap(blank).Encode(SKEncodedImageFormat.Png, 100).ToArray()));
    }

    [Fact]
    public void SignaturesComeOutTheSizeOfOneOnPaper()
    {
        int ink = Signatures.Inks[1].Argb;
        PageObject drawn = Signatures.Drawn([[new PointF(20, 80), new PointF(200, 20), new PointF(380, 90)], [new PointF(60, 100)]], ink, 3)!;
        Assert.Equal(MarkKind.Ink, drawn.Kind);
        Assert.Equal(ink, drawn.StrokeColor);
        Assert.Equal(0, drawn.X, 1);
        Assert.Equal(0, drawn.Y, 1);
        Assert.InRange(drawn.Width, 150, Signatures.Width + 2 * drawn.StrokeWidth + 1);
        Assert.InRange(drawn.Height, 10, Signatures.Height + 2 * drawn.StrokeWidth + 1);
        Assert.True(drawn.StrokeWidth >= 1);
        Assert.Null(Signatures.Drawn([], ink, 3));

        PageObject typed = Signatures.Typed("  Ada Lovelace ", ink)!;
        Assert.Equal("Ada Lovelace", typed.Text);
        Assert.Equal("Sacramento", typed.FontFamily);
        Assert.True(typed.Width > 40);
        Assert.Null(Signatures.Typed("   ", ink));

        using var picture = new SKBitmap(360, 120);
        using (var canvas = new SKCanvas(picture)) canvas.Clear(SKColors.White);
        using SKData png = SKImage.FromBitmap(picture).Encode(SKEncodedImageFormat.Png, 100);
        PageObject scan = Signatures.Picture(png.ToArray())!;
        Assert.Equal(180, scan.Width, 1);
        Assert.Equal(60, scan.Height, 1);
        Assert.Null(Signatures.Picture([1, 2, 3]));

        PageObject placed = Signatures.ToPlace(typed);
        Assert.NotEqual(typed.Id, placed.Id);
        Assert.Equal("Signature", placed.Name);
        Assert.Equal("Signature", ToolStyles.Describe(placed));
    }
}
