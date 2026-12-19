using Avalonia;
using Avalonia.Media;

namespace Sheaf.UI.Editor;

/// <summary>
/// The kept pens drawn as pens (the mock-ups' look, chosen by Umer): each kind its own shape, standing tip up in a 26 by
/// 104 box. The body takes the ink's colour; fountain pens and brushes keep their own handles and show the ink at the
/// nib and a band. A light from the left rounds every body.
/// </summary>
public static class PenArt
{
    public const double Width = 26, Height = 104;

    static readonly Dictionary<string, Geometry> Paths = [];

    static Geometry P(string data)
    {
        if (!Paths.TryGetValue(data, out Geometry? geometry)) Paths[data] = geometry = Geometry.Parse(data);
        return geometry;
    }

    static readonly IBrush Round = Gradient(false, (0, 0x2E000000), (0.22, 0x6BFFFFFF), (0.42, 0x0FFFFFFF), (0.78, 0x1F000000), (1, 0x57000000));
    static readonly IBrush Steel = Gradient(false, (0, 0xFF8E9095), (0.3, 0xFFF2F3F5), (0.6, 0xFFB9BBC0), (1, 0xFF6E7075));
    static readonly IBrush Brass = Gradient(false, (0, 0xFF7A5A26), (0.3, 0xFFF0D9A8), (0.62, 0xFFC39A55), (1, 0xFF6B4D1F));
    static readonly IBrush Wood = Gradient(false, (0, 0xFFB98A55), (0.3, 0xFFF1D2A4), (1, 0xFFA9784A));
    static readonly IBrush Dark = new SolidColorBrush(Color.FromUInt32(0xFF1D1C1A));

