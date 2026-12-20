using System.Security.Cryptography;
using System.Text;
using Sheaf.Core.Editing;
using Sheaf.Core.Services;

namespace Sheaf.Core.Notes;

/// <summary>
/// Reads handwriting with the platform's own recogniser (<see cref="PlatformServices.Handwriting"/>): which strokes
/// are writing, whether they changed since they were last read, and the words in them.
/// </summary>
public static class HandwritingReader
{
    /// <summary>Whether the system has a handwriting recogniser installed.</summary>
    public static bool Available => PlatformServices.Handwriting.Available;

    /// <summary>
    /// Finds out on a worker whether a recogniser is installed, so the first <see cref="Available"/> doesn't: starting
    /// Windows' recogniser took about 45 ms, on the screen's thread as the first notebook opened.
    /// </summary>
    public static void WarmUp() => Task.Run(() => Available);

    /// <summary>The strokes on a page that are writing: pen strokes, not highlighter or hidden ones.</summary>
    public static IEnumerable<PageObject> Writing(PageEntry page) => Writing(page.Objects);

    static IEnumerable<PageObject> Writing(IEnumerable<PageObject> objects) =>
        objects.Where(item => item.Kind == MarkKind.Ink && !item.Hidden && item.Pen != PenKind.Highlighter && item.Strokes.Any(stroke => stroke.Count > 1));

    /// <summary>A fingerprint of a page's writing, so it's read again only when the strokes change.</summary>
    public static string Signature(PageEntry page) => Signature(page.Objects);

    /// <summary>
    /// The fingerprint of a page's writing from a copy of its list of objects, for a worker thread; null when a stroke
    /// changed under it (it is worked out again next time).
    /// </summary>
    public static string? TrySignature(IReadOnlyList<PageObject> objects)
    {
        try { return Signature(objects); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    static string Signature(IEnumerable<PageObject> objects)
    {
        var text = new StringBuilder();
        foreach (PageObject item in Writing(objects))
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
        return PlatformServices.Handwriting.ReadAsync(writing, cancel);
    }
}
