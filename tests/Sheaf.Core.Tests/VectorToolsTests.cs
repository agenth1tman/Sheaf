using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.Core.Tests;

public class VectorToolsTests
{
    static readonly ToolStyles Styles = new(PageDrawing.TextWidth);

    static void Near(PointF expected, PointF actual, float within = 0.01f)
    {
        Assert.InRange(actual.X, expected.X - within, expected.X + within);
        Assert.InRange(actual.Y, expected.Y - within, expected.Y + within);
    }

    static PageObject Path(bool closed, params (PointF At, PointF In, PointF Out)[] points)
    {
        PageObject item = Styles.Create(EditTool.PenPath);
        PathEditing.SetPoints(item, points, closed);
        ShapeGeometry.Fit(item);
        return item;
    }

    static (PointF, PointF, PointF) Corner(float x, float y) => (new(x, y), new(x, y), new(x, y));

    [Fact]
    public void ThePathPenPlacesPointsPullsHandlesAndCloses()
    {
        var pen = new PenPathBuilder();
        PageObject template = Styles.Create(EditTool.PenPath);
        pen.Start(2, new PointF(10, 10));
        Assert.Null(pen.Preview(template));
        // Shift keeps the next point to a step of 45 degrees.
        pen.Add(new PointF(110, 14), snap: true);
        Near(new PointF(110.08f, 10), pen.Points[1].At, 0.1f);
        // Dragging from the point pulls a handle out ahead and one the other way behind.
        pen.Pull(new PointF(130, 30), snap: false);
        Near(new PointF(130, 30), pen.Points[1].Out);
        Near(new PointF(2 * 110.08f - 130, -10), pen.Points[1].In, 0.1f);
        pen.Add(new PointF(60, 90), snap: false);
        Assert.True(pen.Closes(new PointF(12, 8), reach: 4));
        Assert.False(pen.Closes(new PointF(20, 20), reach: 4));
        Assert.True(pen.OnLast(new PointF(61, 91), reach: 4));

        PageObject preview = pen.Preview(template)!;
        Assert.Equal(MarkKind.Path, preview.Kind);
        Assert.False(preview.Closed);
        PageObject path = pen.Finish(template, closed: true)!;
        Assert.Equal(preview.Id, path.Id);
        Assert.True(path.Closed && PathEditing.IsWellFormed(path));
        Assert.Equal(3, PathEditing.Anchors(path).Count);
        Assert.False(pen.IsActive);
        Assert.Equal(-1, pen.Page);
        // One point is no path.
        pen.Start(0, new PointF(5, 5));
        Assert.Null(pen.Finish(template, closed: false));
    }

    [Fact]
    public void HandlesShowForThePointsPickedAndTheirNeighbours()
    {
        PageObject path = Path(false, Corner(0, 0), (new(50, 0), new(40, -10), new(60, 10)), (new(100, 0), new(90, 5), new(100, 0)));
        Assert.Empty(PointEditing.HandlesShown(path, []));
        // Picking the middle point shows both its handles; the last point's handle in faces it too.
        Assert.Equal([(1, false), (1, true), (2, false)], PointEditing.HandlesShown(path, [(0, 1)]));
        // The first point is a corner: no handles of its own, and the next one's handle in shows.
        Assert.Equal([(1, false)], PointEditing.HandlesShown(path, [(0, 0)]));
    }

