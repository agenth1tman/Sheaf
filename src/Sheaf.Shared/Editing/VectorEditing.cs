using Sheaf.Core.Editing;
using SkiaSharp;

namespace Sheaf.Shared.Editing;

/// <summary>A point of a path being placed with the Path Pen, with a handle either side (on the point: no curve that side).</summary>
public sealed class PenPoint(PointF at)
{
    public PointF At { get; set; } = at;
    public PointF In { get; set; } = at;
    public PointF Out { get; set; } = at;
}

/// <summary>
/// The path the Path Pen is placing, as a vector app's pen places it: each press puts a point down, dragging from it
/// pulls handles out either way (which curves the path through it), pressing the first point again closes the path,
/// and pressing the last point again, a double press, Enter or another tool ends it open.
/// </summary>
public sealed class PenPathBuilder
{
    /// <summary>The fewest points a path is kept with.</summary>
    public const int Least = 2;

    public List<PenPoint> Points { get; } = [];

    /// <summary>The page the path is on; -1 when none is being placed.</summary>
    public int Page { get; private set; } = -1;

    /// <summary>The id the path will have, so its preview and the finished path are one object to the painter.</summary>
    public Guid Id { get; private set; }

    public bool IsActive => Points.Count > 0;

    public void Start(int page, PointF at)
    {
        Points.Clear();
        Points.Add(new PenPoint(at));
        Page = page;
        Id = Guid.NewGuid();
    }

    /// <summary>Adds a point; <paramref name="snap"/> keeps it to steps of 45 degrees from the last one.</summary>
    public void Add(PointF at, bool snap)
    {
        if (snap && Points.Count > 0) at = EditorGeometry.Snap45(Points[^1].At, at);
        Points.Add(new PenPoint(at));
    }

    /// <summary>Pulls the last point's handles out: the one ahead to <paramref name="pull"/>, the one behind opposite it.</summary>
    public void Pull(PointF pull, bool snap)
    {
        if (Points.Count == 0) return;
        PenPoint last = Points[^1];
        if (snap) pull = EditorGeometry.Snap45(last.At, pull);
        last.Out = pull;
        last.In = new PointF(2 * last.At.X - pull.X, 2 * last.At.Y - pull.Y);
    }

    /// <summary>Whether a press at <paramref name="at"/> (within <paramref name="reach"/> page points) is on the first point, which closes the path.</summary>
    public bool Closes(PointF at, float reach) => Points.Count >= Least && Near(Points[0].At, at, reach);

    /// <summary>Whether a press is on the last point again, which ends the path open.</summary>
    public bool OnLast(PointF at, float reach) => Points.Count >= Least && Near(Points[^1].At, at, reach);

    /// <summary>The path as it will be, in the tool's style; null until it has two points.</summary>
    public PageObject? Preview(PageObject template) => Points.Count >= Least ? Build(template, closed: false) : null;

    /// <summary>Ends the path: the finished object, or null when it has too few points to keep. Nothing is being placed after.</summary>
    public PageObject? Finish(PageObject template, bool closed)
    {
        PageObject? item = Points.Count >= Least ? Build(template, closed) : null;
        Cancel();
        return item;
    }

    public void Cancel()
    {
        Points.Clear();
        Page = -1;
    }

    PageObject Build(PageObject template, bool closed)
    {
        PageObject item = template.Clone();
        item.Id = Id;
        PathEditing.SetPoints(item, Points.Select(p => (p.At, p.In, p.Out)), closed);
        ShapeGeometry.Fit(item);
        return item;
    }

    static bool Near(PointF a, PointF b, float reach) => Math.Abs(a.X - b.X) <= reach && Math.Abs(a.Y - b.Y) <= reach;
}

/// <summary>A piece of an object's outline under the pointer: the points at its ends, how far along it (0 to 1), and the point there.</summary>
public readonly record struct OutlinePiece((int Stroke, int Index) From, (int Stroke, int Index) To, float T, PointF At);

