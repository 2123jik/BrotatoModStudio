using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using BrotatoModManager.UI.Services;

namespace BrotatoModManager.UI.Views;

public partial class UploadCollectionWindow : Window
{
    private readonly IModWorkspaceHost _host;
    private readonly string _collectionId;
    private readonly ObservableCollection<UploadModRow> _items = new();
    private CancellationTokenSource? _cts;

    public bool UploadedAny { get; private set; }

    public UploadCollectionWindow(IModWorkspaceHost host, string collectionId, string? collectionTitle)
    {
        InitializeComponent();
        _host = host;
        _collectionId = collectionId;

        bool en = Loc.Instance.IsEnglish;
        Title = en ? "Upload Local Mods to Steam Collection" : "上传本地工坊 Mod 到 Steam 合集";
        TxtHeading.Text = Title;
        TxtTargetCol.Text = string.IsNullOrWhiteSpace(collectionTitle)
            ? $"Collection ID: {collectionId}"
            : $"{collectionTitle} (ID: {collectionId})";
        BtnSelectEnabled.Content = en ? "Enabled Only" : "仅选已启用";
        BtnUpload.Content = en ? "Upload" : "开始上传";
        BtnUpload.IsEnabled = false;
        TxtFilterSummary.Text = en ? "Verifying local Workshop IDs..." : "正在校验本地工坊条目...";
        ModsListBox.ItemsSource = _items;

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Loaded += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        var allLocal = _host.InstalledMods;
        var numericMods = allLocal.Where(m => m.ModId.All(char.IsDigit) && m.ModId.Length >= 5).ToList();
        var verifiedMap = await WorkshopApiExtensions.FetchRichBatchAsync(numericMods.Select(m => m.ModId));
        var colDetails = await SteamCollectionService.FetchCollectionAsync(_collectionId, WorkshopMetaCacheService.UpsertRange);
        var existingSet = colDetails?.ChildModIds.ToHashSet(StringComparer.OrdinalIgnoreCase)
                          ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int skippedLocal = allLocal.Count - verifiedMap.Count;
        foreach (var mod in numericMods)
        {
            if (!verifiedMap.ContainsKey(mod.ModId)) continue;
            bool inCol = existingSet.Contains(mod.ModId);
            _items.Add(new UploadModRow
            {
                ModId = mod.ModId,
                Title = mod.Title,
                IsEnabled = mod.IsEnabled,
                AlreadyInCollection = inCol,
                IsChecked = mod.IsEnabled && !inCol
            });
        }

        TxtFilterSummary.Text = skippedLocal > 0
            ? Loc.Instance.T($"可上传 {_items.Count} 个工坊 Mod（已跳过 {skippedLocal} 个纯本地文件）", $"{_items.Count} Workshop mods ({skippedLocal} local-only skipped)")
            : Loc.Instance.T($"可上传 {_items.Count} 个工坊 Mod", $"{_items.Count} Workshop mods ready");
        BtnUpload.IsEnabled = _items.Any(x => x.IsChecked);

        await EnsureSessionStatusAsync(forceReload: false);
    }

    private async Task<string> EnsureSessionStatusAsync(bool forceReload)
    {
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await RpcWebHost.EnsureInitializedOnSteamAsync(
            $"https://steamcommunity.com/sharedfiles/managecollection/?id={_collectionId}",
            timeoutCts.Token,
            forceNavigate: forceReload);

        var auth = await RpcWebHost.ReadSteamAuthStateAsync();
        if (!auth.IsLoggedIn)
        {
            LoginBanner.Visibility = Visibility.Visible;
            TxtLoginMsg.Text = Loc.Instance.T(
                "尚未检测到 Steam 登录态，请先点击右侧登录你的 Steam 账号后再上传。",
                "Not logged into Steam. Click Steam Login first.");
            return "";
        }

        LoginBanner.Visibility = Visibility.Collapsed;
        return auth.SessionId;
    }

    private async void StartUpload_Click(object sender, RoutedEventArgs e)
    {
        var toUpload = _items.Where(x => x.IsChecked).ToList();
        if (toUpload.Count == 0) return;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        BtnUpload.IsEnabled = false;
        try
        {
            var sid = await EnsureSessionStatusAsync(forceReload: false);
            if (string.IsNullOrEmpty(sid)) return;

            int ok = 0, fail = 0;
            string lastErr = "";
            for (int i = 0; i < toUpload.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = toUpload[i];
                TxtProgress.Text = Loc.Instance.T(
                    $"正在上传 ({i + 1}/{toUpload.Count}): {item.Title}",
                    $"Uploading ({i + 1}/{toUpload.Count}): {item.Title}");

                var (added, err) = await RpcWebHost.PostSteamAddChildAsync(_collectionId, sid, item.ModId, ct);
                if (added)
                {
                    item.AlreadyInCollection = true;
                    item.IsChecked = false;
                    ok++;
                    UploadedAny = true;
                }
                else
                {
                    lastErr = err;
                    fail++;
                    if (err.Contains("denied", StringComparison.OrdinalIgnoreCase)) break;
                }

                await Task.Delay(220, ct);
            }

            SteamCollectionService.InvalidateCache(_collectionId);
            TxtProgress.Text = fail == 0
                ? Loc.Instance.T($"上传完成！已同步 {ok} 个 Mod。", $"Done! Added {ok} mod(s).")
                : Loc.Instance.T($"完成：成功 {ok} 个，失败 {fail} 个 ({lastErr})", $"Done: {ok} OK, {fail} failed ({lastErr})");
        }
        catch (OperationCanceledException)
        {
            TxtProgress.Text = Loc.Instance.T("已取消上传", "Upload canceled");
        }
        finally
        {
            BtnUpload.IsEnabled = _items.Any(x => x.IsChecked);
        }
    }

        private async void GoLogin_Click(object sender, RoutedEventArgs e)
    {
        var url = $"https://steamcommunity.com/login/home/?goto=sharedfiles%2Fmanagecollection%2F%3Fid%3D{_collectionId}";
        var browser = new WebBrowserWindow(_host, url) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        browser.ShowDialog();
        await EnsureSessionStatusAsync(forceReload: true);
    }

    private void SelectEnabled_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsChecked = item.IsEnabled && !item.AlreadyInCollection;
        BtnUpload.IsEnabled = _items.Any(x => x.IsChecked);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsChecked = !item.AlreadyInCollection;
        BtnUpload.IsEnabled = _items.Any(x => x.IsChecked);
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsChecked = false;
        BtnUpload.IsEnabled = false;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        RpcWebHost.Dispose();
    }
}