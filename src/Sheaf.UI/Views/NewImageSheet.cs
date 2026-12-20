using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Views;

/// <summary>
/// Starts a blank image: a common size or any size in pixels, and its background (white, see-through or a colour),
/// with the canvas shown beside as it will be, changing shape and colour on a spring as they are chosen.
/// </summary>
public sealed class NewImageSheet : Sheet
{
    const string Custom = "Custom size";

    // White, see-through, then black and the cover pigments.
    static readonly (string Name, int Argb)[] Backgrounds =
        [("White", ImageDocuments.White), ("See-through", ImageDocuments.SeeThrough), ("Black", unchecked((int)0xFF111111)), .. Atelier.Covers];

    readonly ComboBox _size = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox _width = new() { MaxLength = 5, Width = 96 };
    readonly TextBox _height = new() { MaxLength = 5, Width = 96 };
    readonly TextBlock _problem = new() { Classes = { "small" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    readonly WrapPanel _swatches = new() { ItemSpacing = 10, LineSpacing = 10 };
    readonly CanvasPreview _preview = new() { Width = 150, Height = 176, VerticalAlignment = VerticalAlignment.Top };
    readonly Button _make = new() { Classes = { "primary" }, Content = "Make Image" };
    readonly Button _cancel = new() { Content = "Cancel" };
    readonly Grid _buttons = new() { ColumnSpacing = 8 };
    bool _filling;

    public NewImageSheet()
    {
        _size.ItemsSource = ImageDocuments.Sizes.Select(size => $"{size.Name} · {size.Width} × {size.Height}").Append(Custom).ToList();
        _size.SelectedIndex = 0;
        AutomationProperties.SetName(_size, "Size");
        AutomationProperties.SetName(_width, "Width in Pixels");
        AutomationProperties.SetName(_height, "Height in Pixels");
        _size.SelectionChanged += (_, _) => FillSize();
        foreach (TextBox box in new[] { _width, _height })
        {
            box.TextChanged += (_, _) =>
            {
                // Typing a size of one's own: the list says so (a change that is the size picked, filled in, isn't).
                int picked = _size.SelectedIndex;
                bool same = picked >= 0 && picked < ImageDocuments.Sizes.Count
                    && Parse(_width.Text) == ImageDocuments.Sizes[picked].Width && Parse(_height.Text) == ImageDocuments.Sizes[picked].Height;
                if (!same && !_filling)
                {
                    _filling = true;
                    _size.SelectedIndex = ImageDocuments.Sizes.Count;
                    _filling = false;
                }
                ShowPreview();
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Make();
                else if (e.Key == Key.Escape) Close();
                else return;
                e.Handled = true;
            };
        }
        foreach (var (name, argb) in Backgrounds)
            _swatches.Children.Add(new RadioButton
            {
                Classes = { "swatch" },
                GroupName = "Background",
                Tag = argb,
                Background = argb >> 24 == 0 ? CanvasPreview.Checks : new SolidColorBrush(Palettes.ToColor(argb)),
                IsChecked = _swatches.Children.Count == 0,
                [ToolTip.TipProperty] = name,
                [AutomationProperties.NameProperty] = name,
            });
        foreach (RadioButton swatch in _swatches.Children.OfType<RadioButton>())
            swatch.IsCheckedChanged += (_, _) => { if (swatch.IsChecked == true) ShowPreview(); };
        _cancel.Click += (_, _) => Close();
        _make.Click += (_, _) => Make();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            Close();
            e.Handled = true;
        };

        _buttons.Children.Add(_cancel);
        _buttons.Children.Add(_make);
        var pixels = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                _width,
                new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, Classes = { "secondary" } },
                _height,
                new TextBlock { Text = "px", VerticalAlignment = VerticalAlignment.Center, Classes = { "secondary" } },
            },
        };
        var fields = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                Field("SIZE", new StackPanel { Spacing = 8, Children = { _size, pixels, _problem } }),
                Field("BACKGROUND", _swatches),
            },
        };
        Grid.SetColumn(fields, 1);
        var preview = new Panel { Margin = new Thickness(0, 4, 22, 0), Children = { _preview } };
        Body = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 18,
                Children =
                {
                    new TextBlock { Text = "New Image", Classes = { "heading" }, FontSize = 30 },
                    new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { preview, fields } },
                    _buttons,
                },
            },
        };
        CardWidth = 540;
        FillSize();
    }

    static Control Field(string caption, Control field) => new StackPanel
    {
        Spacing = 8,
        Children = { new TextBlock { Text = caption, Classes = { "caps" } }, field },
    };

    /// <summary>A blank image was asked for: its width and height in pixels and its background (ARGB, clear for see-through).</summary>
    public event EventHandler<(int Width, int Height, int Background)>? Made;

    public override void Fit(WidthClass width)
    {
        base.Fit(width);
        bool phone = width == WidthClass.Compact;
        _preview.Width = phone ? 96 : 150;
        _preview.Height = phone ? 118 : 176;
        _buttons.ColumnDefinitions = phone ? new ColumnDefinitions("*,*") : new ColumnDefinitions("*,Auto,Auto");
        Grid.SetColumn(_cancel, phone ? 0 : 1);
        Grid.SetColumn(_make, phone ? 1 : 2);
        foreach (Button button in new[] { _make, _cancel })
        {
            button.MinHeight = phone ? 48 : 36;
            button.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        }
    }

    public void Open()
    {
        _problem.IsVisible = false;
        Present();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _size.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>A size picked from the list fills in the width and height.</summary>
    void FillSize()
    {
        if (_filling || _size.SelectedIndex < 0 || _size.SelectedIndex >= ImageDocuments.Sizes.Count) return;
        var (_, width, height) = ImageDocuments.Sizes[_size.SelectedIndex];
        _filling = true;
        _width.Text = width.ToString(CultureInfo.CurrentCulture);
        _height.Text = height.ToString(CultureInfo.CurrentCulture);
        _filling = false;
        ShowPreview();
    }

    static int? Parse(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int value) && value > 0 ? value : null;

    int ChosenBackground => _swatches.Children.OfType<RadioButton>().FirstOrDefault(swatch => swatch.IsChecked == true)?.Tag as int? ?? ImageDocuments.White;

    void ShowPreview()
    {
        _problem.IsVisible = false;
        if (Parse(_width.Text) is int width && Parse(_height.Text) is int height) _preview.Show(width, height, ChosenBackground);
    }

    void Make()
    {
        int? width = Parse(_width.Text), height = Parse(_height.Text);
        string? problem = width is null || height is null ? "Type a width and a height above zero."
            : width > ImageDocuments.LargestSide || height > ImageDocuments.LargestSide ? $"Images can be up to {ImageDocuments.LargestSide:N0} pixels each way."
            : null;
        if (problem is not null)
        {
            _problem.Text = problem;
            _problem.IsVisible = true;
            return;
        }
        Close();
        Made?.Invoke(this, (width!.Value, height!.Value, ChosenBackground));
    }

    /// <summary>
    /// The canvas to be, drawn in the box it is given: a sheet of the image's shape and background with a soft shadow,
    /// and its size in pixels under it. A new shape or colour eases in on a spring (only drawing changes, no layout).
    /// </summary>
    sealed class CanvasPreview : Control
    {
        /// <summary>Grey checks, as see-through is shown everywhere.</summary>
        public static readonly IBrush Checks = MakeChecks();

        readonly TextBlock _label = new();
        double _fromAspect = 1, _toAspect = 1, _t = 1;
        IBrush _from = Brushes.White, _to = Brushes.White;
        SpringMotion? _motion;
        FormattedText? _size;

        static IBrush MakeChecks()
        {
            using var tile = new SKBitmap(new SKImageInfo(12, 12, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(tile))
            {
                canvas.Clear(SKColors.White);
                using var grey = new SKPaint { Color = new SKColor(225, 225, 228) };
                canvas.DrawRect(0, 0, 6, 6, grey);
                canvas.DrawRect(6, 6, 6, 6, grey);
            }
            Bitmap bitmap = PageThumb.ToBitmap(tile);
            return new ImageBrush(bitmap) { TileMode = TileMode.Tile, DestinationRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute), Stretch = Stretch.None };
        }

        public void Show(int width, int height, int argb)
        {
            double aspect = width / (double)height;
            IBrush brush = argb >> 24 == 0 ? Checks : new SolidColorBrush(Palettes.ToColor(argb));
            _size = new FormattedText($"{width} × {height}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Application.Current?.FindResource("MonoFont") as FontFamily ?? FontFamily.Default), 11, Brushes.Gray);
            // From wherever it shows now, so a change mid-way turns round smoothly.
            _fromAspect = Lerp(_fromAspect, _toAspect, Math.Clamp(_t, 0, 1));
            _from = _t >= 0.5 ? _to : _from;
            _toAspect = aspect;
            _to = brush;
            _motion ??= new SpringMotion(this, MotionTokens.Settle, t =>
            {
                _t = t;
                InvalidateVisual();
            }, 1);
            _motion.Jump(0);
            _motion.Target = 1;
            InvalidateVisual();
        }

        static double Lerp(double a, double b, double t) => a + (b - a) * t;

        public override void Render(DrawingContext context)
        {
            const double LabelRoom = 22;
            double boxWidth = Bounds.Width, boxHeight = Math.Max(1, Bounds.Height - LabelRoom);
            // The aspect eases in log space, so wide to tall passes through square evenly.
            double aspect = Math.Exp(Lerp(Math.Log(_fromAspect), Math.Log(_toAspect), _t));
            double width = Math.Min(boxWidth, boxHeight * aspect), height = width / aspect;
            width = Math.Max(6, width);
            height = Math.Max(6, height);
            var sheet = new Rect((boxWidth - width) / 2, (boxHeight - height) / 2, width, height);
            var shadow = new BoxShadows(new BoxShadow { OffsetY = 3, Blur = 12, Color = Color.FromArgb(50, 0, 0, 0) });
            context.DrawRectangle(_t < 1 ? _from : _to, null, new RoundedRect(sheet, 4), shadow);
            if (_t < 1)
                using (context.PushOpacity(Math.Clamp(_t, 0, 1)))
                    context.DrawRectangle(_to, null, new RoundedRect(sheet, 4));
            context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)), 1), new RoundedRect(sheet.Deflate(0.5), 4));
            if (_size is not null) context.DrawText(_size, new Point((boxWidth - _size.Width) / 2, sheet.Bottom + 10));
        }
    }
}