/// <summary>
/// Vertex Select's work on one object's points, as 1.2's canvas does it: which handles show, the piece of outline
/// under the pointer, moving points and handles, smooth points and corners, closing and opening, adding and taking
/// out points. Shapes that have no points of their own become paths the first time one is changed
/// (<see cref="EditorGeometry.MakeEditable"/>).
/// </summary>
public static class PointEditing
{
    /// <summary>The handles shown on a path: those of the points picked, and the ones of the pieces either side of them.</summary>
    public static List<(int Index, bool Out)> HandlesShown(PageObject path, IEnumerable<(int Stroke, int Index)> picked)
    {
        var shown = new List<(int, bool)>();
        if (!PathEditing.IsWellFormed(path)) return shown;
        int count = path.Strokes[0].Count;
        var wanted = new HashSet<(int, bool)>();
        foreach (var (_, i) in picked)
        {
            if (i >= count) continue;
            wanted.Add((i, false));
            wanted.Add((i, true));
            if (path.Closed || i > 0) wanted.Add(((i - 1 + count) % count, true));
            if (path.Closed || i < count - 1) wanted.Add(((i + 1) % count, false));
        }
        // A handle sitting on its point is no handle; it isn't shown.
        foreach (var (i, isOut) in wanted.OrderBy(handle => handle.Item1).ThenBy(handle => handle.Item2))
            if (ShapeGeometry.Distance(Handle(path, i, isOut), path.Strokes[0][i]) > 0.01f) shown.Add((i, isOut));
        return shown;
    }

    public static PointF Handle(PageObject path, int index, bool isOut) => (isOut ? PathEditing.Outs(path) : PathEditing.Ins(path))[index];

    /// <summary>
    /// The piece of an object's outline within <paramref name="tolerance"/> page points of a point (and half its
    /// line's width): the points at its ends, how far along it, and the point on the outline there.
    /// </summary>
    public static OutlinePiece? PieceAt(PageObject item, PointF point, float tolerance)
    {
        PageObject source = EditorGeometry.Editable(item);
        float reach = tolerance + ShapeGeometry.PenWidth(source) / 2;
        if (source.Kind == MarkKind.Path)
        {
            if (PathEditing.Nearest(source, point) is not { } near || near.Distance > reach) return null;
            return new OutlinePiece((0, near.Segment), (0, (near.Segment + 1) % source.Strokes[0].Count), near.T,
                PathEditing.At(PathEditing.Segment(source, near.Segment), near.T));
        }
        if (!EditorGeometry.HasOwnPoints(source) || source.Strokes.Count == 0) return null;
        if (source.Kind == MarkKind.Spline && source.Strokes[0] is { Count: >= 2 } through)
        {
            const int Steps = 16;
            PointF[] curve = ShapeGeometry.SplinePoints(through, Steps);
            for (int k = 1; k < curve.Length; k++)
            {
                if (EditorGeometry.Distance(point, curve[k - 1], curve[k]) > reach) continue;
                int piece = Math.Min((k - 1) / Steps, through.Count - 2);
                return new OutlinePiece((0, piece), (0, piece + 1), ((k - 1) % Steps + 0.5f) / Steps, curve[k]);
            }
            return null;
        }
        bool closed = source.Kind is MarkKind.Polygon or MarkKind.Redaction;
        int strokes = source.Kind == MarkKind.Ink ? source.Strokes.Count : 1;
        for (int s = 0; s < strokes; s++)
        {
            List<PointF> points = source.Strokes[s];
            int pieces = closed ? points.Count : points.Count - 1;
            for (int i = 0; i < pieces; i++)
            {
                PointF a = points[i], b = points[(i + 1) % points.Count];
                if (EditorGeometry.Distance(point, a, b) > reach) continue;
                float dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
                float t = lengthSquared == 0 ? 0 : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
                return new OutlinePiece((s, i), (s, (i + 1) % points.Count), t, ShapeGeometry.Lerp(a, b, t));
            }
        }
        return null;
    }

