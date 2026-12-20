using Sheaf.Shared.Design;

namespace Sheaf.Shared.Ink;

public enum PointerKind { Mouse, Pen, Touch }

/// <summary>One pointer report: where (in screen DIPs), how hard (0 to 1; pens only mean it), and when (milliseconds).</summary>
public readonly record struct PointerSample(long Id, PointerKind Kind, double X, double Y, float Pressure, double Time, bool Eraser = false);

public enum RouteKind
{
    /// <summary>The pointer owns the tool now: it writes, erases, selects or places.</summary>
    ToolDown,
    ToolMove,
    ToolUp,
    /// <summary>What the tool pointer began is dropped, as if it never happened (a finger stroke a pen or a pinch took over).</summary>
    ToolCancel,
    /// <summary>The view moves by a pan and scales about a centre.</summary>
    Navigate,
    /// <summary>The fingers left after moving the view, with their speed (DIPs a second), for a glide.</summary>
    NavigateEnd,
    /// <summary>Fingers tapped together: two undo, three redo; one (where it landed, in CentreX and CentreY) taps the page.</summary>
    Tap,
}

public readonly record struct RouteEvent(RouteKind Kind, PointerSample Sample = default, double PanX = 0, double PanY = 0, double Scale = 1,
    double CentreX = 0, double CentreY = 0, int Fingers = 0, double SpeedX = 0, double SpeedY = 0);

/// <summary>
/// Decides what every pointer on the page is for, the way notebook apps do. One pointer at a time owns the tool, and
/// only its moves reach the stroke; fingers otherwise pan and pinch together, or tap with two or three to undo or
/// redo. Once a pen is in use fingers never ink: touches that land while the pen is down, or just after it lifts,
/// are a resting hand and are ignored for as long as they stay, and a pen landing takes over from any finger. With
/// fingers drawing, a finger inks at once, but a second finger landing straight after turns the pair into a gesture
/// and the beginning stroke is dropped.
/// </summary>
public sealed class PointerRouter
{
    /// <summary>How far a finger moves (DIPs) before it pans rather than rests or taps.</summary>
    public const double Slop = 10;

    /// <summary>A tap: all fingers down within <see cref="TapSpreadMs"/> of the first, and up within <see cref="TapMs"/> of it.</summary>
    public const double TapMs = 350, TapSpreadMs = 200;

    /// <summary>Touches that land this soon after a pen lifts belong to the hand that held it.</summary>
    public const double PalmAfterPenMs = 250;

    /// <summary>A finger stroke a second finger can still turn into a gesture: this young, and not moved this far.</summary>
    public const double ProvisionalMs = 200, ProvisionalTravel = 24;

    /// <summary>Fingers ink (no pen has been used, or the setting says so). Read at each touch's landing.</summary>
    public bool FingersDraw { get; set; }

    /// <summary>The Hand tool: every pointer moves the view.</summary>
    public bool AllNavigate { get; set; }

    sealed class Finger(double x, double y, double downAt)
    {
        public double X = x, Y = y, StartX = x, StartY = y;
        public readonly double DownAt = downAt;
        public double Travel => Math.Max(Math.Abs(X - StartX), Math.Abs(Y - StartY));
    }

    long? _tool;
    PointerKind _toolKind;
    double _toolDownAt, _toolX, _toolY, _toolStartX, _toolStartY, _toolTravel;

    readonly HashSet<long> _ignored = [];
    readonly Dictionary<long, Finger> _fingers = [];

    // The current group of navigating fingers, from the first landing to the last lift.
    double _groupStart, _groupX, _groupY;
    int _groupMost;
    bool _groupMoved, _tapPossible;
    double _centreX, _centreY, _spread, _panX, _panY;
    readonly VelocityTracker _speedX = new(), _speedY = new();

    bool _penDown;
    double _penUpAt = double.NegativeInfinity;

    readonly List<RouteEvent> _out = [];

    /// <summary>The pointer that owns the tool, if any.</summary>
    public long? ToolPointer => _tool;

