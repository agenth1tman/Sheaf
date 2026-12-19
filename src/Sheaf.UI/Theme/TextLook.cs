using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;

namespace Sheaf.UI.Theme;

/// <summary>
/// Text size and weight as the system asks for them (Android's font size and bold text, Windows' text size), as
/// resources the styles look up, such as <c>{DynamicResource TextSize}</c>, and the Atelier type scale
/// (<see cref="Atelier"/>): Instrument Serif titles, Geist text, Geist Mono labels. The apps report the system's
/// choice with <see cref="Use"/> at start and whenever it changes; everything showing text resizes.
/// </summary>
public static class TextLook
{
    public static readonly FontFamily Serif = new("avares://Sheaf.UI/Assets/Fonts#Instrument Serif");
    public static readonly FontFamily Sans = new("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist");
    public static readonly FontFamily Mono = new("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist Mono");

    /// <summary>How much larger than normal text is, 1 for normal.</summary>
    public static double Scale { get; private set; } = 1;

    /// <summary>Whether the system asks for bold text.</summary>
    public static bool Bold { get; private set; }

    /// <summary>The system's text size changed: things that measure text themselves measure again.</summary>
    public static event EventHandler? Changed;

    /// <summary>Takes the system's text size and bold setting; can be called before the app has started.</summary>
    public static void Use(double scale, bool bold)
    {
        // Android goes from 0.85 to 2 and Windows from 1 to 2.25; past 2 the toolbars can't hold their buttons.
        Scale = Math.Clamp(double.IsFinite(scale) ? scale : 1, 0.85, 2);
        Bold = bold;
        if (Application.Current is { } app) Dispatcher.UIThread.Post(() => Apply(app));
    }

    public static void Apply(Application app)
    {
        app.Resources["SerifFont"] = Serif;
        app.Resources["SansFont"] = Sans;
        app.Resources["MonoFont"] = Mono;
        app.Resources["TextSize"] = Atelier.Body.Size * Scale;
        app.Resources["SmallSize"] = Atelier.Small.Size * Scale;
        app.Resources["LabelSize"] = Atelier.Label.Size * Scale;
        app.Resources["LabelSpacing"] = Atelier.Label.Size * Atelier.Label.Tracking * Scale;
        app.Resources["NumberSize"] = Atelier.Number.Size * Scale;
        // Titles are serif; with bold text they are Geist, which has a weight that reads as bold (Instrument Serif has one).
        bool serif = Atelier.TitleFace(Bold) == TypeFace.Serif;
        app.Resources["TitleFont"] = serif ? Serif : Sans;
        app.Resources["TitleWeight"] = serif ? FontWeight.Normal : FontWeight.Bold;
        // A serif title reads smaller than Geist at the same size, so Geist titles are set a little smaller.
        double sans = serif ? 1 : 0.8;
        app.Resources["DisplaySize"] = Atelier.Display.Size * Scale * sans;
        app.Resources["HeadingSize"] = 26 * Scale * sans;
        app.Resources["TitleSize"] = 20 * Scale * sans;
        // Fluent's own controls (text boxes, lists, menus).
        app.Resources["ControlContentThemeFontSize"] = 14 * Scale;
        // Bold text adds 300 to every weight, as Android does; Geist's heaviest is Bold.
        app.Resources["TextWeight"] = Bold ? FontWeight.Bold : FontWeight.Normal;
        app.Resources["MediumWeight"] = Bold ? FontWeight.Bold : FontWeight.Medium;
        app.Resources["SemiBoldWeight"] = Bold ? FontWeight.Bold : FontWeight.SemiBold;
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
