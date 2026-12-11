using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sheaf.UI.Views;

/// <summary>
/// A question over the screen, for a name or a yes: a card in the middle on a wide screen, a sheet from the bottom
/// on a phone. One at a time; the answer comes back from <see cref="AskAsync"/>.
/// </summary>
public sealed class PromptSheet : UserControl
{
    readonly TextBlock _title = new() { Classes = { "heading" }, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _detail = new() { Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
    readonly TextBox _answer = new() { MaxLength = 80 };
    readonly Button _ok = new() { Classes = { "primary" } };
    readonly Button _cancel = new() { Content = "Cancel" };
    readonly Border _card;
    TaskCompletionSource<string?>? _waiting;

    public PromptSheet()
    {
        IsVisible = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, _ok } };
        _card = new Border
        {
            Classes = { "card" },
            Padding = new Thickness(20),
            Child = new ScrollViewer { Content = new StackPanel { Spacing = 14, Children = { _title, _detail, _answer, buttons } } },
        };
        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
        dim.PointerPressed += (_, _) => Finish(null);
        Content = new Panel { Children = { dim, _card } };
        _ok.Click += (_, _) => Finish(_answer.IsVisible ? _answer.Text ?? "" : "yes");
        _cancel.Click += (_, _) => Finish(null);
        _answer.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Finish(_answer.Text ?? "");
            else if (e.Key == Key.Escape) Finish(null);
            else return;
            e.Handled = true;
        };
        Fit(WidthClass.Expanded);
    }

    public void Fit(WidthClass width)
    {
        bool phone = width == WidthClass.Compact;
        _card.Width = phone ? double.NaN : 420;
        _card.HorizontalAlignment = phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _card.VerticalAlignment = phone ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        _card.CornerRadius = phone ? new CornerRadius(12, 12, 0, 0) : new CornerRadius(8);
        foreach (Button button in new[] { _ok, _cancel }) button.MinHeight = phone ? 44 : 32;
    }

    /// <summary>Asks for a name; null when the question is put aside.</summary>
    public Task<string?> AskAsync(string title, string? detail, string action, string? answer)
    {
        _waiting?.TrySetResult(null);
        _title.Text = title;
        _detail.Text = detail ?? "";
        _detail.IsVisible = detail is not null;
        _answer.IsVisible = answer is not null;
        _answer.Text = answer ?? "";
        _ok.Content = action;
        _ok.Classes.Set("danger", false);
        IsVisible = true;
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

    /// <summary>Asks whether to go ahead; true for yes.</summary>
    public async Task<bool> ConfirmAsync(string title, string detail, string action) =>
        await AskAsync(title, detail, action, answer: null) is not null;

    /// <summary>Answers "no" for the person, as Cancel would (Back on Android).</summary>
    public void Cancel() => Finish(null);

    void Finish(string? answer)
    {
        IsVisible = false;
        TaskCompletionSource<string?>? waiting = _waiting;
        _waiting = null;
        waiting?.TrySetResult(answer);
    }
}
