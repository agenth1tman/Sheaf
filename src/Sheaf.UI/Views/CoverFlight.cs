using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>
/// A notebook opening: its cover leaves the shelf and grows to fill the window, turning from its pigment to the
/// desk's colour as the editor fades in over it; closing runs it back to where the cover stands. Only draws (one
/// rounded board a frame), so the motion costs no layout.
/// </summary>
public sealed class CoverFlight : Control
{
    Rect _from, _to;
    Color _cover, _desk;
    double _progress;
    SpringMotion? _spring;

    public CoverFlight()
    {
        IsHitTestVisible = false;
        IsVisible = false;
    }

    /// <summary>
    /// Flies between the cover's place, <paramref name="cover"/>, and the whole window, <paramref name="window"/> (in this
    /// control's coordinates): out to the window when <paramref name="opening"/>, back to the cover when not. Calls
    /// <paramref name="frame"/> with how open it is (0 at the cover, 1 filling the window) each step, and
    /// <paramref name="done"/> once it settles; with <paramref name="hold"/> the board stays, filling the window, until <see cref="Hide"/>.
    /// </summary>
    public void Fly(Rect cover, Rect window, int pigment, bool opening, Action<double> frame, Action done, bool hold = false)
    {
        _from = cover;
        _to = window;
        _cover = Palettes.ToColor(pigment | unchecked((int)0xFF000000));
        _desk = this.TryFindResource("CanvasColor", ActualThemeVariant, out object? found) && found is Color desk ? desk : Colors.Gray;
        IsVisible = true;
        double target = opening ? 1 : 0;
        _spring?.Catch();
        _spring = new SpringMotion(this, MotionTokens.Glide, value =>
        {
            _progress = value;
            frame(Math.Clamp(value, 0, 1));
            InvalidateVisual();
            if (Math.Abs(value - target) < 1e-4)
            {
                IsVisible = hold;
                done();
            }
        });
        _spring.Jump(1 - target);
        _spring.Target = target;
    }

    /// <summary>Takes away a board kept on screen after its flight (<c>hold</c>), once what it stood in for is there.</summary>
    public void Hide() => IsVisible = false;

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    public override void Render(DrawingContext context)
    {
        double t = Math.Clamp(_progress, 0, 1.02);
        var rect = new Rect(Lerp(_from.X, _to.X, t), Lerp(_from.Y, _to.Y, t), Math.Max(1, Lerp(_from.Width, _to.Width, t)), Math.Max(1, Lerp(_from.Height, _to.Height, t)));
        double unit = Math.Max(0.5, _from.Width / 128);
        double radius = Lerp(11 * unit, 0, Math.Clamp(t * 1.2, 0, 1));
        // The pigment gives way to the desk's colour over the middle of the flight.
        double mix = Math.Clamp((t - 0.25) / 0.5, 0, 1);
        var colour = Color.FromArgb(255,
            (byte)Lerp(_cover.R, _desk.R, mix), (byte)Lerp(_cover.G, _desk.G, mix), (byte)Lerp(_cover.B, _desk.B, mix));
        var shadow = new BoxShadows(new BoxShadow { OffsetY = Lerp(20, 0, t) * unit, Blur = Lerp(30, 0, t) * unit, Spread = -14 * unit * (1 - t), Color = Color.FromArgb((byte)(115 * (1 - t)), 0, 0, 0) });
        context.DrawRectangle(new SolidColorBrush(colour), null, new RoundedRect(rect, radius), shadow);
    }
}
