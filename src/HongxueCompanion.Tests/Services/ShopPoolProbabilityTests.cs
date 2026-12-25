using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Services;

public sealed class ShopPoolProbabilityTests
{
    private static Operator Card(string name, int tier) => new() { Name = name, Tier = tier };

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void CountsByTierAndMuelsyse(bool multi, int scale)
    {
        var presets = Enumerable.Range(1, 6).Select(i => Card(i.ToString(), i)).Append(Card("缪尔赛思", 6));
        var pool = ShopPoolProbability.Calculate(multi, 6, presets, [], new Dictionary<string, int>(), null, 0);
        int[] counts = [12, 14, 18, 16, 8, 5, 4];
        Assert.Equal(counts.Select(n => n * scale), pool.Odds.Values.Select(o => o.Initial));
        Assert.Equal(77 * scale, pool.Initial);
        Assert.Equal(pool.Initial, pool.Remaining);
    }

    [Fact]
    public void SharedSixAndIndependentCarriedCardsUseTheSameDenominator()
    {
        Operator[] preset = [Card("纯烬艾雅法拉", 6)];
        var team = new Dictionary<string, int> { ["纯烬艾雅法拉"] = 9, ["令"] = 16, ["伊内丝"] = 10 };
        Dictionary<string, int> own = [];
        var single = ShopPoolProbability.Calculate(true, 6, preset, [new("令", 5)], own, team, 0);
        var pool = ShopPoolProbability.Calculate(true, 6, preset, [new("令", 5), new("伊内丝", 6)], own, team, 0);
        Assert.Equal((27, 36, 5), (pool.Remaining, pool.Initial, pool.Slots));
        var shared = pool.Odds["纯烬艾雅法拉"];
        Assert.Equal((1, 10, 9), (shared.Remaining, shared.Initial, shared.Teammates));
        Assert.True(shared.Low);
        Assert.Equal(5d / 27, shared.Rate, 12);
        Assert.Equal(1 - Math.Pow(26d / 27, 5), shared.AtLeastOne, 12);
        Assert.True(single.Odds["纯烬艾雅法拉"].Rate > shared.Rate);
        Assert.Equal(16, pool.Odds["令"].Remaining);
        Assert.Equal(10, pool.Odds["伊内丝"].Remaining);
        Assert.True(pool.Odds["令"].IsCustom);
        Assert.Equal(0, pool.Odds["令"].Teammates);
        Assert.Equal(1, pool.Odds["令"].Rate);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    [InlineData(5, 4)]
    [InlineData(6, 5)]
    public void LockedCardsAndOverdrawDoNotConsumeOtherTiers(int level, int slots)
    {
        var pool = ShopPoolProbability.Calculate(false, level, [Card("甲", 1), Card("乙", 6)], [new("丙", 5)],
            new Dictionary<string, int> { ["甲"] = 15, ["乙"] = 1 }, new Dictionary<string, int> { ["丙"] = 8 }, 2);
        Assert.Equal(slots, pool.Slots);
        Assert.Equal(level == 6 ? 12 : level == 5 ? 8 : 0, pool.Remaining);
        Assert.Equal(level == 6 ? 25 : level == 5 ? 20 : 12, pool.Initial);
        Assert.Equal("已空 · 0%", pool.Odds["甲"].Badge);
        Assert.Equal(0, pool.Odds["甲"].AtLeastOne);
        if (level == 6) return;
        Assert.Equal("6级解锁", pool.Odds["乙"].Badge);
        Assert.Equal(0, pool.Odds["乙"].Rate);
    }

    [Fact]
    public void LiveRosterWinsOverEstimatesAndUnboughtSlotsOnlyChangeMultiplier()
    {
        var vm = new TrackingViewModel { ManualTerminalLevel = 6, Economy = new(1, 8, null, true, "险境模拟", true) };
        vm.SetDeployPool(new() { Owned = ["折光"], Elite = ["折光"], Counts = new() { ["折光"] = 2 },
            CarriedCustom = [new("令", 5)] });
        Operator[] list = [Card("折光", 2), Card("纯烬艾雅法拉", 6)];
        var frame = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Round: new(1, 3),
            Economy: new(8, 6, 0, 0, [new(0, 1, 0, false), new(1, 1, 0, false), new(2, 1, 0, false),
                new(3, 1, 0, false), new(4, 1, 10, true), new(5, 1, 288, false), new(6, 1, 312, false)]),
            Pieces: [new(1, 0x20005), new(300, -1)], Diy: [new(0, 9)], TeammatePresets: [new(5, 9)]);
        var state = new PassiveMatchSnapshot().Apply(new(1, 1, 1, frame));
        vm.UpdateShopPool(list, new(), state, 0, 0, false, 0);
        var pool = vm.ShopPool!;
        Assert.Equal((39, 54, 6), (pool.Remaining, pool.Initial, pool.Slots));
        Assert.Equal(3, pool.Odds["折光"].Own);
        Assert.Equal(3, pool.Odds["令"].Own);
        Assert.Equal(1, pool.Odds["纯烬艾雅法拉"].Remaining);
        Assert.Contains("随场景同步", pool.Odds["纯烬艾雅法拉"].Details);
        vm.UpdateShopPool(list, new(), state, 0, 0, false, 0);
        Assert.Same(pool, vm.ShopPool);
        vm.UpdateShopPool(list, new(), state.Apply(new(1, 2, 2, frame with { Pieces = [], TeammatePresets = [] })), 0, 0, false, 0);
        Assert.Equal(54, vm.ShopPool!.Remaining);
        vm.UpdateShopPool(list, new(), state, 0, 1, false, 7);
        Assert.Equal((50, 7), (vm.ShopPool!.Remaining, vm.ShopPool.Slots));
        Assert.Contains("未计队友", vm.ShopPoolSummary);
    }

    [Fact]
    public void BansModeAndActualCarryAreAppliedOnlyInAnActiveGame()
    {
        var vm = new TrackingViewModel { DetectedTerminalLevel = 5, IsTerminalLevelRestored = true };
        var bans = new BanViewModel();
        bans.SetBans(["手动"]);
        bans.SetCovenantBans(["炎"]);
        vm.SetDeployPool(new() { CarriedCustom = [new("已携带", 5)] });
        Operator[] list = [Card("手动", 1), Card("可用", 1), new() { Name = "轮替", Tier = 1, IsRotatedOut = true },
            new() { Name = "盟约禁用", Tier = 2, CoreCovenants = ["炎"] },
            new() { Name = "模式缺失", Tier = 3, AdditionalCovenants = ["奇迹"] },
            new() { Name = "备选", Tier = 5, IsCustom = true, IsSelectedCustom = true }];
        void Update(bool ended = false) => vm.UpdateShopPool(list, bans, null, 0, 0, ended, 0);
        Update();
        Assert.Null(vm.ShopPool);
        vm.Economy = new(2, 0, null, false, "规程等级3", true);
        Update();
        Assert.Null(vm.ShopPool);
        vm.IsTerminalLevelRestored = false;
        Update();
        Assert.Equal(["可用", "已携带"], vm.ShopPool!.Odds.Keys);
        Assert.Equal(20, vm.ShopPool.Initial);
        vm.Economy = vm.Economy with { Mode = "标准模拟" };
        Update();
        Assert.Equal(40, vm.ShopPool!.Initial);
        Update(true);
        Assert.Null(vm.ShopPool);
        Assert.Null(vm.ShopPoolSummary);
    }
}
