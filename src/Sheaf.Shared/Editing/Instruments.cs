using System.Globalization;

namespace Sheaf.Shared.Editing;

/// <summary>Which instrument lies over the page.</summary>
public enum InstrumentKind { None, Ruler, Protractor, Compass }

/// <summary>A part of an instrument under a point: its body (moves it), knob (turns it), close button, the compass's pin and pencil, and the places the pen follows.</summary>
public enum InstrumentPart { None, Body, Turn, Close, Pin, Pencil, Edge, Centre, Arc }

/// <summary>A path the pen follows while an instrument guides it, in the canvas's DIPs.</summary>
public abstract record InstrumentGuide;

/// <summary>Along a ruler's edge: a straight line through <paramref name="Origin"/> in <paramref name="Direction"/> (a unit vector).</summary>
public sealed record EdgeGuide(PointF Origin, PointF Direction) : InstrumentGuide
{
    public PointF Project(PointF point)
    {
        float along = (point.X - Origin.X) * Direction.X + (point.Y - Origin.Y) * Direction.Y;
        return new PointF(Origin.X + Direction.X * along, Origin.Y + Direction.Y * along);
    }
}

/// <summary>From a protractor's centre outwards, at a whole number of degrees from its base line.</summary>
public sealed record RayGuide(PointF Centre, float BaseDegrees) : InstrumentGuide;

/// <summary>Round a circle: a protractor's rim, or where a compass's pencil goes.</summary>
public sealed record ArcGuide(PointF Centre, float Radius) : InstrumentGuide;

/// <summary>
/// A ruler, a protractor and a compass that lie over the page, one at a time, as on a desk (ported from Sheaf 1.2):
/// moved by their body, turned by their knob or two fingers, and written along with the pen. They stay put on the
/// screen while the page scrolls under them, and their scales are in real centimetres and inches at the page's zoom.
/// Everything is in the canvas's DIPs; angles are degrees clockwise on screen, as drawn.
/// </summary>
public sealed class Instruments
{
    public const float PointsPerCm = 72 / 2.54f;

    public InstrumentKind Shown { get; private set; }

    public PointF RulerCentre { get; set; }
    public float RulerAngle { get; set; }
    public PointF ProtractorCentre { get; set; }
    public float ProtractorAngle { get; set; }
    public PointF Pin { get; set; }
    public float CompassRadius { get; set; }
    public float CompassAngle { get; set; }

    /// <summary>The view's size, in DIPs: the ruler is at most most of its width.</summary>
    public SizeF View { get; set; } = new(1000, 800);

    /// <summary>
    /// The part of the view not covered by floating panels (empty for all of it): an instrument shows in its middle,
    /// and the ruler is at most most of its width.
    /// </summary>
    public RectangleF Room { get; set; }

    RectangleF Open => Room.Width > 0 && Room.Height > 0 ? Room : new RectangleF(PointF.Empty, View);

    /// <summary>The page's zoom: DIPs per page point, so the scales show real lengths on the page.</summary>
    public float Zoom { get; set; } = 1;

    /// <summary>Touch screens get wider places to press (knobs, edges): a finger is less precise than a mouse.</summary>
    public bool Touch { get; set; }

    public float RulerLength => Math.Min(760, Open.Width * 0.82f);
    public float RulerWidth => Open.Width < 600 ? 72 : 88;
    public float ProtractorRadius => Math.Max(90, Math.Min(190, Math.Min(Open.Width, Open.Height) * 0.36f));
    float KnobReach => Touch ? 24 : 16;
    float EdgeReach => Touch ? 36 : 28;

    /// <summary>Shows an instrument where it was left (or in the middle of the view when that is off screen), or hides them all.</summary>
    public void Show(InstrumentKind kind)
    {
        RectangleF open = Open;
        var middle = new PointF(open.X + open.Width / 2, open.Y + open.Height / 2);
        bool outside(PointF point) => point.IsEmpty || point.X < 0 || point.Y < 0 || point.X > View.Width || point.Y > View.Height;
        switch (kind)
        {
            case InstrumentKind.Ruler when outside(RulerCentre): RulerCentre = middle; break;
            case InstrumentKind.Protractor when outside(ProtractorCentre): ProtractorCentre = new PointF(middle.X, middle.Y + ProtractorRadius / 2); break;
            case InstrumentKind.Compass when outside(Pin):
                Pin = middle;
                CompassRadius = 3 * PointsPerCm * Zoom;
                CompassAngle = 0;
                break;
        }
        Shown = kind;
    }

    static PointF Rotate(PointF vector, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new PointF((float)(vector.X * Math.Cos(a) - vector.Y * Math.Sin(a)), (float)(vector.X * Math.Sin(a) + vector.Y * Math.Cos(a)));
    }

