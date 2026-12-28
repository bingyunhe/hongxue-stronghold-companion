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

    [Fact]
    public void BossSamplesUseLeftBoardCoordinatesAndKeepOffBoardCells()
    {
        var body = (from x in Enumerable.Range(5, 5) from y in Enumerable.Range(0, 3) select new BoardCell(x, y)).ToHashSet();
        Assert.Equal(10, PlacementWaveSamples.ByMap.Count);
        foreach (var (map, waves) in PlacementWaveSamples.ByMap)
        {
            Assert.Equal(16, waves.Length);
            var bosses = PlacementWaveSamples.ByMapBoss.Where(p => p.Key.Map == map).ToList();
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
        Assert.Equal(69, custom.Keys.Count(PlacementDamageSamples.ByName.ContainsKey));
        Assert.False(PlacementDamageSamples.ByName.ContainsKey("麒麟R夜刀"));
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
}
