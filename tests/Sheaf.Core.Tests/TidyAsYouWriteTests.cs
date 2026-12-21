using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;

namespace Sheaf.Core.Tests;

/// <summary>Tidying as you write, worked out from copies (on a worker in the app) and then put on the page.</summary>
public class TidyAsYouWriteTests
{
    static List<PageObject> Word(float left, float baseline, float height, int letters)
    {
        var parts = new List<PageObject>();
        for (int l = 0; l < letters; l++)
        {
            float cx = left + l * height * 1.1f + height / 2, cy = baseline - height / 2;
            parts.Add(new PageObject
            {
                Kind = MarkKind.Ink, StrokeWidth = 1,
                Strokes = [[.. Enumerable.Range(0, 24).Select(i => new PointF(cx + height / 2 * MathF.Cos(i * MathF.PI / 12), cy + height / 2 * MathF.Sin(i * MathF.PI / 12)))]],
            });
            parts[^1].FitToStrokes();
        }
        return parts;
    }

    static PageEntry Page(out List<PageObject> old, out List<PageObject> fresh)
    {
        old = Word(100, 212, 10, 4);
        fresh = Word(200, 220, 13, 3);
        var page = new PageEntry { Width = 595, Height = 842 };
        page.Objects.AddRange(old);
        page.Objects.AddRange(fresh);
        return page;
    }

    static List<RectangleF> Boxes(PageEntry page) => [.. page.Objects.Select(item => item.Bounds)];

    [Fact]
    public void WorkedOutFromCopiesItTidiesAsTidyingInPlaceDoes()
    {
        PageEntry inPlace = Page(out List<PageObject> settled, out _), planned = Page(out List<PageObject> alsoSettled, out _);
        var one = new HandwritingWork();
        one.MarkTidied(settled);
        one.TidyFresh([inPlace]);

        var other = new HandwritingWork();
        other.MarkTidied(alsoSettled);
        HandwritingWork.TidyPlan plan = other.StartTidy(planned)!;
        List<RectangleF> before = Boxes(planned);
        plan.Work();
        // Nothing on the page moves until the plan is put on it.
        Assert.Equal(before, Boxes(planned));
        Assert.True(HandwritingWork.StillFits(plan));
        other.FinishTidy(plan);

        Assert.Equal(Boxes(inPlace), Boxes(planned));
        Assert.NotEqual(before, Boxes(planned));
        Assert.False(other.HasUntidied(new EditDocument { Pages = { planned } }));
    }

    [Fact]
    public void APlanNoLongerFitsOnceItsStrokesMovedOrWent()
    {
        PageEntry page = Page(out List<PageObject> settled, out List<PageObject> fresh);
        var work = new HandwritingWork();
        work.MarkTidied(settled);

        HandwritingWork.TidyPlan moved = work.StartTidy(page)!;
        fresh[0].Offset(3, 0);
        Assert.False(HandwritingWork.StillFits(moved));

        HandwritingWork.TidyPlan erased = work.StartTidy(page)!;
        page.Objects.Remove(fresh[1]);
        Assert.False(HandwritingWork.StillFits(erased));
    }

    [Fact]
    public void WithNothingNewThereIsNoPlan()
    {
        PageEntry page = Page(out List<PageObject> settled, out List<PageObject> fresh);
        var work = new HandwritingWork();
        work.MarkTidied([.. settled, .. fresh]);
        Assert.Null(work.StartTidy(page));
    }
}
