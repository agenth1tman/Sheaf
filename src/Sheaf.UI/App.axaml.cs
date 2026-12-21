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
        UseTestSwitches();
        Task.Run(AppPaths.CleanOldWork);
        Core.Notes.HandwritingReader.WarmUp();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            Ready((MainView)window.Content!);
            // The system's motion setting may have changed while Sheaf was behind other windows.
            window.Activated += (_, _) => ((MainView)window.Content!).FollowMotionSetting();
            // A PDF or a picture given when starting (double-clicked, or "Open with") opens straight away.
            if (desktop.Args?.FirstOrDefault(arg => (arg.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || Sheaf.Shared.Editing.ImageDocuments.IsPicture(arg)) && File.Exists(arg)) is { } file) Open(file);
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            var main = new MainView();
            single.MainView = main;
            Ready(main);
            // A phone may end an app in the background without warning: what isn't saved is saved as it goes there.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Deactivated += async (_, e) =>
                {
                    if (e.Kind == ActivationKind.Background) await main.SaveNowAsync();
                };
                // "Remove animations" may have been turned on while Sheaf was in the background.
                activatable.Activated += (_, _) => main.FollowMotionSetting();
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void SaveSettings() => SettingsStore.Save(Settings);

    /// <summary>
    /// Sandbox runs only: "--inspect [port]" starts the inspector (Inspect/Inspector), "--reduce-motion" turns motion
    /// off without changing the system's setting, "--slide-menus" shows the touch menus whose submenus slide in place
    /// (as on Android), and "--frame-log" writes frame timing to the activity log every few seconds while anything
    /// moves.
    /// </summary>
    static void UseTestSwitches()
    {
        if (!AppPaths.IsSandbox) return;
        string[] args = Environment.GetCommandLineArgs();
        int inspect = Array.IndexOf(args, "--inspect");
        if (inspect >= 0)
            Inspect.Inspector.Start(inspect + 1 < args.Length && int.TryParse(args[inspect + 1], out int port) ? port : Inspect.Inspector.DefaultPort);
        if (args.Contains("--reduce-motion")) Motion.Force(true);
        if (args.Contains("--slide-menus")) Editor.SlideMenu.Force();
        // "--render-hz 200": frames on a steady clock, for timing them while the screens are asleep.
        int hz = Array.IndexOf(args, "--render-hz");
        if (hz >= 0 && hz + 1 < args.Length && double.TryParse(args[hz + 1], System.Globalization.CultureInfo.InvariantCulture, out double rate)) Inspect.FrameProbe.UseSteadyClock(rate);
        if (!args.Contains("--frame-log")) return;
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            if (Motion.Frames.Count < 30) return;
            ActivityLog.Write(Motion.Frames.Summary());
            Motion.Frames.Clear();
        };
        timer.Start();
    }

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
