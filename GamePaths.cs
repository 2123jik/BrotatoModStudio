using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrotatoModCli;

public sealed record AppConfig(string? GameRootPath, string? SteamCmdPath);

public sealed partial class GamePaths
{
    public string GameRootDir { get; }
    public string AppId { get; }
    public string EmulatorType { get; }
    public string? SteamSettingsDir { get; }
    public string ModsJsonPath => SteamSettingsDir is null ? "" : Path.Combine(SteamSettingsDir, "mods.json");
    public string EmuModsDir => SteamSettingsDir is null ? "" : Path.Combine(SteamSettingsDir, "mods");
    public string WorkshopContentDir { get; }
    public string? LauncherExePath { get; }

    [GeneratedRegex(@"AppId\s*=\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex IniAppIdRegex();

    [GeneratedRegex(@"Exe\s*=\s*(.+)", RegexOptions.IgnoreCase)]
    private static partial Regex IniExeRegex();

    [GeneratedRegex(@"appworkshop_(\d+)\.acf", RegexOptions.IgnoreCase)]
    private static partial Regex AcfRegex();

    private GamePaths(
        string gameRootDir,
        string appId,
        string emulatorType,
        string? steamSettingsDir,
        string workshopContentDir,
        string? launcherExePath)
    {
        GameRootDir = gameRootDir;
        AppId = appId;
        EmulatorType = emulatorType;
        SteamSettingsDir = steamSettingsDir;
        WorkshopContentDir = workshopContentDir;
        LauncherExePath = launcherExePath;
    }

    public static string ConfigFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BrotatoModCli", "config.json");

    public static AppConfig LoadConfig()
    {
        if (!File.Exists(ConfigFilePath)) return new AppConfig(null, null);
        try { return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigFilePath)) ?? new AppConfig(null, null); }
        catch { return new AppConfig(null, null); }
    }

