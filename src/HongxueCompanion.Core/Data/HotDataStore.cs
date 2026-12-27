using System.Text.Json;

namespace HongxueCompanion.Core.Data;

/// <summary>Single writer per application. Each activation gets its own immutable directory.
/// Superseded directories survive until next startup for readers of the previous snapshot.</summary>
public sealed class HotDataStore(string builtinDirectory, string profileDirectory)
{
    private sealed record Active(string DataVersion, Guid Id);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _profile = Path.GetFullPath(profileDirectory);
    private string Root
    {
        get
        {
            DataManifest.RejectLinkedRoot(_profile);
            return DataManifest.SafePath(_profile, "cache/hotdata");
        }
    }
    private string Metadata(string name) => DataManifest.SafePath(Root, name);
    private string Package(Guid id) => Metadata(id.ToString("N"));
    private const string Pointer = "active.json";
    private const string Bad = "bad-versions.json";
    public bool FellBackAtStartup { get; private set; }
    internal bool IsBadVersion(string version) => Read<HashSet<string>>(Bad)?.Contains(version) == true;

    private DataManifest Baseline(string appVersion)
    {
        var manifest = DataManifest.Read(builtinDirectory);
        manifest.VerifyFiles(builtinDirectory, appVersion);
        return manifest;
    }

    private T? Read<T>(string name)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(Metadata(name)), DataManifest.Json)
            ?? throw new InvalidDataException($"无效的热更记录：{name}"); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return default; }
    }

    private void Write<T>(string name, T value)
    {
        Directory.CreateDirectory(Root);
        var tmp = Metadata($"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, value, DataManifest.Json);
                stream.Flush(true);
            }
            File.Move(tmp, Metadata(name), overwrite: true);
        }
        finally { File.Delete(tmp); }
    }

    private static void BestEffort(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { AppLogger.Warn("HotData", ex.Message); }
    }

    private void MarkBad(string version, Exception error)
    {
        AppLogger.Warn("HotData", $"数据 {version} 校验失败：{error.Message}");
        BestEffort(() =>
        {
            var bad = Read<HashSet<string>>(Bad) ?? [];
            if (bad.Add(version)) Write(Bad, bad);
        });
    }

    private void CheckCandidate(DataManifest manifest, DataManifest baseline, string appVersion)
    {
        manifest.Validate(appVersion);
        if (DataManifest.ParseVersion(manifest.DataVersion) <= DataManifest.ParseVersion(baseline.DataVersion)
            || IsBadVersion(manifest.DataVersion))
            throw new InvalidDataException("数据包已过期或已标记为损坏");
    }

    // Only at startup, before publishing any paths to consumers.
    private void Cleanup(Guid? keep)
    {
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.EnumerateDirectories(Root))
            if (Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) && id != keep)
                BestEffort(() => Directory.Delete(Package(id), recursive: true));
    }

    public async Task<T> LoadAtStartupAsync<T>(string appVersion, Func<DataAssetResolver, Task<T>> validator)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var baseline = Baseline(appVersion);
            FellBackAtStartup = false;
            Active? active = null;
            try
            {
                active = Read<Active>(Pointer);
                if (active != null)
                {
                    if (DataManifest.ParseVersion(active.DataVersion) > DataManifest.ParseVersion(baseline.DataVersion))
                    {
                        var directory = Package(active.Id);
                        var manifest = DataManifest.Read(directory);
                        if (manifest.DataVersion != active.DataVersion) throw new InvalidDataException("活跃数据版本不符");
                        CheckCandidate(manifest, baseline, appVersion);
                        manifest.VerifyFiles(directory, appVersion);
                        var result = await validator(new(builtinDirectory, baseline, directory, manifest)).ConfigureAwait(false);
                        BestEffort(() => Cleanup(active.Id));
                        return result;
                    }
                    File.Delete(Metadata(Pointer));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                FellBackAtStartup = true;
                if (active?.DataVersion != null) MarkBad(active.DataVersion, ex);
                else AppLogger.Warn("HotData", $"热更记录不可用：{ex.Message}");
                BestEffort(() => File.Delete(Metadata(Pointer)));
            }
            BestEffort(() => Cleanup(null));
            return await validator(new(builtinDirectory, baseline, null, null)).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static void CheckStagingTree(string root, string directory)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            ProfileLayout.RejectLink(path);
            if (Directory.Exists(path)) CheckStagingTree(root, path);
            else
            {
                var key = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (!key.Equals(DataManifest.Filename, StringComparison.OrdinalIgnoreCase)) DataManifest.CheckPath(key);
            }
        }
    }

    public async Task<T> StageAndActivate<T>(string stagingDir, DataManifest manifest, string appVersion,
        Func<DataAssetResolver, Task<T>> validator)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var baseline = Baseline(appVersion);
            CheckCandidate(manifest, baseline, appVersion);
            var active = new Active(manifest.DataVersion, Guid.NewGuid());
            var directory = Package(active.Id);
            Directory.CreateDirectory(directory);
            try
            {
                DataManifest.RejectLinkedRoot(stagingDir);
                CheckStagingTree(stagingDir, stagingDir);
                // Never move a caller-owned directory into the cache or copy unlisted payloads.
                foreach (var entry in manifest.Files)
                {
                    var source = DataManifest.SafePath(stagingDir, entry.Path);
                    var target = DataManifest.SafePath(directory, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target);
                }
                manifest.VerifyFiles(directory, appVersion);
                File.WriteAllBytes(DataManifest.SafePath(directory, DataManifest.Filename),
                    JsonSerializer.SerializeToUtf8Bytes(manifest, DataManifest.Json));
                var result = await validator(new(builtinDirectory, baseline, directory, manifest)).ConfigureAwait(false);
                Write(Pointer, active);
                return result;
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) MarkBad(manifest.DataVersion, ex);
                BestEffort(() => Directory.Delete(Package(active.Id), recursive: true));
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public DataAssetResolver Builtin(string appVersion) => new(builtinDirectory, Baseline(appVersion), null, null);

    public void ResetToBuiltin()
    {
        _gate.Wait();
        try { if (Directory.Exists(Root)) File.Delete(Metadata(Pointer)); }
        finally { _gate.Release(); }
    }
}
