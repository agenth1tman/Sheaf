using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Sheaf.UI.Theme;

/// <summary>
/// Sheaf 2.0's colours (<see cref="Atelier"/>) as brushes the screens look up by name, such as
/// <c>{DynamicResource Panel}</c>. Switching theme swaps them, and everything showing them repaints. Drawing that
/// reads <see cref="Shared.Design.Theme.Current"/> (the selection on a page) gets the same colours.
/// </summary>
public static class Palettes
{
    /// <summary>The theme changed; windows with their own frame follow it.</summary>
    public static event EventHandler? Changed;

    /// <summary>How bright the theme keeps the blurred picture behind glass (<see cref="AtelierExtras.GlassDim"/>).</summary>
    public static double GlassDim { get; private set; } = 1;

    /// <summary>How much the theme's glass lifts the colours behind it (<see cref="AtelierExtras.GlassSaturation"/>).</summary>
    public static double GlassSaturation { get; private set; } = 1.8;

    public static void Use(Application app, ThemeMode mode)
    {
        Palette palette = Atelier.PaletteFor(mode);
        AtelierExtras extras = Atelier.ExtrasFor(mode);
        (GlassDim, GlassSaturation) = (extras.GlassDim, extras.GlassSaturation);
        app.RequestedThemeVariant = mode == ThemeMode.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        Shared.Design.Theme.Use(palette, mode);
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
        // Glass, and denser glass for popovers and menus (the mock-ups' glass2: they open over the cards too, whose own
        // content shouldn't read through them). Always frosted, whatever Windows' "Transparency effects" says: frosted
        // glass is Sheaf's look.
        Set(app, "Glass", extras.Glass);
        Set(app, "GlassDense", Gdi.Color.FromArgb(0xDC, extras.Glass));
        // Over other bars, which the frost behind a sheet does not blur: solid, so they don't show through as ghosts.
        Set(app, "GlassSheet", Gdi.Color.FromArgb(0xFF, extras.Glass));
        Set(app, "Shadow", extras.Shadow);
        Set(app, "OnAccent", extras.OnAccent);
        Set(app, "Ledge", extras.Ledge);
        Set(app, "Focus", extras.Focus);
        // Fluent's own controls (text boxes, scroll bars, menus) take the accent too.
        app.Resources["SystemAccentColor"] = ToColor(palette.Accent);
        app.Resources["SystemAccentColorDark1"] = ToColor(palette.AccentHover);
        app.Resources["SystemAccentColorLight1"] = ToColor(palette.AccentHover);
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
