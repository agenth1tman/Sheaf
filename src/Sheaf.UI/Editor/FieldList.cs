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

namespace Sheaf.UI.Editor;

/// <summary>
/// Fill &amp; Sign's list, rising from the dock: the signature kept on this device (made, changed or removed here), then
/// every field of the PDF's form in reading order, each with its input. A field's new value is one undo step; the
/// field being filled is tinted on the page and brought into view.
/// </summary>
public sealed class FieldList : UserControl
{
    readonly Func<EditDocument?> _document;
    readonly bool _touch;
    readonly Image _signature = new() { Stretch = Stretch.Uniform, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _noSignature = new() { Text = "No signature yet", Classes = { "secondary", "small" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _make = new() { Content = "Create Signature…" };
    readonly Button _remove = new() { Content = "Remove", Classes = { "quiet" } };
    readonly Dictionary<FormField, Control> _inputs = new(ReferenceEqualityComparer.Instance);
    readonly double _width;
    bool _syncing;

    /// <summary>A field got a new value.</summary>
    public event EventHandler<(FormField Field, string Value)>? ValueChanged;

    /// <summary>A field's input took the keys (or let them go: null), so the page can show which field it is.</summary>
    public event EventHandler<FormField?>? FieldFocused;

    public event EventHandler? SignatureAsked;

    public event EventHandler? SignatureRemoved;

    public FieldList(Func<EditDocument?> document, bool touch, double width, PageObject? signature)
    {
        _document = document;
        _touch = touch;
        _width = width;
        foreach (Button button in new[] { _make, _remove }) button.MinHeight = touch ? 44 : 32;
        _make.Click += (_, _) => SignatureAsked?.Invoke(this, EventArgs.Empty);
        _remove.Click += (_, _) => SignatureRemoved?.Invoke(this, EventArgs.Empty);
        var card = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(14),
            Height = 76,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Panel { Children = { _noSignature, _signature } },
        };
        card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Line"));
        AutomationProperties.SetName(card, "Your signature");
        var signatureRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _make, _remove } };
        var body = new StackPanel { Spacing = 10, Width = width };
        body.Children.Add(new TextBlock { Text = "YOUR SIGNATURE", Classes = { "caps" } });
        body.Children.Add(card);
        body.Children.Add(signatureRow);
        body.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6), Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)) });
        AddFields(body);
        Content = body;
        ShowSignature(signature);
    }

    /// <summary>The signature card shows the one kept now (drawn by the page painter, as it will be on the page).</summary>
    public void ShowSignature(PageObject? signature)
    {
        _make.Content = signature is null ? "Create Signature…" : "Change Signature…";
        _remove.IsVisible = signature is not null;
        _noSignature.IsVisible = signature is null;
        (_signature.Source as IDisposable)?.Dispose();
        _signature.Source = null;
        if (signature is null || signature.Width <= 0 || signature.Height <= 0) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 2;
        float fit = (float)Math.Min((_width - 20) / signature.Width, 56 / signature.Height);
        int width = Math.Max(1, (int)Math.Ceiling(signature.Width * fit * scale)), height = Math.Max(1, (int)Math.Ceiling(signature.Height * fit * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)(fit * scale));
            canvas.Translate(-signature.X, -signature.Y);
            PageDrawing.DrawObject(canvas, signature);
        }
        _signature.Source = PageThumb.ToBitmap(bitmap);
        _signature.Width = width / scale;
        _signature.Height = height / scale;
    }

    void AddFields(StackPanel body)
    {
        EditDocument? document = _document();
        List<FormField> fields = document is null ? [] : FormFilling.InOrder(document.Fields);
        body.Children.Add(new TextBlock { Text = fields.Count == 0 ? "FORM FIELDS" : $"FORM FIELDS · {fields.Count}", Classes = { "caps" } });
        if (fields.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "This PDF has no fillable fields. Fill it in with Text, the Date and Tick or Cross from the dock.",
                Classes = { "small", "secondary" },
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        int page = -1;
        foreach (FormField field in fields)
        {
            if (field.SourcePage != page)
            {
                page = field.SourcePage;
                // A heading for each page of the form, when it has more than one.
                if (fields[0].SourcePage != fields[^1].SourcePage)
                    body.Children.Add(new TextBlock { Text = $"Page {page + 1}", Classes = { "small", "secondary" }, Margin = new Thickness(0, 6, 0, 0) });
            }
            Control input = InputFor(field, document!);
            input.IsEnabled = !field.ReadOnly;
            _inputs[field] = input;
            input.GotFocus += (_, _) => FieldFocused?.Invoke(this, field);
            body.Children.Add(field.Kind == FieldKind.CheckBox ? input : new StackPanel
            {
                Spacing = 4,
                Children = { new TextBlock { Text = field.Label, Classes = { "small" }, TextTrimming = TextTrimming.CharacterEllipsis }, input },
            });
        }
    }

    Control InputFor(FormField field, EditDocument document)
    {
        string value = FormFilling.ValueOf(document, field);
        switch (field.Kind)
        {
            case FieldKind.CheckBox:
                var tick = new Switch { IsChecked = value == "true", VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(tick, field.Label);
                tick.IsCheckedChanged += (_, _) => Changed(field, tick.IsChecked == true ? "true" : "false");
                var label = new TextBlock { Text = field.Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, MinHeight = _touch ? 44 : 32, Children = { label, tick } };
                Grid.SetColumn(tick, 1);
                return grid;
            case FieldKind.Choice or FieldKind.Radio:
                List<string> options = ["None", .. field.Options.Where(option => option.Length > 0)];
                var choice = new ComboBox { ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = _touch ? 44 : 32 };
                choice.SelectedIndex = Math.Max(0, options.IndexOf(value));
                AutomationProperties.SetName(choice, field.Label);
                choice.SelectionChanged += (_, _) => Changed(field, choice.SelectedIndex <= 0 ? "" : options[choice.SelectedIndex]);
                return choice;
            default:
                var box = new TextBox
                {
                    Text = value,
                    AcceptsReturn = field.Multiline,
                    TextWrapping = field.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MinHeight = field.Multiline ? 64 : _touch ? 44 : 32,
                    MaxHeight = 140,
                    // Several lines start at the top, as a page's own box does; one sits in the middle.
                    VerticalContentAlignment = field.Multiline ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Center,
                };
                AutomationProperties.SetName(box, field.Label);
                box.LostFocus += (_, _) =>
                {
                    Changed(field, box.Text ?? "");
                    FieldFocused?.Invoke(this, null);
                };
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter || field.Multiline) return;
                    Changed(field, box.Text ?? "");
                    e.Handled = true;
                };
                return box;
        }
    }

    void Changed(FormField field, string value)
    {
        if (_syncing) return;
        ValueChanged?.Invoke(this, (field, value));
    }

    /// <summary>Shows the values the document holds now (after a change on the page, an undo), leaving the input being typed into alone.</summary>
    public void Sync()
    {
        if (_document() is not { } document) return;
        _syncing = true;
        try
        {
            foreach (var (field, input) in _inputs)
            {
                string value = FormFilling.ValueOf(document, field);
                switch (input)
                {
                    case TextBox box when !box.IsFocused: box.Text = value; break;
                    case ComboBox choice when choice.ItemsSource is List<string> options: choice.SelectedIndex = Math.Max(0, options.IndexOf(value)); break;
                    case Grid { Children: [_, Switch tick] }: tick.IsChecked = value == "true"; break;
                }
            }
        }
        finally { _syncing = false; }
    }

    /// <summary>The list closes: what is typed in a field and not yet kept is kept.</summary>
    public void Finish()
    {
        foreach (var (field, input) in _inputs)
            if (input is TextBox { IsFocused: true } box) Changed(field, box.Text ?? "");
    }
}
