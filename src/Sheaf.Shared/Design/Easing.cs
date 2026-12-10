namespace Sheaf.Shared.Design;

/// <summary>How an animation moves from start to end.</summary>
public enum Easing
{
    /// <summary>Entering, leaving, a press: cubic-bezier(0.23, 1, 0.32, 1).</summary>
    Out,
    /// <summary>Something moving across the screen: cubic-bezier(0.77, 0, 0.175, 1).</summary>
    InOut,
    /// <summary>Hover and colour changes: the CSS "ease" curve.</summary>
    Standard,
    /// <summary>Sheets and toasts: cubic-bezier(0.32, 0.72, 0, 1).</summary>
    Drawer,
    /// <summary>Something let go that settles into place: a damped spring that overshoots by about 4 %.</summary>
    Spring,
    /// <summary>Plain time, for an animation that eases its parts itself.</summary>
    Linear,
}

/// <summary>The easing curves, as progress (0 to 1) at a point in time (0 to 1).</summary>
public static class Easings
{
    public static double Ease(Easing easing, double t) => easing switch
    {
        Easing.Out => Bezier(0.23, 1, 0.32, 1, t),
        Easing.InOut => Bezier(0.77, 0, 0.175, 1, t),
        Easing.Drawer => Bezier(0.32, 0.72, 0, 1, t),
        Easing.Spring => t >= 1 ? 1 : 1 - Math.Exp(-8 * t) * Math.Cos(8 * t),
        Easing.Linear => Math.Clamp(t, 0, 1),
        _ => Bezier(0.25, 0.1, 0.25, 1, t),
    };

    /// <summary>The y of a CSS cubic-bezier at progress x, found by Newton's method on x(t).</summary>
    static double Bezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double t = x;
        for (int i = 0; i < 8; i++)
        {
            double error = Curve(x1, x2, t) - x;
            double slope = Slope(x1, x2, t);
            if (Math.Abs(error) < 1e-5 || Math.Abs(slope) < 1e-6) break;
            t = Math.Clamp(t - error / slope, 0, 1);
        }
        return Curve(y1, y2, t);
    }

    static double Curve(double p1, double p2, double t) => 3 * (1 - t) * (1 - t) * t * p1 + 3 * (1 - t) * t * t * p2 + t * t * t;

    static double Slope(double p1, double p2, double t) => 3 * (1 - t) * (1 - t) * p1 + 6 * (1 - t) * t * (p2 - p1) + 3 * t * t * (1 - p2);
}
