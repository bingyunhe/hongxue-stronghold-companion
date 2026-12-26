using System.Drawing;
using System.Drawing.Imaging;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using static HongxueCompanion.Core.Models.BoardCellType;

namespace HongxueCompanion.Tests.Services;

public class CorePlannerInvariantsTests
{
    private static readonly PlacementOptions Options = new() { Seed = 7, Iterations = 100, Restarts = 1 };
    private static readonly GarrisonMap Map = new("fixture", "测试", 0,
        new[,] { { Ground, Ground, Ground, Ground, Special, High, Blocked } },
        [[new(0, 0), new(1, 0), new(2, 0), new(3, 0)]]);

    private static Operator Fighter(string name, bool melee = true, int block = 2) => new()
    {
        Name = name, Tier = 2,
        Profile = new()
        {
            Position = melee ? "近战" : "远程", Profession = melee ? "近卫" : "狙击", BlockCount = block,
            NormalRange = new() { BaseRange = new AttackRange("r", [(1, 0)]) }
        }
    };

    private static Dictionary<string, Operator> Fighters() => new()
    {
        ["A"] = Fighter("A"), ["B"] = Fighter("B"), ["R"] = Fighter("R", false, 0)
    };

    private static Dictionary<string, (BoardCell Cell, Facing Facing)> Layout(params (string Name, int Col)[] entries) =>
        entries.ToDictionary(e => e.Name, e => (new BoardCell(e.Col, 0), Facing.Right));

    [Fact]
    public void MissingProfileRangeOrOperatorProducesOneBenchEntryPerName()
    {
        var ops = Fighters();
        ops["U"] = new() { Name = "U" };
        ops["V"] = new() { Name = "V", Profile = new() };
        var planner = new PlacementPlanner(ops, []);
        foreach (var name in new[] { "U", "V", "X" }) Assert.False(planner.CanPlace(name));
        var plan = planner.Plan(Map, [new("U", false), new("U", false, 1), new("V", false), new("X", false)], Options);
        Assert.Empty(plan.Placed);
        Assert.Empty(plan.ActiveCovenants);
        Assert.Equal(["U", "V", "X"], plan.Bench.Select(b => b.Name).Order(StringComparer.Ordinal));
        Assert.True(double.IsFinite(plan.Total));
    }

