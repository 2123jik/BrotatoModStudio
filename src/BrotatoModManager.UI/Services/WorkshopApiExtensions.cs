using BrotatoModManager.UI.Infrastructure;
using WorkshopStudio.Core.Services;

namespace BrotatoModManager.UI.Services;

public static class WorkshopApiExtensions
{
    public static string? GetSteamCmdExePath()
        => SteamWorkshopClient.GetSteamCmdExePath();

    public static Task<RichWorkshopMetadata?> FetchRichSingleAsync(string modId, CancellationToken ct = default)
        => SteamWorkshopClient.FetchRichSingleAsync(modId, WorkshopMetaCacheService.UpsertRange, ct);

    public static Task<Dictionary<string, RichWorkshopMetadata>> FetchRichBatchAsync(
        IEnumerable<string> modIds, CancellationToken ct = default)
        => SteamWorkshopClient.FetchRichBatchAsync(modIds, WorkshopMetaCacheService.UpsertRange, ct);

    public static Task<(string ContentPath, bool IsDirectory, bool IsTemp)> DownloadModQuietAsync(
        string appId, string modId, RichWorkshopMetadata? meta, IProgress<string>? progress, CancellationToken ct = default)
        => SteamWorkshopClient.DownloadModQuietAsync(appId, modId, meta, progress, ct);
}