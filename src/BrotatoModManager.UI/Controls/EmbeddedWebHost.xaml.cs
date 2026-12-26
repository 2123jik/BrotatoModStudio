using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BrotatoModManager.UI.Controls;

public sealed record SteamWebAuthState(bool IsLoggedIn, string SessionId, string SteamId);

public partial class EmbeddedWebHost : UserControl, IDisposable
{
    private static readonly string[] InterceptedExts = { ".zip", ".pak", ".tmod", ".dll", ".pck" };

    private readonly HashSet<CoreWebView2DownloadOperation> _activeDownloads = new();
    private readonly Dictionary<string, TaskCompletionSource<string>> _webRequests = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _reqLock = new();

    private WebView2? _webView;
    private Task? _initTask;
    private TaskCompletionSource<bool>? _pendingNavTcs;
    private bool _disposed;

    public string CurrentUrl { get; private set; } = "";
    public string? FallbackSteamAppId { get; set; }
    public bool CanGoBack => _webView?.CanGoBack == true;
    public bool CanGoForward => _webView?.CanGoForward == true;

    public event EventHandler<string>? SourceUrlChanged;
    public event EventHandler<string>? DocumentTitleChanged;
    public event EventHandler<(bool CanGoBack, bool CanGoForward)>? NavigationStateChanged;
    public event EventHandler<AdBlockInitResult>? AdBlockStatusChanged;
    public event EventHandler<(StatusLevel Level, string Text)>? DownloadStatusChanged;
    public event EventHandler<string>? DownloadCapturedFile;

    public EmbeddedWebHost() => InitializeComponent();

    public Task NavigateAsync(string url)
    {
        CurrentUrl = url;
        RateLimitFallback.Visibility = Visibility.Collapsed;
        WebLoadingBar.Visibility = Visibility.Visible;
        SourceUrlChanged?.Invoke(this, url);

        if (_webView?.CoreWebView2 is not null)
        {
            _webView.Visibility = Visibility.Visible;
            _webView.CoreWebView2.Navigate(url);
            return Task.CompletedTask;
        }

        _initTask ??= InitializeAndNavigateAsync(url);
        return _initTask;
    }

    public void GoBack() { if (_webView?.CanGoBack == true) _webView.GoBack(); }
    public void GoForward() { if (_webView?.CanGoForward == true) _webView.GoForward(); }
    public void Reload()
    {
        if (_webView?.CoreWebView2 is not null) SyncSteamLanguageCookie(_webView.CoreWebView2);
        _webView?.Reload();
    }

    public void SyncLanguageCookie()
    {
        if (_webView?.CoreWebView2 is not null) SyncSteamLanguageCookie(_webView.CoreWebView2);
    }

    private static void SyncSteamLanguageCookie(CoreWebView2 cw)
    {
        try
        {
            var cookie = cw.CookieManager.CreateCookie(
                "Steam_Language",
                UiSettings.Load().SteamLanguageParam,
                "steamcommunity.com",
                "/");
            cookie.IsSecure = true;
            cw.CookieManager.AddOrUpdateCookie(cookie);
        }
        catch { }
    }

