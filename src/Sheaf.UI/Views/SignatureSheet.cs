using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;
using SkiaSharp;

namespace Sheaf.UI.Views;

/// <summary>
/// A white pad to sign on with a pen, a finger or the mouse, above a line. Its presses are its own, so on a phone the
/// sheet under it doesn't follow the finger down while signing.
/// </summary>
sealed class SignaturePad : Control
{
    readonly List<List<Point>> _strokes = [];
    IPointer? _drawing;
    static readonly IBrush Paper = Brushes.White;
    static readonly IPen Line = new Pen(new SolidColorBrush(Color.FromRgb(0xD4, 0xD4, 0xD8)), 1);
    static readonly IBrush Hint = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A));

    public SignaturePad()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        AutomationProperties.SetName(this, "Signature pad");
        AutomationProperties.SetHelpText(this, "Sign with a pen, a finger or the mouse. To sign without drawing, choose Type or Image.");
    }

    /// <summary>The pad's line width, in DIPs.</summary>
    public const double LineWidth = 3;

    public event EventHandler? Changed;

    public Color Ink
    {
        get => _ink;
        set
        {
            _ink = value;
            _pen = null;
            InvalidateVisual();
        }
    }

    Color _ink = Colors.Black;
    IPen? _pen;

    public IReadOnlyList<IReadOnlyList<Gdi.PointF>> Strokes => [.. _strokes.Select(stroke => (IReadOnlyList<Gdi.PointF>)[.. stroke.Select(p => new Gdi.PointF((float)p.X, (float)p.Y))])];

    public bool IsEmpty => _strokes.Count == 0;

    public void Clear()
    {
        _strokes.Clear();
        InvalidateVisual();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Handled = true;
        if (_drawing is not null || (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)) return;
        _drawing = e.Pointer;
        e.Pointer.Capture(this);
        _strokes.Add([e.GetPosition(this)]);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drawing != e.Pointer) return;
        e.Handled = true;
        foreach (PointerPoint point in e.GetIntermediatePoints(this))
        {
            Point at = point.Position;
            List<Point> stroke = _strokes[^1];
            if (Math.Abs(at.X - stroke[^1].X) + Math.Abs(at.Y - stroke[^1].Y) >= 0.75) stroke.Add(at);
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drawing != e.Pointer) return;
        e.Handled = true;
        _drawing = null;
        e.Pointer.Capture(null);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drawing != e.Pointer) return;
        _drawing = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    FormattedText? _hint;
    (double Scale, bool Bold) _hintFor;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Paper, null, bounds, 14, 14);
        // The hint follows the system's text size and bold text, as the app's own words do; the line rises to make room.
        // Made once for each size (the pad draws again at every move of the pen).
        if (_hint is null || _hintFor != (Sheaf.UI.Theme.TextLook.Scale, Sheaf.UI.Theme.TextLook.Bold))
        {
            _hintFor = (Sheaf.UI.Theme.TextLook.Scale, Sheaf.UI.Theme.TextLook.Bold);
            _hint = new FormattedText("Sign above the line", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Sheaf.UI.Theme.TextLook.Sans, FontStyle.Normal, Sheaf.UI.Theme.TextLook.Bold ? FontWeight.SemiBold : FontWeight.Normal), Math.Round(12 * Sheaf.UI.Theme.TextLook.Scale), Hint);
        }
        FormattedText hint = _hint;
        double baseline = bounds.Height - Math.Max(36, hint.Height + 16), inset = 24;
        context.DrawLine(Line, new Point(inset, baseline), new Point(bounds.Width - inset, baseline));
        if (_strokes.Count == 0) context.DrawText(hint, new Point((bounds.Width - hint.Width) / 2, baseline + 8));
        _pen ??= new Pen(new SolidColorBrush(_ink), LineWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (List<Point> stroke in _strokes)
        {
            if (stroke.Count == 1)
            {
                context.DrawEllipse(_pen.Brush, null, stroke[0], LineWidth / 2, LineWidth / 2);
                continue;
            }
            // Through the middles of the points, so a quick stroke's corners come out as curves.
            var geometry = new StreamGeometry();
            using (StreamGeometryContext g = geometry.Open())
            {
                g.BeginFigure(stroke[0], isFilled: false);
                for (int i = 1; i < stroke.Count - 1; i++)
                    g.QuadraticBezierTo(stroke[i], new Point((stroke[i].X + stroke[i + 1].X) / 2, (stroke[i].Y + stroke[i + 1].Y) / 2));
                g.LineTo(stroke[^1]);
                g.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, _pen, geometry);
        }
    }
}

/// <summary>
/// Makes the signature Fill &amp; Sign places: drawn on a pad, a name typed in a handwriting font, or a picture of a
/// real one, in black or blue. Sheaf keeps it on this device only (<see cref="SignatureStore"/>). A frosted card, or a
/// sheet on a phone.
/// </summary>
public sealed class SignatureSheet : Sheet
{
    enum Way { Draw, Type, Picture }

