using System.Diagnostics;
using BrotatoModCli;

namespace WorkshopStudio.Core.Backends;

public enum GameBackendKind
{
    GoldbergWorkshop,
    SmapiMods,
    TerrariaTModLoader,
    BepInExPlugins,
    UnrealPaks,
    GenericModsFolder
}

public interface IGameDetector
{
    string Id { get; }
    int Priority { get; }
    GameSession? TryDetect(string startDir);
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
    public bool HasTmodLoader { get; init; }
    public bool HasBepInEx { get; init; }
    public string? ThunderstoreCommunity { get; init; }
    public string? UnrealProjectDir { get; init; }
    public string? UnrealWin64Dir { get; init; }

    public string WorkshopAppId => BackendKind == GameBackendKind.TerrariaTModLoader ? "1281930" : AppId;
    public bool IsStardew => BackendKind == GameBackendKind.SmapiMods;
    public bool IsTerraria => BackendKind == GameBackendKind.TerrariaTModLoader;
    public bool IsBepInEx => BackendKind == GameBackendKind.BepInExPlugins;
    public bool IsUnreal => BackendKind == GameBackendKind.UnrealPaks;
    public bool IsBrotato => AppId == "1942280";
    public bool UsesSteamWorkshop => BackendKind is GameBackendKind.GoldbergWorkshop or GameBackendKind.TerrariaTModLoader;
    public string DisabledRootDir => Path.Combine(GameRootDir, "_bmod_disabled", AppId);

    public static GameSession? TryResolve(string inputPath)
        => DefaultGameBackendCatalog.TryResolve(inputPath);

    public static bool IsBepInExInstalled(string rootDir)
        => BackendDetectionHelpers.IsBepInExInstalled(rootDir);

    public List<string> GetRunningProcesses()
    {
        if (WorkshopPaths is not null) return WorkshopPaths.GetRunningGameProcesses();
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(DirectGameExePath)) candidates.Add(Path.GetFileNameWithoutExtension(DirectGameExePath));
        if (!string.IsNullOrWhiteSpace(LauncherExePath)) candidates.Add(Path.GetFileNameWithoutExtension(LauncherExePath));
        if (IsStardew) { candidates.Add("Stardew Valley"); candidates.Add("StardewModdingAPI"); }
        else if (IsTerraria) { candidates.Add("Terraria"); candidates.Add("tModLoader"); }

        var hits = new List<string>();
        foreach (var name in candidates)
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { hits.Add($"{p.ProcessName} (PID {p.Id})"); }
                catch { }
                finally { p.Dispose(); }
            }
        return hits;
    }
}