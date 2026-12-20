using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Shared.Ink;
using SkiaSharp;

namespace Sheaf.Core.Tests;

/// <summary>The ink engine's behaviours, as written down from the reference apps before it was built (context/ink-engine.md).</summary>
public class InkEngineTests
{
    static PointerSample Pen(double x, double y, double t, float pressure = 0.5f) => new(7, PointerKind.Pen, x, y, pressure, t);

    static PointerSample Touch(long id, double x, double y, double t) => new(id, PointerKind.Touch, x, y, 0, t);

    static List<RouteEvent> All(params IReadOnlyList<RouteEvent>[] batches) => [.. batches.SelectMany(batch => batch)];

    // Pointer ownership and palm rejection ------------------------------------------------------------------

    [Fact]
    public void OnlyThePensMovesReachItsStrokeWhileAPalmRests()
    {
        var router = new PointerRouter();
        var events = new List<RouteEvent>();
        events.AddRange(router.Down(Pen(100, 100, 0)));
        // A palm lands and shifts, and lifts again, all while the pen writes.
        for (int i = 0; i < 3; i++) events.AddRange(router.Down(Touch(200 + i, 300 + i * 20, 300, 10 + i)));
        for (int k = 1; k <= 20; k++)
        {
            events.AddRange(router.Move(Pen(100 + k * 5, 100, 10 + k * 8)));
            for (int i = 0; i < 3; i++) events.AddRange(router.Move(Touch(200 + i, 300 + i * 20 + k * 3, 300 + k, 10 + k * 8)));
        }
        events.AddRange(router.Up(Touch(201, 0, 0, 150)));
        events.AddRange(router.Move(Pen(210, 100, 170)));
        events.AddRange(router.Up(Pen(210, 100, 180)));
        Assert.Equal(1, events.Count(e => e.Kind == RouteKind.ToolDown));
        Assert.All(events.Where(e => e.Kind == RouteKind.ToolMove), e => Assert.Equal(7, e.Sample.Id));
        Assert.Equal(21, events.Count(e => e.Kind == RouteKind.ToolMove));
        // Lifting a finger doesn't end the pen's stroke; only the pen's lift does.
        Assert.Single(events, e => e.Kind == RouteKind.ToolUp);
        Assert.Equal(RouteKind.ToolUp, events[^1].Kind);
        Assert.DoesNotContain(events, e => e.Kind is RouteKind.Navigate or RouteKind.Tap or RouteKind.ToolCancel);
    }

    [Fact]
    public void TheRouterCountsThePointersDoingSomething()
    {
        // A held finger asks for the page's menu only while it is the one pointer down (PageCanvas.Context).
        var router = new PointerRouter { FingersDraw = false };
        Assert.Equal(0, router.ActiveCount);
        router.Down(Touch(1, 100, 100, 0));
        Assert.Equal(1, router.ActiveCount);
        router.Down(Touch(2, 200, 100, 20));
        Assert.Equal(2, router.ActiveCount);
        router.Up(Touch(1, 100, 100, 40));
        router.Up(Touch(2, 200, 100, 50));
        Assert.Equal(0, router.ActiveCount);
        router.Down(Pen(50, 50, 100));
        Assert.Equal(1, router.ActiveCount);
    }

    [Fact]
    public void APalmThatLandsFirstNeitherInksNorScrollsOnceThePenLands()
    {
        var router = new PointerRouter { FingersDraw = false };
        var events = All(router.Down(Touch(1, 300, 300, 0)), router.Move(Touch(1, 304, 302, 10)));
        events.AddRange(router.Down(Pen(100, 100, 30)));
        events.AddRange(router.Move(Touch(1, 360, 340, 40)));
        events.AddRange(router.Move(Pen(140, 100, 50)));
        events.AddRange(router.Up(Touch(1, 360, 340, 60)));
        Assert.DoesNotContain(events, e => e.Kind is RouteKind.Navigate or RouteKind.Tap);
        Assert.Equal(7, router.ToolPointer);
    }

    [Fact]
    public void AFingerStrokeIsDroppedWhenThePenLands()
    {
        var router = new PointerRouter { FingersDraw = true };
        var events = All(router.Down(Touch(1, 300, 300, 0)), router.Move(Touch(1, 360, 300, 300)), router.Down(Pen(100, 100, 400)));
        Assert.Equal([RouteKind.ToolDown, RouteKind.ToolMove, RouteKind.ToolCancel, RouteKind.ToolDown], events.Select(e => e.Kind));
        Assert.Equal(PointerKind.Pen, events[^1].Sample.Kind);
        // The finger rests from then on.
        Assert.Empty(router.Move(Touch(1, 380, 300, 410)));
    }

