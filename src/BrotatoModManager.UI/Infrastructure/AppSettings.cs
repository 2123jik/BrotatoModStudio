using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace BrotatoModManager.UI.Infrastructure;

public enum AppPage { Logs, Instances, Mods, Settings }
public enum ModFilterMode { All, Enabled, Disabled, Updates, Issues }
public enum StatusLevel { Neutral, Info, Success, Warning, Error }
public enum AppLanguage { Auto, ZhCn, EnUs }

public static class AppConstants
{
    public const string BrotatoAppId = "1942280";
    public const string WorkshopItemUrlFormat = "https://steamcommunity.com/sharedfiles/filedetails/?id={0}&l={1}";
    public const string WorkshopAppUrlFormat = "https://steamcommunity.com/app/{0}/workshop/?l={1}";
    public const string WorkshopRootUrlFormat = "https://steamcommunity.com/workshop/?l={0}";

    public static string AppDataDir => StudioPaths.AppDataDir;

    public static string LocalCacheDir => StudioPaths.LocalCacheDir;
}

public sealed class UiSettings
{
    public AppLanguage Language { get; set; } = AppLanguage.Auto;
    public List<string> RecentGames { get; set; } = new();
    public bool KeepLogsOnLaunch { get; set; }
    public string DefaultCompatGameVersion { get; set; } = "";
    public string AiTranslateBaseUrl { get; set; } = "";
    public string AiTranslateApiKey { get; set; } = "";
    public string AiTranslateModel { get; set; } = "";
    public bool EnablePackageSafetyScan { get; set; } = true;
    public List<string> BlockedExtensions { get; set; } = new()
    {
        ".dll", ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".scr", ".com", ".msi"
    };
    public bool HideSteamWebHeader { get; set; } = true;
    public string SteamWebInjectedCss { get; set; } =
        "#global_header, .responsive_header, .responsive_page_menu_ctn, #footer, #footer_spacer, .responsive_footer, .workshop_browse_header { display: none !important; } " +
        ".responsive_page_template_content { padding-top: 4px !important; } " +
        "html, body { background: #1e1f22 !important; overflow-x: auto !important; } " +
        "::-webkit-scrollbar { width: 8px; height: 8px; } " +
        "::-webkit-scrollbar-track { background: #18191c; } " +
        "::-webkit-scrollbar-thumb { background: #3b3e45; border-radius: 4px; }";

    public bool IsEnglish => ResolveEffectiveLanguage() == AppLanguage.EnUs;
    public string SteamLanguageParam => IsEnglish ? "english" : "schinese";
    public string TranslateTargetCode => IsEnglish ? "en" : "zh-CN";

    public AppLanguage ResolveEffectiveLanguage()
    {
        if (Language != AppLanguage.Auto) return Language;
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.ZhCn
            : AppLanguage.EnUs;
    }

        private static readonly object SettingsSync = new();

    private static UiSettings? _cachedSettings;

    private static string SettingsPath => Path.Combine(AppConstants.AppDataDir, "ui_settings.json");



    public static UiSettings Load()

    {

        lock (SettingsSync)

        {

            if (_cachedSettings is not null) return _cachedSettings;

            try

            {

                if (File.Exists(SettingsPath))

                {

                    _cachedSettings = JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(SettingsPath)) ?? new UiSettings();

                    return _cachedSettings;

                }

            }

            catch { }

            _cachedSettings = new UiSettings();

            return _cachedSettings;

        }

    }



    public static void Save(UiSettings settings)

    {

        lock (SettingsSync)

        {

            Directory.CreateDirectory(AppConstants.AppDataDir);

            File.WriteAllText(SettingsPath,

                JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }),

                new UTF8Encoding(false));

            _cachedSettings = settings;

        }

    }
}

public sealed class LayoutState
{
    public double WindowWidth { get; set; } = 1220;
    public double WindowHeight { get; set; } = 760;
    public bool IsMaximized { get; set; }
    public double NavWidth { get; set; } = 132;
    public double DownloadWinWidth { get; set; } = 1120;
    public double DownloadWinHeight { get; set; } = 720;

    private static string LayoutPath => Path.Combine(AppConstants.AppDataDir, "layout.json");

    public static LayoutState Load()
    {
        try
        {
            if (File.Exists(LayoutPath))
                return JsonSerializer.Deserialize<LayoutState>(File.ReadAllText(LayoutPath)) ?? new LayoutState();
        }
        catch { }
        return new LayoutState();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppConstants.AppDataDir);
            File.WriteAllText(LayoutPath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch { }
    }
}