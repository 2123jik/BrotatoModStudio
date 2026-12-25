using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WorkshopStudio.Core.Infrastructure;

namespace WorkshopStudio.Core.Services;

public sealed record ThunderstorePackage(
    string FullName,
    string Namespace,
    string Name,
    string Version,
    string Description,
    string IconUrl,
    string DownloadUrl,
    string PackageUrl,
    List<string> Dependencies);

public static class ThunderstoreService
{
    public static bool TryParsePackageTarget(string input, out string ns, out string name)
    {
        ns = "";
        name = "";
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim().Trim('"');

        var mUrl = Regex.Match(s, @"thunderstore\.io/(?:c/[^/]+/p|package)/([^/]+)/([^/?#]+)", RegexOptions.IgnoreCase);
        if (mUrl.Success) { ns = mUrl.Groups[1].Value; name = mUrl.Groups[2].Value; return true; }

        var mSlash = Regex.Match(s, @"^([A-Za-z0-9_]+)/([A-Za-z0-9_]+)$");
        if (mSlash.Success) { ns = mSlash.Groups[1].Value; name = mSlash.Groups[2].Value; return true; }

        var mDep = Regex.Match(s, @"^([A-Za-z0-9_]+)-([A-Za-z0-9_]+)-\d+\.\d+\.\d+");
        if (mDep.Success) { ns = mDep.Groups[1].Value; name = mDep.Groups[2].Value; return true; }

        return false;
    }

    public static async Task<ThunderstorePackage?> FetchPackageAsync(string ns, string name, CancellationToken ct = default)
    {
        var url = $"https://thunderstore.io/api/experimental/package/{Uri.EscapeDataString(ns)}/{Uri.EscapeDataString(name)}/";
        using var resp = await SharedHttp.Default.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;

        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?.AsObject();
        var latest = json?["latest"]?.AsObject();
        if (json is null || latest is null) return null;

        var deps = new List<string>();
        if (latest["dependencies"] is JsonArray arr)
            foreach (var d in arr)
                if (d?.ToString() is { Length: > 0 } ds) deps.Add(ds);

        return new ThunderstorePackage(
            json["full_name"]?.ToString() ?? $"{ns}-{name}",
            json["owner"]?.ToString() ?? ns,
            json["name"]?.ToString() ?? name,
            latest["version_number"]?.ToString() ?? "1.0.0",
            latest["description"]?.ToString() ?? "",
            latest["icon"]?.ToString() ?? "",
            latest["download_url"]?.ToString() ?? "",
            json["package_url"]?.ToString() ?? $"https://thunderstore.io/package/{ns}/{name}/",
            deps);
    }

    public static async Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default)
    {
        using var resp = await SharedHttp.Download.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await using var fs = File.Create(destPath);
        await resp.Content.CopyToAsync(fs, ct);
    }
}