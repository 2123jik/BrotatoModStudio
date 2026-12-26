using System.Globalization;
using System.Text.Json.Nodes;
using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

public sealed class GoldbergWorkshopHandler : IModBackendHandler
{
    public GameBackendKind Kind => GameBackendKind.GoldbergWorkshop;

    public List<InstalledModInfo> GetInstalledMods(GameSession session)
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
            bool wsOk = FileOps.HasFiles(wsDir);
            bool emuOk = !string.IsNullOrEmpty(emuDir) && FileOps.HasFiles(emuDir);

            var entry = modsJson?[id] as JsonObject;
            var title = entry?["title"]?.ToString() ?? id;
            var primary = entry?["primary_filename"]?.ToString() ?? "";
            long recSize = ModBackendHelpers.TryReadLong(entry?["total_files_sizes"]);
            long tAdded = ModBackendHelpers.TryReadLong(entry?["time_added"]);
            long tCreated = ModBackendHelpers.TryReadLong(entry?["time_created"]);
            long tUpdated = ModBackendHelpers.TryReadLong(entry?["time_updated"]);

            var inspectDir = wsOk ? wsDir : (emuOk ? emuDir : null);
            long actualSize = 0;
            ModManifestInfo? manifest = null;
            LocalModExtras? extras = null;

            if (inspectDir is not null)
            {
                (actualSize, var detectedPrimary) = FileOps.MeasureDirectory(inspectDir);
                if (string.IsNullOrEmpty(primary)) primary = detectedPrimary;
                var primaryFull = !string.IsNullOrEmpty(primary) ? Path.Combine(inspectDir, primary) : "";
                if (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    manifest = ModZipHelper.TryReadManifestFromZip(primaryFull);
                manifest ??= ModBackendHelpers.TryReadManifestFromDir(inspectDir);
                extras = ModBackendHelpers.ReadLocalModExtras(inspectDir, primaryFull);
            }

            bool primaryExists = !string.IsNullOrEmpty(primary) &&
                                 ((wsOk && File.Exists(Path.Combine(wsDir, primary))) ||
                                  (emuOk && File.Exists(Path.Combine(emuDir, primary))));
            result.Add(new InstalledModInfo(id, title, primary, recSize, actualSize, tAdded, tCreated, tUpdated,
                entry is not null, wsOk, emuOk, primaryExists, wsDir, emuDir, manifest, extras, IsEnabled: true));
        }

