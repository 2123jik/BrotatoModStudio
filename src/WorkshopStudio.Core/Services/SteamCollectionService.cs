using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrotatoModCli;
using WorkshopStudio.Core.Infrastructure;

namespace WorkshopStudio.Core.Services;

public sealed record WorkshopCollectionSummary(
    string CollectionId,
    string Title,
    string? Author,
    string? PreviewUrl,
    string? Description,
    long Subscriptions,
    long TimeUpdated,
    int ModCount = 0);

public sealed record WorkshopCollectionDetails(
    string CollectionId,
    string Title,
    string? Description,
    string? PreviewUrl,
    string? ConsumerAppId,
    long Subscriptions,
    List<string> ChildModIds,
    List<string> SubCollectionIds);

public sealed record CollectionBrowseResult(
    List<WorkshopCollectionSummary> Items,
    bool IsRateLimited,
    string? ErrorMessage);

public static class SteamCollectionService
{
    private static readonly ConcurrentDictionary<string, WorkshopCollectionDetails?> CollectionCache = new(StringComparer.OrdinalIgnoreCase);

    public static void InvalidateCache(string collectionId)
    {
        if (string.IsNullOrWhiteSpace(collectionId)) return;
        var prefix = collectionId + "|";
        foreach (var key in CollectionCache.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                CollectionCache.TryRemove(key, out _);
        }
    }

    public static async Task<WorkshopCollectionDetails?> FetchCollectionAsync(
        string collectionId,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default,
        string? steamLanguage = null)
    {
        if (string.IsNullOrWhiteSpace(collectionId) || !Regex.IsMatch(collectionId, @"^\d+$"))
            return null;

        var cacheKey = $"{collectionId}|{steamLanguage ?? ""}";
        if (CollectionCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var metaTask = SteamWorkshopClient.FetchRichSingleAsync(collectionId, onFetched, ct, steamLanguage);
        var rootChildren = await QueryRawCollectionChildrenAsync(collectionId, ct);
        if (rootChildren is null)
        {
            CollectionCache[cacheKey] = null;
            return null;
        }

        var childMods = new List<string>();
        var subCollections = new List<string>();
        var seenMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { collectionId };
        var queue = new Queue<(string Id, int Depth)>();

        void EnqueueChildren(List<(string Id, int FileType)> items, int nextDepth)
        {
            foreach (var (id, fileType) in items)
            {
                if (fileType == 2)
                {
                    if (visitedCols.Add(id))
                    {
                        subCollections.Add(id);
                        if (nextDepth <= 4) queue.Enqueue((id, nextDepth));
                    }
                }
                else
                {
                    if (seenMods.Add(id)) childMods.Add(id);
                }
            }
        }

        EnqueueChildren(rootChildren, 1);

        while (queue.Count > 0 && childMods.Count < 500)
        {
            ct.ThrowIfCancellationRequested();
            var (subId, depth) = queue.Dequeue();
            var subItems = await QueryRawCollectionChildrenAsync(subId, ct);
            if (subItems is not null)
                EnqueueChildren(subItems, depth + 1);
        }

        var meta = await metaTask;
        var details = new WorkshopCollectionDetails(
            CollectionId: collectionId,
            Title: meta?.GetTitle(steamLanguage) ?? $"Collection #{collectionId}",
            Description: meta?.GetDescription(steamLanguage),
            PreviewUrl: meta?.PreviewUrl,
            ConsumerAppId: meta?.ConsumerAppId,
            Subscriptions: meta?.Subscriptions ?? 0,
            ChildModIds: childMods,
            SubCollectionIds: subCollections);

        CollectionCache[cacheKey] = details;
        return details;
    }

    public static async Task<List<string>> ExpandTargetsAsync(
        IEnumerable<string> targets,
        IProgress<string>? progress = null,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default)
    {
        var expanded = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in targets)
        {
            ct.ThrowIfCancellationRequested();
            var t = raw.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(t)) continue;

            if (WorkshopDownloader.TryExtractWorkshopId(t, out var wsId))
            {
                var col = await FetchCollectionAsync(wsId, onFetched, ct);
                if (col is not null)
                {
                    progress?.Report($"[鍚堥泦灞曞紑] {col.Title} ({col.CollectionId}) -> {col.ChildModIds.Count} 涓?Mod");
                    foreach (var childId in col.ChildModIds)
                    {
                        if (seen.Add(childId)) expanded.Add(childId);
                    }
                    continue;
                }
            }

            if (seen.Add(t)) expanded.Add(t);
        }

