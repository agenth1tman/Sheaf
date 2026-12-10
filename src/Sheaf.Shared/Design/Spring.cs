namespace Sheaf.Shared.Design;

/// <summary>
/// A value pulled toward <see cref="Target"/> by a damped spring, stepped in real time. It keeps its speed when the
/// target moves, so motion that is thrown or interrupted carries on smoothly instead of starting again.
/// </summary>
/// <param name="response">Seconds for one swing: smaller is snappier.</param>
/// <param name="damping">1 settles without overshooting; lower bounces more.</param>
public sealed class Spring(double response, double damping)
{
    const double MaxStep = 1 / 480.0;

    public double Value { get; set; }
    public double Velocity { get; set; }
    public double Target { get; set; }
    public double Response { get; set; } = response;
    public double Damping { get; set; } = damping;

    public void Step(double seconds)
    {
        double stiffness = Math.Pow(2 * Math.PI / Response, 2), friction = 4 * Math.PI * Damping / Response;
        // Small fixed steps keep a stiff spring stable however long the frame took.
        for (double left = seconds; left > 1e-9; left -= MaxStep)
        {
            double dt = Math.Min(MaxStep, left);
            Velocity += ((Target - Value) * stiffness - Velocity * friction) * dt;
            Value += Velocity * dt;
        }
    }

    /// <summary>Near enough to the target, and slow enough, that stopping there can't be seen.</summary>
    public bool IsSettled(double tolerance) => Math.Abs(Target - Value) < tolerance && Math.Abs(Velocity) < tolerance * 20;

    public void Snap()
    {
        Value = Target;
        Velocity = 0;
    }
}
