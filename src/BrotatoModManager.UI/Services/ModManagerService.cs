using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrotatoModCli;
using BrotatoModManager.UI.Infrastructure;

namespace BrotatoModManager.UI.Services;

public sealed record InstalledModInfo(
    string ModId,
    string Title,
    string PrimaryFilename,
    long RecordedSize,
    long ActualSize,
    long TimeAdded,
    long TimeCreated,
    long TimeUpdated,
    bool InModsJson,
    bool HasWsFiles,
    bool HasEmuFiles,
    bool PrimaryFileExists,
    string WsDir,
    string EmuDir,
    ModManifestInfo? Manifest,
    LocalModExtras? LocalExtras = null,
    bool IsEnabled = true,
    string? SourceOverride = null,
    string? CompatOverride = null);

public sealed record LocalModExtras(string ManifestDescription, string WebsiteUrl, int FileCount, string ReadmeText);

public enum DiagSeverity { Ok, Info, Warning, Error, Fixed }
public sealed record DiagnosticItem(DiagSeverity Severity, string Category, string Title, string Detail);
public sealed record DiagnosticReport(int IssuesCount, int FixedCount, List<DiagnosticItem> Items);

public static class ModManagerService
{
    public static IFileOperations FileOperations { get; set; } = new WindowsRecycleBinFileOperations();
    public static void EnsureGameNotRunning(GameSession session, bool force, IProgress<string>? progress = null)
    {
        var running = session.GetRunningProcesses();
        if (running.Count == 0) return;
        var list = string.Join(", ", running);
        if (force) { progress?.Report($"[警告] 游戏运行中 ({list})，已强制继续。"); return; }
        throw new InvalidOperationException($"检测到游戏正在运行 ({list})，请先退出游戏。");
    }

    public static List<InstalledModInfo> GetInstalledMods(GameSession session) => session.BackendKind switch
    {
        GameBackendKind.GoldbergWorkshop => GetGoldbergMods(session),
        GameBackendKind.TerrariaTModLoader => GetTerrariaMods(session),
        GameBackendKind.UnrealPaks => GetUnrealMods(session),
        _ => GetFolderMods(session)
    };

