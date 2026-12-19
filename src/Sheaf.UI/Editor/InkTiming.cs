using System.Diagnostics;

namespace Sheaf.UI.Editor;

/// <summary>
/// How writing keeps up, measured while the inspector runs (never in a normal run): the time between the frames the
/// stroke was drawn in, the UI thread's work per frame (input and recording the pictures), and how long after a pen
/// report reached the app the render thread drew it. That last stops where Sheaf's part stops: the screen still has
/// to show the frame. Each stroke's numbers go to the activity log as it lifts.
/// </summary>
public static class InkTiming
{
    public static bool Enabled { get; set; }

    static readonly Lock Gate = new();
    static readonly List<double> Gaps = [], Work = [], Latency = [], Drawing = [];
    static long _lastFrame;
    static int _stroke;

    /// <summary>A stroke began: frames of earlier ones that the render thread draws late don't count towards it.</summary>
    public static void Start(int stroke)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            _stroke = stroke;
            Gaps.Clear();
            Work.Clear();
            Latency.Clear();
            Drawing.Clear();
            _lastFrame = 0;
        }
    }

    public static long Now => Stopwatch.GetTimestamp();

    public static double Since(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    public static void UiWork(double ms)
    {
        if (!Enabled) return;
        lock (Gate) Work.Add(ms);
    }

    /// <summary>
    /// The render thread drew the stroke, taking <paramref name="drawing"/> ms; <paramref name="input"/> is when the
    /// oldest report it shows first arrived (0 for none).
    /// </summary>
    public static void Drawn(int stroke, long input, double drawing)
    {
        if (!Enabled) return;
        long now = Now;
        lock (Gate)
        {
            if (stroke != _stroke) return;
            if (_lastFrame != 0) Gaps.Add(Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds);
            _lastFrame = now;
            Drawing.Add(drawing);
            if (input != 0) Latency.Add(Stopwatch.GetElapsedTime(input, now).TotalMilliseconds);
        }
    }

    /// <summary>A stroke ended: its summary, and the counts start again.</summary>
    public static string? Finish(int points)
    {
        if (!Enabled) return null;
        lock (Gate)
        {
            string text = $"ink timing: {points} points, {Gaps.Count + 1} frames, gap {Stats(Gaps)}, ui work {Stats(Work)}, render thread {Stats(Drawing)}, input to draw {Stats(Latency)}";
            Gaps.Clear();
            Work.Clear();
            Latency.Clear();
            Drawing.Clear();
            _lastFrame = 0;
            return text;
        }
    }

    static readonly List<double> PageGaps = [], PageDrawing = [], PageWork = [];
    static long _lastPageFrame;

    /// <summary>
    /// The render thread drew the pages (any frame: scrolling, zooming, writing), taking <paramref name="drawing"/> ms.
    /// Kept apart from a stroke's numbers so scrolling can be timed on its own (<see cref="PageSummary"/>).
    /// </summary>
    public static void PagesDrawn(double drawing)
    {
        if (!Enabled) return;
        long now = Now;
        lock (Gate)
        {
            if (_lastPageFrame != 0)
            {
                double gap = Stopwatch.GetElapsedTime(_lastPageFrame, now).TotalMilliseconds;
                // A pause of over a quarter second is the view resting, not a slow frame.
                if (gap < 250) PageGaps.Add(gap);
            }
            _lastPageFrame = now;
            PageDrawing.Add(drawing);
        }
    }

    /// <summary>The UI thread's work for one frame of the pages outside writing: pointer moves since the last frame, and recording.</summary>
    public static void PageUi(double ms)
    {
        if (!Enabled) return;
        lock (Gate) PageWork.Add(ms);
    }

    /// <summary>The pages' frames since last asked, and the counts start again.</summary>
    public static string PageSummary()
    {
        lock (Gate)
        {
            string text = $"page frames: {PageDrawing.Count}, gap {Stats(PageGaps)}, ui work {Stats(PageWork)}, render thread {Stats(PageDrawing)}";
            PageGaps.Clear();
            PageDrawing.Clear();
            PageWork.Clear();
            _lastPageFrame = 0;
            return text;
        }
    }

    static readonly List<string> TraceFrames = [];

    /// <summary>
    /// What a frame of the stroke being written showed near the pen: the last points of the line and its tail, each
    /// as x, y and drawn width in DIPs, after the time in ms. Jitter is measured from how these move between frames
    /// (inspector command "inktrace"), which a single picture can't show.
    /// </summary>
    public static void Trace(IEnumerable<(double X, double Y, double Width)> points)
    {
        if (!Enabled) return;
        var line = new System.Text.StringBuilder();
        line.Append(System.Globalization.CultureInfo.InvariantCulture, $"{Stopwatch.GetElapsedTime(0, Now).TotalMilliseconds:0.00}");
        foreach (var (x, y, width) in points) line.Append(System.Globalization.CultureInfo.InvariantCulture, $";{x:0.000},{y:0.000},{width:0.000}");
        lock (Gate)
        {
            if (TraceFrames.Count < 4000) TraceFrames.Add(line.ToString());
        }
    }

    /// <summary>The frames traced since last asked, one a line, and the trace starts again.</summary>
    public static string TakeTrace()
    {
        lock (Gate)
        {
            string text = string.Join("\n", TraceFrames);
            TraceFrames.Clear();
            return text;
        }
    }

    static string Stats(List<double> values)
    {
        if (values.Count == 0) return "none";
        var sorted = values.Order().ToList();
        double At(double share) => sorted[Math.Min(sorted.Count - 1, (int)(share * sorted.Count))];
        return $"median {At(0.5):0.00} ms, 99th {At(0.99):0.00} ms, most {sorted[^1]:0.00} ms";
    }
}
