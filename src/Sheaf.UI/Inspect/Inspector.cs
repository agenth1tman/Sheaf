using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Inspect;

/// <summary>
/// Sheaf's inspector, for test runs only (a sandbox on Windows, a Debug build on Android): a way to see and drive the
/// running app as a person would, the way Playwright drives a web page. It listens on this device only (127.0.0.1)
/// and takes one JSON command per line, answering with one JSON line:
/// <list type="bullet">
/// <item><c>tree</c> / <c>find</c>: every visible control with its type, name, text, place, states and value.</item>
/// <item><c>input</c>: mouse, pen and touch steps (several fingers at once) played with their timing into the app's own
/// input pipeline, so hover, pressure and palms behave as they do by hand.</item>
/// <item><c>record</c>: plays steps while saving a frame each screen refresh, with the frame times.</item>
/// <item><c>screenshot</c>, <c>invoke</c>, <c>set</c>, <c>state</c>, <c>frames</c>, <c>log</c>, <c>resize</c>.</item>
/// </list>
/// The command line in context/tools (sheaf_inspect.py) speaks it, and serves it to Claude as an MCP server.
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Test builds only, which are not trimmed.")]
public static class Inspector
{
    static TopLevel? _top;
    static InputInjector? _input;
    static readonly string Folder = Path.Combine(AppPaths.DataFolder, "inspect");

    public static bool IsRunning { get; private set; }

    public const int DefaultPort = 17890;

