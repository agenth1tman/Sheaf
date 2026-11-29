using System.Drawing.Drawing2D;
using System.Globalization;
using Sheaf.Ui;

namespace Sheaf.Pages.Document;

internal enum MathTool { None, Ruler, Protractor, Compass }

/// <summary>A path the pen follows while a math tool guides it, in screen pixels.</summary>
internal abstract record MathGuide;

/// <summary>Along a ruler's edge: a straight line through <paramref name="Origin"/> in <paramref name="Direction"/> (a unit vector).</summary>
internal sealed record EdgeGuide(PointF Origin, PointF Direction) : MathGuide
{
    public PointF Project(PointF point)
    {
        float along = (point.X - Origin.X) * Direction.X + (point.Y - Origin.Y) * Direction.Y;
        return new PointF(Origin.X + Direction.X * along, Origin.Y + Direction.Y * along);
    }
}

/// <summary>From a protractor's centre outwards, at a whole number of degrees from its base line.</summary>
internal sealed record RayGuide(PointF Centre, float BaseDegrees) : MathGuide;

/// <summary>Round a circle: a protractor's edge, or where a compass's pencil goes.</summary>
internal sealed record ArcGuide(PointF Centre, float Radius) : MathGuide;

/// <summary>
/// A ruler, a protractor and a compass that lie over the page, one at a time, as on a desk: move them by their body,
/// turn them by their knob, and write along them with the pen. They stay put on the screen while the page scrolls
/// under them, and their scales are in real centimetres and inches at the page's zoom.
/// </summary>
internal sealed class MathTools
{
    public enum Part { None, Body, Turn, Close, Pin, Pencil, Edge, Centre, Arc }

    const float PointsPerCm = 72 / 2.54f;

    public MathTool Shown { get; private set; }

    public PointF RulerCentre { get; set; }
    public float RulerAngle { get; set; }
    public PointF ProtractorCentre { get; set; }
    public float ProtractorAngle { get; set; }
    public PointF Pin { get; set; }
    public float CompassRadius { get; set; }
    public float CompassAngle { get; set; }

    // Sizes for the screen's scaling (logical pixels to device pixels) and the page's (points to pixels).
    Func<int, int> _px = value => value;
    float _pixelsPerPoint = 1;

    float RulerLength(Size view) => Math.Min(_px(760), view.Width * 0.8f);
    float RulerWidth => _px(96);
    float ProtractorRadius => _px(190);

    public void Scale(Func<int, int> px, float pixelsPerPoint)
    {
        _px = px;
        _pixelsPerPoint = pixelsPerPoint;
    }

    /// <summary>Shows a tool in the middle of the view (or hides them all), where it was left when shown before.</summary>
    public void Show(MathTool tool, Size view)
    {
        var middle = new PointF(view.Width / 2f, view.Height / 2f);
        bool outside(PointF point) => point.X < 0 || point.Y < 0 || point.X > view.Width || point.Y > view.Height || point.IsEmpty;
        switch (tool)
        {
            case MathTool.Ruler when outside(RulerCentre): RulerCentre = middle; break;
            case MathTool.Protractor when outside(ProtractorCentre): ProtractorCentre = new PointF(middle.X, middle.Y + ProtractorRadius / 2); break;
            case MathTool.Compass when outside(Pin):
                Pin = middle;
                CompassRadius = 3 * PointsPerCm * _pixelsPerPoint;
                CompassAngle = 0;
                break;
        }
        Shown = tool;
    }

    static PointF Rotate(PointF vector, float degrees)
    {
        double a = degrees * Math.PI / 180;
        return new PointF((float)(vector.X * Math.Cos(a) - vector.Y * Math.Sin(a)), (float)(vector.X * Math.Sin(a) + vector.Y * Math.Cos(a)));
    }

    /// <summary>A point in a tool's own frame: along its length, and across it (negative is up, towards the scale).</summary>
    static PointF Local(PointF point, PointF centre, float degrees) => Rotate(new PointF(point.X - centre.X, point.Y - centre.Y), -degrees);

    static PointF World(PointF local, PointF centre, float degrees)
    {
        PointF turned = Rotate(local, degrees);
        return new PointF(centre.X + turned.X, centre.Y + turned.Y);
    }

    static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // Just past the ends, clear of the scales.
    PointF RulerKnob(Size view) => World(new PointF(RulerLength(view) / 2 + _px(22), 0), RulerCentre, RulerAngle);
    PointF RulerClose(Size view) => World(new PointF(-RulerLength(view) / 2 - _px(22), 0), RulerCentre, RulerAngle);
    PointF ProtractorKnob => World(new PointF(ProtractorRadius + _px(22), _px(10)), ProtractorCentre, ProtractorAngle);
    PointF ProtractorClose => World(new PointF(-ProtractorRadius - _px(22), _px(10)), ProtractorCentre, ProtractorAngle);
    public PointF PencilEnd => World(new PointF(CompassRadius, 0), Pin, CompassAngle);

