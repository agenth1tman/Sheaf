using System.Drawing;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Sheaf.Core.Editing;
using Windows.UI.Input.Inking;

namespace Sheaf.Core.Notes;

/// <summary>
/// Reads handwriting with the recogniser built into Windows (the one the pen's handwriting panel uses): offline,
/// in the handwriting languages installed in Windows' language settings.
/// </summary>
public static class HandwritingReader
{
    // Strokes are handed over larger than page points: the recogniser is tuned to screen-sized writing.
    const float Scale = 4;

    // Everything is read on one thread that lives as long as the app, with one recogniser and stroke builder made
    // there once. Each reading's own Windows objects are released on that thread when it ends: left to the garbage
    // collector, they are released later from its finalizer thread, where Windows' ink objects crash the whole app.
    sealed record Job(IReadOnlyList<PageObject> Writing, TaskCompletionSource<List<PageWord>> Done, CancellationToken Cancel);
    static readonly System.Collections.Concurrent.BlockingCollection<Job> Jobs = [];
    static readonly Lazy<bool> Started = new(StartReader);
    static bool _available;

    static bool StartReader()
    {
        using var ready = new ManualResetEventSlim();
        // Below normal priority: reading waits for drawing and the pen, never the other way round.
        var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Handwriting reader", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        ready.Wait();
        return _available;
    }

    static void Run(ManualResetEventSlim ready)
    {
        InkRecognizerContainer? recognizer = null;
        InkStrokeBuilder? builder = null;
        try
        {
            recognizer = new InkRecognizerContainer();
            builder = new InkStrokeBuilder();
            var installed = recognizer.GetRecognizers();
            _available = installed.Count > 0;
            Release(installed);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or TypeLoadException or InvalidCastException)
        {
            _available = false;
        }
        ready.Set();
        foreach (Job job in Jobs.GetConsumingEnumerable())
        {
            if (job.Cancel.IsCancellationRequested) { job.Done.TrySetCanceled(job.Cancel); continue; }
            try { job.Done.TrySetResult(_available ? Read(job.Writing, recognizer!, builder!) : []); }
            catch (Exception ex) { job.Done.TrySetException(ex); }
        }
    }

    /// <summary>Lets go of a Windows object now, on this thread, rather than when the garbage collector finds it.</summary>
    static void Release(object? item)
    {
        if (item is WinRT.IWinRTObject winrt) winrt.NativeObject.Dispose();
    }

    /// <summary>Whether Windows has a handwriting recogniser installed.</summary>
    public static bool Available => Started.Value;

    /// <summary>The strokes on a page that are writing: pen strokes, not highlighter or hidden ones.</summary>
    public static IEnumerable<PageObject> Writing(PageEntry page) =>
        page.Objects.Where(item => item.Kind == MarkKind.Ink && !item.Hidden && item.Pen != PenKind.Highlighter && item.Strokes.Any(stroke => stroke.Count > 1));

    /// <summary>A fingerprint of a page's writing, so it's read again only when the strokes change.</summary>
    public static string Signature(PageEntry page)
    {
        var text = new StringBuilder();
        foreach (PageObject item in Writing(page))
        {
            text.Append(item.Id.ToString("N")).Append(':').Append(item.Strokes.Count);
            foreach (var stroke in item.Strokes)
                if (stroke.Count > 0) text.Append(',').Append(stroke.Count).Append('@').Append(MathF.Round(stroke[0].X)).Append('/').Append(MathF.Round(stroke[0].Y));
            text.Append(';');
        }
        return text.Length == 0 ? "" : Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>The words written in these strokes, each with its box in page points. Empty when nothing reads as text.</summary>
    public static Task<List<PageWord>> ReadAsync(IReadOnlyList<PageObject> writing, CancellationToken cancel = default)
    {
        if (writing.Count == 0 || !Available) return Task.FromResult(new List<PageWord>());
        // Writing with no height at all (one level line: a ruler stroke, an underline) has no words in it, and
        // Windows' recogniser crashes the whole app on it rather than say so; it isn't asked.
        var all = writing.SelectMany(item => item.Strokes).SelectMany(stroke => stroke).ToList();
        if (all.Count == 0 || all.Max(point => point.Y) - all.Min(point => point.Y) < 1.5f) return Task.FromResult(new List<PageWord>());
        var done = new TaskCompletionSource<List<PageWord>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Jobs.Add(new Job([.. writing.Select(item => item.Clone())], done, cancel));
        return done.Task;
    }

    /// <summary>Reads on the reader's thread, releasing every Windows object it made before it returns.</summary>
    static List<PageWord> Read(IReadOnlyList<PageObject> writing, InkRecognizerContainer recognizer, InkStrokeBuilder builder)
    {
        var words = new List<PageWord>();
        var container = new InkStrokeContainer();
        try
        {
            int added = 0;
            foreach (PageObject item in writing)
                for (int s = 0; s < item.Strokes.Count; s++)
                {
                    List<PointF> stroke = item.Strokes[s];
                    if (stroke.Count < 2) continue;
                    List<float>? pressures = item.Pressures.Count == item.Strokes.Count && item.Pressures[s].Count == stroke.Count ? item.Pressures[s] : null;
                    var points = stroke.Select((point, i) => new InkPoint(new Windows.Foundation.Point(point.X * Scale, point.Y * Scale), pressures?[i] ?? 0.5f)).ToList();
                    InkStroke ink = builder.CreateStrokeFromInkPoints(points, Matrix3x2.Identity);
                    container.AddStroke(ink);
                    Release(ink);
                    added++;
                }
            if (added == 0) return words;
            IReadOnlyList<InkRecognitionResult> results;
            try { results = recognizer.RecognizeAsync(container, InkRecognitionTarget.All).AsTask().GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException) { return words; }
            foreach (InkRecognitionResult result in results)
            {
                IReadOnlyList<string> candidates = result.GetTextCandidates();
                string? text = candidates.FirstOrDefault()?.Trim();
                Windows.Foundation.Rect box = result.BoundingRect;
                Release(candidates);
                Release(result);
                if (string.IsNullOrEmpty(text)) continue;
                words.Add(new PageWord(text, new RectangleF((float)(box.X / Scale), (float)(box.Y / Scale), (float)(box.Width / Scale), (float)(box.Height / Scale))));
            }
            Release(results);
            return words;
        }
        finally
        {
            Release(container);
        }
    }
}
