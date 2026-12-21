using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;

namespace Sheaf.UI.Inspect;

/// <summary>
/// Where the frames go, for the inspector's <c>probe</c> command (test runs only; nothing here is touched until the
/// command is first used). It listens in at the two places every frame passes, without asking for frames itself:
/// <list type="bullet">
/// <item>the UI thread's frame pass (animations stepped, layout, the scene sent off): when each ran and how long it took;</item>
/// <item>the render thread's tick (the scene drawn and shown): when each came, how long it took, and whether it showed
/// something new from the UI thread (a "fresh" frame) or the same picture again.</item>
/// </list>
/// Fresh frames are what the eye gets: their spacing is the animation's real frame rate. Garbage collections and bytes
/// allocated during the watch come with it. Avalonia keeps these places private, so they are reached by name; if an
/// update moves them the error says which.
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Test builds only, which are not trimmed.")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Test builds only, which are not trimmed.")]
public static class FrameProbe
{
    const int Kept = 1 << 15;

    // Each list is written by one thread (the UI thread, or whichever thread ticks the renderer) and read after the watch.
    static readonly long[] UiAt = new long[Kept], UiTook = new long[Kept], TickAt = new long[Kept], TickTook = new long[Kept];
    // The processor time each took, where the system tells a thread its own (Android): a tick there also waits for
    // the screen's refresh inside the swap, so its length on the clock says little about the work in it.
    static readonly long[] UiCpu = new long[Kept], TickCpu = new long[Kept];
    static readonly bool[] TickFresh = new bool[Kept];
    static int _ui, _ticks;
    static volatile bool _watching;
    static bool _hooked;
    static Func<long>? _lastBatch;

    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static FieldInfo Field(Type type, string name) =>
        type.GetField(name, Any) ?? throw new InvalidOperationException($"Avalonia's {type.Name} has no \"{name}\" any more; the frame probe needs updating.");

    static object RenderLoop
    {
        get
        {
            object? locator = typeof(AvaloniaLocator).GetProperty("Current", Any)?.GetValue(null);
            MethodInfo? service = locator?.GetType().GetMethod("GetService", Any, [typeof(Type)]);
            return service?.Invoke(locator, [typeof(IRenderLoop)]) ?? throw new InvalidOperationException("No render loop to listen to; the frame probe needs updating.");
        }
    }

    /// <summary>Gives the loop's timer its tick, as the loop itself does when it wakes.</summary>
    static void SetTimerTick(object loop, Action<TimeSpan> tick)
    {
        object timer = Field(loop.GetType(), "_timer").GetValue(loop)!;
        PropertyInfo property = typeof(IRenderTimer).GetProperty("Tick", Any) ?? throw new InvalidOperationException("The render timer has no Tick; the frame probe needs updating.");
        property.SetValue(timer, tick);
    }

    static void Hook(TopLevel top)
    {
        if (_hooked) return;
        // The UI thread's frame pass: MediaContext makes each one from its _render action.
        Type mediaType = typeof(Visual).Assembly.GetType("Avalonia.Media.MediaContext") ?? throw new InvalidOperationException("Avalonia.Media.MediaContext is gone; the frame probe needs updating.");
        object media = mediaType.GetProperty("Instance", Any)!.GetValue(null)!;
        FieldInfo render = Field(mediaType, "_render");
        var pass = (Action)render.GetValue(media)!;
        render.SetValue(media, (Action)(() =>
        {
            if (!_watching)
            {
                pass();
                return;
            }
            long began = Stopwatch.GetTimestamp(), cpu = ThreadCpu();
            pass();
            int i = _ui;
            if (i >= Kept) return;
            UiAt[i] = began;
            UiTook[i] = Stopwatch.GetTimestamp() - began;
            UiCpu[i] = ThreadCpu() - cpu;
            _ui = i + 1;
        }));

        // What the render thread last took from the UI thread: a tick that moved it on showed a fresh frame.
        if (ElementCompositor(top) is { } compositor)
        {
            object server = compositor.GetType().GetProperty("Server", Any)?.GetValue(compositor) ?? throw new InvalidOperationException("The compositor has no Server; the frame probe needs updating.");
            PropertyInfo last = server.GetType().GetProperty("LastBatchId", Any) ?? throw new InvalidOperationException("The server compositor has no LastBatchId; the frame probe needs updating.");
            _lastBatch = last.GetGetMethod(true)!.CreateDelegate<Func<long>>(server);
        }

        // The render thread's tick.
        object loop = RenderLoop;
        Type loopType = loop.GetType();
        FieldInfo tickField = Field(loopType, "_tick");
        var tick = (Action<TimeSpan>)tickField.GetValue(loop)!;
        Action<TimeSpan> watched = time =>
        {
            if (!_watching || _steady && !_onSteadyClock)
            {
                tick(time);
                return;
            }
            long before = _lastBatch?.Invoke() ?? 0, began = Stopwatch.GetTimestamp(), cpu = ThreadCpu();
            tick(time);
            int i = _ticks;
            if (i >= Kept) return;
            TickAt[i] = began;
            TickTook[i] = Stopwatch.GetTimestamp() - began;
            TickCpu[i] = ThreadCpu() - cpu;
            TickFresh[i] = (_lastBatch?.Invoke() ?? 0) != before;
            _ticks = i + 1;
        };
        lock (Field(loopType, "_timerLock").GetValue(loop)!)
        {
            tickField.SetValue(loop, watched);
            if ((bool)Field(loopType, "_running").GetValue(loop)!) SetTimerTick(loop, watched);
        }
        _hooked = true;
    }

