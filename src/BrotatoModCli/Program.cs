using WorkshopStudio.Core.Infrastructure;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrotatoModCli;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

try
{
    var cmd = args[0].ToLowerInvariant();
    var rest = args.Skip(1).ToArray();

    switch (cmd)
    {
        case "init": HandleInit(rest); break;
        case "info": HandleInfo(rest); break;
        case "doctor": HandleDoctor(rest); break;
        case "install": case "add": case "i": await HandleInstallAsync(rest); break;
        case "list": case "ls": HandleList(rest); break;
        case "cache": HandleCache(rest); break;
        case "remove": case "rm": case "uninstall": HandleRemove(rest); break;
        case "trash": HandleTrash(rest); break;
        case "restore": HandleRestore(rest); break;
        case "fix-compat": HandleFixCompat(rest); break;
        case "run": HandleRun(rest); break;
        default: Console.Error.WriteLine($"未知指令: {cmd}"); PrintHelp(); return 1;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[错误] {ex.Message}");
    return 1;
}

static void PrintHelp()
{
    Console.WriteLine("""
        通用 Steam 创意工坊 Mod CLI (适配 Goldberg gbe_fork + 各类单机重打包游戏)

        用法 (未加 PATH 时用 dotnet run -- <指令>):
          init <游戏目录或exe> [steamcmd路径]        绑定当前要操作的游戏
          info [--game <路径>]                       检测游戏的模拟器类型、AppID、启动器与工坊路径
          doctor [--fix] [--force] [--game <路径>]   诊断并可选修复 mods.json、双目录同步与日志误判锁
          install <工坊ID|URL|本地zip|本地文件夹> [--offline] [--force] [--id <数字ID>] [--appid <AppID>]
          list [--game <路径>]                       列出已安装 Mod 及双目录/文件状态
          cache [--game <路径>]                      查看 SteamCMD 本地缓存中的 Mod
          remove <ModID|名称> [--force]              安全卸载 Mod（移入 _bmod_trash，可恢复）
          trash [--game <路径>]                      查看回收站内可恢复的 Mod
          restore <ModID|all|mods.json> [--original] [--force]  恢复回收站 Mod 或还原 mods.json 备份
          fix-compat <ModID|all> [--game-ver 1.2.0.7] [--ml-ver <版本>] [--force]
          run [--keep-logs] [--game <路径>]          启动游戏（自动调用 ColdClientLoader，并规避 Brotato 误判）
        """);
}

static void HandleInit(string[] args)
{
    if (args.Length == 0) throw new ArgumentException("请提供游戏目录或主程序 exe 路径");
    var paths = GamePaths.TryResolveFromAnyPath(args[0])
        ?? throw new DirectoryNotFoundException($"无法识别游戏目录: {args[0]}");

    var oldCfg = GamePaths.LoadConfig();
    GamePaths.SaveConfig(new AppConfig(paths.GameRootDir, args.Length > 1 ? args[1] : oldCfg.SteamCmdPath));
    paths.EnsureDirectories();
    PrintGameInfo(paths);
}

static void HandleInfo(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    PrintGameInfo(paths);
}

static void PrintGameInfo(GamePaths paths)
{
    Console.WriteLine($"游戏根目录:     {paths.GameRootDir}");
    Console.WriteLine($"识别 AppID:     {paths.AppId}");
    Console.WriteLine($"破解/模拟器:    {paths.EmulatorType}");
    Console.WriteLine($"steam_settings: {paths.SteamSettingsDir ?? "(未找到，此游戏可能不是 Goldberg 封装)"}");
    Console.WriteLine($"Workshop 目录:  {paths.WorkshopContentDir}");
    Console.WriteLine($"启动程序:       {paths.LauncherExePath ?? "(未识别)"}{(paths.UsesColdClientLoader ? " [ColdClientLoader]" : "")}");
    if (!string.IsNullOrWhiteSpace(paths.DirectGameExePath) &&
        !string.IsNullOrWhiteSpace(paths.LauncherExePath) &&
        !Path.GetFullPath(paths.DirectGameExePath).Equals(Path.GetFullPath(paths.LauncherExePath), StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine($"游戏本体:       {paths.DirectGameExePath}");
    }
    if (paths.HasColdClientIni && !paths.UsesColdClientLoader)
        Console.WriteLine("[警告] 检测到 steamclient64.ini 但未识别到 ColdClientLoader，直接启动游戏本体可能导致 Mod 不加载！");
}

static async Task HandleInstallAsync(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定工坊 ID、URL 或本地文件/目录");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    bool force = options.ContainsKey("force");
    bool offline = options.ContainsKey("offline");
    EnsureGameNotRunning(paths, force);

    var target = positional[0];
    options.TryGetValue("id", out var explicitId);

    string modId;
    string sourcePath;
    bool isDir;
    bool isTemp = false;
    WorkshopItemMetadata? meta = null;

    if (WorkshopDownloader.TryExtractWorkshopId(target, out var workshopId))
    {
        modId = explicitId ?? workshopId;
        var appIdToUse = paths.AppId;

        if (offline)
        {
            if (appIdToUse == "0")
                throw new InvalidOperationException("离线模式无法确定 AppID，请补充 --appid <数字>");
            var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId)
                ?? throw new FileNotFoundException($"本地 SteamCMD 缓存中未找到 Mod: {workshopId}");
            Console.WriteLine($"[离线模式] 使用本地缓存: {cached}");
            (sourcePath, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(cached);
        }
        else
        {
            meta = await WorkshopDownloader.FetchMetadataAsync(workshopId);
            appIdToUse = paths.AppId != "0" ? paths.AppId : meta?.ConsumerAppId
                ?? throw new InvalidOperationException("无法确定该游戏的 AppID，请补充参数 --appid <数字>");

            if (meta is not null)
            {
                if (paths.AppId != "0" && meta.ConsumerAppId is not null && meta.ConsumerAppId != paths.AppId)
                    Console.WriteLine($"[警告] 该工坊物品属于 AppID {meta.ConsumerAppId}，与当前游戏 {paths.AppId} 不一致！");
                Console.WriteLine($"找到工坊 Mod: {meta.Title} (ID: {modId}, AppID: {appIdToUse})");
            }

            if (paths.AppId == "0") paths = GamePaths.Resolve(options.GetValueOrDefault("game"), appIdToUse);
            paths.EnsureDirectories();

            try
            {
                (sourcePath, isDir, isTemp) = await WorkshopDownloader.DownloadModAsync(appIdToUse, workshopId, meta);
            }
            catch (Exception ex)
            {
                var cached = WorkshopDownloader.FindCachedSteamCmdFolder(appIdToUse, workshopId);
                if (cached is null) throw;
                Console.WriteLine($"[警告] 在线下载失败（{ex.Message}），已改用本地 SteamCMD 缓存: {cached}");
                (sourcePath, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(cached);
                isTemp = false;
            }
        }

        if (paths.AppId == "0") paths = GamePaths.Resolve(options.GetValueOrDefault("game"), appIdToUse);
        paths.EnsureDirectories();
    }
    else
    {
        paths.EnsureDirectories();
        sourcePath = Path.GetFullPath(target);
        isDir = Directory.Exists(sourcePath);
        if (!isDir && !File.Exists(sourcePath)) throw new FileNotFoundException($"找不到路径: {sourcePath}");
        modId = explicitId ?? ModZipHelper.GenerateDeterministicLocalId(Path.GetFileName(sourcePath));
    }

    try
    {
        var wsDestDir = Path.Combine(paths.WorkshopContentDir, modId);
        var emuDestDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;

        if (Directory.Exists(wsDestDir) || (emuDestDir is not null && Directory.Exists(emuDestDir)))
            BackupExistingToTrash(paths, modId, "pre_overwrite", TryGetModsJsonEntry(paths, modId));

        long totalSize;
        string primaryFilename;
        string title = meta?.Title ?? Path.GetFileNameWithoutExtension(sourcePath);

        if (paths.AppId == "1942280")
        {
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
            finally
            {
                if (isPreparedTemp && File.Exists(preparedZip)) File.Delete(preparedZip);
            }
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
        {
            ModsJsonManager.UpsertMod(
                paths.ModsJsonPath, modId, title, primaryFilename, totalSize,
                meta?.TimeCreated, meta?.TimeUpdated, backupDir: paths.BackupsDir);
        }

        Console.WriteLine($"[成功] 已安装: {title} (ID: {modId})");
        Console.WriteLine($"       工坊路径: {wsDestDir}");
        if (emuDestDir is not null) Console.WriteLine($"       模拟路径: {emuDestDir}");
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

static void HandleList(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    Console.WriteLine($"当前游戏 AppID: {paths.AppId} ({paths.GameRootDir})\n");

    if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
    {
        if (!ModsJsonManager.TryValidate(paths.ModsJsonPath, out var modsJson, out var err) || modsJson is null)
        {
            Console.WriteLine($"[错误] mods.json 损坏或无法解析: {err}");
            Console.WriteLine("       可运行: dotnet run -- restore mods.json --original");
            return;
        }

        if (modsJson.Count == 0) { Console.WriteLine("mods.json 为空。"); return; }

        int warnings = 0;
        foreach (var kv in modsJson)
        {
            var id = kv.Key;
            var title = kv.Value?["title"]?.ToString() ?? "(无标题)";
            var primary = kv.Value?["primary_filename"]?.ToString() ?? "";
            var wsDir = Path.Combine(paths.WorkshopContentDir, id);
            var emuDir = Path.Combine(paths.EmuModsDir, id);

            bool wsOk = HasFiles(wsDir);
            bool emuOk = HasFiles(emuDir);
            bool fileOk = !string.IsNullOrEmpty(primary) &&
                          (File.Exists(Path.Combine(wsDir, primary)) || File.Exists(Path.Combine(emuDir, primary)));

            if (!wsOk || !emuOk || (!string.IsNullOrEmpty(primary) && !fileOk)) warnings++;
            var fileState = string.IsNullOrEmpty(primary) ? "未指定" : (fileOk ? "正常" : $"缺失({primary})");
            Console.WriteLine($"- [{id}] {title} | workshop:{(wsOk ? "正常" : "缺失")} | emu:{(emuOk ? "正常" : "缺失")} | 主文件:{fileState}");
        }

        if (warnings > 0)
            Console.WriteLine($"\n[提示] 发现 {warnings} 个异常项，建议运行: dotnet run -- doctor");
        return;
    }

    if (Directory.Exists(paths.WorkshopContentDir))
    {
        foreach (var dir in Directory.GetDirectories(paths.WorkshopContentDir))
            Console.WriteLine($"- [{Path.GetFileName(dir)}] {dir}");
    }
}

static void HandleCache(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    var cached = WorkshopDownloader.ListCachedMods(paths.AppId);

    if (cached.Count == 0)
    {
        Console.WriteLine($"SteamCMD 缓存为空 (AppID: {paths.AppId})。");
        return;
    }

    Console.WriteLine($"SteamCMD 本地缓存 (AppID: {paths.AppId}, 共 {cached.Count} 个):\n");
    foreach (var item in cached)
    {
        bool installed = HasFiles(Path.Combine(paths.WorkshopContentDir, item.ModId));
        var mb = (item.SizeBytes / 1024d / 1024d).ToString("F2", CultureInfo.InvariantCulture);
        Console.WriteLine($"- [{item.ModId}] {mb} MB | {(installed ? "已安装" : "未安装 (可用 install " + item.ModId + " --offline 恢复)")}");
    }
}

static void HandleRemove(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 Mod ID 或名称");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    EnsureGameNotRunning(paths, options.ContainsKey("force"));

    var query = positional[0];
    string? targetId = query;
    JsonObject? removedEntry = null;

    if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
    {
        var modsJson = ModsJsonManager.Load(paths.ModsJsonPath);
        if (!modsJson.ContainsKey(query))
        {
            targetId = modsJson.FirstOrDefault(kv =>
                (kv.Value?["title"]?.ToString() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)).Key;
        }
        if (targetId is null) throw new KeyNotFoundException($"找不到匹配 '{query}' 的 Mod");
        ModsJsonManager.RemoveMod(paths.ModsJsonPath, targetId, out removedEntry, paths.BackupsDir);
    }

    var trashEntry = MoveToTrash(paths, targetId, removedEntry);
    Console.WriteLine($"[成功] 已安全卸载 Mod: {targetId}");
    if (trashEntry is not null)
        Console.WriteLine($"       已备份至回收站: {trashEntry} (可用 restore {targetId} 恢复)");
}

static void HandleTrash(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));

    if (!Directory.Exists(paths.TrashDir))
    {
        Console.WriteLine("回收站为空。");
        return;
    }

    var entries = Directory.GetDirectories(paths.TrashDir)
        .OrderByDescending(Directory.GetLastWriteTimeUtc)
        .ToList();

    if (entries.Count == 0)
    {
        Console.WriteLine("回收站为空。");
        return;
    }

    Console.WriteLine($"回收站 ({paths.TrashDir}):\n");
    foreach (var dir in entries)
    {
        var meta = ReadTrashMeta(dir);
        var when = meta.RemovedAt ?? Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        bool hasWs = HasFiles(Path.Combine(dir, "ws"));
        bool hasEmu = HasFiles(Path.Combine(dir, "emu"));
        Console.WriteLine($"- [{meta.ModId ?? Path.GetFileName(dir)}] {meta.Title ?? "(未知)"} | 时间:{when} | ws:{(hasWs ? "有" : "无")} emu:{(hasEmu ? "有" : "无")}");
    }
}

static void HandleRestore(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 ModID、all 或 mods.json");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    EnsureGameNotRunning(paths, options.ContainsKey("force"));

    var target = positional[0];
    bool useOriginal = options.ContainsKey("original");

    if (target.Equals("mods.json", StringComparison.OrdinalIgnoreCase))
    {
        if (paths.SteamSettingsDir is null) throw new InvalidOperationException("未找到 steam_settings 目录");
        var restoredFrom = ModsJsonManager.RestoreBackup(paths.ModsJsonPath, paths.BackupsDir, useOriginal);
        if (restoredFrom is null) throw new FileNotFoundException("未找到可用的 mods.json 备份文件");
        Console.WriteLine($"[成功] 已从备份还原 mods.json: {restoredFrom}");
        return;
    }

    if (!Directory.Exists(paths.TrashDir))
        throw new DirectoryNotFoundException("回收站为空，没有可恢复的 Mod。");

    var allTrash = Directory.GetDirectories(paths.TrashDir)
        .Select(dir => (Dir: dir, Meta: ReadTrashMeta(dir)))
        .Where(x => x.Meta.ModId is not null)
        .OrderByDescending(x => Directory.GetLastWriteTimeUtc(x.Dir))
        .ToList();

    var targets = target.Equals("all", StringComparison.OrdinalIgnoreCase)
        ? allTrash.GroupBy(x => x.Meta.ModId!).Select(g => g.First()).ToList()
        : allTrash.Where(x => x.Meta.ModId!.Equals(target, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();

    if (targets.Count == 0)
        throw new KeyNotFoundException($"回收站里找不到 Mod: {target}");

    paths.EnsureDirectories();
    foreach (var (dir, meta) in targets)
    {
        var modId = meta.ModId!;
        var wsSrc = Path.Combine(dir, "ws");
        var emuSrc = Path.Combine(dir, "emu");
        var actualSrc = HasFiles(wsSrc) ? wsSrc : (HasFiles(emuSrc) ? emuSrc : null);
        if (actualSrc is null)
        {
            Console.WriteLine($"[跳过] 回收站条目 {modId} 内没有文件。");
            continue;
        }

        var wsDst = Path.Combine(paths.WorkshopContentDir, modId);
        CopyDirectorySafe(HasFiles(wsSrc) ? wsSrc : actualSrc, wsDst);

        if (paths.SteamSettingsDir is not null)
        {
            var emuDst = Path.Combine(paths.EmuModsDir, modId);
            CopyDirectorySafe(HasFiles(emuSrc) ? emuSrc : actualSrc, emuDst);

            var (size, primary) = MeasureDirectory(wsDst);
            var title = meta.Title ?? modId;
            if (meta.Entry is not null && !string.IsNullOrWhiteSpace(meta.Entry["primary_filename"]?.ToString()))
            {
                var p = meta.Entry["primary_filename"]!.ToString();
                if (File.Exists(Path.Combine(wsDst, p))) primary = p;
            }

            ModsJsonManager.UpsertMod(
                paths.ModsJsonPath, modId, title, primary, size, preservedEntry: meta.Entry, backupDir: paths.BackupsDir);
        }

        Directory.Delete(dir, recursive: true);
        Console.WriteLine($"[成功] 已恢复 Mod: [{modId}] {meta.Title}");
    }
}

static void HandleDoctor(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    bool doFix = options.ContainsKey("fix");
    bool force = options.ContainsKey("force");

    if (doFix) EnsureGameNotRunning(paths, force);

    Console.WriteLine("=== 游戏环境检查 ===");
    PrintGameInfo(paths);

    var running = paths.GetRunningGameProcesses();
    if (running.Count > 0)
        Console.WriteLine($"\n[提示] 检测到游戏正在运行: {string.Join(", ", running)}（建议退出后再做增删改）");

    if (paths.AllSteamSettings.Count > 1)
    {
        Console.WriteLine("\n[信息] 检测到多个 steam_settings 目录，已按置信度自动选中最高分:");
        foreach (var s in paths.AllSteamSettings)
        {
            var mark = s.Path.Equals(paths.SteamSettingsDir, StringComparison.OrdinalIgnoreCase) ? " [当前选中]" : "";
            Console.WriteLine($"  - ({s.Score}分) {s.Path}{mark} | 依据: {s.Reason}");
        }
    }

    int issues = 0;
    int fixedCount = 0;

    if (paths.SteamSettingsDir is null)
    {
        Console.WriteLine("\n[警告] 未找到 steam_settings 目录，无法校验 mods.json。");
        return;
    }

    Console.WriteLine("\n=== mods.json 检查 ===");
    JsonObject modsJson;
    if (!ModsJsonManager.TryValidate(paths.ModsJsonPath, out var parsed, out var jsonErr) || parsed is null)
    {
        issues++;
        Console.WriteLine($"[错误] mods.json 无效或缺失: {jsonErr}");
        Console.WriteLine($"       mods.json.bak 存在: {File.Exists(paths.ModsJsonPath + ".bak")}");
        if (doFix)
        {
            var restored = ModsJsonManager.RestoreBackup(paths.ModsJsonPath, paths.BackupsDir, useOriginal: false);
            if (restored is not null)
            {
                Console.WriteLine($"[已修复] 已从备份还原: {restored}");
                fixedCount++;
                parsed = ModsJsonManager.Load(paths.ModsJsonPath);
            }
            else
            {
                parsed = new JsonObject();
            }
        }
        else
        {
            parsed = new JsonObject();
        }
    }
    else
    {
        Console.WriteLine($"[正常] mods.json 格式合法，共 {parsed.Count} 条记录");
    }
    modsJson = parsed;

    var wsIds = Directory.Exists(paths.WorkshopContentDir)
        ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    var emuIds = Directory.Exists(paths.EmuModsDir)
        ? Directory.GetDirectories(paths.EmuModsDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    var allIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var k in modsJson.Select(kv => kv.Key)) allIds.Add(k);
    foreach (var k in wsIds) allIds.Add(k);
    foreach (var k in emuIds) allIds.Add(k);

    bool jsonDirty = false;
    Console.WriteLine("\n=== Mod 一致性检查 ===");
    foreach (var id in allIds)
    {
        var wsDir = Path.Combine(paths.WorkshopContentDir, id);
        var emuDir = Path.Combine(paths.EmuModsDir, id);
        bool inJson = modsJson.ContainsKey(id);
        bool wsOk = HasFiles(wsDir);
        bool emuOk = HasFiles(emuDir);

        if (!wsOk && !emuOk)
        {
            issues++;
            var title = inJson ? modsJson[id]?["title"]?.ToString() : "(空目录)";
            Console.WriteLine($"[缺失] {id} ({title}): workshop 与 steam_settings/mods 均无文件");
            if (WorkshopDownloader.FindCachedSteamCmdFolder(paths.AppId, id) is not null)
                Console.WriteLine($"       -> 在 SteamCMD 缓存中找到留存! 可执行: dotnet run -- install {id} --offline");
            if (doFix && inJson)
            {
                modsJson.Remove(id);
                jsonDirty = true;
                fixedCount++;
                Console.WriteLine($"       [已修复] 已从 mods.json 移除死链接 {id}（原文件已备份）");
            }
            continue;
        }

        if (wsOk && !emuOk)
        {
            issues++;
            Console.WriteLine($"[不同步] {id}: 仅 workshop 有文件，steam_settings/mods 缺失");
            if (doFix)
            {
                CopyDirectorySafe(wsDir, emuDir);
                emuOk = true;
                fixedCount++;
                Console.WriteLine($"       [已修复] 已同步到 {emuDir}");
            }
        }
        else if (!wsOk && emuOk)
        {
            issues++;
            Console.WriteLine($"[不同步] {id}: 仅 steam_settings/mods 有文件，workshop 缺失");
            if (doFix)
            {
                CopyDirectorySafe(emuDir, wsDir);
                wsOk = true;
                fixedCount++;
                Console.WriteLine($"       [已修复] 已同步到 {wsDir}");
            }
        }

        var inspectDir = wsOk ? wsDir : emuDir;
        var (size, detectedPrimary) = MeasureDirectory(inspectDir);

        if (!inJson)
        {
            issues++;
            Console.WriteLine($"[漏登记] {id}: 磁盘存在 ({detectedPrimary})，但不在 mods.json 中");
            if (doFix)
            {
                var title = id;
                if (detectedPrimary.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var manifest = ModZipHelper.TryReadManifestFromZip(Path.Combine(inspectDir, detectedPrimary));
                    if (manifest is not null) title = manifest.FullId;
                }
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                modsJson[id] = new JsonObject
                {
                    ["title"] = title,
                    ["primary_filename"] = detectedPrimary,
                    ["total_files_sizes"] = size,
                    ["time_added"] = now,
                    ["time_created"] = now,
                    ["time_updated"] = now
                };
                jsonDirty = true;
                fixedCount++;
                Console.WriteLine($"       [已修复] 已补登记到 mods.json ({title})");
            }
            continue;
        }

        var recordedPrimary = modsJson[id]?["primary_filename"]?.ToString() ?? "";
        if (!string.IsNullOrEmpty(recordedPrimary) && !File.Exists(Path.Combine(inspectDir, recordedPrimary)))
        {
            issues++;
            Console.WriteLine($"[主文件不匹配] {id}: mods.json 写的是 '{recordedPrimary}'，实际找到 '{detectedPrimary}'");
            if (doFix && modsJson[id] is JsonObject entryObj && !string.IsNullOrEmpty(detectedPrimary))
            {
                entryObj["primary_filename"] = detectedPrimary;
                entryObj["total_files_sizes"] = size;
                jsonDirty = true;
                fixedCount++;
                Console.WriteLine($"       [已修复] 已更新 primary_filename -> {detectedPrimary}");
            }
        }
    }

    if (jsonDirty)
        ModsJsonManager.Save(paths.ModsJsonPath, modsJson, paths.BackupsDir);

    if (Directory.Exists(paths.TrashDir))
    {
        var trashCount = Directory.GetDirectories(paths.TrashDir).Length;
        if (trashCount > 0)
            Console.WriteLine($"\n[提示] 回收站内有 {trashCount} 个已备份的 Mod，可运行 dotnet run -- trash 查看。");
    }

    if (paths.AppId == "1942280")
    {
        var brotatoAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brotato");
        var logsDir = Path.Combine(brotatoAppData, "logs");

        bool hasDisabledFlag = false;
        int modErrorLines = 0;

        if (Directory.Exists(logsDir))
        {
            var godotLog = Path.Combine(logsDir, "godot.log");
            if (File.Exists(godotLog))
            {
                var lines = ReadAllLinesShared(godotLog);
                hasDisabledFlag = lines.Any(l => l.Contains("Mods are currently disabled", StringComparison.OrdinalIgnoreCase));
                modErrorLines = lines.Count(l =>
                    l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase) &&
                    l.Contains("mods-unpacked", StringComparison.OrdinalIgnoreCase));

                Console.WriteLine("\n=== Brotato 日志健康检查 (godot.log) ===");
                if (hasDisabledFlag)
                {
                    issues++;
                    Console.WriteLine("[警告] 检测到 'Mods are currently disabled'！（常见原因是 CrashReporter 误判旧日志）");
                }
                if (modErrorLines > 0)
                {
                    Console.WriteLine($"[提示] 检测到 {modErrorLines} 行 mods-unpacked 资源加载报错（可能触发 CrashReporter 误判及主线程掉帧）");
                }
                if (!hasDisabledFlag && modErrorLines == 0)
                    Console.WriteLine("[正常] 未发现 Mod 被禁用或 mods-unpacked 刷屏报错");

                if (doFix && (hasDisabledFlag || modErrorLines > 0))
                {
                    int archived = ArchiveBrotatoGodotLogs();
                    if (archived > 0)
                    {
                        fixedCount++;
                        Console.WriteLine($"[已修复] 已归档 {archived} 个旧 godot*.log，下次用 dotnet run -- run 启动即可恢复");
                    }
                }
            }
        }

        // 只读检查 Brotato 游戏设置中的性能选项
        var settingsFile = FindBrotatoSettingsJson(brotatoAppData);
        if (settingsFile is not null)
        {
            try
            {
                var settings = JsonNode.Parse(File.ReadAllText(settingsFile))?["settings"]?.AsObject();
                if (settings is not null)
                {
                    var fpsHints = new List<string>();
                    if (settings["optimize_end_waves"]?.GetValue<bool>() == false)
                        fpsHints.Add("optimize_end_waves=false（建议打开“优化波次后期”）");
                    if (settings["damage_display"]?.GetValue<bool>() == true)
                        fpsHints.Add("damage_display=true（卡顿时可关闭伤害数字）");
                    if (TryReadDouble(settings["pet_opacity"]) >= 0.99)
                        fpsHints.Add("pet_opacity=1（召唤物多时可调低透明度）");
                    if (TryReadDouble(settings["projectile_opacity"]) >= 0.99)
                        fpsHints.Add("projectile_opacity=1（弹幕多时可调低透明度）");
                    if (TryReadDouble(settings["explosion_opacity"]) >= 0.99)
                        fpsHints.Add("explosion_opacity=1（特效多时可调低透明度）");

                    if (fpsHints.Count > 0)
                    {
                        Console.WriteLine("\n=== Brotato 帧率设置提示 ===");
                        foreach (var hint in fpsHints) Console.WriteLine("  - " + hint);
                    }
                }
            }
            catch { }
        }
    }

    Console.WriteLine(issues == 0
        ? "\n[结果] 未发现异常。"
        : (doFix
            ? $"\n[结果] 共发现 {issues} 处问题，已自动修复 {fixedCount} 处。"
            : $"\n[结果] 共发现 {issues} 处问题。可尝试运行: dotnet run -- doctor --fix"));
}

static void HandleFixCompat(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 Mod ID 或 'all'");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"));
    bool force = options.ContainsKey("force");
    EnsureGameNotRunning(paths, force);

    var gameVer = options.GetValueOrDefault("game-ver") ?? "1.2.0.7";
    var mlVer = options.GetValueOrDefault("ml-ver");

    var targetIds = positional[0].Equals("all", StringComparison.OrdinalIgnoreCase) && Directory.Exists(paths.WorkshopContentDir)
        ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToList()
        : new List<string> { positional[0] };

    var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
    int changed = 0;
    int skipped = 0;

    foreach (var id in targetIds)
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
                        if (Directory.Exists(emuDir))
                            File.Copy(zip, Path.Combine(emuDir, Path.GetFileName(zip)), overwrite: true);
                    }
                    Console.WriteLine($"已更新兼容版本 [{id}] -> {gameVer} (原包已备份)");
                    changed++;
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[警告] 跳过 [{id}] {Path.GetFileName(zip)}: {ex.Message}");
            }
        }
    }

    Console.WriteLine($"完成：修改 {changed} 个，跳过 {skipped} 个（已兼容或无需修改）。");
}

