using System.Text.Json;
using HongxueCompanion.Core.GameState;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Services;

public class LineupPlaceholderTests
{
    private static readonly CovenantInfo Yan = new() { Name = "炎", BondType = "SEASON", ActivateCount = 3 };
    private static readonly CovenantInfo[] Bonds = [Yan, Extra("突袭"), Extra("聚合"), Extra("精准"), Extra("调和", 1), Extra("独行", 1)];
    private static CovenantInfo Extra(string name, int count = 2) => new() { Name = name, BondType = "REGULAR", ActivateCount = count };
    private static Operator Op(string name, int tier = 1, params string[] extra) =>
        new() { Name = name, Tier = tier, CoreCovenants = ["炎"], AdditionalCovenants = [.. extra] };

    private static PlannedLineup Reduce(Operator[] team, Operator[] spare, string? locked = null, string? carrier = null)
    {
        var members = team.Select(o => new PlannedOperator(o.Name, o.Name == carrier ? "精准" : null,
            [.. o.CoreCovenants, .. o.AdditionalCovenants]) { IsLocked = o.Name == locked, IsHarmony = o.AdditionalCovenants.Contains("调和") }).ToArray();
        var counts = members.SelectMany(m => m.NativeCovenants).GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        var result = new PlannedLineup(team.Length, 0, members, counts, false) { Goals = [LineupPlanner.CreateGoal(Yan, 1)] };
        return LineupPlaceholderReducer.Reduce(result, [.. team, .. spare], Bonds);
    }

    [Fact]
    public void SharedPoolNeedsSpareAndCanExchangeRepresentativesWithoutDuplicates()
    {
        Operator[] team = [Op("甲"), Op("乙"), Op("锁")];
        Assert.Empty(Reduce(team, [], "锁").Placeholders);
        var plan = Reduce(team, [Op("丙", 3), Op("丙", 3)], "锁");
        Assert.Equal(2, plan.Placeholders.Count);
        Assert.All(plan.Placeholders, p =>
        {
            Assert.Equal("任意·炎", p.Label);
            Assert.Equal(3, p.Candidates.Distinct().Count());
            Assert.DoesNotContain("锁", p.Candidates);
            Assert.Equal("丙", p.Candidates[^1]);
        });
        var picks = LineupPlaceholderReducer.Choose(plan.Placeholders, plan.Placeholders[0], "乙");
        Assert.Equal(["乙", "甲"], picks.Select(p => p.Representative));
        Assert.Equal(0, plan.FreeSlots);
    }

    [Fact]
    public void SurplusIsSpentOnceAndFreeChoiceDoesNotConsumeARealEmptySlot()
    {
        var spare = new Operator { Name = "散人", Tier = 2 };
        var plan = Reduce([Op("甲"), Op("乙"), Op("丙"), Op("丁")], [Op("戊"), spare]);
        var free = Assert.Single(plan.Placeholders, s => s.RequiredCovenant == null);
        Assert.Equal("任意补位", free.Label);
        Assert.Contains(spare.Name, free.Candidates);
        Assert.Equal(3, plan.Placeholders.Count(s => s.RequiredCovenant == "炎" && !s.Candidates.Contains(spare.Name)));
        Assert.Equal(0, plan.FreeSlots);
        Assert.Equal(1, (plan with { People = 5 }).FreeSlots);
    }

    [Fact]
    public void TakingAnotherRolesDefaultReservesALegalFallbackForThatRole()
    {
        var stranger = new Operator { Name = "散人", Tier = 1 };
        var team = new[] { stranger, Op("本家一"), Op("本家二"), Op("本家三") };
        var spare = new[] { Op("替补"), new Operator { Name = "路人", Tier = 1 } };
        var plan = Reduce(team, spare);
        var free = Assert.Single(plan.Placeholders, p => p.RequiredCovenant == null);
        Assert.Contains("本家一", free.Candidates);
        var picks = LineupPlaceholderReducer.Choose(plan.Placeholders, free, "本家一");
        var changed = new LineupPlanner([.. team, .. spare], Bonds).UpdateMembers(plan, new() { Goals = plan.Goals }, picks);
        Assert.Equal(4, changed.Operators.Select(o => o.Name).Distinct().Count());
        Assert.Contains(changed.Operators, o => o.Name == "替补");
        Assert.True(changed.Counts["炎"] >= 3);
        Assert.All(changed.Placeholders.Where(p => !p.IsSelected), p => Assert.DoesNotContain("本家一", p.Candidates));
    }

