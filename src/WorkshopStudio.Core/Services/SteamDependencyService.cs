using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using BrotatoModCli;
using WorkshopStudio.Core.Infrastructure;

namespace WorkshopStudio.Core.Services;

public sealed record DependencyResolutionResult(
    List<string> OrderedInstallTargets,
    List<string> DisabledDependenciesToEnable);

public static class SteamDependencyService
{
    private static readonly ConcurrentDictionary<string, List<string>> RequiredItemsCache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<DependencyResolutionResult> ExpandTargetsAndDependenciesAsync(
        IEnumerable<string> rawTargets,
        bool expandCollections,
        IReadOnlySet<string>? allInstalledIds = null,
        IReadOnlySet<string>? enabledIds = null,
        IProgress<string>? progress = null,
        Action<IEnumerable<RichWorkshopMetadata>>? onFetched = null,
        CancellationToken ct = default)
    {
        var baseTargets = expandCollections
            ? await SteamCollectionService.ExpandTargetsAsync(rawTargets, progress, onFetched, ct)
            : rawTargets.Select(t => t.Trim().Trim('"')).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var explicitWsIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in baseTargets)
        {
            if (WorkshopDownloader.TryExtractWorkshopId(t, out var id))
                explicitWsIds.Add(id);
        }

        if (explicitWsIds.Count == 0)
            return new DependencyResolutionResult(baseTargets, new List<string>());

        // Graph: parentId -> list of direct required Steam IDs
        var depsGraph = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var discoveredDepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var probed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var frontier = new Queue<(string Id, int Depth)>();

        foreach (var id in explicitWsIds)
        {
            if (probed.Add(id)) frontier.Enqueue((id, 0));
        }

        bool rateLimited = false;
        int totalProbed = 0;

        while (frontier.Count > 0 && !rateLimited && totalProbed < 60)
        {
            ct.ThrowIfCancellationRequested();
            var batch = new List<(string Id, int Depth)>();
            while (frontier.Count > 0 && batch.Count < 4 && totalProbed < 60)
            {
                batch.Add(frontier.Dequeue());
                totalProbed++;
            }

            var tasks = batch.Select(async item =>
            {
                var (reqIds, hit429) = await FetchDirectRequiredIdsAsync(item.Id, ct);
                return (item.Id, item.Depth, reqIds, hit429);
            }).ToList();

            var results = await Task.WhenAll(tasks);
            foreach (var (id, depth, reqIds, hit429) in results)
            {
                if (hit429)
                {
                    rateLimited = true;
                    continue;
                }
                if (reqIds.Count == 0) continue;

                depsGraph[id] = reqIds;
                foreach (var depId in reqIds)
                {
                    discoveredDepIds.Add(depId);
                    if (depth < 3 && probed.Add(depId))
                        frontier.Enqueue((depId, depth + 1));
                }
            }
        }

        if (rateLimited)
            progress?.Report("[提示] Steam 网页限流 (429)，已跳过剩余前置探测，直接安装所选 Mod。");

        // Verify newly discovered dependencies via official API (skip deleted/private ones, hydrate titles)
        var unavailableDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var titleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var idsToVerify = discoveredDepIds.Where(d => !explicitWsIds.Contains(d)).ToList();
        if (idsToVerify.Count > 0)
        {
            var report = await SteamWorkshopClient.FetchBatchReportAsync(idsToVerify, onFetched, ct);
            foreach (var kv in report.Found)
                titleMap[kv.Key] = kv.Value.Title;
            foreach (var failId in report.FailedResultCodes.Keys)
            {
                unavailableDeps.Add(failId);
                progress?.Report($"[警告] 前置依赖 {failId} 已在工坊下架或设为私密，跳过自动安装。");
            }
        }

