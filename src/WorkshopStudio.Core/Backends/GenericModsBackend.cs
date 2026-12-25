namespace WorkshopStudio.Core.Backends;

public sealed class GenericModsDetector : IGameDetector
{
    public string Id => "generic-mods";
    public int Priority => 400;

    public GameSession? TryDetect(string startDir)
    {
        var modsParent = BackendDetectionHelpers.FindDirectoryContaining(startDir, dir =>
            Directory.Exists(Path.Combine(dir, "Mods")) && BackendDetectionHelpers.FindMainExe(dir) is not null);
        if (modsParent is null) return null;

        var exe = BackendDetectionHelpers.FindMainExe(modsParent);
        return new GameSession
        {
            GameRootDir = modsParent,
            AppId = BackendDetectionHelpers.TryReadSteamAppId(modsParent) ?? "local",
            BackendKind = GameBackendKind.GenericModsFolder,
            BackendSummary = $"Generic Mods ({Path.GetFileName(modsParent)})",
            BackendShort = "Mods Folder",
            LauncherExePath = exe,
            DirectGameExePath = exe,
            PrimaryModsDir = Path.Combine(modsParent, "Mods")
        };
    }
}