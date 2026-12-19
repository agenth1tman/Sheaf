using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;

namespace Sheaf.Core.Tests;

public class ArrangingTests
{
    static PageObject Box(float x, float y, float w, float h, MarkKind kind = MarkKind.Rectangle) => new() { Kind = kind, Bounds = new RectangleF(x, y, w, h) };

    static PageObject Line(PointF a, PointF b)
    {
        var line = new PageObject { Kind = MarkKind.Line, Strokes = [[a, b]] };
        line.FitToStrokes();
        return line;
    }

    static PageEntry Page(params PageObject[] objects) => new() { SourcePage = -1, Width = 595, Height = 842, Objects = [.. objects] };

    [Fact]
    public void SeveralLineUpOnTheirBoxAndOneOnItsPage()
    {
        PageObject a = Box(10, 10, 20, 20), b = Box(100, 50, 40, 10), c = Box(60, 200, 10, 30);
        PageEntry page = Page(a, b, c);
        Arranging.Align([a, b, c], AlignEdge.Left, page);
        Assert.All(new[] { a, b, c }, item => Assert.Equal(10, item.X, 3));
        Arranging.Align([a, b, c], AlignEdge.Bottom, page);
        Assert.All(new[] { a, b, c }, item => Assert.Equal(230, item.Y + item.Height, 3));
        Arranging.Align([a, b, c], AlignEdge.Centre, page);
        Assert.All(new[] { a, b, c }, item => Assert.Equal(30, item.X + item.Width / 2, 3));

        // One object: against the page.
        Arranging.Align([b], AlignEdge.Right, page);
        Assert.Equal(595, b.X + b.Width, 3);
        Arranging.Align([b], AlignEdge.Middle, page);
        Assert.Equal(421, b.Y + b.Height / 2, 3);

        // A locked one stays, though it counts for the box.
        PageObject locked = Box(300, 300, 10, 10);
        locked.Locked = true;
        Arranging.Align([a, locked], AlignEdge.Right, page);
        Assert.Equal(300, locked.X);
        Assert.Equal(310, a.X + a.Width, 3);
    }

    [Fact]
    public void AlignByWhatShowsOfATurnedShape()
    {
        PageObject turned = Box(100, 100, 100, 20);
        turned.Rotation = 90;
        PageObject other = Box(0, 0, 10, 10);
        Arranging.Align([turned, other], AlignEdge.Left, Page(turned, other));
        // Turned upright, it shows 20 wide about its middle, so its left edge shown is at 0.
        Assert.Equal(0, ShapeGeometry.VisibleBounds(turned).Left, 2);
    }

    [Fact]
    public void DistributeSpacesTheMiddlesEvenly()
    {
        PageObject a = Box(0, 0, 10, 10), b = Box(17, 0, 10, 10), c = Box(100, 0, 10, 10), d = Box(30, 0, 30, 10);
        Arranging.Distribute([c, a, b, d], across: true);
        // Middles 5 and 105 stay; the two between go to 38.33 and 71.67, in the order they were across.
        Assert.Equal(5, a.X + 5, 3);
        Assert.Equal(105, c.X + 5, 3);
        Assert.Equal(38.333f, b.X + 5, 2);
        Assert.Equal(71.667f, d.X + 15, 2);
        Assert.False(Arranging.CanDistribute([a, b]));
    }

    [Fact]
    public void OrderInTheStack()
    {
        PageObject a = Box(0, 0, 1, 1), b = Box(0, 0, 1, 1), c = Box(0, 0, 1, 1), d = Box(0, 0, 1, 1);
        List<PageObject> objects = [a, b, c, d];
        Assert.True(Arranging.ToEnd(objects, [a, c], front: true));
        Assert.Equal([b, d, a, c], objects);
        Assert.False(Arranging.ToEnd(objects, [a, c], front: true));
        Assert.True(Arranging.ToEnd(objects, [c], front: false));
        Assert.Equal([c, b, d, a], objects);

        // One place at a time, past the next one not chosen; two chosen side by side move together.
        Assert.True(Arranging.Step(objects, [c, b], forward: true));
        Assert.Equal([d, c, b, a], objects);
        Assert.True(Arranging.CanStep(objects, [c, b], forward: true));
        Assert.False(Arranging.CanStep(objects, [a], forward: true));
        Assert.False(Arranging.Step(objects, [a], forward: true));
        Assert.True(Arranging.Step(objects, [a], forward: false));
        Assert.Equal([d, c, a, b], objects);
        Assert.False(Arranging.CanStep(objects, [d], forward: false));
    }