        // Post-order DFS so dependencies always precede dependents
        var ordered = new List<string>();
        var orderedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toEnable = new List<string>();
        var toEnableSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void VisitWorkshopId(string id, bool isExplicitTarget, string? parentId)
        {
            if (visited.Contains(id) || visiting.Contains(id)) return;
            visiting.Add(id);

            if (depsGraph.TryGetValue(id, out var children))
            {
                foreach (var child in children)
                    VisitWorkshopId(child, isExplicitTarget: explicitWsIds.Contains(child), parentId: id);
            }

            visiting.Remove(id);
            visited.Add(id);

            if (!isExplicitTarget)
            {
                if (unavailableDeps.Contains(id)) return;

                bool isInstalled = allInstalledIds?.Contains(id) == true;
                if (isInstalled)
                {
                    bool isEnabled = enabledIds is null || enabledIds.Contains(id);
                    if (!isEnabled && toEnableSet.Add(id))
                    {
                        var depTitle = titleMap.GetValueOrDefault(id, id);
                        progress?.Report($"[前置启用] {depTitle} ({id}) 已在本地但处于禁用状态，将自动启用。");
                        toEnable.Add(id);
                    }
                    return;
                }

                if (orderedSet.Add(id))
                {
                    var depTitle = titleMap.GetValueOrDefault(id, id);
                    progress?.Report($"[前置依赖] {(parentId is not null ? $"#{parentId} 需要 -> " : "")}{depTitle} ({id})");
                    ordered.Add(id);
                }
            }
            else if (orderedSet.Add(id))
            {
                ordered.Add(id);
            }
        }

        foreach (var raw in baseTargets)
        {
            if (WorkshopDownloader.TryExtractWorkshopId(raw, out var wsId))
                VisitWorkshopId(wsId, isExplicitTarget: true, parentId: null);
            else if (orderedSet.Add(raw))
                ordered.Add(raw);
        }

        return new DependencyResolutionResult(ordered, toEnable);
    }

    public static async Task<(List<string> RequiredIds, bool RateLimited)> FetchDirectRequiredIdsAsync(
        string modId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modId) || !Regex.IsMatch(modId, @"^\d+$"))
            return (new List<string>(), false);

        if (RequiredItemsCache.TryGetValue(modId, out var cached))
            return (cached, false);

        var url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={modId}";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            using var resp = await SharedHttp.Quick.SendAsync(req, ct);

            if ((int)resp.StatusCode == 429)
                return (new List<string>(), true);
            if (!resp.IsSuccessStatusCode)
                return (new List<string>(), false);

            var html = await resp.Content.ReadAsStringAsync(ct);
            if (html.Contains("Access Denied", StringComparison.OrdinalIgnoreCase) && !html.Contains("workshopItem", StringComparison.OrdinalIgnoreCase))
                return (new List<string>(), true);

            var block = ExtractRequiredItemsBlock(html);
            var ids = new List<string>();
            if (!string.IsNullOrEmpty(block))
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { modId };
                foreach (Match m in Regex.Matches(block, @"sharedfiles/filedetails/\?id=(\d{5,15})", RegexOptions.IgnoreCase))
                {
                    var reqId = m.Groups[1].Value;
                    if (seen.Add(reqId)) ids.Add(reqId);
                }
            }

            RequiredItemsCache[modId] = ids;
            return (ids, false);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return (new List<string>(), false);
        }
    }

    internal static void CacheRequiredItemsFromHtml(string modId, string html)
    {
        if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(html)) return;
        var block = ExtractRequiredItemsBlock(html);
        var ids = new List<string>();
        if (!string.IsNullOrEmpty(block))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { modId };
            foreach (Match m in Regex.Matches(block, @"sharedfiles/filedetails/\?id=(\d{5,15})", RegexOptions.IgnoreCase))
            {
                var reqId = m.Groups[1].Value;
                if (seen.Add(reqId)) ids.Add(reqId);
            }
        }
        RequiredItemsCache[modId] = ids;
    }

    internal static string? ExtractBalancedDivInner(string html, string startPattern)
    {
        var match = Regex.Match(html, startPattern, RegexOptions.IgnoreCase);
        if (!match.Success) return null;

        int start = match.Index + match.Length;
        int depth = 1;
        var tagRegex = new Regex(@"<(/?)div\b[^>]*>", RegexOptions.IgnoreCase);

        foreach (Match tm in tagRegex.Matches(html, start))
        {
            if (tm.Groups[1].Value == "/") depth--;
            else depth++;

            if (depth == 0)
                return html[start..tm.Index];
        }

        return html.Substring(start, Math.Min(16384, html.Length - start));
    }

    private static string? ExtractRequiredItemsBlock(string html)
    {
        var match = Regex.Match(
            html,
            @"<div\b[^>]*\b(?:class=""[^""]*\brequiredItemsContainer\b[^""]*""[^>]*\bid=""RequiredItems""|id=""RequiredItems""[^>]*\bclass=""[^""]*\brequiredItemsContainer\b[^""]*""|class=""[^""]*\brequiredItemsContainer\b[^""]*"")[^>]*>",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;

        int start = match.Index + match.Length;
        int depth = 1;
        var tagRegex = new Regex(@"<(/?)div\b[^>]*>", RegexOptions.IgnoreCase);

        foreach (Match tm in tagRegex.Matches(html, start))
        {
            if (tm.Groups[1].Value == "/") depth--;
            else depth++;

            if (depth == 0)
                return html[start..tm.Index];
        }

        return html.Substring(start, Math.Min(16384, html.Length - start));
    }
}