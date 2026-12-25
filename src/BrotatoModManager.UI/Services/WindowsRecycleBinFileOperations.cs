using Microsoft.VisualBasic.FileIO;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;

namespace BrotatoModManager.UI.Services;

public sealed class WindowsRecycleBinFileOperations : IFileOperations
{
    public void DeleteDirectory(string path, bool sendToRecycleBin)
    {
        if (!Directory.Exists(path)) return;
        if (sendToRecycleBin)
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            Directory.Delete(path, recursive: true);
    }

    public void DeleteFile(string path, bool sendToRecycleBin)
    {
        if (!File.Exists(path)) return;
        if (sendToRecycleBin)
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            File.Delete(path);
    }

    public void MoveDirectorySafe(string sourceDir, string destDir)
        => FileOps.MoveDirectorySafe(sourceDir, destDir);

    public void CopyDirectoryAtomic(string sourceDir, string destDir)
        => FileOps.CopyDirectorySafe(sourceDir, destDir);
}