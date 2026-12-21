using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>
/// What Sheaf's dialogs and sheets share (New Notebook, questions, Settings): the screen behind goes frosted and
/// dims, and a glass card comes up over it. On a wide screen the card rises a little and grows into place in the
/// middle; on a phone it is a sheet from the bottom with a grip, which follows the finger down and closes when let go
/// low enough or thrown. Opening and closing run on one spring, so either can be turned round mid-way.
/// </summary>
public abstract class Sheet : UserControl
{
    /// <summary>What the frost behind every sheet pictures (the main view's content); set by the main view.</summary>
    public static Visual? Behind { get; set; }

    readonly Image _frost = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    readonly Border _dim = new();
    readonly Border _grip = new() { Width = 36, Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.4, Margin = new Thickness(0, 0, 0, 8) };
    readonly TranslateTransform _move = new();
    readonly ScaleTransform _grow = new();
    readonly SpringMotion _shown;
    readonly VelocityTracker _speed = new();
    bool _phone, _closing, _dragging;
    int _opened;
    double _shownValue, _drag, _dragStart;
    double _width = 440;

    /// <summary>The sheet's card: frosted glass with continuous corners.</summary>
    protected SmoothBorder Card { get; }

    protected Sheet()
    {
        IsVisible = false;
        _grip.Bind(Border.BackgroundProperty, this.GetResourceObservable("Text2"));
        _dim.Bind(Border.BackgroundProperty, this.GetResourceObservable("Shadow"));
        Card = new SmoothBorder
        {
            Elevation = 3,
            ClipContent = true,
            BorderThickness = new Thickness(1),
            RenderTransform = new TransformGroup { Children = { _grow, _move } },
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
        };
        Card.Bind(SmoothBorder.BackgroundProperty, this.GetResourceObservable("Glass"));
        Card.Bind(SmoothBorder.BorderBrushProperty, this.GetResourceObservable("Line"));
        _dim.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Dismissed();
        };
        Card.PointerPressed += GripPressed;
        Card.PointerMoved += GripMoved;
        Card.PointerReleased += GripReleased;
        Card.PointerCaptureLost += (_, _) => { if (_dragging) LetGo(0); };
        base.Content = new Panel { Children = { _frost, _dim, Card } };
        _shown = new SpringMotion(this, MotionTokens.Settle, Show);
    }

    /// <summary>What the card holds; the grip is put above it on a phone.</summary>
    protected Control Body
    {
        set
        {
            _body = value;
            if (Card.Child is DockPanel old) old.Children.Clear();
            Card.Child = _footer is null ? new DockPanel { Children = { _grip, value } } : new DockPanel { Children = { _grip, _footer, value } };
        }
    }

    /// <summary>
    /// The card's buttons, kept at its foot outside the body's scrolling: with a phone's keyboard up the card is
    /// shorter than its body, and buttons inside the scroll ended under the keyboard, out of reach.
    /// </summary>
    protected Control Footer
    {
        set
        {
            _footer = value;
            // Its buttons' words wrap rather than being cut off where they share a phone's width with large text.
            value.Classes.Add("footer");
            DockPanel.SetDock(value, Dock.Bottom);
            value.Margin = new Thickness(0, 16, 0, 0);
            if (_body is not null) Body = _body;
        }
    }

    Control? _body, _footer;

    /// <summary>The card's width on a wide screen.</summary>
    protected double CardWidth
    {
        set
        {
            _width = value;
            Fit(_phone ? WidthClass.Compact : WidthClass.Expanded);
        }
    }

    public bool IsOpen => IsVisible && !_closing;

    public virtual void Fit(WidthClass width)
    {
        _phone = width == WidthClass.Compact;
        DockPanel.SetDock(_grip, Dock.Top);
        _grip.IsVisible = _phone;
        Card.Width = _phone ? double.NaN : _width;
        Card.HorizontalAlignment = _phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        Card.VerticalAlignment = _phone ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        Card.Margin = _phone ? new Thickness(8) : new Thickness(24);
        Card.CornerRadius = new CornerRadius(_phone ? 32 : 28);
        Card.Padding = _phone ? new Thickness(20, 10, 20, 24) : new Thickness(24);
        Card.MaxHeight = double.PositiveInfinity;
    }

    /// <summary>Opens the sheet: the screen behind frosts and the card comes up.</summary>
    protected void Present()
    {
        bool wasOpen = IsVisible && !_closing;
        _closing = false;
        IsHitTestVisible = true;
        if (!wasOpen)
        {
            _frost.Source = null;
            if (Behind is { } behind) TakeFrost(behind, ++_opened);
            if (!IsVisible) Still(true);
            _drag = 0;
            if (!IsVisible) _shown.Jump(0);
        }
        IsVisible = true;
        Moving(true);
        _shown.Target = 1;
    }

    // While a sheet moves, every frame draws the whole window again: the dim and the frost cover all of it. Drawn
    // afresh each time (Home's covers and words under the frost, the card's words through a clip, at a new size each
    // frame) that took 14 to 17 ms a frame at 1,400 by 900, three frames of a 200 Hz screen. So the screen behind is
    // kept as one picture for as long as any sheet is up, and the card as one picture while it moves: a frame is then
    // four pictures laid over each other. Still again, the card is drawn as itself, sharp.

    static int _sheetsUp;
    static readonly Avalonia.Media.BitmapCache BehindPicture = new();
    bool _still;

    void Still(bool on)
    {
        if (_still == on) return;
        _still = on;
        _sheetsUp += on ? 1 : -1;
        if (Behind is { } behind) behind.CacheMode = _sheetsUp > 0 ? BehindPicture : null;
    }

    readonly Avalonia.Media.BitmapCache _cardPicture = new();

    void Moving(bool on)
    {
        if (on == Card.CacheMode is not null) return;
        Card.CacheMode = on ? _cardPicture : null;
    }

    // The frost is taken by the compositor and blurred on a worker, so it comes a frame or two after the card starts
    // rising, while its opacity is still near nothing; one that comes after the sheet closed (or opened again) is dropped.
    async void TakeFrost(Visual behind, int opened)
    {
        Bitmap? frost;
        try
        {
            frost = await Backdrop.FrostAsync(behind);
        }
        catch (Exception ex)
        {
            Shared.ActivityLog.Error("frosting the screen behind a sheet", ex);
            frost = opened == _opened && IsVisible ? Backdrop.Frost(behind) : null;
        }
        if (opened == _opened && IsVisible && !_closing) _frost.Source = frost;
        else frost?.Dispose();
    }

    /// <summary>Closes the sheet with its motion; it stops taking input at once.</summary>
    public void Close()
    {
        if (!IsVisible || _closing) return;
        _closing = true;
        IsHitTestVisible = false;
        Moving(true);
        _shown.Target = 0;
        if (Motion.Reduced) Finish();
    }

    /// <summary>The sheet was put aside (the dim tapped, or dragged down): as Cancel, by default.</summary>
    protected virtual void Dismissed() => Close();

    void Show(double value)
    {
        _shownValue = value;
        double v = Math.Clamp(value, 0, 1);
        double height = Math.Max(1, Card.Bounds.Height + Card.Margin.Bottom);
        double dragged = Math.Max(0, _drag) / height;
        _frost.Opacity = _dim.Opacity = v * (1 - dragged);
        _dim.Opacity *= 0.28;
        if (_phone)
        {
            Card.Opacity = 1;
            _grow.ScaleX = _grow.ScaleY = 1;
            _move.Y = (1 - value) * (height + 24) + _drag;
        }
        else
        {
            Card.Opacity = v;
            _grow.ScaleX = _grow.ScaleY = 0.94 + 0.06 * value;
            _move.Y = (1 - value) * 18;
        }
        if (_closing && value <= 0.001) Finish();
        // Settled open (the spring ends exactly on 1): the card is drawn as itself again.
        else if (!_closing && !_dragging && value == 1 && _drag == 0) Moving(false);
    }

    void Finish()
    {
        _closing = false;
        IsVisible = false;
        Moving(false);
        Still(false);
        _frost.Source = null;
        _drag = 0;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The sheet finished closing.</summary>
    public event EventHandler? Closed;

    // A phone's sheet follows the finger down from its top (the grip and the title).

    void GripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_phone || _closing || e.GetPosition(Card).Y > 64) return;
        _dragging = true;
        _dragStart = e.GetPosition(this).Y - _drag;
        _speed.Clear();
        _speed.Add(e.Timestamp / 1000.0, _drag);
        Moving(true);
        _shown.Catch();
        e.Pointer.Capture(Card);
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
        double height = Math.Max(1, Card.Bounds.Height + Card.Margin.Bottom + 24);
        // Where it would come to rest: past a third of the way down, or thrown down, it closes.
        double rest = _drag + speed * MotionTokens.ThrowProjection;
        // The drag becomes part of the spring's travel, so it carries on from where the finger left it.
        double value = Math.Clamp(1 - _drag / height, 0, 1.05);
        _drag = 0;
        _shown.Jump(value);
        _shown.Throw(value, -speed / height);
        if (rest > height / 3 && speed > -200) Dismissed();
        else _shown.Target = 1;
    }
}
