namespace Sheaf.Shared.Design;

/// <summary>What one Atelier theme has beyond <see cref="Palette"/>: glass, the ledge, text on the accent, shadows.</summary>
/// <param name="Glass">See-through surface of floating bars, cards and sheets, drawn over a blurred picture of what's behind.</param>
/// <param name="OnAccent">Text and icons on an accent fill.</param>
/// <param name="Ledge">The frosted shelf notebooks stand on.</param>
/// <param name="Focus">The keyboard focus ring.</param>
/// <param name="Shadow">Colour of shadows, before each one's own opacity.</param>
/// <param name="GlassDim">How bright the blurred picture behind glass is kept (1 as it is): the dark glass darkens it
/// first, as Apple's dark materials do, so colours glow through while white paper behind turns dark grey.</param>
/// <param name="GlassSaturation">How much the glass lifts the colours behind it (1 leaves them).</param>
public sealed record AtelierExtras(Color Glass, Color OnAccent, Color Ledge, Color Focus, Color Shadow, double GlassDim = 1,
    double GlassSaturation = 1.8)
{
    /// <summary>A colour behind glass as the glass shows it: blurred (left out here) and dimmed.</summary>
    public Color Behind(Color color) => Color.FromArgb(color.A, (int)Math.Round(color.R * GlassDim), (int)Math.Round(color.G * GlassDim), (int)Math.Round(color.B * GlassDim));
}

/// <summary>One soft shadow: how far down it falls, how blurred and spread it is, and how dark.</summary>
public readonly record struct Shadow(double OffsetY, double Blur, double Spread, double Opacity);

/// <summary>One step of the type scale, in logical pixels at normal text size.</summary>
public readonly record struct TypeStep(double Size, double LineHeight, TypeFace Face, int Weight, double Tracking = 0, bool Capitals = false);

public enum TypeFace { Serif, Sans, Mono }

/// <summary>
/// Sheaf 2.0's design system, "Atelier" (chosen 2026-12-11): gallery-white walls by day and charcoal by night, one
/// brass accent, notebooks as objects in a floating glass layout. Titles in Instrument Serif, labels in Geist Mono
/// capitals, everything else in Geist. Follows Apple's rules: continuous corners, inner corners concentric with outer
/// ones, capsules, 44 pt touch targets. 1.2 keeps <see cref="Theme.Light"/> and <see cref="Theme.Dark"/>.
/// </summary>
public static class Atelier
{
    public static readonly Palette Light = new(
        Chrome: Hex(0xF1F0EC), Panel: Hex(0xFFFFFF), Raised: Hex(0xE8E6E1), Hover: Hex(0xE2E0DA), Active: Hex(0xD9D6CF),
        Line: Argb(0x17, 0x181614), Line2: Argb(0x29, 0x181614), Canvas: Hex(0xE3E1DB),
        Text: Hex(0x161513), Text2: Hex(0x66635D), Text3: Hex(0x7F7C75), Disabled: Hex(0xB4B1AA),
        Accent: Hex(0x85612A), AccentHover: Hex(0x775624), AccentPressed: Hex(0x684B1F), AccentSoft: Argb(0x1C, 0x85612A),
        AccentText: Hex(0x77561F), Danger: Hex(0xC4372B), DangerText: Hex(0xB3261E), Success: Hex(0x2F7A4F), Warning: Hex(0x8F6210));

    public static readonly Palette Dark = new(
        Chrome: Hex(0x0E0E0F), Panel: Hex(0x18181A), Raised: Hex(0x212124), Hover: Hex(0x2A2A2D), Active: Hex(0x333337),
        Line: Argb(0x14, 0xFFFFFF), Line2: Argb(0x24, 0xFFFFFF), Canvas: Hex(0x070707),
        Text: Hex(0xF2F0EB), Text2: Hex(0xA19E97), Text3: Hex(0x7A7770), Disabled: Hex(0x4E4C48),
        Accent: Hex(0xD5B275), AccentHover: Hex(0xE0C089), AccentPressed: Hex(0xC49F5E), AccentSoft: Argb(0x26, 0xD5B275),
        AccentText: Hex(0xDDBD84), Danger: Hex(0xE5534B), DangerText: Hex(0xFF8A80), Success: Hex(0x4CC38A), Warning: Hex(0xE3B341));

    // Glass: the light glass is 55 % (the mock-ups had 64 %; 72 % in 9l-b hid the frost almost entirely, and white over
    // white paper reads the same at any density). The dark glass is 60 %, as in the mock-ups, over the page darkened
    // to 50 % first: plain 60 % turned mid-grey over white paper and its icons faded into it (under 3:1), and the 82 %
    // used instead showed hardly anything of the page. However it is split, icons over white paper allow only about a
    // fifth of the page through in the dark, so the dark glass lifts colours more (2.6, the light 1.8): white stays
    // dark grey under it and colours show.
    public static readonly AtelierExtras LightExtras = new(
        Glass: Argb(0x8C, 0xFFFFFF), OnAccent: Hex(0xFFFFFF), Ledge: Argb(0xBF, 0xFFFFFF), Focus: Argb(0x8C, 0x85612A), Shadow: Hex(0x1E1A14));

