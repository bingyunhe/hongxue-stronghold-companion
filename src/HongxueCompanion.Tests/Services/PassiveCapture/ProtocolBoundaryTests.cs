using System.Text;
using HongxueCompanion.CaptureHelper;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;
using static HongxueCompanion.Tests.Services.PassiveCapture.GameFixture;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class ProtocolBoundaryTests
{
    private static readonly CaptureEvent View = new(EventKind.View);
    private static readonly CaptureEvent SceneEvent = new(EventKind.Scene, View: ViewOwnership.Own, Seat: 1, Round: new(3, 3));
    private static readonly CaptureEvent Opening = SceneEvent with { Kind = EventKind.Opening };
    private static readonly CaptureEvent Movement = new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1);

    private static byte[] Encode(CaptureEvent value) => CaptureContract.Encode(new(1, 1, 0, value));

    private static Task<Envelope> Read(byte[] bytes) =>
        CaptureContract.ReadAsync(new MemoryStream(bytes), default).AsTask();

    private static Task Reject(byte[] bytes) => Assert.ThrowsAsync<InvalidDataException>(() => Read(bytes));

    private static async Task RejectHeader(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(stream, default).AsTask());
        Assert.Equal(32, stream.Position);
    }

    [Fact]
    public async Task VersionIsCheckedIndependentlyOfEventKind()
    {
        foreach (ushort version in new ushort[] { 0, 1, 2, 3, 4, 65535 })
        {
            var bytes = Encode(View);
            WriteUInt16LittleEndian(bytes, version);
            Assert.Equal(4, ReadUInt16LittleEndian(bytes.AsSpan(2)));
            if (version == 3) Assert.Equal(EventKind.View, (await Read(bytes)).Event.Kind);
            else await RejectHeader(bytes);
        }
    }

    [Fact]
    public async Task PieceDirectionIsWhitelistedOnBothSidesOfPipe()
    {
        foreach (byte direction in new byte[] { 0, 1, 2, 3, 255 })
        {
            var piece = new Piece(42, 0x30005, [400], direction);
            var bytes = Encode(Movement with { Pieces = [piece] });
            Assert.Equal(direction, bytes[CaptureContract.HeaderSize + 13]);
            Assert.Equal(piece, Assert.Single((await Read(bytes)).Event.Pieces));
        }
        var valid = Encode(Movement with { Pieces = [new(42, 0x30005)] });
        for (byte direction = 4; direction < byte.MaxValue; direction++)
        {
            Assert.Throws<InvalidDataException>(() => Encode(Movement with { Pieces = [new(42, 0x30005, Direction: direction)] }));
            valid[CaptureContract.HeaderSize + 13] = direction;
            await Reject(valid);
        }
    }

    [Fact]
    public async Task BadHeaderStopsBeforePayloadAndCountersRetainAllBits()
    {
        foreach (ushort kind in new ushort[] { 0, 65535 })
        {
            var bytes = Encode(View);
            WriteUInt16LittleEndian(bytes.AsSpan(2), kind);
            await RejectHeader(bytes);
        }
        foreach (int length in new[] { 8, int.MinValue, int.MaxValue })
        {
            var bytes = Encode(View);
            WriteInt32LittleEndian(bytes.AsSpan(4), length);
            await RejectHeader(bytes);
        }
        var maximum = Encode(View);
        foreach (int offset in new[] { 8, 16, 24 })
        {
            var bytes = Encode(View);
            WriteInt64LittleEndian(bytes.AsSpan(offset), -1);
            await RejectHeader(bytes);
            WriteInt64LittleEndian(maximum.AsSpan(offset), long.MaxValue);
        }
        var result = await Read(maximum);
        Assert.Equal((long.MaxValue, long.MaxValue, long.MaxValue), (result.Generation, result.Sequence, result.Timestamp));
    }

    [Fact]
    public async Task EveryShortPrefixEndsEarlyAndConsecutiveFramesAreReadSeparately()
    {
        var view = Encode(View);
        Assert.Equal(46, view.Length);
        for (int i = 0; i < view.Length; i++)
            await Assert.ThrowsAsync<EndOfStreamException>(() => Read(view[..i]));

        using var stream = new MemoryStream([.. view, .. Encode(SceneEvent)]);
        Assert.Equal(EventKind.View, (await CaptureContract.ReadAsync(stream, default)).Event.Kind);
        Assert.Equal(46, stream.Position);
        Assert.Equal(EventKind.Scene, (await CaptureContract.ReadAsync(stream, default)).Event.Kind);
        Assert.Equal(stream.Length, stream.Position);
        await Assert.ThrowsAsync<EndOfStreamException>(() => CaptureContract.ReadAsync(stream, default).AsTask());
    }

    [Fact]
    public async Task MissingPayloadFieldsAndTrailingBytesHaveDistinctErrors()
    {
        var shortFrame = Encode(View)[..41];
        WriteInt32LittleEndian(shortFrame.AsSpan(4), 9);
        await Assert.ThrowsAsync<EndOfStreamException>(() => Read(shortFrame));
        byte[] extra = [.. Encode(View), 0];
        WriteInt32LittleEndian(extra.AsSpan(4), 15);
        await Reject(extra);
    }

    private static CaptureEvent FullScene(int presets) => SceneEvent with
    {
        Pieces = [.. Enumerable.Range(0, 128).Select(i => new Piece((ushort)i, 0))],
        Equips = [.. Enumerable.Range(0, 128).Select(i => new StoredEquipment(312, -i))],
        Preview = [.. Enumerable.Repeat(new SpawnPreview(1, 0, 0, 1, 1), 255)],
        Effects = [.. Enumerable.Repeat(new MatchEffect(0, 1), 128)],
        Escaped = [new(0, 1)],
        TeammatePresets = [.. Enumerable.Range(0, presets).Select(i => new PresetCount((ushort)i, 1))]
    };

    [Fact]
    public async Task Exactly4096PayloadBytesRoundTripWithoutTruncation()
    {
        var scene = FullScene(37);
        var bytes = Encode(scene);
        Assert.Equal(4128, bytes.Length);
        Assert.Equal(4096, ReadInt32LittleEndian(bytes.AsSpan(4)));
        var copy = (await Read(bytes)).Event;
        Assert.Equal(scene.Pieces.ToArray(), copy.Pieces);
        Assert.Equal(scene.Equips.ToArray(), copy.Equips);
        Assert.Equal(scene.Preview.ToArray(), copy.Preview);
        Assert.Equal(scene.Effects.ToArray(), copy.Effects);
        Assert.Equal(scene.Escaped.ToArray(), copy.Escaped);
        Assert.Equal(scene.TeammatePresets.ToArray(), copy.TeammatePresets);
    }

    [Fact]
    public void EncoderRejectsOneExtraByteAndCannotNarrow256Pieces()
    {
        // Replace one three-byte preset with a four-byte escape.
        var oversized = FullScene(36) with { Escaped = [new(0, 1), new(1, 1)] };
        Assert.Throws<InvalidDataException>(() => Encode(oversized));
        var many = SceneEvent with { Pieces = [.. Enumerable.Repeat(new Piece(1, 0), 256)] };
        Assert.Throws<OverflowException>(() => Encode(many));
    }

    [Fact]
    public async Task CommonFieldsRejectUndefinedCodesOrphanPhaseAndNonBinaryFlags()
    {
        foreach (var (offset, value) in new[] { (32, 16), (33, 3), (34, 5), (35, 16), (36, 3), (40, 2), (41, 2), (45, 2) })
        {
            var bytes = Encode(View);
            bytes[offset] = (byte)value;
            await Reject(bytes);
        }
    }

    [Fact]
    public async Task EachEventRequiresItsOwnFieldsAndRejectsForeignFields()
    {
        foreach (var invalid in new CaptureEvent[]
        {
            new(EventKind.Status), View with { Status = CaptureState.Pc },
            new(EventKind.RoomLost, Pools: new(1, 2, 3)), new(EventKind.BattleLost, Round: new(1, null)),
            new(EventKind.Bans), new(EventKind.Movement),
            new(EventKind.Preparation, View: ViewOwnership.Own, Seat: 1, Round: new(1, null))
        }) await Reject(Encode(invalid));

        foreach (var valid in new CaptureEvent[] { new(EventKind.Status, CaptureState.Pc), new(EventKind.Bans, Bans: []), Movement })
            Assert.Equal(valid.Kind, (await Read(Encode(valid))).Event.Kind);
    }

    [Fact]
    public async Task EvenEmptyPersonalCollectionsRequireOwnViewAndSeat()
    {
        var spectator = SceneEvent with { View = ViewOwnership.Spectating };
        Assert.Equal(ViewOwnership.Spectating, (await Read(Encode(spectator))).Event.View);
        foreach (var invalid in new[]
        {
            spectator with { Pieces = [] }, spectator with { Equips = [] },
            spectator with { MatchBonds = [] }, spectator with { Effects = [] },
            SceneEvent with { Seat = 0, Pieces = [] }
        }) await Reject(Encode(invalid));

        var pieces = (await Read(Encode(SceneEvent with { Pieces = [] }))).Event.Pieces;
        Assert.False(pieces.IsDefault);
        Assert.Empty(pieces);
    }

    [Fact]
    public async Task ShopAccepts32SlotsAndOnlyBinaryFrozenFlags()
    {
        static byte[] Shop(int size) => Encode(SceneEvent with
        {
            Economy = new(9, 2, 0, 4, [.. Enumerable.Range(0, size).Select(i => new ShopSlot((byte)i, 1, 42, false))])
        });
        var bytes = Shop(32);
        var slots = (await Read(bytes)).Event.Economy!.Slots;
        Assert.Equal(32, slots.Length);
        Assert.Equal(31, slots[^1].Slot);
        await Reject(Shop(33));
        bytes[46] = 2;
        await Reject(bytes);
    }

    [Fact]
    public async Task EquipmentBudgetSpansPiecesAndStorageStopsAtMinus127()
    {
        static Piece Equipped(int count) => new(1, 0, [.. Enumerable.Repeat((ushort)312, count)]);
        var pair = SceneEvent with { Pieces = [Equipped(64), Equipped(64)] };
        Assert.Equal(128, (await Read(Encode(pair))).Event.Pieces.Sum(p => p.Equipment.Length));
        await Reject(Encode(pair with { Pieces = [Equipped(64), Equipped(65)] }));
        var stored = SceneEvent with { Equips = [new(427, -127)] };
        Assert.Equal(-127, Assert.Single((await Read(Encode(stored))).Event.Equips).Position);
        await Reject(Encode(SceneEvent with { Equips = [new(427, -128)] }));
    }

    [Fact]
    public async Task ZeroBasedBansAndUniqueOneBasedBondsKeepFullLayerCounts()
    {
        var value = Opening with { Bans = [0, 25], MatchBonds = [new(1, true, 65535, 1), new(26, false, 0, 0)] };
        var copy = (await Read(Encode(value))).Event;
        Assert.Equal(value.Bans.ToArray(), copy.Bans);
        Assert.Equal(value.MatchBonds.ToArray(), copy.MatchBonds);
        await Reject(Encode(value with { Bans = [0, 26] }));
        foreach (byte id in new byte[] { 1, 27 })
            await Reject(Encode(value with { MatchBonds = [value.MatchBonds[0], new(id, false, 0, 0)] }));
    }

    [Fact]
    public async Task FifteenForecastsPreserveOrderAndRequireValidRoundsAndTypes()
    {
        byte last = (byte)CaptureContract.Training.Length;
        var value = Opening with { Waves = [.. Enumerable.Range(1, 15).Select(i => new WaveForecast((byte)i, last))] };
        Assert.Equal(value.Waves.ToArray(), (await Read(Encode(value))).Event.Waves);
        foreach (var row in new WaveForecast[] { new(0, last), new(16, last), new(15, 0), new(15, (byte)(last + 1)) })
            await Reject(Encode(value with { Waves = value.Waves.SetItem(14, row) }));
        await Reject(Encode(value with { Waves = value.Waves.Add(new(1, last)) }));
    }

    [Fact]
    public async Task EffectsKeepSentinelAndSignedExtremesButAreForbiddenOnMovement()
    {
        var scene = SceneEvent with { Effects = [new(255, int.MinValue), new(0, int.MaxValue)] };
        Assert.Equal(scene.Effects.ToArray(), (await Read(Encode(scene))).Event.Effects);
        await Reject(Encode(SceneEvent with { Effects = [.. Enumerable.Repeat(new MatchEffect(0, 1), 129)] }));
        Assert.True((await Read(Encode(Movement))).Event.Effects.IsDefault);
        await Reject(Encode(Movement with { Effects = [] }));
    }

    [Fact]
    public async Task UnknownPlanRowsRequireIncompleteRoundBitsExcludingBitZero()
    {
        var plan = GameDecoder.DecodePlan(Plan(("unknown", 0, 1, 1), ("unknown", 1, 1, 15)));
        Assert.Empty(plan.Preview);
        Assert.Equal(0x8002, plan.IncompleteRounds);
        var copy = (await Read(Encode(plan))).Event;
        Assert.Empty(copy.Preview);
        Assert.Equal(plan.IncompleteRounds, copy.IncompleteRounds);
        foreach (ushort mask in new ushort[] { 0, 1 })
        {
            var bytes = Encode(plan);
            WriteUInt16LittleEndian(bytes.AsSpan(46), mask);
            await Reject(bytes);
        }
    }

    [Fact]
    public async Task PlanReaderChecksDeclaredRowCountLimitAndNeutralSeat()
    {
        var plan = new CaptureEvent(EventKind.Plan, Preview: [new(1, 0, 0, 1, 1)]);
        foreach (ushort count in new ushort[] { 2, 601 })
        {
            var bytes = Encode(plan);
            WriteUInt16LittleEndian(bytes.AsSpan(48), count);
            await Reject(bytes);
        }
        var seated = Encode(plan);
        seated[34] = 1;
        await Reject(seated);
    }

    [Fact]
    public async Task BossDamagePipeRejectsInvalidNumbersAndExtraFields()
    {
        var c = new BossCombat(14, 500, 30, false, [default, default, default, default], [new(0, 10)], [new(4, 1, 20)]);
        var e = new CaptureEvent(EventKind.BossCombat, Seat: 1, View: ViewOwnership.Own, Combat: c);
        foreach (var invalid in new[] { c with { Round = 0 }, c with { Round = 16 }, c with { BossMaxHp = 0 }, c with { BossRemainHp = -1 },
            c with { Seats = [] }, c with { Top = [new(0, 0, 1)] }, c with { Top = [new(1, 312, 1)] },
            c with { Top = [new(2, 3, 0)] }, c with { Units = [new(4, -1)] },
            c with { Units = [new(0, 1), new(0, 1)] }, c with { Defeated = true } })
            Assert.Throws<InvalidDataException>(() => Encode(e with { Combat = invalid }));
        Assert.Throws<InvalidDataException>(() => Encode(e with { Pieces = [] }));
        foreach (int offset in new[] { 34, 46, 55, 64, 96, 103, 104 })
        {
            var bytes = Encode(e);
            bytes[offset] = 255;
            await Reject(bytes);
        }
    }

    private sealed class Receiver
    {
        internal readonly List<(int Id, byte[] Body)> Received = [];
        internal int Lost { get; private set; }

        internal Frames Frames(bool outbound = false) =>
            new(outbound, false, (id, body, _) => Received.Add((id, body.ToArray())), () => Lost++);

        internal TcpSide Connected(bool outbound = false)
        {
            var side = new TcpSide(outbound, Frames(outbound), () => Lost++);
            side.Feed(100, true, [], 0);
            return side;
        }
    }

    [Fact]
    public void EverySplitPreservesFrameOrderAndSkipsUnknownPayloads()
    {
        byte[] bytes = [.. Frame(300, [7, 8]), .. Frame(999, [3]), .. Frame(328, [4])];
        for (int split = 0; split <= bytes.Length; split++)
        {
            var receiver = new Receiver();
            var frames = receiver.Frames();
            frames.Reset(true);
            frames.Append(bytes[..split], 1);
            frames.Append(bytes[split..], 2);
            Assert.Equal([300, 328], receiver.Received.Select(f => f.Id));
            Assert.Equal(new byte[] { 7, 8 }, receiver.Received[0].Body);
            Assert.Equal(new byte[] { 4 }, receiver.Received[1].Body);
            Assert.Equal((0, 0), (frames.Buffered, receiver.Lost));
        }
    }

    private sealed class ReceiveException : Exception;

    [Fact]
    public void MaximumBodyIsDeliveredOnceAndThrowingCallbacksReleaseTheBuffer()
    {
        var receiver = new Receiver();
        var frames = receiver.Frames();
        frames.Reset(true);
        var bytes = Frame(302, new byte[Frames.MaxBody]);
        frames.Append(bytes[..9], 1);
        Assert.Equal(Frames.MaxBody, frames.Buffered);
        Assert.Empty(receiver.Received);
        frames.Append(bytes[9..], 2);
        var delivered = Assert.Single(receiver.Received);
        Assert.Equal((302, Frames.MaxBody), (delivered.Id, delivered.Body.Length));
        Assert.Equal((0, 0), (frames.Buffered, receiver.Lost));

        var failure = new ReceiveException();
        var throwing = new Frames(false, false, (_, _, _) => throw failure, () => Assert.Fail());
        throwing.Reset(true);
        Assert.Same(failure, Assert.Throws<ReceiveException>(() => throwing.Append(Frame(300, [9]), 1)));
        Assert.Equal(0, throwing.Buffered);
    }

    [Fact]
    public void BadHeadersLoseAlignmentOnceAndResetAllowsResynchronization()
    {
        foreach (var (size, id) in new[] { (-1, 300), (Frames.MaxBody + 1, 300), (1, 0), (1, 65536) })
        {
            var receiver = new Receiver();
            var frames = receiver.Frames();
            frames.Reset(true);
            var header = new byte[8];
            WriteInt32BigEndian(header, size);
            WriteInt32BigEndian(header.AsSpan(4), id);
            frames.Append(header, 1);
            Assert.Empty(receiver.Received);
            Assert.Equal((7, 1), (frames.Buffered, receiver.Lost));
            frames.Reset(false);
            frames.Append(Frame(302, [1]), 2);
            Assert.Equal(302, Assert.Single(receiver.Received).Id);
            Assert.Equal((0, 1), (frames.Buffered, receiver.Lost));
        }
    }

    [Fact]
    public void SameStartRetransmissionExtendsButNeverShrinksQueuedData()
    {
        var receiver = new Receiver();
        var side = receiver.Connected();
        var bytes = Frame(300, [1, 2, 3, 4]);
        side.Feed(107, false, bytes[6..9], 1);
        Assert.Equal(3, side.Buffered);
        side.Feed(107, false, bytes[6..], 2);
        Assert.Equal(6, side.Buffered);
        side.Feed(107, false, bytes[6..8], 3);
        Assert.Equal(6, side.Buffered);
        Assert.Empty(receiver.Received);
        side.Feed(101, false, bytes[..7], 4);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Assert.Single(receiver.Received).Body);
        Assert.Equal((0, 0), (side.Buffered, receiver.Lost));
    }

    [Fact]
    public void OverlappingSegmentsInEitherOrderDrainOnceAfterGapCloses()
    {
        var bytes = Frame(300, [1, 2, 3, 4]);
        (uint Seq, byte[] Data)[] tail = [(109, bytes[8..]), (105, bytes[4..10])];
        foreach (var order in new[] { tail, tail.Reverse().ToArray() })
        {
            var receiver = new Receiver();
            var side = receiver.Connected();
            side.Feed(order[0].Seq, false, order[0].Data, 1);
            side.Feed(order[1].Seq, false, order[1].Data, 2);
            Assert.Empty(receiver.Received);
            side.Feed(101, false, bytes[..6], 3);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, Assert.Single(receiver.Received).Body);
            Assert.Equal((0, 0), (side.Buffered, receiver.Lost));
        }
    }

    [Fact]
    public void ConflictWithQueuedTailDropsStreamUntilFreshSyn()
    {
        var receiver = new Receiver();
        var side = receiver.Connected();
        side.Feed(105, false, [1, 2, 3, 4], 1);
        side.Feed(107, false, [3, 9, 5], 2);
        Assert.Equal((0, 1), (side.Buffered, receiver.Lost));
        Assert.Empty(receiver.Received);
        side.Feed(200, true, [], 3);
        side.Feed(201, false, Frame(300, [7]), 4);
        Assert.Equal(new byte[] { 7 }, Assert.Single(receiver.Received).Body);
        Assert.Equal(1, receiver.Lost);
    }

    [Fact]
    public void GapLimitIsInclusiveOnlyForDownstream()
    {
        foreach (var (outbound, gap, accepted) in new[]
        {
            (false, Frames.MaxBody, true), (false, Frames.MaxBody + 1, false), (true, 1, false)
        })
        {
            var receiver = new Receiver();
            var side = receiver.Connected(outbound);
            side.Feed(101 + (uint)gap, false, [1], 1);
            Assert.Equal(accepted ? (1, 0) : (0, 1), (side.Buffered, receiver.Lost));
            Assert.Empty(receiver.Received);
        }
    }

    [Fact]
    public void OnlyThe129thDistinctSegmentOverflowsTheQueue()
    {
        var receiver = new Receiver();
        var side = receiver.Connected();
        for (uint seq = 102; seq <= 229; seq++) side.Feed(seq, false, [1], 1);
        Assert.Equal((128, 0), (side.Buffered, receiver.Lost));
        side.Feed(230, false, [1], 1);
        Assert.Equal((0, 1), (side.Buffered, receiver.Lost));
        Assert.Empty(receiver.Received);
    }

    [Fact]
    public void MovementPairingWindowIncludesBothEndpoints()
    {
        var fixture = new GameFixture();
        fixture.Move(3);
        foreach (int now in new[] { 99, 100, 2100, 2101 })
        {
            var decoder = new GameDecoder();
            decoder.Request(327, 100);
            var result = decoder.Decode(328, fixture.Bytes, now);
            if (now is 99 or 2101) Assert.Null(result);
            else
            {
                Assert.NotNull(result);
                Assert.Equal((EventKind.Movement, ViewOwnership.Own, 3), (result.Kind, result.View, (int)result.Seat));
                Assert.True(result.Pieces.IsDefault);
            }
        }
    }

    [Fact]
    public void MovementRequiresAtMost512CompletePositionRows()
    {
        static CaptureEvent? Decode(GameFixture fixture)
        {
            var decoder = new GameDecoder();
            decoder.Request(327, 0);
            return decoder.Decode(328, fixture.Bytes, 1);
        }
        foreach (int count in new[] { 512, 513 })
        {
            var fixture = new GameFixture();
            fixture.B(2);
            fixture.N(count);
            for (int i = 0; i < count; i++)
            {
                fixture.I(i);
                fixture.I(0);
                fixture.Zero(2);
            }
            fixture.N(0);
            if (count == 513) Assert.Throws<InvalidDataException>(() => Decode(fixture));
            else
            {
                var value = Decode(fixture);
                Assert.NotNull(value);
                Assert.Equal(EventKind.Movement, value.Kind);
                Assert.True(value.Pieces.IsDefault);
            }
        }
        var shortRows = new GameFixture();
        shortRows.B(2);
        shortRows.N(512);
        shortRows.Zero(512);
        Assert.Throws<InvalidDataException>(() => Decode(shortRows));
    }

    [Fact]
    public void MissingReceiverAndDuplicateRuntimeSeatCannotEstablishOwnership()
    {
        var player = new GameFixture();
        player.Player(2, 11);
        foreach (int id in new[] { 300, 302 })
        {
            var decoder = new GameDecoder();
            var fixture = new GameFixture();
            if (id == 300) fixture.Scene(3, players: 1, initial: true);
            else fixture.Scene(3);
            var bytes = fixture.Bytes;
            if (id == 302) bytes[27] = 1;
            Assert.Throws<InvalidDataException>(() => decoder.Decode(id, bytes, 1));
            Assert.Null(decoder.Decode(306, player.Bytes, 2));
        }
    }

    private static readonly Flow Battle = new(0x0a000001, 50001, 0xc0000201, 6102);
    private static readonly Connection Live = new(Battle, new(42, 100, "Arknights.exe", CaptureState.Pc));
    private static readonly Selection Active = new(CaptureState.Pc, [Live]);

    [Fact]
    public void ConfirmationAt500ReplaysOriginalOpeningBut501DropsIt()
    {
        var fixture = new GameFixture();
        fixture.Scene(3, initial: true);
        foreach (int now in new[] { 500, 501 })
        {
            var events = new List<Envelope>();
            using var capture = new DirectCapture(() => Active, events.Add);
            capture.Tick(0);
            capture.Accept(new(Battle, false, 10, 0), Frame(300, fixture.Bytes), 1);
            capture.Tick(now);
            var value = Assert.Single(events, e => e.Event.Kind != EventKind.Status);
            Assert.Equal(now == 500 ? EventKind.Opening : EventKind.BattleLost, value.Event.Kind);
            if (now == 500) Assert.Equal(1, value.Timestamp);
            Assert.Equal(0, capture.DeferredBytes);
        }
    }

    [Fact]
    public void DeferredQueueDropsAllBytesOn129thEarlySegment()
    {
        var events = new List<Envelope>();
        using var capture = new DirectCapture(() => Active, events.Add);
        capture.Tick(0);
        for (uint seq = 1; seq <= 128; seq++) capture.Accept(new(Battle, false, seq, 0), [1], seq);
        Assert.Equal(128, capture.DeferredBytes);
        capture.Accept(new(Battle, false, 129, 0), [1], 129);
        Assert.Equal(0, capture.DeferredBytes);
        Assert.Equal(EventKind.BattleLost, Assert.Single(events, e => e.Event.Kind != EventKind.Status).Event.Kind);
    }

    [Fact]
    public void InvalidIpAndTcpHeaderLengthsNeverDeliverPayload()
    {
        var ip = new byte[42];
        ip[0] = 0x45;
        ip[9] = 6;
        WriteUInt16BigEndian(ip.AsSpan(2), (ushort)ip.Length);
        WriteUInt32BigEndian(ip.AsSpan(12), Battle.Remote);
        WriteUInt32BigEndian(ip.AsSpan(16), Battle.Local);
        WriteUInt16BigEndian(ip.AsSpan(20), Battle.ServerPort);
        WriteUInt16BigEndian(ip.AsSpan(22), Battle.LocalPort);
        ip[32] = 0x50;
        ip[40] = 1;
        ip[41] = 2;
        Assert.True(Packet.Parse(ip, Packet.Tunnel, (segment, _) => Assert.Equal(Battle, segment.Flow)));
        foreach (var (offset, value) in new[] { (0, 0x44), (32, 0x40), (32, 0x60), (3, 39) })
        {
            var invalid = ip.ToArray();
            invalid[offset] = (byte)value;
            Assert.False(Packet.Parse(invalid, Packet.Tunnel, (_, _) => Assert.Fail()));
        }
    }

    [Fact]
    public void OverflowingAdapterCountsAndFragmentLengthsAreIgnored()
    {
        var fragments = new Fragments((_, _) => Assert.Fail());
        foreach (var (id, offset) in new[] { (1003, 18), (1001, 8) })
        {
            var data = new byte[offset + 4];
            WriteUInt32LittleEndian(data.AsSpan(offset), uint.MaxValue);
            fragments.Event((ushort)id, 0xc0000000, 1, 0, data);
        }
    }

    [Fact]
    public void ConnectPrefixLimitIncludesTerminatorAndLeavesHeartbeatUntouched()
    {
        var heartbeat = Frame(1, new byte[12]);
        foreach (int count in new[] { 1012, 1013 })
        {
            var prefix = Encoding.ASCII.GetBytes("CONNECT " + new string('x', count) + "\r\n\r\n");
            byte[] bytes = [.. prefix, .. heartbeat];
            ReadOnlySpan<byte> data = bytes;
            Assert.Equal(count == 1012, new ProxyPrefix(true).Skip(ref data));
            if (count == 1012) Assert.Equal(heartbeat, data.ToArray());
        }
    }

    [Fact]
    public void UnknownProbeTrafficIsChargedForHeadersEvenWithEmptyPayload()
    {
        var probe = new LoopbackProbe();
        Assert.True(probe.Accept(true, 12, 1));
        Assert.True(probe.Accept(false, 12, 2));
        Assert.True(probe.Accept(false, 1016, 999));
        Assert.False(probe.Accept(false, 0, 998));
        Assert.Null(probe.Room);
        Assert.False(probe.Verified);
    }

    [Fact]
    public void PipeNameRequiresExactPrefixAndCompactGuid()
    {
        var id = Guid.Parse("91235d29-1390-45da-b986-35a177cc63aa");
        const string prefix = CaptureContract.Prefix;
        Assert.True(PipePeer.IsLocalName(prefix + id.ToString("N")));
        Assert.False(PipePeer.IsLocalName(prefix.ToLowerInvariant() + id.ToString("N")));
        Assert.False(PipePeer.IsLocalName(prefix + id.ToString("D")));
        Assert.False(PipePeer.IsLocalName(prefix + id.ToString("N") + "x"));
    }

    [Fact]
    public void OwnerSelectionDeduplicatesRowsRejectsCompetingFlowsAndIgnoresRemoteLoopback()
    {
        var single = TcpOwners.Select([Live, Live]);
        Assert.Equal(CaptureState.Pc, single.State);
        Assert.Equal(Live, Assert.Single(single.Active));
        var conflict = TcpOwners.Select([Live, Live with { Flow = Battle with { LocalPort = 50002 } }]);
        Assert.Equal(CaptureState.Conflict, conflict.State);
        Assert.Empty(conflict.Active);
        var remoteOnly = TcpOwners.Select([Live with { Flow = Battle with { Remote = 0x7f000001 } }]);
        Assert.Equal(CaptureState.Waiting, remoteOnly.State);
        Assert.Empty(remoteOnly.Active);
    }
}
