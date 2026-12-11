using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Sheaf.Core.Fonts;
using Sheaf.UI.Theme;
using Sheaf.UI.Views;

namespace Sheaf.UI;

/// <summary>Sheaf on Avalonia: one app for Windows (a window) and Android (a single view), with the same screens.</summary>
public partial class App : Application
{
    /// <summary>The settings, loaded once at start and saved when they change.</summary>
    public static AppSettings Settings { get; private set; } = new();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Settings = SettingsStore.Load();
        Palettes.Use(this, Settings.Theme);
        TextLook.Apply(this);
        EmbeddedFonts.UseForPdfOutput();
        ActivityLog.Write($"Started the Avalonia app{(AppPaths.IsSandbox ? " in sandbox " + AppPaths.DataFolder : "")}");
        Task.Run(AppPaths.CleanOldWork);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            Ready((MainView)window.Content!);
            // A PDF given when starting (double-clicked, or "Open with") opens straight away.
            if (desktop.Args?.FirstOrDefault(arg => arg.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(arg)) is { } file) Open(file);
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            var main = new MainView();
            single.MainView = main;
            Ready(main);
            // A phone may end an app in the background without warning: what isn't saved is saved as it goes there.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Deactivated += async (_, e) =>
                {
                    if (e.Kind == ActivationKind.Background) await main.SaveNowAsync();
                };
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void SaveSettings() => SettingsStore.Save(Settings);

    static MainView? _main;
    static string? _pending;

    /// <summary>
    /// Opens a file handed to the app from outside (another app's "Open with", a file passed when starting), now or
    /// once the app is ready.
    /// </summary>
    public static void Open(string path)
    {
        if (_main is null)
        {
            _pending = path;
            return;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(async () => await _main.OpenAsync(path));
    }

    static void Ready(MainView main)
    {
        _main = main;
        if (_pending is { } path)
        {
            _pending = null;
            Open(path);
        }
    }
}
