using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;
using SkiaSharp;

namespace Sheaf.UI.Views;

/// <summary>
/// Types an equation the quick way (<see cref="MathText"/>): powers with ^, subscripts with _, fractions with \frac,
/// symbols by name. The preview under it is drawn by the page painter itself, so it is exactly what the page will
/// show, fractions stacked; chips put the usual pieces in at the caret. A frosted card, or a sheet on a phone.
/// </summary>
public sealed class EquationSheet : Sheet
{
    // What each chip shows, and what it puts in (the caret goes where the | is).
    static readonly (string Shows, string Types, string Tip)[] Chips =
    [
        ("x²", "^{|}", "Raise: x^2"), ("x₀", "_{|}", "Lower: x_0"), ("a⁄b", @"\frac{|}{}", @"Fraction: \frac{a}{b}"),
        ("√", @"\sqrt |", @"Root: \sqrt"), ("π", @"\pi |", @"\pi"), ("θ", @"\theta |", @"\theta"), ("Δ", @"\Delta |", @"\Delta"),
        ("∑", @"\sum |", @"\sum"), ("∫", @"\int |", @"\int"), ("∞", @"\infty |", @"\infty"), ("≤", "<= |", "<="),
        ("≠", "!= |", "!="), ("±", "+- |", "+-"), ("→", "-> |", "->"), ("×", @"\times |", @"\times"),
    ];

