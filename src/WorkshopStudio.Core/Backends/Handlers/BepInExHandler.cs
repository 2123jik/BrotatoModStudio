using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrotatoModCli;
using WorkshopStudio.Core.Abstractions;
using WorkshopStudio.Core.Infrastructure;
using WorkshopStudio.Core.Services;

namespace WorkshopStudio.Core.Backends.Handlers;

public sealed class BepInExHandler : IModBackendHandler
{
    public GameBackendKind Kind => GameBackendKind.BepInExPlugins;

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

            ModManifestInfo? tsManifest = null;
            string tsDesc = "", tsWeb = "";
            var manPath = Path.Combine(dir, "manifest.json");
            if (File.Exists(manPath))
            {
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(manPath, Encoding.UTF8))?.AsObject();
                    if (j is not null)
                    {
                        var nsFromDir = folderName.Contains('-') ? folderName.Split('-')[0] : "";
                        tsManifest = new ModManifestInfo(
                            j["name"]?.ToString() ?? folderName,
                            j["author"]?.ToString() ?? nsFromDir,
                            j["version_number"]?.ToString() ?? "1.0.0",
                            ModBackendHelpers.ReadArr(j["dependencies"]),
                            new List<string>(),
                            new List<string>());
                        tsDesc = j["description"]?.ToString() ?? "";
                        tsWeb = j["website_url"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(tsWeb) && folderName.Contains('-') && session.ThunderstoreCommunity is not null)
                        {
                            var idx = folderName.IndexOf('-');
                            tsWeb = $"https://thunderstore.io/c/{session.ThunderstoreCommunity}/p/{folderName[..idx]}/{folderName[(idx + 1)..]}/";
                        }
                    }
                }
                catch { }
            }

            output.Add(new InstalledModInfo(
                folderName, tsManifest?.Name ?? folderName, primary, size, size, mtime, mtime, mtime,
                true, true, true, true, dir, session.SecondaryModsDir ?? "",
                tsManifest, new LocalModExtras(tsDesc, tsWeb, fileCount, ""), IsEnabled: isEnabled, SourceOverride: "Thunderstore"));
        }

        foreach (var dll in Directory.GetFiles(rootDir, "*.dll"))
        {
            var name = Path.GetFileName(dll);
            var fi = new FileInfo(dll);
            var mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
            output.Add(new InstalledModInfo(
                name, Path.GetFileNameWithoutExtension(dll), name, fi.Length, fi.Length, mtime, mtime, mtime,
                true, true, true, true, dll, session.SecondaryModsDir ?? "",
                null, new LocalModExtras("BepInEx Plugin DLL", "", 1, ""), IsEnabled: isEnabled, SourceOverride: "BepInEx"));
        }
    }

    public async Task<(GameSession UpdatedSession, string ModId, string Title)> InstallAsync(
        GameSession session, string target, ModInstallOptions options, IProgress<string>? progress, CancellationToken ct = default)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var title = await InstallCoreAsync(session, target, options.Force, visited, progress, ct);
        var updated = GameSession.TryResolve(session.GameRootDir) ?? session;
        return (updated, title, title);
    }

    private static async Task<string> InstallCoreAsync(
        GameSession session, string target, bool force, HashSet<string> visited, IProgress<string>? progress, CancellationToken ct)
    {
        if (ThunderstoreService.TryParsePackageTarget(target, out var ns, out var name))
        {
            var pkgKey = $"{ns}-{name}";
            if (!visited.Add(pkgKey)) return pkgKey;

            bool isBepPack = name.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase);
            if (isBepPack && GameSession.IsBepInExInstalled(session.GameRootDir))
            {
                progress?.Report($"[跳过] {pkgKey} 已安装。");
                return pkgKey;
            }
            if (!isBepPack && visited.Count > 1 && Directory.Exists(Path.Combine(session.PrimaryModsDir, pkgKey)))
                return pkgKey;

            progress?.Report($"[Thunderstore] 获取 {ns}/{name}...");
            var pkg = await ThunderstoreService.FetchPackageAsync(ns, name, ct)
                ?? throw new InvalidOperationException($"Thunderstore 未找到包: {ns}/{name}");

            foreach (var dep in pkg.Dependencies)
            {
                if (ThunderstoreService.TryParsePackageTarget(dep, out var dNs, out var dName))
                {
                    if (dName.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase) && GameSession.IsBepInExInstalled(session.GameRootDir))
                        continue;
                    var depKey = $"{dNs}-{dName}";
                    if (!Directory.Exists(Path.Combine(session.PrimaryModsDir, depKey)) && !visited.Contains(depKey))
                        await InstallCoreAsync(session, $"{dNs}/{dName}", force, visited, progress, ct);
                }
            }

            var tempZip = Path.Combine(Path.GetTempPath(), $"ts_{ns}_{name}_{Guid.NewGuid():N}.zip");
            try
            {
                progress?.Report($"[下载] {pkg.FullName} v{pkg.Version}...");
                await ThunderstoreService.DownloadFileAsync(pkg.DownloadUrl, tempZip, ct);
                return await Task.Run(() => InstallZipOrDir(session, tempZip, isDir: false, force, overrideFolderName: pkgKey, pkg.PackageUrl, progress), ct);
            }
            finally { if (File.Exists(tempZip)) File.Delete(tempZip); }
        }

        var full = Path.GetFullPath(target.Trim().Trim('"'));
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full)) throw new FileNotFoundException($"找不到路径: {full}");
        return await Task.Run(() => InstallZipOrDir(session, full, isDir, force, overrideFolderName: null, fallbackUrl: null, progress), ct);
    }

    private static string InstallZipOrDir(
        GameSession session, string sourcePath, bool isDir, bool force, string? overrideFolderName, string? fallbackUrl, IProgress<string>? progress)
    {
        ModBackendHelpers.ValidatePackageSafety(sourcePath, isDir, force, allowDll: true, progress);
        var stage = Path.Combine(Path.GetTempPath(), $"ts_stage_{Guid.NewGuid():N}");
        try
        {
            string root;
            if (isDir) root = sourcePath;
            else if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(stage);
                ZipFile.ExtractToDirectory(sourcePath, stage, true);
                root = stage;
            }
            else if (sourcePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(session.PrimaryModsDir);
                var name = Path.GetFileName(sourcePath);
                File.Copy(sourcePath, Path.Combine(session.PrimaryModsDir, name), true);
                progress?.Report($"[BepInEx DLL] {name}");
                return Path.GetFileNameWithoutExtension(name);
            }
            else throw new InvalidOperationException("请提供 Thunderstore .zip 压缩包、.dll 或文件夹。");

            var bepPackSub = Path.Combine(root, "BepInExPack");
            var bepRootCandidate = Directory.Exists(bepPackSub) ? bepPackSub : root;
            if (File.Exists(Path.Combine(bepRootCandidate, "winhttp.dll")) && Directory.Exists(Path.Combine(bepRootCandidate, "BepInEx")))
            {
                foreach (var f in Directory.GetFiles(bepRootCandidate))
                    File.Copy(f, Path.Combine(session.GameRootDir, Path.GetFileName(f)), true);
                foreach (var d in Directory.GetDirectories(bepRootCandidate))
                    FileOps.MergeCopyDirectory(d, Path.Combine(session.GameRootDir, Path.GetFileName(d)), skipExistingFiles: false);
                progress?.Report("[BepInExPack] 已安装到游戏根目录！");
                return "BepInExPack";
            }

            var manPath = Path.Combine(root, "manifest.json");
            JsonObject? man = File.Exists(manPath) ? JsonNode.Parse(File.ReadAllText(manPath, Encoding.UTF8))?.AsObject() : null;
            var modName = man?["name"]?.ToString();
            var folderName = FileOps.SanitizeFileName(overrideFolderName ?? modName ?? Path.GetFileNameWithoutExtension(sourcePath));

            var bepDir = Path.Combine(session.GameRootDir, "BepInEx");
            Directory.CreateDirectory(session.PrimaryModsDir);
            var innerBep = Directory.Exists(Path.Combine(root, "BepInEx")) ? Path.Combine(root, "BepInEx") : root;
            bool hasTypedFolders = false;

            foreach (var sub in new[] { "plugins", "patchers", "monomod" })
            {
                var srcSub = Path.Combine(innerBep, sub);
                if (!Directory.Exists(srcSub)) continue;
                hasTypedFolders = true;
                FileOps.CopyDirectorySafe(srcSub, Path.Combine(bepDir, sub, folderName));
            }
            if (Directory.Exists(Path.Combine(innerBep, "core")))
            {
                hasTypedFolders = true;
                FileOps.MergeCopyDirectory(Path.Combine(innerBep, "core"), Path.Combine(bepDir, "core"), skipExistingFiles: false);
            }
            if (Directory.Exists(Path.Combine(innerBep, "config")))
            {
                hasTypedFolders = true;
                FileOps.MergeCopyDirectory(Path.Combine(innerBep, "config"), Path.Combine(bepDir, "config"), skipExistingFiles: true);
            }

            var pluginTarget = Path.Combine(session.PrimaryModsDir, folderName);
            if (!hasTypedFolders) FileOps.CopyDirectorySafe(root, pluginTarget);
            else
            {
                Directory.CreateDirectory(pluginTarget);
                foreach (var metaFile in new[] { "manifest.json", "icon.png", "README.md" })
                {
                    var mf = Path.Combine(root, metaFile);
                    if (File.Exists(mf)) File.Copy(mf, Path.Combine(pluginTarget, metaFile), true);
                }
            }

            if (man is not null && !string.IsNullOrWhiteSpace(fallbackUrl) && string.IsNullOrWhiteSpace(man["website_url"]?.ToString()))
            {
                man["website_url"] = fallbackUrl;
                File.WriteAllText(Path.Combine(pluginTarget, "manifest.json"), man.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }

            progress?.Report($"[Thunderstore 安装] {modName ?? folderName} -> BepInEx\\plugins\\{folderName}");
            return modName ?? folderName;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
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
            foreach (var sub in new[] { "patchers", "monomod" })
            {
                var extraActive = Path.Combine(session.GameRootDir, "BepInEx", sub, modId);
                var extraDis = Path.Combine(session.DisabledRootDir, $"_{sub}", modId);
                if (Directory.Exists(extraActive)) FileOps.MoveDirectorySafe(extraActive, extraDis);
            }
            progress?.Report($"[已禁用] {modId}");
        }
        else
        {
            if (Directory.Exists(disabledPath)) FileOps.MoveDirectorySafe(disabledPath, activePath);
            else if (File.Exists(disabledPath)) { if (File.Exists(activePath)) File.Delete(activePath); File.Move(disabledPath, activePath); }
            foreach (var sub in new[] { "patchers", "monomod" })
            {
                var extraActive = Path.Combine(session.GameRootDir, "BepInEx", sub, modId);
                var extraDis = Path.Combine(session.DisabledRootDir, $"_{sub}", modId);
                if (Directory.Exists(extraDis)) FileOps.MoveDirectorySafe(extraDis, extraActive);
            }
            progress?.Report($"[已启用] {modId}");
        }
    }

    public void DeleteMod(GameSession session, string modId, bool isEnabled, bool force, IFileOperations fileOps, IProgress<string>? progress = null)
    {
        var p = isEnabled ? Path.Combine(session.PrimaryModsDir, modId) : Path.Combine(session.DisabledRootDir, modId);
        if (Directory.Exists(p)) fileOps.DeleteDirectory(p, sendToRecycleBin: true);
        else if (File.Exists(p)) fileOps.DeleteFile(p, sendToRecycleBin: true);
        foreach (var sub in new[] { "patchers", "monomod" })
        {
            var extra = isEnabled ? Path.Combine(session.GameRootDir, "BepInEx", sub, modId) : Path.Combine(session.DisabledRootDir, $"_{sub}", modId);
            if (Directory.Exists(extra)) fileOps.DeleteDirectory(extra, sendToRecycleBin: true);
        }
        progress?.Report($"[已删除] {modId} 已移入回收站。");
    }

    public DiagnosticReport RunDiagnostics(GameSession session, bool doFix, bool force, IProgress<string>? progress = null)
    {
        var items = new List<DiagnosticItem>();
        int issues = 0;
        if (!session.HasBepInEx)
        {
            issues++;
            items.Add(new DiagnosticItem(DiagSeverity.Error, "BepInEx", "未安装 BepInEx 基础框架", "可从 Thunderstore 安装 BepInExPack"));
        }
        else
        {
            items.Add(new DiagnosticItem(DiagSeverity.Ok, "BepInEx", "BepInEx 已就绪", session.PrimaryModsDir));
        }
        return new DiagnosticReport(issues, 0, items);
    }

    public void LaunchGame(GameSession session, bool keepLogs, IProgress<string>? progress = null)
        => ModBackendHelpers.LaunchStandard(session, progress);
}