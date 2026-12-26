using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using Microsoft.Web.WebView2.Core;

namespace BrotatoModManager.UI.Services;

public interface IModWorkspaceHost
{
    GameSession? CurrentSession { get; }
    IReadOnlyList<InstalledModRow> InstalledMods { get; }
    IReadOnlyList<CachedModRow> CachedMods { get; }
    Task<(bool Ok, string Message)> InstallBatchAsync(IEnumerable<string> targets, bool offline, bool expandCollections = true, bool resolveDependencies = true);
    void OpenModFolder(string? path);
    void OpenCollectionInManager(string collectionId);
    void Notify(ToastKind kind, string title, string message);
}

public static class SharedWebViewEnvironment
{
    private static readonly object Sync = new();
    private static Task<CoreWebView2Environment>? _envTask;

    public static Task<CoreWebView2Environment> GetAsync()
    {
        lock (Sync)
        {
            if (_envTask is { IsFaulted: false, IsCanceled: false }) return _envTask;
            var userDataDir = Path.Combine(AppConstants.LocalCacheDir, "webview2");
            Directory.CreateDirectory(userDataDir);
            var opts = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
            _envTask = CoreWebView2Environment.CreateAsync(null, userDataDir, opts);
            return _envTask;
        }
    }
}