    /// <summary>Moves the points picked (a path's with their handles) and fits the object's box round them.</summary>
    public static void MovePoints(PageObject item, IEnumerable<(int Stroke, int Index)> picked, float dx, float dy)
    {
        foreach (var (s, i) in picked)
        {
            if (s >= item.Strokes.Count || i >= item.Strokes[s].Count) continue;
            if (item.Kind == MarkKind.Path) PathEditing.Move(item, i, dx, dy);
            else item.Strokes[s][i] = new PointF(item.Strokes[s][i].X + dx, item.Strokes[s][i].Y + dy);
        }
        ShapeGeometry.Fit(item);
    }

    /// <summary>
    /// Drags a path's handle to <paramref name="pull"/>, from the path as it was when the drag began
    /// (<paramref name="from"/>). The other handle of a smooth point turns to stay in line, keeping its length, unless
    /// <paramref name="breakSmooth"/>; with <paramref name="mirror"/> (handles pulled out of a point) it goes opposite
    /// at the same length.
    /// </summary>
    public static void DragHandle(PageObject item, PageObject from, int index, bool isOut, PointF pull, bool wasSmooth, bool breakSmooth, bool mirror)
    {
        if (!PathEditing.IsWellFormed(item) || !PathEditing.IsWellFormed(from) || index >= item.Strokes[0].Count) return;
        PointF anchor = PathEditing.Anchors(from)[index];
        List<PointF> moved = isOut ? PathEditing.Outs(item) : PathEditing.Ins(item), other = isOut ? PathEditing.Ins(item) : PathEditing.Outs(item);
        moved[index] = pull;
        if (mirror) other[index] = new PointF(2 * anchor.X - pull.X, 2 * anchor.Y - pull.Y);
        else if (wasSmooth && !breakSmooth)
        {
            PointF was = (isOut ? PathEditing.Ins(from) : PathEditing.Outs(from))[index];
            float length = ShapeGeometry.Distance(anchor, was), reach = ShapeGeometry.Distance(anchor, pull);
            if (reach > 0.01f) other[index] = new PointF(anchor.X - (pull.X - anchor.X) / reach * length, anchor.Y - (pull.Y - anchor.Y) / reach * length);
        }
        ShapeGeometry.Fit(item);
    }

    /// <summary>Gives points handles along the way the path runs (smooth), or takes them off (corners). False when the object can't be a path.</summary>
    public static bool SetSmooth(PageObject item, IEnumerable<int> indexes, bool smooth)
    {
        if (item.Kind != MarkKind.Path && !PathEditing.CanBecomePath(item)) return false;
        PathEditing.MakePath(item);
        if (!PathEditing.IsWellFormed(item)) return false;
        foreach (int i in indexes.Where(i => i < item.Strokes[0].Count))
            if (smooth) PathEditing.MakeSmooth(item, i); else PathEditing.MakeCorner(item, i);
        ShapeGeometry.Fit(item);
        return true;
    }

    /// <summary>Whether a point of the object, as Vertex Select shows it, is a corner (so a toggle would make it smooth).</summary>
    public static bool IsCorner(PageObject item, int index)
    {
        PageObject view = EditorGeometry.Editable(item);
        return !PathEditing.IsWellFormed(view) || index >= view.Strokes[0].Count || PathEditing.IsCorner(view, index);
    }

