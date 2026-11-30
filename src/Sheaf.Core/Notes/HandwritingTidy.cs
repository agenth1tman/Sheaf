using System.Drawing;
using Sheaf.Core.Editing;

namespace Sheaf.Core.Notes;

/// <summary>
/// Neatens handwriting while keeping it the writer's own: each stroke evened out and smoothed (its corners kept), each
/// word leaning as the rest of the writing leans, each line levelled, its words sat on one baseline at one size with
/// even gaps between them, and the line set on the paper's ruling when the page is ruled. The letters themselves
/// aren't redrawn.
/// </summary>
public static class HandwritingTidy
{
    sealed class Word(List<PageObject> parts)
    {
        public List<PageObject> Parts { get; } = parts;
        public IEnumerable<PointF> Points => Parts.SelectMany(part => part.Strokes).SelectMany(stroke => stroke);
        public RectangleF Box
        {
            get
            {
                var points = Points.ToList();
                return RectangleF.FromLTRB(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
            }
        }

        /// <summary>
        /// Where the letters stand, and how tall their bodies are, leaving out what reaches below (g, y, p) and above
        /// (b, d, l): from the spread of the writing's heights.
        /// </summary>
        public (float Baseline, float Body) Measure()
        {
            var heights = Points.Select(p => p.Y).Order().ToList();
            float baseline = Quantile(heights, 0.8f), top = Quantile(heights, 0.25f);
            return (baseline, Math.Max(1, baseline - top));
        }

        public void Move(float dx, float dy)
        {
            foreach (PageObject part in Parts) part.Offset(dx, dy);
        }

        public void Transform(Func<PointF, PointF> map)
        {
            foreach (PageObject part in Parts)
            {
                part.Strokes = [.. part.Strokes.Select(stroke => stroke.Select(map).ToList())];
                part.FitToStrokes();
            }
        }
    }

