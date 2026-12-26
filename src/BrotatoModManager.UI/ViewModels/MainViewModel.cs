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

public sealed class MainViewModel : ObservableObject, IModWorkspaceHost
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
    private string _aiTranslateBaseUrl = "";
    private string _aiTranslateApiKey = "";
    private string _aiTranslateModel = "";
    private bool _isTestingTranslate;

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
    private bool _isLoadingSettings;
    private string _settingsSavedBadge = "";
    private int _savedBadgeVersion;
    private readonly SemaphoreSlim _busyOpGate = new(1, 1);
    private CancellationTokenSource? _activeTaskCts;
    private Guid _activeTaskId;
    private bool _isBusyIndeterminate = true;
    private double _busyProgressPercent;
    private string _busyProgressText = "";
    private bool _canCancelTask;
    private bool _isCanceling;
    private InstanceCardRow? _activeInstance;
    private InstanceCardRow? _selectedInstance;

    public MainViewModel()
    {
        Mods = new ObservableCollection<InstalledModRow>();
        FilteredMods = new ObservableCollection<InstalledModRow>();
        CachedMods = new ObservableCollection<CachedModRow>();
        RecentGames = new ObservableCollection<GameProfileItem>();
        Toasts = new ObservableCollection<ToastMessage>();
        ConsoleLogs = new ObservableCollection<string>();
        Instances = new ObservableCollection<InstanceCardRow>();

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
        RetranslateSelectedModCommand = new AsyncRelayCommand(RetranslateSelectedModAsync, () => SelectedMod is not null && SelectedMod.HasRealDescription);
        ShowFullDescriptionCommand = new RelayCommand(ShowFullDescription, () => SelectedMod is not null);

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
        TestAiTranslateCommand = new AsyncRelayCommand(TestAiTranslateAsync, () => !string.IsNullOrWhiteSpace(AiTranslateBaseUrl) && !string.IsNullOrWhiteSpace(AiTranslateModel) && !_isTestingTranslate);
        ClearConsoleCommand = new RelayCommand(() => ConsoleLogs.Clear());
        CopyTextCommand = new RelayCommand(CopyText);
        CopyAllLogsCommand = new RelayCommand(() => CopyText(string.Join(Environment.NewLine, ConsoleLogs)), () => ConsoleLogs.Count > 0);
        DismissToastCommand = new RelayCommand(p => { if (p is ToastMessage t) Toasts.Remove(t); });
        OpenLogsFromToastCommand = new RelayCommand(p => { if (p is ToastMessage t) Toasts.Remove(t); ActivePage = AppPage.Logs; });
        ClearFiltersCommand = new RelayCommand(() => { LibrarySearchText = ""; ActiveTagFilter = ""; LibraryFilterMode = ModFilterMode.All; });
        CancelTaskCommand = new RelayCommand(CancelActiveTask, () => CanCancelTask && !_isCanceling);

        NewInstanceCommand = new AsyncRelayCommand(CreateNewInstanceAsync, () => CurrentSession is not null && !IsBusy);
        SwitchToInstanceCommand = new AsyncRelayCommand(() => SelectedInstance is null ? Task.CompletedTask : SwitchToInstanceAsync(SelectedInstance, false), () => SelectedInstance is not null && !SelectedInstance.IsActive && !IsBusy);
        SwitchAndLaunchInstanceCommand = new AsyncRelayCommand(() => SelectedInstance is null ? Task.CompletedTask : SwitchToInstanceAsync(SelectedInstance, true), () => SelectedInstance is not null && !IsBusy);
        OpenActiveInstanceModsCommand = new AsyncRelayCommand(OpenSelectedInstanceInModsAsync, () => SelectedInstance is not null && !IsBusy);
        DuplicateInstanceCommand = new RelayCommand(DuplicateSelectedInstance, () => SelectedInstance is not null && !IsBusy);
        RenameInstanceCommand = new RelayCommand(RenameSelectedInstance, () => SelectedInstance is not null && !IsBusy);
        DeleteInstanceCommand = new RelayCommand(DeleteSelectedInstance, () => SelectedInstance is not null && Instances.Count > 1 && !IsBusy);
        InstallMissingInstanceModsCommand = new AsyncRelayCommand(InstallMissingInstanceModsAsync, () => SelectedInstance is { HasMissingWorkshop: true } && !IsBusy);
        ExportInstanceCommand = new RelayCommand(ExportSelectedInstance, () => SelectedInstance is not null);
        ImportInstanceCommand = new AsyncRelayCommand(ImportInstanceAsync, () => CurrentSession is not null && !IsBusy);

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
    public ObservableCollection<InstanceCardRow> Instances { get; }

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
    public ICommand RetranslateSelectedModCommand { get; }
    public ICommand ShowFullDescriptionCommand { get; }
    public ICommand FilterByTagCommand { get; }
    public ICommand ClearTagFilterCommand { get; }
    public ICommand FilterByAuthorCommand { get; }
    public ICommand RunDoctorFixCommand { get; }
    public ICommand RestoreLatestBackupCommand { get; }
    public ICommand MigrateLegacyTrashCommand { get; }
    public ICommand CleanLegacyTrashCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand TestAiTranslateCommand { get; }
    public ICommand ClearConsoleCommand { get; }
    public ICommand CopyTextCommand { get; }
    public ICommand CopyAllLogsCommand { get; }
    public ICommand DismissToastCommand { get; }
    public ICommand OpenLogsFromToastCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand CancelTaskCommand { get; }
    public ICommand NewInstanceCommand { get; }
    public ICommand SwitchToInstanceCommand { get; }
    public ICommand SwitchAndLaunchInstanceCommand { get; }
    public ICommand OpenActiveInstanceModsCommand { get; }
    public ICommand DuplicateInstanceCommand { get; }
    public ICommand RenameInstanceCommand { get; }
    public ICommand DeleteInstanceCommand { get; }
    public ICommand InstallMissingInstanceModsCommand { get; }
    public ICommand ExportInstanceCommand { get; }
    public ICommand ImportInstanceCommand { get; }

    public InstanceCardRow? ActiveInstance { get => _activeInstance; private set => SetProperty(ref _activeInstance, value); }
    public InstanceCardRow? SelectedInstance { get => _selectedInstance; set { if (SetProperty(ref _selectedInstance, value)) CommandManager.InvalidateRequerySuggested(); } }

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
                OnPropertyChanged(nameof(ShowCompatControls));
                NotifyEmptyStates();
            }
        }
    }

    public bool ShowCompatControls => CurrentSession?.BackendKind == GameBackendKind.GoldbergWorkshop;
    public bool IsGameUnbound => CurrentSession is null;
    public bool IsLibraryEmpty => CurrentSession is not null && Mods.Count == 0;
    public bool IsFilterEmpty => CurrentSession is not null && Mods.Count > 0 && FilteredMods.Count == 0;
    public bool HasUpdatesAvailable => UpdateAvailableCount > 0 || LibraryFilterMode == ModFilterMode.Updates;
    public string FilterUpdatesLabel => Loc.Instance.IsEnglish ? $"Updates ({UpdateAvailableCount})" : $"有更新 ({UpdateAvailableCount})";
    public string CompatTargetLabel => Loc.Instance.T("目标版本", "Target Ver");
    public string SettingsSavedBadge { get => _settingsSavedBadge; private set => SetProperty(ref _settingsSavedBadge, value); }
    public string EmptyNoGameTitle => Loc.Instance.T("尚未绑定游戏目录", "No Game Bound");
    public string EmptyNoGameHint => Loc.Instance.T("选择一个游戏根目录以开始管理 Mod", "Select a game folder to start managing mods");
    public string EmptyNoModsTitle => Loc.Instance.T("当前还没有安装任何 Mod", "No Mods Installed");
    public string EmptyNoModsHint => Loc.Instance.T("将 .zip / .pak / .tmod / 文件夹拖到这里，或点击下方下载", "Drop .zip / .pak / .tmod / folder here, or download mods below");
    public string EmptyNoMatchTitle => Loc.Instance.T("没有匹配的 Mod", "No Matching Mods");
    public string EmptyClearFilterLabel => Loc.Instance.T("清除搜索与筛选", "Clear Filters");

    private void NotifyEmptyStates()
    {
        OnPropertyChanged(nameof(IsGameUnbound));
        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(IsFilterEmpty));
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
    public bool IsBusyIndeterminate { get => _isBusyIndeterminate; private set => SetProperty(ref _isBusyIndeterminate, value); }
    public double BusyProgressPercent { get => _busyProgressPercent; private set => SetProperty(ref _busyProgressPercent, value); }
    public string BusyProgressText { get => _busyProgressText; private set => SetProperty(ref _busyProgressText, value); }
    public bool CanCancelTask { get => _canCancelTask; private set => SetProperty(ref _canCancelTask, value); }
    public string CancelTaskButtonText => _isCanceling
        ? Loc.Instance.T("正在取消...", "Canceling...")
        : Loc.Instance.T("取消", "Cancel");

        private (Guid TaskId, CancellationToken Token) BeginBusyTask(string status, bool cancellable = true, bool indeterminate = true)

    {

        var prevCts = Interlocked.Exchange(ref _activeTaskCts, null);

        try { prevCts?.Cancel(); } catch { }

        prevCts?.Dispose();



        var taskId = Guid.NewGuid();

        _activeTaskId = taskId;

        _isCanceling = false;

        _activeTaskCts = cancellable ? new CancellationTokenSource() : null;

        CanCancelTask = cancellable;

        IsBusyIndeterminate = indeterminate;

        BusyProgressPercent = 0;

        BusyProgressText = "";

        OnPropertyChanged(nameof(CancelTaskButtonText));

        SetBusy(true, status);

        return (taskId, _activeTaskCts?.Token ?? CancellationToken.None);

    }



    private void UpdateBusyProgress(int current, int total, string status)

    {

        if (total > 0)

        {

            IsBusyIndeterminate = false;

            BusyProgressPercent = Math.Clamp(current * 100.0 / total, 0, 100);

            BusyProgressText = $"{current}/{total}";

        }

        BusyStatusText = status;

    }



    private void EndBusyTask(Guid taskId)

    {

        if (_activeTaskId != taskId) return;

        var old = Interlocked.Exchange(ref _activeTaskCts, null);

        old?.Dispose();

        _isCanceling = false;

        CanCancelTask = false;

        IsBusyIndeterminate = true;

        BusyProgressPercent = 0;

        BusyProgressText = "";

        OnPropertyChanged(nameof(CancelTaskButtonText));

        SetBusy(false, Loc.Instance.StatusReady);

    }



    public void Dispose()

    {

        _processTimer.Stop();

        CancelActiveTask();

    }



    public void CancelActiveTask()

    {

        var cts = _activeTaskCts;

        if (cts is null || _isCanceling) return;

        _isCanceling = true;

        OnPropertyChanged(nameof(CancelTaskButtonText));

        BusyStatusText = Loc.Instance.T("正在取消当前任务...", "Canceling task...");

        CommandManager.InvalidateRequerySuggested();

        try { cts.Cancel(); }

        catch (ObjectDisposedException) { }

    }
    public bool IsDragOver { get => _isDragOver; set => SetProperty(ref _isDragOver, value); }
    public bool ForceWhenRunning { get => _forceWhenRunning; set => SetProperty(ref _forceWhenRunning, value); }
    public bool KeepLogsOnLaunch { get => _keepLogsOnLaunch; set { if (SetProperty(ref _keepLogsOnLaunch, value)) AutoSaveSettings(); } }
    public bool EnableSafetyScan { get => _enableSafetyScan; set { if (SetProperty(ref _enableSafetyScan, value)) AutoSaveSettings(); } }
    public bool HideSteamWebHeader { get => _hideSteamWebHeader; set { if (SetProperty(ref _hideSteamWebHeader, value)) AutoSaveSettings(); } }
    public string BlockedExtensionsText { get => _blockedExtensionsText; set { if (SetProperty(ref _blockedExtensionsText, value)) AutoSaveSettings(); } }
    public string DefaultCompatVersion { get => _defaultCompatVersion; set { if (SetProperty(ref _defaultCompatVersion, value)) AutoSaveSettings(); } }
    public string SteamCmdPath { get => _steamCmdPath; set { if (SetProperty(ref _steamCmdPath, value)) AutoSaveSettings(); } }
    public string SteamCmdStatus { get => _steamCmdStatus; private set => SetProperty(ref _steamCmdStatus, value); }
    public string AiTranslateBaseUrl { get => _aiTranslateBaseUrl; set { if (SetProperty(ref _aiTranslateBaseUrl, value)) { AutoSaveSettings(); CommandManager.InvalidateRequerySuggested(); } } }
    public string AiTranslateApiKey { get => _aiTranslateApiKey; set { if (SetProperty(ref _aiTranslateApiKey, value)) AutoSaveSettings(); } }
    public string AiTranslateModel { get => _aiTranslateModel; set { if (SetProperty(ref _aiTranslateModel, value)) { AutoSaveSettings(); CommandManager.InvalidateRequerySuggested(); } } }

    public string LibrarySearchText { get => _librarySearchText; set { if (SetProperty(ref _librarySearchText, value)) ApplyModFilter(); } }
    public string ActiveTagFilter { get => _activeTagFilter; set { if (SetProperty(ref _activeTagFilter, value)) { OnPropertyChanged(nameof(HasActiveTagFilter)); ApplyModFilter(); } } }
    public bool HasActiveTagFilter => !string.IsNullOrWhiteSpace(_activeTagFilter);
    public Array LanguageOptions => Enum.GetValues(typeof(AppLanguage));
    public AppLanguage SelectedLanguage { get => _selectedLanguage; set { if (SetProperty(ref _selectedLanguage, value)) AutoSaveSettings(); } }
    public ModFilterMode LibraryFilterMode { get => _libraryFilterMode; set { if (SetProperty(ref _libraryFilterMode, value)) { OnPropertyChanged(nameof(HasUpdatesAvailable)); ApplyModFilter(); } } }
    public InstalledModRow? SelectedMod { get => _selectedMod; set => SetProperty(ref _selectedMod, value); }
    public List<InstalledModRow> SelectedMods { get => _selectedMods; private set => SetProperty(ref _selectedMods, value); }
    public int EnabledCount { get => _enabledCount; private set { if (SetProperty(ref _enabledCount, value)) OnPropertyChanged(nameof(ModsHeaderSummary)); } }
    public int SelectedCount { get => _selectedCount; private set { if (SetProperty(ref _selectedCount, value)) OnPropertyChanged(nameof(ModsHeaderSummary)); } }
    public int UpdateAvailableCount { get => _updateAvailableCount; private set { if (SetProperty(ref _updateAvailableCount, value)) { OnPropertyChanged(nameof(HasUpdatesAvailable)); OnPropertyChanged(nameof(FilterUpdatesLabel)); } } }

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
        _isLoadingSettings = true;
        try
        {
            LoadInitialStateCore();
        }
        finally
        {
            _isLoadingSettings = false;
            NotifyEmptyStates();
        }
    }

    private void LoadInitialStateCore()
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
        AiTranslateBaseUrl = s.AiTranslateBaseUrl;
        AiTranslateApiKey = s.AiTranslateApiKey;
        AiTranslateModel = s.AiTranslateModel;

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
            else row.RestoreCachedTranslation();
            if (snap.Thumbs.TryGetValue(row.ModId, out var thumb)) row.Thumbnail = thumb;
            Mods.Add(row);
        }

        EnabledCount = Mods.Count(m => m.IsEnabled);
        UpdateAvailableCount = Mods.Count(m => m.HasUpdate);
        OnPropertyChanged(nameof(ModsHeaderSummary));
        ApplyModFilter();
        RebuildInstancesView(session);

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

        _downloadWindow?.SyncInstalledState();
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
        await HydrateMissingLanguageMetaAsync(UiSettings.Load().SteamLanguageParam);
    }

    private async Task HydrateMissingLanguageMetaAsync(string steamLang)
    {
        var sessionAtStart = CurrentSession;
        if (sessionAtStart is null || Mods.Count == 0) return;

        var cachedMeta = WorkshopMetaCacheService.GetSnapshot();
        var missing = Mods.Where(m => m.IsWorkshopId &&
                                      (!cachedMeta.TryGetValue(m.ModId, out var cm) ||
                                       cm.LocalizedTitles is null ||
                                       !cm.LocalizedTitles.ContainsKey(steamLang))).ToList();
        if (missing.Count == 0) return;

        try
        {
            var map = await SteamWorkshopClient.FetchRichBatchAsync(
                missing.Select(m => m.ModId),
                WorkshopMetaCacheService.UpsertRange,
                steamLanguage: steamLang);

            if (CurrentSession != sessionAtStart) return;
            var mergedSnapshot = WorkshopMetaCacheService.GetSnapshot();

            foreach (var row in missing)
            {
                if (mergedSnapshot.TryGetValue(row.ModId, out var merged))
                    row.ApplyWorkshopMeta(merged);
                else if (map.TryGetValue(row.ModId, out var meta))
                    row.ApplyWorkshopMeta(meta);
            }

            UpdateAvailableCount = Mods.Count(m => m.HasUpdate);
            RebuildInstancesView(sessionAtStart);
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
        else if (LibraryFilterMode == ModFilterMode.Updates) query = query.Where(r => r.HasUpdate);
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
        NotifyEmptyStates();
    }

        private void ToggleSingleModEnabled(InstalledModRow row) => _ = ToggleSingleModEnabledAsync(row);



    private async Task ToggleSingleModEnabledAsync(InstalledModRow row)

    {

        if (CurrentSession is null) return;

        var session = CurrentSession;

        if (!await _busyOpGate.WaitAsync(0)) return;

        var (taskId, _) = BeginBusyTask(row.Title, cancellable: false, indeterminate: true);

        try

        {

            bool next = !row.IsEnabled;

            var progress = new Progress<string>(Log);

            await Task.Run(() =>

            {

                ModManagerService.SetModEnabled(session, row.ModId, next, ForceWhenRunning, progress);

                ModInstanceService.UpdateActiveEnabledDelta(

                    session.GameRootDir, session.WorkshopAppId,

                    next ? new[] { row.ModId } : null,

                    next ? null : new[] { row.ModId });

            });

        }

        catch (Exception ex) { PushToast(ToastKind.Error, row.Title, ex.Message); }

        finally { EndBusyTask(taskId); _busyOpGate.Release(); }

        await RefreshWorkspaceAsync();

    }



    public void ToggleSelectedModsEnabled()

    {

        if (CurrentSession is null || SelectedMods.Count == 0) return;

        SetSelectedModsEnabled(SelectedMods.Any(m => !m.IsEnabled));

    }



    private void SetSelectedModsEnabled(bool enable) => _ = SetSelectedModsEnabledAsync(enable);



    private async Task SetSelectedModsEnabledAsync(bool enable)

    {

        if (CurrentSession is null || SelectedMods.Count == 0) return;

        var session = CurrentSession;

        var changed = SelectedMods.Where(m => m.IsEnabled != enable).ToList();

        if (changed.Count == 0) return;

        if (!await _busyOpGate.WaitAsync(0)) return;



        var (taskId, _) = BeginBusyTask(

            Loc.Instance.T(enable ? "正在启用..." : "正在禁用...", enable ? "Enabling..." : "Disabling..."),

            cancellable: false, indeterminate: false);

        try

        {

            var progress = new Progress<string>(Log);

            await Task.Run(() =>

            {

                for (int i = 0; i < changed.Count; i++)

                {

                    var r = changed[i];

                    Application.Current?.Dispatcher.Invoke(() => UpdateBusyProgress(i + 1, changed.Count, r.Title));

                    ModManagerService.SetModEnabled(session, r.ModId, enable, ForceWhenRunning, progress);

                }

                var ids = changed.Select(r => r.ModId).ToList();

                ModInstanceService.UpdateActiveEnabledDelta(

                    session.GameRootDir, session.WorkshopAppId,

                    enable ? ids : null,

                    enable ? null : ids);

            });

        }

        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }

        finally { EndBusyTask(taskId); _busyOpGate.Release(); }

        await RefreshWorkspaceAsync();

    }



    private void DeleteSelectedMods() => _ = DeleteSelectedModsAsync();



    private async Task DeleteSelectedModsAsync()

    {

        if (CurrentSession is null || SelectedMods.Count == 0) return;

        var session = CurrentSession;

        var targets = SelectedMods.ToList();

        var msg = targets.Count == 1

            ? Loc.Instance.T($"确定删除 [{targets[0].Title}]？\n文件将移入 Windows 系统回收站。", $"Delete [{targets[0].Title}] to Recycle Bin?")

            : Loc.Instance.T($"确定删除选中的 {targets.Count} 个 Mod？\n文件将移入 Windows 系统回收站。", $"Delete {targets.Count} selected mods to Recycle Bin?");

        if (!DarkConfirmDialog.Show(

                Application.Current.MainWindow,

                Loc.Instance.BtnDelete,

                msg,

                Loc.Instance.BtnDelete,

                Loc.Instance.T("取消", "Cancel"),

                isDanger: true))

            return;



        if (!await _busyOpGate.WaitAsync(0)) return;

        var (taskId, _) = BeginBusyTask(Loc.Instance.T("正在删除...", "Deleting..."), cancellable: false, indeterminate: false);

        try

        {

            var progress = new Progress<string>(Log);

            await Task.Run(() =>

            {

                for (int i = 0; i < targets.Count; i++)

                {

                    var mod = targets[i];

                    Application.Current?.Dispatcher.Invoke(() => UpdateBusyProgress(i + 1, targets.Count, mod.Title));

                    ModManagerService.DeleteModToRecycleBin(session, mod.ModId, mod.IsEnabled, ForceWhenRunning, progress);

                }

                ModInstanceService.UpdateActiveEnabledDelta(

                    session.GameRootDir, session.WorkshopAppId,

                    null, targets.Select(t => t.ModId));

            });

            PushToast(ToastKind.Success, Loc.Instance.BtnDelete, $"{targets.Count} mod(s)");

        }

        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }

        finally { EndBusyTask(taskId); _busyOpGate.Release(); }

        await RefreshWorkspaceAsync();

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

        if (!await _busyOpGate.WaitAsync(0)) return;



        var (taskId, ct) = BeginBusyTask(Loc.Instance.T($"正在检查更新 ({rows.Count})...", $"Checking updates ({rows.Count})..."), cancellable: true, indeterminate: true);

        try

        {

            var map = await WorkshopApiExtensions.FetchRichBatchAsync(rows.Select(r => r.ModId), ct);

            int updates = 0;

            int done = 0;

            foreach (var row in rows)

            {

                ct.ThrowIfCancellationRequested();

                done++;

                UpdateBusyProgress(done, rows.Count, Loc.Instance.T($"正在刷新元数据：{row.Title}", $"Refreshing: {row.Title}"));



                if (!map.TryGetValue(row.ModId, out var meta)) continue;

                row.ApplyWorkshopMeta(meta);

                if (row.HasUpdate) updates++;

                var thumb = await ThumbnailCacheService.GetOrDownloadAsync(row.ModId, meta.PreviewUrl, ct);

                if (thumb is not null) row.Thumbnail = thumb;

            }

            UpdateAvailableCount = Mods.Count(m => m.HasUpdate);

            PushToast(ToastKind.Success, Loc.Instance.BtnCheckUpdates, $"{map.Count} checked · {updates} updates");

        }

        catch (OperationCanceledException)

        {

            UpdateAvailableCount = Mods.Count(m => m.HasUpdate);

            Log("[已取消] 检查更新已中止。");

            PushToast(ToastKind.Warning, Loc.Instance.BtnCheckUpdates, Loc.Instance.T("已取消", "Canceled"));

        }

        catch (Exception ex) { PushToast(ToastKind.Error, "Error", ex.Message); }

        finally { EndBusyTask(taskId); _busyOpGate.Release(); }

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

        public async Task<(bool Ok, string Message)> InstallBatchAsync(

        IEnumerable<string> targets,

        bool offline,

        bool expandCollections = true,

        bool resolveDependencies = true)

    {

        if (CurrentSession is null) return (false, Loc.Instance.StatusUnbound);

        var rawList = targets.ToList();

        if (rawList.Count == 0) return (true, "");



        await _busyOpGate.WaitAsync();

        var (taskId, ct) = BeginBusyTask(Loc.Instance.T($"准备安装 ({rawList.Count})...", $"Preparing install ({rawList.Count})..."), cancellable: true, indeterminate: true);

        int ok = 0, fail = 0;

        bool canceled = false;

        string lastMsg = "";

        var installedIds = new List<string>();

        var progress = new Progress<string>(Log);

        try

        {

            List<string> list;

            if (!offline && CurrentSession.UsesSteamWorkshop && (expandCollections || resolveDependencies))

            {

                var allInstalledSet = Mods.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);

                var enabledSet = Mods.Where(m => m.IsEnabled).Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);



                var depResult = await SteamDependencyService.ExpandTargetsAndDependenciesAsync(

                    rawList,

                    expandCollections,

                    allInstalledSet,

                    enabledSet,

                    progress,

                    WorkshopMetaCacheService.UpsertRange,

                    ct);



                foreach (var enableId in depResult.DisabledDependenciesToEnable)

                {

                    ct.ThrowIfCancellationRequested();

                    try

                    {

                        var sessSnap = CurrentSession;

                        await Task.Run(() => ModManagerService.SetModEnabled(sessSnap, enableId, true, ForceWhenRunning, progress), ct);

                        installedIds.Add(enableId);

                    }

                    catch (Exception ex)

                    {

                        Log($"[Warning] Failed to auto-enable dependency {enableId}: {ex.Message}");

                    }

                }



                list = depResult.OrderedInstallTargets;

            }

            else

            {

                list = rawList;

            }



            if (list.Count == 0)

            {

                var emptyMsg = Loc.Instance.T("合集未包含可安装的 Mod", "Collection contains no mods");

                PushToast(ToastKind.Warning, Loc.Instance.DlTabCollections, emptyMsg);

                return (false, emptyMsg);

            }



            for (int i = 0; i < list.Count; i++)

            {

                ct.ThrowIfCancellationRequested();

                var t = list[i];

                var shortLabel = File.Exists(t) || Directory.Exists(t) ? Path.GetFileName(t) : t;

                if (list.Count > 1)

                    UpdateBusyProgress(i + 1, list.Count, Loc.Instance.T($"正在安装：{shortLabel}", $"Installing: {shortLabel}"));

                else

                    BusyStatusText = Loc.Instance.T($"正在安装：{shortLabel}", $"Installing: {shortLabel}");



                try

                {

                    var (updated, installedModId, title) = await ModManagerService.InstallAsync(CurrentSession, t, offline, ForceWhenRunning, null, null, progress, ct);

                    CurrentSession = updated;

                    installedIds.Add(installedModId);

                    lastMsg = title;

                    ok++;

                }

                catch (OperationCanceledException)

                {

                    canceled = true;

                    Log($"[已取消] 安装已中止: {shortLabel}");

                    break;

                }

                catch (Exception ex)

                {

                    lastMsg = ex.Message;

                    Log($"[Error] {t}: {ex.Message}");

                    PushToast(ToastKind.Error, shortLabel, ex.Message);

                    fail++;

                }

            }

        }

        catch (OperationCanceledException)

        {

            canceled = true;

            Log("[已取消] 安装任务已中止。");

        }

        finally

        {

            EndBusyTask(taskId);

            _busyOpGate.Release();

        }



        if (CurrentSession is not null && installedIds.Count > 0)

            ModInstanceService.UpdateActiveEnabledDelta(CurrentSession.GameRootDir, CurrentSession.WorkshopAppId, installedIds, null);



        await RefreshWorkspaceAsync();

        if (canceled)

        {

            var summary = ok > 0

                ? Loc.Instance.T($"已取消（已完成 {ok} 个）", $"Canceled ({ok} completed)")

                : Loc.Instance.T("已取消", "Canceled");

            PushToast(ToastKind.Warning, Loc.Instance.T("安装已取消", "Install Canceled"), summary);

            return (false, summary);

        }



        if (ok > 0) PushToast(ToastKind.Success, Loc.Instance.T("安装完成", "Installed"), $"{ok} OK" + (fail > 0 ? $", {fail} failed" : ""));

        return (fail == 0, ok == 1 && fail == 0 ? lastMsg : $"{ok} OK, {fail} failed");

    }



    private static string ResolveUnrealNexusUrl(GameSession s) => UnrealPaksDetector.ResolveNexusUrl(s);

        IReadOnlyList<InstalledModRow> IModWorkspaceHost.InstalledMods => Mods;

    IReadOnlyList<CachedModRow> IModWorkspaceHost.CachedMods => CachedMods;

    void IModWorkspaceHost.OpenModFolder(string? path) => OpenFolder(path);

    void IModWorkspaceHost.Notify(ToastKind kind, string title, string message) => PushToast(kind, title, message);



    public void OpenCollectionInManager(string collectionId)

    {

        var lang = UiSettings.Load().SteamLanguageParam;

        var fallbackUrl = string.Format(AppConstants.WorkshopItemUrlFormat, collectionId, lang);

        if (_downloadWindow is { IsLoaded: true })

        {

            _downloadWindow.Activate();

            _downloadWindow.OpenCollection(collectionId);

            return;

        }

        _downloadWindow = new DownloadModWindow(this, fallbackUrl) { Owner = Application.Current.MainWindow };

        _downloadWindow.Closed += (_, _) => _downloadWindow = null;

        _downloadWindow.Show();

        _downloadWindow.OpenCollection(collectionId);

    }



    private void OpenDownloadWindow(string? initialUrl)

    {

        if (!string.IsNullOrWhiteSpace(initialUrl))

        {

            var browser = new WebBrowserWindow(this, initialUrl);

            browser.Show();

            return;

        }



        var lang = UiSettings.Load().SteamLanguageParam;

        string targetUrl;

        if (CurrentSession?.ThunderstoreCommunity is { Length: > 0 } tsComm)

            targetUrl = $"https://thunderstore.io/c/{tsComm}/";

        else if (CurrentSession?.IsUnreal == true)

            targetUrl = ResolveUnrealNexusUrl(CurrentSession);

        else if (CurrentSession?.IsStardew == true)

            targetUrl = "https://www.nexusmods.com/games/stardewvalley/mods";

        else if (CurrentSession is not null && CurrentSession.UsesSteamWorkshop && CurrentSession.WorkshopAppId != "0")

            targetUrl = string.Format(AppConstants.WorkshopAppUrlFormat, CurrentSession.WorkshopAppId, lang);

        else

            targetUrl = string.Format(AppConstants.WorkshopRootUrlFormat, lang);



        if (_downloadWindow is { IsLoaded: true }) { if (_downloadWindow.WindowState == WindowState.Minimized) _downloadWindow.WindowState = WindowState.Normal; _downloadWindow.Activate(); return; }

        _downloadWindow = new DownloadModWindow(this, targetUrl);

        _downloadWindow.Closed += (_, _) => _downloadWindow = null;

        _downloadWindow.Show();

    }



    private Task TranslateSelectedModAsync() => RunTranslateSelectedModAsync(forceRefresh: false);
    private Task RetranslateSelectedModAsync() => RunTranslateSelectedModAsync(forceRefresh: true);

    private async Task RunTranslateSelectedModAsync(bool forceRefresh)
    {
        var mod = SelectedMod;
        if (mod is null) return;
        if (!forceRefresh && !string.IsNullOrWhiteSpace(mod.TranslatedDescription))
        {
            mod.ShowTranslated = !mod.ShowTranslated;
            return;
        }
        var (taskId, ct) = BeginBusyTask(Loc.Instance.T($"正在翻译：{mod.Title}", $"Translating: {mod.Title}"), cancellable: true, indeterminate: true);
        try
        {
            mod.TranslatedDescription = await TextTranslatorService.TranslateAsync(mod.OriginalDescription, UiSettings.Load().TranslateTargetCode, ct, forceRefresh);
            mod.ShowTranslated = true;
        }
        catch (OperationCanceledException)
        {
            Log($"[已取消] 翻译已中止: {mod.Title}");
        }
        catch (Exception ex) { PushToast(ToastKind.Warning, "Translate", ex.Message); }
        finally { EndBusyTask(taskId); }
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
        OnPropertyChanged(nameof(FilterUpdatesLabel));
        OnPropertyChanged(nameof(CompatTargetLabel));
        OnPropertyChanged(nameof(EmptyNoGameTitle));
        OnPropertyChanged(nameof(EmptyNoGameHint));
        OnPropertyChanged(nameof(EmptyNoModsTitle));
        OnPropertyChanged(nameof(EmptyNoModsHint));
        OnPropertyChanged(nameof(EmptyNoMatchTitle));
        OnPropertyChanged(nameof(EmptyClearFilterLabel));
        OnPropertyChanged(nameof(CancelTaskButtonText));
        foreach (var m in Mods) m.RefreshLocalizedText();

        if (CurrentSession is { } sess) RebuildInstancesView(sess);

        OnPropertyChanged(nameof(HeaderEmulatorShort));

        _ = HydrateMissingLanguageMetaAsync(s.SteamLanguageParam);
    }


    private void AutoSaveSettings()
    {
        if (_isLoadingSettings) return;
        SaveSettingsCore(showToast: false);
        _ = FlashSavedBadgeAsync();
    }

    private async Task FlashSavedBadgeAsync()
    {
        int ver = Interlocked.Increment(ref _savedBadgeVersion);
        SettingsSavedBadge = Loc.Instance.T("已自动保存 ✓", "Saved ✓");
        try { await Task.Delay(2000); } catch { }
        if (ver == _savedBadgeVersion) SettingsSavedBadge = "";
    }

    private void SaveSettings() => SaveSettingsCore(showToast: true);

    private void SaveSettingsCore(bool showToast)
    {
        var old = GamePaths.LoadConfig();
        GamePaths.SaveConfig(new AppConfig(CurrentSession?.GameRootDir ?? old.GameRootPath, string.IsNullOrWhiteSpace(SteamCmdPath) ? null : SteamCmdPath.Trim()));

        var s = UiSettings.Load();
        var prevLang = s.SteamLanguageParam;
        s.Language = SelectedLanguage;
        s.KeepLogsOnLaunch = KeepLogsOnLaunch;
        s.EnablePackageSafetyScan = EnableSafetyScan;
        s.HideSteamWebHeader = HideSteamWebHeader;
        s.DefaultCompatGameVersion = DefaultCompatVersion.Trim();
        s.AiTranslateBaseUrl = AiTranslateBaseUrl.Trim();
        s.AiTranslateApiKey = AiTranslateApiKey.Trim();
        s.AiTranslateModel = AiTranslateModel.Trim();
        s.BlockedExtensions = BlockedExtensionsText.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.StartsWith('.') ? x.Trim() : "." + x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        UiSettings.Save(s);
        if (!string.Equals(prevLang, s.SteamLanguageParam, StringComparison.OrdinalIgnoreCase) || showToast)
            ApplyLanguageRefresh(s);

        if (!string.IsNullOrWhiteSpace(s.DefaultCompatGameVersion)) CompatGameVer = s.DefaultCompatGameVersion;
        RefreshSteamCmdStatus();
        if (showToast) PushToast(ToastKind.Success, Loc.Instance.BtnSaveSettings, "OK");
    }

    private void RefreshSteamCmdStatus() => SteamCmdStatus = WorkshopApiExtensions.GetSteamCmdExePath() ?? "Auto-download on first use";

    private async Task TestAiTranslateAsync()
    {
        _isTestingTranslate = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var probeSettings = new UiSettings
            {
                Language = SelectedLanguage,
                AiTranslateBaseUrl = AiTranslateBaseUrl.Trim(),
                AiTranslateApiKey = AiTranslateApiKey.Trim(),
                AiTranslateModel = AiTranslateModel.Trim()
            };
            var sample = probeSettings.IsEnglish ? "新增 12 把武器和 3 个 Boss。" : "Adds 12 new weapons and 3 bosses.";
            var target = probeSettings.IsEnglish ? "en" : "zh-CN";
            var res = await TextTranslatorService.TranslateWithAiAsync(sample, target, probeSettings);
            PushToast(ToastKind.Success, Loc.Instance.BtnTestAiTranslate, res);
        }
        catch (Exception ex)
        {
            PushToast(ToastKind.Error, Loc.Instance.BtnTestAiTranslate, ex.Message);
        }
        finally
        {
            _isTestingTranslate = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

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
        var disp = Application.Current?.Dispatcher; if (disp is null || disp.HasShutdownStarted) return; disp.BeginInvoke(() => { ConsoleLogs.Add(line); if (ConsoleLogs.Count > 500) ConsoleLogs.RemoveAt(0); });
    }

    public async void PushToast(ToastKind kind, string title, string message)
    {
        try
        {
            var toast = new ToastMessage { Kind = kind, Title = title, Message = message };
            Application.Current?.Dispatcher.Invoke(() =>
            {
                while (Toasts.Count >= 4) Toasts.RemoveAt(0);
                Toasts.Add(toast);
            });

            int waitMs = kind is ToastKind.Error or ToastKind.Warning ? 4500 : 3200;
            await Task.Delay(waitMs);

            // Pause auto-dismiss while user hovers the toast
            for (int i = 0; i < 40 && toast.IsHovered; i++)
                await Task.Delay(300);

            var disp = Application.Current?.Dispatcher; if (disp is not null && !disp.HasShutdownStarted) _ = disp.BeginInvoke(() => Toasts.Remove(toast));
        }
        catch { }
    }

    // ==================== Multi-Instance / Modpacks (Prism-style) ====================

    private void RebuildInstancesView(GameSession session)
    {
        var prevSelectedId = SelectedInstance?.Id;
        var enabledNow = Mods.Where(m => m.IsEnabled).Select(m => m.ModId).ToList();
        var store = ModInstanceService.LoadOrInitialize(
            session.GameRootDir,
            session.WorkshopAppId,
            enabledNow,
            Loc.Instance.T("默认实例", "Default"));

        var installedById = Mods
            .GroupBy(m => m.ModId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.IsEnabled).First(), StringComparer.OrdinalIgnoreCase);
        var metaCache = WorkshopMetaCacheService.GetSnapshot();

        Instances.Clear();
        InstanceCardRow? activeRow = null;
        foreach (var profile in store.Instances)
        {
            bool isActive = profile.Id.Equals(store.ActiveInstanceId, StringComparison.OrdinalIgnoreCase);
            int missing = 0;
            int installed = 0;
            var missingWs = new List<string>();
            var previews = new List<InstanceModPreviewItem>();

            foreach (var mid in profile.EnabledModIds)
            {
                bool hasLocal = installedById.TryGetValue(mid, out var modRow);
                if (hasLocal) installed++;
                else
                {
                    missing++;
                    if ((session.UsesSteamWorkshop && mid.All(char.IsDigit) && mid.Length >= 5) || (session.IsBepInEx && ThunderstoreService.TryParsePackageTarget(mid, out _, out _))) missingWs.Add(mid);
                }

                string title = modRow?.Title ?? (metaCache.TryGetValue(mid, out var cm) ? cm.Title : mid);
                previews.Add(new InstanceModPreviewItem
                {
                    ModId = mid,
                    Title = title,
                    IsInstalled = hasLocal,
                    IsWorkshopId = session.UsesSteamWorkshop && mid.All(char.IsDigit) && mid.Length >= 5
                });
            }

            ImageSource? thumb = null;
            if (!string.IsNullOrWhiteSpace(profile.SourceCollectionId))
                thumb = ThumbnailCacheService.TryLoadCached(profile.SourceCollectionId);

            var card = new InstanceCardRow
            {
                Profile = profile,
                IsActive = isActive,
                InstalledCount = installed,
                MissingCount = missing,
                MissingWorkshopIds = missingWs,
                PreviewItems = previews,
                Thumbnail = thumb
            };
            Instances.Add(card);
            if (isActive) activeRow = card;

            if (thumb is null && !string.IsNullOrWhiteSpace(profile.SourceCollectionId) && !string.IsNullOrWhiteSpace(profile.CoverUrl))
                _ = HydrateInstanceCoverAsync(card, profile.SourceCollectionId, profile.CoverUrl);
        }

        ActiveInstance = activeRow;
        SelectedInstance = Instances.FirstOrDefault(i => i.Id.Equals(prevSelectedId, StringComparison.OrdinalIgnoreCase)) ?? activeRow;
    }

    private static async Task HydrateInstanceCoverAsync(InstanceCardRow card, string colId, string url)
    {
        try
        {
            var thumb = await ThumbnailCacheService.GetOrDownloadAsync(colId, url);
            if (thumb is not null)
                await Application.Current.Dispatcher.InvokeAsync(() => card.Thumbnail = thumb);
        }
        catch { }
    }

    private async Task CreateNewInstanceAsync()
    {
        if (CurrentSession is null) return;
        var win = new NewInstanceWindow(Instances.ToList(), EnabledCount, CurrentSession.UsesSteamWorkshop)
        {
            Owner = Application.Current.MainWindow
        };
        if (win.ShowDialog() != true) return;

        var modIds = win.ResultCloneFromCurrent
            ? Mods.Where(m => m.IsEnabled).Select(m => m.ModId).ToList()
            : win.ResultModIds;

        var created = ModInstanceService.CreateInstance(
            CurrentSession.GameRootDir,
            CurrentSession.WorkshopAppId,
            Mods.Where(m => m.IsEnabled).Select(m => m.ModId),
            win.ResultName,
            win.ResultNotes,
            win.ResultCollectionId,
            win.ResultCoverUrl,
            modIds,
            setAsActive: false);

        await RefreshWorkspaceAsync();
        var createdRow = Instances.FirstOrDefault(i => i.Id == created.Id);
        if (createdRow is not null)
        {
            SelectedInstance = createdRow;
            await SwitchToInstanceAsync(createdRow, launchAfter: false);

            if (win.ResultAutoInstallMissing && createdRow.MissingWorkshopIds.Count > 0)
                await InstallBatchAsync(createdRow.MissingWorkshopIds, offline: false, expandCollections: false);
        }
    }

        public async Task<bool> SwitchToInstanceAsync(InstanceCardRow target, bool launchAfter)

    {

        if (CurrentSession is null) return false;

        var session = CurrentSession;



        if (target.IsActive)

        {

            if (launchAfter) LaunchGame();

            return true;

        }



        try { ModManagerService.EnsureGameNotRunning(session, ForceWhenRunning, new Progress<string>(Log)); }

        catch (Exception ex) { PushToast(ToastKind.Error, target.Name, ex.Message); return false; }



        if (!await _busyOpGate.WaitAsync(0)) return false;



        var targetSet = target.Profile.EnabledModIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var currentMods = ModManagerService.GetInstalledMods(session);

        var toDisable = currentMods.Where(m => m.IsEnabled && !targetSet.Contains(m.ModId)).ToList();

        var toEnable = currentMods.Where(m => !m.IsEnabled && targetSet.Contains(m.ModId)).ToList();

        int totalOps = toDisable.Count + toEnable.Count;



        var (taskId, _) = BeginBusyTask(

            Loc.Instance.T($"正在切换实例：{target.Name}", $"Switching to: {target.Name}"),

            cancellable: false,

            indeterminate: totalOps == 0);



        var progress = new Progress<string>(Log);

        try

        {

            await Task.Run(() =>

            {

                int done = 0;

                foreach (var m in toDisable)

                {

                    done++;

                    Application.Current?.Dispatcher.Invoke(() =>

                        UpdateBusyProgress(done, totalOps, Loc.Instance.T($"禁用：{m.Title}", $"Disabling: {m.Title}")));

                    ModManagerService.SetModEnabled(session, m.ModId, false, ForceWhenRunning, progress);

                }



                foreach (var m in toEnable)

                {

                    done++;

                    Application.Current?.Dispatcher.Invoke(() =>

                        UpdateBusyProgress(done, totalOps, Loc.Instance.T($"启用：{m.Title}", $"Enabling: {m.Title}")));

                    ModManagerService.SetModEnabled(session, m.ModId, true, ForceWhenRunning, progress);

                }

            });



            ModInstanceService.SetActiveInstanceId(session.GameRootDir, session.WorkshopAppId, target.Id);

        }

        catch (Exception ex)

        {

            PushToast(ToastKind.Error, target.Name, ex.Message);

            await RefreshWorkspaceAsync();

            return false;

        }

        finally

        {

            EndBusyTask(taskId);

            _busyOpGate.Release();

        }



        await RefreshWorkspaceAsync();

        var msg = Loc.Instance.T(

            $"已切换至「{target.Name}」（启用 {toEnable.Count}，停用 {toDisable.Count}）",

            $"Activated '{target.Name}' (+{toEnable.Count}, -{toDisable.Count})");

        PushToast(ToastKind.Success, Loc.Instance.InstTitle, msg);

        Log($"[实例] {msg}");



        if (launchAfter) LaunchGame();

        return true;

    }



    private async Task OpenSelectedInstanceInModsAsync()
    {
        if (SelectedInstance is null) return;
        if (!SelectedInstance.IsActive)
            await SwitchToInstanceAsync(SelectedInstance, launchAfter: false);
        ActivePage = AppPage.Mods;
    }

    private void DuplicateSelectedInstance()
    {
        if (CurrentSession is null || SelectedInstance is null) return;
        var (ok, name, notes) = DarkInputDialog.Show(
            Application.Current.MainWindow,
            Loc.Instance.InstBtnDuplicate,
            Loc.Instance.T("新实例名称：", "New instance name:"),
            $"{SelectedInstance.Name} (Copy)",
            SelectedInstance.Notes);
        if (!ok) return;

        ModInstanceService.CreateInstance(
            CurrentSession.GameRootDir,
            CurrentSession.WorkshopAppId,
            Mods.Where(m => m.IsEnabled).Select(m => m.ModId),
            name,
            notes,
            SelectedInstance.SourceCollectionId,
            SelectedInstance.Profile.CoverUrl,
            SelectedInstance.Profile.EnabledModIds,
            setAsActive: false);
        RefreshWorkspace();
    }

    private void RenameSelectedInstance()
    {
        if (CurrentSession is null || SelectedInstance is null) return;
        var (ok, name, notes) = DarkInputDialog.Show(
            Application.Current.MainWindow,
            Loc.Instance.InstBtnRename,
            Loc.Instance.T("修改实例名称：", "Rename instance:"),
            SelectedInstance.Name,
            SelectedInstance.Notes);
        if (!ok) return;

        ModInstanceService.RenameInstance(CurrentSession.GameRootDir, CurrentSession.WorkshopAppId, SelectedInstance.Id, name, notes);
        RefreshWorkspace();
    }

    private void DeleteSelectedInstance()
    {
        if (CurrentSession is null || SelectedInstance is null || Instances.Count <= 1) return;
        var target = SelectedInstance;
        if (!DarkConfirmDialog.Show(
                Application.Current.MainWindow,
                Loc.Instance.BtnDelete,
                Loc.Instance.T($"确定删除实例「{target.Name}」？\n（仅删除整合包方案记录，不会删除磁盘上的 Mod 文件）",
                    $"Delete instance '{target.Name}'?\n(Only removes the profile; mod files on disk are kept.)"),
                Loc.Instance.BtnDelete,
                Loc.Instance.T("取消", "Cancel"),
                isDanger: true))
            return;

        if (target.IsActive)
        {
            var next = Instances.FirstOrDefault(i => i.Id != target.Id);
            if (next is not null) _ = DeleteAfterSwitchAsync(target, next);
            return;
        }

        ModInstanceService.DeleteInstance(CurrentSession.GameRootDir, CurrentSession.WorkshopAppId, target.Id);
        RefreshWorkspace();
    }

    private async Task DeleteAfterSwitchAsync(InstanceCardRow toDelete, InstanceCardRow fallback)
    {
        await SwitchToInstanceAsync(fallback, launchAfter: false);
        if (CurrentSession is not null)
        {
            ModInstanceService.DeleteInstance(CurrentSession.GameRootDir, CurrentSession.WorkshopAppId, toDelete.Id);
            await RefreshWorkspaceAsync();
        }
    }

    private async Task InstallMissingInstanceModsAsync()
    {
        if (SelectedInstance is null || SelectedInstance.MissingWorkshopIds.Count == 0) return;
        var missing = SelectedInstance.MissingWorkshopIds.ToList();
        if (!SelectedInstance.IsActive)
            await SwitchToInstanceAsync(SelectedInstance, launchAfter: false);
        await InstallBatchAsync(missing, offline: false, expandCollections: false);
    }

    private void ExportSelectedInstance()
    {
        if (CurrentSession is null || SelectedInstance is null) return;
        var titles = SelectedInstance.PreviewItems.ToDictionary(p => p.ModId, p => p.Title, StringComparer.OrdinalIgnoreCase);
        var json = ModInstanceService.ExportInstanceJson(SelectedInstance.Profile, CurrentSession.WorkshopAppId, titles);

        var safeName = FileOps.SanitizeFileName(SelectedInstance.Name);
        var dlg = new SaveFileDialog
        {
            FileName = $"{safeName}.modpack.json",
            Filter = "Modpack JSON (*.json)|*.json|All (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        File.WriteAllText(dlg.FileName, json, new UTF8Encoding(false));
        PushToast(ToastKind.Success, Loc.Instance.InstBtnExport, Path.GetFileName(dlg.FileName));
    }

    private async Task ImportInstanceAsync()
    {
        if (CurrentSession is null) return;
        var dlg = new OpenFileDialog { Filter = "Modpack JSON (*.json)|*.json|All (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var spec = ModInstanceService.ImportInstanceJson(File.ReadAllText(dlg.FileName, Encoding.UTF8));
            var created = ModInstanceService.CreateInstance(
                CurrentSession.GameRootDir,
                CurrentSession.WorkshopAppId,
                Mods.Where(m => m.IsEnabled).Select(m => m.ModId),
                spec.Name,
                spec.Notes,
                spec.SourceCollectionId,
                coverUrl: null,
                spec.ModIds,
                setAsActive: false);

            await RefreshWorkspaceAsync();
            var row = Instances.FirstOrDefault(i => i.Id == created.Id);
            if (row is not null)
            {
                SelectedInstance = row;
                await SwitchToInstanceAsync(row, launchAfter: false);
                if (row.MissingWorkshopIds.Count > 0 &&
                    DarkConfirmDialog.Show(
                        Application.Current.MainWindow,
                        Loc.Instance.InstBtnImport,
                        Loc.Instance.T($"实例「{row.Name}」已导入，发现 {row.MissingWorkshopIds.Count} 个本地未安装的工坊 Mod，是否立即下载安装？",
                            $"Imported '{row.Name}'. {row.MissingWorkshopIds.Count} Workshop mod(s) are missing locally. Download now?"),
                        Loc.Instance.T("立即下载", "Download"),
                        Loc.Instance.T("稍后", "Later"),
                        isDanger: false))
                {
                    await InstallBatchAsync(row.MissingWorkshopIds, offline: false, expandCollections: false);
                }
            }
        }
        catch (Exception ex)
        {
            PushToast(ToastKind.Error, Loc.Instance.InstBtnImport, ex.Message);
        }
    }
}