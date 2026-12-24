using System.Diagnostics;
using System.Text;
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
        case "install": case "add": case "i": await HandleInstallAsync(rest); break;
        case "list": case "ls": HandleList(rest); break;
        case "remove": case "rm": case "uninstall": HandleRemove(rest); break;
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

        用法:
          bmod init <游戏目录或exe>                  绑定当前要操作的游戏
          bmod info [--game <路径>]                  检测游戏的模拟器类型、AppID 与工坊路径
          bmod install <工坊ID|URL|本地zip|本地文件夹> [--id <数字ID>] [--appid <AppID>] [--game <路径>]
          bmod list [--game <路径>]                  列出当前游戏已安装的 Mod
          bmod remove <ModID|名称> [--game <路径>]   卸载 Mod
          bmod fix-compat <ModID|all> [--game-ver 1.2.0.7]  (仅土豆兄弟用) 刷入兼容版本号
          bmod run [--game <路径>]                   启动游戏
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
    Console.WriteLine($"启动程序:       {paths.LauncherExePath ?? "(未识别)"}");
}

static async Task HandleInstallAsync(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定工坊 ID、URL 或本地文件/目录");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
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
        meta = await WorkshopDownloader.FetchMetadataAsync(workshopId);

        var appIdToUse = paths.AppId != "0" ? paths.AppId : meta?.ConsumerAppId
            ?? throw new InvalidOperationException("无法确定该游戏的 AppID，请补充参数 --appid <数字>");

        if (meta is not null)
        {
            if (paths.AppId != "0" && meta.ConsumerAppId is not null && meta.ConsumerAppId != paths.AppId)
                Console.WriteLine($"[警告] 该工坊物品属于 AppID {meta.ConsumerAppId}，与当前游戏 {paths.AppId} 不一致！");
            Console.WriteLine($"找到工坊 Mod: {meta.Title} (ID: {modId}, AppID: {appIdToUse})");
        }

        if (paths.AppId == "0") paths = GamePaths.Resolve(options.GetValueOrDefault("game"), appIdToUse);
        paths.EnsureDirectories();

        (sourcePath, isDir, isTemp) = await WorkshopDownloader.DownloadModAsync(appIdToUse, workshopId, meta);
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

        long totalSize = 0;
        string primaryFilename = "";
        string title = meta?.Title ?? Path.GetFileNameWithoutExtension(sourcePath);

        // 土豆兄弟 (1942280) 专属路径：标准化为单个 .zip
        if (paths.AppId == "1942280")
        {
            var (preparedZip, manifest, isPreparedTemp) = ModZipHelper.PrepareZip(sourcePath);
            try
            {
                var zipName = manifest is not null ? $"{SanitizeFileName(manifest.FullId)}.zip" : $"{modId}.zip";
                CopySingleFileClean(preparedZip, wsDestDir, zipName);
                if (emuDestDir is not null) CopySingleFileClean(preparedZip, emuDestDir, zipName);

                totalSize = new FileInfo(preparedZip).Length;
                primaryFilename = zipName;
                title = meta?.Title ?? manifest?.FullId ?? Path.GetFileNameWithoutExtension(zipName);
            }
            finally
            {
                if (isPreparedTemp && File.Exists(preparedZip)) File.Delete(preparedZip);
            }
        }
        // 通用路径：原样复制文件夹（环世界/僵尸毁灭工程/群星等）或单文件
        else if (isDir)
        {
            CopyDirectoryClean(sourcePath, wsDestDir);
            if (emuDestDir is not null) CopyDirectoryClean(sourcePath, emuDestDir);
            (totalSize, primaryFilename) = MeasureDirectory(wsDestDir);
        }
        else
        {
            var fileName = Path.GetFileName(sourcePath);
            CopySingleFileClean(sourcePath, wsDestDir, fileName);
            if (emuDestDir is not null) CopySingleFileClean(sourcePath, emuDestDir, fileName);
            totalSize = new FileInfo(sourcePath).Length;
            primaryFilename = fileName;
        }

        if (paths.SteamSettingsDir is not null)
        {
            ModsJsonManager.UpsertMod(
                paths.ModsJsonPath, modId, title, primaryFilename, totalSize, meta?.TimeCreated, meta?.TimeUpdated);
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
        var modsJson = ModsJsonManager.Load(paths.ModsJsonPath);
        if (modsJson.Count == 0) { Console.WriteLine("mods.json 为空。"); return; }

        foreach (var kv in modsJson)
        {
            var id = kv.Key;
            var title = kv.Value?["title"]?.ToString() ?? "(无标题)";
            var exists = Directory.Exists(Path.Combine(paths.WorkshopContentDir, id));
            Console.WriteLine($"- [{id}] {title} | 目录状态: {(exists ? "正常" : "缺失")}");
        }
        return;
    }

    if (Directory.Exists(paths.WorkshopContentDir))
    {
        foreach (var dir in Directory.GetDirectories(paths.WorkshopContentDir))
            Console.WriteLine($"- [{Path.GetFileName(dir)}] {dir}");
    }
}

