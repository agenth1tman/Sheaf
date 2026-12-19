using Sheaf.Core.Editing;
using Sheaf.Shared.Ink;
using Xunit.Abstractions;

namespace Sheaf.Core.Tests;

/// <summary>
/// Writing must look steady while the pen moves: what a frame has drawn stays where it is in the next frame, as in
/// Sheaf 1.2, which drew only the points reported. A picture can't show this; it is measured here frame by frame, the
/// way the inspector's "inktrace" measures it in the app.
/// </summary>
public class InkSteadinessTests(ITestOutputHelper output)
{
    /// <summary>A loopy line like joined-up writing (as the inspector's "write" makes), 300 DIPs long.</summary>
    static (double X, double Y) Handwriting(double f)
    {
        const int Letters = 8;
        double a = f * Letters * 2 * Math.PI;
        return (100 + f * 300 + Math.Sin(a) * 40 * 0.18, 200 + Math.Cos(a) * 40 * 0.5 * (0.6 + 0.4 * Math.Sin(a * 0.37)));
    }

    /// <summary>
    /// Writes the line over <paramref name="ms"/> with reports at <paramref name="hz"/> and a frame every
    /// <paramref name="frameMs"/>; returns, for each frame, how far the furthest-moved point of what the frame before
    /// drew lies from what this one draws, and how much its width changed.
    /// </summary>
    static (List<double> Moved, List<double> Widened) Write(InkFeel feel, bool stylus, double hz, double frameMs, double ms = 1500)
    {
        var builder = new StrokeBuilder(feel, stylus, 4);
        var moved = new List<double>();
        var widened = new List<double>();
        List<InkPoint>? before = null;
        double nextFrame = frameMs;
        int reports = (int)(ms / 1000 * hz);
        for (int i = 0; i <= reports; i++)
        {
            double t = i * 1000 / hz;
            var (x, y) = Handwriting(i / (double)reports);
            float pressure = (float)(0.5 + 0.2 * Math.Sin(i * 0.05));
            if (i == 0) builder.Begin(x, y, pressure, t);
            else builder.Add(x, y, pressure, t);
            if (t < nextFrame) continue;
            nextFrame += frameMs;
            List<InkPoint> drawn = [.. builder.Curve, .. builder.Tail()];
            if (before is not null)
            {
                double move = 0, width = 0;
                foreach (InkPoint p in before.Skip(Math.Max(0, before.Count - 40)))
                {
                    var (d, w) = Nearest(p, drawn);
                    move = Math.Max(move, d);
                    width = Math.Max(width, Math.Abs(w - p.Pressure) * 4);
                }
                moved.Add(move);
                widened.Add(width);
            }
            before = drawn;
        }
        return (moved, widened);
    }

    static (double Distance, double Pressure) Nearest(InkPoint p, List<InkPoint> line)
    {
        (double, double) best = (double.MaxValue, 0);
        for (int i = Math.Max(1, line.Count - 200); i < line.Count; i++)
        {
            InkPoint a = line[i - 1], b = line[i];
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
            double x = a.X + t * dx, y = a.Y + t * dy, d = Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
            if (d < best.Item1) best = (d, a.Pressure + t * (b.Pressure - a.Pressure));
        }
        return best;
    }

    static double Share(List<double> values, double share)
    {
        var sorted = values.Order().ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)(share * sorted.Count))];
    }

    [Theory]
    [InlineData("fountain", true, 200, 5)]
    [InlineData("fountain", true, 200, 16.7)]
    [InlineData("ball", true, 200, 16.7)]
    [InlineData("fountain", false, 125, 16.7)]
    [InlineData("fountain", false, 1000, 5)]
    [InlineData("marker", true, 240, 4.2)]
    [InlineData("inkbrush", false, 60, 16.7)]
    public void WhatAFrameDrewStaysWhereItIsInTheNext(string brush, bool stylus, double hz, double frameMs)
    {
        InkFeel feel = BrushSet.Find(brush)!.Feel;
        var (moved, widened) = Write(feel, stylus, hz, frameMs);
        output.WriteLine($"{brush} {(stylus ? "pen" : "mouse")} {hz} Hz, worst frames {string.Join(" ", moved.Select((m, i) => (m, i)).OrderByDescending(v => v.m).Take(4).Select(v => $"{v.i}:{v.m:0.00}"))} of {moved.Count}, frames {frameMs} ms: moved median {Share(moved, 0.5):0.000}, 99th {Share(moved, 0.99):0.000}, most {moved.Max():0.000} DIP; width most {widened.Max():0.000} DIP");
        // A quarter of a DIP is under half a pixel at 150 % scaling: steady to the eye. Reports 60 a second (a finger,
        // a slow mouse) are 12 DIPs apart in writing, and the span the curve can't finish yet bends a little when the
        // next one comes: up to half a DIP.
        double most = hz >= 120 ? 0.25 : 0.5;
        Assert.True(Share(moved, 0.99) < most, $"moved 99th {Share(moved, 0.99):0.000}");
        Assert.True(moved.Max() < most * 1.5, $"moved most {moved.Max():0.000}");
        Assert.True(widened.Max() < 0.25, $"widened most {widened.Max():0.000}");
    }
}
