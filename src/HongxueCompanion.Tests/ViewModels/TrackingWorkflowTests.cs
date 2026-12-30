// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.ViewModels;

public class TrackingWorkflowTests
{
    [Theory]
    [InlineData(1, "炎")]
    [InlineData(2, "炎")]
    [InlineData(2, null)]
    public void PlaceholderGroupsCountDistinctNamesAndResumeOnSale(int required, string? covenant)
    {
        string[] names = ["甲", "乙", "丙"];
        var lineup = new Lineup { Slots = names.Take(required).Select(n => new LineupSlot { OperatorName = n }).ToList() };
        lineup.TrackingPlaceholders["final"] = names.Take(required).Select(n => new CovenantPlaceholder(n, covenant, names)).ToList();
        var pool = new DeployPoolState();
        var vm = new TrackingViewModel();
        vm.SetDeployPool(pool);
        vm.TrackLineup(lineup);
        var label = covenant == null ? "任意补位" : $"任意·{covenant}";
        var shop = names.Append(label).Select(n => new ShopItem { Name = n }).ToList();
        void Check(int count, params string[] expected)
        {
            vm.SyncDeployPool();
            Assert.Equal(3, vm.TrackedOperators.Count);
            Assert.All(vm.TrackedOperators, e =>
            {
                Assert.Equal($"{label} {count}/{required}", e.PlaceholderProgress);
                Assert.Equal(pool.IsOwned(e.Name), e.IsAcquired);
                Assert.Equal(count >= required, e.PlaceholderSatisfied);
                Assert.Equal(expected.Contains(e.Name), vm.IsTracked(e.Name));
            });
            Core.GameState.GameStateUpdater.UpdateShopTracking(shop, vm.ShopTrackingEntries);
            Assert.Equal(expected, shop.Where(i => i.IsTracked).Select(i => i.Name));
        }
        Check(0, names);
        pool.SetCount("甲", 3);
        if (required == 2)
        {
            Check(1, "乙", "丙");
            pool.SetOwned("乙", true);
        }
        Check(required);
        var json = System.Text.Json.JsonSerializer.Serialize(vm.CaptureState());
        vm = new TrackingViewModel { ShowAllStages = true };
        vm.SetDeployPool(pool);
        vm.LoadState(System.Text.Json.JsonSerializer.Deserialize<TrackingState>(json)!);
        vm.ShowAllStages = true;
        Check(required);
        pool.SetOwned("甲", false);
        Check(required - 1, required == 1 ? names : ["甲", "丙"]);
        vm.StartNewRun();
        Check(0, names);
    }

