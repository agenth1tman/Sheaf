using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;

namespace Sheaf.Core.Tests;

public class SharedEditingTests
{
    static EditDocument Document(int pages)
    {
        var document = new EditDocument();
        for (int i = 0; i < pages; i++) document.Pages.Add(new PageEntry { SourcePage = -1, Width = 595, Height = 842 });
        return document;
    }

    [Fact]
    public void UndoRedoAndJumpingBetweenSteps()
    {
        var history = new EditHistory();
        EditDocument document = Document(1);
        history.Push(document);
        document.Pages.Add(new PageEntry { SourcePage = -1, Width = 595, Height = 842 });
        Assert.True(history.IsDirty);
        Assert.Equal("Added 1 Page", EditHistory.StepName(history.Versions(document)[0], document));

        EditDocument earlier = history.Undo(document)!;
        Assert.Single(earlier.Pages);
        Assert.False(history.IsDirty);
        EditDocument later = history.Redo(earlier)!;
        Assert.Equal(2, later.Pages.Count);
        Assert.Single(history.GoTo(later, 0)!.Pages);
        Assert.Null(history.Undo(Document(1)));
    }

    [Fact]
    public void SavedStateFollowsTheVersion()
    {
        var history = new EditHistory();
        EditDocument document = Document(1);
        history.Push(document);
        history.SavedState = history.State;
        Assert.False(history.IsDirty);
        history.MarkChanged();
        Assert.True(history.IsDirty);
    }

    [Fact]
    public void PagesMoveDuplicateAndFollowTheLastSheet()
    {
        EditDocument document = Document(4);
        Guid[] ids = [.. document.Pages.Select(page => page.Id)];
        Assert.Equal([0, 1], PageOperations.Move(document.Pages, [2, 3], 0));
        Assert.Equal([ids[2], ids[3], ids[0], ids[1]], document.Pages.Select(page => page.Id));
        Assert.Null(PageOperations.MovedTo([1], 1));

        Assert.Equal([4], PageOperations.Duplicate(document.Pages, [3]));
        Assert.NotEqual(document.Pages[3].Id, document.Pages[4].Id);

        document.Pages[^1].Rotation = 90;
        document.Pages[^1].Paper = PaperStyle.Grid;
        PageEntry next = PageOperations.NextSheet(document.Pages[^1]);
        Assert.Equal((842f, 595f, PaperStyle.Grid), (next.Width, next.Height, next.Paper));
    }

    [Fact]
    public void AutosaveWaitsForPausesButNotForever()
    {
        var schedule = new AutosaveSchedule { LastSaveMs = 2000 };
        Assert.Null(schedule.Delay(dirty: false, canSave: true, waiting: false, now: 0));
        Assert.Equal(10_000, schedule.Delay(dirty: true, canSave: true, waiting: false, now: 1000));
        // Still changing within 20 seconds: put off again.
        Assert.Equal(10_000, schedule.Delay(dirty: true, canSave: true, waiting: true, now: 15_000));
        // Past 20 seconds with a save waiting: left alone, so it happens.
        Assert.Null(schedule.Delay(dirty: true, canSave: true, waiting: true, now: 22_000));
    }

    [Fact]
    public void ShelfTilesWrapAndTheRowSnaps()
    {
        var grid = new ShelfLayout(ShelfView.Grid, new Size(100, 140), 10, 20, 40, 330);
        Assert.Equal(3, grid.Columns);
        Assert.Equal(new Rectangle(0, 160, 100, 140), grid.Tile(3, 0));
        Assert.Equal(300, grid.Height(5, 5));
        Assert.Equal(3, grid.Shown(9, collapsedRows: 1, expanded: false));

        var row = grid with { View = ShelfView.Row };
        Assert.Equal(760, row.MaxOffset(10));
        Assert.Equal(110, row.Snapped(130, 10));
        Assert.Equal(1, row.FirstShown(110, 10));
    }

    [Fact]
    public void PointerHitsOutlinesAndInk()
    {
        var ring = new PageObject { Kind = MarkKind.Ellipse, Bounds = new RectangleF(100, 100, 100, 100), StrokeWidth = 2 };
        Assert.True(EditorGeometry.Hits(ring, new PointF(100, 150), 3));
        // An empty shape lets clicks inside it through; a filled one doesn't.
        Assert.False(EditorGeometry.Hits(ring, new PointF(150, 150), 3));
        ring.FillColor = unchecked((int)0xFF2563EB);
        Assert.True(EditorGeometry.Hits(ring, new PointF(150, 150), 3));

        var ink = new PageObject { Kind = MarkKind.Ink, Strokes = [[new PointF(0, 0), new PointF(100, 0)]], StrokeWidth = 2 };
        ink.FitToStrokes();
        Assert.True(EditorGeometry.Hits(ink, new PointF(50, 2), 2));
        Assert.False(EditorGeometry.Hits(ink, new PointF(50, 20), 2));

        Assert.True(EditorGeometry.RubInk(ink, new PointF(50, -5), new PointF(50, 5), 4));
        Assert.Equal(2, ink.Strokes.Count);
    }

