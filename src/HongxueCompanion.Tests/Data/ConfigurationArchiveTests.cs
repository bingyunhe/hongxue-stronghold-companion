using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Data;

[Collection("Application logging")]
public sealed class ConfigurationArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "configuration-" + Guid.NewGuid().ToString("N"));
    public ConfigurationArchiveTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task FullArchiveKeepsDuplicateSlotsAndTrackingOrigins()
    {
        var source = Profile("source", 1);
        var destination = Profile("destination", 1);
        var lineup = new Lineup { Id = "one", Name = "持续",
            Slots = [new() { OperatorName = "角峰" }, new() { OperatorName = "角峰", AlwaysTrack = true }] };
        lineup.EditorStages = [new() { Id = "final", Name = "成型", IsFinal = true, Slots = lineup.Slots }];
        await new LineupStore(Path.Combine(source, "lineups"), EquipmentTestData.Rules).SaveAsync(lineup);
        var vm = new TrackingViewModel();
        vm.TrackLineup(lineup);
        await new SettingsManager(source).SaveTrackingStateAsync(vm.CaptureState());
        var path = Path.Combine(_root, "full.zip");
        ConfigurationArchive.Export(source, path, ConfigurationScope.Full);
        ConfigurationArchive.StageImport(destination, path);
        Assert.True(ConfigurationArchive.ApplyPending(destination)!.Succeeded);
        var saved = Assert.Single(await new LineupStore(Path.Combine(destination, "lineups"), EquipmentTestData.Rules).LoadAllAsync());
        Assert.Equal([false, true], saved.EditorStages![0].Slots.Select(s => s.AlwaysTrack));
        var state = await new SettingsManager(destination).LoadTrackingStateAsync(EquipmentTestData.Rules);
        var entry = Assert.Single(state.Entries);
        Assert.True(entry.AlwaysTrack);
        Assert.Contains(entry.Origins, o => o.AlwaysTrack);
    }

    [Fact]
    public void LocalCrashAndQuarantineStayOutsidePortableFilesAndImportRollback()
    {
        var source = Profile("source", 1);
        var destination = Profile("destination", 1);
        var crash = CrashReportStore.TrySave(destination, new Exception("local"), "Dispatcher", true);
        Assert.NotNull(crash);
        File.WriteAllText(Path.Combine(source, "data", "last-crash.json"), "{");
        File.WriteAllText(Path.Combine(source, "backups", "custom-operators.corrupt-20261229-010203123.bak"), "{");
        var path = Path.Combine(_root, "full.zip");
        ConfigurationArchive.Export(source, path, ConfigurationScope.Full);
        ConfigurationArchive.StageImport(destination, path);
        var result = ConfigurationArchive.ApplyPending(destination)!;
        Assert.True(result.Succeeded);
        Assert.Equal(crash, CrashReportStore.TryRead(destination));
        foreach (var archive in new[] { path, Directory.GetFiles(Path.Combine(destination, "backups"), "导入前*.zip").Single() })
        {
            using var zip = ZipFile.OpenRead(archive);
            Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("last-crash") || e.FullName.Contains(".corrupt-"));
        }
    }

    private string Profile(string name, double scale)
    {
        var path = Path.Combine(_root, name); Directory.CreateDirectory(Path.Combine(path, "lineups", "order"));
        Directory.CreateDirectory(Path.Combine(path, "settings"));
        Directory.CreateDirectory(Path.Combine(path, "data"));
        File.WriteAllText(Path.Combine(path, "settings", "mirrorchyan.cdk"), "excluded");
        File.WriteAllText(Path.Combine(path, "settings", "github.token"), "excluded");
        File.WriteAllText(Path.Combine(path, "data", "skland-session.json"), "excluded");
        File.WriteAllText(Path.Combine(path, "data", "skland-history.json"), JsonSerializer.Serialize(new { LastAccount = name, Accounts = new { } }));
        File.WriteAllText(Path.Combine(path, "settings", "appearance.json"), JsonSerializer.Serialize(new SidebarAppearance { UiScale = scale }));
        File.WriteAllText(Path.Combine(path, "data", "custom-operators.json"), "[\"风絮\"]");
        File.WriteAllText(Path.Combine(path, "data", "tracking.json"), JsonSerializer.Serialize(new TrackingState { PurchasedEquipment = [name] }));
        File.WriteAllText(Path.Combine(path, "settings", "terminal-level.json"), "{\"Level\":2,\"SavedAtUtc\":\"2026-11-18T00:00:00Z\"}");
        File.WriteAllText(Path.Combine(path, "lineups", "one.json"), JsonSerializer.Serialize(new Lineup { Id = "one", Name = name }));
        File.WriteAllText(Path.Combine(path, "lineups", "order", "lineups.json"), "[\"one\"]");
        File.WriteAllText(Path.Combine(path, "unrelated.txt"), "unrelated personal file");
        Directory.CreateDirectory(Path.Combine(path, "backups"));
        File.WriteAllText(Path.Combine(path, "backups", "old.zip"), "not included");
        return path;
    }

    [Theory]
    [InlineData("https://synthetic-user:synthetic-password@proxy.example:7897", false)]
    [InlineData("socks4a://synthetic-user@proxy.example:7897", false)]
    [InlineData("socks5://proxy.example:7897?token=synthetic-query", false)]
    [InlineData("proxy.example:7897?mode=synthetic-query", false)]
    [InlineData("http://127.0.0.1:7890", true)]
    [InlineData("socks5://127.0.0.1:7897", true)]
    public void ShareableArchivesFilterPrivateProxiesButLocalBackupsKeepThem(string address, bool portable)
    {
        const string proxyFile = "settings/update-proxy.json";
        var source = Profile("source", 1);
        var proxy = JsonSerializer.Serialize(address);
        File.WriteAllText(Path.Combine(source, proxyFile), proxy);
        foreach (var scope in new[] { ConfigurationScope.Software, ConfigurationScope.Full })
        {
            var destination = Profile(scope.ToString(), 1);
            var local = JsonSerializer.Serialize("http://synthetic-local@proxy.example?mode=synthetic-local");
            File.WriteAllText(Path.Combine(destination, proxyFile), local);
            var path = Path.Combine(_root, scope + ".zip");
            ConfigurationArchive.Export(source, path, scope);
            using (var zip = ZipFile.OpenRead(path))
            {
                Assert.Equal(portable, zip.GetEntry("files/" + proxyFile) != null);
                using var manifest = JsonDocument.Parse(zip.GetEntry("configuration-manifest.json")!.Open());
                Assert.Equal(portable, manifest.RootElement.GetProperty("Files").EnumerateArray()
                    .Any(file => file.GetProperty("Path").GetString() == proxyFile));
            }
            ConfigurationArchive.StageImport(destination, path);
            var result = ConfigurationArchive.ApplyPending(destination)!;
            Assert.True(result.Succeeded);
            Assert.Equal(portable ? proxy : local, File.ReadAllText(Path.Combine(destination, proxyFile)));
            using var backup = ZipFile.OpenRead(result.BackupPath!);
            using var reader = new StreamReader(backup.GetEntry("files/" + proxyFile)!.Open());
            Assert.Equal(local, reader.ReadToEnd());
        }
    }

    [Fact]
    public void ExportStillRejectsMalformedProxySettings()
    {
        var source = Profile("source", 1);
        var file = Path.Combine(source, "settings/update-proxy.json");
        var path = Path.Combine(_root, "invalid.zip");
        File.WriteAllText(file, "{");
        Assert.ThrowsAny<JsonException>(() => ConfigurationArchive.Export(source, path, ConfigurationScope.Software));
        File.WriteAllText(file, JsonSerializer.Serialize("ftp://synthetic-user@proxy.example"));
        Assert.Throws<InvalidDataException>(() => ConfigurationArchive.Export(source, path, ConfigurationScope.Full));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(ConfigurationScope.Full)]
    [InlineData(ConfigurationScope.Software)]
    [InlineData(ConfigurationScope.Lineups)]
    public void RoundTripKeepsScopeStagesUntilStartupAndBacksUpCurrentData(ConfigurationScope scope)
    {
        var source = Profile("source", 1.25); var destination = Profile("destination", 1);
        const string proxyFile = "settings/update-proxy.json";
        const string proxy = "\"socks5://127.0.0.1:1080\"";
        File.WriteAllText(Path.Combine(source, proxyFile), proxy);
        File.WriteAllText(Path.Combine(destination, proxyFile), "\"\"");
        const string filterFile = "settings/automatic-current-run-filters.json";
        File.WriteAllText(Path.Combine(source, filterFile), "true");
        File.WriteAllText(Path.Combine(destination, filterFile), "false");
        var zip = Path.Combine(_root, scope + ".zip");
        ConfigurationArchive.Export(source, zip, scope);
        using (var archive = ZipFile.OpenRead(zip))
        {
            archive.Entries.Should().NotContain(entry => entry.FullName.Contains("unrelated") || entry.FullName.Contains("old.zip"));
            archive.Entries.Should().NotContain(entry => entry.FullName.Contains("mirrorchyan") || entry.FullName.Contains("session"));
            archive.Entries.Should().NotContain(entry => entry.FullName.Contains("github.token"));
            archive.Entries.Any(entry => entry.FullName == "files/data/skland-history.json").Should().Be(scope == ConfigurationScope.Full);
            archive.Entries.Any(entry => entry.FullName == "files/data/tracking.json").Should().Be(scope == ConfigurationScope.Full);
            archive.Entries.Any(entry => entry.FullName == "files/settings/appearance.json").Should().Be(scope != ConfigurationScope.Lineups);
            archive.Entries.Any(entry => entry.FullName == "files/" + proxyFile).Should().Be(scope != ConfigurationScope.Lineups);
            archive.Entries.Any(entry => entry.FullName == "files/" + filterFile).Should().Be(scope != ConfigurationScope.Lineups);
            archive.Entries.Any(entry => entry.FullName == "files/lineups/one.json").Should().Be(scope != ConfigurationScope.Software);
        }
        var oldAppearance = File.ReadAllBytes(Path.Combine(destination, "settings", "appearance.json"));
        ConfigurationArchive.StageImport(destination, zip);
        ConfigurationArchive.HasPendingImport(destination).Should().BeTrue();
        File.ReadAllBytes(Path.Combine(destination, "settings", "appearance.json")).Should().Equal(oldAppearance, "staging must not overwrite live settings");
        var result = ConfigurationArchive.ApplyPending(destination)!;
        result.Succeeded.Should().BeTrue(); ConfigurationArchive.HasPendingImport(destination).Should().BeFalse();
        using (var backup = ZipFile.OpenRead(result.BackupPath!))
        {
            backup.Entries.Should().NotContain(entry => entry.FullName.Contains("mirrorchyan") || entry.FullName.Contains("session"));
            backup.Entries.Should().NotContain(entry => entry.FullName.Contains("github.token"));
            using var stream = backup.GetEntry("files/settings/appearance.json")!.Open();
            using var bytes = new MemoryStream(); stream.CopyTo(bytes); bytes.ToArray().Should().Equal(oldAppearance);
        }
        var appearance = JsonSerializer.Deserialize<SidebarAppearance>(File.ReadAllText(Path.Combine(destination, "settings", "appearance.json")))!;
        appearance.UiScale.Should().Be(scope == ConfigurationScope.Lineups ? 1 : 1.25);
        File.ReadAllText(Path.Combine(destination, proxyFile)).Should().Be(scope == ConfigurationScope.Lineups ? "\"\"" : proxy);
        File.ReadAllText(Path.Combine(destination, filterFile)).Should().Be(scope == ConfigurationScope.Lineups ? "false" : "true");
        var lineup = JsonSerializer.Deserialize<Lineup>(File.ReadAllText(Path.Combine(destination, "lineups", "one.json")))!;
        lineup.Name.Should().Be(scope == ConfigurationScope.Software ? "destination" : "source");
        var tracking = JsonSerializer.Deserialize<TrackingState>(File.ReadAllText(Path.Combine(destination, "data", "tracking.json")))!;
        tracking.PurchasedEquipment.Should().Equal(scope == ConfigurationScope.Full ? "source" : "destination");
        Directory.GetFiles(destination).Select(Path.GetFileName).Should().Equal("unrelated.txt");
        File.ReadAllText(Path.Combine(destination, "data", "skland-history.json")).Should().Contain(scope == ConfigurationScope.Full ? "source" : "destination");
        File.ReadAllText(Path.Combine(destination, "unrelated.txt")).Should().Be("unrelated personal file");
        ConfigurationArchive.ApplyPending(destination).Should().BeNull();
    }

    [Fact]
    public async Task NavigationImportsLegacyAndNewSettingsOverExistingPreferences()
    {
        var source = new SettingsManager(Profile("source", 1));
        var destination = new SettingsManager(Profile("destination", 1));
        await destination.SaveNavigationVisibilityAsync(new(History: false));
        await File.WriteAllTextAsync(Path.Combine(source.PreferencesDirectory, "navigation-visibility.json"), """{"Codex":false}""");
        foreach (bool legacy in new[] { true, false })
        {
            if (!legacy) await source.SaveNavigationVisibilityAsync(new(Tracking: false, Order: ["History", "Tracking", "Lineups", "RunInfo", "Codex"]));
            var zip = Path.Combine(_root, $"navigation-{legacy}.zip");
            ConfigurationArchive.Export(source.DirectoryPath, zip, ConfigurationScope.Software);
            ConfigurationArchive.StageImport(destination.DirectoryPath, zip);
            Assert.True(ConfigurationArchive.ApplyPending(destination.DirectoryPath)!.Succeeded);
            var navigation = await destination.LoadNavigationVisibilityAsync();
            Assert.True(navigation.History);
            Assert.Equal(!legacy, navigation.Codex);
            Assert.Equal(legacy, navigation.Tracking);
            Assert.Equal(legacy ? null : "History", navigation.Order?.First());
        }
    }

    [Fact]
    public async Task SoftwareArchiveRestoresEnemyHotkeyAndItsClearedState()
    {
        var source = new SettingsManager(Profile("source", 1));
        var destination = new SettingsManager(Profile("destination", 1));
        var key = new AssistantHotkey(3, 0x45);
        Assert.Null(await source.LoadEnemyHotkeyAsync());
        foreach (var value in new AssistantHotkey?[] { key, null })
        {
            await source.SaveEnemyHotkeyAsync(value);
            var zip = Path.Combine(_root, value is null ? "cleared.zip" : "assigned.zip");
            ConfigurationArchive.Export(source.DirectoryPath, zip, ConfigurationScope.Software);
            using (var archive = ZipFile.OpenRead(zip))
                Assert.NotNull(archive.GetEntry("files/settings/enemy-hotkey.json"));
            ConfigurationArchive.StageImport(destination.DirectoryPath, zip);
            Assert.True(ConfigurationArchive.ApplyPending(destination.DirectoryPath)!.Succeeded);
            Assert.Equal(value, await destination.LoadEnemyHotkeyAsync());
        }
    }

    [Theory]
    [InlineData(8, PlacementMode.Combat)]
    [InlineData(9, PlacementMode.Stacking)]
    public async Task ImportedDeployOptionsLoadWithTheSameValues(int count, PlacementMode mode)
    {
        var destination = new SettingsManager(Profile("destination", 1));
        var package = Path.Combine(_root, "deploy.zip");
        WritePackage(package, "data/deploy-pool.json", JsonSerializer.Serialize(new { fieldCount = count, mode }));
        ConfigurationArchive.StageImport(destination.DirectoryPath, package);
        Assert.True(ConfigurationArchive.ApplyPending(destination.DirectoryPath)!.Succeeded);
        var pool = await destination.LoadDeployPoolAsync();
        Assert.Equal(count, pool.FieldCount);
        Assert.Equal(mode, pool.Mode);
    }

    [Fact]
    public void ImportAcceptsUpstreamTrackingArrayWithStringOrigins()
    {
        const string json = """[{"name":"角峰","type":0,"origins":["manual","lineup:abc"]}]""";
        var package = Path.Combine(_root, "upstream.zip");
        WritePackage(package, "tracking.json", json);
        var destination = Profile("destination", 1);

        ConfigurationArchive.StageImport(destination, package);
        ConfigurationArchive.ApplyPending(destination)!.Succeeded.Should().BeTrue();
        File.ReadAllText(Path.Combine(destination, "data", "tracking.json")).Should().Be(json);
    }

    [Theory]
    [InlineData("""[{"origins":[123]}]""")]
    [InlineData("""{"entries":[{"origins":["manual"]}]}""")]
    public void ImportRejectsInvalidTrackingOrigins(string json)
    {
        var package = Path.Combine(_root, "invalid-tracking.zip");
        WritePackage(package, "tracking.json", json);
        var destination = Profile("destination", 1);
        Action stage = () => ConfigurationArchive.StageImport(destination, package);
        stage.Should().Throw<JsonException>();
        ConfigurationArchive.HasPendingImport(destination).Should().BeFalse();
    }

    [Fact]
    public void ExportWillNotOverwriteAnExistingUserFile()
    {
        var source = Profile("source", 1); var target = Path.Combine(_root, "existing.zip"); File.WriteAllText(target, "original");
        Action export = () => ConfigurationArchive.Export(source, target, ConfigurationScope.Full);
        export.Should().Throw<IOException>(); File.ReadAllText(target).Should().Be("original");
    }

    [Theory]
    [InlineData("settings/../appearance.json")]
    [InlineData("last-crash.json")]
    [InlineData("data/last-crash.json")]
    [InlineData("backups/skland-history.corrupt-20261229-010203123.bak")]
    [InlineData("data/custom-operators.corrupt-20261229-010203123.bak")]
    [InlineData("settings/mirrorchyan.cdk")]
    [InlineData("settings/github.token")]
    [InlineData("github.token")]
    [InlineData("mirrorchyan.cdk")]
    [InlineData("data/skland-session.json")]
    [InlineData("settings/custom-operators.json")]
    [InlineData("data/appearance.json")]
    [InlineData("backups/appearance.json")]
    [InlineData("../outside.json")]
    [InlineData("lineups/../../outside.json")]
    [InlineData("C:/outside.json")]
    [InlineData("lineups/order/unknown.json")]
    [InlineData("lineups/invalid?.json")]
    public void ImportRejectsPathsOutsideTheDeclaredConfigurationScope(string entry)
    {
        var package = Path.Combine(_root, "invalid.zip"); WritePackage(package, entry, "{}");
        var destination = Profile("destination", 1);
        Action stage = () => ConfigurationArchive.StageImport(destination, package);
        stage.Should().Throw<InvalidDataException>(); ConfigurationArchive.HasPendingImport(destination).Should().BeFalse();
    }

    [Theory]
    [InlineData("settings/side-panel-position.json", """{"placement":{"widthDip":0,"heightDip":500}}""")]
    [InlineData("settings/side-panel-position.json", """{"placement":{"left":2147483648,"widthDip":100,"heightDip":500}}""")]
    [InlineData("data/tracking.json", """{"lineups":[{"id":"same"},{"id":"same"}]}""")]
    [InlineData("data/tracking.json", """
        {"lineups":[{"id":"a","selectedStageId":"f","stages":[{"id":"f","name":"成型","isFinal":true,"startRound":1,"endRound":16}]}]}
        """)]
    [InlineData("lineups/order/lineups.json", "[null]")]
    [InlineData("data/deploy-pool.json", """{"fieldCount":0}""")]
    [InlineData("data/deploy-pool.json", """{"fieldCount":10}""")]
    [InlineData("data/deploy-pool.json", """{"mode":99}""")]
    [InlineData("lineups/order/deleted-lineups.json", """[" "]""")]
    [InlineData("settings/appearance.json", """{"night":null}""")]
    [InlineData("settings/appearance.json", """{"scaleOverrides":null}""")]
    [InlineData("settings/appearance.json", """{"defaultOperatorSkills":null}""")]
    [InlineData("lineups/one.json", """{"targetCovenants":null}""")]
    [InlineData("lineups/one.json", """{"targetCovenants":[{"name":" "}]}""")]
    [InlineData("lineups/one.json", """{"slots":[null]}""")]
    [InlineData("lineups/one.json", """{"sklandGuide":{"stages":[{"id":"f","name":"成型","isFinal":true,"startRound":16,"endRound":16}]}}""")]
    public void InvalidImportPreservesCurrentFilesAndPendingPackage(string entry, string content)
    {
        var destination = Profile("destination", 1);
        var queued = Path.Combine(_root, "queued.zip");
        WritePackage(queued, "appearance.json", """{"uiScale":1.2}""");
        ConfigurationArchive.StageImport(destination, queued);
        var before = Directory.GetFiles(destination, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        before.Should().ContainKey(Path.Combine(destination, "data", "pending-configuration.zip"));

        var package = Path.Combine(_root, "invalid.zip");
        WritePackage(package, entry, content);
        Action stage = () => ConfigurationArchive.StageImport(destination, package);
        stage.Should().Throw<Exception>().Where(e => e is JsonException || e is InvalidDataException);
        Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Should().BeEquivalentTo(before.Keys);
        foreach (var (path, bytes) in before) File.ReadAllBytes(path).Should().Equal(bytes);
    }

    [Theory]
    [InlineData("appearance.json", "{\"UiScale\":\"bad\"}")]
    [InlineData("update-proxy.json", "false")]
    [InlineData("update-proxy.json", "\"ftp://localhost\"")]
    [InlineData("data/skland-history.json", "{}")]
    [InlineData("settings/startup-information.json", "123")]
    [InlineData("settings/shop-marker.json", """{"Rules":[{"Icon":"Unknown"}]}""")]
    [InlineData("data/custom-operators.json", "[{\"Name\":\"a\",\"Tier\":3}]")]
    [InlineData("tracking.json", "{\"Entries\":null}")]
    [InlineData("custom-operators.json", "[null]")]
    [InlineData("automatic-purchases.json", "\"yes\"")]
    [InlineData("automatic-current-run-filters.json", "\"yes\"")]
    [InlineData("lineups/one.json", "{\"slots\":null}")]
    public void ImportRejectsMalformedConfigurationBeforeTouchingUserData(string entry, string content)
    {
        var package = Path.Combine(_root, "malformed.zip"); WritePackage(package, entry, content);
        var destination = Profile("destination", 1);
        Action stage = () => ConfigurationArchive.StageImport(destination, package);
        stage.Should().Throw<Exception>().Where(error => error is IOException || error is JsonException || error is InvalidDataException);
        ConfigurationArchive.HasPendingImport(destination).Should().BeFalse();
    }

    [Fact]
    public void ChangedChecksumCannotReplaceAnAlreadyStagedImport()
    {
        var source = Profile("source", 1.25); var destination = Profile("destination", 1);
        var archive = Path.Combine(_root, "source.zip"); ConfigurationArchive.Export(source, archive, ConfigurationScope.Software);
        ConfigurationArchive.StageImport(destination, archive);
        var pending = File.ReadAllBytes(Path.Combine(destination, "data", "pending-configuration.zip"));
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            zip.GetEntry("files/settings/appearance.json")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("files/settings/appearance.json").Open()); writer.Write("{}");
        }
        Action stage = () => ConfigurationArchive.StageImport(destination, archive);
        stage.Should().Throw<InvalidDataException>();
        File.ReadAllBytes(Path.Combine(destination, "data", "pending-configuration.zip")).Should().Equal(pending);
    }

    [Fact]
    public void ReadOnlyTargetRollsBackEarlierReplacementsAndRetainsBackup()
    {
        var source = Profile("source", 1.25); var destination = Profile("destination", 1);
        var archive = Path.Combine(_root, "full.zip"); ConfigurationArchive.Export(source, archive, ConfigurationScope.Full);
        ConfigurationArchive.StageImport(destination, archive);
        var appearance = File.ReadAllBytes(Path.Combine(destination, "settings", "appearance.json"));
        var tracking = File.ReadAllBytes(Path.Combine(destination, "data", "tracking.json"));
        var readOnlyPath = Path.Combine(destination, "settings", "terminal-level.json"); File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);
        try
        {
            var result = ConfigurationArchive.ApplyPending(destination)!;
            result.Succeeded.Should().BeFalse(); File.Exists(result.BackupPath).Should().BeTrue();
            File.ReadAllBytes(Path.Combine(destination, "settings", "appearance.json")).Should().Equal(appearance);
            File.ReadAllBytes(Path.Combine(destination, "data", "tracking.json")).Should().Equal(tracking);
            Directory.GetFiles(destination, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
            ConfigurationArchive.HasPendingImport(destination).Should().BeFalse();
        }
        finally { File.SetAttributes(readOnlyPath, FileAttributes.Normal); }
    }

    [Fact]
    public void OversizedEntryIsRejectedBeforeExtraction()
    {
        var archive = Path.Combine(_root, "large.zip"); WritePackage(archive, "appearance.json", new string(' ', 8 * 1024 * 1024 + 1));
        Action stage = () => ConfigurationArchive.StageImport(Path.Combine(_root, "destination"), archive);
        stage.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void InvalidQueuedPackageIsRetainedWithoutBlockingFutureStartup()
    {
        var destination = Profile("destination", 1);
        File.WriteAllText(Path.Combine(destination, "data", "pending-configuration.zip"), "not a zip file");
        var before = File.ReadAllBytes(Path.Combine(destination, "settings", "appearance.json"));
        ConfigurationArchive.ApplyPending(destination)!.Succeeded.Should().BeFalse();
        ConfigurationArchive.HasPendingImport(destination).Should().BeFalse();
        File.ReadAllBytes(Path.Combine(destination, "settings", "appearance.json")).Should().Equal(before);
        Directory.GetFiles(Path.Combine(destination, "backups"), "未应用配置-*.zip").Should().ContainSingle();
    }

    [Fact]
    public void MeasureConfigurationArchiveCostWithOneHundredLineups()
    {
        var source = Profile("source", 1.25);
        for (var i = 0; i < 100; i++)
            File.WriteAllText(Path.Combine(source, "lineups", $"saved-{i}.json"), JsonSerializer.Serialize(new Lineup
            {
                Id = $"saved-{i}", Name = $"保存阵容{i}", Slots = Enumerable.Range(0, 15).Select(n => new LineupSlot { OperatorName = $"干员{n}" }).ToList()
            }));
        var destination = Profile("destination", 1);
        var package = Path.Combine(_root, "performance.zip");
        var allocated = GC.GetTotalAllocatedBytes();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ConfigurationArchive.Export(source, package, ConfigurationScope.Full); var exported = watch.Elapsed.TotalMilliseconds;
        ConfigurationArchive.StageImport(destination, package); var staged = watch.Elapsed.TotalMilliseconds - exported;
        ConfigurationArchive.ApplyPending(destination)!.Succeeded.Should().BeTrue();
        var applied = watch.Elapsed.TotalMilliseconds - exported - staged;
        Directory.CreateDirectory(TestOutput.Directory);
        File.WriteAllText(Path.Combine(TestOutput.Directory, "configuration-performance.json"), JsonSerializer.Serialize(new
        {
            Lineups = 101, PackageBytes = new FileInfo(package).Length, ExportMilliseconds = exported, StageMilliseconds = staged,
            ApplyMilliseconds = applied, TotalAllocatedBytes = GC.GetTotalAllocatedBytes() - allocated, AdditionalOcrCalls = 0
        }));
    }

    [Fact]
    public async Task LegacyFlatPackageMapsToLayeredPathsAndModernRosterRoundTrips()
    {
        var package = Path.Combine(_root, "legacy.zip");
        WritePackage(package, "custom-operators.json", "[\"角峰\"]", ("appearance.json", "{\"uiScale\":1.25}"),
            ("skipped_version.txt", "v1.2.3"), ("tracking.json", "[]"), ("guide-hotkey.json", "null"));
        var destination = new SettingsManager(Path.Combine(_root, "new"));
        ConfigurationArchive.StageImport(destination.DirectoryPath, package);
        ConfigurationArchive.ApplyPending(destination.DirectoryPath)!.Succeeded.Should().BeTrue();
        (await destination.LoadCustomOperatorSelectionAsync()).Should().Equal("角峰");
        (await destination.LoadSidebarAppearanceAsync()).UiScale.Should().Be(1.25);
        (await destination.LoadSkippedVersionAsync()).Should().Be("v1.2.3");
        Directory.GetFiles(destination.DirectoryPath).Should().BeEmpty();
        await destination.SaveCustomRosterAsync([new("角峰", 5)]);
        var layered = Path.Combine(_root, "new.zip");
        ConfigurationArchive.Export(destination.DirectoryPath, layered, ConfigurationScope.Full);
        var other = new SettingsManager(Path.Combine(_root, "other"));
        ConfigurationArchive.StageImport(other.DirectoryPath, layered);
        ConfigurationArchive.ApplyPending(other.DirectoryPath)!.Succeeded.Should().BeTrue();
        (await other.LoadCustomRosterAsync()).Single().Tier.Should().Be(5);
    }

    [Fact]
    public async Task UpgradeAppliesPreviouslyQueuedFlatPackageAfterBackingUpOriginalProfile()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "queued")).FullName;
        File.WriteAllText(Path.Combine(root, "custom-operators.json"), "[\"角峰\"]");
        WritePackage(Path.Combine(root, "pending-configuration.zip"), "custom-operators.json", "[\"能天使\"]");
        var settings = new SettingsManager(root);
        ConfigurationArchive.HasPendingImport(root).Should().BeTrue();
        var result = ConfigurationArchive.ApplyPending(root)!;
        result.Succeeded.Should().BeTrue();
        (await settings.LoadCustomOperatorSelectionAsync()).Should().Equal("能天使");
        Directory.GetFiles(root).Should().BeEmpty();
        using var archive = ZipFile.OpenRead(result.BackupPath!);
        using var reader = new StreamReader(archive.GetEntry("files/data/custom-operators.json")!.Open());
        reader.ReadToEnd().Should().Be("[\"角峰\"]");
    }

    [Fact]
    public void RejectsDuplicateNormalizedTargetsAndZipLinks()
    {
        var package = Path.Combine(_root, "both.zip");
        WritePackage(package, "appearance.json", "{}", ("settings/appearance.json", "{}"));
        Action stage = () => ConfigurationArchive.StageImport(_root, package);
        stage.Should().Throw<InvalidDataException>();
        package = Path.Combine(_root, "link.zip");
        WritePackage(package, "appearance.json", "{}");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
            zip.GetEntry("files/appearance.json")!.ExternalAttributes = unchecked((int)0xa0000000);
        stage.Should().Throw<InvalidDataException>();
        ConfigurationArchive.HasPendingImport(_root).Should().BeFalse();
    }

    private static void WritePackage(string path, string relative, string text, params (string Path, string Text)[] more)
    {
        var files = more.Prepend((Path: relative, Text: text)).Select(file => new
        {
            file.Path, Bytes = Encoding.UTF8.GetBytes(file.Text)
        }).ToArray();
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("configuration-manifest.json").Open()))
            writer.Write(JsonSerializer.Serialize(new { FormatVersion = 1, Scope = 0,
                Files = files.Select(file => new { file.Path, Sha256 = Convert.ToHexString(SHA256.HashData(file.Bytes)) }) }));
        foreach (var file in files)
        {
            using var output = zip.CreateEntry("files/" + file.Path).Open();
            output.Write(file.Bytes);
        }
    }

    public void Dispose() => Directory.Delete(_root, true);
}
