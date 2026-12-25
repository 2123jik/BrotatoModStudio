namespace WorkshopStudio.Core.Infrastructure;

public static class StudioPaths
{
    public const string LegacyFolderName = "BrotatoModCli";

    public static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyFolderName);

    public static string LocalCacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyFolderName, "cache");

    public static string ThumbnailsCacheDir => Path.Combine(LocalCacheDir, "thumbnails");
    public static string WorkshopMetaCacheFile => Path.Combine(LocalCacheDir, "workshop_meta.json");
    public static string WebView2CacheDir => Path.Combine(LocalCacheDir, "webview2");
    public static string TmodSourcesFile => Path.Combine(AppDataDir, "tmod_sources.json");

    public static string SteamCmdDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyFolderName, "steamcmd");

    public static string SteamCmdDefaultExe => Path.Combine(SteamCmdDir, "steamcmd.exe");
}