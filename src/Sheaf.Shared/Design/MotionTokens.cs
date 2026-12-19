namespace Sheaf.Shared.Design;

/// <summary>How a spring moves: seconds for one swing, and damping (1 settles with no overshoot).</summary>
public readonly record struct SpringSpec(double Response, double Damping)
{
    public Spring Make(double value = 0) => new(Response, Damping) { Value = value, Target = value };

    /// <summary>How far past its target this spring swings once, as a share of the distance (0 when damping is 1 or more).</summary>
    public double Overshoot => Damping >= 1 ? 0 : Math.Exp(-Math.PI * Damping / Math.Sqrt(1 - Damping * Damping));
}

/// <summary>
/// Sheaf 2.0's motion: calm and physical, never cartoon-bouncy. Everything that moves is a spring, so it can be caught
/// and turned round mid-way and carries on with the speed it had. With reduced motion on, things go straight to where
/// they end and only fade, over <see cref="ReducedFade"/>.
/// </summary>
public static class MotionTokens
{
    /// <summary>Sheets, panels, drawers: things the finger throws to a stop.</summary>
    public static readonly SpringSpec Settle = new(0.42, 0.9);
    /// <summary>Toggles, selection, small things that answer a tap.</summary>
    public static readonly SpringSpec Snappy = new(0.28, 1);
    /// <summary>Big moves: a notebook opening into the editor, a page turning.</summary>
    public static readonly SpringSpec Glide = new(0.5, 0.95);
    /// <summary>A slider's fill trailing the finger: a little resistance.</summary>
    public static readonly SpringSpec Follow = new(0.2, 1);
    /// <summary>Something held down swelling, and letting go.</summary>
    public static readonly SpringSpec Press = new(0.3, 0.9);
    /// <summary>A control stretched past its end, springing back.</summary>
    public static readonly SpringSpec Stretch = new(0.38, 0.86);
    /// <summary>A thrown list or strip reaching its end and settling there.</summary>
    public static readonly SpringSpec Edge = new(0.4, 1);

    public static IReadOnlyList<SpringSpec> All => [Settle, Snappy, Glide, Follow, Press, Stretch, Edge];

    /// <summary>
    /// A held pill let go (the strip's choice, dragged): it lands on its option with one small swing past and back, as
    /// Apple's sliding selections do (Umer asked for that give, 2026-12-12). The one spring that swings visibly, about
    /// 5 %, so it isn't in <see cref="All"/>.
    /// </summary>
    public static readonly SpringSpec Release = new(0.42, 0.68);

    public static readonly TimeSpan ReducedFade = TimeSpan.FromMilliseconds(150);

    /// <summary>A thrown strip loses about 63 % of its speed in this many seconds.</summary>
    public const double GlideTimeConstant = 0.36;

    /// <summary>How far ahead a throw is projected to choose where a sheet stops.</summary>
    public const double ThrowProjection = 0.2;

    /// <summary>How a press swells (a share of its size) and how far past an end a control may stretch.</summary>
    public const double PressSwell = 0.14, MostStretch = 0.35;

    /// <summary>Longest step taken for one frame, so a stall never sends things flying.</summary>
    public const double LongestFrame = 0.05;
}
