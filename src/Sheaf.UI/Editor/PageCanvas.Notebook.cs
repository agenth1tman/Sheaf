using Avalonia;
using Avalonia.Media;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// The notebook's next sheet: a dashed sheet the size of the last page, after it, as the next page of a paper
/// notebook. Tapping it or starting to write on it adds the page there first (the view stays where it is), so the
/// writing carries on onto it.
/// </summary>
public partial class PageCanvas
{
    bool _showNextSheet;
    Rect? _nextSheet;
    // The sheet fades in where it now is, after the page before it was added.
    double _sheetShown = 1;
    SpringMotion? _sheetFade;

    /// <summary>Shows the next sheet after the last page (for notebooks).</summary>
    public bool ShowNextSheet
    {
        get => _showNextSheet;
        set
        {
            if (_showNextSheet == value) return;
            _showNextSheet = value;
            Lay();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// The next sheet was pressed: the owner adds the page now (keeping an undo step) and calls
    /// <see cref="PageAppended"/>, so the press carries on onto the new page.
    /// </summary>
    public event EventHandler? NextSheetAsked;

    /// <summary>Lays out the next sheet after the last page, at <paramref name="y"/>; returns where the content ends below it.</summary>
    double LayNextSheet(double y)
    {
        _nextSheet = null;
        if (!_showNextSheet || _pages.Count == 0) return y;
        Rect last = _pages[^1];
        _nextSheet = new Rect(last.X, y, last.Width, last.Height);
        return y + last.Height + Gap;
    }

    /// <summary>Whether a press at a point of the canvas is on the next sheet.</summary>
    bool OnNextSheet(Point point) => _nextSheet is { } sheet && sheet.Contains(point + new Vector(_offsetX, _offsetY));

    /// <summary>
    /// A page was added at the end: laid out again, keeping every page's picture and the place in the document (the
    /// new page shows where the sheet was, and a new sheet fades in below it).
    /// </summary>
    public void PageAppended()
    {
        double x = _offsetX, y = _offsetY;
        Lay();
        (_offsetX, _offsetY) = (x, y);
        Clamp();
        _sheetFade ??= new SpringMotion(this, MotionTokens.Settle, value =>
        {
            _sheetShown = value;
            InvalidateVisual();
        }, 1);
        _sheetFade.Jump(0);
        _sheetFade.Target = 1;
        InvalidateVisual();
    }

    static FormattedText? _addPageText, _addPageHint;
    static IBrush? _addPageFor;

    void DrawNextSheet(DrawingContext context)
    {
        if (_nextSheet is not { } sheet) return;
        Rect shown = sheet.Translate(new Vector(-_offsetX, -_offsetY));
        if (shown.Bottom < 0 || shown.Top > Bounds.Height || _sheetShown <= 0.01) return;
        IBrush line = Resource("Line2") ?? Brushes.Gray, text = Resource("Text2") ?? Brushes.Gray, quiet = Resource("Text3") ?? Brushes.Gray;
        using var fade = context.PushOpacity(_sheetShown);
        context.DrawRectangle(null, new Pen(line, 1.2, new DashStyle([6, 5], 0)), shown.Deflate(0.6), 6, 6);
        if (!ReferenceEquals(_addPageFor, text))
        {
            _addPageFor = text;
            var face = new Typeface("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist", FontStyle.Normal, FontWeight.Medium);
            _addPageText = new FormattedText("Add Page", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 15, text);
            _addPageHint = new FormattedText(OperatingSystem.IsAndroid() ? "Tap here or start writing" : "Click here or start writing",
                System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist"), 12, quiet);
        }
        // The plus and the words in the middle of what shows of the sheet (above the dock), so they stay in sight as it
        // scrolls into view, but never past its edges.
        double seenTop = Math.Max(shown.Top, _insets.Top), seenBottom = Math.Min(shown.Bottom, Bounds.Height - _insets.Bottom);
        double top = Math.Clamp((seenTop + seenBottom) / 2 - 40, shown.Top + 24, Math.Max(shown.Top + 24, shown.Bottom - 104)), middle = shown.Center.X;
        Icon.Draw(context, "plus", new Rect(middle - 14, top, 28, 28), text);
        context.DrawText(_addPageText!, new Point(middle - _addPageText!.Width / 2, top + 38));
        context.DrawText(_addPageHint!, new Point(middle - _addPageHint!.Width / 2, top + 60));
    }

    static IBrush? Resource(string name) => Application.Current?.Resources.TryGetResource(name, null, out object? found) == true ? found as IBrush : null;
}
