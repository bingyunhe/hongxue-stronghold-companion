using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Services;

public class CoreCustomPlanningTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Chen = "赤刃明霄陈", Hoshi = "斩业星熊";
    private static readonly string[] Pair = [Chen, Hoshi];

    private static string[] Customs(PlannedLineup team) =>
        Pair.Where(n => team.Operators.Any(o => o.Name == n)).ToArray();

    private void Check(PlannedLineup team, string[] names, string mode)
    {
        output.WriteLine($"{mode} {team.People} 人 {team.Transforms} 转 附加 {team.AdditionalScore} 分 " +
            string.Join("、", team.Operators.Select(o => o.Name)));
        Assert.Equal(names, Customs(team));
        Assert.True(team.Counts["炎"] >= 6);
        Assert.Equal(0, team.FreeSlots);
        Assert.Equal(0, team.ForcedTransforms);
        Assert.False(team.MissingHealer);
        Assert.DoesNotContain(team.Operators, o => o.IsLocked);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    public async Task RealYanTeamsKeepRegularAlternativesAndUseOnlyAvailableMembers(bool chen, bool hoshi,
        bool banChen, bool banHoshi)
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = await data.LoadOperatorsAsync();
        ops.AddRange(await data.LoadCustomOperatorsAsync());
        var (covenants, _) = await data.LoadCovenantsAsync();
        var planner = new LineupPlanner(ops, covenants);
        var auto = new AutoPlanner(planner, new(ops, covenants), ops);
        var banned = new HashSet<string>();
        if (banChen) banned.Add(Chen);
        if (banHoshi) banned.Add(Hoshi);
        var request = new AutoPlanRequest { BannedOperators = banned, TransformAllowed = planner.DefaultTransformAllowed() };
        var original = auto.Plan(request).Candidates;
        foreach (var op in ops.Where(o => Pair.Contains(o.Name)))
        {
            op.SetRosterEntry(new(op.Name, 5));
            op.SetRunEntry(op.Name == Chen ? chen : hoshi, new(op.Name, 5));
        }
        var expected = Pair.Where(n => (n == Chen ? chen : hoshi) && !banned.Contains(n)).ToArray();
        var candidates = auto.Plan(request).Candidates;
        var other = candidates.Where(c => c.MainGoal.IsCore && c.MainCovenant != "炎").ToList();
        Assert.Equal(9, other.Count);
        Assert.InRange(candidates.Count(c => !c.MainGoal.IsCore), 2, 3);
        static string Signature(AutoPlanCandidate c) =>
            $"{c.MainCovenant} {c.Score} {c.Final.Transforms} {string.Join(',', c.Final.Operators.Select(o => o.Name))}";
        Assert.Equal(original.Where(c => c.MainGoal.IsCore && c.MainCovenant != "炎").Select(Signature), other.Select(Signature));
        if (expected.Length == 0) Assert.Equal(original.Select(Signature), candidates.Select(Signature));
        var yan = candidates.Single(c => c.MainCovenant == "炎");
        Assert.Equal(2, yan.MainGoal.Level);
        Assert.Equal(0, yan.Final.Transforms);
        Check(yan.Final, expected, "自动");
        Assert.NotNull(yan.RouteComparison);
        var entry = BossCovenantRanking.Rank(candidates, "假想敌：茧", 8).Single(e => e.Candidate == yan);
        Assert.Contains(expected.Length > 0 ? "SP8 (V3.1.1 · 含核心自选)" : "SP8 (V3.1.1)", entry.Note);
        output.WriteLine(entry.Note);
        var manual = planner.Plan(new PlannerRequest
        {
            Goals = [yan.MainGoal], PeopleOptions = [6, 8], TransformOptions = [0, 1, 2],
            BannedOperators = banned, TransformAllowed = request.TransformAllowed
        });
        Assert.Equal(6, manual.Variants.Count);
        foreach (var variant in manual.Variants)
        {
            Check(variant.Lineups.First(), expected, "手动");
            var regular = variant.Lineups.First(t => Customs(t).Length == 0);
            Check(regular, [], "对照");
            Assert.True(regular.AdditionalScore - variant.Lineups[0].AdditionalScore <= expected.Length);
            Assert.All(variant.Lineups, t => Assert.Empty(Customs(t).Except(expected)));
        }
        var bannedYan = new HashSet<string> { "炎" };
        Assert.DoesNotContain(auto.Plan(new() { BannedCovenants = bannedYan }).Candidates, c =>
            c.MainCovenant == "炎" || Customs(c.Final).Length > 0);
        Assert.Empty(planner.Plan(new() { Goals = [yan.MainGoal], MissingCovenants = bannedYan }).AllLineups);
    }

    [Fact]
    public async Task ManualPageKeepsThePreferredTeamAheadOfHigherSmallCovenantScore()
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = await data.LoadOperatorsAsync();
        ops.AddRange(await data.LoadCustomOperatorsAsync());
        foreach (var op in ops.Where(o => Pair.Contains(o.Name))) op.SetRunEntry(true, new(op.Name, 6));
        var (covenants, _) = await data.LoadCovenantsAsync();
        var vm = new LineupPlannerViewModel(new(ops, covenants), ops, new BanViewModel(), EquipmentTestData.Rules)
            { DebounceMilliseconds = 0, OnlyCurrentRun = true };
        vm.AllCovenants.Single(c => c.Name == "炎").ToggleLevel2Command.Execute(null);
        vm.IsActive = true;
        await vm.PendingSearch!;
        vm.SelectedVariant = vm.VariantCells.Single(c => c.People == 8 && c.Transforms == 0);
        Check(vm.VisibleLineups.First().Source, Pair, "手动页面");
        Assert.Contains(vm.VisibleLineups, item => Customs(item.Source).Length == 0);
    }

    [Fact]
    public void ExtraDamageCannotReplaceHealingOrCompensateForEmptySlotsForcedTransformsOrLargeDeficits()
    {
        var baseline = new PlannedLineup(2, 1, [new("甲", null, []), new("乙", null, [])], new Dictionary<string, int>(), false)
            { AdditionalScore = 4 };
        var pair = baseline with { Operators = [new(Chen, null, []), new(Hoshi, null, [])], AdditionalScore = 2 };
        var planner = new LineupPlanner([], []);
        Assert.Same(pair, planner.BestCoreTeam([baseline, pair], baseline, Pair));
        Assert.Null(planner.BestCoreTeam([baseline, pair with { AdditionalScore = 1 },
            pair with { ForcedTransforms = 1 }, pair with { MissingHealer = true },
            pair with { Operators = [new(Chen, null, [])], AdditionalScore = 5 }], baseline, Pair));
    }

    [Theory]
    [InlineData(0, 2, 1)]
    [InlineData(1, 4, 1)]
    [InlineData(2, 4, 0)]
    public void LocksAndHealingCanReduceThePairToOneOrNone(int locks, int people, int expected)
    {
        Operator Custom(string name) => new()
            { Name = name, CoreCovenants = ["炎"], Tier = 5, IsCustom = true, IsSelectedCustom = true };
        Operator[] ops = [Custom(Chen), Custom(Hoshi), Custom("甲"), Custom("乙"),
            new() { Name = "医疗", CoreCovenants = ["炎"], Profile = new() { Roles = [OperatorProfile.HealerRole] } },
            new() { Name = "常规", CoreCovenants = ["炎"] }];
        var planner = new LineupPlanner(ops, [new() { Name = "炎", BondType = "SEASON" }]);
        var locked = ops.Skip(2).Take(locks).Select(o => o.Name).ToHashSet();
        var teams = planner.Solve(new()
        {
            Goals = [new("炎", 1, 2, false, true)], PeopleOptions = [people], TransformOptions = [0], LockedOperators = locked
        });
        Assert.Equal(Pair.Take(expected), Customs(teams.First()));
        Assert.All(teams, t =>
        {
            Assert.Contains(t.Operators, o => o.Name == "医疗");
            Assert.True(t.Operators.Count(o => ops.Single(op => op.Name == o.Name).IsCustom) <= 2);
            Assert.True(locked.SetEquals(t.Operators.Where(o => o.IsLocked).Select(o => o.Name)));
        });
    }
}