    static float Quantile(List<float> sorted, float q) => sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)MathF.Round(q * (sorted.Count - 1)), 0, sorted.Count - 1)];

    static float Median(IEnumerable<float> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }

    /// <summary>
    /// Tidies <paramref name="writing"/> (pen strokes, changed in place). <paramref name="words"/>, from the
    /// recogniser, say which strokes make a word; without them words are found from the gaps. <paramref name="ruling"/>
    /// gives the heights of the page's ruled lines, if it has any. With <paramref name="only"/>, just those strokes
    /// move (what was written since the last tidy), lined up with the words already on their line.
    /// Returns how many words were tidied.
    /// </summary>
    public static int Tidy(IReadOnlyList<PageObject> writing, IReadOnlyList<PageWord> words, IReadOnlyList<float> ruling, ISet<Guid>? only = null)
    {
        var strokes = writing.Where(item => item.Strokes.Any(stroke => stroke.Count > 0)).ToList();
        if (strokes.Count == 0) return 0;
        foreach (PageObject item in strokes)
            if (only is null || only.Contains(item.Id)) Smooth(item);

        List<List<Word>> lines = Lines(Group(strokes, words));
        bool Moves(Word word) => only is null || word.Parts.All(part => only.Contains(part.Id));
        // One letter size for the page: what's already written sets it, or else all of what's being tidied.
        var settledAll = lines.SelectMany(line => line).Where(word => !Moves(word)).ToList();
        float pageBody = Median((settledAll.Count > 0 ? settledAll : lines.SelectMany(line => line)).Select(word => word.Measure().Body));
        float spacing = ruling.Count > 1 ? Median(ruling.Zip(ruling.Skip(1), (a, b) => Math.Abs(b - a))) : 0;
        // One slant for the page too: each word written since leans as the writing already there does.
        var leaning = (settledAll.Count > 0 ? settledAll : lines.SelectMany(line => line)).Select(Slant).OfType<float>().ToList();
        float? pageSlant = leaning.Count > 0 ? Median(leaning) : null;
        int tidied = 0;
        foreach (List<Word> line in lines)
        {
            if (!line.Any(Moves)) continue;

            // Each word upright as the page's writing is, then level by itself (along its lower edge), then the line as a whole.
            if (pageSlant is { } slant) foreach (Word word in line.Where(Moves)) Lean(word, slant);
            foreach (Word word in line.Where(Moves)) Level(word);
            if (line.All(Moves) && line.Count >= 2)
            {
                var points = line.Select(word => (X: word.Box.Left + word.Box.Width / 2, Y: word.Measure().Baseline)).ToList();
                float mx = points.Average(p => p.X), my = points.Average(p => p.Y);
                float sxx = points.Sum(p => (p.X - mx) * (p.X - mx)), sxy = points.Sum(p => (p.X - mx) * (p.Y - my));
                double angle = Math.Atan(sxx > 0 ? sxy / sxx : 0);
                if (Math.Abs(angle) is > 0.004 and < 0.27)
                    foreach (Word word in line) Turn(word, -angle, new PointF(mx, my));
            }

            // Where the line stands: on the words already there, or on the paper's nearest ruled line.
            var settled = line.Where(word => !Moves(word)).ToList();
            float baseline = Median((settled.Count > 0 ? settled : line).Select(word => word.Measure().Baseline));
            if (settled.Count == 0 && ruling.Count > 0)
            {
                float nearest = ruling.MinBy(y => Math.Abs(y - baseline));
                if (spacing == 0 || Math.Abs(nearest - baseline) < spacing * 0.75f) baseline = nearest;
            }

            // Each word to the page's letter size (gently: a capital word stays bigger), standing on the baseline.
            foreach (Word word in line.Where(Moves))
            {
                var (wordBaseline, wordBody) = word.Measure();
                float scale = Math.Clamp(pageBody / wordBody, 0.75f, 1.33f);
                float left = word.Box.Left;
                if (Math.Abs(scale - 1) > 0.02f)
                    word.Transform(p => new PointF(left + (p.X - left) * scale, wordBaseline + (p.Y - wordBaseline) * scale));
                word.Move(0, baseline - word.Measure().Baseline);
                tidied++;
            }

            // Even gaps between words, as wide as the line's usual one; a much wider gap (a column) is left alone.
            var gaps = (settled.Count >= 2 ? settled : line).Zip((settled.Count >= 2 ? settled : line).Skip(1), (a, b) => b.Box.Left - a.Box.Right).Where(gap => gap > 0).ToList();
            float usual = gaps.Count == 0 ? pageBody * 1.1f : Math.Clamp(Median(gaps), pageBody * 0.6f, pageBody * 2.2f);
            for (int i = 1; i < line.Count; i++)
            {
                Word word = line[i];
                float gap = word.Box.Left - line[i - 1].Box.Right;
                if (!Moves(word) || gap > usual * 3) continue;
                word.Move(line[i - 1].Box.Right + usual - word.Box.Left, 0);
            }
        }
        return tidied;
    }

    /// <summary>Turns a word about a point by an angle in radians.</summary>
    static void Turn(Word word, double angle, PointF about)
    {
        float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
        word.Transform(p => new PointF(about.X + (p.X - about.X) * cos - (p.Y - about.Y) * sin, about.Y + (p.X - about.X) * sin + (p.Y - about.Y) * cos));
    }

    /// <summary>
    /// Levels a word on its own: the slope of its lower edge (the lowest point in each letter-wide slice, so a
    /// descender in one slice doesn't tip it), turned flat when it leans between 2° and 15°.
    /// </summary>
    static void Level(Word word)
    {
        RectangleF box = word.Box;
        float body = word.Measure().Body;
        if (box.Width < body * 2.5f) return;
        int slices = Math.Clamp((int)(box.Width / body), 3, 24);
        var lows = new List<(float X, float Y)>();
        var points = word.Points.ToList();
        for (int i = 0; i < slices; i++)
        {
            float from = box.Left + box.Width * i / slices, to = box.Left + box.Width * (i + 1) / slices;
            var inSlice = points.Where(p => p.X >= from && p.X <= to).Select(p => p.Y).Order().ToList();
            // The slice's baseline, not its descender: most of its points are above.
            if (inSlice.Count > 0) lows.Add(((from + to) / 2, Quantile(inSlice, 0.85f)));
        }
        if (lows.Count < 3) return;
        float mx = lows.Average(p => p.X), my = lows.Average(p => p.Y);
        float sxx = lows.Sum(p => (p.X - mx) * (p.X - mx)), sxy = lows.Sum(p => (p.X - mx) * (p.Y - my));
        double angle = Math.Atan(sxx > 0 ? sxy / sxx : 0);
        if (Math.Abs(angle) is > 0.035 and < 0.27) Turn(word, -angle, new PointF(mx, my));
    }

    /// <summary>
    /// How far a word's downstrokes lean, as the sideways step per step down (0 upright, more leaning right), from its
    /// steep pieces weighted by their length; null for a word with too little upright in it to tell.
    /// </summary>
    static float? Slant(Word word)
    {
        var leans = new List<(float Lean, float Weight)>();
        foreach (List<PointF> stroke in word.Parts.SelectMany(part => part.Strokes))
            for (int i = 2; i < stroke.Count; i += 2)
            {
                float dx = stroke[i].X - stroke[i - 2].X, dy = stroke[i].Y - stroke[i - 2].Y;
                if (Math.Abs(dy) > 1.5f * Math.Abs(dx) && Math.Abs(dy) > 0.2f) leans.Add((-dx / dy, Math.Abs(dy)));
            }
        float total = leans.Sum(lean => lean.Weight);
        if (leans.Count < 4 || total < word.Measure().Body) return null;
        // The weighted median, so a stray flourish doesn't tip it.
        float half = total / 2, run = 0;
        foreach (var (lean, weight) in leans.OrderBy(lean => lean.Lean))
            if ((run += weight) >= half) return lean;
        return null;
    }

    /// <summary>Shears a word about its baseline so its downstrokes lean by <paramref name="target"/>, when it leans visibly otherwise.</summary>
    static void Lean(Word word, float target)
    {
        if (Slant(word) is not { } slant) return;
        float change = Math.Clamp(slant - target, -0.4f, 0.4f);
        if (Math.Abs(change) < 0.06f) return;
        float baseline = word.Measure().Baseline;
        word.Transform(p => new PointF(p.X + change * (p.Y - baseline), p.Y));
    }

    /// <summary>
    /// Takes the shake out of a stroke: its points spaced evenly along it, then each moved toward its neighbours on
    /// either side, as far as the next sharp corner (a v or a k keeps its point), its ends kept. Pen pressure is
    /// spaced and smoothed with them.
    /// </summary>
    static void Smooth(PageObject item)
    {
        float step = Math.Max(0.8f, item.StrokeWidth * 0.5f);
        for (int s = 0; s < item.Strokes.Count; s++)
        {
            List<PointF> stroke = item.Strokes[s];
            if (stroke.Count < 5) continue;
            List<float>? pressure = s < item.Pressures.Count && item.Pressures[s].Count == stroke.Count ? item.Pressures[s] : null;
            var (points, pressures) = Respaced(stroke, pressure, step);
            if (points.Count < 5) continue;
            bool[] corners = Corners(points);
            item.Strokes[s] = Blurred(points, corners, (a, b, w) => new PointF(a.X + b.X * w, a.Y + b.Y * w), (p, w) => new PointF(p.X / w, p.Y / w));
            if (pressures is not null) item.Pressures[s] = Blurred(pressures, corners, (a, b, w) => a + b * w, (p, w) => p / w);
        }
        item.FitToStrokes();
    }

    /// <summary>Points every <paramref name="step"/> along a stroke, its first and last kept, with the pressure at each.</summary>
    static (List<PointF> Points, List<float>? Pressures) Respaced(List<PointF> stroke, List<float>? pressure, float step)
    {
        var points = new List<PointF> { stroke[0] };
        List<float>? pressures = pressure is null ? null : [pressure[0]];
        float carried = 0;
        for (int i = 1; i < stroke.Count; i++)
        {
            PointF a = stroke[i - 1], b = stroke[i];
            float length = MathF.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            if (length <= 0) continue;
            for (float at = step - carried; at <= length; at += step)
            {
                float t = at / length;
                points.Add(new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
                pressures?.Add(pressure![i - 1] + (pressure[i] - pressure[i - 1]) * t);
            }
            carried = (carried + length) % step;
        }
        if (points[^1] != stroke[^1])
        {
            points.Add(stroke[^1]);
            pressures?.Add(pressure![^1]);
        }
        return (points, pressures);
    }

    /// <summary>The points a stroke turns sharply at (more than about 70 degrees), and its two ends: smoothing goes up to them, not round them.</summary>
    static bool[] Corners(List<PointF> points)
    {
        var corner = new bool[points.Count];
        corner[0] = corner[^1] = true;
        for (int i = 2; i < points.Count - 2; i++)
        {
            float ax = points[i].X - points[i - 2].X, ay = points[i].Y - points[i - 2].Y, bx = points[i + 2].X - points[i].X, by = points[i + 2].Y - points[i].Y;
            float lengths = MathF.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
            if (lengths > 0 && (ax * bx + ay * by) / lengths < 0.34f) corner[i] = true;
        }
        return corner;
    }

    /// <summary>Each value a weighted average of its neighbours within three places, not reaching past a fixed one; fixed ones stay.</summary>
    static List<T> Blurred<T>(List<T> values, bool[] fixedAt, Func<T, T, float, T> add, Func<T, float, T> divide)
    {
        float[] weights = [1f, 0.8f, 0.42f, 0.14f];
        var result = new List<T>(values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            if (fixedAt[i])
            {
                result.Add(values[i]);
                continue;
            }
            T sum = divide(values[i], 1 / weights[0]);
            float total = weights[0];
            for (int side = -1; side <= 1; side += 2)
                for (int k = 1; k < weights.Length; k++)
                {
                    int j = i + side * k;
                    if (j < 0 || j >= values.Count) break;
                    sum = add(sum, values[j], weights[k]);
                    total += weights[k];
                    if (fixedAt[j]) break;
                }
            result.Add(divide(sum, total));
        }
        return result;
    }

    /// <summary>Strokes into words: by the recogniser's word boxes, or else by the gaps between them.</summary>
    static List<Word> Group(List<PageObject> strokes, IReadOnlyList<PageWord> words)
    {
        var groups = new List<List<PageObject>>();
        var byWord = new Dictionary<int, List<PageObject>>();
        var loose = new List<PageObject>();
        foreach (PageObject item in strokes)
        {
            RectangleF box = item.Bounds;
            int best = -1;
            float bestArea = 0;
            for (int w = 0; w < words.Count; w++)
            {
                RectangleF overlap = RectangleF.Intersect(RectangleF.Inflate(words[w].Bounds, 1, 1), box);
                float area = overlap.Width * overlap.Height;
                if (overlap.Width > 0 && overlap.Height >= 0 && area >= bestArea) { best = w; bestArea = area; }
            }
            if (best >= 0) (byWord.TryGetValue(best, out var list) ? list : byWord[best] = []).Add(item);
            else loose.Add(item);
        }
        groups.AddRange(byWord.Values);
        // Strokes the recogniser didn't put in a word: joined while they're close along a line.
        float height = Median(strokes.Select(item => Math.Max(item.Bounds.Height, 1)));
        foreach (PageObject item in loose.OrderBy(item => item.Bounds.Left))
        {
            List<PageObject>? near = groups.FirstOrDefault(group => group.Any(other =>
                Math.Abs(other.Bounds.Top + other.Bounds.Height / 2 - (item.Bounds.Top + item.Bounds.Height / 2)) < height * 0.8f
                && item.Bounds.Left - other.Bounds.Right < height * 0.5f && other.Bounds.Left - item.Bounds.Right < height * 0.5f));
            if (near is not null) near.Add(item);
            else groups.Add([item]);
        }
        return [.. groups.Select(group => new Word(group))];
    }

    /// <summary>
    /// Words into lines, top to bottom, each left to right: a word joins a line when its height overlaps the line's
    /// by a third or more (handwriting drifts up and down along a line, but lines don't overlap that much).
    /// </summary>
    static List<List<Word>> Lines(List<Word> words)
    {
        var lines = new List<(float Top, float Bottom, List<Word> Words)>();
        foreach (Word word in words.OrderBy(word => word.Box.Top + word.Box.Height / 2))
        {
            RectangleF box = word.Box;
            int match = lines.FindIndex(line =>
            {
                float overlap = Math.Min(line.Bottom, box.Bottom) - Math.Max(line.Top, box.Top);
                return overlap >= 0.35f * Math.Min(line.Bottom - line.Top, box.Height);
            });
            if (match < 0) lines.Add((box.Top, box.Bottom, [word]));
            else
            {
                var line = lines[match];
                line.Words.Add(word);
                lines[match] = (Median(line.Words.Select(w => w.Box.Top)), Median(line.Words.Select(w => w.Box.Bottom)), line.Words);
            }
        }
        foreach (var line in lines) line.Words.Sort((a, b) => a.Box.Left.CompareTo(b.Box.Left));
        return [.. lines.Select(line => line.Words)];
    }

    /// <summary>The heights of a blank page's ruled lines, for writing to sit on; none on unruled paper.</summary>
    public static List<float> Ruling(PageEntry page) =>
        page.IsBlank && page.Paper is PaperStyle.Lined or PaperStyle.NarrowLined or PaperStyle.Cornell
            ? [.. PaperPattern.Marks(page).Where(mark => !mark.Dot && mark.From.Y == mark.To.Y && mark.To.X - mark.From.X > page.Width / 2).Select(mark => mark.From.Y).Distinct().Order()]
            : [];
}
