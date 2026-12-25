$ErrorActionPreference = 'Stop'
$uiRoot = Join-Path (Get-Location) 'BrotatoModManager.UI'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

function Write-UiFile([string]$relPath, [string]$content) {
    [System.IO.File]::WriteAllText((Join-Path $uiRoot $relPath), $content.TrimStart("`r", "`n"), $utf8NoBom)
    Write-Host "已写入: BrotatoModManager.UI\$relPath" -ForegroundColor Cyan
}

# 1. 新增 Services\GameBackend.cs：自动识别 Goldberg工坊 / 星露谷SMAPI(0xdeadcode) / BepInEx / 通用Mods目录
Write-UiFile 'Services\GameBackend.cs' @'
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using BrotatoModCli;

namespace BrotatoModManager.UI.Services;

public enum GameBackendKind
{
    GoldbergWorkshop,
    SmapiMods,
    BepInExPlugins,
    GenericModsFolder
}

public sealed class GameSession
{
    public required string GameRootDir { get; init; }
    public required string AppId { get; init; }
    public required GameBackendKind BackendKind { get; init; }
    public required string BackendSummary { get; init; }
    public required string BackendShort { get; init; }
    public string? LauncherExePath { get; init; }
    public string? DirectGameExePath { get; init; }
    public required string PrimaryModsDir { get; init; }
    public string? SecondaryModsDir { get; init; }
    public GamePaths? WorkshopPaths { get; init; }
    public bool HasSmapi { get; init; }
    public bool IsStardew => BackendKind == GameBackendKind.SmapiMods;
    public bool IsBrotato => AppId == "1942280";
    public bool UsesSteamWorkshop => BackendKind == GameBackendKind.GoldbergWorkshop;

    public string DisabledRootDir => Path.Combine(GameRootDir, "_bmod_disabled", AppId);

