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
    public bool IsHovered { get; set; }
    public bool IsActionableError => Kind is ToastKind.Error or ToastKind.Warning;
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
    private RichWorkshopMetadata? _lastMeta;
    private string _localizedTitle = "";

    public required InstalledModInfo Info { get; init; }
    public string ModId => Info.ModId;
    public string Title => !string.IsNullOrWhiteSpace(_localizedTitle) ? _localizedTitle : Info.Title;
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
    public bool IsWorkshopId

    {

        get

        {

            if (Info.SourceOverride is not null && !Info.SourceOverride.Equals("Workshop", StringComparison.OrdinalIgnoreCase))

                return false;

            if (!Info.ModId.All(char.IsDigit) || Info.ModId.Length < 5) return false;

            if (long.TryParse(Info.ModId, out var num) && num is >= 1_900_000_000 and <= 1_999_999_999)

                return WorkshopMetaCacheService.LoadAll().ContainsKey(Info.ModId);

            return true;

        }

    }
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
            if (!string.IsNullOrWhiteSpace(Info.LocalExtras?.ManifestDescription)) return TextTranslatorService.CleanSteamBbCode(Info.LocalExtras!.ManifestDescription);
            if (!string.IsNullOrWhiteSpace(Info.LocalExtras?.ReadmeText)) return TextTranslatorService.CleanSteamBbCode(Info.LocalExtras!.ReadmeText);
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

    public bool HasTranslatedDescription => !string.IsNullOrWhiteSpace(_translatedDescription);

    public string TranslatedDescription
    {
        get => _translatedDescription;
        set
        {
            if (SetProperty(ref _translatedDescription, value))
            {
                OnPropertyChanged(nameof(HasTranslatedDescription));
                OnPropertyChanged(nameof(DisplayDescription));
                OnPropertyChanged(nameof(ShortSummary));
                OnPropertyChanged(nameof(TranslateButtonText));
            }
        }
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
                : OriginalDescription;
            if (string.IsNullOrWhiteSpace(raw)) return Loc.Instance.T("暂无简介", "No description");
            var oneLine = Regex.Replace(TextTranslatorService.CleanSteamBbCode(raw), @"[\r\n\t]+", " ");
            oneLine = Regex.Replace(oneLine, @"\s{2,}", " ").Trim();
            return oneLine.Length > 150 ? oneLine[..150] + "..." : oneLine;
        }
    }

        public void RefreshLocalizedText()

    {

        if (_lastMeta is not null)

        {

            var lang = UiSettings.Load().SteamLanguageParam;

            _localizedTitle = _lastMeta.GetTitle(lang);

            _workshopDescription = TextTranslatorService.CleanSteamBbCode(_lastMeta.GetDescription(lang));

        }



        RestoreCachedTranslation();
        OnPropertyChanged(nameof(Title));

        OnPropertyChanged(nameof(Author));

        OnPropertyChanged(nameof(SyncIssueTooltip));

        OnPropertyChanged(nameof(GameCompatSummary));

        OnPropertyChanged(nameof(DependenciesSummary));

        OnPropertyChanged(nameof(OriginalDescription));

        OnPropertyChanged(nameof(DisplayDescription));

        OnPropertyChanged(nameof(HasRealDescription));

        OnPropertyChanged(nameof(ShortSummary));

        OnPropertyChanged(nameof(TranslateButtonText));

        OnPropertyChanged(nameof(SubscriptionsText));

        OnPropertyChanged(nameof(MissingDepsWarning));

    }


    public void RestoreCachedTranslation()
    {
        var orig = OriginalDescription;
        var cached = string.IsNullOrWhiteSpace(orig)
            ? null
            : TranslationCacheService.TryGet(orig, UiSettings.Load().TranslateTargetCode);

        _translatedDescription = cached ?? "";
        _showTranslated = !string.IsNullOrWhiteSpace(cached);
        OnPropertyChanged(nameof(TranslatedDescription));
        OnPropertyChanged(nameof(HasTranslatedDescription));
        OnPropertyChanged(nameof(ShowTranslated));
        OnPropertyChanged(nameof(DisplayDescription));
        OnPropertyChanged(nameof(ShortSummary));
        OnPropertyChanged(nameof(TranslateButtonText));
    }
    public void ApplyWorkshopMeta(RichWorkshopMetadata meta)

    {

        _lastMeta = meta;

        var lang = UiSettings.Load().SteamLanguageParam;

        _localizedTitle = meta.GetTitle(lang);

        _workshopDescription = TextTranslatorService.CleanSteamBbCode(meta.GetDescription(lang));

        Subscriptions = meta.Subscriptions;

        Tags = meta.Tags ?? new List<string>();

        RemoteTimeCreated = meta.TimeCreated;

        RemoteTimeUpdated = meta.TimeUpdated;

        if (meta.TimeUpdated > 0 && Info.TimeUpdated > 0 && meta.TimeUpdated > Info.TimeUpdated)

            HasUpdate = true;



        OnPropertyChanged(nameof(Title));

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

public sealed class CollectionSummaryRow : ObservableObject
{
    private ImageSource? _thumbnail;

    public required WorkshopCollectionSummary Summary { get; init; }
    public string CollectionId => Summary.CollectionId;
    public string Title => Summary.Title;
    public string? Author => Summary.Author;
    public string? PreviewUrl => Summary.PreviewUrl;
    public long Subscriptions => Summary.Subscriptions;

    public int ModCount => Summary.ModCount;

    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (ModCount > 0) parts.Add($"{ModCount} {Loc.Instance.T("个 Mod", "mods")}");
            if (Subscriptions > 0) parts.Add($"{Subscriptions:N0} {Loc.Instance.T("订阅", "subs")}");
            if (parts.Count == 0) parts.Add($"ID: {CollectionId}");
            return string.Join(" · ", parts);
        }
    }

    public string ShortDescription
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Summary.Description)) return "";
            var oneLine = Regex.Replace(TextTranslatorService.CleanSteamBbCode(Summary.Description), @"[\r\n\t]+", " ");
            oneLine = Regex.Replace(oneLine, @"\s{2,}", " ").Trim();
            return oneLine.Length > 90 ? oneLine[..90] + "..." : oneLine;
        }
    }

    public ImageSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }
}

