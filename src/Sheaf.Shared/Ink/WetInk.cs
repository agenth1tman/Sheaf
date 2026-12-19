using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using SkiaSharp;

namespace Sheaf.Shared.Ink;

/// <summary>
/// The stroke being written, drawn so each frame costs the same however long it gets. Every <see cref="ChunkPoints"/>
/// finished points are recorded once as a picture and kept; a frame replays those (the screen keeps them in a layer
/// of their own) and draws only the rest. Each stretch is drawn knowing where it sits in the whole stroke
/// (<see cref="InkSlice"/>), so a pencil's grain and a brush's taper run on across stretches. A solid see-through pen
/// is drawn at full strength inside one layer of its transparency, so where stretches meet (or the line crosses
/// itself) it doesn't darken, as on the page. Watercolour and the paint brush shape the whole stroke at once, so they
/// are drawn afresh, once a frame. All in page points.
/// </summary>
public sealed class WetInk(PageObject item) : IDisposable
{
    public const int ChunkPoints = 48;

    const float HighlighterAlpha = 0.35f;

    readonly List<SKPicture> _chunks = [];
    int _frozen;
    float _frozenAlong;

    /// <summary>Whether this pen's stroke is kept in chunks.</summary>
    // A textured brush is chunked too (its grain is fixed to the page, so stretches meet without a seam), except one
    // with bristles, which run dry along the whole stroke.
    public bool Chunked { get; } = BrushPainter.Paints(item)
        ? item.Brush!.Bristles == 0
        : item.Pen is PenKind.Pen or PenKind.Marker or PenKind.Highlighter or PenKind.Pencil or PenKind.Crayon or PenKind.Brush;

    /// <summary>A textured brush, painted at full strength stretch by stretch inside one layer of its opacity.</summary>
    bool Textured => BrushPainter.Paints(item);

    /// <summary>A pen of one even colour, drawn inside one layer of its transparency.</summary>
    bool Solid => item.Pen is PenKind.Pen or PenKind.Marker or PenKind.Highlighter;

    /// <summary>The chunks recorded so far: they never change once made.</summary>
    public IReadOnlyList<SKPicture> Chunks => _chunks;

    /// <summary>The transparency a chunked stroke is drawn inside as one layer (1 for pens whose passes carry their own).</summary>
    public float Alpha => Textured ? item.Opacity : Solid ? item.Opacity * (item.Pen == PenKind.Highlighter ? HighlighterAlpha : 1) : 1;