    /// <summary>What part of the tool in view is under a point, and for an edge, centre or circle, the path the pen would follow.</summary>
    public Part HitTest(PointF point, Size view, out MathGuide? guide)
    {
        guide = null;
        float knob = _px(16);
        switch (Shown)
        {
            case MathTool.Ruler:
            {
                if (Distance(point, RulerKnob(view)) <= knob) return Part.Turn;
                if (Distance(point, RulerClose(view)) <= knob) return Part.Close;
                PointF local = Local(point, RulerCentre, RulerAngle);
                float half = RulerLength(view) / 2, across = RulerWidth / 2;
                if (Math.Abs(local.X) > half + _px(8)) return Part.None;
                // A press just outside a long edge (or on its rim) writes along it.
                foreach (int side in new[] { -1, 1 })
                {
                    float outward = local.Y * side - across;
                    if (outward is >= -6 and <= 30)
                    {
                        // A hair outside the rim, so the line shows beside the ruler rather than under it.
                        PointF edge = World(new PointF(0, side * (across + _px(2))), RulerCentre, RulerAngle);
                        guide = new EdgeGuide(edge, Rotate(new PointF(1, 0), RulerAngle));
                        return Part.Edge;
                    }
                }
                return Math.Abs(local.X) <= half && Math.Abs(local.Y) <= across ? Part.Body : Part.None;
            }
            case MathTool.Protractor:
            {
                if (Distance(point, ProtractorKnob) <= knob) return Part.Turn;
                if (Distance(point, ProtractorClose) <= knob) return Part.Close;
                PointF local = Local(point, ProtractorCentre, ProtractorAngle);
                float distance = Distance(local, PointF.Empty), radius = ProtractorRadius;
                if (distance <= _px(18))
                {
                    guide = new RayGuide(ProtractorCentre, ProtractorAngle);
                    return Part.Centre;
                }
                if (local.Y <= _px(4) && Math.Abs(distance - radius) <= _px(26) && distance > radius - _px(8))
                {
                    guide = new ArcGuide(ProtractorCentre, radius + _px(2));
                    return Part.Arc;
                }
                return distance <= radius && local.Y <= _px(20) && local.Y >= -radius ? Part.Body : Part.None;
            }
            case MathTool.Compass:
            {
                if (Distance(point, Pin) <= knob) return Part.Pin;
                if (Distance(point, PencilEnd) <= knob) return Part.Pencil;
                if (Math.Abs(Distance(point, Pin) - CompassRadius) <= _px(26))
                {
                    guide = new ArcGuide(Pin, CompassRadius);
                    return Part.Arc;
                }
                return Part.None;
            }
        }
        return Part.None;
    }

    /// <summary>Turns the tool in view by the pointer's swing round its centre since the press; to whole degrees, or 15° steps with Shift.</summary>
    public void Turn(PointF press, PointF now, float startAngle, bool coarse)
    {
        PointF centre = Shown == MathTool.Protractor ? ProtractorCentre : RulerCentre;
        float swing = (float)((Math.Atan2(now.Y - centre.Y, now.X - centre.X) - Math.Atan2(press.Y - centre.Y, press.X - centre.X)) * 180 / Math.PI);
        float step = coarse ? 15 : 1;
        float angle = MathF.Round((startAngle + swing) / step) * step;
        angle = ((angle % 360) + 360) % 360;
        if (Shown == MathTool.Protractor) ProtractorAngle = angle;
        else RulerAngle = angle;
    }

    public float Angle => Shown == MathTool.Protractor ? ProtractorAngle : RulerAngle;

    /// <summary>The angle as people read it: degrees up from level, negative down (-179 to 180).</summary>
    public float Tilt
    {
        get
        {
            float up = -(Angle > 180 ? Angle - 360 : Angle);
            return up <= -180 ? up + 360 : up;
        }
    }

    /// <summary>Sets the ruler's or protractor's angle (degrees clockwise on screen, as it is drawn).</summary>
    public void TurnTo(float degrees)
    {
        float angle = ((degrees % 360) + 360) % 360;
        if (Shown == MathTool.Protractor) ProtractorAngle = angle;
        else if (Shown == MathTool.Ruler) RulerAngle = angle;
    }

    /// <summary>Turns the ruler or protractor by some degrees (the mouse wheel over it).</summary>
    public void TurnBy(float degrees)
    {
        float angle = ((MathF.Round(Angle + degrees) % 360) + 360) % 360;
        if (Shown == MathTool.Protractor) ProtractorAngle = angle;
        else if (Shown == MathTool.Ruler) RulerAngle = angle;
    }

