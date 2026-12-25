using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrotatoModCli;
using WorkshopStudio.Core.Backends;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

Console.OutputEncoding = Encoding.UTF8;
ModEngine.FileOperations = new TrashFolderFileOperations();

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
        Workshop Studio CLI (统一适配 Goldberg / SMAPI / tModLoader / BepInEx / Unreal ~mods)

        用法:
          init <游戏目录或exe> [steamcmd路径]        绑定当前要操作的游戏
          info [--game <路径>]                       检测游戏的后端类型、AppID、启动器与 Mod 目录
          doctor [--fix] [--force] [--game <路径>]   诊断并可选修复配置、双目录同步与日志误判锁
          install <工坊ID|URL|合集|Thunderstore|本地路径> [--offline] [--force] [--id <ID>] [--appid <AppID>]
          list [--game <路径>]                       列出已安装 Mod 及启用/健康状态
          cache [--game <路径>]                      查看 SteamCMD 本地缓存中的 Mod
          remove <ModID|名称> [--force]              安全卸载/禁用 Mod
          trash [--game <路径>]                      查看 Goldberg 回收站内可恢复的 Mod
          restore <ModID|all|mods.json> [--original] [--force]  恢复回收站 Mod 或还原 mods.json 备份
          fix-compat <ModID|all> [--game-ver 1.2.0.7] [--ml-ver <版本>] [--force]
          run [--keep-logs] [--game <路径>]          启动游戏（自动调用 ColdClientLoader，并规避 Brotato 误判）
        """);
}

static GameSession ResolveSession(Dictionary<string, string> options)
{
    if (options.TryGetValue("game", out var explicitGame))
    {
        return GameSession.TryResolve(explicitGame)
            ?? throw new DirectoryNotFoundException($"无法识别游戏目录: {explicitGame}");
    }

    var cfg = GamePaths.LoadConfig();
    foreach (var cand in new[] { Environment.CurrentDirectory, cfg.GameRootPath })
    {
        if (string.IsNullOrWhiteSpace(cand)) continue;
        var s = GameSession.TryResolve(cand);
        if (s is not null) return s;
    }

    throw new DirectoryNotFoundException("未检测到游戏目录，请先运行: bmod init \"游戏根目录\"");
}

static void HandleInit(string[] args)
{
    if (args.Length == 0) throw new ArgumentException("请提供游戏目录或主程序 exe 路径");
    var session = GameSession.TryResolve(args[0])
        ?? throw new DirectoryNotFoundException($"无法识别游戏目录: {args[0]}");

    var oldCfg = GamePaths.LoadConfig();
    GamePaths.SaveConfig(new AppConfig(session.GameRootDir, args.Length > 1 ? args[1] : oldCfg.SteamCmdPath));
    session.WorkshopPaths?.EnsureDirectories();
    PrintSessionInfo(session);
}

static void HandleInfo(string[] args)
{
    var (_, options) = ParseArgs(args);
    PrintSessionInfo(ResolveSession(options));
}

static void PrintSessionInfo(GameSession s)
{
    Console.WriteLine($"游戏根目录: {s.GameRootDir}");
    Console.WriteLine($"后端类型:   {s.BackendSummary}");
    Console.WriteLine($"AppID:      {s.WorkshopAppId}");
    Console.WriteLine($"Mod 目录:   {s.PrimaryModsDir}");
    if (!string.IsNullOrWhiteSpace(s.SecondaryModsDir))
        Console.WriteLine($"辅助目录:   {s.SecondaryModsDir}");
    Console.WriteLine($"启动程序:   {s.LauncherExePath ?? "(未识别)"}");
}

static async Task HandleInstallAsync(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定工坊 ID、URL、合集、Thunderstore 包或本地路径");

    var session = ResolveSession(options);
    bool force = options.ContainsKey("force");
    bool offline = options.ContainsKey("offline");
    options.TryGetValue("id", out var explicitId);
    options.TryGetValue("appid", out var overrideAppId);

    ModEngine.EnsureGameNotRunning(session, force);
    var progress = new Progress<string>(Console.WriteLine);

    List<string> targets;
    if (!offline && session.UsesSteamWorkshop)
    {
        var existing = ModEngine.GetInstalledMods(session);
        var allIds = existing.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enabledIds = existing.Where(m => m.IsEnabled).Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var res = await SteamDependencyService.ExpandTargetsAndDependenciesAsync(
            new[] { positional[0] }, expandCollections: true, allIds, enabledIds, progress);

        foreach (var enableId in res.DisabledDependenciesToEnable)
            ModEngine.SetModEnabled(session, enableId, true, force, progress);

        targets = res.OrderedInstallTargets;
    }
    else
    {
        targets = new List<string> { positional[0] };
    }

    if (targets.Count == 0)
    {
        Console.WriteLine("[提示] 未包含可安装的 Mod。");
        return;
    }

    foreach (var target in targets)
    {
        var (updated, _, _) = await ModEngine.InstallAsync(
            session, target, offline, force,
            targets.Count == 1 ? explicitId : null,
            overrideAppId, progress);
        session = updated;
    }
}

static void HandleList(string[] args)
{
    var (_, options) = ParseArgs(args);
    var session = ResolveSession(options);
    var mods = ModEngine.GetInstalledMods(session);
    Console.WriteLine($"当前游戏: {session.BackendSummary} ({session.GameRootDir}) · 共 {mods.Count} 个\n");

    foreach (var m in mods)
    {
        var state = m.IsEnabled ? "启用" : "禁用";
        var sync = (!m.IsEnabled || (m.HasWsFiles && m.HasEmuFiles && m.InModsJson && m.PrimaryFileExists)) ? "正常" : "异常";
        Console.WriteLine($"- [{m.ModId}] {m.Title} | {state} | {sync} | {m.PrimaryFilename}");
    }
}

static void HandleCache(string[] args)
{
    var (_, options) = ParseArgs(args);
    var session = ResolveSession(options);
    var cached = WorkshopDownloader.ListCachedMods(session.WorkshopAppId);

    if (cached.Count == 0)
    {
        Console.WriteLine($"SteamCMD 缓存为空 (AppID: {session.WorkshopAppId})。");
        return;
    }

    var installed = ModEngine.GetInstalledMods(session).Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Console.WriteLine($"SteamCMD 本地缓存 (AppID: {session.WorkshopAppId}, 共 {cached.Count} 个):\n");
    foreach (var item in cached)
    {
        var mb = (item.SizeBytes / 1024d / 1024d).ToString("F2", CultureInfo.InvariantCulture);
        Console.WriteLine($"- [{item.ModId}] {mb} MB | {(installed.Contains(item.ModId) ? "已安装" : "未安装 (bmod install " + item.ModId + " --offline)")}");
    }
}

static void HandleRemove(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 Mod ID 或名称");

    var session = ResolveSession(options);
    bool force = options.ContainsKey("force");
    ModEngine.EnsureGameNotRunning(session, force);

    var mods = ModEngine.GetInstalledMods(session);
    var query = positional[0];
    var match = mods.FirstOrDefault(m => m.ModId.Equals(query, StringComparison.OrdinalIgnoreCase))
        ?? mods.FirstOrDefault(m => m.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"找不到匹配 '{query}' 的 Mod");

    if (session.BackendKind == GameBackendKind.GoldbergWorkshop && session.WorkshopPaths is { } paths && match.IsEnabled)
    {
        JsonObject? removedEntry = null;
        if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
            ModsJsonManager.RemoveMod(paths.ModsJsonPath, match.ModId, out removedEntry, paths.BackupsDir);

        var wsDir = Path.Combine(paths.WorkshopContentDir, match.ModId);
        var emuDir = paths.SteamSettingsDir is not null ? Path.Combine(paths.EmuModsDir, match.ModId) : null;
        var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        var trashEntry = Path.Combine(paths.TrashDir, $"{ts}_{FileOps.SanitizeFileName(match.ModId)}");
        Directory.CreateDirectory(trashEntry);
        if (Directory.Exists(wsDir)) FileOps.MoveDirectorySafe(wsDir, Path.Combine(trashEntry, "ws"));
        if (emuDir is not null && Directory.Exists(emuDir)) FileOps.MoveDirectorySafe(emuDir, Path.Combine(trashEntry, "emu"));
        WriteTrashMeta(trashEntry, match.ModId, removedEntry, "removed");
        Console.WriteLine($"[成功] 已安全卸载 Mod: {match.ModId} -> 回收站 {trashEntry}");
        return;
    }

    ModEngine.DeleteModToRecycleBin(session, match.ModId, match.IsEnabled, force, new Progress<string>(Console.WriteLine));
}

static void HandleTrash(string[] args)
{
    var (_, options) = ParseArgs(args);
    var session = ResolveSession(options);
    var dirs = ModEngine.GetLegacyTrashDirs(session);
    if (dirs.Count == 0) { Console.WriteLine("回收站为空。"); return; }

    Console.WriteLine($"回收站 ({session.WorkshopPaths!.TrashDir}):\n");
    foreach (var dir in dirs.OrderByDescending(Directory.GetLastWriteTimeUtc))
    {
        var meta = ReadTrashMeta(dir);
        Console.WriteLine($"- [{meta.ModId ?? Path.GetFileName(dir)}] {meta.Title ?? "(未知)"} | 时间:{meta.RemovedAt}");
    }
}

static void HandleRestore(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 ModID、all 或 mods.json");

    var session = ResolveSession(options);
    if (session.WorkshopPaths is not { } paths)
        throw new InvalidOperationException("当前后端不使用 Goldberg mods.json / _bmod_trash");
    ModEngine.EnsureGameNotRunning(session, options.ContainsKey("force"));

    var target = positional[0];
    if (target.Equals("mods.json", StringComparison.OrdinalIgnoreCase))
    {
        var restored = ModsJsonManager.RestoreBackup(paths.ModsJsonPath, paths.BackupsDir, options.ContainsKey("original"))
            ?? throw new FileNotFoundException("未找到可用的 mods.json 备份文件");
        Console.WriteLine($"[成功] 已从备份还原 mods.json: {restored}");
        return;
    }

    if (!Directory.Exists(paths.TrashDir)) throw new DirectoryNotFoundException("回收站为空。");
    var allTrash = Directory.GetDirectories(paths.TrashDir)
        .Select(dir => (Dir: dir, Meta: ReadTrashMeta(dir)))
        .Where(x => x.Meta.ModId is not null)
        .OrderByDescending(x => Directory.GetLastWriteTimeUtc(x.Dir))
        .ToList();

    var targets = target.Equals("all", StringComparison.OrdinalIgnoreCase)
        ? allTrash.GroupBy(x => x.Meta.ModId!).Select(g => g.First()).ToList()
        : allTrash.Where(x => x.Meta.ModId!.Equals(target, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
    if (targets.Count == 0) throw new KeyNotFoundException($"回收站里找不到 Mod: {target}");

    paths.EnsureDirectories();
    foreach (var (dir, meta) in targets)
    {
        var modId = meta.ModId!;
        var wsSrc = Path.Combine(dir, "ws");
        var emuSrc = Path.Combine(dir, "emu");
        var actualSrc = FileOps.HasFiles(wsSrc) ? wsSrc : (FileOps.HasFiles(emuSrc) ? emuSrc : null);
        if (actualSrc is null) continue;

        var wsDst = Path.Combine(paths.WorkshopContentDir, modId);
        FileOps.CopyDirectorySafe(FileOps.HasFiles(wsSrc) ? wsSrc : actualSrc, wsDst);
        if (paths.SteamSettingsDir is not null)
        {
            var emuDst = Path.Combine(paths.EmuModsDir, modId);
            FileOps.CopyDirectorySafe(FileOps.HasFiles(emuSrc) ? emuSrc : actualSrc, emuDst);
            var (size, primary) = FileOps.MeasureDirectory(wsDst);
            ModsJsonManager.UpsertMod(paths.ModsJsonPath, modId, meta.Title ?? modId, primary, size, preservedEntry: meta.Entry, backupDir: paths.BackupsDir);
        }
        Directory.Delete(dir, true);
        Console.WriteLine($"[成功] 已恢复 Mod: [{modId}] {meta.Title}");
    }
}

static void HandleDoctor(string[] args)
{
    var (_, options) = ParseArgs(args);
    var session = ResolveSession(options);
    bool doFix = options.ContainsKey("fix");
    bool force = options.ContainsKey("force");

    PrintSessionInfo(session);
    Console.WriteLine("\n=== 诊断报告 ===");
    var report = ModEngine.RunDiagnostics(session, doFix, force, new Progress<string>(Console.WriteLine));
    foreach (var item in report.Items)
        Console.WriteLine($"[{item.Severity}] ({item.Category}) {item.Title} - {item.Detail}");

    Console.WriteLine(report.IssuesCount == 0
        ? "\n[结果] 未发现异常。"
        : (doFix ? $"\n[结果] 发现 {report.IssuesCount} 处问题，已修复 {report.FixedCount} 处。" : $"\n[结果] 发现 {report.IssuesCount} 处问题。可运行: bmod doctor --fix"));
}

static void HandleFixCompat(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 Mod ID 或 'all'");
    var session = ResolveSession(options);
    var gameVer = options.GetValueOrDefault("game-ver") ?? "1.2.0.7";
    var mlVer = options.GetValueOrDefault("ml-ver");
    bool force = options.ContainsKey("force");

    var ids = positional[0].Equals("all", StringComparison.OrdinalIgnoreCase)
        ? ModEngine.GetInstalledMods(session).Where(m => m.IsEnabled).Select(m => m.ModId).ToList()
        : new List<string> { positional[0] };

    var (changed, skipped) = ModEngine.FixCompatibility(session, ids, gameVer, mlVer, force, new Progress<string>(Console.WriteLine));
    Console.WriteLine($"完成：修改 {changed} 个，跳过 {skipped} 个。");
}

static void HandleRun(string[] args)
{
    var (_, options) = ParseArgs(args);
    var session = ResolveSession(options);
    ModEngine.LaunchGame(session, options.ContainsKey("keep-logs"), new Progress<string>(Console.WriteLine));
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
        return (obj?["mod_id"]?.ToString(), obj?["title"]?.ToString(), obj?["removed_at"]?.ToString(), obj?["mods_json_entry"] as JsonObject);
    }
    catch { return (null, null, null, null); }
}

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
            if (eqIdx > 0) opts[body[..eqIdx]] = body[(eqIdx + 1)..];
            else if (IsBooleanFlag(body)) opts[body] = "true";
            else if (i + 1 < args.Length) opts[body] = args[++i];
        }
        else pos.Add(a);
    }
    return (pos, opts);
}