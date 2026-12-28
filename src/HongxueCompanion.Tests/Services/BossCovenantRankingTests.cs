using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

public class BossCovenantRankingTests
{
    private static AutoPlanCandidate Plan(string core, int transforms = 0, params string[] names) => new()
    {
        MainCovenant = core, MainGoal = new(core, 2, 6, false, true),
        Final = new(8, transforms, names.Select(n => new PlannedOperator(n, null, [])).ToArray(), new Dictionary<string, int>(), false)
    };

    [Fact]
    public void ComparableMeasuredCoresExchangeSlotsAndUnmeasuredOrTransformedPlansStayPut()
    {
        var baseline = new[] { Plan("伊比利亚"), Plan("未知盟约"), Plan("阿戈尔"), Plan("莱塔尼亚", 1) };
        var result = BossCovenantRanking.Rank(baseline, "假想敌：茧", 8);

        result.Select(x => x.Candidate).Should().Equal(baseline[2], baseline[1], baseline[0], baseline[3]);
        result.Select(x => x.Preference).Should().Equal(1, null, -1, 0);
        var sample = BossCovenantSamples.Counts[("假想敌：茧", false, baseline[2].MainCovenant)];
        result[0].Note.Should().Contain($"SP8 (V3.1.1) 规程 11/14 模拟：{sample.Runs} 局中 {sample.Clears} 局通关");
        result[1].Note.Should().Contain("暂无 V3.1.1 模拟样本，保留常规排名");
    }

    [Theory]
    [InlineData("炎")]
    [InlineData("叙拉古")]
    [InlineData("卡西米尔")]
    [InlineData("伊比利亚")]
    public void AddedCoresHaveSamplesInBothTiers(string covenant)
    {
        var low = BossCovenantRanking.Match(covenant, "假想敌：茧", 14);
        var high = BossCovenantRanking.Match(covenant, "假想敌：茧", 18);
        low.Preference.Should().NotBeNull();
        high.Preference.Should().NotBeNull();
        var lo = BossCovenantSamples.Counts[("假想敌：茧", false, covenant)];
        var hi = BossCovenantSamples.Counts[("假想敌：茧", true, covenant)];
        low.Note.Should().Contain($"SP8 (V3.1.1) 规程 11/14 模拟：{lo.Runs} 局中 {lo.Clears} 局通关");
        high.Note.Should().Contain($"SP8 (V3.1.1) 规程 16/20 模拟：{hi.Runs} 局中 {hi.Clears} 局通关");
    }

    [Theory]
    [InlineData("赤刃明霄陈", true)]
    [InlineData("斩业星熊", true)]
    [InlineData("陈", false)]
    public void RankSelectsTheYanPoolFromFinalOperators(string name, bool custom)
    {
        var table = custom ? BossCovenantSamples.CustomCounts : BossCovenantSamples.Counts;
        var sample = table[("假想敌：茧", false, "炎")];
        var version = custom ? "SP8 (V3.1.1 · 含核心自选)" : "SP8 (V3.1.1)";
        var entry = BossCovenantRanking.Rank([Plan("炎", 0, name)], "假想敌：茧", 8).Single();
        entry.Note.Should().Contain($"{version} 规程 11/14 模拟：{sample.Runs} 局中 {sample.Clears} 局通关");
    }

    [Fact]
    public void IncludingThePublicYanSampleTwiceWouldFalselyPromoteTheCustomTeam()
    {
        // Against the other nine (77/180), z = 1.895. Leaving public 炎 in the baseline gives z = 2.066.
        BossCovenantRanking.CompareWithOtherCovenants((82, 200), (5, 20), (13, 20)).Should().Be(0);
        BossCovenantRanking.CompareWithOtherCovenants((82, 200), (5, 20), (14, 20)).Should().Be(1);
    }

    [Fact]
    public void OnlyYanHasCustomSamplesAndItsBaselineIsTheOtherNinePublicCovenants()
    {
        BossCovenantSamples.Counts.Should().HaveCount(200);
        BossCovenantSamples.CustomCounts.Should().HaveCount(20);
        foreach (var (boss, high, covenant) in BossCovenantSamples.Counts.Keys)
        {
            int level = high ? 16 : 14;
            var result = BossCovenantRanking.Match(covenant, boss, level, true);
            if (covenant != "炎")
            {
                BossCovenantRanking.HasCoreCustomSample(covenant, ["赤刃明霄陈", "斩业星熊"]).Should().BeFalse();
                result.Should().Be(BossCovenantRanking.Match(covenant, boss, level));
                continue;
            }

            var sample = BossCovenantSamples.CustomCounts[(boss, high, covenant)];
            var others = BossCovenantSamples.Counts.Where(p => p.Key.Boss == boss && p.Key.High == high
                && p.Key.Covenant != covenant).Select(p => p.Value).ToArray();
            others.Should().HaveCount(9);
            int runs = others.Sum(s => s.Runs), clears = others.Sum(s => s.Clears);
            double pooled = (double)(sample.Clears + clears) / (sample.Runs + runs);
            double gap = (double)sample.Clears / sample.Runs - (double)clears / runs;
            double variance = pooled * (1 - pooled) * (1.0 / runs + 1.0 / sample.Runs);
            result.Preference.Should().Be(gap * gap > 1.96 * 1.96 * variance ? Math.Sign(gap) : 0);
            result.Note.Should().Contain("SP8 (V3.1.1 · 含核心自选)").And.Contain($"{sample.Runs} 局中 {sample.Clears} 局通关");
        }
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
