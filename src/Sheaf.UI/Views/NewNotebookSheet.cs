using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>
/// Makes a notebook in the library: its title, cover pigment and paper, with the cover shown as it will stand on
/// the shelf, changing as the title is typed and the pigment chosen. A4 pages, white paper.
/// </summary>
public sealed class NewNotebookSheet : Sheet
{
    static readonly Gdi.SizeF A4 = new(595.28f, 841.89f);
    const int White = unchecked((int)0xFFFFFFFF);

    readonly TextBox _title = new() { PlaceholderText = "Untitled notebook", MaxLength = 80 };
    readonly WrapPanel _swatches = new() { ItemSpacing = 10, LineSpacing = 10 };
    readonly ComboBox _paper = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly NotebookCover _preview = new() { Width = 116, Height = 156, VerticalAlignment = VerticalAlignment.Top, Title = "Untitled notebook" };
    readonly Button _make = new() { Classes = { "primary" }, Content = "Make Notebook" };
    readonly Button _cancel = new() { Content = "Cancel" };
    readonly Grid _buttons = new() { ColumnSpacing = 8 };
    // Where it goes, under the heading, when that is a shelf or a folder rather than the library's top.
    readonly TextBlock _where = new() { Classes = { "caps" }, IsVisible = false, Margin = new Thickness(0, -10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    string? _folder;

    public NewNotebookSheet()
    {
        foreach (var (name, argb) in LibraryShelf.Covers)
            _swatches.Children.Add(new RadioButton
            {
                Classes = { "swatch" },
                GroupName = "Cover",
                Tag = argb,
                Background = new SolidColorBrush(Palettes.ToColor(argb)),
                IsChecked = _swatches.Children.Count == 0,
                [ToolTip.TipProperty] = name,
                [Avalonia.Automation.AutomationProperties.NameProperty] = name,
            });
        foreach (RadioButton swatch in _swatches.Children.OfType<RadioButton>())
            swatch.IsCheckedChanged += (_, _) => { if (swatch.IsChecked == true) _preview.Cover = (int)swatch.Tag!; };
        _preview.Cover = LibraryShelf.Covers[0].Argb;
        _paper.ItemsSource = PaperPattern.Styles.Select(style => style.Name).ToList();
        _paper.SelectedIndex = 0;
        _title.TextChanged += (_, _) => _preview.Title = string.IsNullOrWhiteSpace(_title.Text) ? "Untitled notebook" : _title.Text.Trim();
        _cancel.Click += (_, _) => Close();
        _make.Click += (_, _) => Make();
        _title.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Make();
            else if (e.Key == Key.Escape) Close();
            else return;
            // Handled, or Android would take the same Escape as Back as well and leave the app.
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            Close();
            e.Handled = true;
        };

        _buttons.Children.Add(_cancel);
        _buttons.Children.Add(_make);
        var fields = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                Field("TITLE", _title),
                Field("COVER", _swatches),
                Field("PAPER", _paper),
            },
        };
        Grid.SetColumn(fields, 1);
        var preview = new Panel { Margin = new Thickness(4, 6, 22, 0), Children = { _preview } };
        Body = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 18,
                Children =
                {
                    new TextBlock { Text = "New Notebook", Classes = { "heading" }, FontSize = 30 },
                    _where,
                    new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { preview, fields } },
                },
            },
        };
        Footer = _buttons;
        CardWidth = 520;
    }

    static Control Field(string caption, Control field) => new StackPanel
    {
        Spacing = 8,
        Children = { new TextBlock { Text = caption, Classes = { "caps" } }, field },
    };

    /// <summary>A notebook was made; Home shows it.</summary>
    public event EventHandler<string>? Made;

    public override void Fit(WidthClass width)
    {
        base.Fit(width);
        bool phone = width == WidthClass.Compact;
        _preview.Width = phone ? 84 : 116;
        _preview.Height = phone ? 113 : 156;
        _buttons.ColumnDefinitions = phone ? new ColumnDefinitions("*,*") : new ColumnDefinitions("*,Auto,Auto");
        Grid.SetColumn(_cancel, phone ? 0 : 1);
        Grid.SetColumn(_make, phone ? 1 : 2);
        foreach (Button button in new[] { _make, _cancel })
        {
            button.MinHeight = phone ? 48 : 36;
            button.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        }
    }

    /// <summary>Opens the sheet for a notebook in <paramref name="folder"/> (a shelf or a folder in one), or at the library's top.</summary>
    public void Open(string? folder = null)
    {
        string root = NotebookLibrary.Root(App.Settings);
        _folder = folder is not null && Directory.Exists(folder) ? folder : null;
        _where.Text = _folder is null || LibraryShelf.Depth(root, _folder) == 0 ? "" : "ON " + LibraryShelf.FolderName(root, _folder).ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        _where.IsVisible = _where.Text.Length > 0;
        _title.Text = "";
        Present();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _title.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    void Make()
    {
        string title = string.IsNullOrWhiteSpace(_title.Text) ? "Untitled notebook" : _title.Text.Trim();
        int cover = _swatches.Children.OfType<RadioButton>().FirstOrDefault(swatch => swatch.IsChecked == true)?.Tag as int? ?? LibraryShelf.Covers[0].Argb;
        PaperStyle paper = PaperPattern.Styles[Math.Max(0, _paper.SelectedIndex)].Style;
        try
        {
            string folder = _folder ?? NotebookLibrary.Root(App.Settings);
            Directory.CreateDirectory(folder);
            string path = NotebookLibrary.Create(folder, title, cover, A4, White, paper);
            Close();
            Made?.Invoke(this, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Core.ToolException)
        {
            ActivityLog.Error("making a notebook", ex);
            _title.PlaceholderText = "Couldn’t make it: " + ex.Message;
        }
    }
}
