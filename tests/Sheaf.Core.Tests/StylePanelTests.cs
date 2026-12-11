using System.Drawing;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using Sheaf.Core.Editing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.Core.Tests;

public class StylePanelTests
{
    static readonly ToolStyles Styles = new(PageDrawing.TextWidth);

    static PageObject Rectangle(LineDash dash = LineDash.Solid, float width = 2) =>
        new() { Kind = MarkKind.Rectangle, Bounds = new RectangleF(50, 50, 200, 100), StrokeColor = unchecked((int)0xFF000000), StrokeWidth = width, Dash = dash };

    static PageObject Line(MarkKind kind = MarkKind.Line) =>
        new() { Kind = kind, StrokeColor = unchecked((int)0xFF000000), StrokeWidth = 2, Strokes = [[new(50, 300), new(350, 300)]], Bounds = new RectangleF(50, 300, 300, 0) };

    [Fact]
    public void DashesAreMeasuredFromTheWidth()
    {
        Assert.Null(ShapeGeometry.DashIntervals(Rectangle()));
        Assert.Equal([6f, 6f], ShapeGeometry.DashIntervals(Rectangle(LineDash.Dashed))!);
        Assert.Equal([0f, 4f], ShapeGeometry.DashIntervals(Rectangle(LineDash.Dotted))!);
        // A hairline dashes as if a point wide, or its gaps would vanish.
        Assert.Equal([3f, 3f], ShapeGeometry.DashIntervals(Rectangle(LineDash.Dashed, 0.5f))!);
        // Pencils and brushes draw in passes of their own, and no outline has nothing to dash.
        PageObject pencil = Rectangle(LineDash.Dashed);
        pencil.Pen = PenKind.Pencil;
        Assert.Null(ShapeGeometry.DashIntervals(pencil));
        Assert.Null(ShapeGeometry.DashIntervals(Rectangle(LineDash.Dashed, 0)));
    }

    [Fact]
    public void ADashedOutlineLeavesGapsOnScreen()
    {
        int Inked(LineDash dash)
        {
            var page = new PageEntry { SourcePage = -1, Width = 300, Height = 200 };
            page.Objects.Add(Rectangle(dash));
            using SKPicture picture = PageDrawing.Record(page, null);
            using var surface = SKSurface.Create(new SKImageInfo(300, 200));
            surface.Canvas.DrawPicture(picture);
            using SKImage shot = surface.Snapshot();
            using SKBitmap pixels = SKBitmap.FromImage(shot);
            // Along the top edge of the rectangle.
            return Enumerable.Range(60, 180).Count(x => pixels.GetPixel(x, 50).Red < 128);
        }
        int solid = Inked(LineDash.Solid), dashed = Inked(LineDash.Dashed), dotted = Inked(LineDash.Dotted);
        Assert.Equal(180, solid);
        Assert.InRange(dashed, 90, 150);
        Assert.InRange(dotted, 50, 120);
    }

    [Fact]
    public void DashesAreSavedInThePdfAndKeptEditable()
    {
        using var temp = new TempFolder();
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"));
        PageObject dashedLine = Line();
        dashedLine.Dash = LineDash.Dotted;
        edit.Pages[0].Objects.AddRange([Rectangle(LineDash.Dashed), dashedLine]);
        string path = temp.File("dashes.pdf");
        DocumentStore.Save(edit, path, keepEditable: true);

        // Other PDF apps see the dashes: a dash operator with the lengths in points.
        string content;
        using (PdfDocument pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import))
        {
            var text = new StringBuilder();
            foreach (PdfItem item in pdf.Pages[0].Contents.Elements)
                if ((item is PdfReference reference ? reference.Value : item) is PdfDictionary { Stream: { } stream }) text.Append(Encoding.Latin1.GetString(stream.UnfilteredValue));
            content = text.ToString();
        }
        Assert.Matches(@"\[\s*6\s+6\s*\]\s*0\s+d", content);
        Assert.Matches(@"\[\s*0(\.0\d*)?\s+4\s*\]\s*0\s+d", content);

