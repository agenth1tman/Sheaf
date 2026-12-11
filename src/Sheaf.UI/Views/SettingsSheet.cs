using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>The few settings this app has: the theme, whether fingers write, and which files save themselves.</summary>
public sealed class SettingsSheet : UserControl
{
    readonly Border _card;
    readonly ToggleSwitch _light = Toggle("Light theme");
    readonly ToggleSwitch _fingers = Toggle("Fingers scroll once a pen has written (palm rejection)");
    readonly ToggleSwitch _notebooks = Toggle("Notebooks save themselves");
    readonly ToggleSwitch _files = Toggle("Other PDFs save themselves");
    readonly ToggleSwitch _tidy = Toggle("Tidy handwriting as you write");
    bool _loading;

    public SettingsSheet()
    {
        IsVisible = false;
        var close = new Button { Content = "Done", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        var about = new TextBlock
        {
            Classes = { "small" },
            TextWrapping = TextWrapping.Wrap,
            Text = $"Sheaf {Version} for {(OperatingSystem.IsAndroid() ? "Android" : "Windows")}, a pre-release. Files are kept in {AppPaths.DataFolder}.",
        };
        _card = new Border
        {
            Classes = { "card" },
            Padding = new Thickness(20),
            // Scrolls when large text makes it taller than the screen.
            Child = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Spacing = 14,
                    Children = { new TextBlock { Text = "Settings", Classes = { "heading" } }, _light, _fingers, _tidy, _notebooks, _files, about, close },
                },
            },
        };
        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
        dim.PointerPressed += (_, _) => IsVisible = false;
        Content = new Panel { Children = { dim, _card } };
        foreach (ToggleSwitch toggle in new[] { _light, _fingers, _tidy, _notebooks, _files }) toggle.IsCheckedChanged += (_, _) => Apply();
        Fit(WidthClass.Expanded);
    }

    /// <summary>This build's version, such as "2.0.0-preview.1".</summary>
    static string Version =>
        (typeof(SettingsSheet).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0] ?? "";

    // The label wraps, so large text doesn't cut it off.
    static ToggleSwitch Toggle(string text) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, OnContent = null, OffContent = null };

    public void Fit(WidthClass width)
    {
        bool phone = width == WidthClass.Compact;
        _card.Width = phone ? double.NaN : 440;
        _card.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _card.VerticalAlignment = phone ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        _card.CornerRadius = phone ? new CornerRadius(12, 12, 0, 0) : new CornerRadius(8);
    }

    public void Close() => IsVisible = false;

    public void Open()
    {
        _loading = true;
        AppSettings settings = App.Settings;
        _light.IsChecked = settings.Theme == ThemeMode.Light;
        _fingers.IsChecked = settings.PenOnly;
        _notebooks.IsChecked = settings.AutosaveNotebooks;
        _files.IsChecked = settings.AutosaveFiles;
        _tidy.IsChecked = settings.TidyAsYouWrite;
        _loading = false;
        IsVisible = true;
    }

    void Apply()
    {
        if (_loading) return;
        AppSettings settings = App.Settings;
        ThemeMode theme = _light.IsChecked == true ? ThemeMode.Light : ThemeMode.Dark;
        settings.PenOnly = _fingers.IsChecked == true;
        settings.AutosaveNotebooks = _notebooks.IsChecked == true;
        settings.AutosaveFiles = _files.IsChecked == true;
        settings.TidyAsYouWrite = _tidy.IsChecked == true;
        if (theme != settings.Theme && Application.Current is { } app)
        {
            settings.Theme = theme;
            Palettes.Use(app, theme);
        }
        App.SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A setting changed; what shows it follows.</summary>
    public event EventHandler? Changed;
}