    static IBrush Gradient(bool down, params (double At, uint Argb)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = down ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(1, 0, RelativeUnit.Relative),
        };
        foreach (var (at, argb) in stops) brush.GradientStops.Add(new GradientStop(Color.FromUInt32(argb), at));
        return brush.ToImmutable();
    }

    static Color Mix(Color a, Color b, double f) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

    /// <summary>Draws a pen of a kind ("fountain", "pencil"...) in an ink colour, with its box's top left at the origin.</summary>
    public static void Draw(DrawingContext g, string art, Color ink)
    {
        IBrush c = new SolidColorBrush(ink), light = new SolidColorBrush(Mix(ink, Colors.White, 0.55)), deep = new SolidColorBrush(Mix(ink, Colors.Black, 0.3));
        void Body(double x, double y, double w, double h, double r, IBrush fill)
        {
            var rect = new RoundedRect(new Rect(x, y, w, h), r);
            g.DrawRectangle(fill, null, rect);
            g.DrawRectangle(Round, null, rect);
        }
        void Shape(string data, IBrush fill) => g.DrawGeometry(fill, null, P(data));
        void Line(double x1, double y1, double x2, double y2, IBrush brush, double width) => g.DrawLine(new Pen(brush, width), new Point(x1, y1), new Point(x2, y2));
        switch (art)
        {
            case "fountain":
                Shape("M13,2 L8.2,21 L17.8,21 Z", Brass);
                Line(13, 6, 13, 17, deep, 0.8);
                g.DrawEllipse(c, null, new Point(13, 15.5), 1.1, 1.1);
                Body(7.5, 21, 11, 9, 1.5, Dark);
                Body(6, 30, 14, 74, 3, c);
                g.DrawRectangle(Brass, null, new Rect(6, 38, 14, 2.2));
                break;
            case "ball":
                Shape("M13,3 L9,19 L17,19 Z", Steel);
                g.DrawEllipse(c, null, new Point(13, 3.6), 0.9, 0.9);
                Body(8, 19, 10, 85, 2.5, c);
                break;
            case "fineliner":
                g.DrawRectangle(Steel, null, new Rect(12, 2, 2, 10));
                g.DrawEllipse(c, null, new Point(13, 2.4), 1.1, 1.1);
                Shape("M9,22 L12,12 L14,12 L17,22 Z", new SolidColorBrush(Color.FromRgb(0x9A, 0x98, 0x93)));
                Body(7, 22, 12, 82, 2, new SolidColorBrush(Color.FromRgb(0xF4, 0xF2, 0xEC)));
                g.DrawRectangle(c, null, new Rect(7, 30, 12, 6));
                break;
            case "pencil":
                Shape("M13,2 L11,8.5 L15,8.5 Z", new SolidColorBrush(Mix(ink, Color.FromRgb(0x2A, 0x2A, 0x2A), 0.35)));
                Shape("M11,8.5 L6.5,26 L19.5,26 L15,8.5 Z", Wood);
                Body(6.5, 25.5, 13, 78.5, 0, c);
                Line(10.8, 26, 10.8, 104, new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)), 0.7);
                Line(15.2, 26, 15.2, 104, new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)), 0.7);
                break;
            case "highlighter":
                Shape("M9,4 L17,9 L17,18 L9,18 Z", c);
                Body(6.5, 18, 13, 6, 0, new SolidColorBrush(Color.FromRgb(0xD9, 0xD6, 0xCF)));
                Body(4, 24, 18, 80, 3.5, light);
                g.DrawRectangle(new SolidColorBrush(ink, 0.75), null, new Rect(4, 32, 18, 16));
                break;
            case "marker":
                Shape("M9,16 L9,9 A4,4 0 0 1 17,9 L17,16 Z", c);
                Body(6.5, 16, 13, 7, 0, new SolidColorBrush(Color.FromRgb(0x2A, 0x29, 0x27)));
                Body(4.5, 23, 17, 81, 3, c);
                g.DrawRectangle(new SolidColorBrush(Colors.White, 0.5), null, new Rect(4.5, 30, 17, 3));
                break;
            case "inkbrush":
                Shape("M13,0 C15.5,7 18,13 17,22 L9,22 C8,13 10.5,7 13,0 Z", c);
                g.DrawRectangle(Steel, null, new Rect(8.5, 22, 9, 12));
                Shape("M8.5,34 L17.5,34 L16.5,104 L9.5,104 Z", new SolidColorBrush(Color.FromRgb(0x1E, 0x1A, 0x17)));
                g.DrawRectangle(Round, null, new Rect(8.5, 34, 9, 70));
                break;
            case "brushpen":
                Shape("M13,1 C15,7 16.5,13 16,20 L10,20 C9.5,13 11,7 13,1 Z", c);
                g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2A, 0x29, 0x27)), null, new Rect(8, 20, 10, 7));
                Body(7, 27, 12, 77, 2.5, c);
                break;
            case "calligraphy":
                Shape("M8.5,3 L17.5,3 L17,20 L9,20 Z", Steel);
                Line(8.5, 3, 17.5, 3, c, 2);
                Body(8, 20, 10, 10, 0, new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x20)));
                Body(8.5, 30, 9, 74, 0, c);
                break;
            case "charcoal":
                Shape("M7.5,6 L10,2.5 L13.5,4 L17,1.8 L18.5,6 L18.5,104 L7.5,104 Z", new SolidColorBrush(Mix(ink, Color.FromRgb(0x11, 0x11, 0x11), 0.45)));
                Body(7.5, 40, 11, 64, 0, new SolidColorBrush(Color.FromRgb(0xE9, 0xE4, 0xD8)));
                Line(7.5, 48, 18.5, 48, c, 1.2);
                Line(7.5, 52, 18.5, 52, c, 1.2);
                break;
            case "crayon":
                Shape("M10,3 L8,14 L18,14 L16,3 Z", c);
                Body(8, 14, 10, 90, 0, c);
                Body(8, 24, 10, 80, 0, light);
                Line(8, 30, 18, 30, deep, 1.2);
                Line(8, 33, 18, 33, deep, 1.2);
                break;
            case "gouache":
                Shape("M7.5,22 L7.5,7 Q13,0 18.5,7 L18.5,22 Z", c);
                g.DrawRectangle(Steel, null, new Rect(7.5, 22, 11, 14));
                Shape("M7.5,36 L18.5,36 L17,104 L9,104 Z", Wood);
                break;
            case "watercolour":
                Shape("M13,1 C17,8 19,14 17.5,23 L8.5,23 C7,14 9,8 13,1 Z", new SolidColorBrush(ink, 0.9));
                g.DrawRectangle(Brass, null, new Rect(8.5, 23, 9, 12));
                Shape("M8.5,35 L17.5,35 L15.5,104 L10.5,104 Z", new SolidColorBrush(Color.FromRgb(0x2F, 0x3A, 0x33)));
                g.DrawRectangle(Round, null, new Rect(8.5, 35, 9, 69));
                break;
            case "airbrush":
                Shape("M11.5,2 L14.5,2 L16,12 L10,12 Z", Steel);
                g.DrawEllipse(c, null, new Point(13, 2), 1.2, 1.2);
                g.DrawRectangle(Steel, null, new RoundedRect(new Rect(7, 12, 12, 92), 5));
                Body(9, 30, 8, 12, 2, c);
                break;
        }
    }

    /// <summary>Which drawing a brush is shown with: one's own brush is drawn as the brush it came from.</summary>
    public static string ArtOf(Shared.Ink.BrushInfo brush) => ArtOf(brush.BasedOn);

    /// <summary>Which drawing a built-in brush is shown with.</summary>
    public static string ArtOf(string brushId) => brushId switch
    {
        "6b" => "pencil",
        "air" or "spray" => "airbrush",
        _ => brushId,
    };
}
