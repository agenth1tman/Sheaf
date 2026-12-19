using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>
/// The few settings this app has, in groups as the platforms' own settings pages lay them out: how it looks, how
/// writing works, what saves itself, and about this build. Each is a switch in the platform's own style.
/// </summary>
public sealed class SettingsSheet : Sheet
{
    readonly Controls.Switch _dark = Toggle("Dark theme");
    readonly Controls.Switch _fingers = Toggle("Fingers scroll once a pen has written");
    readonly Controls.Switch _notebooks = Toggle("Notebooks save themselves");
    readonly Controls.Switch _files = Toggle("Other PDFs save themselves");
    readonly Controls.Switch _tidy = Toggle("Tidy handwriting as you write");
    bool _loading;

    public SettingsSheet()
    {
        var done = new Button { Content = "Done", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 96 };
        done.Click += (_, _) => Close();
        var about = new TextBlock
        {
            Classes = { "small" },
            TextWrapping = TextWrapping.Wrap,
            Text = $"Sheaf {Version} for {(OperatingSystem.IsAndroid() ? "Android" : "Windows")}, a pre-release. Nothing you make leaves this device; files are kept in {AppPaths.DataFolder}.",
        };
        var palm = new TextBlock
        {
            Classes = { "small" },
            TextWrapping = TextWrapping.Wrap,
            Text = "So a resting hand doesn’t draw: once a pen has written, fingers only scroll and zoom.",
        };
        Body = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Settings", Classes = { "heading" }, FontSize = 30, Margin = new Thickness(0, 0, 0, 6) },
                    Caption("APPEARANCE"), Group(_dark),
                    Caption("WRITING"), Group(new StackPanel { Children = { _fingers, palm } }, _tidy),
                    Caption("SAVING"), Group(_notebooks, _files),
                    Caption("ABOUT"), Group(about),
                    new Panel { Height = 6 },
                    done,
                },
            },
        };
        CardWidth = 460;
        foreach (Controls.Switch toggle in new[] { _dark, _fingers, _tidy, _notebooks, _files }) toggle.IsCheckedChanged += (_, _) => Apply();
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || e.Handled) return;
            Close();
            e.Handled = true;
        };
    }

    /// <summary>This build's version, such as "2.0.0-preview.1".</summary>
    static string Version =>
        (typeof(SettingsSheet).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0] ?? "";

    // The label wraps, so large text doesn't cut it off.
    static Controls.Switch Toggle(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
        [Avalonia.Automation.AutomationProperties.NameProperty] = text,
    };

    static TextBlock Caption(string text) => new() { Text = text, Classes = { "caps" }, Margin = new Thickness(4, 10, 0, 2) };

    /// <summary>Settings that belong together, on a card of their own with a hairline between them.</summary>
    static Control Group(params Control[] rows)
    {
        var stack = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0)
            {
                var line = new Border { Height = 1, Margin = new Thickness(0, 2) };
                line.Bind(Border.BackgroundProperty, line.GetResourceObservable("Line"));
                stack.Children.Add(line);
            }
            rows[i].Margin = new Thickness(0, 4);
            stack.Children.Add(rows[i]);
        }
        var card = new SmoothBorder { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 4), Child = stack, BorderThickness = new Thickness(1) };
        card.Bind(SmoothBorder.BackgroundProperty, card.GetResourceObservable("Glass"));
        card.Bind(SmoothBorder.BorderBrushProperty, card.GetResourceObservable("Line"));
        return card;
    }

    public void Open()
    {
        _loading = true;
        AppSettings settings = App.Settings;
        _dark.IsChecked = settings.Theme == ThemeMode.Dark;
        _fingers.IsChecked = settings.PenOnly;
        _notebooks.IsChecked = settings.AutosaveNotebooks;
        _files.IsChecked = settings.AutosaveFiles;
        _tidy.IsChecked = settings.TidyAsYouWrite;
        _loading = false;
        Present();
    }

    void Apply()
    {
        if (_loading) return;
        AppSettings settings = App.Settings;
        ThemeMode theme = _dark.IsChecked == true ? ThemeMode.Dark : ThemeMode.Light;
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
