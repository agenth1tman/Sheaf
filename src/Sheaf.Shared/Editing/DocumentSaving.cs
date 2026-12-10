using Sheaf.Core;
using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Writing a document to its file without ever leaving it half written: the PDF is made in the work folder, copied
/// beside the target and renamed over it, which happens all at once.
/// </summary>
public static class DocumentSaving
{
    /// <summary>
    /// Writes <paramref name="snapshot"/> to <paramref name="target"/> off the calling thread and returns how many
    /// milliseconds it took. A <paramref name="quiet"/> save (one made on its own, not asked for) runs at low
    /// priority, so writing a big notebook never takes time from the pen.
    /// </summary>
    public static async Task<long> WriteAsync(EditDocument snapshot, string target, bool keepEditable, string workFolder, bool quiet)
    {
        string temp = Path.Combine(workFolder, $"save-{Guid.NewGuid():N}.pdf");
        try
        {
            var took = System.Diagnostics.Stopwatch.StartNew();
            void Write()
            {
                DocumentStore.Save(snapshot, temp, keepEditable);
                PutInPlace(temp, target);
            }
            await (quiet ? RunQuietly(Write) : Task.Run(Write)).ConfigureAwait(false);
            ActivityLog.Write($"Saved {target} ({Words.Pages(snapshot.Pages.Count)}{(keepEditable ? ", kept editable" : ", flattened")})");
            return took.ElapsedMilliseconds;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>Writes <paramref name="snapshot"/> to <paramref name="target"/> on this thread, for a tab that is closing.</summary>
    public static void WriteNow(EditDocument snapshot, string target, bool keepEditable, string workFolder)
    {
        string temp = Path.Combine(workFolder, "close.pdf");
        try
        {
            DocumentStore.Save(snapshot, temp, keepEditable);
            PutInPlace(temp, target);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>Whether a save failed because writing there was refused (a protected folder, a read-only file).</summary>
    public static bool Refused(Exception ex) =>
        ex is UnauthorizedAccessException || ex.InnerException is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005);

    static Task RunQuietly(Action work)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Autosave" };
        thread.Start();
        return done.Task;
    }

    /// <summary>
    /// Copies a finished file beside the target, then renames it over the target, which happens all at once. When
    /// that is refused, the copy beside it goes again rather than being left next to the file.
    /// </summary>
    static void PutInPlace(string finished, string target)
    {
        string beside = target + ".saving";
        File.Copy(finished, beside, overwrite: true);
        try
        {
            File.Move(beside, target, overwrite: true);
        }
        catch
        {
            TryDelete(beside);
            throw;
        }
    }

    public static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// When a file that saves itself does so: a moment after the last change, put off while changes keep coming but
/// not past 20 seconds from the first one not saved. A file that takes a while to write waits longer between saves.
/// </summary>
public sealed class AutosaveSchedule
{
    public const int AtLeastMs = 20_000;

    long _unsavedSince;

    /// <summary>How long the last save took, in milliseconds.</summary>
    public long LastSaveMs { get; set; }

    /// <summary>
    /// Called whenever the document's state is shown: the wait before saving when the save should be (re)scheduled
    /// now, or null to leave it as it is.
    /// </summary>
    /// <param name="dirty">Whether there are unsaved changes.</param>
    /// <param name="canSave">Whether the file saves itself and can be written now.</param>
    /// <param name="waiting">Whether a save is already scheduled.</param>
    /// <param name="now">The time in milliseconds, from <see cref="Environment.TickCount64"/>.</param>
    public int? Delay(bool dirty, bool canSave, bool waiting, long now)
    {
        if (!dirty) _unsavedSince = 0;
        if (!dirty || !canSave) return null;
        if (_unsavedSince == 0) _unsavedSince = now;
        if (now - _unsavedSince >= AtLeastMs && waiting) return null;
        // A pause of a few times as long as the last save, so a big notebook isn't written out again at every pause of the pen.
        return (int)Math.Clamp(LastSaveMs * 5, 5000, 15_000);
    }
}
