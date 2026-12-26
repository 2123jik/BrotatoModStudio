using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WorkshopStudio.Core.Infrastructure;

namespace WorkshopStudio.Core.Services;

public sealed class ModInstanceProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Default";
    public string Notes { get; set; } = "";
    public string? SourceCollectionId { get; set; }
    public string? CoverUrl { get; set; }
    public List<string> EnabledModIds { get; set; } = new();
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public long UpdatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}

public sealed class GameInstancesStore
{
    public string GameRootDir { get; set; } = "";
    public string AppId { get; set; } = "";
    public string ActiveInstanceId { get; set; } = "";
    public List<ModInstanceProfile> Instances { get; set; } = new();
}

public sealed record ImportedInstanceSpec(
    string Name,
    string Notes,
    string? SourceCollectionId,
    string? AppId,
    List<string> ModIds);

public static class ModInstanceService
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string InstancesDir => Path.Combine(StudioPaths.AppDataDir, "instances");

    private static string GetStorePath(string gameRootDir, string appId)
    {
        var norm = Path.GetFullPath(gameRootDir).TrimEnd('\\', '/').ToLowerInvariant() + "|" + appId;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)))[..16].ToLowerInvariant();
        return Path.Combine(InstancesDir, $"{hash}.json");
    }

    public static GameInstancesStore LoadOrInitialize(
        string gameRootDir,
        string appId,
        IEnumerable<string> currentlyEnabledModIds,
        string defaultName = "默认实例")
    {
        lock (Sync)
        {
            var path = GetStorePath(gameRootDir, appId);
            GameInstancesStore? store = null;

            if (File.Exists(path))
            {
                try { store = JsonSerializer.Deserialize<GameInstancesStore>(File.ReadAllText(path, Encoding.UTF8)); }
                catch { store = null; }
            }

            if (store is null || store.Instances.Count == 0)
            {
                var def = new ModInstanceProfile
                {
                    Name = defaultName,
                    EnabledModIds = currentlyEnabledModIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                };
                store = new GameInstancesStore
                {
                    GameRootDir = gameRootDir,
                    AppId = appId,
                    ActiveInstanceId = def.Id,
                    Instances = new List<ModInstanceProfile> { def }
                };
                SaveCore(path, store);
                return store;
            }

            if (string.IsNullOrWhiteSpace(store.ActiveInstanceId) ||
                !store.Instances.Any(i => i.Id.Equals(store.ActiveInstanceId, StringComparison.OrdinalIgnoreCase)))
            {
                store.ActiveInstanceId = store.Instances[0].Id;
                SaveCore(path, store);
            }

            return store;
        }
    }

    public static void Save(GameInstancesStore store)
    {
        lock (Sync)
        {
            var path = GetStorePath(store.GameRootDir, store.AppId);
            SaveCore(path, store);
        }
    }

    public static void UpdateActiveEnabledDelta(
        string gameRootDir,
        string appId,
        IEnumerable<string>? addedIds,
        IEnumerable<string>? removedIds)
    {
        lock (Sync)
        {
            var path = GetStorePath(gameRootDir, appId);
            if (!File.Exists(path)) return;

            GameInstancesStore? store;
            try { store = JsonSerializer.Deserialize<GameInstancesStore>(File.ReadAllText(path, Encoding.UTF8)); }
            catch { return; }
            if (store is null) return;

            var active = store.Instances.FirstOrDefault(i => i.Id.Equals(store.ActiveInstanceId, StringComparison.OrdinalIgnoreCase));
            if (active is null) return;

            var set = new HashSet<string>(active.EnabledModIds, StringComparer.OrdinalIgnoreCase);
            if (addedIds is not null)
                foreach (var id in addedIds) if (!string.IsNullOrWhiteSpace(id)) set.Add(id);
            if (removedIds is not null)
                foreach (var id in removedIds) set.Remove(id);

            active.EnabledModIds = set.ToList();
            active.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            SaveCore(path, store);
        }
    }

    public static ModInstanceProfile CreateInstance(
        string gameRootDir,
        string appId,
        IEnumerable<string> currentlyEnabledModIds,
        string name,
        string notes,
        string? sourceCollectionId,
        string? coverUrl,
        IEnumerable<string> enabledModIds,
        bool setAsActive = true)
    {
        lock (Sync)
        {
            var store = LoadOrInitialize(gameRootDir, appId, currentlyEnabledModIds);
            var profile = new ModInstanceProfile
            {
                Name = string.IsNullOrWhiteSpace(name) ? "New Instance" : name.Trim(),
                Notes = notes.Trim(),
                SourceCollectionId = string.IsNullOrWhiteSpace(sourceCollectionId) ? null : sourceCollectionId.Trim(),
                CoverUrl = string.IsNullOrWhiteSpace(coverUrl) ? null : coverUrl.Trim(),
                EnabledModIds = enabledModIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            };
            store.Instances.Add(profile);
            if (setAsActive) store.ActiveInstanceId = profile.Id;
            SaveCore(GetStorePath(gameRootDir, appId), store);
            return profile;
        }
    }

    public static void SetActiveInstanceId(string gameRootDir, string appId, string instanceId)
    {
        lock (Sync)
        {
            var path = GetStorePath(gameRootDir, appId);
            if (!File.Exists(path)) return;
            var store = JsonSerializer.Deserialize<GameInstancesStore>(File.ReadAllText(path, Encoding.UTF8));
            if (store is null) return;
            if (store.Instances.Any(i => i.Id.Equals(instanceId, StringComparison.OrdinalIgnoreCase)))
            {
                store.ActiveInstanceId = instanceId;
                SaveCore(path, store);
            }
        }
    }

    public static void RenameInstance(string gameRootDir, string appId, string instanceId, string newName, string? newNotes = null)
    {
        lock (Sync)
        {
            var path = GetStorePath(gameRootDir, appId);
            if (!File.Exists(path)) return;
            var store = JsonSerializer.Deserialize<GameInstancesStore>(File.ReadAllText(path, Encoding.UTF8));
            var target = store?.Instances.FirstOrDefault(i => i.Id.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
            if (store is null || target is null) return;

            target.Name = newName.Trim();
            if (newNotes is not null) target.Notes = newNotes.Trim();
            target.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            SaveCore(path, store);
        }
    }

    public static bool DeleteInstance(string gameRootDir, string appId, string instanceId)
    {
        lock (Sync)
        {
            var path = GetStorePath(gameRootDir, appId);
            if (!File.Exists(path)) return false;
            var store = JsonSerializer.Deserialize<GameInstancesStore>(File.ReadAllText(path, Encoding.UTF8));
            if (store is null || store.Instances.Count <= 1) return false;

            int removed = store.Instances.RemoveAll(i => i.Id.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;
            if (store.ActiveInstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
                store.ActiveInstanceId = store.Instances[0].Id;

            SaveCore(path, store);
            return true;
        }
    }

    public static string ExportInstanceJson(ModInstanceProfile profile, string appId, IReadOnlyDictionary<string, string> titles)
    {
        var modsArr = new JsonArray();
        foreach (var id in profile.EnabledModIds)
        {
            modsArr.Add(new JsonObject
            {
                ["modId"] = id,
                ["title"] = titles.TryGetValue(id, out var t) ? t : id
            });
        }

        var obj = new JsonObject
        {
            ["format"] = "WorkshopStudio.Modpack.v1",
            ["name"] = profile.Name,
            ["notes"] = profile.Notes,
            ["appId"] = appId,
            ["sourceCollectionId"] = profile.SourceCollectionId,
            ["mods"] = modsArr
        };
        return obj.ToJsonString(JsonOpts);
    }

    public static ImportedInstanceSpec ImportInstanceJson(string jsonText)
    {
        var root = JsonNode.Parse(jsonText)?.AsObject()
            ?? throw new InvalidDataException("无效的实例 JSON 文件。");

        var name = root["name"]?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = "Imported Modpack";
        var notes = root["notes"]?.ToString() ?? "";
        var colId = root["sourceCollectionId"]?.ToString();
        var appId = root["appId"]?.ToString();

        var modIds = new List<string>();
        if (root["mods"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var id = item is JsonObject o ? o["modId"]?.ToString() : item?.ToString();
                if (!string.IsNullOrWhiteSpace(id)) modIds.Add(id.Trim());
            }
        }
        else if (root["enabledModIds"] is JsonArray arr2)
        {
            foreach (var item in arr2)
            {
                var id = item?.ToString();
                if (!string.IsNullOrWhiteSpace(id)) modIds.Add(id.Trim());
            }
        }

        return new ImportedInstanceSpec(name, notes, colId, appId, modIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static void SaveCore(string path, GameInstancesStore store)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(store, JsonOpts), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}