    /// <summary>Starts listening on 127.0.0.1:<paramref name="port"/>, once the app has its window or view.</summary>
    public static void Start(int port)
    {
        if (IsRunning) return;
        IsRunning = true;
        Editor.InkTiming.Enabled = true;
        Directory.CreateDirectory(Folder);
        // Every click is written down with its time, so one that happens twice shows.
        var clock = Stopwatch.StartNew();
        Button.ClickEvent.AddClassHandler<Button>((button, e) =>
        {
            if (e.Source == button) ActivityLog.Write($"click: {Label(button)} at {clock.Elapsed.TotalMilliseconds:0} ms");
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        ActivityLog.Write($"inspector: listening on 127.0.0.1:{port}");
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => ServeAsync(client));
            }
        });
    }

    static async Task ServeAsync(TcpClient client)
    {
        using (client)
        await using (NetworkStream stream = client.GetStream())
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            while (await reader.ReadLineAsync() is { } line)
            {
                JsonObject answer;
                try
                {
                    var request = JsonNode.Parse(line)?.AsObject() ?? throw new InvalidDataException("Not a JSON object.");
                    answer = await Dispatcher.UIThread.InvokeAsync(() => HandleAsync(request));
                }
                catch (Exception ex)
                {
                    answer = new JsonObject { ["ok"] = false, ["error"] = ex.Message, ["detail"] = (ex.InnerException ?? ex).ToString() };
                }
                await writer.WriteLineAsync(answer.ToJsonString());
            }
        }
    }

    static TopLevel Top
    {
        get
        {
            TopLevel? top = Application.Current?.ApplicationLifetime switch
            {
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
                Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime single when single.MainView is { } view => TopLevel.GetTopLevel(view),
                _ => null,
            };
            if (top is null) throw new InvalidOperationException("The app has no window yet.");
            if (top != _top)
            {
                // The input is made first, so a window is only taken as ready once it has one.
                _input = new InputInjector(top);
                _top = top;
            }
            return top;
        }
    }

    static async Task<JsonObject> HandleAsync(JsonObject request)
    {
        string command = (string?)request["cmd"] ?? "";
        TopLevel top = Top;
        return command switch
        {
            "ping" => Ok(new JsonObject
            {
                ["width"] = top.ClientSize.Width,
                ["height"] = top.ClientSize.Height,
                ["scaling"] = top.RenderScaling,
                ["platform"] = OperatingSystem.IsAndroid() ? "android" : "windows",
                ["folder"] = Folder,
            }),
            "tree" => Ok(new JsonObject { ["controls"] = Tree(top, request) }),
            "find" => Ok(new JsonObject { ["controls"] = Tree(top, request, matchOnly: true) }),
            "input" => await PlayAsync(request),
            "key" => await KeyAsync(request),
            "record" => await RecordAsync(top, request),
            "screenshot" => (bool?)request["composed"] ?? false ? await ComposedAsync(top, request) : Screenshot(top, request),
            "invoke" => Invoke(top, request),
            "set" => SetValue(top, request),
            "state" => State(top),
            "frames" => Frames(request),
            "ticks" => await TicksAsync(top, request),
            "stalls" => await StallsAsync(request),
            "probe" => await ProbeAsync(top, request),
            "inktrace" => Ok(new JsonObject { ["trace"] = Editor.InkTiming.TakeTrace() }),
            "log" => Log(request),
            "resize" => Resize(top, request),
            "pick" => Pick(request),
            _ => throw new InvalidOperationException($"Unknown command \"{command}\"."),
        };
    }

    static JsonObject Ok(JsonObject? body = null)
    {
        body ??= [];
        body["ok"] = true;
        return body;
    }

    // Seeing -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Visible controls in tree order, with their depth. A request may narrow it: "name", "text" (contained) or "type"
    /// to match; "under" for a control's name to start from; "max" for how many.
    /// </summary>
    static JsonArray Tree(TopLevel top, JsonObject request, bool matchOnly = false)
    {
        string? name = (string?)request["name"], text = (string?)request["text"], type = (string?)request["type"], under = (string?)request["under"];
        int max = (int?)request["max"] ?? 4000;
        Visual root = under is null ? top : Find(top, under);
        var list = new JsonArray();
        void Walk(Visual visual, int depth)
        {
            if (list.Count >= max || !visual.IsVisible) return;
            if (visual is Control control && control.Bounds.Width > 0 && control.Bounds.Height > 0)
            {
                bool matches = (name is null || NameOf(control) == name)
                    && (text is null || (TextOf(control)?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
                    && (type is null || control.GetType().Name == type);
                bool interesting = matchOnly ? matches && (name ?? text ?? type) is not null : Interesting(control);
                if (interesting) list.Add(Describe(top, control, depth));
            }
            foreach (Visual child in visual.GetVisualChildren()) Walk(child, depth + 1);
        }
        Walk(root, 0);
        return list;
    }

    /// <summary>Plain layout panels and decorations are left out of a full tree; what can be seen or used is kept.</summary>
    static bool Interesting(Control control) =>
        control is not (Panel or Decorator or ContentPresenter or ItemsPresenter or ScrollContentPresenter) || NameOf(control) is not null || control is Border { Name: { Length: > 0 } };

    static JsonObject Describe(TopLevel top, Control control, int depth)
    {
        Point at = control.TranslatePoint(new Point(0, 0), top) ?? default;
        var node = new JsonObject
        {
            ["depth"] = depth,
            ["type"] = control.GetType().Name,
            ["x"] = Math.Round(at.X, 1),
            ["y"] = Math.Round(at.Y, 1),
            ["w"] = Math.Round(control.Bounds.Width, 1),
            ["h"] = Math.Round(control.Bounds.Height, 1),
        };
        if (NameOf(control) is { } name) node["name"] = name;
        if (!string.IsNullOrEmpty(control.Name)) node["id"] = control.Name;
        if (TextOf(control) is { Length: > 0 } text && text != NameOf(control)) node["text"] = text;
        if (!control.IsEffectivelyEnabled) node["disabled"] = true;
        if (control.Opacity < 1) node["opacity"] = Math.Round(control.Opacity, 2);
        string[] states = [.. control.Classes.Where(c => c.StartsWith(':')).Select(c => c[1..])];
        if (states.Length > 0) node["states"] = string.Join(" ", states);
        string[] classes = [.. control.Classes.Where(c => !c.StartsWith(':'))];
        if (classes.Length > 0) node["classes"] = string.Join(" ", classes);
        if (control is Editor.PageCanvas canvas) node["cursor"] = canvas.CursorName;
        if (control is TextBox { IsFocused: true } box) node["selection"] = $"{box.SelectionStart}-{box.SelectionEnd}";
        switch (control)
        {
            case RangeBase range:
                node["value"] = range.Value;
                node["min"] = range.Minimum;
                node["max"] = range.Maximum;
                break;
            case ToggleButton toggle:
                node["checked"] = toggle.IsChecked;
                break;
            case ComboBox combo:
                node["selected"] = combo.SelectedIndex;
                break;
        }
        return node;
    }

    static string? NameOf(Control control) => AutomationProperties.GetName(control) is { Length: > 0 } name ? name : null;

    static string? TextOf(Control control) => control switch
    {
        TextBlock block => block.Text,
        TextBox box => box.Text,
        ContentControl { Content: string content } => content,
        ComboBox { SelectedItem: { } item } => item.ToString(),
        _ => null,
    };

    /// <summary>A control by its accessible name, its x:Name, or "type:ComboBox" for the first of a type; visible ones first.</summary>
    /// <param name="only">Of the controls with that name, the first this lets through (a value to set, say).</param>
    static Control Find(TopLevel top, string name, Func<Control, bool>? only = null)
    {
        IEnumerable<Control> all = top.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && (only is null || only(c)));
        Control? found = name.StartsWith("type:", StringComparison.Ordinal)
            ? all.FirstOrDefault(c => c.GetType().Name == name[5..])
            : all.FirstOrDefault(c => NameOf(c) == name) ?? all.FirstOrDefault(c => c.Name == name) ?? all.FirstOrDefault(c => TextOf(c) == name);
        return found ?? throw new InvalidOperationException($"No visible control named \"{name}\".");
    }

    static JsonObject State(TopLevel top)
    {
        var state = new JsonObject
        {
            ["focused"] = top.FocusManager?.GetFocusedElement() is Control focused ? Label(focused) : null,
            ["pointerOver"] = top.GetVisualDescendants().OfType<Control>().LastOrDefault(c => c.Classes.Contains(":pointerover") && c.IsEffectivelyVisible) is { } over ? Label(over) : null,
            ["popups"] = new JsonArray([.. top.GetVisualDescendants().OfType<Popup>().Where(p => p.IsOpen).Select(p => (JsonNode)Label(p))]),
            ["reducedMotion"] = Motion.Reduced,
        };
        // What the editor has chosen: how many objects and the box round them, in window DIPs.
        if (top.GetVisualDescendants().OfType<Editor.PageCanvas>().FirstOrDefault() is { } canvas && canvas.ChosenBox() is { } box
            && canvas.TranslatePoint(box.TopLeft, top) is { } at)
            state["selection"] = new JsonObject { ["count"] = canvas.Selection.Count, ["x"] = at.X, ["y"] = at.Y, ["width"] = box.Width, ["height"] = box.Height };
        return Ok(state);
    }

    static string Label(Control control) => NameOf(control) is { } name ? $"{control.GetType().Name} \"{name}\"" : control.GetType().Name + (string.IsNullOrEmpty(control.Name) ? "" : "#" + control.Name);

    static JsonObject Frames(JsonObject request)
    {
        string summary = Motion.Frames.Summary() + "\n" + Editor.InkTiming.PageSummary();
        if ((bool?)request["clear"] ?? true) Motion.Frames.Clear();
        return Ok(new JsonObject { ["summary"] = summary });
    }

    /// <summary>
    /// The window's own frame clock for "ms" milliseconds, while playing "steps" if given: each animation frame's
    /// time on a stopwatch and the time the frame clock gave it, so how evenly frames come (and at what rate) can be
    /// told apart from what Sheaf draws in them.
    /// </summary>
    static async Task<JsonObject> TicksAsync(TopLevel top, JsonObject request)
    {
        double ms = (double?)request["ms"] ?? 1000;
        var clock = Stopwatch.StartNew();
        var at = new List<double>();
        var given = new List<double>();
        var done = new TaskCompletionSource();
        void Frame(TimeSpan time)
        {
            at.Add(clock.Elapsed.TotalMilliseconds);
            given.Add(time.TotalMilliseconds);
            if (clock.Elapsed.TotalMilliseconds >= ms) done.TrySetResult();
            else top.RequestAnimationFrame(Frame);
        }
        top.RequestAnimationFrame(Frame);
        Task playing = request["steps"] is not null ? _input!.PlayAsync(Steps(request)) : Task.CompletedTask;
        await Task.WhenAll(playing, done.Task);
        static JsonArray Gaps(List<double> times) =>
            new([.. times.Zip(times.Skip(1), (a, b) => (JsonNode)Math.Round(b - a, 2))]);
        return Ok(new JsonObject { ["stopwatch"] = Gaps(at), ["clock"] = Gaps(given) });
    }

    /// <summary>
    /// Where the frames go (<see cref="FrameProbe"/>) for "ms" milliseconds while playing "steps" if given; or "begin"
    /// now and "end" in a later command, to watch whatever happens between. "budget" is a frame's time in ms (5 at
    /// 200 Hz; left out, the usual gap between the renderer's ticks); "raw" adds every frame's numbers.
    /// </summary>
    static async Task<JsonObject> ProbeAsync(TopLevel top, JsonObject request)
    {
        double budget = (double?)request["budget"] ?? 0;
        bool raw = (bool?)request["raw"] ?? false;
        if ((bool?)request["end"] ?? false) return Ok(FrameProbe.Stop(budget, raw));
        FrameProbe.Start(top);
        if ((bool?)request["begin"] ?? false) return Ok();
        Task playing = request["steps"] is not null ? _input!.PlayAsync(Steps(request)) : Task.CompletedTask;
        await Task.WhenAll(playing, Task.Delay(TimeSpan.FromMilliseconds((double?)request["ms"] ?? 1000)));
        return Ok(FrameProbe.Stop(budget, raw));
    }

    /// <summary>
    /// How long the UI thread was held up while playing "steps" (or for "ms"): a clock on another thread asks the UI
    /// thread for a moment every millisecond, and every wait over "over" ms (default 6) is listed with when it began.
    /// This works when the screen is off (frame times then come from the compositor's fallback, not from Sheaf).
    /// </summary>
    static async Task<JsonObject> StallsAsync(JsonObject request)
    {
        double ms = (double?)request["ms"] ?? 1000, over = (double?)request["over"] ?? 6;
        var clock = Stopwatch.StartNew();
        var stalls = new List<(double At, double Length)>();
        bool running = true;
        var watching = Task.Run(() =>
        {
            while (Volatile.Read(ref running))
            {
                double asked = clock.Elapsed.TotalMilliseconds;
                // Input priority: what a pen report or a tap would wait for.
                Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Input).Wait();
                double waited = clock.Elapsed.TotalMilliseconds - asked;
                if (waited > over) lock (stalls) stalls.Add((asked, waited));
                Thread.Sleep(1);
            }
        });
        Task playing = request["steps"] is not null ? _input!.PlayAsync(Steps(request)) : Task.CompletedTask;
        await Task.WhenAll(playing, Task.Delay(TimeSpan.FromMilliseconds(ms)));
        Volatile.Write(ref running, false);
        await watching;
        lock (stalls)
            return Ok(new JsonObject
            {
                ["stalls"] = new JsonArray([.. stalls.Select(s => (JsonNode)new JsonArray(Math.Round(s.At, 1), Math.Round(s.Length, 1)))]),
                ["longest"] = stalls.Count == 0 ? 0 : Math.Round(stalls.Max(s => s.Length), 1),
                ["total"] = Math.Round(stalls.Sum(s => s.Length), 1),
            });
    }

    /// <summary>
    /// The paths the next file or folder pickers answer with ("paths", in order), so saving and exporting can be tried
    /// without a system dialog showing on the screen (see <see cref="Pickers"/>).
    /// </summary>
    static JsonObject Pick(JsonObject request)
    {
        lock (Answers)
        {
            Answers.Clear();
            foreach (JsonNode? path in request["paths"]?.AsArray() ?? []) if ((string?)path is { Length: > 0 } text) Answers.Enqueue(text);
        }
        return Ok();
    }

    static readonly Queue<string> Answers = new();

    /// <summary>The path a picker answers with instead of asking, when one was given; null to ask as usual.</summary>
    public static string? NextPick()
    {
        if (!IsRunning) return null;
        lock (Answers) return Answers.TryDequeue(out string? path) ? path : null;
    }

    static JsonObject Log(JsonObject request)
    {
        int lines = (int?)request["lines"] ?? 30;
        string path = Path.Combine(AppPaths.DataFolder, "activity.log");
        string[] tail = File.Exists(path) ? [.. File.ReadLines(path).TakeLast(lines)] : [];
        return Ok(new JsonObject { ["lines"] = new JsonArray([.. tail.Select(line => (JsonNode)line)]) });
    }

    // Doing ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A key press to whatever has focus: "key" (Avalonia's name, "B", "Escape"), "ctrl", "shift", "alt", and
    /// "text" for the character it types; or only "type" to type text.
    /// </summary>
    static async Task<JsonObject> KeyAsync(JsonObject request)
    {
        InputInjector input = _input ?? throw new InvalidOperationException("The inspector has no input for this window yet.");
        if ((string?)request["type"] is { } typed) await input.TypeAsync(typed);
        else await input.KeyAsync((string?)request["key"] ?? throw new InvalidOperationException("Which key?"), (bool?)request["ctrl"] ?? false,
            (bool?)request["shift"] ?? false, (bool?)request["alt"] ?? false, (string?)request["text"]);
        return Ok();
    }

    static async Task<JsonObject> PlayAsync(JsonObject request)
    {
        PointerStep[] steps = Steps(request);
        InputInjector input = _input ?? throw new InvalidOperationException("The inspector has no input for this window yet.");
        await input.PlayAsync(steps);
        return Ok(new JsonObject { ["steps"] = steps.Length });
    }

    /// <summary>
    /// Steps as [{"t": ms, "device": "mouse|pen|touch", "id": 1, "action": "down|move|up|cancel|leave|wheel", "x", "y",
    /// "pressure", "tiltX", "tiltY", "button": "left|right|middle", "eraser", "ctrl", "shift", "alt", "dx", "dy"}].
    /// </summary>
    static PointerStep[] Steps(JsonObject request)
    {
        JsonArray steps = request["steps"]?.AsArray() ?? throw new InvalidDataException("\"steps\" is missing.");
        return [.. steps.Select(node =>
        {
            JsonObject s = node!.AsObject();
            return new PointerStep(
                (double?)s["t"] ?? 0, (string?)s["device"] ?? "mouse", (long?)s["id"] ?? 1, (string?)s["action"] ?? "move",
                (double?)s["x"] ?? 0, (double?)s["y"] ?? 0, (float?)s["pressure"] ?? 0.5f, (float?)s["tiltX"] ?? 0, (float?)s["tiltY"] ?? 0,
                (string?)s["button"] ?? "left", (bool?)s["eraser"] ?? false, (bool?)s["ctrl"] ?? false, (bool?)s["shift"] ?? false,
                (bool?)s["alt"] ?? false, (double?)s["dx"] ?? 0, (double?)s["dy"] ?? 0);
        })];
    }

    static JsonObject Invoke(TopLevel top, JsonObject request)
    {
        Control control = Find(top, (string?)request["name"] ?? throw new InvalidDataException("\"name\" is missing."));
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(control);
        if (peer.GetProvider<IInvokeProvider>() is { } invoke) invoke.Invoke();
        else if (peer.GetProvider<IToggleProvider>() is { } toggle) toggle.Toggle();
        else if (peer.GetProvider<IExpandCollapseProvider>() is { } expand) expand.Expand();
        else throw new InvalidOperationException($"\"{Label(control)}\" can't be pressed.");
        return Ok();
    }

    static JsonObject SetValue(TopLevel top, JsonObject request)
    {
        // A button and a list can share a name (the toolbar's Pen Kind and the Style panel's): the one with a value is meant.
        string name = (string?)request["name"] ?? throw new InvalidDataException("\"name\" is missing.");
        Control control = Find(top, name, c => c is RangeBase or TextBox or ComboBox or ToggleButton);
        JsonNode? value = request["value"];
        switch (control)
        {
            case RangeBase range: range.Value = (double?)value ?? range.Value; break;
            case TextBox box: box.Text = (string?)value; break;
            case ComboBox combo: combo.SelectedIndex = (int?)value ?? combo.SelectedIndex; break;
            case ToggleButton toggle: toggle.IsChecked = (bool?)value; break;
            default: throw new InvalidOperationException($"\"{Label(control)}\" has no value to set.");
        }
        return Ok();
    }

    static JsonObject Resize(TopLevel top, JsonObject request)
    {
        if (top is not Window window) throw new InvalidOperationException("Only a window can be resized; on Android use \"adb shell wm size\".");
        window.WindowState = WindowState.Normal;
        window.Width = (double?)request["width"] ?? window.Width;
        window.Height = (double?)request["height"] ?? window.Height;
        return Ok();
    }

    // Recording --------------------------------------------------------------------------------------------

    static JsonObject Screenshot(TopLevel top, JsonObject request)
    {
        double scale = (double?)request["scale"] ?? 1;
        string file = Path.Combine(Folder, (string?)request["file"] ?? $"shot-{DateTime.Now:HHmmss-fff}.png");
        // Drawn at the window's own size and then made smaller: drawn straight at another scale, Avalonia leaves out
        // some thin stroked shapes (the window buttons' glyphs came out blank at any scale but 1).
        using RenderTargetBitmap bitmap = Render(top, 1);
        if (Math.Abs(scale - 1) < 0.001)
        {
            bitmap.Save(file, new PngBitmapEncoderOptions());
            return Ok(new JsonObject { ["file"] = file });
        }
        using var png = new MemoryStream();
        bitmap.Save(png, new PngBitmapEncoderOptions());
        png.Position = 0;
        using SkiaSharp.SKBitmap full = SkiaSharp.SKBitmap.Decode(png);
        var size = new SkiaSharp.SKImageInfo(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
        using SkiaSharp.SKBitmap small = full.Resize(size, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKCubicResampler.Mitchell));
        using SkiaSharp.SKData data = small.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(file, data.ToArray());
        return Ok(new JsonObject { ["file"] = file });
    }

    /// <summary>
    /// A picture of the window as the render thread composes it ("composed": true): from the kept pictures of bars,
    /// cards and pages (Controls/Layer, PageRaster) as the screen shows them, where the plain screenshot draws every
    /// control afresh and so can't show a fault in what is kept.
    /// </summary>
    static async Task<JsonObject> ComposedAsync(TopLevel top, JsonObject request)
    {
        string file = Path.Combine(Folder, (string?)request["file"] ?? $"shot-{DateTime.Now:HHmmss-fff}.png");
        var visual = Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(top) ?? throw new InvalidOperationException("The window has no composition visual.");
        using Bitmap shot = await visual.Compositor.CreateCompositionVisualSnapshot(visual, top.RenderScaling);
        // The snapshot lives on the graphics card and can't be saved as it is: drawn once into a plain picture.
        using var plain = new RenderTargetBitmap(shot.PixelSize, new Vector(96, 96));
        using (Avalonia.Media.DrawingContext context = plain.CreateDrawingContext())
            context.DrawImage(shot, new Rect(0, 0, shot.PixelSize.Width, shot.PixelSize.Height));
        plain.Save(file, new PngBitmapEncoderOptions());
        return Ok(new JsonObject { ["file"] = file });
    }

    static RenderTargetBitmap Render(TopLevel top, double scale)
    {
        var size = new PixelSize(Math.Max(1, (int)(top.ClientSize.Width * scale)), Math.Max(1, (int)(top.ClientSize.Height * scale)));
        var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(top);
        return bitmap;
    }

    /// <summary>
    /// Saves a frame of the window at every screen refresh for "ms" milliseconds (at most "frames"), at "scale",
    /// while playing "steps" if given. Frames are kept in memory while recording and written afterwards, so writing
    /// files doesn't hold up the frames; drawing each frame a second time for the recording still costs a little, so
    /// smoothness is measured with "frames" in a run without recording.
    /// </summary>
    static async Task<JsonObject> RecordAsync(TopLevel top, JsonObject request)
    {
        double ms = (double?)request["ms"] ?? 1000, scale = (double?)request["scale"] ?? 0.5;
        int most = (int?)request["frames"] ?? 300;
        string folder = Path.Combine(Folder, (string?)request["name"] ?? $"rec-{DateTime.Now:HHmmss}");
        Directory.CreateDirectory(folder);
        foreach (string old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        var frames = new List<(double At, RenderTargetBitmap Bitmap)>();
        var clock = Stopwatch.StartNew();
        var done = new TaskCompletionSource();
        void Capture()
        {
            if (done.Task.IsCompleted) return;
            frames.Add((clock.Elapsed.TotalMilliseconds, Render(top, scale)));
            if (clock.Elapsed.TotalMilliseconds >= ms || frames.Count >= most) done.TrySetResult();
        }
        void Frame(TimeSpan _)
        {
            Capture();
            if (!done.Task.IsCompleted) top.RequestAnimationFrame(Frame);
        }
        top.RequestAnimationFrame(Frame);
        // Frame callbacks come only when the app draws, and not at all while it is stuck: a timer keeps recording at
        // 60 a second whenever they don't come, so a struggling app is recorded too.
        var fallback = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            if (frames.Count == 0 || clock.Elapsed.TotalMilliseconds - frames[^1].At > 24) Capture();
        });
        fallback.Start();
        Task playing = request["steps"] is not null ? _input!.PlayAsync(Steps(request)) : Task.CompletedTask;
        await Task.WhenAll(playing, done.Task);
        fallback.Stop();
        var times = new StringBuilder("frame,ms\n");
        for (int i = 0; i < frames.Count; i++)
        {
            frames[i].Bitmap.Save(Path.Combine(folder, $"f{i:0000}.png"), new PngBitmapEncoderOptions());
            frames[i].Bitmap.Dispose();
            times.Append(CultureInfo.InvariantCulture, $"{i},{frames[i].At:0.0}\n");
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "times.csv"), times.ToString());
        double[] gaps = [.. frames.Zip(frames.Skip(1), (a, b) => b.At - a.At)];
        return Ok(new JsonObject
        {
            ["folder"] = folder,
            ["frames"] = frames.Count,
            ["usualGapMs"] = gaps.Length == 0 ? 0 : Math.Round(gaps.Order().ElementAt(gaps.Length / 2), 2),
            ["longestGapMs"] = gaps.Length == 0 ? 0 : Math.Round(gaps.Max(), 2),
        });
    }
}
