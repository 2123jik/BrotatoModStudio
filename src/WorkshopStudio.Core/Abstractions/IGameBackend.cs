namespace WorkshopStudio.Core.Abstractions;

public enum ModSourceKind
{
    LocalFile,
    SteamWorkshop,
    Thunderstore,
    NexusMods,
    GitHubRelease
}

public enum HealthSeverity
{
    Ok,
    Info,
    Warning,
    Error,
    Fixed
}

public sealed record HealthIssue(
    HealthSeverity Severity,
    string Code,
    string Title,
    string Detail,
    bool CanAutoFix);

public sealed record DetectedGame(
    string BackendId,
    string GameRootDir,
    string AppId,
    string DisplaySummary,
    string ShortLabel,
    string PrimaryModsDir,
    string? SecondaryModsDir,
    string? LauncherExePath,
    string? DirectGameExePath,
    IReadOnlyDictionary<string, string>? Properties = null);

public sealed record ModInstallRequest(
    string Target,
    bool Offline,
    bool Force,
    string? ExplicitModId = null,
    string? OverrideAppId = null);

public sealed record ModInstallResult(
    DetectedGame UpdatedGame,
    string ModId,
    string Title);

/// <summary>
/// Contract for a single game/modloader integration (Goldberg, SMAPI, tModLoader, BepInEx, Unreal, etc.).
/// Adding a new game engine should only require adding one implementation and registering it.
/// </summary>
public interface IGameBackend
{
    string Id { get; }
    string DisplayName { get; }
    int Priority { get; }
    ModSourceKind DefaultSource { get; }

    DetectedGame? TryDetect(string startDir);
    Task<ModInstallResult> InstallAsync(DetectedGame game, ModInstallRequest request, IProgress<string>? progress, CancellationToken ct = default);
    void SetModEnabled(DetectedGame game, string modId, bool enable, bool force, IProgress<string>? progress = null);
    void DeleteMod(DetectedGame game, string modId, bool isEnabled, bool force, IProgress<string>? progress = null);
    IReadOnlyList<HealthIssue> Diagnose(DetectedGame game);
    Task<int> AutoFixAsync(DetectedGame game, bool force, IProgress<string>? progress, CancellationToken ct = default);
    string? ResolveBrowseUrl(DetectedGame game, string languageParam);
}