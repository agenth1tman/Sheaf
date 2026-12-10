using Avalonia;
using Sheaf.Shared;
using Sheaf.UI;

namespace Sheaf.Desktop;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // "--sandbox <folder>" keeps every file of a test run in that folder, as the WinForms app does.
        int sandbox = Array.IndexOf(args, "--sandbox");
        if (sandbox >= 0 && sandbox + 1 < args.Length) AppPaths.UseSandbox(args[sandbox + 1]);
        PlatformFiles.Current = new RecycleBin();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ActivityLog.Error("unhandled", e.ExceptionObject as Exception ?? new Exception("Unknown error"));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
