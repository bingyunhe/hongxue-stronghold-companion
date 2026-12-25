using System.Diagnostics;
using System.IO.Pipes;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services.PassiveCapture;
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

    private static async Task Listen(LocalRunTimelineStore store,
        Action<PassiveCaptureCoordinator, Action<CaptureEvent>> script)
    {
        var ready = new TaskCompletionSource<Action<Envelope>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new PassiveCaptureCoordinator(() => (1, 2), (emit, token) =>
        {
            var done = new TaskCompletionSource<CaptureState>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => done.TrySetResult(CaptureState.Off));
            ready.SetResult(emit);
            return done.Task;
        }, store) { Timeline = new(new(new Dictionary<string, RunEffect>())) };
        capture.Start();
        var send = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        long sequence = 0;
        script(capture, e => send(new(1, ++sequence, sequence * 2000, e)));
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
                emit(new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1));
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
            store.SaveDraft(draft with { Start = draft.Start.AddHours(-1), UpdatedAt = draft.UpdatedAt.AddMinutes(-46) });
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
        Assert.Equal(1, ReadUInt16LittleEndian(data));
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
    [InlineData(0, 2)]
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

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(10), dueTime);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            // Allow an already queued callback to run even after disposal.
            Deadlines.Add(() => callback(state));
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    [Theory]
    [InlineData(CaptureState.Pc)]
    [InlineData(CaptureState.Emulator)]
    [InlineData(CaptureState.LoopbackPc)]
    [InlineData(CaptureState.LoopbackEmulator)]
    public async Task FirstDecodedEventIsRequiredPerConnection(CaptureState target)
    {
        var clock = new FirstEventClock();
        var ready = new TaskCompletionSource<Action<Envelope>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new PassiveCaptureCoordinator(() => (1, 2), (emit, token) =>
        {
            var done = new TaskCompletionSource<CaptureState>(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => done.TrySetResult(CaptureState.Off));
            ready.SetResult(emit);
            return done.Task;
        }, clock: clock);
        var updates = new List<PassiveStatus>();
        capture.StatusChanged += updates.Add;
        capture.Start();
        var send = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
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