    readonly TextBox _input = new() { PlaceholderText = "e.g. E = mc^2", MaxLength = 400, AcceptsReturn = false };
    readonly Image _preview = new() { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _empty = new() { Text = "The preview shows here.", Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _paper;
    readonly WrapPanel _chips = new() { ItemSpacing = 6, LineSpacing = 6 };
    readonly Button _insert = new() { Classes = { "primary" }, Content = "Insert", IsEnabled = false };
    readonly Button _cancel = new() { Content = "Cancel" };
    readonly Grid _buttons = new() { ColumnSpacing = 8 };
    TaskCompletionSource<string?>? _waiting;

    public EquationSheet()
    {
        _input.Bind(TextBox.FontFamilyProperty, this.GetResourceObservable("MonoFont"));
        AutomationProperties.SetName(_insert, "Insert");
        AutomationProperties.SetName(_input, "Equation");
        _paper = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(14),
            MinHeight = 96,
            Padding = new Thickness(12),
            ClipToBounds = true,
            Child = new Panel { Children = { _empty, _preview } },
        };
        _paper.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Line"));
        _paper.BorderThickness = new Thickness(1);
        AutomationProperties.SetName(_paper, "Preview");
        foreach (var (shows, types, tip) in Chips)
        {
            var chip = new Button
            {
                Content = new TextBlock { Text = shows, FontFamily = new FontFamily(MathText.SymbolFont), FontSize = 16 },
                MinWidth = 40,
                Padding = new Thickness(10, 4),
                Focusable = false,
            };
            ToolTip.SetTip(chip, tip);
            AutomationProperties.SetName(chip, tip);
            chip.Click += (_, _) => Put(types);
            _chips.Children.Add(chip);
        }
        _input.TextChanged += (_, _) => ShowPreview();
        _paper.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) ShowPreview(); };
        _insert.Click += (_, _) => Finish(_input.Text?.Trim());
        _cancel.Click += (_, _) => Finish(null);
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _insert.IsEnabled) Finish(_input.Text?.Trim());
            else if (e.Key == Key.Escape) Finish(null);
            else return;
            // Handled, or Android would take the same Escape as Back as well.
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            Finish(null);
            e.Handled = true;
        };
        _buttons.Children.Add(_cancel);
        _buttons.Children.Add(_insert);
        var hints = new TextBlock
        {
            Classes = { "secondary", "small" },
            TextWrapping = TextWrapping.Wrap,
            Text = @"x^2 or e^{-kt} raise, v_0 or x_{max} lower, \frac{a}{b} stacks a fraction. \alpha \Delta \theta \pi \mu \sum \int \infty and other names give symbols; <= >= != ~= -> +- * give ≤ ≥ ≠ ≈ → ± ×.",
        };
        Body = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = "Insert Equation", Classes = { "heading" } },
                    new TextBlock { Text = "Type it the quick way. The preview shows how it will look on the page.", Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap },
                    _input,
                    _chips,
                    _paper,
                    hints,
                    _buttons,
                },
            },
        };
        CardWidth = 500;
    }

    public override void Fit(WidthClass width)
    {
        base.Fit(width);
        bool phone = width == WidthClass.Compact;
        foreach (Button button in new[] { _insert, _cancel }) button.MinHeight = phone ? 48 : 36;
        foreach (Button chip in _chips.Children.OfType<Button>()) chip.MinHeight = phone ? 44 : 32;
        _buttons.ColumnDefinitions = phone ? new ColumnDefinitions("*,*") : new ColumnDefinitions("*,Auto,Auto");
        Grid.SetColumn(_cancel, phone ? 0 : 1);
        Grid.SetColumn(_insert, phone ? 1 : 2);
        foreach (Button button in new[] { _insert, _cancel }) button.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
    }

    /// <summary>Asks for an equation; the quick way it was typed, or null when put aside.</summary>
    public Task<string?> AskAsync()
    {
        _waiting?.TrySetResult(null);
        _input.Text = "";
        ShowPreview();
        Present();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _input.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        _waiting = new TaskCompletionSource<string?>();
        return _waiting.Task;
    }

    /// <summary>Answers "no" for the person, as Cancel would (Back on Android).</summary>
    public void Cancel() => Finish(null);

    protected override void Dismissed() => Finish(null);

    void Finish(string? answer)
    {
        if (answer is { Length: 0 }) return;
        Close();
        TaskCompletionSource<string?>? waiting = _waiting;
        _waiting = null;
        waiting?.TrySetResult(answer);
    }

    /// <summary>Puts a chip's piece in at the caret (over what is chosen), the caret where the piece wants it.</summary>
    void Put(string types)
    {
        string text = _input.Text ?? "";
        int start = Math.Min(_input.SelectionStart, _input.SelectionEnd), end = Math.Max(_input.SelectionStart, _input.SelectionEnd);
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        int bar = types.IndexOf('|');
        string piece = types.Replace("|", "");
        _input.Text = text[..start] + piece + text[end..];
        _input.CaretIndex = start + (bar < 0 ? piece.Length : bar);
        _input.Focus();
    }

    /// <summary>Draws the equation as a text box on the page would, at the screen's own sharpness.</summary>
    void ShowPreview()
    {
        string source = _input.Text?.Trim() ?? "";
        _insert.IsEnabled = source.Length > 0;
        _empty.IsVisible = source.Length == 0;
        if (source.Length == 0 || _paper.Bounds.Width <= 0)
        {
            (_preview.Source as IDisposable)?.Dispose();
            _preview.Source = null;
            return;
        }
        AutomationProperties.SetHelpText(_paper, MathText.Plain(source));
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        float across = (float)Math.Max(40, _paper.Bounds.Width - 26);
        var box = new PageObject { Kind = MarkKind.Text, FontSize = 22, StrokeColor = unchecked((int)0xFF1A1A1A), Align = TextAlign.Center };
        TextStyling.Insert(box, 0, 0, MathText.Parse(source), MathText.SymbolFont);
        box.Bounds = new System.Drawing.RectangleF(0, 0, across, 10);
        box.Height = PageDrawing.TextHeight(box);
        int width = Math.Max(1, (int)Math.Ceiling(across * scale)), height = Math.Max(1, (int)Math.Ceiling(box.Height * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)scale);
            PageDrawing.DrawObject(canvas, box);
        }
        (_preview.Source as IDisposable)?.Dispose();
        _preview.Source = PageThumb.ToBitmap(bitmap);
        // Drawn at the screen's pixels: shown at its size in DIPs.
        _preview.Width = width / scale;
        _preview.Height = height / scale;
        _preview.Stretch = Stretch.Fill;
    }
}
