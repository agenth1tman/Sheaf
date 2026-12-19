using Sheaf.Core.Editing;

namespace Sheaf.Shared.Ink;

/// <summary>What a kept pen in the pen case comes to: its brush, its three widths, how it feels, and the drawing it starts.</summary>
public static class KeptPens
{
    /// <summary>The pen's brush: the one it names, or the one standing for its kind (pens kept before there were brushes).</summary>
    public static BrushInfo BrushOf(PenPreset pen) => BrushSet.Find(pen.Brush) ?? BrushSet.ForKind(pen.Kind);

    /// <summary>The pen's three widths, thinnest first: its own, or made around the width it has.</summary>
    public static float[] WidthsOf(PenPreset pen) =>
        pen.Widths is { Length: 3 } widths ? widths : [Round(pen.Width * 0.6f), pen.Width, Round(pen.Width * 1.6f)];

    /// <summary>A width to the nearest quarter point, never below a quarter.</summary>
    static float Round(float width) => Math.Max(0.25f, MathF.Round(width * 4) / 4);

    /// <summary>
    /// Which of the three widths is in use. A pen kept before it had three is at its middle one (its own width), whatever
    /// pens.json says, as the file's reader fills a missing choice with 0.
    /// </summary>
    public static int ChoiceOf(PenPreset pen) => pen.Widths is { Length: 3 } ? Math.Clamp(pen.WidthChoice, 0, 2) : 1;

    /// <summary>Picks one of the three widths: it becomes the width in use.</summary>
    public static PenPreset WithWidthChoice(PenPreset pen, int choice)
    {
        float[] widths = WidthsOf(pen);
        choice = Math.Clamp(choice, 0, 2);
        return pen with { Widths = widths, WidthChoice = choice, Width = widths[choice] };
    }

    /// <summary>Sets the width in use, which is also kept as the chosen one of the three.</summary>
    public static PenPreset WithWidth(PenPreset pen, float width)
    {
        float[] widths = [.. WidthsOf(pen)];
        int choice = ChoiceOf(pen);
        widths[choice] = width;
        return pen with { Widths = widths, WidthChoice = choice, Width = width };
    }

    /// <summary>Puts a brush in the pen's place: its kind and usual width and opacity; the colour stays.</summary>
    public static PenPreset WithBrush(PenPreset pen, BrushInfo brush) =>
        new(brush.Kind, pen.Color, brush.Width, brush.Opacity) { Brush = brush.Id };

    /// <summary>The most a pen's line trails it to steady it, in DIPs (Brush Studio's Streamline at 100 %).</summary>
    public const double MostStreamline = 12;

    /// <summary>How the pen feels: its brush's feel with the pen's own speed, taper, pressure and streamline, where set.</summary>
    public static InkFeel FeelOf(PenPreset pen)
    {
        InkFeel feel = BrushOf(pen).Feel;
        InkDynamics d = feel.Dynamics;
        if (pen.Speed is { } speed) d = d with { Speed = Math.Clamp(speed, 0, 1) };
        if (pen.Taper is { } taper)
        {
            // A brush without its own taper gets a writing pen's, so the slider always does something.
            double start = d.TaperStart > 0 ? d.TaperStart : 3, end = d.TaperEnd > 0 ? d.TaperEnd : 5;
            float tip = d.TaperStart > 0 || d.TaperEnd > 0 ? d.Tip : 0.3f;
            d = d with { TaperStart = start * Math.Clamp(taper, 0, 2), TaperEnd = end * Math.Clamp(taper, 0, 2), Tip = tip };
        }
        PressureCurve curve = feel.Pressure;
        if (pen.Pressure is { } amount && !curve.Ignores)
        {
            // Less pressure brings the light and hard ends towards the ordinary width.
            float a = Math.Clamp(amount, 0, 1);
            curve = a <= 0 ? PressureCurve.None with { Normal = curve.Normal } : new(curve.Normal + (curve.Low - curve.Normal) * a, curve.Normal + (curve.High - curve.Normal) * a, curve.Normal);
        }
        double stabiliser = pen.Streamline is { } streamline ? Math.Clamp(streamline, 0, MostStreamline) : feel.Stabiliser;
        return feel with { Dynamics = d, Pressure = curve, Stabiliser = stabiliser };
    }

    /// <summary>Makes a drawing the pen would start: its kind, brush look, colour, width and opacity.</summary>
    public static void Apply(PageObject item, PenPreset pen)
    {
        BrushSet.Apply(item, BrushOf(pen));
        item.StrokeColor = pen.Color;
        item.StrokeWidth = pen.Width;
        item.Opacity = pen.Opacity;
    }
}
