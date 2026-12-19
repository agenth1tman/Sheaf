using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.UI.Controls;

namespace Sheaf.UI.Views;

/// <summary>
/// The first time Sheaf opens with nothing in it: what it is in three lines, and the way to the first notebook.
/// Shown once; Home's own empty shelf says the same afterwards.
/// </summary>
public sealed class WelcomeSheet : Sheet
{
    public WelcomeSheet()
    {
        var start = new Button { Classes = { "primary" }, Content = "Make My First Notebook", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        var later = new Button { Classes = { "quiet" }, Content = "Not Now", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        start.Click += (_, _) =>
        {
            Close();
            Started?.Invoke(this, EventArgs.Empty);
        };
        later.Click += (_, _) => Close();
        Body = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new AppMark { Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Left },
                    new TextBlock { Text = "Welcome to Sheaf", Classes = { "heading" }, FontSize = 34 },
                    Point("Notebooks you write in", "With a pen, a finger or a mouse. Each one is an ordinary PDF that saves itself as you go."),
                    Point("A PDF editor too", "Open any PDF to draw, write, add text and pictures, and arrange its pages."),
                    Point("Nothing leaves this device", "No account and nothing uploaded: your notebooks and files stay where they are."),
                    new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { start, later } },
                },
            },
        };
        CardWidth = 440;
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || e.Handled) return;
            Close();
            e.Handled = true;
        };
    }

    static Control Point(string title, string detail) => new StackPanel
    {
        Spacing = 2,
        Children =
        {
            new TextBlock { Text = title, FontWeight = FontWeight.Medium },
            new TextBlock { Text = detail, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap },
        },
    };

    /// <summary>"Make My First Notebook" was pressed.</summary>
    public event EventHandler? Started;

    public void Open() => Present();
}
