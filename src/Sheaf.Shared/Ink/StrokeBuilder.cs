namespace Sheaf.Shared.Ink;

/// <summary>A point of a stroke in screen DIPs, with its width share (1 is the pen's width).</summary>
public readonly record struct InkPoint(double X, double Y, float Pressure)
{
    public double DistanceTo(InkPoint other) => Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));
}

/// <summary>
/// The One Euro filter (Casiez, Roussel and Vogel, 2012) for a point: a low-pass whose cut-off rises with speed, so
/// a slow or resting pen loses its jitter while fast writing isn't dragged behind. It works on real elapsed time, so
/// a 60 Hz finger and a 240 Hz pen are steadied alike.
/// </summary>
public sealed class OneEuroFilter(double minCutoff, double beta, double derivativeCutoff = 1)
{
    bool _started;
    double _x, _y, _dx, _dy, _time;

    public (double X, double Y) Filter(double x, double y, double seconds)
    {
        if (!_started)
        {
            (_started, _x, _y, _dx, _dy, _time) = (true, x, y, 0, 0, seconds);
            return (x, y);
        }
        double dt = seconds - _time;
        // Reports with no time between them (several in one event) still count, as a share of a fast frame.
        if (dt <= 0) dt = 1 / 480.0;
        _time = seconds;
        double ad = Alpha(derivativeCutoff, dt);
        _dx += ad * ((x - _x) / dt - _dx);
        _dy += ad * ((y - _y) / dt - _dy);
        double speed = Math.Sqrt(_dx * _dx + _dy * _dy);
        double a = Alpha(minCutoff + beta * speed, dt);
        _x += a * (x - _x);
        _y += a * (y - _y);
        return (_x, _y);
    }

    static double Alpha(double cutoff, double dt)
    {
        double tau = 1 / (2 * Math.PI * cutoff);
        return 1 / (1 + tau / dt);
    }
}

/// <summary>
/// One stroke from a pen, finger or mouse, in screen DIPs: each report's pressure goes through the pen's curve and is
/// smoothed; its position through the One Euro filter and the pen's stabiliser. What comes out is a smooth curve
/// (centripetal Catmull-Rom through the steadied points, so a 60 Hz report doesn't draw corners) that only grows:
/// <see cref="Curve"/> never changes once made, so what is drawn of it can be kept. <see cref="Tail"/> is the short
/// rest up to the pen, drawn afresh each frame and never kept; it is drawn as the curve will be, so what one frame
/// shows stays put in the next (InkSteadinessTests).
/// Each point's width share comes from the pressure and, through <see cref="InkFeel.Dynamics"/>, the hand's speed and
/// the taper at the start; the end's taper is made on <see cref="End"/>, which is the one time the curve changes (from
/// <see cref="TaperedFrom"/> on).
/// </summary>
public sealed class StrokeBuilder
{
    /// <summary>
    /// Steadied points closer than this (DIPs) add nothing but weight. (0.75 at first, but the tail is drawn to the
    /// steadied pen each frame, and a point left out where the line turns tightly lay half a DIP off the curve drawn the
    /// frame after: the end seemed to shiver.)
    /// </summary>
    public const double MinStep = 0.25;

    /// <summary>The curve is split until its pieces turn by no more than this (radians) from one to the next.</summary>
    const double Turn = 5 * Math.PI / 180;

    /// <summary>Prediction never reaches further than this (DIPs).</summary>
    public const double MaxPrediction = 24;

    readonly InkFeel _feel;
    readonly bool _pressure, _stylus;
    readonly OneEuroFilter _filter;
    readonly List<InkPoint> _points = [];
    readonly List<InkPoint> _curve = [];
    // For each curve point: its width share before tapering, and how far along the stroke it is (DIPs).
    readonly List<float> _base = [];
    readonly List<double> _along = [];
    readonly List<(double Time, double X, double Y)> _recent = [];
    int _segments;
    double _tipX, _tipY, _lastTime;
    float _smoothPressure;
    double _speed, _unmeasured, _rawX, _rawY;
    InkPoint _raw, _steadied;
    bool _ended;

