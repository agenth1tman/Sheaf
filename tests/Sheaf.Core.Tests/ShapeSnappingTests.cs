using System.Drawing;
using Sheaf.Core.Editing;
using Xunit.Abstractions;

namespace Sheaf.Core.Tests;

/// <summary>
/// Hold to snap, tried the way hands draw: many strokes of each shape with rounded corners, sides that bow, a shaky
/// line, uneven speed, starts anywhere, ends a little short or past the start, at many sizes and slants. Each kind
/// must come out as itself nearly every time, and writing must stay writing.
/// </summary>
public class ShapeSnappingTests(ITestOutputHelper output)
{
    static PageObject Ink(IEnumerable<PointF> points) => new() { Kind = MarkKind.Ink, StrokeWidth = 2, Strokes = [[.. points]] };

    /// <summary>Points along a closed or open outline, drawn by a hand: uneven steps, a shake, sides bowing out a little.</summary>
    static List<PointF> Hand(Random random, List<PointF> outline, bool closed, float size)
    {
        float R() => (float)random.NextDouble();
        var path = new List<PointF>(outline);
        if (closed) path.Add(outline[0]);
        float total = 0;
        for (int i = 1; i < path.Count; i++) total += ShapeGeometry.Distance(path[i - 1], path[i]);
        float shake = size * (0.004f + 0.01f * R()), bow = size * (R() - 0.5f) * 0.06f, phase = R() * MathF.Tau;
        // How far round a closed shape the hand stops: a little short of the start, or a little past it.
        float end = closed ? total * (1 + (R() - 0.45f) * 0.12f) : total;
        var points = new List<PointF>();
        for (float along = 0; along <= end; along += size * (0.01f + 0.03f * R()))
        {
            float at = along % total;
            int i = 1;
            float walked = 0;
            for (; i < path.Count; i++)
            {
                float step = ShapeGeometry.Distance(path[i - 1], path[i]);
                if (walked + step >= at) break;
                walked += step;
            }
            i = Math.Min(i, path.Count - 1);
            PointF a = path[i - 1], b = path[i];
            float length = Math.Max(0.001f, ShapeGeometry.Distance(a, b)), t = Math.Clamp((at - walked) / length, 0, 1);
            // Each straight run bows out a little in its middle, as a hand's does.
            float sway = bow * MathF.Sin(t * MathF.PI) * (length / size);
            var normal = new PointF(-(b.Y - a.Y) / length, (b.X - a.X) / length);
            float wobble = shake * MathF.Sin(along / size * 9 + phase);
            points.Add(new PointF(a.X + (b.X - a.X) * t + normal.X * (sway + wobble) + (R() - 0.5f) * shake,
                a.Y + (b.Y - a.Y) * t + normal.Y * (sway + wobble) + (R() - 0.5f) * shake));
        }
        return points;
    }

    /// <summary>A polygon's corners rounded as a hand rounds them: each corner cut by a small arc.</summary>
    static List<PointF> Rounded(List<PointF> corners, float cut)
    {
        var outline = new List<PointF>();
        for (int i = 0; i < corners.Count; i++)
        {
            PointF before = corners[(i + corners.Count - 1) % corners.Count], corner = corners[i], after = corners[(i + 1) % corners.Count];
            PointF Towards(PointF to, float d)
            {
                float length = ShapeGeometry.Distance(corner, to);
                float k = Math.Min(d, length * 0.3f) / length;
                return new PointF(corner.X + (to.X - corner.X) * k, corner.Y + (to.Y - corner.Y) * k);
            }
            PointF a = Towards(before, cut), b = Towards(after, cut);
            for (int s = 0; s <= 4; s++)
            {
                float t = s / 4f, u = 1 - t;
                outline.Add(new PointF(u * u * a.X + 2 * u * t * corner.X + t * t * b.X, u * u * a.Y + 2 * u * t * corner.Y + t * t * b.Y));
            }
        }
        return outline;
    }

    static List<PointF> Turn(List<PointF> points, PointF centre, float degrees)
    {
        float r = degrees * MathF.PI / 180, c = MathF.Cos(r), s = MathF.Sin(r);
        return [.. points.Select(p => new PointF(centre.X + (p.X - centre.X) * c - (p.Y - centre.Y) * s, centre.Y + (p.X - centre.X) * s + (p.Y - centre.Y) * c))];
    }

    /// <summary>Starts a closed outline at a different point, as a hand may begin anywhere round it.</summary>
    static List<PointF> StartAt(List<PointF> outline, int from) => [.. outline.Skip(from), .. outline.Take(from)];

    /// <summary>A kind of stroke, how to draw one, and whether what it snapped to is right (given the stroke too).</summary>
    record Case(string Name, Func<Random, PageObject> Draw, Func<PageObject?, PageObject, bool> Right);

