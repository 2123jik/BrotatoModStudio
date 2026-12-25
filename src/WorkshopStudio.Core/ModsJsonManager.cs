using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrotatoModCli;

public static class ModsJsonManager
{
    private static readonly object IoSync = new();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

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

    public static JsonObject Load(string modsJsonPath)
    {
        lock (IoSync)
        {
            return LoadCore(modsJsonPath);
        }
    }

    public static bool TryValidate(string modsJsonPath, out JsonObject? root, out string? error)
    {
        root = null;
        error = null;
        if (!File.Exists(modsJsonPath))
        {
            error = "mods.json 不存在";
            return false;
        }

        try
        {
            root = Load(modsJsonPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void Save(string modsJsonPath, JsonObject root, string? backupDir = null)
    {
        lock (IoSync)
        {
            SaveCore(modsJsonPath, root, backupDir);
        }
    }

    public static void UpsertMod(
        string modsJsonPath,
        string modId,
        string title,
        string primaryFilename,
        long fileSize,
        long? timeCreated = null,
        long? timeUpdated = null,
        JsonObject? preservedEntry = null,
        string? backupDir = null)
    {
        lock (IoSync)
        {
            var root = LoadCore(modsJsonPath);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            JsonObject entry;
            if (preservedEntry is not null)
                entry = preservedEntry.DeepClone().AsObject();
            else if (root[modId] is JsonObject existing)
                entry = existing.DeepClone().AsObject();
            else
                entry = new JsonObject();

            entry["title"] = title;
            entry["primary_filename"] = primaryFilename;
            entry["total_files_sizes"] = fileSize;
            if (entry["time_added"] is null) entry["time_added"] = now;
            entry["time_created"] = timeCreated ?? entry["time_created"]?.GetValue<long>() ?? now;
            entry["time_updated"] = timeUpdated ?? now;

            root[modId] = entry;
            SaveCore(modsJsonPath, root, backupDir);
        }
    }

    public static bool RemoveMod(
        string modsJsonPath,
        string modId,
        out JsonObject? removedEntry,
        string? backupDir = null)
    {
        lock (IoSync)
        {
            removedEntry = null;
            var root = LoadCore(modsJsonPath);
            if (root[modId] is JsonObject existing)
                removedEntry = existing.DeepClone().AsObject();

            if (!root.Remove(modId)) return false;
            SaveCore(modsJsonPath, root, backupDir);
            return true;
        }
    }

    public static string? RestoreBackup(string modsJsonPath, string? backupDir, bool useOriginal)
    {
        lock (IoSync)
        {
            string? sourceBackup = null;
            var origBakPath = modsJsonPath + ".bak";

            if (useOriginal)
            {
                if (File.Exists(origBakPath)) sourceBackup = origBakPath;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(backupDir) && Directory.Exists(backupDir))
                {
                    sourceBackup = Directory.GetFiles(backupDir, "mods_*.json")
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                }
                sourceBackup ??= File.Exists(origBakPath) ? origBakPath : null;
            }

            if (sourceBackup is null) return null;

            if (File.Exists(modsJsonPath) && !string.IsNullOrWhiteSpace(backupDir))
            {
                Directory.CreateDirectory(backupDir);
                var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                File.Copy(modsJsonPath, Path.Combine(backupDir, $"mods_before_restore_{ts}.json"), overwrite: true);
            }

            var tempPath = modsJsonPath + ".tmp";
            File.Copy(sourceBackup, tempPath, overwrite: true);
            File.Move(tempPath, modsJsonPath, overwrite: true);
            return sourceBackup;
        }
    }

    private static JsonObject LoadCore(string modsJsonPath)
    {
        if (!File.Exists(modsJsonPath)) return new JsonObject();
        var text = File.ReadAllText(modsJsonPath, Encoding.UTF8).Trim();
        if (string.IsNullOrEmpty(text)) return new JsonObject();

        var node = JsonNode.Parse(text, documentOptions: ParseOptions);
        if (node is JsonObject obj) return obj;
        throw new InvalidDataException($"mods.json 格式不是 JSON 对象: {modsJsonPath}");
    }

    private static void SaveCore(string modsJsonPath, JsonObject root, string? backupDir)
    {
        var dir = Path.GetDirectoryName(modsJsonPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var origBakPath = modsJsonPath + ".bak";
        if (File.Exists(modsJsonPath) && !File.Exists(origBakPath))
            File.Copy(modsJsonPath, origBakPath);

        if (File.Exists(modsJsonPath) && !string.IsNullOrWhiteSpace(backupDir))
        {
            Directory.CreateDirectory(backupDir);
            var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            File.Copy(modsJsonPath, Path.Combine(backupDir, $"mods_{ts}.json"), overwrite: true);
        }

        var tempPath = modsJsonPath + ".tmp";
        File.WriteAllText(tempPath, root.ToJsonString(JsonOptions), Utf8NoBom);
        File.Move(tempPath, modsJsonPath, overwrite: true);
    }
}