    private static List<InstalledModInfo> GetFolderMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        CollectFolderMods(session, session.PrimaryModsDir, isEnabled: true, list);
        if (Directory.Exists(session.DisabledRootDir))
            CollectFolderMods(session, session.DisabledRootDir, isEnabled: false, list);
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectFolderMods(GameSession session, string rootDir, bool isEnabled, List<InstalledModInfo> output)
    {
        if (!Directory.Exists(rootDir)) return;
        foreach (var dir in Directory.GetDirectories(rootDir))
        {
            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith("_", StringComparison.OrdinalIgnoreCase)) continue;

            var (size, primary) = MeasureDirectory(dir);
            var fileCount = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
            var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir)).ToUnixTimeSeconds();

            if (session.BackendKind == GameBackendKind.SmapiMods)
            {
                var smapi = TryReadSmapiManifest(dir);
                var manifest = smapi is not null
                    ? new ModManifestInfo(smapi.Name, smapi.Author, smapi.Version, smapi.RequiredDeps,
                        string.IsNullOrEmpty(smapi.MinimumApiVersion) ? new List<string>() : new List<string> { $"SMAPI {smapi.MinimumApiVersion}" },
                        new List<string>())
                    : null;

                output.Add(new InstalledModInfo(
                    folderName, smapi?.Name ?? folderName, primary, size, size, mtime, mtime, mtime,
                    true, true, true, true, dir, session.SecondaryModsDir ?? "",
                    manifest,
                    new LocalModExtras(smapi?.Description ?? "", smapi?.HomepageUrl ?? "", fileCount, ""),
                    IsEnabled: isEnabled,
                    SourceOverride: smapi?.IsContentPack == true ? "ContentPack" : "SMAPI",
                    CompatOverride: smapi is not null && !string.IsNullOrEmpty(smapi.MinimumApiVersion) ? $"SMAPI {smapi.MinimumApiVersion}+" : null));
            }
            else
            {
                ModManifestInfo? tsManifest = null;
                string tsDesc = "", tsWeb = "";
                var manPath = Path.Combine(dir, "manifest.json");
                if (File.Exists(manPath))
                {
                    try
                    {
                        var j = JsonNode.Parse(File.ReadAllText(manPath, Encoding.UTF8))?.AsObject();
                        if (j is not null)
                        {
                            var nsFromDir = folderName.Contains('-') ? folderName.Split('-')[0] : "";
                            tsManifest = new ModManifestInfo(
                                j["name"]?.ToString() ?? folderName,
                                j["author"]?.ToString() ?? nsFromDir,
                                j["version_number"]?.ToString() ?? "1.0.0",
                                ReadArr(j["dependencies"]),
                                new List<string>(),
                                new List<string>());
                            tsDesc = j["description"]?.ToString() ?? "";
                            tsWeb = j["website_url"]?.ToString() ?? "";
                            if (string.IsNullOrWhiteSpace(tsWeb) && folderName.Contains('-') && session.ThunderstoreCommunity is not null)
                            {
                                var idx = folderName.IndexOf('-');
                                tsWeb = $"https://thunderstore.io/c/{session.ThunderstoreCommunity}/p/{folderName[..idx]}/{folderName[(idx + 1)..]}/";
                            }
                        }
                    }
                    catch { }
                }
                output.Add(new InstalledModInfo(
                    folderName, tsManifest?.Name ?? folderName, primary, size, size, mtime, mtime, mtime,
                    true, true, true, true, dir, session.SecondaryModsDir ?? "",
                    tsManifest, new LocalModExtras(tsDesc, tsWeb, fileCount, ""), IsEnabled: isEnabled,
                    SourceOverride: session.BackendKind == GameBackendKind.BepInExPlugins ? "Thunderstore" : "Local"));
            }
        }

        if (session.BackendKind == GameBackendKind.BepInExPlugins)
        {
            foreach (var dll in Directory.GetFiles(rootDir, "*.dll"))
            {
                var name = Path.GetFileName(dll);
                var fi = new FileInfo(dll);
                var mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
                output.Add(new InstalledModInfo(
                    name, Path.GetFileNameWithoutExtension(dll), name, fi.Length, fi.Length, mtime, mtime, mtime,
                    true, true, true, true, dll, session.SecondaryModsDir ?? "",
                    null, new LocalModExtras("BepInEx Plugin DLL", "", 1, ""), IsEnabled: isEnabled, SourceOverride: "BepInEx"));
            }
        }
    }

    private static readonly string[] UePakGroupExts = { ".pak", ".utoc", ".ucas" };

    private static List<InstalledModInfo> GetUnrealMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        CollectUnrealDir(session.PrimaryModsDir, isEnabled: true, list);
        CollectUnrealDir(session.DisabledRootDir, isEnabled: false, list);
        CollectUnrealUe4ssMods(session, list);
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectUnrealUe4ssMods(GameSession session, List<InstalledModInfo> output)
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
            var (size, primary) = MeasureDirectory(sub);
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

        // 1. 子目录形式 Mod（推荐隔离存放，.pak/.utoc/.ucas 互不干扰）
        foreach (var sub in Directory.GetDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith("_", StringComparison.OrdinalIgnoreCase)) continue;
            var (size, primary) = MeasureDirectory(sub);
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

        // 2. 兼容直接散放在 ~mods 根目录的 .pak（自动把同前缀 .pak/.utoc/.ucas 合并成一条）
        var loosePaks = Directory.GetFiles(dir, "*.pak", SearchOption.TopDirectoryOnly);
        foreach (var pak in loosePaks)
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

    private static void SetUnrealModEnabled(GameSession session, string modId, bool enable, IProgress<string>? progress)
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
            if (Directory.Exists(srcDir)) MoveDirectorySafe(srcDir, dstDir);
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
            if (Directory.Exists(srcDir)) MoveDirectorySafe(srcDir, dstDir);
            progress?.Report($"[UE ~mods] {(enable ? "已启用" : "已禁用")}: {modId}");
        }
    }

    private static void DeleteUnrealMod(GameSession session, string modId, bool isEnabled, IProgress<string>? progress)
    {
        var root = isEnabled ? session.PrimaryModsDir : session.DisabledRootDir;
        if (modId.StartsWith("__ue4ss__:", StringComparison.Ordinal) && session.UnrealWin64Dir is not null)
        {
            var name = modId["__ue4ss__:".Length..];
            var targetDir = isEnabled
                ? Path.Combine(session.UnrealWin64Dir, "ue4ss", "Mods", name)
                : Path.Combine(session.DisabledRootDir, "_ue4ss", name);
            if (Directory.Exists(targetDir))
                FileOperations.DeleteDirectory(targetDir, sendToRecycleBin: true);
            progress?.Report($"[已删除] {name} (UE4SS) 已移入系统回收站。");
        }
        else if (modId.StartsWith("__loose__:", StringComparison.Ordinal))
        {
            var stem = modId["__loose__:".Length..];
            foreach (var ext in UePakGroupExts)
            {
                var f = Path.Combine(root, stem + ext);
                if (File.Exists(f))
                    FileOperations.DeleteFile(f, sendToRecycleBin: true);
            }
            progress?.Report($"[已删除] {stem} 已移入系统回收站。");
        }
        else
        {
            var d = Path.Combine(root, modId);
            if (Directory.Exists(d))
                FileOperations.DeleteDirectory(d, sendToRecycleBin: true);
            progress?.Report($"[已删除] {modId} 已移入系统回收站。");
        }
    }

    private static (GameSession UpdatedSession, string ModId, string Title) InstallUnrealMod(
        GameSession session, string target, bool force, IProgress<string>? progress)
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
                var modFolder = Path.Combine(session.PrimaryModsDir, SanitizeFileName(stem));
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

            // 检测是否为 UE4SS 框架或 Lua/DLL Mod
            bool looksLikeUe4ss = File.Exists(Path.Combine(root, "dwmapi.dll")) ||
                                  Directory.Exists(Path.Combine(root, "ue4ss")) ||
                                  Directory.GetFiles(root, "dwmapi.dll", SearchOption.AllDirectories).Any();
            ValidatePackageSafety(full, isDir, force, allowDll: looksLikeUe4ss, progress);

            if (looksLikeUe4ss && session.UnrealWin64Dir is not null)
            {
                var ue4ssSub = Directory.GetDirectories(root, "ue4ss", SearchOption.AllDirectories).FirstOrDefault();
                var srcWin64 = ue4ssSub is not null ? Path.GetDirectoryName(ue4ssSub)! : root;
                MergeCopyDirectory(srcWin64, session.UnrealWin64Dir, skipExistingFiles: false);
                progress?.Report($"[UE4SS] 已部署到 {session.UnrealWin64Dir}");
                var updated = GameSession.TryResolve(session.GameRootDir) ?? session;
                return (updated, "UE4SS", "UE4SS");
            }

            // 查找包内所有 .pak / .utoc / .ucas
            var pakFiles = Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                .Where(f => UePakGroupExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();

            if (pakFiles.Count == 0)
                throw new InvalidDataException("压缩包内未找到任何 .pak / .utoc / .ucas 文件。");

            var modName = SanitizeFileName(Path.GetFileNameWithoutExtension(full));
            if (isDir) modName = SanitizeFileName(Path.GetFileName(full));
            var dstDir = Path.Combine(session.PrimaryModsDir, modName);
            Directory.CreateDirectory(dstDir);
            foreach (var pf in pakFiles)
                File.Copy(pf, Path.Combine(dstDir, Path.GetFileName(pf)), true);

            progress?.Report($"[UE ~mods 安装] {modName} ({pakFiles.Count} 个文件) -> ~mods\\{modName}");
            return (session, modName, modName);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static List<InstalledModInfo> GetTerrariaMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        if (!Directory.Exists(session.PrimaryModsDir)) return list;

        var enabledSet = ReadTerrariaEnabledSet(session.PrimaryModsDir);
        var sourceMap = LoadTmodSourceMap();

        foreach (var file in Directory.GetFiles(session.PrimaryModsDir, "*.tmod"))
        {
            var modName = Path.GetFileNameWithoutExtension(file);
            var fi = new FileInfo(file);
            var mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
            var tmlVer = TryReadTmodHeaderVersion(file);
            var mappedId = sourceMap.TryGetValue(modName, out var wsId) ? wsId : modName;

            list.Add(new InstalledModInfo(
                mappedId, modName, fi.Name, fi.Length, fi.Length, mtime, mtime, mtime,
                true, true, true, true, file, session.SecondaryModsDir ?? "",
                null, new LocalModExtras("", "", 1, ""),
                IsEnabled: enabledSet.Contains(modName),
                SourceOverride: sourceMap.ContainsKey(modName) ? "Workshop" : "tModLoader",
                CompatOverride: tmlVer is not null ? $"tML {tmlVer}" : "tModLoader"));
        }
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<InstalledModInfo> GetGoldbergMods(GameSession session)
    {
        var paths = session.WorkshopPaths!;
        var result = new List<InstalledModInfo>();
        JsonObject? modsJson = null;
        if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
            ModsJsonManager.TryValidate(paths.ModsJsonPath, out modsJson, out _);

        var wsIds = Directory.Exists(paths.WorkshopContentDir) ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>() : Enumerable.Empty<string>();
        var emuIds = paths.SteamSettingsDir is not null && Directory.Exists(paths.EmuModsDir) ? Directory.GetDirectories(paths.EmuModsDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>() : Enumerable.Empty<string>();

        var allIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (modsJson is not null) foreach (var kv in modsJson) allIds.Add(kv.Key);
        foreach (var id in wsIds) allIds.Add(id);
        foreach (var id in emuIds) allIds.Add(id);

        foreach (var id in allIds)
        {
            var wsDir = Path.Combine(paths.WorkshopContentDir, id);
            var emuDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, id) : "";
            bool wsOk = HasFiles(wsDir);
            bool emuOk = !string.IsNullOrEmpty(emuDir) && HasFiles(emuDir);

            var entry = modsJson?[id] as JsonObject;
            var title = entry?["title"]?.ToString() ?? id;
            var primary = entry?["primary_filename"]?.ToString() ?? "";
            long recSize = TryReadLong(entry?["total_files_sizes"]);
            long tAdded = TryReadLong(entry?["time_added"]);
            long tCreated = TryReadLong(entry?["time_created"]);
            long tUpdated = TryReadLong(entry?["time_updated"]);

            var inspectDir = wsOk ? wsDir : (emuOk ? emuDir : null);
            long actualSize = 0;
            ModManifestInfo? manifest = null;
            LocalModExtras? extras = null;

            if (inspectDir is not null)
            {
                (actualSize, var detectedPrimary) = MeasureDirectory(inspectDir);
                if (string.IsNullOrEmpty(primary)) primary = detectedPrimary;
                var primaryFull = !string.IsNullOrEmpty(primary) ? Path.Combine(inspectDir, primary) : "";
                if (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    manifest = ModZipHelper.TryReadManifestFromZip(primaryFull);
                manifest ??= TryReadManifestFromDir(inspectDir);
                extras = ReadLocalModExtras(inspectDir, primaryFull);
            }

            bool primaryExists = !string.IsNullOrEmpty(primary) && ((wsOk && File.Exists(Path.Combine(wsDir, primary))) || (emuOk && File.Exists(Path.Combine(emuDir, primary))));
            result.Add(new InstalledModInfo(id, title, primary, recSize, actualSize, tAdded, tCreated, tUpdated, entry is not null, wsOk, emuOk, primaryExists, wsDir, emuDir, manifest, extras, IsEnabled: true));
        }

        if (Directory.Exists(session.DisabledRootDir))
        {
            var activeIds = result.Select(r => r.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.GetDirectories(session.DisabledRootDir))
            {
                var id = Path.GetFileName(dir);
                if (activeIds.Contains(id)) continue;
                var meta = ReadTrashMeta(dir);
                var wsSub = Path.Combine(dir, "ws");
                var emuSub = Path.Combine(dir, "emu");
                var inspectDir = HasFiles(wsSub) ? wsSub : (HasFiles(emuSub) ? emuSub : null);
                if (inspectDir is null) continue;

                var (actualSize, detectedPrimary) = MeasureDirectory(inspectDir);
                var entry = meta.Entry;
                var title = entry?["title"]?.ToString() ?? meta.Title ?? id;
                var primary = entry?["primary_filename"]?.ToString() ?? detectedPrimary;
                var primaryFull = !string.IsNullOrEmpty(primary) ? Path.Combine(inspectDir, primary) : "";
                ModManifestInfo? manifest = (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    ? ModZipHelper.TryReadManifestFromZip(primaryFull) : null;
                manifest ??= TryReadManifestFromDir(inspectDir);

                result.Add(new InstalledModInfo(id, title, primary, TryReadLong(entry?["total_files_sizes"]), actualSize,
                    TryReadLong(entry?["time_added"]), TryReadLong(entry?["time_created"]), TryReadLong(entry?["time_updated"]),
                    true, HasFiles(wsSub), HasFiles(emuSub), !string.IsNullOrEmpty(primary),
                    wsSub, emuSub, manifest, ReadLocalModExtras(inspectDir, primaryFull), IsEnabled: false));
            }
        }
        return result.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        EnsureGameNotRunning(session, force, progress);
        if (session.BackendKind == GameBackendKind.TerrariaTModLoader) { SetTerrariaModEnabled(session, modId, enable, progress); return; }
        if (session.BackendKind == GameBackendKind.UnrealPaks) { SetUnrealModEnabled(session, modId, enable, progress); return; }

        if (session.BackendKind != GameBackendKind.GoldbergWorkshop)
        {
            Directory.CreateDirectory(session.PrimaryModsDir);
            Directory.CreateDirectory(session.DisabledRootDir);
            var activePath = Path.Combine(session.PrimaryModsDir, modId);
            var disabledPath = Path.Combine(session.DisabledRootDir, modId);
            if (!enable)
            {
                if (Directory.Exists(activePath)) MoveDirectorySafe(activePath, disabledPath);
                else if (File.Exists(activePath)) { if (File.Exists(disabledPath)) File.Delete(disabledPath); File.Move(activePath, disabledPath); }
                if (session.BackendKind == GameBackendKind.BepInExPlugins)
                {
                    foreach (var sub in new[] { "patchers", "monomod" })
                    {
                        var extraActive = Path.Combine(session.GameRootDir, "BepInEx", sub, modId);
                        var extraDis = Path.Combine(session.DisabledRootDir, $"_{sub}", modId);
                        if (Directory.Exists(extraActive)) MoveDirectorySafe(extraActive, extraDis);
                    }
                }
                progress?.Report($"[已禁用] {modId}");
            }
            else
            {
                if (Directory.Exists(disabledPath)) MoveDirectorySafe(disabledPath, activePath);
                else if (File.Exists(disabledPath)) { if (File.Exists(activePath)) File.Delete(activePath); File.Move(disabledPath, activePath); }
                if (session.BackendKind == GameBackendKind.BepInExPlugins)
                {
                    foreach (var sub in new[] { "patchers", "monomod" })
                    {
                        var extraActive = Path.Combine(session.GameRootDir, "BepInEx", sub, modId);
                        var extraDis = Path.Combine(session.DisabledRootDir, $"_{sub}", modId);
                        if (Directory.Exists(extraDis)) MoveDirectorySafe(extraDis, extraActive);
                    }
                }
                progress?.Report($"[已启用] {modId}");
            }
            return;
        }

        var paths = session.WorkshopPaths!;
        var disabledDir = Path.Combine(session.DisabledRootDir, SanitizeFileName(modId));
        if (!enable)
        {
            JsonObject? removedEntry = null;
            if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
                ModsJsonManager.RemoveMod(paths.ModsJsonPath, modId, out removedEntry, paths.BackupsDir);

            var wsDir = Path.Combine(paths.WorkshopContentDir, modId);
            var emuDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;
            bool hasWs = Directory.Exists(wsDir), hasEmu = emuDir is not null && Directory.Exists(emuDir);
            if (!hasWs && !hasEmu) return;

            if (Directory.Exists(disabledDir)) Directory.Delete(disabledDir, true);
            Directory.CreateDirectory(disabledDir);
            if (hasWs) MoveDirectorySafe(wsDir, Path.Combine(disabledDir, "ws"));
            if (hasEmu) MoveDirectorySafe(emuDir!, Path.Combine(disabledDir, "emu"));
            WriteTrashMeta(disabledDir, modId, removedEntry, "disabled");
            PruneOldBackups(paths);
            progress?.Report($"[已禁用] {modId}");
        }
        else
        {
            if (!Directory.Exists(disabledDir)) throw new DirectoryNotFoundException($"找不到已禁用的 Mod: {modId}");
            paths.EnsureDirectories();
            var meta = ReadTrashMeta(disabledDir);
            var wsSrc = Path.Combine(disabledDir, "ws");
            var emuSrc = Path.Combine(disabledDir, "emu");
            var actualSrc = HasFiles(wsSrc) ? wsSrc : (HasFiles(emuSrc) ? emuSrc : null);
            if (actualSrc is null) throw new FileNotFoundException($"禁用目录内无有效文件: {modId}");

            var wsDst = Path.Combine(paths.WorkshopContentDir, modId);
            CopyDirectorySafe(HasFiles(wsSrc) ? wsSrc : actualSrc, wsDst);
            if (paths.SteamSettingsDir is not null)
            {
                var emuDst = Path.Combine(paths.EmuModsDir, modId);
                CopyDirectorySafe(HasFiles(emuSrc) ? emuSrc : actualSrc, emuDst);
                var (size, primary) = MeasureDirectory(wsDst);
                var recPrimary = meta.Entry?["primary_filename"]?.ToString();
                if (!string.IsNullOrWhiteSpace(recPrimary) && File.Exists(Path.Combine(wsDst, recPrimary))) primary = recPrimary;
                ModsJsonManager.UpsertMod(paths.ModsJsonPath, modId, meta.Title ?? modId, primary, size, preservedEntry: meta.Entry, backupDir: paths.BackupsDir);
            }
            Directory.Delete(disabledDir, true);
            PruneOldBackups(paths);
            progress?.Report($"[已启用] {modId}");
        }
    }

    public static void DeleteModToRecycleBin(GameSession session, string modId, bool isEnabled, bool force, IProgress<string>? progress = null)
    {
        EnsureGameNotRunning(session, force, progress);

        if (session.BackendKind == GameBackendKind.UnrealPaks)
        {
            DeleteUnrealMod(session, modId, isEnabled, progress);
            return;
        }
        if (session.BackendKind == GameBackendKind.TerrariaTModLoader)
        {
            var sourceMap = LoadTmodSourceMap();
            var modName = sourceMap.FirstOrDefault(kv => kv.Value.Equals(modId, StringComparison.OrdinalIgnoreCase)).Key ?? modId;
            SetTerrariaModEnabled(session, modName, false, progress);
            var tmodPath = Path.Combine(session.PrimaryModsDir, modName + ".tmod");
            if (File.Exists(tmodPath))
                FileOperations.DeleteFile(tmodPath, sendToRecycleBin: true);
            progress?.Report($"[已删除] {modName}.tmod 已移入系统回收站。");
            return;
        }

        if (session.BackendKind != GameBackendKind.GoldbergWorkshop)
        {
            var p = isEnabled ? Path.Combine(session.PrimaryModsDir, modId) : Path.Combine(session.DisabledRootDir, modId);
            if (Directory.Exists(p)) FileOperations.DeleteDirectory(p, sendToRecycleBin: true);
            else if (File.Exists(p)) FileOperations.DeleteFile(p, sendToRecycleBin: true);
            if (session.BackendKind == GameBackendKind.BepInExPlugins)
            {
                foreach (var sub in new[] { "patchers", "monomod" })
                {
                    var extra = isEnabled ? Path.Combine(session.GameRootDir, "BepInEx", sub, modId) : Path.Combine(session.DisabledRootDir, $"_{sub}", modId);
                    if (Directory.Exists(extra)) FileOperations.DeleteDirectory(extra, sendToRecycleBin: true);
                }
            }
            progress?.Report($"[已删除] {modId} 已移入系统回收站。");
            return;
        }

        var paths = session.WorkshopPaths!;
        if (isEnabled)
        {
            if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
                ModsJsonManager.RemoveMod(paths.ModsJsonPath, modId, out _, paths.BackupsDir);
            var wsDir = Path.Combine(paths.WorkshopContentDir, modId);
            var emuDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;
            if (Directory.Exists(wsDir)) FileOperations.DeleteDirectory(wsDir, sendToRecycleBin: true);
            if (emuDir is not null && Directory.Exists(emuDir)) FileOperations.DeleteDirectory(emuDir, sendToRecycleBin: true);
        }
        else
        {
            var disabledDir = Path.Combine(session.DisabledRootDir, SanitizeFileName(modId));
            if (Directory.Exists(disabledDir)) FileOperations.DeleteDirectory(disabledDir, sendToRecycleBin: true);
        }
        PruneOldBackups(paths);
        progress?.Report($"[已删除] {modId} 已移入系统回收站。");
    }

    public static async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, bool offline, bool force, string? explicitId, string? overrideAppId,
        IProgress<string>? progress, CancellationToken ct = default)
    {
        EnsureGameNotRunning(session, force, progress);

        if (session.BackendKind == GameBackendKind.TerrariaTModLoader)
            return await InstallTerrariaAsync(session, target, offline, force, progress, ct);

        if (session.BackendKind == GameBackendKind.BepInExPlugins)
            return await InstallBepInExAsync(session, target, force, progress, ct);

        if (session.BackendKind == GameBackendKind.UnrealPaks)
            return await Task.Run(() => InstallUnrealMod(session, target, force, progress), ct);

        if (session.BackendKind != GameBackendKind.GoldbergWorkshop)
        {
            var localTitle = await Task.Run(() => InstallIntoFolderBackend(session, target, force, progress), ct);
            return (session, localTitle, localTitle);
        }

        var paths = session.WorkshopPaths!;
        string modId, sourcePath;
        bool isDir, isTemp = false;
        RichWorkshopMetadata? meta = null;

        if (WorkshopDownloader.TryExtractWorkshopId(target, out var workshopId))
        {
            modId = string.IsNullOrWhiteSpace(explicitId) ? workshopId : explicitId;
            var appIdToUse = !string.IsNullOrWhiteSpace(overrideAppId) ? overrideAppId : paths.AppId;

            if (offline)
            {
                if (appIdToUse == "0") throw new InvalidOperationException("离线模式无法确定 AppID。");
                var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId) ?? throw new FileNotFoundException($"本地缓存未找到: {workshopId}");
                (sourcePath, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(cached);
            }
            else
            {
                meta = await WorkshopApiExtensions.FetchRichSingleAsync(workshopId, ct);
                appIdToUse = appIdToUse != "0" ? appIdToUse : meta?.ConsumerAppId ?? throw new InvalidOperationException("无法确定 AppID。");
                if (paths.AppId == "0") paths = GamePaths.TryResolveFromAnyPath(paths.GameRootDir, appIdToUse) ?? paths;
                paths.EnsureDirectories();
                try { (sourcePath, isDir, isTemp) = await WorkshopApiExtensions.DownloadModQuietAsync(appIdToUse, workshopId, meta, progress, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId);
                    if (cached is null) throw;
                    (sourcePath, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(cached);
                    isTemp = false;
                }
            }
            paths.EnsureDirectories();
        }
        else
        {
            paths.EnsureDirectories();
            sourcePath = Path.GetFullPath(target);
            isDir = Directory.Exists(sourcePath);
            if (!isDir && !File.Exists(sourcePath)) throw new FileNotFoundException($"找不到路径: {sourcePath}");
            modId = string.IsNullOrWhiteSpace(explicitId) ? ModZipHelper.GenerateDeterministicLocalId(Path.GetFileName(sourcePath)) : explicitId;
        }

        try
        {
            var wsDestDir = Path.Combine(paths.WorkshopContentDir, modId);
            var emuDestDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;
            long totalSize;
            string primaryFilename;
            string title = meta?.Title ?? Path.GetFileNameWithoutExtension(sourcePath);

            if (paths.AppId == AppConstants.BrotatoAppId)
            {
                ValidatePackageSafety(sourcePath, isDir, force, allowDll: false, progress);
                var (preparedZip, manifest, isPreparedTemp) = ModZipHelper.PrepareZip(sourcePath);
                try
                {
                    var zipName = manifest is not null ? $"{SanitizeFileName(manifest.FullId)}.zip" : $"{modId}.zip";
                    CopySingleFileSafe(preparedZip, wsDestDir, zipName);
                    if (emuDestDir is not null) CopySingleFileSafe(preparedZip, emuDestDir, zipName);
                    totalSize = new FileInfo(preparedZip).Length;
                    primaryFilename = zipName;
                    title = meta?.Title ?? manifest?.FullId ?? Path.GetFileNameWithoutExtension(zipName);
                }
                finally { if (isPreparedTemp && File.Exists(preparedZip)) File.Delete(preparedZip); }
            }
            else if (isDir)
            {
                CopyDirectorySafe(sourcePath, wsDestDir);
                if (emuDestDir is not null) CopyDirectorySafe(sourcePath, emuDestDir);
                (totalSize, primaryFilename) = MeasureDirectory(wsDestDir);
            }
            else
            {
                var fileName = Path.GetFileName(sourcePath);
                CopySingleFileSafe(sourcePath, wsDestDir, fileName);
                if (emuDestDir is not null) CopySingleFileSafe(sourcePath, emuDestDir, fileName);
                totalSize = new FileInfo(sourcePath).Length;
                primaryFilename = fileName;
            }

            if (paths.SteamSettingsDir is not null)
                ModsJsonManager.UpsertMod(paths.ModsJsonPath, modId, title, primaryFilename, totalSize, meta?.TimeCreated, meta?.TimeUpdated, backupDir: paths.BackupsDir);

            PruneOldBackups(paths);
            progress?.Report($"[成功] 已安装: {title} ({modId})");
            return (GameSession.TryResolve(paths.GameRootDir) ?? session, modId, title);
        }
        finally
        {
            if (isTemp)
            {
                var dir = Directory.Exists(sourcePath) ? sourcePath : Path.GetDirectoryName(sourcePath);
                if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }
    }

    public static async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallBepInExAsync(
        GameSession session, string target, bool force, IProgress<string>? progress, CancellationToken ct = default)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var title = await InstallBepInExCoreAsync(session, target, force, visited, progress, ct);
        var updated = GameSession.TryResolve(session.GameRootDir) ?? session;
        return (updated, title, title);
    }

    private static async Task<string> InstallBepInExCoreAsync(
        GameSession session, string target, bool force, HashSet<string> visited, IProgress<string>? progress, CancellationToken ct)
    {
        if (ThunderstoreService.TryParsePackageTarget(target, out var ns, out var name))
        {
            var pkgKey = $"{ns}-{name}";
            if (!visited.Add(pkgKey)) return pkgKey;

            bool isBepPack = name.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase);
            if (isBepPack && GameSession.IsBepInExInstalled(session.GameRootDir))
            {
                progress?.Report($"[跳过] {pkgKey} 已安装。");
                return pkgKey;
            }
            if (!isBepPack && visited.Count > 1 && Directory.Exists(Path.Combine(session.PrimaryModsDir, pkgKey)))
                return pkgKey;

            progress?.Report($"[Thunderstore] 获取 {ns}/{name}...");
            var pkg = await ThunderstoreService.FetchPackageAsync(ns, name, ct)
                ?? throw new InvalidOperationException($"Thunderstore 未找到包: {ns}/{name}");

            foreach (var dep in pkg.Dependencies)
            {
                if (ThunderstoreService.TryParsePackageTarget(dep, out var dNs, out var dName))
                {
                    if (dName.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase) && GameSession.IsBepInExInstalled(session.GameRootDir))
                        continue;
                    var depKey = $"{dNs}-{dName}";
                    if (!Directory.Exists(Path.Combine(session.PrimaryModsDir, depKey)) && !visited.Contains(depKey))
                        await InstallBepInExCoreAsync(session, $"{dNs}/{dName}", force, visited, progress, ct);
                }
            }

            var tempZip = Path.Combine(Path.GetTempPath(), $"ts_{ns}_{name}_{Guid.NewGuid():N}.zip");
            try
            {
                progress?.Report($"[下载] {pkg.FullName} v{pkg.Version}...");
                await ThunderstoreService.DownloadFileAsync(pkg.DownloadUrl, tempZip, ct);
                return InstallThunderstoreZipOrDir(session, tempZip, isDir: false, force, overrideFolderName: pkgKey, pkg.PackageUrl, progress);
            }
            finally { if (File.Exists(tempZip)) File.Delete(tempZip); }
        }

        var full = Path.GetFullPath(target.Trim().Trim('"'));
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full)) throw new FileNotFoundException($"找不到路径: {full}");
        return InstallThunderstoreZipOrDir(session, full, isDir, force, overrideFolderName: null, fallbackUrl: null, progress);
    }

    private static string InstallThunderstoreZipOrDir(
        GameSession session, string sourcePath, bool isDir, bool force, string? overrideFolderName, string? fallbackUrl, IProgress<string>? progress)
    {
        ValidatePackageSafety(sourcePath, isDir, force, allowDll: true, progress);
        var stage = Path.Combine(Path.GetTempPath(), $"ts_stage_{Guid.NewGuid():N}");
        try
        {
            string root;
            if (isDir) root = sourcePath;
            else if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(stage);
                ZipFile.ExtractToDirectory(sourcePath, stage, true);
                root = stage;
            }
            else if (sourcePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(session.PrimaryModsDir);
                var name = Path.GetFileName(sourcePath);
                File.Copy(sourcePath, Path.Combine(session.PrimaryModsDir, name), true);
                progress?.Report($"[BepInEx DLL] {name}");
                return Path.GetFileNameWithoutExtension(name);
            }
            else throw new InvalidOperationException("请提供 Thunderstore .zip 压缩包、.dll 或文件夹。");

            var bepPackSub = Path.Combine(root, "BepInExPack");
            var bepRootCandidate = Directory.Exists(bepPackSub) ? bepPackSub : root;
            if (File.Exists(Path.Combine(bepRootCandidate, "winhttp.dll")) && Directory.Exists(Path.Combine(bepRootCandidate, "BepInEx")))
            {
                foreach (var f in Directory.GetFiles(bepRootCandidate))
                    File.Copy(f, Path.Combine(session.GameRootDir, Path.GetFileName(f)), true);
                foreach (var d in Directory.GetDirectories(bepRootCandidate))
                    MergeCopyDirectory(d, Path.Combine(session.GameRootDir, Path.GetFileName(d)), skipExistingFiles: false);
                progress?.Report("[BepInExPack] 已安装到游戏根目录！");
                return "BepInExPack";
            }

            var manPath = Path.Combine(root, "manifest.json");
            JsonObject? man = File.Exists(manPath) ? JsonNode.Parse(File.ReadAllText(manPath, Encoding.UTF8))?.AsObject() : null;
            var modName = man?["name"]?.ToString();
            var folderName = SanitizeFileName(overrideFolderName ?? modName ?? Path.GetFileNameWithoutExtension(sourcePath));

            var bepDir = Path.Combine(session.GameRootDir, "BepInEx");
            Directory.CreateDirectory(session.PrimaryModsDir);
            var innerBep = Directory.Exists(Path.Combine(root, "BepInEx")) ? Path.Combine(root, "BepInEx") : root;
            bool hasTypedFolders = false;

            foreach (var sub in new[] { "plugins", "patchers", "monomod" })
            {
                var srcSub = Path.Combine(innerBep, sub);
                if (!Directory.Exists(srcSub)) continue;
                hasTypedFolders = true;
                CopyDirectorySafe(srcSub, Path.Combine(bepDir, sub, folderName));
            }
            if (Directory.Exists(Path.Combine(innerBep, "core")))
            {
                hasTypedFolders = true;
                MergeCopyDirectory(Path.Combine(innerBep, "core"), Path.Combine(bepDir, "core"), skipExistingFiles: false);
            }
            if (Directory.Exists(Path.Combine(innerBep, "config")))
            {
                hasTypedFolders = true;
                MergeCopyDirectory(Path.Combine(innerBep, "config"), Path.Combine(bepDir, "config"), skipExistingFiles: true);
            }

            var pluginTarget = Path.Combine(session.PrimaryModsDir, folderName);
            if (!hasTypedFolders) CopyDirectorySafe(root, pluginTarget);
            else
            {
                Directory.CreateDirectory(pluginTarget);
                foreach (var metaFile in new[] { "manifest.json", "icon.png", "README.md" })
                {
                    var mf = Path.Combine(root, metaFile);
                    if (File.Exists(mf)) File.Copy(mf, Path.Combine(pluginTarget, metaFile), true);
                }
            }

            if (man is not null && !string.IsNullOrWhiteSpace(fallbackUrl) && string.IsNullOrWhiteSpace(man["website_url"]?.ToString()))
            {
                man["website_url"] = fallbackUrl;
                File.WriteAllText(Path.Combine(pluginTarget, "manifest.json"), man.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }

            progress?.Report($"[Thunderstore 安装] {modName ?? folderName} -> BepInEx\\plugins\\{folderName}");
            return modName ?? folderName;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static void MergeCopyDirectory(string srcDir, string dstDir, bool skipExistingFiles)
        => FileOps.MergeCopyDirectory(srcDir, dstDir, skipExistingFiles);

    private static string InstallIntoFolderBackend(GameSession session, string target, bool force, IProgress<string>? progress)
    {
        var full = Path.GetFullPath(target.Trim().Trim('"'));
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full)) throw new FileNotFoundException($"找不到路径: {full}");

        ValidatePackageSafety(full, isDir, force, allowDll: true, progress);
        Directory.CreateDirectory(session.PrimaryModsDir);

        if (session.BackendKind == GameBackendKind.SmapiMods)
        {
            var stage = Path.Combine(Path.GetTempPath(), $"smapi_stage_{Guid.NewGuid():N}");
            try
            {
                string inspectRoot;
                if (isDir) inspectRoot = full;
                else if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { Directory.CreateDirectory(stage); ZipFile.ExtractToDirectory(full, stage, true); inspectRoot = stage; }
                else throw new InvalidOperationException("星露谷 SMAPI Mod 请提供 .zip 压缩包或解压后的文件夹。");

                var manifestDirs = Directory.GetFiles(inspectRoot, "manifest.json", SearchOption.AllDirectories)
                    .Where(f => !f.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetDirectoryName)
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var modRoots = manifestDirs
                    .Where(d => !manifestDirs.Any(o => !o.Equals(d, StringComparison.OrdinalIgnoreCase) && d.StartsWith(o.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (modRoots.Count == 0) throw new InvalidDataException("包内未找到 SMAPI 的 manifest.json。");

                var names = new List<string>();
                foreach (var modSrc in modRoots)
                {
                    var smapi = TryReadSmapiManifest(modSrc);
                    var folderName = Path.GetFileName(modSrc);
                    if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith("smapi_stage_", StringComparison.OrdinalIgnoreCase))
                        folderName = SanitizeFileName(smapi?.Name ?? Path.GetFileNameWithoutExtension(full));
                    CopyDirectorySafe(modSrc, Path.Combine(session.PrimaryModsDir, folderName));
                    names.Add(smapi?.Name ?? folderName);
                    progress?.Report($"[SMAPI 安装] {smapi?.Name ?? folderName} -> Mods\\{folderName}");
                }
                return names.Count == 1 ? names[0] : $"{names[0]} 等 {names.Count} 个 Mod";
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
        else
        {
            if (isDir) { var n = Path.GetFileName(full); CopyDirectorySafe(full, Path.Combine(session.PrimaryModsDir, n)); return n; }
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
                    CopyDirectorySafe(src, Path.Combine(session.PrimaryModsDir, folderName));
                    return folderName;
                }
                finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            }
            var fileName = Path.GetFileName(full);
            File.Copy(full, Path.Combine(session.PrimaryModsDir, fileName), true);
            return Path.GetFileNameWithoutExtension(fileName);
        }
    }

    private static async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallTerrariaAsync(
        GameSession session, string target, bool offline, bool force, IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(session.PrimaryModsDir);
        string? workshopId = null;
        string sourcePath;
        bool isTemp = false;
        RichWorkshopMetadata? meta = null;

        if (WorkshopDownloader.TryExtractWorkshopId(target, out var wsId))
        {
            workshopId = wsId;
            if (offline)
                sourcePath = WorkshopDownloader.FindCachedSteamCmdFolder("1281930", wsId) ?? throw new FileNotFoundException($"本地缓存未找到: {wsId}");
            else
            {
                meta = await WorkshopApiExtensions.FetchRichSingleAsync(wsId, ct);
                (sourcePath, _, isTemp) = await WorkshopApiExtensions.DownloadModQuietAsync("1281930", wsId, meta, progress, ct);
            }
        }
        else
        {
            sourcePath = Path.GetFullPath(target.Trim().Trim('"'));
            if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath)) throw new FileNotFoundException($"找不到路径: {sourcePath}");
        }

        try
        {
            ValidatePackageSafety(sourcePath, Directory.Exists(sourcePath), force, allowDll: true, progress);
            var candidates = new List<string>();
            var tempExtract = Path.Combine(Path.GetTempPath(), $"tmod_ext_{Guid.NewGuid():N}");
            try
            {
                if (File.Exists(sourcePath) && sourcePath.EndsWith(".tmod", StringComparison.OrdinalIgnoreCase)) candidates.Add(sourcePath);
                else if (File.Exists(sourcePath) && sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { ZipFile.ExtractToDirectory(sourcePath, tempExtract, true); candidates.AddRange(Directory.GetFiles(tempExtract, "*.tmod", SearchOption.AllDirectories)); }
                else if (Directory.Exists(sourcePath)) candidates.AddRange(Directory.GetFiles(sourcePath, "*.tmod", SearchOption.AllDirectories));

                if (candidates.Count == 0) throw new InvalidDataException("未找到 .tmod 文件。");

                var newest = candidates.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(f => Path.GetDirectoryName(f)).ThenByDescending(File.GetLastWriteTimeUtc).First()).ToList();

                var enabledSet = ReadTerrariaEnabledSet(session.PrimaryModsDir);
                var names = new List<string>();
                foreach (var tmod in newest)
                {
                    var name = Path.GetFileNameWithoutExtension(tmod);
                    File.Copy(tmod, Path.Combine(session.PrimaryModsDir, Path.GetFileName(tmod)), true);
                    enabledSet.Add(name);
                    names.Add(name);
                    if (workshopId is not null) SaveTmodSourceMapping(name, workshopId);
                    progress?.Report($"[tModLoader] 已安装 {name}.tmod");
                }
                WriteTerrariaEnabledSet(session.PrimaryModsDir, enabledSet);
                return (session, workshopId ?? names[0], meta?.Title ?? string.Join(", ", names));
            }
            finally { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); }
        }
        finally
        {
            if (isTemp) { var d = Directory.Exists(sourcePath) ? sourcePath : Path.GetDirectoryName(sourcePath); if (d is not null && Directory.Exists(d)) Directory.Delete(d, true); }
        }
    }

    public static (int Changed, int Skipped) FixCompatibility(
        GameSession session, IEnumerable<string> modIds, string gameVer, string? mlVer, bool force, IProgress<string>? progress = null)
    {
        if (session.BackendKind != GameBackendKind.GoldbergWorkshop || session.WorkshopPaths is null) return (0, modIds.Count());
        var paths = session.WorkshopPaths;
        EnsureGameNotRunning(session, force, progress);
        var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        int changed = 0, skipped = 0;

        foreach (var id in modIds)
        {
            var wsDir = Path.Combine(paths.WorkshopContentDir, id);
            if (!Directory.Exists(wsDir)) continue;
            foreach (var zip in Directory.GetFiles(wsDir, "*.zip"))
            {
                var compatBakDir = Path.Combine(paths.BackupsDir, "compat", ts, id);
                try
                {
                    if (ModZipHelper.PatchManifestCompatibility(zip, gameVer, mlVer, force, compatBakDir) > 0)
                    {
                        if (paths.SteamSettingsDir is not null)
                        {
                            var emuDir = Path.Combine(paths.EmuModsDir, id);
                            if (Directory.Exists(emuDir)) File.Copy(zip, Path.Combine(emuDir, Path.GetFileName(zip)), true);
                        }
                        changed++;
                    }
                    else skipped++;
                }
                catch { }
            }
        }
        return (changed, skipped);
    }

    public static DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        var items = new List<DiagnosticItem>();
        int issues = 0, fixedCount = 0;
        if (session.BackendKind != GameBackendKind.GoldbergWorkshop || session.WorkshopPaths is null)
            return new DiagnosticReport(0, 0, items);

        if (doFix) EnsureGameNotRunning(session, force, progress);
        var paths = session.WorkshopPaths;

        if (paths.SteamSettingsDir is not null)
        {
            if (!ModsJsonManager.TryValidate(paths.ModsJsonPath, out var parsed, out _) || parsed is null)
            {
                issues++;
                if (doFix && ModsJsonManager.RestoreBackup(paths.ModsJsonPath, paths.BackupsDir, false) is not null) { fixedCount++; parsed = ModsJsonManager.Load(paths.ModsJsonPath); }
                else parsed = new JsonObject();
            }

            var wsIds = Directory.Exists(paths.WorkshopContentDir) ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var emuIds = Directory.Exists(paths.EmuModsDir) ? Directory.GetDirectories(paths.EmuModsDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in parsed.Select(kv => kv.Key)) allIds.Add(k);
            foreach (var k in wsIds) allIds.Add(k);
            foreach (var k in emuIds) allIds.Add(k);

            bool dirty = false;
            foreach (var id in allIds)
            {
                var wsDir = Path.Combine(paths.WorkshopContentDir, id);
                var emuDir = Path.Combine(paths.EmuModsDir, id);
                bool wsOk = HasFiles(wsDir), emuOk = HasFiles(emuDir), inJson = parsed.ContainsKey(id);
                if (!wsOk && !emuOk) { issues++; if (doFix && inJson) { parsed.Remove(id); dirty = true; fixedCount++; } continue; }
                if (wsOk && !emuOk) { issues++; if (doFix) { CopyDirectorySafe(wsDir, emuDir); emuOk = true; fixedCount++; } }
                else if (!wsOk && emuOk) { issues++; if (doFix) { CopyDirectorySafe(emuDir, wsDir); wsOk = true; fixedCount++; } }
                var (size, primary) = MeasureDirectory(wsOk ? wsDir : emuDir);
                if (!inJson)
                {
                    issues++;
                    if (doFix) { var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); parsed[id] = new JsonObject { ["title"] = id, ["primary_filename"] = primary, ["total_files_sizes"] = size, ["time_added"] = now, ["time_created"] = now, ["time_updated"] = now }; dirty = true; fixedCount++; }
                }
            }
            if (dirty) ModsJsonManager.Save(paths.ModsJsonPath, parsed, paths.BackupsDir);
        }
        if (session.IsBrotato && doFix) fixedCount += ArchiveBrotatoGodotLogs();
        if (doFix) PruneOldBackups(paths);
        return new DiagnosticReport(issues, fixedCount, items);
    }

    public static void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
    {
        if (session.LauncherExePath is null || !File.Exists(session.LauncherExePath)) throw new FileNotFoundException("未找到游戏启动程序。");
        if (session.IsBrotato && !keepLogs) ArchiveBrotatoGodotLogs();
        progress?.Report($"正在启动: {session.LauncherExePath}");
        Process.Start(new ProcessStartInfo { FileName = session.LauncherExePath, WorkingDirectory = Path.GetDirectoryName(session.LauncherExePath)!, UseShellExecute = true });
    }

    public static int ArchiveBrotatoGodotLogs() => FileOps.ArchiveBrotatoGodotLogs();

    public static void PruneOldBackups(GamePaths paths, int keepCount = 10) => FileOps.PruneOldBackups(paths, keepCount);

    public static List<string> GetLegacyTrashDirs(GameSession session)
        => session.WorkshopPaths is { } p && Directory.Exists(p.TrashDir) ? Directory.GetDirectories(p.TrashDir).ToList() : new List<string>();

    public static (int Migrated, int Cleaned) HandleLegacyTrash(GameSession session, bool migrateToDisabled)
    {
        if (session.WorkshopPaths is not { } paths) return (0, 0);
        int migrated = 0, cleaned = 0;
        var dirs = GetLegacyTrashDirs(session);
        if (dirs.Count == 0) return (0, 0);
        if (migrateToDisabled)
        {
            Directory.CreateDirectory(session.DisabledRootDir);
            var activeIds = GetInstalledMods(session).Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs.OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                var meta = ReadTrashMeta(dir);
                bool isOverwrite = string.Equals(meta.Reason, "pre_overwrite", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(dir).EndsWith("_pre_overwrite", StringComparison.OrdinalIgnoreCase);
                if (!isOverwrite && !string.IsNullOrWhiteSpace(meta.ModId) && !activeIds.Contains(meta.ModId))
                {
                    var dst = Path.Combine(session.DisabledRootDir, SanitizeFileName(meta.ModId));
                    if (!Directory.Exists(dst)) { MoveDirectorySafe(dir, dst); activeIds.Add(meta.ModId); migrated++; continue; }
                }
                FileOperations.DeleteDirectory(dir, sendToRecycleBin: true);
                cleaned++;
            }
        }
        else { FileOperations.DeleteDirectory(paths.TrashDir, sendToRecycleBin: true); cleaned = dirs.Count; }
        return (migrated, cleaned);
    }

    private static string TmodSourcesPath => Path.Combine(AppConstants.AppDataDir, "tmod_sources.json");
    private static Dictionary<string, string> LoadTmodSourceMap()
    {
        try { if (File.Exists(TmodSourcesPath)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(TmodSourcesPath)) ?? new(StringComparer.OrdinalIgnoreCase); } catch { }
        return new(StringComparer.OrdinalIgnoreCase);
    }
    private static void SaveTmodSourceMapping(string modName, string workshopId)
    {
        try { Directory.CreateDirectory(AppConstants.AppDataDir); var map = LoadTmodSourceMap(); map[modName] = workshopId; File.WriteAllText(TmodSourcesPath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false)); } catch { }
    }
    private static string? TryReadTmodHeaderVersion(string tmodPath)
    {
        try { using var fs = File.OpenRead(tmodPath); using var br = new BinaryReader(fs, Encoding.UTF8); var m = br.ReadBytes(4); if (m.Length == 4 && m[0] == 'T' && m[1] == 'M' && m[2] == 'O' && m[3] == 'D') return br.ReadString(); } catch { }
        return null;
    }
    private static HashSet<string> ReadTerrariaEnabledSet(string modsDir)
    {
        var path = Path.Combine(modsDir, "enabled.json");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return set;
        try { if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is JsonArray arr) foreach (var item in arr) if (item?.ToString() is { Length: > 0 } s) set.Add(s); } catch { }
        return set;
    }
    private static void WriteTerrariaEnabledSet(string modsDir, IEnumerable<string> names)
    {
        Directory.CreateDirectory(modsDir);
        var arr = new JsonArray();
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) arr.Add(n);
        File.WriteAllText(Path.Combine(modsDir, "enabled.json"), arr.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }
    private static void SetTerrariaModEnabled(GameSession session, string modIdOrName, bool enable, IProgress<string>? progress)
    {
        var sourceMap = LoadTmodSourceMap();
        var modName = sourceMap.FirstOrDefault(kv => kv.Value.Equals(modIdOrName, StringComparison.OrdinalIgnoreCase)).Key ?? modIdOrName;
        var set = ReadTerrariaEnabledSet(session.PrimaryModsDir);
        if (enable) set.Add(modName); else set.Remove(modName);
        WriteTerrariaEnabledSet(session.PrimaryModsDir, set);
        progress?.Report($"[tModLoader] {(enable ? "已启用" : "已禁用")}: {modName}");
    }

    private sealed record SmapiManifest(string Name, string Author, string Version, string Description, string UniqueId, string MinimumApiVersion, string HomepageUrl, List<string> RequiredDeps, bool IsContentPack);
    private static SmapiManifest? TryReadSmapiManifest(string dir)
    {
        var path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) return null;
        try
        {
            var doc = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject();
            if (doc is null) return null;
            string ver = doc["Version"] is JsonObject vo ? $"{vo["MajorVersion"]}.{vo["MinorVersion"]}.{vo["PatchVersion"]}" : (doc["Version"]?.ToString() ?? "1.0.0");
            var reqDeps = new List<string>();
            if (doc["ContentPackFor"]?["UniqueID"]?.ToString() is { } cpId && !string.IsNullOrWhiteSpace(cpId)) reqDeps.Add(cpId);
            if (doc["Dependencies"] is JsonArray deps) foreach (var d in deps) { if (d?["IsRequired"]?.GetValue<bool>() == false) continue; var uid = d?["UniqueID"]?.ToString(); if (!string.IsNullOrWhiteSpace(uid)) reqDeps.Add(uid); }
            string homepage = "";
            if (doc["UpdateKeys"] is JsonArray keys)
            {
                foreach (var k in keys)
                {
                    var s = k?.ToString() ?? "";
                    if (s.StartsWith("Nexus:", StringComparison.OrdinalIgnoreCase) && Regex.Match(s, @"(\d+)").Groups[1].Value is { Length: > 0 } nid) { homepage = $"https://www.nexusmods.com/stardewvalley/mods/{nid}"; break; }
                    if (s.StartsWith("GitHub:", StringComparison.OrdinalIgnoreCase)) { homepage = $"https://github.com/{s[7..].Trim()}"; break; }
                    if (s.StartsWith("ModDrop:", StringComparison.OrdinalIgnoreCase) && Regex.Match(s, @"(\d+)").Groups[1].Value is { Length: > 0 } mid) { homepage = $"https://www.moddrop.com/stardew-valley/mods/{mid}"; break; }
                }
            }
            return new SmapiManifest(doc["Name"]?.ToString() ?? Path.GetFileName(dir), doc["Author"]?.ToString() ?? "Unknown", ver, doc["Description"]?.ToString() ?? "",
                doc["UniqueID"]?.ToString() ?? Path.GetFileName(dir), doc["MinimumApiVersion"]?.ToString() ?? "", homepage, reqDeps.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), doc["ContentPackFor"] is not null);
        }
        catch { return null; }
    }

    private static void ValidatePackageSafety(string sourcePath, bool isDir, bool force, bool allowDll, IProgress<string>? progress)
    {
        var settings = UiSettings.Load();
        if (!settings.EnablePackageSafetyScan || settings.BlockedExtensions.Count == 0) return;
        var blocked = new HashSet<string>(settings.BlockedExtensions.Select(e => e.StartsWith('.') ? e : "." + e), StringComparer.OrdinalIgnoreCase);
        if (allowDll) blocked.Remove(".dll");
        if (blocked.Count == 0) return;
        var hits = new List<string>();
        try
        {
            if (isDir) hits.AddRange(Directory.GetFiles(sourcePath, "*", SearchOption.AllDirectories).Where(f => blocked.Contains(Path.GetExtension(f))).Select(f => Path.GetRelativePath(sourcePath, f)));
            else if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { using var archive = ZipFile.OpenRead(sourcePath); hits.AddRange(archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && blocked.Contains(Path.GetExtension(e.Name))).Select(e => e.FullName)); }
        }
        catch { }
        if (hits.Count == 0) return;
        var list = string.Join(", ", hits.Take(5));
        if (force) { progress?.Report($"[安全警告] 忽略拦截 ({list})"); return; }
        throw new InvalidOperationException($"安全拦截：检测到可疑文件 ({list})，已阻止安装。");
    }

    private static LocalModExtras ReadLocalModExtras(string inspectDir, string primaryFull)
    {
        string desc = "", web = "";
        int fileCount = 0;
        try
        {
            if (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(primaryFull);
                var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                fileCount = entries.Count;
                var manEntry = entries.FirstOrDefault(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
                if (manEntry is not null) { using var sr = new StreamReader(manEntry.Open(), Encoding.UTF8); var j = JsonNode.Parse(sr.ReadToEnd())?.AsObject(); desc = j?["description"]?.ToString() ?? ""; web = j?["website_url"]?.ToString() ?? ""; }
            }
            else
            {
                var files = Directory.GetFiles(inspectDir, "*", SearchOption.AllDirectories);
                fileCount = files.Length;
                var manFile = files.FirstOrDefault(f => Path.GetFileName(f).Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
                if (manFile is not null) { var j = JsonNode.Parse(File.ReadAllText(manFile, Encoding.UTF8))?.AsObject(); desc = j?["description"]?.ToString() ?? ""; web = j?["website_url"]?.ToString() ?? ""; }
            }
        }
        catch { }
        return new LocalModExtras(desc, web, fileCount, "");
    }

    private static ModManifestInfo? TryReadManifestFromDir(string dir)
    {
        try
        {
            var f = Directory.GetFiles(dir, "manifest.json", SearchOption.AllDirectories).FirstOrDefault();
            if (f is null) return null;
            var json = JsonNode.Parse(File.ReadAllText(f, Encoding.UTF8))?.AsObject();
            if (json is null) return null;
            var godot = json["extra"]?["godot"] as JsonObject ?? json;
            return new ModManifestInfo(json["name"]?.ToString() ?? "Unknown", json["namespace"]?.ToString() ?? "", json["version_number"]?.ToString() ?? "0.0.0",
                ReadArr(json["dependencies"]), ReadArr(godot["compatible_game_version"]), ReadArr(godot["compatible_mod_loader_version"]));
        }
        catch { return null; }
    }

    private static List<string> ReadArr(JsonNode? n) => n is JsonArray arr ? arr.Select(x => x?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList() : new List<string>();
    private static long TryReadLong(JsonNode? n) => n is not null && long.TryParse(n.ToString(), out var v) ? v : 0;
    private static void WriteTrashMeta(string trashEntry, string modId, JsonObject? entry, string reason)
    {
        var meta = new JsonObject { ["mod_id"] = modId, ["title"] = entry?["title"]?.ToString() ?? modId, ["reason"] = reason, ["removed_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ["mods_json_entry"] = entry?.DeepClone() };
        File.WriteAllText(Path.Combine(trashEntry, "meta.json"), meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
    }
    private static (string? ModId, string? Title, string? Reason, JsonObject? Entry) ReadTrashMeta(string dir)
    {
        var p = Path.Combine(dir, "meta.json");
        if (!File.Exists(p)) return (null, null, null, null);
        try { var o = JsonNode.Parse(File.ReadAllText(p))?.AsObject(); return (o?["mod_id"]?.ToString(), o?["title"]?.ToString(), o?["reason"]?.ToString(), o?["mods_json_entry"] as JsonObject); }
        catch { return (null, null, null, null); }
    }
    private static void MoveDirectorySafe(string src, string dst) => FileOps.MoveDirectorySafe(src, dst);
    private static void CopySingleFileSafe(string srcFile, string destDir, string destName) => FileOps.CopySingleFileSafe(srcFile, destDir, destName);
    private static void CopyDirectorySafe(string srcDir, string destDir) => FileOps.CopyDirectorySafe(srcDir, destDir);
    public static bool HasFiles(string dir) => FileOps.HasFiles(dir);
    public static (long TotalSize, string PrimaryFile) MeasureDirectory(string dir) => FileOps.MeasureDirectory(dir);
    public static string SanitizeFileName(string name) => FileOps.SanitizeFileName(name);
}