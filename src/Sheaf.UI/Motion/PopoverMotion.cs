using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Sheaf.UI.Theme;

/// <summary>
/// A popover's or menu's opening and closing: it rises from its bottom edge (or drops from its top edge, under a bar)
/// and settles on the Settle spring; closed, it sinks back the way it came, a little quicker, and only then goes. It can
/// be caught mid-way. With reduced motion it only fades, both ways. The editor's popovers and Home's menus share it.
/// </summary>
public static class PopoverMotion
{
    /// <param name="flyout">The popover or menu.</param>
    /// <param name="surfaceOf">Its presenter, found once it has opened (what moves).</param>
    /// <param name="fromBottom">Rising from below (from a dock or a pill at the bottom), else dropping from above.</param>
    /// <param name="opened">Called with the presenter as it opens (the editor frosts the page behind it).</param>
    /// <param name="closed">Called with the presenter once it has gone.</param>
    public static void Attach(PopupFlyoutBase flyout, Func<Control?> surfaceOf, bool fromBottom, Action<Control>? opened = null, Action<Control>? closed = null)
    {
        Control? surface = null;
        flyout.Closed += (_, _) => { if (surface is not null) closed?.Invoke(surface); };
        SpringMotion? spring = null;
        bool leaving = false, gone = false;
        void Apply(double t)
        {
            if (surface is null) return;
            // t runs 0 to 1: from slightly small, low and clear to in place. The spring may pass 1 a touch; only the
            // size and lift follow it, the opacity stops at full.
            surface.Opacity = Math.Clamp(t * 1.6, 0, 1);
            double scale = 0.94 + 0.06 * t;
            surface.RenderTransform = new TransformGroup
            {
                Children = { new ScaleTransform(scale, scale), new TranslateTransform(0, (fromBottom ? 14 : -10) * (1 - t)) },
            };
            // Nearly out of sight on the way out: now it really closes.
            if (leaving && t < 0.04) Go();
        }
        void Go()
        {
            if (gone) return;
            gone = true;
            spring?.Catch();
            flyout.Hide();
        }
        flyout.Opened += (_, _) =>
        {
            leaving = gone = false;
            if ((surface = surfaceOf()) is null) return;
            opened?.Invoke(surface);
            surface.RenderTransformOrigin = new RelativePoint(0.5, fromBottom ? 1 : 0, RelativeUnit.Relative);
            if (Motion.Reduced)
            {
                surface.Opacity = 0;
                surface.Transitions = [new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = Shared.Design.MotionTokens.ReducedFade }];
                surface.Opacity = 1;
                return;
            }
            Apply(0);
            spring = new SpringMotion(surface, Shared.Design.MotionTokens.Settle, Apply);
            spring.Target = 1;
        };
        flyout.Closing += (_, e) =>
        {
            if (gone || surface is null) return;
            // Kept open while it sinks; it closes itself once out of sight.
            e.Cancel = true;
            if (leaving) return;
            leaving = true;
            if (Motion.Reduced || spring is null)
            {
                surface.Opacity = 0;
                Avalonia.Threading.DispatcherTimer.RunOnce(Go, Shared.Design.MotionTokens.ReducedFade);
                return;
            }
            // Out from wherever it is, even mid-way in, on the quicker spring.
            spring.Catch();
            spring = new SpringMotion(surface, Shared.Design.MotionTokens.Snappy, Apply, spring.Value);
            spring.Target = 0;
        };
    }
}