    [Fact]
    public void TouchesJustAfterThePenLiftsAreTheHandThatHeldIt()
    {
        var router = new PointerRouter();
        All(router.Down(Pen(100, 100, 0)), router.Up(Pen(110, 100, 100)));
        router.Down(Touch(1, 300, 300, 100 + PointerRouter.PalmAfterPenMs - 50));
        Assert.True(router.IsIgnored(1));
        router.Up(Touch(1, 300, 300, 600));
        router.Down(Touch(2, 300, 300, 1000));
        Assert.False(router.IsIgnored(2));
        Assert.Equal(1, router.NavigatingFingers);
    }

    [Fact]
    public void ARestingFingerDoesNotScrollUntilItMovesPastTheSlop()
    {
        var router = new PointerRouter();
        var events = All(router.Down(Touch(1, 300, 300, 0)), router.Move(Touch(1, 305, 297, 20)), router.Move(Touch(1, 298, 306, 40)));
        Assert.DoesNotContain(events, e => e.Kind == RouteKind.Navigate);
        events = All(router.Move(Touch(1, 330, 300, 60)), router.Move(Touch(1, 360, 300, 80)));
        RouteEvent pan = Assert.Single(events, e => e.Kind == RouteKind.Navigate);
        // It pans from where it passed the slop: no jump by the slop's width.
        Assert.Equal(30, pan.PanX, 3);
    }

    // Taps ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void FingersTappedTogetherAreAnUndoOrRedo(int fingers)
    {
        var router = new PointerRouter();
        var events = new List<RouteEvent>();
        for (int i = 0; i < fingers; i++) events.AddRange(router.Down(Touch(i, 300 + i * 60, 300, i * 30)));
        for (int i = 0; i < fingers; i++) events.AddRange(router.Move(Touch(i, 302 + i * 60, 301, 100)));
        for (int i = 0; i < fingers; i++) events.AddRange(router.Up(Touch(i, 302 + i * 60, 301, 180 + i * 20)));
        RouteEvent tap = Assert.Single(events, e => e.Kind == RouteKind.Tap);
        Assert.Equal(fingers, tap.Fingers);
        Assert.DoesNotContain(events, e => e.Kind is RouteKind.Navigate or RouteKind.ToolDown);
    }

    [Fact]
    public void AOneFingerTapSaysWhereItLanded()
    {
        // Fingers only move the page (a pen has been used), yet a quick still tap is a tap there: it fills a form's
        // field or puts down a note. A held finger, or one that moved, isn't one.
        var router = new PointerRouter { FingersDraw = false };
        var events = All(router.Down(Touch(1, 120, 340, 0)), router.Move(Touch(1, 121, 341, 40)), router.Up(Touch(1, 121, 341, 120)));
        RouteEvent tap = Assert.Single(events, e => e.Kind == RouteKind.Tap);
        Assert.Equal(1, tap.Fingers);
        Assert.Equal(120, tap.CentreX);
        Assert.Equal(340, tap.CentreY);
        Assert.DoesNotContain(All(router.Down(Touch(2, 120, 340, 1000)), router.Up(Touch(2, 120, 340, 1600))), e => e.Kind == RouteKind.Tap);
        Assert.DoesNotContain(All(router.Down(Touch(3, 120, 340, 2000)), router.Move(Touch(3, 180, 340, 2050)), router.Up(Touch(3, 180, 340, 2100))), e => e.Kind == RouteKind.Tap);
    }

    [Fact]
    public void ASlowOrMovedTwoFingerTouchIsNoTap()
    {
        var router = new PointerRouter();
        var slow = All(router.Down(Touch(1, 300, 300, 0)), router.Down(Touch(2, 360, 300, 20)), router.Up(Touch(1, 300, 300, 600)), router.Up(Touch(2, 360, 300, 610)));
        Assert.DoesNotContain(slow, e => e.Kind == RouteKind.Tap);
        var moved = All(router.Down(Touch(1, 300, 300, 1000)), router.Down(Touch(2, 360, 300, 1020)), router.Move(Touch(1, 340, 300, 1080)),
            router.Up(Touch(1, 340, 300, 1100)), router.Up(Touch(2, 360, 300, 1110)));
        Assert.DoesNotContain(moved, e => e.Kind == RouteKind.Tap);
    }

