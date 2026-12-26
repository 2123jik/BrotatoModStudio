using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

public sealed class TerrariaHandler : IModBackendHandler
{
    public GameBackendKind Kind => GameBackendKind.TerrariaTModLoader;

    public List<InstalledModInfo> GetInstalledMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        if (!Directory.Exists(session.PrimaryModsDir)) return list;

        var enabledSet = ReadEnabledSet(session.PrimaryModsDir);
        var sourceMap = LoadTmodSourceMap();

        foreach (var file in Directory.GetFiles(session.PrimaryModsDir, "*.tmod"))
        {
            var modName = Path.GetFileNameWithoutExtension(file);
            var fi = new FileInfo(file);
            var mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
            var tmlVer = TryReadTmodHeaderVersion(file);
            var mappedId = sourceMap.TryGetValue(modName, out var wsId) ? wsId : modName;

            list.Add(new InstalledModInfo(
                mappedId, modName, fi.Name, fi.Length, fi.Length, mtime, mtime, mtime,
                true, true, true, true, file, session.SecondaryModsDir ?? "",
                null, new LocalModExtras("", "", 1, ""),
                IsEnabled: enabledSet.Contains(modName),
                SourceOverride: sourceMap.ContainsKey(modName) ? "Workshop" : "tModLoader",
                CompatOverride: tmlVer is not null ? $"tML {tmlVer}" : "tModLoader"));
        }
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, ModInstallOptions options, IProgress<string>? progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(session.PrimaryModsDir);
        string? workshopId = null;
        string sourcePath;
        bool isTemp = false;
        RichWorkshopMetadata? meta = null;

