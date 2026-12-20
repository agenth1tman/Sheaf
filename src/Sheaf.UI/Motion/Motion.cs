using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Sheaf.Core.Services;

namespace Sheaf.UI.Theme;

/// <summary>
/// Sheaf's motion layer. Everything that moves is stepped once per screen refresh (60, 120 or 240 Hz alike) by the
/// window's own frame clock, with the real time since the last frame, so a dropped frame never slows motion down.
/// Each frame should only change transforms, opacity or a small control's drawing, never layout.
/// With reduced motion on, things go straight to where they end.
/// </summary>
public static class Motion
{
    static bool? _forced;

    /// <summary>The system asks for less motion, or a sandbox run said so with "--reduce-motion".</summary>
    public static bool Reduced => _forced ?? SystemReduced();

    static bool _systemReduced;
    static long _askedAt = long.MinValue;

    /// <summary>
    /// The system's setting, asked at most twice a second: asking Windows took about a millisecond on the UI thread,
    /// and every spring set going asks (a popover's open asked dozens of times). A change still shows within half a second.
    /// </summary>
    static bool SystemReduced()
    {
        long now = Environment.TickCount64;
        if (now - _askedAt > 500)
        {
            _systemReduced = PlatformServices.Motion.ReduceMotion;
            _askedAt = now;
        }
        return _systemReduced;
    }

    /// <summary>For test runs: motion off (true), on (false), or as the system says (null).</summary>
    public static void Force(bool? reduced) => _forced = reduced;

    /// <summary>Frame timing while anything moves, for checking smoothness on Release builds.</summary>
    public static FrameStats Frames { get; } = new();

    /// <summary>
    /// Calls <paramref name="frame"/> every frame of <paramref name="visual"/>'s window with the seconds since the last
    /// one, until it returns false or the returned handle is stopped.
    /// </summary>
    public static FrameLoop Run(Visual visual, Func<double, bool> frame) => new(visual, frame);
}

/// <summary>A callback run once per frame; see <see cref="Motion.Run"/>.</summary>
public sealed class FrameLoop
{
    readonly Visual _visual;
    readonly Func<double, bool> _frame;
    TimeSpan? _last;
    bool _stopped;

    internal FrameLoop(Visual visual, Func<double, bool> frame)
    {
        _visual = visual;
        _frame = frame;
        Request();
    }

    public bool IsRunning => !_stopped;

    public void Stop() => _stopped = true;

    void Request()
    {
        if (TopLevel.GetTopLevel(_visual) is { } top) top.RequestAnimationFrame(Tick);
        else _stopped = true;
    }

    void Tick(TimeSpan now)
    {
        if (_stopped) return;
        double seconds = _last is { } last ? Math.Clamp((now - last).TotalSeconds, 0, MotionTokens.LongestFrame) : 1 / 120.0;
        if (_last is { } previous) Motion.Frames.Interval((now - previous).TotalMilliseconds);
        _last = now;
        long started = Stopwatch.GetTimestamp();
        bool more = _frame(seconds);
        Motion.Frames.Work(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (more && !_stopped) Request();
        else _stopped = true;
    }
}

/// <summary>
/// A number moved by a spring, such as a sheet's height or a fill's length: set <see cref="Target"/> any time, even
/// mid-way, and it turns towards the new target with the speed it already has. <paramref name="apply"/> shows each
/// step. With reduced motion it jumps.
/// </summary>
public sealed class SpringMotion(Visual owner, SpringSpec spec, Action<double> apply, double value = 0)
{
    readonly Spring _spring = spec.Make(value);
    FrameLoop? _loop;

    public double Value => _spring.Value;

    public double Velocity => _spring.Velocity;

    public double Target
    {
        get => _spring.Target;
        set
        {
            _spring.Target = value;
            // Not on screen yet, or motion reduced: nothing to watch, so it is simply there.
            if (Motion.Reduced || TopLevel.GetTopLevel(owner) is null)
            {
                Jump(value);
                return;
            }
            if (_loop is { IsRunning: true }) return;
            _loop = Motion.Run(owner, Step);
        }
    }

    /// <summary>Goes to a target carrying a speed, as when a finger throws it.</summary>
    public void Throw(double target, double velocity)
    {
        _spring.Velocity = velocity;
        Target = target;
    }

    /// <summary>Puts it somewhere at once, stopped: under the finger while dragging, or when motion is reduced.</summary>
    public void Jump(double value)
    {
        _loop?.Stop();
        _spring.Target = value;
        _spring.Snap();
        apply(value);
    }

    /// <summary>Stops where it is, as when a finger catches it mid-way; its speed is kept for a throw.</summary>
    public void Catch()
    {
        _loop?.Stop();
        _spring.Target = _spring.Value;
    }

    bool Step(double seconds)
    {
        _spring.Step(seconds);
        // Settled when what's left is under a thousandth of the distance it is set to cover, or a hundredth of a pixel.
        bool settled = _spring.IsSettled(Math.Max(0.0005, Math.Abs(_spring.Target) * 1e-4));
        if (settled) _spring.Snap();
        apply(_spring.Value);
        return !settled;
    }
}

/// <summary>Frame intervals and the time spent stepping motion in each, kept for the last few seconds.</summary>
public sealed class FrameStats
{
    const int Kept = 1024;
    readonly Queue<double> _intervals = new(), _work = new();

    internal void Interval(double ms) => Keep(_intervals, ms);

    internal void Work(double ms) => Keep(_work, ms);

    static void Keep(Queue<double> queue, double value)
    {
        queue.Enqueue(value);
        if (queue.Count > Kept) queue.Dequeue();
    }

    public int Count => _intervals.Count;

    public void Clear()
    {
        _intervals.Clear();
        _work.Clear();
    }

    /// <summary>
    /// One line: how many frames, the usual and the 99th-percentile interval, how many took longer than one and a half
    /// usual frames (dropped), and the most time spent stepping motion in a frame.
    /// </summary>
    public string Summary()
    {
        if (_intervals.Count < 2) return "motion frames: none recorded";
        double[] sorted = [.. _intervals.Order()];
        double median = sorted[sorted.Length / 2], p99 = sorted[(int)(sorted.Length * 0.99)];
        int dropped = sorted.Count(ms => ms > median * 1.5);
        return FormattableString.Invariant(
            $"motion frames: {sorted.Length}, usual {median:0.00} ms ({1000 / median:0} Hz), 99th {p99:0.00} ms, dropped {dropped}, most work {_work.DefaultIfEmpty().Max():0.000} ms");
    }
}