    static RectangleF Box(PageObject ink) => ShapeGeometry.VisibleBounds(ink);

    /// <summary>Whether a shape's width is within <paramref name="share"/> of the stroke's.</summary>
    static bool AsWide(PageObject shape, PageObject ink, float share) => Math.Abs(shape.Width - Box(ink).Width) < Box(ink).Width * share;

    static IEnumerable<Case> Cases()
    {
        static float Size(Random r) => 40 + 260 * (float)r.NextDouble();
        static PointF Centre() => new(400, 400);

        yield return new("line", r =>
        {
            float size = Size(r), angle = (float)r.NextDouble() * 360;
            var a = new PointF(400 - size / 2, 400);
            var b = new PointF(400 + size / 2, 400);
            return Ink(Hand(r, Turn([a, b], Centre(), angle), false, size));
        }, (s, _) => s?.Kind == MarkKind.Line);

        yield return new("level line", r =>
        {
            float size = Size(r), angle = r.Next(4) * 90 + ((float)r.NextDouble() - 0.5f) * 6;
            var a = new PointF(400 - size / 2, 400);
            var b = new PointF(400 + size / 2, 400);
            return Ink(Hand(r, Turn([a, b], Centre(), angle), false, size));
        }, (s, _) => s?.Kind == MarkKind.Line && s.Strokes[0] is [var a, var b] && (Math.Abs(a.X - b.X) < 0.01f || Math.Abs(a.Y - b.Y) < 0.01f));

        yield return new("curve", r =>
        {
            float size = Size(r), angle = (float)r.NextDouble() * 360, bend = size * (0.12f + 0.12f * (float)r.NextDouble());
            var points = Enumerable.Range(0, 30).Select(i =>
            {
                float t = i / 29f;
                return new PointF(400 - size / 2 + size * t, 400 - 4 * bend * t * (1 - t));
            }).ToList();
            return Ink(Hand(r, Turn(points, Centre(), angle), false, size));
        }, (s, _) => s?.Kind == MarkKind.Spline);

        yield return new("circle", r =>
        {
            float size = Size(r);
            var outline = Enumerable.Range(0, 48).Select(i => new PointF(400 + size / 2 * MathF.Cos(i * MathF.Tau / 48), 400 + size / 2 * MathF.Sin(i * MathF.Tau / 48))).ToList();
            return Ink(Hand(r, StartAt(outline, r.Next(48)), true, size));
        }, (s, ink) => s?.Kind == MarkKind.Ellipse && Math.Abs(s.Width - s.Height) < 0.01f && AsWide(s, ink, 0.1f));

        yield return new("ellipse", r =>
        {
            float size = Size(r), angle = (float)r.NextDouble() * 180, aspect = 0.45f + 0.25f * (float)r.NextDouble();
            var outline = Enumerable.Range(0, 48).Select(i => new PointF(400 + size / 2 * MathF.Cos(i * MathF.Tau / 48), 400 + size / 2 * aspect * MathF.Sin(i * MathF.Tau / 48))).ToList();
            return Ink(Hand(r, Turn(StartAt(outline, r.Next(48)), Centre(), angle), true, size));
        }, (s, _) => s?.Kind == MarkKind.Ellipse && Math.Abs(s.Width - s.Height) > 0.01f);

        yield return new("rectangle", r =>
        {
            float size = Size(r), aspect = 0.4f + 0.5f * (float)r.NextDouble(), angle = ((float)r.NextDouble() - 0.5f) * 6;
            float w = size, h = size * aspect;
            List<PointF> corners = [new(400 - w / 2, 400 - h / 2), new(400 + w / 2, 400 - h / 2), new(400 + w / 2, 400 + h / 2), new(400 - w / 2, 400 + h / 2)];
            List<PointF> outline = Rounded(corners, size * 0.04f * (float)r.NextDouble());
            return Ink(Hand(r, Turn(StartAt(outline, r.Next(4) * 5), Centre(), angle), true, size));
        }, (s, ink) => s?.Kind == MarkKind.Rectangle && s.Rotation == 0 && AsWide(s, ink, 0.08f));

        yield return new("turned rectangle", r =>
        {
            float size = Size(r), aspect = 0.4f + 0.5f * (float)r.NextDouble(), angle = 15 + 60 * (float)r.NextDouble();
            float w = size, h = size * aspect;
            List<PointF> corners = [new(400 - w / 2, 400 - h / 2), new(400 + w / 2, 400 - h / 2), new(400 + w / 2, 400 + h / 2), new(400 - w / 2, 400 + h / 2)];
            return Ink(Hand(r, Turn(StartAt(Rounded(corners, size * 0.03f), r.Next(4) * 5), Centre(), angle), true, size));
        }, (s, _) => s?.Kind == MarkKind.Rectangle);

        yield return new("triangle", r =>
        {
            float size = Size(r), angle = (float)r.NextDouble() * 360;
            List<PointF> corners = [new(400, 400 - size / 2), new(400 + size / 2, 400 + size / 3), new(400 - size / 2 + size * 0.3f * (float)r.NextDouble(), 400 + size / 3)];
            return Ink(Hand(r, Turn(StartAt(Rounded(corners, size * 0.03f), r.Next(3) * 5), Centre(), angle), true, size));
        }, (s, _) => s?.Kind == MarkKind.Polygon && s.Strokes.FirstOrDefault()?.Count == 3);

        yield return new("triangle on a level side", r =>
        {
            float size = Size(r), angle = r.Next(4) * 90 + ((float)r.NextDouble() - 0.5f) * 6;
            List<PointF> corners = [new(400, 400 - size / 2), new(400 + size / 2, 400 + size / 3), new(400 - size / 2, 400 + size / 3)];
            return Ink(Hand(r, Turn(StartAt(Rounded(corners, size * 0.03f), r.Next(3) * 5), Centre(), angle), true, size));
        }, (s, _) => s?.Kind == MarkKind.Polygon && s.Strokes[0] is { Count: 3 } c
            && Enumerable.Range(0, 3).Any(i => Math.Abs(c[i].X - c[(i + 1) % 3].X) < 0.01f || Math.Abs(c[i].Y - c[(i + 1) % 3].Y) < 0.01f));

        yield return new("semicircle", r =>
        {
            float size = Size(r), angle = (float)r.NextDouble() * 360;
            var outline = Enumerable.Range(0, 25).Select(i => new PointF(400 + size / 2 * MathF.Cos(MathF.PI + i * MathF.PI / 24), 400 + size / 2 * MathF.Sin(MathF.PI + i * MathF.PI / 24))).ToList();
            return Ink(Hand(r, Turn(outline, Centre(), angle), true, size));
        }, (s, _) => s?.Kind == MarkKind.SemiCircle);

        yield return new("star", r =>
        {
            float size = Size(r);
            var outline = Enumerable.Range(0, 10).Select(i =>
            {
                double a = -Math.PI / 2 + i * Math.PI / 5;
                float reach = i % 2 == 0 ? size / 2 : size / 5;
                return new PointF(400 + (float)Math.Cos(a) * reach, 400 + (float)Math.Sin(a) * reach);
            }).ToList();
            return Ink(Hand(r, outline, true, size));
        }, (s, _) => s?.Kind == MarkKind.Star);

        // Writing held still at its end stays writing.
        yield return new("writing", r =>
        {
            float x = 300, size = 20 + 20 * (float)r.NextDouble();
            var points = new List<PointF>();
            int letters = 3 + r.Next(6);
            for (float t = 0; t < letters * MathF.Tau; t += 0.15f)
                points.Add(new PointF(x + t * size / MathF.Tau * 0.8f + size * 0.3f * MathF.Cos(t), 400 + size * 0.5f * MathF.Sin(t) * (0.7f + 0.3f * MathF.Sin(t * 0.37f))));
            return Ink(points);
        }, (s, _) => s is null);
    }