        return expanded;
    }

    public static async Task<CollectionBrowseResult> BrowseCollectionsAsync(
        string appId,
        string? searchText = null,
        string sort = "trend",
        int page = 1,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default,
        string steamLanguage = "schinese")
    {
        if (string.IsNullOrWhiteSpace(appId) || appId == "0" || !Regex.IsMatch(appId, @"^\d+$"))
            return new CollectionBrowseResult(new List<WorkshopCollectionSummary>(), false, "No numeric Steam AppID");

        var url = $"https://steamcommunity.com/workshop/browse/?appid={Uri.EscapeDataString(appId)}&section=collections&browsesort={Uri.EscapeDataString(sort)}&p={page}&l={Uri.EscapeDataString(steamLanguage)}";
        if (!string.IsNullOrWhiteSpace(searchText))
            url += $"&searchtext={Uri.EscapeDataString(searchText.Trim())}";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Accept-Language", steamLanguage.Equals("schinese", StringComparison.OrdinalIgnoreCase) ? "zh-CN,zh;q=0.9,en;q=0.8" : "en-US,en;q=0.9");
            using var resp = await SharedHttp.Quick.SendAsync(req, ct);

            if ((int)resp.StatusCode == 429)
                return new CollectionBrowseResult(new List<WorkshopCollectionSummary>(), true, "HTTP 429");
            if (!resp.IsSuccessStatusCode)
                return new CollectionBrowseResult(new List<WorkshopCollectionSummary>(), false, $"HTTP {(int)resp.StatusCode}");

            var html = await resp.Content.ReadAsStringAsync(ct);
            if (html.Contains("Access Denied", StringComparison.OrdinalIgnoreCase) && !html.Contains("workshopItem", StringComparison.OrdinalIgnoreCase))
                return new CollectionBrowseResult(new List<WorkshopCollectionSummary>(), true, "Rate limited");

            var candidateIds = ExtractCandidateCollectionIds(html);
            if (candidateIds.Count == 0)
            {
                bool looksEmpty = html.Contains("No items matching", StringComparison.OrdinalIgnoreCase) ||
                                  html.Contains("娌℃湁鎵惧埌", StringComparison.OrdinalIgnoreCase) ||
                                  html.Contains("workshopBrowseNoItems", StringComparison.OrdinalIgnoreCase);
                return new CollectionBrowseResult(
                    new List<WorkshopCollectionSummary>(),
                    false,
                    looksEmpty ? null : "Steam HTML did not expose collection cards");
            }

            var colCountsTask = QueryBatchCollectionCountsAsync(candidateIds, ct);
            var richTask = SteamWorkshopClient.FetchRichBatchAsync(candidateIds, onFetched, ct, steamLanguage);
            await Task.WhenAll(colCountsTask, richTask);

            var colCounts = await colCountsTask;
            var richMap = await richTask;

            var list = new List<WorkshopCollectionSummary>();
            foreach (var id in candidateIds)
            {
                if (colCounts.Count > 0 && !colCounts.ContainsKey(id))
                    continue;

                int modCount = colCounts.GetValueOrDefault(id, 0);
                if (richMap.TryGetValue(id, out var meta))
                {
                    list.Add(new WorkshopCollectionSummary(
                        id,
                        meta.GetTitle(steamLanguage),
                        null,
                        meta.PreviewUrl,
                        meta.GetDescription(steamLanguage),
                        meta.Subscriptions,
                        meta.TimeUpdated,
                        modCount));
                }
                else
                {
                    list.Add(new WorkshopCollectionSummary(
                        id,
                        $"Collection #{id}",
                        null,
                        null,
                        null,
                        0,
                        0,
                        modCount));
                }
            }

            return new CollectionBrowseResult(list, false, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new CollectionBrowseResult(new List<WorkshopCollectionSummary>(), false, ex.Message);
        }
    }

    private static List<string> ExtractCandidateCollectionIds(string html)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string slice = html;
        int startIdx = html.IndexOf("workshopBrowseItems", StringComparison.OrdinalIgnoreCase);
        if (startIdx >= 0)
        {
            slice = html[startIdx..];
            int endIdx = slice.IndexOf("workshopBrowsePaging", StringComparison.OrdinalIgnoreCase);
            if (endIdx > 0) slice = slice[..endIdx];
        }

        void Scan(string input)
        {
            foreach (Match m in Regex.Matches(input, @"data-publishedfileid=""(\d{5,15})""|sharedfiles/filedetails/\?id=(\d{5,15})", RegexOptions.IgnoreCase))
            {
                var id = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                {
                    ids.Add(id);
                    if (ids.Count >= 30) break;
                }
            }
        }

        Scan(slice);
        if (ids.Count == 0 && !ReferenceEquals(slice, html))
            Scan(html);

        return ids;
    }

    private static async Task<Dictionary<string, int>> QueryBatchCollectionCountsAsync(List<string> collectionIds, CancellationToken ct)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (collectionIds.Count == 0) return counts;

        try
        {
            var form = new Dictionary<string, string> { ["collectioncount"] = collectionIds.Count.ToString() };
            for (int i = 0; i < collectionIds.Count; i++)
                form[$"publishedfileids[{i}]"] = collectionIds[i];

            using var content = new FormUrlEncodedContent(form);
            using var resp = await SharedHttp.Quick.PostAsync(
                "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/", content, ct);
            if (!resp.IsSuccessStatusCode) return counts;

            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            var arr = json?["response"]?["collectiondetails"]?.AsArray();
            if (arr is null) return counts;

            foreach (var d in arr)
            {
                if (d is null || d["result"]?.GetValue<int>() != 1) continue;
                var id = d["publishedfileid"]?.ToString();
                if (string.IsNullOrWhiteSpace(id)) continue;
                int childCount = (d["children"] as JsonArray)?.Count ?? 0;
                counts[id] = childCount;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return counts;
    }

    private static async Task<List<(string Id, int FileType)>?> QueryRawCollectionChildrenAsync(string collectionId, CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["collectioncount"] = "1",
                ["publishedfileids[0]"] = collectionId
            });
            using var resp = await SharedHttp.Quick.PostAsync(
                "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/", content, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            var detail = json?["response"]?["collectiondetails"]?[0];
            if (detail is null || detail["result"]?.GetValue<int>() != 1) return null;

            var list = new List<(string Id, int FileType)>();
            if (detail["children"] is JsonArray arr)
            {
                foreach (var child in arr)
                {
                    var cid = child?["publishedfileid"]?.ToString();
                    if (string.IsNullOrWhiteSpace(cid)) continue;
                    int ft = child?["filetype"]?.GetValue<int>() ?? 0;
                    list.Add((cid, ft));
                }
            }
            return list;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}