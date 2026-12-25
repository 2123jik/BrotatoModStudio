namespace WorkshopStudio.Core.Abstractions;

/// <summary>
/// Platform abstraction so WorkshopStudio.Core stays pure net8.0 cross-platform.
/// WPF can supply a Recycle Bin implementation; CLI can supply a trash-folder implementation.
/// </summary>
public interface IFileOperations
{
    void DeleteDirectory(string path, bool sendToRecycleBin);
    void DeleteFile(string path, bool sendToRecycleBin);
    void MoveDirectorySafe(string sourceDir, string destDir);
    void CopyDirectoryAtomic(string sourceDir, string destDir);
}