        EditDocument reopened = DocumentStore.Open(path, temp.File("work2"), null);
        Assert.Equal([LineDash.Dashed, LineDash.Dotted], reopened.Pages[0].Objects.Select(item => item.Dash));
    }

    [Fact]
    public void ThePanelShowsWhatAppliesToTheSelectionOrTheTool()
    {
        StyleSections pen = StyleChoices.Sections([], EditTool.Draw, null);
        Assert.Equal("Pen", pen.Title);
        Assert.True(pen.Colour && pen.Width && pen.Opacity);
        Assert.False(pen.Fill || pen.Dash || pen.Text || pen.Corners || pen.Ends);

        StyleSections rectangleTool = StyleChoices.Sections([], EditTool.Rectangle, null);
        Assert.True(rectangleTool.Fill && rectangleTool.Dash && rectangleTool.Corners);
        Assert.Equal(0, rectangleTool.SmallestWidth);
        Assert.Equal("Line Colour", rectangleTool.ColourName);
        Assert.False(StyleChoices.Sections([], EditTool.Ellipse, null).Corners);

        // Ends belong to a line once drawn, not to the line tool.
        Assert.False(StyleChoices.Sections([], EditTool.Line, null).Ends);
        StyleSections lines = StyleChoices.Sections([Line(), Line(MarkKind.Arrow)], EditTool.Select, null);
        Assert.Equal("2 objects", lines.Title);
        Assert.True(lines.Ends && lines.Dash);
        Assert.Equal(0.5f, lines.SmallestWidth);

        PageObject text = Styles.Create(EditTool.Text);
        StyleSections typing = StyleChoices.Sections([], EditTool.Text, text);
        Assert.Equal("Text box", typing.Title);
        Assert.True(typing.Text && typing.Fill && typing.Corners);
        Assert.Equal("Text Colour", typing.ColourName);

        var picture = new PageObject { Kind = MarkKind.Image, ImageData = [1, 2, 3], Bounds = new RectangleF(0, 0, 10, 10) };
        StyleSections pictures = StyleChoices.Sections([picture], EditTool.Select, null);
        Assert.Equal("Picture", pictures.Title);
        Assert.True(pictures.Crop && pictures.Tint && pictures.Corners && pictures.Opacity);
        Assert.False(pictures.Colour || pictures.Width);
        Assert.False(StyleChoices.Sections([picture, picture.Clone()], EditTool.Select, null).Crop);

        // A pencil shape has no dashes; a mix of kinds has nothing in common.
        PageObject pencil = Rectangle();
        pencil.Pen = PenKind.Pencil;
        Assert.False(StyleChoices.Sections([pencil], EditTool.Select, null).Dash);
        StyleSections mixed = StyleChoices.Sections([Rectangle(), picture], EditTool.Select, null);
        Assert.Equal(StyleFamily.None, mixed.Family);
        Assert.True(mixed.Nothing);
        Assert.True(StyleChoices.Sections([], EditTool.Hand, null).Nothing);
    }

    [Fact]
    public void ChangesGoToTheSelectionOnlyWhenItSharesTheFamily()
    {
        Assert.True(StyleChoices.AppliesToSelection([Rectangle(), Rectangle()], StyleFamily.Shape));
        Assert.False(StyleChoices.AppliesToSelection([Rectangle(), Line()], StyleFamily.Shape));
        Assert.False(StyleChoices.AppliesToSelection([], StyleFamily.Shape));
        Assert.Same(Styles.Shape, StyleChoices.SourceOf([], EditTool.Ellipse, null, Styles));
        PageObject chosen = Line();
        Assert.Same(chosen, StyleChoices.SourceOf([chosen], EditTool.Select, null, Styles));
    }

    [Fact]
    public void TextStylesCoverTheWholeBox()
    {
        var text = new PageObject { Kind = MarkKind.Text, Text = "Hello", StrokeColor = 1 };
        StyleChoices.SetUnderline(text, true);
        Assert.True(StyleChoices.IsUnderlined(text));
        StyleChoices.SetBold(text, true);
        StyleChoices.SetColour(text, unchecked((int)0xFF2563EB));
        Assert.True(text.Bold && text.Spans.All(span => span.Bold && span.Color == text.StrokeColor));
        // Back to one plain style, the stretches go.
        StyleChoices.SetUnderline(text, false);
        Assert.Empty(text.Spans);
        Assert.False(StyleChoices.IsUnderlined(text));
    }

    [Fact]
    public void SettingAnEndTurnsAnOldArrowIntoALine()
    {
        PageObject arrow = Line(MarkKind.Arrow);
        StyleChoices.SetEnd(arrow, start: true, LineEnd.Dot);
        Assert.Equal(MarkKind.Line, arrow.Kind);
        Assert.Equal((LineEnd.Dot, LineEnd.Arrow), ShapeGeometry.Ends(arrow));
        StyleChoices.SetEnd(arrow, start: false, LineEnd.None);
        Assert.Equal((LineEnd.Dot, LineEnd.None), ShapeGeometry.Ends(arrow));
        PageObject box = Rectangle();
        StyleChoices.SetEnd(box, start: true, LineEnd.Bar);
        Assert.Equal(LineEnd.None, box.StartEnd);
    }

    [Fact]
    public void WidthsStepAlongTheList()
    {
        float[] widths = StyleChoices.Widths;
        Assert.Equal(3, StyleChoices.Step(2, +1, widths));
        Assert.Equal(1.5f, StyleChoices.Step(2, -1, widths));
        // Between two steps: up goes to the one above, down to the one below.
        Assert.Equal(3, StyleChoices.Step(2.5f, +1, widths));
        Assert.Equal(2, StyleChoices.Step(2.5f, -1, widths));
        Assert.Equal(24, StyleChoices.Step(24, +1, widths));
        Assert.Equal(0.5f, StyleChoices.Step(0.5f, -1, widths));
        Assert.Equal(24, StyleChoices.Step(40, -1, widths));
    }

    [Fact]
    public void FontsStartWithSheafsOwnAndKeepAnUnknownOne()
    {
        IReadOnlyList<string> fonts = StyleChoices.Fonts("Fancy Added Font");
        Assert.Equal(["Geist", "Geist Mono"], fonts.Take(2));
        Assert.Equal("Fancy Added Font", fonts[^1]);
        Assert.Equal(fonts.Count - 1, StyleChoices.Fonts("geist").Count);
    }

    [Fact]
    public void ACroppedPictureKeepsItsPlaceOnThePage()
    {
        RectangleF placed = StyleChoices.Cropped(new RectangleF(100, 200, 400, 300), RectangleF.FromLTRB(0.25f, 0.1f, 0.75f, 0.6f));
        Assert.Equal(new RectangleF(200, 230, 200, 150), placed);
    }

    [Fact]
    public void TheCropBoxStaysOnThePictureAndNeverVanishes()
    {
        RectangleF all = CropFrame.All;
        Assert.Equal(CropEdges.Left | CropEdges.Top, CropFrame.HandleAt(all, new PointF(0.01f, 0.02f), 0.04f, 0.04f));
        Assert.Equal(CropEdges.Right, CropFrame.HandleAt(all, new PointF(0.99f, 0.5f), 0.04f, 0.04f));
        Assert.Equal(CropEdges.Whole, CropFrame.HandleAt(all, new PointF(0.5f, 0.5f), 0.04f, 0.04f));
        Assert.Equal(CropEdges.None, CropFrame.HandleAt(RectangleF.FromLTRB(0.2f, 0.2f, 0.5f, 0.5f), new PointF(0.8f, 0.8f), 0.04f, 0.04f));

        RectangleF smaller = CropFrame.Drag(all, CropEdges.Left | CropEdges.Top, 0.2f, 0.3f);
        Assert.Equal(0.2f, smaller.Left, 3);
        Assert.Equal(0.3f, smaller.Top, 3);
        Assert.Equal(1, smaller.Right, 3);
        Assert.False(CropFrame.IsWhole(smaller));
        // Dragged past the other edge, it stops short at the smallest size.
        RectangleF squeezed = CropFrame.Drag(smaller, CropEdges.Right, -2, 0);
        Assert.Equal(CropFrame.Smallest, squeezed.Width, 3);
        // Moved as a whole, it keeps its size and stays on the picture.
        RectangleF moved = CropFrame.Drag(RectangleF.FromLTRB(0.2f, 0.2f, 0.6f, 0.5f), CropEdges.Whole, 1, -1);
        Assert.Equal(0.6f, moved.Left, 3);
        Assert.Equal(0, moved.Top, 3);
        Assert.Equal(0.4f, moved.Width, 3);
        Assert.True(CropFrame.IsWhole(CropFrame.Drag(all, CropEdges.Bottom, 0.5f, 0.5f)));
    }

    [Fact]
    public void ASliderDragIsOneUndoStep()
    {
        var session = new UndoSession();
        object width = new(), opacity = new();
        Assert.True(session.Starts(width, 1000));
        Assert.False(session.Starts(width, 1100));
        Assert.False(session.Starts(width, 1800));
        Assert.True(session.Starts(opacity, 1900));
        Assert.True(session.Starts(opacity, 1900 + UndoSession.Gap + 1));
        session.End();
        Assert.True(session.Starts(opacity, 3000));
    }

    [Fact]
    public void ColoursGoToAndFromHueAndHex()
    {
        foreach (Color colour in Theme.InkColors.Append(Color.FromArgb(12, 200, 99)))
            Assert.Equal(colour.ToArgb(), Hsv.From(colour).ToColor().ToArgb());
        Hsv red = Hsv.From(Color.Red);
        Assert.Equal((0d, 1d, 1d), (red.H, red.S, red.V));
        Assert.Equal(Color.FromArgb(0, 0, 255).ToArgb(), new Hsv(240, 1, 1).ToColor().ToArgb());
        Assert.Equal("#2563EB", ColourCode.Hex(Color.FromArgb(0x25, 0x63, 0xEB)));
        Assert.Equal(Color.FromArgb(0xFF, 0x88, 0x00).ToArgb(), ColourCode.Parse("f80")!.Value.ToArgb());
        Assert.Equal(Color.FromArgb(0x25, 0x63, 0xEB).ToArgb(), ColourCode.Parse(" #2563eb ")!.Value.ToArgb());
        Assert.Null(ColourCode.Parse("#12345"));
        Assert.Null(ColourCode.Parse("blue"));
    }
}
