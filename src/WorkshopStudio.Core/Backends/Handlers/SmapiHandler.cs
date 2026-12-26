using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

public sealed class SmapiHandler : IModBackendHandler
{
    private sealed record SmapiManifest(string Name, string Author, string Version, string Description, string UniqueId, string MinimumApiVersion, string HomepageUrl, List<string> RequiredDeps, bool IsContentPack);

    public GameBackendKind Kind => GameBackendKind.SmapiMods;

    public List<InstalledModInfo> GetInstalledMods(GameSession session)
    {
        var list = new List<InstalledModInfo>();
        Collect(session, session.PrimaryModsDir, isEnabled: true, list);
        if (Directory.Exists(session.DisabledRootDir))
            Collect(session, session.DisabledRootDir, isEnabled: false, list);
        return list.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Collect(GameSession session, string rootDir, bool isEnabled, List<InstalledModInfo> output)
    {
        if (!Directory.Exists(rootDir)) return;
        foreach (var dir in Directory.GetDirectories(rootDir))
        {
            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith("_", StringComparison.OrdinalIgnoreCase)) continue;

            var (size, primary) = FileOps.MeasureDirectory(dir);
            var fileCount = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
            var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir)).ToUnixTimeSeconds();
            var smapi = TryReadSmapiManifest(dir);

            var manifest = smapi is not null
                ? new ModManifestInfo(
                    smapi.Name, smapi.Author, smapi.Version, smapi.RequiredDeps,
                    string.IsNullOrEmpty(smapi.MinimumApiVersion) ? new List<string>() : new List<string> { $"SMAPI {smapi.MinimumApiVersion}" },
                    new List<string>())
                : null;

