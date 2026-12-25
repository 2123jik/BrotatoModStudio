using System.Text.RegularExpressions;
using BrotatoModCli;

namespace WorkshopStudio.Core.Backends;

public static class BackendDetectionHelpers
{
    public static bool IsBepInExInstalled(string rootDir)
    {
        bool hasCore = Directory.Exists(Path.Combine(rootDir, "BepInEx", "core"));
        bool hasDoorstop = File.Exists(Path.Combine(rootDir, "winhttp.dll")) || File.Exists(Path.Combine(rootDir, "version.dll"));
        return hasCore && hasDoorstop;
    }

    public static bool HasActiveWorkshopMods(string rootDir)
    {
        var ws = GamePaths.TryResolveFromAnyPath(rootDir);
        if (ws is null) return false;
        if (ws.AppId == "1942280") return true;
        if (File.Exists(ws.ModsJsonPath) && new FileInfo(ws.ModsJsonPath).Length > 10) return true;
        if (Directory.Exists(ws.WorkshopContentDir) && Directory.EnumerateDirectories(ws.WorkshopContentDir).Any()) return true;
        return false;
    }

    public static bool Is64BitPe(string exePath)
    {
        try
        {
            using var fs = File.OpenRead(exePath);
            using var br = new BinaryReader(fs);
            if (br.ReadUInt16() != 0x5A4D) return false;
            fs.Seek(0x3C, SeekOrigin.Begin);
            var peOffset = br.ReadInt32();
            fs.Seek(peOffset + 4, SeekOrigin.Begin);
            return br.ReadUInt16() == 0x8664;
        }
        catch { return false; }
    }

    public static string? FindDirectoryContaining(string startDir, Func<string, bool> predicate)
    {
        if (predicate(startDir)) return startDir;
        try { foreach (var sub in Directory.GetDirectories(startDir)) if (predicate(sub)) return sub; } catch { }
        var cur = new DirectoryInfo(startDir).Parent;
        for (int i = 0; i < 3 && cur is not null; i++, cur = cur.Parent)
            if (predicate(cur.FullName)) return cur.FullName;
        return null;
    }

    public static string? FindMainExe(string dir)
    {
        var ignore = new[] { "unins", "crash", "unitycrash", "redist", "setup" };
        return Directory.GetFiles(dir, "*.exe")
            .Where(f => !ignore.Any(k => Path.GetFileNameWithoutExtension(f).Contains(k, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
    }

    public static string? TryReadSteamAppId(string dir)
    {
        var p = Path.Combine(dir, "steam_appid.txt");
        if (!File.Exists(p)) return null;
        var m = Regex.Match(File.ReadAllText(p), @"\b(\d{4,10})\b");
        return m.Success ? m.Groups[1].Value : null;
    }
}