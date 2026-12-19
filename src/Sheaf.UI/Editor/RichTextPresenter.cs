using System.Globalization;
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using TextLayout = Avalonia.Media.TextFormatting.TextLayout;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// The text box typed into on the page, showing each stretch of the box in its own style (a bold word, a phrase in
/// another colour, underlined or raised text) while it is typed. Only how the text is laid out changes: the text box
/// itself still does the typing, the keyboard on a phone, the caret, choosing text and copying, so they all match what
/// is shown; chosen text keeps its own colours over the selection's wash. While a phone's keyboard is still composing a word, it shows as the base text box would.
/// </summary>
public sealed class RichTextPresenter : TextPresenter
{
    double _width = double.PositiveInfinity;

    /// <summary>The text box being typed into; its stretches of style are read each time the text is laid out.</summary>
    public PageObject? Item { get; set; }

    /// <summary>How a box's font names map to the app's own fonts (the PDF's Geist names to the bundled Geist).</summary>
    public Func<string, FontFamily>? FontOf { get; set; }

    /// <summary>Lays the text out again: its styles changed without its text changing.</summary>
    public void Restyle() => InvalidateTextLayout();

    protected override Size MeasureOverride(Size availableSize)
    {
        _width = availableSize.Width;
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Math.Abs(finalSize.Width - _width) > 0.5 && TextWrapping != TextWrapping.NoWrap) _width = finalSize.Width;
        return base.ArrangeOverride(finalSize);
    }

    protected override TextLayout CreateTextLayout()
    {
        if (Item is not { } item || !string.IsNullOrEmpty(PreeditText) || PasswordChar != default) return base.CreateTextLayout();
        string text = Text ?? "";
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        // Chosen text keeps its own colours: the selection is a light wash behind it (EditorView.LookLikeText).
        var overrides = new List<ValueSpan<TextRunProperties>>();
        int at = 0;
        foreach (TextSpan span in TextStyling.Stretches(item))
        {
            int end = Math.Min(text.Length, at + span.Length);
            if (end > at) overrides.Add(new ValueSpan<TextRunProperties>(at, end - at, Look(span)));
            at = end;
            if (at >= text.Length) break;
        }
        double width = _width <= 0 || double.IsNaN(_width) ? double.PositiveInfinity : _width;
        return new TextLayout(text, typeface, FontSize, Foreground, TextAlignment, TextWrapping, null, null, FlowDirection,
            width, double.PositiveInfinity, LineHeight, LetterSpacing, 0, FontFeatures, overrides);
    }

    /// <summary>How one stretch is drawn: its weight, slant, font, size (raised and lowered text smaller), line and colour.</summary>
    GenericTextRunProperties Look(TextSpan span)
    {
        FontFamily family = span.Font.Length > 0 && FontOf is { } map ? map(span.Font) : FontFamily;
        var typeface = new Typeface(family, span.Italic ? FontStyle.Italic : FontStyle.Normal, span.Bold ? FontWeight.Bold : FontWeight.Normal, FontStretch);
        double size = FontSize * span.Script switch
        {
            TextScript.Super or TextScript.Sub => Sheaf.Core.Editing.TextLayout.ScriptScale,
            TextScript.Over or TextScript.Under => Sheaf.Core.Editing.TextLayout.FractionScale,
            _ => 1,
        };
        BaselineAlignment baseline = span.Script switch
        {
            TextScript.Super or TextScript.Over => BaselineAlignment.Superscript,
            TextScript.Sub or TextScript.Under => BaselineAlignment.Subscript,
            _ => BaselineAlignment.Baseline,
        };
        IBrush ink = new SolidColorBrush(Palettes.ToColor(span.Color | unchecked((int)0xFF000000)));
        return new GenericTextRunProperties(typeface, size, span.Underline ? TextDecorations.Underline : null, ink, null, baseline, CultureInfo.CurrentCulture, FontFeatures);
    }
}