static void HandleRemove(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 Mod ID 或名称");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"), options.GetValueOrDefault("appid"));
    var query = positional[0];
    string? targetId = query;

    if (paths.SteamSettingsDir is not null && File.Exists(paths.ModsJsonPath))
    {
        var modsJson = ModsJsonManager.Load(paths.ModsJsonPath);
        if (!modsJson.ContainsKey(query))
        {
            targetId = modsJson.FirstOrDefault(kv =>
                (kv.Value?["title"]?.ToString() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)).Key;
        }
        if (targetId is null) throw new KeyNotFoundException($"找不到匹配 '{query}' 的 Mod");
        ModsJsonManager.RemoveMod(paths.ModsJsonPath, targetId);
    }

    var wsDir = Path.Combine(paths.WorkshopContentDir, targetId);
    if (Directory.Exists(wsDir)) Directory.Delete(wsDir, recursive: true);

    if (paths.SteamSettingsDir is not null)
    {
        var emuDir = Path.Combine(paths.EmuModsDir, targetId);
        if (Directory.Exists(emuDir)) Directory.Delete(emuDir, recursive: true);
    }

    Console.WriteLine($"[成功] 已卸载 Mod: {targetId}");
}

static void HandleFixCompat(string[] args)
{
    var (positional, options) = ParseArgs(args);
    if (positional.Count == 0) throw new ArgumentException("请指定 Mod ID 或 'all'");

    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"));
    var gameVer = options.GetValueOrDefault("game-ver") ?? "1.2.0.7";
    var mlVer = options.GetValueOrDefault("ml-ver");

    var targetIds = positional[0].Equals("all", StringComparison.OrdinalIgnoreCase) && Directory.Exists(paths.WorkshopContentDir)
        ? Directory.GetDirectories(paths.WorkshopContentDir).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().ToList()
        : new List<string> { positional[0] };

    foreach (var id in targetIds)
    {
        var wsDir = Path.Combine(paths.WorkshopContentDir, id);
        if (!Directory.Exists(wsDir)) continue;
        foreach (var zip in Directory.GetFiles(wsDir, "*.zip"))
        {
            if (ModZipHelper.PatchManifestCompatibility(zip, gameVer, mlVer) > 0)
            {
                if (paths.SteamSettingsDir is not null)
                {
                    var emuDir = Path.Combine(paths.EmuModsDir, id);
                    if (Directory.Exists(emuDir)) File.Copy(zip, Path.Combine(emuDir, Path.GetFileName(zip)), true);
                }
                Console.WriteLine($"已更新兼容版本 [{id}] -> {gameVer}");
            }
        }
    }
}

static void HandleRun(string[] args)
{
    var (_, options) = ParseArgs(args);
    var paths = GamePaths.Resolve(options.GetValueOrDefault("game"));
    if (paths.LauncherExePath is null || !File.Exists(paths.LauncherExePath))
        throw new FileNotFoundException("未找到游戏启动程序");

    Process.Start(new ProcessStartInfo
    {
        FileName = paths.LauncherExePath,
        WorkingDirectory = Path.GetDirectoryName(paths.LauncherExePath)!,
        UseShellExecute = true
    });
}

static void CopySingleFileClean(string srcFile, string destDir, string destName)
{
    if (Directory.Exists(destDir)) Directory.Delete(destDir, recursive: true);
    Directory.CreateDirectory(destDir);
    File.Copy(srcFile, Path.Combine(destDir, destName), overwrite: true);
}

static void CopyDirectoryClean(string srcDir, string destDir)
{
    if (Directory.Exists(destDir)) Directory.Delete(destDir, recursive: true);
    Directory.CreateDirectory(destDir);
    foreach (var dir in Directory.GetDirectories(srcDir, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(Path.Combine(destDir, Path.GetRelativePath(srcDir, dir)));
    foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
        File.Copy(file, Path.Combine(destDir, Path.GetRelativePath(srcDir, file)), overwrite: true);
}

static (long TotalSize, string PrimaryFile) MeasureDirectory(string dir)
{
    var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => new FileInfo(f))
        .ToList();
    long total = files.Sum(f => f.Length);
    var largest = files.OrderByDescending(f => f.Length).FirstOrDefault();
    var rel = largest is null ? "" : Path.GetRelativePath(dir, largest.FullName).Replace('\\', '/');
    return (total, rel);
}

static string SanitizeFileName(string name)
{
    foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
    return name;
}

static (List<string> Positional, Dictionary<string, string> Options) ParseArgs(string[] args)
{
    var pos = new List<string>();
    var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--") && i + 1 < args.Length) opts[args[i][2..]] = args[++i];
        else pos.Add(args[i]);
    }
    return (pos, opts);
}