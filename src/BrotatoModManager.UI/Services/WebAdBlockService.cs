using System.IO;
using Microsoft.Web.WebView2.Core;
using BrotatoModManager.UI.Infrastructure;

namespace BrotatoModManager.UI.Services;

public sealed record AdBlockInitResult(bool HasUBlockExtension, string StatusLabel, string Tooltip);

public static class WebAdBlockService
{
    private static readonly string[] BlockedDomains =
    {
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "googletagservices.com",
        "googletagmanager.com",
        "google-analytics.com",
        "adservice.google.com",
        "pagead2.googlesyndication.com",
        "tpc.googlesyndication.com",
        "adnxs.com",
        "amazon-adsystem.com",
        "criteo.com",
        "criteo.net",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "adform.net",
        "taboola.com",
        "outbrain.com",
        "mgid.com",
        "popads.net",
        "popcash.net",
        "propellerads.com",
        "exoclick.com",
        "scorecardresearch.com",
        "quantserve.com",
        "moatads.com",
        "adsafeprotected.com",
        "hotjar.com",
        "clarity.ms",
        "bat.bing.com",
        "connect.facebook.net",
        "static.ads-twitter.com",
        "ads.yahoo.com",
        "media.net",
        "buysellads.com",
        "carbonads.com",
        "carbonads.net",
        "nitropay.com",
        "snigelweb.com",
        "ads.nexusmods.com",
        "advertising.nexusmods.com",
        "adsystem.com"
    };

    private static readonly (string Browser, string RelativeUserData, string ExtensionId, string Label)[] KnownBrowserExtensions =
    {
        ("Edge",   @"Microsoft\Edge\User Data",              "cimighlppcgcoapaliogpjjdehbnofhn", "uBlock Lite (Edge)"),
        ("Chrome", @"Google\Chrome\User Data",               "ddkjiahejlhfcafbddmgiahcphecmpfh", "uBlock Lite (Chrome)"),
        ("Brave",  @"BraveSoftware\Brave-Browser\User Data", "ddkjiahejlhfcafbddmgiahcphecmpfh", "uBlock Lite (Brave)"),
        ("Edge",   @"Microsoft\Edge\User Data",              "odfafepnkmbhccpbejgmiehpchacaeak", "uBlock Origin (Edge)"),
        ("Chrome", @"Google\Chrome\User Data",               "cjpalhdlnbpafiamejdnhcphjbkeiagm", "uBlock Origin (Chrome)")
    };

    private const string CosmeticCleanupScript = """
        (() => {
            const css = `
                ins.adsbygoogle,
                iframe[src*="googlesyndication"],
                iframe[src*="doubleclick"],
                iframe[src*="nitropay"],
                iframe[src*="adnxs"],
                [id^="div-gpt-ad"],
                [id^="google_ads_iframe"],
                [data-ad-unit],
                [data-testid*="ad-slot"],
                .adsbygoogle,
                .ad-container,
                .ad-wrapper,
                .ad-banner,
                .rj-ad,
                .rj-ad-wrapper,
                .premium-upsell-banner,
                .rj-premium-banner,
                .ad-block-banner { display: none !important; }
            `;
            const injectCss = () => {
                if (!document.head || document.getElementById('ws-studio-adblock-css')) return;
                const s = document.createElement('style');
                s.id = 'ws-studio-adblock-css';
                s.textContent = css;
                document.head.appendChild(s);
            };
            const hideNexusPromo = () => {
                if (!location.hostname.includes('nexusmods.com')) return;
                document.querySelectorAll('a, div, section, aside').forEach(el => {
                    if (el.children.length > 5) return;
                    const text = el.textContent || '';
                    if (!/Try Premium free/i.test(text)) return;
                    const rect = el.getBoundingClientRect();
                    if (rect.height <= 0 || rect.height >= 120) return;
                    const bar = el.closest('section, aside') || el;
                    const barRect = bar.getBoundingClientRect();
                    if (bar.tagName !== 'MAIN' && bar.tagName !== 'BODY' && barRect.height > 0 && barRect.height < 120) {
                        bar.style.setProperty('display', 'none', 'important');
                    }
                });
            };
            injectCss();
            document.addEventListener('DOMContentLoaded', () => { injectCss(); hideNexusPromo(); });
            window.addEventListener('load', () => { hideNexusPromo(); setTimeout(hideNexusPromo, 600); });
        })();
        """;

    public static string ManualExtensionDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BrotatoModCli", "extensions", "ublock");