    public void Move(SizeF by)
    {
        switch (Shown)
        {
            case MathTool.Ruler: RulerCentre += by; break;
            case MathTool.Protractor: ProtractorCentre += by; break;
            case MathTool.Compass: Pin += by; break;
        }
    }

    /// <summary>Opens or closes the compass (and swings it) by its pencil end, to a millimetre on the page.</summary>
    public void SetPencil(PointF at)
    {
        float mm = PointsPerCm / 10 * _pixelsPerPoint;
        CompassRadius = Math.Max(mm * 3, MathF.Round(Distance(at, Pin) / mm) * mm);
        CompassAngle = (float)(Math.Atan2(at.Y - Pin.Y, at.X - Pin.X) * 180 / Math.PI);
    }

    /// <summary>A length in centimetres to one decimal: "4.2 cm".</summary>
    public string Centimetres(float pixels) => (pixels / _pixelsPerPoint / PointsPerCm).ToString("0.0", CultureInfo.CurrentCulture) + " cm";

    // Drawing -----------------------------------------------------------------------------------

    public void Paint(Graphics g, Size view, Font font)
    {
        GraphicsState state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        switch (Shown)
        {
            case MathTool.Ruler: PaintRuler(g, view, font); break;
            case MathTool.Protractor: PaintProtractor(g, font); break;
            case MathTool.Compass: PaintCompass(g, font); break;
        }
        g.Restore(state);
    }

    static readonly Color Body = Color.FromArgb(205, 246, 246, 242), Rim = Color.FromArgb(150, 90, 96, 110), Ink = Color.FromArgb(230, 40, 44, 52);

    void PaintRuler(Graphics g, Size view, Font font)
    {
        float length = RulerLength(view), width = RulerWidth, half = length / 2, across = width / 2;
        GraphicsState state = g.Save();
        g.TranslateTransform(RulerCentre.X, RulerCentre.Y);
        g.RotateTransform(RulerAngle);
        using (var path = Draw.RoundRect(new RectangleF(-half, -across, length, width), _px(6)))
        using (var fill = new SolidBrush(Body))
        using (var rim = new Pen(Rim, _px(1)))
        {
            g.FillPath(fill, path);
            g.DrawPath(rim, path);
        }
        using var ink = new Pen(Ink, 1);
        using var text = new SolidBrush(Ink);
        // Centimetres and millimetres along the top edge, from a little in from the end.
        float start = -half + _px(14), perMm = PointsPerCm / 10 * _pixelsPerPoint;
        bool millimetres = perMm >= _px(3);
        for (int mm = 0; start + mm * perMm <= half - _px(14); mm++)
        {
            float x = start + mm * perMm;
            float tick = mm % 10 == 0 ? _px(16) : mm % 5 == 0 ? _px(11) : millimetres ? _px(6) : 0;
            if (tick == 0) continue;
            g.DrawLine(ink, x, -across, x, -across + tick);
            if (mm % 10 == 0) DrawCentred(g, (mm / 10).ToString(CultureInfo.CurrentCulture), font, text, new PointF(x, -across + _px(26)));
        }
        // Inches along the bottom edge, in eighths.
        float perEighth = 72f / 8 * _pixelsPerPoint;
        for (int eighth = 0; start + eighth * perEighth <= half - _px(14); eighth++)
        {
            float x = start + eighth * perEighth;
            float tick = eighth % 8 == 0 ? _px(16) : eighth % 4 == 0 ? _px(11) : eighth % 2 == 0 ? _px(8) : perEighth >= _px(4) ? _px(5) : 0;
            if (tick == 0) continue;
            g.DrawLine(ink, x, across, x, across - tick);
            if (eighth % 8 == 0) DrawCentred(g, (eighth / 8).ToString(CultureInfo.CurrentCulture), font, text, new PointF(x, across - _px(26)));
        }
        if (RulerAngle != 0) DrawCentred(g, $"{-(RulerAngle > 180 ? RulerAngle - 360 : RulerAngle):0}°", font, text, PointF.Empty);
        g.Restore(state);
        PaintKnob(g, RulerKnob(view), "rotate");
        PaintKnob(g, RulerClose(view), "close");
    }

