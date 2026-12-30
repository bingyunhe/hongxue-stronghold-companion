using System.Collections.Immutable;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

public class PlacementPlannerTests
{
    private static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation");

    private static readonly string[] UrsusPool =
        ["塔露拉", "Mon3tr", "机械师", "乌啾", "维伊", "冻河", "折桠", "奥尔佳", "烈夏", "夏栎", "角峰", "霜叶"];

    private static async Task<(PlacementPlanner Planner, GarrisonBoardData Board)> LoadAsync()
    {
        var store = new JsonDataStore(DataDir);
        var ops = (await store.LoadOperatorsAsync()).ToDictionary(o => o.Name);
        var (covenants, _) = await store.LoadCovenantsAsync();
        var board = (await GarrisonBoardStore.LoadAsync(DataDir))!;
        return (new PlacementPlanner(ops, covenants), board);
    }

    // act3autochess m01–06, m09–12, including preplaced platforms, crates and fan tiles.
    [Theory]
    [InlineData("desert_crates", "XXGGGGGGXSXX/XXGGXGGGXXXX/XXGGXXGGXXXX/XDGGXXXGGSXX/XXXXXXXXXXXX")]
    [InlineData("palace", "XXHGGGGGXSXX/XXHGGGGGXXXX/XXHGGGGGXXXX/XDGGGGGXGSXX/XXXXXXXXXXXX")]
    [InlineData("snow", "XXGGGGGGXSXX/XXGGGTTXXXXX/XXGXGHTXXXXX/XDGGGXTGGSXX/XXXXXXXXXXXX")]
    [InlineData("desert_camo", "XXXXXHTGXSXX/XXXXHGTGXXXX/XXXHGGTGXXXX/XDGGGGGGGSXX/XXXXXXXXXXXX")]
    [InlineData("desert_steel", "XXXXGGGGXSXX/XXXXXGHHXXXX/XXHHGGGGXXXX/XDGGGGGGGSXX/XXXXXXXXXXXX")]
    [InlineData("palace_arrows", "XXGGGGTXXSXX/XXGGGXTGXXXX/XXGGGXGXXXXX/XDGGGGTGGSXX/XXXXXXXXXXXX")]
    [InlineData("desert_laser", "XXXXXXXXXSXX/XXGGGTGGXXXX/XXGGGTGGXXXX/XDGGXXXGGSXX/XXXXXXXXXXXX")]
    [InlineData("city", "XXXHTGGXXSXX/XXXHTGGXXXXX/XXXHTXGXXXXX/XDGGGXGGGSXX/XXXXXXXXXXXX")]
    [InlineData("desert_cactus", "XXGGGGGGXSXX/XXGGGGGGXXXX/XXGGGGXXXXXX/XDGGGGXXGSXX/XXXXXXXXXXXX")]
    [InlineData("snow_ice", "XXGGGGGGXSXX/XXGGGGGGXXXX/XXGHXGGGXXXX/XDGGGGGXXSXX/XXXXXXXXXXXX")]
    public async Task OrdinaryBoardMatchesLevelTiles(string id, string expected)
    {
        var map = (await GarrisonBoardStore.LoadAsync(DataDir))!.Find(id)!;
        Assert.Equal(-2, map.FirstColumn);
        Assert.Equal(12, map.ColumnCount);
        Assert.Equal(5, map.RowCount);
        Assert.Equal(expected.Replace("/", ""), new string(map.AllCells().Select(x => x.Type switch
        {
            BoardCellType.Blocked => 'X', BoardCellType.Ground => 'G', BoardCellType.High => 'H',
            BoardCellType.Special => 'T', BoardCellType.Defense => 'D', BoardCellType.Spawn => 'S',
            _ => throw new InvalidDataException()
        }).ToArray()));
    }

