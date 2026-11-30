using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Core.Notes;

namespace Sheaf.Core.Tests;

public class TidyTests
{
    /// <summary>A word of <paramref name="letters"/> loops, each one stroke, standing on <paramref name="baseline"/> at a height and a slant.</summary>
    static List<PageObject> Word(float left, float baseline, float height, int letters, float slope = 0)
    {
        var parts = new List<PageObject>();
        for (int l = 0; l < letters; l++)
        {
            float cx = left + l * height * 1.1f + height / 2, cy = baseline - height / 2 + slope * (l * height * 1.1f);
            parts.Add(new PageObject
            {
                Kind = MarkKind.Ink, StrokeWidth = 1,
                Strokes = [[.. Enumerable.Range(0, 24).Select(i => new PointF(cx + height / 2 * MathF.Cos(i * MathF.PI / 12), cy + height / 2 * MathF.Sin(i * MathF.PI / 12)))]],
            });
            parts[^1].FitToStrokes();
        }
        return parts;
    }

    static RectangleF Box(IEnumerable<PageObject> parts) => parts.Select(part => part.Bounds).Aggregate(RectangleF.Union);

    [Fact]
    public void AMessyLineIsLevelledEvenedAndSetOnTheRuling()
    {
        // Three words: drifting up the page, the middle one small and low, the gaps uneven.
        List<PageObject> first = Word(100, 210, 10, 3, slope: -0.04f), second = Word(150, 212, 7, 2), third = Word(200, 207, 11, 3, slope: -0.04f);
        List<PageObject> all = [.. first, .. second, .. third];
        var words = new List<PageWord> { new("one", Box(first)), new("to", Box(second)), new("three", Box(third)) };
        float[] ruling = [190, 212, 234];

        Assert.Equal(3, HandwritingTidy.Tidy(all, words, ruling));

        RectangleF a = Box(first), b = Box(second), c = Box(third);
        // On the ruled line at 212, level, and the small word brought nearer the others' size.
        foreach (RectangleF box in new[] { a, b, c }) Assert.InRange(box.Bottom, 211, 214);
        Assert.True(b.Height > 7.5f, $"{b.Height}");
        // Even gaps.
        Assert.Equal(b.Left - a.Right, c.Left - b.Right, 1);
    }

    [Fact]
    public void OnlyTheNewWordMovesToTheLineAlreadyWritten()
    {
        List<PageObject> old = Word(100, 212, 10, 4), fresh = Word(200, 220, 13, 3);
        var words = new List<PageWord> { new("done", Box(old)), new("new", Box(fresh)) };
        RectangleF before = Box(old);
        HandwritingTidy.Tidy([.. old, .. fresh], words, [], only: fresh.Select(part => part.Id).ToHashSet());
        Assert.Equal(before, Box(old));
        Assert.InRange(Box(fresh).Bottom, before.Bottom - 1.5f, before.Bottom + 1.5f);
    }

    [Fact]
    public void ALoneSlantedWordIsLevelledOntoTheRuling()
    {
        // Six letters climbing 1.5 pt each: about 8° of lean, standing 5 pt above the ruled line at 212.
        List<PageObject> word = Word(100, 207, 10, 6, slope: -0.14f);
        HandwritingTidy.Tidy(word, [], [190, 212, 234], only: word.Select(part => part.Id).ToHashSet());
        RectangleF first = word[0].Bounds, last = word[^1].Bounds;
        Assert.True(Math.Abs(first.Bottom - last.Bottom) < 1.5f, $"{first.Bottom} {last.Bottom}");
        Assert.InRange(Box(word).Bottom, 210.5f, 214.5f);
    }

    /// <summary>A word of upright strokes, each a line from the baseline up <paramref name="height"/>, leaning by <paramref name="lean"/> (sideways per step up).</summary>
    static List<PageObject> Strokes(float left, float baseline, float height, int count, float lean)
    {
        var parts = new List<PageObject>();
        for (int i = 0; i < count; i++)
        {
            float x = left + i * height * 0.6f;
            parts.Add(new PageObject
            {
                Kind = MarkKind.Ink, StrokeWidth = 1,
                Strokes = [[.. Enumerable.Range(0, 12).Select(k => new PointF(x + lean * height * k / 11f, baseline - height * k / 11f))]],
            });
            parts[^1].FitToStrokes();
        }
        return parts;
    }

    static float Lean(IEnumerable<PageObject> parts) =>
        parts.Average(part => (part.Strokes[0][^1].X - part.Strokes[0][0].X) / (part.Strokes[0][0].Y - part.Strokes[0][^1].Y));

    [Fact]
    public void ANewWordLeansAsTheWritingAlreadyThere()
    {
        List<PageObject> old = Strokes(100, 212, 10, 5, lean: 0.05f), fresh = Strokes(160, 212, 10, 5, lean: 0.4f);
        HandwritingTidy.Tidy([.. old, .. fresh], [], [], only: fresh.Select(part => part.Id).ToHashSet());
        Assert.InRange(Lean(fresh), 0.0f, 0.12f);
        Assert.Equal(0.05f, Lean(old), 3);
    }

    [Fact]
    public void AShakyStrokeComesOutSmoothWithItsCornerKept()
    {
        // A v: down and up again, with a shake of a third of a point every point along it.
        var points = new List<PointF>();
        for (int i = 0; i <= 20; i++) points.Add(new PointF(100 + i, 200 + i + (i % 2 == 0 ? 0.35f : -0.35f)));
        for (int i = 1; i <= 20; i++) points.Add(new PointF(120 + i, 220 - i + (i % 2 == 0 ? 0.35f : -0.35f)));
        var stroke = new PageObject { Kind = MarkKind.Ink, StrokeWidth = 1, Strokes = [points], Pressures = [[.. points.Select(_ => 0.5f)]] };
        stroke.FitToStrokes();
        static float Shake(List<PointF> line) =>
            Enumerable.Range(1, line.Count - 2).Sum(i => MathF.Abs(line[i - 1].Y + line[i + 1].Y - 2 * line[i].Y));

        float before = Shake(points);
        HandwritingTidy.Tidy([stroke], [], [], only: new HashSet<Guid> { stroke.Id });
        List<PointF> after = stroke.Strokes[0];
        Assert.True(Shake(after) < before / 4, $"{Shake(after)} vs {before}");
        // The point of the v is still there, and the pressure still has a value for each point.
        Assert.True(after.Max(p => p.Y) - after.Min(p => p.Y) > 18, $"{after.Max(p => p.Y) - after.Min(p => p.Y)}");
        Assert.Equal(after.Count, stroke.Pressures[0].Count);
    }

    [Fact]
    public void ARuledPageGivesItsLines()
    {
        var page = new PageEntry { SourcePage = -1, Width = 595, Height = 842, Paper = PaperStyle.Lined, PaperSpacing = 20 };
        List<float> ruling = HandwritingTidy.Ruling(page);
        Assert.Equal(60, ruling[0], 0.01);
        Assert.Equal(20, ruling[1] - ruling[0], 0.01);
        Assert.Empty(HandwritingTidy.Ruling(new PageEntry { SourcePage = -1, Width = 595, Height = 842, Paper = PaperStyle.Grid }));
    }
}
