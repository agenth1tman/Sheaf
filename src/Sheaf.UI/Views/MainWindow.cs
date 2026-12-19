using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>The window on Windows: the main view, opening where it was last closed.</summary>
public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = AppPaths.IsSandbox ? "Sheaf (sandbox)" : "Sheaf";
        MinWidth = 360;
        MinHeight = 480;
        // Sheaf draws its own title bar (its top bars, with Controls/WindowButtons); Windows keeps the border,
        // the shadow, resizing and snapping.
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 40;
        WindowDecorations = WindowDecorations.BorderOnly;
        Content = new MainView();
        AppSettings settings = App.Settings;
        if (settings.HasWindowBounds)
        {
            Width = settings.WindowWidth;
            Height = settings.WindowHeight;
            Position = new PixelPoint(settings.WindowX, settings.WindowY);
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (settings.WindowMaximized) WindowState = WindowState.Maximized;
        }
        else
        {
            Width = 1280;
            Height = 820;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    bool _saved;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        UseTitleBarTheme();
        Palettes.Changed += (_, _) => UseTitleBarTheme();
    }

    /// <summary>Windows' own title bar in the app's theme: dark with the dark theme (Windows 10 1809 and later).</summary>
    void UseTitleBarTheme()
    {
#if WINDOWS
        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero) return;
        int dark = App.Settings.Theme == ThemeMode.Dark ? 1 : 0;
        // 20 is the attribute's number from Windows 10 20H1 on; 19 before that.
        if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0) DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
#endif
    }

#if WINDOWS
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
#endif

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // What isn't saved yet is saved first; then the window closes for real.
        if (!_saved && Content is MainView { Editor: { } editor })
        {
            e.Cancel = true;
            await editor.CloseAsync();
            _saved = true;
            Close();
            return;
        }
        AppSettings settings = App.Settings;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowX = Position.X;
            settings.WindowY = Position.Y;
            settings.WindowWidth = (int)Width;
            settings.WindowHeight = (int)Height;
        }
        App.SaveSettings();
    }
}
