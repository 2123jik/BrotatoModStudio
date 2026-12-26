using System.IO.Compression;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

public sealed class GenericFolderHandler : IModBackendHandler
{
    public GameBackendKind Kind => GameBackendKind.GenericModsFolder;

    public List<InstalledModInfo> GetInstalledMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        Collect(session, session.PrimaryModsDir, isEnabled: true, list);
        if (Directory.Exists(session.DisabledRootDir))
            Collect(session, session.DisabledRootDir, isEnabled: false, list);
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Collect(GameSession session, string rootDir, bool isEnabled, List<InstalledModInfo> output)
    {
        if (!Directory.Exists(rootDir)) return;
        foreach (var dir in Directory.GetDirectories(rootDir))
        {
            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith("_", StringComparison.OrdinalIgnoreCase)) continue;
            var (size, primary) = FileOps.MeasureDirectory(dir);
            var fileCount = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
            var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir)).ToUnixTimeSeconds();
            var manifest = ModBackendHelpers.TryReadManifestFromDir(dir);
            var extras = ModBackendHelpers.ReadLocalModExtras(dir, Path.Combine(dir, primary));
            output.Add(new InstalledModInfo(
                folderName, manifest?.Name ?? folderName, primary, size, size, mtime, mtime, mtime,
                true, true, true, true, dir, session.SecondaryModsDir ?? "",
                manifest, new LocalModExtras(extras.ManifestDescription, extras.WebsiteUrl, fileCount, ""), IsEnabled: isEnabled, SourceOverride: "Local"));
        }
    }

    public Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, ModInstallOptions options, IProgress<string>? progress, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var full = Path.GetFullPath(target.Trim().Trim('"'));
            bool isDir = Directory.Exists(full);
            if (!isDir && !File.Exists(full)) throw new FileNotFoundException($"找不到路径: {full}");

            ModBackendHelpers.ValidatePackageSafety(full, isDir, options.Force, allowDll: true, progress);
            Directory.CreateDirectory(session.PrimaryModsDir);

            if (isDir)
            {
                var n = Path.GetFileName(full);
                FileOps.CopyDirectorySafe(full, Path.Combine(session.PrimaryModsDir, n));
                return (session, n, n);
            }
            if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var folderName = Path.GetFileNameWithoutExtension(full);
                var stage = Path.Combine(Path.GetTempPath(), $"bmod_ext_{Guid.NewGuid():N}");
                try
                {
                    ZipFile.ExtractToDirectory(full, stage, true);
                    var topDirs = Directory.GetDirectories(stage);
                    var topFiles = Directory.GetFiles(stage);
                    var src = (topDirs.Length == 1 && topFiles.Length == 0) ? topDirs[0] : stage;
                    if (topDirs.Length == 1 && topFiles.Length == 0) folderName = Path.GetFileName(topDirs[0]);
                    FileOps.CopyDirectorySafe(src, Path.Combine(session.PrimaryModsDir, folderName));
                    return (session, folderName, folderName);
                }
                finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            }

            var fileName = Path.GetFileName(full);
            File.Copy(full, Path.Combine(session.PrimaryModsDir, fileName), true);
            var title = Path.GetFileNameWithoutExtension(fileName);
            return (session, fileName, title);
        }, ct);
    }

    public void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        Directory.CreateDirectory(session.PrimaryModsDir);
        Directory.CreateDirectory(session.DisabledRootDir);
        var activePath = Path.Combine(session.PrimaryModsDir, modId);
        var disabledPath = Path.Combine(session.DisabledRootDir, modId);

        if (!enable)
        {
            if (Directory.Exists(activePath)) FileOps.MoveDirectorySafe(activePath, disabledPath);
            else if (File.Exists(activePath)) { if (File.Exists(disabledPath)) File.Delete(disabledPath); File.Move(activePath, disabledPath); }
            progress?.Report($"[已禁用] {modId}");
        }
        else
        {
            if (Directory.Exists(disabledPath)) FileOps.MoveDirectorySafe(disabledPath, activePath);
            else if (File.Exists(disabledPath)) { if (File.Exists(activePath)) File.Delete(activePath); File.Move(disabledPath, activePath); }
            progress?.Report($"[已启用] {modId}");
        }
    }

    public void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null)
    {
        var p = isEnabled ? Path.Combine(session.PrimaryModsDir, modId) : Path.Combine(session.DisabledRootDir, modId);
        if (Directory.Exists(p)) fileOps.DeleteDirectory(p, sendToRecycleBin: true);
        else if (File.Exists(p)) fileOps.DeleteFile(p, sendToRecycleBin: true);
        progress?.Report($"[已删除] {modId} 已移入回收站。");
    }

    public DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
        => new(0, 0, new List<DiagnosticItem> { new(DiagSeverity.Ok, "Mods", "Mods 目录就绪", session.PrimaryModsDir) });

    public void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => ModBackendHelpers.LaunchStandard(session, progress);
}