    /// <summary>
    /// Fast path executed before Navigate(): injects cosmetic CSS and checks if uBlock is already loaded.
    /// Avoids blocking navigation with heavy file copies or redundant WebResourceRequested filters.
    /// </summary>
    public static async Task<AdBlockInitResult> AttachFastAsync(CoreWebView2 wv)
    {
        await wv.AddScriptToExecuteOnDocumentCreatedAsync(CosmeticCleanupScript);

        try
        {
            var existing = await wv.Profile.GetBrowserExtensionsAsync();
            var already = existing.FirstOrDefault(e =>
                e.Name.Contains("uBlock", StringComparison.OrdinalIgnoreCase));
            if (already is not null)
            {
                if (!already.IsEnabled) await already.EnableAsync(true);
                return new AdBlockInitResult(
                    true,
                    "uBlock \u2713",
                    $"Loaded extension: {already.Name} (native Chromium filtering)");
            }
        }
        catch { }

        AttachLightweightBlocker(wv);
        return new AdBlockInitResult(
            false,
            "AdBlock \u2713",
            $"Built-in lightweight ad/tracker blocker active.\nOptional: unpack uBlock Origin Lite to:\n{ManualExtensionDir}");
    }

    /// <summary>
    /// Copies & installs uBlock in the background AFTER Navigate() has already started.
    /// </summary>
    public static async Task<AdBlockInitResult?> TryInstallUBlockInBackgroundAsync(CoreWebView2 wv)
    {
        try
        {
            var found = await Task.Run(TryFindLocalUBlockFolder);
            if (found is null) return null;

            string installDir = found.Value.Folder;
            if (!installDir.StartsWith(ManualExtensionDir, StringComparison.OrdinalIgnoreCase))
            {
                var stableDir = Path.Combine(
                    AppConstants.LocalCacheDir, "extensions_cache",
                    Path.GetFileName(Path.GetDirectoryName(installDir) ?? "ublock"));
                if (!File.Exists(Path.Combine(stableDir, "manifest.json")))
                    await Task.Run(() => CopyDirectory(installDir, stableDir));
                installDir = stableDir;
            }

            var ext = await wv.Profile.AddBrowserExtensionAsync(installDir);
            return new AdBlockInitResult(
                true,
                "uBlock \u2713",
                $"Installed extension: {ext.Name}");
        }
        catch
        {
            return null;
        }
    }

    public static bool IsBlockedUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        if (string.IsNullOrEmpty(host)) return false;

        foreach (var domain in BlockedDomains)
        {
            if (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static void AttachLightweightBlocker(CoreWebView2 wv)
    {
        // Only intercept subresources likely to be ads/trackers (never Document/Stylesheet/Font)
        wv.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Script);
        wv.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Image);
        wv.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.XmlHttpRequest);
        wv.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Fetch);
        wv.WebResourceRequested += (_, args) =>
        {
            if (!IsBlockedUrl(args.Request.Uri)) return;
            args.Response = wv.Environment.CreateWebResourceResponse(
                Stream.Null, 403, "Blocked", "Content-Type: text/plain");
        };
    }

    private static (string Folder, string Label)? TryFindLocalUBlockFolder()
    {
        if (File.Exists(Path.Combine(ManualExtensionDir, "manifest.json")))
            return (ManualExtensionDir, "uBlock (Local)");

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var entry in KnownBrowserExtensions)
        {
            var userDataRoot = Path.Combine(localAppData, entry.RelativeUserData);
            if (!Directory.Exists(userDataRoot)) continue;

            var profileDirs = new List<string>();
            var defaultProfile = Path.Combine(userDataRoot, "Default");
            if (Directory.Exists(defaultProfile)) profileDirs.Add(defaultProfile);
            try { profileDirs.AddRange(Directory.GetDirectories(userDataRoot, "Profile *")); }
            catch { }

            foreach (var profile in profileDirs)
            {
                var extRoot = Path.Combine(profile, "Extensions", entry.ExtensionId);
                if (!Directory.Exists(extRoot)) continue;
                try
                {
                    var latest = Directory.GetDirectories(extRoot)
                        .Where(d => File.Exists(Path.Combine(d, "manifest.json")))
                        .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (latest is not null)
                        return (latest, entry.Label);
                }
                catch { }
            }
        }
        return null;
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destDir, Path.GetRelativePath(sourceDir, dir)));
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(destDir, Path.GetRelativePath(sourceDir, file)), overwrite: true);
    }
}