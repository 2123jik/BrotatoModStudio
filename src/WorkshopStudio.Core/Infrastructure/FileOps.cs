using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;

namespace WorkshopStudio.Core.Infrastructure;

public static class FileOps
{
    public static bool HasFiles(string dir)
        => Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any();

    public static (long TotalSize, string PrimaryFile) MeasureDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return (0, "");
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f))
            .ToList();
        var largest = files.OrderByDescending(f => f.Length).FirstOrDefault();
        var rel = largest is null ? "" : Path.GetRelativePath(dir, largest.FullName).Replace('\\', '/');
        return (files.Sum(f => f.Length), rel);
    }

    public static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    public static void MoveDirectorySafe(string srcDir, string dstDir)
    {
        try
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(dstDir));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (Directory.Exists(dstDir)) Directory.Delete(dstDir, recursive: true);
            Directory.Move(srcDir, dstDir);
        }
        catch (IOException)
        {
            CopyDirectorySafe(srcDir, dstDir);
            Directory.Delete(srcDir, recursive: true);
        }
    }

    public static void CopySingleFileSafe(string srcFile, string destDir, string destName)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destDir))!;
        Directory.CreateDirectory(parent);
        var stageDir = Path.Combine(parent, $".bmod_stage_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(stageDir);
            File.Copy(srcFile, Path.Combine(stageDir, destName), overwrite: true);
            if (Directory.Exists(destDir)) Directory.Delete(destDir, recursive: true);
            Directory.Move(stageDir, destDir);
        }
        catch
        {
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true);
            throw;
        }
    }

    public static void CopyDirectorySafe(string srcDir, string destDir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destDir))!;
        Directory.CreateDirectory(parent);
        var stageDir = Path.Combine(parent, $".bmod_stage_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(stageDir);
            foreach (var dir in Directory.GetDirectories(srcDir, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(stageDir, Path.GetRelativePath(srcDir, dir)));
            foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(stageDir, Path.GetRelativePath(srcDir, file)), overwrite: true);

            if (Directory.Exists(destDir)) Directory.Delete(destDir, recursive: true);
            Directory.Move(stageDir, destDir);
        }
        catch
        {
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true);
            throw;
        }
    }

    public static void MergeCopyDirectory(string srcDir, string dstDir, bool skipExistingFiles)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var d in Directory.GetDirectories(srcDir, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dstDir, Path.GetRelativePath(srcDir, d)));
        foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var dstFile = Path.Combine(dstDir, Path.GetRelativePath(srcDir, f));
            if (skipExistingFiles && File.Exists(dstFile)) continue;
            File.Copy(f, dstFile, overwrite: true);
        }
    }

    public static int ArchiveBrotatoGodotLogs()
    {
        var logsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Brotato", "logs");
        if (!Directory.Exists(logsDir)) return 0;

        var archiveDir = Path.Combine(logsDir, "_archive");
        Directory.CreateDirectory(archiveDir);
        int moved = 0;

        foreach (var f in Directory.GetFiles(logsDir, "godot*.log"))
        {
            try
            {
                File.Move(f, Path.Combine(archiveDir, Path.GetFileName(f)), overwrite: true);
                moved++;
            }
            catch { }
        }
        return moved;
    }

    public static void PruneOldBackups(GamePaths paths, int keepCount = 10)
    {
        try
        {
            if (!Directory.Exists(paths.BackupsDir)) return;
            foreach (var f in Directory.GetFiles(paths.BackupsDir, "mods_*.json")
                         .OrderByDescending(File.GetLastWriteTimeUtc)
                         .Skip(keepCount))
            {
                File.Delete(f);
            }
        }
        catch { }
    }
}

/// <summary>
/// Cross-platform IFileOperations fallback (moves to a temp trash folder instead of OS Recycle Bin).
/// </summary>
public sealed class TrashFolderFileOperations : IFileOperations
{
    private static string TempTrashRoot => Path.Combine(Path.GetTempPath(), "WorkshopStudio_Trash");

    public void DeleteDirectory(string path, bool sendToRecycleBin)
    {
        if (!Directory.Exists(path)) return;
        if (!sendToRecycleBin) { Directory.Delete(path, recursive: true); return; }
        Directory.CreateDirectory(TempTrashRoot);
        var dst = Path.Combine(TempTrashRoot, $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{FileOps.SanitizeFileName(Path.GetFileName(path))}");
        FileOps.MoveDirectorySafe(path, dst);
    }

    public void DeleteFile(string path, bool sendToRecycleBin)
    {
        if (!File.Exists(path)) return;
        if (!sendToRecycleBin) { File.Delete(path); return; }
        Directory.CreateDirectory(TempTrashRoot);
        var dst = Path.Combine(TempTrashRoot, $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{FileOps.SanitizeFileName(Path.GetFileName(path))}");
        File.Move(path, dst, overwrite: true);
    }

    public void MoveDirectorySafe(string sourceDir, string destDir) => FileOps.MoveDirectorySafe(sourceDir, destDir);
    public void CopyDirectoryAtomic(string sourceDir, string destDir) => FileOps.CopyDirectorySafe(sourceDir, destDir);
}