    public static void SaveConfig(AppConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigFilePath)!);
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static GamePaths Resolve(string? explicitPath = null, string? overrideAppId = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitPath)) candidates.Add(explicitPath);
        candidates.Add(Environment.CurrentDirectory);

        var cfg = LoadConfig();
        if (!string.IsNullOrWhiteSpace(cfg.GameRootPath)) candidates.Add(cfg.GameRootPath);

        foreach (var raw in candidates)
        {
            var found = TryResolveFromAnyPath(raw, overrideAppId);
            if (found is not null) return found;
        }

        throw new DirectoryNotFoundException("未检测到游戏目录，请先运行: bmod init \"游戏根目录\"");
    }

    public static GamePaths? TryResolveFromAnyPath(string path, string? overrideAppId = null)
    {
        if (File.Exists(path)) path = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(path)) return null;

        // 确定游戏根目录（如果用户在子目录运行，尽量定位到包含 steamapps / steamclient64.ini / 顶层 exe 的目录）
        var rootDir = FindGameRoot(new DirectoryInfo(Path.GetFullPath(path)));
        var steamSettings = FindDirLimited(rootDir, "steam_settings", maxDepth: 6);
        var (detectedAppId, iniExe) = DetectAppIdAndExe(rootDir, steamSettings);

        var appId = !string.IsNullOrWhiteSpace(overrideAppId) ? overrideAppId : detectedAppId;
        if (string.IsNullOrWhiteSpace(appId) && steamSettings is null)
            return null;

        appId ??= "0";
        var emuType = DetectEmulatorType(rootDir, steamSettings);

        // 查找已有的 workshop 目录，没有则在 steamapps 或根目录下定位
        var existingWorkshop = FindDirLimited(rootDir, "workshop", maxDepth: 3);
        string workshopContentDir;
        if (existingWorkshop is not null)
        {
            workshopContentDir = Path.Combine(existingWorkshop, "content", appId);
        }
        else
        {
            var steamApps = Directory.Exists(Path.Combine(rootDir, "steamapps"))
                ? Path.Combine(rootDir, "steamapps")
                : rootDir;
            workshopContentDir = Path.Combine(steamApps, "workshop", "content", appId);
        }

        var launcherExe = ResolveLauncherExe(rootDir, iniExe);
        return new GamePaths(rootDir, appId, emuType, steamSettings, workshopContentDir, launcherExe);
    }

    public void EnsureDirectories()
    {
        if (SteamSettingsDir is not null)
        {
            Directory.CreateDirectory(SteamSettingsDir);
            Directory.CreateDirectory(EmuModsDir);
        }
        if (AppId != "0")
            Directory.CreateDirectory(WorkshopContentDir);
    }

    private static string FindGameRoot(DirectoryInfo start)
    {
        for (var cur = start; cur is not null; cur = cur.Parent)
        {
            if (File.Exists(Path.Combine(cur.FullName, "steamclient64.ini")) ||
                File.Exists(Path.Combine(cur.FullName, "steamclient.ini")) ||
                Directory.Exists(Path.Combine(cur.FullName, "steamapps")))
            {
                return cur.FullName;
            }
            // 适配类似 Brotato.v1.2.0.7\Brotato\common\Brotato 这种把 steamapps 改名的情况
            if (cur.Name.Equals("common", StringComparison.OrdinalIgnoreCase) && cur.Parent?.Parent is not null)
                return cur.Parent.Parent.FullName;
        }
        return start.FullName;
    }

    private static (string? AppId, string? ExePath) DetectAppIdAndExe(string rootDir, string? steamSettings)
    {
        string? appId = null;
        string? exe = null;

        // 1. steam_settings/steam_appid.txt
        if (steamSettings is not null)
        {
            var appidFile = Path.Combine(steamSettings, "steam_appid.txt");
            if (File.Exists(appidFile))
                appId = ReadDigits(File.ReadAllText(appidFile));
        }

        // 2. steamclient64.ini / steamclient.ini (ColdClientLoader 常用)
        foreach (var iniName in new[] { "steamclient64.ini", "steamclient.ini" })
        {
            var iniPath = Path.Combine(rootDir, iniName);
            if (!File.Exists(iniPath)) continue;
            var text = File.ReadAllText(iniPath);
            appId ??= IniAppIdRegex().Match(text) is { Success: true } m1 ? m1.Groups[1].Value : null;
            exe ??= IniExeRegex().Match(text) is { Success: true } m2 ? m2.Groups[1].Value.Trim() : null;
        }

        // 3. 根目录或子目录里的 steam_appid.txt / steam_emu.ini / appworkshop_*.acf
        if (appId is null)
        {
            var txt = FindFileLimited(rootDir, "steam_appid.txt", maxDepth: 4);
            if (txt is not null) appId = ReadDigits(File.ReadAllText(txt));
        }

        if (appId is null)
        {
            var acf = Directory.GetFiles(rootDir, "appworkshop_*.acf", SearchOption.TopDirectoryOnly).FirstOrDefault()
                      ?? FindFileByPatternLimited(rootDir, "appworkshop_*.acf", maxDepth: 3);
            if (acf is not null && AcfRegex().Match(Path.GetFileName(acf)) is { Success: true } m)
                appId = m.Groups[1].Value;
        }

        return (appId, exe);
    }

    private static string DetectEmulatorType(string rootDir, string? steamSettings)
    {
        if (steamSettings is not null)
        {
            if (File.Exists(Path.Combine(steamSettings, "configs.main.ini")) ||
                File.Exists(Path.Combine(steamSettings, "mods.json")))
                return "Goldberg (gbe_fork - 完整支持工坊模拟)";
            return "Goldberg (原版 - 支持 steam_settings/mods)";
        }
        if (FindFileLimited(rootDir, "steam_emu.ini", 3) is not null) return "RUNE / CODEX (不支持工坊模拟，仅支持本地Mods目录)";
        if (FindFileLimited(rootDir, "tenoke.ini", 3) is not null) return "TENOKE (不支持工坊模拟，仅支持本地Mods目录)";
        if (FindFileLimited(rootDir, "flt.ini", 3) is not null) return "FLT (不支持工坊模拟，仅支持本地Mods目录)";
        return "未知封装 (将尝试仅写入 workshop/content 目录)";
    }

    private static string? ResolveLauncherExe(string rootDir, string? iniExe)
    {
        if (!string.IsNullOrWhiteSpace(iniExe))
        {
            var p = Path.IsPathRooted(iniExe) ? iniExe : Path.Combine(rootDir, iniExe);
            if (File.Exists(p)) return p;
        }
        return Directory.GetFiles(rootDir, "*.exe", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ReadDigits(string s)
    {
        var m = Regex.Match(s, @"\d+");
        return m.Success ? m.Value : null;
    }

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content", "Assets", "Movies", "Videos", "workshop", "mods", "_CommonRedist", "logs", "Saved"
    };

    private static string? FindDirLimited(string root, string targetName, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (cur, depth) = queue.Dequeue();
            if (depth > maxDepth) continue;
            try
            {
                foreach (var sub in Directory.GetDirectories(cur))
                {
                    var name = Path.GetFileName(sub);
                    if (name.Equals(targetName, StringComparison.OrdinalIgnoreCase)) return sub;
                    if (depth < maxDepth && !SkipDirs.Contains(name))
                        queue.Enqueue((sub, depth + 1));
                }
            }
            catch { /* 忽略权限目录 */ }
        }
        return null;
    }

    private static string? FindFileLimited(string root, string fileName, int maxDepth)
        => FindFileByPatternLimited(root, fileName, maxDepth);

    private static string? FindFileByPatternLimited(string root, string pattern, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (cur, depth) = queue.Dequeue();
            try
            {
                var hit = Directory.GetFiles(cur, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (hit is not null) return hit;

                if (depth < maxDepth)
                {
                    foreach (var sub in Directory.GetDirectories(cur))
                    {
                        if (!SkipDirs.Contains(Path.GetFileName(sub)))
                            queue.Enqueue((sub, depth + 1));
                    }
                }
            }
            catch { }
        }
        return null;
    }
}