    void PaintProtractor(Graphics g, Font font)
    {
        float radius = ProtractorRadius, strip = _px(20);
        GraphicsState state = g.Save();
        g.TranslateTransform(ProtractorCentre.X, ProtractorCentre.Y);
        g.RotateTransform(ProtractorAngle);
        using (var path = new GraphicsPath())
        {
            path.AddArc(-radius, -radius, radius * 2, radius * 2, 180, 180);
            path.AddLine(radius, 0, radius, strip);
            path.AddLine(radius, strip, -radius, strip);
            path.CloseFigure();
            using var fill = new SolidBrush(Body);
            using var rim = new Pen(Rim, _px(1));
            g.FillPath(fill, path);
            g.DrawPath(rim, path);
        }
        using var ink = new Pen(Ink, 1);
        using var text = new SolidBrush(Ink);
        for (int degree = 0; degree <= 180; degree++)
        {
            double a = -degree * Math.PI / 180;
            float tick = degree % 10 == 0 ? _px(16) : degree % 5 == 0 ? _px(11) : _px(6);
            var outer = new PointF((float)(radius * Math.Cos(a)), (float)(radius * Math.Sin(a)));
            var inner = new PointF((float)((radius - tick) * Math.Cos(a)), (float)((radius - tick) * Math.Sin(a)));
            g.DrawLine(ink, outer, inner);
            if (degree % 10 != 0) continue;
            float label = radius - _px(30);
            DrawCentred(g, degree.ToString(CultureInfo.CurrentCulture), font, text, new PointF((float)(label * Math.Cos(a)), (float)(label * Math.Sin(a))));
        }
        // The inner scale's guide arc, the base line and the centre mark.
        float inner2 = radius * 0.42f;
        g.DrawArc(ink, -inner2, -inner2, inner2 * 2, inner2 * 2, 180, 180);
        g.DrawLine(ink, -radius, 0, radius, 0);
        g.DrawLine(ink, 0, -_px(10), 0, _px(10));
        g.Restore(state);
        PaintKnob(g, ProtractorKnob, "rotate");
        PaintKnob(g, ProtractorClose, "close");
    }

    void PaintCompass(Graphics g, Font font)
    {
        PointF pin = Pin, pencil = PencilEnd;
        using (var circle = new Pen(Color.FromArgb(120, Theme.Current.Accent), _px(1)) { DashStyle = DashStyle.Dash })
            g.DrawEllipse(circle, pin.X - CompassRadius, pin.Y - CompassRadius, CompassRadius * 2, CompassRadius * 2);
        // The legs meet at a hinge above the middle, as a compass stands.
        var middle = new PointF((pin.X + pencil.X) / 2, (pin.Y + pencil.Y) / 2);
        PointF up = Rotate(new PointF(0, -1), CompassAngle);
        float rise = Math.Min(CompassRadius * 0.7f, _px(150)) + _px(20);
        var hinge = new PointF(middle.X + up.X * rise, middle.Y + up.Y * rise);
        using (var leg = new Pen(Color.FromArgb(220, 110, 116, 128), _px(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(leg, hinge, pin);
            g.DrawLine(leg, hinge, pencil);
        }
        using (var hingeFill = new SolidBrush(Color.FromArgb(240, 70, 74, 84))) g.FillEllipse(hingeFill, hinge.X - _px(8), hinge.Y - _px(8), _px(16), _px(16));
        // The pencil's lead, pointing at the paper where it writes.
        using (var lead = new SolidBrush(Color.FromArgb(230, 40, 44, 52))) g.FillEllipse(lead, pencil.X - _px(3), pencil.Y - _px(3), _px(6), _px(6));
        PaintKnob(g, pin, "move");
        PaintKnob(g, pencil, "draw");
        PaintReadout(g, Centimetres(CompassRadius), new PointF(hinge.X + _px(14), hinge.Y - _px(10)), font);
    }

    void PaintKnob(Graphics g, PointF at, string icon)
    {
        float size = _px(26);
        var box = new RectangleF(at.X - size / 2, at.Y - size / 2, size, size);
        using (var fill = new SolidBrush(Color.FromArgb(235, 255, 255, 255))) g.FillEllipse(fill, box);
        using (var rim = new Pen(Color.FromArgb(200, 90, 96, 110), _px(1))) g.DrawEllipse(rim, box);
        int glyph = _px(14);
        Icons.Draw(g, icon, new Rectangle((int)(at.X - glyph / 2f), (int)(at.Y - glyph / 2f), glyph, glyph), Color.FromArgb(40, 44, 52));
    }

    /// <summary>A small label with what the tool measures: a length, an angle, a radius.</summary>
    public void PaintReadout(Graphics g, string text, PointF at, Font font)
    {
        SizeF size = g.MeasureString(text, font);
        var box = new RectangleF(at.X, at.Y, size.Width + _px(12), size.Height + _px(6));
        using (var path = Draw.RoundRect(box, box.Height / 2))
        using (var fill = new SolidBrush(Color.FromArgb(230, 24, 24, 28)))
            g.FillPath(fill, path);
        g.DrawString(text, font, Brushes.White, box.X + _px(6), box.Y + _px(3));
    }

    static void DrawCentred(Graphics g, string text, Font font, Brush brush, PointF at)
    {
        SizeF size = g.MeasureString(text, font);
        g.DrawString(text, font, brush, at.X - size.Width / 2, at.Y - size.Height / 2);
    }
}
