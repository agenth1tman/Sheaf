namespace Sheaf.Shared;

/// <summary>What each platform does its own way with files: where deleted ones go so they can be put back.</summary>
public interface IPlatformFiles
{
    /// <summary>What the bin is called where people look for deleted files, as in "Moved it to the Recycle Bin".</summary>
    string BinName { get; }

    /// <summary>Sends a file or folder to the bin.</summary>
    void Recycle(string path);
}

/// <summary>The platform's way with files. The Windows app sets the Recycle Bin at startup.</summary>
public static class PlatformFiles
{
    public static IPlatformFiles Current { get; set; } = new SheafBin();
}

/// <summary>
/// For a system without a bin: deleted files go to a folder in Sheaf's own data, never straight out of existence,
/// so they can still be put back.
/// </summary>
public sealed class SheafBin : IPlatformFiles
{
    public string BinName => "Sheaf’s Deleted folder";

    public static string Folder => Path.Combine(AppPaths.DataFolder, "Deleted");

    public void Recycle(string path)
    {
        Directory.CreateDirectory(Folder);
        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string target = Path.Combine(Folder, $"{DateTime.Now:yyyy-MM-dd HHmmss} {name}");
        if (Directory.Exists(path)) Directory.Move(path, target);
        else File.Move(path, target);
    }
}
