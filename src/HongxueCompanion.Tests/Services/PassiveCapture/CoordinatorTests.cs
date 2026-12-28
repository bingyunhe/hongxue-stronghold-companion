using System.Diagnostics;
using System.IO.Pipes;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class CoordinatorTests
{
    private static readonly CaptureEvent Own = new(EventKind.Scene, View: ViewOwnership.Own, Seat: 1,
        Round: new(4, 3), Economy: new(6, 2, 1, 8, [new(0, 2, 5, false)]),
        Pieces: [new(42, -2)], Pools: new(3, 2, 7));
    private static readonly CaptureEvent Room = new(EventKind.Bans, Bans: [0, 1]);
    private static readonly CaptureEvent Opening = Own with
    {
        Kind = EventKind.Opening, Round = new(1, 3), Mode = 2, Stage = 1, Boss = 10, HiddenBoss = 8,
        Training = [1, 3], Bans = [0, 1], Diy = [new(0, 9)], Waves = [new(1, 2), new(2, 4)],
        Preview = [new(1, 0, 0, 3, 1)], Effects = [new(1, 4)], MatchBonds = [new(14, true, 5, 2)]
    };

    [Theory]
    [InlineData("险境模拟", 9)]
    [InlineData("规程等级17", 44)]
    [InlineData("规程等级17", 6 * 24 * 60)]
    public async Task PlanSurvivesRestartWithoutAdvancingTheSavedRun(string mode, int minutes)
    {
        var directory = Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"));
        var store = new LocalRunTimelineStore(directory);
        await Listen(store, (capture, emit) =>
        {
            emit(Plan);
            Assert.Empty(capture.Current.PlannedRounds);
            Assert.Equal(0, capture.Current.MatchGeneration);
            Assert.Null(store.ReadDraft());
            byte modeIndex = checked((byte)Array.FindIndex(CaptureContract.Modes, m => m.Name == mode));
            emit(Opening with { Mode = modeIndex, Hp = 26, Equips = [new(313, -1)], Waves = [] });
            var before = capture.Current;
            Assert.Null(store.ReadDraft()!.PlannedRounds);
            emit(Plan);
            var after = capture.Current;
            Assert.Equal(before with { Events = before.Events + 1, BattleSequence = before.BattleSequence + 1,
                PlannedRounds = after.PlannedRounds }, after);
            Assert.Equal(15, after.PlannedRounds.Count);
            var saved = store.ReadDraft()!;
            Assert.Equal(15, saved.PlannedRounds!.Length);
            Assert.Equal(5, Assert.Single(saved.PlannedRounds[14].Enemies).Count);
            Assert.Equal(3, Assert.Single(Assert.Single(saved.Rounds).Enemies).Count);
            Assert.Empty(after.Invalidate(false).PlannedRounds);
            Assert.Empty(after.Apply(new(1, 4, 4, Opening)).PlannedRounds);
            Assert.Empty(after.Apply(new(1, 4, 4, Own with { Round = new(1, 8) })).PlannedRounds);
            emit(Own with { Round = new(1, 4) });
            emit(Own with { Round = new(2, 3) });
            emit(Plan);
            Assert.Equal([1, 2], store.ReadDraft()!.Rounds.Select(r => r.Round));
        });
        Assert.Empty(store.Read());
        var draft = store.ReadDraft()!;
        var time = DateTimeOffset.Now.AddMinutes(-minutes);
        store.SaveDraft(draft with { Start = time.AddMinutes(-1), UpdatedAt = time });
        await Listen(store, (capture, emit) =>
        {
            emit(Own with { Round = new(2, 3) });
            var restored = capture.Current;
            Assert.Equal(mode, restored.Mode);
            Assert.Equal(15, restored.PlannedRounds.Count);
            Assert.False(restored.KnownRounds.ContainsKey(15));
            var vm = new EnemyViewModel();
            vm.UpdateForecast(restored, new(new Dictionary<string, RunEffect>()));
            Assert.Equal("· 含开局计划", vm.ForecastSourceHint);
            Assert.Equal("简饲源石虫 ×3", vm.Forecast[0].Detail);
            Assert.Null(vm.Forecast[0].Planned);
            Assert.Equal(5, Assert.Single(vm.Forecast[14].Planned!.Counts).Value);
            Assert.Equal("预看", vm.Forecast[14].Action);
            emit(Own with { Round = new(2, 4) });
            emit(Own with { Round = new(2, 7) });
            Assert.Empty(capture.Current.PlannedRounds);
            emit(Plan);
            Assert.Empty(capture.Current.PlannedRounds);
        });
        var run = Assert.Single(store.Read());
        Assert.Equal([1, 2], run.Rounds.Select(r => r.Round));
        Assert.Empty(run.Rounds[1].Enemies);
        Assert.Null(store.ReadDraft());
        Assert.DoesNotContain("PlannedRounds", File.ReadAllText(Path.Combine(directory, "run-timelines.json")));
    }

    private static Task Listen(LocalRunTimelineStore store,
        Action<PassiveCaptureCoordinator, Action<CaptureEvent>> script, RunEffectCatalog? catalog = null) =>
        ListenFrames(store, (capture, send) =>
        {
            long sequence = 0;
            script(capture, e => send(new(1, ++sequence, sequence * 2000, e)));
        }, catalog);

    private static async Task ListenFrames(LocalRunTimelineStore store,
        Action<PassiveCaptureCoordinator, Action<Envelope>> script, RunEffectCatalog? catalog = null,
        Func<GameCaptureSource?>? activeSource = null, OcrScannerService? scanner = null, Func<long>? captureRevision = null)
    {
        var ready = new TaskCompletionSource<Action<Envelope>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new PassiveCaptureCoordinator(
            () => (scanner?.RunRevision ?? 1, captureRevision?.Invoke() ?? 2), (emit, token) =>
        {
            var done = new TaskCompletionSource<CaptureState>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => done.TrySetResult(CaptureState.Off));
            ready.SetResult(emit);
            return done.Task;
        }, store, activeSource: activeSource)
        {
            Timeline = new(catalog ?? new(new Dictionary<string, RunEffect>())),
            CanContinueRun = scanner == null ? null : scanner.CanContinuePassiveRun
        };
        if (scanner != null) capture.SnapshotChanged += scanner.ApplyPassiveSnapshot;
        capture.Start();
        var send = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        script(capture, send);
    }

    private static readonly CaptureEvent Plan = new(EventKind.Plan, Preview:
        [.. Enumerable.Range(1, 15).Select(r => new SpawnPreview(1, 2, 0, 5, (byte)r))]);

    [Theory]
    [InlineData(GameCaptureSource.Adb, CaptureState.Pc, true)]
    [InlineData(GameCaptureSource.Adb, CaptureState.LoopbackPc, true)]
    [InlineData(GameCaptureSource.Pc, CaptureState.Emulator, true)]
    [InlineData(GameCaptureSource.Pc, CaptureState.LoopbackEmulator, true)]
    [InlineData(GameCaptureSource.Pc, CaptureState.Pc, false)]
    [InlineData(GameCaptureSource.Adb, CaptureState.LoopbackEmulator, false)]
    [InlineData(null, CaptureState.Pc, false)]
    public async Task OnlyMatchingHelperCanRecordBusinessFrames(GameCaptureSource? source, CaptureState helper, bool conflict)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            PassiveStatus? status = null;
            capture.StatusChanged += value => status = value;
            int completed = 0;
            capture.RunCompleted += _ => completed++;
            send(new(1, 1, 1, new(EventKind.Status, helper)));
            Assert.Equal(conflict ? CaptureState.Conflict : helper, status!.State);
            send(new(1, 1, 2, Room));
            send(new(2, 1, 3, Opening));
            send(new(2, 2, 4, Own with { Round = new(1, 4) }));
            Assert.Equal(!conflict, status.Receiving);
            Assert.Equal(!conflict, DualSourceFusion.Read(capture.Current, 1, 2).Economy != null);
            Assert.Equal(!conflict, store.ReadDraft() != null);
            send(new(2, 3, 5, Own with { Round = new(1, 7) }));
            Assert.Equal(conflict ? 0 : 4, capture.Current.Events);
            Assert.Equal(conflict ? 0 : 1, completed);
        }, activeSource: source == null ? null : () => source);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchingToAdbWithdrawsPcMatchBeforeSettlement(bool statusFirst)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var source = GameCaptureSource.Pc;
        long revision = 2;
        await ListenFrames(store, (capture, send) =>
        {
            capture.RunCompleted += _ => Assert.Fail("Foreign settlement");
            send(new(1, 1, 1, new(EventKind.Status, CaptureState.Pc)));
            send(new(2, 1, 2, Opening));
            send(new(2, 2, 3, Own with { Round = new(1, 4) }));
            Assert.NotNull(DualSourceFusion.Read(capture.Current, 1, revision).Economy);
            source = GameCaptureSource.Adb;
            if (statusFirst)
            {
                send(new(1, 2, 4, new(EventKind.Status, CaptureState.Pc)));
                Assert.Null(DualSourceFusion.Read(capture.Current, 1, revision).Economy);
                Assert.Equal(DataFreshness.Stale, capture.Current.Roster.Freshness);
            }
            else revision++;
            send(new(2, 3, 5, Own with { Round = new(1, 7) }));
            send(new(3, 1, 6, Own));
            Assert.Equal(ViewOwnership.Unknown, capture.Current.ViewOwnership);
            Assert.Null(DualSourceFusion.Read(capture.Current, 1, revision).Economy);
            Assert.False(PassiveBanSync.IsCurrent(capture.Current, 1, revision));
            Assert.False(capture.Timeline!.IsAttached);
            Assert.True(Assert.Single(store.ReadDraft()!.Rounds).Locked);
            Assert.Empty(store.Read());
            send(new(1, 3, 7, new(EventKind.Status, CaptureState.Emulator)));
            send(new(4, 1, 8, Own));
            Assert.NotNull(DualSourceFusion.Read(capture.Current, 1, revision).Economy);
            Assert.True(capture.Current.Diy.IsDefault);
            Assert.False(capture.Timeline.IsAttached);
            send(new(4, 2, 9, Own with { Round = new(4, 7) }));
            Assert.Empty(store.Read());
        }, activeSource: () => source, captureRevision: () => revision);
    }

    [Theory]
    [InlineData("bans", false)]
    [InlineData("bans", true)]
    [InlineData("mode", true)]
    [InlineData("matching", false)]
    [InlineData("matching", true)]
    public async Task RoomEvidenceGatesDraftWithoutOpening(string evidence, bool movementFirst)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            send(new(1, 1, 1, Opening));
            send(new(1, 2, 2, Plan));
            send(new(1, 3, 3, Own with { Round = new(1, 4) }));
            send(new(1, 4, 4, new(EventKind.BattleLost)));
            var draft = store.ReadDraft()!;
            Assert.True(Assert.Single(draft.Rounds).Locked);
            var room = evidence switch
            {
                "bans" => Room with { Bans = [0, 2] },
                "mode" => Room with { Mode = 1 },
                _ => Room with { Bans = [1, 0] }
            };
            send(new(2, 1, 5, room));
            long sequence = 0;
            if (movementFirst)
            {
                send(new(3, ++sequence, 6, new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1)));
                Assert.Equal(evidence == "matching", capture.Timeline!.IsAttached);
            }
            send(new(3, ++sequence, 7, Own with { Round = new(2, 3) }));
            var current = capture.Current;
            Assert.Equal(2, current.Round.Value!.Round);
            Assert.Equal(Own.Economy, current.Economy.Value);
            Assert.Equal(DataFreshness.Complete, current.Bans.Freshness);
            if (evidence == "matching")
            {
                Assert.Equal(draft.Start, capture.Timeline!.Draft(DateTimeOffset.Now)!.Start);
                Assert.Equal(15, current.PlannedRounds.Count);
                Assert.Equal<DiySlot>(Opening.Diy, current.Diy);
                return;
            }
            Assert.Equal(room.Bans.Select(i => CaptureContract.Bonds[i]), current.Bans.Value);
            Assert.Equal(room.Mode, current.BanMode);
            Assert.Empty(current.PlannedRounds);
            Assert.True(current.Diy.IsDefault);
            Assert.Null(current.MapId);
            Assert.Null(store.ReadDraft());
            Assert.False(capture.Timeline!.IsAttached);
            send(new(3, ++sequence, 8, Own with { Round = new(2, 7) }));
            Assert.Empty(store.Read());
        });
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public async Task PurchaseToggleKeepsOnlyContinuousSettlement(int sequence, bool complete)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var ocr = Moq.Mock.Of<IOcrEngine>();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), []);
        var runs = new List<RunTimeline>();
        await ListenFrames(store, (capture, send) =>
        {
            capture.RunCompleted += runs.Add;
            send(new(5, 1, 1, Opening));
            send(new(5, 2, 2, Own with { Round = new(1, 4) }));
            var before = capture.Current;
            scanner.AutomaticPurchaseTracking = !scanner.AutomaticPurchaseTracking;
            Assert.True(scanner.RunRevision > before.RunRevision);
            Assert.Equal(1, scanner.CurrentEconomy?.Round);
            send(new(5, sequence, 3, Own with { Round = new(1, 7) }));
            Assert.Equal(before.MatchGeneration, capture.Current.MatchGeneration);
            Assert.Equal(complete, scanner.RunEnded);
            if (!complete) Assert.Equal(DataFreshness.Stale, capture.Current.Round.Freshness);
        }, scanner: scanner, captureRevision: () => 0);
        if (!complete)
        {
            Assert.Empty(runs);
            Assert.Empty(store.Read());
            Assert.True(Assert.Single(store.ReadDraft()!.Rounds).Locked);
            return;
        }
        Assert.True(Assert.Single(Assert.Single(runs).Rounds).Locked);
        Assert.Single(store.Read());
        Assert.Null(store.ReadDraft());
    }

    [Theory]
    [InlineData("purchase", true)]
    [InlineData("recognition", true)]
    [InlineData("capture", false)]
    [InlineData("reset", false)]
    [InlineData("regulation", false)]
    public async Task OnlyOptionChangesPreserveRoomSequence(string reason, bool continuous)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var ocr = Moq.Mock.Of<IOcrEngine>();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), []);
        long revision = 0;
        await ListenFrames(store, (capture, send) =>
        {
            send(new(7, 1, 1, Room));
            switch (reason)
            {
                case "capture": revision++; break;
                case "reset": scanner.ResetEconomy(); break;
                case "regulation": scanner.ResetRegulationLevel(); break;
                case "recognition": scanner.AutoRecognitionEnabled = false; break;
            }
            scanner.AutomaticPurchaseTracking = !scanner.AutomaticPurchaseTracking;
            send(new(7, 2, 2, Room with { Bans = [2] }));
            Assert.Equal(scanner.RunRevision, capture.Current.RunRevision);
            Assert.Equal(revision, capture.Current.CaptureRevision);
            Assert.Equal(continuous, PassiveBanSync.IsCurrent(capture.Current, scanner.RunRevision, revision));
            if (continuous) Assert.Equal("victoriaShip", Assert.Single(capture.Current.Bans.Value));
        }, scanner: scanner, captureRevision: () => revision);
    }

    [Theory]
    [InlineData(306, false)]
    [InlineData(354, false)]
    [InlineData(306, true)]
    public async Task ShopBountyImmediatelyUpdatesCurrentWaveAndTimeline(int kind, bool restart)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        const string id = "enemyeffect_13_5";
        var bounty = App.Views.CodexBounty.Load().Single(b => b.Id == id);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>
        {
            [id] = RunEffect.FromBounty(bounty.Title, bounty.Text, bounty.Rounds)
        });
        var instance = new MatchEffect(checked((byte)Array.IndexOf(CaptureContract.EffectKeys, id)), 123);
        var choice = Own with { Kind = (EventKind)kind, Round = new(3, null), Effects = [instance] };
        void Start(Action<CaptureEvent> emit)
        {
            emit(Opening);
            emit(Plan);
            emit(Own with { Round = new(3, 3), Preview = [new(1, 2, 0, 7, 3)], Effects = [] });
        }
        if (restart) await Listen(store, (_, emit) => Start(emit), catalog);
        await Listen(store, (capture, emit) =>
        {
            if (!restart) Start(emit);
            var before = capture.Current;
            emit(choice);
            var current = capture.Current;
            var preview = current.Preview!;
            Assert.Equal(3, current.EffectStartRounds[instance]);
            Assert.Equal("逐腐兽", Assert.Single(preview.Bounties));
            Assert.Equal(1, preview.Counts["逐腐兽"]);
            Assert.Equal(7, preview.Counts["猎狗pro"]);
            Assert.Same(preview, current.KnownRounds[3]);
            Assert.Same(preview, DualSourceFusion.Read(current, 1, 2).Preview);
            if (!restart)
            {
                Assert.Empty(before.Preview!.Bounties);
                Assert.Same(before.PlannedRounds, current.PlannedRounds);
            }
            Assert.All(current.PlannedRounds.Values, wave => Assert.Empty(wave.Bounties));
            var vm = new EnemyViewModel();
            vm.UpdateForecast(current, catalog);
            Assert.True(vm.Forecast[2].Current);
            Assert.Contains(new ForecastEnemy("逐腐兽", 1, false, true), vm.Forecast[2].Enemies);
            Assert.DoesNotContain(vm.Forecast[3].Enemies, enemy => enemy.Bounty);
            var saved = store.ReadDraft()!.Rounds[2];
            Assert.False(saved.Locked);
            Assert.Contains(new RunEnemy("逐腐兽", "悬赏", 1), saved.Enemies);
            emit(choice);
            Assert.Same(preview, capture.Current.Preview);
            Assert.Same(current.KnownRounds, capture.Current.KnownRounds);
            emit(Own with { Round = new(3, 4), Effects = [instance] });
            emit(Own with { Round = new(4, 3), Preview = [new(1, 2, 0, 4, 4)], Effects = [instance] });
            var fourth = capture.Current.Preview!;
            Assert.Equal("逐腐兽", Assert.Single(fourth.Bounties));
            Assert.Equal(1, fourth.Counts["逐腐兽"]);
            Assert.Same(fourth, capture.Current.KnownRounds[4]);
            Assert.Same(fourth, DualSourceFusion.Read(capture.Current, 1, 2).Preview);
            vm.UpdateForecast(capture.Current, catalog);
            Assert.Contains(new ForecastEnemy("逐腐兽", 1, false, true), vm.Forecast[3].Enemies);
            Assert.Contains(new RunEnemy("逐腐兽", "悬赏", 1), capture.Timeline!.Draft(DateTimeOffset.Now)!.Rounds[3].Enemies);
            emit(choice with { Round = new(4, null) });
            Assert.Same(fourth, capture.Current.Preview);
            Assert.Equal(4, capture.Current.KnownRounds[4].Counts["猎狗pro"]);
            Assert.Same(preview, capture.Current.KnownRounds[3]);
            emit(Own with { Round = new(4, 4), Effects = [instance] });
            emit(Own with { Round = new(5, 3), Preview = [new(1, 2, 0, 4, 5)], Effects = [instance] });
            Assert.Empty(capture.Current.Preview!.Bounties);
            Assert.Empty(capture.Current.KnownRounds[5].Bounties);
            Assert.Equal(3, capture.Current.EffectStartRounds[instance]);
            Assert.Same(current.PlannedRounds, capture.Current.PlannedRounds);
            vm.UpdateForecast(capture.Current, catalog);
            Assert.DoesNotContain(vm.Forecast[4].Enemies, enemy => enemy.Bounty);
            emit(Own with { Round = new(5, 7) });
            var rows = Assert.Single(store.Read()).Rounds;
            foreach (var row in rows[2..4])
            {
                Assert.True(row.Locked);
                Assert.Equal(new RunEnemy("逐腐兽", "悬赏", 1), Assert.Single(row.Enemies, enemy => enemy.Kind == "悬赏"));
            }
            Assert.DoesNotContain(rows[4].Enemies, enemy => enemy.Kind == "悬赏");
        }, catalog);
    }

    [Theory]
    [InlineData("restart")]
    [InlineData("lost")]
    [InlineData("visual")]
    [InlineData("movement")]
    [InlineData("expired")]
    [InlineData("reentry")]
    public async Task DraftRestoresOriginalBountyStartInsteadOfRenewingOnReconnect(string scenario)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        const string id = "enemyeffect_13_5";
        var bounty = App.Views.CodexBounty.Load().Single(b => b.Id == id);
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>
        {
            [id] = RunEffect.FromBounty(bounty.Title, bounty.Text, bounty.Rounds)
        });
        var instance = new MatchEffect(checked((byte)Array.IndexOf(CaptureContract.EffectKeys, id)), 123);
        var other = new MatchEffect(instance.Index, 456);
        void Start(Action<CaptureEvent> emit)
        {
            emit(Opening);
            emit(Plan);
            emit(Own with { Round = new(3, 3), Preview = [new(1, 2, 0, 7, 3)], Effects = [] });
            emit(Own with { Kind = EventKind.Preparation, Round = new(3, null), Effects = [instance] });
            emit(Own with { Round = new(3, 4), Effects = [instance] });
        }
        if (scenario != "lost") await Listen(store, (_, emit) => Start(emit), catalog);
        await ListenFrames(store, (capture, send) =>
        {
            long sequence = 0, generation = 1;
            void Emit(CaptureEvent e) => send(new(generation, ++sequence, sequence * 1000, e));
            if (scenario == "lost")
            {
                Start(Emit);
                Emit(new(EventKind.BattleLost));
                Assert.Empty(capture.Current.EffectStartRounds);
                generation++;
                sequence = 0;
            }
            if (scenario == "visual")
            {
                Assert.True(capture.TryRestoreFromVisual(PassiveEnemyCatalog.Opening(Opening), new HashSet<string> { "炎", "萨尔贡" }));
                Assert.Equal(3, capture.Current.EffectStartRounds[instance]);
            }
            if (scenario == "movement")
            {
                Emit(new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1));
                Assert.Equal(3, capture.Current.EffectStartRounds[instance]);
            }
            if (scenario != "expired")
            {
                var resume = scenario == "reentry" ? Opening with { Waves = [] } : Own;
                Emit(resume with { Round = new(4, 3), Preview = [new(1, 2, 0, 7, 4)], Effects = [instance] });
                Assert.Equal(3, capture.Current.EffectStartRounds[instance]);
                Assert.Equal(1, capture.Current.Preview!.Counts["逐腐兽"]);
                Assert.Equal(1, capture.Current.KnownRounds[3].Counts["逐腐兽"]);
                Assert.Contains(new RunEnemy("逐腐兽", "悬赏", 1), capture.Timeline!.Draft(DateTimeOffset.Now)!.Rounds[3].Enemies);
                if (scenario == "lost")
                {
                    Emit(Own with { Kind = EventKind.Purchase, Round = new(4, null), Effects = [other, instance] });
                    Assert.Equal(2, capture.Current.Preview!.Counts["逐腐兽"]);
                    Emit(new(EventKind.BattleLost));
                    generation++;
                    sequence = 0;
                }
            }
            Emit(Own with { Round = new(5, 3), Preview = [new(1, 2, 0, 7, 5)],
                Effects = scenario == "lost" ? [other, instance] : [instance] });
            Assert.Equal(3, capture.Current.EffectStartRounds[instance]);
            if (scenario == "lost")
            {
                Assert.Equal(4, capture.Current.EffectStartRounds[other]);
                Assert.Equal(1, capture.Current.Preview!.Counts["逐腐兽"]);
                Emit(Own with { Round = new(6, 3), Preview = [new(1, 2, 0, 7, 6)], Effects = [instance, other] });
            }
            Assert.Empty(capture.Current.Preview!.Bounties);
            Assert.All(capture.Current.PlannedRounds.Values, wave => Assert.Empty(wave.Bounties));
        }, catalog);
    }

    [Theory]
    [InlineData(302, true)]
    [InlineData(354, true)]
    [InlineData(328, true)]
    [InlineData(328, false)]
    public async Task StartupRestoresForecastBeforeRoundAndContinuesRecording(int first, bool visual)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await Listen(store, (_, emit) =>
        {
            emit(Opening with { Mode = 5, Boss = 1, Training = [3, 2], Bans = [1, 5, 7, 9, 15, 24],
                Waves = [.. Enumerable.Range(1, 9).Select(r => new WaveForecast((byte)r, 3))] });
            emit(Plan with { Preview = [.. Plan.Preview.Take(9)] });
        });
        var draft = store.ReadDraft()!;
        await ListenFrames(store, (capture, send) =>
        {
            send(new(1, 1, 0, new(EventKind.Status, CaptureState.Pc)));
            long sequence = 0;
            void emit(CaptureEvent e) => send(new(1, ++sequence, sequence * 2000, e));
            var opening = new Core.Models.EnemyResult("假想敌：铳", ["特训敌人·元素", "特训敌人·频次"], []);
            var bans = new HashSet<string> { "叙拉古", "萨尔贡", "乌萨斯", "莱塔尼亚", "远见", "聚合" };
            if (visual)
            {
                PassiveMatchSnapshot? published = null;
                capture.SnapshotChanged += s => published = s;
                Assert.True(capture.TryRestoreFromVisual(opening, first == 354 ? new HashSet<string>() : bans));
                Assert.NotNull(published);
                Assert.Same(capture.Current, published);
                Assert.Equal(0, published.Events);
                Assert.Null(published.Round.Value);
                Assert.Equal(draft.Mode, published.Mode);
                Assert.Equal(draft.MapId, published.MapId);
                Assert.Equal(draft.Boss, published.OpeningEnemies!.BossName);
                Assert.Equal<string>(draft.Bans, published.Bans.Value);
                Assert.Equal(draft.BanMode, published.BanMode);
                Assert.Equal<DiySlot>(draft.Diy, published.Diy);
                Assert.Equal<WaveForecast>(draft.Waves, published.Waves);
                Assert.Equal(9, published.PlannedRounds.Count);
                Assert.Equal(3, published.KnownRounds[1].Counts["简饲源石虫"]);
                Assert.Null(capture.Timeline!.Draft(DateTimeOffset.Now));
                Assert.False(capture.TryRestoreFromVisual(opening, bans));
            }
            if (first == 328)
            {
                emit(new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1));
                Assert.Null(capture.Current.Round.Value);
                Assert.Null(capture.Current.Preview);
                Assert.Equal(3, capture.Current.KnownRounds[1].Counts["简饲源石虫"]);
                Assert.Equal<WaveForecast>(draft.Waves, capture.Current.Waves);
                Assert.Equal(9, capture.Current.PlannedRounds.Count);
                Assert.Equal(draft.Start, capture.Timeline!.Draft(DateTimeOffset.Now)!.Start);
            }
            if (first == 354)
            {
                emit(Own with { Kind = EventKind.Purchase, Round = new(1, null) });
                Assert.Equal(draft.Start, capture.Timeline!.Draft(DateTimeOffset.Now)!.Start);
            }
            emit(Own with { Round = new(1, 3), Preview = [new(1, 0, 0, 7, 1)] });
            Assert.False(capture.TryRestoreFromVisual(opening, bans));
            Assert.Equal(7, capture.Current.KnownRounds[1].Counts["简饲源石虫"]);
            Assert.Equal(9, capture.Current.PlannedRounds.Count);
            emit(Own with { Round = new(1, 4) });
            Assert.Equal(9, store.ReadDraft()!.PlannedRounds!.Length);
            emit(Own with { Round = new(1, 7) });
            Assert.False(capture.TryRestoreFromVisual(opening, bans));
        });
        var run = Assert.Single(store.Read());
        Assert.Equal(draft.Start, run.Start);
        Assert.Equal(7, Assert.Single(Assert.Single(run.Rounds).Enemies).Count);
    }

    [Fact]
    public async Task EarlyMovementStillRejectsRollbackOnFirstRealRound()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await Listen(store, (_, emit) =>
        {
            emit(Opening);
            emit(Plan);
            emit(Own with { Round = new(2, 4) });
        });
        await Listen(store, (capture, emit) =>
        {
            emit(new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1));
            Assert.Equal(15, capture.Current.PlannedRounds.Count);
            emit(Own with { Round = new(1, 3), Preview = [new(1, 0, 0, 9, 1)] });
            Assert.Empty(capture.Current.PlannedRounds);
            Assert.Empty(capture.Current.Waves);
            Assert.Null(capture.Current.OpeningEnemies);
            Assert.Equal(9, capture.Current.KnownRounds[1].Counts["简饲源石虫"]);
            Assert.Null(capture.Timeline!.Draft(DateTimeOffset.Now));
            Assert.Null(store.ReadDraft());
        });
    }

    [Theory]
    [InlineData("boss")]
    [InlineData("training")]
    [InlineData("bans")]
    [InlineData("rollback")]
    public async Task VisualMismatchRejectsDraftBeforeRoundlessMovement(string reason)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await Listen(store, (_, emit) =>
        {
            emit(Opening);
            emit(Plan);
            emit(Own with { Round = new(2, 4) });
        });
        await Listen(store, (capture, emit) =>
        {
            var opening = PassiveEnemyCatalog.Opening(Opening)!;
            if (reason == "boss") opening = opening with { BossName = "假想敌：管" };
            if (reason == "training") opening = opening with { EnemyTypes = ["特训敌人·元素", "特训敌人·飞行"] };
            var bans = new HashSet<string> { "炎", reason == "bans" ? "维多利亚" : "萨尔贡" };
            var before = capture.Current;
            Assert.False(capture.TryRestoreFromVisual(null, bans));
            Assert.False(capture.TryRestoreFromVisual(opening, bans, reason == "rollback" ? 1 : 2));
            Assert.Same(before, capture.Current);
            emit(new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1));
            Assert.Empty(capture.Current.PlannedRounds);
            Assert.Empty(capture.Current.Waves);
            Assert.Null(capture.Timeline!.Draft(DateTimeOffset.Now));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchingSoloOpeningResumesPlanAndTimelineWithoutAnotherPlan(bool omittedWaves)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var solo = Opening with { Mode = 6, Diy = [new(0, 9), new(1, 8)] };
        await Listen(store, (_, emit) =>
        {
            emit(solo);
            emit(Plan);
            emit(Own with { Round = new(1, 4) });
            emit(Own with { Round = new(2, 3), Preview = [new(1, 0, 0, 7, 2)] });
        });
        var start = store.ReadDraft()!.Start;
        await Listen(store, (capture, emit) =>
        {
            var reentry = solo with
            {
                Round = new(2, 3), Hp = 19, Economy = Own.Economy! with { Money = 12 },
                Bans = [1, 0], Diy = [new(1, 8), new(0, 9)], Waves = omittedWaves ? [] : [new(2, 4), new(1, 2)],
                Preview = [new(1, 0, 0, 9, 2), new(1, 2, 1, 4, 2)], Effects = []
            };
            emit(reentry);
            var current = capture.Current;
            Assert.Equal<WaveForecast>(omittedWaves ? solo.Waves : reentry.Waves, current.Waves);
            Assert.Equal(15, current.PlannedRounds.Count);
            Assert.Equal(5, Assert.Single(current.PlannedRounds[15].Counts).Value);
            Assert.Equal(3, current.KnownRounds[1].Counts["简饲源石虫"]);
            Assert.Equal(9, current.KnownRounds[2].Counts["简饲源石虫"]);
            Assert.Equal(4, current.KnownRounds[2].Counts["猎狗pro"]);
            Assert.Equal((short)19, current.Hp);
            Assert.Equal(12, current.Economy.Value!.Money);
            Assert.Empty(current.Effects);
            Assert.Equal<string>(["sargonShip", "yanShip"], current.Bans.Value);
            Assert.Equal<DiySlot>(reentry.Diy, current.Diy);
            var saved = store.ReadDraft()!;
            Assert.Equal(start, saved.Start);
            Assert.Equal<WaveForecast>(solo.Waves, saved.Waves);
            Assert.Equal(15, saved.PlannedRounds!.Length);
            Assert.True(saved.Rounds[0].Locked);
            Assert.Equal(12, saved.Rounds[1].Balance);
            var enemies = saved.Rounds[1].Enemies.ToDictionary(enemy => enemy.Name, enemy => enemy.Count);
            Assert.Equal(2, enemies.Count);
            Assert.Equal(9, enemies["简饲源石虫"]);
            Assert.Equal(4, enemies["猎狗pro"]);
            emit(Own with { Round = new(2, 4) });
            emit(Own with { Round = new(2, 7) });
        });
        var run = Assert.Single(store.Read());
        Assert.Equal(start, run.Start);
        Assert.Equal([1, 2], run.Rounds.Select(r => r.Round));
        Assert.All(run.Rounds, r => Assert.True(r.Locked));
        Assert.Null(store.ReadDraft());
    }

    [Fact]
    public async Task OfficialSoloResultOnlyPromotesDetachedDraftAndClearsPending()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var service = new SklandHistoryService([], [], [], new([], [], new Dictionary<string, string>()), new Dictionary<string, string>());
        await ListenFrames(store, (capture, send) =>
        {
            var completed = new List<RunTimeline>();
            capture.RunCompleted += completed.Add;
            send(new(1, 1, 1, Opening with { Mode = 6 }));
            send(new(1, 2, 2, Own with { Round = new(1, 4), Pieces = [new(168, 0x30005, Direction: 1)] }));
            send(new(1, 3, 3, Own with { Round = new(2, 3) }));
            var result = SklandHistoryServiceTests.Row("official", "SINGLE") with
            {
                StartTime = store.ReadDraft()!.Start, EndTime = DateTimeOffset.Now.AddHours(3), Difficulty = "FUNNY",
                Bosses = [new("boss_12", false)], Operators = [new("摆渡人", false, "", "")]
            };
            capture.ReconcileHistory([result], service);
            Assert.Empty(store.Read());
            Assert.True(capture.Timeline!.IsAttached);
            send(new(1, 4, 4, new(EventKind.BattleLost)));
            capture.ReconcileHistory([result with { ModeType = "MULTI" }], service);
            Assert.True(store.HasLocalDraft);
            capture.ReconcileHistory([result], service);
            capture.ReconcileHistory([result], service);
            var run = Assert.Single(store.Read());
            Assert.Equal(result.EndTime, run.End);
            Assert.Equal([true, false], run.Rounds.Select(r => r.Locked));
            Assert.Equal(Facing.Right, Assert.Single(run.Rounds[0].Units).Facing);
            Assert.Equal(run.Id, Assert.Single(completed).Id);
            Assert.False(store.HasLocalDraft);
            send(new(2, 1, 5, Own with { Round = new(2, 3) }));
            Assert.False(capture.Timeline.IsAttached);
            send(new(2, 2, 6, Own with { Round = new(2, 7) }));
            send(new(3, 1, 7, Room with { Bans = [2] }));
            Assert.Single(completed);
            Assert.Single(store.Read());
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task NewRoomOrOpeningArchivesOnlyLockedSoloDrafts(bool room, bool locked)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            var completed = new List<RunTimeline>();
            capture.RunCompleted += completed.Add;
            send(new(1, 1, 1, Opening with { Mode = 6 }));
            send(new(1, 2, 2, Own with { Round = new(1, (byte)(locked ? 4 : 3)) }));
            send(new(1, 3, 3, new(EventKind.BattleLost)));
            var draft = store.ReadDraft()!;
            send(new(2, 1, 4, room ? Room with { Mode = 7 } : Opening with { Mode = 7 }));
            Assert.Equal(locked ? 1 : 0, completed.Count);
            Assert.Equal(locked ? 1 : 0, store.Read().Length);
            if (locked)
            {
                var run = Assert.Single(store.Read());
                Assert.Equal(draft.Start, run.Start);
                Assert.Equal(draft.UpdatedAt, run.End);
                Assert.Equal(run.Id, completed[0].Id);
            }
            if (room) Assert.Null(store.ReadDraft());
            else Assert.Equal("规程等级2", store.ReadDraft()!.Mode);
        });
    }

    [Fact]
    public async Task SpectatorSettlementAndVisualMismatchDoNotLoseSuspendedSolo()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            send(new(1, 1, 1, Opening with { Mode = 6 }));
            send(new(1, 2, 2, Own with { Round = new(1, 4) }));
            send(new(1, 3, 3, new(EventKind.BattleLost)));
            var draft = store.ReadDraft()!;
            send(new(2, 1, 4, new(EventKind.Scene, View: ViewOwnership.Spectating, Round: new(3, 7))));
            Assert.Empty(store.Read());
            Assert.Equal(draft.Start, store.ReadDraft()!.Start);
        });
        await ListenFrames(store, (capture, send) =>
        {
            var draft = store.ReadDraft()!;
            var other = PassiveEnemyCatalog.Opening(Opening)! with { BossName = "假想敌：管" };
            Assert.False(capture.TryRestoreFromVisual(other, new HashSet<string>()));
            send(new(3, 1, 6, new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1)));
            Assert.False(capture.Timeline!.IsAttached);
            Assert.Empty(store.Read());
            send(new(4, 1, 7, Opening with { Mode = 7 }));
            Assert.Equal(draft.Start, Assert.Single(store.Read()).Start);
            Assert.Equal("规程等级2", store.ReadDraft()!.Mode);
        });
    }

    [Fact]
    public async Task FailedSoloArchiveDoesNotOverwriteDraftWithNextOpening()
    {
        var directory = Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"));
        var store = new LocalRunTimelineStore(directory);
        await ListenFrames(store, (capture, send) =>
        {
            int failed = 0;
            capture.RunSaveFailed += () => failed++;
            capture.RunCompleted += _ => Assert.Fail("Uncommitted timeline");
            send(new(1, 1, 1, Opening with { Mode = 6 }));
            send(new(1, 2, 2, Own with { Round = new(1, 4) }));
            send(new(1, 3, 3, new(EventKind.BattleLost)));
            var draft = store.ReadDraft()!;
            File.WriteAllText(Path.Combine(directory, "run-timelines.json"), "{");
            send(new(2, 1, 4, Room with { Mode = 7 }));
            send(new(3, 1, 5, Opening with { Mode = 7 }));
            Assert.True(failed > 0);
            Assert.Equal(draft.Start, store.ReadDraft()!.Start);
            Assert.True(Assert.Single(store.ReadDraft()!.Rounds).Locked);
        });
    }

    [Fact]
    public void StartupNotifiesOnceForExpiredSoloDraft()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var updated = DateTimeOffset.Now.AddDays(-8);
        store.SaveDraft(new(updated.AddMinutes(-5), updated, "极速模拟", "", "", "", [], [], byte.MaxValue,
            [], [], [new() { Round = 1, Locked = true }], []));
        using var capture = new PassiveCaptureCoordinator(() => (1, 2), (_, _) => Task.FromResult(CaptureState.Off), store);
        var completed = new List<RunTimeline>();
        capture.RunCompleted += completed.Add;
        capture.Start();
        capture.Stop();
        capture.Start();
        capture.Stop();
        Assert.Equal(Assert.Single(store.Read()).Id, Assert.Single(completed).Id);
        Assert.False(store.HasLocalDraft);
    }

    [Fact]
    public async Task MatchingOpeningAtLastLockedRoundResumesAfterBattleLoss()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            var solo = Opening with { Mode = 6 };
            send(new(1, 1, 1, solo));
            send(new(1, 2, 2, Plan));
            send(new(1, 3, 3, Own with { Round = new(1, 4) }));
            send(new(1, 4, 4, new(EventKind.BattleLost)));
            send(new(2, 1, 5, solo with { Round = new(1, 4), Preview = [], Hp = 20 }));

            Assert.Equal(15, capture.Current.PlannedRounds.Count);
            Assert.Equal(3, capture.Current.KnownRounds[1].Counts["简饲源石虫"]);
            var saved = store.ReadDraft()!;
            Assert.Equal(15, saved.PlannedRounds!.Length);
            var first = Assert.Single(saved.Rounds);
            Assert.True(first.Locked);
            Assert.Equal(20, first.Hp);
            Assert.Equal(3, Assert.Single(first.Enemies).Count);
        });
    }

    [Theory]
    [InlineData("mode")]
    [InlineData("map")]
    [InlineData("boss")]
    [InlineData("hidden")]
    [InlineData("training")]
    [InlineData("bans")]
    [InlineData("slot")]
    [InlineData("operator")]
    [InlineData("waves")]
    [InlineData("map-without-waves")]
    [InlineData("rollback")]
    [InlineData("expired")]
    public async Task NewOpeningDoesNotInheritUnrelatedDraft(string change)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var solo = Opening with { Mode = 6 };
        await Listen(store, (_, emit) =>
        {
            emit(solo);
            emit(Plan);
            emit(Own with { Round = new(2, 4) });
        });
        var draft = store.ReadDraft()!;
        if (change == "expired")
            store.SaveDraft(draft with { Start = draft.Start.AddDays(-8), UpdatedAt = draft.UpdatedAt.AddDays(-8) });
        var next = solo with { Round = new(2, 3), Preview = [] };
        await Listen(store, (capture, emit) =>
        {
            emit(change switch
            {
                "mode" => next with { Mode = 7 },
                "map" => next with { Stage = 0 },
                "boss" => next with { Boss = 0 },
                "hidden" => next with { HiddenBoss = 0 },
                "training" => next with { Training = [3, 1] },
                "bans" => next with { Bans = [0, 2] },
                "slot" => next with { Diy = [new(1, 9)] },
                "operator" => next with { Diy = [new(0, 8)] },
                "waves" => next with { Waves = [new(1, 4), new(2, 2)] },
                "map-without-waves" => next with { Stage = 0, Waves = [] },
                "rollback" => next with { Round = new(1, 3) },
                "expired" => next,
                _ => throw new ArgumentException(change)
            });
            Assert.Empty(capture.Current.PlannedRounds);
            Assert.Empty(capture.Current.KnownRounds);
            var saved = store.ReadDraft()!;
            Assert.Null(saved.PlannedRounds);
            Assert.DoesNotContain(saved.Rounds, r => r.Locked);
        });
    }

    [Theory]
    [InlineData("lost", 2)]
    [InlineData("lost", 3)]
    [InlineData("generation", 3)]
    [InlineData("conflict", 2)]
    [InlineData("gap", 2)]
    public async Task ReconnectResumesActiveDraftOnFirstScene(string reason, byte round)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            send(new(1, 1, 1, Opening));
            send(new(1, 2, 2, Plan));
            send(new(1, 3, 3, Own with { Round = new(1, 4) }));
            send(new(1, 4, 4, Own with { Round = new(2, 3), Preview = [new(1, 0, 0, 7, 2)] }));
            var before = capture.Current;
            var draft = store.ReadDraft()!;
            Assert.Single(draft.Rounds);
            long stream = 2, sequence = 1;
            switch (reason)
            {
                case "lost":
                    send(new(1, 5, 5, new(EventKind.BattleLost)));
                    var saved = store.ReadDraft()!.UpdatedAt;
                    send(new(1, 6, 6, new(EventKind.BattleLost)));
                    Assert.Equal(saved, store.ReadDraft()!.UpdatedAt);
                    break;
                case "generation":
                    send(new(1, 5, 5, Own with { Round = new(2, 4) }));
                    break;
                case "conflict":
                    send(new(1, 1, 5, new(EventKind.Status, CaptureState.LoopbackPc)));
                    send(new(1, 2, 6, new(EventKind.Status, CaptureState.Conflict)));
                    stream = 1;
                    sequence = 5;
                    break;
                case "gap":
                    send(new(1, 6, 6, Own));
                    stream = 1;
                    sequence = 7;
                    break;
            }
            if (reason != "generation")
            {
                Assert.Empty(capture.Current.PlannedRounds);
                Assert.Null(capture.Timeline!.Draft(DateTimeOffset.Now));
                Assert.Equal(7, Assert.Single(store.ReadDraft()!.Rounds[1].Enemies).Count);
            }
            send(new(stream, sequence++, 8, Own with { Round = new(round, 3) }));
            var current = capture.Current;
            Assert.Equal(before.Mode, current.Mode);
            Assert.Equal(before.MapId, current.MapId);
            Assert.Equal(before.OpeningEnemies!.BossName, current.OpeningEnemies!.BossName);
            Assert.Equal(before.OpeningEnemies.HiddenBossName, current.OpeningEnemies.HiddenBossName);
            Assert.Equal<string>(before.Bans.Value, current.Bans.Value);
            Assert.Equal<WaveForecast>(before.Waves, current.Waves);
            Assert.Equal(15, current.PlannedRounds.Count);
            Assert.Equal(5, Assert.Single(current.PlannedRounds[15].Counts).Value);
            Assert.Equal(3, current.KnownRounds[1].Counts["简饲源石虫"]);
            Assert.Equal(7, current.KnownRounds[2].Counts["简饲源石虫"]);
            Assert.Equal(draft.Start, capture.Timeline!.Draft(DateTimeOffset.Now)!.Start);
            send(new(stream, sequence++, 9, Own with { Round = new(round, 4) }));
            send(new(stream, sequence, 10, Own with { Round = new(round, 7) }));
            var run = Assert.Single(store.Read());
            Assert.Equal(draft.Start, run.Start);
            Assert.Equal(Enumerable.Range(1, round), run.Rounds.Select(r => r.Round));
            Assert.True(run.Rounds[^1].Locked);
            Assert.Null(store.ReadDraft());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BattleLossRejectsPriorPlanAfterOpeningOrRoundRollback(bool opening)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            send(new(1, 1, 1, Opening));
            send(new(1, 2, 2, Plan));
            send(new(1, 3, 3, Own with { Round = new(2, 4) }));
            send(new(1, 4, 4, new(EventKind.BattleLost)));
            send(new(2, 1, 5, opening ? Opening with { Mode = 1, Waves = [], Preview = [] } : Own with { Round = new(1, 3) }));
            send(new(2, 2, 6, Own with { Round = new(2, 3) }));
            Assert.Empty(capture.Current.PlannedRounds);
            Assert.Empty(capture.Current.KnownRounds);
            Assert.Empty(capture.Current.Waves);
            Assert.Equal(opening ? "标准模拟" : null, capture.Current.Mode);
            if (opening) Assert.Null(store.ReadDraft()!.PlannedRounds);
            else Assert.Null(store.ReadDraft());
        });
    }

    [Fact]
    public async Task RoomLossAndOldBattleNotificationsLeaveActiveTimelineAttached()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await ListenFrames(store, (capture, send) =>
        {
            send(new(2, 1, 1, Opening));
            send(new(2, 2, 2, Plan));
            send(new(2, 3, 3, Own with { Round = new(2, 3) }));
            send(new(1, 1, 4, new(EventKind.RoomLost)));
            send(new(1, 4, 5, new(EventKind.BattleLost)));
            send(new(2, 3, 6, new(EventKind.BattleLost)));
            Assert.Equal(15, capture.Current.PlannedRounds.Count);
            Assert.Equal(2, capture.Timeline!.Draft(DateTimeOffset.Now)!.Rounds.Length);
            Assert.Single(store.ReadDraft()!.Rounds);
        });
    }

    [Fact]
    public async Task InterruptedHelperResumesDraftWithoutRestartingCoordinator()
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        var resumed = new TaskCompletionSource<PassiveMatchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        using var capture = new PassiveCaptureCoordinator(() => (1, 2), (send, _) =>
        {
            if (++attempts == 1)
            {
                send(new(1, 1, 1, Opening));
                send(new(1, 2, 2, Plan));
                return Task.FromResult(CaptureState.Interrupted);
            }
            send(new(1, 1, 3, Own with { Round = new(2, 3) }));
            return Task.FromResult(CaptureState.Off);
        }, store) { Timeline = new(new(new Dictionary<string, RunEffect>())) };
        capture.SnapshotChanged += snapshot =>
        {
            if (snapshot.Round.Value?.Round == 2) resumed.TrySetResult(snapshot);
        };
        capture.Start();
        var current = await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(15, current.PlannedRounds.Count);
        Assert.Equal<WaveForecast>(Opening.Waves, current.Waves);
        Assert.True(current.KnownRounds.ContainsKey(1));
    }

    [Theory]
    [InlineData(302, 7)]
    [InlineData(306, 8)]
    [InlineData(354, 7)]
    [InlineData(328, 8)]
    public async Task RestartRestoresOnlyOnFreshOwnRoundAndPromotesOnce(int kind, byte end)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await Listen(store, (_, emit) =>
        {
            emit(Opening);
            Assert.False(Assert.Single(store.ReadDraft()!.Rounds).Locked);
            emit(Own with { Round = new(1, 4) });
            Assert.True(Assert.Single(store.ReadDraft()!.Rounds).Locked);
            emit(Own with { Round = new(2, 3) });
            emit(Own with { Kind = EventKind.Purchase, Round = new(2, null), Economy = Own.Economy! with { Money = 4 } });
            Assert.Single(store.ReadDraft()!.Rounds);
        });
        var stopped = store.ReadDraft()!;
        Assert.Equal(2, stopped.Rounds[1].Spend);
        Assert.Empty(store.Read());
        await Listen(store, (capture, emit) =>
        {
            if (kind == 328)
            {
                emit(new(EventKind.Movement, View: ViewOwnership.Unknown));
                Assert.Null(capture.Current.Mode);
                emit(new(EventKind.Scene, View: ViewOwnership.Spectating, Round: new(2, 3)));
                Assert.Null(capture.Current.OpeningEnemies);
                Assert.True(capture.Current.Diy.IsDefault);
                emit(new(EventKind.Scene, View: ViewOwnership.Unknown, Round: new(2, 3)));
                Assert.Null(capture.Current.Mode);
            }
            emit(Own with { Kind = (EventKind)kind, Round = kind switch
            {
                328 => null, 302 => new(2, 3), _ => new(2, null)
            }, Economy = kind == 328 ? null : Own.Economy });
            var current = capture.Current;
            var fusion = DualSourceFusion.Read(current, 1, 2);
            Assert.Equal("险境模拟", fusion.Mode);
            Assert.Equal("desert_cactus", fusion.MapId);
            Assert.Equal("假想敌：茧", fusion.OpeningEnemies!.BossName);
            Assert.Equal("假想敌：管", fusion.OpeningEnemies.HiddenBossName);
            Assert.Equal(["特训敌人·飞行", "特训敌人·元素"], fusion.OpeningEnemies.EnemyTypes);
            Assert.True(PassiveBanSync.IsCurrent(current, 1, 2));
            Assert.Equal<string>(["yanShip", "sargonShip"], current.Bans.Value);
            Assert.Equal(2, current.BanMode);
            Assert.Equal("令", PassiveChessCatalog.Resolve(288, fusion.Diy)?.OperatorName);
            Assert.Equal<WaveForecast>(Opening.Waves, current.Waves);
            Assert.Equal<MatchEffect>(Opening.Effects, current.Effects);
            Assert.Equal(3, current.KnownRounds[1].Counts["简饲源石虫"]);
            emit(Own with { Round = new(2, 6), Pieces = [new(288, 0x40006)],
                Effects = [new(1, 4), new(2, 3)], MatchBonds = [new(14, true, 9, 2)] });
            Assert.True(store.ReadDraft()!.Rounds[1].Locked);
            emit(Own with { Round = new(2, end) });
            Assert.Null(store.ReadDraft());
            Assert.Null(capture.Current.Mode);
        });
        Assert.Null(store.ReadDraft());
        var run = Assert.Single(store.Read());
        Assert.Equal(stopped.Start, run.Start);
        Assert.Equal((stopped.Mode, stopped.Boss, stopped.HiddenBoss), (run.Mode, run.Boss, run.HiddenBoss));
        Assert.All(run.Rounds, r => { Assert.True(r.Locked); Assert.Single(r.Effects); });
        Assert.Equal(4, Assert.Single(run.Rounds[1].Bonds).Delta);
        Assert.Equal("令", Assert.Single(run.Rounds[1].Units).Name);
        Assert.Equal((0, 2), (run.Gain, run.Spend));
    }

    [Fact]
    public async Task FailedPromotionPreservesTheLastCheckpointAndReportsFailure()
    {
        var folder = Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"));
        var store = new LocalRunTimelineStore(folder);
        await Listen(store, (capture, emit) =>
        {
            bool failed = false;
            capture.RunSaveFailed += () => failed = true;
            capture.RunCompleted += _ => Assert.Fail("Uncommitted timeline");
            emit(Opening);
            emit(Own with { Round = new(1, 4) });
            File.WriteAllText(Path.Combine(folder, "run-timelines.json"), "{");
            emit(Own with { Round = new(1, 7) });
            Assert.True(failed);
        });
        Assert.True(Assert.Single(store.ReadDraft()!.Rounds).Locked);
        Assert.Equal("{", File.ReadAllText(Path.Combine(folder, "run-timelines.json")));
    }

    [Theory]
    [InlineData("rollback")]
    [InlineData("new")]
    [InlineData("spectator")]
    [InlineData("expired")]
    [InlineData("equal")]
    public async Task PendingDraftIsBoundToOneMatch(string scenario)
    {
        var store = new LocalRunTimelineStore(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N")));
        await Listen(store, (_, emit) =>
        {
            emit(Opening);
            emit(Own with { Round = new(4, 4) });
        });
        var draft = store.ReadDraft()!;
        if (scenario == "expired")
            store.SaveDraft(draft with { Start = draft.Start.AddHours(-1), UpdatedAt = draft.UpdatedAt.AddMinutes(-44) });
        await Listen(store, (capture, emit) =>
        {
            switch (scenario)
            {
                case "new":
                    emit(Opening with { Mode = 1, Boss = 0, Effects = [], Waves = [] });
                    Assert.Equal("标准模拟", capture.Current.Mode);
                    Assert.Empty(Assert.Single(store.ReadDraft()!.Rounds).Effects);
                    Assert.Empty(store.ReadDraft()!.Waves);
                    return;
                case "equal":
                    emit(Own);
                    Assert.Equal(draft.Mode, capture.Current.Mode);
                    emit(Own with { Round = new(4, 7) });
                    Assert.Single(store.Read());
                    return;
                case "spectator":
                    emit(new(EventKind.Scene, View: ViewOwnership.Spectating, Round: new(5, 4)));
                    Assert.Null(capture.Current.Mode);
                    emit(new(EventKind.Scene, View: ViewOwnership.Spectating, Round: new(5, 7)));
                    break;
                case "rollback":
                    emit(Own with { Round = new(3, 3) });
                    break;
            }
            Assert.Null(store.ReadDraft());
            emit(Own);
            Assert.Null(capture.Current.Mode);
            Assert.Empty(store.Read());
        });
    }

    [Fact]
    public async Task RealLocalPipeChecksBothEndsAndReadsSplitHeader()
    {
        string name = CaptureContract.Prefix + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(5000);
        using var server = CaptureHost.CreatePipe(name);
        var waiting = server.WaitForConnectionAsync(stop.Token);
        using var client = PipePeer.Connect(name);
        await waiting;
        using var here = Process.GetCurrentProcess();
        var path = here.MainModule!.FileName;
        long created = here.StartTime.ToFileTimeUtc();
        Assert.True(PipePeer.IsExpected(server, here, created, path));
        Assert.True(PipePeer.IsExpected(client, here, created, path));
        Assert.False(PipePeer.IsExpected(client, here, created + 1, path));
        Assert.False(PipePeer.IsExpected(server, here, created, path + ".other"));
        Assert.Throws<System.ComponentModel.Win32Exception>(() => CaptureHost.CreatePipe(name));
        await server.WriteAsync(new byte[] { CaptureContract.Start }, stop.Token);
        var command = new byte[1];
        await client.ReadExactlyAsync(command, stop.Token);
        Assert.Equal(CaptureContract.Start, command[0]);
        var data = CaptureContract.Encode(new(9, 4, 17, Own));
        Assert.Equal(3, ReadUInt16LittleEndian(data));
        Assert.Equal(302, ReadUInt16LittleEndian(data.AsSpan(2)));
        Assert.Equal(data.Length - CaptureContract.HeaderSize, ReadInt32LittleEndian(data.AsSpan(4)));
        var read = CaptureContract.ReadAsync(server, stop.Token);
        foreach (var part in data.Chunk(3)) await client.WriteAsync(part, stop.Token);
        var frame = await read;
        Assert.Equal((9L, 4L, 17L), (frame.Generation, frame.Sequence, frame.Timestamp));
        Assert.Equal(Own.Round, frame.Event.Round);
        Assert.Equal(8, frame.Event.Economy!.UpgradeCost);
    }

    [Fact]
    public async Task UntrustedTestHostCannotStartHelperCapture()
    {
        using var cancel = new CancellationTokenSource(8000);
        var result = await CaptureHost.RunAsync(_ => Assert.Fail("Unexpected capture event"), cancel.Token);
        Assert.Equal(CaptureState.IdentityFailed, result);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 977)]
    [InlineData(4, 4097)]
    [InlineData(4, -1)]
    [InlineData(8, 0)]
    [InlineData(16, 0)]
    public async Task MalformedFramesAreRejectedBeforePayloadAllocation(int offset, int value)
    {
        var data = CaptureContract.Encode(new(1, 1, 7, Own));
        WriteInt32LittleEndian(data.AsSpan(offset), value);
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(data), default).AsTask());
    }

    [Fact]
    public async Task TruncatedAndForeignFieldsAreRejected()
    {
        var data = CaptureContract.Encode(new(1, 1, 7, Own));
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            CaptureContract.ReadAsync(new MemoryStream(data[..^1]), default).AsTask());
        data[33] = (byte)ViewOwnership.Spectating;
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(data), default).AsTask());
    }

    [Fact]
    public void LostGenerationAndSequenceOnlyInvalidateTheirOwnGroups()
    {
        var original = new PassiveMatchSnapshot { RunRevision = 7, CaptureRevision = 9 }
            .Apply(new(1, 1, 50, Room)).Apply(new(2, 1, 52, Own));
        Assert.Equal(52, original.Economy.UpdatedAtMs);
        Assert.Equal("yanShip", original.Bans.Value[0]);
        var roomGap = original.Apply(new(1, 3, 60, Room));
        Assert.Equal(DataFreshness.Stale, roomGap.Bans.Freshness);
        Assert.Equal(original.Economy, roomGap.Economy);
        var gap = original.Apply(new(2, 3, 60, Own));
        Assert.Equal(original.Bans, gap.Bans);
        Assert.Equal(DataFreshness.Stale, gap.Round.Freshness);
        Assert.Equal(DataFreshness.Stale, gap.Roster.Freshness);
        Assert.Equal(DataFreshness.Stale, gap.EnemyPool.Freshness);
        Assert.Equal(ViewOwnership.Unknown, gap.ViewOwnership);
        Assert.Equal(DataFreshness.Complete, original.Round.Freshness);
        Assert.Same(gap, gap.Apply(new(2, 2, 65, Own)));
        var moved = gap.Apply(new(3, 1, 70, new(EventKind.View, View: ViewOwnership.Spectating)));
        Assert.True(moved.MatchGeneration > gap.MatchGeneration);
        Assert.Equal(7, moved.RunRevision);
        Assert.Equal(9, moved.CaptureRevision);
        Assert.Equal(DataFreshness.Missing, moved.Economy.Freshness);
        Assert.Equal(original.Bans, moved.Bans);
        Assert.Same(moved, moved.Apply(new(2, 4, 80, Own)));
    }

    [Fact]
    public void OpeningBansSurviveRoomLossAndViewChangePreventsFreshPersonalFields()
    {
        var opening = Own with { Kind = EventKind.Opening, Bans = [1] };
        var snapshot = new PassiveMatchSnapshot().Apply(new(2, 1, 30, opening))
            .Apply(new(1, 1, 40, new(EventKind.RoomLost)));
        Assert.Equal(DataFreshness.Complete, snapshot.Bans.Freshness);
        var view = snapshot.Apply(new(2, 2, 45, new(EventKind.View, View: ViewOwnership.Spectating)));
        Assert.Equal(DataFreshness.Stale, view.Roster.Freshness);
        Assert.Equal(DataFreshness.Stale, view.Economy.Freshness);
        Assert.Equal(snapshot.Round, view.Round);
        Assert.Equal(DataFreshness.Stale, view.Apply(new(2, 3, 50, new(EventKind.BattleLost))).Bans.Freshness);
    }

    private sealed class FirstEventClock : TimeProvider
    {
        public List<Action> Deadlines { get; } = [];
        private readonly Queue<(TimeSpan Due, Action Fire)> _pending = new();
        private TimeSpan _now;

        public void Advance(TimeSpan elapsed)
        {
            _now += elapsed;
            while (_pending.TryPeek(out var timer) && timer.Due <= _now)
                _pending.Dequeue().Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(10), dueTime);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            // Allow an already queued callback to run even after disposal.
            Deadlines.Add(() => callback(state));
            _pending.Enqueue((_now + dueTime, Deadlines[^1]));
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private static PassiveCaptureCoordinator StartStatusCapture(FirstEventClock clock, List<PassiveStatus> updates,
        out Task<Action<Envelope>> sender)
    {
        var ready = new TaskCompletionSource<Action<Envelope>>(TaskCreationOptions.RunContinuationsAsynchronously);
        sender = ready.Task;
        var capture = new PassiveCaptureCoordinator(() => (1, 2), (emit, token) =>
        {
            var done = new TaskCompletionSource<CaptureState>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => done.TrySetResult(CaptureState.Off));
            ready.SetResult(emit);
            return done.Task;
        }, clock: clock);
        capture.StatusChanged += updates.Add;
        capture.Start();
        return capture;
    }

    [Theory]
    [InlineData(CaptureState.Pc)]
    [InlineData(CaptureState.Emulator)]
    [InlineData(CaptureState.LoopbackPc)]
    [InlineData(CaptureState.LoopbackEmulator)]
    public async Task BriefConflictKeepsDecodedMatchGreenWhileIdle(CaptureState target)
    {
        var clock = new FirstEventClock();
        var updates = new List<PassiveStatus>();
        using var capture = StartStatusCapture(clock, updates, out var sender);
        var send = await sender.WaitAsync(TimeSpan.FromSeconds(3));
        send(new(1, 1, 0, new(EventKind.Status, CaptureState.Pc)));
        send(new(1, 1, 1, Opening));
        send(new(1, 2, 2, Own));
        Assert.True(updates[^1].Receiving);
        send(new(1, 2, 3, new(EventKind.Status, CaptureState.Conflict)));
        Assert.False(updates[^1].Receiving);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        send(new(1, 3, 253, new(EventKind.Status, target)));
        Assert.Equal(target, updates[^1].State);
        Assert.Equal(2, updates[^1].Events);
        Assert.True(updates[^1].Receiving);
        Assert.Single(clock.Deadlines);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.True(updates[^1].Receiving);
        Assert.False(updates[^1].DataTimedOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameSessionSwitchKeepsFreshRoundOrView(bool roundOnly)
    {
        var clock = new FirstEventClock();
        var updates = new List<PassiveStatus>();
        using var capture = StartStatusCapture(clock, updates, out var sender);
        var send = await sender.WaitAsync(TimeSpan.FromSeconds(3));
        send(new(1, 1, 0, new(EventKind.Status, CaptureState.Pc)));
        send(new(1, 1, 1, roundOnly ? Own with { View = ViewOwnership.Unknown } :
            new(EventKind.View, View: ViewOwnership.Own)));
        send(new(1, 2, 251, new(EventKind.Status, CaptureState.Emulator)));
        Assert.True(updates[^1].Receiving);
        Assert.Single(clock.Deadlines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewOrLostConnectionStillTimesOutAfterTenSeconds(bool battleLost)
    {
        var clock = new FirstEventClock();
        var updates = new List<PassiveStatus>();
        using var capture = StartStatusCapture(clock, updates, out var sender);
        var send = await sender.WaitAsync(TimeSpan.FromSeconds(3));
        if (battleLost)
        {
            send(new(1, 1, 0, new(EventKind.Status, CaptureState.Pc)));
            send(new(1, 1, 1, Own));
            Assert.True(updates[^1].Receiving);
            send(new(1, 2, 2, new(EventKind.BattleLost)));
            send(new(1, 2, 2, new(EventKind.Status, CaptureState.Conflict)));
            Assert.Equal(1, capture.Current.Events);
            Assert.Equal(DataFreshness.Stale, capture.Current.Round.Freshness);
            clock.Advance(TimeSpan.FromMilliseconds(250));
        }
        send(new(1, 3, 252, new(EventKind.Status, CaptureState.Pc)));
        Assert.Equal(0, updates[^1].Events);
        clock.Advance(TimeSpan.FromMilliseconds(9999));
        Assert.True(updates[^1].Waiting);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(updates[^1].DataTimedOut);
        Assert.False(updates[^1].Receiving);
        Assert.Contains("加速器", updates[^1].Summary);
    }

    [Theory]
    [InlineData(CaptureState.Pc)]
    [InlineData(CaptureState.Emulator)]
    [InlineData(CaptureState.LoopbackPc)]
    [InlineData(CaptureState.LoopbackEmulator)]
    public async Task FirstDecodedEventIsRequiredPerConnection(CaptureState target)
    {
        var clock = new FirstEventClock();
        var updates = new List<PassiveStatus>();
        using var capture = StartStatusCapture(clock, updates, out var sender);
        var send = await sender.WaitAsync(TimeSpan.FromSeconds(3));
        long sequence = 0;
        void State(CaptureState state) => send(new(1, ++sequence, 0, new(EventKind.Status, state)));
        Assert.Equal(CaptureState.Starting, Assert.Single(updates).State);
        State(CaptureState.Waiting);
        Assert.True(updates[^1].Waiting);
        Assert.Empty(clock.Deadlines);

        State(target);
        Assert.True(updates[^1].Waiting);
        Assert.Equal("已检测到连接 · 等待明文数据包", updates[^1].Summary);
        State(target);
        send(new(1, 1, 1, new(EventKind.BattleLost)));
        send(new(1, 3, 2, Own)); // gap
        Assert.Equal(0, updates[^1].Events);
        Assert.Single(clock.Deadlines)();
        Assert.False(updates[^1].Waiting);
        Assert.False(updates[^1].Receiving);
        Assert.Equal("沿用视觉识别 · 已检测到连接但未收到明文数据（若开启加速器，请切换为路由/虚拟网卡模式，如雷神模式 3）", updates[^1].Summary);
        send(new(1, 4, 3, Own));
        Assert.True(updates[^1].Receiving);
        Assert.False(updates[^1].DataTimedOut);
        Assert.Equal(1, updates[^1].Events);

        State(CaptureState.Waiting);
        State(target);
        Assert.Equal(1, capture.Current.Events);
        Assert.Equal(0, updates[^1].Events);
        Assert.True(updates[^1].Waiting);
        send(new(1, 4, 4, Own)); // stale
        Assert.False(updates[^1].Receiving);
        State(CaptureState.Waiting);
        State(target);
        Assert.Equal(3, clock.Deadlines.Count);
        clock.Deadlines[1]();
        Assert.True(updates[^1].Waiting);
        send(new(2, 1, 5, Room));
        clock.Deadlines[2]();
        Assert.True(updates[^1].Receiving);
        Assert.Equal(1, updates[^1].Events);
        State(CaptureState.Waiting);
        State(target);
        capture.Stop();
        clock.Deadlines[3]();
        Assert.Equal(CaptureState.Off, updates[^1].State);
    }

    [Fact]
    public async Task LoopbackConflictInvalidatesBothChannelsWithoutWaitingForAnotherBusinessFrame()
    {
        var done = new TaskCompletionSource<PassiveMatchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new PassiveCaptureCoordinator(() => (1, 2), (emit, _) =>
        {
            emit(new(1, 1, 1, new(EventKind.Status, CaptureState.LoopbackPc)));
            emit(new(1, 1, 2, Room));
            emit(new(2, 1, 3, Own));
            emit(new(1, 2, 4, new(EventKind.Status, CaptureState.Conflict)));
            return Task.FromResult(CaptureState.Off);
        });
        capture.StatusChanged += status =>
        {
            if (status.State == CaptureState.Conflict) done.TrySetResult(capture.Current);
        };
        capture.Start();
        var stale = await done.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(DataFreshness.Stale, stale.Roster.Freshness);
        Assert.Equal(DataFreshness.Stale, stale.Bans.Freshness);
        Assert.Equal(ViewOwnership.Unknown, stale.ViewOwnership);
    }

    [Fact]
    public async Task PermissionFailureDoesNotRestartOrAlterOcrRevisions()
    {
        int starts = 0;
        var failed = new TaskCompletionSource<PassiveStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new PassiveCaptureCoordinator(() => (44, 55), (emit, _) =>
        {
            Interlocked.Increment(ref starts);
            emit(new(1, 1, 1, new(EventKind.Status, CaptureState.Pc)));
            emit(new(3, 1, 2, Own));
            return Task.FromResult(CaptureState.Permission);
        });
        capture.StatusChanged += status => { if (status.State == CaptureState.Permission) failed.TrySetResult(status); };
        Assert.Equal(0, starts);
        capture.Start();
        capture.Start();
        var status = await failed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Contains("管理员", status.Summary);
        Assert.Equal(44, capture.Current.RunRevision);
        Assert.Equal(55, capture.Current.CaptureRevision);
        Assert.Equal(DataFreshness.Stale, capture.Current.Roster.Freshness);
        capture.Stop();
        Assert.Equal(1, starts);
        Assert.Equal(0, capture.Current.Events);
    }

    [Fact]
    public async Task InterruptedHelperRestartsAtMostTwice()
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        using var capture = new PassiveCaptureCoordinator(() => (0, 0), (emit, _) =>
        {
            Interlocked.Increment(ref count);
            emit(new(1, 1, count, Own));
            return Task.FromResult(CaptureState.Interrupted);
        });
        capture.StatusChanged += status =>
        {
            if (status.State == CaptureState.Interrupted && count == 3) finished.TrySetResult();
        };
        capture.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(3, capture.Current.MatchGeneration);
        capture.Stop();
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task SettingsDefaultToOnAndPersistBothEdges()
    {
        var folder = Path.Combine(TestOutput.Directory, "passive-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsManager(folder);
        Assert.True(await settings.LoadPassiveCaptureEnabledAsync());
        await settings.SavePassiveCaptureEnabledAsync(true);
        Assert.True(await new SettingsManager(folder).LoadPassiveCaptureEnabledAsync());
        await settings.SavePassiveCaptureEnabledAsync(false);
        Assert.False(await new SettingsManager(folder).LoadPassiveCaptureEnabledAsync());
    }
}
