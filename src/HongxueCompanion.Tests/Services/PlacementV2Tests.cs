using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class PlacementV2Tests
{
    private static async Task<PlacementPlanner> Load()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        var operators = (await store.LoadOperatorsAsync()).ToDictionary(o => o.Name);
        var (covenants, _) = await store.LoadCovenantsAsync();
        foreach (var c in covenants) c.ActivateCount = 1;
        return new(operators, covenants);
    }

    private const BoardCellType G = BoardCellType.Ground;
    private static readonly GarrisonMap Flat = new("test", "test", 0,
        new[,] { { G, G, G, G, G }, { G, G, G, G, G } }, []);

    private static PlacementPlan Row(PlacementPlanner planner, bool elite, params string[] names) =>
        planner.Evaluate(Flat, names.Select((n, i) => new PlacementCandidate(n, i == 0 && elite)).ToArray(),
            names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => (new BoardCell(x.i, 0), Facing.Right)), new());

    private static double Layers(PlacementPlan plan, string name, string source) =>
        plan.Layers.Where(x => x.Name == name).SelectMany(x => x.Contributions)
            .Where(c => c.Source == source).Sum(c => c.Layers);

    [Theory]
    [InlineData("机械师")]
    [InlineData("歌蕾蒂娅")]
    public async Task RowRequirementDependsOnSelectedTrait(string name)
    {
        var planner = await Load();
        Assert.Equal(0, Row(planner, false, name, "角峰").Stacking);
        Assert.Equal(12, Row(planner, false, name, "角峰", "灰喉").Stacking);
        var unrestricted = Row(planner, true, name);
        Assert.Equal(12, unrestricted.Stacking);
        Assert.DoesNotContain(unrestricted.Placed.Single().Notes, n => n.Contains("未触发"));
        Assert.Empty(unrestricted.Layers);
    }

    [Theory]
    [InlineData(false, 75, 30, 1)]
    [InlineData(true, 150, 60, 2)]
    public async Task CapBoostsAreNotGuaranteedIncome(bool elite, int silver, int mon, int multiple)
    {
        var planner = await Load();
        var plan = Row(planner, elite, "凛御银灰", "初雪");
        Assert.Contains(plan.Find("凛御银灰")!.Notes, s => s.Contains($"自身及身前一格谢拉格 / 灵巧干员叠层上限 +{silver}%"));
        Assert.True(plan.Stacking > 0);
        Assert.Empty(plan.Layers);
        Assert.Equal(0, Row(planner, elite, "凛御银灰", "冻河").Stacking);
        var monster = Row(planner, elite, "Mon3tr", "初雪");
        Assert.Contains(monster.Find("Mon3tr")!.Notes, s => s.EndsWith($"+{mon}%"));
        Assert.Equal(Math.Round(Row(planner, false, "Mon3tr", "初雪").Stacking * multiple, 1), monster.Stacking, 0.11);
        Assert.Empty(Row(planner, elite, "Mon3tr", "角峰").Layers);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 6)]
    public async Task SuzuranRepeatsEachEligibleAcquisitionOnce(bool elite, int second)
    {
        var planner = await Load();
        var plan = Row(planner, elite, "铃兰", "霜叶", "仇白", "灰喉");
        Assert.Equal(2 + second, Layers(plan, "灵巧", "铃兰"));
        Assert.Equal(second, Layers(plan, "炎", "铃兰"));
        Assert.Equal(0, Layers(plan, "精准", "铃兰"));
        Assert.Equal(second, Layers(Row(planner, elite, "铃兰", "初雪", "仇白"), "炎", "铃兰"));
        Assert.Equal(8, Layers(Row(planner, elite, "铃兰", "黍"), "炎", "铃兰"));
        Assert.Equal(4, Layers(Row(planner, elite, "铃兰", "黍"), "远见", "铃兰"));
    }

    [Theory]
    [InlineData("空弦", "精准", 3)]
    [InlineData("帕拉斯", "灵巧", 9)]
    [InlineData("渡桥", "远见", 2)]
    [InlineData("旅骨", "伊比利亚", 3)]
    [InlineData("青枳", "坚守", 3)]
    [InlineData("佩佩", "萨尔贡", 3)]
    public async Task DirectionalLayersIncludeHolderAndAlly(string name, string own, int amount)
    {
        var planner = await Load();
        foreach (bool elite in new[] { false, true })
        {
            var facing = name is "青枳" or "佩佩" ? Facing.Left : Facing.Right;
            var plan = planner.Evaluate(Flat, [new(name, elite), new("慕斯", false)],
                new Dictionary<string, (BoardCell, Facing)> { [name] = (new(1, 0), facing), ["慕斯"] = (new(2, 0), Facing.Down) }, new());
            Assert.Equal(amount * (elite ? 2 : 1), Layers(plan, own, name));
            Assert.Equal(amount * (elite ? 2 : 1), Layers(plan, "维多利亚", name));
            Assert.Equal(3, Layers(plan, "维多利亚", "慕斯"));
            Assert.Equal(0, Layers(Row(planner, elite, name), "维多利亚", name));
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task MultipleTriggersShareOneBillButKeepSources(bool elite, int multiplier)
    {
        var planner = await Load();
        var plan = Row(planner, elite, "罗比菈塔", "塞雷娅", "涤火杰西卡");
        Assert.Equal(6 * multiplier, Layers(plan, "坚守", "罗比菈塔"));
        Assert.Equal(6, Layers(plan, "坚守", "塞雷娅"));
        Assert.Equal(6, Layers(plan, "坚守", "涤火杰西卡"));
        Assert.Equal(12 + 6 * multiplier, plan.Layers.Single(x => x.Name == "坚守").Layers);
        Assert.Equal(4 * multiplier, Layers(Row(planner, elite, "维娜·维多利亚", "慕斯"), "维多利亚", "维娜·维多利亚"));
        Assert.Equal(2 * multiplier, Layers(Row(planner, elite, "浊心斯卡蒂", "歌蕾蒂娅"), "阿戈尔", "浊心斯卡蒂"));
        Assert.Equal(6 * multiplier, Layers(Row(planner, elite, "安洁莉娜"), "叙拉古", "安洁莉娜"));
        Assert.Equal(3 * multiplier, Layers(Row(planner, elite, "安洁莉娜"), "奇迹", "安洁莉娜"));
        Assert.Equal(3.2 * multiplier, Layers(Row(planner, elite, "阿米娅", "鸿雪"), "精准", "阿米娅"), 4);
        double warfarin = Layers(Row(planner, false, "华法琳", "鸿雪"), "精准", "华法琳");
        Assert.InRange(warfarin, 1, 7);
        Assert.Equal(warfarin * multiplier, Layers(Row(planner, elite, "华法琳", "鸿雪"), "精准", "华法琳"));
        Assert.Empty(Row(planner, elite, "烈夏").Layers);
    }

    [Fact]
    public async Task RequestFreezesOwnConfirmedCopiesAndDropsOldOrUncertainSlots()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        var operators = (await store.LoadOperatorsAsync()).ToDictionary(o => o.Name);
        var state = new DeployPoolState { Owned = ["机械师"], Elite = ["机械师"], Counts = new() { ["机械师"] = 2 } };
        LiveUnit Unit(int col, int row, bool elite) => new(new(new(col, row), 6, default, [], null), col, "机械师", null, true, false)
            { Passive = true, IsElite = elite, Facing = Facing.Left };
        LiveUnit[] units = [Unit(0, -1, true), Unit(1, 0, false), Unit(2, 0, true) with { NeedsReview = true }];
        var frame = new FieldObservation(Guid.NewGuid(), new(DateTimeOffset.Now, "", []), Flat.Id, 5, units, [])
            { PersonalBoard = true, Passive = true };
        var roster = new LiveRoster(Flat.Id, 5, units) { Observations = [frame] };
        var pool = PlacementPlanRequest.Candidates(state, operators, roster, Flat.Id, 5);
        var pins = new Dictionary<string, PlacementPin> { ["机械师"] = new(new(1, 0), Facing.Up) };
        var request = PlacementPlanRequest.Create(Flat, pool, state, pins, null, [], roster, true, 5, 5, null, null);
        pins.Clear();
        pool.Clear();
        Assert.Single(request.Options.Pins);
        Assert.Equal([false, true], request.Pool.Select(p => p.IsElite));
        Assert.Equal(Facing.Left, Assert.Single(request.Options.Live).Value.Facing);
        Assert.True(request.Options.MinimizeMoves);
        Assert.Empty(PlacementPlanRequest.ReadLive(Flat, roster, 6, ["机械师"]));
        Assert.Empty(PlacementPlanRequest.ReadLive(Flat, roster with { Map = "other" }, 5, ["机械师"]));
        Assert.Empty(PlacementPlanRequest.ReadLive(Flat, roster with { Observations = [frame with { Spectating = true }] }, 5, ["机械师"]));
        Assert.Empty(PlacementPlanRequest.ReadLive(Flat, roster with { Observations = [frame with { UncertainSlots = [new(1, 0)] }] }, 5, ["机械师"]));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task DifferentCapsAndRealEquipmentOverrideFullLoadEstimate(bool elite, int multiplier)
    {
        var planner = await Load();
        var map = new GarrisonMap("test", "test", 0, Flat.Cells, [[new(2, 0), new(1, 0), new(0, 0)]]);
        var plan = planner.Evaluate(map, [new("冻河", elite), new("角峰", false)],
            new Dictionary<string, (BoardCell, Facing)>
            {
                ["冻河"] = (new(0, 0), Facing.Right), ["角峰"] = (new(1, 0), Facing.Right)
            }, new());
        Assert.Equal(12 * multiplier, Layers(plan, "乌萨斯", "冻河"));
        Assert.Equal(6 * multiplier, Layers(plan, "迅捷", "冻河"));

        var live = new Dictionary<string, LivePlacement>
        {
            ["涤火杰西卡"] = new(new(1, 0), Facing.Left, true),
            ["塞雷娅"] = new(new(0, 0), Facing.Right, false)
        };
        plan = planner.Evaluate(Flat, [new("塞雷娅", false), new("涤火杰西卡", elite)],
            live.ToDictionary(p => p.Key, p => (p.Value.Cell, p.Value.Facing!.Value)), new() { Live = live });
        Assert.Equal(2 * multiplier, Layers(plan, "坚守", "涤火杰西卡"));
        Assert.Equal(2 * multiplier, Layers(plan, "坚守", "塞雷娅"));
        Assert.Equal(4 * multiplier, plan.Layers.Single(x => x.Name == "维多利亚").Layers);
    }

    [Fact]
    public async Task UnknownLeaderIsNotCreditedToAnArbitraryCovenant()
    {
        var planner = await Load();
        var plan = Row(planner, true, "星源", "角峰");
        Assert.Empty(plan.Layers);
        var pending = Assert.Single(plan.UnassignedLayers);
        Assert.Equal("星源", pending.Source);
        Assert.Equal(4, pending.Layers);
        Assert.Contains("最高", pending.Condition);
    }

    [Fact]
    public async Task LivePenaltyPreservesTiesAndYieldsToBlocking()
    {
        var planner = await Load();
        PlacementCandidate[] pool = [new("角峰", false), new("灰喉", false)];
        var live = new Dictionary<string, LivePlacement>
        {
            ["角峰"] = new(new(0, 1), Facing.Up), ["灰喉"] = new(new(4, 1), Facing.Down)
        };
        var options = new PlacementOptions { Live = live, Seed = 9, Iterations = 100, Restarts = 2 };
        var keep = options with { MinimizeMoves = true };
        var before = planner.Plan(Flat, pool, options);
        var after = planner.Plan(Flat, pool, keep);
        Assert.NotEmpty(before.Moves!.Relocations);
        Assert.Empty(after.Moves!.Relocations);
        Assert.Empty(after.Moves.Turns);
        var route = new GarrisonMap("test", "test", 0, Flat.Cells, [[new(4, 0), new(3, 0), new(2, 0)]]);
        var moved = planner.Plan(route, pool, keep);
        Assert.Contains(moved.Moves!.Relocations, m => m.Key == "角峰" && m.To?.Row == 0);
        Assert.Null(planner.Plan(route, pool, keep with { Live = new Dictionary<string, LivePlacement>() }).Moves);
        live["灰喉"] = live["灰喉"] with { Facing = null };
        var turns = planner.Evaluate(Flat, pool, live.ToDictionary(p => p.Key, p => (p.Value.Cell, Facing.Right)), keep).Moves!;
        Assert.Equal("角峰", Assert.Single(turns.Turns).Key);
        Assert.Equal(1, turns.UnknownFacings);
    }

    [Fact]
    public async Task CompoundMovesAreRepeatableAndEscapePoorFacing()
    {
        var planner = await Load();
        PlacementCandidate[] pool = [new("铃兰", true), new("仇白", false), new("霜叶", false)];
        var options = new PlacementOptions { Seed = 9, Iterations = 100, Restarts = 1, Mode = PlacementMode.Stacking };
        var plan = planner.Plan(Flat, pool, options);
        Assert.Equal(8, Layers(plan, "灵巧", "铃兰"));
        var repeat = planner.Plan(Flat, pool, options);
        Assert.Equal(plan.Placed.Select(p => (p.Key, p.Cell, p.Facing)), repeat.Placed.Select(p => (p.Key, p.Cell, p.Facing)));
        Assert.True(plan.EvaluationCount > options.Iterations);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => planner.Plan(Flat, pool, options, cts.Token));
    }
}
