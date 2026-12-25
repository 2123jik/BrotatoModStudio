using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Services;
using BrotatoModManager.UI.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BrotatoModManager.UI.Views;

public partial class DownloadModWindow : Window
{
    private readonly MainViewModel _vm;
    private WebView2? _webView;
    private string _activeUrl;
    private string? _detectedModId;
    private string? _detectedThunderstorePkg;
    private readonly HashSet<CoreWebView2DownloadOperation> _activeDownloads = new();

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public DownloadModWindow(MainViewModel vm, string initialUrl)
    {
        InitializeComponent();
        _vm = vm;
        _activeUrl = initialUrl;

        var layout = LayoutState.Load();
        Width = Math.Clamp(layout.DownloadWinWidth, 820, 3840);
        Height = Math.Clamp(layout.DownloadWinHeight, 520, 2160);

        CacheListBox.ItemsSource = _vm.CachedMods;
        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Loaded += async (_, _) => await InitAndNavigateAsync(_activeUrl);
    }

    public void NavigateWorkshop(string url)
    {
        TabWorkshop.IsChecked = true;
        _activeUrl = url;
        RateLimitFallback.Visibility = Visibility.Collapsed;
        WebLoadingBar.Visibility = Visibility.Visible;
        UpdateDetectedMod(url);
        if (_webView?.CoreWebView2 is not null)
        {
            _webView.Visibility = Visibility.Visible;
            _webView.CoreWebView2.Navigate(url);
        }
    }