    /// <param name="pressure">The device is a stylus reporting real pressure; otherwise every point is at the pen's ordinary width, and nothing is predicted.</param>
    /// <param name="width">How wide the line is drawn on screen, in DIPs: tapers are measured in it.</param>
    public StrokeBuilder(InkFeel feel, bool pressure, double width = 4)
    {
        _feel = feel;
        StartTaper = feel.Dynamics.TaperStart * Math.Max(0.5, width);
        EndTaper = feel.Dynamics.TaperEnd * Math.Max(0.5, width);
        _pressure = pressure && !feel.Pressure.Ignores;
        _stylus = pressure;
        _filter = new OneEuroFilter(feel.MinCutoff, feel.Beta);
    }

    /// <summary>Whether the points carry pressure; without it a drawing is stored with none and drawn at its width.</summary>
    public bool HasPressure => _pressure;

    /// <summary>
    /// Whether the points carry width shares worth keeping: from pressure, or from speed and taper. Without them a
    /// drawing is stored with none and drawn at its width.
    /// </summary>
    public bool HasWidths => _pressure || _feel.Dynamics.Active;

    /// <summary>The first curve point whose width <see cref="End"/> changed (the end's taper); the curve's length if none.</summary>
    public int TaperedFrom { get; private set; } = int.MaxValue;

    /// <summary>How far the start and the end taper, in DIPs.</summary>
    public double StartTaper { get; }
    public double EndTaper { get; }

    /// <summary>The hand's speed now, smoothed over about 30 ms, in DIPs a millisecond.</summary>
    public double Speed => _speed;

    /// <summary>The finished part of the stroke: it only grows, except that <see cref="End"/> tapers its end.</summary>
    public IReadOnlyList<InkPoint> Curve => _curve;

    /// <summary>The steadied points the curve goes through.</summary>
    public IReadOnlyList<InkPoint> Points => _points;

    public bool Ended => _ended;

    public void Begin(double x, double y, float pressure, double milliseconds)
    {
        _smoothPressure = PressureOf(pressure);
        _filter.Filter(x, y, milliseconds / 1000);
        (_tipX, _tipY, _lastTime, _rawX, _rawY) = (x, y, milliseconds, x, y);
        _raw = _steadied = new InkPoint(x, y, _smoothPressure * SpeedShare);
        _points.Add(_steadied);
        AddCurve(_steadied);
        _recent.Add((milliseconds, x, y));
    }

    public void Add(double x, double y, float pressure, double milliseconds)
    {
        if (_ended || _points.Count == 0) return;
        double dt = Math.Max(0, milliseconds - _lastTime);
        _lastTime = Math.Max(_lastTime, milliseconds);
        // Pressure settles over about 12 ms, so the width doesn't flicker with the stylus's noise.
        float target = PressureOf(pressure);
        _smoothPressure += (target - _smoothPressure) * (float)(1 - Math.Exp(-Math.Max(dt, 2) / 12));
        // The hand's speed over real time, settling over about 30 ms; reports with no time between them wait for one that has.
        _unmeasured += Math.Sqrt((x - _rawX) * (x - _rawX) + (y - _rawY) * (y - _rawY));
        (_rawX, _rawY) = (x, y);
        if (dt > 0)
        {
            _speed += (_unmeasured / dt - _speed) * (1 - Math.Exp(-dt / 30));
            _unmeasured = 0;
        }
        _raw = new InkPoint(x, y, _smoothPressure * SpeedShare);
        _recent.Add((milliseconds, x, y));
        while (_recent.Count > 2 && milliseconds - _recent[0].Time > 40) _recent.RemoveAt(0);

        var (fx, fy) = _filter.Filter(x, y, milliseconds / 1000);
        // The stabiliser's string: the line moves only when the pen pulls it taut.
        double r = _feel.Stabiliser, gx = fx - _tipX, gy = fy - _tipY, gap = Math.Sqrt(gx * gx + gy * gy);
        if (r <= 0) (_tipX, _tipY) = (fx, fy);
        else if (gap > r) (_tipX, _tipY) = (fx - gx / gap * r, fy - gy / gap * r);
        _steadied = new InkPoint(_tipX, _tipY, _raw.Pressure);
        if (_steadied.DistanceTo(_points[^1]) < MinStep) return;
        _points.Add(_steadied);
        Grow(final: false);
    }

    /// <summary>The pen lifted: the line catches up with where it lifted, and the curve is finished to its end.</summary>
    public void End()
    {
        if (_ended) return;
        _ended = true;
        if (_points.Count == 0) return;
        InkPoint last = new(_raw.X, _raw.Y, _points[^1].Pressure);
        if (last.DistanceTo(_points[^1]) >= MinStep) _points.Add(last);
        Grow(final: true);
        Retaper();
    }