    [Fact]
    public void WithFingersDrawingASecondFingerStraightAfterTurnsTheStrokeIntoATap()
    {
        var router = new PointerRouter { FingersDraw = true };
        var events = All(router.Down(Touch(1, 300, 300, 0)), router.Move(Touch(1, 302, 300, 30)), router.Down(Touch(2, 360, 300, 60)),
            router.Up(Touch(1, 302, 300, 150)), router.Up(Touch(2, 360, 300, 160)));
        Assert.Equal([RouteKind.ToolDown, RouteKind.ToolMove, RouteKind.ToolCancel, RouteKind.Tap], events.Select(e => e.Kind));
        Assert.Equal(2, events[^1].Fingers);
    }

    [Fact]
    public void WithFingersDrawingASecondFingerLaterIsAPalm()
    {
        var router = new PointerRouter { FingersDraw = true };
        var events = All(router.Down(Touch(1, 300, 300, 0)), router.Move(Touch(1, 400, 300, 300)), router.Down(Touch(2, 360, 400, 320)),
            router.Move(Touch(2, 380, 420, 330)), router.Move(Touch(1, 420, 300, 340)));
        Assert.DoesNotContain(events, e => e.Kind is RouteKind.ToolCancel or RouteKind.Navigate);
        Assert.Equal(1, router.ToolPointer);
    }

    // Pinch and pan --------------------------------------------------------------------------------------

    [Fact]
    public void APinchZoomsAboutItsCentreWithAnyNumberOfFingersAndNoJumps()
    {
        var router = new PointerRouter();
        var events = All(router.Down(Touch(1, 200, 300, 0)), router.Down(Touch(2, 400, 300, 10)), router.Down(Touch(3, 300, 200, 20)));
        double scale = 1;
        for (int k = 1; k <= 10; k++)
        {
            double s = 1 + k * 0.05;
            events.AddRange(router.Move(Touch(1, 300 - 100 * s, 300, 30 + k * 10)));
            events.AddRange(router.Move(Touch(2, 300 + 100 * s, 300, 30 + k * 10)));
            events.AddRange(router.Move(Touch(3, 300, 300 - 100 * s, 30 + k * 10)));
        }
        foreach (RouteEvent e in events.Where(e => e.Kind == RouteKind.Navigate)) scale *= e.Scale;
        // Three fingers spread by half as much again: the view zooms by about that much (less the spread before
        // the fingers passed the slop, which a pinch never moves for).
        Assert.InRange(scale, 1.25, 1.55);
        // A finger lifted mid-pinch: the next move doesn't jump.
        events = All(router.Up(Touch(3, 300, 150, 200)), router.Move(Touch(1, 149, 300, 210)));
        RouteEvent next = Assert.Single(events, e => e.Kind == RouteKind.Navigate);
        Assert.InRange(Math.Abs(next.PanX), 0, 1);
        Assert.InRange(next.Scale, 0.99, 1.01);
    }

    [Fact]
    public void AFlickEndsWithItsSpeedAndAStoppedPanWithNone()
    {
        var router = new PointerRouter();
        var events = All(router.Down(Touch(1, 300, 600, 0)));
        for (int k = 1; k <= 10; k++) events.AddRange(router.Move(Touch(1, 300, 600 - k * 30, k * 8)));
        events.AddRange(router.Up(Touch(1, 300, 300, 84)));
        RouteEvent end = Assert.Single(events, e => e.Kind == RouteKind.NavigateEnd);
        Assert.True(end.SpeedY < -2000, $"speed {end.SpeedY}");
        events = All(router.Down(Touch(2, 300, 600, 1000)), router.Move(Touch(2, 300, 500, 1100)), router.Up(Touch(2, 300, 500, 1300)));
        Assert.Equal(0, Assert.Single(events, e => e.Kind == RouteKind.NavigateEnd).SpeedY);
    }

    [Fact]
    public void TheHandToolMovesTheViewWithThePenToo()
    {
        var router = new PointerRouter { AllNavigate = true };
        var events = All(router.Down(Pen(100, 100, 0)), router.Move(Pen(100, 150, 20)), router.Move(Pen(100, 200, 40)));
        Assert.DoesNotContain(events, e => e.Kind == RouteKind.ToolDown);
        Assert.Contains(events, e => e.Kind == RouteKind.Navigate);
    }

