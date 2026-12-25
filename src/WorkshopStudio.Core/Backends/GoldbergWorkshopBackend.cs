using BrotatoModCli;

namespace WorkshopStudio.Core.Backends;

public sealed class GoldbergWorkshopDetector : IGameDetector
{
    public string Id => "goldberg-workshop";
    public int Priority => 500;

    public GameSession? TryDetect(string startDir)
    {
        var ws = GamePaths.TryResolveFromAnyPath(startDir);
        if (ws is null || (ws.SteamSettingsDir is null && !ws.HasColdClientIni && ws.AppId != "1942280"))
            return null;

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
}

public sealed class FallbackWorkshopDetector : IGameDetector
{
    public string Id => "workshop-fallback";
    public int Priority => 300;

    public GameSession? TryDetect(string startDir)
    {
        var ws = GamePaths.TryResolveFromAnyPath(startDir);
        if (ws is null) return null;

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
}