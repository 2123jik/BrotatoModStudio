using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrotatoModCli;

public sealed record AppConfig(string? GameRootPath, string? SteamCmdPath);

public sealed record SteamSettingsCandidate(string Path, int Score, string Reason);

public sealed partial class GamePaths
{
    public string GameRootDir { get; }
    public string AppId { get; }
    public string EmulatorType { get; }
    public string? SteamSettingsDir { get; }
    public List<SteamSettingsCandidate> AllSteamSettings { get; }
    public string ModsJsonPath => SteamSettingsDir is null ? "" : Path.Combine(SteamSettingsDir, "mods.json");
    public string EmuModsDir => SteamSettingsDir is null ? "" : Path.Combine(SteamSettingsDir, "mods");
    public string WorkshopContentDir { get; }
    public string? LauncherExePath { get; }
    public string? DirectGameExePath { get; }
    public bool HasColdClientIni { get; }
    public bool UsesColdClientLoader { get; }
    public string TrashDir => Path.Combine(GameRootDir, "_bmod_trash", AppId);
    public string BackupsDir => Path.Combine(GameRootDir, "_bmod_backups", AppId);

    [GeneratedRegex(@"^\s*AppId\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IniAppIdRegex();

    [GeneratedRegex(@"^\s*Exe\s*=\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IniExeRegex();

    [GeneratedRegex(@"^\s*Target\s*=\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IniTargetRegex();

    [GeneratedRegex(@"^\s*StartIn\s*=\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IniStartInRegex();

    [GeneratedRegex(@"^\s*SteamClientPath(?:64)?\s*=\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IniSteamClientPathRegex();

    [GeneratedRegex(@"appworkshop_(\d+)\.acf", RegexOptions.IgnoreCase)]
    private static partial Regex AcfRegex();

    private GamePaths(
        string gameRootDir,
        string appId,
        string emulatorType,
        string? steamSettingsDir,
        List<SteamSettingsCandidate> allSteamSettings,
        string workshopContentDir,
        string? launcherExePath,
        string? directGameExePath,
        bool hasColdClientIni,
        bool usesColdClientLoader)
    {
        GameRootDir = gameRootDir;
        AppId = appId;
        EmulatorType = emulatorType;
        SteamSettingsDir = steamSettingsDir;
        AllSteamSettings = allSteamSettings;
        WorkshopContentDir = workshopContentDir;
        LauncherExePath = launcherExePath;
        DirectGameExePath = directGameExePath;
        HasColdClientIni = hasColdClientIni;
        UsesColdClientLoader = usesColdClientLoader;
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
        var tmp = ConfigFilePath + ".tmp";
        File.WriteAllText(
            tmp,
            JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }),
            new System.Text.UTF8Encoding(false));
        File.Move(tmp, ConfigFilePath, overwrite: true);
    }

    public static GamePaths Resolve(string? explicitPath = null, string? overrideAppId = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitPath)) candidates.Add(explicitPath);

        var cfg = LoadConfig();
        candidates.Add(Environment.CurrentDirectory);
        if (!string.IsNullOrWhiteSpace(cfg.GameRootPath) &&
            !candidates.Contains(cfg.GameRootPath, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(cfg.GameRootPath);
        }

        foreach (var raw in candidates)
        {
            var found = TryResolveFromAnyPath(raw, overrideAppId);
            if (found is not null) return found;
        }

        throw new DirectoryNotFoundException("未检测到游戏目录，请先运行: dotnet run -- init \"游戏根目录\"");
    }

    public static GamePaths? TryResolveFromAnyPath(string path, string? overrideAppId = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim().Trim('"');
        if (File.Exists(path)) path = Path.GetDirectoryName(path)!;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return null;

        var rootDir = FindGameRoot(new DirectoryInfo(Path.GetFullPath(path)));
        var steamSettingsList = FindAndScoreSteamSettings(rootDir);
        var steamSettings = steamSettingsList.FirstOrDefault()?.Path;

        var iniInfo = DetectIniInfo(rootDir, steamSettings);
        var appId = !string.IsNullOrWhiteSpace(overrideAppId) ? overrideAppId : iniInfo.AppId;
        if (string.IsNullOrWhiteSpace(appId) && steamSettings is null)
            return null;

        appId ??= "0";
        var emuType = DetectEmulatorType(rootDir, steamSettings, iniInfo.HasColdClientIni);

        var stdWorkshop = Path.Combine(rootDir, "steamapps", "workshop");
        var existingWorkshop = Directory.Exists(stdWorkshop)
            ? stdWorkshop
            : FindDirLimited(rootDir, "workshop", maxDepth: 5);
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

        var (launcherExe, directGameExe, usesLoader) = ResolveLauncherExe(rootDir, iniInfo);
        return new GamePaths(
            rootDir,
            appId,
            emuType,
            steamSettings,
            steamSettingsList,
            workshopContentDir,
            launcherExe,
            directGameExe,
            iniInfo.HasColdClientIni,
            usesLoader);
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

    public List<string> GetRunningGameProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(DirectGameExePath))
            names.Add(Path.GetFileNameWithoutExtension(DirectGameExePath));
        if (!string.IsNullOrWhiteSpace(LauncherExePath))
            names.Add(Path.GetFileNameWithoutExtension(LauncherExePath));

        var hits = new List<string>();
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(GameRootDir)) + Path.DirectorySeparatorChar;

        foreach (var procName in names)
        {
            if (string.IsNullOrWhiteSpace(procName)) continue;
            Process[] procs;
            try { procs = Process.GetProcessesByName(procName); }
            catch { continue; }

            foreach (var p in procs)
            {
                try
                {
                    bool matches = true;
                    try
                    {
                        var file = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(file))
                            matches = Path.GetFullPath(file).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }

                    if (matches)
                        hits.Add($"{p.ProcessName} (PID {p.Id})");
                }
                finally
                {
                    p.Dispose();
                }
            }
        }

        return hits;
    }

    private sealed record IniInfo(
        string? AppId,
        string? Exe,
        string? Target,
        string? StartIn,
        string? SteamClientPath,
        bool HasColdClientIni);

    private static string FindGameRoot(DirectoryInfo start)
    {
        DirectoryInfo? prev = null;
        for (var cur = start; cur is not null; cur = cur.Parent)
        {
            if (File.Exists(Path.Combine(cur.FullName, "steamclient64.ini")) ||
                File.Exists(Path.Combine(cur.FullName, "steamclient.ini")) ||
                Directory.Exists(Path.Combine(cur.FullName, "steamapps")))
            {
                return cur.FullName;
            }
            if (cur.Name.Equals("common", StringComparison.OrdinalIgnoreCase) && cur.Parent?.Parent is not null)
            {
                var grand = cur.Parent.Parent.FullName;
                bool isRealSteamLib = cur.Parent.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) &&
                                      !File.Exists(Path.Combine(grand, "steamclient64.ini")) &&
                                      !File.Exists(Path.Combine(grand, "steamclient.ini"));
                return isRealSteamLib ? (prev?.FullName ?? start.FullName) : grand;
            }
            prev = cur;
        }
        return start.FullName;
    }

    private static IniInfo DetectIniInfo(string rootDir, string? steamSettings)
    {
        string? appId = null;
        string? exe = null;
        string? target = null;
        string? startIn = null;
        string? steamClientPath = null;
        bool hasColdClientIni = false;

        if (steamSettings is not null)
        {
            var appidFile = Path.Combine(steamSettings, "steam_appid.txt");
            if (File.Exists(appidFile))
                appId = ReadValidAppId(File.ReadAllText(appidFile));
        }

        foreach (var iniName in new[] { "steamclient64.ini", "steamclient.ini" })
        {
            var iniPath = Path.Combine(rootDir, iniName);
            if (!File.Exists(iniPath)) continue;
            hasColdClientIni = true;
            var text = File.ReadAllText(iniPath);
            appId ??= ReadValidAppId(MatchGroup1(IniAppIdRegex(), text));
            exe ??= MatchGroup1(IniExeRegex(), text);
            target ??= MatchGroup1(IniTargetRegex(), text);
            startIn ??= MatchGroup1(IniStartInRegex(), text);
            steamClientPath ??= MatchGroup1(IniSteamClientPathRegex(), text);
        }

        if (appId is null)
        {
            var txt = FindFileLimited(rootDir, "steam_appid.txt", maxDepth: 4);
            if (txt is not null) appId = ReadValidAppId(File.ReadAllText(txt));
        }

        if (appId is null)
        {
            var acf = Directory.GetFiles(rootDir, "appworkshop_*.acf", SearchOption.TopDirectoryOnly).FirstOrDefault()
                      ?? FindFileByPatternLimited(rootDir, "appworkshop_*.acf", maxDepth: 3);
            if (acf is not null && AcfRegex().Match(Path.GetFileName(acf)) is { Success: true } m)
                appId = m.Groups[1].Value;
        }

        return new IniInfo(appId, exe, target, startIn, steamClientPath, hasColdClientIni);
    }

    private static string DetectEmulatorType(string rootDir, string? steamSettings, bool hasColdClientIni)
    {
        if (steamSettings is not null)
        {
            var prefix = hasColdClientIni ? "Goldberg + ColdClientLoader" : "Goldberg";
            if (File.Exists(Path.Combine(steamSettings, "configs.main.ini")) ||
                File.Exists(Path.Combine(steamSettings, "mods.json")))
                return $"{prefix} (gbe_fork - 完整支持工坊模拟)";
            return $"{prefix} (原版 - 支持 steam_settings/mods)";
        }
        if (FindFileLimited(rootDir, "steam_emu.ini", 3) is not null) return "RUNE / CODEX (不支持工坊模拟，仅支持本地Mods目录)";
        if (FindFileLimited(rootDir, "tenoke.ini", 3) is not null) return "TENOKE (不支持工坊模拟，仅支持本地Mods目录)";
        if (FindFileLimited(rootDir, "flt.ini", 3) is not null) return "FLT (不支持工坊模拟，仅支持本地Mods目录)";
        return "未知封装 (将尝试仅写入 workshop/content 目录)";
    }

    private static (string? LauncherExe, string? DirectGameExe, bool UsesLoader) ResolveLauncherExe(
        string rootDir,
        IniInfo ini)
    {
        string? directExe = null;
        if (!string.IsNullOrWhiteSpace(ini.Exe))
        {
            var p = Path.IsPathRooted(ini.Exe) ? ini.Exe : Path.Combine(rootDir, ini.Exe);
            if (File.Exists(p)) directExe = p;
        }

        if (directExe is null && !string.IsNullOrWhiteSpace(ini.Target))
        {
            var baseDir = !string.IsNullOrWhiteSpace(ini.StartIn)
                ? (Path.IsPathRooted(ini.StartIn) ? ini.StartIn : Path.Combine(rootDir, ini.StartIn))
                : rootDir;
            var candidate = Path.IsPathRooted(ini.Target) ? ini.Target : Path.Combine(baseDir, ini.Target);
            if (File.Exists(candidate)) directExe = candidate;
        }

        if (ini.HasColdClientIni)
        {
            // 1. 常见未改名的 ColdClientLoader
            foreach (var loaderName in new[]
                     {
                         "steamclient_loader_x64.exe",
                         "steamclient_loader.exe",
                         "steamclient_loader_x32.exe",
                         "ColdClientLoader.exe"
                     })
            {
                var loaderPath = Path.Combine(rootDir, loaderName);
                if (File.Exists(loaderPath))
                    return (loaderPath, directExe, true);
            }

            // 2. 重命名后的 ColdClientLoader：例如根目录 Brotato.exe + steamclient64.ini(Target=Brotato.exe, StartIn=Brotato\common\Brotato)
            if (!string.IsNullOrWhiteSpace(ini.Target))
            {
                var outerTarget = Path.Combine(rootDir, Path.GetFileName(ini.Target));
                bool hasDifferentDirect = directExe is not null &&
                    !Path.GetFullPath(outerTarget).Equals(Path.GetFullPath(directExe), StringComparison.OrdinalIgnoreCase);

                bool hasSteamClientDll = !string.IsNullOrWhiteSpace(ini.SteamClientPath) &&
                    File.Exists(Path.IsPathRooted(ini.SteamClientPath)
                        ? ini.SteamClientPath
                        : Path.Combine(rootDir, ini.SteamClientPath));

                if (File.Exists(outerTarget) && (hasDifferentDirect || hasSteamClientDll))
                    return (outerTarget, directExe, true);
            }
        }

        if (directExe is not null)
            return (directExe, directExe, false);

        var topExe = Directory.GetFiles(rootDir, "*.exe", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f =>
            {
                var name = Path.GetFileName(f);
                return !name.Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                       !name.Contains("crash", StringComparison.OrdinalIgnoreCase);
            });

        return (topExe, topExe, false);
    }

    private static List<SteamSettingsCandidate> FindAndScoreSteamSettings(string rootDir)
    {
        var dirs = FindAllDirsLimited(rootDir, "steam_settings", maxDepth: 6);
        var scored = new List<SteamSettingsCandidate>();

        foreach (var dir in dirs)
        {
            int score = 0;
            var tags = new List<string>();

            if (File.Exists(Path.Combine(dir, "configs.main.ini"))) { score += 40; tags.Add("configs.main.ini"); }
            if (File.Exists(Path.Combine(dir, "configs.app.ini"))) { score += 20; tags.Add("configs.app.ini"); }
            if (File.Exists(Path.Combine(dir, "configs.user.ini"))) { score += 20; tags.Add("configs.user.ini"); }
            if (File.Exists(Path.Combine(dir, "steam_appid.txt"))) { score += 30; tags.Add("steam_appid.txt"); }
            if (File.Exists(Path.Combine(dir, "achievements.json"))) { score += 20; tags.Add("achievements.json"); }
            if (File.Exists(Path.Combine(dir, "mods.json.bak"))) { score += 10; tags.Add("mods.json.bak"); }

            var modsJson = Path.Combine(dir, "mods.json");
            if (File.Exists(modsJson) && new FileInfo(modsJson).Length > 500)
            {
                score += 10;
                tags.Add("mods.json(>500B)");
            }

            if (Path.GetDirectoryName(dir)?.Equals(rootDir, StringComparison.OrdinalIgnoreCase) == true)
            {
                score += 15;
                tags.Add("根目录");
            }

            scored.Add(new SteamSettingsCandidate(dir, score, tags.Count > 0 ? string.Join(", ", tags) : "空/残留目录"));
        }

        return scored.OrderByDescending(x => x.Score).ThenBy(x => x.Path.Length).ToList();
    }

    private static string? MatchGroup1(Regex regex, string text)
    {
        var m = regex.Match(text);
        if (!m.Success) return null;
        var val = m.Groups[1].Value.Trim().Trim('"').Trim();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    private static string? ReadValidAppId(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var m = Regex.Match(s, @"\d+");
        return m.Success && m.Value != "0" ? m.Value : null;
    }

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content", "Assets", "Movies", "Videos", "workshop", "mods",
        "_CommonRedist", "logs", "Saved", "_bmod_trash", "_bmod_backups"
    };

    private static string? FindDirLimited(string root, string targetName, int maxDepth)
        => FindAllDirsLimited(root, targetName, maxDepth, stopAtFirst: true).FirstOrDefault();

    private static List<string> FindAllDirsLimited(string root, string targetName, int maxDepth, bool stopAtFirst = false)
    {
        var results = new List<string>();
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
                    if (name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(sub);
                        if (stopAtFirst) return results;
                    }
                    else if (depth < maxDepth && !SkipDirs.Contains(name))
                    {
                        queue.Enqueue((sub, depth + 1));
                    }
                }
            }
            catch { }
        }
        return results;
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