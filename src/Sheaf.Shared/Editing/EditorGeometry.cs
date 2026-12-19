using Sheaf.Core.Editing;
using SkiaSharp;

namespace Sheaf.Shared.Editing;

/// <summary>
/// The editor's sums on page objects, apart from any screen: what a pointer touches, how far things are turned,
/// what the eraser takes away, which points Vertex Select moves and what a lasso holds. All in page points.
/// </summary>
public static class EditorGeometry
{
    /// <summary>Whether a point (in page points) is on an object, within <paramref name="tolerance"/>.</summary>
    public static bool Hits(PageObject item, PointF p, float tolerance)
    {
        // A turned or flipped object is tested in its own frame.
        p = ShapeGeometry.ToLocal(item, p);
        float reach = tolerance + ShapeGeometry.PenWidth(item) / 2;
        // Nearly everything on a page is nowhere near the pointer, and its box says so without a look at its points.
        // (Generous, for line ends and curves that bow a little past their box.)
        RectangleF near = item.Bounds;
        near.Inflate(2 * reach + 4, 2 * reach + 4);
        if (!near.Contains(p) && item.Kind is MarkKind.Ink or MarkKind.Line or MarkKind.Arrow) return false;
        switch (item.Kind)
        {
            case MarkKind.Curve or MarkKind.Spline when item.Strokes.FirstOrDefault() is { Count: >= 2 }:
                return Near(ShapeGeometry.PathPoints(item), p, reach);
            case MarkKind.Line or MarkKind.Arrow or MarkKind.Ink:
                foreach (List<PointF> stroke in item.Strokes)
                    if (Near(stroke, p, reach)) return true;
                return false;
            case MarkKind.Redaction:
                using (SKPath path = Redactor.Shape(item)) return path.Contains(p.X, p.Y);
            case var _ when ShapeGeometry.IsClosedShape(item.Kind):
                using (SKPath outline = ShapeGeometry.Outline(item))
                {
                    // A shape with no fill is picked by its outline: a click inside it goes through to what is under it.
                    if (item.FillColor >> 24 != 0 && outline.Contains(p.X, p.Y)) return true;
                    return OnOutline(outline, p, ShapeGeometry.PenWidth(item) / 2 + tolerance);
                }
            default:
                RectangleF bounds = item.Bounds;
                bounds.Inflate(tolerance, tolerance);
                return bounds.Contains(p);
        }
    }

    /// <summary>Whether a point is within <paramref name="reach"/> of a path's line, closing edges and all.</summary>
    static bool OnOutline(SKPath outline, PointF p, float reach)
    {
        foreach (List<PointF> contour in PathPieces.Contours(outline, 0.25f, repeatStart: true))
            if (Near(contour, p, reach)) return true;
        return false;
    }

    /// <summary>Whether a point is within <paramref name="reach"/> of a line through <paramref name="points"/>.</summary>
    public static bool Near(IReadOnlyList<PointF> points, PointF p, float reach)
    {
        for (int i = 1; i < points.Count; i++)
            if (Distance(p, points[i - 1], points[i]) <= reach) return true;
        return false;
    }

    /// <summary>
    /// Whether an eraser of <paramref name="radius"/> moving from <paramref name="a"/> to <paramref name="b"/> touches a
    /// drawing as it is drawn: each pass of its pen (<see cref="ShapeGeometry.InkPieces(PageObject)"/>) at its own width,
    /// so a stroke is caught at the edge of its ink wherever pressure, speed or a taper made it wider or thinner, and the
    /// passes of a pencil or crayon where they wander. The eraser's path is tested whole, so a quick move can't jump a line.
    /// </summary>
    public static bool TouchesInk(PageObject item, PointF a, PointF b, float radius)
    {
        a = ShapeGeometry.ToLocal(item, a);
        b = ShapeGeometry.ToLocal(item, b);
        foreach (InkPiece piece in ShapeGeometry.InkPieces(item))
        {
            float reach = radius + piece.Width / 2;
            PointF[] points = piece.Points;
            if (points.Length == 1 && Distance(points[0], a, b) <= reach) return true;
            for (int i = 1; i < points.Length; i++)
                if (Distance(points[i - 1], points[i], a, b) <= reach) return true;
        }
        // A dot (one point) is drawn as a round mark of the pen's width.
        foreach (List<PointF> stroke in item.Strokes)
            if (stroke.Count == 1 && Distance(stroke[0], a, b) <= radius + ShapeGeometry.PenWidth(item) / 2) return true;
        return false;
    }

