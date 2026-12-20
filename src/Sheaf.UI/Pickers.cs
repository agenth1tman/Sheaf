using Avalonia.Platform.Storage;
using Sheaf.UI.Inspect;

namespace Sheaf.UI;

/// <summary>
/// The system's file pickers, as the editor asks for them. While the inspector drives a sandbox copy it can answer in
/// their place (<see cref="Inspector.NextPick"/>), so saving and exporting are tried without a dialog on the screen.
/// </summary>
public static class Pickers
{
    public static async Task<IStorageFile?> SaveFileAsync(IStorageProvider storage, FilePickerSaveOptions options)
    {
        if (Inspector.NextPick() is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) await File.WriteAllBytesAsync(path, []);
            return await storage.TryGetFileFromPathAsync(path);
        }
        // Android's picker puts the default ending on the name itself: a name that has it already read
        // "Untitled notebook.png.png" there.
        if (OperatingSystem.IsAndroid() && options.DefaultExtension is { Length: > 0 } ending && options.SuggestedFileName is { } name
            && name.EndsWith("." + ending, StringComparison.OrdinalIgnoreCase))
            options.SuggestedFileName = name[..^(ending.Length + 1)];
        return await storage.SaveFilePickerAsync(options);
    }

    public static async Task<IStorageFolder?> FolderAsync(IStorageProvider storage, FolderPickerOpenOptions options)
    {
        if (Inspector.NextPick() is { } path)
        {
            Directory.CreateDirectory(path);
            return await storage.TryGetFolderFromPathAsync(path);
        }
        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0] : null;
    }

    public static async Task<IReadOnlyList<IStorageFile>> OpenFilesAsync(IStorageProvider storage, FilePickerOpenOptions options)
    {
        if (Inspector.NextPick() is { } path) return await storage.TryGetFileFromPathAsync(path) is { } file ? [file] : [];
        return await storage.OpenFilePickerAsync(options);
    }
}