    // Strokes ----------------------------------------------------------------------------------------------

    static StrokeBuilder Write(IEnumerable<(double X, double Y, double T, float P)> samples, InkFeel? feel = null, bool pressure = true)
    {
        var builder = new StrokeBuilder(feel ?? InkFeel.For(PenKind.Pen), pressure);
        bool first = true;
        foreach (var (x, y, t, p) in samples)
        {
            if (first) builder.Begin(x, y, p, t);
            else builder.Add(x, y, p, t);
            first = false;
        }
        builder.End();
        return builder;
    }

    [Fact]
    public void JitterIsSteadiedOutOfASlowLine()
    {
        var random = new Random(4);
        var samples = Enumerable.Range(0, 240).Select(i => (100 + i * 0.8, 200 + (random.NextDouble() - 0.5) * 3, i * 4.0, 0.5f)).ToList();
        StrokeBuilder b = Write(samples);
        double raw = Math.Sqrt(samples.Average(s => (s.Item2 - 200) * (s.Item2 - 200)));
        // Away from the ends (which are where the pen landed and lifted, as they were).
        List<InkPoint> middle = [.. b.Curve.Where(p => p.X is > 120 and < 270)];
        double steadied = Math.Sqrt(middle.Average(p => (p.Y - 200) * (p.Y - 200)));
        // A quarter or more of the jitter goes. (Asked for 40 % at first, but filtering that hard left the line two
        // DIPs behind the pen, joined to it by a straight piece that swung round on turns; keeping up comes first.)
        Assert.True(steadied < raw * 0.75, $"{steadied} vs {raw}");
    }

    [Fact]
    public void FastWritingIsNotDraggedBehindThePen()
    {
        // 2000 DIPs a second along a line, sampled at 240 Hz: the steadied line keeps within a few DIPs of the pen.
        var samples = Enumerable.Range(0, 60).Select(i => (100 + i * 8.33, 300.0, i * 4.1667, 0.5f)).ToList();
        var builder = new StrokeBuilder(InkFeel.For(PenKind.Pen), pressure: true);
        builder.Begin(100, 300, 0.5f, 0);
        foreach (var s in samples.Skip(1)) builder.Add(s.Item1, s.Item2, s.Item4, s.Item3);
        double lag = samples[^1].Item1 - builder.Points[^1].X;
        Assert.InRange(lag, 0, 8);
    }

    [Fact]
    public void SamplingRateDoesNotChangeTheLine()
    {
        // The same circle at 60 Hz and 240 Hz comes out the same shape: round, not a polygon.
        StrokeBuilder Circle(int hz)
        {
            int n = hz;
            return Write(Enumerable.Range(0, n + 1).Select(i =>
            {
                double a = 2 * Math.PI * i / n;
                return (300 + 80 * Math.Cos(a), 300 + 80 * Math.Sin(a), i * 1000.0 / hz, 0.5f);
            }));
        }
        foreach (int hz in new[] { 60, 240 })
        {
            StrokeBuilder b = Circle(hz);
            foreach (InkPoint p in b.Curve.Skip(4).SkipLast(4))
                Assert.InRange(Math.Sqrt((p.X - 300) * (p.X - 300) + (p.Y - 300) * (p.Y - 300)), 76, 82);
            // Its pieces are short enough that no corner shows.
            for (int i = 1; i < b.Curve.Count; i++) Assert.True(b.Curve[i].DistanceTo(b.Curve[i - 1]) < 9, $"{hz} Hz piece {i}");
        }
    }

    [Fact]
    public void ACornerStaysACorner()
    {
        // A "V": down then up, sharp at the bottom. The curve doesn't overshoot past the corner or round it off.
        var samples = new List<(double, double, double, float)>();
        for (int i = 0; i <= 30; i++) samples.Add((100 + i * 2, 100 + i * 4, i * 4.0, 0.5f));
        for (int i = 1; i <= 30; i++) samples.Add((160 + i * 2, 220 - i * 4, 120 + i * 4.0, 0.5f));
        StrokeBuilder b = Write(samples);
        double bottom = b.Curve.Max(p => p.Y);
        Assert.InRange(bottom, 210, 222);
    }