    readonly SignaturePad _pad = new() { Height = 170 };
    readonly TextBox _name = new() { PlaceholderText = "Your name", MaxLength = 80 };
    readonly Image _typed = new() { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Image _picture = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12) };
    readonly TextBlock _typedEmpty = new() { Text = "Type your name above.", Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _pictureEmpty = new() { Text = "Choose a photo or scan of your signature.", Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
    readonly Border _typedCard, _pictureCard;
    readonly Control _drawPart, _typePart, _picturePart;
    readonly Button _draw, _type, _image, _clear, _choose;
    readonly RadioButton[] _inks;
    // A picture keeps its own colours: the inks are for drawing and typing.
    readonly StackPanel _inkRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly TextBlock _error = new() { Classes = { "small" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    readonly Button _save = new() { Classes = { "primary" }, Content = "Save Signature" };
    readonly Button _cancel = new() { Content = "Cancel" };
    readonly Grid _buttons = new() { ColumnSpacing = 8 };
    Way _way = Way.Draw;
    int _ink = Signatures.Inks[0].Argb;
    PageObject? _picked;
    TaskCompletionSource<PageObject?>? _waiting;

    public SignatureSheet()
    {
        // The way to sign is chosen as the editor's strip chooses a tool's mode: the chosen one on a soft accent pill (Show).
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<Button>().Class("segment"))
        {
            Setters =
            {
                new Avalonia.Styling.Setter(Button.PaddingProperty, new Thickness(12, 4)),
                new Avalonia.Styling.Setter(Button.CornerRadiusProperty, new CornerRadius(15)),
                new Avalonia.Styling.Setter(Button.BackgroundProperty, Brushes.Transparent),
                new Avalonia.Styling.Setter(Button.BorderThicknessProperty, new Thickness(0)),
            },
        });
        _error.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Danger"));
        _draw = Segment("Draw", "draw", () => Show(Way.Draw));
        _type = Segment("Type", "text", () => Show(Way.Type));
        _image = Segment("Image", "image", () => Show(Way.Picture));
        _clear = new Button { Content = "Clear", HorizontalAlignment = HorizontalAlignment.Right, Classes = { "quiet" } };
        _clear.Click += (_, _) => _pad.Clear();
        _drawPart = new StackPanel { Spacing = 6, Children = { _pad, _clear } };
        _typedCard = PreviewCard(new Panel { Children = { _typedEmpty, _typed } });
        _typePart = new StackPanel { Spacing = 10, Children = { _name, _typedCard } };
        _choose = new Button { Content = "Choose Image…", HorizontalAlignment = HorizontalAlignment.Left };
        _choose.Click += async (_, _) => await ChooseAsync();
        _pictureCard = PreviewCard(new Panel { Children = { _pictureEmpty, _picture } });
        _picturePart = new StackPanel { Spacing = 10, Children = { _choose, _pictureCard } };
        _inks = [.. Signatures.Inks.Select(ink => InkSwatch(ink.Name, ink.Argb))];
        _pad.Changed += (_, _) => _error.IsVisible = false;
        _name.TextChanged += (_, _) =>
        {
            _error.IsVisible = false;
            ShowTyped();
        };
        _typedCard.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) ShowTyped(); };
        _save.Click += (_, _) => Save();
        _cancel.Click += (_, _) => Finish(null);
        _name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Save();
            else if (e.Key == Key.Escape) Finish(null);
            else return;
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            Finish(null);
            e.Handled = true;
        };
        AutomationProperties.SetName(_save, "Save Signature");
        AutomationProperties.SetName(_name, "Your name");
        _buttons.Children.Add(_cancel);
        _buttons.Children.Add(_save);
        _inkRow.Children.Add(new TextBlock { Text = "INK", Classes = { "caps" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        foreach (RadioButton swatch in _inks) _inkRow.Children.Add(swatch);
        Body = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = "Your Signature", Classes = { "heading" } },
                    new TextBlock { Text = "Sheaf keeps it on this device only, ready for the next PDF you sign.", Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _draw, _type, _image } },
                    new Panel { Children = { _drawPart, _typePart, _picturePart } },
                    _inkRow,
                    _error,
                },
            },
        };
        Footer = _buttons;
        CardWidth = 480;
        Show(Way.Draw);
        UseInk(_ink);
    }

    Border PreviewCard(Control content)
    {
        var card = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Height = 120, BorderThickness = new Thickness(1), ClipToBounds = true, Child = content };
        card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Line"));
        return card;
    }

    static Button Segment(string name, string icon, Action act)
    {
        var button = new Button
        {
            Classes = { "segment" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Icon { Shape = icon, Width = 16, Height = 16, Foreground = Brushes.Gray },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    RadioButton InkSwatch(string name, int argb)
    {
        var swatch = new RadioButton
        {
            Classes = { "swatch" },
            GroupName = "SignatureInk",
            Background = new SolidColorBrush(Color.FromUInt32(unchecked((uint)argb))),
            [ToolTip.TipProperty] = name,
            [AutomationProperties.NameProperty] = $"Ink: {name}",
        };
        swatch.IsCheckedChanged += (_, _) => { if (swatch.IsChecked == true && _ink != argb) UseInk(argb); };
        return swatch;
    }

    void UseInk(int argb)
    {
        _ink = argb;
        for (int i = 0; i < _inks.Length; i++) _inks[i].IsChecked = Signatures.Inks[i].Argb == argb;
        _pad.Ink = Color.FromUInt32(unchecked((uint)argb));
        ShowTyped();
    }

    public override void Fit(WidthClass width)
    {
        base.Fit(width);
        bool phone = width == WidthClass.Compact;
        foreach (Button button in new[] { _save, _cancel }) button.MinHeight = phone ? 48 : 36;
        foreach (Button segment in new[] { _draw, _type, _image }) segment.MinHeight = phone ? 44 : 30;
        _buttons.ColumnDefinitions = phone ? new ColumnDefinitions("*,*") : new ColumnDefinitions("*,Auto,Auto");
        Grid.SetColumn(_cancel, phone ? 0 : 1);
        Grid.SetColumn(_save, phone ? 1 : 2);
        foreach (Button button in new[] { _save, _cancel }) button.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
    }

    void Show(Way way)
    {
        _way = way;
        foreach (var (button, its) in new[] { (_draw, Way.Draw), (_type, Way.Type), (_image, Way.Picture) })
        {
            bool chosen = its == way;
            button.Classes.Set("chosen", chosen);
            button.Background = chosen && this.TryFindResource("AccentSoft", ActualThemeVariant, out object? soft) && soft is IBrush brush ? brush : Brushes.Transparent;
        }
        _drawPart.IsVisible = way == Way.Draw;
        _typePart.IsVisible = way == Way.Type;
        _picturePart.IsVisible = way == Way.Picture;
        _inkRow.IsVisible = way != Way.Picture;
        _error.IsVisible = false;
        if (way == Way.Type) Avalonia.Threading.Dispatcher.UIThread.Post(() => _name.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The typed name in Sacramento, drawn by the page painter at the screen's sharpness, as it will be on the page.</summary>
    void ShowTyped()
    {
        PageObject? typed = Signatures.Typed(_name.Text ?? "", _ink);
        _typedEmpty.IsVisible = typed is null;
        (_typed.Source as IDisposable)?.Dispose();
        _typed.Source = null;
        if (typed is null || _typedCard.Bounds.Width <= 0) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        // Fitted to the card, never larger than twice its size on paper.
        double fit = Math.Min(2, Math.Min((_typedCard.Bounds.Width - 32) / typed.Width, (_typedCard.Bounds.Height - 16) / typed.Height));
        int width = Math.Max(1, (int)Math.Ceiling(typed.Width * fit * scale)), height = Math.Max(1, (int)Math.Ceiling(typed.Height * fit * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)(fit * scale));
            PageDrawing.DrawObject(canvas, typed);
        }
        _typed.Source = PageThumb.ToBitmap(bitmap);
        _typed.Width = width / scale;
        _typed.Height = height / scale;
    }

    async Task ChooseAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        IReadOnlyList<IStorageFile> files = await Pickers.OpenFilesAsync(storage, new FilePickerOpenOptions
        {
            Title = "Choose Your Signature",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg"], MimeTypes = ["image/png", "image/jpeg"] }],
        });
        if (files.Count == 0) return;
        try
        {
            await using Stream stream = await files[0].OpenReadAsync();
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            _picked = await Task.Run(() => Signatures.Picture(bytes.ToArray()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say($"Couldn’t read the picture: {ex.Message}");
            return;
        }
        if (_picked is null)
        {
            Say("That file isn’t a picture Sheaf can read.");
            return;
        }
        _error.IsVisible = false;
        _pictureEmpty.IsVisible = false;
        (_picture.Source as IDisposable)?.Dispose();
        using SKBitmap shown = SKBitmap.FromImage(PageDrawing.ImageOf(_picked)!);
        _picture.Source = PageThumb.ToBitmap(shown);
    }

    void Say(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }

    PageObject? Made() => _way switch
    {
        Way.Draw => Signatures.Drawn(_pad.Strokes, _ink, (float)SignaturePad.LineWidth),
        Way.Type => Signatures.Typed(_name.Text ?? "", _ink),
        _ => _picked,
    };

    void Save()
    {
        if (Made() is { } signature)
        {
            Finish(signature);
            return;
        }
        Say(_way switch
        {
            Way.Draw => "Sign on the pad first.",
            Way.Type => "Type your name first.",
            _ => "Choose a picture first.",
        });
    }

    /// <summary>Asks for a signature; the one made, or null when put aside. It isn't kept here: the caller keeps it.</summary>
    public Task<PageObject?> AskAsync()
    {
        _waiting?.TrySetResult(null);
        _pad.Clear();
        _name.Text = "";
        _picked = null;
        _picture.Source = null;
        _pictureEmpty.IsVisible = true;
        Show(Way.Draw);
        Present();
        _waiting = new TaskCompletionSource<PageObject?>();
        return _waiting.Task;
    }

    public void Cancel() => Finish(null);

    protected override void Dismissed() => Finish(null);

    void Finish(PageObject? signature)
    {
        Close();
        TaskCompletionSource<PageObject?>? waiting = _waiting;
        _waiting = null;
        waiting?.TrySetResult(signature);
    }
}