    [Theory]
    [InlineData(PlacementMode.Balanced)]
    [InlineData(PlacementMode.Combat)]
    [InlineData(PlacementMode.Stacking)]
    public async Task DesertRangedDamageReachesTheFrontLine(PlacementMode mode)
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_crates")!;
        string[] names = ["塞雷娅", "角峰", "烈夏", "夏栎", "折光", "霜叶", "水灯心", "烛煌"];
        var options = Fast() with { FieldCount = 8, Mode = mode, WaveRound = 8,
            Pins = new Dictionary<string, PlacementPin>
            {
                ["塞雷娅"] = new(new(4, 0), Facing.Right), ["角峰"] = new(new(5, 0), Facing.Right),
                ["烈夏"] = new(new(4, 1), Facing.Right)
            } };
        var plan = planner.Plan(map, names.Select(n => new PlacementCandidate(n, false)).ToArray(), options);
        Assert.Equal(8, plan.Placed.Count);
        Assert.DoesNotContain(plan.Placed, p => p.Cell == new BoardCell(2, 3));
        var op = plan.Find("折光")!;
        var range = (await new JsonDataStore(DataDir).LoadOperatorsAsync()).Single(o => o.Name == "折光").Profile!.RangeFor(false)!;
        var covered = range.Offsets(op.Facing).Select(d => new BoardCell(op.Cell.Col + d.Col, op.Cell.Row + d.Row)).ToHashSet();
        var blockers = map.Routes.Select(route => route.First(cell => plan.Placed.Any(p => p.Cell == cell)));
        Assert.Contains(blockers, covered.Contains);
    }

    private static PlacementOptions Fast(int seed = 1) => new() { Iterations = 3000, Restarts = 3, Seed = seed };

    [Fact, Trait("Layer", "Benchmark")]
    public async Task PlacementThroughput()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("palace")!;
        var pool = UrsusPool.Select(n => new PlacementCandidate(n, n == "塔露拉")).ToArray();
        var options = new PlacementOptions { Seed = 23, WaveRound = 8 };
        for (int run = -2; run < 5; run++)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var plan = planner.Plan(map, pool, options);
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.True(plan.EvaluationCount > 0);
            Assert.Equal(8, plan.Placed.Count);
            if (run >= 0)
                Console.WriteLine($"run={run} ms={ms:F2} evaluations={plan.EvaluationCount} perSec={plan.EvaluationCount * 1000 / ms:F0} bytes={bytes} score={plan.Total}");
        }
    }

    // V2 with 1.0.1 traits. Keep collection order, exact scores and every explanation in the baseline.
    [Theory]
    [InlineData("palace_arrows", PlacementMode.Balanced, 8, null, 11)]
    [InlineData("palace", PlacementMode.Combat, 1, null, 23)]
    [InlineData("desert_crates", PlacementMode.Stacking, 8, null, 37)]
    [InlineData("desert_steel", PlacementMode.Balanced, 14, "假想敌：胄", 41)]
    [InlineData("city", PlacementMode.Stacking, 14, "假想敌：铳", 53)]
    [InlineData("snow", PlacementMode.Combat, 15, null, 67)]
    [InlineData("desert_camo", PlacementMode.Combat, 15, "假想敌：铳", 79)]
    public async Task GoldenPlacement(string mapId, PlacementMode mode, int round, string? boss, int seed)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var (planner, board) = await LoadAsync();
        var routes = (await GarrisonRoundRouteStore.LoadAsync(DataDir))!;
        var map = routes.BossMapFor(board.Find(mapId)!, "规程等级16", round);
        var options = new PlacementOptions
        {
            Seed = seed, Iterations = 500, Restarts = 2, Mode = mode, WaveRound = round, BossName = boss
        };
        if (mapId == "palace_arrows")
            options = options with { Pins = new Dictionary<string, PlacementPin> { ["塔露拉"] = new(new(2, 3), Facing.Up) } };
        if (mapId == "palace")
        {
            var match = routes.Find(mapId, "规程等级16", round, ["源石虫", "普通囚犯"]);
            Assert.Equal(GarrisonRouteStatus.Confirmed, match.Status);
            Assert.Null(match.Grid);
            Assert.Contains(match.Routes, r => r.Enemies.Values.Any(n => n.Min > 0));
            options = options with { RoundRoutes = match };
        }

        var names = mode == PlacementMode.Stacking ? VictoriaPool : UrsusPool;
        var pool = names.Select(n => new PlacementCandidate(n, n is "塔露拉" or "酒神")).ToArray();
        var plan = planner.Plan(map, pool, options);
        Assert.True(plan.CompoundGain >= 0);
        if (mapId == "city") Assert.True(plan.CompoundGain > 100);
        Console.WriteLine($"map={mapId} compoundGain={plan.CompoundGain:F2}");
        var placement = plan.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
        var key = plan.Placed.First(p => !p.IsPinned).Key;
        var alternatives = planner.Alternatives(map, pool, placement, key, options, count: 3);
        placement[key] = (alternatives[0].Cell, alternatives[0].Facing);
        var moved = planner.Evaluate(map, pool, placement, options);

        Assert.Same(map, plan.Map);
        Assert.Same(map, moved.Map);
        var actual = string.Join("\n", Snapshot(plan),
            Json("Alternatives", key, alternatives.Select(a => new object[] { a.Cell.Col, a.Cell.Row, a.Facing, a.Delta, a.Text })),
            Snapshot(moved));
        Assert.Equal(GoldenSnapshot(mapId), actual);
    }

    private static readonly JsonSerializerOptions SnapshotOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private static string Json(params object[] values) => JsonSerializer.Serialize(values, SnapshotOptions);

    private static string Snapshot(PlacementPlan plan) => string.Join("\n",
    [
        Json(plan.Combat, plan.Stacking, plan.Total, plan.ActiveCovenants),
        .. plan.Placed.Select(p => Json(p.Key, p.Name, p.Cell.Col, p.Cell.Row, p.Facing, p.Role, p.IsPinned, p.Notes)),
        Json("Bench", plan.Bench.Select(b => new[] { b.Name, b.Note })),
        Json("Checks", plan.Checks.Select(c => new object[] { c.Text, c.Ok, c.IsHint }))
    ]);

    private sealed class TestSamples : IPlacementSampleProvider
    {
        public (int Normal, int Elite)? GetDamage(string name) => name == "A" ? (20_000, 80_000) : null;

        public ImmutableArray<byte>? GetWave(string mapId, int round) =>
            mapId == "fixture" && round == 8 ? Enumerable.Repeat((byte)255, 189).ToImmutableArray() : null;

        public PlacementBossSample? GetBoss(string mapId, string name, bool hidden) =>
            mapId == "fixture" && name == "B" && hidden
                ? new([.. new byte[189]], true, new HashSet<BoardCell> { new(1, 0) })
                : null;
    }

    [Fact]
    public void InjectedSamplesSupplyDamageWavesAndHiddenBossBody()
    {
        var op = new Operator
        {
            Name = "A", Tier = 2,
            Profile = new()
            {
                Position = "近战", Profession = "近卫",
                NormalRange = new() { BaseRange = new AttackRange("r", [(1, 0)]) }
            }
        };
        var planner = new PlacementPlanner(new Dictionary<string, Operator> { ["A"] = op }, [], new TestSamples());
        var map = new GarrisonMap("fixture", "测试", 0, new[,] { { BoardCellType.Ground } }, []);
        var layout = new Dictionary<string, (BoardCell, Facing)> { ["A"] = (new(0, 0), Facing.Right) };
        var wave = planner.Evaluate(map, [new("A", true)], layout, new() { Mode = PlacementMode.Combat, WaveRound = 8 });
        Assert.Contains(wave.Checks, c => c.Text.EndsWith($"预计火力覆盖 {2:0.0}"));

        var boss = planner.Evaluate(map, [new("A", false)], layout, new() { WaveRound = 15, BossName = "B" });
        Assert.Contains("常态可命中首领", boss.Find("A")!.Notes);
        Assert.Contains(boss.Checks, c => c.Text.EndsWith($"预计火力覆盖 {1:0.0}"));
    }

    [Fact]
    public void BossSamplesUseLeftBoardCoordinatesAndKeepOffBoardCells()
    {
        var body = (from x in Enumerable.Range(5, 5) from y in Enumerable.Range(0, 3) select new BoardCell(x, y)).ToHashSet();
        Assert.Equal(10, PlacementSampleProvider.Builtin.ByMap.Count);
        foreach (var (map, waves) in PlacementSampleProvider.Builtin.ByMap)
        {
            Assert.Equal(16, waves.Length);
            var bosses = PlacementSampleProvider.Builtin.ByMapBoss.Where(p => p.Key.Map == map).ToList();
            Assert.Equal(10, bosses.Count(p => !p.Key.Hidden));
            Assert.Equal(6, bosses.Count(p => p.Key.Hidden));
            foreach (var ((_, name, hidden), wave) in bosses)
            {
                Assert.Equal(189, wave.Heat.Length);
                Assert.Contains((byte)255, wave.Heat);
                Assert.Equal(name is "假想敌：胄" or "假想敌：管" or "假想敌：茧" or "假想敌：械" or
                    "盐风主教昆图斯" or "阿利斯泰尔，帝国余晖" or "“萨米的意志”", wave.IsStationary);
                if (!wave.IsStationary) { Assert.Empty(wave.BodyMask); continue; }
                Assert.True(body.SetEquals(wave.BodyMask), $"{map}/{name}/{hidden}");
                for (int i = 0; i < wave.Heat.Length; i++)
                    Assert.Equal(body.Contains(new(i % 21 - 3, i / 21 - 2)), wave.Heat[i] > 0);
            }
        }
    }

    [Theory]
    [InlineData(PlacementMode.Balanced, 14)]
    [InlineData(PlacementMode.Balanced, 15)]
    [InlineData(PlacementMode.Combat, 14)]
    [InlineData(PlacementMode.Combat, 15)]
    [InlineData(PlacementMode.Stacking, 14)]
    [InlineData(PlacementMode.Stacking, 15)]
    public async Task StationaryBossPlansCoverTheBody(PlacementMode mode, int round)
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = (await store.LoadOperatorsAsync()).Concat(await store.LoadCustomOperatorsAsync()).ToDictionary(o => o.Name);
        var planner = new PlacementPlanner(ops, (await store.LoadCovenantsAsync()).Item1);
        var routes = (await GarrisonRoundRouteStore.LoadAsync(DataDir))!;
        var board = (await GarrisonBoardStore.LoadAsync(DataDir))!;
        PlacementCandidate[] pool = [new("赤刃明霄陈", true), new("凛御银灰", false), new("灰喉", false), new("维什戴尔", false),
            new("烛煌", true), new("角峰", false), new("塞雷娅", false), new("乌啾", false)];
        foreach (var source in board.Maps)
        {
            var map = routes.BossMapFor(source, "规程等级8", round);
            var options = new PlacementOptions { Mode = mode, WaveRound = round, BossName = round == 14 ? "假想敌：胄" : "假想敌：茧",
                Iterations = 400, Restarts = 1 };
            var plan = planner.Plan(map, pool, options);
            Assert.Equal(8, plan.Placed.Select(p => p.Cell).Distinct().Count());
            var damage = plan.Placed.Where(p => p.Role == PlacementRole.Damage).ToList();
            Assert.Equal(5, damage.Count);
            foreach (var p in damage)
            {
                var profile = ops[p.Name].Profile!;
                var elite = pool.Single(c => c.Name == p.Name).IsElite;
                bool Hits(bool skill) => profile.RangeFor(elite, skill)!.Offsets(p.Facing)
                    .Any(d => p.Cell.Col + d.Col is >= 5 and <= 9 && p.Cell.Row + d.Row is >= 0 and <= 2);
                Assert.True(GarrisonMap.CanDeploy(map.At(p.Cell), profile.IsMelee));
                Assert.True(Hits(false) || Hits(true), $"{map.Id} {p}");
                Assert.Contains(Hits(false) ? "常态可命中首领" : "仅技能可命中首领", p.Notes);
            }
            Assert.Contains(plan.Checks, c => c.Ok && c.Text == "首领覆盖 5/5 名输出");
            var placed = plan.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
            Assert.Equal(plan.Total, planner.Evaluate(map, pool, placed, options).Total);
        }
    }

    [Fact]
    public async Task SteelCratesKeepsFiveAttackersOnTheBoss()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = (await store.LoadOperatorsAsync()).Concat(await store.LoadCustomOperatorsAsync()).ToDictionary(o => o.Name);
        var planner = new PlacementPlanner(ops, (await store.LoadCovenantsAsync()).Item1);
        var map = (await GarrisonBoardStore.LoadAsync(DataDir))!.Find("desert_steel")!;
        var routes = (await GarrisonRoundRouteStore.LoadAsync(DataDir))!;
        string[] names = ["乌啾", "角峰", "塞雷娅", "灰喉", "霜叶", "赤刃明霄陈", "水灯心", "烛煌"];
        var pool = names.Select(n => new PlacementCandidate(n, false)).ToArray();
        var plan = planner.Plan(routes.BossMapFor(map, "规程等级8", 14), pool,
            new() { WaveRound = 14, BossName = "假想敌：胄" });
        Assert.Equal(8, plan.Placed.Select(p => p.Cell).Distinct().Count());
        Assert.Contains(plan.Checks, c => c.Ok && c.Text == "首领覆盖 5/5 名输出");
    }

    [Fact]
    public async Task ExtraDefenderPrefersLeakProtectionToAnIdleTile()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_crates")!;
        var routes = (await GarrisonRoundRouteStore.LoadAsync(DataDir))!;
        string[] names = ["角峰", "镜匠", "仇白", "霜叶", "灰喉", "乌啾", "风絮"];
        var pool = names.Select(n => new PlacementCandidate(n, false)).ToArray();
        var options = new PlacementOptions
        {
            FieldCount = 7, WaveRound = routes.PlacementWaveRound("极速模拟", 3),
            Pins = new Dictionary<string, PlacementPin> { ["角峰"] = new(new(4, 0), Facing.Right) }
        };
        var plan = planner.Plan(map, pool, options);
        Assert.Equal(7, plan.Placed.Count);
        Assert.Contains(plan.Find("镜匠")!.Cell, map.Routes.SelectMany(r => r));

        // Keep both second-contact cells occupied. Changing the other six placements
        // during the search must not mask an inverted score for B3 versus D3.
        var layout = new Dictionary<string, (BoardCell, Facing)>
        {
            ["角峰"] = (new(4, 0), Facing.Right), ["仇白"] = (new(3, 0), Facing.Right),
            ["霜叶"] = (new(2, 0), Facing.Right), ["灰喉"] = (new(3, 1), Facing.Right),
            ["乌啾"] = (new(1, 0), Facing.Right), ["风絮"] = (new(4, 1), Facing.Up)
        };
        double Score(BoardCell cell)
        {
            layout["镜匠"] = (cell, Facing.Right);
            return planner.Evaluate(map, pool, layout, options).Total;
        }
        Assert.True(Score(new(0, 3)) > Score(new(0, 1)));
    }

    [Fact]
    public async Task MeleeFlankNeedsAnActualAllyToStack()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_crates")!;
        PlacementCandidate[] pool = [new("角峰", false), new("拜松", false), new("青枳", false)];
        var layout = new Dictionary<string, (BoardCell, Facing)>
        {
            ["角峰"] = (new(4, 0), Facing.Right), ["拜松"] = (new(1, 1), Facing.Right)
        };
        double Score(BoardCell cell, Facing facing)
        {
            layout["青枳"] = (cell, facing);
            return planner.Evaluate(map, pool, layout, new()).Total;
        }
        // At B3 facing left, only 拜松 behind 青枳 benefits. Facing down loses that benefit.
        double rear = Score(new(0, 3), Facing.Left);
        Assert.True(Score(new(0, 1), Facing.Left) > rear);
        Assert.True(rear > Score(new(0, 1), Facing.Down));
    }

    [Fact]
    public async Task HealingDefenderCanSupportTheLineWithinSkillRange()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_crates")!;
        PlacementCandidate[] pool = [new("角峰", false), new("黍", false)];
        var layout = new Dictionary<string, (BoardCell, Facing)> { ["角峰"] = (new(4, 0), Facing.Right) };
        double Score(int col)
        {
            layout["黍"] = (new(col, 1), Facing.Down);
            return planner.Evaluate(map, pool, layout, new()).Total;
        }
        // Both cells are off the route. Only B6 puts 角峰 within the healing skill.
        Assert.True(Score(3) > Score(0));
    }

    [Fact]
    public async Task LongReachMeleeCanFightFromBesideTheRoute()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_crates")!;
        PlacementCandidate[] pool = [new("角峰", false), new("霜叶", false)];
        var layout = new Dictionary<string, (BoardCell, Facing)> { ["角峰"] = (new(4, 0), Facing.Right) };
        double Score(BoardCell cell, Facing facing)
        {
            layout["霜叶"] = (cell, facing);
            return planner.Evaluate(map, pool, layout, new()).Total;
        }
        var beside = new BoardCell(3, 1);
        Assert.DoesNotContain(beside, map.Routes.SelectMany(r => r));
        double rear = Score(new(0, 3), Facing.Right);
        Assert.True(Score(beside, Facing.Up) > rear);
        Assert.True(rear > Score(beside, Facing.Down));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(14)]
    public async Task ExtraDefenderCoversDesertFront(int wave)
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = (await store.LoadOperatorsAsync()).Concat(await store.LoadCustomOperatorsAsync()).ToDictionary(o => o.Name);
        var planner = new PlacementPlanner(ops, (await store.LoadCovenantsAsync()).Item1);
        var map = (await GarrisonBoardStore.LoadAsync(DataDir))!.Find("desert_crates")!;
        if (wave == 14)
            map = (await GarrisonRoundRouteStore.LoadAsync(DataDir))!.BossMapFor(map, "极速模拟", 9);
        string[] names = ["黍", "拜松", "余", "赤刃明霄陈", "夕", "仇白", "风絮", "截云"];
        var pool = names.Select(n => new PlacementCandidate(n, false)).ToArray();
        var plan = planner.Plan(map, pool, new() { WaveRound = wave });
        Assert.Equal(8, plan.Placed.Count);
        var yu = plan.Find("余")!;
        var occupied = plan.Placed.Select(p => p.Cell).ToHashSet();
        var front = new HashSet<BoardCell>();
        foreach (var route in map.Routes)
        {
            var approach = route.TakeWhile(c => !occupied.Contains(c)).ToArray();
            Assert.True(approach.Length < route.Count);
            front.UnionWith(approach.TakeLast(2));
            front.Add(route[approach.Length]);
        }
        var hits = ops["余"].Profile!.RangeFor(false)!.Offsets(yu.Facing)
            .Select(d => new BoardCell(yu.Cell.Col + d.Col, yu.Cell.Row + d.Row)).ToArray();
        string details = string.Join(" / ", plan.Placed.Select(p => $"{p.Name} {p.Cell} {p.Facing}"));
        Assert.True(PlacementCells.Code(yu.Cell) != "D3" && yu.Facing != Facing.Left, details);
        // 余 has a self-only base range. Facing cannot extend it.
        Assert.True(hits.Any(front.Contains), details);
        var (dx, dy) = PlacementCells.Vector(yu.Facing);
        Assert.True(front.Contains(new(yu.Cell.Col + dx, yu.Cell.Row + dy)), details);
    }

    [Fact]
    public async Task OrdinaryRoundsIgnoreBossNamesAndHiddenCombatUsesKnownMovingLeader()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_crates")!;
        PlacementCandidate[] pool = [new("灰喉", false), new("塔露拉", false), new("角峰", false)];
        var options = new PlacementOptions { Iterations = 100, Restarts = 1 };
        foreach (var mode in Enum.GetValues<PlacementMode>())
        for (int round = 1; round <= 13; round++)
        {
            var normal = options with { Mode = mode, WaveRound = round };
            var expected = planner.Plan(map, pool, normal);
            var actual = planner.Plan(map, pool, normal with { BossName = "假想敌：茧" });
            Assert.Equal(expected.Total, actual.Total);
            Assert.Equal(expected.Placed.Select(p => (p.Key, p.Cell, p.Facing)), actual.Placed.Select(p => (p.Key, p.Cell, p.Facing)));
            Assert.DoesNotContain(actual.Checks, c => c.Text.Contains("首领"));
        }
        var hidden = options with { WaveRound = 15, Mode = PlacementMode.Combat, BossName = "假想敌：铳" };
        var plan = planner.Plan(map, pool, hidden);
        Assert.Contains(plan.Placed, p => p.Notes.Contains("覆盖首领移动路线"));
        Assert.DoesNotContain(plan.Checks, c => c.Text.StartsWith("首领覆盖"));
        var layout = plan.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
        Assert.Equal(plan.Total, planner.Evaluate(map, pool, layout, hidden).Total);
        Assert.NotEqual(plan.Total, planner.Evaluate(map, pool, layout, hidden with { BossName = null }).Total);
    }

    [Fact]
    public async Task SkillOnlyAndImpossibleMeleeReachAreDistinctAndRespectPins()
    {
        var (planner, _) = await LoadAsync();
        var map = new GarrisonMap("desert_steel", "窄图", 1,
            new[,] { { BoardCellType.Ground, BoardCellType.Ground, BoardCellType.High } }, []);
        var options = new PlacementOptions { WaveRound = 15, BossName = "假想敌：茧", Mode = PlacementMode.Combat,
            Iterations = 100, Restarts = 1, Pins = new Dictionary<string, PlacementPin> { ["塔露拉"] = new(new(1, 0), Facing.Left) } };
        PlacementCandidate[] pool = [new("凛御银灰", false), new("塔露拉", false)];
        var plan = planner.Plan(map, pool, options);
        Assert.Equal(Facing.Right, plan.Find("凛御银灰")!.Facing);
        Assert.Contains("仅技能可命中首领", plan.Find("凛御银灰")!.Notes);
        Assert.Contains("本图无可命中首领的合法位置", plan.Find("塔露拉")!.Notes);
        Assert.Equal(Facing.Left, plan.Find("塔露拉")!.Facing);
        Assert.Contains(plan.Checks, c => !c.Ok && c.Text == "首领覆盖 1/2 名输出");
        Assert.True(plan.Total >= 0);
        var placed = plan.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
        placed["凛御银灰"] = (new(2, 0), Facing.Left);
        var miss = planner.Evaluate(map, pool, placed, options);
        Assert.True(plan.Total - miss.Total >= 1000);
        Assert.Contains("当前位置未覆盖首领", miss.Find("凛御银灰")!.Notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CustomWaveDamageUsesTheSelectedFormAndFallsBackWithoutAKit(bool elite)
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var custom = (await store.LoadCustomOperatorsAsync()).ToDictionary(o => o.Name);
        Assert.Equal(69, custom.Keys.Count(name => PlacementSampleProvider.Builtin.GetDamage(name).HasValue));
        Assert.Null(PlacementSampleProvider.Builtin.GetDamage("麒麟R夜刀"));
        var planner = new PlacementPlanner(custom, []);
        var map = new GarrisonMap("desert_steel", "近身", 4, new[,] { { BoardCellType.Ground } }, []);
        var options = new PlacementOptions { BossName = "假想敌：胄", WaveRound = 14 };
        foreach (var name in new[] { "赤刃明霄陈", "麒麟R夜刀" })
        {
            var plan = planner.Evaluate(map, [new(name, elite)],
                new Dictionary<string, (BoardCell, Facing)> { [name] = (new(4, 0), Facing.Right) }, options);
            double power = name == "赤刃明霄陈" ? Math.Sqrt((elite ? 126610 : 119941) / 20000.0)
                : 1.35 * 0.85 * (elite ? 1.15 : 1);
            Assert.Contains(plan.Checks, c => c.Text.EndsWith($"预计火力覆盖 {power:0.0}"));
        }
    }

    [Theory]
    [InlineData(PlacementMode.Combat)]
    [InlineData(PlacementMode.Stacking)]
    public async Task WaveComparisonKeepsRosterPinnedEliteAndManualScore(PlacementMode mode)
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("palace_arrows")!;
        var pool = UrsusPool.Select(n => new PlacementCandidate(n, false)).Append(new("冻河", true, 1)).ToList();
        var pin = new PlacementPin(new BoardCell(2, 3), Facing.Up);
        var options = Fast() with { Mode = mode, FieldCount = 9, WaveRound = 6,
            Pins = new Dictionary<string, PlacementPin> { ["冻河#2"] = pin } };
        var normal = planner.Plan(map, pool, options);
        var boss = planner.Plan(map, pool, options with { WaveRound = 14 });
        boss.Placed.Select(p => p.Key).Should().BeEquivalentTo(normal.Placed.Select(p => p.Key));
        boss.Placed.Should().HaveCount(9);
        boss.Find("冻河#2")!.Cell.Should().Be(pin.Cell);
        boss.Find("冻河#2")!.Facing.Should().Be(pin.Facing);
        var placed = normal.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
        planner.Evaluate(map, pool, placed, options).Total.Should().Be(normal.Total);
        var key = normal.Placed.First(p => !p.IsPinned).Key;
        var alternative = planner.Alternatives(map, pool, placed, key, options).First();
        placed[key] = (alternative.Cell, alternative.Facing);
        planner.Evaluate(map, pool, placed, options).Total.Should().BeApproximately(normal.Total + alternative.Delta, 0.15);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Evaluate_BalancedWeightsDamageInRangeUsingTheOperatorsForm(bool elite)
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("desert_laser")!;
        var placement = new Dictionary<string, (BoardCell, Facing)> { ["水灯心"] = (new(3, 2), Facing.Right) };
        PlacementCandidate[] pool = [new("水灯心", elite)];

        double Score(PlacementMode mode) => planner.Evaluate(map, pool, placement, new() { Mode = mode }).Combat;

        Score(PlacementMode.Balanced).Should().BeGreaterThan(Score(PlacementMode.Combat));
        Score(PlacementMode.Stacking).Should().Be(Score(PlacementMode.Combat));
    }

    [Fact]
    public async Task HiddenCoreCombatKeepsTheOriginalLayoutWhileFinalAssaultChangesIt()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("snow")!;
        var unsampled = new GarrisonMap("reference", map.Name, map.FirstColumn, map.Cells, map.Routes);
        string[] names = ["涤火杰西卡", "塞雷娅", "白铁", "酒神", "慕斯", "罗比菈塔", "凯瑟琳", "哈洛德", "水灯心", "烛煌"];
        var pool = names.Select(n => new PlacementCandidate(n, false)).ToArray();
        var options = new PlacementOptions { Mode = PlacementMode.Combat, FieldCount = 8 };
        var original = planner.Plan(unsampled, pool, options);
        var hidden = planner.Plan(map, pool, options with { WaveRound = 15 });
        var boss = planner.Plan(map, pool, options with { WaveRound = 14 });
        var layout = original.Placed.Select(p => (p.Key, p.Cell, p.Facing)).ToList();
        hidden.Placed.Select(p => (p.Key, p.Cell, p.Facing)).Should().BeEquivalentTo(layout);
        boss.Placed.Select(p => (p.Key, p.Cell, p.Facing)).Should().NotBeEquivalentTo(layout);
        hidden.Checks.Should().Contain(c => c.IsHint && c.Text.Contains("隐秘核心"));
    }

    [Fact]
    public async Task Plan_PicksEightFromTwelveAndHoldsBothRoutes()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("palace_arrows")!;
        var plan = planner.Plan(map, UrsusPool.Select(n => new PlacementCandidate(n, false)).ToList(), Fast());

        plan.Placed.Should().HaveCount(8);
        plan.Bench.Should().HaveCount(4);
        plan.Placed.Select(p => p.Cell).Should().OnlyHaveUniqueItems();
        foreach (var p in plan.Placed)
            GarrisonMap.CanDeploy(map.At(p.Cell), planner.IsMelee(p.Name)).Should().BeTrue(p.Name);
        plan.ActiveCovenants.Should().Contain("乌萨斯");
        // Both routes have someone blocking.
        foreach (var route in map.Routes)
            plan.Placed.Should().Contain(p => route.Contains(p.Cell));
        plan.Checks.Should().Contain(c => c.Text.StartsWith("下路阻挡"));
    }

    [Fact]
    public async Task Plan_KeepsPinnedOperators()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("palace_arrows")!;
        var pin = new PlacementPin(new BoardCell(2, 3), Facing.Up);
        var options = Fast() with { Pins = new Dictionary<string, PlacementPin> { ["塔露拉"] = pin } };
        var plan = planner.Plan(map, UrsusPool.Select(n => new PlacementCandidate(n, false)).ToList(), options);

        var t = plan.Find("塔露拉");
        t.Should().NotBeNull();
        t!.Cell.Should().Be(pin.Cell);
        t.Facing.Should().Be(Facing.Up);
        t.IsPinned.Should().BeTrue();
        plan.Placed.Should().HaveCount(8);
    }

    [Fact]
    public async Task Evaluate_AndAlternatives_ScoreAGivenArrangement()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("palace_arrows")!;
        var pool = UrsusPool.Select(n => new PlacementCandidate(n, false)).ToList();
        var plan = planner.Plan(map, pool, Fast());
        var placement = plan.Placed.ToDictionary(p => p.Name, p => (p.Cell, p.Facing));

        planner.Evaluate(map, pool, placement, Fast()).Total.Should().BeApproximately(plan.Total, 0.2);
        var alts = planner.Alternatives(map, pool, placement, plan.Placed[0].Name, Fast());
        alts.Should().NotBeEmpty();
        alts.Should().OnlyContain(a => !placement.Values.Select(v => v.Cell).Contains(a.Cell));
    }

    [Fact]
    public async Task Plan_WorksOnEveryMap()
    {
        var (planner, board) = await LoadAsync();
        var pool = UrsusPool.Select(n => new PlacementCandidate(n, false)).ToList();
        foreach (var map in board.Maps)
        {
            var plan = planner.Plan(map, pool, new PlacementOptions { Iterations = 800, Restarts = 1 });
            plan.Placed.Should().HaveCount(8, map.Id);
        }
    }

    [Fact]
    public async Task PoolBuilder_GroupsTrackedExtensionAndOther()
    {
        var ops = (await new JsonDataStore(DataDir).LoadOperatorsAsync()).ToDictionary(o => o.Name);
        var tracked = new List<TrackingEntry>
        {
            new() { Name = "塔露拉", Type = TrackingType.Operator },
            new() { Name = "冻河", Type = TrackingType.Operator },
            new() { Name = "折桠", Type = TrackingType.Operator, Role = TrackingRole.Transition, Stages = "前期", ExpiresAt = 3 },
        };
        var state = new DeployPoolState { Owned = ["塔露拉", "夏栎"], Extra = ["夏栎"] };
        var groups = DeployPoolBuilder.Build(tracked, ops, state);

        groups.Select(g => g.Kind).Should().Equal(DeployPoolGroupKind.Final, DeployPoolGroupKind.Transition,
            DeployPoolGroupKind.Extension, DeployPoolGroupKind.Other);
        groups[0].Items.Should().Contain(i => i.Name == "塔露拉" && i.Owned);
        groups[0].Items.Should().Contain(i => i.Name == "冻河" && !i.Owned);
        groups[2].Items.Should().Contain(i => i.Name == "维伊");          // 乌萨斯, not tracked
        groups[2].Items.Should().NotContain(i => i.Name == "折桠");
        groups[2].Items.Select(i => i.Operator!.Tier).Should().BeInAscendingOrder();   // banded by tier in the UI
        groups[3].Items.Should().ContainSingle(i => i.Name == "夏栎" && i.Removable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plan_KeepsAHealerOnTheField(bool fast)
    {
        var (planner, board) = await LoadAsync();
        // Damage-heavy pool with a single healer: the healer still goes on and reaches a block point.
        string[] pool = ["塔露拉", "机械师", "维伊", "冻河", "折桠", "奥尔佳", "烈夏", "角峰", "霜叶", "赫拉格", "乌啾"];
        foreach (var id in new[] { "palace_arrows", "desert_crates", "city" })
        {
            var plan = planner.Plan(board.Find(id)!, pool.Select(n => new PlacementCandidate(n, false)).ToList(),
                fast ? Fast() : new PlacementOptions());
            plan.Placed.Should().Contain(p => p.Name == "乌啾", id);
            plan.Checks.Should().Contain(c => c.Text.StartsWith("奶 ") && c.Ok, id);
        }
    }

    private static readonly string[] VictoriaPool =
        ["涤火杰西卡", "塞雷娅", "维娜·维多利亚", "白铁", "凯瑟琳", "哈洛德", "酒神", "慕斯", "罗比菈塔", "云迹", "空弦", "星源"];

    [Fact]
    public async Task Plan_CopiesTheTraitOfTheOperatorInFrontOfSaria()
    {
        var (planner, board) = await LoadAsync();
        // On 沙漠（中央木箱） both routes meet at one cell and 杰西卡 has to hold it, so 塞雷娅 copies 罗比菈塔
        // there instead. On the palace map, pin 塞雷娅 and 杰西卡 to check copying
        // regardless of the relative score of the 1.0.1 stackers in the pool.
        var crates = planner.Plan(board.Find("desert_crates")!, VictoriaPool.Select(n => new PlacementCandidate(n, false)).ToList(), Fast(2));
        crates.Find("塞雷娅")!.Notes.Should().Contain(n => n.StartsWith("复制身前"));
        foreach (var id in new[] { "palace" })
        {
            var plan = planner.Plan(board.Find(id)!, VictoriaPool.Select(n => new PlacementCandidate(n, false)).ToList(), Fast(2) with
            {
                Pins = new Dictionary<string, PlacementPin>
                {
                    ["塞雷娅"] = new(new BoardCell(1, 0), Facing.Right),
                    ["涤火杰西卡"] = new(new BoardCell(2, 0), Facing.Right),
                }
            });
            var saria = plan.Find("塞雷娅");
            var jessica = plan.Find("涤火杰西卡");
            saria.Should().NotBeNull(id);
            jessica.Should().NotBeNull(id);
            var (fx, fy) = PlacementCells.Vector(saria!.Facing);
            jessica!.Cell.Should().Be(new BoardCell(saria.Cell.Col + fx, saria.Cell.Row + fy), $"{id}: 塞雷娅复制身前杰西卡的特质");
            saria.Notes.Should().Contain(n => n.StartsWith("复制身前 涤火杰西卡"));
        }
    }

    [Fact]
    public async Task Plan_PlacesDuplicateCopiesButCountsCovenantsOnce()
    {
        var (planner, board) = await LoadAsync();
        var map = board.Find("palace_arrows")!;
        // Two 冻河 and two 维伊: both copies can go on the field, but 乌萨斯 counts different operators.
        var pool = new List<PlacementCandidate>
        {
            new("塔露拉", false), new("机械师", false), new("Mon3tr", false), new("折桠", false),
            new("冻河", false), new("冻河", false, 1), new("维伊", false), new("维伊", false, 1),
        };
        var plan = planner.Plan(map, pool, Fast());
        plan.Placed.Should().HaveCount(8);
        plan.Placed.Select(p => p.Key).Should().OnlyHaveUniqueItems().And.Contain(["冻河", "冻河#2", "维伊#2"]);
        plan.Placed.Where(p => p.Name == "冻河").Should().HaveCount(2);
        // 塔露拉, 冻河, 维伊, 折桠 → 4 different 乌萨斯 operators: not 6, so no "乌萨斯 6" check.
        plan.Checks.Should().NotContain(c => c.Text == "乌萨斯 6");
        plan.Checks.Should().Contain(c => c.Text.StartsWith("乌萨斯 4"));
    }

    [Fact]
    public void PoolState_TracksCopies()
    {
        var state = new DeployPoolState();
        state.SetCount("冻河", 2);
        state.CountOf("冻河").Should().Be(2);
        state.IsOwned("冻河").Should().BeTrue();
        state.SetCount("冻河", 1);
        state.Counts.Should().NotContainKey("冻河");
        state.SetCount("冻河", 0);
        state.IsOwned("冻河").Should().BeFalse();
    }

    private static string GoldenSnapshot(string mapId) => mapId switch
    {
        "palace_arrows" => """
            [316.5,46.8,421.3,["乌萨斯","协防干员","坚守"]]
            ["维伊","维伊",2,2,"Right","Damage",false,["输出区覆盖 16.0"]]
            ["塔露拉","塔露拉",2,3,"Up","Damage",true,["输出区覆盖 0.5"]]
            ["烈夏","烈夏",3,3,"Right","Stacker",false,[]]
            ["冻河","冻河",4,3,"Right","Stacker",false,["地块加成：攻速提升","站在第二接敌位，前排被突破就会先挨打","范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（9.4）"]]
            ["机械师","机械师",5,3,"Right","Tank",false,["下路拦截点（离保护点 8 格）","下路阻挡 5.5/5（机械师3、冻河0.5、烈夏2）","同一行 4 人，触发"]]
            ["奥尔佳","奥尔佳",4,1,"Right","Damage",false,["地块加成：攻速提升","输出区覆盖 4.4","第二接敌位（补位 + 输出）"]]
            ["角峰","角峰",5,1,"Right","Tank",false,["上路拦截点（离保护点 10 格）","上路阻挡 5/5（角峰3、奥尔佳2）"]]
            ["乌啾","乌啾",4,2,"Left","Support",false,["奶到 塔露拉、机械师、角峰、奥尔佳、维伊、烈夏、冻河"]]
            ["Bench",[["Mon3tr",""],["折桠",""],["夏栎","在整备区也生效"],["霜叶",""]]]
            ["Checks",[["乌萨斯 6",true,false],["上路阻挡 5/5",true,false],["下路阻挡 5.5/5",true,false],["2 人站蓝箭头 · 防线在蓝箭头前",true,true],["奶 乌啾",true,false]]]
            ["Alternatives","维伊",[[4,0,"Down",-0.8,"地块加成：攻速提升"],[3,0,"Right",-18.6,"输出区覆盖 10.1"],[2,1,"Right",-26,"输出区覆盖 5.5"]]]
            [315.7,46.8,420.5,["乌萨斯","协防干员","坚守"]]
            ["塔露拉","塔露拉",2,3,"Up","Damage",true,["输出区覆盖 0.5"]]
            ["烈夏","烈夏",3,3,"Right","Stacker",false,[]]
            ["冻河","冻河",4,3,"Right","Stacker",false,["地块加成：攻速提升","站在第二接敌位，前排被突破就会先挨打","范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（9.4）"]]
            ["机械师","机械师",5,3,"Right","Tank",false,["下路拦截点（离保护点 8 格）","下路阻挡 5.5/5（机械师3、冻河0.5、烈夏2）","同一行 4 人，触发"]]
            ["维伊","维伊",4,0,"Down","Damage",false,["地块加成：攻速提升","输出区覆盖 19.8","站在第二接敌位，前排被突破就会先挨打"]]
            ["奥尔佳","奥尔佳",4,1,"Right","Damage",false,["地块加成：攻速提升","输出区覆盖 4.4","第二接敌位（补位 + 输出）"]]
            ["角峰","角峰",5,1,"Right","Tank",false,["上路拦截点（离保护点 10 格）","上路阻挡 5.5/5（角峰3、奥尔佳2、维伊0.5）"]]
            ["乌啾","乌啾",4,2,"Left","Support",false,["奶到 塔露拉、烈夏、冻河、机械师、奥尔佳、角峰"]]
            ["Bench",[["Mon3tr",""],["折桠",""],["夏栎","在整备区也生效"],["霜叶",""]]]
            ["Checks",[["乌萨斯 6",true,false],["上路阻挡 5.5/5",true,false],["下路阻挡 5.5/5",true,false],["3 人站蓝箭头 · 防线在蓝箭头前",true,true],["奶 乌啾",true,false]]]
            """,
        "palace" => """
            [363.6,39,572.2,["乌萨斯","协防干员"]]
            ["烈夏","烈夏",3,3,"Up","Stacker",false,["D6 传送拦截点（离保护点 4 格）","在 D6 传送点周围，会周期性受伤"]]
            ["冻河","冻河",3,2,"Right","Stacker",false,["在 D6 传送点周围，会周期性受伤","范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（11.8）"]]
            ["Mon3tr","Mon3tr",3,1,"Right","Support",false,["奶到 冻河、角峰、塔露拉、折桠、奥尔佳、Mon3tr","第二接敌位（技能可阻挡，能顶前排）","周围八格 冻河 叠层上限 +30%"]]
            ["塔露拉","塔露拉",4,1,"Right","Damage",false,["输出区覆盖 4.3","第二接敌位（补位 + 输出）"]]
            ["折桠","折桠",5,1,"Down","Tank",false,["下路拦截点（离保护点 8 格）","下路阻挡 5.5/5（折桠3、塔露拉2、Mon3tr0.5）"]]
            ["奥尔佳","奥尔佳",2,0,"Right","Damage",false,["输出区覆盖 3.5","第二接敌位（补位 + 输出）"]]
            ["角峰","角峰",3,0,"Right","Tank",false,["上路拦截点（离保护点 7 格）","上路阻挡 5/5（角峰3、奥尔佳2）"]]
            ["维伊","维伊",2,1,"Right","Damage",false,["输出区覆盖 29.8"]]
            ["Bench",[["机械师",""],["乌啾",""],["夏栎","在整备区也生效"],["霜叶",""]]]
            ["Checks",[["第 1 回合 · 规程模拟样本 · 预计火力覆盖 12.3",true,true],["乌萨斯 6",true,false],["上路阻挡 5/5",true,false],["下路阻挡 5.5/5",true,false],["奶 Mon3tr",true,false]]]
            ["Alternatives","烈夏",[[2,3,"Up",-6,"D6 传送拦截点（离保护点 3 格）"],[1,3,"Right",-11.4,"D6 传送拦截点（离保护点 2 格）"],[0,3,"Right",-13,"D6 传送拦截点（离保护点 1 格）"]]]
            [357.7,38.1,566.2,["乌萨斯","协防干员"]]
            ["烈夏","烈夏",2,3,"Up","Stacker",false,["D6 传送拦截点（离保护点 3 格）","在 D6 传送点周围，会周期性受伤"]]
            ["冻河","冻河",3,2,"Right","Stacker",false,["在 D6 传送点周围，会周期性受伤","范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（11.3）"]]
            ["Mon3tr","Mon3tr",3,1,"Right","Support",false,["奶到 冻河、Mon3tr、塔露拉、折桠、奥尔佳、角峰","第二接敌位（技能可阻挡，能顶前排）","周围八格 冻河 叠层上限 +30%"]]
            ["塔露拉","塔露拉",4,1,"Right","Damage",false,["输出区覆盖 4.3","第二接敌位（补位 + 输出）"]]
            ["折桠","折桠",5,1,"Down","Tank",false,["下路拦截点（离保护点 8 格）","下路阻挡 5.5/5（折桠3、塔露拉2、Mon3tr0.5）"]]
            ["奥尔佳","奥尔佳",2,0,"Right","Damage",false,["输出区覆盖 3.5","第二接敌位（补位 + 输出）"]]
            ["角峰","角峰",3,0,"Right","Tank",false,["上路拦截点（离保护点 7 格）","上路阻挡 5/5（角峰3、奥尔佳2）"]]
            ["维伊","维伊",2,1,"Right","Damage",false,["输出区覆盖 29.8"]]
            ["Bench",[["机械师",""],["乌啾",""],["夏栎","在整备区也生效"],["霜叶",""]]]
            ["Checks",[["第 1 回合 · 规程模拟样本 · 预计火力覆盖 12.3",true,true],["乌萨斯 6",true,false],["上路阻挡 5/5",true,false],["下路阻挡 5.5/5",true,false],["奶 Mon3tr",true,false]]]
            """,
        "desert_crates" => """
            [264.5,77.4,1096.7,["助力","坚守","奇迹","维多利亚","远见"]]
            ["白铁","白铁",1,0,"Right","Support",false,[]]
            ["哈洛德","哈洛德",2,0,"Right","Support",false,["奶到 涤火杰西卡、哈洛德、塞雷娅、慕斯、维娜·维多利亚、罗比菈塔"]]
            ["慕斯","慕斯",3,0,"Left","Stacker",false,[]]
            ["罗比菈塔","罗比菈塔",4,0,"Right","Stacker",false,["第二接敌位（技能可阻挡，能顶前排）","同一行 5 人"]]
            ["塞雷娅","塞雷娅",5,0,"Left","Tank",false,["上路拦截点（离保护点 9 格）","奶到 塞雷娅","上路阻挡 6/5（塞雷娅3、罗比菈塔2、慕斯1）","第二接敌位（补位 + 输出）","复制身前 罗比菈塔 的休整期结束时特质（叠层价值约 19.3）"]]
            ["维娜·维多利亚","维娜·维多利亚",5,1,"Down","Damage",false,["输出区覆盖 4.3","第二接敌位（补位 + 输出）"]]
            ["涤火杰西卡","涤火杰西卡",5,2,"Down","Tank",false,["下路拦截点（离保护点 11 格）","下路阻挡 7/5（涤火杰西卡3、维娜·维多利亚1、塞雷娅3）","携带装备的干员每人贡献 2 层，未知装备按已装备估算"]]
            ["酒神","酒神",4,1,"Down","Support",false,[]]
            ["Bench",[["凯瑟琳","整备区也算盟约人数（远见）"],["云迹","整备区也算盟约人数（奇迹）"],["空弦","整备区也算盟约人数（远见）"],["星源","在整备区也生效"]]]
            ["Checks",[["第 8 回合 · 规程模拟样本 · 预计火力覆盖 15.0",true,true],["维多利亚 6",true,false],["上路阻挡 6/5",true,false],["下路阻挡 7/5",true,false],["奶 哈洛德、塞雷娅",true,false]]]
            ["Alternatives","白铁",[[0,0,"Right",-21.9,"朝右"],[0,3,"Right",-57.3,"朝右"],[1,3,"Left",-57.3,"朝左"]]]
            [253,77.4,1074.8,["助力","坚守","奇迹","维多利亚","远见"]]
            ["哈洛德","哈洛德",2,0,"Right","Support",false,["奶到 哈洛德、慕斯、罗比菈塔、塞雷娅、维娜·维多利亚、涤火杰西卡"]]
            ["慕斯","慕斯",3,0,"Left","Stacker",false,[]]
            ["罗比菈塔","罗比菈塔",4,0,"Right","Stacker",false,["第二接敌位（技能可阻挡，能顶前排）","同一行 5 人"]]
            ["塞雷娅","塞雷娅",5,0,"Left","Tank",false,["上路拦截点（离保护点 9 格）","奶到 塞雷娅","上路阻挡 6/5（塞雷娅3、罗比菈塔2、慕斯1）","第二接敌位（补位 + 输出）","复制身前 罗比菈塔 的休整期结束时特质（叠层价值约 19.3）"]]
            ["维娜·维多利亚","维娜·维多利亚",5,1,"Down","Damage",false,["输出区覆盖 4.3","第二接敌位（补位 + 输出）"]]
            ["涤火杰西卡","涤火杰西卡",5,2,"Down","Tank",false,["下路拦截点（离保护点 11 格）","下路阻挡 7/5（涤火杰西卡3、维娜·维多利亚1、塞雷娅3）","携带装备的干员每人贡献 2 层，未知装备按已装备估算"]]
            ["白铁","白铁",0,0,"Right","Support",false,[]]
            ["酒神","酒神",4,1,"Down","Support",false,[]]
            ["Bench",[["凯瑟琳","整备区也算盟约人数（远见）"],["云迹","整备区也算盟约人数（奇迹）"],["空弦","整备区也算盟约人数（远见）"],["星源","在整备区也生效"]]]
            ["Checks",[["第 8 回合 · 规程模拟样本 · 预计火力覆盖 14.1",true,true],["维多利亚 6",true,false],["上路阻挡 6/5",true,false],["下路阻挡 7/5",true,false],["奶 哈洛德、塞雷娅",true,false]]]
            """,
        "desert_steel" => """
            [321.6,37,580.5,["乌萨斯","协防干员","灵巧"]]
            ["烈夏","烈夏",3,3,"Right","Stacker",false,[]]
            ["机械师","机械师",4,3,"Right","Tank",false,["下路拦截点（离保护点 5 格）","下路阻挡 5/5（机械师3、烈夏2）","同一行只有 2 人，未触发"]]
            ["维伊","维伊",3,2,"Right","Damage",false,["常态可命中首领","输出区覆盖 19.5"]]
            ["霜叶","霜叶",3,1,"Right","Damage",false,["常态可命中首领","输出区覆盖 2.4","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：奥尔佳、维伊、乌啾"]]
            ["奥尔佳","奥尔佳",3,0,"Right","Damage",false,["常态可命中首领","输出区覆盖 3.5","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：霜叶、塔露拉"]]
            ["塔露拉","塔露拉",4,0,"Right","Damage",false,["常态可命中首领","上路拦截点（离保护点 8 格）","输出区覆盖 3.4","上路阻挡 6/5（塔露拉2、奥尔佳2、霜叶2）"]]
            ["冻河","冻河",4,2,"Right","Stacker",false,["范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（10.6）"]]
            ["乌啾","乌啾",4,1,"Down","Support",false,["奶到 霜叶、机械师、烈夏、奥尔佳、维伊、塔露拉"]]
            ["Bench",[["Mon3tr",""],["折桠",""],["夏栎","在整备区也生效"],["角峰",""]]]
            ["Checks",[["首领覆盖 4/4 名输出",true,true],["首领 · 规程模拟样本 · 预计火力覆盖 5.3",true,true],["乌萨斯 6",true,false],["上路阻挡 6/5",true,false],["下路阻挡 5/5",true,false],["奶 乌啾",true,false]]]
            ["Alternatives","烈夏",[[2,3,"Right",-4.5,"朝右"],[5,2,"Down",-45.2,"朝下"],[1,3,"Right",-49.7,"朝右"]]]
            [317.1,37,576.1,["乌萨斯","协防干员","灵巧"]]
            ["烈夏","烈夏",2,3,"Right","Stacker",false,[]]
            ["机械师","机械师",4,3,"Right","Tank",false,["下路拦截点（离保护点 5 格）","下路阻挡 5/5（机械师3、烈夏2）","同一行只有 2 人，未触发"]]
            ["维伊","维伊",3,2,"Right","Damage",false,["常态可命中首领","输出区覆盖 19.5"]]
            ["霜叶","霜叶",3,1,"Right","Damage",false,["常态可命中首领","输出区覆盖 2.4","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：维伊、奥尔佳、乌啾"]]
            ["奥尔佳","奥尔佳",3,0,"Right","Damage",false,["常态可命中首领","输出区覆盖 3.5","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：霜叶、塔露拉"]]
            ["塔露拉","塔露拉",4,0,"Right","Damage",false,["常态可命中首领","上路拦截点（离保护点 8 格）","输出区覆盖 3.4","上路阻挡 6/5（塔露拉2、奥尔佳2、霜叶2）"]]
            ["冻河","冻河",4,2,"Right","Stacker",false,["范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（10.6）"]]
            ["乌啾","乌啾",4,1,"Down","Support",false,["奶到 机械师、维伊、霜叶、奥尔佳、塔露拉"]]
            ["Bench",[["Mon3tr",""],["折桠",""],["夏栎","在整备区也生效"],["角峰",""]]]
            ["Checks",[["首领覆盖 4/4 名输出",true,true],["首领 · 规程模拟样本 · 预计火力覆盖 5.3",true,true],["乌萨斯 6",true,false],["上路阻挡 6/5",true,false],["下路阻挡 5/5",true,false],["奶 乌啾",true,false]]]
            """,
        "city" => """
            [312.3,53.2,924.2,["助力","坚守","奇迹","维多利亚","远见"]]
            ["星源","星源",2,3,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 29.8"]]
            ["涤火杰西卡","涤火杰西卡",2,2,"Up","Tank",false,["橙色通道朝上：攻击下降","携带装备的干员每人贡献 2 层，未知装备按已装备估算"]]
            ["维娜·维多利亚","维娜·维多利亚",2,1,"Down","Damage",false,["覆盖首领移动路线","橙色通道朝下：攻击提升","输出区覆盖 0.9"]]
            ["慕斯","慕斯",2,0,"Down","Stacker",false,["橙色通道朝下：攻击提升"]]
            ["空弦","空弦",3,0,"Down","Stacker",false,["身前 酒神：自身和目标的已激活盟约各 +3 层/回合"]]
            ["罗比菈塔","罗比菈塔",4,1,"Down","Stacker",false,["第二接敌位（技能可阻挡，能顶前排）","同一行 3 人"]]
            ["塞雷娅","塞雷娅",4,2,"Up","Tank",false,["上路拦截点（离保护点 10 格）","下路拦截点（离保护点 10 格）","奶到 塞雷娅","上路阻挡 5/5（塞雷娅3、罗比菈塔2）","下路阻挡 5/5（塞雷娅3、罗比菈塔2）","复制身前 罗比菈塔 的休整期结束时特质（叠层价值约 7.8）"]]
            ["酒神","酒神",3,1,"Down","Support",false,[]]
            ["Bench",[["白铁",""],["凯瑟琳","整备区也算盟约人数（远见）"],["哈洛德",""],["云迹","整备区也算盟约人数（奇迹）"]]]
            ["Checks",[["首领 · 规程模拟样本 · 预计火力覆盖 36.4",true,true],["维多利亚 4",true,false],["上路阻挡 5/5",true,false],["下路阻挡 5/5",true,false],["奶 塞雷娅",true,false]]]
            ["Alternatives","星源",[[1,2,"Right",-6.6,"覆盖首领移动路线"],[4,0,"Down",-24.3,"覆盖首领移动路线"],[5,2,"Left",-24.8,"覆盖首领移动路线"]]]
            [289.4,57.1,917.6,["助力","坚守","奇迹","维多利亚","远见"]]
            ["涤火杰西卡","涤火杰西卡",2,2,"Up","Tank",false,["橙色通道朝上：攻击下降","携带装备的干员每人贡献 2 层，未知装备按已装备估算"]]
            ["维娜·维多利亚","维娜·维多利亚",2,1,"Down","Damage",false,["覆盖首领移动路线","橙色通道朝下：攻击提升","输出区覆盖 0.9"]]
            ["慕斯","慕斯",2,0,"Down","Stacker",false,["橙色通道朝下：攻击提升"]]
            ["空弦","空弦",3,0,"Down","Stacker",false,["身前 酒神：自身和目标的已激活盟约各 +3 层/回合"]]
            ["罗比菈塔","罗比菈塔",4,1,"Down","Stacker",false,["第二接敌位（技能可阻挡，能顶前排）","同一行 3 人"]]
            ["塞雷娅","塞雷娅",4,2,"Up","Tank",false,["上路拦截点（离保护点 10 格）","下路拦截点（离保护点 10 格）","奶到 塞雷娅","上路阻挡 5/5（塞雷娅3、罗比菈塔2）","下路阻挡 5/5（塞雷娅3、罗比菈塔2）","复制身前 罗比菈塔 的休整期结束时特质（叠层价值约 11.7）"]]
            ["酒神","酒神",3,1,"Down","Support",false,[]]
            ["星源","星源",1,2,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 16.6"]]
            ["Bench",[["白铁",""],["凯瑟琳","整备区也算盟约人数（远见）"],["哈洛德",""],["云迹","整备区也算盟约人数（奇迹）"]]]
            ["Checks",[["首领 · 规程模拟样本 · 预计火力覆盖 37.0",true,true],["维多利亚 4",true,false],["上路阻挡 5/5",true,false],["下路阻挡 5/5",true,false],["奶 塞雷娅",true,false]]]
            """,
        "snow" => """
            [334.1,26.5,772.1,["乌萨斯","协防干员","灵巧"]]
            ["冻河","冻河",2,3,"Right","Stacker",false,["范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（6.4）"]]
            ["维伊","维伊",2,2,"Right","Damage",false,["输出区覆盖 18.9"]]
            ["乌啾","乌啾",3,1,"Down","Support",false,["奶到 奥尔佳、乌啾、维伊、机械师、塔露拉、霜叶、冻河"]]
            ["奥尔佳","奥尔佳",4,1,"Down","Damage",false,["输出区覆盖 4.6","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：乌啾、塔露拉、霜叶"]]
            ["塔露拉","塔露拉",4,2,"Down","Damage",false,["输出区覆盖 4.3","第二接敌位（补位 + 输出）"]]
            ["机械师","机械师",4,3,"Right","Tank",false,["下路拦截点（离保护点 9 格）","下路阻挡 7/5（机械师3、塔露拉2、奥尔佳2）","同一行只有 2 人，未触发"]]
            ["霜叶","霜叶",4,0,"Down","Damage",false,["输出区覆盖 7.1","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：奥尔佳、折桠"]]
            ["折桠","折桠",5,0,"Right","Tank",false,["上路拦截点（离保护点 9 格）","上路阻挡 5/5（折桠3、霜叶2）"]]
            ["Bench",[["Mon3tr",""],["烈夏",""],["夏栎","在整备区也生效"],["角峰",""]]]
            ["Checks",[["隐秘核心 · 规程模拟样本 · 预计火力覆盖 31.1",true,true],["乌萨斯 6",true,false],["上路阻挡 5/5",true,false],["下路阻挡 7/5",true,false],["奶 乌啾",true,false]]]
            ["Alternatives","冻河",[[3,2,"Right",15.3,"范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（6.4）"],[3,0,"Down",-19.4,"站在第二接敌位，前排被突破就会先挨打"],[2,1,"Right",-29.2,"范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（0.0）"]]]
            [327,26.5,787.4,["乌萨斯","协防干员","灵巧"]]
            ["维伊","维伊",2,2,"Right","Damage",false,["输出区覆盖 18.9"]]
            ["乌啾","乌啾",3,1,"Down","Support",false,["奶到 维伊、乌啾、奥尔佳、塔露拉、机械师、霜叶"]]
            ["奥尔佳","奥尔佳",4,1,"Down","Damage",false,["输出区覆盖 4.6","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：乌啾、塔露拉、霜叶"]]
            ["塔露拉","塔露拉",4,2,"Down","Damage",false,["输出区覆盖 4.3","第二接敌位（补位 + 输出）"]]
            ["机械师","机械师",4,3,"Right","Tank",false,["下路拦截点（离保护点 9 格）","下路阻挡 7/5（机械师3、塔露拉2、奥尔佳2）","同一行只有 1 人，未触发"]]
            ["霜叶","霜叶",4,0,"Down","Damage",false,["输出区覆盖 7.1","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：奥尔佳、折桠"]]
            ["折桠","折桠",5,0,"Right","Tank",false,["上路拦截点（离保护点 9 格）","上路阻挡 5/5（折桠3、霜叶2）"]]
            ["冻河","冻河",3,2,"Right","Stacker",false,["范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（6.4）"]]
            ["Bench",[["Mon3tr",""],["烈夏",""],["夏栎","在整备区也生效"],["角峰",""]]]
            ["Checks",[["隐秘核心 · 规程模拟样本 · 预计火力覆盖 33.0",true,true],["乌萨斯 6",true,false],["上路阻挡 5/5",true,false],["下路阻挡 7/5",true,false],["奶 乌啾",true,false]]]
            """,
        "desert_camo" => """
            [271.3,30.5,717.9,["乌萨斯","协防干员","灵巧"]]
            ["霜叶","霜叶",0,3,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 1.4","灵巧光环（周围四格攻速）：烈夏"]]
            ["烈夏","烈夏",1,3,"Right","Stacker",false,[]]
            ["维伊","维伊",2,3,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 19.8","站在第二接敌位，前排被突破就会先挨打"]]
            ["奥尔佳","奥尔佳",3,3,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 6.8","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：冻河、塔露拉、维伊"]]
            ["塔露拉","塔露拉",4,3,"Right","Damage",false,["覆盖首领移动路线","上路拦截点（离保护点 5 格）","输出区覆盖 6.4","上路阻挡 4.5/5（塔露拉2、奥尔佳2、维伊0.5）","第二接敌位（补位 + 输出）"]]
            ["机械师","机械师",5,3,"Left","Tank",false,["下路拦截点（离保护点 6 格）","下路阻挡 7/5（机械师3、塔露拉2、奥尔佳2）","同一行 6 人，触发"]]
            ["冻河","冻河",3,2,"Down","Stacker",false,["范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（7.2）"]]
            ["夏栎","夏栎",2,2,"Down","Support",false,["奶到 烈夏、塔露拉、维伊、霜叶、奥尔佳"]]
            ["Bench",[["Mon3tr",""],["乌啾",""],["折桠",""],["角峰",""]]]
            ["Checks",[["隐秘核心 · 规程模拟样本 · 预计火力覆盖 34.3",true,true],["乌萨斯 5",true,false],["上路阻挡 4.5/5",false,false],["下路阻挡 7/5",true,false],["没人站在沼泽上",true,false],["奶 夏栎",true,false]]]
            ["Alternatives","霜叶",[[5,2,"Down",-10.6,"覆盖首领移动路线"],[4,2,"Down",-17.9,"覆盖首领移动路线"],[3,1,"Down",-38.3,"覆盖首领移动路线"]]]
            [272.4,30.5,707.3,["乌萨斯","协防干员","灵巧"]]
            ["烈夏","烈夏",1,3,"Right","Stacker",false,[]]
            ["维伊","维伊",2,3,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 19.8","站在第二接敌位，前排被突破就会先挨打"]]
            ["奥尔佳","奥尔佳",3,3,"Right","Damage",false,["覆盖首领移动路线","输出区覆盖 6.8","第二接敌位（补位 + 输出）","灵巧光环（周围四格攻速）：维伊、塔露拉、冻河"]]
            ["塔露拉","塔露拉",4,3,"Right","Damage",false,["覆盖首领移动路线","上路拦截点（离保护点 5 格）","输出区覆盖 6.4","上路阻挡 4.5/5（塔露拉2、奥尔佳2、维伊0.5）","第二接敌位（补位 + 输出）"]]
            ["机械师","机械师",5,3,"Left","Tank",false,["下路拦截点（离保护点 6 格）","下路阻挡 7/5（机械师3、塔露拉2、奥尔佳2）","同一行 5 人，触发"]]
            ["霜叶","霜叶",5,2,"Down","Damage",false,["覆盖首领移动路线","输出区覆盖 11.0","灵巧光环（周围四格攻速）：机械师"]]
            ["冻河","冻河",3,2,"Down","Stacker",false,["范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（7.2）"]]
            ["夏栎","夏栎",2,2,"Down","Support",false,["奶到 烈夏、维伊、奥尔佳、塔露拉"]]
            ["Bench",[["Mon3tr",""],["乌啾",""],["折桠",""],["角峰",""]]]
            ["Checks",[["隐秘核心 · 规程模拟样本 · 预计火力覆盖 33.3",true,true],["乌萨斯 5",true,false],["上路阻挡 4.5/5",false,false],["下路阻挡 7/5",true,false],["没人站在沼泽上",true,false],["奶 夏栎",true,false]]]
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(mapId))
    };
}