    [Fact]
    public void EverySeedProducesRepeatableLegalPlacementsWhenCellsAreScarce()
    {
        var map = new GarrisonMap("fixture", "测试", 0, new[,] { { Ground, High, Blocked } }, [[new(0, 0)]]);
        var planner = new PlacementPlanner(Fighters(), []);
        PlacementCandidate[] pool = [new("A", false), new("B", false), new("R", false)];
        static (string, BoardCell, Facing)[] Snapshot(PlacementPlan plan) =>
            [.. plan.Placed.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Cell, p.Facing))];

        for (int seed = 0; seed < 16; seed++)
        {
            var options = Options with { FieldCount = 3, Seed = seed };
            var first = planner.Plan(map, pool, options);
            var second = planner.Plan(map, pool, options);
            Assert.Equal(2, first.Placed.Count);
            var melee = Assert.Single(first.Placed, p => p.Name is "A" or "B");
            Assert.Equal(new BoardCell(0, 0), melee.Cell);
            Assert.Equal(new BoardCell(1, 0), Assert.Single(first.Placed, p => p.Name == "R").Cell);
            Assert.Equal(melee.Name == "A" ? "B" : "A", Assert.Single(first.Bench).Name);
            Assert.Equal(Snapshot(first), Snapshot(second));
            Assert.Equal(first.Total, second.Total);
        }
    }

    [Fact]
    public void DistinctPinnedCopiesOverrideFieldCountAndUnknownPinsAreIgnored()
    {
        var planner = new PlacementPlanner(Fighters(), []);
        var pins = new Dictionary<string, PlacementPin>
        {
            ["A"] = new(new(0, 0), Facing.Left), ["A#2"] = new(new(4, 0), Facing.Up),
            ["X"] = new(new(1, 0), Facing.Right)
        };
        var plan = planner.Plan(Map, [new("A", false), new("A", false), new("A", false, 1), new("B", false)],
            Options with { FieldCount = 1, Pins = pins });
        Assert.Equal(["A", "A#2"], plan.Placed.Select(p => p.Key).Order(StringComparer.Ordinal));
        foreach (var placed in plan.Placed)
        {
            Assert.True(placed.IsPinned);
            Assert.Equal(pins[placed.Key], new PlacementPin(placed.Cell, placed.Facing));
        }
        Assert.Equal("B", Assert.Single(plan.Bench).Name);
    }

    [Fact]
    public void AlternativesRankDistinctFreeCellsWithoutChangingInput()
    {
        var planner = new PlacementPlanner(Fighters(), []);
        PlacementCandidate[] pool = [new("A", false), new("B", false), new("R", false)];
        var layout = Layout(("A", 0), ("B", 1), ("R", 5));
        var before = layout.ToArray();
        var choices = planner.Alternatives(Map, pool, layout, "A", Options, 10);
        Assert.Equal([2, 3, 4], choices.Select(c => c.Cell.Col).Order());
        Assert.All(choices, c => Assert.True(double.IsFinite(c.Delta)));
        Assert.Equal(choices.Select(c => c.Delta).OrderDescending(), choices.Select(c => c.Delta));
        Assert.Empty(planner.Alternatives(Map, pool, layout, "A", Options, 0));
        Assert.Empty(planner.Alternatives(Map, pool, layout, "X", Options, 10));
        Assert.Equal(before, layout.ToArray());
    }

    [Fact]
    public void BlockCheckCountsOnlyThreeCellsAndHalvesRangedContribution()
    {
        foreach (var (column, melee, ok, text) in new[] { (2, true, true, "5/5"), (3, true, false, "4/5"), (2, false, true, "5/5") })
        {
            var ops = Fighters();
            ops["C"] = Fighter("C", melee, melee ? 1 : 2);
            var planner = new PlacementPlanner(ops, []);
            var plan = planner.Evaluate(Map, [new("A", false), new("B", false), new("C", false)],
                Layout(("A", 0), ("B", 1), ("C", column)), Options);
            var check = Assert.Single(plan.Checks, c => c.Text.Contains("阻挡"));
            Assert.Equal(ok, check.Ok);
            Assert.Contains(text, check.Text);
        }
    }

    [Fact]
    public void BenchCovenantsCountDistinctOperatorsWhileFieldCovenantsIgnoreBench()
    {
        var ops = Fighters();
        ops["A"].AdditionalCovenants = ["投资人", "精准"];
        ops["B"].AdditionalCovenants = ["投资人", "精准"];
        var planner = new PlacementPlanner(ops, [Extra("投资人"), Extra("精准")]);
        PlacementCandidate[] copies = [new("A", false), new("A", false, 1)];
        PlacementCandidate[] pool = [.. copies, new("B", false)];
        Assert.Empty(planner.Evaluate(Map, copies, Layout(("A", 0)), Options).ActiveCovenants);
        Assert.Equal("投资人", Assert.Single(planner.Evaluate(Map, pool, Layout(("A", 0)), Options).ActiveCovenants));
        var both = planner.Evaluate(Map, pool, Layout(("A", 0), ("B", 1)), Options);
        Assert.Equal(["投资人", "精准"], both.ActiveCovenants.Order(StringComparer.Ordinal));
    }

    private static CovenantInfo Core(string name) => new() { Name = name, BondType = "SEASON", ActivateCount = 3 };
    private static CovenantInfo Extra(string name, int? count = 2) => new() { Name = name, BondType = "REGULAR", ActivateCount = count };

    private static Operator[] Holders(params string[] cores) =>
        [.. Enumerable.Range(1, 6).Select(i => new Operator
        {
            Name = $"A{i}", Tier = i, CoreCovenants = [.. cores], Profile = new() { Profession = "近卫" }
        })];

    private static readonly AutoPlanRequest Request = new() { People = 6, Strategy = PlannerStrategy.Other };

    private static AutoPlanner Planner(Operator[] ops, params CovenantInfo[] definitions) =>
        new(new LineupPlanner(ops, definitions), new LineupRoutePlanner(ops, definitions), ops);

    private static OperatorStackInfo Stack(int layers) =>
        new() { Kind = "covenant", Covenants = ["炎"], Amount = layers, PerRound = layers };

    [Fact]
    public void ExactlyHalfTheLateLayersStillFavorsCoreFirst()
    {
        foreach (int late in new[] { 6, 7 })
        {
            var ops = Holders("炎");
            ops[0].Profile!.Stack = Stack(6);
            ops[4].Profile!.Stack = Stack(late);
            var plan = Assert.Single(Planner(ops, Core("炎")).Plan(Request).Candidates);
            Assert.Equal(3, plan.ActivationLevel);
            Assert.Equal((6d, 6d + late), (plan.EarlyLayers, plan.LateLayers));
            Assert.Equal(late == 6 ? AutoPlanStyle.CoreFirst : AutoPlanStyle.SmallFirst, plan.RecommendedStyle);
        }
    }

    [Fact]
    public void BestThreeStackersDiscountTemporaryLayersAndExcludeAdjacentEffects()
    {
        var ops = Holders("炎");
        ops[0].Profile!.Stack = new() { Kind = "self", PerRound = 10, Temporary = true };
        int[] rates = [4, 3, 2, 8];
        for (int i = 0; i < rates.Length; i++) ops[i + 1].Profile!.Stack = Stack(rates[i]);
        ops[5].Profile!.Stack = new() { Kind = "adjacent", PerRound = 99 };
        var plan = Assert.Single(Planner(ops, Core("炎")).Plan(Request).Candidates);
        Assert.Equal(["A1", "A2", "A3", "A4", "A5"], plan.Stackers.Select(s => s.Name));
        Assert.Equal(5, plan.Stackers[0].LayersPerRound);
        Assert.Equal((12d, 17d, 6), (plan.EarlyLayers, plan.LateLayers, plan.Holders));
    }

    [Fact]
    public void WithoutStackersActivationByLevelTwoDeterminesStyleInEitherOrder()
    {
        foreach (int tier in new[] { 2, 3 })
        {
            var ops = Holders("炎");
            ops[2].Tier = tier;
            foreach (var order in new[] { ops, ops.Reverse().ToArray() })
            {
                var plan = Assert.Single(Planner(order, Core("炎")).Plan(Request).Candidates);
                Assert.Equal(tier, plan.ActivationLevel);
                Assert.Equal((0d, 0d), (plan.EarlyLayers, plan.LateLayers));
                Assert.Equal(tier == 2 ? AutoPlanStyle.CoreFirst : AutoPlanStyle.SmallFirst, plan.RecommendedStyle);
            }
        }
    }

    [Fact]
    public void EqualScoresSortByCoreNameRegardlessOfDefinitionOrder()
    {
        CovenantInfo[] definitions = [Core("B核"), Core("A核")];
        foreach (var order in new[] { definitions, definitions.Reverse().ToArray() })
        {
            var plans = Planner(Holders("A核", "B核"), order).Plan(Request).Candidates;
            Assert.Equal(["A核", "B核"], plans.Select(c => c.MainCovenant));
            Assert.Equal(plans[0].Score, plans[1].Score);
            Assert.All(plans, c => Assert.Equal((2, 0), (c.MainGoal.Level, c.Final.ForcedTransforms)));
        }
    }

    [Fact]
    public void AdviceUsesLiveFundsOnlyAtCurrentTerminalAndRecognizesMaxLevel()
    {
        var planner = Planner(Holders("炎"), Core("炎"));
        var plan = Assert.Single(planner.Plan(Request).Candidates);
        var route = planner.PlanRoute(plan, AutoPlanStyle.CoreFirst, Request);
        AutoPlanLevelAdvice[] Levels(int level) => [.. planner.Advise(route.Route, route.Style, plan,
            new(level, new(7, 3, 3, false, null, true), new HashSet<string>())).SelectMany(s => s.Levels)];
        Assert.Equal(5, Assert.Single(Levels(5), l => l.EconomyText.Contains("升级后剩 0")).TerminalLevel);
        var levels = Levels(6);
        var max = Assert.Single(levels, l => l.TerminalLevel == 6);
        Assert.Equal(AutoPlanPace.Max, max.Pace);
        Assert.Contains("资金 3", max.EconomyText);
        Assert.Contains("终端已满级", max.EconomyText);
        Assert.Contains("待确认", Assert.Single(levels, l => l.TerminalLevel == 5).EconomyText);
    }

    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    private static Lineup Team(params string[] names) => new()
    {
        Id = "fixture", Slots = [.. names.Select(n => new LineupSlot { OperatorName = n })]
    };

    [Fact]
    public void MissingThresholdZeroMembersAndUnknownDefinitionsNeverActivate()
    {
        var calc = new CovenantCalculator(
            [new() { Name = "A", AdditionalCovenants = ["甲", "丙", "未登记"] }, new() { Name = "B", AdditionalCovenants = ["甲"] }],
            [Extra("丙", null), Extra("乙", 0), Extra("甲")], new Dictionary<string, string>());
        var team = Team("A", "B");
        var stats = calc.Compute(team);
        Assert.Equal(["丙", "乙", "甲", "未登记"], stats.Select(s => s.Name));
        Assert.Equal([1, 0, 2, 1], stats.Select(s => s.Count));
        Assert.Equal("甲", Assert.Single(stats, s => s.Activated).Name);
        Assert.Equal(1, calc.CountActivated(team));
        Assert.Equal("REGULAR", stats[^1].BondType);
        Assert.Null(stats[^1].ActivateCount);
    }

    [Fact]
    public void TwoHarmonyHoldersBoostOnlyPresentCoresInAll24SlotOrders()
    {
        Operator[] ops =
        [
            new() { Name = "A", CoreCovenants = ["炎"], AdditionalCovenants = ["精准"] },
            new() { Name = "B", CoreCovenants = ["维"] },
            new() { Name = "C", AdditionalCovenants = ["调和"] },
            new() { Name = "D", AdditionalCovenants = ["调和"] }
        ];
        var calc = new CovenantCalculator(ops, [Core("炎"), Core("维"), Core("谢"), Extra("调和"), Extra("精准")],
            new Dictionary<string, string>());
        var names = ops.Select(o => o.Name).ToArray();
        var orders = from a in names
                     from b in names.Except([a])
                     from c in names.Except([a, b])
                     from d in names.Except([a, b, c])
                     select new[] { a, b, c, d };
        int tested = 0;
        foreach (var order in orders)
        {
            var team = Team(order);
            var stats = calc.Compute(team).ToDictionary(s => s.Name);
            Assert.Equal((3, 3, 0), (stats["炎"].Count, stats["维"].Count, stats["谢"].Count));
            Assert.Equal((2, 1), (stats["调和"].Count, stats["精准"].Count));
            Assert.True(stats["炎"].Activated);
            Assert.True(stats["维"].Activated);
            Assert.Equal(order, team.Slots.Select(s => s.OperatorName));
            tested++;
        }
        Assert.Equal(24, tested);
    }

    [Fact]
    public void TransformationNeedsBothItemsEquippedAndIgnoresCandidates()
    {
        var calc = new CovenantCalculator([new() { Name = "A" }], [Core("炎")], new Dictionary<string, string> { ["E"] = "炎" });
        var team = Team("A");
        var slot = team.Slots[0];
        slot.Equipments = ["变形同构体"];
        slot.CandidateEquipments = [new() { Name = "E" }];
        Assert.Equal(0, Assert.Single(calc.Compute(team)).Count);
        slot.CandidateEquipments.Clear();
        slot.Equipments.Add("E");
        Assert.Equal(1, Assert.Single(calc.Compute(team)).Count);
        slot.Equipments.Remove("变形同构体");
        Assert.Equal(0, Assert.Single(calc.Compute(team)).Count);
    }

    [Fact]
    public void StuntVisibilityCountsOnlyFinalStageElites()
    {
        static LineupSlot Elite(string name) => new() { OperatorName = name, IsElite = true };
        var calc = new CovenantCalculator([], [Extra("绝技")], new Dictionary<string, string>());
        var team = Team();
        team.Slots = [Elite("A")];
        team.EarlySlots = [Elite("B"), Elite("C")];
        team.MidSlots = [Elite("D"), Elite("E")];
        team.SupportSlots = [Elite("F"), Elite("G")];
        Assert.Equal(1, CovenantCalculator.EliteCount(team));
        var one = Assert.Single(calc.Compute(team));
        Assert.Equal((1, false, false), (one.Count, one.Activated, one.Visible));
        team.Slots.Add(Elite("H"));
        Assert.Equal(2, CovenantCalculator.EliteCount(team));
        var two = Assert.Single(calc.Compute(team));
        Assert.Equal((2, true, true), (two.Count, two.Activated, two.Visible));
    }

    [Fact]
    public void ThirdMemberRaisesPrecisionButNotSwiftToSecondTier()
    {
        var ops = new[] { "A", "B", "C" }.Select(name => new Operator { Name = name, AdditionalCovenants = ["精准", "迅捷"] });
        var calc = new CovenantCalculator(ops, [Extra("精准"), Extra("迅捷")], new Dictionary<string, string>());
        foreach (var team in new[] { Team("A", "B"), Team("A", "B", "C") })
        {
            var targets = LineupTargets.Derive(team, calc).ToDictionary(t => t.Name, t => t.Tier);
            Assert.Equal(team.Slots.Count == 2 ? 1 : 2, targets["精准"]);
            Assert.Equal(1, targets["迅捷"]);
        }
    }

    [Fact]
    public void BanningTransformedHolderAndMissingCoreYieldDifferentRepairStates()
    {
        var calc = new CovenantCalculator(
            [new() { Name = "A", CoreCovenants = ["炎"] }, new() { Name = "B", CoreCovenants = ["炎"] }, new() { Name = "C" }],
            [Core("炎")], new Dictionary<string, string> { ["E"] = "炎" });
        var team = Team("A", "B", "C");
        team.TargetCovenants = [new() { Name = "炎", Tier = 1 }];
        team.Slots[2].Equipments = ["变形同构体", "E"];
        foreach (var (ban, missing, count, deficit, kind) in new[]
        {
            (false, false, 3, 0, RecommendationKind.Usable),
            (true, false, 2, 1, RecommendationKind.NeedsRepair),
            (true, true, 0, 3, RecommendationKind.Broken)
        })
        {
            HashSet<string> absent = missing ? ["炎"] : [];
            var result = LineupTargets.Recommend(team, calc, n => ban && n == "C", new HashSet<string>(), absent);
            var target = Assert.Single(result.Targets);
            Assert.Equal((count, deficit, kind), (target.Count, target.Missing, result.Kind));
            Assert.Equal(missing, target.CovenantBanned);
            Assert.Equal(["变形同构体", "E"], team.Slots[2].Equipments);
        }
    }

    [Fact]
    public void RankingPrioritizesUsabilityThenReachedTargetsThenRecency()
    {
        string[] names = ["塔露拉", "冻河", "怒潮凛冬", "赫拉格", "维伊", "乌啾", "奥尔佳", "折桠"];
        var ops = names.Select(n => new Operator
        {
            Name = n, CoreCovenants = ["乌萨斯"], AdditionalCovenants = n is "塔露拉" or "维伊" ? ["奥术"] : []
        });
        var calc = new CovenantCalculator(ops, [Core("乌萨斯"), Extra("奥术")], new Dictionary<string, string>());
        Lineup Ursus(string name, int ms, bool singleTarget)
        {
            var team = Team(names);
            team.Id = team.Name = name;
            team.UpdatedAt = Epoch.AddMilliseconds(ms);
            if (singleTarget) team.TargetCovenants = [new() { Name = "乌萨斯", Tier = 2 }];
            return team;
        }
        var usable = Ursus("丁", 0, true);
        usable.Slots.RemoveAll(s => s.OperatorName == "冻河");
        Lineup[] teams = [Ursus("甲", 1, false), Ursus("乙", 2, false), Ursus("丙", 3, true), usable, Team()];
        foreach (var order in new[] { teams, teams.Reverse().ToArray() })
        {
            var ranked = LineupTargets.Rank(order, calc, n => n == "冻河", new HashSet<string>());
            Assert.Equal(["丁", "乙", "甲", "丙"], ranked.Select(r => r.Lineup.Name));
            Assert.Equal(RecommendationKind.Usable, ranked[0].Kind);
            Assert.All(ranked.Skip(1), r => Assert.Equal(RecommendationKind.BannedButFine, r.Kind));
            Assert.Equal([1, 2, 2, 1], ranked.Select(r => r.Targets.Count(t => t.Reached)));
        }
    }

    [Fact]
    public void MatchingCombinesTierWithAnyOrAllAndExcludesStunt()
    {
        var calc = new CovenantCalculator([], [], new Dictionary<string, string>());
        var team = Team();
        team.TargetCovenants = [new() { Name = "炎", Tier = 2 }, new() { Name = "精准", Tier = 1 }, new() { Name = "绝技", Tier = 1 }];
        foreach (int tier in new[] { 0, 1, 2 }) Assert.True(LineupTargets.Matches(team, calc, [], tier, true));
        Assert.False(LineupTargets.Matches(team, calc, ["炎", "精准"], 2, true));
        Assert.True(LineupTargets.Matches(team, calc, ["炎", "精准"], 2, false));
        Assert.False(LineupTargets.Matches(team, calc, ["绝技"], 0, true));
    }

    private static readonly Guid Game = Guid.Parse("51cf617f-c016-4e84-954b-fdf241fc7781");

    private static LiveUnit Unit(long id, string name, int col) =>
        new(new(new(col, 1), 1, default, [], name) { StandaloneName = name }, id, name, null, false, false);

    private static FieldOwnership Board(DateTimeOffset at, params LiveUnit[] units) =>
        new(new(Game, new(at, "实况原帧", []), "city", 8, units, []) { PersonalBoard = true }, units);

    [Fact]
    public void PurchaseDeduplicationUsesBothBatchAndSlot()
    {
        var pool = new DeployPoolState();
        var sync = new DeployOwnership(pool);
        var first = Guid.Parse("a55aafe7-fdee-4da6-9277-acff286425d0");
        var second = Guid.Parse("ac1df741-f92d-426a-9f22-d18741c50e22");
        bool Buy(Guid batch, double slot) =>
            sync.Purchase("A", Epoch, 8, Game, new(batch, slot, Epoch, Epoch.AddMilliseconds(10)));
        Assert.True(Buy(first, .25));
        Assert.False(Buy(first, .25));
        Assert.True(Buy(first, .50));
        Assert.True(Buy(second, .25));
        Assert.Equal(3, pool.CountOf("A"));
        Assert.False(pool.FieldCopies.ContainsKey("A"));
    }

    [Fact]
    public void PassiveMovesPreserveManualCorrectionsUntilCopyCountChanges()
    {
        static FieldOwnership Passive(DateTimeOffset at, int first, int second, bool third = false)
        {
            var elite = Unit(1, "A", first) with { IsElite = true, Passive = true };
            var normal = Unit(2, "A", second) with { Passive = true };
            var board = third ? Board(at, elite, normal, Unit(3, "A", 3) with { Passive = true }) : Board(at, elite, normal);
            return board with { Frame = board.Frame with { Passive = true } };
        }
        var pool = new DeployPoolState();
        var sync = new DeployOwnership(pool);
        Assert.True(sync.Observe(Passive(Epoch.AddMilliseconds(1), 1, 2) with { FirstPassive = true }));
        Assert.Equal((2, true), (pool.CountOf("A"), pool.IsElite("A")));
        sync.SetManualCount("A", 1, 8, Game);
        pool.SetElite("A", false);
        var limit = pool.ManualLimits["A"];
        Assert.False(sync.Observe(Passive(limit.ChangedAt.AddMilliseconds(1), 2, 1)));
        Assert.Equal((1, false), (pool.CountOf("A"), pool.IsElite("A")));
        Assert.Equal(limit, pool.ManualLimits["A"]);
        Assert.True(sync.Observe(Passive(limit.ChangedAt.AddMilliseconds(2), 2, 1, third: true)));
        Assert.Equal((3, true), (pool.CountOf("A"), pool.IsElite("A")));
        Assert.False(pool.ManualLimits.ContainsKey("A"));
    }

    [Fact]
    public void RenamedTrackRevokesPreviousHoldingOnlyWithinSameBoardRevision()
    {
        foreach (int revision in new[] { 1, 2 })
        {
            var pool = new DeployPoolState();
            var sync = new DeployOwnership(pool);
            var first = Board(Epoch.AddMilliseconds(1), Unit(7, "A", 1));
            Assert.True(sync.Observe(first with { Frame = first.Frame with { BoardRevision = 1 } }));
            Assert.Equal(1, pool.CountOf("A"));
            var second = Board(Epoch.AddMilliseconds(2), Unit(7, "B", 1) with { Final = true });
            Assert.True(sync.Observe(second with
            {
                Frame = second.Frame with { BoardRevision = revision }, ConfirmedTrack = 7, PreviousName = "A"
            }));
            Assert.Equal((revision == 1 ? 0 : 1, 1), (pool.CountOf("A"), pool.CountOf("B")));
        }
    }

    [Fact]
    public void UncertainSlotAllowsAdditionsButDelaysRemovalOfEliteCopies()
    {
        var pool = new DeployPoolState();
        pool.SetCount("A", 2);
        pool.SetElite("A", true);
        var sync = new DeployOwnership(pool);
        var unit = Unit(1, "B", 2);
        var partial = Board(Epoch.AddMilliseconds(1), unit);
        partial = partial with { Frame = partial.Frame with { UncertainSlots = [new(3, 1)] } };
        Assert.Equal((1, 0, 1), sync.ReconcileFromField(partial));
        Assert.Equal((2, true, 1), (pool.CountOf("A"), pool.IsElite("A"), pool.CountOf("B")));
        Assert.Equal((0, 2, 0), sync.ReconcileFromField(Board(Epoch.AddMilliseconds(2), unit)));
        Assert.Equal((0, false, 1), (pool.CountOf("A"), pool.IsElite("A"), pool.CountOf("B")));
        Assert.DoesNotContain("A", pool.Elite);
    }

    private static ShopItem Card(string name, double x, double width = .06) =>
        new() { Name = name, Id = name + "@0", OcrRegion = (x, .94, width, .025) };

    private static byte[] Frame(bool first = true)
    {
        using var bitmap = new Bitmap(960, 540);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.FromArgb(15, 25, 40));
        if (first) graphics.FillRectangle(Brushes.LightGray, 300, 420, 90, 120);
        graphics.FillRectangle(Brushes.LightGray, 420, 420, 90, 120);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static byte[] DistinctFrame(byte[] frame)
    {
        using var stream = new MemoryStream(frame);
        using var image = new Bitmap(stream);
        image.SetPixel(0, 0, Color.FromArgb(11, 0, 0));
        return ImageBytes.ToBmp(ImageBytes.Encode(image));
    }

    private sealed class Shop
    {
        internal readonly ShopPurchaseDetector Detector = new();
        private readonly ShopItem[] _cards = [Card("角峰", .33), Card("霜叶", .46)];
        private readonly HashSet<string> _targets = ["角峰"];

        internal Shop()
        {
            Assert.Empty(Observe(Frame(), 0, 5, true));
            Assert.Empty(Observe(Frame(), 200, 5, true));
            Assert.True(Detector.HasStableOffer);
        }

        internal IReadOnlyList<string> Observe(byte[] frame, int tick, int money, bool full) =>
            Detector.Observe(frame, full ? _cards : [_cards[1]], true, new(1, money, 5, false, "规程等级7", true),
                _targets, tick, capturedAt: Epoch.AddMilliseconds(tick));
    }

    [Fact]
    public void DebitBeforeDisappearanceIsRetainedForExactlyOneSecond()
    {
        foreach (int tick in new[] { 1300, 1301 })
        {
            var shop = new Shop();
            Assert.Empty(shop.Observe(Frame(), 300, 3, true));
            var empty = Frame(false);
            Assert.Empty(shop.Observe(empty, tick, 3, false));
            Assert.Equal(tick == 1300, shop.Detector.NeedsConfirmation);
            var result = shop.Observe(DistinctFrame(empty), tick + 120, 3, false);
            Assert.False(shop.Detector.NeedsConfirmation);
            if (tick == 1301)
            {
                Assert.Empty(result);
                Assert.Empty(shop.Detector.Confirmed);
                continue;
            }
            Assert.Equal("角峰", Assert.Single(result));
            var receipt = Assert.Single(shop.Detector.Confirmed);
            Assert.Equal(Epoch.AddMilliseconds(200), receipt.OfferedAt);
            Assert.Equal(Epoch.AddMilliseconds(300), receipt.PaidAt);
        }
    }

    [Fact]
    public void FastScanAndFundsRecheckHonorInclusiveLimitsAndReset()
    {
        var shop = new Shop();
        Assert.Empty(shop.Observe(Frame(false), 400, 3, false));
        var detector = shop.Detector;
        Assert.True(detector.NeedsConfirmation);
        Assert.True(detector.NeedsFastScan(2400));
        Assert.False(detector.NeedsFastScan(2401));
        Assert.False(detector.CanRecheckFunds(400, 519));
        Assert.True(detector.CanRecheckFunds(400, 520));
        Assert.True(detector.CanRecheckFunds(400, 2400));
        Assert.False(detector.CanRecheckFunds(400, 2401));
        detector.Reset("test");
        Assert.False(detector.NeedsConfirmation);
        Assert.False(detector.HasPendingPurchase);
        Assert.False(detector.CanRecheckFunds(400, 520));
    }

    [Fact]
    public void SameNameRequiresStrictSlotDriftOrMoreThanHalfOcrOverlap()
    {
        static ShopOffer Offer(string name, double left) => new() { Name = name, Slot = (left, .125) };
        var offer = Offer("A", 0);
        Assert.True(ShopPurchaseDetector.SameNamedSlot(offer, Offer("A", .125 * .219)));
        Assert.False(ShopPurchaseDetector.SameNamedSlot(offer, Offer("A", .125 * .22)));
        Assert.False(ShopPurchaseDetector.SameNamedSlot(offer, Offer("B", 0)));
        var card = Card("A", 0, .0625);
        Assert.False(ShopPurchaseDetector.SameNamedSlot(card, Card("A", .03125, .0625)));
        Assert.True(ShopPurchaseDetector.SameNamedSlot(card, Card("A", .031, .0625)));
    }
}
