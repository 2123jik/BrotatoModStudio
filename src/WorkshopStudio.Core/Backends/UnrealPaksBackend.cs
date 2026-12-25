namespace WorkshopStudio.Core.Backends;

public sealed class UnrealPaksDetector : IGameDetector
{
    public string Id => "unreal-paks";
    public int Priority => 600;

    public GameSession? TryDetect(string startDir)
    {
        var ueInfo = TryDetectUnrealProject(startDir);
        if (ueInfo is null || BackendDetectionHelpers.HasActiveWorkshopMods(ueInfo.Value.RootDir))
            return null;

        var (ueRoot, projDir, win64Dir, exePath) = ueInfo.Value;
        var paksDir = Path.Combine(projDir, "Content", "Paks");
        var tildeMods = Path.Combine(paksDir, "~mods");
        var ue4ssMods = win64Dir is not null && Directory.Exists(Path.Combine(win64Dir, "ue4ss"))
            ? Path.Combine(win64Dir, "ue4ss", "Mods")
            : null;

        return new GameSession
        {
            GameRootDir = ueRoot,
            AppId = BackendDetectionHelpers.TryReadSteamAppId(ueRoot) ?? Path.GetFileName(projDir),
            BackendKind = GameBackendKind.UnrealPaks,
            BackendSummary = $"Unreal Engine ({Path.GetFileName(projDir)}) · ~mods{(ue4ssMods is not null ? " + UE4SS" : "")}",
            BackendShort = ue4ssMods is not null ? "UE (~mods+4SS)" : "UE (~mods)",
            LauncherExePath = exePath,
            DirectGameExePath = exePath,
            PrimaryModsDir = tildeMods,
            SecondaryModsDir = ue4ssMods ?? paksDir,
            UnrealProjectDir = projDir,
            UnrealWin64Dir = win64Dir
        };
    }

    public static string ResolveNexusUrl(GameSession s)
    {
        var proj = Path.GetFileName(s.UnrealProjectDir ?? s.GameRootDir).ToLowerInvariant();
        if (proj is "b1") return "https://www.nexusmods.com/games/blackmythwukong/mods";
        if (proj is "pal") return "https://www.nexusmods.com/games/palworld/mods";
        if (proj is "fsd") return "https://www.nexusmods.com/games/deeprockgalactic/mods";
        if (proj.Contains("manorlords")) return "https://www.nexusmods.com/games/manorlords/mods";
        if (proj.Contains("satisfactory") || proj is "factorygame") return "https://www.nexusmods.com/games/satisfactory/mods";
        return "https://www.nexusmods.com/mods";
    }

    private static (string RootDir, string ProjectDir, string? Win64Dir, string? ExePath)? TryDetectUnrealProject(string startDir)
    {
        string? root = null;
        string? proj = null;

        void ScanRoot(string candidateRoot)
        {
            if (proj is not null || !Directory.Exists(candidateRoot)) return;
            try
            {
                foreach (var sub in Directory.GetDirectories(candidateRoot))
                {
                    var name = Path.GetFileName(sub);
                    if (name.Equals("Engine", StringComparison.OrdinalIgnoreCase) || name.StartsWith("_", StringComparison.OrdinalIgnoreCase)) continue;
                    var paks = Path.Combine(sub, "Content", "Paks");
                    if (Directory.Exists(paks) && Directory.EnumerateFiles(paks, "*.pak", SearchOption.TopDirectoryOnly).Any())
                    {
                        root = candidateRoot;
                        proj = sub;
                        return;
                    }
                }
            }
            catch { }
        }

        ScanRoot(startDir);
        if (proj is null)
        {
            var cur = new DirectoryInfo(startDir).Parent;
            for (int i = 0; i < 3 && cur is not null && proj is null; i++, cur = cur.Parent)
                ScanRoot(cur.FullName);
        }
        if (root is null || proj is null) return null;

        var win64 = Path.Combine(proj, "Binaries", "Win64");
        string? win64Dir = Directory.Exists(win64) ? win64 : null;
        string? exe = BackendDetectionHelpers.FindMainExe(root);
        if (exe is null && win64Dir is not null)
            exe = Directory.GetFiles(win64Dir, "*-Shipping.exe").FirstOrDefault() ?? BackendDetectionHelpers.FindMainExe(win64Dir);
        return (root, proj, win64Dir, exe);
    }
}