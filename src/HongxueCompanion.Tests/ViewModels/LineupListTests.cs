using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.ViewModels;

public sealed class LineupListTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "aspa-lineup-list-" + Guid.NewGuid().ToString("N"));
    private readonly LineupStore _store;
    private readonly LineupViewModel _vm;

    public LineupListTests()
    {
        _store = new LineupStore(_directory, new LineupEquipmentService(new Dictionary<string, string>()));
        _vm = new LineupViewModel(_store, new CovenantCalculator([], [], new Dictionary<string, string>()));
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task SavePreservesOriginalCreationAndOnlyUpgradesVersionsOnEdit()
    {
        var legacy = JsonSerializer.Deserialize<Lineup>("""{"id":"legacy","name":"旧阵容"}""")!;
        Assert.Null(legacy.CreatedAt);
        Assert.Null(legacy.UpdatedAt);
        Assert.Equal("版本未知", legacy.VersionLabel);
        var imported = new Lineup { SeasonId = "act3autochess", VersionId = "V3_1" };
        await _vm.AddOrUpdateAsync(imported);
        var saved = Assert.Single(await _store.LoadAllAsync());
        Assert.Equal("旧版 · 协议开放", saved.VersionLabel);
        Assert.NotNull(saved.CreatedAt);
        Assert.Equal(saved.CreatedAt, saved.UpdatedAt);
        var draft = new LineupEditorViewModel(saved, [], [], _vm.Calculator).ToLineup();
        Assert.Equal(saved.UpdatedAt, draft.UpdatedAt);
        Assert.Equal(saved.VersionId, draft.VersionId);
        await _vm.AddOrUpdateAsync(draft);
        var edited = Assert.Single(await _store.LoadAllAsync());
        Assert.Equal("1.0.1", edited.VersionLabel);
        Assert.Equal("act3autochess", edited.SeasonId);
        Assert.Equal(saved.CreatedAt, edited.CreatedAt);
        Assert.True(edited.UpdatedAt >= saved.UpdatedAt);
        edited.Id = "copy";
        edited.CreatedAt = DateTimeOffset.UnixEpoch;
        await _vm.AddOrUpdateAsync(edited);
        Assert.True(edited.CreatedAt > DateTimeOffset.UnixEpoch);
        Assert.Equal(edited.CreatedAt, edited.UpdatedAt);
        Assert.Equal("旧版 · 1.0.2", new Lineup { VersionId = "V3_1_2" }.VersionLabel);
        Assert.True(new Lineup { SeasonId = "other", VersionId = "V3_1_1" }.IsOldVersion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditingLegacyLineupBackfillsCreation(bool hasPreviousUpdate)
    {
        var legacy = new Lineup
        {
            Id = "legacy",
            UpdatedAt = hasPreviousUpdate ? DateTimeOffset.UnixEpoch : null
        };
        _vm.LoadLineups([legacy]);
        var draft = new LineupEditorViewModel(legacy, [], [], _vm.Calculator).ToLineup();

        await _vm.AddOrUpdateAsync(draft);

        var saved = Assert.Single(await _store.LoadAllAsync());
        Assert.NotNull(saved.CreatedAt);
        Assert.Equal(legacy.UpdatedAt ?? saved.UpdatedAt, saved.CreatedAt);
        Assert.Equal(SklandSeasonStatistics.CurrentVersion, saved.VersionId);
    }

    [Fact]
    public void AvailabilityOnlyUsesLateOperatorsAndRefreshesAfterBanChanges()
    {
        var bans = new BanViewModel();
        _vm.SetRunInfo(bans.IsBanned, new HashSet<string>());
        _vm.LoadLineups([
            new() { Id = "a", Slots = [new() { OperatorName = "角峰" }], EarlySlots = [new() { OperatorName = "灰喉" }],
                MidSlots = [new() { OperatorName = "灰喉" }], SupportSlots = [new() { OperatorName = "灰喉" }] },
            new() { Id = "b", Slots = [new() { OperatorName = "灰喉" }] }
        ]);
        bans.SetBans(["灰喉"]);
        _vm.SelectedAvailabilityFilter = LineupAvailabilityFilter.Available;
        _vm.VisibleLineups.Select(l => l.Id).Should().Equal("a");
        _vm.SelectedAvailabilityFilter = LineupAvailabilityFilter.Pending;
        _vm.VisibleLineups.Select(l => l.Id).Should().Equal("b");
        bans.ClearBans();
        _vm.RefreshAvailability();
        _vm.VisibleLineups.Should().BeEmpty();
        _vm.SelectedAvailabilityFilter = LineupAvailabilityFilter.Available;
        _vm.VisibleLineups.Should().HaveCount(2);
    }

    [Fact]
    public void CovenantBansUseTheSameAllCovenantsRuleAsOperators()
    {
        var op = new Operator { Name = "霍尔海雅", AdditionalCovenants = ["精准", "奥术"] };
        var bans = new HashSet<string> { "精准" };
        _vm.SetRunInfo(name => name == op.Name && CovenantBanRules.IsExcluded(op, bans), bans);
        _vm.LoadLineups([new() { Slots = [new() { OperatorName = op.Name }] }]);
        _vm.SelectedAvailabilityFilter = LineupAvailabilityFilter.Available;
        _vm.VisibleLineups.Should().ContainSingle();
        bans.Add("奥术");
        _vm.RefreshAvailability();
        _vm.VisibleLineups.Should().BeEmpty();
    }

    [Fact]
    public async Task ManualMovesSurviveReloadWithoutChangingLineupFilesOrEditOrder()
    {
        var lineups = new[] { new Lineup { Id = "a" }, new Lineup { Id = "b" }, new Lineup { Id = "c" } };
        foreach (var lineup in lineups) await _store.SaveAsync(lineup);
        var contents = lineups.ToDictionary(l => l.Id, l => File.ReadAllText(Path.Combine(_directory, l.Id + ".json")));
        _vm.LoadLineups(lineups);
        await _vm.MoveAsync(lineups[2], -1);
        _vm.Lineups.Select(l => l.Id).Should().Equal("a", "c", "b");
        await _vm.MoveAsync(lineups[0], 1);
        _vm.Lineups.Select(l => l.Id).Should().Equal("c", "a", "b");
        await _vm.MoveAsync(lineups[2], 0);
        (await _store.LoadAllAsync()).Select(l => l.Id).Should().Equal("c", "a", "b");
        foreach (var lineup in lineups)
            File.ReadAllText(Path.Combine(_directory, lineup.Id + ".json")).Should().Be(contents[lineup.Id]);
        await _vm.AddOrUpdateAsync(new Lineup { Id = "b", Name = "edited" });
        (await _store.LoadAllAsync()).Select(l => l.Id).Should().Equal("c", "a", "b");
        File.ReadAllText(Path.Combine(_directory, "backups", "lineups", "order", "lineups.json.bak")).Should().Contain("a");
    }

    [Fact]
    public async Task FilteredMovesSwapVisibleNeighborsAndTopUsesTheFullList()
    {
        var first = new Lineup { Id = "a", Slots = [new() { OperatorName = "可用" }] };
        var hidden = new Lineup { Id = "hidden", Slots = [new() { OperatorName = "禁用" }] };
        var last = new Lineup { Id = "b", Slots = [new() { OperatorName = "可用" }] };
        _vm.SetRunInfo(name => name == "禁用", new HashSet<string>());
        _vm.LoadLineups([first, hidden, last]);
        _vm.SelectedAvailabilityFilter = LineupAvailabilityFilter.Available;
        await _vm.MoveAsync(last, -1);
        _vm.Lineups.Select(l => l.Id).Should().Equal("b", "hidden", "a");
        _vm.VisibleLineups.Select(l => l.Id).Should().Equal("b", "a");
        await _vm.MoveAsync(first, 0);
        _vm.Lineups.Select(l => l.Id).Should().Equal("a", "b", "hidden");
        _vm.SelectedAvailabilityFilter = LineupAvailabilityFilter.All;
        _vm.VisibleLineups.Select(l => l.Id).Should().Equal("a", "b", "hidden");
    }

    [Fact]
    public async Task DragMovesAcrossVisibleSlotsInBothDirectionsAndPersists()
    {
        var rows = new[] { "a", "b", "c", "d" }.Select(id => new Lineup { Id = id }).ToArray();
        foreach (var row in rows) await _store.SaveAsync(row);
        _vm.LoadLineups(rows);
        await _vm.MoveToAsync(rows[0], 3);
        Assert.Equal(["b", "c", "d", "a"], (await _store.LoadAllAsync()).Select(l => l.Id));
        await _vm.MoveToAsync(rows[3], 0);
        Assert.Equal(["d", "b", "c", "a"], (await _store.LoadAllAsync()).Select(l => l.Id));
        Assert.Equal(_vm.Lineups, _vm.FilteredLineups);
    }

    [Fact]
    public async Task FilteredDragPreservesHiddenSlotsAndRejectsStaleOrOutOfRangeDrops()
    {
        var rows = new[] { "a", "x", "b", "y", "c" }.Select(id =>
            new Lineup { Id = id, Name = id is "x" or "y" ? "其他" : "可见" }).ToArray();
        foreach (var row in rows) await _store.SaveAsync(row);
        _vm.LoadLineups(rows);
        _vm.SearchText = "可见";
        await _vm.MoveToAsync(rows[0], -1);
        await _vm.MoveToAsync(rows[0], 3);
        await _vm.MoveToAsync(rows[0], 0);
        await _vm.MoveToAsync(rows[1], 1);
        Assert.False(File.Exists(Path.Combine(_directory, "order", "lineups.json")));
        await _vm.MoveToAsync(rows[4], 0);
        Assert.Equal(["c", "a", "b"], _vm.FilteredLineups.Select(l => l.Id));
        Assert.Equal(["c", "x", "a", "y", "b"], (await _store.LoadAllAsync()).Select(l => l.Id));
        await _vm.MoveToAsync(rows[4], 2);
        Assert.Equal(rows.Select(l => l.Id), (await _store.LoadAllAsync()).Select(l => l.Id));
    }

    [Fact]
    public async Task NewAndDeletedLineupsKeepTheSavedCustomOrder()
    {
        var first = new Lineup { Id = "a" };
        var second = new Lineup { Id = "b" };
        await _vm.AddOrUpdateAsync(first);
        await _vm.AddOrUpdateAsync(second);
        await _vm.MoveAsync(first, 0);
        await _vm.AddOrUpdateAsync(new Lineup { Id = "c" });
        (await _store.LoadAllAsync()).Select(l => l.Id).Should().Equal("c", "a", "b");
        await _vm.DeleteAsync(first);
        (await _store.LoadAllAsync()).Select(l => l.Id).Should().Equal("c", "b");
    }

    [Fact]
    public async Task BoundaryMovesAreIgnoredAndSaveFailuresRestoreTheOrder()
    {
        var first = new Lineup { Id = "a" };
        var second = new Lineup { Id = "b" };
        _vm.LoadLineups([first, second]);
        _vm.CanMove(first, -1).Should().BeFalse();
        _vm.CanMove(first, 0).Should().BeFalse();
        _vm.CanMove(second, 1).Should().BeFalse();
        await _vm.MoveAsync(first, -1);
        await _vm.MoveAsync(second, 1);
        await File.WriteAllTextAsync(Path.Combine(_directory, "order"), "blocks the order directory");
        await Assert.ThrowsAsync<IOException>(() => _vm.MoveToAsync(first, 1));
        _vm.Lineups.Should().Equal(first, second);
        await Assert.ThrowsAsync<IOException>(() => _vm.MoveAsync(second, -1));
        _vm.Lineups.Select(l => l.Id).Should().Equal("a", "b");
    }

    [Fact]
    public async Task ProfilesWithoutSavedOrderStillLoadByUpdateTime()
    {
        var older = new Lineup { Id = "older", UpdatedAt = new DateTime(2020, 1, 1) };
        var newer = new Lineup { Id = "newer", UpdatedAt = new DateTime(2021, 1, 1) };
        foreach (var lineup in new[] { older, newer })
            await File.WriteAllTextAsync(Path.Combine(_directory, lineup.Id + ".json"), JsonSerializer.Serialize(lineup));
        (await _store.LoadAllAsync()).Select(l => l.Id).Should().Equal("newer", "older");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
