using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Ink;

namespace Sheaf.Core.Tests;

/// <summary>
/// A paint brush's stroke being written is kept a stretch at a time, each bristle as far as it has settled: what is
/// kept must be what the whole stroke paints there, however the stroke goes on.
/// </summary>
public class BristleChunkTests
{
    static PageObject Gouache()
    {
        var item = new PageObject { Kind = MarkKind.Ink, StrokeColor = unchecked((int)0xFFD02020), StrokeWidth = 4 };
        BrushSet.Apply(item, BrushSet.Find("gouache")!);
        return item;
    }

    static List<PointF> Wave(int count) => [.. Enumerable.Range(0, count).Select(i => new PointF(20 + i * 1.7f, 100 + 30 * MathF.Sin(i / 14f)))];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettledBristlesStayAsTheStrokeGrows(bool withWidths)
    {
        PageObject item = Gouache();
        List<PointF> whole = Wave(400);
        List<float>? widths = withWidths ? [.. whole.Select((_, i) => 0.6f + 0.3f * MathF.Sin(i / 23f))] : null;
        for (int count = 30; count < whole.Count; count += 17)
        {
            List<PointF> points = whole[..count];
            int settled = ShapeGeometry.BristlesSettled(item, points);
            List<InkPiece> now = ShapeGeometry.BristleRuns(item, points, widths?[..count]);
            // Further on, before the pen lifts (the lift narrows the end, which isn't settled).
            List<PointF> later = whole[..Math.Min(whole.Count, count + 120)];
            List<InkPiece> then = ShapeGeometry.BristleRuns(item, later, widths?[..later.Count]);
            Assert.Equal(now.Count, then.Count);
            for (int b = 0; b < now.Count; b++)
                for (int i = 0; i <= settled && i < now[b].Points.Length; i++)
                {
                    Assert.True(i < then[b].Points.Length, $"bristle {b} reached {i} at {count} points but not later");
                    Assert.Equal(now[b].Points[i].X, then[b].Points[i].X, 3);
                    Assert.Equal(now[b].Points[i].Y, then[b].Points[i].Y, 3);
                }
        }
    }

    [Fact]
    public void ABristleStrokeIsKeptInChunksThatCostTheSameHoweverLong()
    {
        PageObject item = Gouache();
        using var wet = new WetInk(item);
        Assert.True(wet.Chunked);
        List<PointF> whole = Wave(600);
        var bounds = new SkiaSharp.SKRect(0, 0, 2000, 400);
        for (int count = 2; count <= whole.Count; count += 5)
            wet.RecordRest(whole[..count], null, [], null, bounds).Dispose();
        // Chunks were kept as it grew, so a frame draws only the last stretch.
        Assert.True(wet.Chunks.Count >= 8, $"{wet.Chunks.Count} chunks");
    }
}