    /// <summary>
    /// The stroke's length is known: both ends taper, each over its length or a third of the stroke, whichever is less
    /// (so a short stroke still has a body); a dot doesn't taper at all.
    /// </summary>
    void Retaper()
    {
        TaperedFrom = _curve.Count;
        InkDynamics dynamics = _feel.Dynamics;
        if (dynamics.TaperStart <= 0 && dynamics.TaperEnd <= 0) return;
        double total = _along[^1];
        double start = Math.Min(StartTaper, total / 3), end = Math.Min(EndTaper, total / 3);
        for (int i = 0; i < _curve.Count; i++)
        {
            float share = total < 2 ? _base[i] : _base[i] * dynamics.Taper(_along[i], start) * dynamics.Taper(total - _along[i], end);
            if (share == _curve[i].Pressure) continue;
            _curve[i] = _curve[i] with { Pressure = share };
            TaperedFrom = Math.Min(TaperedFrom, i);
        }
    }

    /// <summary>Adds a point to the curve, tapered by how far it is from the start.</summary>
    void AddCurve(InkPoint point)
    {
        double along = _curve.Count == 0 ? 0 : _along[^1] + point.DistanceTo(_curve[^1]);
        _base.Add(point.Pressure);
        _along.Add(along);
        _curve.Add(point with { Pressure = point.Pressure * StartShare(along) });
    }

    float StartShare(double along) => _feel.Dynamics.Taper(along, StartTaper);

    float SpeedShare => _feel.Dynamics.SpeedShare(_speed, _pressure);

    /// <summary>
    /// The rest of the stroke after <see cref="Curve"/>, up to the pen: the steadied points not yet in the curve, the
    /// pen's own place (when nothing trails it), and the prediction.
    /// </summary>
    public List<InkPoint> Tail()
    {
        var tail = new List<InkPoint>();
        if (_points.Count == 0 || _ended) return tail;
        // The one span the curve can't finish yet (it waits for the next point) is drawn as the curve will draw it,
        // with the steadied pen standing in for that point, which is where it will come. Drawn straight, it was swapped
        // for a curve a frame later, and at the turns of loops that moved the line half a DIP.
        int k = _segments;
        if (k + 1 < _points.Count)
        {
            InkPoint p1 = _points[k], p2 = _points[k + 1];
            InkPoint p0 = k > 0 ? _points[k - 1] : Mirror(p1, p2);
            InkPoint p3 = _steadied.DistanceTo(p2) >= 0.25 ? _steadied : Mirror(p2, p1);
            int steps = Steps(p0, p1, p2, p3);
            for (int i = 1; i < steps; i++) tail.Add(CatmullRom(p0, p1, p2, p3, i / (double)steps));
            tail.Add(p2);
        }
        for (int i = k + 2; i < _points.Count; i++) tail.Add(_points[i]);
        // The tail ends at the steadied pen, not the raw report: drawn to the raw one, the end hooked a little off the
        // line each frame, and the hook was redrawn somewhere else the next (measured: up to 1.1 DIPs a frame).
        if (_steadied.DistanceTo(tail.Count > 0 ? tail[^1] : _curve[^1]) >= 0.25) tail.Add(_steadied);
        if (Predict() is { } ahead) tail.Add(ahead);
        // The start's taper runs on into the tail while the stroke is still short.
        double along = _along[^1];
        InkPoint previous = _curve[^1];
        for (int i = 0; i < tail.Count; i++)
        {
            along += tail[i].DistanceTo(previous);
            previous = tail[i];
            tail[i] = tail[i] with { Pressure = tail[i].Pressure * StartShare(along) };
        }
        return tail;
    }