    /// <summary>A point in an instrument's own frame: along its length, and across it (negative is up, towards the scale).</summary>
    public static PointF Local(PointF point, PointF centre, float degrees) => Rotate(new PointF(point.X - centre.X, point.Y - centre.Y), -degrees);

    public static PointF World(PointF local, PointF centre, float degrees)
    {
        PointF turned = Rotate(local, degrees);
        return new PointF(centre.X + turned.X, centre.Y + turned.Y);
    }

    static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // Just past the ends, clear of the scales.
    public PointF RulerKnob => World(new PointF(RulerLength / 2 + 24, 0), RulerCentre, RulerAngle);
    public PointF RulerClose => World(new PointF(-RulerLength / 2 - 24, 0), RulerCentre, RulerAngle);
    public PointF ProtractorKnob => World(new PointF(ProtractorRadius + 24, 10), ProtractorCentre, ProtractorAngle);
    public PointF ProtractorClose => World(new PointF(-ProtractorRadius - 24, 10), ProtractorCentre, ProtractorAngle);
    public PointF PencilEnd => World(new PointF(CompassRadius, 0), Pin, CompassAngle);

    /// <summary>The middle the shown instrument turns about.</summary>
    public PointF Middle => Shown switch
    {
        InstrumentKind.Protractor => ProtractorCentre,
        InstrumentKind.Compass => Pin,
        _ => RulerCentre,
    };

    /// <summary>What part of the instrument shown is under a point, and for an edge, centre or rim, the path the pen would follow.</summary>
    public InstrumentPart HitTest(PointF point, out InstrumentGuide? guide)
    {
        guide = null;
        switch (Shown)
        {
            case InstrumentKind.Ruler:
            {
                if (Distance(point, RulerKnob) <= KnobReach) return InstrumentPart.Turn;
                if (Distance(point, RulerClose) <= KnobReach) return InstrumentPart.Close;
                PointF local = Local(point, RulerCentre, RulerAngle);
                float half = RulerLength / 2, across = RulerWidth / 2;
                if (Math.Abs(local.X) > half + 8) return InstrumentPart.None;
                // A press just outside a long edge (or on its rim) writes along it.
                foreach (int side in new[] { -1, 1 })
                {
                    float outward = local.Y * side - across;
                    if (outward >= -6 && outward <= EdgeReach)
                    {
                        // A hair outside the rim, so the line shows beside the ruler rather than under it.
                        PointF edge = World(new PointF(0, side * (across + 2)), RulerCentre, RulerAngle);
                        guide = new EdgeGuide(edge, Rotate(new PointF(1, 0), RulerAngle));
                        return InstrumentPart.Edge;
                    }
                }
                return Math.Abs(local.X) <= half && Math.Abs(local.Y) <= across ? InstrumentPart.Body : InstrumentPart.None;
            }
            case InstrumentKind.Protractor:
            {
                if (Distance(point, ProtractorKnob) <= KnobReach) return InstrumentPart.Turn;
                if (Distance(point, ProtractorClose) <= KnobReach) return InstrumentPart.Close;
                PointF local = Local(point, ProtractorCentre, ProtractorAngle);
                float distance = Distance(local, PointF.Empty), radius = ProtractorRadius;
                if (distance <= (Touch ? 24 : 18))
                {
                    guide = new RayGuide(ProtractorCentre, ProtractorAngle);
                    return InstrumentPart.Centre;
                }
                if (local.Y <= 4 && Math.Abs(distance - radius) <= EdgeReach - 2 && distance > radius - 8)
                {
                    guide = new ArcGuide(ProtractorCentre, radius + 2);
                    return InstrumentPart.Arc;
                }
                return distance <= radius && local.Y <= 20 && local.Y >= -radius ? InstrumentPart.Body : InstrumentPart.None;
            }
            case InstrumentKind.Compass:
            {
                if (Distance(point, Pin) <= KnobReach) return InstrumentPart.Pin;
                if (Distance(point, PencilEnd) <= KnobReach) return InstrumentPart.Pencil;
                if (Math.Abs(Distance(point, Pin) - CompassRadius) <= EdgeReach - 2)
                {
                    guide = new ArcGuide(Pin, CompassRadius);
                    return InstrumentPart.Arc;
                }
                return InstrumentPart.None;
            }
        }
        return InstrumentPart.None;
    }

    /// <summary>The ruler's or protractor's angle (degrees clockwise on screen, as drawn).</summary>
    public float Angle
    {
        get => Shown == InstrumentKind.Protractor ? ProtractorAngle : RulerAngle;
        set
        {
            float angle = Normal(value);
            if (Shown == InstrumentKind.Protractor) ProtractorAngle = angle;
            else if (Shown == InstrumentKind.Ruler) RulerAngle = angle;
        }
    }

