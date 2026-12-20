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

        // Nothing changed: Windows' engine draws the fields, so the page draws none; Android's doesn't, but they're empty.
        Assert.Empty(FormFilling.Drawn(document, page, engineDrawsFields: true));
        Assert.Empty(FormFilling.Drawn(document, page, engineDrawsFields: false));
        document.FieldValues["Agree"] = FormFilling.Toggled(FormFilling.ValueOf(document, agree));
        Assert.Equal("true", FormFilling.ValueOf(document, agree));
        Assert.True(FormFilling.IsChanged(document, agree));
        DrawnField drawn = Assert.Single(FormFilling.Drawn(document, page, engineDrawsFields: true));
        Assert.Equal(FieldKind.CheckBox, drawn.Kind);

        // A page added to the document has no fields of its own.
        Assert.Empty(FormFilling.On(document, new PageEntry { Source = -1, Width = 595, Height = 842 }));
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