    /// <param name="points">The finished points, which only grow.</param>
    /// <param name="pressures">Their width shares, or null for a device without pressure.</param>
    /// <param name="tail">The rest up to the pen, drawn this frame only (its pressures, if any, in <paramref name="tailPressures"/>).</param>
    public SKPicture Record(IReadOnlyList<PointF> points, IReadOnlyList<float>? pressures, IReadOnlyList<PointF> tail,
        IReadOnlyList<float>? tailPressures, SKRect bounds)
    {
        using var recorder = new SKPictureRecorder();
        SKCanvas canvas = recorder.BeginRecording(bounds);
        if (!Chunked)
        {
            Draw(canvas, Join(points, 0, pressures, tail, tailPressures), null);
            return recorder.EndRecording();
        }
        Freeze(points, pressures, bounds);
        bool layer = Alpha < 1;
        if (layer)
            using (var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Alpha * 255)) })
                canvas.SaveLayer(paint);
        foreach (SKPicture chunk in _chunks) canvas.DrawPicture(chunk);
        DrawRest(canvas, points, pressures, tail, tailPressures);
        if (layer) canvas.Restore();
        return recorder.EndRecording();
    }

    /// <summary>
    /// For a chunked stroke: keeps chunks as they fill, and records only the rest (unkept points and the tail). The
    /// screen draws <see cref="Chunks"/> once into a layer of its own and this on top, inside one layer of
    /// <see cref="Alpha"/>, so a frame costs the same however long the stroke is.
    /// </summary>
    public SKPicture RecordRest(IReadOnlyList<PointF> points, IReadOnlyList<float>? pressures, IReadOnlyList<PointF> tail,
        IReadOnlyList<float>? tailPressures, SKRect bounds)
    {
        Freeze(points, pressures, bounds);
        using var recorder = new SKPictureRecorder();
        DrawRest(recorder.BeginRecording(bounds), points, pressures, tail, tailPressures);
        return recorder.EndRecording();
    }

    void DrawRest(SKCanvas canvas, IReadOnlyList<PointF> points, IReadOnlyList<float>? pressures, IReadOnlyList<PointF> tail, IReadOnlyList<float>? tailPressures)
    {
        var run = Join(points, _frozen, pressures, tail, tailPressures);
        // The rest ends where the stroke ends now, so a brush tapers to the pen as it will when it lifts.
        Draw(canvas, run, new InkSlice(_frozen, _frozenAlong, _frozenAlong + Length(run.Points)));
    }

    void Freeze(IReadOnlyList<PointF> points, IReadOnlyList<float>? pressures, SKRect bounds)
    {
        while (Chunked && points.Count - 1 - _frozen >= ChunkPoints)
        {
            int end = _frozen + ChunkPoints;
            List<PointF> stretch = Slice(points, _frozen, end);
            // A brush tapers over its last stretch: that much stays unkept, so the end it shows is the end it keeps.
            if (TaperReach > 0 && Length(stretch) + TaperReach > Length(Slice(points, _frozen, points.Count - 1))) break;
            using var chunk = new SKPictureRecorder();
            SKCanvas c = chunk.BeginRecording(bounds);
            // A kept stretch doesn't know where the stroke will end: it tapers only from its start.
            Draw(c, (stretch, pressures is null ? null : Slice(pressures, _frozen, end)), new InkSlice(_frozen, _frozenAlong, float.PositiveInfinity));
            _chunks.Add(chunk.EndRecording());
            // The next chunk starts on this one's last point, so the line runs on without a gap.
            _frozen = end;
            _frozenAlong += Length(stretch);
        }
    }

    /// <summary>How far back from its end a pen's stroke changes as it grows: a brush's taper (see ShapeGeometry's Varying).</summary>
    float TaperReach => item.Pen == PenKind.Brush ? ShapeGeometry.PenWidth(item) * 10 : 0;

    static float Length(List<PointF> points)
    {
        float length = 0;
        for (int i = 1; i < points.Count; i++) length += ShapeGeometry.Distance(points[i - 1], points[i]);
        return length;
    }

    /// <summary>Draws a run of points in the pen; a solid pen at full strength, as its layer carries the transparency.</summary>
    void Draw(SKCanvas canvas, (List<PointF> Points, List<float>? Pressures) run, InkSlice? slice)
    {
        if (run.Points.Count == 0) return;
        List<PointF> points = run.Points;
        List<float>? pressures = run.Pressures;
        if (points.Count == 1)
        {
            // A touch that hasn't moved yet shows as a dot.
            points = [points[0], new PointF(points[0].X + 0.05f, points[0].Y)];
            if (pressures is not null) pressures = [pressures[0], pressures[0]];
        }
        // A textured brush is painted whole, grain and edge and all, as it will be on the page.
        if (Textured)
        {
            // A stretch of a stroke being written is at full strength: the layer it is drawn in carries the opacity.
            BrushPainter.Paint(canvas, item, [points], pressures is null ? [] : [pressures], slice is null ? item.Opacity : 1);
            return;
        }
        List<InkPiece> pieces = ShapeGeometry.InkPieces(item, [points], pressures is null ? [] : [pressures], slice);
        if (slice is null || !Solid)
        {
            PageDrawing.DrawPieces(canvas, item, pieces);
            return;
        }
        PageDrawing.DrawPieces(canvas, item, [.. pieces.Select(piece => piece with { Alpha = 1 })], opacity: 1);
    }

    static List<T> Slice<T>(IReadOnlyList<T> list, int from, int to)
    {
        var slice = new List<T>(to - from + 1);
        for (int i = from; i <= to && i < list.Count; i++) slice.Add(list[i]);
        return slice;
    }

    static (List<PointF> Points, List<float>? Pressures) Join(IReadOnlyList<PointF> points, int from, IReadOnlyList<float>? pressures,
        IReadOnlyList<PointF> tail, IReadOnlyList<float>? tailPressures)
    {
        List<PointF> run = Slice(points, from, points.Count - 1);
        run.AddRange(tail);
        if (pressures is null || tailPressures is null) return (run, null);
        List<float> weights = Slice(pressures, from, pressures.Count - 1);
        weights.AddRange(tailPressures);
        return (run, weights.Count == run.Count ? weights : null);
    }

    public void Dispose()
    {
        foreach (SKPicture chunk in _chunks) chunk.Dispose();
        _chunks.Clear();
    }
}
