using System.IO.Compression;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

public sealed class UnrealPaksHandler : IModBackendHandler
{
    private static readonly string[] UePakGroupExts = { ".pak", ".utoc", ".ucas" };

    public GameBackendKind Kind => GameBackendKind.UnrealPaks;

    public List<InstalledModInfo> GetInstalledMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        CollectUnrealDir(session.PrimaryModsDir, isEnabled: true, list);
        CollectUnrealDir(session.DisabledRootDir, isEnabled: false, list);
        CollectUe4ssMods(session, list);
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectUe4ssMods(GameSession session, List<InstalledModInfo> output)
    {
        var ue4ssModsDir = session.UnrealWin64Dir is not null
            ? Path.Combine(session.UnrealWin64Dir, "ue4ss", "Mods")
            : null;
        if (ue4ssModsDir is not null && Directory.Exists(ue4ssModsDir))
            CollectUe4ssFolder(ue4ssModsDir, isEnabled: true, output);

        var disabledUe4ss = Path.Combine(session.DisabledRootDir, "_ue4ss");
        if (Directory.Exists(disabledUe4ss))
            CollectUe4ssFolder(disabledUe4ss, isEnabled: false, output);
    }

    private static void CollectUe4ssFolder(string rootDir, bool isEnabled, List<InstalledModInfo> output)
    {
        foreach (var sub in Directory.GetDirectories(rootDir))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith("_", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("shared", StringComparison.OrdinalIgnoreCase)) continue;

            var files = Directory.GetFiles(sub, "*", SearchOption.AllDirectories);
            if (files.Length == 0) continue;
            var (size, primary) = FileOps.MeasureDirectory(sub);
            var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(sub)).ToUnixTimeSeconds();
            output.Add(new InstalledModInfo(
                $"__ue4ss__:{name}", name, primary, size, size, mtime, mtime, mtime,
                true, true, true, true, sub, "", null,
                new LocalModExtras("UE4SS Lua / C++ Mod", "", files.Length, ""),
                IsEnabled: isEnabled, SourceOverride: "UE4SS", CompatOverride: "Lua / UE4SS"));
        }
    }

    private static void CollectUnrealDir(string dir, bool isEnabled, List<InstalledModInfo> output)
    {
        if (!Directory.Exists(dir)) return;

        foreach (var sub in Directory.GetDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith("_", StringComparison.OrdinalIgnoreCase)) continue;
            var (size, primary) = FileOps.MeasureDirectory(sub);
            var files = Directory.GetFiles(sub, "*", SearchOption.AllDirectories);
            if (files.Length == 0) continue;
            var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(sub)).ToUnixTimeSeconds();
            bool isIoStore = files.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            output.Add(new InstalledModInfo(
                name, name, primary, size, size, mtime, mtime, mtime,
                true, true, true, true, sub, "", null,
                new LocalModExtras(isIoStore ? "Unreal IoStore Mod (.pak/.utoc/.ucas)" : "Unreal Pak Mod", "", files.Length, ""),
                IsEnabled: isEnabled, SourceOverride: "UE ~mods", CompatOverride: isIoStore ? "UE5 IoStore" : "UE Pak"));
        }

        foreach (var pak in Directory.GetFiles(dir, "*.pak", SearchOption.TopDirectoryOnly))
        {
            var stem = Path.GetFileNameWithoutExtension(pak);
            var groupFiles = UePakGroupExts.Select(ext => Path.Combine(dir, stem + ext)).Where(File.Exists).ToList();
            long size = groupFiles.Sum(f => new FileInfo(f).Length);
            var mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(pak)).ToUnixTimeSeconds();
            bool isIoStore = groupFiles.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            output.Add(new InstalledModInfo(
                $"__loose__:{stem}", stem, Path.GetFileName(pak), size, size, mtime, mtime, mtime,
                true, true, true, true, pak, "", null,
                new LocalModExtras("Loose ~mods group", "", groupFiles.Count, ""),
                IsEnabled: isEnabled, SourceOverride: "UE ~mods", CompatOverride: isIoStore ? "UE5 IoStore" : "UE Pak"));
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

            Directory.CreateDirectory(session.PrimaryModsDir);
            var stage = Path.Combine(Path.GetTempPath(), $"ue_stage_{Guid.NewGuid():N}");
            try
            {
                string root;
                if (isDir) root = full;
                else if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(stage);
                    ZipFile.ExtractToDirectory(full, stage, true);
                    root = stage;
                }
                else if (UePakGroupExts.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
                {
                    var stem = Path.GetFileNameWithoutExtension(full);
                    var srcFolder = Path.GetDirectoryName(full)!;
                    var modFolder = Path.Combine(session.PrimaryModsDir, FileOps.SanitizeFileName(stem));
                    Directory.CreateDirectory(modFolder);
                    int copied = 0;
                    foreach (var ext in UePakGroupExts)
                    {
                        var sibling = Path.Combine(srcFolder, stem + ext);
                        if (File.Exists(sibling)) { File.Copy(sibling, Path.Combine(modFolder, stem + ext), true); copied++; }
                    }
                    progress?.Report($"[UE ~mods 安装] {stem} ({copied} 个文件) -> ~mods\\{stem}");
                    return (session, stem, stem);
                }
                else throw new InvalidOperationException("虚幻引擎 Mod 请拖入 .pak / .zip 或文件夹。");

                bool looksLikeUe4ss = File.Exists(Path.Combine(root, "dwmapi.dll")) ||
                                      Directory.Exists(Path.Combine(root, "ue4ss")) ||
                                      Directory.GetFiles(root, "dwmapi.dll", SearchOption.AllDirectories).Any();
                ModBackendHelpers.ValidatePackageSafety(full, isDir, options.Force, allowDll: looksLikeUe4ss, progress);

                if (looksLikeUe4ss && session.UnrealWin64Dir is not null)
                {
                    var ue4ssSub = Directory.GetDirectories(root, "ue4ss", SearchOption.AllDirectories).FirstOrDefault();
                    var srcWin64 = ue4ssSub is not null ? Path.GetDirectoryName(ue4ssSub)! : root;
                    FileOps.MergeCopyDirectory(srcWin64, session.UnrealWin64Dir, skipExistingFiles: false);
                    progress?.Report($"[UE4SS] 已部署到 {session.UnrealWin64Dir}");
                    var updated = GameSession.TryResolve(session.GameRootDir) ?? session;
                    return (updated, "UE4SS", "UE4SS");
                }

                var pakFiles = Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                    .Where(f => UePakGroupExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .ToList();

                if (pakFiles.Count == 0)
                    throw new InvalidDataException("压缩包内未找到任何 .pak / .utoc / .ucas 文件。");

                var modName = FileOps.SanitizeFileName(isDir ? Path.GetFileName(full) : Path.GetFileNameWithoutExtension(full));
                var dstDir = Path.Combine(session.PrimaryModsDir, modName);
                Directory.CreateDirectory(dstDir);
                foreach (var pf in pakFiles)
                    File.Copy(pf, Path.Combine(dstDir, Path.GetFileName(pf)), true);

                progress?.Report($"[UE ~mods 安装] {modName} ({pakFiles.Count} 个文件) -> ~mods\\{modName}");
                return (session, modName, modName);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }, ct);
    }

    public void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        Directory.CreateDirectory(session.PrimaryModsDir);
        Directory.CreateDirectory(session.DisabledRootDir);
        var srcRoot = enable ? session.DisabledRootDir : session.PrimaryModsDir;
        var dstRoot = enable ? session.PrimaryModsDir : session.DisabledRootDir;

        if (modId.StartsWith("__ue4ss__:", StringComparison.Ordinal) && session.UnrealWin64Dir is not null)
        {
            var name = modId["__ue4ss__:".Length..];
            var activeDir = Path.Combine(session.UnrealWin64Dir, "ue4ss", "Mods", name);
            var disDir = Path.Combine(session.DisabledRootDir, "_ue4ss", name);
            var srcDir = enable ? disDir : activeDir;
            var dstDir = enable ? activeDir : disDir;
            if (Directory.Exists(srcDir)) FileOps.MoveDirectorySafe(srcDir, dstDir);
            progress?.Report($"[UE4SS] {(enable ? "已启用" : "已禁用")}: {name}");
        }
        else if (modId.StartsWith("__loose__:", StringComparison.Ordinal))
        {
            var stem = modId["__loose__:".Length..];
            foreach (var ext in UePakGroupExts)
            {
                var src = Path.Combine(srcRoot, stem + ext);
                var dst = Path.Combine(dstRoot, stem + ext);
                if (File.Exists(src)) { if (File.Exists(dst)) File.Delete(dst); File.Move(src, dst); }
            }
            progress?.Report($"[UE ~mods] {(enable ? "已启用" : "已禁用")}: {stem}");
        }
        else
        {
            var srcDir = Path.Combine(srcRoot, modId);
            var dstDir = Path.Combine(dstRoot, modId);
            if (Directory.Exists(srcDir)) FileOps.MoveDirectorySafe(srcDir, dstDir);
            progress?.Report($"[UE ~mods] {(enable ? "已启用" : "已禁用")}: {modId}");
        }
    }

    public void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null)
    {
        var root = isEnabled ? session.PrimaryModsDir : session.DisabledRootDir;
        if (modId.StartsWith("__ue4ss__:", StringComparison.Ordinal) && session.UnrealWin64Dir is not null)
        {
            var name = modId["__ue4ss__:".Length..];
            var targetDir = isEnabled
                ? Path.Combine(session.UnrealWin64Dir, "ue4ss", "Mods", name)
                : Path.Combine(session.DisabledRootDir, "_ue4ss", name);
            if (Directory.Exists(targetDir)) fileOps.DeleteDirectory(targetDir, sendToRecycleBin: true);
            progress?.Report($"[已删除] {name} (UE4SS) 已移入回收站。");
        }
        else if (modId.StartsWith("__loose__:", StringComparison.Ordinal))
        {
            var stem = modId["__loose__:".Length..];
            foreach (var ext in UePakGroupExts)
            {
                var f = Path.Combine(root, stem + ext);
                if (File.Exists(f)) fileOps.DeleteFile(f, sendToRecycleBin: true);
            }
            progress?.Report($"[已删除] {stem} 已移入回收站。");
        }
        else
        {
            var d = Path.Combine(root, modId);
            if (Directory.Exists(d)) fileOps.DeleteDirectory(d, sendToRecycleBin: true);
            progress?.Report($"[已删除] {modId} 已移入回收站。");
        }
    }

    public DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        var items = new List<DiagnosticItem>
        {
            new(DiagSeverity.Ok, "Unreal", "~mods 目录就绪", session.PrimaryModsDir)
        };
        return new DiagnosticReport(0, 0, items);
    }

    public void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => ModBackendHelpers.LaunchStandard(session, progress);
}