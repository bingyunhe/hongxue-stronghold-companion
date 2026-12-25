using HongxueCompanion.Core.GameState;
using HongxueCompanion.Core.Models;
using FluentAssertions;

namespace HongxueCompanion.Tests.GameState;

public class GameStateUpdaterTests
{
    [Fact]
    public void FirstExactActiveStageWinsEvenWhenDisabled()
    {
        var settings = new ShopMarkerSettings { Mode = ShopMarkerMode.Text, Rules = [
            new() { Stage = "前期", Label = "前" }, new() { Stage = "突击", Label = "冲" },
            new() { Stage = "后期", Label = "后" }, new() { Stage = "成型", Label = "终" }] };
        var item = new ShopItem { Name = "折光" };
        var entry = new TrackingEntry { Name = item.Name, Stages = "超前期 · 突击 · 后期", Role = TrackingRole.Transition };
        List<TrackingEntry> tracked = [entry, new() { Name = item.Name, Stages = "前期", IsStageActive = false },
            new() { Name = item.Name, Stages = "前期", IsExpired = true }, new() { Name = item.Name, Stages = "前期", IsAcquired = true }];
        void Update() => GameStateUpdater.UpdateShopTracking([item], tracked, settings);
        Update();
        Assert.True(item.IsTransition);
        Assert.Equal("冲", item.Marker.Label);
        settings.Rules.Reverse();
        Update();
        Assert.Equal("后", item.Marker.Label);
        settings.Rules[1].Enabled = false;
        Update();
        Assert.False(item.Marker.Visible);
        Assert.True(item.IsTracked);
        entry.IsAcquired = true;
        Update();
        Assert.False(item.IsTracked || item.Marker.Visible);
        tracked.Add(new() { Name = item.Name, IsManual = false });
        Update();
        Assert.Equal("终", item.Marker.Label);
        tracked[^1].IsManual = true;
        settings.Main.Enabled = false;
        Update();
        Assert.False(item.Marker.Visible);
        Assert.Equal("必抓", item.Marker.Label);
    }

    [Theory]
    [InlineData(TrackedEquipmentKind.Planned, TrackingRole.Final, "必")]
    [InlineData(TrackedEquipmentKind.Priority, TrackingRole.Final, "必")]
    [InlineData(TrackedEquipmentKind.Candidate, TrackingRole.Final, "备")]
    [InlineData(TrackedEquipmentKind.Planned, TrackingRole.Transition, "备")]
    public void EquipmentBindingHonoursRoleKindAndOrder(TrackedEquipmentKind kind, TrackingRole role, string label)
    {
        var settings = new ShopMarkerSettings { Rules = [
            new() { BindTarget = ShopMarkerTarget.RequiredEquipment, Label = "必" },
            new() { BindTarget = ShopMarkerTarget.AlternativeEquipment, Label = "备" },
            new() { BindTarget = ShopMarkerTarget.AllEquipment, Label = "全" }] };
        var item = new ShopItem { Name = "源石溶剂" };
        var entry = new TrackingEntry { Name = item.Name, Type = TrackingType.Equipment, EquipmentKind = kind, Role = role };
        GameStateUpdater.UpdateShopTracking([item], [entry], settings);
        Assert.Equal(label, item.Marker.Label);
        settings.Rules.Reverse();
        GameStateUpdater.UpdateShopTracking([item], [entry], settings);
        Assert.Equal("全", item.Marker.Label);
        entry.Type = TrackingType.Operator;
        GameStateUpdater.UpdateShopTracking([item], [entry], settings);
        Assert.Equal(entry.IsTransition ? "过渡" : "必抓", item.Marker.Label);
    }

    [Fact]
    public void UpdateShop_MatchesTrackedItems()
    {
        var tracked = new List<TrackingEntry>
        {
            new() { Name = "角峰", Type = TrackingType.Operator },
            new() { Name = "不屈弹射器", Type = TrackingType.Equipment }
        };
        var shopItems = new List<ShopItem>
        {
            new() { Name = "隐现", Price = 8 },
            new() { Name = "角峰", Price = 4 },
            new() { Name = "不屈弹射器", Price = 3 }
        };

        GameStateUpdater.UpdateShopTracking(shopItems, tracked);

        shopItems.First(s => s.Name == "角峰").IsTracked.Should().BeTrue();
        shopItems.First(s => s.Name == "不屈弹射器").IsTracked.Should().BeTrue();
        shopItems.First(s => s.Name == "隐现").IsTracked.Should().BeFalse();
        shopItems.Should().OnlyContain(s => !s.IsTransition);
    }

    [Fact]
    public void UpdateShop_MarksTransitionOperators()
    {
        var tracked = new List<TrackingEntry>
        {
            new() { Name = "角峰", Type = TrackingType.Operator },
            new() { Name = "芬", Type = TrackingType.Operator, Role = TrackingRole.Transition }
        };
        var shopItems = new List<ShopItem> { new() { Name = "角峰" }, new() { Name = "芬" }, new() { Name = "隐现" } };

        GameStateUpdater.UpdateShopTracking(shopItems, tracked);

        shopItems.Single(s => s.Name == "角峰").IsTransition.Should().BeFalse();
        shopItems.Single(s => s.Name == "芬").Should().Match<ShopItem>(s => s.IsTracked && s.IsTransition);
        shopItems.Single(s => s.Name == "隐现").IsTransition.Should().BeFalse();
    }

    [Fact]
    public void ComputeCovenantCounts_FromFieldAndBench()
    {
        var operators = new List<Operator>
        {
            new() { Name = "角峰", CoreCovenants = ["谢拉格"], AdditionalCovenants = ["坚守"] },
            new() { Name = "深巡", CoreCovenants = ["阿戈尔"], AdditionalCovenants = [] },
            new() { Name = "红豆", CoreCovenants = [], AdditionalCovenants = ["不屈"] }
        };
        var owned = new List<(string Name, int Count)>
        {
            ("角峰", 2), ("深巡", 1), ("红豆", 1)
        };

        var counts = GameStateUpdater.ComputeCovenantCounts(owned, operators);

        counts["谢拉格"].Should().Be(2);
        counts["阿戈尔"].Should().Be(1);
        counts["不屈"].Should().Be(1);
        counts["坚守"].Should().Be(2);
    }
}