    private async Task InitAndNavigateAsync(string url)
    {
        WebLoadingBar.Visibility = Visibility.Visible;
        UpdateDetectedMod(url);
        try
        {
            Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "FF0D1017");
            var userDataDir = Path.Combine(AppConstants.LocalCacheDir, "webview2");
            Directory.CreateDirectory(userDataDir);

            var wv = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 13, 16, 23),
                Visibility = Visibility.Hidden
            };
            WebHost.Children.Clear();
            WebHost.Children.Add(wv);
            _webView = wv;

            var envOpts = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir, envOpts);
            if (_webView != wv) { wv.Dispose(); return; }
            await wv.EnsureCoreWebView2Async(env);
            if (_webView != wv) { wv.Dispose(); return; }

            wv.CoreWebView2.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
            wv.CoreWebView2.Settings.AreDevToolsEnabled = false;
            wv.CoreWebView2.Settings.IsStatusBarEnabled = false;
            wv.CoreWebView2.Settings.IsPasswordAutosaveEnabled = true;
            wv.CoreWebView2.Settings.IsGeneralAutofillEnabled = true;
            wv.CoreWebView2.DownloadStarting += CoreWebView2_DownloadStarting;

            // Inject dark boot paint + Steam header cleanup BEFORE the first page paints
            var uiSet = UiSettings.Load();
            var steamCssJson = uiSet.HideSteamWebHeader
                ? System.Text.Json.JsonSerializer.Serialize(uiSet.SteamWebInjectedCss)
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
            TxtStatusBadge.Foreground = (Brush)FindResource(adBlock.HasUBlockExtension ? "SuccessBrush" : "TextMutedBrush");
            TxtStatusBadge.Text = adBlock.StatusLabel;
            TxtStatusBadge.ToolTip = adBlock.Tooltip;

            bool revealed = false;
            bool showingError = false;
            void RevealNow()
            {
                if (revealed || showingError) return;
                revealed = true;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_webView == wv && wv.Visibility != Visibility.Visible)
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
                if (_webView?.CoreWebView2 is null) return;
                _activeUrl = _webView.CoreWebView2.Source;
                UpdateDetectedMod(_activeUrl);
                BtnBack.IsEnabled = _webView.CanGoBack;
                BtnForward.IsEnabled = _webView.CanGoForward;
            };

            // Show page as soon as DOM is ready (do NOT wait for slow 30s third-party assets!)
            wv.CoreWebView2.DOMContentLoaded += (_, _) => RevealNow();

            wv.CoreWebView2.NavigationCompleted += async (_, args) =>
            {
                WebLoadingBar.Visibility = Visibility.Collapsed;
                if (_webView?.CoreWebView2 is null) return;
                var title = _webView.CoreWebView2.DocumentTitle ?? "";
                TxtPageTitle.Text = string.IsNullOrWhiteSpace(title) ? Loc.Instance.DlTabWorkshop : title;

                bool isErrorPage = !args.IsSuccess ||
                    title.Contains("错误", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("Error", StringComparison.OrdinalIgnoreCase);

                if (isErrorPage && _activeUrl.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase))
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

            // Start navigating immediately without waiting for uBlock copy
            wv.CoreWebView2.Navigate(url);

            // Safety net: never leave the WebView hidden for more than 1.8s
            _ = Task.Delay(1800).ContinueWith(_ => RevealNow());

            // If uBlock isn't installed in this profile yet, copy & install it in the background
            if (!adBlock.HasUBlockExtension)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400);
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        if (_webView != wv || wv.CoreWebView2 is null) return;
                        var installed = await WebAdBlockService.TryInstallUBlockInBackgroundAsync(wv.CoreWebView2);
                        if (installed is not null)
                        {
                            TxtStatusBadge.Foreground = (Brush)FindResource("SuccessBrush");
                            TxtStatusBadge.Text = installed.StatusLabel;
                            TxtStatusBadge.ToolTip = installed.Tooltip;
                        }
                    });
                });
            }
        }
        catch (Exception ex)
        {
            WebLoadingBar.Visibility = Visibility.Collapsed;
            TxtStatusBadge.Text = $"WebView2 Error: {ex.Message}";
        }
    }

    private void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        var ext = Path.GetExtension(args.ResultFilePath);
        if (!ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".pak", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".tmod", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".pck", StringComparison.OrdinalIgnoreCase))
            return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"ws_webdl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var destFile = Path.Combine(tempDir, Path.GetFileName(args.ResultFilePath));

        args.ResultFilePath = destFile;
        args.Handled = true;

        var op = args.DownloadOperation;
        _activeDownloads.Add(op);

        Dispatcher.Invoke(() =>
        {
            TxtStatusBadge.Foreground = (Brush)FindResource("AccentBrush");
            TxtStatusBadge.Text = $"Downloading {Path.GetFileName(destFile)}...";
        });

        op.BytesReceivedChanged += (_, _) => Dispatcher.Invoke(() =>
        {
            TxtStatusBadge.Text = $"Downloading {op.BytesReceived / 1024.0:F0} KB...";
        });

        op.StateChanged += async (_, _) =>
        {
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                _activeDownloads.Remove(op);
                await Dispatcher.InvokeAsync(async () =>
                {
                    TxtStatusBadge.Text = $"Installing {Path.GetFileName(destFile)}...";
                    var (ok, msg) = await _vm.InstallBatchAsync(new[] { destFile }, false);
                    TxtStatusBadge.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
                    TxtStatusBadge.Text = ok ? $"\u2713 {msg}" : $"\u2715 {msg}";
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                });
            }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                _activeDownloads.Remove(op);
                Dispatcher.Invoke(() =>
                {
                    TxtStatusBadge.Foreground = (Brush)FindResource("DangerBrush");
                    TxtStatusBadge.Text = $"Download interrupted ({op.InterruptReason})";
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                });
            }
        };
    }

    private void UpdateDetectedMod(string url)
    {
        TxtBottomUrl.Text = url;
        var m = Regex.Match(url, @"steamcommunity\.com/sharedfiles/filedetails/\?id=(\d+)", RegexOptions.IgnoreCase);
        _detectedModId = m.Success ? m.Groups[1].Value : null;
        _detectedThunderstorePkg = ThunderstoreService.TryParsePackageTarget(url, out var tsNs, out var tsName) ? $"{tsNs}/{tsName}" : null;
        UpdateBottomButtonState();
    }

    private void UpdateBottomButtonState()
    {
        if (TabWorkshop is null || BtnConfirmInstall is null) return;
        if (TabWorkshop.IsChecked == true)
        {
            var detected = _detectedModId ?? _detectedThunderstorePkg;
            BtnConfirmInstall.IsEnabled = !string.IsNullOrEmpty(detected);
            if (!string.IsNullOrEmpty(detected))
            {
                BtnConfirmInstall.Content = $"{Loc.Instance.DlInstallPage} ({detected})";
                BtnConfirmInstall.ToolTip = null;
            }
            else
            {
                bool isExternalSite = !_activeUrl.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) &&
                                      !_activeUrl.Contains("thunderstore.io", StringComparison.OrdinalIgnoreCase);
                BtnConfirmInstall.Content = isExternalSite
                    ? (Loc.Instance.IsEnglish ? "Auto-Install on Download" : "点网页下载自动接管")
                    : Loc.Instance.DlInstallPage;
                BtnConfirmInstall.ToolTip = isExternalSite
                    ? (Loc.Instance.IsEnglish
                        ? "Click Download on this site (.zip/.pak/.tmod/.dll/.pck) to install automatically."
                        : "直接点击网页上的下载按钮（支持 .zip / .pak / .tmod / .dll / .pck），工具会自动接管安装。")
                    : null;
            }
        }
        else
        {
            BtnConfirmInstall.IsEnabled = true;
            BtnConfirmInstall.Content = Loc.Instance.DlInstallSelected;
        }
    }

    private void SourceTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelWorkshop is null) return;
        PanelWorkshop.Visibility = TabWorkshop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelBatch.Visibility = TabBatch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCache.Visibility = TabCache.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateBottomButtonState();
    }

    private async void ConfirmInstall_Click(object sender, RoutedEventArgs e)
    {
        BtnConfirmInstall.IsEnabled = false;
        try
        {
            var targetId = _detectedModId ?? _detectedThunderstorePkg;
            if (TabWorkshop.IsChecked == true && !string.IsNullOrEmpty(targetId))
            {
                TxtStatusBadge.Foreground = (Brush)FindResource("AccentBrush");
                TxtStatusBadge.Text = $"Installing {targetId}...";
                var (ok, msg) = await _vm.InstallBatchAsync(new[] { targetId }, false);
                TxtStatusBadge.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
                TxtStatusBadge.Text = ok ? $"\u2713 {msg}" : $"\u2715 {msg}";
            }
            else if (TabBatch.IsChecked == true)
            {
                var lines = BatchInputBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().Trim('"')).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                if (lines.Count > 0)
                {
                    await _vm.InstallBatchAsync(lines, false);
                    BatchInputBox.Text = "";
                }
            }
            else if (TabCache.IsChecked == true)
            {
                var checkedIds = _vm.CachedMods.Where(c => c.IsChecked).Select(c => c.ModId).ToList();
                if (checkedIds.Count > 0)
                {
                    await _vm.InstallBatchAsync(checkedIds, offline: true);
                    foreach (var c in _vm.CachedMods) c.IsChecked = false;
                }
            }
        }
        finally { UpdateBottomButtonState(); }
    }

    private async Task ShowRateLimitFallbackAsync()
    {
        Dispatcher.Invoke(() =>
        {
            RateLimitFallback.Visibility = Visibility.Visible;
            FallbackMetaCard.Visibility = Visibility.Collapsed;
        });

        if (string.IsNullOrWhiteSpace(_detectedModId)) return;
        try
        {
            var meta = await WorkshopApiExtensions.FetchRichSingleAsync(_detectedModId);
            if (meta is null) return;
            var thumb = await ThumbnailCacheService.GetOrDownloadAsync(meta.ModId, meta.PreviewUrl);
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

    private void OpenSteamClient_Click(object sender, RoutedEventArgs e)
    {
        var steamUrl = !string.IsNullOrWhiteSpace(_detectedModId)
            ? $"steam://url/CommunityFilePage/{_detectedModId}"
            : $"steam://url/SteamWorkshopPage/{_vm.CurrentSession?.WorkshopAppId ?? "1942280"}";
        try { Process.Start(new ProcessStartInfo { FileName = steamUrl, UseShellExecute = true }); } catch { }
    }

    private void Back_Click(object sender, RoutedEventArgs e) { if (_webView?.CanGoBack == true) _webView.GoBack(); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (_webView?.CanGoForward == true) _webView.GoForward(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => _webView?.Reload();
    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo { FileName = _activeUrl, UseShellExecute = true }); } catch { }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var layout = LayoutState.Load();
        if (WindowState == WindowState.Normal) { layout.DownloadWinWidth = Width; layout.DownloadWinHeight = Height; }
        layout.Save();
        try { WebHost.Children.Clear(); _webView?.Dispose(); _webView = null; } catch { }
    }
}