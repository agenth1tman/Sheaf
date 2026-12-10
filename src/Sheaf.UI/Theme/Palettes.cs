using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Sheaf.UI.Theme;

/// <summary>
/// Sheaf's colours (<see cref="Shared.Design.Theme"/>) as brushes the screens look up by name, such as
/// <c>{DynamicResource Panel}</c>. Switching theme swaps them, and everything showing them repaints.
/// </summary>
public static class Palettes
{
    /// <summary>The theme changed; windows with their own frame follow it.</summary>
    public static event EventHandler? Changed;

    public static void Use(Application app, ThemeMode mode)
    {
        Palette palette = mode == ThemeMode.Light ? Shared.Design.Theme.Light : Shared.Design.Theme.Dark;
        app.RequestedThemeVariant = mode == ThemeMode.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        Shared.Design.Theme.Use(mode);
        Set(app, "Chrome", palette.Chrome);
        Set(app, "Panel", palette.Panel);
        Set(app, "Raised", palette.Raised);
        Set(app, "Hover", palette.Hover);
        Set(app, "Active", palette.Active);
        Set(app, "Line", palette.Line);
        Set(app, "Line2", palette.Line2);
        Set(app, "Canvas", palette.Canvas);
        Set(app, "Text", palette.Text);
        Set(app, "Text2", palette.Text2);
        Set(app, "Text3", palette.Text3);
        Set(app, "Disabled", palette.Disabled);
        Set(app, "Accent", palette.Accent);
        Set(app, "AccentHover", palette.AccentHover);
        Set(app, "AccentPressed", palette.AccentPressed);
        Set(app, "AccentSoft", palette.AccentSoft);
        Set(app, "AccentText", palette.AccentText);
        Set(app, "Danger", palette.Danger);
        Set(app, "DangerText", palette.DangerText);
        Set(app, "Success", palette.Success);
        Set(app, "Warning", palette.Warning);
        // Fluent's own controls (text boxes, scroll bars) take the accent too.
        app.Resources["SystemAccentColor"] = ToColor(palette.Accent);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    static void Set(Application app, string name, Gdi.Color color)
    {
        app.Resources[name] = new SolidColorBrush(ToColor(color));
        app.Resources[name + "Color"] = ToColor(color);
    }

    public static Color ToColor(Gdi.Color color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    public static Color ToColor(int argb) => Color.FromUInt32(unchecked((uint)argb));
}
