using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Sheaf.UI.Controls;

/// <summary>
/// The edge of a side panel that can be dragged to make it wider or narrower: a strip a finger can catch, showing a
/// thin accent line while the pointer is over it or dragging. Reports how far it has been dragged since the press.
/// </summary>
public sealed class PanelGrip : Control
{
    double _pressX;
    bool _dragging;

    public PanelGrip()
    {
        Width = 10;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        Avalonia.Automation.AutomationProperties.SetName(this, "Resize Panel");
    }

    /// <summary>The drag's distance from where it was pressed, in DIPs (positive to the right).</summary>
    public event EventHandler<double>? Dragged;

    /// <summary>The drag ended: the width it left is the one to keep.</summary>
    public event EventHandler? Released;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Pointer.Type == PointerType.Mouse) return;
        _pressX = e.GetPosition(null).X;
        _dragging = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        Dragged?.Invoke(this, e.GetPosition(null).X - _pressX);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        End(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        End(null);
    }

    void End(IPointer? pointer)
    {
        if (!_dragging) return;
        _dragging = false;
        pointer?.Capture(null);
        Released?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // See-through, but there to be caught across its whole width.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (!_dragging && !IsPointerOver) return;
        IBrush line = this.TryFindResource("Accent", ActualThemeVariant, out object? found) && found is IBrush accent ? accent : Brushes.Gray;
        context.DrawRectangle(line, null, new Rect(Bounds.Width / 2 - 1, 0, 2, Bounds.Height));
    }
}