    [Fact]
    public void HandDrawnShapesSnapToWhatTheyAre()
    {
        const int Tries = 60;
        var failures = new List<string>();
        foreach (Case c in Cases())
        {
            var random = new Random(c.Name.Length * 7919 + 13);
            var made = new Dictionary<string, int>();
            int right = 0;
            for (int i = 0; i < Tries; i++)
            {
                PageObject ink = c.Draw(random);
                ink.FitToStrokes();
                PageObject? shape = ShapeRecognizer.Recognize(ink);
                string kind = shape is null ? "none" : shape.Kind + (shape.Kind == MarkKind.Polygon ? shape.Strokes.FirstOrDefault()?.Count.ToString() : "")
                    + (shape.Kind == MarkKind.Rectangle && shape.Rotation != 0 ? " turned" : "");
                made[kind] = made.GetValueOrDefault(kind) + 1;
                if (c.Right(shape, ink)) right++;
                else if (Environment.GetEnvironmentVariable("SHEAF_SNAP_DEBUG") == "1")
                    output.WriteLine($"  miss {c.Name} #{i}: {shape?.Kind} rot {shape?.Rotation:0.0} box {shape?.Bounds}");
            }
            string line = $"{c.Name}: {right}/{Tries} right; " + string.Join(", ", made.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key} {pair.Value}"));
            output.WriteLine(line);
            if (right < Tries * 0.9) failures.Add(line);
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