    [Fact]
    public void TheCurveOnlyGrowsWhileWriting()
    {
        var builder = new StrokeBuilder(InkFeel.For(PenKind.Pen), pressure: true);
        builder.Begin(0, 0, 0.5f, 0);
        var seen = new List<InkPoint>();
        for (int i = 1; i < 100; i++)
        {
            builder.Add(i * 3, Math.Sin(i / 5.0) * 40, 0.5f, i * 8);
            for (int k = 0; k < seen.Count; k++) Assert.Equal(seen[k], builder.Curve[k]);
            seen = [.. builder.Curve];
        }
    }

    [Fact]
    public void TheStabiliserIgnoresAWobbleAndCatchesUpOnLift()
    {
        InkFeel feel = InkFeel.For(PenKind.Pen) with { Stabiliser = 8 };
        var builder = new StrokeBuilder(feel, pressure: false);
        builder.Begin(100, 100, 0, 0);
        // Small wobbles inside the string draw nothing.
        for (int i = 1; i < 30; i++) builder.Add(100 + Math.Sin(i) * 3, 100 + Math.Cos(i) * 3, 0, i * 8);
        Assert.Single(builder.Points);
        for (int i = 1; i <= 40; i++) builder.Add(100 + i * 5, 100, 0, 240 + i * 8);
        // While moving the line trails the pen by about the string's length.
        Assert.InRange(300 - builder.Points[^1].X, 6, 14);
        builder.End();
        Assert.Equal(300, builder.Curve[^1].X, 1);
    }

    [Fact]
    public void PredictionLeadsAlongTheMotionAndNotWhenStill()
    {
        // Built-in pens don't predict (InkFeel.Prediction); one that does leads along the motion.
        var builder = new StrokeBuilder(InkFeel.For(PenKind.Pen) with { PredictMs = 12 }, pressure: true);
        builder.Begin(100, 100, 0.5f, 0);
        for (int i = 1; i <= 20; i++) builder.Add(100 + i * 4, 100, 0.5f, i * 4);
        InkPoint ahead = Assert.NotNull(builder.Predict());
        Assert.True(ahead.X > 180 && ahead.X <= 180 + StrokeBuilder.MaxPrediction, $"{ahead.X}");
        Assert.Equal(100, ahead.Y, 3);
        for (int i = 21; i <= 40; i++) builder.Add(180, 100, 0.5f, i * 4);
        Assert.Null(builder.Predict());
        // Prediction is drawn, never kept.
        builder.End();
        Assert.True(builder.Curve.Max(p => p.X) <= 180.01);
    }

    [Fact]
    public void PressureFollowsThePensCurveAndDevicesWithoutPressureWriteAtTheWidth()
    {
        PressureCurve pen = InkFeel.For(PenKind.Pen).Pressure;
        Assert.Equal(1, pen.Map(0.5f), 3);
        Assert.Equal(pen.Low, pen.Map(0), 3);
        Assert.Equal(pen.High, pen.Map(1), 3);
        Assert.True(pen.Map(0.25f) < pen.Map(0.5f) && pen.Map(0.5f) < pen.Map(0.75f));
        Assert.True(InkFeel.For(PenKind.Highlighter).Pressure.Ignores);
        // A pen that doesn't answer speed or taper (those are tried below).
        InkFeel still = InkFeel.For(PenKind.Pen) with { Dynamics = default };
        StrokeBuilder mouse = Write(Enumerable.Range(0, 20).Select(i => (i * 5.0, 0.0, i * 8.0, 0.5f)), still, pressure: false);
        Assert.False(mouse.HasPressure);
        Assert.False(mouse.HasWidths);
        Assert.All(mouse.Curve, p => Assert.Equal(1, p.Pressure));
        // A highlighter ignores even a pen's pressure.
        Assert.False(new StrokeBuilder(InkFeel.For(PenKind.Highlighter), pressure: true).HasPressure);
    }

    [Fact]
    public void PressureIsSmoothedSoTheWidthDoesNotFlicker()
    {
        var samples = Enumerable.Range(0, 100).Select(i => (i * 3.0, 0.0, i * 4.0, i % 2 == 0 ? 0.3f : 0.7f)).ToList();
        StrokeBuilder b = Write(samples, InkFeel.For(PenKind.Pen) with { Dynamics = default });
        float spread = b.Curve.Skip(10).Max(p => p.Pressure) - b.Curve.Skip(10).Min(p => p.Pressure);
        float raw = InkFeel.For(PenKind.Pen).Pressure.Map(0.7f) - InkFeel.For(PenKind.Pen).Pressure.Map(0.3f);
        Assert.True(spread < raw * 0.6, $"{spread} vs {raw}");
    }

