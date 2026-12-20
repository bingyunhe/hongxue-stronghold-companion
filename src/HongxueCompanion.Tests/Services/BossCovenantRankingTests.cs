using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

public class BossCovenantRankingTests
{
    private static AutoPlanCandidate Plan(string core, int transforms = 0) => new()
    {
        MainCovenant = core, MainGoal = new(core, 2, 6, false, true),
        Final = new(8, transforms, [], new Dictionary<string, int>(), false)
    };

    [Fact]
    public void ComparableMeasuredCoresExchangeSlotsAndUnmeasuredOrTransformedPlansStayPut()
    {
        var baseline = new[] { Plan("伊比利亚"), Plan("未知盟约"), Plan("乌萨斯"), Plan("莱塔尼亚", 1) };
        var result = BossCovenantRanking.Rank(baseline, "假想敌：茧", 8);

        result.Select(x => x.Candidate).Should().Equal(baseline[2], baseline[1], baseline[0], baseline[3]);
        result.Select(x => x.Preference).Should().Equal(1, null, -1, 0);
        result[0].Note.Should().Contain("SP3 (V3.1.1) 规程 11/14 模拟：26 局中 26 局通关");
        result[1].Note.Should().Contain("暂无 V3.1.1 模拟样本，保留常规排名");
    }

    [Theory]
    [InlineData("炎", 10, 46)]
    [InlineData("叙拉古", 15, 17)]
    [InlineData("卡西米尔", 33, 16)]
    [InlineData("伊比利亚", 12, 37)]
    public void AddedCoresHaveSamplesInBothTiers(string covenant, int lowRuns, int highRuns)
    {
        var low = BossCovenantRanking.Match(covenant, "假想敌：茧", 14);
        var high = BossCovenantRanking.Match(covenant, "假想敌：茧", 18);
        low.Preference.Should().NotBeNull();
        high.Preference.Should().NotBeNull();
        low.Note.Should().Contain($"SP3 (V3.1.1) 规程 11/14 模拟：{lowRuns} 局中");
        high.Note.Should().Contain($"SP3 (V3.1.1) 规程 16/20 模拟：{highRuns} 局中");
    }

    [Theory]
    [InlineData("假想敌：茧", null)]
    [InlineData("假想敌：茧", 5)]
    [InlineData("未确认首领", 20)]
    public void UnknownContextKeepsTheOrdinaryRanking(string boss, int? level)
    {
        var baseline = new[] { Plan("阿戈尔"), Plan("莱塔尼亚") };
        var result = BossCovenantRanking.Rank(baseline, boss, level);
        result.Select(x => x.Candidate).Should().Equal(baseline);
        result.Should().OnlyContain(x => x.Note.Length == 0);
    }
}
