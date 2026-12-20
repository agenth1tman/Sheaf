using Avalonia.Platform.Storage;

namespace Sheaf.UI;

/// <summary>
/// Files that come without a path of their own (Android hands out content links, not file paths, from its picker and
/// from other apps): each is copied into Sheaf's own folder to work on, and every save is written back to where it
/// came from, when that place lets Sheaf write.
/// </summary>
public static class OpenedFiles
{
    static readonly Dictionary<string, Func<Task<Stream>>> Origins = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the copies of files handed over by other apps are kept.</summary>
    public static string Folder => Path.Combine(AppPaths.DataFolder, "Opened");

    /// <summary>A path to open a picked file at: its own, or a copy in Sheaf's folder that saves back to it.</summary>
    public static async Task<string> PathOfAsync(IStorageFile file)
    {
        if (file.TryGetLocalPath() is { } local) return local;
        await using Stream source = await file.OpenReadAsync();
        return await CopyInAsync(file.Name, source, file.OpenWriteAsync);
    }

    /// <summary>Copies a file handed over as a stream into Sheaf's folder; <paramref name="writeBack"/> opens the original for saving, if it can be.</summary>
    public static async Task<string> CopyInAsync(string name, Stream source, Func<Task<Stream>>? writeBack)
    {
        Directory.CreateDirectory(Folder);
        string copy = Path.Combine(Folder, SafeName(name));
        await using (FileStream target = File.Create(copy))
            await source.CopyToAsync(target);
        if (writeBack is not null) Origins[copy] = writeBack;
        else Origins.Remove(copy);
        return copy;
    }

    /// <summary>Writes a saved copy back to the file it came from; nothing to do for a file opened by its path.</summary>
    public static async Task WriteBackAsync(string path)
    {
        if (!Origins.TryGetValue(path, out Func<Task<Stream>>? open)) return;
        try
        {
            await using FileStream source = File.OpenRead(path);
            await using Stream target = await open();
            if (target.CanSeek) target.SetLength(0);
            await source.CopyToAsync(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            // The app that shared it let Sheaf read only: the saved copy stays in Sheaf's own folder.
            ActivityLog.Error($"saving {path} back to where it came from", ex);
            Origins.Remove(path);
        }
    }

    static string SafeName(string name)
    {
        foreach (char bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        if (name.Length == 0) name = "Document";
        // A picture keeps its own ending, so it opens as an image; anything else is a PDF.
        return name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || Sheaf.Shared.Editing.ImageDocuments.IsPicture(name) ? name : name + ".pdf";
    }
}
