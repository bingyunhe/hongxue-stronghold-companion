using System.Text;
using HongxueCompanion.CaptureHelper;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

// Independent synthetic fixtures. No recorded packets or real player strings.
internal sealed class GameFixture
{
    private readonly List<byte> _data = [];
    internal byte[] Bytes => [.. _data];
    internal void B(params byte[] values) => _data.AddRange(values);
    internal void Zero(int n) => B(new byte[n]);
    internal void N(int n) => B((byte)(n >> 8), (byte)n);
    internal void I(int n) { N(n >> 16); N(n); }
    internal void Text(string value = "discard-example") { N(value.Length); B(Encoding.ASCII.GetBytes(value)); }
    internal void Move(byte seat)
    {
        B(seat); N(2); I(20); I(-3); Zero(2); I(21); I(0x00010003); Zero(2); N(0);
    }

    internal void Player(byte seat, byte money)
    {
        B(seat); N(30); B(3, 4, money, 0, 0, 1, 2, 0);
        N(2); B(0, 3); N(42); B(1, 1, 2); N(48); B(0);
        B(1); N(2);
        I(20); N(1); I(22); N(42); Zero(3);
        I(21); N(0); N(48); Zero(3);
        N(1); I(22); N(400); N(0);
        N(3); I(20); I(0x00020005); Zero(2); I(21); I(-1); Zero(2); I(22); I(0x00020005); Zero(2);
        N(0);
        N(1); N(2); Text(); Zero(2); Text(); Zero(2); Text(); B(0);
        N(1); Zero(4); Text(); B(7); Zero(5);
        N(0); B(0); N(0); N(0); Text(); Zero(13);
    }

    internal void Scene(byte phase, int players = 2, bool initial = false, string? custom = null,
        string mode = "discard-example", string boss = "discard-example", string[]? training = null,
        (byte Type, string Id)[]? preview = null, string stage = "discard-example", string hiddenBoss = "discard-example")
    {
        if (initial)
        {
            Text(mode); Text(stage); Text(boss); Text(hiddenBoss);
            I(1); B(2); N(1); Text("kjeragShip"); N(players);
            for (byte s = 1; s <= players; s++)
            {
                Text(); B(s); N(1);
                Text(s == 2 ? "chess_char_6_diy6_a" : "chess_char_5_diy1_a");
                Text(s == 2 ? custom ?? "discard-example" : "char_610_acfend");
                for (int i = 0; i < 4; i++) Text();
                Zero(3); N(0); B(0);
                for (int i = 0; i < 7; i++) Text();
                Zero(5); Text(); B(0); Text(); N(0);
            }
        }
        B(255, phase, 3); Zero(8); N(players);
        for (byte s = 1; s <= players; s++) { B(s); Zero(13); }
        N(preview?.Length ?? 0);
        foreach (var row in preview ?? []) { B(row.Type); Text(row.Id); B(3, 4, 5); }
        N(0); N(players);
        for (byte s = 1; s <= players; s++) Player(s, (byte)(s + 10));
        Zero(14);
        if (initial)
        {
            N(training?.Length ?? 0);
            foreach (var key in training ?? []) Text(key);
        }
    }

    internal static byte[] Frame(int id, byte[] body)
    {
        var bytes = new byte[8 + body.Length];
        WriteInt32BigEndian(bytes, body.Length);
        WriteInt32BigEndian(bytes.AsSpan(4), id);
        body.CopyTo(bytes, 8);
        return bytes;
    }
}