    [Fact]
    public void ProtectsCriticalRolesAndPeopleBasedSecondLevel()
    {
        var healer = Op("奶");
        healer.Profile = new() { Roles = [OperatorProfile.HealerRole] };
        var core = Op("赤刃明霄陈", 5);
        core.IsCustom = core.IsSelectedCustom = true;
        Operator[] spare = [Op("替", 2, "精准", "突袭", "聚合", "调和"), Op("备")];
        var protectedTeam = Reduce([Op("锁"), Op("转"), healer, core, Op("和", 1, "调和"),
            Op(LineupEquipmentService.MechName), Op(PlannerStrategies.PithName)], spare, "锁", "转");
        Assert.Empty(protectedTeam.Placeholders);
        var bridge = Reduce([Op("桥", 1, "突袭"), Op("桥二", 1, "突袭"), Op("单")], spare);
        Assert.Equal("单", Assert.Single(bridge.Placeholders).Representative);
        var aggregate = Reduce([Op("甲"), Op("奶一", 1, "聚合"), Op("奶二", 1, "聚合"), Op("乙"), Op("丙")], spare);
        Assert.DoesNotContain(aggregate.Placeholders, s => s.Representative.StartsWith("奶"));
        Assert.Contains(aggregate.Placeholders, s => s.Representative == "甲");
        var second = Reduce([Op("甲", 1, "精准"), Op("乙", 1, "精准"), Op("丙", 1, "精准")], spare);
        Assert.Empty(second.Placeholders);
    }

    [Fact]
    public void SearchFiltersBansMissingRotatedAndSoloAndRebuildsManualAdvice()
    {
        var solo = Op("必带", 1, "独行");
        var rotated = Op("轮替");
        rotated.IsRotatedOut = true;
        var pool = new[] { solo, rotated, Op("封禁"), Op("未出", 1, "突袭"), Op("另独", 1, "独行"), Op("甲"), Op("乙"), Op("替") };
        var request = new PlannerRequest
        {
            Goals = [LineupPlanner.CreateGoal(Yan, 1), LineupPlanner.CreateGoal(Extra("独行", 1), 1)],
            LockedOperators = new HashSet<string> { solo.Name }, MissingCovenants = new HashSet<string> { "突袭" },
            BannedOperators = new HashSet<string> { "封禁" }, PeopleOptions = [3], TransformOptions = [0], IncludeSubstitutes = true
        };
        var planner = new LineupPlanner(pool, Bonds);
        var result = planner.Solve(request).First();
        Assert.Equal(2, result.Placeholders.Count);
        var first = result.Placeholders[0];
        Assert.All(first.Candidates, n => Assert.Contains(n, new[] { "甲", "乙", "替" }));
        var pick = first.Candidates.Except(result.Operators.Select(o => o.Name)).Single();
        var changed = planner.UpdateMembers(result, request, LineupPlaceholderReducer.Choose(result.Placeholders, first, pick));
        Assert.Contains(changed.Operators, o => o.Name == pick);
        Assert.DoesNotContain(changed.Substitutes, s => s.Missing == first.Representative || s.StandIn == pick);
        Assert.Contains(changed.Substitutes, s => s.Missing == pick && s.StandIn == first.Representative);
        Assert.Equal(1, changed.Counts["独行"]);
    }

    [Fact]
    public void StageLimitsRespectTripleBudgetAndOtherStagesCustoms()
    {
        var team = new[] { Op("低"), Op("中", 2), Op("三连", 3) };
        var pool = new[] { Op("低替"), Op("三替", 3), Op("买不到", 4) };
        var lineup = Reduce(team, pool);
        var stage = new RouteStageDefinition("开局", 2, 2, 1, 3);
        var slots = LineupPlaceholderReducer.Refresh(lineup.Placeholders, team.Select(o => o.Name).ToArray(), [.. team, .. pool], stage);
        Assert.All(slots, p =>
        {
            Assert.DoesNotContain("买不到", p.Candidates);
            Assert.Equal(p.Representative == "三连", p.Candidates.Contains("三替"));
        });
        var customs = Enumerable.Range(1, 3).Select(i => Op($"自选{i}", 5)).ToArray();
        foreach (var op in customs) op.IsCustom = op.IsSelectedCustom = true;
        var later = LineupPlaceholderReducer.Refresh(lineup.Placeholders, team.Select(o => o.Name).ToArray(),
            [.. team, .. pool, .. customs], stage with { MaxTier = 5 }, customs[..2]);
        Assert.All(later, p =>
        {
            Assert.Contains("自选1", p.Candidates);
            Assert.DoesNotContain("自选3", p.Candidates);
        });
    }