    [Fact]
    public void GroupsComeTogetherAndUngroup()
    {
        PageObject a = Box(0, 0, 1, 1), b = Box(0, 0, 1, 1), c = Box(0, 0, 1, 1), d = Box(0, 0, 1, 1);
        List<PageObject> objects = [a, b, c, d];
        Assert.False(Arranging.CanGroup([a]));
        Assert.True(Arranging.CanGroup([a, c]));
        Arranging.Group(objects, [a, c]);
        Assert.NotNull(a.Group);
        Assert.Equal(a.Group, c.Group);
        // Together at the place of the topmost member.
        Assert.Equal([b, a, c, d], objects);
        Assert.False(Arranging.CanGroup([a, c]));
        Assert.True(Arranging.CanUngroup([a, c]));
        Arranging.Ungroup([a, c]);
        Assert.Null(a.Group);
        Assert.Null(c.Group);
    }

    [Fact]
    public void LockAndHideSayWhetherAnythingChanged()
    {
        PageObject a = Box(0, 0, 1, 1), b = Box(0, 0, 1, 1);
        Assert.True(Arranging.SetLocked([a, b], true));
        Assert.True(a.Locked && b.Locked);
        Assert.False(Arranging.SetLocked([a, b], true));
        Assert.True(Arranging.SetHidden([b], true));
        Assert.True(b.Hidden);
        Assert.False(a.Hidden);
    }

    [Fact]
    public void LayersListGroupsUnderAHeadingAndRestacks()
    {
        PageObject a = Box(0, 0, 1, 1), b = Box(0, 0, 1, 1), c = Box(0, 0, 1, 1, MarkKind.Ellipse), d = Box(0, 0, 1, 1);
        PageEntry page = Page(a, b, c, d);
        Arranging.Group(page.Objects, [b, c]);
        c.Hidden = true;
        List<LayerRow> rows = ArrangeLists.Layers(page);
        // Top first: d, the group (c, b), then a.
        Assert.Equal(5, rows.Count);
        Assert.Same(d, rows[0].Item);
        Assert.True(rows[1].IsGroup);
        Assert.Equal("Group of 2", rows[1].Name);
        Assert.Same(c, rows[2].Item);
        Assert.Equal(1, rows[2].Depth);
        Assert.True(rows[2].Hidden);
        Assert.Equal("Ellipse", rows[2].Name);
        Assert.False(rows[1].Hidden);
        Assert.Same(a, rows[4].Item);

        // Dragging a to the top and c out of the group: the group of one left stops being one.
        List<(PageObject, Guid?)> stack = [(a, null), (d, null), (c, null), (b, b.Group)];
        Assert.True(Arranging.Restack(page.Objects, stack));
        Assert.Equal([b, c, d, a], page.Objects);
        Assert.Null(b.Group);
        Assert.False(Arranging.Restack(page.Objects, ArrangeLists.Stack(ArrangeLists.Layers(page))));
        // A list that isn't the page's objects changes nothing.
        Assert.False(Arranging.Restack(page.Objects, [(a, null)]));
    }

    [Fact]
    public void TheTurnHandleStepsWithShiftAndSettlesOnRightAngles()
    {
        var centre = new PointF(0, 0);
        var pressed = new PointF(0, -100);
        // A quarter turn clockwise on the page is from straight up to the right.
        Assert.Equal(90, Arranging.HandleTurn(centre, pressed, new PointF(100, 0), 0, steps: false), 3);
        // 1.5° short of a right angle settles onto it; 5° short doesn't.
        PointF At(double degrees) => new((float)(100 * Math.Sin(degrees * Math.PI / 180)), (float)(-100 * Math.Cos(degrees * Math.PI / 180)));
        Assert.Equal(90, Arranging.HandleTurn(centre, pressed, At(88.5), 0, steps: false), 3);
        Assert.Equal(85, Arranging.HandleTurn(centre, pressed, At(85), 0, steps: false), 2);
        // Shift: steps of 15° of the angle shown, so a shape at 10° turns to 30°, not 25°.
        Assert.Equal(20, Arranging.HandleTurn(centre, pressed, At(17), 10, steps: true), 3);
        // The pull counts from the angle shown too.
        Assert.Equal(80, Arranging.HandleTurn(centre, pressed, At(79), 10, steps: false), 3);
    }

