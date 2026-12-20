using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Sheaf.Core.Editing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;
using Sheaf.Shared.Ink;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// The ruler, protractor and compass over the page (<see cref="Instruments"/> holds their sums). One lies over the
/// page at a time, fixed to the screen while the page scrolls under it. It is moved by its body with a finger, the
/// mouse or a pen (a throw glides on and settles), turned by its knob or by two fingers (following them exactly, then
/// settling on a whole degree, pulled onto 0°, 45° or 90° when near), and the pen writes along its edge, out from the
/// protractor's centre, round its rim, or round the compass. What it measures shows in a small label by the pen.
/// </summary>
public partial class PageCanvas
{
    readonly Instruments _desk = new();
    // Shown and fading in (1), or fading out after being put away (towards 0), and which one fades.
    double _deskShown;
    InstrumentKind _deskDrawn;
    SpringMotion? _deskFade;

    /// <summary>The instrument over the page, or None.</summary>
    public InstrumentKind ShownInstrument => _desk.Shown;

    /// <summary>An instrument was shown or put away.</summary>
    public event EventHandler? InstrumentChanged;

    /// <summary>The instrument's own menu was asked for (right-click on it, or a finger held on it), at a point in this control.</summary>
    public event EventHandler<Point>? InstrumentMenuAsked;

