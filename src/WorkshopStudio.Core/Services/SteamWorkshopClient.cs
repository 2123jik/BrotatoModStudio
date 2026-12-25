using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrotatoModCli;
using WorkshopStudio.Core.Infrastructure;

namespace WorkshopStudio.Core.Services;

public sealed record RichWorkshopMetadata(
    string ModId,
    string Title,
    string? PreviewUrl,
    string? Description,
    string? DirectFileUrl,
    string? FileName,
    long FileSize,
    long TimeCreated,
    long TimeUpdated,
    string? ConsumerAppId,
    long Subscriptions,
    List<string>? Tags = null);

public sealed record WorkshopBatchReport(
    Dictionary<string, RichWorkshopMetadata> Found,
    Dictionary<string, int> FailedResultCodes);

public static class SteamWorkshopClient
{
    private const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    public static string? GetSteamCmdExePath()
    {
        var cfg = GamePaths.LoadConfig();
        if (!string.IsNullOrWhiteSpace(cfg.SteamCmdPath) && File.Exists(cfg.SteamCmdPath))
            return cfg.SteamCmdPath;

        return File.Exists(StudioPaths.SteamCmdDefaultExe) ? StudioPaths.SteamCmdDefaultExe : null;
    }

    public static async Task<RichWorkshopMetadata?> FetchRichSingleAsync(
        string modId,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default)
        => (await FetchRichBatchAsync(new[] { modId }, onFetched, ct)).GetValueOrDefault(modId);

        public static async Task<Dictionary<string, RichWorkshopMetadata>> FetchRichBatchAsync(
        IEnumerable<string> modIds,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default)
        => (await FetchBatchReportAsync(modIds, onFetched, ct)).Found;