    /// <summary>Whether a pointer is being ignored as a resting hand.</summary>
    public bool IsIgnored(long id) => _ignored.Contains(id);

    /// <summary>How many fingers are moving the view.</summary>
    public int NavigatingFingers => _fingers.Count;

    /// <summary>How many pointers are down and doing something: the tool's and those moving the view.</summary>
    public int ActiveCount => _fingers.Count + (_tool is null ? 0 : 1);

    public RouteEvent[] Down(PointerSample s)
    {
        _out.Clear();
        if (_tool == s.Id || _fingers.ContainsKey(s.Id)) return [.. _out];
        _ignored.Remove(s.Id);
        if (AllNavigate)
        {
            AddFinger(s);
            return [.. _out];
        }
        switch (s.Kind)
        {
            case PointerKind.Pen:
                if (_tool is not null && _toolKind != PointerKind.Touch)
                {
                    // A second pen or a pen with the mouse held: the first keeps the tool.
                    _ignored.Add(s.Id);
                    break;
                }
                if (_tool is { } finger)
                {
                    // The pen takes over from a finger that was drawing: its stroke goes, and it is a resting hand now.
                    _out.Add(new RouteEvent(RouteKind.ToolCancel, Sample(finger)));
                    _ignored.Add(finger);
                    _tool = null;
                }
                // Fingers moving the view were the hand landing: the pan stops and they rest from here on.
                EndGroup(s.Time, quietly: true);
                foreach (long id in _fingers.Keys) _ignored.Add(id);
                _fingers.Clear();
                _penDown = true;
                TakeTool(s);
                break;
            case PointerKind.Mouse:
                if (_tool is null) TakeTool(s);
                else _ignored.Add(s.Id);
                break;
            default:
                if (_penDown || s.Time - _penUpAt < PalmAfterPenMs)
                {
                    _ignored.Add(s.Id);
                    break;
                }
                if (_tool is { } owner)
                {
                    bool young = _toolKind == PointerKind.Touch && s.Time - _toolDownAt <= ProvisionalMs && _toolTravel < ProvisionalTravel;
                    if (!young)
                    {
                        // Another finger while one draws, or a finger while the pen or mouse does: a resting hand.
                        _ignored.Add(s.Id);
                        break;
                    }
                    // A second finger straight after the first: they were a gesture all along.
                    _out.Add(new RouteEvent(RouteKind.ToolCancel, Sample(owner)));
                    _tool = null;
                    StartGroup(_toolDownAt);
                    (_groupX, _groupY) = (_toolStartX, _toolStartY);
                    _fingers[owner] = new Finger(_toolX, _toolY, _toolDownAt) { StartX = _toolStartX, StartY = _toolStartY };
                    AddFinger(s);
                    break;
                }
                if (FingersDraw && _fingers.Count == 0) TakeTool(s);
                else AddFinger(s);
                break;
        }
        return [.. _out];
    }

    public RouteEvent[] Move(PointerSample s)
    {
        _out.Clear();
        if (_tool == s.Id)
        {
            _toolX = s.X;
            _toolY = s.Y;
            _toolTravel = Math.Max(_toolTravel, Math.Max(Math.Abs(s.X - _toolStartX), Math.Abs(s.Y - _toolStartY)));
            _out.Add(new RouteEvent(RouteKind.ToolMove, s));
        }
        else if (_fingers.TryGetValue(s.Id, out Finger? finger))
        {
            finger.X = s.X;
            finger.Y = s.Y;
            if (!_groupMoved)
            {
                if (finger.Travel <= Slop) return [.. _out];
                // Past the slop: the view starts moving from here, without jumping by the slop.
                _groupMoved = true;
                _tapPossible = false;
                Rebase();
                return [.. _out];
            }
            var (x, y, spread) = Measure();
            double scale = _fingers.Count >= 2 && _spread > 1 && spread > 1 ? spread / _spread : 1;
            double dx = x - _centreX, dy = y - _centreY;
            (_centreX, _centreY, _spread) = (x, y, spread);
            _panX += dx;
            _panY += dy;
            _speedX.Add(s.Time / 1000, _panX);
            _speedY.Add(s.Time / 1000, _panY);
            _out.Add(new RouteEvent(RouteKind.Navigate, s, dx, dy, scale, x, y, _fingers.Count));
        }
        return [.. _out];
    }