        if (WorkshopDownloader.TryExtractWorkshopId(target, out var wsId))
        {
            workshopId = wsId;
            if (options.Offline)
            {
                sourcePath = WorkshopDownloader.FindCachedSteamCmdFolder("1281930", wsId)
                    ?? throw new FileNotFoundException($"本地缓存未找到: {wsId}");
            }
            else
            {
                meta = await SteamWorkshopClient.FetchRichSingleAsync(wsId, ModEngine.OnWorkshopMetadataFetched, ct);
                (sourcePath, _, isTemp) = await SteamWorkshopClient.DownloadModQuietAsync("1281930", wsId, meta, progress, ct);
            }
        }
        else
        {
            sourcePath = Path.GetFullPath(target.Trim().Trim('"'));
            if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath)) throw new FileNotFoundException($"找不到路径: {sourcePath}");
        }

        try
        {
            return await Task.Run(() =>
            {
                ModBackendHelpers.ValidatePackageSafety(sourcePath, Directory.Exists(sourcePath), options.Force, allowDll: true, progress);
                var candidates = new List<string>();
                var tempExtract = Path.Combine(Path.GetTempPath(), $"tmod_ext_{Guid.NewGuid():N}");
                try
                {
                    if (File.Exists(sourcePath) && sourcePath.EndsWith(".tmod", StringComparison.OrdinalIgnoreCase)) candidates.Add(sourcePath);
                    else if (File.Exists(sourcePath) && sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { ZipFile.ExtractToDirectory(sourcePath, tempExtract, true); candidates.AddRange(Directory.GetFiles(tempExtract, "*.tmod", SearchOption.AllDirectories)); }
                    else if (Directory.Exists(sourcePath)) candidates.AddRange(Directory.GetFiles(sourcePath, "*.tmod", SearchOption.AllDirectories));

                    if (candidates.Count == 0) throw new InvalidDataException("未找到 .tmod 文件。");

                    var newest = candidates.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                        .Select(g => g.OrderByDescending(f => Path.GetDirectoryName(f)).ThenByDescending(File.GetLastWriteTimeUtc).First()).ToList();

                    var enabledSet = ReadEnabledSet(session.PrimaryModsDir);
                    var names = new List<string>();
                    foreach (var tmod in newest)
                    {
                        var name = Path.GetFileNameWithoutExtension(tmod);
                        File.Copy(tmod, Path.Combine(session.PrimaryModsDir, Path.GetFileName(tmod)), true);
                        enabledSet.Add(name);
                        names.Add(name);
                        if (workshopId is not null) SaveTmodSourceMapping(name, workshopId);
                        progress?.Report($"[tModLoader] 已安装 {name}.tmod");
                    }
                    WriteEnabledSet(session.PrimaryModsDir, enabledSet);
                    return (session, workshopId ?? names[0], meta?.Title ?? string.Join(", ", names));
                }
                finally { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); }
            }, ct);
        }
        finally
        {
            if (isTemp) { var d = Directory.Exists(sourcePath) ? sourcePath : Path.GetDirectoryName(sourcePath); if (d is not null && Directory.Exists(d)) Directory.Delete(d, true); }
        }
    }

    public void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        var sourceMap = LoadTmodSourceMap();
        var modName = sourceMap.FirstOrDefault(kv => kv.Value.Equals(modId, StringComparison.OrdinalIgnoreCase)).Key ?? modId;
        var set = ReadEnabledSet(session.PrimaryModsDir);
        if (enable) set.Add(modName); else set.Remove(modName);
        WriteEnabledSet(session.PrimaryModsDir, set);
        progress?.Report($"[tModLoader] {(enable ? "已启用" : "已禁用")}: {modName}");
    }

    public void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null)
    {
        var sourceMap = LoadTmodSourceMap();
        var modName = sourceMap.FirstOrDefault(kv => kv.Value.Equals(modId, StringComparison.OrdinalIgnoreCase)).Key ?? modId;
        SetModEnabled(session, modName, false, force, progress);
        var tmodPath = Path.Combine(session.PrimaryModsDir, modName + ".tmod");
        if (File.Exists(tmodPath)) fileOps.DeleteFile(tmodPath, sendToRecycleBin: true);
        progress?.Report($"[已删除] {modName}.tmod 已移入回收站。");
    }

    public DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        var items = new List<DiagnosticItem>();
        int issues = 0;
        if (!session.HasTmodLoader)
        {
            issues++;
            items.Add(new DiagnosticItem(DiagSeverity.Error, "tModLoader", "未检测到 tModLoader", "原版泰拉瑞亚无法加载 .tmod 文件"));
        }
        else
        {
            items.Add(new DiagnosticItem(DiagSeverity.Ok, "tModLoader", "tModLoader 就绪", session.LauncherExePath ?? ""));
        }
        return new DiagnosticReport(issues, 0, items);
    }

    public void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => ModBackendHelpers.LaunchStandard(session, progress);

    private static Dictionary<string, string> LoadTmodSourceMap()
    {
        try { if (File.Exists(StudioPaths.TmodSourcesFile)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(StudioPaths.TmodSourcesFile)) ?? new(StringComparer.OrdinalIgnoreCase); } catch { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveTmodSourceMapping(string modName, string workshopId)
    {
        try
        {
            Directory.CreateDirectory(StudioPaths.AppDataDir);
            var map = LoadTmodSourceMap();
            map[modName] = workshopId;
            File.WriteAllText(StudioPaths.TmodSourcesFile, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch { }
    }

    private static string? TryReadTmodHeaderVersion(string tmodPath)
    {
        try { using var fs = File.OpenRead(tmodPath); using var br = new BinaryReader(fs, Encoding.UTF8); var m = br.ReadBytes(4); if (m.Length == 4 && m[0] == 'T' && m[1] == 'M' && m[2] == 'O' && m[3] == 'D') return br.ReadString(); } catch { }
        return null;
    }

    private static HashSet<string> ReadEnabledSet(string modsDir)
    {
        var path = Path.Combine(modsDir, "enabled.json");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return set;
        try { if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is JsonArray arr) foreach (var item in arr) if (item?.ToString() is { Length: > 0 } s) set.Add(s); } catch { }
        return set;
    }

    private static void WriteEnabledSet(string modsDir, IEnumerable<string> names)
    {
        Directory.CreateDirectory(modsDir);
        var arr = new JsonArray();
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) arr.Add(n);
        File.WriteAllText(Path.Combine(modsDir, "enabled.json"), arr.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }
}