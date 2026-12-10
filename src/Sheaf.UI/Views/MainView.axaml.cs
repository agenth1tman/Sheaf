using Avalonia;
using Avalonia.Controls;
using Sheaf.UI.Editor;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>How much room the app has: a phone, a tablet held upright, or a tablet on its side or a desktop.</summary>
public enum WidthClass { Compact, Medium, Expanded }

/// <summary>
/// The app's frame on every platform. It knows how wide it is (<see cref="WidthClass"/>) and says so to the screens
/// in it, as the style classes <c>compact</c>, <c>medium</c> and <c>expanded</c>, so they lay themselves out for a
/// phone, a tablet or a desktop.
/// </summary>
public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        ThemeButton.Click += (_, _) => ToggleTheme();
        SettingsButton.Click += (_, _) => Settings.Open();
        Settings.Changed += (_, _) => ShowThemeIcon();
        Home.Prompt = Prompt;
        ShowThemeIcon();
        Home.NewNotebookRequested += (_, _) => NewNotebook.Open();
        Home.OpenRequested += async (_, path) => await OpenAsync(path);
        NewNotebook.Made += async (_, path) =>
        {
            Home.Reload();
            await OpenAsync(path);
        };
        // A notebook made, renamed or removed anywhere shows here at once.
        NotebookLibrary.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Home.Reload);
    }

    public WidthClass Room { get; private set; } = WidthClass.Expanded;

    /// <summary>The class for a width in device-independent pixels: under 600 a phone, under 840 a tablet upright.</summary>
    public static WidthClass ClassOf(double width) => width < 600 ? WidthClass.Compact : width < 840 ? WidthClass.Medium : WidthClass.Expanded;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        WidthClass now = ClassOf(e.NewSize.Width);
        if (now == Room && Classes.Contains(ClassName(now))) return;
        Room = now;
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(ClassName(each), each == now);
        Home.Fit(now);
        NewNotebook.Fit(now);
        Settings.Fit(now);
        Prompt.Fit(now);
        _editor?.Fit(now);
    }

    EditorView? _editor;

    /// <summary>The document open now, if any.</summary>
    public EditorView? Editor => _editor;

    /// <summary>Opens a notebook or a PDF in place of Home (one at a time for now); Back brings Home again.</summary>
    public async Task OpenAsync(string path)
    {
        if (_editor is not null)
        {
            if (string.Equals(_editor.FilePath, path, StringComparison.OrdinalIgnoreCase)) return;
            await _editor.CloseAsync();
        }
        var editor = new EditorView();
        editor.Fit(Room);
        editor.Closed += (_, _) =>
        {
            Place.Children.Remove(editor);
            if (_editor == editor) _editor = null;
            Home.IsVisible = true;
            Bar.IsVisible = true;
            PlaceTitle.Text = "Home";
            Home.Reload();
        };
        _editor = editor;
        Place.Children.Add(editor);
        Home.IsVisible = false;
        // The document has its own bar, with the way back; the app's would only take room from the page.
        Bar.IsVisible = false;
        PlaceTitle.Text = Path.GetFileNameWithoutExtension(path);
        await editor.OpenAsync(path);
    }

    /// <summary>Saves the open document before the app closes or goes into the background.</summary>
    public Task SaveNowAsync() => _editor?.SaveNowAsync() ?? Task.CompletedTask;

    static string ClassName(WidthClass width) => width.ToString().ToLowerInvariant();

    void ToggleTheme()
    {
        App.Settings.Theme = App.Settings.Theme == ThemeMode.Dark ? ThemeMode.Light : ThemeMode.Dark;
        App.SaveSettings();
        if (Application.Current is { } app) Palettes.Use(app, App.Settings.Theme);
        ShowThemeIcon();
    }

    void ShowThemeIcon() => ThemeIcon.Shape = App.Settings.Theme == ThemeMode.Dark ? "sun" : "moon";
}
