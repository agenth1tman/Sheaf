using Microsoft.VisualBasic.FileIO;
using Sheaf.Shared;

namespace Sheaf.Desktop;

/// <summary>Deleted notebooks and shelves go to Windows' Recycle Bin, from where they can be put back.</summary>
internal sealed class RecycleBin : IPlatformFiles
{
    public string BinName => "the Recycle Bin";

    public void Recycle(string path)
    {
        if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }
}
