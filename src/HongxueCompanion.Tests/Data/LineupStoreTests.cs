using FluentAssertions;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Tests.Data;

public class LineupStoreTests
{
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
