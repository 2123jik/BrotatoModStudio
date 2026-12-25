namespace WorkshopStudio.Core.Backends;

public sealed class TerrariaDetector : IGameDetector
{
    public string Id => "terraria-tmodloader";
    public int Priority => 900;

    public GameSession? TryDetect(string startDir)
    {
        var terrariaRoot = BackendDetectionHelpers.FindDirectoryContaining(startDir, dir =>
            File.Exists(Path.Combine(dir, "tModLoader.exe")) ||
            File.Exists(Path.Combine(dir, "tModLoader.dll")) ||
            File.Exists(Path.Combine(dir, "Terraria.exe")));
        if (terrariaRoot is null) return null;

        var tmlExe = Path.Combine(terrariaRoot, "tModLoader.exe");
        var tmlBat = Path.Combine(terrariaRoot, "start-tModLoader.bat");
        var vanExe = Path.Combine(terrariaRoot, "Terraria.exe");
        bool hasTml = File.Exists(tmlExe) || File.Exists(Path.Combine(terrariaRoot, "tModLoader.dll")) || File.Exists(tmlBat);
        var portableMods = Path.Combine(terrariaRoot, "Mods");
        var docMods = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Terraria", "tModLoader", "Mods");
        var modsDir = File.Exists(Path.Combine(portableMods, "enabled.json")) ? portableMods : docMods;
        string? launcher = File.Exists(tmlExe) ? tmlExe : (File.Exists(tmlBat) ? tmlBat : (File.Exists(vanExe) ? vanExe : null));

        return new GameSession
        {
            GameRootDir = terrariaRoot,
            AppId = "1281930",
            BackendKind = GameBackendKind.TerrariaTModLoader,
            BackendSummary = $"Terraria · tModLoader ({(hasTml ? "就绪" : "未检测到 tModLoader")})",
            BackendShort = hasTml ? "tModLoader" : "Terraria (无 tML)",
            LauncherExePath = launcher,
            DirectGameExePath = File.Exists(vanExe) ? vanExe : launcher,
            PrimaryModsDir = modsDir,
            SecondaryModsDir = Path.Combine(Path.GetDirectoryName(modsDir)!, "ModConfigs"),
            HasTmodLoader = hasTml
        };
    }
}