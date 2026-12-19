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
        // Menus, lists and popovers open inside the window, as on Android: there the editor's frosted glass can show the
        // page through them (a popup window of its own sees nothing behind it), and the inspector's pictures show them.
        // The cost is that one can't reach past the window's edge.
        _overlayPopups = true;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    static bool _overlayPopups;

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

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().With(new Win32PlatformOptions { OverlayPopups = _overlayPopups }).LogToTrace();
}
