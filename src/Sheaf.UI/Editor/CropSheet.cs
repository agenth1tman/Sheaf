using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Sheaf.Shared.Editing;
using Sheaf.UI.Views;

namespace Sheaf.UI.Editor;

/// <summary>
/// Crops a picture: a box over it to drag by its edges, corners or middle. A card in the middle on a wide screen, a
/// sheet from the bottom on a phone, like the app's other questions. The part kept comes back from
/// <see cref="AskAsync"/> in fractions of the picture, or null when cancelled.
/// </summary>
public sealed class CropSheet : UserControl
{
    readonly CropBox _box = new();
    readonly Button _crop = new() { Classes = { "primary" }, Content = "Crop" };
    readonly Button _cancel = new() { Content = "Cancel" };
    readonly Button _reset = new() { Content = "Keep All" };
    readonly Border _card;
    TaskCompletionSource<Gdi.RectangleF?>? _waiting;

    public CropSheet()
    {
        IsVisible = false;
        var title = new TextBlock { Text = "Crop Picture", Classes = { "heading" } };
        var detail = new TextBlock { Text = "Drag the edges or corners to choose what to keep.", Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto") };
        buttons.Children.Add(_reset);
        Grid.SetColumn(_cancel, 2);
        buttons.Children.Add(_cancel);
        Grid.SetColumn(_crop, 4);
        buttons.Children.Add(_crop);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 12 };
        layout.Children.Add(title);
        Grid.SetRow(detail, 1);
        layout.Children.Add(detail);
        Grid.SetRow(_box, 2);
        layout.Children.Add(_box);
        Grid.SetRow(buttons, 3);
        layout.Children.Add(buttons);
        _card = new Border { Classes = { "card" }, Padding = new Thickness(20), Child = layout };
        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
        dim.PointerPressed += (_, _) => Finish(null);
        Content = new Panel { Children = { dim, _card } };
        AutomationProperties.SetName(_box, "Part to Keep");
        _crop.Click += (_, _) => Finish(_box.Part);
        _cancel.Click += (_, _) => Finish(null);
        _reset.Click += (_, _) => _box.Part = CropFrame.All;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(null);
            else if (e.Key == Key.Enter) Finish(_box.Part);
            else return;
            e.Handled = true;
        };
        Fit(WidthClass.Expanded);
    }

    public void Fit(WidthClass width)
    {
        bool phone = width == WidthClass.Compact;
        _card.Width = phone ? double.NaN : 560;
        _card.Height = phone ? double.NaN : 520;
        _card.MaxHeight = phone ? 560 : double.PositiveInfinity;
        _card.Margin = phone ? default : new Thickness(24);
        _card.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _card.VerticalAlignment = phone ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        _card.CornerRadius = phone ? new CornerRadius(12, 12, 0, 0) : new CornerRadius(8);
        _box.MinHeight = phone ? 260 : 200;
        foreach (Button button in new[] { _crop, _cancel, _reset }) button.MinHeight = phone ? 44 : 32;
    }

    public bool IsOpen => _waiting is not null;

    /// <summary>Asks what part of <paramref name="picture"/> to keep; null when cancelled.</summary>
    public Task<Gdi.RectangleF?> AskAsync(byte[] picture)
    {
        _waiting?.TrySetResult(null);
        try
        {
            // A screen's worth of pixels is plenty to choose from, and keeps a huge photo out of memory.
            using var stream = new MemoryStream(picture);
            _box.Picture = Bitmap.DecodeToWidth(stream, 1600);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ActivityLog.Error("reading a picture to crop", ex);
            return Task.FromResult<Gdi.RectangleF?>(null);
        }
        _box.Part = CropFrame.All;
        IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _crop.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        _waiting = new TaskCompletionSource<Gdi.RectangleF?>();
        return _waiting.Task;
    }

    /// <summary>Puts the question aside, as Cancel would (Back on Android).</summary>
    public void Cancel() => Finish(null);

    void Finish(Gdi.RectangleF? part)
    {
        IsVisible = false;
        TaskCompletionSource<Gdi.RectangleF?>? waiting = _waiting;
        _waiting = null;
        _box.Picture?.Dispose();
        _box.Picture = null;
        waiting?.TrySetResult(part is { } kept && CropFrame.IsWhole(kept) ? null : part);
    }
}

/// <summary>The picture, fitted, with the part to keep shown clear and the rest dimmed, and handles to drag.</summary>
public sealed class CropBox : Control
{
    const double Handle = 10;
    Gdi.RectangleF _part = CropFrame.All;
    CropEdges _holding;
    Point _from;
    Gdi.RectangleF _start;