    public static GameSession? TryResolve(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath)) return null;
        var full = Path.GetFullPath(inputPath.Trim().Trim('"'));
        if (File.Exists(full)) full = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(full)) return null;

        // 1. 优先检测星露谷物语 (Stardew Valley / 0xdeadcode / SMAPI)
        var stardewRoot = FindDirectoryContaining(full, dir =>
            File.Exists(Path.Combine(dir, "Stardew Valley.exe")) ||
            File.Exists(Path.Combine(dir, "Stardew Valley.dll")) ||
            File.Exists(Path.Combine(dir, "StardewModdingAPI.exe")));
        if (stardewRoot is not null)
        {
            var smapiExe = Path.Combine(stardewRoot, "StardewModdingAPI.exe");
            var svExe = Path.Combine(stardewRoot, "Stardew Valley.exe");
            bool hasSmapi = File.Exists(smapiExe);
            bool hasOnlineFix = File.Exists(Path.Combine(stardewRoot, "OnlineFix.ini")) ||
                                File.Exists(Path.Combine(stardewRoot, "OnlineFix64.dll"));
            var emuTag = hasOnlineFix ? "0xdeadcode / OnlineFix" : "Local / DRM-Free";
            return new GameSession
            {
                GameRootDir = stardewRoot,
                AppId = "413150",
                BackendKind = GameBackendKind.SmapiMods,
                BackendSummary = $"Stardew Valley · SMAPI ({(hasSmapi ? "已就绪" : "未安装 SMAPI")}) · {emuTag}",
                BackendShort = hasSmapi ? "SMAPI" : "SMAPI (缺失)",
                LauncherExePath = hasSmapi ? smapiExe : (File.Exists(svExe) ? svExe : null),
                DirectGameExePath = File.Exists(svExe) ? svExe : null,
                PrimaryModsDir = Path.Combine(stardewRoot, "Mods"),
                SecondaryModsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StardewValley", "ErrorLogs"),
                HasSmapi = hasSmapi
            };
        }

        // 2. 检测 BepInEx (Unity 游戏通用)
        var bepRoot = FindDirectoryContaining(full, dir =>
            Directory.Exists(Path.Combine(dir, "BepInEx", "core")) ||
            Directory.Exists(Path.Combine(dir, "BepInEx", "plugins")));
        if (bepRoot is not null)
        {
            var exe = FindMainExe(bepRoot);
            return new GameSession
            {
                GameRootDir = bepRoot,
                AppId = TryReadSteamAppId(bepRoot) ?? "bepinex",
                BackendKind = GameBackendKind.BepInExPlugins,
                BackendSummary = $"BepInEx Plugins ({Path.GetFileName(bepRoot)})",
                BackendShort = "BepInEx",
                LauncherExePath = exe,
                DirectGameExePath = exe,
                PrimaryModsDir = Path.Combine(bepRoot, "BepInEx", "plugins"),
                SecondaryModsDir = Path.Combine(bepRoot, "BepInEx", "config")
            };
        }

        // 3. 尝试标准 Goldberg / Steam 创意工坊模拟解析
        var ws = GamePaths.TryResolveFromAnyPath(full);
        if (ws is not null && (ws.SteamSettingsDir is not null || ws.HasColdClientIni || ws.AppId == "1942280"))
        {
            var shortEmu = ws.EmulatorType.Contains("gbe_fork")
                ? (ws.HasColdClientIni ? "gbe_fork · Loader" : "Goldberg gbe_fork")
                : ws.EmulatorType.Split('(')[0].Trim();
            return new GameSession
            {
                GameRootDir = ws.GameRootDir,
                AppId = ws.AppId,
                BackendKind = GameBackendKind.GoldbergWorkshop,
                BackendSummary = ws.EmulatorType,
                BackendShort = shortEmu,
                LauncherExePath = ws.LauncherExePath,
                DirectGameExePath = ws.DirectGameExePath,
                PrimaryModsDir = ws.WorkshopContentDir,
                SecondaryModsDir = ws.SteamSettingsDir is not null ? ws.EmuModsDir : null,
                WorkshopPaths = ws
            };
        }

        // 4. 兜底：通用带 Mods 文件夹的单机游戏
        var modsParent = FindDirectoryContaining(full, dir =>
            Directory.Exists(Path.Combine(dir, "Mods")) && FindMainExe(dir) is not null);
        if (modsParent is not null)
        {
            var exe = FindMainExe(modsParent);
            return new GameSession
            {
                GameRootDir = modsParent,
                AppId = TryReadSteamAppId(modsParent) ?? "local",
                BackendKind = GameBackendKind.GenericModsFolder,
                BackendSummary = $"Generic Mods Folder ({Path.GetFileName(modsParent)})",
                BackendShort = "Mods Folder",
                LauncherExePath = exe,
                DirectGameExePath = exe,
                PrimaryModsDir = Path.Combine(modsParent, "Mods")
            };
        }

        // 最后再回退普通 GamePaths
        if (ws is not null)
        {
            return new GameSession
            {
                GameRootDir = ws.GameRootDir,
                AppId = ws.AppId,
                BackendKind = GameBackendKind.GoldbergWorkshop,
                BackendSummary = ws.EmulatorType,
                BackendShort = ws.EmulatorType.Split('(')[0].Trim(),
                LauncherExePath = ws.LauncherExePath,
                DirectGameExePath = ws.DirectGameExePath,
                PrimaryModsDir = ws.WorkshopContentDir,
                SecondaryModsDir = ws.SteamSettingsDir is not null ? ws.EmuModsDir : null,
                WorkshopPaths = ws
            };
        }

        return null;
    }

    public List<string> GetRunningProcesses()
    {
        if (WorkshopPaths is not null) return WorkshopPaths.GetRunningGameProcesses();
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(DirectGameExePath)) candidates.Add(Path.GetFileNameWithoutExtension(DirectGameExePath));
        if (!string.IsNullOrWhiteSpace(LauncherExePath)) candidates.Add(Path.GetFileNameWithoutExtension(LauncherExePath));
        if (IsStardew) { candidates.Add("Stardew Valley"); candidates.Add("StardewModdingAPI"); }

        var hits = new List<string>();
        foreach (var name in candidates)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { hits.Add($"{p.ProcessName} (PID {p.Id})"); }
                catch { }
                finally { p.Dispose(); }
            }
        }
        return hits;
    }

    private static string? FindDirectoryContaining(string startDir, Func<string, bool> predicate)
    {
        if (predicate(startDir)) return startDir;
        try
        {
            foreach (var sub in Directory.GetDirectories(startDir))
                if (predicate(sub)) return sub;
        }
        catch { }
        var cur = new DirectoryInfo(startDir).Parent;
        for (int i = 0; i < 3 && cur is not null; i++, cur = cur.Parent)
            if (predicate(cur.FullName)) return cur.FullName;
        return null;
    }

    private static string? FindMainExe(string dir)
    {
        var ignore = new[] { "unins", "crash", "unitycrash", "redist", "setup" };
        return Directory.GetFiles(dir, "*.exe")
            .Where(f => !ignore.Any(k => Path.GetFileNameWithoutExtension(f).Contains(k, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
    }

    private static string? TryReadSteamAppId(string dir)
    {
        var p = Path.Combine(dir, "steam_appid.txt");
        if (!File.Exists(p)) return null;
        var m = Regex.Match(File.ReadAllText(p), @"\b(\d{4,10})\b");
        return m.Success ? m.Groups[1].Value : null;
    }
}
'@

# 2. 干净重构 Services\ModManagerService.cs：统一支持 GoldbergWorkshop / SMAPI(星露谷) / BepInEx / GenericMods
Write-UiFile 'Services\ModManagerService.cs' @'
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
    public static void EnsureGameNotRunning(GameSession session, bool force, IProgress<string>? progress = null)
    {
        var running = session.GetRunningProcesses();
        if (running.Count == 0) return;
        var list = string.Join(", ", running);
        if (force) { progress?.Report($"[警告] 检测到游戏正在运行 ({list})，已强制继续。"); return; }
        throw new InvalidOperationException($"检测到游戏正在运行 ({list})，请先退出游戏。");
    }

    public static List<InstalledModInfo> GetInstalledMods(GameSession session)
    {
        return session.BackendKind == GameBackendKind.GoldbergWorkshop
            ? GetGoldbergMods(session)
            : GetFolderMods(session);
    }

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

        // 支持子目录型 Mod（SMAPI / 通用）与直接放置 .dll 插件（BepInEx）
        foreach (var dir in Directory.GetDirectories(rootDir))
        {
            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith("_bmod", StringComparison.OrdinalIgnoreCase)) continue;

            var (size, primary) = MeasureDirectory(dir);
            var fileCount = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
            var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir)).ToUnixTimeSeconds();

            if (session.BackendKind == GameBackendKind.SmapiMods)
            {
                var smapi = TryReadSmapiManifest(dir);
                var title = smapi?.Name ?? folderName;
                var id = folderName;
                var manifest = smapi is not null
                    ? new ModManifestInfo(smapi.Name, smapi.Author, smapi.Version, smapi.RequiredDeps,
                        string.IsNullOrEmpty(smapi.MinimumApiVersion) ? new List<string>() : new List<string> { $"SMAPI {smapi.MinimumApiVersion}" },
                        new List<string>())
                    : null;

                output.Add(new InstalledModInfo(
                    id, title, primary, size, size, mtime, mtime, mtime,
                    true, true, true, true, dir, session.SecondaryModsDir ?? "",
                    manifest,
                    new LocalModExtras(smapi?.Description ?? "", smapi?.HomepageUrl ?? "", fileCount, ""),
                    IsEnabled: isEnabled,
                    SourceOverride: smapi?.IsContentPack == true ? "ContentPack" : "SMAPI",
                    CompatOverride: smapi is not null && !string.IsNullOrEmpty(smapi.MinimumApiVersion) ? $"SMAPI {smapi.MinimumApiVersion}+" : null));
            }
            else
            {
                output.Add(new InstalledModInfo(
                    folderName, folderName, primary, size, size, mtime, mtime, mtime,
                    true, true, true, true, dir, session.SecondaryModsDir ?? "",
                    null, new LocalModExtras("", "", fileCount, ""), IsEnabled: isEnabled,
                    SourceOverride: session.BackendKind == GameBackendKind.BepInExPlugins ? "BepInEx" : "Local"));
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

    private static List<InstalledModInfo> GetGoldbergMods(GameSession session)
    {
        var paths = session.WorkshopPaths!;
        var result = new List<InstalledModInfo>();
        JsonObject? modsJson = null;
        if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
            ModsJsonManager.TryValidate(paths.ModsJsonPath, out modsJson, out _);

        var wsIds = Directory.Exists(paths.WorkshopContentDir)
            ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>()
            : Enumerable.Empty<string>();
        var emuIds = paths.SteamSettingsDir is not null && Directory.Exists(paths.EmuModsDir)
            ? Directory.GetDirectories(paths.EmuModsDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>()
            : Enumerable.Empty<string>();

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
                if (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) &&
                    primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    manifest = ModZipHelper.TryReadManifestFromZip(primaryFull);
                manifest ??= TryReadManifestFromDir(inspectDir);
                extras = ReadLocalModExtras(inspectDir, primaryFull);
            }

            bool primaryExists = !string.IsNullOrEmpty(primary) &&
                ((wsOk && File.Exists(Path.Combine(wsDir, primary))) ||
                 (emuOk && File.Exists(Path.Combine(emuDir, primary))));

            result.Add(new InstalledModInfo(
                id, title, primary, recSize, actualSize, tAdded, tCreated, tUpdated,
                entry is not null, wsOk, emuOk, primaryExists, wsDir, emuDir, manifest, extras, IsEnabled: true));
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

                result.Add(new InstalledModInfo(
                    id, title, primary, TryReadLong(entry?["total_files_sizes"]), actualSize,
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
                progress?.Report($"[已禁用] {modId}");
            }
            else
            {
                if (Directory.Exists(disabledPath)) MoveDirectorySafe(disabledPath, activePath);
                else if (File.Exists(disabledPath)) { if (File.Exists(activePath)) File.Delete(activePath); File.Move(disabledPath, activePath); }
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

        if (session.BackendKind != GameBackendKind.GoldbergWorkshop)
        {
            var p = isEnabled ? Path.Combine(session.PrimaryModsDir, modId) : Path.Combine(session.DisabledRootDir, modId);
            if (Directory.Exists(p))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else if (File.Exists(p))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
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
            if (Directory.Exists(wsDir))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(wsDir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            if (emuDir is not null && Directory.Exists(emuDir))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(emuDir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else
        {
            var disabledDir = Path.Combine(session.DisabledRootDir, SanitizeFileName(modId));
            if (Directory.Exists(disabledDir))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(disabledDir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        PruneOldBackups(paths);
        progress?.Report($"[已删除] {modId} 已移入系统回收站。");
    }

    public static async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, bool offline, bool force, string? explicitId, string? overrideAppId,
        IProgress<string>? progress, CancellationToken ct = default)
    {
        EnsureGameNotRunning(session, force, progress);

        if (session.BackendKind != GameBackendKind.GoldbergWorkshop)
        {
            var title = await Task.Run(() => InstallIntoFolderBackend(session, target, force, progress), ct);
            return (session, title, title);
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
                var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId)
                    ?? throw new FileNotFoundException($"本地缓存中未找到 Mod: {workshopId}");
                (sourcePath, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(cached);
            }
            else
            {
                meta = await WorkshopApiExtensions.FetchRichSingleAsync(workshopId, ct);
                appIdToUse = appIdToUse != "0" ? appIdToUse : meta?.ConsumerAppId
                    ?? throw new InvalidOperationException("无法确定 AppID。");
                if (paths.AppId == "0") paths = GamePaths.TryResolveFromAnyPath(paths.GameRootDir, appIdToUse) ?? paths;
                paths.EnsureDirectories();
                try { (sourcePath, isDir, isTemp) = await WorkshopApiExtensions.DownloadModQuietAsync(appIdToUse, workshopId, meta, progress, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId) ?? throw ex;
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
            var newSession = GameSession.TryResolve(paths.GameRootDir) ?? session;
            return (newSession, modId, title);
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

    private static string InstallIntoFolderBackend(GameSession session, string target, bool force, IProgress<string>? progress)
    {
        var full = Path.GetFullPath(target.Trim().Trim('"'));
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full)) throw new FileNotFoundException($"找不到路径: {full}");

        // 允许 SMAPI/BepInEx 使用 .dll，但依然拦截可疑脚本/EXE
        ValidatePackageSafety(full, isDir, force, allowDll: true, progress);
        Directory.CreateDirectory(session.PrimaryModsDir);

        if (session.BackendKind == GameBackendKind.SmapiMods)
        {
            var stage = Path.Combine(Path.GetTempPath(), $"smapi_stage_{Guid.NewGuid():N}");
            try
            {
                string inspectRoot;
                if (isDir) inspectRoot = full;
                else if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(stage);
                    ZipFile.ExtractToDirectory(full, stage, overwriteFiles: true);
                    inspectRoot = stage;
                }
                else throw new InvalidOperationException("星露谷 SMAPI Mod 请提供 .zip 压缩包或解压后的文件夹。");

                var manifestDirs = Directory.GetFiles(inspectRoot, "manifest.json", SearchOption.AllDirectories)
                    .Where(f => !f.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetDirectoryName!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // 仅保留最外层包含 manifest.json 的 Mod 根文件夹
                var modRoots = manifestDirs
                    .Where(d => !manifestDirs.Any(other => !other.Equals(d, StringComparison.OrdinalIgnoreCase) &&
                                                           d.StartsWith(other.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (modRoots.Count == 0)
                    throw new InvalidDataException("包内未找到 SMAPI 的 manifest.json（如果是工具/整合包请检查目录结构）。");

                var installedNames = new List<string>();
                foreach (var modSrc in modRoots)
                {
                    var smapi = TryReadSmapiManifest(modSrc);
                    var folderName = Path.GetFileName(modSrc);
                    if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith("smapi_stage_", StringComparison.OrdinalIgnoreCase))
                        folderName = SanitizeFileName(smapi?.Name ?? Path.GetFileNameWithoutExtension(full));

                    var dst = Path.Combine(session.PrimaryModsDir, folderName);
                    CopyDirectorySafe(modSrc, dst);
                    var label = smapi?.Name ?? folderName;
                    installedNames.Add(label);
                    progress?.Report($"[SMAPI 安装] {label} -> Mods\\{folderName}");
                }
                return installedNames.Count == 1 ? installedNames[0] : $"{installedNames[0]} 等 {installedNames.Count} 个 Mod";
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
        }
        else
        {
            if (isDir)
            {
                var name = Path.GetFileName(full);
                CopyDirectorySafe(full, Path.Combine(session.PrimaryModsDir, name));
                return name;
            }
            if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var folderName = Path.GetFileNameWithoutExtension(full);
                var dst = Path.Combine(session.PrimaryModsDir, folderName);
                var stage = Path.Combine(Path.GetTempPath(), $"bmod_ext_{Guid.NewGuid():N}");
                try
                {
                    ZipFile.ExtractToDirectory(full, stage, overwriteFiles: true);
                    var topDirs = Directory.GetDirectories(stage);
                    var topFiles = Directory.GetFiles(stage);
                    var src = (topDirs.Length == 1 && topFiles.Length == 0) ? topDirs[0] : stage;
                    if (topDirs.Length == 1 && topFiles.Length == 0) folderName = Path.GetFileName(topDirs[0]);
                    CopyDirectorySafe(src, Path.Combine(session.PrimaryModsDir, folderName));
                    return folderName;
                }
                finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            }
            var fileName = Path.GetFileName(full);
            File.Copy(full, Path.Combine(session.PrimaryModsDir, fileName), overwrite: true);
            return Path.GetFileNameWithoutExtension(fileName);
        }
    }

    public static (int Changed, int Skipped) FixCompatibility(
        GameSession session, IEnumerable<string> modIds, string gameVer, string? mlVer, bool force, IProgress<string>? progress = null)
    {
        if (session.BackendKind != GameBackendKind.GoldbergWorkshop || session.WorkshopPaths is null)
            return (0, modIds.Count());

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
                            if (Directory.Exists(emuDir)) File.Copy(zip, Path.Combine(emuDir, Path.GetFileName(zip)), overwrite: true);
                        }
                        progress?.Report($"[兼容修复] [{id}] -> {gameVer}");
                        changed++;
                    }
                    else skipped++;
                }
                catch (Exception ex) { progress?.Report($"[警告] 跳过 [{id}]: {ex.Message}"); }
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
            if (!ModsJsonManager.TryValidate(paths.ModsJsonPath, out var parsed, out var err) || parsed is null)
            {
                issues++;
                if (doFix && ModsJsonManager.RestoreBackup(paths.ModsJsonPath, paths.BackupsDir, useOriginal: false) is { } restored)
                {
                    fixedCount++;
                    parsed = ModsJsonManager.Load(paths.ModsJsonPath);
                    items.Add(new DiagnosticItem(DiagSeverity.Fixed, "mods.json", "已自动还原 mods.json", restored));
                }
                else
                {
                    parsed = new JsonObject();
                    items.Add(new DiagnosticItem(DiagSeverity.Error, "mods.json", "mods.json 损坏或缺失", err ?? ""));
                }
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

                if (!wsOk && !emuOk)
                {
                    issues++;
                    if (doFix && inJson) { parsed.Remove(id); dirty = true; fixedCount++; }
                    continue;
                }
                if (wsOk && !emuOk) { issues++; if (doFix) { CopyDirectorySafe(wsDir, emuDir); emuOk = true; fixedCount++; } }
                else if (!wsOk && emuOk) { issues++; if (doFix) { CopyDirectorySafe(emuDir, wsDir); wsOk = true; fixedCount++; } }

                var inspect = wsOk ? wsDir : emuDir;
                var (size, primary) = MeasureDirectory(inspect);
                if (!inJson)
                {
                    issues++;
                    if (doFix)
                    {
                        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        parsed[id] = new JsonObject { ["title"] = id, ["primary_filename"] = primary, ["total_files_sizes"] = size, ["time_added"] = now, ["time_created"] = now, ["time_updated"] = now };
                        dirty = true; fixedCount++;
                    }
                }
            }
            if (dirty) ModsJsonManager.Save(paths.ModsJsonPath, parsed, paths.BackupsDir);
        }

        if (session.IsBrotato && doFix)
        {
            int archived = ArchiveBrotatoGodotLogs();
            if (archived > 0) fixedCount++;
        }
        if (doFix) PruneOldBackups(paths);

        return new DiagnosticReport(issues, fixedCount, items);
    }

    public static void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
    {
        if (session.LauncherExePath is null || !File.Exists(session.LauncherExePath))
            throw new FileNotFoundException("未找到游戏启动程序。");

        if (session.IsBrotato && !keepLogs)
        {
            int archived = ArchiveBrotatoGodotLogs();
            if (archived > 0) progress?.Report($"[保护] 已自动归档 {archived} 个旧 godot*.log。");
        }

        progress?.Report($"正在启动: {session.LauncherExePath}");
        Process.Start(new ProcessStartInfo
        {
            FileName = session.LauncherExePath,
            WorkingDirectory = Path.GetDirectoryName(session.LauncherExePath)!,
            UseShellExecute = true
        });
    }

    public static int ArchiveBrotatoGodotLogs()
    {
        var logsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brotato", "logs");
        if (!Directory.Exists(logsDir)) return 0;
        var archiveDir = Path.Combine(logsDir, "_archive");
        Directory.CreateDirectory(archiveDir);
        int moved = 0;
        foreach (var f in Directory.GetFiles(logsDir, "godot*.log"))
        {
            try { File.Move(f, Path.Combine(archiveDir, Path.GetFileName(f)), overwrite: true); moved++; }
            catch { }
        }
        return moved;
    }

    public static void PruneOldBackups(GamePaths paths, int keepCount = 10)
    {
        try
        {
            if (!Directory.Exists(paths.BackupsDir)) return;
            foreach (var f in Directory.GetFiles(paths.BackupsDir, "mods_*.json").OrderByDescending(File.GetLastWriteTimeUtc).Skip(keepCount))
                File.Delete(f);
        }
        catch { }
    }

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
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                cleaned++;
            }
        }
        else
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(paths.TrashDir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            cleaned = dirs.Count;
        }
        return (migrated, cleaned);
    }

    private sealed record SmapiManifest(string Name, string Author, string Version, string Description, string UniqueId, string MinimumApiVersion, string HomepageUrl, List<string> RequiredDeps, bool IsContentPack);

    private static SmapiManifest? TryReadSmapiManifest(string dir)
    {
        var path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) return null;
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8);
            // 兼容 SMAPI manifest.json 中常见的尾逗号与 // 注释
            var doc = JsonNode.Parse(raw, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject();
            if (doc is null) return null;

            string ver = doc["Version"] is JsonObject vo
                ? $"{vo["MajorVersion"]}.{vo["MinorVersion"]}.{vo["PatchVersion"]}"
                : (doc["Version"]?.ToString() ?? "1.0.0");

            var reqDeps = new List<string>();
            if (doc["ContentPackFor"]?["UniqueID"]?.ToString() is { } cpId && !string.IsNullOrWhiteSpace(cpId))
                reqDeps.Add(cpId);

            if (doc["Dependencies"] is JsonArray deps)
            {
                foreach (var d in deps)
                {
                    if (d?["IsRequired"]?.GetValue<bool>() == false) continue;
                    var uid = d?["UniqueID"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(uid)) reqDeps.Add(uid);
                }
            }

            string homepage = "";
            if (doc["UpdateKeys"] is JsonArray keys)
            {
                foreach (var k in keys)
                {
                    var s = k?.ToString() ?? "";
                    if (s.StartsWith("Nexus:", StringComparison.OrdinalIgnoreCase) && Regex.Match(s, @"(\d+)").Groups[1].Value is { Length: > 0 } nid)
                    { homepage = $"https://www.nexusmods.com/stardewvalley/mods/{nid}"; break; }
                    if (s.StartsWith("GitHub:", StringComparison.OrdinalIgnoreCase))
                    { homepage = $"https://github.com/{s[7..].Trim()}"; break; }
                    if (s.StartsWith("ModDrop:", StringComparison.OrdinalIgnoreCase) && Regex.Match(s, @"(\d+)").Groups[1].Value is { Length: > 0 } mid)
                    { homepage = $"https://www.moddrop.com/stardew-valley/mods/{mid}"; break; }
                }
            }

            return new SmapiManifest(
                doc["Name"]?.ToString() ?? Path.GetFileName(dir),
                doc["Author"]?.ToString() ?? "Unknown",
                ver,
                doc["Description"]?.ToString() ?? "",
                doc["UniqueID"]?.ToString() ?? Path.GetFileName(dir),
                doc["MinimumApiVersion"]?.ToString() ?? "",
                homepage,
                reqDeps.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                doc["ContentPackFor"] is not null);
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
            if (isDir)
                hits.AddRange(Directory.GetFiles(sourcePath, "*", SearchOption.AllDirectories).Where(f => blocked.Contains(Path.GetExtension(f))).Select(f => Path.GetRelativePath(sourcePath, f)));
            else if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(sourcePath);
                hits.AddRange(archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && blocked.Contains(Path.GetExtension(e.Name))).Select(e => e.FullName));
            }
        }
        catch { }

        if (hits.Count == 0) return;
        var list = string.Join(", ", hits.Take(5));
        if (force) { progress?.Report($"[安全警告] 忽略拦截后缀 ({list})"); return; }
        throw new InvalidOperationException($"安全拦截：检测到可疑文件 ({list})，已阻止安装。");
    }

    private static LocalModExtras ReadLocalModExtras(string inspectDir, string primaryFull)
    {
        string desc = "", web = "", readme = "";
        int fileCount = 0;
        try
        {
            if (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(primaryFull);
                var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                fileCount = entries.Count;
                var manEntry = entries.FirstOrDefault(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
                if (manEntry is not null)
                {
                    using var sr = new StreamReader(manEntry.Open(), Encoding.UTF8);
                    var json = JsonNode.Parse(sr.ReadToEnd())?.AsObject();
                    desc = json?["description"]?.ToString() ?? "";
                    web = json?["website_url"]?.ToString() ?? "";
                }
            }
            else
            {
                var files = Directory.GetFiles(inspectDir, "*", SearchOption.AllDirectories);
                fileCount = files.Length;
                var manFile = files.FirstOrDefault(f => Path.GetFileName(f).Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
                if (manFile is not null)
                {
                    var json = JsonNode.Parse(File.ReadAllText(manFile, Encoding.UTF8))?.AsObject();
                    desc = json?["description"]?.ToString() ?? "";
                    web = json?["website_url"]?.ToString() ?? "";
                }
            }
        }
        catch { }
        return new LocalModExtras(desc, web, fileCount, readme);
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
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(p))?.AsObject();
            return (o?["mod_id"]?.ToString(), o?["title"]?.ToString(), o?["reason"]?.ToString(), o?["mods_json_entry"] as JsonObject);
        }
        catch { return (null, null, null, null); }
    }

    private static void MoveDirectorySafe(string src, string dst)
    {
        try { Directory.Move(src, dst); }
        catch (IOException) { CopyDirectorySafe(src, dst); Directory.Delete(src, recursive: true); }
    }

    private static void CopySingleFileSafe(string srcFile, string destDir, string destName)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destDir))!;
        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, $".bmod_stage_{Guid.NewGuid():N}");
        try { Directory.CreateDirectory(stage); File.Copy(srcFile, Path.Combine(stage, destName), overwrite: true); if (Directory.Exists(destDir)) Directory.Delete(destDir, true); Directory.Move(stage, destDir); }
        catch { if (Directory.Exists(stage)) Directory.Delete(stage, true); throw; }
    }

    private static void CopyDirectorySafe(string srcDir, string destDir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destDir))!;
        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, $".bmod_stage_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(stage);
            foreach (var d in Directory.GetDirectories(srcDir, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(stage, Path.GetRelativePath(srcDir, d)));
            foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                File.Copy(f, Path.Combine(stage, Path.GetRelativePath(srcDir, f)), overwrite: true);
            if (Directory.Exists(destDir)) Directory.Delete(destDir, true);
            Directory.Move(stage, destDir);
        }
        catch { if (Directory.Exists(stage)) Directory.Delete(stage, true); throw; }
    }

    public static bool HasFiles(string dir) => Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any();
    public static (long TotalSize, string PrimaryFile) MeasureDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return (0, "");
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        var largest = files.OrderByDescending(f => f.Length).FirstOrDefault();
        return (files.Sum(f => f.Length), largest is null ? "" : Path.GetRelativePath(dir, largest.FullName).Replace('\\', '/'));
    }

    public static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }
}
'@

