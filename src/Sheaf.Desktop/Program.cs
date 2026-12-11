using Avalonia;
using Sheaf.Shared;
using Sheaf.UI;
using Sheaf.UI.Theme;

namespace Sheaf.Desktop;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // "--sandbox <folder>" keeps every file of a test run in that folder, as the WinForms app does.
        int sandbox = Array.IndexOf(args, "--sandbox");
        if (sandbox >= 0 && sandbox + 1 < args.Length) AppPaths.UseSandbox(args[sandbox + 1]);
        UseTextSize(args, sandbox >= 0);
        PlatformFiles.Current = new RecycleBin();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ActivityLog.Error("unhandled", e.ExceptionObject as Exception ?? new Exception("Unknown error"));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Kept so its change event keeps coming.
    static readonly Windows.UI.ViewManagement.UISettings SystemLook = new();

    /// <summary>
    /// Windows' text size (Accessibility, Text size), followed as it changes. Windows has no bold-text setting. A sandbox
    /// run can try other sizes without changing Windows: "--text-scale 1.5" and "--bold-text".
    /// </summary>
    static void UseTextSize(string[] args, bool sandbox)
    {
        int asked = Array.IndexOf(args, "--text-scale");
        if (sandbox && asked >= 0 && asked + 1 < args.Length && double.TryParse(args[asked + 1], System.Globalization.CultureInfo.InvariantCulture, out double scale))
        {
            TextLook.Use(scale, args.Contains("--bold-text"));
            return;
        }
        TextLook.Use(SystemLook.TextScaleFactor, sandbox && args.Contains("--bold-text"));
        SystemLook.TextScaleFactorChanged += (look, _) => TextLook.Use(look.TextScaleFactor, TextLook.Bold);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