    [Fact]
    public void TheOutlineUnderThePointerIsFoundOnPathsLinesAndPolygons()
    {
        PageObject path = Path(false, Corner(0, 0), Corner(100, 0), Corner(100, 100));
        OutlinePiece piece = PointEditing.PieceAt(path, new PointF(100.5f, 50), 3)!.Value;
        Assert.Equal((0, 1), piece.From);
        Assert.Equal((0, 2), piece.To);
        Assert.InRange(piece.T, 0.45f, 0.55f);
        Assert.Null(PointEditing.PieceAt(path, new PointF(50, 50), 3));

        var triangle = new PageObject { Kind = MarkKind.Polygon, StrokeWidth = 2, Strokes = [[new(0, 0), new(100, 0), new(50, 80)]] };
        triangle.FitToStrokes();
        // A polygon closes: its last side runs back to the first point.
        OutlinePiece back = PointEditing.PieceAt(triangle, new PointF(25, 40), 3)!.Value;
        Assert.Equal((0, 2), back.From);
        Assert.Equal((0, 0), back.To);

        var curve = new PageObject { Kind = MarkKind.Spline, StrokeWidth = 2, Strokes = [[new(0, 0), new(50, 40), new(100, 0)]] };
        Assert.NotNull(PointEditing.PieceAt(curve, new PointF(50, 40), 2));
    }

    [Fact]
    public void PointsMoveWithTheirHandlesAndSmoothHandlesStayInLine()
    {
        PageObject path = Path(false, Corner(0, 0), (new(50, 0), new(40, 0), new(70, 0)), Corner(100, 0));
        PointEditing.MovePoints(path, [(0, 1)], 0, 20);
        Near(new PointF(50, 20), PathEditing.Anchors(path)[1]);
        Near(new PointF(40, 20), PathEditing.Ins(path)[1]);
        Near(new PointF(70, 20), PathEditing.Outs(path)[1]);
        Assert.InRange(path.Bounds.Bottom, 15, 21);

        // Dragging a smooth point's handle turns the other one to stay in line, at its own length.
        PageObject from = path.Clone();
        Assert.True(PathEditing.IsSmooth(from, 1));
        PointEditing.DragHandle(path, from, 1, isOut: true, new PointF(50, 50), wasSmooth: true, breakSmooth: false, mirror: false);
        Near(new PointF(50, 50), PathEditing.Outs(path)[1]);
        Near(new PointF(50, 10), PathEditing.Ins(path)[1]);
        // Breaking it (Alt) leaves the other handle where it was.
        path = from.Clone();
        PointEditing.DragHandle(path, from, 1, isOut: true, new PointF(50, 50), wasSmooth: true, breakSmooth: true, mirror: false);
        Near(new PointF(40, 20), PathEditing.Ins(path)[1]);
        // Pulling handles out of a point puts them either way at one length.
        path = from.Clone();
        PointEditing.DragHandle(path, from, 1, isOut: true, new PointF(80, 30), wasSmooth: false, breakSmooth: false, mirror: true);
        Near(new PointF(20, 10), PathEditing.Ins(path)[1]);
    }

