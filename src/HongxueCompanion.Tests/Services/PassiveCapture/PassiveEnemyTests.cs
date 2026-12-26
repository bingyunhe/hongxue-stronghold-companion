using System.Text;
using System.Text.Json;
using HongxueCompanion.CaptureHelper;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class PassiveEnemyTests
{
    [Fact]
    public void AllSeasonBountiesHaveAPositiveEnemyCountAndKnownDuration()
    {
        using var data = Data("bounties");
        var entries = data.RootElement.GetProperty("entries");
        Assert.Equal(135, entries.GetArrayLength());
        foreach (var entry in entries.EnumerateArray())
        {
            var effect = RunEffect.FromBounty(entry.GetProperty("title").GetString()!, entry.GetProperty("text").GetString()!,
                entry.GetProperty("rounds").GetInt32());
            Assert.True(effect.BountyCount > 0, effect.Name);
            Assert.Contains(effect.BountyRounds, new[] { 1, 2, -1 });
            Assert.Equal(entry.GetProperty("rounds").GetInt32(), effect.BountyRounds);
        }
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    [InlineData(-1, 15)]
    public void BountiesUseFirstAppearanceEvenWhenTheServerKeepsTheEffect(int duration, int last)
    {
        var effect = new MatchEffect(0, 123);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>
        {
            [CaptureContract.EffectKeys[0]] = RunEffect.FromBounty("逐腐兽", "添加1只逐腐兽", duration)
        });
        var scene = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Round: new(3, 3),
            Preview: [new(1, 2, 0, 7, 3)], Effects: []);
        var state = new PassiveMatchSnapshot();
        void Emit(CaptureEvent e) => state = state.Apply(new(1, state.BattleSequence + 1, 1, e), catalog: catalog);
        Emit(scene);
        Emit(new(EventKind.Preparation, View: ViewOwnership.Own, Round: new(3, null), Effects: [effect]));
        for (byte r = 3; r <= 15; r++)
        {
            if (r > 3) Emit(scene with { Round = new(r, 3), Effects = [effect], Preview = [new(1, 2, 0, 7, r)] });
            Assert.Equal(3, state.EffectStartRounds[effect]);
            var preview = state.Preview!;
            Assert.Same(preview, state.KnownRounds[r]);
            Assert.Equal(r <= last, preview.Bounties.Contains("逐腐兽"));
            Assert.Equal(r <= last ? 1 : 0, preview.Counts.GetValueOrDefault("逐腐兽"));
            Emit(new(EventKind.Purchase, View: ViewOwnership.Own, Round: new(r, null), Effects: [effect]));
            Assert.Same(preview, state.Preview);
        }
        Assert.Empty(state.Invalidate(false).EffectStartRounds);
        Assert.Equal(3, state.Invalidate(true).EffectStartRounds[effect]);
        foreach (byte phase in new byte[] { 7, 8 })
            Assert.Empty(state.Apply(new(1, state.BattleSequence + 1, 1, scene with { Round = new(15, phase) })).EffectStartRounds);
        Emit(scene with { Kind = EventKind.Opening, Round = new(1, 3), Effects = [new(1, 10)] });
        Assert.Equal(1, Assert.Single(state.EffectStartRounds).Value);
        Assert.DoesNotContain(effect, state.EffectStartRounds.Keys);
    }

    [Fact]
    public void SameNameBountyAndRegularWaveKeepSeparateCountsInForecastAndReplay()
    {
        const string key = "enemyeffect_5_1";
        var effect = new MatchEffect(checked((byte)Array.IndexOf(CaptureContract.EffectKeys, key)), 123);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>
        {
            [key] = RunEffect.FromBounty("源石虫", "添加1只源石虫", 1)
        });
        var id = checked((ushort)Array.FindIndex(CaptureContract.Enemies, e => e.Key == "enemy_1007_slime"));
        var regular = new SpawnPreview(0, id, 0, 7, 1);
        var open = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Round: new(1, 3),
            Preview: [regular], Waves: [new(1, 2)]);
        var state = new PassiveMatchSnapshot().Apply(new(1, 1, 1, open));
        Assert.Empty(state.Preview!.Bounties);
        var choice = new CaptureEvent(EventKind.Preparation, View: ViewOwnership.Own, Round: new(1, null), Effects: [effect]);
        var selected = state.Apply(new(1, 2, 2, choice), catalog: catalog);
        var repeated = selected.Apply(new(1, 3, 3, choice), catalog: catalog);
        Assert.Same(selected.Preview, repeated.Preview);
        var both = open with { Kind = EventKind.Scene, Preview = [regular, new(1, id, 1, 1, 1)], Effects = [effect] };
        var explicitWave = state.Apply(new(1, 2, 2, both), catalog: catalog);
        RunEnemy[] expected = [new("源石虫", "常规", 7), new("源石虫", "悬赏", 1)];
        foreach (var snapshot in new[] { repeated, explicitWave })
        {
            var enemies = RunEnemy.FromPreview(snapshot.Preview!);
            Assert.Equal(expected, enemies);
            var restored = RunEnemy.ToPreview(1, JsonSerializer.Deserialize<RunEnemy[]>(JsonSerializer.Serialize(enemies))!);
            Assert.Equal(7, restored.Counts["源石虫"]);
            Assert.Equal(1, restored.BountyCounts["源石虫"]);
            Assert.Equal(expected, RunEnemy.FromPreview(restored));
            var vm = new EnemyViewModel();
            vm.UpdateForecast(snapshot, catalog);
            Assert.Equal([new ForecastEnemy("源石虫", 7, false, false), new ForecastEnemy("源石虫", 1, false, true)],
                Assert.Single(vm.Forecast).Enemies);
        }
        var more = both with { Preview = [regular, new(1, id, 1, 2, 1)] };
        var changed = explicitWave.Apply(new(1, 3, 3, more), catalog: catalog);
        Assert.Equal(2, changed.Preview!.BountyCounts["源石虫"]);
        Assert.Equal(7, changed.Preview.Counts["源石虫"]);
    }

    [Fact]
    public void OnlyNewBountyInstancesStackDuringOwnRestWithMatchingPreview()
    {
        var first = new MatchEffect(0, 1);
        var second = new MatchEffect(0, 2);
        var other = new MatchEffect(1, 3);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>
        {
            [CaptureContract.EffectKeys[0]] = RunEffect.FromBounty("逐腐兽", "添加1只逐腐兽", 2),
            [CaptureContract.EffectKeys[1]] = RunEffect.FromBounty("无人机护障·P", "添加3只无人机护障·P", 1),
            [CaptureContract.EffectKeys[2]] = new("战术", "添加2只", false)
        });
        var scene = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Round: new(3, 102),
            Preview: [new(1, 2, 0, 7, 3)], Effects: []);
        var state = new PassiveMatchSnapshot().Apply(new(1, 1, 1, scene));
        var choice = new CaptureEvent(EventKind.Preparation, View: ViewOwnership.Own, Round: new(3, null), Effects: [first]);
        PassiveMatchSnapshot Apply(PassiveMatchSnapshot s, CaptureEvent e) =>
            s.Apply(new(1, s.BattleSequence + 1, 2, e), catalog: catalog);
        var selected = Apply(state, choice);
        var combined = Apply(selected, choice with { Kind = EventKind.Purchase, Effects = [second, other, first, second, new(2, 4)] });
        Assert.Equal(["逐腐兽", "无人机护障·P"], combined.Preview!.Bounties);
        Assert.Equal(2, combined.Preview.Counts["逐腐兽"]);
        Assert.Equal(3, combined.Preview.Counts["无人机护障·P"]);
        Assert.Equal(1, selected.Preview!.Counts["逐腐兽"]);
        Assert.Same(combined.Preview, Apply(combined, choice with { Effects = [first, second, other] }).Preview);
        var enemyId = checked((ushort)Array.FindIndex(CaptureContract.Enemies, entry => entry.Key == "enemy_1270_nhstlk"));
        var nextRound = Apply(selected, scene with
        {
            Round = new(4, 3), Preview = [new(1, enemyId, 0, 1, 4)], Effects = [first]
        });
        Assert.Equal("逐腐兽", Assert.Single(nextRound.Preview!.Bounties));
        var unchanged = Apply(nextRound, choice with { Round = new(4, null) });
        Assert.Same(nextRound.Preview, unchanged.Preview);
        Assert.Equal(1, unchanged.Preview!.Counts["逐腐兽"]);
        foreach (byte count in new byte[] { 1, 2, 4 })
        {
            var stacked = Apply(combined, scene with
            {
                Round = new(4, 3), Preview = [new(1, enemyId, 0, count, 4)], Effects = [other, first, second]
            });
            Assert.Equal("逐腐兽", Assert.Single(stacked.Preview!.Bounties));
            Assert.Equal(Math.Max(2, (int)count), stacked.Preview.Counts["逐腐兽"]);
        }
        Assert.Same(state.Preview, Apply(state, choice with { Effects = default }).Preview);
        Assert.Same(state.Preview, Apply(state, choice with { Round = new(3, 4) }).Preview);
        Assert.Same(state.Preview, Apply(state, choice with { Kind = EventKind.Movement }).Preview);
        Assert.Null(Apply(state, choice with { View = ViewOwnership.Spectating }).Preview);
        Assert.Null(Apply(state, choice with { Round = new(4, 3) }).Preview);
        Assert.Null(Apply(state with { Preview = null }, choice).Preview);
        Assert.Same(state.Preview, Apply(state with { Round = state.Round.Stale() }, choice with { Round = null }).Preview);
    }

    [Fact]
    public async Task PlanSumsActionsAndDropsOnlyRoundsWithMissingEnemies()
    {
        var plan = GameDecoder.DecodePlan(GameFixture.Plan(("enemy_1116_liprr", 1, 3, 4),
            ("enemy_1007_slime", 0, 5, 5), ("enemy_1116_liprr", 2, 6, 4), ("unknown", 1, 1, 5),
            ("enemy_2001_duckmi", 3, 1, 6), ("unknown", 0, 2, 15)));
        var frame = await CaptureContract.ReadAsync(new MemoryStream(CaptureContract.Encode(new(1, 2, 2, plan))), default);
        Assert.Equal((1 << 5) | (1 << 15), frame.Event.IncompleteRounds);
        var state = new PassiveMatchSnapshot().Apply(await Decode(new GameDecoder(), 1)).Apply(frame);
        Assert.Equal([4, 6], state.PlannedRounds.Keys.Order());
        Assert.Equal(9, state.PlannedRounds[4].Counts["普通囚犯"]);
        Assert.Equal("鸭爵", Assert.Single(state.PlannedRounds[6].Bounties));
        Assert.Same(state.PlannedRounds, state.Apply(frame with { Sequence = 3 }).PlannedRounds);
        var replacement = GameDecoder.DecodePlan(GameFixture.Plan(("enemy_1116_liprr", 2, 1, 4)));
        Assert.Equal(1, Assert.Single(state.Apply(new(1, 3, 3, replacement)).PlannedRounds).Value.Counts["普通囚犯"]);
    }

    private static JsonDocument Data(string file) => JsonDocument.Parse(File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation", file + ".json")));

    [Fact]
    public void TablesCoverTheLocalSeasonAndUseTheCorrectNamesForEachRole()
    {
        using var routes = Data("garrison_round_routes");
        using var bosses = Data("bosses");
        using var types = Data("enemy_types");
        using var bounty = Data("bounties");
        var root = routes.RootElement;
        Assert.Equal(26, CaptureContract.Modes.Select(x => x.Key).Distinct().Count());
        Assert.Equal(16, CaptureContract.Bosses.Select(x => x.Key).Distinct().Count());
        Assert.Equal(9, CaptureContract.Training.Length);
        Assert.Equal(299, CaptureContract.Enemies.Select(x => x.Key).Distinct().Count());
        Assert.Equal(root.GetProperty("modes").EnumerateObject().Select(x => x.Name).Order(),
            CaptureContract.Modes.Select(x => x.Name).Order());
        Assert.Equal(bosses.RootElement.GetProperty("bosses").EnumerateArray().Select(x => x.GetProperty("name").GetString()).Order(),
            CaptureContract.Bosses.Select(x => x.Name).Distinct().Order());
        foreach (var (key, name) in CaptureContract.Training)
            Assert.Equal(types.RootElement.GetProperty("types").GetProperty(key).GetProperty("typeName").GetString(), name);
        var names = root.GetProperty("levels").EnumerateObject().SelectMany(l => l.Value.GetProperty("groups").EnumerateArray())
            .SelectMany(g => g.GetProperty("units").EnumerateObject()).Select(u => u.Name).Distinct().Order();
        Assert.Equal(names, CaptureContract.Enemies.Select(e => e.Normal).OfType<string>().Distinct().Order());
        var rewards = CaptureContract.Enemies.Where(e => e.Bounty != null).ToDictionary(e => e.Key, e => e.Bounty);
        Assert.Equal(root.GetProperty("bountyMotion").EnumerateObject().Select(x => x.Name).Order(), rewards.Values.Distinct().Order());
        foreach (var entry in bounty.RootElement.GetProperty("entries").EnumerateArray())
            Assert.Equal(entry.GetProperty("title").GetString(), rewards[Path.GetFileNameWithoutExtension(entry.GetProperty("icon").GetString()!)]);
    }

    private static async Task<Envelope> Decode(GameDecoder decoder, int sequence, params (byte Type, string Id)[] preview)
    {
        var fixture = new GameFixture();
        fixture.Scene(3, initial: sequence == 1, mode: "mode_single_funny", boss: "boss_2",
            training: ["FLY", "DOT", "TIMES"], preview: preview);
        var e = decoder.Decode(sequence == 1 ? 300 : 302, fixture.Bytes, sequence)!;
        var bytes = CaptureContract.Encode(new(1, sequence, sequence, e));
        foreach (var key in new[] { "mode_", "boss_", "enemy_", "FLY", "discard-example" })
            Assert.DoesNotContain(key, Encoding.ASCII.GetString(bytes));
        return await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
    }

    [Fact]
    public async Task BattleKeepsOnlyTheSameRoundsVerifiedPreview()
    {
        var decoder = new GameDecoder();
        var opening = await Decode(decoder, 1, (0, "enemy_1116_liprr"), (1, "enemy_2001_duckmi"));
        var prepared = new PassiveMatchSnapshot().Apply(opening);
        var preview = prepared.Preview!;
        Assert.Equal(["普通囚犯"], preview.Names);
        Assert.Equal(["鸭爵"], preview.Bounties);
        var empty = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Seat: 2, Round: new(3, 4), Preview: []);
        var battle = prepared.Apply(new(1, 2, 2, empty));
        Assert.Same(preview, battle.Preview);
        Assert.Same(preview, DualSourceFusion.Read(battle, 0, 0).Preview);
        Assert.False(DualSourceFusion.Read(battle, 0, 0).Merge(null)!.IsPreparation);
        Assert.Same(preview, battle.Apply(new(1, 3, 3, empty with { Round = new(3, 104), Preview = default })).Preview);
        var next = await Decode(decoder, 3, (0, "enemy_1007_slime"));
        var refreshed = battle.Apply(next with { Event = next.Event with { Round = new(4, 3) } });
        Assert.Equal(4, refreshed.Preview!.Round);
        Assert.Equal(["源石虫"], refreshed.Preview.Names);
        Assert.Empty(refreshed.Preview.Bounties);
        Assert.Null(refreshed.Apply(new(1, 4, 4, empty with { Round = new(4, 7) })).Preview);
        foreach (var change in new[]
        {
            empty with { Round = new(3, 8) }, empty with { Round = new(4, 4) },
            empty with { Round = new(3, 3) }, empty with { Round = new(3, 102) },
            empty with { View = ViewOwnership.Spectating }, empty with { UnknownEnemy = true },
            empty with { Kind = EventKind.Opening }, new CaptureEvent(EventKind.BattleLost)
        })
            Assert.Null(battle.Apply(new(1, 3, 3, change)).Preview);
        Assert.Null(battle.Apply(new(2, 1, 3, empty)).Preview);
    }

    [Fact]
    public async Task OpeningAndScenesOnlyCarryIndicesAndNeverPublishPartialWaves()
    {
        var decoder = new GameDecoder();
        var initial = await Decode(decoder, 1, (0, "enemy_1116_liprr"), (1, "enemy_2001_duckmi"));
        var snapshot = new PassiveMatchSnapshot().Apply(initial);
        Assert.Equal("极速模拟", snapshot.Mode);
        Assert.Equal("假想敌：铳", snapshot.OpeningEnemies!.BossName);
        Assert.Equal(["特训敌人·飞行", "特训敌人·持续", "特训敌人·频次"], snapshot.OpeningEnemies.EnemyTypes);
        var scene = await Decode(decoder, 2, (0, "enemy_1116_liprr"), (1, "enemy_2001_duckmi_2"));
        Assert.Equal((1, 3, 4, 5), ((int)scene.Event.Preview[1].Type, (int)scene.Event.Preview[1].ActionIndex,
            (int)scene.Event.Preview[1].Count, (int)scene.Event.Preview[1].Number));
        var next = snapshot.Apply(scene);
        Assert.Same(snapshot.Preview, next.Preview);
        Assert.Equal(["普通囚犯"], next.Preview!.Names);
        Assert.Equal(["鸭爵"], next.Preview.Bounties);
        Assert.True(next.Preview.HasCompleteList);
        var mixed = await Decode(decoder, 3, (0, "enemy_1355_mrfly_2"), (1, "enemy_1355_mrfly_2"), (0, "enemy_9017_achunt"));
        next = next.Apply(mixed);
        Assert.Equal(["护障·P"], next.Preview!.Names);
        Assert.Equal(["无人机护障·P"], next.Preview.Bounties);
        Assert.Equal(["假想敌：铳"], next.Preview.Leaders);
        var unknown = await Decode(decoder, 4, (0, "enemy_1116_liprr"), (1, "enemy_not_listed"));
        Assert.True(unknown.Event.UnknownEnemy);
        Assert.Single(unknown.Event.Preview);
        next = next.Apply(unknown);
        Assert.Null(next.Preview);
        Assert.Equal(12, next.Economy.Value!.Money);
        Assert.Equal("极速模拟", next.Mode);
        Assert.Null(snapshot.Apply(new(1, 2, 2, new(EventKind.Preparation, View: ViewOwnership.Own, Round: new(4, null)))).Preview);
        Assert.Null(snapshot.Invalidate(false).OpeningEnemies);
        Assert.Null(snapshot.Invalidate(false).Mode);
    }

    [Fact]
    public async Task OpeningReadsBothBossesAndForwardsAllTenStageIndices()
    {
        string[] maps = ["desert_crates", "desert_cactus", "desert_steel", "desert_laser", "city",
            "desert_camo", "snow", "palace", "snow_ice", "palace_arrows"];
        using var catalog = Data("garrison_maps");
        Assert.Equal(catalog.RootElement.GetProperty("maps").EnumerateArray().Select(m => m.GetProperty("id").GetString()).Order(), maps.Order());
        Assert.Equal(10, CaptureContract.Stages.Length);
        for (int i = 0; i < maps.Length; i++)
        {
            var fixture = new GameFixture();
            fixture.Scene(3, initial: true, mode: "mode_single_funny", stage: $"act3autochess_m{(i < 6 ? i + 1 : i + 3):00}",
                boss: "boss_2", hiddenBoss: "boss_17", training: ["DOT", "FLY", "TIMES"], preview: [(0, "enemy_1116_liprr")]);
            var e = new GameDecoder().Decode(300, fixture.Bytes, 0)!;
            var bytes = CaptureContract.Encode(new(1, 1, 10, e));
            Assert.DoesNotContain("act3autochess", Encoding.ASCII.GetString(bytes));
            Assert.DoesNotContain("boss_17", Encoding.ASCII.GetString(bytes));
            var frame = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
            var snapshot = new PassiveMatchSnapshot().Apply(frame);
            Assert.Equal(maps[i], snapshot.MapId);
            Assert.Equal("假想敌：铳", snapshot.OpeningEnemies!.BossName);
            Assert.Equal("矩兽", snapshot.OpeningEnemies.HiddenBossName);
            Assert.Equal("极速模拟", snapshot.Mode);
            Assert.Equal($"Opening mode=极速模拟 map={maps[i]} boss=假想敌：铳 hiddenBoss=矩兽 trainingCount=3 bansCount=1 previewCount=1",
                PassiveCaptureCoordinator.OpeningSummary(frame.Event));
            Assert.Null(snapshot.Invalidate(false).MapId);
        }
    }

    [Fact]
    public async Task OpeningRetainsKnownPartsWithoutExposingUnknownKeys()
    {
        var fixture = new GameFixture();
        fixture.Scene(3, initial: true, stage: "not-listed", boss: "unknown", hiddenBoss: "boss_1", training: ["DOT", "unknown", "FLY"]);
        var e = new GameDecoder().Decode(300, fixture.Bytes, 0)!;
        var frame = await CaptureContract.ReadAsync(new MemoryStream(CaptureContract.Encode(new(1, 1, 1, e))), default);
        Assert.Equal("Opening mode=- map=- boss=- hiddenBoss=假想敌：胄 trainingCount=2 bansCount=1 previewCount=0",
            PassiveCaptureCoordinator.OpeningSummary(frame.Event));
        var training = PassiveEnemyCatalog.Opening(frame.Event)!;
        Assert.Empty(training.BossName);
        Assert.Equal(["特训敌人·持续", "特训敌人·飞行"], training.EnemyTypes);
        var boss = PassiveEnemyCatalog.Opening(e with { Boss = 1, Training = default, HiddenBoss = byte.MaxValue })!;
        Assert.Equal("假想敌：胄", training.FillMissing(boss).HiddenBossName);
        Assert.Equal("假想敌：胄", boss.FillMissing(training).HiddenBossName);
        Assert.Empty(boss.EnemyTypes);
        Assert.Equal("假想敌：铳", training.FillMissing(boss).BossName);
        Assert.Equal(training.EnemyTypes, boss.FillMissing(training).EnemyTypes);
    }

    [Fact]
    public async Task SharedIdsUseTheSeasonalRosterWhenOnlyOneTypeIsPresent()
    {
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(
            Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        Assert.NotNull(routes);
        var frame = await Decode(new GameDecoder(), 1, (1, "enemy_1007_slime"));
        var e = frame.Event with { Round = new(1, 3), Pieces = default, Economy = null,
            Mode = (byte)Array.FindIndex(CaptureContract.Modes, m => m.Key == "mode_training_2") };
        var snapshot = new PassiveMatchSnapshot().Apply(frame with { Event = e }, routes);
        Assert.Equal(["源石虫"], snapshot.Preview!.Names);
        Assert.Empty(snapshot.Preview.Bounties);
        e = e with { Preview = [new(0, (ushort)Array.FindIndex(CaptureContract.Enemies,
            x => x.Key == "enemy_1355_mrfly_2"), 0, 1, 1)] };
        snapshot = new PassiveMatchSnapshot().Apply(frame with { Event = e }, routes);
        Assert.Equal(["无人机护障·P"], snapshot.Preview!.Bounties);
        Assert.True(snapshot.Preview.HasCompleteList);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    public async Task UnknownOpeningDoesNotReplaceVisualDataAndInvalidPipeIndicesAreRejected(string hidden)
    {
        var fixture = new GameFixture();
        fixture.Scene(3, initial: true, mode: "not-listed", boss: "boss_2", hiddenBoss: hidden, training: ["DOT", "FLY", "unknown"]);
        var e = new GameDecoder().Decode(300, fixture.Bytes, 1)!;
        var frame = await CaptureContract.ReadAsync(new MemoryStream(CaptureContract.Encode(new(1, 1, 1, e))), default);
        Assert.Equal(byte.MaxValue, frame.Event.HiddenBoss);
        Assert.Empty(PassiveEnemyCatalog.Opening(frame.Event)!.HiddenBossName);
        Assert.Contains("hiddenBoss=- ", PassiveCaptureCoordinator.OpeningSummary(frame.Event));
        Assert.Null(PassiveEnemyCatalog.Mode(e));
        var partial = PassiveEnemyCatalog.Opening(e)!;
        Assert.Equal("假想敌：铳", partial.BossName);
        Assert.Equal(["特训敌人·持续", "特训敌人·飞行"], partial.EnemyTypes);
        Assert.Null(PassiveEnemyCatalog.Opening(e with { Boss = byte.MaxValue, Training = default }));
        foreach (var invalid in new[] { e with { Stage = 240 }, e with { Boss = 250 }, e with { HiddenBoss = 250 },
            e with { Mode = 240 }, e with { Training = [1, 2, 99] },
            e with { Training = [1, 1, 2] }, e with { Preview = [new(1, ushort.MaxValue, 0, 0, 0)] } })
        {
            var bytes = CaptureContract.Encode(new(1, 1, 1, invalid));
            await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(bytes), default).AsTask());
        }
        var many = await Decode(new GameDecoder(), 1, Enumerable.Repeat(((byte)0, "enemy_1116_liprr"), 256).ToArray());
        Assert.True(many.Event.UnknownEnemy);
        Assert.Null(new PassiveMatchSnapshot().Apply(many).Preview);
    }
}