    public async Task<bool> EnsureInitializedOnSteamAsync(string targetUrl, CancellationToken ct, bool forceNavigate = false)
    {
        if (_initTask is null)
            await NavigateAsync(targetUrl);
        else
            await _initTask;

        if (_webView?.CoreWebView2 is null || _disposed) return false;
        var src = _webView.CoreWebView2.Source ?? "";
        if (!forceNavigate && src.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase)) return true;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _pendingNavTcs, tcs)?.TrySetCanceled();
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

        _webView.CoreWebView2.Navigate(targetUrl);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var tReg = timeout.Token.Register(() => tcs.TrySetResult(false));
        return await tcs.Task;
    }

        public async Task<SteamWebAuthState> ReadSteamAuthStateAsync()
    {
        if (_webView?.CoreWebView2 is null || _disposed) return new SteamWebAuthState(false, "", "");
        try
        {
            var src = _webView.CoreWebView2.Source ?? "";
            if (!src.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase))
                return new SteamWebAuthState(false, "", "");

            var raw = await _webView.CoreWebView2.ExecuteScriptAsync("""
                (() => {
                    const sid = window.g_sessionID ? String(window.g_sessionID) : '';
                    const steamId = (typeof window.g_steamID === 'string' && /^\d{15,20}$/.test(window.g_steamID))
                        ? window.g_steamID
                        : '';
                    return JSON.stringify({ sid, steamId });
                })()
                """);

            var inner = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(inner)) return new SteamWebAuthState(false, "", "");
            var obj = JsonNode.Parse(inner)?.AsObject();
            var sid = obj?["sid"]?.ToString() ?? "";
            var steamId = obj?["steamId"]?.ToString() ?? "";
            bool loggedIn = !string.IsNullOrEmpty(sid) && !string.IsNullOrEmpty(steamId);
            return new SteamWebAuthState(loggedIn, sid, steamId);
        }
        catch { return new SteamWebAuthState(false, "", ""); }
    }


    public async Task<(bool Ok, string Error)> PostSteamAddChildAsync(string collectionId, string sessionId, string childId, CancellationToken ct)
    {
        if (_webView?.CoreWebView2 is null || _disposed) return (false, "WebView2 unavailable");

        var reqId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_reqLock) _webRequests[reqId] = tcs;

        using var reg = ct.Register(() =>
        {
            lock (_reqLock) _webRequests.Remove(reqId);
            tcs.TrySetCanceled(ct);
        });

        var js = $$"""
            (async () => {
                try {
                    const fd = new URLSearchParams();
                    fd.append('id', {{JsonSerializer.Serialize(collectionId)}});
                    fd.append('sessionid', {{JsonSerializer.Serialize(sessionId)}});
                    fd.append('childid', {{JsonSerializer.Serialize(childId)}});
                    const r = await fetch('https://steamcommunity.com/sharedfiles/addchild', {
                        method: 'POST',
                        credentials: 'include',
                        headers: { 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' },
                        body: fd.toString()
                    });
                    const txt = await r.text();
                    window.chrome.webview.postMessage(JSON.stringify({
                        reqId: {{JsonSerializer.Serialize(reqId)}},
                        ok: r.ok,
                        status: r.status,
                        body: txt.slice(0, 400)
                    }));
                } catch (e) {
                    window.chrome.webview.postMessage(JSON.stringify({
                        reqId: {{JsonSerializer.Serialize(reqId)}},
                        ok: false,
                        status: 0,
                        body: String(e)
                    }));
                }
            })();
            """;

        await _webView.CoreWebView2.ExecuteScriptAsync(js);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var tReg = timeout.Token.Register(() =>
        {
            lock (_reqLock) _webRequests.Remove(reqId);
            tcs.TrySetResult("{\"ok\":false,\"status\":0,\"body\":\"timeout\"}");
        });

        var raw = await tcs.Task;
        var obj = JsonNode.Parse(raw)?.AsObject();
        bool httpOk = obj?["ok"]?.GetValue<bool>() == true;
        int status = obj?["status"]?.GetValue<int>() ?? 0;
        var body = obj?["body"]?.ToString() ?? "";

        if (!httpOk || status >= 400) return (false, $"HTTP {status}");
        if (body.Contains("\"success\":false", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("There was a problem", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("Access Denied", StringComparison.OrdinalIgnoreCase))
            return (false, "Steam denied (not collection owner or invalid item)");

        return (true, "");
    }

    private async Task InitializeAndNavigateAsync(string initialUrl)
    {
        try
        {
            Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "FF0D1017");
            var wv = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 13, 16, 23),
                Visibility = Visibility.Hidden
            };
            WebHostContainer.Children.Clear();
            WebHostContainer.Children.Add(wv);
            _webView = wv;

            var env = await SharedWebViewEnvironment.GetAsync();
            if (_disposed || _webView != wv) { wv.Dispose(); return; }
            await wv.EnsureCoreWebView2Async(env);
            if (_disposed || _webView != wv) { wv.Dispose(); return; }

            wv.CoreWebView2.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
            wv.CoreWebView2.Settings.AreDevToolsEnabled = false;
            wv.CoreWebView2.Settings.IsStatusBarEnabled = false;
            wv.CoreWebView2.Settings.IsPasswordAutosaveEnabled = true;
            wv.CoreWebView2.Settings.IsGeneralAutofillEnabled = true;
            wv.CoreWebView2.DownloadStarting += CoreWebView2_DownloadStarting;
            wv.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
            SyncSteamLanguageCookie(wv.CoreWebView2);

            var uiSet = UiSettings.Load();
            var steamCssJson = uiSet.HideSteamWebHeader
                ? JsonSerializer.Serialize(uiSet.SteamWebInjectedCss)
                : "null";

            await wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync($$"""
                (() => {
                    const h = location.hostname.toLowerCase();
                    if (!h.includes('steamcommunity.com') && !h.includes('nexusmods.com') && !h.includes('thunderstore.io')) return;
                    const apply = () => {
                        if (document.documentElement) {
                            document.documentElement.style.backgroundColor = '#0d1017';
                            document.documentElement.style.colorScheme = 'dark';
                        }
                        const steamCss = {{steamCssJson}};
                        if (steamCss && h.includes('steamcommunity.com') && document.head) {
                            let s = document.getElementById('ws-studio-clean');
                            if (!s) {
                                s = document.createElement('style');
                                s.id = 'ws-studio-clean';
                                document.head.appendChild(s);
                            }
                            s.textContent = steamCss;
                        }
                    };
                    apply();
                    document.addEventListener('DOMContentLoaded', apply);
                })();
                """);

            var adBlock = await WebAdBlockService.AttachFastAsync(wv.CoreWebView2);
            AdBlockStatusChanged?.Invoke(this, adBlock);

            bool revealed = false;
            bool showingError = false;
            void RevealNow()
            {
                if (revealed || showingError || _disposed) return;
                revealed = true;
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && _webView == wv && wv.Visibility != Visibility.Visible)
                        wv.Visibility = Visibility.Visible;
                });
            }

            wv.CoreWebView2.NavigationStarting += (_, _) =>
            {
                showingError = false;
                WebLoadingBar.Visibility = Visibility.Visible;
                RateLimitFallback.Visibility = Visibility.Collapsed;
            };

            wv.CoreWebView2.SourceChanged += (_, _) =>
            {
                if (_disposed || _webView?.CoreWebView2 is null) return;
                CurrentUrl = _webView.CoreWebView2.Source;
                SourceUrlChanged?.Invoke(this, CurrentUrl);
                NavigationStateChanged?.Invoke(this, (_webView.CanGoBack, _webView.CanGoForward));
            };

            wv.CoreWebView2.DOMContentLoaded += (_, _) => RevealNow();

            wv.CoreWebView2.NavigationCompleted += async (_, args) =>
            {
                WebLoadingBar.Visibility = Visibility.Collapsed;
                Interlocked.Exchange(ref _pendingNavTcs, null)?.TrySetResult(args.IsSuccess);
                if (_disposed || _webView?.CoreWebView2 is null) return;

                var title = _webView.CoreWebView2.DocumentTitle ?? "";
                DocumentTitleChanged?.Invoke(this, title);

                if (!args.IsSuccess && args.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted) return;

                bool isErrorPage = !args.IsSuccess ||
                    title.Contains("错误", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("Error", StringComparison.OrdinalIgnoreCase);

                if (isErrorPage && CurrentUrl.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase))
                {
                    showingError = true;
                    await ShowRateLimitFallbackAsync();
                    return;
                }

                RevealNow();
            };

            wv.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (!string.IsNullOrWhiteSpace(args.Uri) && !WebAdBlockService.IsBlockedUrl(args.Uri))
                    wv.CoreWebView2.Navigate(args.Uri);
            };

            var target = string.IsNullOrWhiteSpace(CurrentUrl) ? initialUrl : CurrentUrl;
            wv.CoreWebView2.Navigate(target);
            _ = Task.Delay(1800).ContinueWith(_ => RevealNow());

            if (!adBlock.HasUBlockExtension)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400);
                    if (_disposed) return;
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        if (_disposed || _webView != wv || wv.CoreWebView2 is null) return;
                        var installed = await WebAdBlockService.TryInstallUBlockInBackgroundAsync(wv.CoreWebView2);
                        if (installed is not null)
                            AdBlockStatusChanged?.Invoke(this, installed);
                    });
                });
            }
        }
                catch (Exception ex)
        {
            _initTask = null;
            WebLoadingBar.Visibility = Visibility.Collapsed;
            DownloadStatusChanged?.Invoke(this, (StatusLevel.Error, $"WebView2 Error: {ex.Message}"));
        }
    }

    private void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            var raw = args.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(raw)) return;
            var reqId = JsonNode.Parse(raw)?["reqId"]?.ToString();
            if (string.IsNullOrEmpty(reqId)) return;

            TaskCompletionSource<string>? tcs;
            lock (_reqLock)
            {
                _webRequests.TryGetValue(reqId, out tcs);
                _webRequests.Remove(reqId);
            }
            tcs?.TrySetResult(raw);
        }
        catch { }
    }

    private void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        var ext = Path.GetExtension(args.ResultFilePath);
        if (!InterceptedExts.Contains(ext, StringComparer.OrdinalIgnoreCase)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"ws_webdl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var destFile = Path.Combine(tempDir, Path.GetFileName(args.ResultFilePath));

        args.ResultFilePath = destFile;
        args.Handled = true;

        var op = args.DownloadOperation;
        _activeDownloads.Add(op);
        DownloadStatusChanged?.Invoke(this, (StatusLevel.Info, $"Downloading {Path.GetFileName(destFile)}..."));

        op.BytesReceivedChanged += (_, _) =>
            DownloadStatusChanged?.Invoke(this, (StatusLevel.Info, $"Downloading {op.BytesReceived / 1024.0:F0} KB..."));

        op.StateChanged += (_, _) =>
        {
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                _activeDownloads.Remove(op);
                DownloadCapturedFile?.Invoke(this, destFile);
            }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                _activeDownloads.Remove(op);
                DownloadStatusChanged?.Invoke(this, (StatusLevel.Error, $"Download interrupted ({op.InterruptReason})"));
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        };
    }

    private async Task ShowRateLimitFallbackAsync()
    {
        Dispatcher.Invoke(() =>
        {
            RateLimitFallback.Visibility = Visibility.Visible;
            FallbackMetaCard.Visibility = Visibility.Collapsed;
        });

        var m = Regex.Match(CurrentUrl, @"steamcommunity\.com/sharedfiles/filedetails/\?id=(\d+)", RegexOptions.IgnoreCase);
        if (!m.Success) return;

        try
        {
            var meta = await WorkshopApiExtensions.FetchRichSingleAsync(m.Groups[1].Value);
            if (meta is null || _disposed) return;
            var thumb = await ThumbnailCacheService.GetOrDownloadAsync(meta.ModId, meta.PreviewUrl);
            if (_disposed) return;

            Dispatcher.Invoke(() =>
            {
                FallbackTitle.Text = meta.Title;
                FallbackStats.Text = $"ID: {meta.ModId}  \u00b7  {meta.Subscriptions:N0} subs  \u00b7  {(meta.FileSize / 1024.0):F1} KB";
                FallbackDesc.Text = TextTranslatorService.CleanSteamBbCode(meta.Description);
                FallbackThumb.Source = thumb;
                FallbackMetaCard.Visibility = Visibility.Visible;
            });
        }
        catch { }
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => Reload();

    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CurrentUrl)) return;
        try { Process.Start(new ProcessStartInfo { FileName = CurrentUrl, UseShellExecute = true }); } catch { }
    }

    private void OpenSteamClient_Click(object sender, RoutedEventArgs e)
    {
        var m = Regex.Match(CurrentUrl, @"steamcommunity\.com/sharedfiles/(?:filedetails|managecollection)/\?id=(\d+)", RegexOptions.IgnoreCase);
        string steamUrl = m.Success
            ? $"steam://url/CommunityFilePage/{m.Groups[1].Value}"
            : (!string.IsNullOrWhiteSpace(FallbackSteamAppId) && FallbackSteamAppId != "0" && Regex.IsMatch(FallbackSteamAppId, @"^\d+$")
                ? $"steam://url/SteamWorkshopPage/{FallbackSteamAppId}"
                : "steam://open/main");
        try { Process.Start(new ProcessStartInfo { FileName = steamUrl, UseShellExecute = true }); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Exchange(ref _pendingNavTcs, null)?.TrySetCanceled();
        try { WebHostContainer.Children.Clear(); _webView?.Dispose(); _webView = null; } catch { }
    }
}