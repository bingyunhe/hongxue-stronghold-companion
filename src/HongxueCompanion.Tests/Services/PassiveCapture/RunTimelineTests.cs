using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using HongxueCompanion.CaptureHelper;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public sealed class RunTimelineTests
{
    [Theory]
    [InlineData(26, 0)]
    [InlineData(20, -6)]
    public void OpeningPlaceholderIsNotHealing(int finalHp, int expectedDelta)
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        var state = new PassiveMatchSnapshot();
        int seq = 0;
        RunTimeline? Step(CaptureEvent e)
        {
            var frame = new Envelope(1, ++seq, 1000 * seq, e);
            state = state.Apply(frame);
            return recorder.Observe(frame, state, DateTimeOffset.Now);
        }
        var open = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1,
            Round: new(1, 1), Hp: 0, Pieces: []);
        Step(open);
        Step(open with { Kind = EventKind.Scene, Round = new(1, 3), Hp = 26 });
        Step(open with { Kind = EventKind.Scene, Round = new(1, 4), Hp = 26 });
        var run = Step(open with { Kind = EventKind.Scene, Round = new(1, 7), Hp = (short)finalHp })!;
        var first = Assert.Single(run.Rounds);
        Assert.Equal(26, first.StartHp);
        Assert.Equal(expectedDelta, first.HpDelta);
        Assert.Equal(-expectedDelta, first.Damage);
        Assert.Null(new RunRound { Round = 1, StartHp = 0, Hp = 26 }.HpDelta);
        Assert.Equal(-6, new RunRound { Round = 1, StartHp = 0, Hp = 20, HpCost = 6 }.HpDelta);
        Assert.Equal(2, new RunRound { Round = 2, StartHp = 20, Hp = 22 }.HpDelta);
    }

    [Fact]
    public void LockedWaveRecordsLateBountyOnceWithoutReplayingTheBoardOrPurchases()
    {
        var effect = new MatchEffect(0, 123);
        var bounty = RunEffect.FromBounty("逐腐兽", "添加1只逐腐兽", 1);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect> { [CaptureContract.EffectKeys[0]] = bounty });
        var recorder = new PassiveRunTimelineRecorder(catalog);
        var state = new PassiveMatchSnapshot();
        var now = DateTimeOffset.UtcNow;
        void Step(CaptureEvent e)
        {
            var frame = new Envelope(1, state.BattleSequence + 1, 1, e);
            state = state.Apply(frame, catalog: catalog);
            recorder.Observe(frame, state, now);
        }
        var open = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Round: new(1, 3),
            Preview: [new(0, 2, 0, 7, 1)], Pieces: [new(38, 0x30004)], Equips: [new(313, 0)],
            Economy: new(25, 3, 1, 6, []), Hp: 26);
        Step(open);
        Step(open with { Kind = EventKind.Purchase, Economy = open.Economy! with { Money = 22 } });
        var combat = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Round: new(1, 4), Preview: [], Effects: []);
        Step(combat);
        var locked = Assert.Single(recorder.Draft(now)!.Rounds);
        Assert.True(locked.Locked);
        Assert.Empty(locked.Effects);
        Assert.Single(locked.Enemies);
        var unit = Assert.Single(locked.Units);
        var action = Assert.Single(locked.Actions);
        var gear = locked.GearChanges.ToArray();
        var late = combat with { Effects = [effect], Pieces = [], Equips = [], Economy = open.Economy, Hp = 24 };
        Step(late);
        Assert.True(recorder.Checkpoint);
        Assert.Equal(24, locked.Hp);
        Assert.Equal(bounty, Assert.Single(locked.Effects));
        Assert.Contains(new RunEnemy("逐腐兽", "悬赏", 1), locked.Enemies);
        var enemies = locked.Enemies;
        Step(late);
        Assert.False(recorder.Checkpoint);
        Assert.Same(enemies, locked.Enemies);
        Assert.Same(unit, Assert.Single(locked.Units));
        Assert.Equal(action, Assert.Single(locked.Actions));
        Assert.Equal(gear, locked.GearChanges);
        Assert.Equal((ushort)313, Assert.Single(locked.Stored!));
        Assert.Equal(22, locked.Balance);
        Step(open with { Kind = EventKind.Scene, Round = new(2, 3), Preview = [new(0, 2, 0, 7, 2)], Effects = [effect] });
        var draft = recorder.Draft(now)!;
        Assert.Equal(effect, Assert.Single(draft.Effects));
        Assert.Equal(bounty, Assert.Single(draft.Rounds[0].Effects));
        Assert.Empty(draft.Rounds[1].Effects);
        Assert.DoesNotContain(draft.Rounds[1].Enemies, e => e.Kind == "悬赏");
        Assert.Equal(1, state.EffectStartRounds[effect]);
        Assert.Empty(state.Preview!.Bounties);
    }

    [Fact]
    public void LockedWaveCheckpointsIndependentEffectAndPreviewChanges()
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        var state = new PassiveMatchSnapshot();
        var now = DateTimeOffset.UtcNow;
        void Step(CaptureEvent e)
        {
            var frame = new Envelope(1, state.BattleSequence + 1, 1, e);
            state = state.Apply(frame);
            recorder.Observe(frame, state, now);
        }
        var open = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Round: new(1, 104));
        Step(open);
        var combat = open with { Kind = EventKind.Scene, Effects = [new(1, 42)] };
        Step(combat);
        Assert.True(recorder.Checkpoint);
        var id = checked((ushort)Array.FindIndex(CaptureContract.Enemies, e => e.Key == "enemy_2001_duckmi"));
        var preview = combat with { Preview = [new(1, id, 0, 2, 1)] };
        Step(preview);
        Assert.True(recorder.Checkpoint);
        Step(preview);
        Assert.False(recorder.Checkpoint);
        var row = Assert.Single(recorder.Draft(now)!.Rounds);
        Assert.Single(row.Effects);
        Assert.Equal(new RunEnemy("鸭爵", "悬赏", 2), Assert.Single(row.Enemies));
    }

    [Fact]
    public void EquipmentHealthAndShopSurviveDraftAndLateSettlement()
    {
        var path = Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"));
        var store = new LocalRunTimelineStore(path);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        var recorder = new PassiveRunTimelineRecorder(catalog);
        var state = new PassiveMatchSnapshot();
        var now = DateTimeOffset.Now;
        int seq = 0;
        var shop = new EconomyState(25, 3, 1, 6, [new(0, 1, 12, false)]);
        var frame = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 2, Round: new(1, 3),
            Pieces: [new(38, 0x30004)], Economy: shop, Hp: 26, Bans: [0, 1], Diy: [new(0, 9)], Equips: []);
        RunTimeline? Step(CaptureEvent e)
        {
            var envelope = new Envelope(1, ++seq, seq * 1000, e);
            state = state.Apply(envelope);
            return recorder.Observe(envelope, state, now);
        }
        Step(frame);
        frame = frame with { Kind = EventKind.Preparation, Bans = default, Diy = default, Round = new(1, null),
            Equips = [new(313, 0), new(313, -1)], Economy = shop = shop with { FreeRefresh = 0 } };
        Step(frame);
        Step(frame);
        frame = frame with { Equips = [new(352, 0)], Economy = shop = shop with { Money = 24, Slots = [new(0, 1, 48, false)] } };
        Step(frame);
        frame = frame with { Pieces = [new(38, 0x30004, [352])], Equips = [], Economy = shop with { Level = 4, Money = 18 } };
        Step(frame);
        Step(frame with { Kind = EventKind.Scene, Round = new(1, 4) });
        store.SaveDraft(recorder.Draft(now)!);
        var draft = store.ReadDraft()!;
        recorder = new(catalog);
        recorder.Restore(draft, state.MatchGeneration);
        frame = frame with { Kind = EventKind.Scene, Round = new(2, 3), Hp = 20, HpCost = 6, Escaped = [new(2, 2)] };
        Step(frame);
        Step(frame);
        frame = frame with { Kind = EventKind.Preparation, Round = new(2, null), HpCost = null, Escaped = [],
            Pieces = [new(38, -1)], Equips = [new(352, 0)] };
        Step(frame);
        Step(frame with { Equips = [] });
        Step(frame with { Kind = EventKind.Scene, Round = new(2, 4), Equips = [new(321, 0)] });
        var result = Step(frame with { Kind = EventKind.Scene, Round = new(2, 7), Hp = 17, HpCost = 3 })!;
        store.Save(result);
        var run = Assert.Single(store.Read());
        Assert.Equal(["炎", "萨尔贡"], Assert.IsType<string[]>(run.Bans));
        Assert.Equal(["令"], Assert.IsType<string[]>(run.Diy));
        Assert.Equal(17, run.FinalHp);
        Assert.Equal(9, run.TotalDamage);
        Assert.Equal(4, run.FinalLevel);
        Assert.Equal(1, run.PeakRound);
        var first = run.Rounds[0];
        Assert.Equal(18, first.Balance);
        Assert.True(first.Upgraded);
        Assert.Equal(1, first.FreeRefreshes);
        Assert.Equal(1, first.PaidRefreshes);
        Assert.Equal(-6, first.HpDelta);
        Assert.Equal(20, first.Hp);
        Assert.Equal(new RunEnemy("猎狗pro", "漏怪", 2), Assert.Single(first.Escaped));
        Assert.Equal(2, first.GearChanges.Count(g => g.Kind == "获得" && g.EquipId == 313));
        Assert.Contains(new RunEquipmentChange("合成精锐", 352), first.GearChanges);
        Assert.DoesNotContain(first.GearChanges, g => g.Kind == "消耗" && g.EquipId == 313);
        Assert.Contains(new RunEquipmentChange("穿戴", 352, "风絮"), first.GearChanges);
        Assert.Equal(352, Assert.Single(Assert.Single(first.Units).Equipment));
        var second = run.Rounds[1];
        Assert.False(second.Upgraded);
        Assert.Equal(-3, second.HpDelta);
        Assert.Empty(second.Escaped);
        Assert.Contains(new RunEquipmentChange("拆下", 352, "风絮"), second.GearChanges);
        Assert.Contains(new RunEquipmentChange("消耗", 352), second.GearChanges);
        Assert.Equal(321, Assert.Single(second.Stored!));
    }

    [Fact]
    public void MixedFusionAndNetHealthWhenNextPreparationArrivesBeforeScene()
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        var state = new PassiveMatchSnapshot();
        int seq = 0;
        RunTimeline? Step(CaptureEvent e)
        {
            var frame = new Envelope(1, ++seq, 1000 * seq, e);
            state = state.Apply(frame);
            return recorder.Observe(frame, state, DateTimeOffset.Now);
        }
        var open = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1,
            Round: new(1, 3), Hp: 26, Pieces: [], Equips: [new(400, 0), new(401, -1)]);
        Step(open);
        var locked = open with { Kind = EventKind.Scene, Round = new(1, 4), Equips = [new(402, 0)] };
        Step(locked);
        Step(locked with { Kind = EventKind.Preparation, Round = new(2, null), Hp = 20 });
        Step(locked with { Round = new(2, 3), Hp = 20, HpCost = 0 });
        Step(locked with { Round = new(2, 4), Hp = 22 });
        var run = Step(locked with { Round = new(2, 7), Hp = 19, HpCost = 3 })!;
        Assert.Equal(["获得", "获得", "合成精锐"], run.Rounds[0].GearChanges.Select(g => g.Kind));
        Assert.Equal(-6, run.Rounds[0].HpDelta);
        Assert.Equal(-1, run.Rounds[1].HpDelta);
        Assert.Equal(9, run.TotalDamage);
        Assert.All(run.Rounds, row => Assert.Empty(row.Escaped));
    }

    [Fact]
    public void CombatLockPersistsOnlyKnownBoardFacings()
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        var state = new PassiveMatchSnapshot();
        var now = DateTimeOffset.Now;
        var opening = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Round: new(1, 3),
            Pieces: [new(38, 0x30003, Direction: 0), new(38, 0x30004, Direction: 1),
                new(38, 0x30005, Direction: 2), new(38, 0x30006, Direction: 3), new(38, 0x30007), new(38, -1, Direction: 1)]);
        var start = new Envelope(1, 1, 0, opening);
        state = state.Apply(start);
        recorder.Observe(start, state, now);
        var combat = new Envelope(1, 2, 1, new(EventKind.Scene, View: ViewOwnership.Own, Seat: 1, Round: new(1, 4)));
        recorder.Observe(combat, state.Apply(combat), now);
        var round = Assert.Single(recorder.Draft(now)!.Rounds);
        var copy = JsonSerializer.Deserialize<RunRound>(JsonSerializer.Serialize(round))!;
        Assert.Equal<Facing?>([Facing.Up, Facing.Right, Facing.Down, Facing.Left, null, null],
            copy.Units.Select(unit => unit.Facing));
        Assert.Equal(-1, copy.Units[^1].Row);
    }

    [Fact]
    public void LegacyArchiveAndDraftWithoutNewFieldsStillLoad()
    {
        var dir = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var store = new LocalRunTimelineStore(dir.FullName);
        const string rounds = """[{"Round":1,"Locked":true,"Units":[{"Name":"风絮","Elite":false,"Col":3,"Row":1}]}]""";
        File.WriteAllText(Path.Combine(dir.FullName, "run-timelines.json"),
            $$"""[{"Boss":"","HiddenBoss":"","Mode":"极速模拟","Rounds":{{rounds}}}]""");
        var old = Assert.Single(store.Read());
        Assert.Null(old.FinalHp);
        Assert.Null(old.Bans);
        Assert.Empty(old.Rounds[0].Units[0].Equipment);
        Assert.Null(old.Rounds[0].Units[0].Facing);
        var time = DateTimeOffset.Now.ToString("O");
        File.WriteAllText(Path.Combine(dir.FullName, "run-timeline-draft.json"),
            $$"""{"Start":"{{time}}","UpdatedAt":"{{time}}","Mode":"极速模拟","Boss":"","HiddenBoss":"","MapId":"","Training":[],"Waves":[],"Effects":[],"Bans":[],"Diy":[],"Rounds":{{rounds}}}""");
        var draft = store.ReadDraft()!;
        Assert.True(draft.Valid());
        Assert.Null(draft.PlannedRounds);
        Assert.Empty(Assert.Single(draft.Rounds).GearChanges);
        var service = new SklandHistoryService([], [], [], new([], [], new Dictionary<string, string>()), new Dictionary<string, string>());
        var result = SklandHistoryServiceTests.Row("finished", "SINGLE") with
        {
            StartTime = draft.Start, EndTime = draft.Start.AddHours(4), Difficulty = "FAST",
            Operators = [new("风絮", false, "", "")]
        };
        var promoted = store.PromoteMatchingDraft([result], service)!;
        Assert.Equal(result.EndTime, promoted.End);
        Assert.Null(store.ReadDraft());
        Assert.Equal(2, store.Read().Length);
        Assert.Null(store.PromoteMatchingDraft([result], service));
        store.Save(draft.Complete(draft.UpdatedAt)!);
        Assert.Equal(promoted.Id, Assert.Single(store.Read(), r => r.Start == draft.Start).Id);
    }

    [Fact]
    public void SoloDraftRequiresMatchingStartModeBossSquadAndPlausibleEnd()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var now = DateTimeOffset.Now;
        var draft = new RunTimelineDraft(now.AddHours(-1), now, "规程等级3", "", "假想敌：茧", "", [], ["yanShip"],
            byte.MaxValue, [new(0, 9)], [], [new() { Round = 1, Locked = true, Units = [new("余", true, 1, 1)] },
                new() { Round = 2 }], []);
        store.SaveDraft(draft);
        var service = new SklandHistoryService([], [], [], new([], [], new Dictionary<string, string>()), new Dictionary<string, string>());
        var result = SklandHistoryServiceTests.Row("finished", "SINGLE") with
        {
            StartTime = draft.Start.AddMinutes(3), EndTime = now.AddHours(5), Difficulty = "FUNNY",
            Operators = [new("余", true, "", "")], Bosses = [new("boss_12", true)]
        };
        foreach (var other in new[] { result with { StartTime = null }, result with { StartTime = draft.Start.AddSeconds(-181) },
            result with { EndTime = now.AddSeconds(-181) }, result with { ModeType = "MULTI" },
            result with { Difficulty = "ABYSS" }, result with { Bosses = [new("boss_11", true)] },
            result with { Operators = [new("角峰", true, "", "")] } })
            Assert.Null(store.PromoteMatchingDraft([other], service));
        Assert.Equal(draft.Start, store.ReadDraft()!.Start);
        Assert.Empty(store.Read());
        var run = store.PromoteMatchingDraft([result], service)!;
        Assert.Equal(result.EndTime, run.End);
        Assert.False(run.EndEstimated);
        Assert.Equal(["炎"], run.Bans!);
        Assert.Equal(["令"], run.Diy!);
        Assert.Equal([true, false], run.Rounds.Select(r => r.Locked));
        Assert.Equal("finished", LocalRunTimelineStore.Associate(store.Read(), [result], service).Single().Key);
        Assert.False(store.HasLocalDraft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpiredSoloDraftArchivesLockedRoundsBeforeDeletion(bool locked)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var updated = DateTimeOffset.Now.AddDays(-8);
        var draft = new RunTimelineDraft(updated.AddMinutes(-15), updated, "规程等级3", "", "", "", [], [], byte.MaxValue,
            [], [], [new() { Round = 1, Locked = locked, Units = [new("余", true, 1, 1)] }], []);
        store.SaveDraft(draft);
        Assert.Null(store.ReadDraft());
        Assert.False(store.HasLocalDraft);
        if (!locked) { Assert.Empty(store.Read()); return; }
        var run = Assert.Single(store.Read());
        Assert.Equal(updated, run.End);
        Assert.True(run.EndEstimated);
        var service = new SklandHistoryService([], [], [], new([], [], new Dictionary<string, string>()), new Dictionary<string, string>());
        var result = SklandHistoryServiceTests.Row("finished", "SINGLE") with
        {
            StartTime = draft.Start, EndTime = updated.AddHours(6), Difficulty = "FUNNY", Operators = [new("余", true, "", "")]
        };
        Assert.Equal("finished", LocalRunTimelineStore.Associate([run], [result], service).Single().Key);
    }

    [Fact]
    public void DraftValidatesPlannedRoundsAndPreservesEnemyKindsAndBatchTotals()
    {
        var now = DateTimeOffset.Now;
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var plan = new PlannedRoundDraft(14, [new("源石虫", "常规", 300), new("假想敌：茧", "领袖", 1), new("鸭爵", "悬赏", 1)]);
        var draft = new RunTimelineDraft(now, now, "规程等级17", "", "", "", [], [], byte.MaxValue,
            [], [], [], [], [plan]);
        store.SaveDraft(draft);
        var restored = store.ReadDraft()!;
        Assert.Empty(restored.Rounds);
        var row = Assert.Single(restored.PlannedRounds!);
        Assert.Equal(plan.Round, row.Round);
        Assert.Equal(plan.Enemies, row.Enemies);
        foreach (var invalid in new PlannedRoundDraft[][]
        {
            [null!], [plan, plan], [plan with { Round = 0 }], [plan with { Round = 16 }],
            [new(2, null!)], [new(2, [])], [new(2, [null!])], [new(2, [new(" ", "常规", 1)])],
            [new(2, [new("源石虫", "未知", 1)])], [new(2, [new("源石虫", "常规", 0)])],
            [new(2, [new("源石虫", "常规", int.MaxValue)])]
        })
            Assert.False((draft with { PlannedRounds = invalid }).Valid());
    }

    [Fact]
    public void DraftLifetimeUsesLastUpdateAndOnlyRecognizedSoloModesGetSevenDays()
    {
        var updated = DateTimeOffset.Now;
        void Check(string mode, TimeSpan lifetime)
        {
            var draft = new RunTimelineDraft(updated.AddHours(-1), updated, mode, "", "", "", [], [], byte.MaxValue,
                [], [], [], []);
            var deadline = updated + lifetime;
            Assert.False(draft.Expired(deadline.AddTicks(-1)), mode);
            Assert.False(draft.Expired(deadline), mode);
            Assert.True(draft.Expired(deadline.AddTicks(1)), mode);
        }

        for (int level = 1; level <= 20; level++) Check($"规程等级{level}", TimeSpan.FromDays(7));
        Check("极速模拟", TimeSpan.FromDays(7));
        Check("入门协议", TimeSpan.FromDays(7));
        foreach (var mode in new[] { "标准模拟", "险境模拟", "绝境模拟", "终极模拟", "规程等级21", "未知", "" })
            Check(mode, TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void DraftIsAtomicAndDamagedOrExpiredDataNeverTouchesHistory()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalRunTimelineStore(folder.FullName);
            var now = DateTimeOffset.Now;
            var run = new RunTimeline(Guid.NewGuid(), now.AddHours(-1), now, "标准模拟", "", "",
                [new() { Round = 1, Locked = true }]);
            store.Save(run);
            string history = Path.Combine(folder.FullName, "run-timelines.json");
            string file = Path.Combine(folder.FullName, "run-timeline-draft.json");
            var original = File.ReadAllBytes(history);
            var draft = new RunTimelineDraft(run.Start, now, run.Mode, "", "", "", [], [], byte.MaxValue,
                [], [], run.Rounds, []);
            Parallel.For(0, 8, i =>
            {
                store.SaveDraft(draft with { Effects = [new(1, i)] });
                Assert.Single(store.ReadDraft()!.Effects);
            });
            Assert.Equal(2, folder.GetFiles().Length);
            foreach (var invalid in new[] { "{", "null", "{}",
                JsonSerializer.Serialize(draft with { Diy = [new(0, byte.MaxValue)] }),
                JsonSerializer.Serialize(draft with { Rounds = [null!] }),
                JsonSerializer.Serialize(draft with { UpdatedAt = now.AddMinutes(-11) }) })
            {
                File.WriteAllText(file, invalid);
                Assert.Null(store.ReadDraft());
                Assert.False(File.Exists(file));
            }
            store.SaveDraft(draft);
            store.ClearDraft();
            Assert.False(File.Exists(file));
            Assert.Equal(original, File.ReadAllBytes(history));
            Assert.Equal(run.Id, Assert.Single(store.Read()).Id);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task OpeningKeepsFifteenForecastsAndOnlyWhitelistedOwnData()
    {
        var fixture = new GameFixture { Timeline = true };
        fixture.Scene(1, initial: true);
        var decoder = new GameDecoder();
        var bytes = CaptureContract.Encode(new(1, 1, 0, decoder.Decode(300, fixture.Bytes, 0)!));
        foreach (var key in new[] { "allybuff", "enemyeffect", "discard-example" })
            Assert.DoesNotContain(key, Encoding.ASCII.GetString(bytes));
        var opening = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
        var snapshot = new PassiveMatchSnapshot().Apply(opening);
        Assert.False(opening.Event.UnknownEnemy);
        Assert.Null(snapshot.Preview);
        Assert.Equal(Enumerable.Range(1, 15), snapshot.Waves.Select(w => (int)w.Round));
        Assert.Equal("隐匿 元素 折射 特异 特异 特异 特异 折射 元素 隐匿 折射 隐匿 元素 特异 特异",
            string.Join(" ", snapshot.Waves.Select(w => w.Category)));
        // V3_1_1 bondInfoDict.identifier, including the ten zero-count entries in calib-2c.
        Assert.Equal("炎 萨尔贡 维多利亚 谢拉格 阿戈尔 叙拉古 卡西米尔 乌萨斯 伊比利亚 莱塔尼亚 精准 迅捷 灵巧 坚守 助力 远见 奇迹 投资人 突袭 不屈 调和 协防干员 独行 绝技 聚合 奥术",
            string.Join(" ", snapshot.Bonds.Select(b => b.Name)));
        Assert.All(snapshot.Bonds, b => Assert.Equal(2, b.Count));
        Assert.Equal(new MatchBond(14, true, 314, 2), Assert.Single(snapshot.Bonds.Where(b => b.Active)));
        Assert.Equal(339, snapshot.Effects[0].Value);
        Assert.Equal(657, snapshot.Effects[1].Value);
        Assert.Equal(byte.MaxValue, snapshot.Effects[2].Index);
        var dir = GarrisonRoundRoutesTests.DataDirectory;
        using var tactics = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "tactics.json")));
        using var bounties = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "bounties.json")));
        var entries = tactics.RootElement.EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!,
            x => new RunEffect(x.GetProperty("name").GetString()!, x.GetProperty("desc").GetString()!, false));
        foreach (var x in bounties.RootElement.GetProperty("entries").EnumerateArray())
            entries.Add(x.GetProperty("id").GetString()!, RunEffect.FromBounty(x.GetProperty("title").GetString()!,
                x.GetProperty("text").GetString()!, x.GetProperty("rounds").GetInt32()));
        Assert.Equal(entries.Keys.Order(), CaptureContract.EffectKeys.Order());
        var catalog = new RunEffectCatalog(entries);
        Assert.Equal(["自愈", "心虚设计师", "未知局内增益"], snapshot.Effects.Select(e => catalog.Resolve(e).Name));
        Assert.All(snapshot.Effects, e => Assert.DoesNotContain("_", catalog.Resolve(e).Description));
        var scene = new GameFixture();
        scene.Scene(3, preview: [(6, "enemy_1043_zomsbr"), (6, "enemy_1043_zomsbr")]);
        snapshot = snapshot.Apply(new(1, 2, 10, decoder.Decode(302, scene.Bytes, 10)!));
        Assert.Equal(15, snapshot.Waves.Length);
        Assert.Equal(8, Assert.Single(snapshot.Preview!.Counts).Value);
        Assert.Same(snapshot.Preview, snapshot.KnownRounds[3]);
    }

    [Theory]
    // Distinct deployed pieces and active IDs at the 15 combat locks. Off-board (0,0)
    // pieces are excluded. 16 counts the bench, 24 counts elites, DIY 289/295 supply 炎.
    [InlineData("168", "")]
    [InlineData("222 168 286", "")]
    [InlineData("282 168 286", "")]
    [InlineData("168 196 286 240 282 220", "14")]
    [InlineData("168 282 286 240 196 120 220", "14")]
    [InlineData("169 262 240 162 286 282 220", "13 14")]
    [InlineData("169 262 240 162 286 282 220 282", "13 14")]
    [InlineData("196 220 282 162 40 240 286", "1 13")]
    [InlineData("262 289 282 162 40 240", "1 13")]
    [InlineData("282 262 289 152 40 240", "1 11 13")]
    [InlineData("289 262 228 41 39 240 152 42", "1 13 24 25")]
    [InlineData("39 289 152 228 41 282 240 42", "1 11 13 24")]
    [InlineData("240 140 228 282 41 289 295 42", "1 11 13")]
    [InlineData("289 266 140 44 228 41 240 152", "1 11 12 13")]
    [InlineData("266 263 44 174 41 140 152 289", "1 11 12 16 21 24", "42 148 39")]
    public void ActiveIdentifiersHaveRosterEvidence(string field, string active, string bench = "")
    {
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(GarrisonRoundRoutesTests.DataDirectory, "operators.json")));
        var ids = field.Split(' ').Select(ushort.Parse).ToArray();
        var names = ids.Select(id => PassiveChessCatalog.Resolve(id)?.OperatorName).ToHashSet();
        foreach (var piece in bench.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            names.Add(PassiveChessCatalog.Resolve(ushort.Parse(piece))?.OperatorName);
        var covenants = data.RootElement.GetProperty("operators").EnumerateArray().Where(op => names.Contains(op.GetProperty("name").GetString()))
            .SelectMany(op => op.GetProperty("coreCovenants").EnumerateArray().Concat(op.GetProperty("additionalCovenants").EnumerateArray()))
            .Select(c => c.GetString()).ToHashSet();
        if (ids.Count(id => id % 2 == 1 && id < 288) >= 2) covenants.Add("绝技");
        foreach (var key in active.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            Assert.Contains(new MatchBond(byte.Parse(key), true, 0, 0).Name, covenants);
    }

    [Fact]
    public void IncrementalBondsReplaceOnlyMovedEntriesAndNeverLeakToSpectating()
    {
        var snapshot = new PassiveMatchSnapshot().Apply(new(1, 1, 0,
            new(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Round: new(1, 3),
                MatchBonds: [new(14, true, 6, 2), new(20, false, 2, 1)], Effects: [new(1, 10)])));
        snapshot = snapshot.Apply(new(1, 2, 1, new(EventKind.Movement, View: ViewOwnership.Own,
            Seat: 1, MatchBonds: [new(14, false, 8, 1)])));
        Assert.Equal([8, 2], snapshot.Bonds.Select(b => (int)b.Layers));
        snapshot = snapshot.Apply(new(1, 3, 2, new(EventKind.View, View: ViewOwnership.Spectating)));
        Assert.Empty(snapshot.Bonds);
        Assert.Empty(snapshot.Effects);
    }

    [Fact]
    public async Task InvalidIndicesDoNotCrossThePipe()
    {
        var e = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Round: new(1, 1));
        foreach (var invalid in new[] { e with { MatchBonds = [new(0, true, 3, 1)] },
            e with { Waves = [new(1, 1), new(1, 2)] }, e with { Effects = [new(240, 1)] },
            e with { View = ViewOwnership.Spectating, Effects = [new(1, 1)] } })
        {
            var bytes = CaptureContract.Encode(new(1, 1, 1, invalid));
            await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(bytes), default).AsTask());
        }
    }

    [Fact]
    public void ShopChangesAndRepeatedFramesCountOnceAndCombatDoesNotCount()
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        PassiveMatchSnapshot state = new();
        int seq = 0;
        RunTimeline? Step(EventKind kind, byte? phase, EconomyState economy)
        {
            var e = new CaptureEvent(kind, View: ViewOwnership.Own, Seat: 1, Round: new(1, phase), Economy: economy, Pieces: []);
            var frame = new Envelope(1, ++seq, seq * 2500, e);
            state = state.Apply(frame);
            return recorder.Observe(frame, state, DateTimeOffset.Now);
        }
        var shop = new EconomyState(10, 1, 1, 5, [new(0, 2, 12, false)]);
        Step(EventKind.Opening, 3, shop);
        Step(EventKind.Preparation, null, shop);
        shop = shop with { FreeRefresh = 0, Slots = [new(0, 2, 168, false)] };
        Step(EventKind.Preparation, null, shop);
        Step(EventKind.Preparation, null, shop with { Level = 2, Money = 5 });
        Step(EventKind.Scene, 4, shop with { Level = 2, Money = 5 });
        Step(EventKind.Movement, null, shop);
        var run = Step(EventKind.Scene, 7, shop)!;
        Assert.Equal(2, run.Operations);
        Assert.Equal(["刷新", "升级"], run.Rounds[0].Actions.Select(a => a.Kind));
        Assert.Equal(48, run.Apm);
    }

    [Fact]
    public void TradesTurnoverAndActiveTimeUseEveryStepAndLockAtCombat()
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        PassiveMatchSnapshot state = new();
        int seq = 0;
        RunTimeline? Step(int time, EventKind kind, byte round, byte? phase, byte money,
            ImmutableArray<Piece> pieces, ImmutableArray<MatchBond> bonds = default,
            ImmutableArray<MatchEffect> effects = default)
        {
            var e = new CaptureEvent(kind, View: ViewOwnership.Own, Seat: 1, Round: new(round, phase),
                Economy: new(money, 1, 0, 5, []), Pieces: pieces, Stage: 1, MatchBonds: bonds, Effects: effects);
            var frame = new Envelope(1, ++seq, time, e);
            state = state.Apply(frame);
            return recorder.Observe(frame, state, DateTimeOffset.UnixEpoch.AddMilliseconds(time));
        }
        Piece a = new(168, 0x40006), b = new(168, 0), elite = new(169, 0x40006);
        Step(0, EventKind.Opening, 1, 1, 0, []);
        Step(30000, EventKind.Scene, 1, 3, 25, []);
        Step(60000, EventKind.Purchase, 1, null, 20, [a]);
        Step(63000, EventKind.Purchase, 1, null, 15, [a, b]);
        Step(65000, EventKind.Purchase, 1, null, 10, [elite]);
        Step(67000, EventKind.Purchase, 1, null, 5, [elite, b]);
        Step(68000, EventKind.Scene, 1, 4, 5, [elite, b], [new(14, true, 6, 2)], [new(255, 1)]);
        Step(80000, EventKind.Scene, 1, 4, 5, [], []);
        Step(150000, EventKind.Scene, 2, 3, 10, [elite, b], effects: [new(255, 1)]);
        Step(170000, EventKind.Preparation, 2, null, 12, [elite]);
        Step(190000, EventKind.Movement, 2, null, 12, [new(169, 0x40007)]);
        Step(196000, EventKind.Scene, 2, 4, 12, [new(169, 0x40007)], [new(14, false, 14, 1)]);
        var run = Step(230000, EventKind.Scene, 2, 7, 12, [])!;
        Assert.Equal(2, run.Rounds.Length);
        var first = run.Rounds[0];
        var second = run.Rounds[1];
        Assert.True(first.Turnover);
        Assert.Equal(4, first.Actions.Count(a => a.Kind == "买入"));
        Assert.Single(first.Actions, a => a.Kind == "精锐合成");
        Assert.Equal(32, run.Gain);
        Assert.Equal(20, run.Spend);
        Assert.Equal(240d / 7, first.Apm);
        Assert.Equal(40, run.Apm);
        Assert.Equal(6, run.Operations);
        Assert.Equal("desert_cactus", first.MapId);
        Assert.Contains(new RunUnit("摆渡人", true, 3, 1), first.Units);
        Assert.Contains(new RunUnit("摆渡人", false, 9, -1), first.Units);
        Assert.Equal("卖出", second.Actions.Single(a => a.Money == 2).Kind);
        Assert.Equal("换位", second.Actions.Last().Kind);
        Assert.Equal(new RunBond("坚守", false, 1, 14, 8, true), Assert.Single(second.Bonds));
        Assert.Single(first.Effects);
        Assert.Empty(second.Effects);
        Assert.DoesNotContain("Image", JsonSerializer.Serialize(run));
    }

    [Theory]
    [InlineData(14)]
    [InlineData(15)]
    public void LocalArchiveMergesOnlyMatchingResultsAndShowsFinalLayers(int number)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalRunTimelineStore(folder.FullName);
            var end = DateTimeOffset.Now;
            var bond = new RunBond("炎", true, 4, 132, 6, true);
            var last = new RunRound { Locked = true, Round = number, Units = [new("余", true, 1, 2)], Bonds = [bond] };
            var run = new RunTimeline(Guid.NewGuid(), end.AddMinutes(-19), end, "险境模拟", "假想敌：茧",
                number == 15 ? "假想敌：管" : "", [last]);
            Parallel.For(0, 3, _ => store.Save(run));
            Assert.Equal(run.Id, Assert.Single(store.Read()).Id);
            Assert.Single(folder.GetFiles());
            var service = new SklandHistoryService([], [], [], new([], [], new Dictionary<string, string>()), new Dictionary<string, string>());
            var official = SklandHistoryServiceTests.Row("match", "MULTI") with
            {
                StartTime = run.Start, EndTime = run.End.AddSeconds(20), Difficulty = "NORMAL",
                Bosses = [new("boss_12", true)], Operators = [new("余", true, "", "")], Covenants = [new("yan", 190)]
            };
            Assert.StartsWith("local-", LocalRunTimelineStore.LocalRecord(run).Id);
            foreach (var other in new[] { official with { Difficulty = "HARD" }, official with { ModeType = "SINGLE" },
                official with { EndTime = end.AddHours(1) }, official with { Bosses = [new("boss_11", true)] },
                official with { Operators = [new("角峰", true, "", "")] } })
                Assert.Equal(LocalRunTimelineStore.LocalId(run), LocalRunTimelineStore.Associate([run], [other], service).Single().Key);
            Assert.Equal("match", LocalRunTimelineStore.Associate([run], [official], service).Single().Key);
            Assert.Equal(190, LocalRunTimelineStore.FinalLayer(run, last, bond, official));
            Assert.Null(LocalRunTimelineStore.FinalLayer(run, new() { Round = 13 }, bond, official));
            File.WriteAllText(folder.GetFiles().Single().FullName, "{");
            Assert.Throws<InvalidDataException>(() => store.Save(run));
            Assert.Equal("{", File.ReadAllText(folder.GetFiles().Single().FullName));
        }
        finally { folder.Delete(true); }
    }
}