# 3. 更新 UiModels.cs：支持 SMAPI / BepInEx 自定义来源标签与兼容显示
$modelsPath = Join-Path $uiRoot 'Models\UiModels.cs'
$models = [System.IO.File]::ReadAllText($modelsPath, $utf8NoBom)
$models = $models.Replace('public string SourceLabel => IsWorkshopId ? "Workshop" : "Local";', 'public string SourceLabel => Info.SourceOverride ?? (IsWorkshopId ? "Workshop" : "Local");')
$models = $models.Replace('public string GameCompatSummary => Info.Manifest is { CompatibleGameVersions.Count: > 0 } ? string.Join(", ", Info.Manifest.CompatibleGameVersions) : "-";', 'public string GameCompatSummary => Info.CompatOverride ?? (Info.Manifest is { CompatibleGameVersions.Count: > 0 } ? string.Join(", ", Info.Manifest.CompatibleGameVersions) : "-");')
[System.IO.File]::WriteAllText($modelsPath, $models, $utf8NoBom)

# 4. 更新 MainViewModel.cs：从 GamePaths 迁移到 GameSession（兼容工坊 + 星露谷 SMAPI + BepInEx + 通用文件夹）
$vmPath = Join-Path $uiRoot 'ViewModels\MainViewModel.cs'
$vm = [System.IO.File]::ReadAllText($vmPath, $utf8NoBom)
$vm = $vm.Replace('private GamePaths? _currentPaths;', 'private GameSession? _currentSession;')
$vm = $vm.Replace('public GamePaths? CurrentPaths', 'public GameSession? CurrentSession')
$vm = $vm.Replace('get => _currentPaths;', 'get => _currentSession;')
$vm = $vm.Replace('SetProperty(ref _currentPaths, value)', 'SetProperty(ref _currentSession, value)')
$vm = $vm.Replace('CurrentPaths?.AppId == AppConstants.BrotatoAppId', 'CurrentSession?.IsBrotato == true')
$vm = $vm.Replace('CurrentPaths is null ? "NO GAME" : $"AppID {CurrentPaths.AppId}"', 'CurrentSession is null ? "NO GAME" : $"AppID {CurrentSession.AppId}"')
$vm = $vm.Replace('CurrentPaths?.EmulatorType ?? ""', 'CurrentSession?.BackendSummary ?? ""')
$vm = $vm.Replace('public string HeaderEmulatorShort => CurrentPaths is null ? Loc.Instance.StatusUnbound :', 'public string HeaderEmulatorShort => CurrentSession?.BackendShort ?? Loc.Instance.StatusUnbound; /*')
$vm = $vm.Replace(': CurrentPaths.EmulatorType.Split(\'(\')[0].Trim());', '*/')
$vm = $vm.Replace('CurrentPaths', 'CurrentSession')
$vm = $vm.Replace('GamePaths paths', 'GameSession session')
$vm = $vm.Replace('ApplyResolvedPaths(resolved);', 'ApplyResolvedSession(GameSession.TryResolve(resolved.GameRootDir)!);')
$vm = $vm.Replace('var r = GamePaths.TryResolveFromAnyPath(dir);', 'var r = GameSession.TryResolve(dir);')
$vm = $vm.Replace('var resolved = GamePaths.TryResolveFromAnyPath(path)' + "`r`n" + '                ?? throw new DirectoryNotFoundException("Invalid game directory.");' + "`r`n" + '            resolved.EnsureDirectories();' + "`r`n" + '            RegisterRecentGame(resolved.GameRootDir);' + "`r`n" + '            ApplyResolvedPaths(resolved);',
@'
var resolved = GameSession.TryResolve(path)
                ?? throw new DirectoryNotFoundException("未识别到游戏目录（请选包含游戏本体 exe / steam_settings 的目录）。");
            resolved.WorkshopPaths?.EnsureDirectories();
            RegisterRecentGame(resolved.GameRootDir);
            ApplyResolvedSession(resolved);
'@.TrimEnd("`r", "`n"))
$vm = $vm.Replace('private void ApplyResolvedPaths(GameSession session)', 'private void ApplyResolvedSession(GameSession session)')
$vm = $vm.Replace('SteamSettingsCandidates.Clear();' + "`r`n" + '        foreach (var c in session.AllSteamSettings) SteamSettingsCandidates.Add(c);', '')
$vm = $vm.Replace('CurrentSession.GetRunningGameProcesses()', 'CurrentSession.GetRunningProcesses()')
$vm = $vm.Replace('CurrentSession.SteamSettingsDir is null', 'CurrentSession.WorkshopPaths?.SteamSettingsDir is null')
$vm = $vm.Replace('CurrentSession.ModsJsonPath, CurrentSession.BackupsDir', 'CurrentSession.WorkshopPaths.ModsJsonPath, CurrentSession.WorkshopPaths.BackupsDir')
$vm = $vm.Replace('var restored = ModsJsonManager.RestoreBackup(CurrentSession.WorkshopPaths.ModsJsonPath, CurrentSession.WorkshopPaths.BackupsDir, useOriginal: false);', 'var restored = ModsJsonManager.RestoreBackup(CurrentSession.WorkshopPaths!.ModsJsonPath, CurrentSession.WorkshopPaths.BackupsDir, useOriginal: false);')
$vm = $vm.Replace('WorkshopDownloader.ListCachedMods(CurrentSession.AppId)', 'CurrentSession.UsesSteamWorkshop ? WorkshopDownloader.ListCachedMods(CurrentSession.AppId) : Enumerable.Empty<CachedModInfo>()')
$vm = $vm.Replace('bool loaderErr = CurrentSession.HasColdClientIni && !CurrentSession.UsesColdClientLoader;',
'bool smapiMissing = CurrentSession.IsStardew && !CurrentSession.HasSmapi;' + "`r`n" +
'        bool loaderErr = CurrentSession.WorkshopPaths is { HasColdClientIni: true, UsesColdClientLoader: false };')
$vm = $vm.Replace('if (syncErr || logLocked || loaderErr)', 'if (syncErr || logLocked || loaderErr || smapiMissing)')
$vm = $vm.Replace('HealthAlertText = loaderErr && !syncErr && !logLocked',
'HealthAlertText = smapiMissing ? Loc.Instance.T("星露谷尚未安装 SMAPI (StardewModdingAPI.exe)，点右侧下载或前往 smapi.io", "SMAPI not found; mods require SMAPI") : (loaderErr && !syncErr && !logLocked')
$vm = $vm.Replace(': Loc.Instance.AlertNeedFix;', ': Loc.Instance.AlertNeedFix);')

# 星露谷点击「下载 Mod」默认打开 Nexus Mods；「修复」在缺少 SMAPI 时打开 smapi.io
$vm = $vm.Replace(
'var targetUrl = !string.IsNullOrWhiteSpace(initialUrl)' + "`r`n" +
'            ? initialUrl' + "`r`n" +
'            : (CurrentSession is not null && CurrentSession.AppId != "0"' + "`r`n" +
'                ? string.Format(AppConstants.WorkshopAppUrlFormat, CurrentSession.AppId, lang)' + "`r`n" +
'                : string.Format(AppConstants.WorkshopRootUrlFormat, lang));',
@'
var targetUrl = !string.IsNullOrWhiteSpace(initialUrl)
            ? initialUrl
            : (CurrentSession?.IsStardew == true
                ? "https://www.nexusmods.com/games/stardewvalley/mods"
                : (CurrentSession is not null && CurrentSession.UsesSteamWorkshop && CurrentSession.AppId != "0"
                    ? string.Format(AppConstants.WorkshopAppUrlFormat, CurrentSession.AppId, lang)
                    : string.Format(AppConstants.WorkshopRootUrlFormat, lang)));
'@.TrimEnd("`r", "`n"))

$vm = $vm.Replace(
'RunDoctorFixCommand = new AsyncRelayCommand(() => RunDoctorAsync(true));',
'RunDoctorFixCommand = new AsyncRelayCommand(async () => { if (CurrentSession is { IsStardew: true, HasSmapi: false }) { OpenDownloadWindow("https://smapi.io/"); return; } await RunDoctorAsync(true); });')

[System.IO.File]::WriteAllText($vmPath, $vm, $utf8NoBom)

# 5. 更新 ModsView.xaml & MainWindow.xaml 绑定 CurrentSession
$mwPath = Join-Path $uiRoot 'MainWindow.xaml'
$mw = [System.IO.File]::ReadAllText($mwPath, $utf8NoBom)
$mw = $mw.Replace('CurrentPaths.GameRootDir', 'CurrentSession.GameRootDir')
[System.IO.File]::WriteAllText($mwPath, $mw, $utf8NoBom)

$modsPath = Join-Path $uiRoot 'Views\ModsView.xaml'
$mods = [System.IO.File]::ReadAllText($modsPath, $utf8NoBom)
$mods = $mods.Replace('CurrentPaths.WorkshopContentDir', 'CurrentSession.PrimaryModsDir')
$mods = $mods.Replace('CurrentPaths.EmuModsDir', 'CurrentSession.SecondaryModsDir')
[System.IO.File]::WriteAllText($modsPath, $mods, $utf8NoBom)

dotnet build "$uiRoot\BrotatoModManager.UI.csproj" -c Debug
if ($LASTEXITCODE -eq 0) {
Write-Host "`n[成功] 多游戏生态兼容升级完成！可直接绑定 Stardew.Valley.v1.6.15-0xdeadcode 测试：" -ForegroundColor Green
dotnet run --project "$uiRoot\BrotatoModManager.UI.csproj"
} else {
Write-Error "编译失败，请把错误输出发给我。"
}