    public static readonly AtelierExtras DarkExtras = new(
        Glass: Argb(0x99, 0x202023), OnAccent: Hex(0x1E1606), Ledge: Argb(0x14, 0xFFFFFF), Focus: Argb(0x99, 0xD5B275), Shadow: Hex(0x000000),
        GlassDim: 0.5, GlassSaturation: 2.6);

    public static Palette PaletteFor(ThemeMode mode) => mode == ThemeMode.Light ? Light : Dark;

    public static AtelierExtras ExtrasFor(ThemeMode mode) => mode == ThemeMode.Light ? LightExtras : DarkExtras;

    // Type: serif for titles, sans for reading and controls, mono capitals for small labels ("12 PAGES · TODAY").
    public static readonly TypeStep Display = new(46, 48, TypeFace.Serif, 400, -0.01);
    public static readonly TypeStep Title = new(30, 34, TypeFace.Serif, 400);
    public static readonly TypeStep Heading = new(22, 26, TypeFace.Serif, 400);
    public static readonly TypeStep Body = new(13, 18, TypeFace.Sans, 400);
    public static readonly TypeStep Strong = new(13, 18, TypeFace.Sans, 500);
    public static readonly TypeStep Small = new(12, 16, TypeFace.Sans, 400);
    public static readonly TypeStep Label = new(10.5, 14, TypeFace.Mono, 500, 0.08, Capitals: true);
    public static readonly TypeStep Number = new(12, 16, TypeFace.Mono, 500);

    /// <summary>
    /// Instrument Serif has one weight, so with the system's bold text on, titles are set in Geist instead, which has
    /// a semibold that reads as bold.
    /// </summary>
    public static TypeFace TitleFace(bool boldText) => boldText ? TypeFace.Sans : TypeFace.Serif;

    // Spacing: a 4-point grid.
    public const double Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16, Space5 = 20, Space6 = 24, Space8 = 32, Space10 = 40;

    // Corners, drawn continuous (see ContinuousCorners). A capsule is half its height.
    public const double RadiusSmall = 8, RadiusControl = 12, RadiusCard = 20, RadiusPanel = 28, RadiusSheet = 44;

    /// <summary>
    /// The radius of a corner inside another, <paramref name="padding"/> in from it, so the gap between them is even all
    /// the way round (Apple's concentric corners). Never below <paramref name="least"/>.
    /// </summary>
    public static double Concentric(double outer, double padding, double least = 4) => Math.Max(least, outer - padding);

    // Touch and pointer targets.
    public const double TouchTarget = 44, PointerTarget = 28;

    // Glass: how much it blurs what's behind it (each theme's glass says how much it lifts the colours).
    public const double GlassBlur = 24;

    /// <summary>Shadows by height: 1 for things on the surface, 2 for cards and covers, 3 for floating bars and sheets.</summary>
    public static IReadOnlyList<Shadow> Elevation(int level, ThemeMode mode)
    {
        double k = mode == ThemeMode.Dark ? 3 : 1;
        return level switch
        {
            <= 1 => [new(1, 2, 0, 0.06 * k)],
            2 => [new(1, 2, 0, 0.05 * k), new(14, 34, -10, Math.Min(0.6, 0.16 * k))],
            _ => [new(10, 24, -8, Math.Min(0.5, 0.14 * k)), new(34, 70, -20, Math.Min(0.7, 0.22 * k))],
        };
    }

    /// <summary>
    /// Notebook covers in artists' pigments, as the mock-ups have them (Sheaf 1.2 keeps its own brighter colours;
    /// notebooks made with those keep them).
    /// </summary>
    public static IReadOnlyList<(string Name, int Argb)> Covers { get; } =
    [
        ("Lamp Black", unchecked((int)0xFF26252A)), ("Ultramarine", unchecked((int)0xFF2C3D8F)), ("Burnt Sienna", unchecked((int)0xFF8E3B2C)),
        ("Terre Verte", unchecked((int)0xFF7D8C79)), ("Bone", unchecked((int)0xFFE6E0D4)), ("Yellow Ochre", unchecked((int)0xFFB9822E)),
        ("Payne’s Grey", unchecked((int)0xFF4A5763)), ("Viridian", unchecked((int)0xFF2F5D4A)), ("Alizarin", unchecked((int)0xFF7A2E35)),
        ("Prussian Blue", unchecked((int)0xFF23384D)),
    ];

    /// <summary>Whether a cover is light enough that its title is set in dark ink rather than white.</summary>
    public static bool IsLightCover(int argb)
    {
        double r = (argb >> 16 & 0xFF) / 255.0, g = (argb >> 8 & 0xFF) / 255.0, b = (argb & 0xFF) / 255.0;
        return 0.2126 * r + 0.7152 * g + 0.0722 * b > 0.6;
    }

    static Color Hex(int rgb) => Theme.Hex(rgb);

    static Color Argb(int alpha, int rgb) => Color.FromArgb(alpha, Theme.Hex(rgb));
}
