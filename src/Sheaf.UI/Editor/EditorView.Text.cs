using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using Sheaf.UI.Views;

namespace Sheaf.UI.Editor;

/// <summary>
/// Text boxes' own parts of the editor: raising and lowering words (x², H₂O), and putting symbols and equations in at
/// the caret. Each works on the words chosen while typing, or the text typed next; raising and lowering a box chosen
/// but not typed in changes all of it.
/// </summary>
public partial class EditorView
{
    /// <summary>Asks for an equation; set by the main view.</summary>
    public EquationSheet? Equation { get; set; }

    SymbolPanel? _symbolPanel;
    readonly Dictionary<int, Flyout> _symbolFlyouts = [];
    // The symbols' popover while it is open.
    Flyout? _symbolsOpen;

    // While the symbols or the equation sheet are open, the text being typed stays open under them though it has lost
    // the keyboard; where its caret was, to put it back.
    bool _inserting;
    (int Start, int End) _insertAt;

    void InitText()
    {
        StyleBox.ScriptRequested += (_, script) => ToggleScript(script);
        StyleBox.SymbolRequested += (_, button) => ShowSymbols(button);
        StyleBox.EquationRequested += async (_, _) => await AskEquationAsync();
    }

    /// <summary>Whether there is a text box to put a symbol or an equation in: one being typed in, or one chosen.</summary>
    bool CanInsertText => _typing is not null || Canvas.Selection is [{ Kind: MarkKind.Text, Locked: false }];

