using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Backends;
using WorkshopStudio.Core.Backends.Handlers;
using WorkshopStudio.Core.Infrastructure;

namespace WorkshopStudio.Core.Services;

public static class ModEngine
{
    private static readonly Dictionary<GameBackendKind, IModBackendHandler> Handlers = new();

    static ModEngine()
    {
        RegisterHandler(new GoldbergWorkshopHandler());
        RegisterHandler(new SmapiHandler());
        RegisterHandler(new TerrariaHandler());
        RegisterHandler(new BepInExHandler());
        RegisterHandler(new UnrealPaksHandler());
        RegisterHandler(new GenericFolderHandler());
    }

    public static IFileOperations FileOperations { get; set; } = new TrashFolderFileOperations();
    public static Func<PackageSafetyPolicy> SafetyPolicyProvider { get; set; } = () => PackageSafetyPolicy.Default;
    public static Action<IEnumerable<RichWorkshopMetadata>>? OnWorkshopMetadataFetched { get; set; }

    public static void RegisterHandler(IModBackendHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Handlers[handler.Kind] = handler;
    }

    private static IModBackendHandler GetHandler(GameSession session)
        => Handlers.TryGetValue(session.BackendKind, out var h)
            ? h
            : throw new NotSupportedException($"未注册后端处理器: {session.BackendKind}");

    public static void EnsureGameNotRunning(GameSession session, bool force, IProgress<string>? progress = null)
        => ModBackendHelpers.EnsureGameNotRunning(session, force, progress);

    public static List<InstalledModInfo> GetInstalledMods(GameSession session)
        => GetHandler(session).GetInstalledMods(session);

    public static Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session,
        string target,
        bool offline,
        bool force,
        string? explicitId,
        string? overrideAppId,
        IProgress<string>? progress,
        CancellationToken ct = default)
    {
        EnsureGameNotRunning(session, force, progress);
        return GetHandler(session).InstallAsync(
            session, target, new ModInstallOptions(offline, force, explicitId, overrideAppId), progress, ct);
    }

    public static void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        EnsureGameNotRunning(session, force, progress);
        GetHandler(session).SetModEnabled(session, modId, enable, force, progress);
    }

    public static void DeleteModToRecycleBin(GameSession session, string modId, bool isEnabled, bool force, IProgress<string>? progress = null)
    {
        EnsureGameNotRunning(session, force, progress);
        GetHandler(session).DeleteMod(session, modId, isEnabled, force, FileOperations, progress);
    }

    public static (int Changed, int Skipped) FixCompatibility(
        GameSession session, IEnumerable<string> modIds, string gameVer, string? mlVer, bool force, IProgress<string>? progress = null)
    {
        if (session.BackendKind != GameBackendKind.GoldbergWorkshop || session.WorkshopPaths is null)
            return (0, modIds.Count());
        EnsureGameNotRunning(session, force, progress);
        return GoldbergWorkshopHandler.FixCompatibility(session, modIds, gameVer, mlVer, force, progress);
    }

    public static DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        if (doFix) EnsureGameNotRunning(session, force, progress);
        return GetHandler(session).RunDiagnostics(session, doFix, force, progress);
    }

    public static void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => GetHandler(session).LaunchGame(session, keepLogs, progress);

    public static List<string> GetLegacyTrashDirs(GameSession session)
        => session.WorkshopPaths is { } p && Directory.Exists(p.TrashDir)
            ? Directory.GetDirectories(p.TrashDir).ToList()
            : new List<string>();

    public static (int Migrated, int Cleaned) HandleLegacyTrash(GameSession session, bool migrateToDisabled)
    {
        if (session.WorkshopPaths is not { } paths) return (0, 0);
        int migrated = 0, cleaned = 0;
        var dirs = GetLegacyTrashDirs(session);
        if (dirs.Count == 0) return (0, 0);

        if (migrateToDisabled)
        {
            Directory.CreateDirectory(session.DisabledRootDir);
            var activeIds = GetInstalledMods(session).Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs.OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                var meta = ModBackendHelpers.ReadTrashMeta(dir);
                bool isOverwrite = string.Equals(meta.Reason, "pre_overwrite", StringComparison.OrdinalIgnoreCase) ||
                                   Path.GetFileName(dir).EndsWith("_pre_overwrite", StringComparison.OrdinalIgnoreCase);
                if (!isOverwrite && !string.IsNullOrWhiteSpace(meta.ModId) && !activeIds.Contains(meta.ModId))
                {
                    var dst = Path.Combine(session.DisabledRootDir, FileOps.SanitizeFileName(meta.ModId));
                    if (!Directory.Exists(dst)) { FileOps.MoveDirectorySafe(dir, dst); activeIds.Add(meta.ModId); migrated++; continue; }
                }
                FileOperations.DeleteDirectory(dir, sendToRecycleBin: true);
                cleaned++;
            }
        }
        else
        {
            FileOperations.DeleteDirectory(paths.TrashDir, sendToRecycleBin: true);
            cleaned = dirs.Count;
        }
        return (migrated, cleaned);
    }
}