using System.Text.RegularExpressions;
using System.Windows.Media;
using BrotatoModCli;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Services;

namespace BrotatoModManager.UI.Models;

public enum ToastKind { Info, Success, Warning, Error }

public sealed class ToastMessage
{
    public ToastKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
}

public sealed class GameProfileItem
{
    public string RootDir { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public override string ToString() => DisplayName;
}

public sealed class InstalledModRow : ObservableObject
{
    private ImageSource? _thumbnail;
    private bool _hasUpdate;
    private long _remoteTimeCreated;
    private long _remoteTimeUpdated;
    private string _workshopDescription = "";
    private string _translatedDescription = "";
    private bool _showTranslated;
    private long _subscriptions;
    private List<string> _tags = new();
    private List<string> _missingDependencies = new();

    public required InstalledModInfo Info { get; init; }
    public string ModId => Info.ModId;
    public string Title => Info.Title;
    public string Author => !string.IsNullOrWhiteSpace(Info.Manifest?.Namespace) ? Info.Manifest!.Namespace : Loc.Instance.T("未知", "Unknown");
    public string PrimaryFilename => string.IsNullOrEmpty(Info.PrimaryFilename) ? "(none)" : Info.PrimaryFilename;
    public long SizeBytes => Info.ActualSize > 0 ? Info.ActualSize : Info.RecordedSize;
    public int FileCount => Info.LocalExtras?.FileCount ?? 0;
    private bool HasRealLocalCreated => IsWorkshopId && Info.TimeCreated > 0 && Math.Abs(Info.TimeCreated - Info.TimeAdded) > 2;
    private bool HasRealLocalUpdated => Info.TimeUpdated > 0 && (!IsWorkshopId || Math.Abs(Info.TimeUpdated - Info.TimeAdded) > 2);

    public long TimeCreated => RemoteTimeCreated > 0 ? RemoteTimeCreated : (HasRealLocalCreated ? Info.TimeCreated : 0);
    public string TimeCreatedText => TimeCreated > 0
        ? DateTimeOffset.FromUnixTimeSeconds(TimeCreated).ToLocalTime().ToString("yyyy/M/d")
        : "-";

    public long TimeUpdated => RemoteTimeUpdated > 0 ? RemoteTimeUpdated : (HasRealLocalUpdated ? Info.TimeUpdated : 0);
    public string TimeUpdatedText => TimeUpdated > 0
        ? DateTimeOffset.FromUnixTimeSeconds(TimeUpdated).ToLocalTime().ToString("yyyy/M/d")
        : "-";
    public bool IsWorkshopId => Info.ModId.All(char.IsDigit) && Info.ModId.Length >= 5 && !Info.ModId.StartsWith("19");
    public string SourceLabel => Info.SourceOverride ?? (IsWorkshopId ? "Workshop" : "Local");

    public bool HasWs => Info.HasWsFiles;
    public bool HasEmu => Info.HasEmuFiles;
    public bool InJson => Info.InModsJson;
    public bool IsEnabled => Info.IsEnabled;
    public bool IsDisabled => !Info.IsEnabled;
    public bool IsHealthy => !Info.IsEnabled || (Info.HasWsFiles && Info.HasEmuFiles && Info.InModsJson && Info.PrimaryFileExists);
    public bool HasSyncIssue => Info.IsEnabled && !IsHealthy;

    public string SyncIssueTooltip
    {
        get
        {
            var probs = new List<string>();
            if (!HasWs) probs.Add(Loc.Instance.T("workshop/content 缺失", "Missing workshop files"));
            if (!HasEmu) probs.Add(Loc.Instance.T("steam_settings/mods 缺失", "Missing emu files"));
            if (!InJson) probs.Add(Loc.Instance.T("mods.json 未登记", "Missing mods.json entry"));
            else if (!Info.PrimaryFileExists) probs.Add(Loc.Instance.T("主文件不匹配", "Primary file mismatch"));
            return string.Join(" · ", probs);
        }
    }