    static object? ElementCompositor(TopLevel top) => Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(top)?.Compositor;

    static (int Gen0, int Gen1, int Gen2, long Bytes, TimeSpan Paused) _gcAtStart;
    static long _uiCpuAtStart, _startedAt;

    /// <summary>Starts a watch; <see cref="Stop"/> ends it and gives the numbers.</summary>
    public static void Start(TopLevel top)
    {
        Hook(top);
        _ui = _ticks = 0;
        _gcAtStart = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration());
        _uiCpuAtStart = Avalonia.Threading.Dispatcher.UIThread.CheckAccess() ? ThreadCpu() : 0;
        _startedAt = Stopwatch.GetTimestamp();
        _watching = true;
    }

    /// <param name="budget">A frame's time in ms (5 at 200 Hz); 0 takes the usual gap between the renderer's ticks.</param>
    /// <param name="raw">Also every frame's numbers, for looking at one hitch.</param>
    public static JsonObject Stop(double budget, bool raw)
    {
        _watching = false;
        // A tick or a pass in flight finishes writing its line.
        Thread.Sleep(2);
        int ui = _ui, ticks = _ticks;
        double[] tickGaps = Gaps(TickAt, ticks, null), tickTook = Ms(TickTook, ticks), uiGaps = Gaps(UiAt, ui, null), uiTook = Ms(UiTook, ui);
        double[] freshGaps = Gaps(TickAt, ticks, TickFresh);
        if (budget <= 0) budget = tickGaps.Length > 0 ? Sorted(tickGaps)[tickGaps.Length / 2] : 16.7;
        var gc = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration());
        var answer = new JsonObject
        {
            ["budgetMs"] = Math.Round(budget, 2),
            // What reached the screen's side: frames that showed something new, and how far apart.
            ["fresh"] = Stats(freshGaps, budget * 1.5),
            ["tick"] = Stats(tickGaps, budget * 1.5),
            // The renderer's time in the frames that drew something new (most ticks of a still screen draw nothing).
            ["renderWork"] = Stats([.. tickTook.Where((_, i) => TickFresh[i])], budget),
            ["tickWork"] = Stats(tickTook, budget),
            ["uiPass"] = Stats(uiGaps, budget * 1.5),
            ["uiWork"] = Stats(uiTook, budget),
            // Processor time (Android and Linux only; nothing elsewhere).
            ["renderCpu"] = Stats([.. Nanos(TickCpu, ticks).Where((_, i) => TickFresh[i])], budget),
            ["uiCpu"] = Stats(Nanos(UiCpu, ui), budget),
            ["gc"] = new JsonObject
            {
                ["gen0"] = gc.Item1 - _gcAtStart.Gen0,
                ["gen1"] = gc.Item2 - _gcAtStart.Gen1,
                ["gen2"] = gc.Item3 - _gcAtStart.Gen2,
                ["allocatedKb"] = (gc.Item4 - _gcAtStart.Bytes) / 1024,
                ["pausedMs"] = Math.Round((gc.Item5 - _gcAtStart.Paused).TotalMilliseconds, 2),
            },
        };
        // All the UI thread did during the watch, input and timers too, not only its frame passes.
        if (_uiCpuAtStart != 0 && Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            answer["uiCpuTotalMs"] = Math.Round((ThreadCpu() - _uiCpuAtStart) / 1e6, 1);
            answer["watchedMs"] = Math.Round(Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds, 1);
        }
        if (raw)
        {
            answer["rawRenderCpu"] = Raw(Nanos(TickCpu, ticks));
            answer["rawFreshGaps"] = Raw(freshGaps);
            answer["rawRenderWork"] = Raw(tickTook);
            answer["rawUiWork"] = Raw(uiTook);
            answer["rawUiGaps"] = Raw(uiGaps);
        }
        return answer;
    }

    static JsonArray Raw(double[] values) => new([.. values.Select(v => (JsonNode)Math.Round(v, 2))]);

    static double[] Nanos(long[] nanos, int count)
    {
        if (OperatingSystem.IsWindows()) return [];
        double[] ms = new double[count];
        for (int i = 0; i < count; i++) ms[i] = nanos[i] / 1e6;
        return ms;
    }

    /// <summary>The calling thread's processor time so far in nanoseconds (0 on Windows).</summary>
    static long ThreadCpu()
    {
        if (OperatingSystem.IsWindows()) return 0;
        // CLOCK_THREAD_CPUTIME_ID
        return clock_gettime(3, out Timespec time) == 0 ? time.Seconds * 1_000_000_000 + time.Nanos : 0;
    }

    struct Timespec
    {
        public long Seconds, Nanos;
    }

    [DllImport("libc")]
    static extern int clock_gettime(int clock, out Timespec time);

    static double[] Ms(long[] ticks, int count)
    {
        double[] ms = new double[count];
        for (int i = 0; i < count; i++) ms[i] = ticks[i] * 1000.0 / Stopwatch.Frequency;
        return ms;
    }

    /// <summary>The times between entries, or between those marked in <paramref name="only"/>.</summary>
    static double[] Gaps(long[] at, int count, bool[]? only)
    {
        var gaps = new List<double>(count);
        long last = 0;
        for (int i = 0; i < count; i++)
        {
            if (only is not null && !only[i]) continue;
            if (last != 0) gaps.Add((at[i] - last) * 1000.0 / Stopwatch.Frequency);
            last = at[i];
        }
        return [.. gaps];
    }

    static double[] Sorted(double[] values)
    {
        double[] sorted = [.. values];
        Array.Sort(sorted);
        return sorted;
    }

    /// <summary>How many, the usual (median), the 95th and 99th, the worst, and how many went over <paramref name="over"/>.</summary>
    static JsonObject Stats(double[] values, double over)
    {
        if (values.Length == 0) return new JsonObject { ["count"] = 0 };
        double[] sorted = Sorted(values);
        return new JsonObject
        {
            ["count"] = sorted.Length,
            ["usual"] = Math.Round(sorted[sorted.Length / 2], 2),
            ["p95"] = Math.Round(sorted[(int)(sorted.Length * 0.95)], 2),
            ["p99"] = Math.Round(sorted[(int)(sorted.Length * 0.99)], 2),
            ["worst"] = Math.Round(sorted[^1], 2),
            ["over"] = sorted.Count(v => v > over),
            ["perSecond"] = Math.Round(1000 * sorted.Length / sorted.Sum(), 1),
        };
    }

    // A clock standing in for the screen ---------------------------------------------------------------------------

    /// <summary>
    /// Sandbox runs only ("--render-hz 200"): the renderer is ticked by a steady clock of its own instead of by Windows'
    /// compositor. With the screens asleep Windows composes nothing and the app's frames then come 15 to 35 ms apart
    /// whatever it does; on this clock the app can be asked for 200 frames a second in the dark, and the probe shows
    /// whether it keeps up. It says nothing about what a screen then shows.
    /// </summary>
    public static void UseSteadyClock(double hz)
    {
        if (!OperatingSystem.IsWindows() || hz <= 0 || _steady) return;
        object loop = RenderLoop;
        Type loopType = loop.GetType();
        FieldInfo tickField = Field(loopType, "_tick");
        lock (Field(loopType, "_timerLock").GetValue(loop)!)
        {
            // The compositor's own ticks are let pass unheard; only this clock's reach the renderer.
            var tick = (Action<TimeSpan>)tickField.GetValue(loop)!;
            Action<TimeSpan> gated = time => { if (_onSteadyClock) tick(time); };
            tickField.SetValue(loop, gated);
            if ((bool)Field(loopType, "_running").GetValue(loop)!) SetTimerTick(loop, gated);
            _steady = true;
        }
        long period = (long)(Stopwatch.Frequency / hz);
        new Thread(() => RunSteadyClock(period, () => (Action<TimeSpan>)tickField.GetValue(loop)!)) { IsBackground = true, Name = "SteadyRenderClock" }.Start();
        ActivityLog.Write(FormattableString.Invariant($"render clock: steady {hz:0} Hz (a test switch)"));
    }

    static bool _steady;

    [ThreadStatic]
    static bool _onSteadyClock;

    static void RunSteadyClock(long period, Func<Action<TimeSpan>> tick)
    {
        _onSteadyClock = true;
        // A high-resolution waitable timer (Windows 10 1803 and later) sleeps to well under a millisecond; the last
        // stretch is spun so ticks land on the beat.
        nint timer = CreateWaitableTimerExW(0, 0, 0x2, 0x1F0003);
        var clock = Stopwatch.StartNew();
        long next = Stopwatch.GetTimestamp() + period;
        while (true)
        {
            long sleep100ns = (next - Stopwatch.GetTimestamp()) * 10_000_000 / Stopwatch.Frequency - 5_000;
            if (sleep100ns > 0 && timer != 0)
            {
                long due = -sleep100ns;
                SetWaitableTimer(timer, ref due, 0, 0, 0, false);
                WaitForSingleObject(timer, 100);
            }
            else if (sleep100ns > 20_000) Thread.Sleep(1);
            while (Stopwatch.GetTimestamp() < next) Thread.SpinWait(20);
            tick()(clock.Elapsed);
            // A tick that overran waits for the next beat, as a frame that misses the screen's refresh does.
            long now = Stopwatch.GetTimestamp();
            do next += period; while (next <= now);
        }
    }

    [DllImport("kernel32.dll")]
    static extern nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(nint timer, ref long due, int period, nint routine, nint arg, bool resume);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(nint handle, uint ms);
}
