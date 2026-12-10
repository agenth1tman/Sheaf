using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Every page small, one under another, for wide screens: the page in view is marked, and a tap goes to a page.
/// The pictures are the canvas's own (<see cref="PageCanvas.PictureOf"/>), drawn small.
/// </summary>
public sealed class PageStrip : Control
{
    const double Pad = 12, Gap = 18, Label = 16;
    PageCanvas? _canvas;
    double _offset;
    readonly List<Rect> _tiles = [];
    static readonly IPen Chosen = new Pen(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), 2);

    public PageStrip()
    {
        ClipToBounds = true;
        Width = 140;
    }

    public void Follow(PageCanvas canvas)
    {
        _canvas = canvas;
        canvas.Scrolled += (_, _) => InvalidateVisual();
        canvas.Changed += (_, _) => InvalidateVisual();
        canvas.Laid += (_, _) =>
        {
            Lay();
            InvalidateVisual();
        };
        Lay();
    }

    void Lay()
    {
        _tiles.Clear();
        if (_canvas?.Document is not { } document) return;
        double width = Bounds.Width - 2 * Pad, y = Pad;
        if (width <= 0) return;
        foreach (PageEntry entry in document.Pages)
        {
            Gdi.SizeF size = PageOperations.DisplaySize(entry);
            double height = width * size.Height / Math.Max(1, size.Width);
            _tiles.Add(new Rect(Pad, y, width, height));
            y += height + Label + Gap;
        }
        _offset = Math.Clamp(_offset, 0, Math.Max(0, y - Bounds.Height));
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Lay();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_canvas?.Document is not { } document) return;
        var placed = new List<PlacedPicture>();
        int current = _canvas.CurrentPage;
        for (int i = 0; i < _tiles.Count && i < document.Pages.Count; i++)
        {
            Rect tile = _tiles[i].Translate(new Vector(0, -_offset));
            if (tile.Bottom < -Gap || tile.Top > Bounds.Height + Gap) continue;
            if (_canvas.PictureOf(i) is not { } picture) continue;
            var target = new SKRect((float)tile.Left, (float)tile.Top, (float)tile.Right, (float)tile.Bottom);
            placed.Add(new PlacedPicture(picture, PageDrawing.Transform(document.Pages[i], target), target));
        }
        var background = Application.Current?.Resources.TryGetResource("PanelColor", null, out object? value) == true && value is Color c
            ? new SKColor(c.R, c.G, c.B, c.A) : new SKColor(23, 23, 26);
        context.Custom(new PagesDrawing(new Rect(Bounds.Size), background, placed, null));
        IBrush text = Application.Current?.Resources.TryGetResource("Text2", null, out object? brush) == true && brush is IBrush b ? b : Brushes.Gray;
        for (int i = 0; i < _tiles.Count; i++)
        {
            Rect tile = _tiles[i].Translate(new Vector(0, -_offset));
            if (tile.Bottom < -Gap || tile.Top > Bounds.Height + Gap) continue;
            if (i == current) context.DrawRectangle(null, Chosen, tile.Inflate(3), 4, 4);
            var number = new FormattedText((i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist"), 11, text);
            context.DrawText(number, new Point(tile.Center.X - number.Width / 2, tile.Bottom + 3));
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double end = _tiles.Count == 0 ? 0 : _tiles[^1].Bottom + Label + Gap - Bounds.Height;
        _offset = Math.Clamp(_offset - e.Delta.Y * 60, 0, Math.Max(0, end));
        InvalidateVisual();
        e.Handled = true;
    }

    Point _pressAt;
    double _pressOffset;
    bool _dragging;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _pressAt = e.GetPosition(this);
        _pressOffset = _offset;
        _dragging = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!Equals(e.Pointer.Captured, this)) return;
        double dy = e.GetPosition(this).Y - _pressAt.Y;
        if (Math.Abs(dy) > 6) _dragging = true;
        if (!_dragging) return;
        double end = _tiles.Count == 0 ? 0 : _tiles[^1].Bottom + Label + Gap - Bounds.Height;
        _offset = Math.Clamp(_pressOffset - dy, 0, Math.Max(0, end));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (_dragging || _canvas is null) return;
        Point at = e.GetPosition(this) + new Vector(0, _offset);
        int page = _tiles.FindIndex(tile => tile.Inflate(new Thickness(4, 4, 4, Label)).Contains(at));
        if (page >= 0) _canvas.GoToPage(page);
    }
}
