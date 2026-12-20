using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;

namespace Sheaf.Core.Tests;

public class NotebookParityTests
{
    static EditDocument Notebook(int pages) => new()
    {
        Notebook = new NotebookMeta(),
        Pages = [.. Enumerable.Range(0, pages).Select(_ => new PageEntry { SourcePage = -1, Width = 595, Height = 842 })],
    };

    [Fact]
    public void SectionsRunFromTheirPageToTheNextAndFollowMovedPages()
    {
        EditDocument document = Notebook(6);
        Assert.Empty(NotebookSections.List(document));
        Assert.True(NotebookSections.Start(document, 3, "  Maths "));
        Assert.True(NotebookSections.Start(document, 0, "History"));
        Assert.False(NotebookSections.Start(document, 0, "History"));
        Assert.False(NotebookSections.Start(document, 1, "   "));
        Assert.False(NotebookSections.Start(document, 9, "Nowhere"));

        var list = NotebookSections.List(document);
        Assert.Equal([new SectionPlace("History", 0, 3), new SectionPlace("Maths", 3, 3)], list);
        Assert.Equal("Maths", NotebookSections.StartingAt(document, 3));
        Assert.Null(NotebookSections.StartingAt(document, 4));
        Assert.Equal("Maths", NotebookSections.Of(document, 5)?.Name);
        Assert.Equal("History", NotebookSections.Of(document, 2)?.Name);

        // Renamed in place; a page moved to the front takes its section with it.
        Assert.True(NotebookSections.Start(document, 3, "Algebra"));
        Assert.Single(document.Notebook!.Sections, section => section.Name == "Algebra");
        PageOperations.Move(document.Pages, [3], 0);
        list = NotebookSections.List(document);
        Assert.Equal([new SectionPlace("Algebra", 0, 1), new SectionPlace("History", 1, 5)], list);

        // A section whose page went is left out; removing one that isn't there changes nothing.
        PageOperations.Remove(document.Pages, [0]);
        Assert.Equal([new SectionPlace("History", 0, 5)], NotebookSections.List(document));
        Assert.Null(NotebookSections.Of(document, 0) is { Name: "Algebra" } ? "found" : null);
        Assert.True(NotebookSections.Remove(document, 0));
        Assert.False(NotebookSections.Remove(document, 0));

        // A PDF that isn't a notebook has none to start.
        var pdf = new EditDocument { Pages = [new PageEntry()] };
        Assert.False(NotebookSections.Start(pdf, 0, "Nope"));
        Assert.Empty(NotebookSections.List(pdf));
    }

    [Fact]
    public void SectionsAreKeptByUndo()
    {
        EditDocument document = Notebook(3);
        var history = new EditHistory();
        history.Push(document);
        NotebookSections.Start(document, 1, "Notes");
        EditDocument earlier = history.Undo(document)!;
        Assert.Empty(NotebookSections.List(earlier));
        EditDocument later = history.Redo(earlier)!;
        Assert.Equal("Notes", NotebookSections.StartingAt(later, 1));
    }

