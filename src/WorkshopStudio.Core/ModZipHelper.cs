using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrotatoModCli;

public sealed record ModManifestInfo(
    string Name,
    string Namespace,
    string Version,
    List<string> Dependencies,
    List<string> CompatibleGameVersions,
    List<string> CompatibleModLoaderVersions)
{
    public string FullId => string.IsNullOrEmpty(Namespace) ? Name : $"{Namespace}-{Name}";
}

public static class ModZipHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>
    /// 标准化 Mod 压缩包：确保顶层包含 mods-unpacked/<Namespace-Name>/manifest.json
    /// 支持输入：标准 zip、GitHub 源码 zip（多套一层目录）、或本地文件夹
    /// </summary>
    public static (string PreparedZipPath, ModManifestInfo? Manifest, bool IsTempFile) PrepareZip(string sourcePath)
    {
        if (Directory.Exists(sourcePath))
        {
            var tempZip = Path.Combine(Path.GetTempPath(), $"brotato_pack_{Guid.NewGuid():N}.zip");
            ZipFile.CreateFromDirectory(sourcePath, tempZip, CompressionLevel.Optimal, includeBaseDirectory: false);
            var (normalized, manifest, _) = NormalizeZip(tempZip);
            if (normalized != tempZip) File.Delete(tempZip);
            return (normalized, manifest, true);
        }

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"找不到 Mod 文件或目录: {sourcePath}");

        return NormalizeZip(sourcePath);
    }

    private static (string ZipPath, ModManifestInfo? Manifest, bool IsTempFile) NormalizeZip(string zipPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();

        // 1. 已经是标准结构: mods-unpacked/<ModDir>/manifest.json
        var stdManifest = entries.FirstOrDefault(e =>
            NormalizeEntryPath(e.FullName).StartsWith("mods-unpacked/", StringComparison.OrdinalIgnoreCase) &&
            e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));

        if (stdManifest is not null)
            return (zipPath, ReadManifest(stdManifest), false);

        // 2. GitHub 下载常见结构: Repo-main/mods-unpacked/<ModDir>/manifest.json
        var nestedManifest = entries.FirstOrDefault(e =>
            NormalizeEntryPath(e.FullName).Contains("/mods-unpacked/", StringComparison.OrdinalIgnoreCase) &&
            e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));

        if (nestedManifest is not null)
        {
            var norm = NormalizeEntryPath(nestedManifest.FullName);
            var idx = norm.IndexOf("/mods-unpacked/", StringComparison.OrdinalIgnoreCase);
            var stripPrefix = norm[..(idx + 1)];
            var manifest = ReadManifest(nestedManifest);
            var repacked = RepackZip(archive, stripPrefix, addPrefix: "");
            return (repacked, manifest, true);
        }

        // 3. 缺了 mods-unpacked 壳层: <Author-Mod>/manifest.json 或直接根目录 manifest.json
        var rootManifest = entries.FirstOrDefault(e =>
            e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));

        if (rootManifest is not null)
        {
            var manifest = ReadManifest(rootManifest);
            var norm = NormalizeEntryPath(rootManifest.FullName);
            var slashCount = norm.Count(c => c == '/');

            string stripPrefix = "";
            string addPrefix;
            if (slashCount == 0)
            {
                var folderName = manifest?.FullId ?? Path.GetFileNameWithoutExtension(zipPath);
                addPrefix = $"mods-unpacked/{folderName}/";
            }
            else if (slashCount == 1)
            {
                addPrefix = "mods-unpacked/";
            }
            else
            {
                // Strip extra outer wrapper folders so result is mods-unpacked/<ModDir>/manifest.json
                var keepFrom = norm.LastIndexOf('/', norm.Length - "manifest.json".Length - 2);
                stripPrefix = keepFrom >= 0 ? norm[..(keepFrom + 1)] : "";
                addPrefix = "mods-unpacked/";
            }

            var repacked = RepackZip(archive, stripPrefix, addPrefix);
            return (repacked, manifest, true);
        }

        return (zipPath, null, false);
    }

    public static ModManifestInfo? TryReadManifestFromZip(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(e =>
                e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
            return entry is null ? null : ReadManifest(entry);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 安全修补 manifest.json 兼容版本：
    /// - 已包含目标版本时默认跳过（除非 force=true）
    /// - 追加版本号而非清空原有列表
    /// - 覆盖前自动备份原 zip
    /// </summary>
    public static int PatchManifestCompatibility(
        string zipPath,
        string? gameVersion,
        string? modLoaderVersion,
        bool force = false,
        string? backupDir = null)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"brotato_compat_{Guid.NewGuid():N}.zip");
        int patchedCount = 0;

        try
        {
            using (var src = ZipFile.OpenRead(zipPath))
            using (var dst = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var entry in src.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var normalizedName = NormalizeEntryPath(entry.FullName);
                    var newEntry = dst.CreateEntry(normalizedName, CompressionLevel.Optimal);

                    if (entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                    {
                        string rawText;
                        using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
                            rawText = sr.ReadToEnd();

                        JsonObject? node = null;
                        try
                        {
                            node = JsonNode.Parse(rawText, documentOptions: ParseOptions)?.AsObject();
                        }
                        catch
                        {
                            node = null;
                        }

                        if (node is not null)
                        {
                            var godotNode = node["extra"]?["godot"] as JsonObject ?? node;
                            bool changed = false;

                            if (!string.IsNullOrWhiteSpace(gameVersion))
                                changed |= EnsureVersionPresent(godotNode, "compatible_game_version", gameVersion, force);

                            if (!string.IsNullOrWhiteSpace(modLoaderVersion))
                                changed |= EnsureVersionPresent(godotNode, "compatible_mod_loader_version", modLoaderVersion, force);

                            if (changed)
                            {
                                using var sw = new StreamWriter(newEntry.Open(), new UTF8Encoding(false));
                                sw.Write(node.ToJsonString(JsonOptions));
                                patchedCount++;
                                continue;
                            }
                        }
                    }

                    using var sIn = entry.Open();
                    using var sOut = newEntry.Open();
                    sIn.CopyTo(sOut);
                }
            }

            if (patchedCount > 0)
            {
                if (!string.IsNullOrWhiteSpace(backupDir))
                {
                    Directory.CreateDirectory(backupDir);
                    File.Copy(zipPath, Path.Combine(backupDir, Path.GetFileName(zipPath)), overwrite: true);
                }
                File.Move(tempZip, zipPath, overwrite: true);
            }
            else if (File.Exists(tempZip))
            {
                File.Delete(tempZip);
            }

            return patchedCount;
        }
        catch
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            throw;
        }
    }

    private static bool EnsureVersionPresent(JsonObject obj, string key, string version, bool force)
    {
        if (obj[key] is JsonArray existing)
        {
            var values = existing.Select(x => x?.ToString() ?? "").ToList();
            if (!force && values.Contains(version, StringComparer.OrdinalIgnoreCase))
                return false;

            if (force)
            {
                obj[key] = new JsonArray(JsonValue.Create(version));
                return true;
            }

            existing.Add(JsonValue.Create(version));
            return true;
        }

        if (obj.ContainsKey(key) || obj.ContainsKey("compatible_game_version") || obj.ContainsKey("compatible_mod_loader_version"))
        {
            obj[key] = new JsonArray(JsonValue.Create(version));
            return true;
        }

        return false;
    }

    public static string GenerateDeterministicLocalId(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToLowerInvariant()));
        uint val = BitConverter.ToUInt32(hash, 0) % 100_000_000;
        return (1_900_000_000 + val).ToString();
    }

    private static string RepackZip(ZipArchive src, string stripPrefix, string addPrefix)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"brotato_norm_{Guid.NewGuid():N}.zip");
        using (var dst = ZipFile.Open(tempZip, ZipArchiveMode.Create))
        {
            foreach (var entry in src.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var norm = NormalizeEntryPath(entry.FullName);

                if (!string.IsNullOrEmpty(stripPrefix))
                {
                    if (!norm.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    norm = norm[stripPrefix.Length..];
                }

                var targetName = addPrefix + norm;
                if (string.IsNullOrWhiteSpace(targetName)) continue;

                var newEntry = dst.CreateEntry(targetName, CompressionLevel.Optimal);
                using var sIn = entry.Open();
                using var sOut = newEntry.Open();
                sIn.CopyTo(sOut);
            }
        }
        return tempZip;
    }

    private static string NormalizeEntryPath(string p) => p.Replace('\\', '/').TrimStart('/');

    private static ModManifestInfo? ReadManifest(ZipArchiveEntry entry)
    {
        try
        {
            using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
            var json = JsonNode.Parse(sr.ReadToEnd(), documentOptions: ParseOptions)?.AsObject();
            if (json is null) return null;

            var name = json["name"]?.GetValue<string>() ?? "Unknown";
            var ns = json["namespace"]?.GetValue<string>() ?? "";
            var ver = json["version_number"]?.GetValue<string>() ?? "0.0.0";
            var deps = ReadStringArray(json["dependencies"]);

            var godot = json["extra"]?["godot"] as JsonObject ?? json;
            var gameVers = ReadStringArray(godot["compatible_game_version"]);
            var mlVers = ReadStringArray(godot["compatible_mod_loader_version"]);

            return new ModManifestInfo(name, ns, ver, deps, gameVers, mlVers);
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ReadStringArray(JsonNode? node)
    {
        if (node is not JsonArray arr) return new List<string>();
        return arr.Select(x => x?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
    }
}