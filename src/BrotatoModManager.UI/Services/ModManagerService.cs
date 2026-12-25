using BrotatoModCli;
using BrotatoModManager.UI.Infrastructure;

namespace BrotatoModManager.UI.Services;

public static class ModManagerService
{
    static ModManagerService()
    {
        ModEngine.FileOperations = new WindowsRecycleBinFileOperations();
        ModEngine.SafetyPolicyProvider = () =>
        {
            var s = UiSettings.Load();
            return new PackageSafetyPolicy(s.EnablePackageSafetyScan, s.BlockedExtensions);
        };
        ModEngine.OnWorkshopMetadataFetched = WorkshopMetaCacheService.UpsertRange;
    }

    public static IFileOperations FileOperations
    {
        get => ModEngine.FileOperations;
        set => ModEngine.FileOperations = value;
    }

    public static void EnsureGameNotRunning(GameSession session, bool force, IProgress<string>? progress = null)
        => ModEngine.EnsureGameNotRunning(session, force, progress);

    public static List<InstalledModInfo> GetInstalledMods(GameSession session)
        => ModEngine.GetInstalledMods(session);

    public static void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
        => ModEngine.SetModEnabled(session, modId, enable, force, progress);

    public static void DeleteModToRecycleBin(GameSession session, string modId, bool isEnabled, bool force, IProgress<string>? progress = null)
        => ModEngine.DeleteModToRecycleBin(session, modId, isEnabled, force, progress);

    public static Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, bool offline, bool force, string? explicitId, string? overrideAppId,
        IProgress<string>? progress, CancellationToken ct = default)
        => ModEngine.InstallAsync(session, target, offline, force, explicitId, overrideAppId, progress, ct);

    public static (int Changed, int Skipped) FixCompatibility(
        GameSession session, IEnumerable<string> modIds, string gameVer, string? mlVer, bool force, IProgress<string>? progress = null)
        => ModEngine.FixCompatibility(session, modIds, gameVer, mlVer, force, progress);

    public static DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
        => ModEngine.RunDiagnostics(session, doFix, force, progress);

    public static void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => ModEngine.LaunchGame(session, keepLogs, progress);

    public static List<string> GetLegacyTrashDirs(GameSession session)
        => ModEngine.GetLegacyTrashDirs(session);

    public static (int Migrated, int Cleaned) HandleLegacyTrash(GameSession session, bool migrateToDisabled)
        => ModEngine.HandleLegacyTrash(session, migrateToDisabled);
}