    /// <summary>
    /// Closes a path, or opens it: at <paramref name="cut"/> (the one point picked, which becomes both its ends), or
    /// else between its last point and its first.
    /// </summary>
    public static bool SetClosed(PageObject item, bool closed, int? cut)
    {
        if (item.Kind != MarkKind.Path && !PathEditing.CanBecomePath(item)) return false;
        PathEditing.MakePath(item);
        if (!PathEditing.IsWellFormed(item)) return false;
        if (!closed && item.Closed && cut is int at && at < item.Strokes[0].Count)
        {
            for (int list = 0; list < 3; list++)
                item.Strokes[list] = [.. item.Strokes[list].Skip(at), .. item.Strokes[list].Take(at)];
            List<PointF> anchors = PathEditing.Anchors(item);
            anchors.Add(anchors[0]);
            PathEditing.Ins(item).Add(PathEditing.Ins(item)[0]);
            PathEditing.Outs(item).Add(anchors[0]);
            PathEditing.Ins(item)[0] = anchors[0];
        }
        item.Closed = closed;
        ShapeGeometry.Fit(item);
        return true;
    }

    /// <summary>Puts a new point on the outline where <paramref name="piece"/> says, keeping a path's shape. The new point, or null.</summary>
    public static (int Stroke, int Index)? AddPoint(PageObject item, OutlinePiece piece)
    {
        int added = -1, stroke = piece.From.Stroke;
        if (item.Kind is MarkKind.Line or MarkKind.Arrow || !EditorGeometry.HasOwnPoints(item)) PathEditing.MakePath(item);
        if (item.Kind == MarkKind.Path)
        {
            if (PathEditing.IsWellFormed(item)) added = PathEditing.Insert(item, piece.From.Index, piece.T);
            stroke = 0;
        }
        else if (stroke < item.Strokes.Count)
        {
            added = piece.From.Index + 1;
            item.Strokes[stroke].Insert(added, piece.At);
            if (item.Pressures.Count == item.Strokes.Count && item.Pressures[stroke].Count == item.Strokes[stroke].Count - 1)
                item.Pressures[stroke].Insert(added, item.Pressures[stroke][piece.From.Index]);
        }
        ShapeGeometry.Fit(item);
        return added >= 0 ? (stroke, added) : null;
    }

    /// <summary>Takes the points picked out. True when the object is left with too few to show, and should go.</summary>
    public static bool DeletePoints(PageObject item, IReadOnlyCollection<(int Stroke, int Index)> picked)
    {
        EditorGeometry.MakeEditable(item);
        bool gone = false;
        if (item.Kind == MarkKind.Path)
        {
            foreach (int i in picked.Select(p => p.Index).Distinct().OrderByDescending(i => i))
                if (i < item.Strokes[0].Count && !PathEditing.Remove(item, i)) { gone = true; break; }
        }
        else
        {
            foreach (var group in picked.GroupBy(p => p.Stroke).Where(group => group.Key < item.Strokes.Count))
            {
                List<PointF> points = item.Strokes[group.Key];
                List<float>? pressure = item.Pressures.Count == item.Strokes.Count && item.Pressures[group.Key].Count == points.Count ? item.Pressures[group.Key] : null;
                foreach (int i in group.Select(p => p.Index).Distinct().Where(i => i < points.Count).OrderByDescending(i => i))
                {
                    points.RemoveAt(i);
                    pressure?.RemoveAt(i);
                }
            }
            if (item.Kind == MarkKind.Ink)
            {
                bool pressured = item.Pressures.Count == item.Strokes.Count;
                for (int s = item.Strokes.Count - 1; s >= 0; s--)
                    if (item.Strokes[s].Count < 2)
                    {
                        item.Strokes.RemoveAt(s);
                        if (pressured) item.Pressures.RemoveAt(s);
                    }
                gone = item.Strokes.Count == 0;
            }
            else gone = item.Strokes.Count == 0 || item.Strokes[0].Count < (item.Kind is MarkKind.Polygon or MarkKind.Redaction ? 3 : 2);
        }
        if (!gone) ShapeGeometry.Fit(item);
        return gone;
    }

    /// <summary>The object's points (as Vertex Select shows them) inside a box drawn on the page.</summary>
    public static List<(int Stroke, int Index)> PointsIn(PageObject item, RectangleF area) =>
        [.. EditorGeometry.PointsOf(item).Where(p => area.Contains(p.At)).Select(p => (p.Stroke, p.Index))];