    // Speed and taper (phase 9l) -------------------------------------------------------------------------------

    /// <summary>A straight line along x at a steady speed (DIPs a millisecond), reported <paramref name="hz"/> times a second.</summary>
    static List<(double X, double Y, double T, float P)> Line(double length, double speed, double hz, float pressure = 0.5f)
    {
        double ms = length / speed, step = 1000 / hz;
        int count = (int)Math.Ceiling(ms / step);
        return [.. Enumerable.Range(0, count + 1).Select(i => (Math.Min(length, i * step * speed), 0.0, i * step, pressure))];
    }

    /// <summary>The mean width share of the curve's middle, away from both tapers.</summary>
    static double Middle(StrokeBuilder b, double length) => b.Curve.Where(p => p.X > length * 0.4 && p.X < length * 0.6).Average(p => p.Pressure);

    [Fact]
    public void WithoutPressureALineIsThinnerFastAndFullerSlow()
    {
        StrokeBuilder slow = Write(Line(300, 0.1, 120), pressure: false), fast = Write(Line(300, 2, 120), pressure: false);
        Assert.True(slow.HasWidths && !slow.HasPressure);
        double dynamics = InkFeel.For(PenKind.Pen).Dynamics.Speed;
        Assert.Equal(1 + 0.2 * dynamics, Middle(slow, 300), 2);
        Assert.Equal(1 - 0.6 * dynamics, Middle(fast, 300), 2);
    }

    [Fact]
    public void SpeedIsMeasuredOverTimeSoAMouseAndAFastPenMatch()
    {
        // The same hand speed reported at 60 and 240 Hz, and with reports bunched two to an event.
        StrokeBuilder at60 = Write(Line(300, 0.8, 60), pressure: false), at240 = Write(Line(300, 0.8, 240), pressure: false);
        var bunched = Line(300, 0.8, 240).Select((s, i) => (s.X, s.Y, s.T - (i % 2) * (1000 / 240.0), s.P));
        StrokeBuilder paired = Write(bunched, pressure: false);
        Assert.Equal(Middle(at60, 300), Middle(at240, 300), 2);
        Assert.Equal(Middle(at240, 300), Middle(paired, 300), 2);
    }

    [Fact]
    public void AStrokeComesToAPointAtItsStartAsItIsWrittenAndAtItsEndWhenThePenLifts()
    {
        InkDynamics d = InkFeel.For(PenKind.Pen).Dynamics;
        var builder = new StrokeBuilder(InkFeel.For(PenKind.Pen), pressure: false);
        var samples = Line(200, 0.5, 120);
        builder.Begin(samples[0].X, 0, 0.5f, samples[0].T);
        foreach (var (x, _, t, p) in samples.Skip(1)) builder.Add(x, 0, p, t);
        // While writing: the start is at its tip (the hand still, so the speed's share is the slow one); past the
        // taper the line is at full width; the end isn't tapered yet.
        Assert.Equal(d.Tip * d.SpeedShare(0, false), builder.Curve[0].Pressure, 2);
        double full = builder.Curve.Where(p => p.X is > 90 and < 110).Average(p => p.Pressure);
        Assert.True(builder.Curve.First(p => p.X > builder.StartTaper + 2).Pressure > full * 0.9, "the start's taper is over");
        float before = builder.Curve[^1].Pressure;
        int count = builder.Curve.Count;
        builder.End();
        // On lifting: the end comes to its tip, and only points within the end's taper changed.
        Assert.True(builder.Curve[^1].Pressure < before * 0.5f, $"{builder.Curve[^1].Pressure} vs {before}");
        Assert.InRange(builder.TaperedFrom, 1, count - 1);
        Assert.True(builder.Curve[builder.TaperedFrom].X > 200 - builder.EndTaper - 2, $"{builder.Curve[builder.TaperedFrom].X}");
    }

    [Fact]
    public void AShortStrokeKeepsABodyAndADotDoesNotTaperAway()
    {
        StrokeBuilder dash = Write(Line(9, 0.2, 120), pressure: false);
        Assert.True(dash.Curve.Max(p => p.Pressure) > 0.6f, $"{dash.Curve.Max(p => p.Pressure)}");
        var tap = new StrokeBuilder(InkFeel.For(PenKind.Pen), pressure: false);
        tap.Begin(50, 50, 0.5f, 0);
        tap.End();
        Assert.True(tap.Curve[0].Pressure > 1, $"{tap.Curve[0].Pressure}");
    }