public sealed class CollectionModRow : ObservableObject

{

    private bool _isChecked;

    private bool _isInstalled;

    private ImageSource? _thumbnail;



    public required string ModId { get; init; }

    public string Title { get; init; } = "";

    public string Description { get; init; } = "";

    public long FileSize { get; init; }

    public string? PreviewUrl { get; init; }

    public bool IsUnavailable { get; init; }

    public string UnavailableBadge { get; init; } = "";



    public string SizeText

    {

        get

        {

            if (IsUnavailable || FileSize <= 0) return "-";

            string[] units = { "B", "KB", "MB", "GB" };

            double size = FileSize;

            int idx = 0;

            while (size >= 1024 && idx < units.Length - 1) { size /= 1024; idx++; }

            return $"{size:F2} {units[idx]}";

        }

    }



    public string ShortDescription

    {

        get

        {

            if (IsUnavailable)

                return Loc.Instance.T($"ID: {ModId} · 已被作者删除、隐藏或设为私密，无法下载", $"ID: {ModId} · Removed, hidden, or private on Steam");

            if (string.IsNullOrWhiteSpace(Description)) return $"ID: {ModId}";

            var oneLine = Regex.Replace(TextTranslatorService.CleanSteamBbCode(Description), @"[\r\n\t]+", " ");

            oneLine = Regex.Replace(oneLine, @"\s{2,}", " ").Trim();

            return oneLine.Length > 100 ? oneLine[..100] + "..." : oneLine;

        }

    }



    public bool IsInstalled { get => _isInstalled; set => SetProperty(ref _isInstalled, value); }

    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }

    public ImageSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }

}


public sealed class UploadModRow : ObservableObject
{
    private bool _isChecked;
    private bool _alreadyInCollection;

    public required string ModId { get; init; }
    public string Title { get; init; } = "";
    public bool IsEnabled { get; init; }
    public string StatusBadge => IsEnabled ? Loc.Instance.FilterEnabled : Loc.Instance.FilterDisabled;
    public string AlreadyBadge => Loc.Instance.T("[已在合集中]", "[In Collection]");

    public bool AlreadyInCollection { get => _alreadyInCollection; set => SetProperty(ref _alreadyInCollection, value); }
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

public sealed class InstanceModPreviewItem
{
    public required string ModId { get; init; }
    public required string Title { get; init; }
    public bool IsInstalled { get; init; }
    public bool IsWorkshopId { get; init; }
    public string StateBadge => IsInstalled
        ? Loc.Instance.T("已安装", "Ready")
        : Loc.Instance.T("缺失", "Missing");
}

public sealed class InstanceCardRow : ObservableObject
{
    private ImageSource? _thumbnail;

    public required ModInstanceProfile Profile { get; init; }
    public bool IsActive { get; init; }
    public int MissingCount { get; init; }
    public int InstalledCount { get; init; }
    public List<string> MissingWorkshopIds { get; init; } = new();
    public List<InstanceModPreviewItem> PreviewItems { get; init; } = new();

    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string Notes => Profile.Notes;
    public string? SourceCollectionId => Profile.SourceCollectionId;
    public int ModCount => Profile.EnabledModIds.Count;
    public bool HasMissing => MissingCount > 0;
    public bool HasMissingWorkshop => MissingWorkshopIds.Count > 0;
    public string InstallMissingLabel => $"{Loc.Instance.InstBtnInstallMissing} ({MissingWorkshopIds.Count})";

    public string SummaryLine => MissingCount > 0
        ? Loc.Instance.T($"{ModCount} 个 Mod · 缺 {MissingCount}", $"{ModCount} mods · {MissingCount} missing")
        : Loc.Instance.T($"{ModCount} 个 Mod", $"{ModCount} mod(s)");

    public string SourceBadge => !string.IsNullOrWhiteSpace(SourceCollectionId)
        ? $"Steam 合集 #{SourceCollectionId}"
        : Loc.Instance.T("本地实例", "Local Instance");

    public string UpdatedText => Profile.UpdatedAt > 0
        ? DateTimeOffset.FromUnixTimeSeconds(Profile.UpdatedAt).ToLocalTime().ToString("yyyy/M/d HH:mm")
        : "-";

    public ImageSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }

    public override string ToString() => $"{Name} ({ModCount})";
}