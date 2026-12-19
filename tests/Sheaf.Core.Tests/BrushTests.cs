using System.Drawing;
using System.Text;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;
using Sheaf.Shared.Ink;
using SkiaSharp;

namespace Sheaf.Core.Tests;

/// <summary>Phase 9l: Sheaf 2's pens and brushes, how their drawings are stored, and that every app draws them alike.</summary>
public class BrushTests
{
    static PageObject Stroke(BrushInfo brush, float x = 40, float y = 60, float length = 220)
    {
        var item = new PageObject { Kind = MarkKind.Ink, StrokeColor = unchecked((int)0xFF1F2A44), StrokeWidth = brush.Width * 2, Opacity = brush.Opacity };
        BrushSet.Apply(item, brush);
        item.Strokes = [[.. Enumerable.Range(0, 60).Select(i => new PointF(x + i * length / 59, y + MathF.Sin(i / 9f) * 18))]];
        item.FitToStrokes();
        return item;
    }

    [Fact]
    public void EveryBrushHasASetAFallbackAndAName()
    {
        Assert.Equal(16, BrushSet.All.Count);
        Assert.Equal(BrushSet.All.Count, BrushSet.All.Select(b => b.Id).Distinct().Count());
        Assert.All(BrushSet.All, b => Assert.Contains(b.Set, BrushSet.Sets));
        Assert.All(BrushSet.All, b => Assert.True(b.Width > 0 && b.Opacity is > 0 and <= 1, b.Id));
        // The textured ones are exactly those the data design said go into a PDF as pictures.
        Assert.Equal(["6b", "charcoal", "crayon", "gouache", "watercolour", "air", "spray"], BrushSet.All.Where(b => b.Look?.Textured == true).Select(b => b.Id));
        Assert.Equal("ball", BrushSet.ForKind(PenKind.Pen).Id);
    }

    [Fact]
    public void ADrawingKeepsItsOwnCopyOfTheBrushesLook()
    {
        BrushInfo charcoal = BrushSet.Find("charcoal")!;
        PageObject item = Stroke(charcoal);
        Assert.Equal(PenKind.Crayon, item.Pen);
        Assert.Equal("charcoal", item.Brush!.Id);
        item.Brush.GrainAmount = 0.3f;
        Assert.Equal(1, charcoal.Look!.GrainAmount);
        Assert.Equal(0.3f, item.Clone().Brush!.GrainAmount);
        Assert.NotSame(item.Brush, item.Clone().Brush);
    }

    [Fact]
    public void TheLookIsSavedAndReadAndOldFilesAndUnknownPartsStillRead()
    {
        using var temp = new TempFolder();
        string source = TestPdfs.WithWidths(temp.File("a.pdf"), 400, 400);
        EditDocument document = DocumentStore.Open(source, temp.File("work"), null);
        document.Pages[0].Objects.Add(Stroke(BrushSet.Find("watercolour")!));
        document.Pages[0].Objects.Add(new PageObject { Kind = MarkKind.Ink, Pen = PenKind.Pencil, Strokes = [[new(10, 10), new(80, 40)]] });
        DocumentStore.Save(document, temp.File("out.pdf"), keepEditable: true);
        EditDocument reopened = DocumentStore.Open(temp.File("out.pdf"), temp.File("work2"), null);
        PageObject wash = reopened.Pages[0].Objects.Single(o => o.Brush is not null);
        Assert.Equal(("watercolour", BrushEdge.Wet, PenKind.Watercolor), (wash.Brush!.Id, wash.Brush.Edge, wash.Pen));
        Assert.Null(reopened.Pages[0].Objects.Single(o => o.Brush is null).Brush);

        // Sheaf 1.2.3 reads with the same generated reader and options; a part it doesn't know is skipped, not an error.
        // Here the reader is today's, so a made-up part stands in for one it doesn't know.
        string json = """[{"Kind":2,"Pen":4,"StrokeWidth":3,"Strokes":[[[1,2],[3,4]]],"Brush":{"Id":"charcoal","Grain":2,"GrainAmount":1},"FromTheFuture":{"A":1}}]""";
        var objects = System.Text.Json.JsonSerializer.Deserialize(Encoding.UTF8.GetBytes(json), DocumentStore.ObjectsJson);
        Assert.Equal("charcoal", Assert.Single(objects!).Brush!.Id);
        // A drawing without a brush writes no Brush part at all, so files of the older pens are unchanged.
        string plain = System.Text.Json.JsonSerializer.Serialize(new List<PageObject> { new() { Kind = MarkKind.Ink } }, DocumentStore.ObjectsJson);
        Assert.DoesNotContain("Brush", plain);
    }

