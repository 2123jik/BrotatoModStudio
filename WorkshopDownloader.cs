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

public static partial class WorkshopDownloader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    [GeneratedRegex(@"steamcommunity\.com/sharedfiles/filedetails/\?id=(\d+)", RegexOptions.IgnoreCase)]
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
        // 1. 旧式 UGC 直链下载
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

        // 2. SteamCMD 匿名下载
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
                $"SteamCMD 下载失败（退出码 {proc.ExitCode}）。可能原因：网络超时，或该游戏禁止匿名下载工坊内容。");
        }

        // 如果下载目录里只有一个单独的 .zip（例如土豆兄弟），直接返回该 .zip 文件；否则返回整个目录（如环世界/僵尸毁灭工程等）
        var topFiles = Directory.GetFiles(dlFolder);
        var topDirs = Directory.GetDirectories(dlFolder);
        if (topDirs.Length == 0 && topFiles.Length == 1 && topFiles[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return (topFiles[0], false, false);
        }

        return (dlFolder, true, false);
    }

    private static async Task<string> EnsureSteamCmdAsync()
    {
        var cfg = GamePaths.LoadConfig();
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmdPath) && File.Exists(cfg.SteamCmdPath))
            return cfg.SteamCmdPath;

        var defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrotatoModCli", "steamcmd");
        var defaultExe = Path.Combine(defaultDir, "steamcmd.exe");
        if (File.Exists(defaultExe)) return defaultExe;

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