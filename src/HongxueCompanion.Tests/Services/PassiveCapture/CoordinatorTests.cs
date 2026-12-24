using System.Diagnostics;
using System.IO.Pipes;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class CoordinatorTests
{
    private static readonly CaptureEvent Own = new(EventKind.Scene, View: ViewOwnership.Own, Seat: 1,
        Round: new(4, 3), Economy: new(6, 2, 1, [new(0, 2, 5, false)]),
        Pieces: [new(42, -2)], Pools: new(3, 2, 7));
    private static readonly CaptureEvent Room = new(EventKind.Bans, Bans: [0, 1]);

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
    public async Task SettingsDefaultToOffAndPersistBothEdges()
    {
        var folder = Path.Combine(TestOutput.Directory, "passive-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsManager(folder);
        Assert.False(await settings.LoadPassiveCaptureEnabledAsync());
        await settings.SavePassiveCaptureEnabledAsync(true);
        Assert.True(await new SettingsManager(folder).LoadPassiveCaptureEnabledAsync());
        await settings.SavePassiveCaptureEnabledAsync(false);
        Assert.False(await new SettingsManager(folder).LoadPassiveCaptureEnabledAsync());
    }
}
