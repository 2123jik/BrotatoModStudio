namespace WorkshopStudio.Core.Abstractions;

public sealed class GameBackendRegistry
{
    private readonly List<IGameBackend> _backends = new();

    public IReadOnlyList<IGameBackend> Backends => _backends;

    public GameBackendRegistry Register(IGameBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backends.RemoveAll(b => b.Id.Equals(backend.Id, StringComparison.OrdinalIgnoreCase));
        _backends.Add(backend);
        _backends.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        return this;
    }

    public (IGameBackend Backend, DetectedGame Game)? Resolve(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath)) return null;
        var full = Path.GetFullPath(inputPath.Trim().Trim('"'));
        if (File.Exists(full)) full = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(full)) return null;

        foreach (var backend in _backends)
        {
            var detected = backend.TryDetect(full);
            if (detected is not null) return (backend, detected);
        }

        return null;
    }
}