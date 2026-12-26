using HongxueCompanion.Core.GameState;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.ViewModels;

public class AcquiredTrackingTests
{
    [Theory]
    [InlineData(false, false, false, "待获取")]
    [InlineData(false, true, false, "已完成")]
    [InlineData(true, true, false, "待精锐")]
    [InlineData(true, true, true, "已完成")]
    public void AlwaysTrackIgnoresOwnershipUntilDisabled(bool targetElite, bool owned, bool elite, string progress)
    {
        var pool = new DeployPoolState();
        pool.SetOwned("角峰", owned);
        pool.SetElite("角峰", elite);
        var vm = new TrackingViewModel();
        vm.SetDeployPool(pool);
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰", IsElite = targetElite }] });
        var changes = new List<bool>();
        vm.SourcesChanged += changes.Add;
        vm.ToggleAlwaysTrack("角峰");
        Assert.Equal([false], changes);
        vm.SyncDeployPool();
        vm.SetOperatorAcquired("角峰", true);
        var shop = new List<ShopItem> { new() { Name = "角峰" } };
        foreach (var overview in new[] { false, true })
        {
            vm.ShowAllStages = overview;
            var entry = Assert.Single(vm.DisplayOperators);
            Assert.False(entry.IsAcquired);
            Assert.Equal("持续追踪", vm.OperatorProgress(entry));
            GameStateUpdater.UpdateShopTracking(shop, vm.ShopTrackingEntries);
            Assert.True(shop[0].IsTracked);
        }
        vm.SetAlwaysTrack("角峰", false);
        var restored = Assert.Single(vm.TrackedOperators);
        Assert.Equal(progress, vm.OperatorProgress(restored));
        Assert.Equal(progress == "已完成", restored.IsAcquired);
        GameStateUpdater.UpdateShopTracking(shop, vm.ShopTrackingEntries);
        Assert.Equal(!restored.IsAcquired, shop[0].IsTracked);
    }