    /// <summary>
    /// The outline Vertex Select draws round an object, in page points and turned with it: its shape, its line, its
    /// strokes, or its box.
    /// </summary>
    public static List<List<PointF>> Outline(PageObject item)
    {
        List<List<PointF>> contours;
        if (ShapeGeometry.IsClosedShape(item.Kind) || item is { Kind: MarkKind.Redaction })
            using (SKPath outline = item.Kind == MarkKind.Redaction ? Redactor.Shape(item) : ShapeGeometry.Outline(item))
                contours = PathPieces.Contours(outline, 0.25f, repeatStart: true);
        else if (ShapeGeometry.IsLine(item.Kind) && ShapeGeometry.PathPoints(item) is { Length: >= 2 } along) contours = [[.. along]];
        else if (item.Kind == MarkKind.Ink) contours = [.. item.Strokes.Where(stroke => stroke.Count >= 2).Select(stroke => stroke.ToList())];
        else
        {
            RectangleF b = item.Bounds;
            contours = [[new(b.Left, b.Top), new(b.Right, b.Top), new(b.Right, b.Bottom), new(b.Left, b.Bottom), new(b.Left, b.Top)]];
        }
        if (ShapeGeometry.Transform(item) is { } turn)
            foreach (List<PointF> contour in contours)
                for (int i = 0; i < contour.Count; i++)
                {
                    SKPoint p = turn.MapPoint(contour[i].X, contour[i].Y);
                    contour[i] = new PointF(p.X, p.Y);
                }
        return contours;
    }
}

/// <summary>
/// Lines and curves chosen with Select: the handles on their points, and dragging, adding and taking out points. A
/// curve is drawn straight with three points and bent by dragging the middle one; a tap on it adds a point there.
/// </summary>
public static class CurveEditing
{
    /// <summary>A new curve's points while it is dragged out: its ends and one between, in a straight line.</summary>
    public static List<PointF> Straight(PointF from, PointF to) => [from, ShapeGeometry.Lerp(from, to, 0.5f), to];

    /// <summary>
    /// Where a line's or curve's handles are, in page points: one at each end of a line; on every point of a curve
    /// through points; the ends and the middle of the older one-bend curve. Empty for anything else.
    /// </summary>
    public static List<PointF> Handles(PageObject item)
    {
        if (!ShapeGeometry.IsLine(item.Kind) || item.Strokes.FirstOrDefault() is not { Count: >= 2 } points) return [];
        if (item.Kind == MarkKind.Curve && points.Count >= 3) return [points[0], EditorGeometry.CurveMiddle(points), points[^1]];
        if (item.Kind == MarkKind.Spline) return [.. points];
        return [points[0], points[^1]];
    }

    /// <summary>
    /// Moves handle <paramref name="index"/> to <paramref name="to"/>: a point of the line or curve, or the middle
    /// of a one-bend curve (which bends it through there).
    /// </summary>
    public static void MoveHandle(PageObject item, int index, PointF to)
    {
        if (item.Strokes.FirstOrDefault() is not { Count: >= 2 } points) return;
        if (item.Kind == MarkKind.Curve && points.Count >= 3)
        {
            if (index == 1) points[1] = EditorGeometry.BendThrough(points[0], to, points[^1]);
            else
            {
                // An end moves and the bend stays through the same middle.
                PointF middle = EditorGeometry.CurveMiddle(points);
                points[index == 0 ? 0 : points.Count - 1] = to;
                points[1] = EditorGeometry.BendThrough(points[0], middle, points[^1]);
            }
        }
        else if (item.Kind == MarkKind.Spline) { if (index < points.Count) points[index] = to; }
        else points[index == 0 ? 0 : points.Count - 1] = to;
        ShapeGeometry.Fit(item);
    }