    public static async Task<WorkshopBatchReport> FetchBatchReportAsync(
        IEnumerable<string> modIds,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default)
    {
        var result = new Dictionary<string, RichWorkshopMetadata>(StringComparer.OrdinalIgnoreCase);
        var failed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ids = modIds.Where(id => Regex.IsMatch(id, @"^\d+$")).Distinct().ToList();
        if (ids.Count == 0) return new WorkshopBatchReport(result, failed);

        for (int offset = 0; offset < ids.Count; offset += 50)
        {
            var chunk = ids.Skip(offset).Take(50).ToList();
            try
            {
                var form = new Dictionary<string, string> { ["itemcount"] = chunk.Count.ToString() };
                for (int i = 0; i < chunk.Count; i++) form[$"publishedfileids[{i}]"] = chunk[i];

                using var content = new FormUrlEncodedContent(form);
                using var resp = await SharedHttp.Download.PostAsync(
                    "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", content, ct);
                if (!resp.IsSuccessStatusCode) continue;

                var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                var arr = json?["response"]?["publishedfiledetails"]?.AsArray();
                if (arr is null) continue;

                foreach (var d in arr)
                {
                    if (d is null) continue;
                    var id = d["publishedfileid"]?.ToString();
                    if (string.IsNullOrEmpty(id)) continue;

                    int resCode = d["result"]?.GetValue<int>() ?? 0;
                    if (resCode != 1)
                    {
                        failed[id] = resCode;
                        continue;
                    }

                    var tags = d["tags"] is JsonArray tagArr
                        ? tagArr.Select(t => t?["tag"]?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList()
                        : new List<string>();

                    result[id] = new RichWorkshopMetadata(
                        ModId: id,
                        Title: d["title"]?.GetValue<string>() ?? $"Mod_{id}",
                        PreviewUrl: d["preview_url"]?.GetValue<string>(),
                        Description: d["description"]?.GetValue<string>(),
                        DirectFileUrl: d["file_url"]?.GetValue<string>(),
                        FileName: d["filename"]?.GetValue<string>(),
                        FileSize: ParseLong(d["file_size"]),
                        TimeCreated: ParseLong(d["time_created"]),
                        TimeUpdated: ParseLong(d["time_updated"]),
                        ConsumerAppId: d["consumer_app_id"]?.ToString(),
                        Subscriptions: ParseLong(d["subscriptions"]),
                        Tags: tags);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        if (result.Count > 0)
            onFetched?.Invoke(result.Values);

        return new WorkshopBatchReport(result, failed);
    }

    public static async Task<(string ContentPath, bool IsDirectory, bool IsTemp)> DownloadModQuietAsync(
        string appId,
        string modId,
        RichWorkshopMetadata? meta,
        IProgress<string>? progress,
        CancellationToken ct = default)
    {
        if (meta is null)
            progress?.Report($"[INFO] Workshop metadata unavailable ({modId}), trying cache or SteamCMD...");

        if (!string.IsNullOrWhiteSpace(meta?.DirectFileUrl))
        {
            var stagingDir = Path.Combine(Path.GetTempPath(), $"bmod_dl_{modId}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);
            var fileName = Path.GetFileName(meta.FileName);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = $"{modId}.bin";
            var destPath = Path.Combine(stagingDir, fileName);

            progress?.Report($"Downloading Mod {modId} directly...");
            using var s = await SharedHttp.Download.GetStreamAsync(meta.DirectFileUrl, ct);
            await using var fs = File.Create(destPath);
            await s.CopyToAsync(fs, ct);
            return (destPath, false, true);
        }

        var steamCmdExe = await EnsureSteamCmdAsync(progress, ct);
        progress?.Report($"Downloading via SteamCMD (AppID: {appId}, ModID: {modId})...");

        var psi = new ProcessStartInfo
        {
            FileName = steamCmdExe,
            Arguments = $"+login anonymous +workshop_download_item {appId} {modId} +quit",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start steamcmd.exe");
        proc.StandardInput.Close();

        // Ensure steamcmd process tree is terminated immediately if canceled.
        using var cancelReg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
            catch { }
        });

        var outTask = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
                if (!string.IsNullOrWhiteSpace(line)) progress?.Report($"[SteamCMD] {line}");
        }, ct);
        var errTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync(ct) is { } line)
                if (!string.IsNullOrWhiteSpace(line)) progress?.Report($"[SteamCMD] {line}");
        }, ct);

        await proc.WaitForExitAsync(ct);
        await Task.WhenAll(outTask, errTask);

        var dlFolder = Path.Combine(Path.GetDirectoryName(steamCmdExe)!, "steamapps", "workshop", "content", appId, modId);
        if (!Directory.Exists(dlFolder) || !Directory.EnumerateFileSystemEntries(dlFolder).Any())
            throw new InvalidOperationException($"SteamCMD download failed (exit code {proc.ExitCode}).");

        var (path, isDir) = WorkshopDownloader.UnwrapDownloadedFolder(dlFolder);
        return (path, isDir, false);
    }

    public static async Task<string> EnsureSteamCmdAsync(IProgress<string>? progress, CancellationToken ct = default)
    {
        var existing = GetSteamCmdExePath();
        if (existing is not null) return existing;

        progress?.Report($"SteamCMD not found, downloading to: {StudioPaths.SteamCmdDir}");
        Directory.CreateDirectory(StudioPaths.SteamCmdDir);

        var tempZip = Path.Combine(Path.GetTempPath(), $"steamcmd_{Guid.NewGuid():N}.zip");
        try
        {
            using var stream = await SharedHttp.Download.GetStreamAsync(SteamCmdDownloadUrl, ct);
            await using (var fs = File.Create(tempZip)) { await stream.CopyToAsync(fs, ct); }
            ZipFile.ExtractToDirectory(tempZip, StudioPaths.SteamCmdDir, overwriteFiles: true);
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
        }

        return StudioPaths.SteamCmdDefaultExe;
    }

    private static long ParseLong(JsonNode? node)
        => node is not null && long.TryParse(node.ToString(), out var v) ? v : 0;
}