    public RouteEvent[] Up(PointerSample s) => Lift(s, cancelled: false);

    /// <summary>The system took the pointer away (capture lost, touch cancelled): nothing it began counts as a tap.</summary>
    public RouteEvent[] Cancel(PointerSample s) => Lift(s, cancelled: true);

    RouteEvent[] Lift(PointerSample s, bool cancelled)
    {
        _out.Clear();
        if (_tool == s.Id)
        {
            _out.Add(new RouteEvent(cancelled ? RouteKind.ToolCancel : RouteKind.ToolUp, s));
            if (_toolKind == PointerKind.Pen)
            {
                _penDown = false;
                _penUpAt = s.Time;
            }
            _tool = null;
        }
        else if (_ignored.Remove(s.Id)) { }
        else if (_fingers.Remove(s.Id))
        {
            if (cancelled || s.Time - _groupStart > TapMs) _tapPossible = false;
            if (_fingers.Count == 0) EndGroup(s.Time, quietly: false);
            else Rebase();
        }
        return [.. _out];
    }

    void TakeTool(PointerSample s)
    {
        _tool = s.Id;
        _toolKind = s.Kind;
        _toolDownAt = s.Time;
        (_toolX, _toolY, _toolStartX, _toolStartY, _toolTravel) = (s.X, s.Y, s.X, s.Y, 0);
        _out.Add(new RouteEvent(RouteKind.ToolDown, s));
    }

    PointerSample Sample(long id) => new(id, _toolKind, _toolX, _toolY, 0, _toolDownAt);

    void StartGroup(double time)
    {
        _groupStart = time;
        _groupMost = 0;
        _groupMoved = false;
        _tapPossible = true;
        _panX = _panY = 0;
        _speedX.Clear();
        _speedY.Clear();
    }

    void AddFinger(PointerSample s)
    {
        if (_fingers.Count == 0)
        {
            StartGroup(s.Time);
            (_groupX, _groupY) = (s.X, s.Y);
        }
        _fingers[s.Id] = new Finger(s.X, s.Y, s.Time);
        _groupMost = Math.Max(_groupMost, _fingers.Count);
        if (s.Time - _groupStart > TapSpreadMs) _tapPossible = false;
        Rebase();
    }

    void EndGroup(double time, bool quietly)
    {
        if (_fingers.Count == 0 && _groupMost == 0) return;
        if (!quietly)
        {
            if (_tapPossible && !_groupMoved && time - _groupStart <= TapMs && _groupMost >= 1)
                _out.Add(new RouteEvent(RouteKind.Tap, CentreX: _groupX, CentreY: _groupY, Fingers: _groupMost));
            else if (_groupMoved)
                _out.Add(new RouteEvent(RouteKind.NavigateEnd, Fingers: _groupMost, SpeedX: _speedX.Speed(time / 1000), SpeedY: _speedY.Speed(time / 1000)));
        }
        else if (_groupMoved) _out.Add(new RouteEvent(RouteKind.NavigateEnd, Fingers: _groupMost));
        _groupMost = 0;
        _groupMoved = false;
    }

    /// <summary>The fingers changed: the centre and spread start again from where they are, so nothing jumps.</summary>
    void Rebase() => (_centreX, _centreY, _spread) = Measure();

    (double X, double Y, double Spread) Measure()
    {
        if (_fingers.Count == 0) return (0, 0, 0);
        double x = 0, y = 0;
        foreach (Finger f in _fingers.Values)
        {
            x += f.X;
            y += f.Y;
        }
        x /= _fingers.Count;
        y /= _fingers.Count;
        double spread = 0;
        foreach (Finger f in _fingers.Values) spread += Math.Sqrt((f.X - x) * (f.X - x) + (f.Y - y) * (f.Y - y));
        return (x, y, spread / _fingers.Count);
    }
}