static void HandleRun(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"));
    if (paths.LauncherExePath is null || !File.Exists(paths.LauncherExePath))
        throw new FileNotFoundException("未找到游戏启动程序");

    if (paths.HasColdClientIni && !paths.UsesColdClientLoader)
        Console.WriteLine("[警告] 未识别到 ColdClientLoader，将直接启动游戏本体，可能会导致 Goldberg Mod 无法加载！");

    if (paths.AppId == "1942280" && !options.ContainsKey("keep-logs"))
    {
        int archived = ArchiveBrotatoGodotLogs();
        if (archived > 0)
            Console.WriteLine($"[保护] 已归档 {archived} 个旧 godot*.log，避免 Brotato CrashReporter 误判禁用 Mod。");
    }

    Console.WriteLine($"正在启动: {paths.LauncherExePath}");
    Process.Start(new ProcessStartInfo
    {
        FileName = paths.LauncherExePath,
        WorkingDirectory = Path.GetDirectoryName(paths.LauncherExePath)!,
        UseShellExecute = true
    });
}

static void EnsureGameNotRunning(GamePaths paths, bool force)
{
    var running = paths.GetRunningGameProcesses();
    if (running.Count == 0) return;

    var list = string.Join(", ", running);
    if (force)
    {
        Console.WriteLine($"[警告] 检测到游戏正在运行 ({list})，由于指定了 --force 将继续操作。");
        return;
    }

    throw new InvalidOperationException(
        $"检测到游戏正在运行 ({list})。为避免文件占用或状态错乱，请先关闭游戏后重试（或加 --force 强制执行）。");
}