    [Fact]
    public void UndoStepsNamingAPageCopyOnlyThatPageAndStayAsTheyWere()
    {
        var history = new EditHistory();
        EditDocument document = Document(3);
        PageObject Ink(float x) => new() { Kind = MarkKind.Ink, Strokes = [[new PointF(x, 0), new PointF(x + 10, 0)]] };

        history.Push(document, 0);
        document.Pages[0].Objects.Add(Ink(0));
        history.Push(document, 1);
        document.Pages[1].Objects.Add(Ink(1));
        // Page 0 again: the first step still shares nothing with it once it is changed in place.
        history.Push(document, 0);
        document.Pages[0].Objects[0].Offset(100, 0);
        document.Pages[0].Objects.Add(Ink(2));
        // A step with no page copies everything, as before.
        history.Push(document);
        document.Pages[2].Objects.Add(Ink(3));

        EditDocument three = history.Undo(document)!;
        Assert.Empty(three.Pages[2].Objects);
        Assert.Equal(2, three.Pages[0].Objects.Count);
        Assert.Equal(100, three.Pages[0].Objects[0].Strokes[0][0].X);

        EditDocument two = history.Undo(three)!;
        Assert.Single(two.Pages[0].Objects);
        Assert.Equal(0, two.Pages[0].Objects[0].Strokes[0][0].X);
        Assert.Single(two.Pages[1].Objects);

        EditDocument one = history.Undo(two)!;
        Assert.Single(one.Pages[0].Objects);
        Assert.Empty(one.Pages[1].Objects);
        Assert.Equal(0, one.Pages[0].Objects[0].Strokes[0][0].X);

        EditDocument start = history.Undo(one)!;
        Assert.All(start.Pages, page => Assert.Empty(page.Objects));

        // Redo brings each back.
        EditDocument again = history.Redo(start)!;
        again = history.Redo(again)!;
        again = history.Redo(again)!;
        Assert.Equal(2, again.Pages[0].Objects.Count);
        Assert.Single(again.Pages[1].Objects);

        // Pages a step didn't name are shared with it, not copied.
        var shared = new EditHistory();
        EditDocument other = Document(2);
        PageEntry second = other.Pages[1];
        shared.Push(other, 0);
        other.Pages[0].Objects.Add(Ink(0));
        Assert.Same(second, shared.Undo(other)!.Pages[1]);
    }

    [Fact]
    public void TheStrokeEraserMeetsInkAtTheEdgeItIsDrawnTo()
    {
        // A pen whose pressure runs from light to full: thin at the left, 8 wide at the right.
        var ink = new PageObject { Kind = MarkKind.Ink, Pen = PenKind.Pen, StrokeWidth = 8 };
        var points = new List<PointF>();
        var pressures = new List<float>();
        for (int i = 0; i <= 20; i++)
        {
            points.Add(new PointF(i * 10, 0));
            pressures.Add(0.1f + 0.9f * i / 20);
        }
        ink.Strokes = [points];
        ink.Pressures = [pressures];
        ink.FitToStrokes();
        // At the thin end, 3.5 above the line is clear of its ink (the widest part would reach 4), within 1.
        Assert.False(EditorGeometry.Touches(ink, new PointF(5, 3.5f), new PointF(15, 3.5f), 1));
        // At the wide end, 4.5 above the line touches its edge within 1.
        Assert.True(EditorGeometry.Touches(ink, new PointF(185, 4.5f), new PointF(195, 4.5f), 1));
        // A quick move that jumps right across the line, with no point near it, still catches it.
        Assert.True(EditorGeometry.Touches(ink, new PointF(100, -40), new PointF(100, 40), 0.5f));

        // A pencil's passes wander off its centre line; the eraser meets what is drawn, not the line it was written on.
        var pencil = new PageObject { Kind = MarkKind.Ink, Pen = PenKind.Pencil, StrokeWidth = 3, Strokes = [[new PointF(0, 0), new PointF(200, 0)]] };
        pencil.FitToStrokes();
        float edge = ShapeGeometry.InkPieces(pencil).Max(piece => piece.Points.Max(p => p.Y) + piece.Width / 2);
        Assert.True(EditorGeometry.Touches(pencil, new PointF(100, edge + 0.5f), new PointF(100, edge + 0.5f), 1));
        Assert.False(EditorGeometry.Touches(pencil, new PointF(100, edge + 2), new PointF(100, edge + 2), 1));

        // A dot of one point.
        var dot = new PageObject { Kind = MarkKind.Ink, StrokeWidth = 4, Strokes = [[new PointF(50, 50)]] };
        dot.FitToStrokes();
        Assert.True(EditorGeometry.Touches(dot, new PointF(52.5f, 50), new PointF(52.5f, 50), 1));
    }

    [Fact]
    public void PastedObjectsGetNewIdsAndStayOnThePage()
    {
        var a = new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(560, 10, 60, 40), Group = Guid.NewGuid() };
        var b = new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(500, 10, 20, 20), Group = a.Group };
        ObjectClipboard.Copy([a, b]);
        Assert.False(ObjectClipboard.IsOurs("someone else's"));
        Assert.True(ObjectClipboard.IsOurs(ObjectClipboard.Stamp));
        List<PageObject> copies = ObjectClipboard.Paste();
        Assert.DoesNotContain(copies, copy => copy.Id == a.Id || copy.Group == a.Group);
        Assert.Equal(copies[0].Group, copies[1].Group);
        ObjectClipboard.KeepOnPage(new PageEntry { Width = 595, Height = 842 }, copies);
        Assert.True(copies.Max(copy => copy.Bounds.Right) <= 595.01f);
    }
}
