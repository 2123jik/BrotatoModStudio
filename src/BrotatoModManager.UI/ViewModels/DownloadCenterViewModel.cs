using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BrotatoModCli;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using BrotatoModManager.UI.Services;

namespace BrotatoModManager.UI.ViewModels;

public sealed class CollectionSortOption
{
    public string Key { get; }
    public string Label { get; }
    public CollectionSortOption(string key, string label) { Key = key; Label = label; }
    public override string ToString() => Label;
}

public sealed class DownloadCenterViewModel : ObservableObject
{
    private readonly IModWorkspaceHost _host;
    private CancellationTokenSource? _browseCts;
    private CancellationTokenSource? _detailCts;
    private int _detailVersion;
    private bool _collectionsInitialized;
    private bool _disposed;

    private string _collectionQuery = "";
    private CollectionSortOption _selectedSort;
    private CollectionSummaryRow? _selectedCollection;
    private WorkshopCollectionDetails? _loadedCollection;
    private bool _isCollectionListLoading;
    private bool _isCollectionDetailLoading;
    private string _collectionLoadingMessage = "";
    private string _collectionListNotice = "";
    private string _loadedColTitle = "";
    private string _loadedColStats = "";
    private string _loadedColDesc = "";
    private string _loadedColModsHeader = "";
    private ImageSource? _loadedColCover;
    private string _batchInputText = "";
    private string _statusBadgeText = "";
    private bool _statusIsPositive;
    private bool _statusIsError;

    public DownloadCenterViewModel(IModWorkspaceHost host)
    {
        _host = host;
        Collections = new ObservableCollection<CollectionSummaryRow>();
        CollectionItems = new ObservableCollection<CollectionModRow>();
        SortOptions = BuildSortOptions();
        _selectedSort = SortOptions[0];
        Loc.Instance.PropertyChanged += OnLocChanged;

        LoadOrSearchCollectionCommand = new RelayCommand(ExecuteLoadOrSearchCollection);
        SelectUninstalledCommand = new RelayCommand(() => SetAllCollectionChecks(x => !x.IsInstalled && !x.IsUnavailable));
        SelectAllCollectionModsCommand = new RelayCommand(() => SetAllCollectionChecks(x => !x.IsUnavailable));
        SelectNoCollectionModsCommand = new RelayCommand(() => SetAllCollectionChecks(_ => false));
    }

    public ObservableCollection<CollectionSummaryRow> Collections { get; }
    public ObservableCollection<CollectionModRow> CollectionItems { get; }
    public IReadOnlyList<CachedModRow> CachedMods => _host.CachedMods;
    public IReadOnlyList<CollectionSortOption> SortOptions { get; private set; }

    public ICommand LoadOrSearchCollectionCommand { get; }
    public ICommand SelectUninstalledCommand { get; }
    public ICommand SelectAllCollectionModsCommand { get; }
    public ICommand SelectNoCollectionModsCommand { get; }

    public bool IsSteamWorkshopSession => _host.CurrentSession?.UsesSteamWorkshop == true;
    public string? SteamAppIdOrNull =>
        _host.CurrentSession is { UsesSteamWorkshop: true, WorkshopAppId: not "0" } s && Regex.IsMatch(s.WorkshopAppId, @"^\d+$")
            ? s.WorkshopAppId
            : null;

    public string GameBadgeTitle => _host.CurrentSession is { } s ? Path.GetFileName(s.GameRootDir) : Loc.Instance.StatusUnbound;
    public string GameBadgeSub => _host.CurrentSession is { } s
        ? (s.UsesSteamWorkshop && s.WorkshopAppId != "0" ? $"AppID {s.WorkshopAppId}" : s.BackendShort)
        : "NO GAME";

