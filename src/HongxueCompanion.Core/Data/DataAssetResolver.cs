using System.Collections.Frozen;

namespace HongxueCompanion.Core.Data;

/// <summary>One immutable view of packaged assets plus an optional verified delta.</summary>
public sealed class DataAssetResolver
{
    public static DataAssetResolver Builtin { get; } = new(Path.Combine(AppContext.BaseDirectory, "data"));
    private readonly DataManifest? _builtinManifest;
    private readonly FrozenDictionary<string, DataAsset> _baseline;
    private readonly FrozenDictionary<string, DataAsset> _overlay;
    private readonly FrozenSet<string> _deleted;
    private readonly string? _overlayDirectory;
    public string BuiltinDirectory { get; }
    public string? BuiltinVersion => _builtinManifest?.DataVersion;
    public DataManifest? ActiveManifest { get; }
    public bool IsHotDataActive => _overlayDirectory != null;

    // Legacy callers also load small, unversioned fixture directories.
    public DataAssetResolver(string dataDirectory) : this(dataDirectory, null, null, null) { }

    internal DataAssetResolver(string directory, DataManifest? baseline, string? overlayDirectory, DataManifest? overlay)
    {
        BuiltinDirectory = Path.GetFullPath(directory);
        DataManifest.RejectLinkedRoot(BuiltinDirectory);
        _builtinManifest = baseline;
        _overlayDirectory = overlayDirectory;
        ActiveManifest = overlay ?? baseline;
        _baseline = (baseline?.Files ?? []).ToFrozenDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        _overlay = (overlay?.Files ?? []).ToFrozenDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        _deleted = (overlay?.Deleted ?? []).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    public string? TryResolvePath(string relativePath)
    {
        DataManifest.CheckPath(relativePath);
        if (_deleted.Contains(relativePath)) return null;
        var path = _overlay.TryGetValue(relativePath, out var file)
            ? DataManifest.SafePath(_overlayDirectory!, file.Path)
            : DataManifest.SafePath(BuiltinDirectory, relativePath);
        return File.Exists(path) ? path : null;
    }

    public string RequirePath(string relativePath) => TryResolvePath(relativePath)
        ?? throw new FileNotFoundException("缺少游戏数据", relativePath);
    public FileStream OpenRead(string relativePath) => File.OpenRead(RequirePath(relativePath));
    public bool Exists(string relativePath) => TryResolvePath(relativePath) != null;

    public string? GetEffectiveFileHash(string relativePath)
    {
        DataManifest.CheckPath(relativePath);
        if (_deleted.Contains(relativePath)) return null;
        var file = _overlay.GetValueOrDefault(relativePath) ?? _baseline.GetValueOrDefault(relativePath);
        if (file != null) return file.Sha256;
        if (TryResolvePath(relativePath) is not { } path) return null;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }

    public IEnumerable<string> ChangedAssetPaths(DataAssetResolver previous)
    {
        var paths = _overlay.Keys.Concat(_deleted).Concat(previous._overlay.Keys).Concat(previous._deleted);
        if (previous._builtinManifest != null && _builtinManifest != null && previous._builtinManifest.DataVersion != _builtinManifest.DataVersion)
            paths = paths.Concat(previous._baseline.Keys).Concat(_baseline.Keys);
        return paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => GetEffectiveFileHash(path) != previous.GetEffectiveFileHash(path));
    }
}