    public string ManifestVersion => Info.Manifest?.Version ?? "-";
    public string ManifestId => Info.Manifest?.FullId ?? "(no manifest.json)";
    public string GameCompatSummary => Info.CompatOverride ?? (Info.Manifest is { CompatibleGameVersions.Count: > 0 } ? string.Join(", ", Info.Manifest.CompatibleGameVersions) : "-");
    public string DependenciesSummary => Info.Manifest is { Dependencies.Count: > 0 } ? string.Join(", ", Info.Manifest.Dependencies) : Loc.Instance.T("无", "None");

    public string? WebUrl
    {
        get
        {
            if (IsWorkshopId)
                return string.Format(AppConstants.WorkshopItemUrlFormat, ModId, UiSettings.Load().SteamLanguageParam);
            return !string.IsNullOrWhiteSpace(Info.LocalExtras?.WebsiteUrl) ? Info.LocalExtras!.WebsiteUrl : null;
        }
    }

    public string OriginalDescription
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_workshopDescription)) return _workshopDescription;
            if (!string.IsNullOrWhiteSpace(Info.LocalExtras?.ManifestDescription)) return Info.LocalExtras!.ManifestDescription;
            if (!string.IsNullOrWhiteSpace(Info.LocalExtras?.ReadmeText)) return Info.LocalExtras!.ReadmeText;
            return "";
        }
    }

    public string DisplayDescription => ShowTranslated && !string.IsNullOrWhiteSpace(_translatedDescription)
        ? _translatedDescription
        : OriginalDescription;

    public bool HasRealDescription => !string.IsNullOrWhiteSpace(OriginalDescription);

    public bool ShowTranslated
    {
        get => _showTranslated;
        set
        {
            if (SetProperty(ref _showTranslated, value))
            {
                OnPropertyChanged(nameof(DisplayDescription));
                OnPropertyChanged(nameof(ShortSummary));
                OnPropertyChanged(nameof(TranslateButtonText));
            }
        }
    }

    public string TranslateButtonText => ShowTranslated && !string.IsNullOrWhiteSpace(_translatedDescription)
        ? Loc.Instance.BtnOriginal
        : Loc.Instance.BtnTranslate;

    public string TranslatedDescription
    {
        get => _translatedDescription;
        set { if (SetProperty(ref _translatedDescription, value)) { OnPropertyChanged(nameof(DisplayDescription)); OnPropertyChanged(nameof(ShortSummary)); } }
    }

    public long Subscriptions
    {
        get => _subscriptions;
        set { if (SetProperty(ref _subscriptions, value)) OnPropertyChanged(nameof(SubscriptionsText)); }
    }

    public string SubscriptionsText => Subscriptions > 0 ? $"{Subscriptions:N0} {Loc.Instance.T("订阅", "subs")}" : "";

    public List<string> Tags { get => _tags; set { if (SetProperty(ref _tags, value)) OnPropertyChanged(nameof(HasTags)); } }
    public bool HasTags => _tags.Count > 0;

    public List<string> MissingDependencies
    {
        get => _missingDependencies;
        set
        {
            if (SetProperty(ref _missingDependencies, value))
            {
                OnPropertyChanged(nameof(HasMissingDependencies));
                OnPropertyChanged(nameof(MissingDepsWarning));
            }
        }
    }

    public bool HasMissingDependencies => _missingDependencies.Count > 0;
    public string MissingDepsWarning => Loc.Instance.T("缺少前置: ", "Missing dep: ") + string.Join(", ", _missingDependencies);

    public string ShortSummary
    {
        get
        {
            var raw = ShowTranslated && !string.IsNullOrWhiteSpace(_translatedDescription)
                ? _translatedDescription
                : (!string.IsNullOrWhiteSpace(Info.LocalExtras?.ManifestDescription) ? Info.LocalExtras!.ManifestDescription : _workshopDescription);
            if (string.IsNullOrWhiteSpace(raw)) return Loc.Instance.T("暂无简介", "No description");
            var oneLine = Regex.Replace(TextTranslatorService.CleanSteamBbCode(raw), @"[\r\n\t]+", " ");
            oneLine = Regex.Replace(oneLine, @"\s{2,}", " ").Trim();
            return oneLine.Length > 150 ? oneLine[..150] + "..." : oneLine;
        }
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Author));
        OnPropertyChanged(nameof(SyncIssueTooltip));
        OnPropertyChanged(nameof(GameCompatSummary));
        OnPropertyChanged(nameof(DependenciesSummary));
        OnPropertyChanged(nameof(DisplayDescription));
        OnPropertyChanged(nameof(ShortSummary));
        OnPropertyChanged(nameof(TranslateButtonText));
        OnPropertyChanged(nameof(SubscriptionsText));
        OnPropertyChanged(nameof(MissingDepsWarning));
    }

    public void ApplyWorkshopMeta(RichWorkshopMetadata meta)
    {
        _workshopDescription = TextTranslatorService.CleanSteamBbCode(meta.Description);
        Subscriptions = meta.Subscriptions;
        Tags = meta.Tags ?? new List<string>();
        RemoteTimeCreated = meta.TimeCreated;
        RemoteTimeUpdated = meta.TimeUpdated;
        if (meta.TimeUpdated > 0 && Info.TimeUpdated > 0 && meta.TimeUpdated > Info.TimeUpdated)
            HasUpdate = true;

        OnPropertyChanged(nameof(OriginalDescription));
        OnPropertyChanged(nameof(DisplayDescription));
        OnPropertyChanged(nameof(HasRealDescription));
        OnPropertyChanged(nameof(ShortSummary));
    }

    public void EvaluateDependencies(HashSet<string> installedIds)
    {
        if (Info.Manifest is not { Dependencies.Count: > 0 }) { MissingDependencies = new List<string>(); return; }
        var missing = new List<string>();
        foreach (var dep in Info.Manifest.Dependencies)
        {
            var normalized = Regex.Replace(dep.Trim(), @"-\d+(\.\d+)*.*$", "");
            if (normalized.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase)) continue;
            if (!installedIds.Contains(normalized) && !installedIds.Contains(dep.Trim()))
                missing.Add(normalized);
        }
        MissingDependencies = missing;
    }

    public ImageSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }
    public bool HasUpdate { get => _hasUpdate; set => SetProperty(ref _hasUpdate, value); }
    public long RemoteTimeCreated
    {
        get => _remoteTimeCreated;
        set { if (SetProperty(ref _remoteTimeCreated, value)) { OnPropertyChanged(nameof(TimeCreated)); OnPropertyChanged(nameof(TimeCreatedText)); } }
    }
    public long RemoteTimeUpdated
    {
        get => _remoteTimeUpdated;
        set { if (SetProperty(ref _remoteTimeUpdated, value)) { OnPropertyChanged(nameof(TimeUpdated)); OnPropertyChanged(nameof(TimeUpdatedText)); } }
    }
}

public sealed class CachedModRow : ObservableObject
{
    private bool _isChecked;
    public required CachedModInfo Info { get; init; }
    public string ModId => Info.ModId;
    public string DisplayTitle { get; init; } = "";
    public string Description { get; init; } = "";
    public long SizeBytes => Info.SizeBytes;
    public bool IsInstalled { get; init; }
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

public sealed class DiagnosticRow
{
    public required DiagnosticItem Item { get; init; }
    public DiagSeverity Severity => Item.Severity;
    public string Category => Item.Category;
    public string Title => Item.Title;
    public string Detail => Item.Detail;
    public string BadgeText => Item.Severity switch
    {
        DiagSeverity.Ok => Loc.Instance.T("正常", "OK"),
        DiagSeverity.Fixed => Loc.Instance.T("已修复", "FIXED"),
        DiagSeverity.Warning => Loc.Instance.T("警告", "WARN"),
        DiagSeverity.Error => Loc.Instance.T("异常", "ERR"),
        _ => Loc.Instance.T("提示", "INFO")
    };
}