    /// <summary>Ctrl+Shift+= raises and Ctrl+= lowers, as in Word.</summary>
    bool ScriptKey(Avalonia.Input.KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.Key is not (Avalonia.Input.Key.OemPlus or Avalonia.Input.Key.Add)) return false;
        ToggleScript(e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) ? TextScript.Super : TextScript.Sub);
        return true;
    }

    /// <summary>
    /// Raises or lowers the words chosen in the text being typed, or puts them back when they all already are; with
    /// nothing chosen, what is typed next. With text boxes chosen and none typed in, all of their text.
    /// </summary>
    void ToggleScript(TextScript script)
    {
        if (_typing is { } typing)
        {
            int start = Math.Min(TextEditor.SelectionStart, TextEditor.SelectionEnd), end = Math.Max(TextEditor.SelectionStart, TextEditor.SelectionEnd);
            if (end > start) TextStyling.ToggleScript(typing, start, end, script);
            else
            {
                TextSpan next = (_typingStyle ?? TextStyling.StyleAt(typing, TextEditor.CaretIndex)) with { };
                next.Script = next.Script == script ? TextScript.Normal : script;
                _typingStyle = next;
            }
            _rich?.Restyle();
            Canvas.TextChanged(typing);
            UpdateState();
            SyncStyle();
            Dispatcher.UIThread.Post(() => { if (_typing == typing) TextEditor.Focus(); });
            return;
        }
        List<PageObject> boxes = [.. Canvas.Selection.Where(item => item.Kind == MarkKind.Text)];
        if (boxes.Count == 0 || Canvas.SelectionLocked) return;
        TextScript to = boxes.All(box => StyleChoices.ScriptOf(box) == script) ? TextScript.Normal : script;
        RestyleSelection(item => { if (item.Kind == MarkKind.Text) StyleChoices.SetScript(item, to); });
    }

    /// <summary>Starts typing into the text box chosen, when none is being typed in; false when there is no box to type in.</summary>
    bool TypingForInsert()
    {
        if (_typing is not null) return true;
        return Canvas.TypeIntoChosen() && _typing is not null;
    }

    /// <summary>
    /// The symbols, in a frosted popover beside the panel (above it on a phone, or <paramref name="below"/> the box being
    /// typed in); a tap types one at the caret.
    /// </summary>
    void ShowSymbols(Control from, bool below = false)
    {
        if (!TypingForInsert()) return;
        if (_symbolPanel is null)
        {
            _symbolPanel = new SymbolPanel();
            _symbolPanel.Picked += (_, symbol) => PutSymbol(symbol);
        }
        SymbolPanel panel = _symbolPanel;
        bool phone = _room == WidthClass.Compact;
        panel.Fit(SlideMenu.InUse, Math.Min(440, Bounds.Width - 24 - 34));
        panel.ShowRecent(App.Settings.RecentSymbols);
        HoldTyping();
        // Beside the docked panel, from its top, down to just above the quick strip and the dock: over those bars the
        // glass would show them through unblurred. On a phone, above the button, under the top bar.
        Control anchor = !phone && !below && StyleDock.IsVisible ? StyleDock : from;
        double top = anchor.TranslatePoint(default, this)?.Y ?? 0;
        double floor = (QuickStrip.IsVisible ? QuickStrip : Dock).TranslatePoint(default, this)?.Y ?? Bounds.Height;
        double room = phone && !below ? top - DocBar.Bounds.Height - 24 - 34 : below ? Bounds.Height - top - from.Bounds.Height - 24 - 34 : floor - 12 - top - 34;
        int way = below ? 2 : phone ? 1 : 0;
        // One popover for each way it opens, made once and kept with the panel in it: putting the panel's hundred-odd
        // buttons into a new popover restyled them all, about 50 ms in the frame it rose.
        if (!_symbolFlyouts.TryGetValue(way, out Flyout? flyout))
        {
            flyout = new Flyout
            {
                Placement = below ? PlacementMode.BottomEdgeAlignedLeft : phone ? PlacementMode.Top : PlacementMode.LeftEdgeAlignedTop,
                HorizontalOffset = phone || below ? 0 : -8,
                VerticalOffset = below ? 8 : phone ? -8 : 0,
                FlyoutPresenterClasses = { "pen" },
                Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = true },
            };
            Flyout made = flyout;
            Rise(made, () => (made.Content as Control)?.FindAncestorOfType<FlyoutPresenter>(), fromBottom: phone && !below);
            made.Opened += (_, _) => _symbolsOpen = made;
            made.Closed += (_, _) =>
            {
                if (_symbolsOpen == made) _symbolsOpen = null;
                LetTypingGo();
                if (!_recentChanged) return;
                _recentChanged = false;
                App.SaveSettings();
            };
            _symbolFlyouts[way] = flyout;
        }
        var body = (ScrollViewer)flyout.Content!;
        if (panel.Parent is ScrollViewer held && held != body) held.Content = null;
        body.Content = panel;
        body.MaxHeight = Math.Max(160, room);
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// A symbol tapped: typed at the caret in the symbol font, and put first among the recent ones. The recent row shows
    /// it from the next opening (changed now, every symbol would move under the pointer), and is saved then.
    /// </summary>
    void PutSymbol(string symbol)
    {
        InsertIntoTyping([(symbol, TextScript.Normal)]);
        List<string> recent = [symbol, .. App.Settings.RecentSymbols.Where(other => other != symbol)];
        App.Settings.RecentSymbols = [.. recent.Take(8)];
        _recentChanged = true;
    }

    bool _recentChanged;

    /// <summary>The equation sheet; Insert puts the equation in at the caret.</summary>
    async Task AskEquationAsync()
    {
        if (Equation is null || !TypingForInsert()) return;
        _symbolsOpen?.Hide();
        HoldTyping();
        string? typed;
        try { typed = await Equation.AskAsync(); }
        finally { LetTypingGo(); }
        if (typed is null || _typing is null) return;
        InsertIntoTyping(MathText.Parse(typed));
    }

    /// <summary>Keeps the text being typed open while the keyboard goes elsewhere (the symbols, the equation sheet).</summary>
    void HoldTyping()
    {
        _inserting = true;
        _insertAt = (Math.Min(TextEditor.SelectionStart, TextEditor.SelectionEnd), Math.Max(TextEditor.SelectionStart, TextEditor.SelectionEnd));
    }

    /// <summary>The symbols or the sheet have gone: the text being typed has the keyboard back, its caret where it was.</summary>
    void LetTypingGo()
    {
        if (!_inserting) return;
        _inserting = false;
        // Still typing in it (the symbols leave the keyboard there): its caret is where typing left it.
        if (_typing is null || TextEditor.IsFocused) return;
        RefocusTyping(_insertAt.Start, _insertAt.End);
    }

    void RefocusTyping(int start, int end)
    {
        PageObject? typing = _typing;
        Dispatcher.UIThread.Post(() =>
        {
            if (_typing != typing || typing is null) return;
            TextEditor.Focus();
            int length = TextEditor.Text?.Length ?? 0;
            _typingNow = true;
            TextEditor.SelectionStart = Math.Clamp(start, 0, length);
            TextEditor.SelectionEnd = Math.Clamp(end, 0, length);
            _typingNow = false;
        });
    }

    /// <summary>
    /// Puts stretches of text in at the caret (over the words chosen), in the symbol font; typing after them goes on in
    /// the style the text had there.
    /// </summary>
    void InsertIntoTyping(IReadOnlyList<(string Text, TextScript Script)> runs)
    {
        if (_typing is not { } typing || runs.Count == 0) return;
        // The text's own caret while it has the keyboard (typing goes on round the symbols); where it was left otherwise.
        (int start, int end) = _inserting && !TextEditor.IsFocused
            ? _insertAt
            : (Math.Min(TextEditor.SelectionStart, TextEditor.SelectionEnd), Math.Max(TextEditor.SelectionStart, TextEditor.SelectionEnd));
        start = Math.Clamp(start, 0, typing.Text.Length);
        end = Math.Clamp(end, start, typing.Text.Length);
        TextSpan carry = (_typingStyle ?? TextStyling.StyleAt(typing, start)) with { };
        carry.Script = TextScript.Normal;
        int caret = TextStyling.Insert(typing, start, end - start, runs, MathText.SymbolFont, _typingStyle);
        _typingNow = true;
        _typedText = typing.Text;
        TextEditor.Text = typing.Text;
        TextEditor.SelectionStart = TextEditor.SelectionEnd = caret;
        _typingNow = false;
        _typingStyle = carry;
        if (_inserting) _insertAt = (caret, caret);
        _rich?.Restyle();
        Canvas.TextChanged(typing);
        UpdateState();
        SyncStyle();
        // With a keyboard, the keys go back to the text at once, so typing carries on round the symbols while they stay
        // open. On a touch screen that would bring the screen keyboard up under them at every tap: it comes back once
        // they close.
        if (!(_inserting && SlideMenu.InUse)) RefocusTyping(caret, caret);
    }
}