    [Fact]
    public void AutoRankingStillChargesOnlyActualShortfall()
    {
        foreach (var size in new[] { 7, 10 })
        {
            var ops = Enumerable.Range(1, size).Select(i => Op($"炎{i}")).ToArray();
            var routes = new LineupRoutePlanner(ops, [Yan]);
            var auto = new AutoPlanner(new(ops, [Yan]), routes, ops);
            var candidate = Assert.Single(auto.Plan(new()).Candidates);
            Assert.Equal(size == 7 ? 1 : 0, candidate.Final.FreeSlots);
            Assert.Equal(4, routes.Points(candidate.Final.Counts, candidate.Final.Goals));
            Assert.Equal(size == 7 ? 50 : 60, candidate.Score);
            Assert.Equal(size == 7, candidate.Final.Placeholders.Count == 0);
        }
    }

    [Theory]
    [InlineData(AutoPlanStyle.SmallFirst)]
    [InlineData(AutoPlanStyle.CoreFirst)]
    public async Task PicksFlowIntoRouteArchiveAndExactTracking(AutoPlanStyle style)
    {
        var operators = Enumerable.Range(1, 12).Select(i => Op($"同盟{i}", i % 3 + 1)).ToList();
        var vm = new LineupPlannerViewModel(new(operators, [Yan]), operators, new BanViewModel(), EquipmentTestData.Rules)
            { DebounceMilliseconds = 0, IsActive = true };
        vm.ShowAutoPageCommand.Execute(null);
        await vm.PendingAutoPlan!;
        var plan = Assert.Single(vm.AutoPlans);
        var item = plan.Placeholders[0];
        Assert.Equal(plan.Source.Final.People, plan.Formation.Count);
        Assert.Equal(plan.Placeholders, plan.Formation.OfType<PlannerPlaceholderItem>());
        Assert.True(plan.Formation.OfType<PlannerPlaceholderItem>().Count(p => p.ShortName == "炎") > 1);
        Assert.All(plan.Placeholders, p =>
        {
            Assert.Equal($"{p.Slot.Label}   默认 {p.Slot.Representative}", p.Summary);
            Assert.Equal(p.Slot.Candidates, p.Options.Select(o => o.Name));
            Assert.Equal(p.Slot.RequiredCovenant ?? "补位", p.ShortName);
        });
        int position = plan.Formation.ToList().IndexOf(item);
        var pick = item.Slot.Candidates.Except(plan.Operators.Select(o => o.Name)).First();
        vm.SetAutoRunState(new(2, null, new HashSet<string> { pick }));
        Assert.Contains(item.Options, o => o.Name == pick && o.Text.Contains("已持有"));
        vm.ChoosePlaceholder(item, pick);
        plan = Assert.Single(vm.AutoPlans);
        Assert.Equal(plan.Source.Final.People, plan.Formation.Count);
        Assert.Equal(pick, Assert.IsType<PlannerOperatorItem>(plan.Formation[position]).Name);
        Assert.Equal(plan.Placeholders.Where(p => !p.Slot.IsSelected), plan.Formation.OfType<PlannerPlaceholderItem>());
        Assert.Contains(plan.VisibleOperators, o => o.Name == pick);
        Assert.All(plan.Placeholders.Where(p => !p.Slot.IsSelected), p => Assert.DoesNotContain(pick, p.Slot.Candidates));
        await vm.PlanAutoRouteAsync(plan.Styles.Single(s => s.Style == style));
        Assert.Contains(vm.RouteStages[^1].VisibleOperators, o => o.Name == pick);
        var early = vm.RouteStages[0];
        var change = early.Placeholders.First(p => p.Slot.Candidates.Except(early.Operators.Select(o => o.Name)).Any());
        var replacement = change.Slot.Candidates.Except(early.Operators.Select(o => o.Name)).First();
        vm.ChoosePlaceholder(change, replacement);
        Assert.Contains(vm.RouteStages[0].VisibleOperators, o => o.Name == replacement);
        var boss = vm.RouteStages[^1];
        var last = boss.Placeholders[0];
        var lastPick = last.Slot.Candidates.Except(boss.Operators.Select(o => o.Name)).First();
        vm.ChoosePlaceholder(last, lastPick);
        Lineup? saved = null, tracked = null;
        vm.SaveRequested += l => saved = l;
        vm.TrackRequested += l => tracked = l;
        vm.SaveRouteCommand.Execute(null);
        Assert.True(vm.TrackAllPlaceholders);
        vm.TrackAllPlaceholders = false;
        vm.TrackRouteCommand.Execute(null);
        Assert.NotNull(saved);
        Assert.NotNull(tracked);
        var known = operators.Select(o => o.Name).ToHashSet();
        Assert.Contains(saved.Slots, s => s.OperatorName == pick);
        Assert.Contains(saved.Slots, s => s.OperatorName == lastPick);
        Assert.Contains(saved.EditorStages!.SelectMany(s => s.Slots), s => s.OperatorName == replacement);
        Assert.All(saved.EditorStages!.SelectMany(s => s.Slots), s => Assert.Contains(s.OperatorName, known));
        Assert.Equal(saved.Slots.Select(s => s.OperatorName), tracked.Slots.Select(s => s.OperatorName));
        var tracking = new TrackingViewModel();
        tracking.TrackLineup(tracked);
        Assert.NotEmpty(tracking.AllEntries);
        Assert.All(tracking.AllEntries, e => Assert.Contains(e.Name, known));
        var shop = new List<ShopItem> { new() { Name = pick }, new() { Name = "任意·炎" }, new() { Name = "任意补位" } };
        GameStateUpdater.UpdateShopTracking(shop, tracking.ShopTrackingEntries);
        Assert.Equal(pick, Assert.Single(shop, o => o.IsTracked).Name);
        var byName = operators.ToDictionary(o => o.Name);
        var pool = new DeployPoolState { Owned = saved.Slots.Select(s => s.OperatorName).ToList() };
        var groups = DeployPoolBuilder.Build(tracking.DisplayOperators, byName, pool);
        Assert.NotEmpty(groups);
        Assert.All(groups.SelectMany(g => g.Items), op => Assert.NotNull(op.Operator));
        var placement = PlacementPlanRequest.Candidates(pool, byName, new(null, null, []), null, null);
        Assert.Equal(saved.Slots.Select(s => s.OperatorName), placement.Select(p => p.Name));
        Assert.False(vm.TrackAllPlaceholders);
        Assert.All(tracking.TrackedOperators, e => Assert.Empty(e.PlaceholderProgress));
        vm.TrackAllPlaceholders = true;
        vm.TrackRouteCommand.Execute(null);
        tracking.TrackLineup(tracked!);
        Assert.All(tracking.TrackedOperators, e => Assert.Contains(e.Name, known));
        Assert.Contains(tracking.DisplayOperators, e => e.PlaceholderProgress.Length > 0);
        Assert.All(tracking.DisplayOperators.Where(e => e.Name == pick || e.Name == lastPick), e => Assert.Empty(e.PlaceholderProgress));
        Assert.All(DeployPoolBuilder.Build(tracking.DisplayOperators, byName, pool).SelectMany(g => g.Items),
            op => Assert.Contains(op.Name, known));
        GameStateUpdater.UpdateShopTracking(shop, tracking.ShopTrackingEntries);
        Assert.Equal(pick, Assert.Single(shop, o => o.IsTracked).Name);
        tracking.SelectStage(tracking.StageChoices.Single(s => s.StageId == "route-0"));
        Assert.Contains(tracking.DisplayOperators, e => e.Name == replacement && e.PlaceholderProgress.Length == 0);
        var json = JsonSerializer.Serialize(saved);
        Assert.DoesNotContain("Placeholders", json);
        var archive = Assert.IsType<AutoRouteArchive>(JsonSerializer.Deserialize<Lineup>(json)!.AutoRoute);
        Assert.Empty(archive.Error);
        Assert.Empty(archive.Plan.Candidate.Final.Placeholders);
        Assert.All(archive.Plan.Route.Stages, stage => Assert.Empty(stage.Placeholders));
        Assert.Equal(archive.Plan.Candidate.Final.Operators.Select(o => o.Name).Order(),
            archive.Plan.Route.Stages[^1].Operators.Select(o => o.Name).Order());
    }

