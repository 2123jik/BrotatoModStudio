using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Services;

namespace BrotatoModManager.UI.Views;

public partial class WebBrowserWindow : Window
{
    private readonly IModWorkspaceHost _host;
    private readonly string _initialUrl;
    private string? _detectedModId;
    private string? _detectedThunderstorePkg;
    private string? _manageCollectionId;
    private WorkshopCollectionDetails? _detectedCollection;

    private bool IsSteamWorkshopSession => _host.CurrentSession?.UsesSteamWorkshop == true;

    public WebBrowserWindow(IModWorkspaceHost host, string initialUrl)
    {
        InitializeComponent();
        _host = host;
        _initialUrl = initialUrl;

        WebHost.FallbackSteamAppId = _host.CurrentSession?.WorkshopAppId;
        WebHost.SourceUrlChanged += (_, url) => Dispatcher.Invoke(() => OnUrlChanged(url));
        WebHost.DocumentTitleChanged += (_, title) => Dispatcher.Invoke(() =>
        {
            TxtPageTitle.Text = string.IsNullOrWhiteSpace(title) ? Loc.Instance.DlTabWorkshop : title;
            Title = string.IsNullOrWhiteSpace(title) ? "Web Browser - Workshop Studio" : $"{title} - Workshop Studio";
        });
        WebHost.NavigationStateChanged += (_, nav) => Dispatcher.Invoke(() =>
        {
            BtnBack.IsEnabled = nav.CanGoBack;
            BtnForward.IsEnabled = nav.CanGoForward;
        });
        WebHost.AdBlockStatusChanged += (_, res) => Dispatcher.Invoke(() =>
        {
            TxtStatusBadge.Foreground = (Brush)FindResource(res.HasUBlockExtension ? "SuccessBrush" : "TextMutedBrush");
            TxtStatusBadge.Text = res.StatusLabel;
            TxtStatusBadge.ToolTip = res.Tooltip;
        });
        WebHost.DownloadStatusChanged += (_, st) => Dispatcher.Invoke(() =>
        {
            TxtStatusBadge.Foreground = (Brush)FindResource(st.Level == StatusLevel.Error ? "DangerBrush" : "AccentBrush");
            TxtStatusBadge.Text = st.Text;
        });
        WebHost.DownloadCapturedFile += (_, filePath) => Dispatcher.InvokeAsync(async () =>
        {
            TxtStatusBadge.Text = $"Installing {Path.GetFileName(filePath)}...";
            var (ok, msg) = await _host.InstallBatchAsync(new[] { filePath }, false);
            TxtStatusBadge.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
            TxtStatusBadge.Text = ok ? $"\u2713 {msg}" : $"\u2715 {msg}";
            var dir = Path.GetDirectoryName(filePath);
            try { if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        });

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Loaded += async (_, _) => await WebHost.NavigateAsync(_initialUrl);
    }

    private void OnUrlChanged(string url)
    {
        TxtBottomUrl.Text = url;
        var mManage = Regex.Match(url, @"steamcommunity\.com/sharedfiles/managecollection/\?id=(\d+)", RegexOptions.IgnoreCase);
        _manageCollectionId = mManage.Success ? mManage.Groups[1].Value : null;

        var mItem = Regex.Match(url, @"steamcommunity\.com/sharedfiles/filedetails/\?id=(\d+)", RegexOptions.IgnoreCase);
        _detectedModId = mItem.Success ? mItem.Groups[1].Value : null;

        _detectedThunderstorePkg = ThunderstoreService.TryParsePackageTarget(url, out var tsNs, out var tsName) ? $"{tsNs}/{tsName}" : null;
        _detectedCollection = null;
        UpdateBottomButtons();

        var probeId = _manageCollectionId ?? _detectedModId;
        if (!string.IsNullOrEmpty(probeId) && IsSteamWorkshopSession)
            _ = ProbeCollectionAsync(probeId);
    }

    private async Task ProbeCollectionAsync(string itemId)
    {
        try
        {
            var col = await SteamCollectionService.FetchCollectionAsync(itemId, WorkshopMetaCacheService.UpsertRange);
            if (col is null || (_detectedModId != itemId && _manageCollectionId != itemId)) return;
            _detectedCollection = col;
            UpdateBottomButtons();
        }
        catch { }
    }

    private void UpdateBottomButtons()
    {
        bool canUpload = IsSteamWorkshopSession && _host.InstalledMods.Count > 0 &&
                         (!string.IsNullOrEmpty(_manageCollectionId) || _detectedCollection is not null);
        BtnUploadLocalMods.Visibility = canUpload ? Visibility.Visible : Visibility.Collapsed;

        if (IsSteamWorkshopSession && (_detectedCollection is not null || !string.IsNullOrEmpty(_manageCollectionId)))
        {
            var cid = _detectedCollection?.CollectionId ?? _manageCollectionId!;
            var countPart = _detectedCollection is not null ? $" · {_detectedCollection.ChildModIds.Count}" : "";
            BtnInstallAction.IsEnabled = true;
            BtnInstallAction.Content = $"{Loc.Instance.DlColOpenCollection} ({cid}{countPart})";
            return;
        }

        var detected = _detectedModId ?? _detectedThunderstorePkg;
        BtnInstallAction.IsEnabled = !string.IsNullOrEmpty(detected);
        BtnInstallAction.Content = !string.IsNullOrEmpty(detected)
            ? $"{Loc.Instance.DlInstallPage} ({detected})"
            : Loc.Instance.DlInstallPage;
    }

    private async void InstallAction_Click(object sender, RoutedEventArgs e)
    {
        if (IsSteamWorkshopSession && (_detectedCollection is not null || !string.IsNullOrEmpty(_manageCollectionId)))
        {
            var colId = _detectedCollection?.CollectionId ?? _manageCollectionId!;
            _host.OpenCollectionInManager(colId);
            return;
        }

        var target = _detectedModId ?? _detectedThunderstorePkg;
        if (string.IsNullOrEmpty(target)) return;

        BtnInstallAction.IsEnabled = false;
        try
        {
            TxtStatusBadge.Foreground = (Brush)FindResource("AccentBrush");
            TxtStatusBadge.Text = $"Installing {target}...";
            var (ok, msg) = await _host.InstallBatchAsync(new[] { target }, false);
            TxtStatusBadge.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
            TxtStatusBadge.Text = ok ? $"\u2713 {msg}" : $"\u2715 {msg}";
        }
        finally { UpdateBottomButtons(); }
    }

    private void UploadLocalMods_Click(object sender, RoutedEventArgs e)
    {
        var colId = _detectedCollection?.CollectionId ?? _manageCollectionId;
        if (string.IsNullOrWhiteSpace(colId)) return;

        var dlg = new UploadCollectionWindow(_host, colId, _detectedCollection?.Title) { Owner = this };
        dlg.ShowDialog();
        if (dlg.UploadedAny) WebHost.Reload();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => WebHost.GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => WebHost.GoForward();
    private void Reload_Click(object sender, RoutedEventArgs e) => WebHost.Reload();
    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(WebHost.CurrentUrl))
            try { Process.Start(new ProcessStartInfo { FileName = WebHost.CurrentUrl, UseShellExecute = true }); } catch { }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var mw = Application.Current?.MainWindow;
        if (mw is { IsLoaded: true, IsVisible: true, WindowState: not WindowState.Minimized } && mw != this)
            mw.Activate();

        WebHost.Dispose();
    }
}