using HongxueCompanion.CaptureHelper;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;
using static HongxueCompanion.Tests.Services.PassiveCapture.GameFixture;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class TransportTests
{
    private static readonly Flow Battle = new(0x0a000001, 50001, 0xc0000201, 6102);
    private static readonly Owner Pc = new(42, 100, "Arknights.exe", CaptureState.Pc);
    private static readonly Connection Live = new(Battle, Pc);
    private static readonly Selection Active = new(CaptureState.Pc, [Live]);

    [Fact]
    public void OnlyConfirmedBattleUploadsBufferPlansAndBadPlansDoNotInterruptTheStream()
    {
        byte[] plan = Frame(303, Plan(("enemy_1007_slime", 2, 3, 4)));
        foreach (bool room in new[] { true, false })
        {
            var frames = new Frames(true, room, (_, _, _) => Assert.Fail(), () => Assert.Fail()) { Confirmed = room };
            frames.Reset(true);
            frames.Append(plan[..10], 0);
            Assert.Equal(0, frames.Buffered);
            frames.Append(plan[10..], 1);
        }
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => Active, events.Add);
        capture.Tick(0);
        capture.Tick(250);
        byte[] start = [.. Frame(5, plan), .. Frame(888, plan), .. Frame(303, [0, 1]), .. plan[..10]];
        capture.Accept(new(Battle, true, 1, 2), start, 251);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Plan);
        capture.Accept(new(Battle, true, 2 + (uint)start.Length, 0), [.. plan[10..], .. Frame(355, [])], 252);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.BattleLost);
        Assert.Single(events, e => e.Event.Kind == EventKind.View);
        var row = Assert.Single(Assert.Single(events, e => e.Event.Kind == EventKind.Plan).Event.Preview);
        Assert.Equal((5, 2, 3, 4), ((int)row.Type, (int)row.ActionIndex, (int)row.Count, (int)row.Number));
    }

    [Fact]
    public void DirectionRequiresCorrectTwelveByteHeartbeat()
    {
        foreach (bool up in new[] { false, true })
        {
            int heartbeat = up ? 1 : 2;
            var ids = new List<int>();
            var frames = new Frames(up, false, (id, _, _) => ids.Add(id), () => { });
            frames.Append(Frame(3 - heartbeat, new byte[12]), 0);
            frames.Append(Frame(heartbeat, new byte[11]), 1);
            frames.Append(Frame(317, []), 1);
            Assert.Empty(ids);
            foreach (byte b in Frame(heartbeat, new byte[12])) frames.Append([b], 2);
            frames.Append(Frame(up ? 317 : 306, []), 3);
            Assert.Equal(up ? 317 : 306, Assert.Single(ids));
        }
    }

    [Fact]
    public void AuthenticationAndUnknownUploadsSkipAcrossSegmentsWithoutBuffering()
    {
        var calls = new List<int>();
        var frames = new Frames(true, false, (id, payload, _) =>
        {
            Assert.True(payload.IsEmpty);
            calls.Add(id);
        }, () => Assert.Fail());
        frames.Reset(true);
        byte[] marker = Frame(355, [1, 2]);
        foreach (int id in new[] { 5, 999 })
        {
            var bytes = Frame(id, [.. marker, .. marker]);
            frames.Append(bytes.AsSpan(0, 10), 0);
            Assert.Equal(0, frames.Buffered);
            frames.Append(bytes.AsSpan(10), 0);
            Assert.Empty(calls);
        }
        frames.Append(Frame(327, marker), 0);
        Assert.Equal([327], calls);
        var up = new TcpSide(true, frames, () => { });
        up.Feed(1, true, [], 0);
        up.Feed(100, false, marker, 1);
        Assert.Equal(0, up.Buffered);
        Assert.Equal([327], calls);
    }

    [Fact]
    public void OversizedAuthenticationBodyCannotInjectResyncOrAction()
    {
        var calls = new List<int>();
        var frames = new Frames(true, false, (id, _, _) => calls.Add(id), () => Assert.Fail());
        frames.Reset(true);
        byte[] header = Frame(5, []);
        WriteUInt32BigEndian(header, Frames.MaxBody + 1);
        frames.Append(header, 0);
        byte[] nested = [.. Frame(1, new byte[12]), .. Frame(355, [])];
        frames.Append(nested, 1);
        Assert.Empty(calls);
        Assert.Equal(0, frames.Buffered);
        frames.Append(new byte[Frames.MaxBody + 1 - nested.Length], 2);
        frames.Append(Frame(317, []), 3);
        Assert.Equal([317], calls);
    }

    [Fact]
    public void ReordersDownstreamAcrossWrapAndDeduplicatesRetransmit()
    {
        var calls = new List<byte[]>();
        var side = new TcpSide(false, new(false, false, (_, bytes, _) => calls.Add(bytes.ToArray()),
            () => Assert.Fail()), () => Assert.Fail());
        var bytes = Frame(300, [1, 2, 3, 4]);
        side.Feed(uint.MaxValue - 5, true, [], 0);
        side.Feed(1, false, bytes.AsSpan(6), 10);
        side.Feed(1, false, bytes.AsSpan(6), 11);
        Assert.Equal(6, side.Buffered);
        side.Feed(uint.MaxValue - 4, false, bytes.AsSpan(0, 7), 20);
        side.Feed(uint.MaxValue - 4, false, bytes, 22);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Assert.Single(calls));
        Assert.Equal(0, side.Buffered);
    }

    [Fact]
    public void FullQueueAcceptsRetransmissionAndExtensionThenDeliversOnce()
    {
        var calls = new List<byte[]>();
        var side = new TcpSide(false, new(false, false, (_, bytes, _) => calls.Add(bytes.ToArray()),
            () => Assert.Fail()), () => Assert.Fail());
        byte[] body = [.. Enumerable.Range(0, 129).Select(i => (byte)i)];
        var packet = Frame(300, body);
        side.Feed(0, true, [], 0);
        for (int i = 0; i < 128; i++) side.Feed(9u + (uint)i, false, body.AsSpan(i, 1), 10);
        side.Feed(9, false, body.AsSpan(0, 1), 30);
        Assert.Equal(128, side.Buffered);
        side.Feed(136, false, body.AsSpan(127), 40);
        Assert.Equal(129, side.Buffered);
        Assert.Empty(calls);
        side.Feed(1, false, packet.AsSpan(0, 8), 50);
        side.Feed(1, false, packet, 60);
        Assert.Equal(body, Assert.Single(calls));
        Assert.Equal(0, side.Buffered);
    }

    [Fact]
    public void RetransmissionDoesNotExtendGapDeadlineOrRelaxQueueLimits()
    {
        int lost = 0;
        var side = new TcpSide(false, new(false, false, (_, _, _) => Assert.Fail(), () => Assert.Fail()), () => lost++);
        side.Feed(0, true, [], 0);
        for (uint seq = 2; seq < 130; seq++) side.Feed(seq, false, [1], 10);
        side.Feed(130, false, [1], 20);
        Assert.Equal((1, 0), (lost, side.Buffered));

        side.Reset();
        var data = new byte[Frames.MaxBody + 1];
        side.Feed(0, true, [], 30);
        side.Feed(2, false, data.AsSpan(0, Frames.MaxBody - 1), 40);
        side.Feed(2, false, data.AsSpan(0, Frames.MaxBody), 50);
        side.Feed(2, false, data.AsSpan(0, Frames.MaxBody), 539);
        Assert.Equal((1, Frames.MaxBody), (lost, side.Buffered));
        side.Expire(540);
        Assert.Equal((2, 0), (lost, side.Buffered));

        side.Feed(0, true, [], 550);
        side.Feed(2, false, data.AsSpan(0, Frames.MaxBody), 560);
        side.Feed(2, false, data, 570);
        Assert.Equal((3, 0), (lost, side.Buffered));
    }

    [Fact]
    public void MissingOrConflictingSegmentsInvalidateTheStream()
    {
        int lost = 0;
        var side = new TcpSide(false, new(false, false, (_, _, _) => Assert.Fail(), () => lost++), () => lost++);
        side.Feed(10, true, [], 10);
        side.Feed(17, false, [1], 20);
        side.Expire(519);
        Assert.Equal(0, lost);
        side.Expire(520);
        Assert.Equal(1, lost);
        Assert.Equal(0, side.Buffered);
        side.Feed(10, true, [], 530);
        side.Feed(17, false, [1], 540);
        side.Feed(17, false, [2], 550);
        Assert.Equal(2, lost);
        side.Feed(10, true, [], 560);
        side.Feed(17, false, [99], 570);
        side.Feed(11, false, Frame(300, [1]), 580);
        Assert.Equal(3, lost);
        Assert.Equal(0, side.Buffered);
    }

    private static byte[] Ip(bool up, byte[] data)
    {
        var ip = new byte[40 + data.Length];
        ip[0] = 0x45;
        ip[9] = 6;
        WriteUInt16BigEndian(ip.AsSpan(2), (ushort)ip.Length);
        WriteUInt32BigEndian(ip.AsSpan(12), up ? Battle.Local : Battle.Remote);
        WriteUInt32BigEndian(ip.AsSpan(16), up ? Battle.Remote : Battle.Local);
        WriteUInt16BigEndian(ip.AsSpan(20), up ? Battle.LocalPort : Battle.ServerPort);
        WriteUInt16BigEndian(ip.AsSpan(22), up ? Battle.ServerPort : Battle.LocalPort);
        ip[32] = 0x50;
        data.CopyTo(ip, 40);
        return ip;
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void ParsesDirectTcpRejectsLoopbackAndFragments(bool up)
    {
        var ip = Ip(up, [17]);
        int calls = 0;
        void Receive(Segment s, ReadOnlySpan<byte> data)
        {
            Assert.Equal(Battle, s.Flow);
            Assert.Equal(up, s.Outbound);
            Assert.Equal(17, data[0]);
            calls++;
        }
        Assert.True(Packet.Parse(ip, Packet.Tunnel, Receive));
        Assert.True(Packet.Parse([.. new byte[12], 0x81, 0, 0, 1, 8, 0, .. ip], Packet.Ethernet, Receive));
        Assert.False(Packet.Parse(ip[..^1], Packet.Tunnel, Receive));
        ip[6] = 32;
        Assert.False(Packet.Parse(ip, Packet.Tunnel, Receive));
        ip[6] = 0;
        ip[12] = 127;
        Assert.False(Packet.Parse(ip, Packet.Tunnel, Receive));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void NdisFragmentsUseOnlyDeclaredIpv4LengthAndOriginalFlow()
    {
        var parts = new List<(uint Sequence, int Count)>();
        var fragments = new Fragments((s, body) =>
        {
            Assert.Equal(Battle, s.Flow);
            Assert.False(s.Outbound);
            parts.Add((s.Seq, body.Length));
        });
        static byte[] Record(byte[] payload)
        {
            byte[] record = [.. new byte[12], .. payload];
            WriteUInt32LittleEndian(record.AsSpan(8), (uint)payload.Length);
            return record;
        }
        byte[] packet = Ip(false, [1, 2, 3, 4, 5]);
        void Start() => fragments.Event(1001, Packet.Tunnel | 0x40000000, 1, 0, Record(packet[..42]));
        Start();
        fragments.Event(1001, 0x80000000, 2, 0, Record(packet[42..]));
        fragments.Event(1001, 0x80000000, 1, 0, Record(packet[42..]));
        Assert.Equal([(0u, 2), (2u, 3)], parts);
        Start();
        fragments.Event(1001, 0x80000000, 1, 0, Record(packet[41..]));
        Assert.Equal(3, parts.Count);
        Start();
        fragments.Reset();
        fragments.Event(1001, 0x80000000, 1, 0, Record(packet[42..]));
        Assert.Equal(4, parts.Count);
    }

    [Fact]
    public void ShortConflictsKeepTheConfirmedBattleAndItsPartialFrame()
    {
        var selection = Active;
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(0);
        capture.Tick(250);
        capture.Accept(new(Battle, true, 10, 2), [], 250);
        var fixture = new GameFixture();
        fixture.Scene(3, initial: true);
        capture.Accept(new(Battle, false, 1, 0), Frame(300, fixture.Bytes), 251);
        var opening = Assert.Single(events, e => e.Event.Kind == EventKind.Opening);
        var plan = Frame(303, Plan(("enemy_1007_slime", 2, 3, 4)));
        capture.Accept(new(Battle, true, 11, 0), plan[..10], 252);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.BattleLost);

        selection = new(CaptureState.Conflict, []);
        capture.Tick(500);
        selection = Active;
        capture.Tick(750);
        capture.Tick(1000);
        selection = new(CaptureState.Conflict, []);
        for (long now = 1250; now < 2250; now += 250) capture.Tick(now);
        selection = Active;
        capture.Tick(2250);
        capture.Accept(new(Battle, true, 21, 0), plan[10..], 2251);

        Assert.True(capture.HasDirectConnection);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.BattleLost);
        Assert.Equal(CaptureState.Pc, Assert.Single(events, e => e.Event.Kind == EventKind.Status).Event.Status);
        var resumed = Assert.Single(events, e => e.Event.Kind == EventKind.Plan);
        Assert.Equal(opening.Generation, resumed.Generation);
        Assert.Equal(opening.Sequence + 1, resumed.Sequence);
    }

    [Fact]
    public void ContinuousConflictLosesTheBattleOnceAt1500Milliseconds()
    {
        var selection = Active;
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(0);
        capture.Tick(250);
        selection = new(CaptureState.Conflict, []);
        for (long now = 500; now < 1750; now += 250) capture.Tick(now);
        capture.Tick(1900);
        capture.Tick(1999);
        Assert.True(capture.HasDirectConnection);
        Assert.Equal(CaptureState.Pc, Assert.Single(events).Event.Status);

        capture.Tick(2000);
        capture.Tick(2250);
        Assert.False(capture.HasDirectConnection);
        Assert.Equal(2000, Assert.Single(events, e => e.Event.Kind == EventKind.BattleLost).Timestamp);
        Assert.Equal(2000, Assert.Single(events, e => e.Event.Status == CaptureState.Conflict).Timestamp);
    }

    [Fact]
    public void OnlyFullConnectionReplacementRestartsTheDataDeadline()
    {
        var selection = Active;
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(0);
        var room = Live with { Flow = Battle with { ServerPort = 6001 } };
        selection = new(CaptureState.Pc, [Live, room]);
        capture.Tick(250);
        selection = new(CaptureState.Pc, [room]);
        capture.Tick(500);
        selection = Active;
        capture.Tick(750);
        Assert.Equal([CaptureState.Pc, CaptureState.Waiting, CaptureState.Pc],
            events.Where(e => e.Event.Kind == EventKind.Status).Select(e => e.Event.Status));
    }

    [Fact]
    public void SynOnReusedMidstreamTupleDiscardsEarlyBytesBeforeNewOwnerLookup()
    {
        var selection = Active;
        var events = new List<Envelope>();
        var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(0);
        capture.Accept(new(Battle, false, 1, 0), [1], 2);
        Assert.Equal(1, capture.DeferredBytes);
        selection = new(CaptureState.Waiting, []);
        capture.Accept(new(Battle, true, 100, 2), [], 3);
        Assert.False(capture.HasDirectConnection);
        Assert.Equal(0, capture.DeferredBytes);
        Assert.Contains(events, f => f.Event.Kind == EventKind.BattleLost);
    }

    [Theory]
    [InlineData("Arknights", CaptureState.Pc)]
    [InlineData("MuMuNxDevice", CaptureState.Emulator)]
    [InlineData("MuMuVMHeadless", CaptureState.Emulator)]
    [InlineData("Ld9BoxHeadless", CaptureState.Emulator)]
    [InlineData("LdBoxHeadless", CaptureState.Emulator)]
    public void OnlyNamedOwnersWithActiveDirectFlowsCount(string name, CaptureState kind)
    {
        Assert.Equal(kind, TcpOwners.Target(name));
        Assert.Null(TcpOwners.Target("other"));
        var idle = new Connection(Battle with { ServerPort = 443 }, Pc with { Pid = 43 });
        Assert.Equal(CaptureState.Pc, TcpOwners.Select([Live, idle]).State);
        var room = new Connection(Battle with { ServerPort = 6009 }, Pc);
        Assert.Equal(2, TcpOwners.Select([room, Live]).Active.Length);
        Assert.Equal(CaptureState.Conflict, TcpOwners.Select([room with { Owner = idle.Owner }, Live]).State);
        Assert.Empty(TcpOwners.Select([Live, new(Battle with { ServerPort = 6103 }, Pc)]).Active);
    }

    [Theory]
    [InlineData(5555)] [InlineData(5037)] [InlineData(16384)]
    public void AdbDoesNotTriggerProxyOrJoinGame(ushort port)
    {
        var loop = Battle with { Local = 0x7f000001, Remote = 0x7f000001, ServerPort = port };
        Assert.Equal(CaptureState.Waiting, TcpOwners.Select([new(loop, Pc)]).State);
        Assert.Equal(CaptureState.Proxy, TcpOwners.Select([new(loop with { ServerPort = 1111 }, Pc)]).State);
        Assert.Empty(TcpOwners.Select([new(Battle with { LocalPort = port }, Pc)]).Active);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void BattleOpeningInsideLookupThrottleUsesFreshTupleProof(bool observedSyn, bool room)
    {
        var battle = Live with { Flow = Battle with { ServerPort = 6101 } };
        var lobby = new Connection(Battle with { ServerPort = 6009 }, Pc);
        var selection = TcpOwners.Select(room ? [lobby] : []);
        var events = new List<Envelope>();
        var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(0);
        capture.Tick(250);
        if (observedSyn) selection = TcpOwners.Select(room ? [lobby, battle] : [battle]);
        capture.Accept(new(battle.Flow, true, 10, 2), [], 251);
        selection = TcpOwners.Select(room ? [lobby, battle] : [battle]);
        var opening = new GameFixture();
        opening.Scene(3, initial: true, stage: "act3autochess_m01", boss: "boss_2");
        var packet = Frame(300, opening.Bytes);
        capture.Accept(new(battle.Flow, false, 300, 0), packet.AsSpan(0, 13), 258);
        capture.Accept(new(battle.Flow, false, 313, 0), packet.AsSpan(13), 260);
        Assert.Equal(0, capture.DeferredBytes);
        var frame = Assert.Single(events, x => x.Event.Kind == EventKind.Opening);
        Assert.Equal("desert_crates", PassiveEnemyCatalog.MapId(frame.Event));
        Assert.Equal(260, frame.Timestamp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoomAloneOrConflictingProcessCannotAdmitBattleBytes(bool conflict)
    {
        var lobby = new Connection(Battle with { ServerPort = 6009 }, Pc);
        var selection = TcpOwners.Select([lobby]);
        var events = new List<Envelope>();
        var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(0);
        capture.Tick(250);
        capture.Accept(new(Battle, true, 10, 2), [], 251);
        if (conflict) selection = TcpOwners.Select([lobby, Live with { Owner = Pc with { Started = 200 } }]);
        var opening = new GameFixture();
        opening.Scene(3, initial: true);
        capture.Accept(new(Battle, false, 300, 0), Frame(300, opening.Bytes), 255);
        Assert.Equal(0, capture.DeferredBytes);
        selection = Active;
        capture.Tick(600);
        capture.Tick(900);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Opening);
    }

    [Fact]
    public void FirstPacketRefreshesOnceAndWaitsForSecondOwnerCheck()
    {
        int calls = 0;
        var received = new List<Envelope>();
        var selection = new Selection(CaptureState.Waiting, []);
        var capture = new DirectCapture(() => { calls++; return selection; }, received.Add);
        capture.Tick(0);
        var open = new GameFixture();
        open.Scene(3, initial: true);
        var bytes = Frame(300, open.Bytes);
        var packet = new Segment(Battle, false, 11, 0);
        capture.Accept(packet, bytes, 40);
        capture.Accept(packet, bytes, 41);
        Assert.Equal(2, calls);
        Assert.Equal(0, capture.DeferredBytes);
        selection = Active;
        capture.Accept(packet, bytes, 80);
        Assert.Equal(3, calls);
        Assert.Equal(bytes.Length, capture.DeferredBytes);
        capture.Tick(329);
        Assert.DoesNotContain(received, e => e.Event.Kind == EventKind.Opening);
        capture.Tick(330);
        Assert.Equal(0, capture.DeferredBytes);
        var opened = Assert.Single(received, e => e.Event.Kind == EventKind.Opening);
        Assert.Equal(80, opened.Timestamp);
        Assert.Equal(2, opened.Event.Seat);
    }

    [Theory]
    [InlineData("expire")] [InlineData("overflow")] [InlineData("reuse")] [InlineData("conflict")]
    public void EarlyDataCannotSurviveLossOfProof(string reason)
    {
        var selection = Active;
        var events = new List<Envelope>();
        var capture = new DirectCapture(() => selection, events.Add);
        capture.Tick(1);
        capture.Accept(new(Battle, true, 0, 0), Frame(5, new byte[32]), 5);
        Assert.Equal(0, capture.DeferredBytes);
        var fixture = new GameFixture();
        fixture.Scene(3, initial: true);
        capture.Accept(new(Battle, false, 1, 0), Frame(300, fixture.Bytes), 10);
        if (reason == "overflow") capture.Accept(new(Battle, false, 100, 0), new byte[Frames.MaxBody], 20);
        if (reason == "reuse") selection = new(CaptureState.Pc, [Live with { Owner = Pc with { Started = 200 } }]);
        if (reason == "conflict") selection = new(CaptureState.Conflict, []);
        capture.Tick(reason == "expire" ? 510 : 251);
        Assert.Equal(0, capture.DeferredBytes);
        Assert.Contains(events, e => e.Event.Kind == EventKind.BattleLost);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Opening);
    }
}