    [Fact]
    public void FixedAndOverlappingOriginsRemainActiveUntilEveryApplicableGroupIsSatisfied()
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        var pool = new DeployPoolState { Owned = ["甲"] };
        vm.SetDeployPool(pool);
        var lineup = new Lineup { Slots = [new() { OperatorName = "甲" }, new() { OperatorName = "乙" }] };
        lineup.TrackingPlaceholders["final"] = [new("甲", "炎", ["甲", "丙", "丁"]), new("乙", "精准", ["乙", "丙"])];
        vm.TrackLineup(lineup);
        Assert.True(vm.IsTracked("丙"));
        Assert.False(vm.IsTracked("丁"));
        var fixedTeam = new Lineup { Slots = [new() { OperatorName = "丁" }] };
        vm.TrackLineup(fixedTeam);
        Assert.True(vm.IsTracked("丁"));
        pool.SetOwned("乙", true);
        vm.SyncDeployPool();
        Assert.False(vm.IsTracked("丙"));
        Assert.True(vm.IsTracked("丁"));
        vm.UntrackLineup(fixedTeam.Id);
        Assert.False(vm.IsTracked("丁"));
        vm.AddTracking("丁", TrackingType.Operator);
        Assert.True(vm.IsTracked("丁"));
    }

    [Fact]
    public void DirectLineupKeepsPhaseRequirementsSeparateWithoutGuessingExpiry()
    {
        var vm = new TrackingViewModel { DetectedTerminalLevel = 6 };
        vm.TrackLineup(new Lineup
        {
            Slots = [new() { OperatorName = "成型阵容", IsElite = true }],
            MidSlots = [new() { OperatorName = "中前期", Equipments = ["中期装备"] }],
            EarlySlots = [new() { OperatorName = "成型阵容" }, new() { OperatorName = "中前期", Equipments = ["前期装备"] }],
            SupportSlots = [new() { OperatorName = "挂件" }]
        });
        vm.TrackedOperators.Should().HaveCount(3);
        vm.TrackedOperators.Single(e => e.Name == "成型阵容").Should().Match<TrackingEntry>(e => e.Role == TrackingRole.Final && e.IsElite);
        var transition = vm.TrackedOperators.Single(e => e.Name == "中前期");
        transition.Role.Should().Be(TrackingRole.Transition);
        transition.Stages.Should().Be("前期 · 中期");
        transition.IsStageActive.Should().BeFalse();
        transition.Origins.Select(o => o.Equipments.Single()).Should().Equal("前期装备", "中期装备");
        vm.SelectStage(vm.StageChoices.Single(c => c.StageId == "mid"));
        vm.TrackedOperators.Single(e => e.Name == "中前期").Equipments.Should().Equal("中期装备");
        vm.SelectStage(vm.StageChoices.Single(c => c.StageId == "early"));
        vm.TrackedOperators.Single(e => e.Name == "中前期").Equipments.Should().Equal("前期装备");
        vm.TrackedOperators.Single(e => e.Name == "挂件").Stages.Should().Be("挂件");
        vm.TrackedOperators.Should().OnlyContain(e => !e.IsExpired && e.ExpiresAt == 0);
    }

    [Fact]
    public void MergedTeamsPromoteTransitionAndKeepExistingFinalRequirement()
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        vm.TrackLineup(new Lineup { EarlySlots = [new() { OperatorName = "角峰" }] });
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰", IsElite = true, Equipments = ["盾牌"] }] });
        vm.TrackLineup(new Lineup { EarlySlots = [new() { OperatorName = "角峰", Equipments = ["过渡装备"] }] });
        vm.SelectStage(vm.StageChoices.Single(c => c.LineupId == vm.SelectedStageChoice!.LineupId && c.StageId == "early"));
        var entry = vm.TrackedOperators.Should().ContainSingle().Which;
        entry.Role.Should().Be(TrackingRole.Final);
        entry.IsElite.Should().BeTrue();
        entry.Equipments.Should().BeEquivalentTo("盾牌", "过渡装备");
        vm.TrackedEquipment.Select(e => e.Name).Should().BeEquivalentTo("盾牌", "过渡装备");
    }

    [Theory]
    [InlineData(false, false, false, "待获取")]
    [InlineData(false, true, false, "已完成")]
    [InlineData(true, false, false, "待获取")]
    [InlineData(true, true, false, "待精锐")]
    [InlineData(true, true, true, "已完成")]
    public void ProgressDescribesTargetCompletion(bool targetElite, bool owned, bool elite, string expected)
    {
        var state = new DeployPoolState();
        state.SetOwned("角峰", owned);
        state.SetElite("角峰", elite);
        var vm = new TrackingViewModel();
        vm.SetDeployPool(state);
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰", IsElite = targetElite }] });
        vm.OperatorProgress(vm.TrackedOperators.Single()).Should().Be(expected);
    }

    [Fact]
    public void ManualTrackingRespectsOwnedStateAndClearingDoesNotChangeThePool()
    {
        var state = new DeployPoolState { Owned = ["角峰"], Elite = ["角峰"], Counts = { ["角峰"] = 2 } };
        var vm = new TrackingViewModel();
        vm.SetDeployPool(state);
        vm.AddTracking("角峰", TrackingType.Operator);
        vm.IsTracked("角峰").Should().BeFalse();
        vm.AddTracking("角峰", TrackingType.Operator);
        vm.IsTracked("角峰").Should().BeFalse();
        vm.ClearAllTracking();
        state.CountOf("角峰").Should().Be(2);
        state.IsElite("角峰").Should().BeTrue();
    }

    [Fact]
    public void LoadingLegacyEntriesPreservesTheirGroupingAndDoesNotInventPhases()
    {
        var vm = new TrackingViewModel();
        vm.LoadEntries([new() { Name = "旧记录", Role = TrackingRole.Final }]);
        vm.TrackedOperators.Should().ContainSingle().Which.Role.Should().Be(TrackingRole.Final);
        vm.TrackedOperators.Single().Stages.Should().BeEmpty();
    }
}
