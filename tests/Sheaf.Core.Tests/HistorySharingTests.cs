using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;

namespace Sheaf.Core.Tests;

/// <summary>
/// Undo and redo hand versions back and forth without copying them, so the pages they share with the one shown must
/// still come back as they were whatever is done after.
/// </summary>
public class HistorySharingTests
{
    static EditDocument Notebook(int pages) => new()
    {
        Notebook = new NotebookMeta(),
        Pages = [.. Enumerable.Range(0, pages).Select(_ => new PageEntry { SourcePage = -1, Width = 595, Height = 842 })],
    };

    static PageObject Mark(float x) => new() { Kind = MarkKind.Rectangle, Bounds = new RectangleF(x, 1, 5, 5) };

    // A change as the editor makes one: a step naming the page, then the page changed in place.
    static void Draw(EditHistory history, EditDocument document, int page, float x)
    {
        history.Push(document, page);
        document.Pages[page].Objects.Add(Mark(x));
    }

    static float[] Marks(EditDocument document, int page) => [.. document.Pages[page].Objects.Select(item => item.Bounds.X)];

    [Fact]
    public void UndoAndRedoHandVersionsBackWithoutCopyingThem()
    {
        EditDocument document = Notebook(3);
        var history = new EditHistory();
        Draw(history, document, 0, 1);
        EditDocument earlier = history.Undo(document)!;
        // The version left for redo is the one that was shown, and pages untouched by the step are shared.
        EditDocument later = history.Redo(earlier)!;
        Assert.Same(document, later);
        Assert.Same(earlier.Pages[1], later.Pages[1]);
        Assert.Same(earlier, history.Undo(later));
    }

    [Fact]
    public void ChangesAfterUndoAndRedoLeaveEveryVersionAsItWas()
    {
        EditDocument document = Notebook(2);
        var history = new EditHistory();
        Draw(history, document, 0, 1);
        Draw(history, document, 1, 2);
        Draw(history, document, 0, 3);

        // Back two steps, forward one, then a new change on a page the redo version shared.
        EditDocument shown = history.Undo(history.Undo(document)!)!;
        Assert.Equal([1f], Marks(shown, 0));
        Assert.Empty(Marks(shown, 1));
        shown = history.Redo(shown)!;
        Assert.Equal([2f], Marks(shown, 1));
        Draw(history, shown, 1, 4);
        Draw(history, shown, 0, 5);
        Assert.False(history.CanRedo);

        // Every step back is as it was when it was shown.
        EditDocument step = history.Undo(shown)!;
        Assert.Equal([1f], Marks(step, 0));
        Assert.Equal([2f, 4f], Marks(step, 1));
        step = history.Undo(step)!;
        Assert.Equal([2f], Marks(step, 1));
        step = history.Undo(step)!;
        Assert.Empty(Marks(step, 1));
        Assert.Equal([1f], Marks(step, 0));
        step = history.Undo(step)!;
        Assert.Empty(Marks(step, 0));

        // And forward again to the end.
        for (int i = 0; i < 4; i++) step = history.Redo(step)!;
        Assert.Equal([1f, 5f], Marks(step, 0));
        Assert.Equal([2f, 4f], Marks(step, 1));
    }

    [Fact]
    public void AStepNamingSeveralPagesCopiesOnlyThose()
    {
        EditDocument document = Notebook(4);
        var history = new EditHistory();
        Draw(history, document, 3, 7);
        history.Push(document, [0, 2]);
        document.Pages[0].Objects.Add(Mark(1));
        document.Pages[2].Objects.Add(Mark(2));
        EditDocument before = history.Undo(document)!;
        Assert.Empty(Marks(before, 0));
        Assert.Empty(Marks(before, 2));
        // The pages it didn't name are shared, with what they held.
        Assert.Same(document.Pages[1], before.Pages[1]);
        Assert.Same(document.Pages[3], before.Pages[3]);
        Assert.Equal([7f], Marks(before, 3));
        Assert.Empty(Marks(history.Undo(before)!, 3));
    }

    [Fact]
    public void JumpingThroughTheListThenChangingKeepsTheStepsApart()
    {
        EditDocument document = Notebook(2);
        var history = new EditHistory();
        for (int i = 0; i < 4; i++) Draw(history, document, i % 2, i + 1);
        EditDocument shown = history.GoTo(document, 1)!;
        Assert.Equal([1f], Marks(shown, 0));
        shown = history.GoTo(shown, 3)!;
        Assert.Equal([1f, 3f], Marks(shown, 0));
        Assert.Equal([2f], Marks(shown, 1));
        Draw(history, shown, 1, 9);
        EditDocument before = history.Undo(shown)!;
        Assert.Equal([2f], Marks(before, 1));
        Assert.Equal([2f, 9f], Marks(history.Redo(before)!, 1));
    }
}
