using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sheaf.UI.Controls;

/// <summary>
/// Sheaf's mark, as in the app icon: three sheets fanned on a charcoal tile, bound by a band in the accent.
/// Drawn from a 48-unit design at any size.
/// </summary>
public sealed class AppMark : Control
{
    static readonly IBrush Tile = new SolidColorBrush(Color.FromRgb(0x16, 0x15, 0x13));
    static readonly IBrush Back = new SolidColorBrush(Color.FromRgb(0x4A, 0x48, 0x44));
    static readonly IBrush Middle = new SolidColorBrush(Color.FromRgb(0xA2, 0x9E, 0x96));
    static readonly IBrush Front = new SolidColorBrush(Color.FromRgb(0xF2, 0xF0, 0xEB));
    static readonly IBrush Brass = new SolidColorBrush(Color.FromRgb(0xC9, 0xA2, 0x5F));

    public override void Render(DrawingContext context)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        double u = size / 48;
        using var place = context.PushTransform(Matrix.CreateScale(u, u) * Matrix.CreateTranslation((Bounds.Width - size) / 2, (Bounds.Height - size) / 2));
        context.DrawGeometry(Tile, null, Sheaf.UI.Controls.SmoothBorder.Outline(new Rect(0, 0, 48, 48), 13));
        Sheet(context, Back, 13, -11, 23, 24);
        Sheet(context, Middle, 15, 7, 25, 24);
        var front = new Rect(14, 10, 20, 27);
        context.DrawRectangle(Front, null, new RoundedRect(front, 2.5));
        context.FillRectangle(Brass, new Rect(14, 26, 20, 4));
    }

    static void Sheet(DrawingContext context, IBrush brush, double x, double degrees, double cx, double cy)
    {
        Matrix turn = Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(cx, cy);
        using (context.PushTransform(turn))
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, 10, 20, 27), 2.5));
    }
}