    [Fact]
    public void AStepForTheListOfPagesSharesThePagesAndStillUndoesLaterChanges()
    {
        EditDocument document = Notebook(3);
        PageEntry first = document.Pages[0];
        var history = new EditHistory();
        history.PushPageList(document);
        PageOperations.Move(document.Pages, [0], 3);
        // A stroke on the moved page afterwards keeps its own step; the list's step still has the page as it was.
        history.Push(document, 2);
        document.Pages[2].Objects.Add(new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(1, 1, 5, 5) });
        EditDocument beforeStroke = history.Undo(document)!;
        Assert.Empty(beforeStroke.Pages[2].Objects);
        EditDocument beforeMove = history.Undo(beforeStroke)!;
        Assert.Equal(first.Id, beforeMove.Pages[0].Id);
        Assert.Empty(beforeMove.Pages[0].Objects);
        Assert.Single(history.Redo(history.Redo(beforeMove)!)!.Pages[2].Objects);
    }

    [Fact]
    public void ADraggedPageLandsPastTheMiddlesItCrossedAndTheOthersStepAside()
    {
        // Four tiles of 100 with gaps of 20; one of them taller.
        double[] starts = [0, 120, 240, 420], sizes = [100, 100, 160, 100];
        // Held still, it lands where it was.
        Assert.Equal(1, Reordering.Target(starts, sizes, 1, 170));
        // Its middle past the next tile's middle (320): one down.
        Assert.Equal(2, Reordering.Target(starts, sizes, 1, 330));
        Assert.Equal(1, Reordering.Target(starts, sizes, 1, 310));
        // Dragged above the first: to the top; far below: to the end.
        Assert.Equal(0, Reordering.Target(starts, sizes, 2, 10));
        Assert.Equal(3, Reordering.Target(starts, sizes, 0, 900));

        // Going down from 0 to 2, tiles 1 and 2 step up by its room; going up, they step down.
        double room = 120;
        Assert.Equal([0, -120, -120, 0], Enumerable.Range(0, 4).Select(i => Reordering.Shift(i, 0, 2, room)));
        Assert.Equal([120, 120, 0, 0], Enumerable.Range(0, 4).Select(i => Reordering.Shift(i, 2, 0, room)));
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal(0, Reordering.Shift(i, 1, 1, room)));

        // Where it settles: going down, it ends where the last tile passed ended; going up, where the first passed began.
        Assert.Equal(300, Reordering.Landing(starts, sizes, 0, 2));
        Assert.Equal(0, Reordering.Landing(starts, sizes, 2, 0));
        Assert.Equal(120, Reordering.Landing(starts, sizes, 1, 1));

        // And as a move of the list of pages.
        var pages = new List<PageEntry> { new() { Width = 1 }, new() { Width = 2 }, new() { Width = 3 }, new() { Width = 4 } };
        PageOperations.Move(pages, [0], Reordering.Before(0, 2));
        Assert.Equal([2f, 3f, 1f, 4f], pages.Select(page => page.Width));
        PageOperations.Move(pages, [3], Reordering.Before(3, 0));
        Assert.Equal([4f, 2f, 3f, 1f], pages.Select(page => page.Width));
    }

    static Instruments Desk(InstrumentKind kind, float zoom = 1)
    {
        var desk = new Instruments { View = new SizeF(1200, 800), Zoom = zoom };
        desk.Show(kind);
        return desk;
    }

    [Fact]
    public void TheRulerIsMovedByItsBodyTurnedByItsKnobAndWrittenAlongItsEdges()
    {
        Instruments desk = Desk(InstrumentKind.Ruler);
        Assert.Equal(new PointF(600, 400), desk.RulerCentre);
        Assert.Equal(InstrumentPart.Body, desk.HitTest(new PointF(600, 400), out _));
        Assert.Equal(InstrumentPart.Turn, desk.HitTest(desk.RulerKnob, out _));
        Assert.Equal(InstrumentPart.Close, desk.HitTest(desk.RulerClose, out _));
        Assert.Equal(InstrumentPart.None, desk.HitTest(new PointF(600, 100), out _));

        // Just above the top edge: the pen follows a line along it, a hair outside the rim.
        Assert.Equal(InstrumentPart.Edge, desk.HitTest(new PointF(500, 400 - desk.RulerWidth / 2 - 10), out InstrumentGuide? guide));
        var stroke = new GuidedStroke(guide!, new PointF(500, 340), desk);
        var (points, label) = stroke.To(new PointF(500 + 72 / 2.54f * 5, 300));
        Assert.Equal(2, points.Count);
        Assert.All(points, point => Assert.Equal(400 - desk.RulerWidth / 2 - 2, point.Y, 3));
        Assert.Equal((5.0).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " cm", label);

        // Turned by the knob, exactly; let go, it settles on a whole degree or is pulled onto 45°.
        PointF knob = desk.RulerKnob;
        desk.Turn(knob, new PointF(600 + 100, 400 + 100), 0, steps: false);
        Assert.Equal(45, desk.RulerAngle, 3);
        desk.Turn(knob, new PointF(600 + 100, 400 + 37), 0, steps: false);
        Assert.Equal(20.30, desk.RulerAngle, 1);
        Assert.Equal(20, Instruments.Settled(desk.RulerAngle));
        Assert.Equal(45, Instruments.Settled(43.4f));
        Assert.Equal(0, Instruments.Settled(358.6f));
        Assert.Equal(-20, desk.Tilt, 0);
        // With Shift, 15° steps as it moves.
        desk.Turn(knob, new PointF(600 + 100, 400 + 37), 0, steps: true);
        Assert.Equal(15, desk.RulerAngle);
        Assert.Equal(-30, Instruments.Towards(10, 340));
        Assert.Equal(30, Instruments.Towards(340, 10));

        // Turned, the edge turns with it.
        desk.Angle = 90;
        Assert.Equal(InstrumentPart.Edge, desk.HitTest(new PointF(600 + desk.RulerWidth / 2 + 10, 380), out guide));
        Assert.Equal(0, ((EdgeGuide)guide!).Direction.X, 4);

        desk.Move(10, -20);
        Assert.Equal(new PointF(610, 380), desk.RulerCentre);
        desk.Move(5000, 0);
        desk.KeepInView();
        Assert.Equal(1176, desk.RulerCentre.X);
    }

    [Fact]
    public void TwoFingersTurnTheRulerAboutThemAndMoveIt()
    {
        Instruments desk = Desk(InstrumentKind.Ruler);
        // Fingers either side of the middle, twisted 30° where they are: the middle stays, the angle turns.
        desk.Twist(new PointF(600, 400), new PointF(600, 400), 30);
        Assert.Equal(new PointF(600, 400), desk.RulerCentre);
        Assert.Equal(30, desk.RulerAngle, 3);
        // Fingers to one side, twisted back: the ruler swings about them, and moves with them.
        desk.Twist(new PointF(700, 400), new PointF(720, 410), -30);
        Assert.Equal(0, desk.RulerAngle, 3);
        PointF swung = desk.RulerCentre;
        Assert.Equal(720 + (600 - 700) * Math.Cos(-Math.PI / 6), swung.X, 2);
        Assert.Equal(410 + (600 - 700) * Math.Sin(-Math.PI / 6), swung.Y, 2);
        // The compass doesn't twist.
        Instruments compass = Desk(InstrumentKind.Compass);
        compass.Twist(new PointF(0, 0), new PointF(10, 10), 45);
        Assert.Equal(new PointF(600, 400), compass.Pin);
    }

    [Fact]
    public void TheProtractorGivesRaysAtWholeDegreesAndItsRim()
    {
        Instruments desk = Desk(InstrumentKind.Protractor);
        PointF centre = desk.ProtractorCentre;
        Assert.Equal(InstrumentPart.Centre, desk.HitTest(centre, out InstrumentGuide? guide));
        var ray = new GuidedStroke(guide!, centre, desk);
        // 30.4° up from the base line: drawn at 30°.
        double a = -30.4 * Math.PI / 180;
        var (points, label) = ray.To(new PointF(centre.X + 100 * (float)Math.Cos(a), centre.Y + 100 * (float)Math.Sin(a)));
        Assert.Equal("30°", label);
        Assert.Equal(-30, Math.Atan2(points[1].Y - centre.Y, points[1].X - centre.X) * 180 / Math.PI, 3);

        // The rim, followed round: half a circle is 180°, and it never goes more than once round.
        PointF top = new(centre.X, centre.Y - desk.ProtractorRadius - 4);
        Assert.Equal(InstrumentPart.Arc, desk.HitTest(top, out guide));
        var arc = new GuidedStroke(guide!, new PointF(centre.X + desk.ProtractorRadius, centre.Y - 1), desk);
        string swept = "";
        for (int step = 0; step <= 36; step++)
        {
            double angle = -step * 5 * Math.PI / 180;
            (_, swept) = arc.To(new PointF(centre.X + 50 * (float)Math.Cos(angle), centre.Y + 50 * (float)Math.Sin(angle)));
        }
        Assert.Equal("180°", swept);
        for (int step = 36; step <= 120; step++)
        {
            double angle = -step * 5 * Math.PI / 180;
            (_, swept) = arc.To(new PointF(centre.X + 50 * (float)Math.Cos(angle), centre.Y + 50 * (float)Math.Sin(angle)));
        }
        Assert.Equal("360°", swept);
    }

    [Fact]
    public void TheCompassOpensToWholeMillimetresAndKeepsItsRadiusOnThePage()
    {
        Instruments desk = Desk(InstrumentKind.Compass, zoom: 2);
        Assert.Equal(3, desk.RadiusCm, 3);
        Assert.Equal(InstrumentPart.Pin, desk.HitTest(desk.Pin, out _));
        Assert.Equal(InstrumentPart.Pencil, desk.HitTest(desk.PencilEnd, out _));
        // Opened by its pencil to 4.24 cm on the page: 4.2 cm, pointing where the pencil went.
        float mm = desk.Millimetre;
        desk.SetPencil(new PointF(desk.Pin.X, desk.Pin.Y + 42.4f * mm));
        Assert.Equal(4.2, desk.RadiusCm, 3);
        Assert.Equal(90, desk.CompassAngle, 3);
        // Never closed to less than 3 mm.
        desk.SetPencil(desk.Pin);
        Assert.Equal(0.3, desk.RadiusCm, 3);
        // The page zoomed in: the same radius on the page, wider on screen.
        desk.RadiusCm = 5;
        float wide = desk.CompassRadius;
        desk.Rezoom(4);
        Assert.Equal(5, desk.RadiusCm, 3);
        Assert.Equal(wide * 2, desk.CompassRadius, 3);

        // Round the circle with the pen: the compass swings with it and says its radius and sweep.
        PointF start = desk.PencilEnd;
        Assert.Equal(InstrumentPart.Arc, desk.HitTest(new PointF(desk.Pin.X, desk.Pin.Y - desk.CompassRadius - 5), out InstrumentGuide? guide));
        var circle = new GuidedStroke(guide!, start, desk);
        var (points, label) = circle.To(new PointF(desk.Pin.X, desk.Pin.Y - desk.CompassRadius));
        Assert.EndsWith("· 90°", label);
        Assert.All(points, point => Assert.Equal(desk.CompassRadius, MathF.Sqrt(MathF.Pow(point.X - desk.Pin.X, 2) + MathF.Pow(point.Y - desk.Pin.Y, 2)), 2));
        Assert.Equal(-90, desk.CompassAngle, 3);
    }

    [Fact]
    public void AThrownInstrumentSettlesWithItsKnobsClearOfThePanels()
    {
        // The room between a page strip on the left and a panel on the right.
        var desk = new Instruments { View = new SizeF(1400, 900), Zoom = 1, Room = new RectangleF(260, 60, 720, 760) };
        desk.Show(InstrumentKind.Ruler);
        Assert.Equal(PointF.Empty, desk.IntoRoom());
        // Thrown left, its close knob under the strip: it is moved back just far enough.
        desk.Move(-200, 0);
        PointF shift = desk.IntoRoom();
        Assert.True(shift.X > 0 && shift.Y == 0);
        desk.Move(shift.X, shift.Y);
        Assert.Equal(260 + 28, desk.RulerClose.X, 2);
        Assert.Equal(PointF.Empty, desk.IntoRoom());
        // A compass opened wider than the room, upright: centred across it that way, kept in the other.
        desk.Show(InstrumentKind.Compass);
        desk.SetPencil(new PointF(desk.Pin.X, desk.Pin.Y + 2000));
        shift = desk.IntoRoom();
        desk.Move(shift.X, shift.Y);
        Assert.Equal(60 + 760 / 2f, (desk.Pin.Y + desk.PencilEnd.Y) / 2, 1);
    }
}
