using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrotatoModCli;

public static class ModsJsonManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static JsonObject Load(string modsJsonPath)
    {
        if (!File.Exists(modsJsonPath)) return new JsonObject();

        var text = File.ReadAllText(modsJsonPath).Trim();
        if (string.IsNullOrEmpty(text)) return new JsonObject();

        var node = JsonNode.Parse(text);
        if (node is JsonObject obj) return obj;

        throw new InvalidDataException($"mods.json 格式不是 JSON 对象: {modsJsonPath}");
    }

    public static void Save(string modsJsonPath, JsonObject root)
    {
        var bakPath = modsJsonPath + ".bak";
        if (File.Exists(modsJsonPath) && !File.Exists(bakPath))
        {
            File.Copy(modsJsonPath, bakPath);
        }

        File.WriteAllText(modsJsonPath, root.ToJsonString(JsonOptions));
    }

    public static void UpsertMod(
        string modsJsonPath,
        string modId,
        string title,
        string primaryFilename,
        long fileSize,
        long? timeCreated = null,
        long? timeUpdated = null)
    {
        var root = Load(modsJsonPath);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var entry = new JsonObject
        {
            ["title"] = title,
            ["primary_filename"] = primaryFilename,
            ["total_files_sizes"] = fileSize,
            ["time_added"] = now,
            ["time_created"] = timeCreated ?? now,
            ["time_updated"] = timeUpdated ?? now
        };

        root[modId] = entry;
        Save(modsJsonPath, root);
    }

    public static bool RemoveMod(string modsJsonPath, string modId)
    {
        var root = Load(modsJsonPath);
        if (!root.Remove(modId)) return false;
        Save(modsJsonPath, root);
        return true;
    }
}