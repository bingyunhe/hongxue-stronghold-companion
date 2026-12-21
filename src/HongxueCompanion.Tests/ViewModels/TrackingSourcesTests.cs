// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.ViewModels;

public class TrackingSourcesTests
{
    [Fact]
    public void ClearingLineupTrackingRemovesBothIdSetsAndPreservesIndependentTargets()
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        vm.AddTracking("共用", TrackingType.Operator);
        vm.AddTracking("独立干员", TrackingType.Operator);
        vm.AddTracking("手动装备", TrackingType.Equipment);
        vm.TrackLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "共用", Equipments = ["仅A装备"] }, new() { OperatorName = "仅A" }] });
        vm.TrackLineup(new Lineup { Id = "b", Slots = [new() { OperatorName = "共用", Equipments = ["手动装备"] }, new() { OperatorName = "仅B" }] });
        vm.RecordEquipmentPurchase("仅A装备");
        vm.ClearLineupTracking();

        vm.TrackedLineupIds.Should().BeEmpty();
        vm.LinkedLineupIds.Should().BeEmpty();
        vm.TrackedOperators.Select(e => e.Name).Should().BeEquivalentTo("共用", "独立干员");
        vm.TrackedOperators.Single(e => e.Name == "共用").Equipments.Should().BeEmpty();
        vm.TrackedEquipment.Should().ContainSingle().Which.Name.Should().Be("手动装备");
        vm.CaptureState().PurchasedEquipment.Should().Contain("仅A装备");
    }

    [Fact]
    public void BulkOperationsPublishOnlyOneCompletedRefresh()
    {
        var vm = new TrackingViewModel();
        var first = new Lineup { Id = "a", Slots = [new() { OperatorName = "甲", Equipments = ["装备甲"] }, new() { OperatorName = "乙" }] };
        var second = new Lineup { Id = "b", Slots = [new() { OperatorName = "丙", Equipments = ["装备乙"] }, new() { OperatorName = "丁" }] };
        var route = new PlannedRoute { Stages = [new RouteStage(new("成型阵容", 6, 6, 0, 1),
            [new RouteOperator("戊", 1, "", RouteOperatorRole.Final), new RouteOperator("己", 1, "", RouteOperatorRole.Final)], []) { IsFinal = true }] };
        int refreshes = 0;
        vm.TrackedOperators.CollectionChanged += (_, _) => { if (!vm.StageTargetsUpdating) refreshes++; };
        vm.TrackedEquipment.CollectionChanged += (_, _) => { if (!vm.StageTargetsUpdating) refreshes++; };
        vm.StageStateChanged += () => refreshes++;
        vm.UpgradeReminderStateChanged += () => refreshes++;
        vm.SourcesChanged += _ =>
        {
            vm.StageTargetsUpdating.Should().BeFalse();
            refreshes++;
        };

        foreach (Action operation in new Action[] { () => vm.TrackLineup(first), () => vm.TrackLineup(second),
                     () => vm.ApplyTrackedLineup(second), () => vm.UntrackLineup(second.Id), () => vm.TrackLineup(first),
                     () => vm.TrackRoute(route), vm.ClearAllTracking, () => vm.TrackLineup(first), vm.ClearLineupTracking })
        {
            refreshes = 0;
            operation();
            refreshes.Should().Be(1);
        }
    }

    [Fact]
    public void ApplyingOneLineupPreservesSharedTargetsManualTargetsAndOtherLineups()
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        vm.LoadEntries([new() { Name = "共用", Equipments = ["手动需求"] }]);
        vm.AddTracking("手动装备", TrackingType.Equipment);
        vm.TrackLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "共用", Equipments = ["A装备"] }, new() { OperatorName = "仅A" }] });
        vm.TrackLineup(new Lineup { Id = "b", Slots = [new() { OperatorName = "共用", IsElite = true, Equipments = ["B装备"] }, new() { OperatorName = "仅B" }] });
        vm.TrackedLineupIds.Should().BeEquivalentTo("a", "b");
        vm.TrackMultipleLineups = false; // Editing applies to this source even if the setting changes afterwards.
        vm.ApplyTrackedLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "新A" }] });
        vm.TrackedOperators.Select(e => e.Name).Should().BeEquivalentTo("共用", "仅B", "新A");
        vm.TrackedOperators.Single(e => e.Name == "共用").IsElite.Should().BeTrue();
        vm.TrackedEquipment.Select(e => e.Name).Should().BeEquivalentTo("手动需求", "B装备", "手动装备");
        vm.TrackedLineupIds.Should().BeEquivalentTo("a", "b");
        vm.ApplyTrackedLineup(new Lineup { Id = "b" });
        vm.TrackedOperators.Select(e => e.Name).Should().BeEquivalentTo("共用", "新A");
        vm.TrackedOperators.Single(e => e.Name == "共用").Equipments.Should().Equal("手动需求");
        vm.TrackedEquipment.Select(e => e.Name).Should().BeEquivalentTo("手动需求", "手动装备");
        vm.TrackedLineupIds.Should().BeEquivalentTo("a");
    }

    [Fact]
    public void ManualAdditionAndRouteRequirementsSurviveLineupEdits()
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        vm.TrackLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "手动保留" }, new() { OperatorName = "路线保留" }] });
        vm.AddTracking("手动保留", TrackingType.Operator);
        vm.TrackRoute(new PlannedRoute { Stages = [new RouteStage(new("成型阵容", 6, 6, 0, 1),
            [new RouteOperator("路线保留", 1, "", RouteOperatorRole.Final)], []) { IsFinal = true }] });
        vm.ApplyTrackedLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "新目标" }] });
        vm.TrackedOperators.Select(e => e.Name).Should().BeEquivalentTo("手动保留", "路线保留", "新目标");
    }

    [Fact]
    public void StateChangesDoNotCreateManualOriginsAndRemovedTargetsDoNotReturn()
    {
        var state = new DeployPoolState();
        var vm = new TrackingViewModel();
        vm.SetDeployPool(state);
        vm.TrackLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "旧目标", IsElite = true }] });
        state.SetOwned("旧目标", true);
        state.SetElite("旧目标", true);
        vm.SyncDeployPool();
        state.SetElite("旧目标", false);
        vm.SyncDeployPool();
        vm.TrackedOperators.Single().Origins.Should().OnlyContain(o => o.LineupId == "a");
        vm.ApplyTrackedLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "新目标" }] });
        vm.TrackedOperators.Should().ContainSingle().Which.Name.Should().Be("新目标");
        state.IsOwned("旧目标").Should().BeTrue();
    }

    [Fact]
    public void ReplacementClearingAndRemovingLastTargetResetHighlights()
    {
        var vm = new TrackingViewModel();
        vm.TrackLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "甲" }] });
        vm.TrackLineup(new Lineup { Id = "b", Slots = [new() { OperatorName = "乙" }] });
        vm.TrackedLineupIds.Should().BeEquivalentTo("b");
        vm.RemoveTracking("乙");
        vm.TrackedLineupIds.Should().BeEmpty();
        vm.TrackLineup(new Lineup { Id = "c", Slots = [new() { OperatorName = "丙" }] });
        vm.ClearAllTracking();
        vm.TrackedLineupIds.Should().BeEmpty();
        Action apply = () => vm.ApplyTrackedLineup(new Lineup { Id = "missing" });
        apply.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task AtomicStateRoundTripKeepsAssociationsAndMakesLegacyBackup()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tracking-origins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var settings = new SettingsManager(folder);
        const string legacy = "[{\"name\":\"旧记录\",\"type\":0}]";
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "data", "tracking.json"), legacy);
            var vm = new TrackingViewModel { TrackMultipleLineups = true };
            vm.LoadState(await settings.LoadTrackingStateAsync(EquipmentTestData.Rules));
            vm.TrackedLineupIds.Should().BeEmpty("legacy operator overlap must not guess the source lineup");
            vm.TrackLineup(new Lineup { Id = "a", Name = "阵容A", Slots = [new() { OperatorName = "角峰", IsElite = true }] });
            await settings.SaveTrackingStateAsync(vm.CaptureState());
            var backup = Directory.GetFiles(Path.Combine(folder, "backups"), "*.pre-sources-*.bak").Should().ContainSingle().Which;
            (await File.ReadAllTextAsync(backup)).Should().Be(legacy);
            var restored = new TrackingViewModel();
            restored.LoadState(await settings.LoadTrackingStateAsync(EquipmentTestData.Rules));
            restored.TrackedLineupIds.Should().BeEquivalentTo("a");
            restored.TrackedOperators.Single(e => e.Name == "角峰").Origins.Should().ContainSingle().Which.LineupId.Should().Be("a");
            restored.ApplyTrackedLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "流明" }] });
            restored.TrackedOperators.Select(e => e.Name).Should().BeEquivalentTo("旧记录", "流明");
            var legacyHidden = restored.CaptureState();
            legacyHidden.Lineups[0] = legacyHidden.Lineups[0] with { Highlighted = false };
            restored.LoadState(legacyHidden);
            await settings.SaveTrackingStateAsync(restored.CaptureState());
            var hidden = new TrackingViewModel();
            hidden.LoadState(await settings.LoadTrackingStateAsync(EquipmentTestData.Rules));
            hidden.TrackedLineupIds.Should().BeEquivalentTo("a");
            hidden.ClearLineupTracking();
            hidden.LinkedLineupIds.Should().BeEmpty();
            hidden.TrackedOperators.Should().ContainSingle().Which.Name.Should().Be("旧记录");
            Directory.GetFiles(Path.Combine(folder, "backups"), "*.pre-sources-*.bak").Should().ContainSingle();
            Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ApplyingNewTargetsPreservesOwnedEliteAndDuplicateCounts()
    {
        var state = new DeployPoolState { Owned = ["角峰"], Elite = ["角峰"], Counts = { ["角峰"] = 2 } };
        var vm = new TrackingViewModel();
        vm.SetDeployPool(state);
        vm.TrackLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "角峰" }] });
        vm.ApplyTrackedLineup(new Lineup { Id = "a", Slots = [new() { OperatorName = "角峰", IsElite = true }] });
        vm.IsTracked("角峰").Should().BeFalse();
        state.CountOf("角峰").Should().Be(2);
        state.IsElite("角峰").Should().BeTrue();
    }
}
