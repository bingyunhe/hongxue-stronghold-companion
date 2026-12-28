using System.ComponentModel;
using System.Net.Sockets;
using HongxueCompanion.CaptureHelper;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;
using static HongxueCompanion.Tests.Services.PassiveCapture.GameFixture;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class LoopbackTests
{
    private static readonly Owner Pc = new(123, 100, "Arknights.exe", CaptureState.Pc);
    private static readonly Flow Lobby = new(0x7f000001, 49999, 0x7f000001, 7890);
    private static readonly Flow Battle = Lobby with { LocalPort = 50000 };
    private static readonly Flow Direct = new(0x0a000001, 55000, 0xc0000201, 6100);

    [Fact]
    public void BossDamageCannotProveAChannelOrExposeUnconfirmedUploads()
    {
        var probe = new LoopbackProbe();
        foreach (int id in new[] { 310, 344, 348, 366 }) Assert.False(probe.Accept(false, 18, id));
        Assert.Null(probe.Room);
        var bodies = new List<int>();
        var uploads = new Frames(true, false, (_, b, _) => bodies.Add(b.Length), () => { }, probe);
        uploads.Reset(true);
        Assert.True(probe.Accept(true, 1, 5));
        uploads.Append(Frame(341, [1, 2]), 1);
        Assert.True(probe.Accept(false, 100, 302));
        probe.Verified = true;
        uploads.Append(Frame(341, [1, 2]), 2);
        Assert.Empty(bodies);
        uploads.Confirmed = true;
        uploads.Append(Frame(341, [1, 2]), 3);
        Assert.Equal([2], bodies);
        var room = new LoopbackProbe();
        Assert.True(room.Accept(false, 100, 802));
        room.Verified = true;
        Assert.False(room.Accept(true, 12, 341));
    }

    private sealed class Reader : ILoopbackReader
    {
        public readonly Queue<byte[]> Packets = [];
        public bool Closed;
        public bool Denied;
        public int Read(Span<byte> packet)
        {
            Assert.False(Closed);
            if (Denied) throw new SocketException((int)SocketError.AccessDenied);
            if (!Packets.TryDequeue(out var data)) return 0;
            data.CopyTo(packet);
            return data.Length;
        }
        public void Dispose() => Closed = true;
    }

    private static byte[] Ip(Flow flow, bool up, byte[] body, uint seq = 10, byte flags = 16)
    {
        var ip = new byte[40 + body.Length];
        ip[0] = 0x45;
        ip[9] = 6;
        WriteUInt16BigEndian(ip.AsSpan(2), (ushort)ip.Length);
        WriteUInt32BigEndian(ip.AsSpan(12), up ? flow.Local : flow.Remote);
        WriteUInt32BigEndian(ip.AsSpan(16), up ? flow.Remote : flow.Local);
        WriteUInt16BigEndian(ip.AsSpan(20), up ? flow.LocalPort : flow.ServerPort);
        WriteUInt16BigEndian(ip.AsSpan(22), up ? flow.ServerPort : flow.LocalPort);
        WriteUInt32BigEndian(ip.AsSpan(24), seq);
        ip[32] = 0x50;
        ip[33] = flags;
        body.CopyTo(ip, 40);
        return ip;
    }

    [Fact]
    public void PlanCannotIdentifyLoopbackAndOnlyVerifiedBattleDecodesSegments()
    {
        byte[] plan = Frame(303, Plan(("enemy_1007_slime", 2, 3, 4)));
        var probe = new LoopbackProbe();
        Assert.False(probe.Accept(true, plan.Length - 8, 303));
        Assert.Null(probe.Room);
        var reader = new Reader();
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => TcpOwners.Select([new(Battle, Pc)]), events.Add, _ => reader);
        byte[] first = [.. Frame(5, []), .. plan];
        reader.Packets.Enqueue(Ip(Battle, true, first, 0));
        reader.Packets.Enqueue(Ip(Battle, false, Open(), 0));
        capture.Tick(0);
        capture.Tick(50);
        Assert.Single(events, e => e.Event.Kind == EventKind.Opening);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Plan);
        reader.Packets.Enqueue(Ip(Battle, true, plan[..11], (uint)first.Length));
        reader.Packets.Enqueue(Ip(Battle, true, plan[11..], (uint)first.Length + 11));
        capture.Tick(100);
        Assert.Single(events, e => e.Event.Kind == EventKind.Plan);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.BattleLost);
    }

    private static byte[] Open()
    {
        var f = new GameFixture();
        f.Scene(3, initial: true, stage: "act3autochess_m01");
        return Frame(300, f.Bytes);
    }

    private static byte[] Room()
    {
        var f = new GameFixture();
        f.Zero(11); f.Text(); f.Text("mode_single_funny"); f.N(0); f.Text(); f.N(0);
        return Frame(802, f.Bytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExactOwnedTupleOverridesPortHeuristicsOnlyOnLoopback(bool up)
    {
        var flow = new Flow(0x7f123456, 6001, 0x7ffffffe, 6101);
        var bytes = Ip(flow, up, [3, 4]);
        int calls = 0;
        void Receive(Segment segment, ReadOnlySpan<byte> payload)
        {
            calls++;
            Assert.Equal(up, segment.Outbound);
            Assert.Equal(flow, segment.Flow);
            Assert.Equal([3, 4], payload.ToArray());
        }
        bool Owned(Flow f) => f == flow;
        Assert.True(Packet.ParseLoopback(bytes, Owned, Receive));
        Assert.False(Packet.Parse(bytes, Packet.Tunnel, Receive));
        Assert.False(Packet.ParseLoopback(bytes, _ => true, Receive));
        Assert.False(Packet.ParseLoopback(Ip(flow with { LocalPort = 50001 }, up, []), Owned, Receive));
        Assert.False(Packet.ParseLoopback(Ip(Direct, up, []), f => f == Direct, Receive));
        Assert.False(Packet.ParseLoopback(bytes[..^1], Owned, Receive));
        bytes[6] = 32;
        Assert.False(Packet.ParseLoopback(bytes, Owned, Receive));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SplitProxyPrefixesHeartbeatAndIndependentChannels(int proxy)
    {
        var reader = new Reader();
        var events = new List<Envelope>();
        var selection = TcpOwners.Select([new(Lobby, Pc), new(Battle, Pc)]);
        using var capture = new DirectCapture(() => selection, events.Add, _ => reader);
        byte[] request = proxy switch
        {
            1 => [5, 1, 0, 5, 1, 0, 3, 3, 97, 98, 99, 23, 212],
            2 => "CONNECT localhost:6101 HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray(),
            3 => [5, 1, 2, 1, 1, 0, 1, 0, 5, 1, 0, 4, .. new byte[18]],
            _ => []
        };
        byte[] response = proxy switch
        {
            1 => [5, 0, 5, 0, 0, 1, .. new byte[6]],
            2 => "HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(),
            3 => [5, 2, 1, 0, 5, 0, 0, 3, 1, 97, 0, 1],
            _ => []
        };
        byte[] upload = [.. request, .. Frame(5, [.. Frame(355, []), .. Frame(317, [])]), .. Frame(1, new byte[12])];
        byte[] download = [.. response, .. Frame(2, new byte[12]), .. Open()];
        for (int i = 0; i < upload.Length; i++) reader.Packets.Enqueue(Ip(Battle, true, [upload[i]], (uint)i));
        reader.Packets.Enqueue(Ip(Battle, false, download[..2], 0));
        reader.Packets.Enqueue(Ip(Battle, false, download[2..], 2));
        reader.Packets.Enqueue(Ip(Battle, false, download[2..], 2));
        reader.Packets.Enqueue(Ip(Lobby, false, Room()));
        capture.Tick(0);
        capture.Tick(50);
        Assert.False(capture.HasDirectConnection);
        Assert.Equal(0, capture.DeferredBytes);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.View);
        var open = Assert.Single(events, e => e.Event.Kind == EventKind.Opening);
        var room = Assert.Single(events, e => e.Event.Kind == EventKind.Bans);
        Assert.NotEqual(open.Generation, room.Generation);
        Assert.Equal("极速模拟", PassiveEnemyCatalog.Mode(room.Event));
        Assert.Equal("desert_crates", PassiveEnemyCatalog.MapId(open.Event));
        Assert.Equal(CaptureState.LoopbackPc, events.Last(e => e.Event.Kind == EventKind.Status).Event.Status);
        foreach (var frame in events)
        {
            var bytes = CaptureContract.Encode(frame);
            Assert.Equal(-1, bytes.AsSpan().IndexOf("discard-example"u8));
            var copy = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
            Assert.Equal(frame.Event.Kind, copy.Event.Kind);
            Assert.Equal(frame.Event.Status, copy.Event.Status);
        }
        reader.Packets.Enqueue(Ip(Battle, false, [], flags: 1));
        capture.Tick(100);
        Assert.Single(events, e => e.Event.Kind == EventKind.BattleLost);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.RoomLost);
        selection = TcpOwners.Select([]);
        capture.Tick(350);
        Assert.Single(events, e => e.Event.Kind == EventKind.RoomLost);
        Assert.True(reader.Closed);
    }

    [Fact]
    public void EmulatorOnLowProxyPortDecodesAllBattleFramesAndDropsStateOnReadDenial()
    {
        var emulator = new Owner(46, 210, "MuMuNxDevice.exe", CaptureState.Emulator);
        var flow = Battle with { ServerPort = 1080, Local = 0x7f030405, Remote = 0x7f030405 };
        var reader = new Reader();
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => TcpOwners.Select([new(flow, emulator)]), events.Add, address =>
        {
            Assert.Equal(flow.Local, address);
            return reader;
        });
        var scene = new GameFixture();
        scene.Scene(3);
        var player = new GameFixture();
        player.Player(2, 18);
        var move = new GameFixture();
        move.Move(2);
        var buy = Frame(354, [0, 0, 0, 0, 0, 0, 1, .. player.Bytes]);
        reader.Packets.Enqueue(Ip(flow, true, Frame(317, [])));
        reader.Packets.Enqueue(Ip(flow, false, [.. buy, .. Open(), .. Frame(302, scene.Bytes),
            .. Frame(306, player.Bytes), .. Frame(328, move.Bytes)]));
        capture.Tick(0);
        Assert.Equal([EventKind.Purchase, EventKind.Opening, EventKind.Scene, EventKind.Preparation, EventKind.Movement],
            events.Where(e => e.Event.Kind != EventKind.Status).Select(e => e.Event.Kind));
        Assert.Contains(events, e => e.Event.Status == CaptureState.LoopbackEmulator);
        reader.Denied = true;
        capture.Tick(50);
        Assert.True(reader.Closed);
        Assert.Equal(EventKind.BattleLost, events[^2].Event.Kind);
        Assert.Equal(CaptureState.Proxy, events[^1].Event.Status);
    }

    [Fact]
    public void FirstTlsByteAfterConnectIsRejectedWithoutBuffering()
    {
        bool lost = false;
        var frames = new Frames(false, false, (_, _, _) => Assert.Fail(), () => lost = true, new());
        frames.Append("HTTP/1.1 200 Connected\r\n\r\n"u8, 0);
        Assert.False(lost);
        frames.Append([22], 1);
        Assert.True(lost);
        Assert.Equal(0, frames.Buffered);
    }

    [Fact]
    public void UnownedTupleCannotBorrowTheRoomAndRejectionNeverCrossesAConnectionBoundary()
    {
        var reader = new Reader();
        var events = new List<Envelope>();
        var selection = TcpOwners.Select([new(Lobby, Pc)]);
        using var capture = new DirectCapture(() => selection, events.Add, _ => reader);
        reader.Packets.Enqueue(Ip(Lobby, false, Room()));
        reader.Packets.Enqueue(Ip(Battle, false, Open()));
        capture.Tick(0);
        Assert.Single(events, e => e.Event.Kind == EventKind.Bans);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Opening);
        selection = TcpOwners.Select([new(Lobby, Pc), new(Battle, Pc)]);
        reader.Packets.Enqueue(Ip(Battle, false, [22, 3, 1]));
        reader.Packets.Enqueue(Ip(Battle, false, Open(), 13));
        capture.Tick(100);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Opening);
        selection = TcpOwners.Select([new(Lobby, Pc)]);
        capture.Tick(400);
        selection = TcpOwners.Select([new(Lobby, Pc), new(Battle, Pc)]);
        reader.Packets.Enqueue(Ip(Battle, false, Open()));
        capture.Tick(450);
        Assert.Single(events, e => e.Event.Kind == EventKind.Opening);
    }

    [Fact]
    public void NoiseNeverResynchronizesEvenWithEmbeddedValidGameFrames()
    {
        byte[][] noise = [[22, 3, 3], "GET / HTTP/1.1\r\n\r\n"u8.ToArray(), "HTTP/1.1 403 Forbidden\r\n\r\n"u8.ToArray(),
            [5, 255], Frame(1, new byte[12]), Frame(2, new byte[11]), Frame(300, [1]),
            [.. "HTTP/1.1 200 OK\r\n"u8, .. new byte[1024], 13, 10, 13, 10],
            [.. "HTTP/1.0 200 OK\r\n\r\n"u8, 22, 3, 1]];
        foreach (var bytes in noise)
        {
            var reader = new Reader();
            var events = new List<Envelope>();
            using var capture = new DirectCapture(() => TcpOwners.Select([new(Battle, Pc)]), events.Add, _ => reader);
            reader.Packets.Enqueue(Ip(Battle, false, [.. bytes, .. Open()]));
            capture.Tick(0);
            reader.Packets.Enqueue(Ip(Battle, false, Open(), (uint)(10 + bytes.Length + Open().Length)));
            capture.Tick(300);
            Assert.Equal(CaptureState.Proxy, Assert.Single(events).Event.Status);
            Assert.Equal(0, capture.DeferredBytes);
        }
    }

    [Fact]
    public void OnlyOneOwnerMayUseNonAdbProxyAndDirectWinsForThatOwner()
    {
        var other = Pc with { Pid = 456 };
        Assert.Equal(CaptureState.Conflict, TcpOwners.Select([new(Lobby, Pc), new(Battle, other)]).State);
        Assert.Equal(CaptureState.Conflict, TcpOwners.Select([new(Direct, Pc), new(Battle, other)]).State);
        foreach (ushort adb in new ushort[] { 5037, 5555, 5557, 7555, 16384, 16416, 21503 })
        {
            Assert.Equal(CaptureState.Waiting, TcpOwners.Select([new(Lobby with { ServerPort = adb }, Pc)]).State);
            Assert.Equal(CaptureState.Waiting, TcpOwners.Select([new(Battle with { LocalPort = adb }, Pc)]).State);
        }
        var flow = Lobby with { Remote = 0x7f000002 };
        var listeners = new Dictionary<uint, Reader>();
        var selection = TcpOwners.Select([new(Direct, Pc), new(flow, Pc)]);
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => selection, events.Add, addr => listeners[addr] = new());
        capture.Tick(0);
        Assert.True(capture.HasDirectConnection);
        Assert.Empty(listeners);
        selection = TcpOwners.Select([new(flow, Pc)]);
        capture.Tick(250);
        Assert.Equal([flow.Local, flow.Remote], listeners.Keys.Order());
        listeners[flow.Local].Packets.Enqueue(Ip(flow, false, Open()));
        capture.Tick(300);
        Assert.Single(events, e => e.Event.Kind == EventKind.Opening);
        selection = TcpOwners.Select([new(Direct, Pc)]);
        capture.Tick(600);
        Assert.True(capture.HasDirectConnection);
        Assert.All(listeners.Values, r => Assert.True(r.Closed));
        Assert.Equal(CaptureState.Pc, events.Last().Event.Status);
    }

    [Fact]
    public void ReusedPidDropsFirstPacketAndRebindsBeforeAcceptingNewData()
    {
        var readers = new List<Reader> { new(), new() };
        var events = new List<Envelope>();
        int lookups = 0, bound = 0;
        using var capture = new DirectCapture(() => TcpOwners.Select([new(Battle, Pc with { Started = ++lookups == 1 ? 100 : 200 })]),
            events.Add, _ => readers[bound++]);
        readers[0].Packets.Enqueue(Ip(Battle, false, Open()));
        capture.Tick(0);
        Assert.True(readers[0].Closed);
        Assert.DoesNotContain(events, e => e.Event.Kind == EventKind.Opening);
        readers[1].Packets.Enqueue(Ip(Battle, false, Open()));
        capture.Tick(100);
        Assert.Single(events, e => e.Event.Kind == EventKind.Opening);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RawSocketRejectionIsLocalToTheProxy(int failure)
    {
        var events = new List<Envelope>();
        int binds = 0;
        var reader = new Reader { Denied = true };
        var selection = TcpOwners.Select([new(Battle, Pc)]);
        using var capture = new DirectCapture(() => selection, events.Add, _ =>
        {
            binds++;
            return failure switch
            {
                0 => throw new SocketException((int)SocketError.AccessDenied),
                1 => throw new Win32Exception(5),
                2 => throw new UnauthorizedAccessException(),
                _ => reader
            };
        });
        capture.Tick(0);
        capture.Tick(500);
        Assert.Equal(1, binds);
        Assert.Equal(CaptureState.Proxy, Assert.Single(events).Event.Status);
        var fallback = new PassiveStatus(CaptureState.Proxy, 0, null, null, ViewOwnership.Unknown);
        Assert.Contains("进程代理", fallback.Summary);
        Assert.Contains("虚拟网卡", fallback.Summary);
        selection = TcpOwners.Select([new(Direct, Pc)]);
        capture.Tick(1000);
        Assert.True(capture.HasDirectConnection);
        Assert.Equal(CaptureState.Pc, events.Last().Event.Status);
    }
}
