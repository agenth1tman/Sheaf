using System.Drawing;
using Sheaf.Shared;
using Sheaf.Shared.Design;

namespace Sheaf.Core.Tests;

public class DesignSystemTests
{
    public static TheoryData<ThemeMode> Modes => [ThemeMode.Light, ThemeMode.Dark];

    [Theory]
    [MemberData(nameof(Modes))]
    public void TextIsReadableOnEverySurface(ThemeMode mode)
    {
        Palette p = Atelier.PaletteFor(mode);
        AtelierExtras x = Atelier.ExtrasFor(mode);
        foreach (Color surface in new[] { p.Chrome, p.Panel, p.Raised, Contrast.Over(x.Glass, x.Behind(p.Canvas)) })
        {
            Assert.True(Contrast.Ratio(p.Text, surface) >= 7, $"text on {surface}");
            Assert.True(Contrast.Ratio(p.Text2, surface) >= 4.5, $"secondary text on {surface}");
            Assert.True(Contrast.Ratio(p.Text3, surface) >= 3, $"hints on {surface}");
        }
        // The dock's icons (secondary text colour) on glass over white paper, where the frosted bars mostly float (the
        // dark glass darkens what is behind it first).
        Color overPaper = Contrast.Over(x.Glass, x.Behind(Color.White));
        Assert.True(Contrast.Ratio(p.Text, overPaper) >= 4.5, $"text on glass over paper {overPaper}");
        Assert.True(Contrast.Ratio(p.Text2, overPaper) >= 3, $"icons on glass over paper {overPaper}");
        Assert.True(Contrast.Ratio(x.OnAccent, p.Accent) >= 4.5);
        Assert.True(Contrast.Ratio(x.OnAccent, p.AccentPressed) >= 4.5);
        Assert.True(Contrast.Ratio(p.AccentText, p.Chrome) >= 4.5);
        Assert.True(Contrast.Ratio(p.DangerText, p.Panel) >= 4.5);
        // The accent is also a fill people must see against the walls, like a toggle that is on.
        Assert.True(Contrast.Ratio(p.Accent, p.Chrome) >= 3);
    }

    [Fact]
    public void ContrastMatchesKnownValues()
    {
        Assert.Equal(21, Contrast.Ratio(Color.Black, Color.White), 1);
        Assert.Equal(1, Contrast.Ratio(Color.Red, Color.Red), 3);
        // #767676 on white is the classic just-passing grey.
        Assert.Equal(4.54, Contrast.Ratio(Color.FromArgb(0x76, 0x76, 0x76), Color.White), 2);
    }

