using Avalonia;
using Avalonia.Media;

namespace Sheaf.UI.Controls;

/// <summary>
/// Keeps a control as one picture on the graphics card (Avalonia's bitmap cache), drawn again only where it changes.
/// Whenever something moves over or under a bar, a card or a cover (the page scrolling under the dock, a sheet rising
/// over Home), everything it touches is drawn again that frame: each button's outline, each icon's strokes, each word.
/// Measured on a scroll of the editor at 1,400 by 900, that was 9 to 10 ms of the render thread a frame, two frames of
/// a 200 Hz screen, nearly all of it the bars. Kept, a bar is one picture laid down, whatever is in it.
/// <para>Set <c>c:Layer.Kept="True"</c> in XAML or a style; each control gets a cache of its own.</para>
/// </summary>
public static class Layer
{
    public static readonly AttachedProperty<bool> KeptProperty = AvaloniaProperty.RegisterAttached<Visual, bool>("Kept", typeof(Layer));

    static Layer()
    {
        KeptProperty.Changed.AddClassHandler<Visual>((visual, change) => visual.CacheMode = change.NewValue is true ? new BitmapCache() : null);
    }

    public static bool GetKept(Visual visual) => visual.GetValue(KeptProperty);

    public static void SetKept(Visual visual, bool value) => visual.SetValue(KeptProperty, value);
}