    [Fact]
    public void WithAStylusSpeedCountsForLessAndPensWithoutDynamicsStayEven()
    {
        StrokeBuilder pen = Write(Line(300, 2, 240));
        double speed = InkFeel.For(PenKind.Pen).Dynamics.Speed;
        Assert.Equal(1 - 0.6 * speed * InkDynamics.WithPressure, Middle(pen, 300), 2);
        Assert.False(Write(Line(300, 2, 120), InkFeel.For(PenKind.Highlighter), pressure: false).HasWidths);
        Assert.False(Write(Line(300, 2, 120), InkFeel.For(PenKind.Calligraphy), pressure: false).HasWidths);
    }

    // Widths ------------------------------------------------------------------------------------------------

    [Fact]
    public void WidthsGrowWithThePageSoABigPageIsNotHairline()
    {
        Assert.Equal(1, InkWidths.Scale(595, 842));
        Assert.Equal(1, InkWidths.Scale(612, 792));
        Assert.Equal(1, InkWidths.Scale(842, 595));
        // A broadsheet page: about 2.9 times as wide, so its ink is too.
        Assert.InRange(InkWidths.Scale(1700, 2800), 2.8f, 2.9f);
        Assert.Equal(InkWidths.Largest, InkWidths.Scale(20000, 30000));
        Assert.Equal(0.5f, InkWidths.Scale(298, 420), 2);
    }

    // Drawing the live stroke ---------------------------------------------------------------------------------

    static PageObject InkItem(PenKind pen, float opacity = 1) =>
        new() { Kind = MarkKind.Ink, Pen = pen, StrokeWidth = 3, StrokeColor = unchecked((int)0xFF101010), Opacity = opacity };

    [Fact]
    public void WetInkKeepsFinishedChunksAndDrawsOnlyTheRest()
    {
        var wet = new WetInk(InkItem(PenKind.Pen));
        Assert.True(wet.Chunked);
        var points = new List<PointF>();
        var pressures = new List<float>();
        var bounds = new SKRect(0, 0, 1000, 1000);
        SKPicture? first = null;
        for (int i = 0; i < 200; i++)
        {
            points.Add(new PointF(10 + i * 2, 100 + MathF.Sin(i / 6f) * 30));
            pressures.Add(1);
            using SKPicture frame = wet.Record(points, pressures, [], [], bounds);
            if (wet.Chunks.Count > 0) first ??= wet.Chunks[0];
        }
        Assert.Equal((200 - 1) / WetInk.ChunkPoints, wet.Chunks.Count);
        Assert.Same(first, wet.Chunks[0]);
        wet.Dispose();
    }

    [Fact]
    public void WetInkLooksLikeTheFinishedStroke()
    {
        foreach (var (pen, opacity) in new[] { (PenKind.Pen, 1f), (PenKind.Highlighter, 1f), (PenKind.Pen, 0.5f), (PenKind.Pencil, 1f), (PenKind.Crayon, 1f), (PenKind.Brush, 1f) })
        {
            PageObject item = InkItem(pen, opacity);
            var points = Enumerable.Range(0, 150).Select(i => new PointF(20 + i * 1.5f, 60 + MathF.Sin(i / 9f) * 30)).ToList();
            item.Strokes = [points];
            item.FitToStrokes();
            using var wet = new WetInk(item);
            using SKPicture live = wet.Record(points, null, [], null, new SKRect(0, 0, 300, 120));
            using SKBitmap a = Paint(canvas => canvas.DrawPicture(live));
            using SKBitmap b = Paint(canvas => Sheaf.Shared.Drawing.PageDrawing.DrawObject(canvas, item));
            int differ = 0;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                    if (Math.Abs(a.GetPixel(x, y).Red - b.GetPixel(x, y).Red) > 40) differ++;
            // The page draws a brush's pieces of nearly the same width as one run at one width (PageDrawing's Joined),
            // so its edge may be a pixel off from the live stroke along the way; nothing else may differ.
            int allowed = pen == PenKind.Brush ? 200 : 60;
            Assert.True(differ < allowed, $"{pen} at {opacity}: {differ} pixels differ");
        }
    }

    static SKBitmap Paint(Action<SKCanvas> draw)
    {
        var bitmap = new SKBitmap(300, 120);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        draw(canvas);
        return bitmap;
    }
}
