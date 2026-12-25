using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BrotatoModCli;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using BrotatoModManager.UI.Services;
using BrotatoModManager.UI.Views;
using Microsoft.Win32;

namespace BrotatoModManager.UI.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly DispatcherTimer _processTimer;
    private int _refreshVersion;
    private string _sortMember = "";
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;
    private DownloadModWindow? _downloadWindow;
    private AppPage _activePage = AppPage.Mods;
    private GameSession? _currentSession;
    private GameProfileItem? _selectedGameProfile;
    private bool _isGameRunning;
    private string _runningProcessText = "";
    private bool _isBusy;
    private string _busyStatusText = "";
    private bool _isDragOver;
    private bool _forceWhenRunning;
    private bool _keepLogsOnLaunch;
    private bool _enableSafetyScan = true;
    private bool _hideSteamWebHeader = true;
    private string _blockedExtensionsText = "";
    private string _defaultCompatVersion = "";
    private string _steamCmdPath = "";
    private string _steamCmdStatus = "";

    private string _librarySearchText = "";
    private string _activeTagFilter = "";
    private AppLanguage _selectedLanguage = AppLanguage.Auto;
    private ModFilterMode _libraryFilterMode = ModFilterMode.All;
    private InstalledModRow? _selectedMod;
    private List<InstalledModRow> _selectedMods = new();
    private string _compatGameVer = "";
    private string _compatMlVer = "";
    private int _enabledCount;
    private int _selectedCount;
    private int _updateAvailableCount;

    private bool _hasHealthAlert;
    private string _healthAlertText = "";
    private bool _hasLegacyTrash;

    public MainViewModel()
    {
        Mods = new ObservableCollection<InstalledModRow>();
        FilteredMods = new ObservableCollection<InstalledModRow>();
        CachedMods = new ObservableCollection<CachedModRow>();
        RecentGames = new ObservableCollection<GameProfileItem>();
        Toasts = new ObservableCollection<ToastMessage>();
        ConsoleLogs = new ObservableCollection<string>();

        NavigateCommand = new RelayCommand(p => { if (p is AppPage page) ActivePage = page; });
        RefreshAllCommand = new RelayCommand(RefreshWorkspace);
        BrowseGameFolderCommand = new RelayCommand(BrowseAndBindGame);
        BrowseSteamCmdCommand = new RelayCommand(BrowseSteamCmd);
        LaunchGameCommand = new RelayCommand(LaunchGame);
        KillGameCommand = new RelayCommand(KillGame, () => IsGameRunning);
        ToggleLanguageCommand = new RelayCommand(ToggleLanguage);

        ToggleModEnabledCommand = new RelayCommand(p => { if (p is InstalledModRow r) ToggleSingleModEnabled(r); });
        EnableSelectedModsCommand = new RelayCommand(() => SetSelectedModsEnabled(true), () => SelectedMods.Count > 0);
        DisableSelectedModsCommand = new RelayCommand(() => SetSelectedModsEnabled(false), () => SelectedMods.Count > 0);
        DeleteSelectedModsCommand = new RelayCommand(DeleteSelectedMods, () => SelectedMods.Count > 0 && !IsBusy);
        CheckUpdatesCommand = new AsyncRelayCommand(CheckUpdatesAndThumbnailsAsync);
        FixCompatSelectedCommand = new AsyncRelayCommand(FixCompatSelectedAsync, () => SelectedMods.Count > 0 && !IsBusy);
        BrowseLocalFilesCommand = new AsyncRelayCommand(PickAndInstallLocalAsync);
        OpenDownloadModsWindowCommand = new RelayCommand(() => OpenDownloadWindow(null));
        OpenModHomepageCommand = new RelayCommand(() => OpenDownloadWindow(SelectedMod?.WebUrl), () => SelectedMod?.WebUrl is not null);
        ExportModListCommand = new RelayCommand(ExportModList, () => Mods.Count > 0);
        OpenModFolderCommand = new RelayCommand(p => OpenFolder(p?.ToString()));
        TranslateSelectedModCommand = new AsyncRelayCommand(TranslateSelectedModAsync, () => SelectedMod is not null && SelectedMod.HasRealDescription);
        ShowFullDescriptionCommand = new RelayCommand(ShowFullDescription, () => SelectedMod is not null && SelectedMod.HasRealDescription);

        FilterByTagCommand = new RelayCommand(p =>
        {
            var tag = p?.ToString()?.Trim() ?? "";
            if (!string.IsNullOrEmpty(tag)) ActiveTagFilter = ActiveTagFilter.Equals(tag, StringComparison.OrdinalIgnoreCase) ? "" : tag;
        });
        ClearTagFilterCommand = new RelayCommand(() => ActiveTagFilter = "");
        FilterByAuthorCommand = new RelayCommand(p => { if (p is string a && !string.IsNullOrWhiteSpace(a)) LibrarySearchText = a; });

        RunDoctorFixCommand = new AsyncRelayCommand(HandleHealthOrFixAsync);
        RestoreLatestBackupCommand = new RelayCommand(RestoreLatestBackup);
        MigrateLegacyTrashCommand = new RelayCommand(() => HandleLegacyTrash(true));
        CleanLegacyTrashCommand = new RelayCommand(() => HandleLegacyTrash(false));

        SaveSettingsCommand = new RelayCommand(SaveSettings);
        ClearConsoleCommand = new RelayCommand(() => ConsoleLogs.Clear());
        CopyTextCommand = new RelayCommand(CopyText);
        CopyAllLogsCommand = new RelayCommand(() => CopyText(string.Join(Environment.NewLine, ConsoleLogs)), () => ConsoleLogs.Count > 0);

        _processTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _processTimer.Tick += (_, _) => UpdateRunningProcessStatus();
        _processTimer.Start();

        LoadInitialState();
    }

    public ObservableCollection<InstalledModRow> Mods { get; }
    public ObservableCollection<InstalledModRow> FilteredMods { get; }
    public ObservableCollection<CachedModRow> CachedMods { get; }
    public ObservableCollection<GameProfileItem> RecentGames { get; }
    public ObservableCollection<ToastMessage> Toasts { get; }
    public ObservableCollection<string> ConsoleLogs { get; }

    public ICommand NavigateCommand { get; }
    public ICommand RefreshAllCommand { get; }
    public ICommand BrowseGameFolderCommand { get; }
    public ICommand BrowseSteamCmdCommand { get; }
    public ICommand LaunchGameCommand { get; }
    public ICommand KillGameCommand { get; }
    public ICommand ToggleLanguageCommand { get; }
    public ICommand ToggleModEnabledCommand { get; }
    public ICommand EnableSelectedModsCommand { get; }
    public ICommand DisableSelectedModsCommand { get; }
    public ICommand DeleteSelectedModsCommand { get; }
    public ICommand CheckUpdatesCommand { get; }
    public ICommand FixCompatSelectedCommand { get; }
    public ICommand BrowseLocalFilesCommand { get; }
    public ICommand OpenDownloadModsWindowCommand { get; }
    public ICommand OpenModHomepageCommand { get; }
    public ICommand ExportModListCommand { get; }
    public ICommand OpenModFolderCommand { get; }
    public ICommand TranslateSelectedModCommand { get; }
    public ICommand ShowFullDescriptionCommand { get; }
    public ICommand FilterByTagCommand { get; }
    public ICommand ClearTagFilterCommand { get; }
    public ICommand FilterByAuthorCommand { get; }
    public ICommand RunDoctorFixCommand { get; }
    public ICommand RestoreLatestBackupCommand { get; }
    public ICommand MigrateLegacyTrashCommand { get; }
    public ICommand CleanLegacyTrashCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand ClearConsoleCommand { get; }
    public ICommand CopyTextCommand { get; }
    public ICommand CopyAllLogsCommand { get; }

    public AppPage ActivePage { get => _activePage; set => SetProperty(ref _activePage, value); }

    public GameSession? CurrentSession
    {
        get => _currentSession;
        private set
        {
            if (SetProperty(ref _currentSession, value))
            {
                OnPropertyChanged(nameof(HeaderAppIdBadge));
                OnPropertyChanged(nameof(HeaderEmulatorSummary));
                OnPropertyChanged(nameof(HeaderEmulatorShort));
            }
        }
    }

    public string HeaderAppIdBadge => CurrentSession is null ? "NO GAME" : $"AppID {CurrentSession.WorkshopAppId}";
    public string HeaderEmulatorSummary => CurrentSession?.BackendSummary ?? "";
    public string HeaderEmulatorShort => CurrentSession?.BackendShort ?? Loc.Instance.StatusUnbound;

    public GameProfileItem? SelectedGameProfile
    {
        get => _selectedGameProfile;
        set
        {
            if (SetProperty(ref _selectedGameProfile, value) && value is not null &&
                (CurrentSession is null || !CurrentSession.GameRootDir.Equals(value.RootDir, StringComparison.OrdinalIgnoreCase)))
                BindGameDirectory(value.RootDir, showToast: false);
        }
    }

    public bool IsGameRunning { get => _isGameRunning; private set => SetProperty(ref _isGameRunning, value); }
    public string RunningProcessText { get => _runningProcessText; private set => SetProperty(ref _runningProcessText, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string BusyStatusText { get => _busyStatusText; private set => SetProperty(ref _busyStatusText, value); }
    public bool IsDragOver { get => _isDragOver; set => SetProperty(ref _isDragOver, value); }
    public bool ForceWhenRunning { get => _forceWhenRunning; set => SetProperty(ref _forceWhenRunning, value); }
    public bool KeepLogsOnLaunch { get => _keepLogsOnLaunch; set => SetProperty(ref _keepLogsOnLaunch, value); }
    public bool EnableSafetyScan { get => _enableSafetyScan; set => SetProperty(ref _enableSafetyScan, value); }
    public bool HideSteamWebHeader { get => _hideSteamWebHeader; set => SetProperty(ref _hideSteamWebHeader, value); }
    public string BlockedExtensionsText { get => _blockedExtensionsText; set => SetProperty(ref _blockedExtensionsText, value); }
    public string DefaultCompatVersion { get => _defaultCompatVersion; set => SetProperty(ref _defaultCompatVersion, value); }
    public string SteamCmdPath { get => _steamCmdPath; set => SetProperty(ref _steamCmdPath, value); }
    public string SteamCmdStatus { get => _steamCmdStatus; private set => SetProperty(ref _steamCmdStatus, value); }

    public string LibrarySearchText { get => _librarySearchText; set { if (SetProperty(ref _librarySearchText, value)) ApplyModFilter(); } }
    public string ActiveTagFilter { get => _activeTagFilter; set { if (SetProperty(ref _activeTagFilter, value)) { OnPropertyChanged(nameof(HasActiveTagFilter)); ApplyModFilter(); } } }
    public bool HasActiveTagFilter => !string.IsNullOrWhiteSpace(_activeTagFilter);
    public Array LanguageOptions => Enum.GetValues(typeof(AppLanguage));
    public AppLanguage SelectedLanguage { get => _selectedLanguage; set => SetProperty(ref _selectedLanguage, value); }
    public ModFilterMode LibraryFilterMode { get => _libraryFilterMode; set { if (SetProperty(ref _libraryFilterMode, value)) ApplyModFilter(); } }
    public InstalledModRow? SelectedMod { get => _selectedMod; set => SetProperty(ref _selectedMod, value); }
    public List<InstalledModRow> SelectedMods { get => _selectedMods; private set => SetProperty(ref _selectedMods, value); }
    public int EnabledCount { get => _enabledCount; private set { if (SetProperty(ref _enabledCount, value)) OnPropertyChanged(nameof(ModsHeaderSummary)); } }
    public int SelectedCount { get => _selectedCount; private set { if (SetProperty(ref _selectedCount, value)) OnPropertyChanged(nameof(ModsHeaderSummary)); } }
    public int UpdateAvailableCount { get => _updateAvailableCount; private set => SetProperty(ref _updateAvailableCount, value); }

    public string ModsHeaderSummary => Loc.Instance.IsEnglish
        ? $"Mods ({Mods.Count} installed, {EnabledCount} enabled, {SelectedCount} selected)"
        : $"Mod（已安装 {Mods.Count} 个，已启用 {EnabledCount} 个，已选中 {SelectedCount} 个）";

    public string CompatGameVer { get => _compatGameVer; set => SetProperty(ref _compatGameVer, value); }
    public string CompatMlVer { get => _compatMlVer; set => SetProperty(ref _compatMlVer, value); }
    public bool HasHealthAlert { get => _hasHealthAlert; private set => SetProperty(ref _hasHealthAlert, value); }
    public string HealthAlertText { get => _healthAlertText; private set => SetProperty(ref _healthAlertText, value); }
    public bool HasLegacyTrash { get => _hasLegacyTrash; private set => SetProperty(ref _hasLegacyTrash, value); }

    public void UpdateSelection(IList<InstalledModRow> rows)
    {
        SelectedMods = rows.ToList();
        SelectedCount = SelectedMods.Count;
        SelectedMod = SelectedMods.FirstOrDefault();
        CommandManager.InvalidateRequerySuggested();
    }

    private void LoadInitialState()
    {
        var cfg = GamePaths.LoadConfig();
        var s = UiSettings.Load();
        SelectedLanguage = s.Language;
        Loc.Instance.RefreshFromSettings(s);
        BusyStatusText = Loc.Instance.StatusReady;
        KeepLogsOnLaunch = s.KeepLogsOnLaunch;
        EnableSafetyScan = s.EnablePackageSafetyScan;
        HideSteamWebHeader = s.HideSteamWebHeader;
        BlockedExtensionsText = string.Join(", ", s.BlockedExtensions);
        DefaultCompatVersion = s.DefaultCompatGameVersion;
        CompatGameVer = s.DefaultCompatGameVersion;
        SteamCmdPath = cfg.SteamCmdPath ?? "";

        RefreshSteamCmdStatus();
        RebuildRecentGamesList(cfg, s);

        if (!string.IsNullOrWhiteSpace(cfg.GameRootPath) && GameSession.TryResolve(cfg.GameRootPath) is { } savedSession)
        {
            ApplyResolvedSession(savedSession);
            Log($"Loaded: {savedSession.GameRootDir} ({savedSession.BackendSummary})");
        }
        else
        {
            try
            {
                var p = GamePaths.Resolve();
                if (GameSession.TryResolve(p.GameRootDir) is { } s2)
                {
                    RegisterRecentGame(s2.GameRootDir);
                    ApplyResolvedSession(s2);
                }
            }
            catch { Log("No game directory bound."); }
        }
    }

    private void RegisterRecentGame(string rootDir)
    {
        var s = UiSettings.Load();
        var list = s.RecentGames.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        list.RemoveAll(p => p.Equals(rootDir, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, rootDir);
        if (list.Count > 10) list = list.Take(10).ToList();
        s.RecentGames = list;
        UiSettings.Save(s);

        var cfg = GamePaths.LoadConfig();
        GamePaths.SaveConfig(new AppConfig(rootDir, cfg.SteamCmdPath));
        RebuildRecentGamesList(GamePaths.LoadConfig(), s);
    }

    private void RebuildRecentGamesList(AppConfig cfg, UiSettings s)
    {
        RecentGames.Clear();
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(cfg.GameRootPath)) list.Add(cfg.GameRootPath);
        foreach (var p in s.RecentGames)
            if (!list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);

        foreach (var dir in list.Where(Directory.Exists))
        {
            var r = GameSession.TryResolve(dir);
            if (r is not null)
                RecentGames.Add(new GameProfileItem { RootDir = r.GameRootDir, DisplayName = $"{Path.GetFileName(r.GameRootDir)} ({r.BackendShort})" });
        }
    }

    private void BrowseAndBindGame()
    {
        var dlg = new OpenFolderDialog { Title = Loc.Instance.BtnBindDir };
        if (dlg.ShowDialog() == true) BindGameDirectory(dlg.FolderName, showToast: true);
    }

    private void BindGameDirectory(string path, bool showToast)
    {
        try
        {
            var resolved = GameSession.TryResolve(path)
                ?? throw new DirectoryNotFoundException("未识别到游戏目录（请选择包含游戏本体 exe 或 steam_settings 的文件夹）。");
            resolved.WorkshopPaths?.EnsureDirectories();
            RegisterRecentGame(resolved.GameRootDir);
            ApplyResolvedSession(resolved);
            if (showToast) PushToast(ToastKind.Success, Path.GetFileName(resolved.GameRootDir), resolved.BackendSummary);
        }
        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }
    }

    private void ApplyResolvedSession(GameSession session)
    {
        CurrentSession = session;
        _selectedGameProfile = RecentGames.FirstOrDefault(g => g.RootDir.Equals(session.GameRootDir, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedGameProfile));
        RefreshWorkspace();

        if (string.IsNullOrWhiteSpace(CompatGameVer))
        {
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(session.GameRootDir), @"(\d+\.\d+\.\d+(?:\.\d+)?)");
            CompatGameVer = m.Success ? m.Groups[1].Value : (Mods.SelectMany(x => x.Info.Manifest?.CompatibleGameVersions ?? Enumerable.Empty<string>()).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "");
        }
    }

    public void RefreshWorkspace() => _ = RefreshWorkspaceAsync();

    public async Task RefreshWorkspaceAsync()
    {
        UpdateRunningProcessStatus();
        RefreshSteamCmdStatus();
        var session = CurrentSession;
        if (session is null) { HasHealthAlert = false; return; }

        int version = Interlocked.Increment(ref _refreshVersion);
        var selectedIds = SelectedMods.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        (List<InstalledModInfo> Mods, Dictionary<string, RichWorkshopMetadata> Meta, List<CachedModInfo> Cached, bool HasLegacy, bool LogLocked, Dictionary<string, ImageSource> Thumbs) snap;
        try
        {
            snap = await Task.Run(() =>
            {
                var mods = ModManagerService.GetInstalledMods(session);
                var meta = WorkshopMetaCacheService.GetSnapshot();
                var cached = session.UsesSteamWorkshop
                    ? WorkshopDownloader.ListCachedMods(session.WorkshopAppId)
                    : new List<CachedModInfo>();
                var hasLegacy = ModManagerService.GetLegacyTrashDirs(session).Count > 0;
                var logLocked = IsBrotatoLogLocked(session);
                var thumbs = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

                foreach (var m in mods)
                {
                    var thumb = ThumbnailCacheService.TryLoadCached(m.ModId);
                    if (thumb is null && Directory.Exists(m.WsDir))
                    {
                        var localIcon = Path.Combine(m.WsDir, "icon.png");
                        if (File.Exists(localIcon))
                        {
                            try
                            {
                                var bi = new System.Windows.Media.Imaging.BitmapImage();
                                bi.BeginInit();
                                bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                                bi.UriSource = new Uri(localIcon);
                                bi.EndInit();
                                bi.Freeze();
                                thumb = bi;
                            }
                            catch { }
                        }
                    }
                    if (thumb is not null) thumbs[m.ModId] = thumb;
                }

                return (mods, meta, cached, hasLegacy, logLocked, thumbs);
            });
        }
        catch (Exception ex)
        {
            Log($"[Error] RefreshWorkspace failed: {ex.Message}");
            return;
        }

        if (version != _refreshVersion || CurrentSession != session) return;

        var installedManifestIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in snap.Mods.Where(x => x.IsEnabled))
        {
            installedManifestIds.Add(m.ModId);
            if (m.Manifest is not null)
            {
                installedManifestIds.Add(m.Manifest.FullId);
                installedManifestIds.Add(m.Manifest.Name);
            }
        }

        Mods.Clear();
        foreach (var m in snap.Mods)
        {
            var row = new InstalledModRow { Info = m };
            if (row.IsEnabled) row.EvaluateDependencies(installedManifestIds);
            if (snap.Meta.TryGetValue(row.ModId, out var cm)) row.ApplyWorkshopMeta(cm);
            if (snap.Thumbs.TryGetValue(row.ModId, out var thumb)) row.Thumbnail = thumb;
            Mods.Add(row);
        }

        EnabledCount = Mods.Count(m => m.IsEnabled);
        UpdateAvailableCount = Mods.Count(m => m.HasUpdate);
        OnPropertyChanged(nameof(ModsHeaderSummary));
        ApplyModFilter();

        var keep = FilteredMods.Where(m => selectedIds.Contains(m.ModId)).ToList();
        if (keep.Count == 0 && FilteredMods.Count > 0) keep.Add(FilteredMods[0]);
        UpdateSelection(keep);

        CachedMods.Clear();
        if (session.UsesSteamWorkshop)
        {
            var allIds = Mods.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in snap.Cached)
            {
                var hasMeta = snap.Meta.TryGetValue(c.ModId, out var cm);
                CachedMods.Add(new CachedModRow
                {
                    Info = c,
                    DisplayTitle = hasMeta ? cm!.Title : $"Workshop #{c.ModId}",
                    Description = hasMeta ? TextTranslatorService.CleanSteamBbCode(cm!.Description) : "",
                    IsInstalled = allIds.Contains(c.ModId)
                });
            }
        }

        HasLegacyTrash = snap.HasLegacy;
        EvaluateSilentHealth(snap.LogLocked);

        if (string.IsNullOrWhiteSpace(CompatGameVer))
        {
            var fallback = Mods.SelectMany(x => x.Info.Manifest?.CompatibleGameVersions ?? Enumerable.Empty<string>())
                .GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fallback)) CompatGameVer = fallback;
        }

        _ = AutoHydrateMissingMetadataAsync();
    }

    private static bool IsBrotatoLogLocked(GameSession session)
    {
        if (!session.IsBrotato) return false;
        var godotLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brotato", "logs", "godot.log");
        if (!File.Exists(godotLog)) return false;
        try
        {
            using var fs = new FileStream(godotLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            return sr.ReadToEnd().Contains("Mods are currently disabled", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private void EvaluateSilentHealth(bool logLocked)
    {
        if (CurrentSession is null) { HasHealthAlert = false; return; }
        bool syncErr = Mods.Any(m => m.HasSyncIssue);
        bool smapiMissing = CurrentSession.IsStardew && !CurrentSession.HasSmapi;
        bool tmlMissing = CurrentSession.IsTerraria && !CurrentSession.HasTmodLoader;
        bool bepMissing = CurrentSession.IsBepInEx && !CurrentSession.HasBepInEx;
        bool loaderErr = CurrentSession.WorkshopPaths is { HasColdClientIni: true, UsesColdClientLoader: false };

        if (syncErr || logLocked || loaderErr || smapiMissing || tmlMissing || bepMissing)
        {
            if (bepMissing)
                HealthAlertText = Loc.Instance.T("尚未安装 BepInEx，点击右侧自动从 Thunderstore 安装基础框架 (BepInExPack)", "BepInEx not found; click Auto Fix to install BepInExPack");
            else if (tmlMissing)
                HealthAlertText = Loc.Instance.T("泰拉瑞亚尚未安装 tModLoader，原版无法加载 Mod（点击右侧前往下载）", "tModLoader not found; vanilla Terraria cannot load mods");
            else if (smapiMissing)
                HealthAlertText = Loc.Instance.T("星露谷尚未安装 SMAPI (StardewModdingAPI.exe)，点击右侧前往下载", "SMAPI not found; mods require SMAPI");
            else if (loaderErr && !syncErr && !logLocked)
                HealthAlertText = Loc.Instance.T("未识别到 ColdClientLoader，直接启动本体可能无法加载 Mod", "ColdClientLoader mismatch detected");
            else
                HealthAlertText = Loc.Instance.AlertNeedFix;
            HasHealthAlert = true;
        }
        else { HasHealthAlert = false; }
    }

    private async Task AutoHydrateMissingMetadataAsync()
    {
        var cachedMeta = WorkshopMetaCacheService.LoadAll();
        var missing = Mods.Where(m => m.IsWorkshopId && (m.Thumbnail is null || !cachedMeta.ContainsKey(m.ModId))).ToList();
        if (missing.Count == 0) return;
        try
        {
            var map = await WorkshopApiExtensions.FetchRichBatchAsync(missing.Select(m => m.ModId));
            foreach (var row in missing)
            {
                if (!map.TryGetValue(row.ModId, out var meta)) continue;
                row.ApplyWorkshopMeta(meta);
                var thumb = await ThumbnailCacheService.GetOrDownloadAsync(row.ModId, meta.PreviewUrl);
                if (thumb is not null) row.Thumbnail = thumb;
            }
            UpdateAvailableCount = Mods.Count(m => m.HasUpdate);
        }
        catch { }
    }

    public void SortBy(string member, ListSortDirection direction)
    {
        _sortMember = member;
        _sortDirection = direction;
        ApplyModFilter();
    }

    private void ApplyModFilter()
    {
        var q = LibrarySearchText.Trim();
        var tag = ActiveTagFilter.Trim();
        IEnumerable<InstalledModRow> query = Mods;

        if (LibraryFilterMode == ModFilterMode.Enabled) query = query.Where(r => r.IsEnabled);
        else if (LibraryFilterMode == ModFilterMode.Disabled) query = query.Where(r => !r.IsEnabled);
        else if (LibraryFilterMode == ModFilterMode.Issues) query = query.Where(r => r.HasSyncIssue || r.HasMissingDependencies);

        if (!string.IsNullOrEmpty(tag))
            query = query.Where(r => r.Tags.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrEmpty(q))
            query = query.Where(r =>
                r.ModId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.ManifestId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));

        IOrderedEnumerable<InstalledModRow>? ordered = _sortMember switch
        {
            "Title" => _sortDirection == ListSortDirection.Descending
                ? query.OrderByDescending(r => r.Title, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase),
            "ManifestVersion" => _sortDirection == ListSortDirection.Descending
                ? query.OrderByDescending(r => r.ManifestVersion, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(r => r.ManifestVersion, StringComparer.OrdinalIgnoreCase),
            "TimeUpdated" => _sortDirection == ListSortDirection.Descending
                ? query.OrderByDescending(r => r.TimeUpdated)
                : query.OrderBy(r => r.TimeUpdated),
            "SourceLabel" => _sortDirection == ListSortDirection.Descending
                ? query.OrderByDescending(r => r.SourceLabel, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(r => r.SourceLabel, StringComparer.OrdinalIgnoreCase),
            _ => null
        };

        IEnumerable<InstalledModRow> result = ordered is not null
            ? (_sortMember == "Title" ? ordered : ordered.ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase))
            : query;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        FilteredMods.Clear();
        foreach (var row in result)
        {
            if (seen.Add($"{row.ModId}|{row.IsEnabled}"))
                FilteredMods.Add(row);
        }
    }

    private void ToggleSingleModEnabled(InstalledModRow row)
    {
        if (CurrentSession is null) return;
        try { ModManagerService.SetModEnabled(CurrentSession, row.ModId, !row.IsEnabled, ForceWhenRunning, new Progress<string>(Log)); RefreshWorkspace(); }
        catch (Exception ex) { PushToast(ToastKind.Error, row.Title, ex.Message); }
    }

    private void SetSelectedModsEnabled(bool enable)
    {
        if (CurrentSession is null || SelectedMods.Count == 0) return;
        try
        {
            foreach (var r in SelectedMods.Where(m => m.IsEnabled != enable).ToList())
                ModManagerService.SetModEnabled(CurrentSession, r.ModId, enable, ForceWhenRunning, new Progress<string>(Log));
            RefreshWorkspace();
        }
        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }
    }

    private void DeleteSelectedMods()
    {
        if (CurrentSession is null || SelectedMods.Count == 0) return;
        var targets = SelectedMods.ToList();
        var msg = targets.Count == 1
            ? Loc.Instance.T($"确定删除 [{targets[0].Title}]？\n文件将移入 Windows 系统回收站。", $"Delete [{targets[0].Title}] to Recycle Bin?")
            : Loc.Instance.T($"确定删除选中的 {targets.Count} 个 Mod？\n文件将移入 Windows 系统回收站。", $"Delete {targets.Count} selected mods to Recycle Bin?");
        if (MessageBox.Show(msg, Loc.Instance.BtnDelete, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var mod in targets) ModManagerService.DeleteModToRecycleBin(CurrentSession, mod.ModId, mod.IsEnabled, ForceWhenRunning, new Progress<string>(Log));
            RefreshWorkspace();
            PushToast(ToastKind.Success, Loc.Instance.BtnDelete, $"{targets.Count} mod(s)");
        }
        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }
    }

    private void ExportModList()
    {
        if (Mods.Count == 0) return;
        var win = new ExportModsWindow(Mods.ToList(), FilteredMods.ToList(), SelectedMods.ToList(), CurrentSession?.WorkshopAppId ?? "list")
        {
            Owner = Application.Current.MainWindow
        };
        if (win.ShowDialog() == true && !string.IsNullOrEmpty(win.ResultMessage))
            PushToast(ToastKind.Success, Loc.Instance.BtnExportList, win.ResultMessage);
    }

    private async Task CheckUpdatesAndThumbnailsAsync()
    {
        if (CurrentSession is null || Mods.Count == 0) return;
        var rows = Mods.Where(m => m.IsWorkshopId).ToList();
        if (rows.Count == 0) return;

        SetBusy(true, Loc.Instance.T("正在检查更新...", "Checking updates..."));
        try
        {
            var map = await WorkshopApiExtensions.FetchRichBatchAsync(rows.Select(r => r.ModId));
            int updates = 0;
            foreach (var row in rows)
            {
                if (!map.TryGetValue(row.ModId, out var meta)) continue;
                row.ApplyWorkshopMeta(meta);
                if (row.HasUpdate) updates++;
                var thumb = await ThumbnailCacheService.GetOrDownloadAsync(row.ModId, meta.PreviewUrl);
                if (thumb is not null) row.Thumbnail = thumb;
            }
            UpdateAvailableCount = Mods.Count(m => m.HasUpdate);
            PushToast(ToastKind.Success, Loc.Instance.BtnCheckUpdates, $"{map.Count} checked · {updates} updates");
        }
        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }
        finally { SetBusy(false, Loc.Instance.StatusReady); }
    }

    public async void HandleDroppedPaths(string[] paths)
    {
        try
        {
            if (paths.Length == 0 || CurrentSession is null) return;
            ActivePage = AppPage.Mods;
            await InstallBatchAsync(paths, offline: false);
        }
        catch (Exception ex)
        {
            Log($"[Error] Drop install failed: {ex.Message}");
        }
    }

    private async Task PickAndInstallLocalAsync()
    {
        var dlg = new OpenFileDialog { Filter = "Mod (*.zip;*.pak;*.tmod;*.pck;*.dll)|*.zip;*.pak;*.tmod;*.pck;*.dll|All (*.*)|*.*", Multiselect = true };
        if (dlg.ShowDialog() == true) await InstallBatchAsync(dlg.FileNames, false);
    }

    public async Task<(bool Ok, string Message)> InstallBatchAsync(IEnumerable<string> targets, bool offline)
    {
        if (CurrentSession is null) return (false, Loc.Instance.StatusUnbound);
        var list = targets.ToList();
        SetBusy(true, $"Installing ({list.Count})...");
        int ok = 0, fail = 0;
        string lastMsg = "";
        var progress = new Progress<string>(Log);
        try
        {
            foreach (var t in list)
            {
                try { var (updated, _, title) = await ModManagerService.InstallAsync(CurrentSession, t, offline, ForceWhenRunning, null, null, progress); CurrentSession = updated; lastMsg = title; ok++; }
                catch (Exception ex) { lastMsg = ex.Message; Log($"[Error] {t}: {ex.Message}"); PushToast(ToastKind.Error, t, ex.Message); fail++; }
            }
            RefreshWorkspace();
            if (ok > 0) PushToast(ToastKind.Success, Loc.Instance.T("安装完成", "Installed"), $"{ok} OK" + (fail > 0 ? $", {fail} failed" : ""));
            return (fail == 0, ok == 1 && fail == 0 ? lastMsg : $"{ok} OK, {fail} failed");
        }
        finally { SetBusy(false, Loc.Instance.StatusReady); }
    }

    private static string ResolveUnrealNexusUrl(GameSession s) => UnrealPaksDetector.ResolveNexusUrl(s);

    private void OpenDownloadWindow(string? initialUrl)
    {
        var lang = UiSettings.Load().SteamLanguageParam;
        string targetUrl;
        if (!string.IsNullOrWhiteSpace(initialUrl))
            targetUrl = initialUrl;
        else if (CurrentSession?.ThunderstoreCommunity is { Length: > 0 } tsComm)
            targetUrl = $"https://thunderstore.io/c/{tsComm}/";
        else if (CurrentSession?.IsUnreal == true)
            targetUrl = ResolveUnrealNexusUrl(CurrentSession);
        else if (CurrentSession?.IsStardew == true)
            targetUrl = "https://www.nexusmods.com/games/stardewvalley/mods";
        else if (CurrentSession is not null && CurrentSession.UsesSteamWorkshop && CurrentSession.WorkshopAppId != "0")
            targetUrl = string.Format(AppConstants.WorkshopAppUrlFormat, CurrentSession.WorkshopAppId, lang);
        else
            targetUrl = string.Format(AppConstants.WorkshopRootUrlFormat, lang);

        if (_downloadWindow is { IsLoaded: true }) { _downloadWindow.Activate(); _downloadWindow.NavigateWorkshop(targetUrl); return; }
        _downloadWindow = new DownloadModWindow(this, targetUrl) { Owner = Application.Current.MainWindow };
        _downloadWindow.Closed += (_, _) => _downloadWindow = null;
        _downloadWindow.Show();
    }

    private async Task TranslateSelectedModAsync()
    {
        var mod = SelectedMod;
        if (mod is null) return;
        if (!string.IsNullOrWhiteSpace(mod.TranslatedDescription)) { mod.ShowTranslated = !mod.ShowTranslated; return; }
        SetBusy(true, $"Translating {mod.Title}...");
        try { mod.TranslatedDescription = await TextTranslatorService.TranslateAsync(mod.OriginalDescription, UiSettings.Load().TranslateTargetCode); mod.ShowTranslated = true; }
        catch (Exception ex) { PushToast(ToastKind.Warning, "Translate", ex.Message); }
        finally { SetBusy(false, Loc.Instance.StatusReady); }
    }

    private void ShowFullDescription()
    {
        var mod = SelectedMod;
        if (mod is null) return;
        var win = new ModDetailsWindow(
            mod,
            onOpenHomepage: mod.WebUrl is not null ? () => OpenDownloadWindow(mod.WebUrl) : null,
            onOpenLocation: () => OpenFolder(mod.Info.WsDir),
            onNotify: (kind, msg) => PushToast(kind, mod.Title, msg))
        {
            Owner = Application.Current.MainWindow
        };
        win.ShowDialog();
    }

    private async Task FixCompatSelectedAsync()
    {
        if (CurrentSession is null || SelectedMods.Count == 0) return;
        var ver = CompatGameVer.Trim();
        if (string.IsNullOrEmpty(ver)) return;
        var ids = SelectedMods.Where(m => m.IsEnabled).Select(m => m.ModId).ToList();
        if (ids.Count == 0) return;

        SetBusy(true, "Patching...");
        try
        {
            var ml = string.IsNullOrWhiteSpace(CompatMlVer) ? null : CompatMlVer.Trim();
            var (changed, skipped) = await Task.Run(() => ModManagerService.FixCompatibility(CurrentSession, ids, ver, ml, ForceWhenRunning, new Progress<string>(Log)));
            RefreshWorkspace();
            PushToast(ToastKind.Success, Loc.Instance.BtnFixCompat, $"{changed} patched, {skipped} skipped");
        }
        catch (Exception ex) { PushToast(ToastKind.Error, "Compat", ex.Message); }
        finally { SetBusy(false, Loc.Instance.StatusReady); }
    }

    private async Task HandleHealthOrFixAsync()
    {
        if (CurrentSession is null) return;
        if (CurrentSession is { IsStardew: true, HasSmapi: false }) { OpenDownloadWindow("https://smapi.io/"); return; }
        if (CurrentSession is { IsTerraria: true, HasTmodLoader: false }) { OpenDownloadWindow("https://github.com/tModLoader/tModLoader/releases"); return; }
        if (CurrentSession is { IsBepInEx: true, HasBepInEx: false }) { var pack = CurrentSession.ThunderstoreCommunity == "riskofrain2" ? "bbepis/BepInExPack" : "BepInEx/BepInExPack"; await InstallBatchAsync(new[] { pack }, false); return; }

        SetBusy(true, "Fixing...");
        try
        {
            var report = await Task.Run(() => ModManagerService.RunDiagnostics(CurrentSession, true, ForceWhenRunning, new Progress<string>(Log)));
            RefreshWorkspace();
            PushToast(ToastKind.Success, Loc.Instance.BtnAutoFix, $"{report.IssuesCount} issues · {report.FixedCount} fixed");
        }
        catch (Exception ex) { PushToast(ToastKind.Error, "Fix", ex.Message); }
        finally { SetBusy(false, Loc.Instance.StatusReady); }
    }

    private void RestoreLatestBackup()
    {
        if (CurrentSession?.WorkshopPaths?.SteamSettingsDir is null) return;
        var restored = ModsJsonManager.RestoreBackup(CurrentSession.WorkshopPaths.ModsJsonPath, CurrentSession.WorkshopPaths.BackupsDir, false);
        if (restored is null) { PushToast(ToastKind.Warning, "Backup", "No mods.json backup found."); return; }
        RefreshWorkspace();
        PushToast(ToastKind.Success, "Restored", Path.GetFileName(restored));
    }

    private void HandleLegacyTrash(bool migrate)
    {
        if (CurrentSession is null) return;
        var (migrated, cleaned) = ModManagerService.HandleLegacyTrash(CurrentSession, migrate);
        RefreshWorkspace();
        PushToast(ToastKind.Success, "Cleanup", migrate ? $"Migrated {migrated}, recycled {cleaned}" : $"Recycled {cleaned}");
    }

    private void BrowseSteamCmd()
    {
        var dlg = new OpenFileDialog { Filter = "steamcmd.exe|steamcmd.exe|All (*.exe)|*.exe" };
        if (dlg.ShowDialog() == true) { SteamCmdPath = dlg.FileName; SaveSettings(); }
    }

    private void ToggleLanguage()
    {
        var s = UiSettings.Load();
        var next = s.IsEnglish ? AppLanguage.ZhCn : AppLanguage.EnUs;
        s.Language = next;
        SelectedLanguage = next;
        UiSettings.Save(s);
        ApplyLanguageRefresh(s);
    }

    private void ApplyLanguageRefresh(UiSettings s)
    {
        Loc.Instance.RefreshFromSettings(s);
        BusyStatusText = Loc.Instance.StatusReady;
        UpdateRunningProcessStatus();
        OnPropertyChanged(nameof(ModsHeaderSummary));
        foreach (var m in Mods) m.RefreshLocalizedText();
    }

    private void SaveSettings()
    {
        var old = GamePaths.LoadConfig();
        GamePaths.SaveConfig(new AppConfig(CurrentSession?.GameRootDir ?? old.GameRootPath, string.IsNullOrWhiteSpace(SteamCmdPath) ? null : SteamCmdPath.Trim()));

        var s = UiSettings.Load();
        s.Language = SelectedLanguage;
        s.KeepLogsOnLaunch = KeepLogsOnLaunch;
        s.EnablePackageSafetyScan = EnableSafetyScan;
        s.HideSteamWebHeader = HideSteamWebHeader;
        s.DefaultCompatGameVersion = DefaultCompatVersion.Trim();
        s.BlockedExtensions = BlockedExtensionsText.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.StartsWith('.') ? x.Trim() : "." + x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        UiSettings.Save(s);
        ApplyLanguageRefresh(s);

        if (!string.IsNullOrWhiteSpace(s.DefaultCompatGameVersion)) CompatGameVer = s.DefaultCompatGameVersion;
        RefreshSteamCmdStatus();
        PushToast(ToastKind.Success, Loc.Instance.BtnSaveSettings, "OK");
    }

    private void RefreshSteamCmdStatus() => SteamCmdStatus = WorkshopApiExtensions.GetSteamCmdExePath() ?? "Auto-download on first use";

    private void LaunchGame()
    {
        if (CurrentSession is null) return;
        try { ModManagerService.LaunchGame(CurrentSession, KeepLogsOnLaunch, new Progress<string>(Log)); }
        catch (Exception ex) { PushToast(ToastKind.Error, "Launch", ex.Message); }
    }

    private void KillGame()
    {
        if (CurrentSession is null) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(CurrentSession.DirectGameExePath)) names.Add(Path.GetFileNameWithoutExtension(CurrentSession.DirectGameExePath));
        if (!string.IsNullOrWhiteSpace(CurrentSession.LauncherExePath)) names.Add(Path.GetFileNameWithoutExtension(CurrentSession.LauncherExePath));
        if (CurrentSession.IsStardew) { names.Add("Stardew Valley"); names.Add("StardewModdingAPI"); }
        else if (CurrentSession.IsTerraria) { names.Add("Terraria"); names.Add("tModLoader"); }

        int killed = 0;
        foreach (var n in names) foreach (var p in Process.GetProcessesByName(n)) { try { p.Kill(true); killed++; } catch { } finally { p.Dispose(); } }
        UpdateRunningProcessStatus();
        PushToast(ToastKind.Info, Loc.Instance.BtnKill, $"Terminated {killed} process(es)");
    }

    private void UpdateRunningProcessStatus()
    {
        if (CurrentSession is null) { IsGameRunning = false; RunningProcessText = Loc.Instance.StatusUnbound; return; }
        var hits = CurrentSession.GetRunningProcesses();
        IsGameRunning = hits.Count > 0;
        RunningProcessText = hits.Count > 0 ? $"{Loc.Instance.StatusRunning}: {hits[0]}" : Loc.Instance.StatusStopped;
    }

    private void CopyText(object? value)
    {
        var text = value?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return;
        try { Clipboard.SetText(text); PushToast(ToastKind.Info, "Copied", text.Length > 50 ? text[..50] + "..." : text); }
        catch { }
    }

    private void SetBusy(bool busy, string status) { IsBusy = busy; BusyStatusText = status; CommandManager.InvalidateRequerySuggested(); }

    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        else if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else
            PushToast(ToastKind.Warning, Loc.Instance.BtnWsFolder, Loc.Instance.T("路径不存在", "Path not found"));
    }

    private void Log(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        Application.Current?.Dispatcher.Invoke(() => { ConsoleLogs.Add(line); if (ConsoleLogs.Count > 500) ConsoleLogs.RemoveAt(0); });
    }

    public async void PushToast(ToastKind kind, string title, string message)
    {
        try
        {
            var toast = new ToastMessage { Kind = kind, Title = title, Message = message };
            Application.Current?.Dispatcher.Invoke(() => Toasts.Add(toast));
            await Task.Delay(3500);
            Application.Current?.Dispatcher.Invoke(() => Toasts.Remove(toast));
        }
        catch { }
    }
}