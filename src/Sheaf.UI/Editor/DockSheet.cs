using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Sheaf.Shared.Design;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// A phone's sheet over the dock, for the pen's settings, the brushes and Brush Studio: it comes up from the foot of
/// the screen with a grip, follows the finger down from its top and closes when let go low enough or thrown, and a
/// tap on the page above it puts it away.
/// <para>
/// It is part of the editor rather than a popover, and what it shows can be kept in it between openings: a popover
/// is put together as it opens (its content joined to the window, styled, given its templates and laid out), which
/// held a phone's screen for a few hundred milliseconds between the tap and the first frame of its rise. Kept
/// content has all that done, so opening is only the rise.
/// </para>
/// <para>
/// Nothing hidden is laid out or given its templates, so content is made ready where it can't be seen instead
/// (<see cref="Keep"/>): the closed sheet under the page for a moment, or under what an open sheet shows.
/// </para>
/// </summary>
public sealed class DockSheet : UserControl
{
    readonly Border _dim = new() { Opacity = 0 };
    readonly Border _grip = new() { Width = 36, Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.4, Margin = new Thickness(0, 0, 0, 10) };
    readonly OneOf _host = new();
    readonly SmoothBorder _card;
    readonly TranslateTransform _move = new();
    readonly SpringMotion _shown;
    readonly VelocityTracker _speed = new();
    // While it moves the card is one picture; still, it is drawn as itself, sharp.
    readonly BitmapCache _picture = new();
    // Content shown once (Brush Studio, made for one brush): let go when the sheet closes.
    readonly HashSet<Control> _passing = [];
    bool _up, _closing, _dragging, _under;
    double _shownValue, _drag, _dragStart;

    public DockSheet()
    {
        IsVisible = false;
        _grip.Bind(Border.BackgroundProperty, this.GetResourceObservable("Text2"));
        _dim.Bind(Border.BackgroundProperty, this.GetResourceObservable("Shadow"));
        DockPanel.SetDock(_grip, Dock.Top);
        // No shadow of its own: the page behind is dimmed, and a shadow the size of the sheet was blurred afresh on
        // the screen's thread for each height it took (a fifth of a second as the brushes first showed).
        _card = new SmoothBorder
        {
            ClipContent = true,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(30),
            Padding = new Thickness(16, 10, 16, 12),
            Margin = new Thickness(8, 8, 8, 8),
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransform = _move,
            Child = new DockPanel { Children = { _grip, _host } },
        };
        _card.Bind(SmoothBorder.BackgroundProperty, this.GetResourceObservable("GlassSheet"));
        _card.Bind(SmoothBorder.BorderBrushProperty, this.GetResourceObservable("Line"));
        _dim.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        _card.PointerPressed += GripPressed;
        _card.PointerMoved += GripMoved;
        _card.PointerReleased += GripReleased;
        _card.PointerCaptureLost += (_, _) => { if (_dragging) LetGo(0); };
        Content = new Panel { Children = { _dim, _card } };
        _shown = new SpringMotion(this, MotionTokens.Settle, Show);
    }

    /// <summary>Open, and not on its way out.</summary>
    public bool IsOpen => _up && !_closing;

    /// <summary>What it shows while open.</summary>
    public Control? Showing => IsOpen ? _host.Current : null;

    /// <summary>The room inside the card for what it shows, in a view of this size with this much kept clear at the top.</summary>
    public static Size RoomIn(Size view, double top) =>
        new(Math.Max(200, view.Width - 16 - 34), Math.Max(160, view.Height - top - 16 - 24 - 15));

    /// <summary>How much of the view's top stays clear of the sheet (the top bar).</summary>
    public double TopClear
    {
        get => _card.Margin.Top - 8;
        set
        {
            if (Math.Abs(value - TopClear) > 0.5) _card.Margin = new Thickness(8, value + 8, 8, 8);
        }
    }

    /// <summary>It finished closing.</summary>
    public event EventHandler? Closed;

    /// <summary>
    /// Keeps <paramref name="content"/> in the sheet and makes it ready out of sight: joined to the window, styled,
    /// given its templates and laid out ahead (at a quiet moment), so showing it later costs only the sheet's rise.
    /// It may go on being built meanwhile, a part at a time; <see cref="Rest"/> ends the making ready.
    /// </summary>
    /// <remarks>
    /// With the sheet closed, the whole sheet lies under the page (which covers it) until <see cref="Rest"/>; with
    /// it open, the content lies under what the sheet shows, which must cover it.
    /// </remarks>
    public void Keep(Control content)
    {
        if (_host.Children.Contains(content)) return;
        content.IsHitTestVisible = false;
        _host.Children.Insert(0, content);
        if (_up) return;
        foreach (Control other in _host.Children) other.IsVisible = other == content;
        _host.Current = content;
        _under = true;
        ZIndex = -1;
        IsHitTestVisible = false;
        _move.Y = 0;
        _dim.Opacity = 0;
        IsVisible = true;
        // As one picture, as it will be while it rises: the first of those costs the render thread most.
        Moving(true);
    }

