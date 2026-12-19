using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sheaf.UI.Controls;

/// <summary>
/// Minimise, maximise (or restore) and close, drawn by Sheaf in its own top bar instead of Windows' title bar. Each
/// is marked for Windows as the real caption button, so the system handles them as it does its own: Windows 11's
/// snap layouts open from maximise, and the window snaps and moves from the bar around them.
/// </summary>
public sealed class WindowButtons : StackPanel
{
    readonly Button _maximize;
    readonly CaptionGlyph _maximizeGlyph;
    Window? _window;

    public WindowButtons()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Right;
        Children.Add(Caption("Minimise", "M0,5 H10", WindowDecorationsElementRole.MinimizeButton, out _, Minimise));
        _maximize = Caption("Maximise", Square, WindowDecorationsElementRole.MaximizeButton, out _maximizeGlyph, ToggleMaximized);
        Children.Add(_maximize);
        Button close = Caption("Close", "M0,0 L10,10 M10,0 L0,10", WindowDecorationsElementRole.CloseButton, out _, CloseWindow);
        close.Classes.Add("close");
        Children.Add(close);
        // The state when a button went down, to tell afterwards whether Windows has already acted on the click.
        AddHandler(PointerPressedEvent, (_, _) => _stateAtPress = _window?.WindowState, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    WindowState? _stateAtPress;
    bool _closing;

    /// <summary>
    /// Windows acts on its own caption buttons, and the click also reaches the button here. Each action waits until
    /// Windows has had its turn and happens only if Windows didn't do it, so a click never acts twice (maximise would
    /// otherwise maximise and restore at once). Keyboard and UI Automation presses, which Windows never sees, act here.
    /// </summary>
    void AfterWindows(Action act) => Avalonia.Threading.Dispatcher.UIThread.Post(act, Avalonia.Threading.DispatcherPriority.Background);

    void Minimise() => AfterWindows(() =>
    {
        if (_window is { WindowState: not WindowState.Minimized } window) window.WindowState = WindowState.Minimized;
    });

    void CloseWindow() => AfterWindows(() =>
    {
        if (!_closing) _window?.Close();
    });

    const string Square = "M0.5,0.5 H9.5 V9.5 H0.5 Z";
    const string Restore = "M2.5,0.5 H9.5 V7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z";

    static Button Caption(string name, string glyph, WindowDecorationsElementRole role, out CaptionGlyph path, Action click)
    {
        path = new CaptionGlyph
        {
            Data = Geometry.Parse(glyph),
            Width = 10,
            Height = 10,
            [!CaptionGlyph.ForegroundProperty] = new Avalonia.Data.Binding("Foreground") { RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(Button) } },
        };
        var button = new Button { Classes = { "caption" }, Content = path };
        WindowDecorationProperties.SetElementRole(button, role);
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        IsVisible = _window is not null;
        if (_window is null) return;
        _window.PropertyChanged += OnWindowChanged;
        _window.Closing += (_, _) => _closing = true;
        ShowState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.PropertyChanged -= OnWindowChanged;
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) ShowState();
    }

    void ShowState()
    {
        bool maximized = _window?.WindowState == WindowState.Maximized;
        _maximizeGlyph.Data = Geometry.Parse(maximized ? Restore : Square);
        string name = maximized ? "Restore" : "Maximise";
        AutomationProperties.SetName(_maximize, name);
        ToolTip.SetTip(_maximize, name);
    }

    void ToggleMaximized()
    {
        WindowState? before = _stateAtPress;
        _stateAtPress = null;
        AfterWindows(() =>
        {
            if (_window is not { } window) return;
            // Already changed since the press: Windows did it.
            if (before is { } state && window.WindowState != state) return;
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        });
    }
}

/// <summary>
/// A caption button's glyph, a 1-pixel line drawing on a 10-unit square. Drawn here rather than by Avalonia's Path,
/// whose thin strokes vanished from pictures made at other scales than the screen's (the inspector's recordings).
/// </summary>
public sealed class CaptionGlyph : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<CaptionGlyph, Geometry?>(nameof(Data));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<CaptionGlyph, IBrush?>(nameof(Foreground));

    static CaptionGlyph()
    {
        AffectsRender<CaptionGlyph>(DataProperty, ForegroundProperty);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Data is { } glyph) context.DrawGeometry(null, new Pen(Foreground ?? Brushes.Gray, 1), glyph);
    }
}
