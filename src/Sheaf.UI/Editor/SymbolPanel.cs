using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// The symbols maths and science text needs (<see cref="MathText.SymbolGroups"/>), under their headings, with the last
/// used in a row at the top: a tap types one into the text box. Above them, the symbol pointed at (or last tapped) and
/// how it is typed in an equation (\theta), so the quick way is learnt along the way. One control that draws its
/// cells itself: as a hundred-odd buttons it took 20 to 80 ms to lay out and style each time its popover rose. It never
/// takes the keyboard, so the text box keeps its caret, and a phone its keyboard.
/// </summary>
public sealed class SymbolPanel : Control
{
    // At the usual text size; larger text makes them taller (TextLook.Scale).
    static double CaptionHeight => Math.Round(26 * TextLook.Scale);
    static double HintHeight => Math.Round(34 * TextLook.Scale);

    // What each symbol is typed as in an equation.
    static readonly Dictionary<string, string> Typed = MathText.Names
        .GroupBy(pair => pair.Value)
        .ToDictionary(group => group.Key, group => "\\" + group.OrderBy(pair => pair.Key.Length).First().Key);

    readonly List<(string Caption, List<string> Symbols)> _groups =
        [.. MathText.SymbolGroups.Select(group => (group.Heading.ToUpperInvariant(), group.Symbols.Select(c => c.ToString()).ToList()))];
    readonly Dictionary<string, FormattedText> _glyphs = [];
    readonly Dictionary<string, FormattedText> _captions = [];
    List<string> _recent = [];
    double _cell = 36;
    int _columns = 10;
    bool _touch;
    // Cells by their place (a symbol can show twice: in the recent row and its group).
    int _hover = -1, _pressed = -1;
    string? _shown;
    IBrush? _ink;