    /// <summary>The point a handle keeps to steps of 45 degrees from (its neighbour along the line).</summary>
    public static PointF Neighbour(PageObject item, int index)
    {
        List<PointF> handles = Handles(item);
        return handles.Count < 2 ? default : index == 0 ? handles[1] : handles[index - 1];
    }

    /// <summary>
    /// Puts a new point on a curve where it was tapped, between the two it falls between; the one-bend curve becomes
    /// a curve through points first. The new point's index, or -1.
    /// </summary>
    public static int AddPoint(PageObject item, PointF at)
    {
        if (item.Strokes.FirstOrDefault() is not { Count: >= 2 } points) return -1;
        if (item.Kind == MarkKind.Curve && points.Count >= 3)
        {
            item.Kind = MarkKind.Spline;
            points = item.Strokes[0] = [points[0], EditorGeometry.CurveMiddle(points), points[^1]];
        }
        if (item.Kind != MarkKind.Spline) return -1;
        const int Steps = 16;
        PointF[] path = ShapeGeometry.SplinePoints(points, Steps);
        float Gap(PointF p) => (p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y);
        int nearest = 0;
        for (int i = 1; i < path.Length; i++)
            if (Gap(path[i]) < Gap(path[nearest])) nearest = i;
        int piece = Math.Clamp((nearest - 1) / Steps, 0, points.Count - 2);
        points.Insert(piece + 1, path[nearest]);
        ShapeGeometry.Fit(item);
        return piece + 1;
    }

    /// <summary>Takes a point out of a curve through points; it keeps at least its two ends.</summary>
    public static bool RemovePoint(PageObject item, int index)
    {
        if (item.Kind != MarkKind.Spline || item.Strokes.FirstOrDefault() is not { } points || index < 0 || index >= points.Count || points.Count <= 2) return false;
        points.RemoveAt(index);
        ShapeGeometry.Fit(item);
        return true;
    }

    /// <summary>A pen stroke snapped to a line or curve keeps following the pen at its far end until the pen lifts.</summary>
    public static void FollowEnd(PageObject item, PointF to)
    {
        if (!ShapeGeometry.IsLine(item.Kind) || item.Strokes.FirstOrDefault() is not { Count: >= 2 } ends) return;
        if (item.Kind == MarkKind.Curve && ends.Count >= 3)
        {
            PointF bend = EditorGeometry.CurveMiddle(ends);
            ends[^1] = to;
            ends[1] = EditorGeometry.BendThrough(ends[0], bend, to);
        }
        else ends[^1] = to;
        ShapeGeometry.Fit(item);
    }
}

/// <summary>
/// Hold to snap: a pen stroke held still at its end for a moment becomes the shape it was meant to be
/// (<see cref="ShapeRecognizer"/>). This keeps where the pen last moved to, in screen pixels.
/// </summary>
public sealed class StrokeHold
{
    /// <summary>How long the pen is held still before the stroke snaps.</summary>
    public const int Milliseconds = 500;

    /// <summary>How far the pen may wander, in screen pixels, and still be held still.</summary>
    public const double Slack = 3;

    /// <summary>How far the pen moves on from where it was held, in screen pixels, to take back a snap to a closed shape.</summary>
    public const double MoveOn = 10;

    double _x, _y;

    public void Start(double x, double y) => (_x, _y) = (x, y);

    /// <summary>The pen moved: true when it went far enough that the wait starts again.</summary>
    public bool Moved(double x, double y)
    {
        if (Math.Abs(x - _x) <= Slack && Math.Abs(y - _y) <= Slack) return false;
        (_x, _y) = (x, y);
        return true;
    }

    /// <summary>The shape a held stroke snaps to, in the stroke's own pen, colour and width; null when it looks like none.</summary>
    public static PageObject? Snap(PageObject ink) => ink.Kind == MarkKind.Ink ? ShapeRecognizer.Recognize(ink) : null;
}
