using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Sheaf.UI.Inspect;

/// <summary>
/// One pointer event for <see cref="InputInjector"/>: when (milliseconds from the start), which device and pointer,
/// what happens ("down", "move", "up", "cancel", "leave", "wheel"), where (window DIPs), and the pen's pressure and
/// tilt. Several fingers are several ids.
/// </summary>
public sealed record PointerStep(double At, string Device, long Id, string Action, double X, double Y,
    float Pressure = 0.5f, float TiltX = 0, float TiltY = 0, string Button = "left", bool Eraser = false,
    bool Ctrl = false, bool Shift = false, bool Alt = false, double WheelX = 0, double WheelY = 0);

/// <summary>
/// Feeds mouse, pen and touch input into a window's own input pipeline, as its platform does: the events go through
/// hit-testing, capture, gestures and pseudo-classes exactly as real ones, so hover, pressure, several fingers at once
/// and a palm under the pen can all be tried. Sandbox only.
/// Avalonia's raw input types are public when the app runs but left out of its compile-time reference assemblies,
/// so they are made and called by name here; the names are checked when the inspector starts.
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Sandbox and Debug builds only, which are not trimmed.")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Sandbox and Debug builds only, which are not trimmed.")]
[UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Sandbox and Debug builds only, which are not trimmed.")]
public sealed class InputInjector
{
    static readonly Assembly Base = typeof(IInputRoot).Assembly;
    static readonly Type PointType = Need("Avalonia.Input.Raw.RawPointerPoint");
    static readonly Type PointerArgs = Need("Avalonia.Input.Raw.RawPointerEventArgs");
    static readonly Type TouchArgs = Need("Avalonia.Input.Raw.RawTouchEventArgs");
    static readonly Type WheelArgs = Need("Avalonia.Input.Raw.RawMouseWheelEventArgs");

    readonly TopLevel _top;
    readonly object _mouse, _pen, _touch;
    readonly HashSet<string> _held = [];

    public InputInjector(TopLevel top)
    {
        _top = top;
        _mouse = Activator.CreateInstance(Need("Avalonia.Input.MouseDevice"), new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true))!;
        // As an argument list: a lone true would be read as "allow private constructors".
        _pen = Activator.CreateInstance(Need("Avalonia.Input.PenDevice"), [true])!;
        _touch = Activator.CreateInstance(Need("Avalonia.Input.TouchDevice"))!;
    }

    /// <summary>
    /// Presses a key with modifiers (down, then up), as the keyboard would, to whatever has focus: Ctrl+B in a text
    /// box, Escape, the arrows. <paramref name="text"/> also arrives as typed text between them, as a key with a
    /// character does. Key names are Avalonia's (<see cref="Avalonia.Input.Key"/>: "B", "Escape", "Delete", "D1").
    /// </summary>
    public async Task KeyAsync(string key, bool ctrl, bool shift, bool alt, string? text)
    {
        Key name = Enum.Parse<Key>(key, ignoreCase: true);
        RawInputModifiers modifiers = (ctrl ? RawInputModifiers.Control : 0) | (shift ? RawInputModifiers.Shift : 0) | (alt ? RawInputModifiers.Alt : 0);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Input.DynamicInvoke(KeyArgs("KeyDown", name, modifiers));
            if (!string.IsNullOrEmpty(text)) Input.DynamicInvoke(Fill(TextArgs, (ulong)Environment.TickCount64, text));
            Input.DynamicInvoke(KeyArgs("KeyUp", name, modifiers));
        }, DispatcherPriority.Input);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Input);
    }

    /// <summary>Types text into whatever has focus, a character at a time, as typed text (no key presses).</summary>
    public async Task TypeAsync(string text) =>
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            foreach (char c in text) Input.DynamicInvoke(Fill(TextArgs, (ulong)Environment.TickCount64, c.ToString()));
        }, DispatcherPriority.Input);

    static readonly Type KeyArgsType = Need("Avalonia.Input.Raw.RawKeyEventArgs");
    static readonly Type TextArgs = Need("Avalonia.Input.Raw.RawTextInputEventArgs");

    object KeyArgs(string type, Key key, RawInputModifiers modifiers) =>
        Fill(KeyArgsType, (ulong)Environment.TickCount64, Enum.Parse(Need("Avalonia.Input.Raw.RawKeyEventType"), type), key, modifiers);

    object? _keyboard;

    /// <summary>The keyboard the window's real key presses come from (Avalonia keeps one for the app).</summary>
    object Keyboard => _keyboard ??=
        Need("Avalonia.Input.KeyboardDevice").GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null)
        ?? Activator.CreateInstance(Need("Avalonia.Input.KeyboardDevice"), nonPublic: true)!;

    /// <summary>
    /// Makes raw event arguments through their longest constructor, filling each parameter by its type: the device,
    /// the input root, then the values given, in order, for the rest; anything else is left at its default (no
    /// physical key, no key symbol). Avalonia's constructors gain parameters between versions; this keeps up.
    /// </summary>
    object Fill(Type type, params object[] values)
    {
        ConstructorInfo constructor = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).OrderByDescending(c => c.GetParameters().Length).First();
        var left = new List<object>(values);
        object?[] arguments = [.. constructor.GetParameters().Select(parameter =>
        {
            Type wanted = parameter.ParameterType;
            if (wanted.Name == "IKeyboardDevice" || wanted.Name == "IInputDevice") return Keyboard;
            if (typeof(IInputRoot).IsAssignableFrom(wanted)) return Root;
            int at = left.FindIndex(wanted.IsInstanceOfType);
            if (at >= 0)
            {
                object value = left[at];
                left.RemoveAt(at);
                return value;
            }
            return wanted.IsValueType ? Activator.CreateInstance(wanted) : null;
        })];
        return constructor.Invoke(arguments);
    }

    static Type Need(string name) => Base.GetType(name) ?? throw new InvalidOperationException($"Avalonia has no {name}: the inspector needs updating.");

    IInputRoot? _root;

    /// <summary>
    /// What the window's real input goes to: the root its platform layer was given (in Avalonia 12 a host around the
    /// window, not the window itself), found among the platform layer's fields, or else in the visual tree.
    /// </summary>
    IInputRoot Root
    {
        get
        {
            if (_root is not null) return _root;
            if (_top.PlatformImpl is { } impl)
                for (Type? type = impl.GetType(); type is not null && _root is null; type = type.BaseType)
                    foreach (FieldInfo member in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                        if (typeof(IInputRoot).IsAssignableFrom(member.FieldType) && member.GetValue(impl) is IInputRoot root)
                        {
                            _root = root;
                            break;
                        }
            _root ??= _top as IInputRoot
                ?? _top.GetVisualAncestors().OfType<IInputRoot>().FirstOrDefault()
                ?? _top.GetVisualDescendants().OfType<IInputRoot>().FirstOrDefault();
            return _root ?? throw new InvalidOperationException("The window has no input root.");
        }
    }

    Delegate Input
    {
        get
        {
            object impl = _top.PlatformImpl ?? throw new InvalidOperationException("The window isn't shown.");
            PropertyInfo input = impl.GetType().GetInterfaces().Prepend(impl.GetType())
                .Select(type => type.GetProperty("Input", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                .FirstOrDefault(property => property is not null)
                ?? throw new InvalidOperationException("The window takes no input.");
            return input.GetValue(impl) as Delegate ?? throw new InvalidOperationException("The window takes no input yet.");
        }
    }

    /// <summary>
    /// Plays the steps in order at their times; returns when the last has been handled. A clock on its own thread
    /// keeps the times to a fraction of a millisecond (a timer on the UI thread rounds them to Windows's 15.6 ms
    /// ticks, which bunched a 240 Hz pen into bursts) and hands each step to the UI thread as real input arrives.
    /// </summary>
    public async Task PlayAsync(IReadOnlyList<PointerStep> steps)
    {
        PointerStep[] ordered = [.. steps.OrderBy(step => step.At)];
        await Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            foreach (PointerStep step in ordered)
            {
                // Sleep while there is time, then spin the rest on Windows, where a sleep can last a whole 15.6 ms
                // tick. Android's sleeps keep to a millisecond, and spinning there takes a core the app needs.
                double spinFrom = OperatingSystem.IsWindows() ? 17 : 1;
                while (step.At - clock.Elapsed.TotalMilliseconds > spinFrom) Thread.Sleep(1);
                while (clock.Elapsed.TotalMilliseconds < step.At) Thread.SpinWait(50);
                Dispatcher.UIThread.Post(() => Send(step), DispatcherPriority.Input);
            }
        });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Input);
    }

    void Send(PointerStep step)
    {
        ulong time = (ulong)Environment.TickCount64;
        object point = Activator.CreateInstance(PointType)!;
        Set(point, "Position", new Point(step.X, step.Y));
        Set(point, "Pressure", step.Pressure);
        Set(point, "XTilt", step.TiltX);
        Set(point, "YTilt", step.TiltY);
        RawInputModifiers modifiers = Modifiers(step);
        object args;
        if (step.Device == "touch")
        {
            RawPointerEventType type = step.Action switch
            {
                "down" => RawPointerEventType.TouchBegin,
                "up" => RawPointerEventType.TouchEnd,
                "cancel" => RawPointerEventType.TouchCancel,
                _ => RawPointerEventType.TouchUpdate,
            };
            args = Make(TouchArgs, _touch, time, Root, type, point, modifiers, step.Id);
        }
        else if (step.Action == "wheel")
            args = Make(WheelArgs, _mouse, time, Root, new Point(step.X, step.Y), new Vector(step.WheelX, step.WheelY), modifiers);
        else
        {
            args = Make(PointerArgs, step.Device == "pen" ? _pen : _mouse, time, Root, ButtonType(step), point, modifiers);
            if (step.Device == "pen") Set(args, "RawPointerId", step.Id);
        }
        Input.DynamicInvoke(args);
    }

    static object Make(Type type, params object[] values)
    {
        ConstructorInfo constructor = type.GetConstructors().First(c =>
        {
            ParameterInfo[] parameters = c.GetParameters();
            return parameters.Length == values.Length && parameters.Zip(values).All(pair => pair.First.ParameterType.IsInstanceOfType(pair.Second));
        });
        return constructor.Invoke(values);
    }

    /// <summary>
    /// Sets a property, or its backing field where the setter isn't there: Android's build can leave out setters that
    /// only reflection uses.
    /// </summary>
    static void Set(object target, string property, object value)
    {
        Type type = target.GetType();
        if (type.GetProperty(property)?.SetMethod is { } setter)
        {
            setter.Invoke(target, [value]);
            return;
        }
        FieldInfo field = type.GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? type.GetField("_" + char.ToLowerInvariant(property[0]) + property[1..], BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{type.Name}.{property} can't be set: the inspector needs updating.");
        field.SetValue(target, value);
    }

    RawPointerEventType ButtonType(PointerStep step)
    {
        switch (step.Action)
        {
            case "down":
                _held.Add(Key(step));
                return step.Button switch { "right" => RawPointerEventType.RightButtonDown, "middle" => RawPointerEventType.MiddleButtonDown, _ => RawPointerEventType.LeftButtonDown };
            case "up":
                _held.Remove(Key(step));
                return step.Button switch { "right" => RawPointerEventType.RightButtonUp, "middle" => RawPointerEventType.MiddleButtonUp, _ => RawPointerEventType.LeftButtonUp };
            case "leave":
                return RawPointerEventType.LeaveWindow;
            default:
                return RawPointerEventType.Move;
        }
    }

    static string Key(PointerStep step) => $"{step.Device}:{step.Id}:{step.Button}";

    RawInputModifiers Modifiers(PointerStep step)
    {
        RawInputModifiers modifiers = RawInputModifiers.None;
        if (step.Ctrl) modifiers |= RawInputModifiers.Control;
        if (step.Shift) modifiers |= RawInputModifiers.Shift;
        if (step.Alt) modifiers |= RawInputModifiers.Alt;
        if (step.Eraser) modifiers |= RawInputModifiers.PenEraser;
        // A button held through a move (a drag), or on its way down, is part of the event's state; touch always is.
        bool held = step.Action == "down" || step.Action == "move" && _held.Contains(Key(step));
        if (held || step.Device == "touch" && step.Action is "down" or "move")
            modifiers |= step.Button switch
            {
                "right" => RawInputModifiers.RightMouseButton,
                "middle" => RawInputModifiers.MiddleMouseButton,
                _ => RawInputModifiers.LeftMouseButton,
            };
        return modifiers;
    }
}