    public SymbolPanel()
    {
        Focusable = false;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, "Symbols");
        Palettes.Changed += (_, _) =>
        {
            _glyphs.Clear();
            _captions.Clear();
            InvalidateVisual();
        };
    }

    /// <summary>A symbol was tapped.</summary>
    public event EventHandler<string>? Picked;

    /// <summary>
    /// Sizes the cells for the hand: 36 DIPs for a mouse, 44 for a finger; as many to a row as fit in
    /// <paramref name="room"/>, up to ten.
    /// </summary>
    public void Fit(bool touch, double room)
    {
        _touch = touch;
        // Larger text makes the cells larger too, so the symbols keep in step with the words round them.
        double cell = Math.Round((touch ? 44 : 36) * Math.Max(1, Math.Min(1.5, TextLook.Scale)));
        int columns = Math.Clamp((int)(room / cell), 5, 10);
        if (cell == _cell && columns == _columns) return;
        if (cell != _cell) _glyphs.Clear();
        _cell = cell;
        _columns = columns;
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>The last symbols used, in a row at the top (none: the row goes).</summary>
    public void ShowRecent(IReadOnlyList<string> recent)
    {
        if (recent.SequenceEqual(_recent)) return;
        _recent = [.. recent];
        InvalidateMeasure();
        InvalidateVisual();
    }

    IEnumerable<(string Caption, List<string> Symbols)> Rows() =>
        _recent.Count > 0 ? _groups.Prepend(("RECENT", _recent)) : _groups;

    int RowsOf(int count) => (count + _columns - 1) / _columns;

    protected override Size MeasureOverride(Size availableSize) =>
        new(_cell * _columns, HintHeight + Rows().Sum(row => CaptionHeight + RowsOf(row.Symbols.Count) * _cell));

    /// <summary>Each cell's place and symbol, top to bottom.</summary>
    IEnumerable<(Rect Box, string Symbol)> Cells()
    {
        double top = HintHeight;
        foreach (var (_, symbols) in Rows())
        {
            top += CaptionHeight;
            for (int i = 0; i < symbols.Count; i++)
                yield return (new Rect(i % _columns * _cell, top + i / _columns * _cell, _cell, _cell), symbols[i]);
            top += RowsOf(symbols.Count) * _cell;
        }
    }

    int CellAt(Point at) => Cells().Select((cell, index) => (cell, index)).FirstOrDefault(each => each.cell.Box.Contains(at), (default, -1)).Item2;

    string? SymbolOf(int index) => index < 0 ? null : Cells().ElementAtOrDefault(index).Symbol;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int under = CellAt(e.GetPosition(this));
        // Fingers don't hover; a mouse or a pen does.
        int hover = e.Pointer.Type == PointerType.Touch ? -1 : under;
        bool changed = hover != _hover;
        if (_pressed >= 0 && under != _pressed)
        {
            _pressed = -1;
            changed = true;
        }
        if (!changed) return;
        _hover = hover;
        if (SymbolOf(hover) is { } shown) _shown = shown;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = _pressed = -1;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = CellAt(e.GetPosition(this));
        if (SymbolOf(_pressed) is { } shown)
        {
            _shown = shown;
            e.Handled = true;
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        int pressed = _pressed;
        _pressed = -1;
        InvalidateVisual();
        if (pressed < 0 || CellAt(e.GetPosition(this)) != pressed || SymbolOf(pressed) is not { } symbol) return;
        e.Handled = true;
        Picked?.Invoke(this, symbol);
    }

    FormattedText Glyph(string symbol)
    {
        if (!_glyphs.TryGetValue(symbol, out FormattedText? text))
            _glyphs[symbol] = text = new FormattedText(symbol, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(MathText.SymbolFont)), _cell * 0.5, _ink);
        return text;
    }

    FormattedText Caption(string caption, double size, IBrush brush, bool mono = true)
    {
        string key = caption + "|" + size + "|" + mono;
        if (!_captions.TryGetValue(key, out FormattedText? text))
        {
            FontFamily family = mono && this.TryFindResource("MonoFont", out object? found) && found is FontFamily font ? font : FontFamily.Default;
            _captions[key] = text = new FormattedText(caption, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(family), size, brush);
            if (mono) text.SetFontWeight(FontWeight.Medium);
        }
        return text;
    }

    IBrush Brush(string key, IBrush fallback) => this.TryFindResource(key, out object? found) && found is IBrush brush ? brush : fallback;

    public override void Render(DrawingContext context)
    {
        // See-through but there, so the whole of each cell takes a tap: only what is drawn is hit, and the glyphs alone
        // left most of each cell (and every gap) dead to the pointer.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        _ink = Brush("Text", Brushes.Black);
        IBrush quiet = Brush("Text3", Brushes.Gray), hover = Brush("Hover", Brushes.LightGray), pressed = Brush("Active", Brushes.Gray);
        double top = HintHeight;
        foreach (var (caption, symbols) in Rows())
        {
            context.DrawText(Caption(caption, Math.Round(11 * TextLook.Scale), quiet), new Point(6, top + 8));
            top += CaptionHeight + RowsOf(symbols.Count) * _cell;
        }
        int index = 0;
        foreach (var (box, symbol) in Cells())
        {
            if (index == _pressed) context.DrawRectangle(pressed, null, new RoundedRect(box.Deflate(2), 10));
            else if (index == _hover) context.DrawRectangle(hover, null, new RoundedRect(box.Deflate(2), 10));
            index++;
            FormattedText glyph = Glyph(symbol);
            context.DrawText(glyph, new Point(box.X + (box.Width - glyph.Width) / 2, box.Y + (box.Height - glyph.Height) / 2));
        }
        // At the top, where it shows however far the symbols are scrolled: the symbol pointed at (or last tapped) and
        // how an equation types it.
        const double hint = 0;
        string how = _shown is null ? (_touch ? "Tap a symbol to type it" : "Point at a symbol to see how an equation types it")
            : Typed.TryGetValue(_shown, out string? typed) ? "In an equation: " + typed : "Tap it to type it";
        double x = 6;
        if (_shown is not null)
        {
            FormattedText big = Glyph(_shown);
            context.DrawText(big, new Point(x, hint + (HintHeight - big.Height) / 2));
            x += _cell * 0.8;
        }
        FormattedText label = Caption(how, Math.Round(12 * TextLook.Scale), quiet, mono: false);
        label.MaxTextWidth = Math.Max(1, Bounds.Width - x - 6);
        label.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(label, new Point(x, hint + (HintHeight - label.Height) / 2));
    }

    /// <summary>Where a symbol's cell is (its first, from the top), for trying the panel through the inspector.</summary>
    public Rect? CellOf(string symbol) => Cells().Where(cell => cell.Symbol == symbol).Select(cell => (Rect?)cell.Box).FirstOrDefault();
}
