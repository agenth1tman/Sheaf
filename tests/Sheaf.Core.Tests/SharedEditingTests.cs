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