    /// <summary>Shows an instrument over the page (where it was left), or puts it away (None); it fades and grows in, or fades out.</summary>
    public void ShowInstrument(InstrumentKind kind)
    {
        if (kind == _desk.Shown) return;
        FitDesk();
        _desk.Touch = OperatingSystem.IsAndroid();
        StopDeskMotion();
        if (kind != InstrumentKind.None)
        {
            _desk.Show(kind);
            _deskDrawn = kind;
            _desk.KeepInView();
        }
        else _desk.Show(InstrumentKind.None);
        _deskFade ??= new SpringMotion(this, MotionTokens.Settle, value =>
        {
            _deskShown = value;
            if (value <= 0.01 && _desk.Shown == InstrumentKind.None) _deskDrawn = InstrumentKind.None;
            InvalidateVisual();
        }, 0);
        if (kind != InstrumentKind.None && _deskShown > 0.5) _deskFade.Jump(0.4);
        _deskFade.Target = kind == InstrumentKind.None ? 0 : 1;
        InstrumentChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>The ruler's or protractor's angle as people read it: degrees up from level.</summary>
    public float InstrumentTilt => _desk.Tilt;

    /// <summary>Turns the ruler or protractor to an angle (degrees up from level), easing there.</summary>
    public void TurnInstrumentTo(float tilt) => EaseAngle(-tilt);

    /// <summary>The compass's radius in centimetres on the page.</summary>
    public float CompassRadiusCm
    {
        get => _desk.RadiusCm;
        set
        {
            _desk.RadiusCm = value;
            InvalidateVisual();
        }
    }

    /// <summary>The instrument knows the view's size and the page's zoom (its scales are real lengths on the page).</summary>
    void FitDesk()
    {
        _desk.View = new Gdi.SizeF((float)Bounds.Width, (float)Bounds.Height);
        _desk.Room = new Gdi.RectangleF((float)_insets.Left, (float)_insets.Top, (float)Math.Max(0, Bounds.Width - _insets.Left - _insets.Right),
            (float)Math.Max(0, Bounds.Height - _insets.Top - _insets.Bottom));
        if (_desk.Zoom == 1 && _zoom != 1 && _desk.Shown == InstrumentKind.None) _desk.Zoom = (float)_zoom;
        else _desk.Rezoom((float)_zoom);
    }

    // Input ----------------------------------------------------------------------------------------------------

    enum DeskGrab { None, Move, Turn, Pencil, Close, Twist }

    DeskGrab _deskGrab;
    // The pointers holding the instrument, where each is now.
    readonly Dictionary<long, Point> _deskPointers = [];
    Point _deskPress;
    float _deskStartAngle;
    readonly VelocityTracker _deskSpeedX = new(), _deskSpeedY = new();
    double _deskTime;
    // A press on an edge (or the protractor's centre or rim) with the pen: the stroke follows it.
    (long Pointer, InstrumentGuide Guide)? _pressGuide;
    GuidedStroke? _guided;
    // What the instrument measures, shown by the pointer while it is used.
    string? _deskLabel;
    Point _deskLabelAt;
    readonly DispatcherTimer _deskHold = new() { Interval = TimeSpan.FromMilliseconds(LongPressMs) };
    bool _deskHoldHooked;

    /// <summary>
    /// A press that the instrument takes (its body, knob, pin or pencil, or a second finger while one holds it), before
    /// the page sees it; true when taken. A press on an edge with a pen is noted, so the stroke it starts follows it.
    /// </summary>
    bool DeskPressed(PointerPressedEventArgs e, PointerPoint point)
    {
        _pressGuide = null;
        if (_desk.Shown == InstrumentKind.None || Tool is EditTool.Hand or EditTool.Zoom) return false;
        if (point.Properties.IsMiddleButtonPressed) return false;
        FitDesk();
        Point at = point.Position;
        // A second finger while one holds it: the two turn and move it together.
        if (_deskPointers.Count == 1 && _deskGrab == DeskGrab.Move && e.Pointer.Type == PointerType.Touch && !_deskPointers.ContainsKey(e.Pointer.Id)
            && _desk.Shown != InstrumentKind.Compass)
        {
            _deskPointers[e.Pointer.Id] = at;
            _deskGrab = DeskGrab.Twist;
            _deskHold.Stop();
            e.Pointer.Capture(this);
            return true;
        }
        InstrumentPart part = _desk.HitTest(new Gdi.PointF((float)at.X, (float)at.Y), out InstrumentGuide? guide);
        // A pen on the compass's pencil draws with it, as a compass is used; a finger or the mouse opens and swings it.
        if (part == InstrumentPart.Pencil && e.Pointer.Type == PointerType.Pen && Tool == EditTool.Draw)
        {
            part = InstrumentPart.Arc;
            guide = new ArcGuide(_desk.Pin, _desk.CompassRadius);
        }
        if (point.Properties.IsRightButtonPressed) return part is not (InstrumentPart.None or InstrumentPart.Edge or InstrumentPart.Centre or InstrumentPart.Arc);
        if (part is InstrumentPart.Edge or InstrumentPart.Centre or InstrumentPart.Arc)
        {
            // Writing along it with the pen; another tool presses through to the page.
            if (Tool == EditTool.Draw && guide is not null) _pressGuide = (e.Pointer.Id, guide);
            return false;
        }
        DeskGrab grab = part switch
        {
            InstrumentPart.Body or InstrumentPart.Pin => DeskGrab.Move,
            InstrumentPart.Turn => DeskGrab.Turn,
            InstrumentPart.Pencil => DeskGrab.Pencil,
            InstrumentPart.Close => DeskGrab.Close,
            _ => DeskGrab.None,
        };
        if (grab == DeskGrab.None) return false;
        StopDeskMotion();
        _deskGrab = grab;
        _deskPointers.Clear();
        _deskPointers[e.Pointer.Id] = at;
        _deskPress = at;
        _deskStartAngle = _desk.Angle;
        _deskSpeedX.Clear();
        _deskSpeedY.Clear();
        _deskTime = InputTime / 1000;
        _deskSpeedX.Add(_deskTime, at.X);
        _deskSpeedY.Add(_deskTime, at.Y);
        e.Pointer.Capture(this);
        // A finger held still on its body asks for its menu, as on the page.
        if (e.Pointer.Type == PointerType.Touch && grab == DeskGrab.Move)
        {
            if (!_deskHoldHooked)
            {
                _deskHold.Tick += (_, _) => DeskHeld();
                _deskHoldHooked = true;
            }
            _deskHold.Start();
        }
        return true;
    }

    /// <summary>A pointer holding the instrument moved; true when it was one.</summary>
    bool DeskMoved(PointerEventArgs e, Point at)
    {
        if (!_deskPointers.TryGetValue(e.Pointer.Id, out Point was)) return false;
        _deskPointers[e.Pointer.Id] = at;
        if (Math.Abs(at.X - _deskPress.X) > LongPressReach || Math.Abs(at.Y - _deskPress.Y) > LongPressReach) _deskHold.Stop();
        switch (_deskGrab)
        {
            case DeskGrab.Move:
                _desk.Move((float)(at.X - was.X), (float)(at.Y - was.Y));
                _deskTime = InputTime / 1000;
                _deskSpeedX.Add(_deskTime, at.X);
                _deskSpeedY.Add(_deskTime, at.Y);
                break;
            case DeskGrab.Turn:
                _desk.Turn(ToGdi(_deskPress), ToGdi(at), _deskStartAngle, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                ShowDeskLabel($"{TiltOf(Instruments.Settled(_desk.Angle)):0}°", at);
                break;
            case DeskGrab.Pencil:
                _desk.SetPencil(ToGdi(at));
                ShowDeskLabel("r " + _desk.Centimetres(_desk.CompassRadius), at);
                break;
            case DeskGrab.Twist when _deskPointers.Count == 2:
            {
                // The pair before this move (the other finger where it was) and after.
                long other = _deskPointers.Keys.First(id => id != e.Pointer.Id);
                Point fixedOne = _deskPointers[other];
                double before = Math.Atan2(was.Y - fixedOne.Y, was.X - fixedOne.X), now = Math.Atan2(at.Y - fixedOne.Y, at.X - fixedOne.X);
                float turn = (float)(Math.IEEERemainder(now - before, Math.PI * 2) * 180 / Math.PI);
                var middleBefore = new Gdi.PointF((float)(was.X + fixedOne.X) / 2, (float)(was.Y + fixedOne.Y) / 2);
                var middleNow = new Gdi.PointF((float)(at.X + fixedOne.X) / 2, (float)(at.Y + fixedOne.Y) / 2);
                _desk.Twist(middleBefore, middleNow, turn);
                ShowDeskLabel($"{TiltOf(Instruments.Settled(_desk.Angle)):0}°", new Point(middleNow.X, middleNow.Y - 40));
                break;
            }
        }
        InvalidateVisual();
        return true;
    }

    /// <summary>A pointer holding the instrument lifted; true when it was one. A throw glides on; a turn settles.</summary>
    bool DeskReleased(IPointer pointer, Point at, bool cancelled = false)
    {
        if (!_deskPointers.Remove(pointer.Id)) return false;
        _deskHold.Stop();
        if (_deskGrab == DeskGrab.Twist)
        {
            // One finger left: it carries on moving it alone; none, it settles on its angle.
            if (_deskPointers.Count == 1)
            {
                _deskGrab = DeskGrab.Move;
                _deskSpeedX.Clear();
                _deskSpeedY.Clear();
                return true;
            }
            _deskGrab = DeskGrab.None;
            _deskLabel = null;
            EaseAngle(Instruments.Settled(_desk.Angle));
            return true;
        }
        DeskGrab grab = _deskGrab;
        _deskGrab = DeskGrab.None;
        _deskLabel = null;
        switch (grab)
        {
            case DeskGrab.Move when !cancelled:
                double now = InputTime / 1000;
                ThrowDesk(_deskSpeedX.Speed(now), _deskSpeedY.Speed(now));
                break;
            case DeskGrab.Turn:
                EaseAngle(Instruments.Settled(_desk.Angle));
                break;
            case DeskGrab.Close when !cancelled && _desk.HitTest(ToGdi(at), out _) == InstrumentPart.Close:
                ShowInstrument(InstrumentKind.None);
                break;
        }
        InvalidateVisual();
        return true;
    }

    void DeskHeld()
    {
        _deskHold.Stop();
        if (_deskGrab != DeskGrab.Move || _deskPointers.Count != 1) return;
        var (pointer, at) = _deskPointers.First();
        _deskPointers.Clear();
        _deskGrab = DeskGrab.None;
        // Its lift does nothing more on the page, and gives the menu its focus back (as the page's long press does).
        _menuFinger = pointer;
        Haptics.Tick();
        InstrumentMenuAsked?.Invoke(this, at);
    }

    /// <summary>A right-click on the instrument (not an edge): its menu; true when it was on it.</summary>
    bool DeskRightClicked(Point at)
    {
        if (_desk.Shown == InstrumentKind.None) return false;
        InstrumentPart part = _desk.HitTest(ToGdi(at), out _);
        if (part is InstrumentPart.None or InstrumentPart.Edge or InstrumentPart.Centre or InstrumentPart.Arc) return false;
        InstrumentMenuAsked?.Invoke(this, at);
        return true;
    }

    /// <summary>The mouse wheel over the ruler's or protractor's body turns it a degree a notch (15° with Shift); true when it did.</summary>
    bool DeskWheeled(PointerWheelEventArgs e)
    {
        if (_desk.Shown is not (InstrumentKind.Ruler or InstrumentKind.Protractor) || e.KeyModifiers.HasFlag(KeyModifiers.Control)) return false;
        if (_desk.HitTest(ToGdi(e.GetPosition(this)), out _) != InstrumentPart.Body) return false;
        StopDeskMotion();
        _desk.TurnBy(Math.Sign(e.Delta.Y) * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 15 : 1));
        InvalidateVisual();
        return true;
    }

    /// <summary>The pointer shows what pressing would do over the instrument: move, turn or draw; true when over it.</summary>
    bool HoverInstrument(Point at)
    {
        if (_desk.Shown == InstrumentKind.None || OperatingSystem.IsAndroid()) return false;
        string? name = _desk.HitTest(ToGdi(at), out _) switch
        {
            InstrumentPart.Body or InstrumentPart.Pin => "move",
            InstrumentPart.Turn => "turn",
            InstrumentPart.Close or InstrumentPart.Pencil => "hand",
            _ => null,
        };
        if (name is null)
        {
            if (_deskCursor)
            {
                _deskCursor = false;
                ShowToolCursor();
            }
            return false;
        }
        Cursor = name switch
        {
            "turn" => _turnCursor ??= Painted(DrawTurnCursor),
            "move" => new Cursor(StandardCursorType.SizeAll),
            _ => new Cursor(StandardCursorType.Hand),
        };
        CursorName = name;
        _deskCursor = true;
        return true;
    }

    bool _deskCursor;

    /// <summary>An angle as drawn (clockwise) as people read it: degrees up from level.</summary>
    static float TiltOf(float angle) => -(angle > 180 ? angle - 360 : angle);

    static Gdi.PointF ToGdi(Point point) => new((float)point.X, (float)point.Y);

    void ShowDeskLabel(string text, Point at)
    {
        _deskLabel = text;
        _deskLabelAt = new Point(at.X + 18, at.Y - 40);
    }

    // Motion ---------------------------------------------------------------------------------------------------

    FrameLoop? _deskGlide;
    SpringMotion? _deskTurn;

    void StopDeskMotion()
    {
        _deskGlide?.Stop();
        _deskGlide = null;
        _deskTurn?.Catch();
        _deskTurn = null;
        _deskSettle?.Catch();
        _deskSettle = null;
    }

    /// <summary>
    /// Let go while moving, it glides on and slows to a stop, kept on the screen, then settles where its knobs can be
    /// reached (see <see cref="SettleIntoRoom"/>).
    /// </summary>
    void ThrowDesk(double speedX, double speedY)
    {
        if (Motion.Reduced || Math.Sqrt(speedX * speedX + speedY * speedY) < 120)
        {
            _desk.KeepInView();
            SettleIntoRoom();
            return;
        }
        var x = new Glide(0, speedX);
        var y = new Glide(0, speedY);
        _deskGlide = Motion.Run(this, seconds =>
        {
            double wasX = x.Position, wasY = y.Position;
            x.Step(seconds);
            y.Step(seconds);
            _desk.Move((float)(x.Position - wasX), (float)(y.Position - wasY));
            _desk.KeepInView();
            InvalidateVisual();
            if (!(x.Stopped && y.Stopped)) return true;
            SettleIntoRoom();
            return false;
        });
    }

    /// <summary>Slides the instrument, on the Settle spring, to where its knobs are clear of the panels (at once with reduced motion).</summary>
    void SettleIntoRoom()
    {
        Gdi.PointF shift = _desk.IntoRoom();
        if (Math.Abs(shift.X) < 0.5f && Math.Abs(shift.Y) < 0.5f) return;
        if (Motion.Reduced)
        {
            _desk.Move(shift.X, shift.Y);
            InvalidateVisual();
            return;
        }
        double moved = 0;
        _deskSettle?.Catch();
        _deskSettle = new SpringMotion(this, MotionTokens.Settle, t =>
        {
            _desk.Move((float)((t - moved) * shift.X), (float)((t - moved) * shift.Y));
            moved = t;
            InvalidateVisual();
        });
        _deskSettle.Target = 1;
    }

    SpringMotion? _deskSettle;

    /// <summary>Eases the ruler's or protractor's angle to <paramref name="target"/> the short way round, on a spring.</summary>
    void EaseAngle(float target)
    {
        if (_desk.Shown is not (InstrumentKind.Ruler or InstrumentKind.Protractor)) return;
        StopDeskMotion();
        float from = _desk.Angle, way = Instruments.Towards(from, target);
        if (Math.Abs(way) < 0.01)
        {
            _desk.Angle = target;
            InvalidateVisual();
            return;
        }
        _deskTurn = new SpringMotion(this, MotionTokens.Settle, t =>
        {
            _desk.Angle = from + (float)(way * t);
            InvalidateVisual();
        }, 0);
        _deskTurn.Target = 1;
    }

    // Writing along it ------------------------------------------------------------------------------------------

    /// <summary>A stroke begun on an edge: it follows the instrument rather than the hand.</summary>
    bool StartGuided(int page, PointerSample s)
    {
        if (_pressGuide is not { } pressed || pressed.Pointer != s.Id) return false;
        _pressGuide = null;
        if (_selection.Count > 0) ClearSelection();
        EndInk();
        _live = Styled(EditTool.Draw, page);
        _livePage = page;
        _live.Pressures = [];
        _guided = new GuidedStroke(pressed.Guide, new Gdi.PointF((float)s.X, (float)s.Y), _desk);
        _gesture = Gesture.Guided;
        Guide(new Point(s.X, s.Y));
        return true;
    }

    void Guide(Point at)
    {
        if (_guided is null || _live is null || _livePage < 0) return;
        var (points, label) = _guided.To(ToGdi(at));
        _live.Strokes = [[.. points.Select(point => ToPagePoint(_livePage, new Point(point.X, point.Y)))]];
        _live.FitToStrokes();
        ShowDeskLabel(label, at);
        InvalidateVisual();
    }

    void FinishGuided()
    {
        _guided = null;
        _deskLabel = null;
        PageObject? made = _live;
        int page = _livePage;
        _live = null;
        // A tap on the edge makes no line.
        if (made is null || page < 0 || made.Strokes is not [{ Count: >= 2 } stroke] || stroke.Zip(stroke.Skip(1)).All(pair => pair.First == pair.Second))
        {
            InvalidateVisual();
            return;
        }
        BeforeChange?.Invoke(this, page);
        _document!.Pages[page].Objects.Add(made);
        Done(page);
    }

    // Drawing --------------------------------------------------------------------------------------------------

    /// <summary>The instrument's look, made once per theme and scale and kept: a frame draws it with a transform.</summary>
    sealed class DeskArt
    {
        public required Geometry Ticks;
        public required List<(FormattedText Text, Point At)> Labels;
    }

    DeskArt? _rulerArt, _protractorArt;
    (float Zoom, float Length, float Width, IBrush Ink)? _rulerArtFor;
    (float Radius, IBrush Ink)? _protractorArtFor;

    static readonly Typeface DeskFace = new("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist Mono");
    static readonly BoxShadows DeskShadow = new(new BoxShadow { OffsetY = 6, Blur = 18, Color = Color.FromArgb(60, 0, 0, 0) });

    void DrawInstrument(DrawingContext context)
    {
        if (_deskDrawn == InstrumentKind.None || _deskShown <= 0.01) return;
        FitDesk();
        bool dark = App.Settings.Theme == ThemeMode.Dark;
        IBrush body = dark ? DarkBody : LightBody;
        IBrush ink = Resource("Text") ?? Brushes.Gray;
        IPen rim = new Pen(Resource("Line2") ?? Brushes.Gray, 1);
        // Grows a little into place as it fades in, from its middle.
        Gdi.PointF middle = _desk.Middle;
        double grow = 0.96 + 0.04 * _deskShown;
        using var fade = context.PushOpacity(Math.Clamp(_deskShown, 0, 1));
        using var scale = context.PushTransform(Matrix.CreateTranslation(-middle.X, -middle.Y) * Matrix.CreateScale(grow, grow) * Matrix.CreateTranslation(middle.X, middle.Y));
        switch (_deskDrawn)
        {
            case InstrumentKind.Ruler: DrawRuler(context, body, rim, ink); break;
            case InstrumentKind.Protractor: DrawProtractor(context, body, rim, ink); break;
            case InstrumentKind.Compass: DrawCompass(context, ink); break;
        }
        if (_deskLabel is { } label) DrawDeskLabel(context, label, _deskLabelAt);
    }

    static Matrix Placed(Gdi.PointF centre, float degrees) => Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(centre.X, centre.Y);

    void DrawRuler(DrawingContext context, IBrush body, IPen rim, IBrush ink)
    {
        float length = _desk.RulerLength, width = _desk.RulerWidth;
        if (_rulerArt is null || _rulerArtFor != (_desk.Zoom, length, width, ink))
        {
            _rulerArt = RulerArt(length, width, ink);
            _rulerArtFor = (_desk.Zoom, length, width, ink);
        }
        using (context.PushTransform(Placed(_desk.RulerCentre, _desk.RulerAngle)))
        {
            var box = new Rect(-length / 2, -width / 2, length, width);
            context.DrawRectangle(body, rim, new RoundedRect(box, 10), DeskShadow);
            context.DrawGeometry(null, new Pen(ink, 1), _rulerArt.Ticks);
            foreach (var (text, at) in _rulerArt.Labels) context.DrawText(text, at);
            float angle = Instruments.Settled(_desk.RulerAngle);
            if (angle != 0)
            {
                var degrees = new FormattedText($"{TiltOf(angle):0}°", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, DeskFace, 12, Accent);
                context.DrawText(degrees, new Point(-degrees.Width / 2, -degrees.Height / 2));
            }
        }
        DrawKnob(context, _desk.RulerKnob, "rotate");
        DrawKnob(context, _desk.RulerClose, "close");
    }

    /// <summary>Centimetres and millimetres along the top edge, inches in eighths along the bottom, from a little in from each end.</summary>
    DeskArt RulerArt(float length, float width, IBrush ink)
    {
        // The scales stop short of the ends, where their units are named.
        float half = length / 2, across = width / 2, start = -half + 14, end = half - 40, perMm = _desk.Millimetre;
        bool millimetres = perMm >= 3;
        var labels = new List<(FormattedText, Point)>();
        var ticks = new StreamGeometry();
        using (StreamGeometryContext g = ticks.Open())
        {
            void Line(double x, double y0, double y1)
            {
                g.BeginFigure(new Point(x, y0), false);
                g.LineTo(new Point(x, y1));
                g.EndFigure(false);
            }
            for (int mm = 0; start + mm * perMm <= end; mm++)
            {
                float x = start + mm * perMm;
                float tick = mm % 10 == 0 ? 16 : mm % 5 == 0 ? 11 : millimetres ? 6 : 0;
                if (tick == 0) continue;
                Line(x, -across, -across + tick);
                if (mm % 10 == 0) labels.Add(Centred((mm / 10).ToString(System.Globalization.CultureInfo.CurrentCulture), ink, x, -across + 26));
            }
            float perEighth = 72f / 8 * _desk.Zoom;
            for (int eighth = 0; start + eighth * perEighth <= end; eighth++)
            {
                float x = start + eighth * perEighth;
                float tick = eighth % 8 == 0 ? 16 : eighth % 4 == 0 ? 11 : eighth % 2 == 0 ? 8 : perEighth >= 4 ? 5 : 0;
                if (tick == 0) continue;
                Line(x, across, across - tick);
                if (eighth % 8 == 0) labels.Add(Centred((eighth / 8).ToString(System.Globalization.CultureInfo.CurrentCulture), ink, x, across - 26));
            }
        }
        labels.Add(Centred("CM", Resource("Text3") ?? ink, half - 20, -across + 26, 9));
        labels.Add(Centred("IN", Resource("Text3") ?? ink, half - 20, across - 26, 9));
        return new DeskArt { Ticks = ticks, Labels = labels };
    }

    static (FormattedText, Point) Centred(string text, IBrush ink, double x, double y, double size = 10.5)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, DeskFace, size, ink);
        return (formatted, new Point(x - formatted.Width / 2, y - formatted.Height / 2));
    }

    void DrawProtractor(DrawingContext context, IBrush body, IPen rim, IBrush ink)
    {
        float radius = _desk.ProtractorRadius;
        if (_protractorArt is null || _protractorArtFor != (radius, ink))
        {
            _protractorArt = ProtractorArt(radius, ink);
            _protractorArtFor = (radius, ink);
        }
        using (context.PushTransform(Placed(_desk.ProtractorCentre, _desk.ProtractorAngle)))
        {
            var outline = new StreamGeometry();
            using (StreamGeometryContext g = outline.Open())
            {
                g.BeginFigure(new Point(-radius, 20), true);
                g.LineTo(new Point(-radius, 0));
                g.ArcTo(new Point(radius, 0), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
                g.LineTo(new Point(radius, 20));
                g.EndFigure(true);
            }
            context.DrawGeometry(body, rim, outline);
            context.DrawGeometry(null, new Pen(ink, 1), _protractorArt.Ticks);
            foreach (var (text, at) in _protractorArt.Labels) context.DrawText(text, at);
            // The centre, in brass: where rays start.
            var cross = new Pen(Accent, 1.5);
            context.DrawLine(cross, new Point(-8, 0), new Point(8, 0));
            context.DrawLine(cross, new Point(0, -8), new Point(0, 8));
        }
        DrawKnob(context, _desk.ProtractorKnob, "rotate");
        DrawKnob(context, _desk.ProtractorClose, "close");
    }

    static DeskArt ProtractorArt(float radius, IBrush ink)
    {
        var labels = new List<(FormattedText, Point)>();
        var ticks = new StreamGeometry();
        using (StreamGeometryContext g = ticks.Open())
        {
            for (int degree = 0; degree <= 180; degree++)
            {
                double a = -degree * Math.PI / 180;
                float tick = degree % 10 == 0 ? 16 : degree % 5 == 0 ? 11 : 6;
                g.BeginFigure(new Point(radius * Math.Cos(a), radius * Math.Sin(a)), false);
                g.LineTo(new Point((radius - tick) * Math.Cos(a), (radius - tick) * Math.Sin(a)));
                g.EndFigure(false);
                if (degree % 10 != 0) continue;
                double label = radius - 30;
                labels.Add(Centred(degree.ToString(System.Globalization.CultureInfo.CurrentCulture), ink, label * Math.Cos(a), label * Math.Sin(a), radius < 140 ? 9 : 10.5));
            }
            // The inner guide arc and the base line.
            float inner = radius * 0.42f;
            g.BeginFigure(new Point(-inner, 0), false);
            g.ArcTo(new Point(inner, 0), new Size(inner, inner), 0, false, SweepDirection.Clockwise);
            g.EndFigure(false);
            g.BeginFigure(new Point(-radius, 0), false);
            g.LineTo(new Point(radius, 0));
            g.EndFigure(false);
        }
        return new DeskArt { Ticks = ticks, Labels = labels };
    }

    void DrawCompass(DrawingContext context, IBrush ink)
    {
        Gdi.PointF pin = _desk.Pin, pencil = _desk.PencilEnd;
        float radius = _desk.CompassRadius;
        context.DrawEllipse(null, new Pen(Accent, 1.2, new DashStyle([5, 4], 0)), new Point(pin.X, pin.Y), radius, radius);
        // The legs meet at a hinge above the middle, as a compass stands.
        var middle = new Point((pin.X + pencil.X) / 2.0, (pin.Y + pencil.Y) / 2.0);
        double a = (_desk.CompassAngle - 90) * Math.PI / 180;
        double rise = Math.Min(radius * 0.7, 150) + 20;
        // The hinge stands up the screen from the legs, whichever way round the compass has swung.
        double side = Math.Sin(a) > 0 ? -1 : 1;
        var hinge = new Point(middle.X + side * Math.Cos(a) * rise, middle.Y + side * Math.Sin(a) * rise);
        var leg = new Pen(ink, 5, lineCap: PenLineCap.Round);
        using (context.PushOpacity(0.75))
        {
            context.DrawLine(leg, hinge, new Point(pin.X, pin.Y));
            context.DrawLine(leg, hinge, new Point(pencil.X, pencil.Y));
        }
        context.DrawEllipse(Accent, null, hinge, 8, 8);
        context.DrawEllipse(ink, null, new Point(pencil.X, pencil.Y), 3, 3);
        DrawKnob(context, pin, "move");
        DrawKnob(context, pencil, "draw");
        DrawDeskLabel(context, _desk.Centimetres(radius), new Point(hinge.X + 14, hinge.Y - 12));
    }

    /// <summary>A knob to turn, move or close the instrument by: a small white glass button with its icon, upright whatever the turn.</summary>
    void DrawKnob(DrawingContext context, Gdi.PointF at, string icon)
    {
        double size = _desk.Touch ? 34 : 28;
        var box = new Rect(at.X - size / 2, at.Y - size / 2, size, size);
        // A soft shadow and a dark hairline, so the white knob shows on white paper too.
        context.DrawEllipse(DeskKnobShade, null, box.Center + new Vector(0, 1.5), size / 2 + 1.5, size / 2 + 1.5);
        context.DrawEllipse(DeskKnobFill, DeskKnobRim, box.Center, size / 2, size / 2);
        Icon.Draw(context, icon, box.Deflate(size * 0.24), DeskKnobInk);
    }

    // The instrument's body: a frosted, see-through sheet, as the app's other glass.
    static readonly IBrush LightBody = new SolidColorBrush(Color.FromArgb(214, 0xFB, 0xFA, 0xF6));
    static readonly IBrush DarkBody = new SolidColorBrush(Color.FromArgb(222, 0x1E, 0x1E, 0x22));
    static readonly IBrush DeskKnobFill = new SolidColorBrush(Color.FromArgb(242, 255, 255, 255));
    static readonly IBrush DeskKnobShade = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0));
    static readonly IPen DeskKnobRim = new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 1);
    static readonly IBrush DeskKnobInk = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2E));
    static readonly IBrush LabelFill = new SolidColorBrush(Color.FromArgb(235, 0x18, 0x18, 0x1C));

    /// <summary>A small dark capsule with what the instrument measures: a length, an angle, a radius.</summary>
    static void DrawDeskLabel(DrawingContext context, string text, Point at)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, DeskFace, 12, Brushes.White);
        var box = new Rect(at.X, at.Y, formatted.Width + 16, formatted.Height + 8);
        context.DrawRectangle(LabelFill, null, new RoundedRect(box, box.Height / 2));
        context.DrawText(formatted, new Point(box.X + 8, box.Y + 4));
    }
}
