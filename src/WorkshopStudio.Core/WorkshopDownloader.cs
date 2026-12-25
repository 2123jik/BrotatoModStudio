using WorkshopStudio.Core.Infrastructure;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BrotatoModCli;

public sealed record WorkshopItemMetadata(
    string ModId,
    string Title,
    string? DirectFileUrl,
    string? FileName,
    long FileSize,
    long TimeCreated,
    long TimeUpdated,
    string? ConsumerAppId);

public sealed record CachedModInfo(string ModId, string FolderPath, long SizeBytes);

public static partial class WorkshopDownloader
{
    private static HttpClient Http => SharedHttp.Download;
    private const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    [GeneratedRegex(@"steamcommunity\.com/sharedfiles/filedetails/[?&]id=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlIdRegex();

    public static bool TryExtractWorkshopId(string input, out string modId)
    {
        input = input.Trim();
        if (Regex.IsMatch(input, @"^\d{5,15}$")) { modId = input; return true; }
        var m = UrlIdRegex().Match(input);
        if (m.Success) { modId = m.Groups[1].Value; return true; }
        modId = "";
        return false;
    }

    public static string? FindCachedSteamCmdFolder(string appId, string modId)
    {
        var steamCmdExe = GetSteamCmdExePathIfPresent();
        if (steamCmdExe is null) return null;

        var dlFolder = Path.Combine(
            Path.GetDirectoryName(steamCmdExe)!, "steamapps", "workshop", "content", appId, modId);
        if (Directory.Exists(dlFolder) && Directory.EnumerateFileSystemEntries(dlFolder).Any())
            return dlFolder;

        return null;
    }

    public static List<CachedModInfo> ListCachedMods(string appId)
    {
        var result = new List<CachedModInfo>();
        var steamCmdExe = GetSteamCmdExePathIfPresent();
        if (steamCmdExe is null) return result;

        var baseDir = Path.Combine(
            Path.GetDirectoryName(steamCmdExe)!, "steamapps", "workshop", "content", appId);
        if (!Directory.Exists(baseDir)) return result;

        foreach (var dir in Directory.GetDirectories(baseDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            long size = 0;
            try
            {
                size = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                    .Sum(f => new FileInfo(f).Length);
            }
            catch { }
            result.Add(new CachedModInfo(Path.GetFileName(dir), dir, size));
        }

        return result;
    }

    public static (string ContentPath, bool IsDirectory) UnwrapDownloadedFolder(string dlFolder)
    {
        var topFiles = Directory.GetFiles(dlFolder);
        var topDirs = Directory.GetDirectories(dlFolder);
        if (topDirs.Length == 0 && topFiles.Length == 1 && topFiles[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return (topFiles[0], false);

        return (dlFolder, true);
    }

    public static async Task<WorkshopItemMetadata?> FetchMetadataAsync(string modId)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["itemcount"] = "1",
                ["publishedfileids[0]"] = modId
            });
            using var resp = await Http.PostAsync(
                "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", content);
            if (!resp.IsSuccessStatusCode) return null;

            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
            var details = json?["response"]?["publishedfiledetails"]?[0];
            if (details is null || details["result"]?.GetValue<int>() != 1) return null;

            return new WorkshopItemMetadata(
                ModId: modId,
                Title: details["title"]?.GetValue<string>() ?? $"Mod_{modId}",
                DirectFileUrl: details["file_url"]?.GetValue<string>(),
                FileName: details["filename"]?.GetValue<string>(),
                FileSize: ParseLong(details["file_size"]),
                TimeCreated: ParseLong(details["time_created"]),
                TimeUpdated: ParseLong(details["time_updated"]),
                ConsumerAppId: details["consumer_app_id"]?.ToString()
            );
        }
        catch { return null; }
    }

    public static async Task<(string ContentPath, bool IsDirectory, bool IsTemp)> DownloadModAsync(
        string appId, string modId, WorkshopItemMetadata? meta)
    {
        if (meta is null)
            Console.WriteLine($"[提示] 未获取到工坊元数据 ({modId})，该物品可能已被隐藏/移除或网络受限，将继续尝试缓存/SteamCMD...");

        if (!string.IsNullOrWhiteSpace(meta?.DirectFileUrl))
        {
            var stagingDir = Path.Combine(Path.GetTempPath(), $"bmod_dl_{modId}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            var fileName = Path.GetFileName(meta.FileName);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = $"{modId}.bin";
            var destPath = Path.Combine(stagingDir, fileName);

            Console.WriteLine($"正在直连下载 Mod {modId}...");
            using var s = await Http.GetStreamAsync(meta.DirectFileUrl);
            await using var fs = File.Create(destPath);
            await s.CopyToAsync(fs);
            return (destPath, false, true);
        }

        var steamCmdExe = await EnsureSteamCmdAsync();
        Console.WriteLine($"正在调用 SteamCMD 匿名下载 (AppID: {appId}, ModID: {modId})...");

        var psi = new ProcessStartInfo
        {
            FileName = steamCmdExe,
            Arguments = $"+login anonymous +workshop_download_item {appId} {modId} +quit",
            UseShellExecute = false,
            CreateNoWindow = false
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 steamcmd.exe");
        await proc.WaitForExitAsync();

        var dlFolder = Path.Combine(Path.GetDirectoryName(steamCmdExe)!, "steamapps", "workshop", "content", appId, modId);
        if (!Directory.Exists(dlFolder) || !Directory.EnumerateFileSystemEntries(dlFolder).Any())
        {
            throw new InvalidOperationException(
                $"SteamCMD 下载失败（退出码 {proc.ExitCode}）。可能原因：网络超时、工坊物品已被移除/隐藏，或该游戏禁止匿名下载。");
        }

        if (proc.ExitCode != 0)
            Console.WriteLine($"[提示] SteamCMD 退出码为 {proc.ExitCode}，但本地缓存中已找到 Mod {modId}，将继续安装。");

        var (path, isDir) = UnwrapDownloadedFolder(dlFolder);
        return (path, isDir, false);
    }

    private static string? GetSteamCmdExePathIfPresent()
    {
        var cfg = GamePaths.LoadConfig();
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmdPath) && File.Exists(cfg.SteamCmdPath))
            return cfg.SteamCmdPath;

        return File.Exists(StudioPaths.SteamCmdDefaultExe) ? StudioPaths.SteamCmdDefaultExe : null;
    }

    private static async Task<string> EnsureSteamCmdAsync()
    {
        var existing = GetSteamCmdExePathIfPresent();
        if (existing is not null) return existing;

        var defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrotatoModCli", "steamcmd");
        var defaultExe = Path.Combine(defaultDir, "steamcmd.exe");

        Console.WriteLine($"未检测到 SteamCMD，正在下载至: {defaultDir}");
        Directory.CreateDirectory(defaultDir);

        var tempZip = Path.Combine(Path.GetTempPath(), $"steamcmd_{Guid.NewGuid():N}.zip");
        try
        {
            using var stream = await Http.GetStreamAsync(SteamCmdDownloadUrl);
            await using (var fs = File.Create(tempZip)) { await stream.CopyToAsync(fs); }
            ZipFile.ExtractToDirectory(tempZip, defaultDir, overwriteFiles: true);
        }
        finally { if (File.Exists(tempZip)) File.Delete(tempZip); }

        return defaultExe;
    }

    private static long ParseLong(JsonNode? node) => node is not null && long.TryParse(node.ToString(), out var v) ? v : 0;
}