    [Fact]
    public void TurningAnyAngleMovesBoxesRoundThePivotAndTurnsPoints()
    {
        PageObject shape = Box(100, 0, 20, 10);
        PageObject line = Line(new PointF(0, 0), new PointF(10, 0));
        var items = new List<(PageObject, PageObject)> { (shape, shape.Clone()), (line, line.Clone()) };
        Arranging.Turn(items, 90, new PointF(0, 0));
        // The shape's middle (110, 5) goes round to (-5, 110) and it turns a quarter.
        Assert.Equal(-5, shape.X + shape.Width / 2, 2);
        Assert.Equal(110, shape.Y + shape.Height / 2, 2);
        Assert.Equal(90, shape.Rotation, 3);
        Assert.Equal(20, shape.Width, 3);
        Assert.Equal(0, line.Strokes[0][1].X, 2);
        Assert.Equal(10, line.Strokes[0][1].Y, 2);
        // Turned again from where it was, not from where it is: the drag sets it afresh at each move.
        Arranging.Turn(items, 45, new PointF(0, 0));
        Assert.Equal(45, shape.Rotation, 3);
        Assert.Equal(7.07f, line.Strokes[0][1].X, 2);
        Assert.Equal(7.07f, line.Strokes[0][1].Y, 2);
    }

    [Fact]
    public void ResizingSeveralScalesEachFromItsPlaceInTheBox()
    {
        PageObject a = Box(0, 0, 10, 10), text = Box(50, 0, 50, 20, MarkKind.Text);
        text.FontSize = 10;
        PageObject line = Line(new PointF(0, 50), new PointF(100, 100));
        PageObject turned = Box(40, 40, 20, 10);
        turned.Rotation = 90;
        PageObject[] all = [a, text, line, turned];
        RectangleF from = Arranging.Box(all);
        Assert.Equal(new RectangleF(0, 0, 100, 100), from);
        var items = all.Select(item => (item, item.Clone())).ToList();
        Arranging.ResizeInto(items, from, new RectangleF(0, 0, 200, 100), scaleText: true);
        Assert.Equal(new RectangleF(0, 0, 20, 10), a.Bounds);
        Assert.Equal(100, text.X, 3);
        Assert.Equal(100, text.Width, 3);
        Assert.Equal(10 * MathF.Sqrt(2), text.FontSize, 3);
        Assert.Equal(200, line.Strokes[0][1].X, 3);
        // Turned upright, its own width lies down the page, so it keeps 20 and its height (across) doubles.
        Assert.Equal(20, turned.Width, 3);
        Assert.Equal(20, turned.Height, 3);
        Assert.Equal(90, turned.Rotation);
        Assert.Equal(100, turned.X + turned.Width / 2, 3);

        // One text box on its own keeps its letters' size.
        PageObject alone = Box(0, 0, 50, 20, MarkKind.Text);
        alone.FontSize = 12;
        Arranging.ResizeInto([(alone, alone.Clone())], alone.Bounds, new RectangleF(0, 0, 100, 20), scaleText: false);
        Assert.Equal(12, alone.FontSize);
        Assert.Equal(100, alone.Width, 3);
    }

    [Fact]
    public void HandlesDragCornersAndSides()
    {
        var box = new RectangleF(0, 0, 100, 50);
        // The right side moves only across; the top only up and down.
        Assert.Equal(RectangleF.FromLTRB(0, 0, 150, 50), Arranging.Dragged(box, 5, new PointF(150, 999), keepShape: true));
        Assert.Equal(RectangleF.FromLTRB(0, -20, 100, 50), Arranging.Dragged(box, 4, new PointF(999, -20), keepShape: false));
        // A corner with its shape kept: the bottom right pulled out to 200 across makes it 200 by 100.
        Assert.Equal(RectangleF.FromLTRB(0, 0, 200, 100), Arranging.Dragged(box, 2, new PointF(200, 60), keepShape: true));
        // Never turned inside out: dragged past the far side it stops just short of it.
        Assert.Equal(2, Arranging.Dragged(box, 5, new PointF(-50, 0), keepShape: false).Width, 3);
    }

    [Fact]
    public void TheHistoryListNamesEveryStep()
    {
        var document = new EditDocument();
        document.Pages.Add(Page());
        var history = new EditHistory();
        PageObject shape = Box(10, 10, 20, 20);
        history.Push(document, 0);
        document.Pages[0].Objects.Add(shape);
        history.Push(document, 0);
        shape.Locked = true;
        history.Push(document, 0);
        shape.Rotation = 30;
        history.Push(document, 0);
        shape.Name = "Logo box";
        var (steps, current) = ArrangeLists.History(history, document);
        Assert.Equal(["Opened", "Added Rectangle", "Locked Rectangle", "Turned Rectangle", "Named Logo box"], steps);
        Assert.Equal(4, current);
        EditDocument back = history.GoTo(document, 1)!;
        Assert.Equal(1, ArrangeLists.History(history, back).Current);
    }
}
