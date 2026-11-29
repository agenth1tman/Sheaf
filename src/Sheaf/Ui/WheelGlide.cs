namespace Sheaf.Ui;

/// <summary>
/// Scrolls a view by the mouse wheel smoothly: each notch moves the target, and the view glides after it frame by
/// frame at the screen's own rate, catching up quickly while the wheel keeps turning. A touchpad's small steps (or
/// "Show animations" off) move the view at once, as the touchpad already moves in small amounts.
/// </summary>
internal sealed class WheelGlide(ScrollableControl owner, Action? moved = null)
{
    // Seconds for the gap to the target to shrink to about a third; it is all but gone three times later.
    const double Settle = 0.05;
    double _at, _target;
    FrameLoop? _loop;

    int Position => -owner.AutoScrollPosition.Y;
    int Limit => Math.Max(0, owner.DisplayRectangle.Height - owner.ClientSize.Height);

    /// <summary>Scrolls by a turn of the wheel; <paramref name="notch"/> is how far one notch goes, in pixels.</summary>
    public void Wheel(int delta, int notch)
    {
        // Still gliding from where it was put, rather than moved since by a scroll bar, a key or a zoom.
        bool gliding = _loop is { IsRunning: true } && (int)Math.Round(_at) == Position;
        if (!gliding)
        {
            _loop?.Stop();
            _at = _target = Position;
        }
        _target = Math.Clamp(_target - delta * (double)notch / 120, 0, Limit);
        if (gliding) return;
        if (!Motion.Enabled || delta % 120 != 0)
        {
            MoveTo(_target);
            _at = _target = Position;
            return;
        }
        _loop = Motion.Loop(seconds =>
        {
            if (owner.IsDisposed || (int)Math.Round(_at) != Position) return false;
            _at += (_target - _at) * (1 - Math.Exp(-seconds / Settle));
            if (Math.Abs(_target - _at) < 0.5) _at = _target;
            MoveTo(_at);
            return _at != _target;
        });
    }

    /// <summary>Stops gliding where it is.</summary>
    public void Stop() => _loop?.Stop();

    void MoveTo(double y)
    {
        owner.AutoScrollPosition = new Point(-owner.AutoScrollPosition.X, (int)Math.Round(y));
        moved?.Invoke();
    }
}
