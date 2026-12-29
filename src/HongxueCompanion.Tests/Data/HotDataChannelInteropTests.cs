using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using Xunit.Abstractions;

namespace HongxueCompanion.Tests.Data;

[Collection("Application logging")]
public sealed class HotDataChannelInteropTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("hxc-channel-");

    [Fact]
    public async Task LoadPublishedChannelOrPackagedBaseline()
    {
        var builtin = Path.Combine(AppContext.BaseDirectory, "data");
        var baseline = DataManifest.Read(builtin);
        var store = new HotDataStore(builtin, _root.FullName);
        var app = typeof(HongxueCompanion.App.App).Assembly.GetName().Version!.ToString();
        // The data workflow provides a public build artifact. Regular shards check the packaged data.
        if (Environment.GetEnvironmentVariable("HOTDATA_CHANNEL_DIR") is not { } channel)
        {
            var packaged = await store.LoadAtStartupAsync(app, resolver => GameDataSnapshot.LoadAsync(resolver));
            Assert.False(packaged.IsHotDataActive);
            Assert.Equal(baseline.DataVersion, packaged.DataVersion);
            Assert.NotEmpty(packaged.Operators);
            Assert.NotNull(packaged.PlacementSamples.GetDamage("折光"));
            Assert.Equal(189, packaged.PlacementSamples.GetWave("city", 8)!.Value.Length);
            return;
        }

        var manifest = DataManifest.Read(channel);
        var files = Path.Combine(channel, "files");
        manifest.VerifyFiles(files, app);
        Assert.NotEmpty(manifest.Files);
        Assert.Equal(manifest.Files.Length, Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories).Count());
        using var summary = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(channel, "sync-summary.json")));
        Assert.Equal(manifest.DataVersion, summary.RootElement.GetProperty("dataVersion").GetString());
        Assert.Equal(manifest.Files.Length, summary.RootElement.GetProperty("fileCount").GetInt32());
        var bundle = summary.RootElement.GetProperty("bundle");
        Assert.Equal("bundles/data-json.zip", bundle.GetProperty("path").GetString());
        var zip = Path.Combine(channel, "bundles", "data-json.zip");
        Assert.Equal(bundle.GetProperty("size").GetInt64(), new FileInfo(zip).Length);
        Assert.Equal(bundle.GetProperty("sha256").GetString(),
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))).ToLowerInvariant());

        var mixed = Path.Combine(_root.FullName, "mixed");
        using var archive = ZipFile.OpenRead(zip);
        var json = manifest.Files.Where(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("placement_damage_samples.json", json);
        Assert.Contains("placement_wave_samples.json", json);
        Assert.Contains("version_changes.json", json);
        Assert.NotEmpty(json);
        Assert.Equal(json.Count, archive.Entries.Count);
        Assert.All(archive.Entries, entry => Assert.True(json.Remove(entry.FullName), entry.FullName));
        archive.ExtractToDirectory(mixed);
        var hashes = baseline.Files.ToDictionary(f => f.Path, f => f.Sha256, StringComparer.Ordinal);
        int reused = 0, downloaded = 0;
        foreach (var asset in manifest.Files)
        {
            if (asset.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            bool reuse = hashes.GetValueOrDefault(asset.Path) == asset.Sha256;
            if (reuse) reused++;
            else downloaded++;
            var dest = Path.Combine(mixed, asset.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(Path.Combine(reuse ? builtin : files, asset.Path), dest);
        }
        foreach (var staging in new[] { files, mixed })
        {
            var snapshot = await store.StageAndActivate(staging, manifest, app,
                resolver => GameDataSnapshot.LoadAsync(resolver));
            Assert.True(snapshot.IsHotDataActive);
            Assert.Equal(manifest.DataVersion, snapshot.DataVersion);
            Assert.Equal(manifest.Files.Length, snapshot.ActiveManifest!.Files.Length);
            Assert.NotEmpty(snapshot.Operators);
            Assert.NotEmpty(snapshot.VersionChanges);
            Assert.NotNull(snapshot.PlacementSamples.GetDamage("折光"));
            Assert.Equal(189, snapshot.PlacementSamples.GetWave("city", 8)!.Value.Length);
            output.WriteLine($"{Path.GetFileName(staging)} {snapshot.DataVersion} files={manifest.Files.Length} " +
                $"operators={snapshot.Operators.Count} json={archive.Entries.Count} reused={reused} downloaded={downloaded}");
        }
    }

    public void Dispose() => _root.Delete(true);
}
