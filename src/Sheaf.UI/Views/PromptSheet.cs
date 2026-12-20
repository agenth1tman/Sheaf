using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sheaf.UI.Views;

/// <summary>
/// A question over the screen, for a name or a yes: a frosted card in the middle on a wide screen, a sheet from the
/// bottom on a phone (<see cref="Sheet"/>). One at a time; the answer comes back from <see cref="AskAsync"/>.
/// </summary>
public sealed class PromptSheet : Sheet
{
    readonly TextBlock _title = new() { Classes = { "heading" }, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _detail = new() { Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
    readonly TextBox _answer = new() { MaxLength = 80 };
    readonly Button _ok = new() { Classes = { "primary" } };
    readonly Button _cancel = new() { Content = "Cancel" };
    // A second answer (Don't Save), shown only when asked for.
    readonly Button _other = new() { IsVisible = false };
    readonly Grid _buttons = new() { ColumnSpacing = 8 };
    TaskCompletionSource<string?>? _waiting;

    public PromptSheet()
    {
        _buttons.Children.Add(_other);
        _buttons.Children.Add(_cancel);
        _buttons.Children.Add(_ok);
        Body = new ScrollViewer { Content = new StackPanel { Spacing = 14, Children = { _title, _detail, _answer } } };
        Footer = _buttons;
        CardWidth = 420;
        _ok.Click += (_, _) => Finish(_answer.IsVisible ? _answer.Text ?? "" : "yes");
        _cancel.Click += (_, _) => Finish(null);
        _other.Click += (_, _) => Finish(OtherAnswer);
        _answer.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Finish(_answer.Text ?? "");
            else if (e.Key == Key.Escape) Finish(null);
            else return;
            e.Handled = true;
        };
        // Esc from anywhere on the card puts the question aside; on Android, Back arrives as Esc too.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            Finish(null);
            e.Handled = true;
        };
    }

    public override void Fit(WidthClass width)
    {
        base.Fit(width);
        _phone = width == WidthClass.Compact;
        LayButtons();
    }

    bool _phone;

    void LayButtons()
    {
        bool phone = _phone, other = _other.IsVisible;
        foreach (Button button in new[] { _ok, _cancel, _other }) button.MinHeight = phone ? 48 : 36;
        // On a phone the answer buttons share the sheet's width, as Android's own dialogs' do; elsewhere they sit at the
        // right, with a second answer (Don't Save) at the left.
        _buttons.ColumnDefinitions = phone ? new ColumnDefinitions(other ? "*,*,*" : "*,*") : new ColumnDefinitions(other ? "Auto,*,Auto,Auto" : "*,Auto,Auto");
        Grid.SetColumn(_other, 0);
        Grid.SetColumn(_cancel, phone ? (other ? 1 : 0) : other ? 2 : 1);
        Grid.SetColumn(_ok, phone ? (other ? 2 : 1) : other ? 3 : 2);
        foreach (Button button in new[] { _ok, _cancel }) button.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        _other.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
    }

    /// <summary>Asks for a name; null when the question is put aside.</summary>
    public Task<string?> AskAsync(string title, string? detail, string action, string? answer, bool danger = false)
    {
        _waiting?.TrySetResult(null);
        _title.Text = title;
        _detail.Text = detail ?? "";
        _detail.IsVisible = detail is not null;
        _answer.IsVisible = answer is not null;
        _answer.Text = answer ?? "";
        _ok.Content = action;
        _ok.Classes.Set("danger", danger);
        _other.IsVisible = false;
        LayButtons();
        Present();
        // Focus once the sheet is laid out: a field not yet shown can't take it.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (answer is not null)
            {
                _answer.Focus();
                _answer.SelectAll();
            }
            else _ok.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        _waiting = new TaskCompletionSource<string?>();
        return _waiting.Task;
    }

    /// <summary>Asks whether to go ahead; true for yes. A <paramref name="danger"/> action (deleting) shows in red.</summary>
    public async Task<bool> ConfirmAsync(string title, string detail, string action, bool danger = false) =>
        await AskAsync(title, detail, action, answer: null, danger) is not null;

    const string OtherAnswer = "\u0001other";

    /// <summary>
    /// Asks between two answers and Cancel (Save, Don't Save, Cancel): true for <paramref name="action"/>, false for
    /// <paramref name="other"/>, null when put aside.
    /// </summary>
    public async Task<bool?> ChooseAsync(string title, string detail, string action, string other)
    {
        Task<string?> asked = AskAsync(title, detail, action, answer: null);
        _other.Content = other;
        _other.IsVisible = true;
        LayButtons();
        return await asked switch
        {
            null => null,
            OtherAnswer => false,
            _ => true,
        };
    }

    /// <summary>Answers "no" for the person, as Cancel would (Back on Android).</summary>
    public void Cancel() => Finish(null);

    protected override void Dismissed() => Finish(null);

    void Finish(string? answer)
    {
        Close();
        TaskCompletionSource<string?>? waiting = _waiting;
        _waiting = null;
        waiting?.TrySetResult(answer);
    }
}