    /// <summary>
    /// Where the pen will be about <see cref="InkFeel.PredictMs"/> from its last report, from its speed over the last
    /// few reports: drawn so the line keeps up with the pen, never kept. None when the pen is nearly still, and never
    /// further than <see cref="MaxPrediction"/>.
    /// </summary>
    public InkPoint? Predict()
    {
        // Only a stylus, whose reports come late enough to need it: drawn ahead of a mouse or a finger, the guess was
        // a straight stick swinging round every turn, while they are on screen soon enough without it.
        if (!_stylus || _feel.PredictMs <= 0 || _recent.Count < 3) return null;
        var (t0, x0, y0) = _recent[0];
        var (t1, x1, y1) = _recent[^1];
        double span = t1 - t0;
        if (span < 4) return null;
        double vx = (x1 - x0) / span, vy = (y1 - y0) / span, speed = Math.Sqrt(vx * vx + vy * vy);
        // Under 60 DIPs a second the pen is placing, not moving: nothing to predict.
        if (speed < 0.06) return null;
        double reach = Math.Min(MaxPrediction, speed * _feel.PredictMs);
        return new InkPoint(x1 + vx / speed * reach, y1 + vy / speed * reach, _raw.Pressure);
    }

    float PressureOf(float raw) => _pressure ? _feel.Pressure.Map(raw) : 1;

    /// <summary>
    /// Adds every curve piece that can be made now. The piece from point k to k+1 needs k+2 as well (and, at the end
    /// of a finished stroke, a mirrored point stands in for it).
    /// </summary>
    void Grow(bool final)
    {
        int count = _points.Count;
        while (_segments + 1 < count && (final || _segments + 2 < count))
        {
            int k = _segments;
            InkPoint p1 = _points[k], p2 = _points[k + 1];
            InkPoint p0 = k > 0 ? _points[k - 1] : Mirror(p1, p2);
            InkPoint p3 = k + 2 < count ? _points[k + 2] : Mirror(p2, p1);
            int steps = Steps(p0, p1, p2, p3);
            for (int i = 1; i < steps; i++) AddCurve(CatmullRom(p0, p1, p2, p3, i / (double)steps));
            AddCurve(p2);
            _segments++;
        }
    }

    static InkPoint Mirror(InkPoint at, InkPoint from) => new(2 * at.X - from.X, 2 * at.Y - from.Y, at.Pressure);

    /// <summary>How many pieces a curve span needs: more where the line turns, one where it runs straight or is short.</summary>
    static int Steps(InkPoint p0, InkPoint p1, InkPoint p2, InkPoint p3)
    {
        double length = p1.DistanceTo(p2);
        if (length < 2) return 1;
        double turn = Math.Max(Angle(p0, p1, p2), Angle(p1, p2, p3));
        return Math.Clamp((int)Math.Ceiling(turn / Turn), 1, Math.Clamp((int)(length / 1.5), 1, 10));
    }

    static double Angle(InkPoint a, InkPoint b, InkPoint c)
    {
        double ux = b.X - a.X, uy = b.Y - a.Y, vx = c.X - b.X, vy = c.Y - b.Y;
        double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
        if (lu < 1e-6 || lv < 1e-6) return 0;
        return Math.Acos(Math.Clamp((ux * vx + uy * vy) / (lu * lv), -1, 1));
    }

    /// <summary>
    /// A point on the centripetal Catmull-Rom curve from p1 to p2 (Barry and Goldman's form): centripetal spacing
    /// never loops or overshoots at a sharp turn, so corners of letters stay corners.
    /// </summary>
    static InkPoint CatmullRom(InkPoint p0, InkPoint p1, InkPoint p2, InkPoint p3, double t)
    {
        static double Knot(InkPoint a, InkPoint b) => Math.Max(1e-4, Math.Sqrt(a.DistanceTo(b)));
        double t0 = 0, t1 = t0 + Knot(p0, p1), t2 = t1 + Knot(p1, p2), t3 = t2 + Knot(p2, p3);
        double u = t1 + (t2 - t1) * t;
        static (double, double) Mix((double X, double Y) a, (double X, double Y) b, double ta, double tb, double u) =>
            (((tb - u) * a.X + (u - ta) * b.X) / (tb - ta), ((tb - u) * a.Y + (u - ta) * b.Y) / (tb - ta));
        var a1 = Mix((p0.X, p0.Y), (p1.X, p1.Y), t0, t1, u);
        var a2 = Mix((p1.X, p1.Y), (p2.X, p2.Y), t1, t2, u);
        var a3 = Mix((p2.X, p2.Y), (p3.X, p3.Y), t2, t3, u);
        var b1 = Mix(a1, a2, t0, t2, u);
        var b2 = Mix(a2, a3, t1, t3, u);
        var (x, y) = Mix(b1, b2, t1, t2, u);
        return new InkPoint(x, y, p1.Pressure + (p2.Pressure - p1.Pressure) * (float)t);
    }
}