            output.Add(new InstalledModInfo(
                folderName, smapi?.Name ?? folderName, primary, size, size, mtime, mtime, mtime,
                true, true, true, true, dir, session.SecondaryModsDir ?? "",
                manifest,
                new LocalModExtras(smapi?.Description ?? "", smapi?.HomepageUrl ?? "", fileCount, ""),
                IsEnabled: isEnabled,
                SourceOverride: smapi?.IsContentPack == true ? "ContentPack" : "SMAPI",
                CompatOverride: smapi is not null && !string.IsNullOrEmpty(smapi.MinimumApiVersion) ? $"SMAPI {smapi.MinimumApiVersion}+" : null));
        }
    }

    public Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, ModInstallOptions options, IProgress<string>? progress, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var full = Path.GetFullPath(target.Trim().Trim('"'));
            bool isDir = Directory.Exists(full);
            if (!isDir && !File.Exists(full)) throw new FileNotFoundException($"找不到路径: {full}");

            ModBackendHelpers.ValidatePackageSafety(full, isDir, options.Force, allowDll: true, progress);
            Directory.CreateDirectory(session.PrimaryModsDir);

            var stage = Path.Combine(Path.GetTempPath(), $"smapi_stage_{Guid.NewGuid():N}");
            try
            {
                string inspectRoot;
                if (isDir) inspectRoot = full;
                else if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(stage);
                    ZipFile.ExtractToDirectory(full, stage, true);
                    inspectRoot = stage;
                }
                else throw new InvalidOperationException("星露谷 SMAPI Mod 请提供 .zip 压缩包或解压后的文件夹。");

                var manifestDirs = Directory.GetFiles(inspectRoot, "manifest.json", SearchOption.AllDirectories)
                    .Where(f => !f.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetDirectoryName)
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var modRoots = manifestDirs
                    .Where(d => !manifestDirs.Any(o => !o.Equals(d, StringComparison.OrdinalIgnoreCase) && d.StartsWith(o.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (modRoots.Count == 0) throw new InvalidDataException("包内未找到 SMAPI 的 manifest.json。");

                var names = new List<string>();
                string firstId = "";
                foreach (var modSrc in modRoots)
                {
                    var smapi = TryReadSmapiManifest(modSrc);
                    var folderName = Path.GetFileName(modSrc);
                    if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith("smapi_stage_", StringComparison.OrdinalIgnoreCase))
                        folderName = FileOps.SanitizeFileName(smapi?.Name ?? Path.GetFileNameWithoutExtension(full));
                    if (string.IsNullOrEmpty(firstId)) firstId = folderName;
                    FileOps.CopyDirectorySafe(modSrc, Path.Combine(session.PrimaryModsDir, folderName));
                    names.Add(smapi?.Name ?? folderName);
                    progress?.Report($"[SMAPI 安装] {smapi?.Name ?? folderName} -> Mods\\{folderName}");
                }

                var title = names.Count == 1 ? names[0] : $"{names[0]} 等 {names.Count} 个 Mod";
                return (session, firstId, title);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }, ct);
    }

    public void SetModEnabled(GameSession session, string modId, bool enable, bool force, IProgress<string>? progress = null)
    {
        Directory.CreateDirectory(session.PrimaryModsDir);
        Directory.CreateDirectory(session.DisabledRootDir);
        var activePath = Path.Combine(session.PrimaryModsDir, modId);
        var disabledPath = Path.Combine(session.DisabledRootDir, modId);

        if (!enable)
        {
            if (Directory.Exists(activePath)) FileOps.MoveDirectorySafe(activePath, disabledPath);
            else if (File.Exists(activePath)) { if (File.Exists(disabledPath)) File.Delete(disabledPath); File.Move(activePath, disabledPath); }
            progress?.Report($"[已禁用] {modId}");
        }
        else
        {
            if (Directory.Exists(disabledPath)) FileOps.MoveDirectorySafe(disabledPath, activePath);
            else if (File.Exists(disabledPath)) { if (File.Exists(activePath)) File.Delete(activePath); File.Move(disabledPath, activePath); }
            progress?.Report($"[已启用] {modId}");
        }
    }

    public void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null)
    {
        var p = isEnabled ? Path.Combine(session.PrimaryModsDir, modId) : Path.Combine(session.DisabledRootDir, modId);
        if (Directory.Exists(p)) fileOps.DeleteDirectory(p, sendToRecycleBin: true);
        else if (File.Exists(p)) fileOps.DeleteFile(p, sendToRecycleBin: true);
        progress?.Report($"[已删除] {modId} 已移入回收站。");
    }

    public DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        var items = new List<DiagnosticItem>();
        int issues = 0;
        if (!session.HasSmapi)
        {
            issues++;
            items.Add(new DiagnosticItem(DiagSeverity.Error, "SMAPI", "未安装 StardewModdingAPI.exe", "需要安装 SMAPI 才能加载 Mod"));
        }
        else
        {
            items.Add(new DiagnosticItem(DiagSeverity.Ok, "SMAPI", "SMAPI 就绪", session.LauncherExePath ?? ""));
        }
        return new DiagnosticReport(issues, 0, items);
    }

    public void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => ModBackendHelpers.LaunchStandard(session, progress);

    private static SmapiManifest? TryReadSmapiManifest(string dir)
    {
        var path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) return null;
        try
        {
            var doc = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject();
            if (doc is null) return null;
            string ver = doc["Version"] is JsonObject vo ? $"{vo["MajorVersion"]}.{vo["MinorVersion"]}.{vo["PatchVersion"]}" : (doc["Version"]?.ToString() ?? "1.0.0");
            var reqDeps = new List<string>();
            if (doc["ContentPackFor"]?["UniqueID"]?.ToString() is { } cpId && !string.IsNullOrWhiteSpace(cpId)) reqDeps.Add(cpId);
            if (doc["Dependencies"] is JsonArray deps)
            {
                foreach (var d in deps)
                {
                    if (d?["IsRequired"]?.GetValue<bool>() == false) continue;
                    var uid = d?["UniqueID"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(uid)) reqDeps.Add(uid);
                }
            }
            string homepage = "";
            if (doc["UpdateKeys"] is JsonArray keys)
            {
                foreach (var k in keys)
                {
                    var s = k?.ToString() ?? "";
                    if (s.StartsWith("Nexus:", StringComparison.OrdinalIgnoreCase) && Regex.Match(s, @"(\d+)").Groups[1].Value is { Length: > 0 } nid) { homepage = $"https://www.nexusmods.com/stardewvalley/mods/{nid}"; break; }
                    if (s.StartsWith("GitHub:", StringComparison.OrdinalIgnoreCase)) { homepage = $"https://github.com/{s[7..].Trim()}"; break; }
                    if (s.StartsWith("ModDrop:", StringComparison.OrdinalIgnoreCase) && Regex.Match(s, @"(\d+)").Groups[1].Value is { Length: > 0 } mid) { homepage = $"https://www.moddrop.com/stardew-valley/mods/{mid}"; break; }
                }
            }
            return new SmapiManifest(
                doc["Name"]?.ToString() ?? Path.GetFileName(dir),
                doc["Author"]?.ToString() ?? "Unknown",
                ver,
                doc["Description"]?.ToString() ?? "",
                doc["UniqueID"]?.ToString() ?? Path.GetFileName(dir),
                doc["MinimumApiVersion"]?.ToString() ?? "",
                homepage,
                reqDeps.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                doc["ContentPackFor"] is not null);
        }
        catch { return null; }
    }
}