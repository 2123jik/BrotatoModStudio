using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Backends;

namespace WorkshopStudio.Core.Services;

public sealed record LocalModExtras(string ManifestDescription, string WebsiteUrl, int FileCount, string ReadmeText);

public sealed record InstalledModInfo(
    string ModId,
    string Title,
    string PrimaryFilename,
    long RecordedSize,
    long ActualSize,
    long TimeAdded,
    long TimeCreated,
    long TimeUpdated,
    bool InModsJson,
    bool HasWsFiles,
    bool HasEmuFiles,
    bool PrimaryFileExists,
    string WsDir,
    string EmuDir,
    ModManifestInfo? Manifest,
    LocalModExtras? LocalExtras = null,
    bool IsEnabled = true,
    string? SourceOverride = null,
    string? CompatOverride = null);

public enum DiagSeverity { Ok, Info, Warning, Error, Fixed }
public sealed record DiagnosticItem(DiagSeverity Severity, string Category, string Title, string Detail);
public sealed record DiagnosticReport(int IssuesCount, int FixedCount, List<DiagnosticItem> Items);

public sealed record PackageSafetyPolicy(bool Enabled, IReadOnlyList<string> BlockedExtensions)
{
    public static PackageSafetyPolicy Default { get; } = new(
        true,
        new[] { ".dll", ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".scr", ".com", ".msi" });
}

public sealed record ModInstallOptions(
    bool Offline,
    bool Force,
    string? ExplicitId = null,
    string? OverrideAppId = null);

public interface IModBackendHandler
{
    GameBackendKind Kind { get; }
    List<InstalledModInfo> GetInstalledMods(GameSession session);
    Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session,
        string target,
        ModInstallOptions options,
        IProgress<string>? progress,
        CancellationToken ct = default);
    void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null);
    void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null);
    DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null);
    void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null);
}