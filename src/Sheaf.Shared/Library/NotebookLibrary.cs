using Sheaf.Core.Editing;
using Sheaf.Core.Notes;

namespace Sheaf.Shared;

/// <summary>
/// The notebook library: a folder of notebook PDFs, its subfolders the shelves, and folders inside a shelf (any depth)
/// for finer groups. Nothing is kept apart from the files, so notebooks copied in, moved or synced by OneDrive show up
/// as they are.
/// </summary>
public static class NotebookLibrary
{
    // Notebooks already read, by path, while their file is unchanged.
    static readonly Dictionary<string, (DateTime Written, long Length, NotebookInfo Info)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised after Sheaf adds, saves, renames, moves or removes a notebook.</summary>
    public static event EventHandler? Changed;

    public static void NotifyChanged() => Changed?.Invoke(null, EventArgs.Empty);

    public static string Root(AppSettings settings) =>
        settings.NotebookFolder.Length > 0 && Directory.Exists(settings.NotebookFolder) ? settings.NotebookFolder : AppPaths.DefaultNotebookFolder;

    /// <summary>Whether a file is in the library (on a shelf or not), so it opens as a notebook.</summary>
    public static bool Contains(AppSettings settings, string path)
    {
        string root = Path.GetFullPath(Root(settings)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Copies the notebooks Sheaf 1.2.0 kept in Documents to the library's new home, once, when no other folder
    /// was chosen. Only reading the old folder, which ransomware protection allows. Returns the new folder when it
    /// copied anything, so the user can be told.
    /// </summary>
    public static string? MoveOutOfDocuments(AppSettings settings)
    {
        if (AppPaths.IsSandbox || settings.NotebookFolder.Length > 0) return null;
        string old = AppPaths.OldNotebookFolder, target = AppPaths.DefaultNotebookFolder;
        try
        {
            if (!Directory.Exists(old) || !Directory.EnumerateFiles(old, "*.pdf", System.IO.SearchOption.AllDirectories).Any()) return null;
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) return null;
            foreach (string file in Directory.EnumerateFiles(old, "*.pdf", System.IO.SearchOption.AllDirectories))
            {
                string copy = Path.Combine(target, Path.GetRelativePath(old, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: false);
                File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(file));
            }
            foreach (string shelf in Directory.EnumerateDirectories(old)) Directory.CreateDirectory(Path.Combine(target, Path.GetFileName(shelf)));
            ActivityLog.Write($"Copied the notebooks in {old} to {target}");
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActivityLog.Error($"copying notebooks from {old}", ex);
            return null;
        }
    }

    /// <summary>The shelves at the library's top, or the folders inside a shelf or folder, by name.</summary>
    public static IReadOnlyList<string> Shelves(string root)
    {
        try
        {
            // Hidden folders and links are left out (a link could lead round in a loop).
            return Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root)
                    .Where(folder => (new DirectoryInfo(folder).Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0)
                    .Order(StringComparer.CurrentCultureIgnoreCase)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>How deep folders are followed inside the library.</summary>
    const int Deepest = 12;

    /// <summary>
    /// Every folder of the library: the top first, then each shelf followed by the folders inside it, depth first, as a
    /// list of where notebooks can go.
    /// </summary>
    public static IReadOnlyList<string> Folders(string root)
    {
        var list = new List<string>();
        void Walk(string folder, int depth)
        {
            list.Add(folder);
            if (depth < Deepest) foreach (string inner in Shelves(folder)) Walk(inner, depth + 1);
        }
        if (Directory.Exists(root)) Walk(root, 0);
        return list;
    }

    /// <summary>Every notebook in the library, on a shelf, in a folder or not, the one written to last first.</summary>
    public static IReadOnlyList<NotebookInfo> AllNotebooks(string root) =>
        [.. Folders(root).SelectMany(Notebooks).OrderByDescending(info => info.Modified)];

    /// <summary>The notebooks in a folder, the one written to last first.</summary>
    public static IReadOnlyList<NotebookInfo> Notebooks(string folder)
    {
        string[] files;
        try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.pdf") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        var list = new List<NotebookInfo>();
        foreach (string path in files)
        {
            var file = new FileInfo(path);
            if (!Known.TryGetValue(path, out var known) || known.Written != file.LastWriteTimeUtc || known.Length != file.Length)
                Known[path] = known = (file.LastWriteTimeUtc, file.Length, Core.Notes.Notebooks.ReadInfo(path));
            list.Add(known.Info);
        }
        return [.. list.OrderByDescending(info => info.Modified)];
    }

    /// <summary>How many notebooks a shelf holds, for its label, those in its folders included.</summary>
    public static int CountIn(string folder)
    {
        int count = 0;
        foreach (string each in Folders(folder))
        {
            try { count += Directory.EnumerateFiles(each, "*.pdf").Count(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return count;
    }

    public static string Create(string folder, string title, int cover, SizeF size, int paperColour, PaperStyle paper)
    {
        string work = AppPaths.NewWorkFolder();
        try
        {
            string path = Core.Notes.Notebooks.Create(folder, title, cover, size, paperColour, paper, work);
            ActivityLog.Write($"Made notebook {path}");
            NotifyChanged();
            return path;
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Copies a PDF into the library as a notebook (the copy opens as one); returns the copy's path.</summary>
    public static string Import(string path, string folder)
    {
        Directory.CreateDirectory(folder);
        string target = Core.Notes.Notebooks.UniquePath(folder, Path.GetFileNameWithoutExtension(path));
        File.Copy(path, target);
        ActivityLog.Write($"Made a notebook of {path} as {target}");
        NotifyChanged();
        return target;
    }

    public static string NewShelf(string root, string name)
    {
        string path = Core.Notes.Notebooks.UniquePath(root, name, extension: "");
        Directory.CreateDirectory(path);
        NotifyChanged();
        return path;
    }

    /// <summary>Renames a notebook's file and its title; returns the new path.</summary>
    public static string Rename(string path, string title)
    {
        string folder = Path.GetDirectoryName(path)!;
        string target = Path.Combine(folder, Core.Notes.Notebooks.FileName(title) + ".pdf");
        if (!string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) target = Core.Notes.Notebooks.UniquePath(folder, title);
        Core.Notes.Notebooks.SetDetails(path, title: title);
        if (!string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) File.Move(path, target);
        NotifyChanged();
        return target;
    }

    public static string RenameShelf(string folder, string name)
    {
        string target = Core.Notes.Notebooks.UniquePath(Path.GetDirectoryName(folder)!, name, extension: "");
        Directory.Move(folder, target);
        NotifyChanged();
        return target;
    }

    public static void SetCover(string path, int cover)
    {
        Core.Notes.Notebooks.SetDetails(path, cover: cover);
        NotifyChanged();
    }

    /// <summary>Moves a notebook to another shelf (or to the library's top) and returns its new path.</summary>
    public static string Move(string path, string folder)
    {
        string target = Path.Combine(folder, Path.GetFileName(path));
        if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) return path;
        if (File.Exists(target)) target = Core.Notes.Notebooks.UniquePath(folder, Path.GetFileNameWithoutExtension(path));
        File.Move(path, target);
        NotifyChanged();
        return target;
    }

    /// <summary>Sends a notebook or a shelf to the system's bin (on Windows the Recycle Bin), from where it can be put back.</summary>
    public static void Recycle(string path)
    {
        PlatformFiles.Current.Recycle(path);
        ActivityLog.Write($"Moved {path} to {PlatformFiles.Current.BinName}");
        NotifyChanged();
    }
}