static int ArchiveBrotatoGodotLogs() => FileOps.ArchiveBrotatoGodotLogs();

static List<string> ReadAllLinesShared(string path)
{
    var lines = new List<string>();
    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var sr = new StreamReader(fs, Encoding.UTF8);
    string? line;
    while ((line = sr.ReadLine()) is not null) lines.Add(line);
    return lines;
}

static string? FindBrotatoSettingsJson(string brotatoAppData)
{
    if (!Directory.Exists(brotatoAppData)) return null;
    try
    {
        return Directory.GetDirectories(brotatoAppData)
            .Select(d => Path.Combine(d, "settings.json"))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }
    catch { return null; }
}

static double TryReadDouble(JsonNode? node)
{
    if (node is null) return -1;
    return double.TryParse(node.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : -1;
}

static JsonObject? TryGetModsJsonEntry(GamePaths paths, string modId)
{
    if (paths.SteamSettingsDir is null || !File.Exists(paths.ModsJsonPath)) return null;
    try
    {
        var root = ModsJsonManager.Load(paths.ModsJsonPath);
        return root[modId] is JsonObject obj ? obj.DeepClone().AsObject() : null;
    }
    catch { return null; }
}

static string? MoveToTrash(GamePaths paths, string modId, JsonObject? removedEntry)
{
    var wsDir = Path.Combine(paths.WorkshopContentDir, modId);
    var emuDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, modId) : null;
    bool hasWs = Directory.Exists(wsDir);
    bool hasEmu = emuDir is not null && Directory.Exists(emuDir);

    if (!hasWs && !hasEmu && removedEntry is null) return null;

    var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
    var trashEntry = Path.Combine(paths.TrashDir, $"{ts}_{SanitizeFileName(modId)}");
    Directory.CreateDirectory(trashEntry);

    if (hasWs) MoveDirectorySafe(wsDir, Path.Combine(trashEntry, "ws"));
    if (hasEmu) MoveDirectorySafe(emuDir!, Path.Combine(trashEntry, "emu"));

    WriteTrashMeta(trashEntry, modId, removedEntry, "removed");
    return trashEntry;
}

