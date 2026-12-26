using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Services;

namespace BrotatoModManager.UI.Models;

public sealed class ModDetailModel
{
    private readonly InstalledModRow? _backingRow;

    public required string ModId { get; init; }
    public required string CleanId { get; init; }
    public required string IdLabel { get; init; }
    public required string Title { get; init; }
    public required string Author { get; init; }
    public required string StatusText { get; init; }
    public bool IsStatusPositive { get; init; }
    public required string VersionText { get; init; }
    public required string SourceLabel { get; init; }
    public string? CompatBadge { get; init; }
    public bool HasUpdate { get; init; }
    public ImageSource? Thumbnail { get; init; }
    public List<string> Tags { get; init; } = new();
    public long Subscriptions { get; init; }
    public required string PrimaryFilename { get; init; }
    public long SizeBytes { get; init; }
    public int FileCount { get; init; }
    public required string LastUpdatedText { get; init; }
    public string? MissingDepsWarning { get; init; }
    public string? SyncIssueWarning { get; init; }
    public string? DependenciesText { get; init; }
    public string? WebUrl { get; init; }
    public string? LocalLocationPath { get; init; }

    public string OriginalDescription { get; init; } = "";
    public string TranslatedDescription { get; set; } = "";
    public bool ShowTranslated { get; set; }
    public bool HasDescription => !string.IsNullOrWhiteSpace(OriginalDescription);
    public string ActiveDescription => ShowTranslated && !string.IsNullOrWhiteSpace(TranslatedDescription)
        ? TranslatedDescription
        : OriginalDescription;

    public void SyncTranslationToBacking()
    {
        if (_backingRow is null) return;
        _backingRow.TranslatedDescription = TranslatedDescription;
        _backingRow.ShowTranslated = ShowTranslated;
    }

    public static ModDetailModel FromInstalled(InstalledModRow row)
    {
        bool en = Loc.Instance.IsEnglish;
        string cleanId = CleanInternalId(row.ModId);
        string idLabel = row.IsWorkshopId
            ? (en ? "Workshop ID" : "工坊 ID")
            : (row.SourceLabel.Equals("Thunderstore", StringComparison.OrdinalIgnoreCase)
                ? (en ? "Package" : "包标识")
                : (en ? "Identifier" : "Mod 标识"));

        var deps = row.DependenciesSummary;
        return new ModDetailModel(row)
        {
            ModId = row.ModId,
            CleanId = cleanId,
            IdLabel = idLabel,
            Title = row.Title,
            Author = row.Author,
            StatusText = row.IsEnabled ? (en ? "Enabled" : "已启用") : (en ? "Disabled" : "已禁用"),
            IsStatusPositive = row.IsEnabled,
            VersionText = row.ManifestVersion is "-" or "" ? "N/A" : $"v{row.ManifestVersion.TrimStart('v', 'V')}",
            SourceLabel = row.SourceLabel,
            CompatBadge = string.IsNullOrWhiteSpace(row.GameCompatSummary) || row.GameCompatSummary == "-" ? null : row.GameCompatSummary,
            HasUpdate = row.HasUpdate,
            Thumbnail = row.Thumbnail,
            Tags = row.Tags.ToList(),
            Subscriptions = row.Subscriptions,
            PrimaryFilename = row.PrimaryFilename,
            SizeBytes = row.SizeBytes,
            FileCount = row.FileCount,
            LastUpdatedText = row.TimeUpdatedText,
            MissingDepsWarning = row.HasMissingDependencies ? row.MissingDepsWarning : null,
            SyncIssueWarning = row.HasSyncIssue ? ((en ? "Sync issue: " : "同步异常：") + row.SyncIssueTooltip) : null,
            DependenciesText = string.IsNullOrWhiteSpace(deps) || deps is "无" or "None" ? null : deps,
            WebUrl = row.WebUrl,
            LocalLocationPath = row.Info.WsDir,
            OriginalDescription = row.OriginalDescription,
            TranslatedDescription = row.TranslatedDescription,
            ShowTranslated = row.ShowTranslated
        };
    }

    public static ModDetailModel FromRemoteWorkshop(
        string modId,
        string fallbackTitle,
        long fallbackSize,
        ImageSource? thumb,
        RichWorkshopMetadata? meta,
        string url)
    {
        bool en = Loc.Instance.IsEnglish;
        string desc = TextTranslatorService.CleanSteamBbCode(meta?.Description);
        string cached = TranslationCacheService.TryGet(desc, UiSettings.Load().TranslateTargetCode) ?? "";
        long updated = meta?.TimeUpdated ?? 0;

        return new ModDetailModel(null)
        {
            ModId = modId,
            CleanId = modId,
            IdLabel = en ? "Workshop ID" : "工坊 ID",
            Title = meta?.Title ?? fallbackTitle,
            Author = en ? "Steam Workshop" : "Steam 创意工坊",
            StatusText = en ? "Not Installed" : "未安装",
            IsStatusPositive = false,
            VersionText = "N/A",
            SourceLabel = "Workshop",
            Thumbnail = thumb,
            Tags = meta?.Tags?.ToList() ?? new List<string>(),
            Subscriptions = meta?.Subscriptions ?? 0,
            PrimaryFilename = string.IsNullOrWhiteSpace(meta?.FileName) ? "(Steam Workshop)" : meta!.FileName!,
            SizeBytes = meta?.FileSize ?? fallbackSize,
            FileCount = 0,
            LastUpdatedText = updated > 0
                ? DateTimeOffset.FromUnixTimeSeconds(updated).ToLocalTime().ToString("yyyy/M/d")
                : "-",
            WebUrl = url,
            OriginalDescription = desc,
            TranslatedDescription = cached,
            ShowTranslated = !string.IsNullOrWhiteSpace(cached)
        };
    }

    private ModDetailModel(InstalledModRow? backingRow) => _backingRow = backingRow;

    private static string CleanInternalId(string id)
    {
        if (id.StartsWith("__loose__:", StringComparison.Ordinal)) return id["__loose__:".Length..];
        if (id.StartsWith("__ue4ss__:", StringComparison.Ordinal)) return id["__ue4ss__:".Length..];
        return id;
    }
}