    public string CollectionQuery { get => _collectionQuery; set => SetProperty(ref _collectionQuery, value); }
    public CollectionSortOption SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (value is not null && SetProperty(ref _selectedSort, value) && _collectionsInitialized &&
                !WorkshopDownloader.TryExtractWorkshopId(CollectionQuery.Trim().Trim('"'), out _))
            {
                _ = RefreshCollectionsListAsync(CollectionQuery.Trim());
            }
        }
    }

    public CollectionSummaryRow? SelectedCollection
    {
        get => _selectedCollection;
        set
        {
            if (SetProperty(ref _selectedCollection, value) && value is not null)
                _ = LoadCollectionByIdAsync(value.CollectionId);
        }
    }

    public WorkshopCollectionDetails? LoadedCollection
    {
        get => _loadedCollection;
        private set
        {
            if (SetProperty(ref _loadedCollection, value))
            {
                OnPropertyChanged(nameof(HasLoadedCollection));
                OnPropertyChanged(nameof(ShowCollectionEmptyState));
                OnPropertyChanged(nameof(LoadedCollectionUrl));
            }
        }
    }

    public bool HasLoadedCollection => LoadedCollection is not null && !IsCollectionDetailLoading;
    public bool ShowCollectionEmptyState => LoadedCollection is null && !IsCollectionDetailLoading;
    public string LoadedCollectionUrl => LoadedCollection is not null
        ? $"https://steamcommunity.com/sharedfiles/filedetails/?id={LoadedCollection.CollectionId}"
        : "";

    public bool IsCollectionListLoading { get => _isCollectionListLoading; private set => SetProperty(ref _isCollectionListLoading, value); }
    public bool IsCollectionDetailLoading
    {
        get => _isCollectionDetailLoading;
        private set
        {
            if (SetProperty(ref _isCollectionDetailLoading, value))
            {
                OnPropertyChanged(nameof(HasLoadedCollection));
                OnPropertyChanged(nameof(ShowCollectionEmptyState));
            }
        }
    }

    public string CollectionLoadingMessage { get => _collectionLoadingMessage; private set => SetProperty(ref _collectionLoadingMessage, value); }
    public string CollectionListNotice
    {
        get => _collectionListNotice;
        private set { if (SetProperty(ref _collectionListNotice, value)) OnPropertyChanged(nameof(HasCollectionListNotice)); }
    }
    public bool HasCollectionListNotice => !string.IsNullOrWhiteSpace(CollectionListNotice);

    public string LoadedColTitle { get => _loadedColTitle; private set => SetProperty(ref _loadedColTitle, value); }
    public string LoadedColStats { get => _loadedColStats; private set => SetProperty(ref _loadedColStats, value); }
    public string LoadedColDesc { get => _loadedColDesc; private set => SetProperty(ref _loadedColDesc, value); }
    public string LoadedColModsHeader { get => _loadedColModsHeader; private set => SetProperty(ref _loadedColModsHeader, value); }
    public ImageSource? LoadedColCover
    {
        get => _loadedColCover;
        private set { if (SetProperty(ref _loadedColCover, value)) OnPropertyChanged(nameof(HasLoadedColCover)); }
    }
    public bool HasLoadedColCover => LoadedColCover is not null;

    public int CheckedCollectionCount => CollectionItems.Count(x => x.IsChecked);
    public string InstallCheckedButtonText => CheckedCollectionCount > 0
        ? $"{Loc.Instance.DlColInstallChecked} ({CheckedCollectionCount})"
        : Loc.Instance.DlColInstallChecked;

    public string BatchInputText { get => _batchInputText; set => SetProperty(ref _batchInputText, value); }
    public string StatusBadgeText { get => _statusBadgeText; set => SetProperty(ref _statusBadgeText, value); }
    public bool StatusIsPositive { get => _statusIsPositive; set => SetProperty(ref _statusIsPositive, value); }
    public bool StatusIsError { get => _statusIsError; set => SetProperty(ref _statusIsError, value); }

    public void EnsureCollectionsInitialized()
    {
        if (_collectionsInitialized || !IsSteamWorkshopSession) return;
        _collectionsInitialized = true;
        _ = RefreshCollectionsListAsync(CollectionQuery.Trim());
    }

    public void ExecuteLoadOrSearchCollection()
    {
        var input = CollectionQuery.Trim().Trim('"');
        if (WorkshopDownloader.TryExtractWorkshopId(input, out var colId))
            _ = LoadCollectionByIdAsync(colId);
        else
            _ = RefreshCollectionsListAsync(input);
    }

    public async Task LoadCollectionByIdAsync(string collectionId)
    {
        _collectionsInitialized = true;
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;
        int ver = Interlocked.Increment(ref _detailVersion);

        LoadedCollection = null;
        ClearCollectionItems();
        IsCollectionDetailLoading = true;
        CollectionLoadingMessage = Loc.Instance.T($"正在解析合集 {collectionId}...", $"Loading collection {collectionId}...");

        try
        {
            var steamLang = UiSettings.Load().SteamLanguageParam;
            var details = await SteamCollectionService.FetchCollectionAsync(collectionId, WorkshopMetaCacheService.UpsertRange, ct, steamLang);
            if (ver != _detailVersion || ct.IsCancellationRequested || _disposed) return;

            if (details is null)
            {
                IsCollectionDetailLoading = false;
                SetStatus(Loc.Instance.T($"ID {collectionId} 不是有效合集", $"ID {collectionId} is not a collection"), isPositive: false, isError: true);
                return;
            }

            CollectionLoadingMessage = Loc.Instance.T(
                $"正在读取 {details.ChildModIds.Count} 个 Mod 信息...",
                $"Fetching details for {details.ChildModIds.Count} mod(s)...");

            var report = await WorkshopApiExtensions.FetchBatchReportAsync(details.ChildModIds, ct);
            if (ver != _detailVersion || ct.IsCancellationRequested || _disposed) return;

            var metaMap = report.Found;
            var failedCodes = report.FailedResultCodes;
            var installedIds = _host.InstalledMods.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            long totalSize = 0;

            foreach (var modId in details.ChildModIds)
            {
                metaMap.TryGetValue(modId, out var meta);
                bool unavailable = failedCodes.TryGetValue(modId, out var failCode);
                bool installed = installedIds.Contains(modId);
                long size = meta?.FileSize ?? 0;
                totalSize += size;

                string unavailBadge = failCode switch
                {
                    9 => Loc.Instance.T("[已删除]", "[Deleted]"),
                    15 => Loc.Instance.T("[私密/隐藏]", "[Private]"),
                    _ => unavailable ? Loc.Instance.T($"[不可用:{failCode}]", $"[Unavailable:{failCode}]") : ""
                };

                var item = new CollectionModRow
                {
                    ModId = modId,
                    Title = meta?.GetTitle(steamLang) ?? $"Workshop #{modId}",
                    Description = meta?.GetDescription(steamLang) ?? "",
                    FileSize = size,
                    PreviewUrl = meta?.PreviewUrl,
                    IsInstalled = installed,
                    IsUnavailable = unavailable,
                    UnavailableBadge = unavailBadge,
                    IsChecked = !installed && !unavailable,
                    Thumbnail = ThumbnailCacheService.TryLoadCached(modId)
                };
                item.PropertyChanged += CollectionItem_PropertyChanged;
                CollectionItems.Add(item);
            }

            var summary = new WorkshopCollectionSummary(
                details.CollectionId, details.Title, null, details.PreviewUrl, details.Description,
                details.Subscriptions, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), details.ChildModIds.Count);
            RecentCollectionsCacheService.Upsert(summary);

            if (!Collections.Any(x => x.CollectionId == details.CollectionId))
            {
                var row = new CollectionSummaryRow
                {
                    Summary = summary,
                    Thumbnail = ThumbnailCacheService.TryLoadCached(details.CollectionId)
                };
                Collections.Insert(0, row);
                _selectedCollection = row;
                OnPropertyChanged(nameof(SelectedCollection));
            }

            var sizeMb = (totalSize / 1024.0 / 1024.0).ToString("F1");
            int alreadyCount = CollectionItems.Count(x => x.IsInstalled);
            int unavailCount = CollectionItems.Count(x => x.IsUnavailable);
            var unavailPart = unavailCount > 0 ? Loc.Instance.T($" · {unavailCount} 个已失效", $" · {unavailCount} unavailable") : "";
            var subPart = details.Subscriptions > 0 ? $" · {details.Subscriptions:N0} {Loc.Instance.T("订阅", "subs")}" : "";
            var nestedPart = details.SubCollectionIds.Count > 0 ? $" · {details.SubCollectionIds.Count} {Loc.Instance.T("子合集", "sub-col")}" : "";

            LoadedColTitle = details.Title;
            LoadedColStats = Loc.Instance.T(
                $"ID: {details.CollectionId} · {details.ChildModIds.Count} 个 Mod（已装 {alreadyCount}{unavailPart}）· 约 {sizeMb} MB{subPart}{nestedPart}",
                $"ID: {details.CollectionId} · {details.ChildModIds.Count} mods ({alreadyCount} installed{unavailPart}) · ~{sizeMb} MB{subPart}{nestedPart}");

            var cleanDesc = TextTranslatorService.CleanSteamBbCode(details.Description);
            LoadedColDesc = string.IsNullOrWhiteSpace(cleanDesc) ? Loc.Instance.T("暂无合集介绍", "No description") : cleanDesc;
            LoadedColModsHeader = Loc.Instance.T($"包含的 Mod ({details.ChildModIds.Count})", $"Included Mods ({details.ChildModIds.Count})");
            LoadedColCover = ThumbnailCacheService.TryLoadCached(details.CollectionId);

            LoadedCollection = details;
            IsCollectionDetailLoading = false;
            NotifyCollectionSelectionChanged();

            _ = HydrateLoadedCollectionImagesAsync(details, CollectionItems.ToList(), ver, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ver != _detailVersion || _disposed) return;
            IsCollectionDetailLoading = false;
            SetStatus(ex.Message, isPositive: false, isError: true);
        }
    }

    public async Task RefreshCollectionsListAsync(string? query)
    {
        _browseCts?.Cancel();
        _browseCts?.Dispose();
        _browseCts = new CancellationTokenSource();
        var ct = _browseCts.Token;

        IsCollectionListLoading = true;
        CollectionListNotice = "";

        var recent = RecentCollectionsCacheService.LoadAll();
        if (Collections.Count == 0 && recent.Count > 0)
        {
            PopulateCollectionList(recent);
            _ = HydrateSummaryThumbsAsync(Collections.ToList(), ct);
        }

        if (SteamAppIdOrNull is not { } appId)
        {
            IsCollectionListLoading = false;
            CollectionListNotice = Loc.Instance.T(
                "当前未绑定带数字 AppID 的 Steam 工坊游戏，可在上方直接粘贴合集链接 / ID 解析。",
                "No numeric Steam AppID bound. Paste any Steam Collection URL / ID above to load.");
            return;
        }

        try
        {
            var steamLang = UiSettings.Load().SteamLanguageParam;
            var res = await SteamCollectionService.BrowseCollectionsAsync(
                appId, query, SelectedSort.Key, page: 1, WorkshopMetaCacheService.UpsertRange, ct, steamLang);

            if (ct.IsCancellationRequested || _disposed) return;

            if (res.Items.Count > 0)
            {
                PopulateCollectionList(res.Items);
                _ = HydrateSummaryThumbsAsync(Collections.ToList(), ct);
            }
            else if (res.IsRateLimited)
            {
                if (Collections.Count == 0 && recent.Count > 0) PopulateCollectionList(recent);
                CollectionListNotice = Loc.Instance.T(
                    "Steam 网页列表触发限流 (429)。你仍可在上方直接粘贴合集链接 / ID 解析。",
                    "Steam web search rate-limited (429). Paste any Collection URL / ID above directly.");
            }
            else if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
            {
                if (Collections.Count == 0 && recent.Count > 0) PopulateCollectionList(recent);
                CollectionListNotice = Loc.Instance.T(
                    "未能从工坊网页提取列表，可在上方直接粘贴合集链接 / ID。",
                    "Could not extract list from Workshop web page. Paste a Collection URL / ID above.");
            }
            else
            {
                Collections.Clear();
                CollectionListNotice = Loc.Instance.T("未找到匹配的合集。", "No matching collections found.");
            }
        }
        catch (OperationCanceledException) { }
        finally { IsCollectionListLoading = false; }
    }

    public async Task InstallCheckedCollectionModsAsync()
    {
        var ids = CollectionItems.Where(x => x.IsChecked).Select(x => x.ModId).ToList();
        if (ids.Count == 0) return;

        SetStatus(Loc.Instance.T($"正在安装 {ids.Count} 个 Mod...", $"Installing {ids.Count} mod(s)..."), false, false);
        var (ok, msg) = await _host.InstallBatchAsync(ids, offline: false, expandCollections: false);
        SetStatus(ok ? $"\u2713 {msg}" : msg, ok, !ok);
        SyncInstalledBadges();
    }

    public async Task InstallSingleCollectionModAsync(CollectionModRow row)
    {
        SetStatus($"Installing {row.Title}...", false, false);
        var (ok, msg) = await _host.InstallBatchAsync(new[] { row.ModId }, offline: false, expandCollections: false);
        SetStatus(ok ? $"\u2713 {msg}" : $"\u2715 {msg}", ok, !ok);
        SyncInstalledBadges();
    }

    public async Task InstallBatchInputAsync()
    {
        var lines = BatchInputText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().Trim('"')).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (lines.Count == 0) return;

        var (ok, msg) = await _host.InstallBatchAsync(lines, offline: false);
        SetStatus(ok ? $"\u2713 {msg}" : msg, ok, !ok);
        if (ok) BatchInputText = "";
    }

    public async Task InstallCachedModsAsync()
    {
        var ids = CachedMods.Where(c => c.IsChecked).Select(c => c.ModId).ToList();
        if (ids.Count == 0) return;

        var (ok, msg) = await _host.InstallBatchAsync(ids, offline: true, expandCollections: false);
        SetStatus(ok ? $"\u2713 {msg}" : msg, ok, !ok);
        foreach (var c in CachedMods) c.IsChecked = false;
    }

    public void SetStatus(string text, bool isPositive, bool isError)
    {
        StatusBadgeText = text;
        StatusIsPositive = isPositive;
        StatusIsError = isError;
    }

    public void SyncInstalledBadges()
    {
        var installed = _host.InstalledMods.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in CollectionItems)
        {
            if (installed.Contains(item.ModId))
            {
                item.IsInstalled = true;
                item.IsChecked = false;
            }
        }
        NotifyCollectionSelectionChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.Instance.PropertyChanged -= OnLocChanged;
        _browseCts?.Cancel();
        _browseCts?.Dispose();
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        ClearCollectionItems();
    }

    private static List<CollectionSortOption> BuildSortOptions() => new()
    {
        new("trend", Loc.Instance.DlColSortTrend),
        new("totaluniquesubscribers", Loc.Instance.DlColSortSubs),
        new("mostrecent", Loc.Instance.DlColSortRecent),
        new("toprated", Loc.Instance.DlColSortRated)
    };

    private void OnLocChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;

        var key = _selectedSort.Key;
        SortOptions = BuildSortOptions();
        OnPropertyChanged(nameof(SortOptions));
        _selectedSort = SortOptions.FirstOrDefault(s => s.Key == key) ?? SortOptions[0];
        OnPropertyChanged(nameof(SelectedSort));
        OnPropertyChanged(nameof(GameBadgeTitle));
        OnPropertyChanged(nameof(GameBadgeSub));
        NotifyCollectionSelectionChanged();

        if (LoadedCollection is { } col)
            _ = LoadCollectionByIdAsync(col.CollectionId);
        if (_collectionsInitialized)
            _ = RefreshCollectionsListAsync(CollectionQuery.Trim());
    }

    private void ClearCollectionItems()
    {
        foreach (var item in CollectionItems) item.PropertyChanged -= CollectionItem_PropertyChanged;
        CollectionItems.Clear();
        NotifyCollectionSelectionChanged();
    }

    private void CollectionItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CollectionModRow.IsChecked))
            NotifyCollectionSelectionChanged();
    }

    private void SetAllCollectionChecks(Func<CollectionModRow, bool> predicate)
    {
        foreach (var item in CollectionItems) item.IsChecked = predicate(item);
        NotifyCollectionSelectionChanged();
    }

    private void NotifyCollectionSelectionChanged()
    {
        OnPropertyChanged(nameof(CheckedCollectionCount));
        OnPropertyChanged(nameof(InstallCheckedButtonText));
    }

    private void PopulateCollectionList(IEnumerable<WorkshopCollectionSummary> items)
    {
        var prevId = SelectedCollection?.CollectionId;
        Collections.Clear();
        foreach (var item in items)
        {
            Collections.Add(new CollectionSummaryRow
            {
                Summary = item,
                Thumbnail = ThumbnailCacheService.TryLoadCached(item.CollectionId)
            });
        }

        if (!string.IsNullOrEmpty(prevId))
        {
            _selectedCollection = Collections.FirstOrDefault(x => x.CollectionId == prevId);
            OnPropertyChanged(nameof(SelectedCollection));
        }
    }

    private async Task HydrateSummaryThumbsAsync(List<CollectionSummaryRow> rows, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = rows.Select(async row =>
        {
            if (row.Thumbnail is not null || string.IsNullOrWhiteSpace(row.PreviewUrl)) return;
            await gate.WaitAsync(ct);
            try
            {
                var thumb = await ThumbnailCacheService.GetOrDownloadAsync(row.CollectionId, row.PreviewUrl, ct);
                var disp = Application.Current?.Dispatcher;
                if (thumb is not null && !ct.IsCancellationRequested && !_disposed && disp is { HasShutdownStarted: false })
                    await disp.InvokeAsync(() => row.Thumbnail = thumb);
            }
            catch (OperationCanceledException) { }
            catch { }
            finally { gate.Release(); }
        });
        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
    }

    private async Task HydrateLoadedCollectionImagesAsync(WorkshopCollectionDetails col, List<CollectionModRow> rows, int ver, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(col.PreviewUrl))
        {
            try
            {
                var cover = await ThumbnailCacheService.GetOrDownloadAsync(col.CollectionId, col.PreviewUrl, ct);
                var disp = Application.Current?.Dispatcher;
                if (cover is not null && ver == _detailVersion && !ct.IsCancellationRequested && !_disposed && disp is { HasShutdownStarted: false })
                    await disp.InvokeAsync(() => LoadedColCover = cover);
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        using var gate = new SemaphoreSlim(4, 4);
        var tasks = rows.Select(async row =>
        {
            if (row.Thumbnail is not null || string.IsNullOrWhiteSpace(row.PreviewUrl)) return;
            await gate.WaitAsync(ct);
            try
            {
                var thumb = await ThumbnailCacheService.GetOrDownloadAsync(row.ModId, row.PreviewUrl, ct);
                var disp = Application.Current?.Dispatcher;
                if (thumb is not null && ver == _detailVersion && !ct.IsCancellationRequested && !_disposed && disp is { HasShutdownStarted: false })
                    await disp.InvokeAsync(() => row.Thumbnail = thumb);
            }
            catch (OperationCanceledException) { }
            catch { }
            finally { gate.Release(); }
        });
        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
    }
}