    [Fact]
    public async Task ManualResultsAndTransitionRoutesExpandOnlyWhenEnabled()
    {
        var ops = Enumerable.Range(1, 12).Select(i => Op($"同盟{i}", i % 3 + 1)).ToList();
        var vm = new LineupPlannerViewModel(new(ops, [Yan]), ops, new BanViewModel(), EquipmentTestData.Rules)
            { DebounceMilliseconds = 0, IsActive = true };
        vm.CoreCovenants.Single().ToggleLevel1Command.Execute(null);
        await vm.PendingSearch!;
        vm.ShowResultPageCommand.Execute(null);
        var card = vm.VisibleLineups.First(c => c.HasUnboundPlaceholders);
        var tracking = new TrackingViewModel();
        vm.TrackRequested += l => tracking.TrackLineup(l);
        vm.TrackRouteRequested += r => tracking.TrackRoute(r);
        Assert.True(vm.TrackAllPlaceholders);
        vm.TrackAllPlaceholders = false;
        vm.TrackLineupCommand.Execute(card);
        Assert.Equal(card.Source.Operators.Select(o => o.Name), tracking.DisplayOperators.Select(e => e.Name));
        vm.TrackAllPlaceholders = true;
        vm.TrackLineupCommand.Execute(card);
        Assert.Equal(ops.Count, tracking.DisplayOperators.Count);
        await vm.PlanRouteAsync(card);
        vm.TrackRouteCommand.Execute(null);
        Assert.Contains(tracking.TrackedOperators, e => e.Origins.Any(o => o.Placeholder != null && o.Role == TrackingRole.Transition));
        Assert.All(tracking.TrackedOperators, e => Assert.Contains(ops, o => o.Name == e.Name));
        vm.TrackAllPlaceholders = false;
        vm.TrackRouteCommand.Execute(null);
        Assert.All(tracking.TrackedOperators, e => Assert.Empty(e.PlaceholderProgress));
    }

