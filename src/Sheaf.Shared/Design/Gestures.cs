namespace Sheaf.Shared.Design;

/// <summary>
/// How fast a finger (or pen, or mouse) is moving, from where it has been. Only the last tenth of a second counts, and
/// a finger that stopped before lifting isn't moving: it throws nothing.
/// </summary>
public sealed class VelocityTracker
{
    /// <summary>Samples older than this don't count.</summary>
    public const double Window = 0.1;

    /// <summary>A finger whose last sample is older than this has stopped.</summary>
    public const double StillAfter = 0.05;

    readonly List<(double Time, double Value)> _samples = [];

    public void Clear() => _samples.Clear();

    /// <param name="time">Seconds, from any fixed start.</param>
    public void Add(double time, double value)
    {
        _samples.Add((time, value));
        while (_samples.Count > 2 && time - _samples[0].Time > Window) _samples.RemoveAt(0);
    }

    /// <summary>Units per second at <paramref name="now"/>; 0 when the finger was still or there is too little to tell.</summary>
    public double Speed(double now)
    {
        if (_samples.Count < 2 || now - _samples[^1].Time > StillAfter) return 0;
        int first = _samples.FindIndex(sample => now - sample.Time <= Window);
        if (first < 0 || first == _samples.Count - 1) return 0;
        (double t0, double v0) = _samples[first];
        (double t1, double v1) = _samples[^1];
        return t1 > t0 ? (v1 - v0) / (t1 - t0) : 0;
    }
}

/// <summary>Movement past an edge: the further the finger goes, the less the thing follows, never more than <c>dimension</c>.</summary>
public static class Rubber
{
    /// <param name="over">How far past the edge the finger is (0 or more).</param>
    /// <param name="dimension">The size it stretches against, such as the view's width.</param>
    public static double Band(double over, double dimension, double stiffness = 0.55) =>
        over <= 0 || dimension <= 0 ? 0 : (1 - 1 / (over * stiffness / dimension + 1)) * dimension;
}

/// <summary>A thrown strip gliding on after the finger lets go, slowing down on its own.</summary>
public struct Glide(double position, double velocity)
{
    public double Position = position;
    public double Velocity = velocity;

    /// <summary>Where it would come to rest with nothing in the way.</summary>
    public readonly double Rest => Position + Velocity * MotionTokens.GlideTimeConstant;

    public void Step(double seconds)
    {
        // Exact for a speed that falls by the same share every instant: no drift, whatever the frame rate.
        double decay = Math.Exp(-seconds / MotionTokens.GlideTimeConstant);
        Position += Velocity * MotionTokens.GlideTimeConstant * (1 - decay);
        Velocity *= decay;
    }

    public readonly bool Stopped => Math.Abs(Velocity) < 8;
}

public static class Stops
{
    /// <summary>
    /// Where a thrown sheet settles: the stop nearest to where it is now plus its speed carried on for a moment, so a
    /// flick goes on to the next stop and a slow let-go stays near.
    /// </summary>
    public static double Choose(IReadOnlyList<double> stops, double position, double velocity)
    {
        double projected = position + velocity * MotionTokens.ThrowProjection;
        return stops.MinBy(stop => Math.Abs(stop - projected));
    }
}
