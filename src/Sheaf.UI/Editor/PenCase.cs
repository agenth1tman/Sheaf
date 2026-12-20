using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Shared.Design;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// The pen case set into the dock (the layout picked in phase 9l): the kept pens standing as pens in their colour and kind,
/// only their tips showing, the chosen one risen above the dock's edge while the pen is the tool. Tap a pen to pick
/// it; tap the chosen pen again to edit it in place; drag a pen sideways to move it in the case. Each pen rises and
/// settles on a spring, and the others make room on one while a pen is dragged.
/// </summary>
public sealed class PenCase : Control
{
    const double Gap = 6, Pitch = PenArt.Width + Gap, Edge = 6, Slop = 6;
    // How far down each pen stands: at rest its tip is this far below the case's top; risen, above it.
    const double Rest = 16, Hover = 11, Risen = -6;

    static readonly IBrush Shade = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));

    readonly List<(string Art, Color Ink)> _pens = [];
    readonly List<SpringMotion> _lift = [], _shift = [];
    int _chosen, _hover = -1, _pressed = -1, _dragTo = -1;
    bool _active = true, _dragging;
    double _pressX, _dragX;

    public PenCase()
    {
        ClipToBounds = false;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, "Pen Case");
    }

    /// <summary>
    /// On a phone the case shows only the chosen pen (a button beside it opens the whole case): it takes the room of one
    /// pen, a tap on it picks or edits it, and it can't be dragged.
    /// </summary>
    public bool Folded
    {
        get => _folded;
        set
        {
            if (_folded == value) return;
            _folded = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    bool _folded;

    /// <summary>A pen was tapped: pick it (its index).</summary>
    public event EventHandler<int>? Picked;

    /// <summary>The chosen pen was tapped again while it is the tool: open its settings.</summary>
    public event EventHandler<int>? EditRequested;

    /// <summary>A pen was dragged to another place: from, to.</summary>
    public event EventHandler<(int From, int To)>? Moved;

    /// <summary>Sets the pens shown: their drawings and inks, the chosen one, and whether the pen is the tool now.</summary>
    public void Show(IReadOnlyList<(string Art, Color Ink)> pens, int chosen, bool active)
    {
        bool sameCount = pens.Count == _pens.Count;
        _pens.Clear();
        _pens.AddRange(pens);
        _chosen = chosen;
        _active = active;
        if (!sameCount)
        {
            _lift.Clear();
            _shift.Clear();
            for (int i = 0; i < pens.Count; i++)
            {
                _lift.Add(new SpringMotion(this, MotionTokens.Settle, _ => InvalidateVisual(), Rest));
                _shift.Add(new SpringMotion(this, MotionTokens.Snappy, _ => InvalidateVisual()));
            }
            InvalidateMeasure();
        }
        Settle();
        InvalidateVisual();
    }

    /// <summary>The middle of a pen's place, for anchoring its settings above it.</summary>
    public Point PenCentre(int index) => new(Edge + SlotOf(index) * Pitch + PenArt.Width / 2, 0);

    protected override Size MeasureOverride(Size availableSize) =>
        new(Edge * 2 + (_folded ? 1 : _pens.Count) * Pitch - Gap, double.IsInfinity(availableSize.Height) ? 74 : availableSize.Height);

    /// <summary>The pens shown, by index: all of them, or just the chosen one when folded.</summary>
    IEnumerable<int> Shown => _folded ? (_chosen >= 0 && _chosen < _pens.Count ? [_chosen] : []) : Enumerable.Range(0, _pens.Count);

    /// <summary>Where a shown pen stands, counted from the left.</summary>
    int SlotOf(int index) => _folded ? 0 : index;

    void Settle()
    {
        for (int i = 0; i < _lift.Count; i++)
        {
            double target = i == _chosen && _active ? Risen : i == _hover ? Hover : Rest;
            if (_dragging && i == _pressed) target = Risen - 4;
            _lift[i].Target = target;
        }
    }

    int IndexAt(double x) => _folded ? _chosen : (int)Math.Clamp(Math.Floor((x - Edge + Gap / 2) / Pitch), 0, Math.Max(0, _pens.Count - 1));

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        double x = e.GetPosition(this).X;
        // A pen pressed (and captured) until it is let go: moving it past the slop drags it.
        if (_pressed >= 0 && !_folded)
        {
            if (!_dragging && Math.Abs(x - _pressX) < Slop) return;
            _dragging = true;
            _dragX = x - _pressX;
            // The others make room where the dragged pen would go.
            _dragTo = Math.Clamp(_pressed + (int)Math.Round(_dragX / Pitch), 0, _pens.Count - 1);
            for (int i = 0; i < _shift.Count; i++)
            {
                if (i == _pressed) { _shift[i].Jump(_dragX); continue; }
                double room = _pressed < _dragTo && i > _pressed && i <= _dragTo ? -Pitch : _pressed > _dragTo && i < _pressed && i >= _dragTo ? Pitch : 0;
                _shift[i].Target = room;
            }
            Settle();
            return;
        }
        int hover = IndexAt(x);
        if (hover == _hover) return;
        _hover = e.Pointer.Type == PointerType.Mouse ? hover : -1;
        Settle();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = -1;
        Settle();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_pens.Count == 0) return;
        _pressX = e.GetPosition(this).X;
        _pressed = IndexAt(_pressX);
        _dragging = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed < 0) return;
        int pressed = _pressed, to = _dragTo;
        bool dragged = _dragging;
        _pressed = _dragTo = -1;
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (dragged)
        {
            // The others are already where they now stand; the dragged pen settles into its place from where it was let go.
            for (int i = 0; i < _shift.Count; i++) if (i != pressed) _shift[i].Jump(0);
            if (to != pressed)
            {
                double left = _shift[pressed].Value + (pressed - to) * Pitch;
                _shift[pressed].Jump(0);
                Moved?.Invoke(this, (pressed, to));
                _shift[to].Jump(left);
            }
            _shift[to].Target = 0;
            Settle();
            return;
        }
        if (pressed == _chosen && _active) EditRequested?.Invoke(this, pressed);
        else Picked?.Invoke(this, pressed);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pressed < 0) return;
        _pressed = _dragTo = -1;
        _dragging = false;
        foreach (SpringMotion shift in _shift) shift.Target = 0;
        Settle();
    }

    public override void Render(DrawingContext context)
    {
        // See-through but there: only what is drawn takes the pointer, and the gaps between the pens were dead (a press
        // there now goes to the nearest pen, as IndexAt allows).
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        // The pens stand in the case, going down into the dock's bottom edge (cut off exactly there, as in the mock-up,
        // rather than a little above it, which left them floating), and free to rise above its top.
        using (context.PushClip(new Rect(-4, -40, Bounds.Width + 8, Bounds.Height + 40)))
        {
            for (int pass = 0; pass < 2; pass++)
                foreach (int i in Shown)
                {
                    // The dragged pen is drawn last, over the others.
                    if ((pass == 1) != (_dragging && i == _pressed)) continue;
                    double x = Edge + SlotOf(i) * Pitch + (_shift.Count > i ? _shift[i].Value : 0), y = _lift.Count > i ? _lift[i].Value : Rest;
                    bool up = i == _chosen && _active || _dragging && i == _pressed;
                    using (context.PushTransform(Matrix.CreateTranslation(x, y)))
                    {
                        // A soft shadow under a pen that has risen: a few see-through layers, no blur, as the pen moves
                        // every frame and a blur redrawn each frame is what the motion rules forbid.
                        if (up)
                            for (int ring = 0; ring < 4; ring++)
                                context.DrawRectangle(Shade, null, new RoundedRect(new Rect(8 - ring * 1.5, 12 + ring * 1.5, PenArt.Width - 16 + ring * 3, PenArt.Height), 6 + ring));
                        PenArt.Draw(context, _pens[i].Art, _pens[i].Ink);
                    }
                }
        }
    }
}