    static float Normal(float degrees) => ((degrees % 360) + 360) % 360;

    /// <summary>
    /// The knob's turn: the instrument follows the pointer's swing round its middle since the press exactly, or in
    /// 15° steps with <paramref name="steps"/> (Shift); let go, it settles (<see cref="Settled"/>).
    /// </summary>
    public void Turn(PointF press, PointF now, float startAngle, bool steps)
    {
        PointF centre = Middle;
        float swing = (float)((Math.Atan2(now.Y - centre.Y, now.X - centre.X) - Math.Atan2(press.Y - centre.Y, press.X - centre.X)) * 180 / Math.PI);
        float angle = startAngle + swing;
        Angle = steps ? MathF.Round(angle / 15) * 15 : angle;
    }

    /// <summary>
    /// Where an angle comes to rest: a whole degree, or 0°, 45°, 90° and so on when within 2° of one, as a light
    /// pull. The instrument eases there when let go.
    /// </summary>
    public static float Settled(float degrees)
    {
        float angle = Normal(degrees);
        float right = MathF.Round(angle / 45) * 45;
        float settled = Math.Abs(angle - right) <= 2 ? right : MathF.Round(angle);
        return Normal(settled);
    }

    /// <summary>The way from <paramref name="from"/> to <paramref name="to"/> the short way round (-180 to 180), for easing an angle.</summary>
    public static float Towards(float from, float to)
    {
        float step = Normal(to - from);
        return step > 180 ? step - 360 : step;
    }

    /// <summary>
    /// Two fingers holding the instrument: it turns by their twist about where they are, and moves with them, so the
    /// paper under the fingers stays under them.
    /// </summary>
    public void Twist(PointF middleBefore, PointF middleNow, float degrees)
    {
        if (Shown is not (InstrumentKind.Ruler or InstrumentKind.Protractor)) return;
        PointF centre = Middle;
        PointF turned = World(Rotate(new PointF(centre.X - middleBefore.X, centre.Y - middleBefore.Y), degrees), middleNow, 0);
        if (Shown == InstrumentKind.Protractor) ProtractorCentre = turned;
        else RulerCentre = turned;
        Angle += degrees;
    }

    /// <summary>The angle as people read it: degrees up from level, negative down (-179 to 180).</summary>
    public float Tilt
    {
        get
        {
            float up = -(Angle > 180 ? Angle - 360 : Angle);
            return up <= -180 ? up + 360 : up;
        }
    }

    /// <summary>Turns the ruler or protractor by some degrees from where it rests (the mouse wheel over it).</summary>
    public void TurnBy(float degrees) => Angle = MathF.Round(Angle + degrees);

    public void Move(float dx, float dy)
    {
        switch (Shown)
        {
            case InstrumentKind.Ruler: RulerCentre = new PointF(RulerCentre.X + dx, RulerCentre.Y + dy); break;
            case InstrumentKind.Protractor: ProtractorCentre = new PointF(ProtractorCentre.X + dx, ProtractorCentre.Y + dy); break;
            case InstrumentKind.Compass: Pin = new PointF(Pin.X + dx, Pin.Y + dy); break;
        }
    }

    /// <summary>Keeps the instrument's middle on the screen (a throw or a smaller window can't lose it off the edge).</summary>
    public void KeepInView(float margin = 24)
    {
        PointF middle = Middle;
        float x = Math.Clamp(middle.X, margin, Math.Max(margin, View.Width - margin)), y = Math.Clamp(middle.Y, margin, Math.Max(margin, View.Height - margin));
        Move(x - middle.X, y - middle.Y);
    }

    /// <summary>
    /// How far to move the instrument shown so its knobs (the compass's pin and pencil) are inside the free room
    /// between the panels, where they can be reached: thrown under the page strip, the ruler hid its close knob there.
    /// On an axis where they can't all fit, it is centred in the room that way. Zero when they are in already.
    /// </summary>
    public PointF IntoRoom(float margin = 28)
    {
        PointF[] marks = Shown switch
        {
            InstrumentKind.Ruler => [RulerClose, RulerKnob],
            InstrumentKind.Protractor => [ProtractorClose, ProtractorKnob, ProtractorCentre],
            InstrumentKind.Compass => [Pin, PencilEnd],
            _ => [],
        };
        if (marks.Length == 0) return PointF.Empty;
        RectangleF room = Open;
        static float Axis(float low, float high, float roomLow, float roomHigh)
        {
            if (high - low > roomHigh - roomLow) return (roomLow + roomHigh) / 2 - (low + high) / 2;
            return low < roomLow ? roomLow - low : high > roomHigh ? roomHigh - high : 0;
        }
        return new PointF(
            Axis(marks.Min(p => p.X), marks.Max(p => p.X), room.Left + margin, room.Right - margin),
            Axis(marks.Min(p => p.Y), marks.Max(p => p.Y), room.Top + margin, room.Bottom - margin));
    }

