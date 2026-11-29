using System.Globalization;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>Asks for a number in a range: the angle of a ruler or protractor.</summary>
internal sealed class NumberDialog : DialogForm
{
    readonly InputBox _number = Make.Input(maxLength: 8);
    readonly FormField _field;
    readonly float _minimum, _maximum;
    float _value;

    NumberDialog(string heading, string? explanation, string label, float value, float minimum, float maximum, string button) : base(heading, explanation, 340)
    {
        (_minimum, _maximum) = (minimum, maximum);
        _number.Text = value.ToString("0.#", CultureInfo.CurrentCulture);
        _number.Width = 120;
        _field = new FormField(label, _number);
        AddContent(_field, 18);
        AddButtons(button, () =>
        {
            string typed = _number.Text.Trim().TrimEnd('°').Trim();
            if (!float.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out _value) || _value < _minimum || _value > _maximum)
                return _field.Check($"Type a number from {_minimum:0} to {_maximum:0}.");
            return true;
        });
        Shown += (_, _) =>
        {
            _number.Focus();
            _number.Box.SelectAll();
        };
    }

    /// <summary>The number typed, or null when cancelled.</summary>
    public static float? Ask(IWin32Window? owner, string heading, string? explanation, string label, float value, float minimum, float maximum, string button)
    {
        using var dialog = new NumberDialog(heading, explanation, label, value, minimum, maximum, button);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._value : null;
    }
}
