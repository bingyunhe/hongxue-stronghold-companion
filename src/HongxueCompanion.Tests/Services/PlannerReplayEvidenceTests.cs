using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

public class PlannerReplayEvidenceTests
{
    [Fact]
    public void PairedStylesUseTheSameRunsAndMeasureTheRequestedMembers()
    {
        var members = new[] { "哈洛德", "水灯心", "涤火杰西卡", "烛煌", "Miss.Christine", "白铁", "华法琳", "罗比菈塔" };
        var team = new PlannedLineup(8, 0, members.Select(n => new PlannedOperator(n, null, [])).ToArray(),
            new Dictionary<string, int>(), false);
        var replay = PlannerReplayEvidence.Compare("维多利亚", team)!;
        replay.Core.Runs.Should().Be(replay.Small.Runs).And.BeGreaterThan(0);
        replay.Core.Coverage.Should().BeInRange(0, replay.Core.Runs * 8);
        replay.Detail(AutoPlanStyle.CoreFirst).Should().Contain("目标 8 人").And.Contain("最少持有").And.Contain("SP8 单人模拟");
        replay.Detail(AutoPlanStyle.SmallFirst).Should().Contain($"首领通过 {replay.Small.Clears}/{replay.Small.Runs} 局");
        PlannerReplayEvidence.Compare("未知盟约", team).Should().BeNull();
        PlannerReplayEvidence.Compare("维多利亚", team with { Strategy = PlannerStrategy.Mech }).Should().BeNull();
    }

    [Theory]
    [InlineData("炎", 33, 32, 32)]
    [InlineData("萨尔贡", 48, 44, 44)]
    [InlineData("维多利亚", 34, 34, 33)]
    [InlineData("谢拉格", 35, 33, 34)]
    [InlineData("阿戈尔", 41, 41, 41)]
    [InlineData("叙拉古", 35, 34, 35)]
    [InlineData("卡西米尔", 34, 34, 34)]
    [InlineData("乌萨斯", 37, 37, 37)]
    [InlineData("伊比利亚", 27, 25, 24)]
    [InlineData("莱塔尼亚", 36, 36, 36)]
    public void AllCoresUseTheirOwnPairedReplays(string covenant, int pairs, int coreClears, int smallClears)
    {
        var replay = PlannerReplayEvidence.Compare(covenant, ["罗比菈塔"]);
        replay.Should().NotBeNull();
        replay!.Core.Runs.Should().Be(pairs);
        replay.Small.Runs.Should().Be(pairs);
        replay.Core.Clears.Should().Be(coreClears);
        replay.Small.Clears.Should().Be(smallClears);
    }

    [Fact]
    public void YanTeamIncludesCoreCustomOperatorsAndCumulativePurchases()
    {
        string[] members = ["乌有", "老鲤", "烛煌", "仇白", "截云", "拜松", "赤刃明霄陈", "斩业星熊"];
        var team = new PlannedLineup(8, 0, members.Select(n => new PlannedOperator(n, null, ["炎"])).ToArray(),
            new Dictionary<string, int>(), false);
        var replay = PlannerReplayEvidence.Compare("炎", team);
        replay.Should().NotBeNull();
        replay!.Members.Should().Be(8);
        replay.Core.Runs.Should().Be(replay.Small.Runs).And.BePositive();
        foreach (var name in new[] { "赤刃明霄陈", "斩业星熊" })
        {
            var rates = Enumerable.Range(1, 6).Select(t => PlannerReplayEvidence.EarlyPurchaseRate(name, t)!.Value).ToArray();
            rates.Should().BeInAscendingOrder();
            rates.Take(4).Should().OnlyContain(rate => rate == 0);
            rates[4].Should().BePositive();
        }
    }

    [Fact]
    public void AcquisitionUsesCumulativeRunsAndKeepsUnknownOperatorsDistinct()
    {
        var rates = Enumerable.Range(1, 6).Select(t => PlannerReplayEvidence.EarlyPurchaseRate("罗比菈塔", t)!.Value).ToArray();
        rates.Should().BeInAscendingOrder();
        rates.Should().OnlyContain(rate => rate >= 0 && rate <= 1);
        PlannerReplayEvidence.EarlyPurchaseRate("自选样例", 4).Should().BeNull();
    }
}