    /// <summary>What was being made ready is ready: it is hidden until shown.</summary>
    public void Rest()
    {
        if (_under && !_up)
        {
            IsVisible = false;
            ZIndex = 0;
            Moving(false);
        }
        _under = false;
        foreach (Control other in _host.Children)
            if (!_up || other != _host.Current) other.IsVisible = false;
    }

    /// <summary>Lets kept content go (made afresh for another size).</summary>
    public void Drop(Control content)
    {
        if (_host.Current == content) _host.Current = null;
        _host.Children.Remove(content);
    }

    /// <summary>Opens the sheet on <paramref name="content"/>, or changes what an open sheet shows.</summary>
    /// <param name="keep">Whether the content stays in the sheet after it closes, for next time.</param>
    public void Show(Control content, bool keep = true)
    {
        if (!_host.Children.Contains(content)) _host.Children.Add(content);
        foreach (Control other in _host.Children) other.IsVisible = other == content;
        content.IsHitTestVisible = true;
        if (!keep) _passing.Add(content);
        _host.Current = content;
        if (_under)
        {
            // Still under the page from being made ready: from here on a sheet as any other.
            _under = false;
            ZIndex = 0;
            IsVisible = false;
        }
        bool wasOpen = IsOpen;
        _closing = false;
        IsHitTestVisible = true;
        if (!_up)
        {
            _drag = 0;
            _shown.Jump(0);
            Show(0);
            _up = true;
            IsVisible = true;
        }
        if (wasOpen && _shownValue == 1) return;
        if (Motion.Reduced)
        {
            _shown.Jump(1);
            Show(1);
            return;
        }
        Moving(true);
        _shown.Target = 1;
    }

    /// <summary>Closes the sheet with its motion; it stops taking input at once.</summary>
    public void Close()
    {
        if (!_up || _closing) return;
        _closing = true;
        IsHitTestVisible = false;
        if (Motion.Reduced)
        {
            Finish();
            return;
        }
        Moving(true);
        _shown.Target = 0;
    }

    void Moving(bool on)
    {
        if (on == _card.CacheMode is not null) return;
        _card.CacheMode = on ? _picture : null;
    }

    void Show(double value)
    {
        if (_under) return;
        _shownValue = value;
        double height = Math.Max(1, _card.Bounds.Height + _card.Margin.Bottom);
        // Before its first layout the card has no height yet: far enough down whatever it turns out to be.
        if (_card.Bounds.Height <= 0) height = Math.Max(height, Bounds.Height);
        double dragged = Math.Max(0, _drag) / height;
        _dim.Opacity = Math.Clamp(value, 0, 1) * (1 - dragged) * 0.28;
        _move.Y = (1 - value) * (height + 24) + _drag;
        if (_closing && value <= 0.001) Finish();
        // Settled open (the spring ends exactly on 1): the card is drawn as itself again.
        else if (!_closing && !_dragging && value == 1 && _drag == 0) Moving(false);
    }

    void Finish()
    {
        _closing = false;
        _up = false;
        IsVisible = false;
        Moving(false);
        _drag = 0;
        foreach (Control passing in _passing) Drop(passing);
        _passing.Clear();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    // The sheet follows the finger down from its top (the grip and the heading under it).

    void GripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_closing || e.GetPosition(_card).Y > 56 || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        _dragging = true;
        _dragStart = e.GetPosition(this).Y - _drag;
        _speed.Clear();
        _speed.Add(e.Timestamp / 1000.0, _drag);
        Moving(true);
        _shown.Catch();
        e.Pointer.Capture(_card);
        e.Handled = true;
    }

    void GripMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        double y = e.GetPosition(this).Y - _dragStart;
        // Upwards it barely gives; downwards it follows the finger.
        _drag = y >= 0 ? y : -Rubber.Band(-y, Bounds.Height) * 0.25;
        _speed.Add(e.Timestamp / 1000.0, _drag);
        Show(_shownValue);
        e.Handled = true;
    }

    void GripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        // Let go before the capture is: releasing it raises capture lost, which would let go again with no speed.
        LetGo(_speed.Speed(e.Timestamp / 1000.0));
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    void LetGo(double speed)
    {
        _dragging = false;
        double height = Math.Max(1, _card.Bounds.Height + _card.Margin.Bottom + 24);
        // Where it would come to rest: past a third of the way down, or thrown down, it closes.
        double rest = _drag + speed * MotionTokens.ThrowProjection;
        // The drag becomes part of the spring's travel, so it carries on from where the finger left it.
        double value = Math.Clamp(1 - _drag / height, 0, 1.05);
        _drag = 0;
        _shown.Jump(value);
        _shown.Throw(value, -speed / height);
        if (rest > height / 3 && speed > -200)
        {
            _closing = true;
            IsHitTestVisible = false;
            _shown.Target = 0;
        }
        else _shown.Target = 1;
    }

    /// <summary>Holds everything kept in the sheet, each in the same room, and is the size of the one showing.</summary>
    sealed class OneOf : Panel
    {
        Control? _current;

        public Control? Current
        {
            get => _current;
            set
            {
                _current = value;
                InvalidateMeasure();
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            Size size = default;
            foreach (Control child in Children)
            {
                child.Measure(availableSize);
                if (child == _current) size = child.DesiredSize;
            }
            return size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (Control child in Children) child.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }
}
