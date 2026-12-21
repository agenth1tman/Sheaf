using System.Diagnostics;
using Avalonia.Threading;

namespace Sheaf.UI;

/// <summary>
/// Does something once things have rested: every <see cref="Touch"/> puts it off by the whole wait, as stopping and
/// starting a DispatcherTimer does, without doing that.
/// <para>
/// On Android each start and stop of a timer crosses into Java several times (asking the message queue whether
/// input waits, posting the wake-up), and the pen's hold-to-snap wait and the frosted glass each restarted one at
/// every pen report or frame: a third of the screen thread's work while a finger wrote (measured on an emulator,
/// 2026-12-21). Here a touch only notes the time; the timer is started once, and when it fires early it is set
/// again for what is left of the wait.
/// </para>
/// </summary>
public sealed class RestTimer
{
    readonly DispatcherTimer _timer = new();
    readonly Action _rested;
    TimeSpan _wait;
    long _touched;

    public RestTimer(TimeSpan wait, Action rested)
    {
        _wait = wait;
        _rested = rested;
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Whether a touch is still being waited out.</summary>
    public bool IsWaiting => _timer.IsEnabled;

    /// <summary>Something happened: <paramref name="wait"/> (or the usual wait) from now, unless touched again.</summary>
    public void Touch(TimeSpan? wait = null)
    {
        _touched = Stopwatch.GetTimestamp();
        if (wait is { } other && other != _wait)
        {
            // Another wait than the one running: set afresh (rare; a save's wait follows how long the last one took).
            _wait = other;
            _timer.Stop();
        }
        if (_timer.IsEnabled) return;
        _timer.Interval = _wait;
        _timer.Start();
    }

    public void Stop()
    {
        if (_timer.IsEnabled) _timer.Stop();
    }

    void Tick()
    {
        _timer.Stop();
        TimeSpan left = _wait - Stopwatch.GetElapsedTime(_touched);
        if (left > TimeSpan.FromMilliseconds(2))
        {
            _timer.Interval = left;
            _timer.Start();
            return;
        }
        _rested();
    }
}