static void BackupExistingToTrash(GamePaths paths, string modId, string reason, JsonObject? existingEntry)
{
    var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
    var trashEntry = Path.Combine(paths.TrashDir, $"{ts}_{SanitizeFileName(modId)}_{reason}");
    Directory.CreateDirectory(trashEntry);

    var wsDir = Path.Combine(paths.WorkshopContentDir, modId);
    if (Directory.Exists(wsDir)) CopyDirectorySafe(wsDir, Path.Combine(trashEntry, "ws"));

    if (paths.SteamSettingsDir is not null)
    {
        var emuDir = Path.Combine(paths.EmuModsDir, modId);
        if (Directory.Exists(emuDir)) CopyDirectorySafe(emuDir, Path.Combine(trashEntry, "emu"));
    }

    WriteTrashMeta(trashEntry, modId, existingEntry, reason);
}

static void WriteTrashMeta(string trashEntry, string modId, JsonObject? entry, string reason)
{
    var meta = new JsonObject
    {
        ["mod_id"] = modId,
        ["title"] = entry?["title"]?.ToString() ?? modId,
        ["reason"] = reason,
        ["removed_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        ["mods_json_entry"] = entry?.DeepClone()
    };
    var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    File.WriteAllText(Path.Combine(trashEntry, "meta.json"), meta.ToJsonString(opts), new UTF8Encoding(false));
}

static (string? ModId, string? Title, string? RemovedAt, JsonObject? Entry) ReadTrashMeta(string trashEntry)
{
    var metaPath = Path.Combine(trashEntry, "meta.json");
    if (!File.Exists(metaPath)) return (null, null, null, null);
    try
    {
        var obj = JsonNode.Parse(File.ReadAllText(metaPath))?.AsObject();
        return (
            obj?["mod_id"]?.ToString(),
            obj?["title"]?.ToString(),
            obj?["removed_at"]?.ToString(),
            obj?["mods_json_entry"] as JsonObject
        );
    }
    catch { return (null, null, null, null); }
}

static void MoveDirectorySafe(string srcDir, string dstDir) => FileOps.MoveDirectorySafe(srcDir, dstDir);
static void CopySingleFileSafe(string srcFile, string destDir, string destName) => FileOps.CopySingleFileSafe(srcFile, destDir, destName);
static void CopyDirectorySafe(string srcDir, string destDir) => FileOps.CopyDirectorySafe(srcDir, destDir);
static bool HasFiles(string dir) => FileOps.HasFiles(dir);
static (long TotalSize, string PrimaryFile) MeasureDirectory(string dir) => FileOps.MeasureDirectory(dir);
static string SanitizeFileName(string name) => FileOps.SanitizeFileName(name);

static bool IsBooleanFlag(string name) =>
    name.Equals("fix", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("force", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("original", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("offline", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("keep-logs", StringComparison.OrdinalIgnoreCase);

static (List<string> Positional, Dictionary<string, string> Options) ParseArgs(string[] args)
{
    var pos = new List<string>();
    var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < args.Length; i++)
    {
        var a = args[i];
        if (a.StartsWith("--"))
        {
            var body = a[2..];
            var eqIdx = body.IndexOf('=');
            if (eqIdx > 0)
                opts[body[..eqIdx]] = body[(eqIdx + 1)..];
            else if (IsBooleanFlag(body))
                opts[body] = "true";
            else if (i + 1 < args.Length)
                opts[body] = args[++i];
        }
        else
        {
            pos.Add(a);
        }
    }
    return (pos, opts);
}