    [Fact]
    public void AlwaysTrackOverridesStaleCompletionButRespectsStageAndExpiry()
    {
        var entry = new TrackingEntry { Name = "角峰", AlwaysTrack = true, IsAcquired = true };
        var item = new ShopItem { Name = entry.Name };
        GameStateUpdater.UpdateShopTracking([item], [entry]);
        Assert.True(item.IsTracked);
        entry.IsStageActive = false;
        GameStateUpdater.UpdateShopTracking([item], [entry]);
        Assert.False(item.IsTracked);
        entry.IsStageActive = true;
        entry.IsExpired = true;
        GameStateUpdater.UpdateShopTracking([item], [entry]);
        Assert.False(item.IsTracked);
        Assert.Equal("已过期", new TrackingViewModel().OperatorProgress(entry));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    public void LineupTargetUsesOwnedOrEliteState(bool targetElite, bool owned, bool elite, bool acquired)
    {
        var state = new DeployPoolState();
        state.SetOwned("角峰", owned);
        state.SetElite("角峰", elite);
        var vm = new TrackingViewModel();
        vm.SetDeployPool(state);
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰", IsElite = targetElite }] });
        vm.TrackedOperators.Should().ContainSingle().Which.IsAcquired.Should().Be(acquired);
        vm.IsTracked("角峰").Should().Be(!acquired);
        vm.TrackedOperators.Single().IsElite.Should().Be(targetElite);
        var shop = new List<ShopItem> { new() { Name = "角峰" } };
        GameStateUpdater.UpdateShopTracking(shop, vm.ActiveEntries.ToList());
        shop.Single().IsTracked.Should().Be(!acquired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationAndRestoredPoolRespectTheTarget(bool targetElite)
    {
        var state = new DeployPoolState { Owned = ["角峰"], Elite = ["角峰"] };
        var vm = new TrackingViewModel();
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰", IsElite = targetElite, Equipments = ["盾牌"] }] });
        vm.SetDeployPool(state);
        vm.IsTracked("角峰").Should().BeFalse();
        vm.TrackedEquipment.Should().ContainSingle().Which.Name.Should().Be("盾牌");
        state.SetElite("角峰", false);
        vm.SyncDeployPool();
        vm.IsTracked("角峰").Should().Be(targetElite);
        state.SetOwned("角峰", false);
        vm.SyncDeployPool();
        vm.IsTracked("角峰").Should().BeTrue();
        vm.TrackedEquipment.Should().ContainSingle().Which.Name.Should().Be("盾牌");
        state.SetOwned("角峰", true);
        vm.LoadEntries(vm.AllEntries.ToList());
        vm.IsTracked("角峰").Should().Be(targetElite);
        state.SetElite("隐现", true);
        vm.SyncDeployPool();
        vm.TrackedOperators.Should().ContainSingle();
    }

    [Fact]
    public void RetargetingOwnedOperatorToEliteResumesTracking()
    {
        var vm = new TrackingViewModel();
        vm.SetDeployPool(new DeployPoolState { Owned = ["角峰"] });
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰" }] });
        vm.IsTracked("角峰").Should().BeFalse();
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰", IsElite = true }],
            EarlySlots = [new() { OperatorName = "角峰" }] });
        vm.IsTracked("角峰").Should().BeTrue();
        vm.TrackedOperators.Single().IsElite.Should().BeTrue();
    }

    [Fact]
    public void EliteCompletionAndCancellationKeepTheRowAndUpdateShopMarkers()
    {
        var vm = new TrackingViewModel();
        vm.AddTracking("角峰", TrackingType.Operator);
        var shop = new List<ShopItem> { new() { Name = "角峰" } };
        foreach (var acquired in new[] { true, true, false, false, true, false })
        {
            vm.SetOperatorAcquired("角峰", acquired);
            vm.TrackedOperators.Should().ContainSingle().Which.IsAcquired.Should().Be(acquired);
            GameStateUpdater.UpdateShopTracking(shop, vm.ActiveEntries.ToList());
            shop.Single().IsTracked.Should().Be(!acquired);
        }
    }

    [Fact]
    public void EliteChangesForUntrackedPoolOperatorsDoNotCreateTrackingEntries()
    {
        var vm = new TrackingViewModel();
        vm.AddTracking("角峰", TrackingType.Operator);
        vm.SetOperatorAcquired("隐现", true);
        vm.SetOperatorAcquired("隐现", false);
        vm.AllEntries.Should().ContainSingle().Which.Name.Should().Be("角峰");
        vm.IsTracked("角峰").Should().BeTrue();
    }

    [Theory]
    [InlineData(TrackingType.Operator)]
    [InlineData(TrackingType.Equipment)]
    public void AcquiredButtonCanToggleRepeatedlyWithoutDuplicatingRows(TrackingType type)
    {
        var vm = new TrackingViewModel();
        vm.AddTracking("重复切换目标", type);
        var shop = new List<ShopItem> { new() { Name = "重复切换目标" } };
        for (var cycle = 0; cycle < 3; cycle++)
        {
            vm.ToggleAcquired("重复切换目标");
            vm.AllEntries.Should().ContainSingle().Which.IsAcquired.Should().BeTrue();
            GameStateUpdater.UpdateShopTracking(shop, vm.AllEntries.ToList());
            shop.Single().IsTracked.Should().BeFalse();
            vm.ToggleAcquired("重复切换目标");
            vm.AllEntries.Should().ContainSingle().Which.IsAcquired.Should().BeFalse();
            GameStateUpdater.UpdateShopTracking(shop, vm.AllEntries.ToList());
            shop.Single().IsTracked.Should().BeTrue();
        }
    }

    [Fact]
    public void AcquiringOperatorRetainsRecordAndPendingEquipmentRequirements()
    {
        var vm = new TrackingViewModel();
        vm.TrackLineup(new Lineup { Slots = [
            new() { OperatorName = "角峰", IsElite = true, Equipments = ["独占装备", "共享装备", "手动装备"] },
            new() { OperatorName = "隐现", Equipments = ["共享装备"] }
        ] });
        vm.AddTracking("手动装备", TrackingType.Equipment);
        var notifications = 0;
        vm.TrackedOperators.CollectionChanged += (_, _) => notifications++;

        vm.ToggleAcquired("角峰");

        vm.TrackedOperators.Should().HaveCount(2);
        var acquired = vm.TrackedOperators.Single(e => e.Name == "角峰");
        acquired.IsAcquired.Should().BeTrue();
        acquired.IsElite.Should().BeTrue();
        acquired.Equipments.Should().Equal("独占装备", "共享装备", "手动装备");
        vm.IsTracked("角峰").Should().BeFalse();
        vm.IsTracked("隐现").Should().BeTrue();
        vm.TrackedEquipment.Select(e => e.Name).Should().BeEquivalentTo("独占装备", "共享装备", "手动装备");
        notifications.Should().Be(1, "the existing save and overlay subscriptions need a collection notification");

        vm.AddTracking("角峰", TrackingType.Operator);
        vm.TrackedOperators.Should().HaveCount(2);
        vm.IsTracked("角峰").Should().BeTrue();
        vm.TrackedOperators.Single(e => e.Name == "角峰").IsElite.Should().BeTrue();
        vm.IsTracked("独占装备").Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AcquiringEquipmentPreservesDesiredRequirementsAndExplicitRemovalCancelsThem(bool manual)
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        var lineup = new Lineup { Slots = [
            new() { OperatorName = "角峰", Equipments = ["共享装备"] },
            new() { OperatorName = "隐现", Equipments = ["共享装备"] }
        ] };
        vm.TrackLineup(lineup);
        if (manual) vm.AddTracking("共享装备", TrackingType.Equipment);

        vm.ToggleAcquired("共享装备");

        vm.TrackedEquipment.Should().ContainSingle().Which.IsAcquired.Should().BeTrue();
        vm.IsTracked("共享装备").Should().BeFalse();
        vm.TrackedOperators.Should().OnlyContain(e => e.Equipments.Contains("共享装备")
            && e.Origins.All(o => o.Equipments.Contains("共享装备")));
        lineup.Slots.Should().OnlyContain(s => s.Equipments.Contains("共享装备"));
        vm.TrackLineup(lineup);
        vm.LoadEntries(vm.AllEntries.ToList());
        vm.TrackedEquipment.Should().ContainSingle().Which.IsAcquired.Should().BeTrue();
        vm.IsTracked("共享装备").Should().BeFalse("automatic refresh must not reactivate an acquired row");

        vm.ToggleAcquired("共享装备");
        vm.TrackedEquipment.Should().ContainSingle().Which.IsManual.Should().BeTrue();
        vm.IsTracked("共享装备").Should().BeTrue();
        vm.RemoveTracking("共享装备");
        vm.TrackedEquipment.Should().BeEmpty();
        vm.TrackedOperators.Should().OnlyContain(e => !e.Equipments.Contains("共享装备"));
    }

    [Fact]
    public void MergeAndPlannedEquipmentChangesDoNotLoseAcquiredState()
    {
        var vm = new TrackingViewModel { TrackMultipleLineups = true };
        var lineup = new Lineup { Slots = [new() { OperatorName = "角峰", Equipments = ["变形同构体", "炎国短刀"] }] };
        vm.TrackLineup(lineup);
        vm.ToggleAcquired("角峰");
        vm.ClearPlannedTransformation("角峰", "炎国短刀", EquipmentTestData.Rules);
        vm.TrackedOperators.Single().IsAcquired.Should().BeTrue();
        vm.TrackedEquipment.Should().BeEmpty();

        vm.TrackLineup(lineup).Operators.Should().Be(1);
        vm.TrackedOperators.Should().ContainSingle().Which.IsAcquired.Should().BeFalse();
        vm.ToggleAcquired("角峰");
        vm.RemoveTracking("角峰");
        vm.TrackedOperators.Should().BeEmpty();
    }

    [Fact]
    public void CachedShopHighlightsIgnoreAcquiredRowsImmediately()
    {
        var vm = new TrackingViewModel();
        vm.AddTracking("角峰", TrackingType.Operator);
        vm.AddTracking("盾牌", TrackingType.Equipment);
        vm.AddTracking("隐现", TrackingType.Operator);
        var shop = new List<ShopItem> { new() { Name = "角峰" }, new() { Name = "盾牌" }, new() { Name = "隐现" } };
        GameStateUpdater.UpdateShopTracking(shop, vm.AllEntries.ToList());
        shop.Should().OnlyContain(i => i.IsTracked);
        vm.ToggleAcquired("角峰");
        vm.ToggleAcquired("盾牌");
        GameStateUpdater.UpdateShopTracking(shop, vm.AllEntries.ToList());
        shop.Where(i => i.IsTracked).Select(i => i.Name).Should().Equal("隐现");
        vm.AllEntries.Should().HaveCount(3);
    }
}
