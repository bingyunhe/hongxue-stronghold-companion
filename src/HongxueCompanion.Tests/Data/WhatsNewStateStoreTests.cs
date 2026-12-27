using System.IO.Compression;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Tests.Data;

public sealed class WhatsNewStateStoreTests : IDisposable
{
    private readonly SettingsManager _settings = new(Directory.CreateTempSubdirectory("whats-new-").FullName);
    private readonly UpdateHistoryEntry _entry = new("v1.0.0", new DateOnly(2026, 12, 27), "更新", "内容",
        [new("first", "标题", "摘要"), new("second", "标题", "摘要")]);
    private string StatePath => Path.Combine(_settings.PreferencesDirectory, "whats-new.json");
    public void Dispose() => Directory.Delete(_settings.DirectoryPath, true);

    [Fact]
    public async Task EmptyProfileStaysQuietEvenAfterFirstRunCreatesPreferences()
    {
        var existing = WhatsNewStateStore.HasExistingProfile(_settings);
        Assert.False(existing);
        await _settings.SaveUpdateProxyAsync(null);
        var state = await WhatsNewStateStore.LoadAsync(_settings, _entry, existing);
        Assert.False(state.HasUnread);
        Assert.True(File.Exists(StatePath));
        Assert.False((await WhatsNewStateStore.LoadAsync(_settings, _entry, true)).HasUnread);
    }

    [Theory]
    [InlineData("settings/appearance.json")]
    [InlineData("data/tracking.json")]
    [InlineData("lineups/order/custom.json")]
    public async Task UpgradesStartUnreadAndDismissPersists(string file)
    {
        var path = Path.Combine(_settings.DirectoryPath, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
        var existing = WhatsNewStateStore.HasExistingProfile(_settings);
        Assert.True(existing);
        var state = await WhatsNewStateStore.LoadAsync(_settings, _entry, existing);
        Assert.True(state.HasUnread);
        await state.MarkAllReadAsync();
        Assert.False((await WhatsNewStateStore.LoadAsync(_settings, _entry, true)).HasUnread);
    }

    [Fact]
    public async Task PartialReadSurvivesRestartUntilLastItemAndResetsOnUpgrade()
    {
        var state = await WhatsNewStateStore.LoadAsync(_settings, _entry, true);
        await state.MarkReadAsync("first");
        var reloaded = await WhatsNewStateStore.LoadAsync(new SettingsManager(_settings.DirectoryPath), _entry, true);
        Assert.True(reloaded.HasUnread);
        Assert.True(reloaded.IsRead("first"));
        Assert.False(reloaded.IsRead("second"));
        await reloaded.MarkReadAsync("second");
        Assert.False(reloaded.HasUnread);
        Assert.False((await WhatsNewStateStore.LoadAsync(_settings, _entry, true)).HasUnread);
        var next = await WhatsNewStateStore.LoadAsync(_settings, _entry with { Version = "v1.1.0" }, true);
        Assert.True(next.HasUnread);
        Assert.False(next.IsRead("first"));
    }

    [Fact]
    public async Task PatchWithoutHighlightsAdvancesQuietly()
    {
        var patch = _entry with { Highlights = null };
        Assert.False((await WhatsNewStateStore.LoadAsync(_settings, patch, true)).HasUnread);
        Assert.Contains(patch.Version, File.ReadAllText(StatePath));
        Assert.False((await WhatsNewStateStore.LoadAsync(_settings, _entry, true)).HasUnread);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Version\":\"v1.0.0\",\"ReadIds\":[]}")]
    [InlineData("{\"Version\":\"v1.0.0\",\"ReadIds\":null}")]
    public async Task CorruptionDoesNotPromptOrOverwriteDamagedState(string json)
    {
        File.WriteAllText(StatePath, json);
        var state = await WhatsNewStateStore.LoadAsync(_settings, _entry, true);
        Assert.False(state.HasUnread);
        await state.MarkAllReadAsync();
        Assert.Equal(json, File.ReadAllText(StatePath));
    }

    [Theory]
    [InlineData(ConfigurationScope.Full)]
    [InlineData(ConfigurationScope.Software)]
    public async Task ArchiveNeverExportsOrReplacesReaderProgress(ConfigurationScope scope)
    {
        var state = await WhatsNewStateStore.LoadAsync(_settings, _entry, true);
        await state.MarkReadAsync("first");
        await _settings.SaveSkippedVersionAsync("v1.0.5");
        var path = Path.Combine(_settings.DirectoryPath, "export.zip");
        ConfigurationArchive.Export(_settings.DirectoryPath, path, scope);
        using (var archive = ZipFile.OpenRead(path))
        {
            Assert.Contains(archive.Entries, file => file.Name == "skipped_version.txt");
            Assert.DoesNotContain(archive.Entries, file => file.Name == "whats-new.json");
        }
        await state.MarkAllReadAsync();
        var before = File.ReadAllText(StatePath);
        ConfigurationArchive.StageImport(_settings.DirectoryPath, path);
        Assert.True(ConfigurationArchive.ApplyPending(_settings.DirectoryPath)!.Succeeded);
        Assert.Equal(before, File.ReadAllText(StatePath));
    }
}
