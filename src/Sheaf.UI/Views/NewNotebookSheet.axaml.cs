using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>Makes a notebook in the library: its title, cover colour and paper. A4 pages, white paper.</summary>
public partial class NewNotebookSheet : UserControl
{
    static readonly Gdi.SizeF A4 = new(595.28f, 841.89f);
    const int White = unchecked((int)0xFFFFFFFF);

    public NewNotebookSheet()
    {
        InitializeComponent();
        foreach (var (name, argb) in LibraryShelf.Covers)
            Swatches.Children.Add(new RadioButton
            {
                Classes = { "swatch" },
                GroupName = "Cover",
                Tag = argb,
                Background = new SolidColorBrush(Palettes.ToColor(argb)),
                IsChecked = Swatches.Children.Count == 0,
                [ToolTip.TipProperty] = name,
                [Avalonia.Automation.AutomationProperties.NameProperty] = name,
            });
        PaperBox.ItemsSource = PaperPattern.Styles.Select(style => style.Name).ToList();
        PaperBox.SelectedIndex = 0;
        CancelButton.Click += (_, _) => Close();
        Dim.PointerPressed += (_, _) => Close();
        MakeButton.Click += (_, _) => Make();
        TitleBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Make();
            else if (e.Key == Key.Escape) Close();
            else return;
            // Handled, or Android would take the same Escape as Back as well and leave the app.
            e.Handled = true;
        };
    }

    /// <summary>A notebook was made; Home shows it.</summary>
    public event EventHandler<string>? Made;

    public void Fit(WidthClass width)
    {
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(each.ToString().ToLowerInvariant(), each == width);
    }

    public void Open()
    {
        TitleBox.Text = "";
        IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => TitleBox.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public void Close() => IsVisible = false;

    void Make()
    {
        string title = string.IsNullOrWhiteSpace(TitleBox.Text) ? "Untitled notebook" : TitleBox.Text.Trim();
        int cover = Swatches.Children.OfType<RadioButton>().FirstOrDefault(swatch => swatch.IsChecked == true)?.Tag as int? ?? LibraryShelf.Covers[0].Argb;
        PaperStyle paper = PaperPattern.Styles[Math.Max(0, PaperBox.SelectedIndex)].Style;
        try
        {
            string root = NotebookLibrary.Root(App.Settings);
            Directory.CreateDirectory(root);
            string path = NotebookLibrary.Create(root, title, cover, A4, White, paper);
            Close();
            Made?.Invoke(this, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Core.ToolException)
        {
            ActivityLog.Error("making a notebook", ex);
            TitleBox.PlaceholderText = "Couldn’t make it: " + ex.Message;
        }
    }
}
