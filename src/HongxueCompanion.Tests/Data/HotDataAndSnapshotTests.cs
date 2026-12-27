using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Data;

[Collection("Application logging")]
public sealed class HotDataAndSnapshotTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("hxc-hot-");
    private string Builtin => Path.Combine(_root.FullName, "builtin");
    private string Stage => Path.Combine(_root.FullName, "stage");
    private string Cache => Path.Combine(_root.FullName, "cache", "hotdata");
    private HotDataStore Store => new(Builtin, _root.FullName);
    private const string App = "1.13.3";
    private static readonly DataManifest Base = new(1, "2026.12.27.1", App, [], []);
    private readonly DataManifest _hot;

    internal static DataAsset Asset(string directory, string path)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(directory, path));
        return new(path, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    public HotDataAndSnapshotTests()
    {
        Directory.CreateDirectory(Builtin);
        Directory.CreateDirectory(Stage);
        File.WriteAllText(Path.Combine(Builtin, "a.json"), "1");
        File.WriteAllText(Path.Combine(Builtin, "b.json"), "2");
        File.WriteAllText(Path.Combine(Builtin, "c.json"), "3");
        WriteBuiltin(Base.DataVersion);
        File.WriteAllText(Path.Combine(Stage, "a.json"), "11");
        _hot = Base with { DataVersion = "2026.12.27.10", Files = [Asset(Stage, "a.json")], Deleted = ["b.json"] };
    }

    private void WriteBuiltin(string version) => File.WriteAllBytes(Path.Combine(Builtin, "data-manifest.json"),
        JsonSerializer.SerializeToUtf8Bytes(Base with { DataVersion = version,
            Files = [Asset(Builtin, "a.json"), Asset(Builtin, "b.json"), Asset(Builtin, "c.json")] }, DataManifest.Json));

    private static Task<DataAssetResolver> Validate(DataAssetResolver resolver) => Task.FromResult(resolver);

    [Theory]
    [InlineData("../a.json")]
    [InlineData("/a.json")]
    [InlineData(@"C:\a.json")]
    [InlineData("C:/a.json")]
    [InlineData("icons/a/../b.png")]
    [InlineData(@"icons\a.png")]
    [InlineData("a//b.png")]
    [InlineData("a./b.png")]
    [InlineData("con.png")]
    [InlineData("name.exe:stream.json")]
    [InlineData("a.dll")]
    [InlineData("a.exe")]
    [InlineData("a.cmd")]
    [InlineData("a.bat")]
    [InlineData("a.ps1")]
    [InlineData("maa_resource/test.json")]
    [InlineData("icons/skin_avatars/test.png")]
    [InlineData("model/test.bin")]
    [InlineData("update-history.json")]
    [InlineData("data-manifest.json")]
    [InlineData("A.json")]
    public void UnsafePathsAndCaseCollisionsAreRejected(string path)
    {
        Assert.Throws<InvalidDataException>(() => (_hot with { Deleted = [path] }).Validate(App));
        Assert.Throws<InvalidDataException>(() => (_hot with { Files = [.. _hot.Files, _hot.Files[0] with { Path = path }] }).Validate(App));
    }

    [Fact]
    public async Task RejectsUnlistedExecutable()
    {
        File.WriteAllText(Path.Combine(Stage, "extra.exe"), "invalid");
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.StageAndActivate(Stage, _hot, App, Validate));
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
    }

    [Fact]
    public async Task RejectsReparsePointInStagingAndCache()
    {
        // A junction exercises ReparsePoint even on Windows machines without symlink privilege.
        using var command = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /J cache stage")
        {
            WorkingDirectory = _root.FullName, CreateNoWindow = true, UseShellExecute = false
        })!;
        await command.WaitForExitAsync();
        Assert.Equal(0, command.ExitCode);
        var link = Path.Combine(_root.FullName, "cache");
        Assert.Throws<IOException>(() => _hot.VerifyFiles(link, App));
        Assert.Throws<IOException>(() => new DataAssetResolver(_root.FullName).OpenRead("cache/a.json"));
        await Assert.ThrowsAsync<IOException>(() => Store.StageAndActivate(Stage, _hot, App, Validate));
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
        Assert.False(Directory.Exists(Path.Combine(Stage, "hotdata")));
        Directory.Delete(link);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsWrongHashOrSizeBeforeParsing(bool size)
    {
        var file = _hot.Files[0];
        file = size ? file with { Size = file.Size + 1 } : file with { Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.StageAndActivate<DataAssetResolver>(
            Stage, _hot with { Files = [file] }, App, _ => throw new InvalidOperationException()));
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
    }

    [Theory]
    [InlineData(2, "1.13.3", null)]
    [InlineData(1, "1.13.4", null)]
    [InlineData(1, "1.0.0", "1.13.2")]
    public async Task CompatibilityGateLeavesBuiltin(int schema, string min, string? max)
    {
        var manifest = _hot with { SchemaVersion = schema, MinAppVersion = min, MaxAppVersion = max };
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.StageAndActivate(Stage, manifest, App, Validate));
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
        Assert.False(File.Exists(Path.Combine(Cache, "active.json")));
    }

    [Fact]
    public async Task OverrideFallbackTombstoneAndReset()
    {
        var store = Store;
        var builtin = store.Builtin(App);
        var resolver = await store.StageAndActivate(Stage, _hot with { MaxAppVersion = App }, App + ".0", Validate);
        File.WriteAllText(Path.Combine(Stage, "a.json"), "999");
        Assert.Equal("11", File.ReadAllText(resolver.RequirePath("a.json")));
        Assert.Equal("1", File.ReadAllText(builtin.RequirePath("a.json")));
        Assert.Equal(_hot.Files[0].Sha256, resolver.GetEffectiveFileHash("a.json"));
        Assert.Equal(builtin.RequirePath("c.json"), resolver.RequirePath("c.json"));
        Assert.Null(resolver.TryResolvePath("b.json"));
        Assert.False(resolver.Exists("b.json"));
        Assert.Null(resolver.GetEffectiveFileHash("b.json"));
        Assert.Throws<FileNotFoundException>(() => resolver.OpenRead("b.json"));
        Assert.Equal(["a.json", "b.json"], resolver.ChangedAssetPaths(builtin).Order());
        Assert.True((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
        store.ResetToBuiltin();
        Assert.True(resolver.Exists("a.json"));
        Assert.True((await Store.LoadAtStartupAsync(App, Validate)).Exists("b.json"));
    }

    [Theory]
    [InlineData("2026.12.27.10")]
    [InlineData("2026.12.28.1")]
    public async Task UpgradeCleansObsoletePackage(string version)
    {
        var hot = await Store.StageAndActivate(Stage, _hot, App, Validate);
        string directory = Path.GetDirectoryName(hot.RequirePath("a.json"))!;
        WriteBuiltin(version);
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
        Assert.False(File.Exists(Path.Combine(Cache, "active.json")));
        Assert.False(Directory.Exists(directory));
        Assert.False(File.Exists(Path.Combine(Cache, "bad-versions.json")));
    }

    [Fact]
    public async Task CorruptJsonWithMatchingHashIsQuarantinedAtStartup()
    {
        File.WriteAllText(Path.Combine(Stage, "a.json"), "{");
        var broken = _hot with { Files = [Asset(Stage, "a.json")] };
        await Store.StageAndActivate(Stage, broken, App, Validate);
        int hotReads = 0;
        async Task<int> Parse(DataAssetResolver resolver)
        {
            if (resolver.IsHotDataActive) hotReads++;
            await using var stream = resolver.OpenRead("a.json");
            return await JsonSerializer.DeserializeAsync<int>(stream);
        }
        Assert.Equal(1, await Store.LoadAtStartupAsync(App, Parse));
        Assert.Equal(1, await Store.LoadAtStartupAsync(App, Parse));
        Assert.Equal(1, hotReads);
        Assert.Contains(_hot.DataVersion, File.ReadAllText(Path.Combine(Cache, "bad-versions.json")));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.StageAndActivate(Stage, broken, App, Validate));
    }

    [Fact]
    public async Task StartupRechecksBytesAndSurvivesBrokenPointer()
    {
        var hot = await Store.StageAndActivate(Stage, _hot, App, Validate);
        File.WriteAllText(hot.RequirePath("a.json"), "22");
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
        File.WriteAllText(Path.Combine(Cache, "active.json"), "bad");
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"modes":{"m":{"maps":[],"inactive":[],"rounds":{"1":["missing"]}}},"levels":{"level":{}},"paths":[],"grids":[],"bountyMotion":{}}""")]
    [InlineData("""{"modes":{"m":{"maps":[],"inactive":[],"rounds":{"1":["level"]}}},"levels":{"level":{"maps":{"a":{"routes":{"b":1}}},"groups":[]}},"paths":[],"grids":[],"bountyMotion":{}}""")]
    public async Task InvalidRouteReferencesNeverBecomeActive(string json)
    {
        const string path = "garrison_round_routes.json";
        File.WriteAllText(Path.Combine(Stage, path), json);
        var manifest = _hot with { Files = [Asset(Stage, path)] };
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.StageAndActivate(Stage, manifest, App,
            resolver => GarrisonRoundRouteStore.LoadAsync(resolver)));
        Assert.False((await Store.LoadAtStartupAsync(App, Validate)).IsHotDataActive);
    }

    [Fact]
    public async Task ExportsExcludeHotData()
    {
        var settings = new SettingsManager(_root.FullName);
        await settings.SaveTrackingStateAsync(new TrackingState());
        await Store.StageAndActivate(Stage, _hot, App, Validate);
        File.WriteAllText(Path.Combine(Cache, "tracking.json"), "hotdata-only-marker");
        var config = Path.Combine(_root.FullName, "config.zip");
        var feedback = Path.Combine(_root.FullName, "feedback.zip");
        ConfigurationArchive.Export(_root.FullName, config, ConfigurationScope.Full);
        FeedbackReport.Prepare().Export(feedback, "其他", "测试", "", false);
        foreach (var path in new[] { config, feedback })
        {
            using var archive = ZipFile.OpenRead(path);
            Assert.NotEmpty(archive.Entries);
            foreach (var entry in archive.Entries)
            {
                Assert.DoesNotContain("hotdata", entry.FullName, StringComparison.OrdinalIgnoreCase);
                using var reader = new StreamReader(entry.Open());
                Assert.DoesNotContain("hotdata-only-marker", reader.ReadToEnd());
            }
        }
    }

    public void Dispose() => _root.Delete(true);
}