    /// <summary>How far apart two straight pieces are: none when they cross.</summary>
    public static float Distance(PointF a, PointF b, PointF c, PointF d)
    {
        static float Cross(PointF o, PointF p, PointF q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
        float d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) return 0;
        return Math.Min(Math.Min(Distance(a, c, d), Distance(b, c, d)), Math.Min(Distance(c, a, b), Distance(d, a, b)));
    }

    /// <summary>How far a point is from the straight piece between <paramref name="a"/> and <paramref name="b"/>.</summary>
    public static float Distance(PointF p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
        float t = lengthSquared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        float x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    /// <summary>Pen strokes that are writing, not highlighter or hidden ones: what tidying and reading work on.</summary>
    public static bool IsWriting(PageObject item) => item.Kind == MarkKind.Ink && item.Pen != PenKind.Highlighter && !item.Hidden;

    /// <summary>A box's handle points, in the order single objects use (corners and sides), then its middle.</summary>
    public static PointF[] BoxPoints(RectangleF b)
    {
        float cx = b.Left + b.Width / 2, cy = b.Top + b.Height / 2;
        return [new(b.Left, b.Top), new(cx, b.Top), new(b.Right, b.Top), new(b.Left, cy), new(b.Right, cy),
            new(b.Left, b.Bottom), new(cx, b.Bottom), new(b.Right, b.Bottom), new(cx, cy)];
    }

    /// <summary>The direction from one point to another, in degrees.</summary>
    public static double AngleOf(PointF centre, PointF point) => Math.Atan2(point.Y - centre.Y, point.X - centre.X) * 180 / Math.PI;

    /// <summary>An object's turn as -180 to 180 degrees, with a hair's turn taken as none.</summary>
    public static float Normalize(float degrees)
    {
        degrees %= 360;
        if (degrees > 180) degrees -= 360;
        if (degrees <= -180) degrees += 360;
        return Math.Abs(degrees) < 0.01f ? 0 : degrees;
    }

    /// <summary>A direction as -180 to 180 degrees, for the drawing tools' angles.</summary>
    public static double Normalize(double degrees) => ((degrees + 180) % 360 + 360) % 360 - 180;

    /// <summary>Whether an object can turn and flip: markup on the page's text and notes stay square to it.</summary>
    public static bool Turnable(PageObject item) => item.Kind is not (MarkKind.Highlight or MarkKind.Underline or MarkKind.Strikeout or MarkKind.Note or MarkKind.Redaction);

    /// <summary>Moves every point of a line, drawing or polygon through a transform, then fits its box.</summary>
    public static void Transform(PageObject item, SKMatrix matrix)
    {
        foreach (List<PointF> stroke in item.Strokes.Concat(item.Erased))
            for (int i = 0; i < stroke.Count; i++)
            {
                SKPoint moved = matrix.MapPoint(stroke[i].X, stroke[i].Y);
                stroke[i] = new PointF(moved.X, moved.Y);
            }
        if (item.Strokes.Count > 0) ShapeGeometry.Fit(item);
    }

    /// <summary>A point turned about <paramref name="centre"/> by <paramref name="degrees"/>, clockwise on the page.</summary>
    public static PointF Turned(PointF point, PointF centre, float degrees)
    {
        SKPoint turned = SKMatrix.CreateRotationDegrees(degrees, centre.X, centre.Y).MapPoint(point.X, point.Y);
        return new PointF(turned.X, turned.Y);
    }

    // Erasing ----------------------------------------------------------------------------------------

    /// <summary>What the eraser works on: anything shown and unlocked but text, notes and redaction marks.</summary>
    public static bool Erasable(PageObject item) => !item.Hidden && !item.Locked && item.Kind is not (MarkKind.Text or MarkKind.Note or MarkKind.Redaction);

    /// <summary>Whether the eraser, moving from one point to another, touches an object's ink, outline, fill or picture.</summary>
    public static bool Touches(PageObject item, PointF a, PointF b, float radius)
    {
        if (item.Kind == MarkKind.Ink) return TouchesInk(item, a, b, radius);
        float length = ShapeGeometry.Distance(a, b);
        int steps = Math.Clamp((int)(length / Math.Max(0.5f, radius / 2)), 1, 200);
        using SKPath? outline = ShapeGeometry.IsClosedShape(item.Kind) ? ShapeGeometry.Outline(item) : null;
        List<List<PointF>> edges = outline is null ? [] : PathPieces.Contours(outline, 0.25f, repeatStart: true);
        float reach = Math.Max(0.1f, item.StrokeWidth) / 2 + radius;
        for (int i = 0; i <= steps; i++)
        {
            PointF p = new(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps);
            if (outline is not null)
            {
                PointF local = ShapeGeometry.ToLocal(item, p);
                if (item.FillColor >> 24 != 0 && outline.Contains(local.X, local.Y)) return true;
                if (edges.Any(edge => Near(edge, local, reach))) return true;
            }
            else if (Hits(item, p, radius)) return true;
        }
        return false;
    }

    /// <summary>
    /// Takes the points of a drawing that lie under the eraser out, splitting strokes where it crosses them. False
    /// when nothing of the drawing is left.
    /// </summary>
    public static bool RubInk(PageObject item, PointF a, PointF b, float radius)
    {
        a = ShapeGeometry.ToLocal(item, a);
        b = ShapeGeometry.ToLocal(item, b);
        float reach = radius + ShapeGeometry.PenWidth(item) / 2;
        bool pressured = item.Pressures.Count == item.Strokes.Count;
        var strokes = new List<List<PointF>>();
        var pressures = new List<List<float>>();
        for (int s = 0; s < item.Strokes.Count; s++)
        {
            List<PointF> stroke = item.Strokes[s];
            List<float>? weights = pressured && item.Pressures[s].Count == stroke.Count ? item.Pressures[s] : null;
            // Points closer together than the eraser, so it can't slip between two of them.
            var points = new List<PointF>();
            var pressure = new List<float>();
            for (int i = 0; i < stroke.Count; i++)
            {
                if (i > 0)
                {
                    float gap = ShapeGeometry.Distance(stroke[i - 1], stroke[i]);
                    int extra = Math.Min(200, (int)(gap / Math.Max(0.3f, radius / 2)));
                    for (int k = 1; k <= extra; k++)
                    {
                        float t = k / (float)(extra + 1);
                        points.Add(ShapeGeometry.Lerp(stroke[i - 1], stroke[i], t));
                        pressure.Add(weights is null ? 1 : weights[i - 1] + (weights[i] - weights[i - 1]) * t);
                    }
                }
                points.Add(stroke[i]);
                pressure.Add(weights?[i] ?? 1);
            }
            List<PointF>? run = null;
            List<float>? runPressure = null;
            for (int i = 0; i < points.Count; i++)
            {
                if (Distance(points[i], a, b) <= reach)
                {
                    run = null;
                    continue;
                }
                if (run is null)
                {
                    strokes.Add(run = []);
                    pressures.Add(runPressure = []);
                }
                run.Add(points[i]);
                runPressure!.Add(pressure[i]);
            }
        }
        // A crumb left between two passes goes too.
        for (int i = strokes.Count - 1; i >= 0; i--)
            if (strokes[i].Count < 2) { strokes.RemoveAt(i); pressures.RemoveAt(i); }
        if (strokes.Count == 0) return false;
        item.Strokes = strokes;
        item.Pressures = pressured ? pressures : [];
        item.FitToStrokes();
        return true;
    }

    // Vertex Select ----------------------------------------------------------------------------------

    /// <summary>Kinds whose own points Vertex Select moves; the other shapes and lines become paths when first edited.</summary>
    public static bool HasOwnPoints(PageObject item) => item.Kind is MarkKind.Path or MarkKind.Polygon or MarkKind.Line or MarkKind.Arrow
        or MarkKind.Spline or MarkKind.Ink || item is { Kind: MarkKind.Redaction, RedactShape: RedactShape.Freeform };

    public static bool HasPoints(PageObject item) => (HasOwnPoints(item) && item.Strokes.Count > 0) || PathEditing.CanBecomePath(item);

    /// <summary>The object as Vertex Select edits it: itself, or for a shape not yet a path, the path it would become.</summary>
    public static PageObject Editable(PageObject item)
    {
        if (HasOwnPoints(item) || !PathEditing.CanBecomePath(item)) return item;
        PageObject path = item.Clone();
        PathEditing.MakePath(path);
        return path;
    }

    /// <summary>Makes a shape the path it shows as, the first time one of its points is moved.</summary>
    public static void MakeEditable(PageObject item)
    {
        if (!HasOwnPoints(item) && PathEditing.CanBecomePath(item)) PathEditing.MakePath(item);
    }

    /// <summary>The points Vertex Select shows: a path's or polygon's corners, a line's ends, every point of a drawing.</summary>
    public static List<(int Stroke, int Index, PointF At)> PointsOf(PageObject item)
    {
        PageObject source = Editable(item);
        var points = new List<(int, int, PointF)>();
        if (!HasOwnPoints(source)) return points;
        int strokes = source.Kind == MarkKind.Ink ? source.Strokes.Count : Math.Min(1, source.Strokes.Count);
        for (int s = 0; s < strokes; s++)
            for (int i = 0; i < source.Strokes[s].Count; i++) points.Add((s, i, source.Strokes[s][i]));
        return points;
    }

    // Drawing ----------------------------------------------------------------------------------------

    public static List<PointF> TriangleIn(RectangleF box) =>
        [new(box.X + box.Width / 2, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)];

    /// <summary>Where a quadratic curve passes halfway along.</summary>
    public static PointF CurveMiddle(List<PointF> points) =>
        new(0.25f * points[0].X + 0.5f * points[1].X + 0.25f * points[^1].X, 0.25f * points[0].Y + 0.5f * points[1].Y + 0.25f * points[^1].Y);

    /// <summary>The bend handle that makes a curve between two ends pass through <paramref name="middle"/>.</summary>
    public static PointF BendThrough(PointF start, PointF middle, PointF end) =>
        new(2 * middle.X - (start.X + end.X) / 2, 2 * middle.Y - (start.Y + end.Y) / 2);

    /// <summary>The end of a line from <paramref name="from"/> moved to the nearest eighth of a turn, keeping its length.</summary>
    public static PointF Snap45(PointF from, PointF to)
    {
        double angle = Math.Atan2(to.Y - from.Y, to.X - from.X), length = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        double snapped = Math.Round(angle / (Math.PI / 4)) * (Math.PI / 4);
        return new PointF(from.X + (float)(Math.Cos(snapped) * length), from.Y + (float)(Math.Sin(snapped) * length));
    }

    // Lasso ------------------------------------------------------------------------------------------

    /// <summary>Whether most of an object (its points, or its box's corners and middle) is inside the lasso's loop.</summary>
    public static bool MostlyInside(PageObject item, List<PointF> loop)
    {
        List<PointF> samples = item.Strokes.Count > 0 && item.Kind is MarkKind.Ink or MarkKind.Path or MarkKind.Spline or MarkKind.Line or MarkKind.Arrow
            ? [.. item.Strokes.SelectMany(stroke => stroke)]
            : [];
        if (samples.Count == 0)
        {
            RectangleF b = item.Bounds;
            samples = [.. ShapeGeometry.ToPage(item, new(b.Left, b.Top), new(b.Right, b.Top), new(b.Right, b.Bottom), new(b.Left, b.Bottom), new(b.Left + b.Width / 2, b.Top + b.Height / 2))];
        }
        int step = Math.Max(1, samples.Count / 120), checkedCount = 0, inside = 0;
        for (int i = 0; i < samples.Count; i += step, checkedCount++)
            if (Inside(loop, samples[i])) inside++;
        return inside >= checkedCount * 0.6;
    }

    /// <summary>Whether a point is inside a closed loop (the even-odd rule: a ray from it crosses the edge an odd number of times).</summary>
    public static bool Inside(List<PointF> loop, PointF point)
    {
        bool inside = false;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
        {
            PointF a = loop[i], b = loop[j];
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }
}