    /// <summary>A millimetre on the page, in DIPs.</summary>
    public float Millimetre => PointsPerCm / 10 * Zoom;

    /// <summary>Opens or closes the compass (and swings it) by its pencil end, to a millimetre on the page.</summary>
    public void SetPencil(PointF at)
    {
        CompassRadius = Math.Max(Millimetre * 3, MathF.Round(Distance(at, Pin) / Millimetre) * Millimetre);
        CompassAngle = (float)(Math.Atan2(at.Y - Pin.Y, at.X - Pin.X) * 180 / Math.PI);
    }

    /// <summary>The compass's radius in centimetres on the page; set, to a tenth.</summary>
    public float RadiusCm
    {
        get => CompassRadius / Zoom / PointsPerCm;
        set => CompassRadius = Math.Clamp(value, 0.3f, 40) * PointsPerCm * Zoom;
    }

    /// <summary>The page's zoom changed: the compass keeps its radius on the page.</summary>
    public void Rezoom(float zoom)
    {
        if (zoom <= 0 || zoom == Zoom) return;
        CompassRadius *= zoom / Zoom;
        Zoom = zoom;
    }

    /// <summary>A length in DIPs as centimetres on the page, to one decimal: "4.2 cm".</summary>
    public string Centimetres(float dips) => (dips / Zoom / PointsPerCm).ToString("0.0", CultureInfo.CurrentCulture) + " cm";
}

/// <summary>
/// A stroke laid along an instrument: from where the pen went down, along the ruler's edge, out from the protractor's
/// centre at whole degrees, or round a circle (followed continuously, so a whole circle is one stroke, never more than
/// once round). Gives the stroke's points in DIPs and what to show by the pen: a length, an angle, a radius.
/// </summary>
public sealed class GuidedStroke(InstrumentGuide guide, PointF press, Instruments instruments)
{
    double _arcFrom = double.NaN, _pointer;

    public InstrumentGuide Guide => guide;

    /// <summary>The stroke's points up to the pen at <paramref name="now"/>, and the label to show.</summary>
    public (List<PointF> Points, string Label) To(PointF now)
    {
        switch (guide)
        {
            case EdgeGuide edge:
            {
                PointF a = edge.Project(press), b = edge.Project(now);
                return ([a, b], instruments.Centimetres(MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))));
            }
            case RayGuide ray:
            {
                // Degrees up from the protractor's base line, whole ones only, out to where the pen is.
                double pointer = Math.Atan2(now.Y - ray.Centre.Y, now.X - ray.Centre.X) * 180 / Math.PI;
                double up = Math.Round(Math.IEEERemainder(ray.BaseDegrees - pointer, 360));
                double along = (ray.BaseDegrees - up) * Math.PI / 180;
                float length = MathF.Sqrt(MathF.Pow(now.X - ray.Centre.X, 2) + MathF.Pow(now.Y - ray.Centre.Y, 2));
                var end = new PointF(ray.Centre.X + length * (float)Math.Cos(along), ray.Centre.Y + length * (float)Math.Sin(along));
                return ([ray.Centre, end], $"{Math.Abs(up):0}°");
            }
            case ArcGuide arc:
            {
                double at = Math.Atan2(now.Y - arc.Centre.Y, now.X - arc.Centre.X);
                if (double.IsNaN(_arcFrom)) _arcFrom = _pointer = Math.Atan2(press.Y - arc.Centre.Y, press.X - arc.Centre.X);
                // The pen's own angle is followed round however far it goes; the stroke stops at a whole circle, and
                // unwinds only once the pen comes back past it.
                _pointer += Math.IEEERemainder(at - _pointer, Math.PI * 2);
                double sweep = Math.Clamp(_pointer - _arcFrom, -Math.PI * 2, Math.PI * 2);
                double arcTo = _arcFrom + sweep;
                int count = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 90)) + 1);
                var points = new List<PointF>(count);
                for (int i = 0; i < count; i++)
                {
                    double a = _arcFrom + sweep * i / (count - 1);
                    points.Add(new PointF(arc.Centre.X + arc.Radius * (float)Math.Cos(a), arc.Centre.Y + arc.Radius * (float)Math.Sin(a)));
                }
                string degrees = $"{Math.Abs(sweep) * 180 / Math.PI:0}°";
                if (instruments.Shown == InstrumentKind.Compass)
                {
                    instruments.CompassAngle = (float)(arcTo * 180 / Math.PI);
                    return (points, $"r {instruments.Centimetres(arc.Radius)} · {degrees}");
                }
                return (points, degrees);
            }
        }
        return ([press], "");
    }
}