        if (Directory.Exists(session.DisabledRootDir))
        {
            var activeIds = result.Select(r => r.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.GetDirectories(session.DisabledRootDir))
            {
                var id = Path.GetFileName(dir);
                if (activeIds.Contains(id)) continue;
                var meta = ModBackendHelpers.ReadTrashMeta(dir);
                var wsSub = Path.Combine(dir, "ws");
                var emuSub = Path.Combine(dir, "emu");
                var inspectDir = FileOps.HasFiles(wsSub) ? wsSub : (FileOps.HasFiles(emuSub) ? emuSub : null);
                if (inspectDir is null) continue;

                var (actualSize, detectedPrimary) = FileOps.MeasureDirectory(inspectDir);
                var entry = meta.Entry;
                var title = entry?["title"]?.ToString() ?? meta.Title ?? id;
                var primary = entry?["primary_filename"]?.ToString() ?? detectedPrimary;
                var primaryFull = !string.IsNullOrEmpty(primary) ? Path.Combine(inspectDir, primary) : "";
                ModManifestInfo? manifest = (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    ? ModZipHelper.TryReadManifestFromZip(primaryFull) : null;
                manifest ??= ModBackendHelpers.TryReadManifestFromDir(inspectDir);

                result.Add(new InstalledModInfo(
                    id, title, primary,
                    ModBackendHelpers.TryReadLong(entry?["total_files_sizes"]),
                    actualSize,
                    ModBackendHelpers.TryReadLong(entry?["time_added"]),
                    ModBackendHelpers.TryReadLong(entry?["time_created"]),
                    ModBackendHelpers.TryReadLong(entry?["time_updated"]),
                    true, FileOps.HasFiles(wsSub), FileOps.HasFiles(emuSub), !string.IsNullOrEmpty(primary),
                    wsSub, emuSub, manifest, ModBackendHelpers.ReadLocalModExtras(inspectDir, primaryFull), IsEnabled: false));
            }
        }
        return result.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, ModInstallOptions options, IProgress<string>? progress, CancellationToken ct = default)
    {
        var paths = session.WorkshopPaths!;
        string modId, sourcePath;
        bool isDir, isTemp = false;
        RichWorkshopMetadata? meta = null;

        if (WorkshopDownloader.TryExtractWorkshopId(target, out var workshopId))
        {
            modId = string.IsNullOrWhiteSpace(options.ExplicitId) ? workshopId : options.ExplicitId;
            var appIdToUse = !string.IsNullOrWhiteSpace(options.OverrideAppId) ? options.OverrideAppId : paths.AppId;

            if (options.Offline)
            {
                if (appIdToUse == "0") throw new InvalidOperationException("离线模式无法确定 AppID。");
                var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId)
                    ?? throw new FileNotFoundException($"本地缓存未找到: {workshopId}");
                (sourcePath, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(cached);
            }
            else
            {
                meta = await SteamWorkshopClient.FetchRichSingleAsync(workshopId, ModEngine.OnWorkshopMetadataFetched, ct);
                appIdToUse = appIdToUse != "0" ? appIdToUse : meta?.ConsumerAppId ?? throw new InvalidOperationException("无法确定 AppID。");
                if (paths.AppId == "0") paths = GamePaths.TryResolveFromAnyPath(paths.GameRootDir, appIdToUse) ?? paths;
                paths.EnsureDirectories();
                try
                {
                    (sourcePath, isDir, isTemp) = await SteamWorkshopClient.DownloadModQuietAsync(appIdToUse, workshopId, meta, progress, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId);
                    if (cached is null) throw;
                    progress?.Report($"[警告] 在线下载失败（{ex.Message}），已改用本地缓存: {cached}");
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
            modId = string.IsNullOrWhiteSpace(options.ExplicitId)
                ? ModZipHelper.GenerateDeterministicLocalId(Path.GetFileName(sourcePath))
                : options.ExplicitId;
        }

        try
        {
            var wsDestDir = Path.Combine(paths.WorkshopContentDir, modId);
            var emuDestDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;
            long totalSize;
            string primaryFilename;
            string title = meta?.Title ?? Path.GetFileNameWithoutExtension(sourcePath);

            if (paths.AppId == "1942280")
            {
                ModBackendHelpers.ValidatePackageSafety(sourcePath, isDir, options.Force, allowDll: false, progress);
                var (preparedZip, manifest, isPreparedTemp) = ModZipHelper.PrepareZip(sourcePath);
                try
                {
                    var zipName = manifest is not null ? $"{FileOps.SanitizeFileName(manifest.FullId)}.zip" : $"{modId}.zip";
                    FileOps.CopySingleFileSafe(preparedZip, wsDestDir, zipName);
                    if (emuDestDir is not null) FileOps.CopySingleFileSafe(preparedZip, emuDestDir, zipName);
                    totalSize = new FileInfo(preparedZip).Length;
                    primaryFilename = zipName;
                    title = meta?.Title ?? manifest?.FullId ?? Path.GetFileNameWithoutExtension(zipName);
                }
                finally { if (isPreparedTemp && File.Exists(preparedZip)) File.Delete(preparedZip); }
            }
            else if (isDir)
            {
                FileOps.CopyDirectorySafe(sourcePath, wsDestDir);
                if (emuDestDir is not null) FileOps.CopyDirectorySafe(sourcePath, emuDestDir);
                (totalSize, primaryFilename) = FileOps.MeasureDirectory(wsDestDir);
            }
            else
            {
                var fileName = Path.GetFileName(sourcePath);
                FileOps.CopySingleFileSafe(sourcePath, wsDestDir, fileName);
                if (emuDestDir is not null) FileOps.CopySingleFileSafe(sourcePath, emuDestDir, fileName);
                totalSize = new FileInfo(sourcePath).Length;
                primaryFilename = fileName;
            }

            if (paths.SteamSettingsDir is not null)
                ModsJsonManager.UpsertMod(paths.ModsJsonPath, modId, title, primaryFilename, totalSize, meta?.TimeCreated, meta?.TimeUpdated, backupDir: paths.BackupsDir);

            var staleDisabled = Path.Combine(session.DisabledRootDir, FileOps.SanitizeFileName(modId));
            if (Directory.Exists(staleDisabled)) Directory.Delete(staleDisabled, true);

            FileOps.PruneOldBackups(paths);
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

    public void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        var paths = session.WorkshopPaths!;
        var disabledDir = Path.Combine(session.DisabledRootDir, FileOps.SanitizeFileName(modId));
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
            if (hasWs) FileOps.MoveDirectorySafe(wsDir, Path.Combine(disabledDir, "ws"));
            if (hasEmu) FileOps.MoveDirectorySafe(emuDir!, Path.Combine(disabledDir, "emu"));
            ModBackendHelpers.WriteTrashMeta(disabledDir, modId, removedEntry, "disabled");
            FileOps.PruneOldBackups(paths);
            progress?.Report($"[已禁用] {modId}");
        }
        else
        {
            if (!Directory.Exists(disabledDir)) throw new DirectoryNotFoundException($"找不到已禁用的 Mod: {modId}");
            paths.EnsureDirectories();
            var meta = ModBackendHelpers.ReadTrashMeta(disabledDir);
            var wsSrc = Path.Combine(disabledDir, "ws");
            var emuSrc = Path.Combine(disabledDir, "emu");
            var actualSrc = FileOps.HasFiles(wsSrc) ? wsSrc : (FileOps.HasFiles(emuSrc) ? emuSrc : null);
            if (actualSrc is null) throw new FileNotFoundException($"禁用目录内无有效文件: {modId}");

            var wsDst = Path.Combine(paths.WorkshopContentDir, modId);
            FileOps.CopyDirectorySafe(FileOps.HasFiles(wsSrc) ? wsSrc : actualSrc, wsDst);
            if (paths.SteamSettingsDir is not null)
            {
                var emuDst = Path.Combine(paths.EmuModsDir, modId);
                FileOps.CopyDirectorySafe(FileOps.HasFiles(emuSrc) ? emuSrc : actualSrc, emuDst);
                var (size, primary) = FileOps.MeasureDirectory(wsDst);
                var recPrimary = meta.Entry?["primary_filename"]?.ToString();
                if (!string.IsNullOrWhiteSpace(recPrimary) && File.Exists(Path.Combine(wsDst, recPrimary))) primary = recPrimary;
                ModsJsonManager.UpsertMod(paths.ModsJsonPath, modId, meta.Title ?? modId, primary, size, preservedEntry: meta.Entry, backupDir: paths.BackupsDir);
            }
            Directory.Delete(disabledDir, true);
            FileOps.PruneOldBackups(paths);
            progress?.Report($"[已启用] {modId}");
        }
    }

    public void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null)
    {
        var paths = session.WorkshopPaths!;
        if (isEnabled)
        {
            if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
                ModsJsonManager.RemoveMod(paths.ModsJsonPath, modId, out _, paths.BackupsDir);
            var wsDir = Path.Combine(paths.WorkshopContentDir, modId);
            var emuDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;
            if (Directory.Exists(wsDir)) fileOps.DeleteDirectory(wsDir, sendToRecycleBin: true);
            if (emuDir is not null && Directory.Exists(emuDir)) fileOps.DeleteDirectory(emuDir, sendToRecycleBin: true);
        }
        else
        {
            var disabledDir = Path.Combine(session.DisabledRootDir, FileOps.SanitizeFileName(modId));
            if (Directory.Exists(disabledDir)) fileOps.DeleteDirectory(disabledDir, sendToRecycleBin: true);
        }
        FileOps.PruneOldBackups(paths);
        progress?.Report($"[已删除] {modId} 已移入回收站。");
    }

    public DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        var items = new List<DiagnosticItem>();
        int issues = 0, fixedCount = 0;
        var paths = session.WorkshopPaths;
        if (paths is null) return new DiagnosticReport(0, 0, items);

        if (paths.HasColdClientIni && !paths.UsesColdClientLoader)
        {
            issues++;
            items.Add(new DiagnosticItem(DiagSeverity.Warning, "Loader", "未识别 ColdClientLoader", "检测到 steamclient64.ini 但未匹配到加载器"));
        }

        if (paths.SteamSettingsDir is not null)
        {
            if (!ModsJsonManager.TryValidate(paths.ModsJsonPath, out var parsed, out var jsonErr) || parsed is null)
            {
                issues++;
                items.Add(new DiagnosticItem(DiagSeverity.Error, "mods.json", "mods.json 无效或缺失", jsonErr ?? "Missing"));
                if (doFix && ModsJsonManager.RestoreBackup(paths.ModsJsonPath, paths.BackupsDir, false) is { } restoredFrom)
                {
                    fixedCount++;
                    items.Add(new DiagnosticItem(DiagSeverity.Fixed, "mods.json", "已从备份恢复 mods.json", restoredFrom));
                    parsed = ModsJsonManager.Load(paths.ModsJsonPath);
                }
                else
                {
                    parsed = new JsonObject();
                }
            }
            else
            {
                items.Add(new DiagnosticItem(DiagSeverity.Ok, "mods.json", "mods.json 格式合法", $"{parsed.Count} 条记录"));
            }

            var wsIds = Directory.Exists(paths.WorkshopContentDir)
                ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var emuIds = Directory.Exists(paths.EmuModsDir)
                ? Directory.GetDirectories(paths.EmuModsDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var allIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in parsed.Select(kv => kv.Key)) allIds.Add(k);
            foreach (var k in wsIds) allIds.Add(k);
            foreach (var k in emuIds) allIds.Add(k);

            bool dirty = false;
            foreach (var id in allIds)
            {
                var wsDir = Path.Combine(paths.WorkshopContentDir, id);
                var emuDir = Path.Combine(paths.EmuModsDir, id);
                bool wsOk = FileOps.HasFiles(wsDir), emuOk = FileOps.HasFiles(emuDir), inJson = parsed.ContainsKey(id);

                if (!wsOk && !emuOk)
                {
                    issues++;
                    items.Add(new DiagnosticItem(DiagSeverity.Warning, "Sync", $"死记录 {id}", "双目录均无文件"));
                    if (doFix && inJson)
                    {
                        parsed.Remove(id);
                        dirty = true;
                        fixedCount++;
                        items.Add(new DiagnosticItem(DiagSeverity.Fixed, "Sync", $"已清理死链接 {id}", "从 mods.json 移除"));
                    }
                    continue;
                }

                if (wsOk && !emuOk)
                {
                    issues++;
                    items.Add(new DiagnosticItem(DiagSeverity.Warning, "Sync", $"{id} 未同步到 steam_settings", wsDir));
                    if (doFix)
                    {
                        FileOps.CopyDirectorySafe(wsDir, emuDir);
                        emuOk = true;
                        fixedCount++;
                        items.Add(new DiagnosticItem(DiagSeverity.Fixed, "Sync", $"已同步 {id} 到 emu", emuDir));
                    }
                }
                else if (!wsOk && emuOk)
                {
                    issues++;
                    items.Add(new DiagnosticItem(DiagSeverity.Warning, "Sync", $"{id} 未同步到 workshop", emuDir));
                    if (doFix)
                    {
                        FileOps.CopyDirectorySafe(emuDir, wsDir);
                        wsOk = true;
                        fixedCount++;
                        items.Add(new DiagnosticItem(DiagSeverity.Fixed, "Sync", $"已同步 {id} 到 workshop", wsDir));
                    }
                }

                var (size, primary) = FileOps.MeasureDirectory(wsOk ? wsDir : emuDir);
                if (!inJson)
                {
                    issues++;
                    items.Add(new DiagnosticItem(DiagSeverity.Warning, "mods.json", $"{id} 漏登记", primary));
                    if (doFix)
                    {
                        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        parsed[id] = new JsonObject
                        {
                            ["title"] = id,
                            ["primary_filename"] = primary,
                            ["total_files_sizes"] = size,
                            ["time_added"] = now,
                            ["time_created"] = now,
                            ["time_updated"] = now
                        };
                        dirty = true;
                        fixedCount++;
                        items.Add(new DiagnosticItem(DiagSeverity.Fixed, "mods.json", $"已补登记 {id}", primary));
                    }
                }
            }
            if (dirty) ModsJsonManager.Save(paths.ModsJsonPath, parsed, paths.BackupsDir);
        }

        if (session.IsBrotato)
        {
            var godotLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brotato", "logs", "godot.log");
            if (File.Exists(godotLog))
            {
                bool locked = false;
                try
                {
                    using var fs = new FileStream(godotLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    locked = sr.ReadToEnd().Contains("Mods are currently disabled", StringComparison.OrdinalIgnoreCase);
                }
                catch { }

                if (locked)
                {
                    issues++;
                    items.Add(new DiagnosticItem(DiagSeverity.Error, "Brotato", "godot.log 包含 Mod 禁用锁", "CrashReporter 误判"));
                    if (doFix)
                    {
                        int archived = FileOps.ArchiveBrotatoGodotLogs();
                        fixedCount += archived;
                        if (archived > 0)
                            items.Add(new DiagnosticItem(DiagSeverity.Fixed, "Brotato", $"已归档 {archived} 个旧 godot.log", "重启游戏即可恢复"));
                    }
                }
            }
        }

        if (doFix) FileOps.PruneOldBackups(paths);
        return new DiagnosticReport(issues, fixedCount, items);
    }

    public void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
    {
        if (session.IsBrotato && !keepLogs)
        {
            int archived = FileOps.ArchiveBrotatoGodotLogs();
            if (archived > 0) progress?.Report($"[保护] 已归档 {archived} 个旧 godot*.log，避免 Brotato CrashReporter 误判禁用 Mod。");
        }
        ModBackendHelpers.LaunchStandard(session, progress);
    }

    public static (int Changed, int Skipped) FixCompatibility(
        GameSession session, IEnumerable<string> modIds, string gameVer, string? mlVer, bool force, IProgress<string>? progress = null)
    {
        if (session.WorkshopPaths is null) return (0, modIds.Count());
        var paths = session.WorkshopPaths;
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
                catch (Exception ex)
                {
                    progress?.Report($"[错误] 修补 [{id}] 失败: {ex.Message}");
                }
            }
        }
        return (changed, skipped);
    }
}