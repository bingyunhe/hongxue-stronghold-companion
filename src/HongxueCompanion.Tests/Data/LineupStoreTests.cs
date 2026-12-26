using FluentAssertions;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Tests.Data;

public class LineupStoreTests
{
    [Fact]
    public async Task LoadSkipsInvalidMembersTargetsAndFinalRoundsWithoutRewritingFiles()
    {
        var root = Directory.CreateTempSubdirectory("Hongxue-Lineups-");
        try
        {
            var store = new LineupStore(root.FullName, EquipmentTestData.Rules);
            var files = new Dictionary<string, string>
            {
                ["old.json"] = """{"id":"old","slots":[]}""",
                ["members.json"] = """{"slots":[null]}""",
                ["targets.json"] = """{"targetCovenants":null}""",
                ["rounds.json"] = """{"editorStages":[{"id":"f","name":"成型","isFinal":true,"startRound":16,"endRound":16}]}"""
            };
            foreach (var (name, json) in files) File.WriteAllText(Path.Combine(root.FullName, name), json);
            (await store.LoadAllAsync()).Should().ContainSingle().Which.Id.Should().Be("old");
            foreach (var (name, json) in files) File.ReadAllText(Path.Combine(root.FullName, name)).Should().Be(json);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task LineupsAndOrderKeepSeparateBackupsAndSurviveFailedWrites()
    {
        var root = Directory.CreateTempSubdirectory("Hongxue-Lineups-");
        try
        {
            var directory = Path.Combine(root.FullName, "lineups");
            var store = new LineupStore(directory, EquipmentTestData.Rules);
            await store.SaveAsync(new() { Id = "first" });
            await store.SaveOrderAsync(["first"]);
            var path = Path.Combine(directory, "first.json");
            var original = File.ReadAllBytes(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = await Record.ExceptionAsync(() => store.SaveAsync(new() { Id = "first", Name = "锁定" }));
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            await store.SaveOrderAsync([]);
            await store.DeleteAsync("first");
            await store.SaveAsync(new() { Id = "first" });
            var backups = Path.Combine(root.FullName, "backups", "lineups");
            File.ReadAllBytes(Path.Combine(backups, "first.json.deleted.bak")).Should().Equal(original);
            File.ReadAllText(Path.Combine(backups, "order", "lineups.json.bak")).Should().Contain("first");
            File.ReadAllText(Path.Combine(backups, "order", "deleted-lineups.json.bak")).Should().Contain("first");
            Directory.GetFiles(directory, "*.bak", SearchOption.AllDirectories).Should().BeEmpty();
            Directory.GetFiles(directory, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally { root.Delete(true); }
    }
}
