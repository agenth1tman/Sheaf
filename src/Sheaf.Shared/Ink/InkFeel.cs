using Sheaf.Core.Editing;

namespace Sheaf.Shared.Ink;

/// <summary>
/// How a pen turns the stylus's pressure into width: <see cref="Low"/> at the lightest touch, <see cref="High"/>
/// pressed hard, and <see cref="Normal"/> at an ordinary press (half the stylus's range), so the width chosen is the
/// width written. Devices without pressure (mouse, finger) write at <see cref="Normal"/>.
/// </summary>
public readonly record struct PressureCurve(float Low, float High, float Normal)
{
    /// <summary>A pen that ignores pressure (a highlighter).</summary>
    public static PressureCurve None => new(1, 1, 1);

    public bool Ignores => Low == High;

    /// <summary>The width share for a stylus pressure from 0 to 1.</summary>
    public float Map(float raw)
    {
        if (Ignores) return Normal;
        raw = Math.Clamp(raw, 0, 1);
        // A power curve through (0, Low), (0.5, Normal) and (1, High).
        double share = Math.Clamp((Normal - Low) / (High - Low), 0.01, 0.99);
        double gamma = Math.Log(share) / Math.Log(0.5);
        return (float)(Low + (High - Low) * Math.Pow(raw, gamma));
    }
}

/// <summary>
/// How a line comes alive without pressure, as GoodNotes' fountain pen and Procreate's speed dynamics do: thinner where
/// the hand moves fast and a little fuller where it slows and turns, coming to a point where it starts and ends. With a
/// stylus the speed counts for less, as pressure already gives the line its life.
/// </summary>
/// <param name="Speed">How much the width answers the hand's speed, 0 for not at all: at 1 a fast stroke is 40 % of the
/// width and a slow one 120 %.</param>
/// <param name="TaperStart">How far the start grows from its point to full width, in widths of the line (so a broad
/// brush tapers over a longer stretch than a fine pen); 0 for none.</param>
/// <param name="TaperEnd">How far the end narrows to its point, in widths of the line; 0 for none. Made when the pen lifts.</param>
/// <param name="Tip">The width share at the very start and end of a tapered stroke.</param>
public readonly record struct InkDynamics(double Speed, double TaperStart, double TaperEnd, float Tip)
{
    /// <summary>Whether this changes the width at all (so a mouse stroke stores widths).</summary>
    public bool Active => Speed > 0 || TaperStart > 0 || TaperEnd > 0;

    /// <summary>Below this speed (DIPs a millisecond) the hand is slow: the line is at its fullest.</summary>
    public const double Slow = 0.15;

    /// <summary>
    /// At this speed and above the hand is fast: the line is at its thinnest. (1.5 at first, but joined-up writing with
    /// a mouse runs about 0.5 to 1, so the setting hardly showed.)
    /// </summary>
    public const double Fast = 1.0;

    /// <summary>How much less speed counts when a stylus gives pressure.</summary>
    public const double WithPressure = 0.4;

    /// <summary>The width share for a speed in DIPs a millisecond.</summary>
    public float SpeedShare(double speed, bool pressure)
    {
        if (Speed <= 0) return 1;
        double t = Math.Clamp((speed - Slow) / (Fast - Slow), 0, 1);
        double eased = t * t * (3 - 2 * t);
        double amount = Speed * (pressure ? WithPressure : 1);
        return (float)(1 + amount * (0.2 - 0.8 * eased));
    }

    /// <summary>The width share of a taper <paramref name="distance"/> from its end over <paramref name="length"/>: it rises fast, then levels.</summary>
    public float Taper(double distance, double length)
    {
        if (length <= 0) return 1;
        double t = Math.Clamp(distance / length, 0, 1);
        return Tip + (1 - Tip) * (float)Math.Sin(t * Math.PI / 2);
    }
}

/// <summary>
/// How a pen feels in the hand: how much its line is steadied, how it takes pressure, and how far ahead the live line
/// is drawn. Writing pens are steadied only against jitter, so handwriting stays exactly as written; drawing brushes
/// trail the pen on a short string, as Procreate's StreamLine does.
/// </summary>
/// <param name="MinCutoff">The smoothing filter's cut-off when the pen is still (Hz): lower is steadier.</param>
/// <param name="Beta">How quickly the filter lets go as the pen speeds up: higher follows fast writing more closely.</param>
/// <param name="Stabiliser">The string the line trails on, in DIPs; 0 for none.</param>
/// <param name="PredictMs">How far ahead of the last report the live line is drawn; 0 (every built-in pen) for not at all.</param>
/// <param name="Dynamics">Width from the hand's speed, and tapered ends.</param>
public sealed record InkFeel(double MinCutoff, double Beta, double Stabiliser, PressureCurve Pressure, double PredictMs, InkDynamics Dynamics = default)
{
    /// <summary>
    /// The smoothing every pen and brush starts from (the filter's resting cut-off in Hz and how fast it lets go): the
    /// steadied line stays within about a DIP of the hand, so it never trails behind it. (1.5 and 0.05, and 1 and 0.03
    /// for brushes, at first: the line trailed 2 DIPs behind a pen and was joined to it by a straight piece that
    /// swung round on every turn.)
    /// </summary>
    public const double Cutoff = 2.5, Follow = 0.2;

    /// <summary>
    /// How far ahead the live line is drawn (ms). None: a guess ahead of a stylus was taken back a DIP or more on most
    /// frames and up to 7 at turns (measured from the frames of a written line), which is the jitter at the pen that
    /// Sheaf 1.2, drawing only what was reported, never had. Latency is kept down by drawing the moment input comes.
    /// </summary>
    public const double Prediction = 0;

    public static InkFeel For(PenKind pen) => pen switch
    {
        PenKind.Highlighter => new(Cutoff, Follow, 0, PressureCurve.None, Prediction),
        PenKind.Marker => new(Cutoff, Follow, 0, new(0.8f, 1.1f, 1), Prediction, new(0.15, 1, 1.5, 0.6f)),
        PenKind.Pencil => new(Cutoff, Follow, 0, new(0.45f, 1.2f, 1), Prediction),
        PenKind.Crayon => new(Cutoff, Follow, 0, new(0.6f, 1.2f, 1), Prediction),
        // The brush tapers itself as it is drawn (ShapeGeometry), so here it only answers speed.
        PenKind.Brush => new(Cutoff, Follow, 0, new(0.15f, 1.4f, 1), 0, new(0.7, 0, 0, 1)),
        PenKind.PaintBrush => new(Cutoff, Follow, 0, new(0.3f, 1.3f, 1), 0),
        PenKind.Watercolor => new(Cutoff, Follow, 0, new(0.5f, 1.3f, 1), 0),
        // The nib reads pressure itself: half is its ordinary press.
        PenKind.Calligraphy => new(Cutoff, Follow, 0, new(0.1f, 0.9f, 0.5f), 0),
        _ => new(Cutoff, Follow, 0, new(0.45f, 1.25f, 1), Prediction, new(0.35, 3, 5, 0.3f)),
    };
}