    [Fact]
    public async Task PickingSecondCustomImmediatelyRemovesThirdAndRestoreReopensChoices()
    {
        var ops = Enumerable.Range(1, 12).Select(i => Op($"同盟{i}", 6)).ToList();
        foreach (var n in new[] { "自选甲", "自选乙", "自选丙" })
        {
            var custom = Op(n, 5);
            custom.IsCustom = true;
            custom.SetRosterEntry(new(n, 5));
            ops.Add(custom);
        }
        var vm = new LineupPlannerViewModel(new(ops, [Yan]), ops, new BanViewModel(), EquipmentTestData.Rules)
            { DebounceMilliseconds = 0, IsActive = true };
        vm.ShowAutoPageCommand.Execute(null);
        Assert.True(vm.AddLocked("自选甲"));
        await vm.PendingAutoPlan!;
        var card = Assert.Single(vm.AutoPlans);
        Assert.Contains(card.Operators, o => o.Name == "自选甲");
        var slot = card.Placeholders.First(p => p.Slot.Candidates.Contains("自选乙"));
        vm.ChoosePlaceholder(slot, "自选乙");
        card = Assert.Single(vm.AutoPlans);
        Assert.Contains(card.Operators, o => o.Name == "自选乙");
        Assert.All(card.Placeholders.Where(p => !p.Slot.IsSelected), p => Assert.DoesNotContain("自选丙", p.Slot.Candidates));
        vm.ChoosePlaceholder(card.Placeholders.Single(p => p.Slot.IsSelected), null);
        card = Assert.Single(vm.AutoPlans);
        Assert.DoesNotContain(card.Placeholders, p => p.Slot.IsSelected);
        Assert.Contains(card.Placeholders, p => p.Slot.Candidates.Contains("自选丙"));
    }
}