    public CropBox()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public Bitmap? Picture { get; set; }

    public Gdi.RectangleF Part
    {
        get => _part;
        set
        {
            _part = value;
            InvalidateVisual();
        }
    }

    /// <summary>Where the picture sits, fitted inside the control.</summary>
    Rect Fitted()
    {
        if (Picture is null || Bounds.Width <= 0 || Bounds.Height <= 0) return default;
        double inset = Handle;
        double scale = Math.Min((Bounds.Width - inset * 2) / Picture.Size.Width, (Bounds.Height - inset * 2) / Picture.Size.Height);
        double width = Picture.Size.Width * scale, height = Picture.Size.Height * scale;
        return new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
    }

    Rect Kept(Rect picture) => new(picture.X + _part.X * picture.Width, picture.Y + _part.Y * picture.Height, _part.Width * picture.Width, _part.Height * picture.Height);

    public override void Render(DrawingContext context)
    {
        Rect picture = Fitted();
        if (Picture is null || picture.Width <= 0) return;
        // On white, as on a page: a dark logo on a see-through picture would vanish on the dark card.
        context.FillRectangle(Brushes.White, picture);
        context.DrawImage(Picture, new Rect(Picture.Size), picture);
        Rect kept = Kept(picture);
        var dim = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));
        context.FillRectangle(dim, new Rect(picture.Left, picture.Top, picture.Width, kept.Top - picture.Top));
        context.FillRectangle(dim, new Rect(picture.Left, kept.Bottom, picture.Width, picture.Bottom - kept.Bottom));
        context.FillRectangle(dim, new Rect(picture.Left, kept.Top, kept.Left - picture.Left, kept.Height));
        context.FillRectangle(dim, new Rect(kept.Right, kept.Top, picture.Right - kept.Right, kept.Height));
        context.DrawRectangle(new Pen(Brushes.White, 1.5), kept);
        // Thirds, to line things up by.
        var thirds = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)), 0.75);
        for (int i = 1; i < 3; i++)
        {
            context.DrawLine(thirds, new Point(kept.X + kept.Width * i / 3, kept.Top), new Point(kept.X + kept.Width * i / 3, kept.Bottom));
            context.DrawLine(thirds, new Point(kept.Left, kept.Y + kept.Height * i / 3), new Point(kept.Right, kept.Y + kept.Height * i / 3));
        }
        var handle = new Pen(Brushes.White, 4, lineCap: PenLineCap.Round);
        double arm = Math.Min(18, Math.Min(kept.Width, kept.Height) / 3);
        foreach (Point corner in new[] { kept.TopLeft, kept.TopRight, kept.BottomRight, kept.BottomLeft })
        {
            double dx = corner.X == kept.Left ? arm : -arm, dy = corner.Y == kept.Top ? arm : -arm;
            context.DrawLine(handle, corner, corner + new Point(dx, 0));
            context.DrawLine(handle, corner, corner + new Point(0, dy));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Rect picture = Fitted();
        if (picture.Width <= 0) return;
        Point at = e.GetPosition(this);
        // A finger needs more room to land on an edge than a mouse does.
        double reach = e.Pointer.Type == PointerType.Mouse ? 10 : 22;
        _holding = CropFrame.HandleAt(_part, new Gdi.PointF((float)((at.X - picture.X) / picture.Width), (float)((at.Y - picture.Y) / picture.Height)),
            (float)(reach / picture.Width), (float)(reach / picture.Height));
        if (_holding == CropEdges.None) return;
        _from = at;
        _start = _part;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_holding == CropEdges.None) return;
        Rect picture = Fitted();
        Point at = e.GetPosition(this);
        Part = CropFrame.Drag(_start, _holding, (float)((at.X - _from.X) / picture.Width), (float)((at.Y - _from.Y) / picture.Height));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _holding = CropEdges.None;
        e.Pointer.Capture(null);
    }

    /// <summary>Arrow keys move the box; with Shift they move its right and bottom edges, to size it.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        (float dx, float dy) = e.Key switch { Key.Left => (-0.01f, 0f), Key.Right => (0.01f, 0f), Key.Up => (0f, -0.01f), Key.Down => (0f, 0.01f), _ => (0f, 0f) };
        if (dx == 0 && dy == 0) return;
        Part = CropFrame.Drag(_part, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? CropEdges.Right | CropEdges.Bottom : CropEdges.Whole, dx, dy);
        e.Handled = true;
    }
}
