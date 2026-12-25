namespace WorkshopStudio.Core.Backends;

/// <summary>
/// Central priority-ordered game detector catalog shared by CLI and UI.
/// Add future engines (Godot, MelonLoader, RE Engine, etc.) by registering one IGameDetector here.
/// </summary>
public static class DefaultGameBackendCatalog
{
    private static readonly List<IGameDetector> _detectors = new()
    {
        new SmapiDetector(),
        new TerrariaDetector(),
        new KnownThunderstoreBepInExDetector(),
        new BepInExPluginsDetector(),
        new UnrealPaksDetector(),
        new GoldbergWorkshopDetector(),
        new GenericModsDetector(),
        new FallbackWorkshopDetector(),
        new UnityMonoBepInExDetector()
    };

    static DefaultGameBackendCatalog()
        => _detectors.Sort((a, b) => b.Priority.CompareTo(a.Priority));

    public static IReadOnlyList<IGameDetector> Detectors => _detectors;

    public static void Register(IGameDetector detector)
    {
        ArgumentNullException.ThrowIfNull(detector);
        _detectors.RemoveAll(d => d.Id.Equals(detector.Id, StringComparison.OrdinalIgnoreCase));
        _detectors.Add(detector);
        _detectors.Sort((a, b) => b.Priority.CompareTo(a.Priority));
    }

    public static GameSession? TryResolve(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath)) return null;
        var full = Path.GetFullPath(inputPath.Trim().Trim('"'));
        if (File.Exists(full)) full = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(full)) return null;

        foreach (var detector in _detectors)
        {
            var session = detector.TryDetect(full);
            if (session is not null) return session;
        }
        return null;
    }
}