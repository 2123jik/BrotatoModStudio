using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using BrotatoModManager.UI.Services;
using BrotatoModManager.UI.ViewModels;

namespace BrotatoModManager.UI.Views;

public partial class DownloadModWindow : Window
{
    private readonly IModWorkspaceHost _host;
    private readonly DownloadCenterViewModel _vm;
    private readonly string _initialUrl;

    private string? _detectedModId;
    private string? _detectedThunderstorePkg;
    private string? _manageCollectionId;
    private WorkshopCollectionDetails? _detectedCollection;

        private bool _browserInitialized;

    public DownloadModWindow(IModWorkspaceHost host, string initialUrl, string? initialCollectionId = null)
    {
        InitializeComponent();
        _host = host;
        _initialUrl = initialUrl;
        _vm = new DownloadCenterViewModel(host);
        DataContext = _vm;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DownloadCenterViewModel.InstallCheckedButtonText)
                or nameof(DownloadCenterViewModel.CheckedCollectionCount)
                or nameof(DownloadCenterViewModel.LoadedCollectionUrl))
            {
                UpdateBottomActionState();
            }
            else if (e.PropertyName == nameof(DownloadCenterViewModel.StatusBadgeText))
            {
                TxtStatusBadge.Foreground = (Brush)FindResource(
                    _vm.StatusIsError ? "DangerBrush" : (_vm.StatusIsPositive ? "SuccessBrush" : "AccentBrush"));
            }
        };

        var layout = LayoutState.Load();
        Width = Math.Clamp(layout.DownloadWinWidth, 860, 3840);
        Height = Math.Clamp(layout.DownloadWinHeight, 540, 2160);

        WireWebHostEvents();
        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);

        if (!string.IsNullOrWhiteSpace(initialCollectionId) && _vm.IsSteamWorkshopSession)
        {
            TabCollection.IsChecked = true;
            _vm.CollectionQuery = initialCollectionId;
            Loaded += async (_, _) =>
            {
                UpdateBottomActionState();
                await _vm.LoadCollectionByIdAsync(initialCollectionId);
            };
        }
        else
        {
            Loaded += async (_, _) =>
            {
                _browserInitialized = true;
                await WebHost.NavigateAsync(_initialUrl);
            };
        }
    }

    public void NavigateWorkshop(string url)
    {
        TabWorkshop.IsChecked = true;
        _ = WebHost.NavigateAsync(url);
    }

    public void SyncInstalledState() => _vm.SyncInstalledBadges();

    public void OpenCollection(string collectionId)
    {
        if (!_vm.IsSteamWorkshopSession) return;
        TabCollection.IsChecked = true;
        _vm.CollectionQuery = collectionId;
        _ = _vm.LoadCollectionByIdAsync(collectionId);
    }

    private void WireWebHostEvents()
    {
        WebHost.FallbackSteamAppId = _host.CurrentSession?.WorkshopAppId;
        WebHost.SourceUrlChanged += (_, url) => Dispatcher.Invoke(() => OnBrowserUrlChanged(url));
        WebHost.DocumentTitleChanged += (_, title) => Dispatcher.Invoke(() =>
        {
            TxtPageTitle.Text = string.IsNullOrWhiteSpace(title) ? Loc.Instance.DlTabWorkshop : title;
        });
        WebHost.NavigationStateChanged += (_, nav) => Dispatcher.Invoke(() =>
        {
            BtnBack.IsEnabled = nav.CanGoBack;
            BtnForward.IsEnabled = nav.CanGoForward;
        });
        WebHost.AdBlockStatusChanged += (_, res) => Dispatcher.Invoke(() =>
        {
            TxtStatusBadge.Foreground = (Brush)FindResource(res.HasUBlockExtension ? "SuccessBrush" : "TextMutedBrush");
            _vm.StatusBadgeText = res.StatusLabel;
            TxtStatusBadge.ToolTip = res.Tooltip;
        });
        WebHost.DownloadStatusChanged += (_, st) => Dispatcher.Invoke(() =>
        {
            _vm.SetStatus(st.Text, false, st.Level == StatusLevel.Error);
        });
        WebHost.DownloadCapturedFile += (_, filePath) => Dispatcher.InvokeAsync(async () =>
        {
            _vm.SetStatus($"Installing {Path.GetFileName(filePath)}...", false, false);
            var (ok, msg) = await _host.InstallBatchAsync(new[] { filePath }, false);
            _vm.SetStatus(ok ? $"\u2713 {msg}" : $"\u2715 {msg}", ok, !ok);
            var dir = Path.GetDirectoryName(filePath);
            try { if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        });
    }

    private void OnBrowserUrlChanged(string url)
    {
        var mManage = Regex.Match(url, @"steamcommunity\.com/sharedfiles/managecollection/\?id=(\d+)", RegexOptions.IgnoreCase);
        _manageCollectionId = mManage.Success ? mManage.Groups[1].Value : null;

        var mItem = Regex.Match(url, @"steamcommunity\.com/sharedfiles/filedetails/\?id=(\d+)", RegexOptions.IgnoreCase);
        _detectedModId = mItem.Success ? mItem.Groups[1].Value : null;

        _detectedThunderstorePkg = ThunderstoreService.TryParsePackageTarget(url, out var tsNs, out var tsName) ? $"{tsNs}/{tsName}" : null;
        _detectedCollection = null;
        UpdateBottomActionState();

        var probeId = _manageCollectionId ?? _detectedModId;
        if (!string.IsNullOrEmpty(probeId) && _vm.IsSteamWorkshopSession)
            _ = ProbeCollectionAsync(probeId);
    }

    private async Task ProbeCollectionAsync(string itemId)
    {
        try
        {
            var col = await SteamCollectionService.FetchCollectionAsync(itemId, WorkshopMetaCacheService.UpsertRange);
            if (col is null || (_detectedModId != itemId && _manageCollectionId != itemId)) return;
            _detectedCollection = col;
            UpdateBottomActionState();
        }
        catch { }
    }

    private void UpdateBottomActionState()
    {
        if (TabWorkshop is null || BtnConfirmInstall is null) return;

        if (TabWorkshop.IsChecked == true)
        {
            TxtBottomUrl.Text = WebHost.CurrentUrl;
            bool canUpload = _vm.IsSteamWorkshopSession && _host.InstalledMods.Count > 0 &&
                             (!string.IsNullOrEmpty(_manageCollectionId) || _detectedCollection is not null);
            BtnUploadLocalMods.Visibility = canUpload ? Visibility.Visible : Visibility.Collapsed;

            if (_vm.IsSteamWorkshopSession && (_detectedCollection is not null || !string.IsNullOrEmpty(_manageCollectionId)))
            {
                var cid = _detectedCollection?.CollectionId ?? _manageCollectionId!;
                var countPart = _detectedCollection is not null ? $" · {_detectedCollection.ChildModIds.Count}" : "";
                BtnConfirmInstall.IsEnabled = true;
                BtnConfirmInstall.Content = $"{Loc.Instance.DlColOpenCollection} ({cid}{countPart})";
                return;
            }

            var detected = _detectedModId ?? _detectedThunderstorePkg;
            BtnConfirmInstall.IsEnabled = !string.IsNullOrEmpty(detected);
            BtnConfirmInstall.Content = !string.IsNullOrEmpty(detected)
                ? $"{Loc.Instance.DlInstallPage} ({detected})"
                : Loc.Instance.DlInstallPage;
        }
        else if (TabCollection.IsChecked == true)
        {
            BtnUploadLocalMods.Visibility = Visibility.Collapsed;
            BtnConfirmInstall.IsEnabled = _vm.CheckedCollectionCount > 0;
            BtnConfirmInstall.Content = _vm.InstallCheckedButtonText;
            TxtBottomUrl.Text = _vm.LoadedCollectionUrl;
        }
        else
        {
            BtnUploadLocalMods.Visibility = Visibility.Collapsed;
            BtnConfirmInstall.IsEnabled = true;
            BtnConfirmInstall.Content = Loc.Instance.DlInstallSelected;
            TxtBottomUrl.Text = "";
        }
    }

    private void SourceTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateBottomActionState();
        if (TabCollection.IsChecked == true) _vm.EnsureCollectionsInitialized();
        else if (TabWorkshop.IsChecked == true && !_browserInitialized) { _browserInitialized = true; _ = WebHost.NavigateAsync(_initialUrl); }
    }

    private void CollectionQueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _vm.ExecuteLoadOrSearchCollection(); e.Handled = true; }
    }

    private void OpenInNewBrowserWindow(string url)
    {
        var win = new WebBrowserWindow(_host, url) { Owner = this };
        win.Show();
    }

    private void OpenCurrentCollectionInNewBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.LoadedCollection is null) return;
        var url = string.Format(AppConstants.WorkshopItemUrlFormat, _vm.LoadedCollection.CollectionId, UiSettings.Load().SteamLanguageParam);
        OpenInNewBrowserWindow(url);
    }

    private void BtnColActions_Click(object sender, RoutedEventArgs e)
    {
        if (BtnColActions.ContextMenu is not { } menu) return;
        menu.Items.Clear();

        menu.Items.Add(MakeMenuItem($"{Loc.Instance.DlBtnMyCollections} ({Loc.Instance.DlBtnSteamLogin})", () =>
        {
            var url = _vm.SteamAppIdOrNull is { } appId
                ? $"https://steamcommunity.com/my/myworkshopfiles/?section=collections&appid={appId}"
                : "https://steamcommunity.com/my/myworkshopfiles/?section=collections";
            OpenInNewBrowserWindow(url);
        }));

        menu.Items.Add(MakeMenuItem(Loc.Instance.DlBtnCreateCollection, () =>
        {
            var url = _vm.SteamAppIdOrNull is { } appId
                ? $"https://steamcommunity.com/sharedfiles/editcollection/?appid={appId}"
                : "https://steamcommunity.com/sharedfiles/editcollection/";
            OpenInNewBrowserWindow(url);
        }));

        if (_vm.LoadedCollection is { } col)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenuItem(Loc.Instance.DlColOpenPage, () => OpenCurrentCollectionInNewBrowser_Click(sender, e)));
            if (_host.InstalledMods.Count > 0)
            {
                menu.Items.Add(MakeMenuItem(Loc.Instance.DlBtnUploadLocal, () =>
                {
                    var dlg = new UploadCollectionWindow(_host, col.CollectionId, col.Title) { Owner = this };
                    dlg.ShowDialog();
                    if (dlg.UploadedAny) _ = _vm.LoadCollectionByIdAsync(col.CollectionId);
                }));
            }
        }

        menu.PlacementTarget = BtnColActions;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void CollectionListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var lbi = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (lbi is not null) { CollectionListBox.SelectedItem = lbi.DataContext; lbi.Focus(); }
    }

    private void CollectionListBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (CollectionListBox.SelectedItem is not CollectionSummaryRow row || CollectionListBox.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();

        bool en = Loc.Instance.IsEnglish;
        var url = string.Format(AppConstants.WorkshopItemUrlFormat, row.CollectionId, UiSettings.Load().SteamLanguageParam);
        menu.Items.Add(MakeMenuItem(en ? "Open in Built-in Browser Window" : "在新内置浏览器窗口打开", () => OpenInNewBrowserWindow(url)));
        menu.Items.Add(MakeMenuItem(en ? "Open in System Browser" : "在系统浏览器打开", () => OpenExternal(url)));
        if (_host.InstalledMods.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenuItem(Loc.Instance.DlBtnUploadLocal, () =>
            {
                var dlg = new UploadCollectionWindow(_host, row.CollectionId, row.Title) { Owner = this };
                dlg.ShowDialog();
                if (dlg.UploadedAny) _ = _vm.LoadCollectionByIdAsync(row.CollectionId);
            }));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem(en ? "Copy Collection ID" : "复制合集 ID", () => CopyText(row.CollectionId)));
        menu.Items.Add(MakeMenuItem(en ? "Copy Collection URL" : "复制合集链接", () => CopyText(url)));
    }

    private void CollectionItemsListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var lbi = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (lbi is not null) { CollectionItemsListBox.SelectedItem = lbi.DataContext; lbi.Focus(); }
    }

    private void CollectionItemsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (FindAncestor<CheckBox>(src) is not null || FindAncestor<ScrollBar>(src) is not null) return;
        if (CollectionItemsListBox.SelectedItem is CollectionModRow row)
            _ = ShowCollectionModDetailsAsync(row);
    }

    private void CollectionItemsListBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (CollectionItemsListBox.SelectedItem is not CollectionModRow row || CollectionItemsListBox.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();

        bool en = Loc.Instance.IsEnglish;
        var url = string.Format(AppConstants.WorkshopItemUrlFormat, row.ModId, UiSettings.Load().SteamLanguageParam);
        menu.Items.Add(MakeMenuItem(en ? "View Details" : "查看详情", () => _ = ShowCollectionModDetailsAsync(row)));
        menu.Items.Add(MakeMenuItem(en ? "Open in Built-in Browser Window" : "在新内置浏览器窗口打开", () => OpenInNewBrowserWindow(url)));
        menu.Items.Add(MakeMenuItem(en ? "Open in System Browser" : "在系统浏览器打开", () => OpenExternal(url)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem(en ? "Install This Mod Only" : "仅安装此 Mod", () => _ = _vm.InstallSingleCollectionModAsync(row)));
        menu.Items.Add(MakeMenuItem(row.IsChecked ? (en ? "Uncheck" : "取消勾选") : (en ? "Check" : "勾选"), () => row.IsChecked = !row.IsChecked));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem(en ? "Copy Mod ID" : "复制 Mod ID", () => CopyText(row.ModId)));
        menu.Items.Add(MakeMenuItem(en ? "Copy Name" : "复制名称", () => CopyText(row.Title)));
    }

    private async Task ShowCollectionModDetailsAsync(CollectionModRow row)
    {
        var url = string.Format(AppConstants.WorkshopItemUrlFormat, row.ModId, UiSettings.Load().SteamLanguageParam);
        var local = _host.InstalledMods.FirstOrDefault(m => m.ModId.Equals(row.ModId, StringComparison.OrdinalIgnoreCase));
        if (local is not null)
        {
            var win = new ModDetailsWindow(
                ModDetailModel.FromInstalled(local),
                onOpenHomepage: () => OpenInNewBrowserWindow(url),
                onOpenLocation: () => _host.OpenModFolder(local.Info.WsDir),
                onNotify: (kind, msg) => _host.Notify(kind, local.Title, msg))
            { Owner = this };
            win.ShowDialog();
            return;
        }

        var metaMap = WorkshopMetaCacheService.GetSnapshot();
        metaMap.TryGetValue(row.ModId, out var meta);
        if (meta is null)
        {
            try { meta = await WorkshopApiExtensions.FetchRichSingleAsync(row.ModId); }
            catch { }
        }

        var thumb = row.Thumbnail;
        if (thumb is null && !string.IsNullOrWhiteSpace(meta?.PreviewUrl))
        {
            try { thumb = await ThumbnailCacheService.GetOrDownloadAsync(row.ModId, meta!.PreviewUrl); }
            catch { }
        }

        var model = ModDetailModel.FromRemoteWorkshop(row.ModId, row.Title, row.FileSize, thumb, meta, url);
        var detailsWin = new ModDetailsWindow(
            model,
            onOpenHomepage: () => OpenInNewBrowserWindow(url),
            onOpenLocation: null,
            onNotify: (kind, msg) => _host.Notify(kind, model.Title, msg))
        { Owner = this };
        detailsWin.ShowDialog();
    }

    private async void ConfirmInstall_Click(object sender, RoutedEventArgs e)
    {
        BtnConfirmInstall.IsEnabled = false;
        try
        {
            if (TabWorkshop.IsChecked == true && _vm.IsSteamWorkshopSession && (_detectedCollection is not null || !string.IsNullOrEmpty(_manageCollectionId)))
            {
                OpenCollection(_detectedCollection?.CollectionId ?? _manageCollectionId!);
                return;
            }

            var target = _detectedModId ?? _detectedThunderstorePkg;
            if (TabWorkshop.IsChecked == true && !string.IsNullOrEmpty(target))
            {
                _vm.SetStatus($"Installing {target}...", false, false);
                var (ok, msg) = await _host.InstallBatchAsync(new[] { target }, false);
                _vm.SetStatus(ok ? $"\u2713 {msg}" : $"\u2715 {msg}", ok, !ok);
            }
            else if (TabCollection.IsChecked == true)
            {
                await _vm.InstallCheckedCollectionModsAsync();
            }
            else if (TabBatch.IsChecked == true)
            {
                await _vm.InstallBatchInputAsync();
            }
            else if (TabCache.IsChecked == true)
            {
                await _vm.InstallCachedModsAsync();
            }
        }
        finally { UpdateBottomActionState(); }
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
    private void OpenExternal_Click(object sender, RoutedEventArgs e) => OpenExternal(WebHost.CurrentUrl);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void CopyText(string text)
    {
        try { Clipboard.SetText(text); _vm.SetStatus(Loc.Instance.T($"已复制: {text}", $"Copied: {text}"), false, false); }
        catch { }
    }

    private static void OpenExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }

    private static MenuItem MakeMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

        private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _vm.Dispose();
        var layout = LayoutState.Load();
        if (WindowState == WindowState.Normal) { layout.DownloadWinWidth = Width; layout.DownloadWinHeight = Height; }
        layout.Save();

        var mw = Application.Current?.MainWindow;
        if (mw is { IsLoaded: true, IsVisible: true, WindowState: not WindowState.Minimized } && mw != this)
            mw.Activate();

        WebHost.Dispose();
    }
}