    [Fact]
    public void PointsTurnSmoothOrCornerAndShapesBecomePaths()
    {
        PageObject path = Path(false, Corner(0, 0), Corner(50, 50), Corner(100, 0));
        Assert.True(PointEditing.IsCorner(path, 1));
        Assert.True(PointEditing.SetSmooth(path, [1], smooth: true));
        Assert.False(PointEditing.IsCorner(path, 1));
        Assert.True(PathEditing.IsSmooth(path, 1));
        Assert.True(PointEditing.SetSmooth(path, [1], smooth: false));
        Assert.True(PathEditing.IsCorner(path, 1));

        // A rectangle has no points of its own: shown as the path it would become, and made one when changed.
        var box = new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(0, 0, 100, 50), StrokeWidth = 2 };
        Assert.Equal(4, EditorGeometry.PointsOf(box).Count);
        Assert.Equal(MarkKind.Rectangle, box.Kind);
        Assert.True(PointEditing.SetSmooth(box, [0], smooth: true));
        Assert.Equal(MarkKind.Path, box.Kind);
        Assert.True(box.Closed);
        Assert.False(PathEditing.IsCorner(box, 0));
        // Text has no outline to edit.
        Assert.False(PointEditing.SetSmooth(new PageObject { Kind = MarkKind.Text }, [0], smooth: true));
    }

    [Fact]
    public void PathsOpenAtAPointAndClose()
    {
        PageObject square = Path(true, Corner(0, 0), Corner(100, 0), Corner(100, 100), Corner(0, 100));
        Assert.True(PointEditing.SetClosed(square, closed: false, cut: 2));
        Assert.False(square.Closed);
        // Opened at the third point: it is both ends now, and the path runs round from it.
        List<PointF> anchors = PathEditing.Anchors(square);
        Assert.Equal(5, anchors.Count);
        Near(new PointF(100, 100), anchors[0]);
        Near(new PointF(100, 100), anchors[^1]);
        Near(new PointF(0, 100), anchors[1]);
        Assert.True(PathEditing.IsWellFormed(square));
        Assert.True(PointEditing.SetClosed(square, closed: true, cut: null));
        Assert.True(square.Closed);
    }

    [Fact]
    public void PointsAreAddedOnTheOutlineAndTakenOut()
    {
        // A point added to a path splits the curve there and keeps its shape.
        PageObject arc = Path(false, (new(0, 0), new(0, 0), new(0, 50)), (new(100, 0), new(100, 50), new(100, 0)));
        PointF before = PathEditing.At(PathEditing.Segment(arc, 0), 0.5f);
        OutlinePiece piece = PointEditing.PieceAt(arc, before, 2)!.Value;
        Assert.Equal((0, 1), PointEditing.AddPoint(arc, piece));
        Near(before, PathEditing.Anchors(arc)[1], 0.5f);
        Near(PathEditing.At(PathEditing.Segment(arc, 0), 1), PathEditing.Anchors(arc)[1]);

        // A line becomes a path when a point is added to it.
        var line = new PageObject { Kind = MarkKind.Line, StrokeWidth = 2, Strokes = [[new(0, 0), new(100, 0)]] };
        Assert.Equal((0, 1), PointEditing.AddPoint(line, PointEditing.PieceAt(line, new PointF(40, 0), 2)!.Value));
        Assert.Equal(MarkKind.Path, line.Kind);
        Assert.Equal(3, PathEditing.Anchors(line).Count);

        // A drawing keeps its pressure in step with its points.
        var ink = new PageObject { Kind = MarkKind.Ink, StrokeWidth = 2, Strokes = [[new(0, 0), new(50, 0), new(100, 0)]], Pressures = [[0.2f, 0.4f, 0.6f]] };
        Assert.Equal((0, 2), PointEditing.AddPoint(ink, PointEditing.PieceAt(ink, new PointF(75, 0), 2)!.Value));
        Assert.Equal([0.2f, 0.4f, 0.4f, 0.6f], ink.Pressures[0]);
        Assert.False(PointEditing.DeletePoints(ink, [(0, 0), (0, 2)]));
        Assert.Equal([0.4f, 0.6f], ink.Pressures[0]);
        // Taking out all but one point leaves nothing to show.
        Assert.True(PointEditing.DeletePoints(ink, [(0, 0)]));

        PageObject path = Path(false, Corner(0, 0), Corner(50, 0), Corner(100, 0));
        Assert.False(PointEditing.DeletePoints(path, [(0, 1)]));
        Assert.Equal(2, PathEditing.Anchors(path).Count);
        Assert.True(PointEditing.DeletePoints(path, [(0, 0)]));
    }

    [Fact]
    public void ABoxPicksThePointsInsideIt()
    {
        PageObject path = Path(false, Corner(0, 0), Corner(50, 0), Corner(100, 0));
        Assert.Equal([(0, 1), (0, 2)], PointEditing.PointsIn(path, RectangleF.FromLTRB(40, -5, 120, 5)));
        Assert.Empty(PointEditing.PointsIn(path, RectangleF.FromLTRB(10, 10, 20, 20)));
    }

    [Fact]
    public void TheVertexOutlineTurnsWithTheShape()
    {
        var box = new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(0, 0, 100, 20), Rotation = 90 };
        List<List<PointF>> outline = PointEditing.Outline(box);
        Assert.Single(outline);
        // Turned a quarter about its middle (50, 10): it stands upright, 20 wide and 100 tall.
        Assert.InRange(outline[0].Max(p => p.Y) - outline[0].Min(p => p.Y), 99, 101);
        Assert.InRange(outline[0].Max(p => p.X) - outline[0].Min(p => p.X), 19, 21);
        var curve = new PageObject { Kind = MarkKind.Spline, Strokes = [[new(0, 0), new(50, 40), new(100, 0)]] };
        Assert.True(PointEditing.Outline(curve)[0].Count > 3);
    }

    [Fact]
    public void CurvesAreDrawnStraightAndGetPointsWhereTapped()
    {
        PageObject curve = Styles.Create(EditTool.Curve);
        Assert.Equal(MarkKind.Spline, curve.Kind);
        curve.Strokes = [CurveEditing.Straight(new PointF(0, 0), new PointF(100, 0))];
        ShapeGeometry.Fit(curve);
        Assert.Equal(3, CurveEditing.Handles(curve).Count);
        Near(new PointF(50, 0), CurveEditing.Handles(curve)[1]);
        // Dragging the middle bends it through there.
        CurveEditing.MoveHandle(curve, 1, new PointF(50, 40));
        Assert.InRange(curve.Bounds.Bottom, 39, 41);
        int added = CurveEditing.AddPoint(curve, new PointF(25, 30));
        Assert.Equal(1, added);
        Assert.Equal(4, curve.Strokes[0].Count);
        Assert.True(CurveEditing.RemovePoint(curve, added));
        Assert.True(CurveEditing.RemovePoint(curve, 1));
        // A curve keeps its two ends.
        Assert.False(CurveEditing.RemovePoint(curve, 0));

        // 1.2's one-bend curve: its middle handle sits on the curve, and adding a point makes it a curve through points.
        var bend = new PageObject { Kind = MarkKind.Curve, Strokes = [[new(0, 0), new(50, 80), new(100, 0)]] };
        Near(new PointF(50, 40), CurveEditing.Handles(bend)[1]);
        CurveEditing.MoveHandle(bend, 1, new PointF(50, 20));
        Near(new PointF(50, 20), EditorGeometry.CurveMiddle(bend.Strokes[0]));
        CurveEditing.MoveHandle(bend, 2, new PointF(120, 0));
        Near(new PointF(50, 20), EditorGeometry.CurveMiddle(bend.Strokes[0]));
        Assert.True(CurveEditing.AddPoint(bend, new PointF(100, 10)) > 0);
        Assert.Equal(MarkKind.Spline, bend.Kind);

        // A line's handles are its ends; Shift steps from the other end.
        var line = new PageObject { Kind = MarkKind.Line, Strokes = [[new(0, 0), new(100, 0)]] };
        Assert.Equal(2, CurveEditing.Handles(line).Count);
        Near(new PointF(0, 0), CurveEditing.Neighbour(line, 1));
        CurveEditing.MoveHandle(line, 1, new PointF(100, 60));
        Near(new PointF(100, 60), line.Strokes[0][1]);
        Assert.Empty(CurveEditing.Handles(new PageObject { Kind = MarkKind.Rectangle }));
    }

    [Fact]
    public void AHeldStrokeSnapsToAShapeInItsOwnPen()
    {
        var hold = new StrokeHold();
        hold.Start(100, 100);
        Assert.False(hold.Moved(102, 98));
        Assert.True(hold.Moved(110, 100));
        Assert.False(hold.Moved(112, 101));

        // A wobbly line drawn in pencil, held at its end, becomes a pencil line.
        PageObject ink = Styles.Create(EditTool.Draw);
        ink.Pen = PenKind.Pencil;
        ink.Strokes = [[.. Enumerable.Range(0, 20).Select(i => new PointF(10 + i * 10, 50 + (i % 2 == 0 ? 0.6f : -0.6f)))]];
        ink.FitToStrokes();
        PageObject line = StrokeHold.Snap(ink)!;
        Assert.Equal(MarkKind.Line, line.Kind);
        Assert.Equal(PenKind.Pencil, line.Pen);
        Assert.Equal(ink.StrokeColor, line.StrokeColor);
        // Once snapped, the far end follows the pen until it lifts.
        CurveEditing.FollowEnd(line, new PointF(250, 80));
        Near(new PointF(250, 80), line.Strokes[0][^1]);

        // A circle.
        ink.Strokes = [[.. Enumerable.Range(0, 41).Select(i => new PointF(100 + 50 * MathF.Cos(i * MathF.Tau / 40), 100 + 50 * MathF.Sin(i * MathF.Tau / 40)))]];
        Assert.Equal(MarkKind.Ellipse, StrokeHold.Snap(ink)!.Kind);
        // A scribble stays a drawing; only drawings snap.
        ink.Strokes = [[new(0, 0), new(40, 30), new(5, 60), new(50, 5), new(0, 90)]];
        Assert.Null(StrokeHold.Snap(ink));
        Assert.Null(StrokeHold.Snap(line));
    }

    [Fact]
    public void ThePanelOffersPenKindsForShapesAndTheSweepForPies()
    {
        Assert.True(StyleChoices.Sections([], EditTool.Rectangle, null).PenKind);
        Assert.True(StyleChoices.Sections([], EditTool.Curve, null).PenKind);
        Assert.True(StyleChoices.Sections([], EditTool.Draw, null).PenKind);
        Assert.False(StyleChoices.Sections([], EditTool.Text, null).PenKind);
        Assert.True(StyleChoices.Sections([], EditTool.Pie, null).Sweep);
        Assert.False(StyleChoices.Sections([], EditTool.SemiCircle, null).Sweep);
        var pie = new PageObject { Kind = MarkKind.Pie, Bounds = new RectangleF(0, 0, 50, 50) };
        Assert.True(StyleChoices.Sections([pie], EditTool.Select, null).Sweep);
        Assert.False(StyleChoices.Sections([pie, new PageObject { Kind = MarkKind.Rectangle }], EditTool.Select, null).Sweep);
        // A shape tool drawing in pencil has no dashes to offer.
        Assert.False(StyleChoices.Sections([], EditTool.Rectangle, null, PenKind.Pencil).Dash);
        Assert.True(StyleChoices.Sections([], EditTool.Rectangle, null).Dash);
    }

    [Fact]
    public void NewShapesAndPathsDrawInThePenOfTheirStyle()
    {
        var styles = new ToolStyles(PageDrawing.TextWidth);
        styles.Shape.Pen = PenKind.Crayon;
        styles.Line.Pen = PenKind.Marker;
        foreach (EditTool tool in new[] { EditTool.SemiCircle, EditTool.Pie, EditTool.Parallelogram, EditTool.PenPath })
            Assert.Equal(PenKind.Crayon, styles.Create(tool).Pen);
        Assert.Equal(PenKind.Marker, styles.Create(EditTool.Curve).Pen);

        // A crayon pie and a semicircle draw on the page.
        var page = new PageEntry { SourcePage = -1, Width = 200, Height = 100 };
        PageObject pieShape = styles.Create(EditTool.Pie), half = styles.Create(EditTool.SemiCircle);
        pieShape.Bounds = new RectangleF(10, 10, 80, 80);
        pieShape.StrokeColor = unchecked((int)0xFF000000);
        half.Bounds = new RectangleF(110, 10, 80, 80);
        half.StrokeColor = unchecked((int)0xFF000000);
        page.Objects.AddRange([pieShape, half]);
        using SKPicture picture = PageDrawing.Record(page, null);
        using var surface = SKSurface.Create(new SKImageInfo(200, 100));
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawPicture(picture);
        using SKBitmap pixels = SKBitmap.FromImage(surface.Snapshot());
        int Dark(int from, int to) => Enumerable.Range(from, to - from).Sum(x => Enumerable.Range(0, 100).Count(y => pixels.GetPixel(x, y).Red < 200));
        Assert.True(Dark(0, 100) > 50);
        Assert.True(Dark(100, 200) > 50);
    }
}
