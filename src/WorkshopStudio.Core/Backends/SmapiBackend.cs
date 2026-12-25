namespace WorkshopStudio.Core.Backends;

public sealed class SmapiDetector : IGameDetector
{
    public string Id => "smapi";
    public int Priority => 1000;

    public GameSession? TryDetect(string startDir)
    {
        var stardewRoot = BackendDetectionHelpers.FindDirectoryContaining(startDir, dir =>
            File.Exists(Path.Combine(dir, "Stardew Valley.exe")) ||
            File.Exists(Path.Combine(dir, "Stardew Valley.dll")) ||
            File.Exists(Path.Combine(dir, "StardewModdingAPI.exe")));
        if (stardewRoot is null) return null;

        var smapiExe = Path.Combine(stardewRoot, "StardewModdingAPI.exe");
        var svExe = Path.Combine(stardewRoot, "Stardew Valley.exe");
        bool hasSmapi = File.Exists(smapiExe);
        bool hasOnlineFix = File.Exists(Path.Combine(stardewRoot, "OnlineFix.ini")) || File.Exists(Path.Combine(stardewRoot, "OnlineFix64.dll"));

        return new GameSession
        {
            GameRootDir = stardewRoot,
            AppId = "413150",
            BackendKind = GameBackendKind.SmapiMods,
            BackendSummary = $"Stardew Valley · SMAPI ({(hasSmapi ? "就绪" : "未安装 SMAPI")}) · {(hasOnlineFix ? "0xdeadcode / OnlineFix" : "Local")}",
            BackendShort = hasSmapi ? "SMAPI" : "SMAPI (缺失)",
            LauncherExePath = hasSmapi ? smapiExe : (File.Exists(svExe) ? svExe : null),
            DirectGameExePath = File.Exists(svExe) ? svExe : null,
            PrimaryModsDir = Path.Combine(stardewRoot, "Mods"),
            SecondaryModsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StardewValley", "ErrorLogs"),
            HasSmapi = hasSmapi
        };
    }
}