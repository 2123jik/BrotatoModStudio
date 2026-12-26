using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrotatoModCli;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

internal static class ModBackendHelpers
{
    public static void EnsureGameNotRunning(GameSession session, bool force, IProgress<string>? progress = null)
    {
        var running = session.GetRunningProcesses();
        if (running.Count == 0) return;
        var list = string.Join(", ", running);
        if (force) { progress?.Report($"[警告] 游戏运行中 ({list})，已强制继续。"); return; }
        throw new InvalidOperationException($"检测到游戏正在运行 ({list})，请先退出游戏。");
    }

    public static void LaunchStandard(GameSession session, IProgress<string>? progress = null)
    {
        if (session.LauncherExePath is null || !File.Exists(session.LauncherExePath))
            throw new FileNotFoundException("未找到游戏启动程序。");
        progress?.Report($"正在启动: {session.LauncherExePath}");
        Process.Start(new ProcessStartInfo
        {
            FileName = session.LauncherExePath,
            WorkingDirectory = Path.GetDirectoryName(session.LauncherExePath)!,
            UseShellExecute = true
        });
    }

    public static void ValidatePackageSafety(string sourcePath, bool isDir, bool force, bool allowDll, IProgress<string>? progress)
    {
        var policy = ModEngine.SafetyPolicyProvider();
        if (!policy.Enabled || policy.BlockedExtensions.Count == 0) return;

        var blocked = new HashSet<string>(
            policy.BlockedExtensions.Select(e => e.StartsWith('.') ? e : "." + e),
            StringComparer.OrdinalIgnoreCase);
        if (allowDll) blocked.Remove(".dll");
        if (blocked.Count == 0) return;

        var hits = new List<string>();
        try
        {
            if (isDir)
            {
                hits.AddRange(Directory.GetFiles(sourcePath, "*", SearchOption.AllDirectories)
                    .Where(f => blocked.Contains(Path.GetExtension(f)))
                    .Select(f => Path.GetRelativePath(sourcePath, f)));
            }
            else if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(sourcePath);
                hits.AddRange(archive.Entries
                    .Where(e => !string.IsNullOrEmpty(e.Name) && blocked.Contains(Path.GetExtension(e.Name)))
                    .Select(e => e.FullName));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new InvalidDataException($"无法读取 Mod 文件（可能已损坏或被占用）: {ex.Message}", ex);
        }

        if (hits.Count == 0) return;
        var list = string.Join(", ", hits.Take(5));
        if (force) { progress?.Report($"[安全警告] 忽略拦截 ({list})"); return; }
        throw new InvalidOperationException($"安全拦截：检测到可疑文件 ({list})，已阻止安装。");
    }

    public static ModManifestInfo? TryReadManifestFromDir(string dir)
    {
        try
        {
            var f = Directory.GetFiles(dir, "manifest.json", SearchOption.AllDirectories).FirstOrDefault();
            if (f is null) return null;
            var json = JsonNode.Parse(File.ReadAllText(f, Encoding.UTF8))?.AsObject();
            if (json is null) return null;
            var godot = json["extra"]?["godot"] as JsonObject ?? json;
            return new ModManifestInfo(
                json["name"]?.ToString() ?? "Unknown",
                json["namespace"]?.ToString() ?? "",
                json["version_number"]?.ToString() ?? "0.0.0",
                ReadArr(json["dependencies"]),
                ReadArr(godot["compatible_game_version"]),
                ReadArr(godot["compatible_mod_loader_version"]));
        }
        catch { return null; }
    }

    public static LocalModExtras ReadLocalModExtras(string inspectDir, string primaryFull)
    {
        string desc = "", web = "";
        int fileCount = 0;
        try
        {
            if (!string.IsNullOrEmpty(primaryFull) && File.Exists(primaryFull) && primaryFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(primaryFull);
                var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                fileCount = entries.Count;
                var manEntry = entries.FirstOrDefault(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
                if (manEntry is not null)
                {
                    using var sr = new StreamReader(manEntry.Open(), Encoding.UTF8);
                    var j = JsonNode.Parse(sr.ReadToEnd())?.AsObject();
                    desc = j?["description"]?.ToString() ?? "";
                    web = j?["website_url"]?.ToString() ?? "";
                }
            }
            else
            {
                var files = Directory.GetFiles(inspectDir, "*", SearchOption.AllDirectories);
                fileCount = files.Length;
                var manFile = files.FirstOrDefault(f => Path.GetFileName(f).Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
                if (manFile is not null)
                {
                    var j = JsonNode.Parse(File.ReadAllText(manFile, Encoding.UTF8))?.AsObject();
                    desc = j?["description"]?.ToString() ?? "";
                    web = j?["website_url"]?.ToString() ?? "";
                }
            }
        }
        catch { }
        return new LocalModExtras(desc, web, fileCount, "");
    }

    public static List<string> ReadArr(JsonNode? n)
        => n is JsonArray arr ? arr.Select(x => x?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList() : new List<string>();

    public static long TryReadLong(JsonNode? n)
        => n is not null && long.TryParse(n.ToString(), out var v) ? v : 0;

    public static void WriteTrashMeta(string trashEntry, string modId, JsonObject? entry, string reason)
    {
        var meta = new JsonObject
        {
            ["mod_id"] = modId,
            ["title"] = entry?["title"]?.ToString() ?? modId,
            ["reason"] = reason,
            ["removed_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["mods_json_entry"] = entry?.DeepClone()
        };
        File.WriteAllText(
            Path.Combine(trashEntry, "meta.json"),
            meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
            new UTF8Encoding(false));
    }

    public static (string? ModId, string? Title, string? Reason, JsonObject? Entry) ReadTrashMeta(string dir)
    {
        var p = Path.Combine(dir, "meta.json");
        if (!File.Exists(p)) return (null, null, null, null);
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(p))?.AsObject();
            return (o?["mod_id"]?.ToString(), o?["title"]?.ToString(), o?["reason"]?.ToString(), o?["mods_json_entry"] as JsonObject);
        }
        catch { return (null, null, null, null); }
    }
}