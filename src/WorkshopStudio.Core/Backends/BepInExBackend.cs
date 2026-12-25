namespace WorkshopStudio.Core.Backends;

public sealed class KnownThunderstoreBepInExDetector : IGameDetector
{
    public string Id => "bepinex-thunderstore-known";
    public int Priority => 800;

    private static readonly (string ExeName, string AppId, string Community, string Title)[] KnownGames =
    {
        ("Risk of Rain 2.exe", "632360", "riskofrain2", "Risk of Rain 2"),
        ("Lethal Company.exe", "1966720", "lethal-company", "Lethal Company"),
        ("DSPGAME.exe", "1366540", "dyson-sphere-program", "Dyson Sphere Program"),
        ("valheim.exe", "892970", "valheim", "Valheim"),
        ("Muck.exe", "1625450", "muck", "Muck"),
        ("Rounds.exe", "1557740", "rounds", "ROUNDS"),
    };

    public GameSession? TryDetect(string startDir)
    {
        foreach (var g in KnownGames)
        {
            var tsRoot = BackendDetectionHelpers.FindDirectoryContaining(startDir, dir => File.Exists(Path.Combine(dir, g.ExeName)));
            if (tsRoot is null) continue;

            bool hasBep = BackendDetectionHelpers.IsBepInExInstalled(tsRoot);
            var exe = Path.Combine(tsRoot, g.ExeName);
            return new GameSession
            {
                GameRootDir = tsRoot,
                AppId = g.AppId,
                BackendKind = GameBackendKind.BepInExPlugins,
                BackendSummary = $"{g.Title} · BepInEx ({(hasBep ? "已就绪" : "未安装 BepInEx")})",
                BackendShort = hasBep ? "BepInEx" : "BepInEx (缺失)",
                LauncherExePath = exe,
                DirectGameExePath = exe,
                PrimaryModsDir = Path.Combine(tsRoot, "BepInEx", "plugins"),
                SecondaryModsDir = Path.Combine(tsRoot, "BepInEx", "config"),
                HasBepInEx = hasBep,
                ThunderstoreCommunity = g.Community
            };
        }
        return null;
    }
}

public sealed class BepInExPluginsDetector : IGameDetector
{
    public string Id => "bepinex-plugins";
    public int Priority => 700;

    public GameSession? TryDetect(string startDir)
    {
        var bepRoot = BackendDetectionHelpers.FindDirectoryContaining(startDir, dir =>
            Directory.Exists(Path.Combine(dir, "BepInEx", "core")) ||
            Directory.Exists(Path.Combine(dir, "BepInEx", "plugins")));
        if (bepRoot is null) return null;

        var exe = BackendDetectionHelpers.FindMainExe(bepRoot);
        return new GameSession
        {
            GameRootDir = bepRoot,
            AppId = BackendDetectionHelpers.TryReadSteamAppId(bepRoot) ?? "bepinex",
            BackendKind = GameBackendKind.BepInExPlugins,
            BackendSummary = $"BepInEx Plugins ({Path.GetFileName(bepRoot)})",
            BackendShort = "BepInEx",
            LauncherExePath = exe,
            DirectGameExePath = exe,
            PrimaryModsDir = Path.Combine(bepRoot, "BepInEx", "plugins"),
            SecondaryModsDir = Path.Combine(bepRoot, "BepInEx", "config"),
            HasBepInEx = BackendDetectionHelpers.IsBepInExInstalled(bepRoot)
        };
    }
}

public sealed class UnityMonoBepInExDetector : IGameDetector
{
    public string Id => "unity-mono-x64";
    public int Priority => 200;

    public GameSession? TryDetect(string startDir)
    {
        var unityMonoRoot = BackendDetectionHelpers.FindDirectoryContaining(startDir, dir =>
            !File.Exists(Path.Combine(dir, "GameAssembly.dll")) &&
            Directory.GetDirectories(dir, "*_Data").Any(d => File.Exists(Path.Combine(d, "Managed", "mscorlib.dll"))) &&
            BackendDetectionHelpers.FindMainExe(dir) is { } mainExe &&
            BackendDetectionHelpers.Is64BitPe(mainExe));
        if (unityMonoRoot is null) return null;

        var exe = BackendDetectionHelpers.FindMainExe(unityMonoRoot)!;
        bool hasBep = BackendDetectionHelpers.IsBepInExInstalled(unityMonoRoot);
        return new GameSession
        {
            GameRootDir = unityMonoRoot,
            AppId = BackendDetectionHelpers.TryReadSteamAppId(unityMonoRoot) ?? Path.GetFileNameWithoutExtension(exe),
            BackendKind = GameBackendKind.BepInExPlugins,
            BackendSummary = $"Unity Mono (x64) · BepInEx ({(hasBep ? "已就绪" : "未安装 BepInEx")})",
            BackendShort = hasBep ? "BepInEx" : "Unity (无 BepInEx)",
            LauncherExePath = exe,
            DirectGameExePath = exe,
            PrimaryModsDir = Path.Combine(unityMonoRoot, "BepInEx", "plugins"),
            SecondaryModsDir = Path.Combine(unityMonoRoot, "BepInEx", "config"),
            HasBepInEx = hasBep
        };
    }
}