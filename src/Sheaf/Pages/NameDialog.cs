using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>Asks for a name: a new shelf, a notebook's new name, a section.</summary>
internal sealed class NameDialog : DialogForm
{
    readonly InputBox _name = Make.Input(maxLength: 120);
    readonly FormField _field;

    NameDialog(string heading, string? explanation, string label, string name, string button) : base(heading, explanation, 380)
    {
        _name.Text = name;
        _field = new FormField(label, _name);
        AddContent(_field, 18);
        AddButtons(button, () => _name.Text.Trim().Length > 0 || _field.Check("Type a name."));
        Shown += (_, _) =>
        {
            _name.Focus();
            _name.Box.SelectAll();
        };
    }

    /// <summary>The name typed, trimmed, or null when cancelled.</summary>
    public static string? Ask(IWin32Window? owner, string heading, string? explanation, string label, string name, string button)
    {
        using var dialog = new NameDialog(heading, explanation, label, name, button);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._name.Text.Trim() : null;
    }
}