public class GameDecoderTests
{
    [Fact]
    public async Task RoomUsesOnlySelectedBondsAndNeverCopiesProfile()
    {
        var f = new GameFixture();
        f.Zero(11); f.Text(); f.Text("mode_single_funny"); f.N(0); f.Text(); f.N(1);
        for (int i = 0; i < 7; i++) f.Text();
        f.B(1); f.Text(); f.B(1); f.N(0); f.Text(); f.Zero(15); f.B(2); f.N(2);
        f.B(1); f.N(1); f.Text("yanShip"); f.N(0);
        f.B(2); f.N(1); f.Text("kjeragShip"); f.N(1); f.N(23); f.N(0);
        var e = new GameDecoder().Decode(802, f.Bytes, 0)!;
        Assert.Equal("kjeragShip", CaptureContract.Bonds[Assert.Single(e.Bans)]);
        var bytes = CaptureContract.Encode(new(1, 1, 2, e));
        Assert.DoesNotContain("discard-example", Encoding.ASCII.GetString(bytes));
        var copy = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
        Assert.Equal(e.Bans.ToArray(), copy.Event.Bans.ToArray());
        Assert.Equal("极速模拟", PassiveEnemyCatalog.Mode(copy.Event));
        Assert.DoesNotContain("mode_single", Encoding.ASCII.GetString(bytes));
        Assert.Equal(8, new PassiveMatchSnapshot().Apply(copy).MissingCovenants.Count);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    [InlineData(100)] [InlineData(101)] [InlineData(102)] [InlineData(103)] [InlineData(104)]
    public void SceneDecodesAllPhasesWithoutGuessingMultiplayerSeat(byte phase)
    {
        var f = new GameFixture();
        f.Scene(phase);
        var e = new GameDecoder().Decode(302, f.Bytes, 0)!;
        Assert.Equal(phase, e.Round!.Phase);
        Assert.NotNull(CaptureContract.PhaseName(phase));
        Assert.Equal(ViewOwnership.Unknown, e.View);
        Assert.Null(e.Economy);
        Assert.True(e.Pieces.IsDefault);
    }

    [Fact]
    public async Task OpeningOnlyForwardsWhitelistedOwnDiyIndices()
    {
        var decoder = new GameDecoder();
        var fixture = new GameFixture();
        fixture.Scene(3, initial: true, custom: "char_615_acspec");
        var opening = decoder.Decode(300, fixture.Bytes, 0)!;
        var bytes = CaptureContract.Encode(new(1, 1, 1, opening));
        Assert.DoesNotContain("char_", Encoding.ASCII.GetString(bytes));
        var frame = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
        var snapshot = new PassiveMatchSnapshot().Apply(frame);
        Assert.Equal(11, Assert.Single(snapshot.Diy).Slot);
        Assert.Null(PassiveChessCatalog.Resolve(288, snapshot.Diy));
        Assert.Equal(("Misery(卫戍协议)", false), PassiveChessCatalog.Resolve(299, snapshot.Diy));
        Assert.Equal(("Misery(卫戍协议)", true), PassiveChessCatalog.Resolve(311, snapshot.Diy));
        Assert.Null(PassiveChessCatalog.Resolve(311, snapshot.Invalidate(false).Diy));
        var other = new GameFixture();
        other.Scene(3, initial: true, custom: "char_unknown");
        var fresh = snapshot.Apply(new(1, 2, 2, decoder.Decode(300, other.Bytes, 1)!));
        Assert.True(fresh.Diy.IsDefaultOrEmpty);
        foreach (var invalid in new[] { opening with { View = ViewOwnership.Spectating },
            opening with { Diy = [new(12, 0)] }, opening with { Diy = [new(0, 255)] },
            opening with { Diy = [new(1, 2), new(1, 3)] }, opening with { Kind = EventKind.Scene } })
        {
            var data = CaptureContract.Encode(new(1, 1, 1, invalid));
            await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(data), default).AsTask());
        }
    }

    [Fact]
    public async Task OpeningUsesOwnSeatAndMovementUpdatesOnlyPieces()
    {
        var decoder = new GameDecoder();
        var f = new GameFixture();
        f.Scene(3, initial: true);
        var own = decoder.Decode(300, f.Bytes, 0)!;
        Assert.Equal(2, own.Seat);
        Assert.Equal(ViewOwnership.Own, own.View);
        Assert.Equal(12, own.Economy!.Money);
        Assert.Equal(4, own.Economy.Level);
        Assert.Equal(2, own.Economy.FreeRefresh);
        Assert.Equal(new ShopSlot(0, 3, 42, true), own.Economy.Slots[0]);
        Assert.Equal(new Pools(7, 1, 2), own.Pools);
        Assert.Equal(2, own.Pieces.Length);
        Assert.Equal(2, own.Pieces[0].Row);
        Assert.Equal(5, own.Pieces[0].Column);
        Assert.Equal(1, own.Pieces[1].BenchIndex);
        var bytes = CaptureContract.Encode(new(4, 7, 9, own));
        Assert.DoesNotContain("discard-example", Encoding.ASCII.GetString(bytes));
        var incoming = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
        Assert.Equal(own.Pieces.ToArray(), incoming.Event.Pieces.ToArray());
        Assert.Equal(own.Economy.Slots.ToArray(), incoming.Event.Economy!.Slots.ToArray());
        Assert.Equal(own.Pools, incoming.Event.Pools);
        f = new();
        f.Move(2);
        var moved = decoder.Decode(328, f.Bytes, 20)!;
        Assert.Equal(new Piece(42, -3), moved.Pieces[0]);
        Assert.Equal(new Piece(48, 0x10003), moved.Pieces[1]);
    }

    [Theory]
    [InlineData(306)]
    [InlineData(328)]
    public void SpectateNeedsRequestAndNeverExportsForeignShop(int reply)
    {
        var decoder = new GameDecoder();
        var open = new GameFixture();
        open.Scene(3, initial: true);
        decoder.Decode(300, open.Bytes, 0);
        var f = new GameFixture();
        if (reply == 306) f.Player(1, 55); else f.Move(1);
        Assert.Null(decoder.Decode(reply, f.Bytes, 5));
        Assert.Equal(ViewOwnership.Unknown, decoder.Request(355, 10)!.View);
        var other = decoder.Decode(reply, f.Bytes, 15)!;
        Assert.Equal(ViewOwnership.Spectating, other.View);
        Assert.Null(other.Economy);
        Assert.True(other.Pieces.IsDefault);
        f = new();
        f.Player(2, 11);
        Assert.Null(decoder.Decode(306, f.Bytes, 20));
        decoder.Request(355, 21);
        Assert.Equal(ViewOwnership.Own, decoder.Decode(306, f.Bytes, 25)!.View);
    }

    [Fact]
    public void MovementAfterSpectatingCannotRevivePreSwitchPieces()
    {
        var decoder = new GameDecoder();
        var open = new GameFixture();
        open.Scene(3, initial: true);
        decoder.Decode(300, open.Bytes, 0);
        decoder.Request(355, 1);
        var other = new GameFixture();
        other.Move(1);
        decoder.Decode(328, other.Bytes, 2);
        decoder.Request(355, 3);
        var own = new GameFixture();
        own.Move(2);
        var movement = decoder.Decode(328, own.Bytes, 4)!;
        Assert.Equal(ViewOwnership.Own, movement.View);
        Assert.True(movement.Pieces.IsDefault);
    }

    [Theory]
    [InlineData(317, 354)]
    [InlineData(327, 328)]
    public void MidgameRequiresFreshPairedAction(int action, int reply)
    {
        var decoder = new GameDecoder();
        var f = new GameFixture();
        if (reply == 354) { f.Zero(6); f.B(1); f.Player(3, 21); }
        else f.Move(3);
        Assert.Null(decoder.Decode(reply, f.Bytes, 0));
        decoder.Request(action, 1);
        Assert.Null(decoder.Decode(reply, f.Bytes, 2100));
        decoder.Request(action, 2300);
        var own = decoder.Decode(reply, f.Bytes, 2400)!;
        Assert.Equal(3, own.Seat);
        Assert.Equal(ViewOwnership.Own, own.View);
        if (reply == 354) Assert.Equal(21, own.Economy!.Money);
        decoder.Reset();
        Assert.Null(decoder.Decode(reply, f.Bytes, 2500));
    }

    [Fact]
    public void RejectsInvalidOrTruncatedSceneBeforeCommittingSeat()
    {
        var decoder = new GameDecoder();
        var f = new GameFixture();
        f.Scene(3, initial: true);
        Assert.Throws<InvalidDataException>(() => decoder.Decode(300, f.Bytes[..^1], 1));
        f = new();
        f.Player(2, 22);
        Assert.Null(decoder.Decode(306, f.Bytes, 2));
        f = new();
        f.Scene(12, 1);
        Assert.Throws<InvalidDataException>(() => decoder.Decode(302, f.Bytes, 3));
        f = new();
        f.Scene(3, 1);
        Assert.Equal(1, decoder.Decode(302, f.Bytes, 4)!.Seat);
    }
}