    [Fact]
    public void GrainWearsHolesInAStrokeAndASolidBrushHasNone()
    {
        static (int Ink, int Holes) Count(PageObject item)
        {
            using var bitmap = new SKBitmap(320, 140);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                BrushPainter.Paint(canvas, item);
            }
            int ink = 0, holes = 0;
            // Along the middle of the stroke, where it is fully covered when solid.
            for (int x = 90; x < 200; x++)
            {
                SKColor c = bitmap.GetPixel(x, 60 + (int)(MathF.Sin((x - 40) / 220f * 59 / 9f) * 18));
                if (c.Red < 140) ink++;
                else if (c.Red > 200) holes++;
            }
            return (ink, holes);
        }
        var (ink, holes) = Count(Stroke(BrushSet.Find("charcoal")!));
        Assert.True(ink > 20 && holes > 5, $"charcoal: {ink} ink, {holes} holes");
        PageObject smooth = Stroke(BrushSet.Find("charcoal")!);
        smooth.Brush!.Edge = BrushEdge.Soft;
        smooth.Brush.Softness = 0.01f;
        smooth.Brush.GrainAmount = 0;
        var (solid, none) = Count(smooth);
        Assert.True(solid > 100 && none == 0, $"no grain: {solid} ink, {none} holes");
    }

    [Fact]
    public void AFinishedTexturedStrokeDrawsFromAKeptPictureThatFollowsItsChanges()
    {
        static (double Ink, double CentreX) Look(Action<SKCanvas> paint)
        {
            using var bitmap = new SKBitmap(320, 140);
            using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(SKColors.White); paint(canvas); }
            double ink = 0, x = 0;
            for (int py = 0; py < 140; py++)
                for (int px = 0; px < 320; px++)
                {
                    double a = (255 - bitmap.GetPixel(px, py).Red) / 255.0;
                    ink += a;
                    x += a * px;
                }
            return (ink, x / Math.Max(1, ink));
        }
        PageObject crayon = Stroke(BrushSet.Find("crayon")!, 40, 60, 180);
        var painted = Look(c => BrushPainter.Paint(c, crayon));
        var kept = Look(c => BrushPainter.PaintKept(c, crayon));
        // The kept picture is the painted stroke, a little softened by being scaled.
        Assert.InRange(kept.Ink / painted.Ink, 0.9, 1.1);
        // Moved, the drawing is painted afresh where it now is.
        crayon.Offset(60, 0);
        var moved = Look(c => BrushPainter.PaintKept(c, crayon));
        Assert.InRange(moved.CentreX - kept.CentreX, 55, 65);
    }

    [Fact]
    public void ASoftEdgeFadesOutWhereAHardOneStops()
    {
        static int Edge(PageObject item)
        {
            using var bitmap = new SKBitmap(320, 160);
            using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(SKColors.White); BrushPainter.Paint(canvas, item); }
            // Partly covered pixels in a column across the stroke.
            int partial = 0;
            for (int y = 0; y < 160; y++) { byte r = bitmap.GetPixel(160, y).Red; if (r is > 60 and < 230) partial++; }
            return partial;
        }
        PageObject air = Stroke(BrushSet.Find("air")!);
        air.Opacity = 1;
        PageObject hard = air.Clone();
        hard.Brush!.Edge = BrushEdge.Hard;
        hard.Brush.Bristles = 1;
        Assert.True(Edge(air) > Edge(hard) + 6, $"{Edge(air)} vs {Edge(hard)}");
    }

    [Fact]
    public async Task ATexturedBrushGoesIntoThePdfAsAPictureThatMatchesTheScreen()
    {
        using var temp = new TempFolder();
        string source = TestPdfs.WithWidths(temp.File("a.pdf"), 400);
        EditDocument document = DocumentStore.Open(source, temp.File("work"), null);
        PageObject crayon = Stroke(BrushSet.Find("crayon")!, 60, 120, 260);
        crayon.StrokeColor = unchecked((int)0xFFC0392B);
        document.Pages[0].Objects.Add(crayon);
        DocumentStore.Save(document, temp.File("out.pdf"), keepEditable: true);

        using var preview = await PdfPreview.OpenAsync(temp.File("out.pdf"));
        using Bitmap page = await preview.RenderBitmapAsync(0, 400);
        using var screen = new SKBitmap(page.Width, page.Height);
        using (var canvas = new SKCanvas(screen))
        {
            canvas.Clear(SKColors.White);
            canvas.Scale(page.Width / document.Pages[0].Width);
            BrushPainter.Paint(canvas, crayon);
        }
        // How much red ink covers each pixel (green taken out of white), in the PDF and on "screen", over the stroke's
        // box: about as much in all, and in the same places. (The PDF's picture is finer than this screen, so its
        // grain averages out per pixel; counting coverage rather than solid pixels compares like with like.)
        double pdfInk = 0, screenInk = 0, shared = 0;
        for (int y = 80; y < 180; y++)
            for (int x = 50; x < 340; x++)
            {
                double a = (255 - page.GetPixel(x, y).G) / 255.0, b = (255 - screen.GetPixel(x, y).Green) / 255.0;
                pdfInk += a;
                screenInk += b;
                shared += Math.Min(a, b);
            }
        Assert.True(pdfInk > 300, $"the stroke isn't in the PDF ({pdfInk:0})");
        Assert.InRange(pdfInk / screenInk, 0.85, 1.15);
        Assert.True(shared > screenInk * 0.75, $"{shared:0} of {screenInk:0} in the same places");
    }
}
