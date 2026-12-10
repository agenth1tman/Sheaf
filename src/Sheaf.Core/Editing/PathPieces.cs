using System.Drawing;
using SkiaSharp;

namespace Sheaf.Core.Editing;

public enum PieceKind { Start, Line, Curve, Close }

/// <summary>
/// One step along a path: where a figure <see cref="PieceKind.Start"/>s (at A), a straight piece to A, a cubic curve
/// (handles A and B, ending at C), or the figure closing back to its start.
/// </summary>
public readonly record struct PathPiece(PieceKind Kind, PointF A, PointF B = default, PointF C = default);

/// <summary>
/// Paths as plain steps of lines and cubic curves, however they were built (Skia keeps arcs as conic curves; they
/// come out here as cubics), and as the points along them: so the saved PDF, the screen and the editing tools all
/// read a path the same way.
/// </summary>
public static class PathPieces
{
    public static List<PathPiece> Of(SKPath path)
    {
        var pieces = new List<PathPiece>();
        using SKPath.RawIterator steps = path.CreateRawIterator();
        var points = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = steps.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    pieces.Add(new PathPiece(PieceKind.Start, P(points[0])));
                    break;
                case SKPathVerb.Line:
                    pieces.Add(new PathPiece(PieceKind.Line, P(points[1])));
                    break;
                case SKPathVerb.Quad:
                    pieces.Add(Cubic(points[0], points[1], points[2]));
                    break;
                case SKPathVerb.Conic:
                    // Skia keeps arcs as conics of a quarter turn or less, and each is one cubic: for a quarter
                    // circle, with its handles 0.552 of the way to the corner, as GDI+ and PDF readers draw circles.
                    float weight = steps.ConicWeight(), reach = 4 * weight / (3 * (1 + weight));
                    pieces.Add(new PathPiece(PieceKind.Curve,
                        new PointF(points[0].X + reach * (points[1].X - points[0].X), points[0].Y + reach * (points[1].Y - points[0].Y)),
                        new PointF(points[2].X + reach * (points[1].X - points[2].X), points[2].Y + reach * (points[1].Y - points[2].Y)),
                        P(points[2])));
                    break;
                case SKPathVerb.Cubic:
                    pieces.Add(new PathPiece(PieceKind.Curve, P(points[1]), P(points[2]), P(points[3])));
                    break;
                case SKPathVerb.Close:
                    pieces.Add(new PathPiece(PieceKind.Close, default));
                    break;
            }
        }
        return pieces;
    }

    /// <summary>
    /// The points along each figure of a path, its curves followed to within <paramref name="tolerance"/>. A closed
    /// figure ends on its first point again when <paramref name="repeatStart"/> is set.
    /// </summary>
    public static List<List<PointF>> Contours(SKPath path, float tolerance, bool repeatStart = false)
    {
        var contours = new List<List<PointF>>();
        List<PointF>? current = null;
        PointF at = default;
        foreach (PathPiece piece in Of(path))
        {
            switch (piece.Kind)
            {
                case PieceKind.Start:
                    current = [piece.A];
                    contours.Add(current);
                    at = piece.A;
                    break;
                case PieceKind.Line:
                    (current ??= Begin(contours, at)).Add(piece.A);
                    at = piece.A;
                    break;
                case PieceKind.Curve:
                    current ??= Begin(contours, at);
                    AddCurve(current, at, piece.A, piece.B, piece.C, tolerance);
                    at = piece.C;
                    break;
                case PieceKind.Close when current is { Count: > 0 }:
                    if (repeatStart && current[^1] != current[0]) current.Add(current[0]);
                    at = current[0];
                    current = null;
                    break;
            }
        }
        return contours;
    }

    /// <summary>Every point along a path, its figures one after another, curves followed to within <paramref name="tolerance"/>.</summary>
    public static PointF[] Points(SKPath path, float tolerance) => [.. Contours(path, tolerance).SelectMany(contour => contour)];

    static List<PointF> Begin(List<List<PointF>> contours, PointF at)
    {
        List<PointF> contour = [at];
        contours.Add(contour);
        return contour;
    }

    /// <summary>A cubic as points, in as many even steps as keep it within <paramref name="tolerance"/> of the curve.</summary>
    static void AddCurve(List<PointF> points, PointF a, PointF b, PointF c, PointF d, float tolerance)
    {
        float reach = ShapeGeometry.Distance(a, b) + ShapeGeometry.Distance(b, c) + ShapeGeometry.Distance(c, d);
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(reach / Math.Max(0.01f, tolerance))), 1, 256);
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1 - t;
            points.Add(new PointF(
                u * u * u * a.X + 3 * u * u * t * b.X + 3 * u * t * t * c.X + t * t * t * d.X,
                u * u * u * a.Y + 3 * u * u * t * b.Y + 3 * u * t * t * c.Y + t * t * t * d.Y));
        }
    }

    /// <summary>A quadratic curve as the cubic that draws exactly the same line.</summary>
    static PathPiece Cubic(SKPoint start, SKPoint handle, SKPoint end) => new(PieceKind.Curve,
        new PointF(start.X + 2 / 3f * (handle.X - start.X), start.Y + 2 / 3f * (handle.Y - start.Y)),
        new PointF(end.X + 2 / 3f * (handle.X - end.X), end.Y + 2 / 3f * (handle.Y - end.Y)),
        P(end));

    static PointF P(SKPoint point) => new(point.X, point.Y);
}