    [Fact]
    public void FadingFromClearNeverFlashesLighterOrDarker()
    {
        Color clear = Color.FromArgb(0, 255, 255, 255), hover = Atelier.Dark.Hover, wall = Atelier.Dark.Chrome;
        int Seen(Color c) => Contrast.Over(c, wall).R;
        int previous = Seen(clear);
        for (int step = 1; step <= 20; step++)
        {
            Color mixed = ColourMix.Between(clear, hover, step / 20.0);
            // The colour itself stays the hover grey; only its strength grows.
            Assert.Equal((hover.R, hover.G, hover.B), (mixed.R, mixed.G, mixed.B));
            int seen = Seen(mixed);
            Assert.InRange(seen, previous, Seen(hover));
            previous = seen;
        }
        // And back out again.
        Assert.Equal(0, ColourMix.Between(hover, clear, 1).A);
        Assert.Equal(hover.R, ColourMix.Between(hover, clear, 0.5).R);
        // Two solid colours mix plainly.
        Assert.Equal(Color.FromArgb(255, 100, 100, 100), ColourMix.Between(Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 200, 200, 200), 0.5));
    }

    [Fact]
    public void InnerCornersFollowOuterOnes()
    {
        Assert.Equal(12, Atelier.Concentric(Atelier.RadiusPanel, 16));
        Assert.Equal(9, Atelier.Concentric(12, 3));
        // A corner with more padding than radius keeps a little roundness.
        Assert.Equal(4, Atelier.Concentric(8, 20));
    }

    [Fact]
    public void ContinuousCornersAreSquarerThanCirclesAndStayInside()
    {
        var outline = ContinuousCorners.Outline(10, 20, 200, 100, 30);
        Assert.All(outline, point =>
        {
            Assert.InRange(point.X, 10 - 1e-9, 210 + 1e-9);
            Assert.InRange(point.Y, 20 - 1e-9, 120 + 1e-9);
        });
        Assert.Contains(outline, point => Math.Abs(point.X - 10) < 1e-9 && point.Y > 40 && point.Y < 100);
        // Halfway round the top-right corner, a continuous corner reaches further out than a circle's.
        (double cx, double cy) = (180, 50);
        double Reach(List<(double X, double Y)> points) => points.Where(p => p.X > cx && p.Y < cy).Max(p => (p.X - cx) * (cy - p.Y));
        Assert.True(Reach(outline) > Reach(ContinuousCorners.Outline(10, 20, 200, 100, 30, exponent: 2)));
    }

    [Fact]
    public void ContinuousCornersWithExponentTwoAreCircles()
    {
        foreach ((double x, double y) in ContinuousCorners.Outline(0, 0, 100, 100, 20, exponent: 2).Where(p => p.X > 80 && p.Y < 20))
            Assert.Equal(20, Math.Sqrt((x - 80) * (x - 80) + (y - 20) * (y - 20)), 6);
    }

    [Fact]
    public void ARadiusLargerThanTheShapeMakesACapsule()
    {
        var outline = ContinuousCorners.Outline(0, 0, 120, 28, 999);
        Assert.Equal(0, outline.Min(p => p.X), 6);
        Assert.Equal(120, outline.Max(p => p.X), 6);
        Assert.Equal(28, outline.Max(p => p.Y), 6);
        Assert.Equal(4, ContinuousCorners.Outline(0, 0, 50, 50, 0).Count);
    }

    [Fact]
    public void ALetGoPillSwingsALittleNotLikeACartoon() =>
        Assert.InRange(MotionTokens.Release.Overshoot, 0.03, 0.08);

    [Fact]
    public void NoSpringBouncesVisibly()
    {
        foreach (SpringSpec spec in MotionTokens.All)
        {
            Assert.True(spec.Overshoot < 0.01, $"{spec} overshoots {spec.Overshoot:P1}");
            // Measured too: step it to rest and see how far past the target it went.
            Spring spring = spec.Make();
            spring.Target = 100;
            double furthest = 0;
            for (int frame = 0; frame < 240 && !spring.IsSettled(0.01); frame++)
            {
                spring.Step(1 / 120.0);
                furthest = Math.Max(furthest, spring.Value);
            }
            Assert.InRange(furthest, 99, 101);
            Assert.True(spring.IsSettled(0.01), $"{spec} still moving after two seconds");
        }
    }

    [Fact]
    public void ASpringRetargetedMidwayKeepsItsSpeed()
    {
        Spring spring = MotionTokens.Settle.Make();
        spring.Target = 100;
        for (int i = 0; i < 6; i++) spring.Step(1 / 120.0);
        double speed = spring.Velocity;
        spring.Target = -50;
        Assert.Equal(speed, spring.Velocity);
        spring.Step(1 / 120.0);
        // It turns round smoothly rather than jumping.
        Assert.True(spring.Velocity < speed && spring.Velocity > 0);
    }

    [Fact]
    public void SpringsMoveTheSameAtAnyFrameRate()
    {
        double At(double hz)
        {
            Spring spring = MotionTokens.Glide.Make();
            spring.Target = 1;
            for (int i = 0; i < Math.Round(0.25 * hz); i++) spring.Step(1 / hz);
            return spring.Value;
        }
        Assert.Equal(At(60), At(240), 3);
        Assert.Equal(At(120), At(144), 2);
    }

    [Fact]
    public void ThrowSpeedComesFromTheLastTenthOfASecond()
    {
        var tracker = new VelocityTracker();
        // Slow for half a second, then fast.
        for (int i = 0; i <= 50; i++) tracker.Add(i / 100.0, i);
        for (int i = 1; i <= 10; i++) tracker.Add(0.5 + i / 100.0, 50 + i * 20);
        Assert.Equal(2000, tracker.Speed(0.6), 0);
    }

    [Fact]
    public void AFingerThatStoppedThrowsNothing()
    {
        var tracker = new VelocityTracker();
        for (int i = 0; i <= 10; i++) tracker.Add(i / 100.0, i * 10);
        Assert.True(tracker.Speed(0.1) > 900);
        Assert.Equal(0, tracker.Speed(0.2));
        tracker.Clear();
        tracker.Add(0, 0);
        Assert.Equal(0, tracker.Speed(0));
    }

    [Fact]
    public void PullingPastAnEdgeStretchesLessAndLess()
    {
        Assert.Equal(0, Rubber.Band(0, 300));
        double previous = 0, previousGain = double.MaxValue;
        for (int over = 20; over <= 2000; over += 20)
        {
            double band = Rubber.Band(over, 300);
            Assert.True(band > previous && band < 300);
            Assert.True(band - previous < previousGain);
            previousGain = band - previous;
            previous = band;
        }
    }

    [Fact]
    public void AGlideComesToRestWhereItWasProjected()
    {
        var glide = new Glide(0, 1500);
        double rest = glide.Rest;
        for (int frame = 0; frame < 1000 && !glide.Stopped; frame++) glide.Step(1 / 165.0);
        // It stops once too slow to see, a few pixels short.
        Assert.InRange(glide.Position, rest - 3, rest);
        Assert.Equal(0.36 * 1500, rest, 6);
    }

    [Fact]
    public void AFlickGoesOnToTheNextStopAndASlowLetGoStays()
    {
        double[] stops = [330, 190, 40];
        Assert.Equal(190, Stops.Choose(stops, 180, 0));
        Assert.Equal(40, Stops.Choose(stops, 180, -1200));
        Assert.Equal(330, Stops.Choose(stops, 200, 900));
    }

    [Fact]
    public void CoversArePigmentsWithTitlesThatRead()
    {
        // Ten pigments, named and distinct, each opaque.
        Assert.Equal(10, Atelier.Covers.Count);
        Assert.Equal(Atelier.Covers.Count, Atelier.Covers.Select(c => c.Argb).Distinct().Count());
        Assert.All(Atelier.Covers, c => Assert.Equal(255, Color.FromArgb(c.Argb).A));
        Assert.Same(Atelier.Covers, LibraryShelf.Covers);
        // The title goes dark on a light board and white on a dark one, readable either way.
        foreach (var (name, argb) in Atelier.Covers)
        {
            Color board = Color.FromArgb(argb);
            Color ink = Atelier.IsLightCover(argb) ? Color.FromArgb(22, 20, 16) : Color.White;
            Assert.True(Contrast.Ratio(ink, board) >= 3, $"{name}: {Contrast.Ratio(ink, board):0.0}");
        }
        Assert.True(Atelier.IsLightCover(Atelier.Covers.First(c => c.Name == "Bone").Argb));
        Assert.False(Atelier.IsLightCover(Atelier.Covers.First(c => c.Name == "Lamp Black").Argb));
    }

    /// <summary>
    /// Every icon the screens ask for by name is one the design system has: a name it lacks draws nothing, and the
    /// button looks blank (Brush Studio's did, asking for "sliders").
    /// </summary>
    [Fact]
    public void EveryIconTheScreensAskForExists()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Sheaf.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var asked = new System.Text.RegularExpressions.Regex(@"Shape\s*=\s*""([a-z][a-z0-9-]*)""");
        var missing = new SortedSet<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src", "Sheaf.UI"), "*.*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".cs", StringComparison.Ordinal) && !file.EndsWith(".axaml", StringComparison.Ordinal)) continue;
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            foreach (System.Text.RegularExpressions.Match match in asked.Matches(File.ReadAllText(file)))
                if (!IconShapes.Paths.ContainsKey(match.Groups[1].Value)) missing.Add($"{match.Groups[1].Value} ({Path.GetFileName(file)})");
        }
        Assert.True(missing.Count == 0, "icons asked for but not in IconShapes: " + string.Join(", ", missing));
    }
}
