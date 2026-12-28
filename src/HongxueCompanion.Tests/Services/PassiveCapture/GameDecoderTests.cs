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
        B(seat); N(2); I(20); I(-3); N(0x0100); I(21); I(0x00010003); N(0x0300); N(0);
    }

    internal byte Round { get; init; } = 3;
    internal int? BossHp { get; init; }
    internal byte Victories { get; init; }
    internal bool Timeline { get; set; }
    internal byte Direction { get; init; }
    internal bool Gear { get; init; }
    internal bool RuntimeOnly { get; init; }
    internal (int First, int Second) OtherPieces { get; init; } = (42, 48);

    internal void Player(byte seat, byte money)
    {
        B(seat); N(30); B(Round, 4, money, 9, 0, 1, 2, 0);
        N(2); B(0, 3); N(42); B(1, 1, 2); N(48); B(0);
        B(1); N(2);
        I(20); N(Gear ? 2 : 1); I(22); if (Gear) I(23); N(seat == 2 ? 42 : OtherPieces.First); Zero(3);
        I(21); N(0); N(seat == 2 ? 48 : OtherPieces.Second); Zero(3);
        N(Gear ? 5 : 1); I(22); N(400);
        if (Gear) { I(23); N(352); I(24); N(seat == 2 ? 313 : 325); I(25); N(427); I(26); N(428); }
        N(0);
        N(Gear ? 5 : 3); I(20); I(0x00020005); B(Direction, 3); I(21); I(-1); Zero(2);
        if (Gear) { I(24); I(-2); Zero(2); I(25); I(0); Zero(2); I(26); I(-1); Zero(2); }
        else { I(22); I(0x00020005); Zero(2); }
        if (Timeline)
        {
            N(26);
            for (byte id = 26; id > 0; id--) { B((byte)(id == 14 ? 1 : 0)); N(300 + id); N(0); B(id, seat); }
        }
        else N(0);
        N(1); N(2); Text(); Zero(2); Text(); Zero(2); Text(); B(0);
        N(1); Zero(4); Text(); B(7); Zero(5);
        N(0); B(0); N(0);
        if (Timeline)
        {
            N(3); Text("allybuff_select_11"); I(339); Text("enemyeffect_16_11"); I(657); Text("discard-example"); I(123);
        }
        else N(0);
        Text(); Zero(13);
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
        B(255, phase, Round); Zero(8); N(players);
        for (byte s = 1; s <= players; s++) { B(s); Zero(3); N(18 + s); Zero(4); I(BossHp.HasValue ? s * 100 : 0); }
        byte[] waves = [6, 4, 7, 1, 1, 1, 1, 7, 4, 6, 7, 6, 4, 1, 1];
        N((preview?.Length ?? 0) + (Timeline && initial ? waves.Length : 0));
        if (Timeline && initial)
            for (byte i = 15; i > 0; i--) { B(waves[i - 1]); Text(""); B(0, 0, i); }
        foreach (var row in preview ?? []) { B(row.Type); Text(row.Id); B(3, 4, 5); }
        N(0); N(RuntimeOnly ? 0 : players);
        if (!RuntimeOnly) for (byte s = 1; s <= players; s++) Player(s, (byte)(s + 10));
        if (Gear)
        {
            Zero(4); N(1); N(4);
            foreach (byte owner in new byte[] { 1, 2, 2 }) { B(owner); Text("enemy_1000_gopro_2"); Zero(6); }
            B(2); Text(); Zero(6); N(0); N(0);
            N(2); B(1); N(5); B(2); N(6); Zero(4);
        }
        else if (BossHp is int hp)
        {
            Zero(6); N(1); B(1); I(hp); Zero(6); N(0);
            N(1); B(1); N(2);
            N(1); B(2, (byte)(Victories & 1), 0);
            N(1); B(2, (byte)(Victories >> 1), 1);
            N(0);
        }
        else Zero(14);
        if (initial)
        {
            N(training?.Length ?? 0);
            foreach (var key in training ?? []) Text(key);
        }
    }

    internal static byte[] Plan(params (string Id, byte Action, byte Count, byte Round)[] rows)
    {
        var f = new GameFixture();
        f.N(rows.Length);
        foreach (var row in rows) { f.B(5); f.Text(row.Id); f.B(row.Action, row.Count, row.Round); }
        return f.Bytes;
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
    [Theory]
    [InlineData(8, 6, 1, true)]
    [InlineData(8, 104, 2, false)]
    [InlineData(9, 4, 1, true)]
    [InlineData(1, 6, 0, false)]
    [InlineData(13, 104, 0, false)]
    public async Task BossDamageFollowsSignalsThroughArchive(byte round, byte phase, byte mask, bool killed)
    {
        var decoder = new GameDecoder();
        var state = new PassiveMatchSnapshot();
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        var now = DateTimeOffset.Now;
        async Task<RunTimeline?> Step(CaptureEvent e)
        {
            long n = state.BattleSequence + 1;
            var bytes = CaptureContract.Encode(new(1, n, 1000 * n, e));
            var frame = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
            state = state.Apply(frame);
            return recorder.Observe(frame, state, now.AddSeconds(n));
        }

        var scene = new GameFixture { Round = round, BossHp = phase == 4 ? 10000 : null };
        scene.Scene(phase, initial: true, mode: "mode_single_funny", boss: "boss_4", hiddenBoss: "boss_6",
            stage: "act3autochess_m01");
        await Step(decoder.Decode(300, scene.Bytes, 1)!);
        var hit = new GameFixture();
        hit.I(1); hit.B(2); hit.N(1); hit.B(3); hit.N(4); hit.I(180); hit.I(20); hit.I(0); hit.I(2);
        await Step(decoder.Hits(hit.Bytes, 300)!);
        Assert.Contains(state.BossDamage[round].Units, u => u.Name == "黍" && u.Damage == 180);
        var end = new GameFixture { Round = round, BossHp = 10000, Victories = mask };
        end.Scene(7);
        var result = decoder.Decode(302, end.Bytes, 600)!;
        Assert.Equal(killed, result.Combat!.Defeated);
        var run = await Step(result);
        Assert.NotNull(run);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalRunTimelineStore(folder.FullName);
            store.Save(run);
            var saved = Assert.Single(store.Read());
            var row = Assert.Single(saved.Rounds, r => r.Boss);
            Assert.True(row.Locked);
            Assert.Null(row.BossSide);
            Assert.Equal(round, row.Round);
            Assert.True(row.BossDamage!.Solo);
            Assert.Equal("盐风主教昆图斯", row.BossDamage.BossName);
            Assert.Equal(killed, row.BossDamage.Defeated);
            Assert.StartsWith($"R{round}", BossDamageReport.HighlightFor(saved));
            Assert.Contains("黍", BossDamageReport.HighlightFor(saved));
            Assert.Equal(killed ? 10000 : 200, row.BossDamage.Own.Damage);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(14)]
    public void OrdinaryWaveDoesNotAcceptBossTraffic(byte round)
    {
        var decoder = new GameDecoder();
        var open = new GameFixture { Round = round };
        open.Scene(4, initial: true, mode: "mode_single_funny", boss: "boss_4");
        var e = decoder.Decode(300, open.Bytes, 1)!;
        Assert.Null(e.Combat);
        var hits = new GameFixture();
        hits.I(1); hits.B(2); hits.N(1); hits.B(3); hits.N(4); hits.I(180); hits.I(20); hits.I(0); hits.I(2);
        Assert.Null(decoder.Hits(hits.Bytes, 2));
        var runtime = new GameFixture();
        runtime.N(1); runtime.B(2, 1); runtime.Zero(2); runtime.N(13); runtime.Zero(4); runtime.I(827);
        Assert.Null(decoder.Decode(310, runtime.Bytes, 3));
        var end = new GameFixture { Round = round };
        end.Scene(7);
        var final = decoder.Decode(302, end.Bytes, 4)!;
        Assert.Null(final.Combat);
        Assert.Empty(new PassiveMatchSnapshot().Apply(new(1, 1, 1, e)).Apply(new(1, 2, 4, final)).BossDamage);
    }

    [Fact]
    public async Task BossDamageStepsAreCumulativeDeduplicatedAndRoundBound()
    {
        var decoder = new GameDecoder();
        var open = new GameFixture { Round = 14, BossHp = 10000 };
        open.Scene(6, initial: true, mode: "mode_multi_normal", boss: "boss_4", hiddenBoss: "boss_6");
        var first = decoder.Decode(300, open.Bytes, 0)!;
        Assert.Equal(10000, first.Combat!.BossMaxHp);
        Assert.Equal(200, first.Combat.Seats[1].ServerDamage);
        var hits = new GameFixture();
        hits.I(7); hits.B(2); hits.N(7);
        void Hit(int damage, int instance, int seat)
        {
            hits.B(3); hits.N(4); hits.I(damage); hits.I(instance); hits.I(0); hits.I(seat);
        }
        Hit(130, 20, 2); Hit(70, 20, 1); Hit(300000, 20, 2); Hit(0, 20, 2);
        Hit(500, 20, 5); Hit(20, -1, 2); Hit(30, 88, 2);
        var report = decoder.Hits(hits.Bytes, 1)!.Combat!;
        Assert.Equal(180, report.Seats[1].Uplink);
        Assert.Equal(70, report.Seats[0].Uplink);
        Assert.Equal([new CombatUnit(42, 130), new CombatUnit(65535, 50)], report.Units.ToArray());
        Assert.Null(decoder.Hits(hits.Bytes, 500));
        var next = hits.Bytes;
        next[3]++;
        Assert.Null(decoder.Hits(next, 100));
        Assert.Null(decoder.Flush(250));
        Assert.Equal(360, decoder.Flush(251)!.Combat!.Seats[1].Uplink);
        var runtime = new GameFixture();
        runtime.N(2);
        runtime.B(2, 1); runtime.Zero(2); runtime.N(13); runtime.Zero(4); runtime.I(827);
        runtime.B(3); runtime.Zero(9); runtime.I(-1);
        var delta = decoder.Decode(310, runtime.Bytes, 300)!;
        Assert.Equal((short)13, delta.Hp);
        Assert.True(delta.Combat!.Seats[1].Finished);
        Assert.Equal(827, delta.Combat.Seats[1].ServerDamage);
        Assert.Null(delta.Combat.Seats[2].ServerDamage);
        var sync = new GameFixture();
        sync.N(2);
        foreach (var seq in new[] { 8, 7 })
        {
            sync.I(seq); sync.I(100); sync.N(2);
            sync.B(8); sync.N(2); sync.I(9000 + seq); sync.I(0);
            sync.B(20); sync.N(12);
            foreach (int value in new[] { 2, 42, seq * 100, 1, 288, 300, 4, 40, 200, 1, 22, 1 }) sync.I(value);
        }
        var frame = decoder.Decode(344, sync.Bytes, 310)!;
        Assert.Equal(9008, frame.Combat!.BossRemainHp);
        Assert.Equal(3, frame.Combat.Top.Length);
        Assert.Equal(800, frame.Combat.Top[0].Damage);
        Assert.Equal(0, frame.Combat.Top[1].DiyOperator);
        Assert.Throws<InvalidDataException>(() => decoder.Decode(344, sync.Bytes[..^1], 330));
        var milestone = new GameFixture();
        milestone.B(2); milestone.N(8); milestone.N(1); milestone.Text(); milestone.N(1); milestone.I(123);
        var notice = decoder.Decode(366, milestone.Bytes, 700)!;
        Assert.Equal(50, notice.Combat!.Seats[1].Milestone);
        Assert.Null(decoder.Decode(366, [2, 0, 11], 720));
        var bytes = CaptureContract.Encode(new(1, 1, 700, notice));
        Assert.DoesNotContain("discard-example", Encoding.ASCII.GetString(bytes));
        var read = (await CaptureContract.ReadAsync(new MemoryStream(bytes), default)).Event.Combat!;
        Assert.Equal(report.Units[0].Damage * 2, read.Units[0].Damage);
        Assert.Equal(frame.Combat.Top.ToArray(), read.Top);
        var kill = new GameFixture();
        kill.I(9); kill.I(10); kill.N(1); kill.B(8); kill.N(2); kill.I(0); kill.I(0);
        Assert.True(decoder.Decode(348, kill.Bytes, 740)!.Combat!.Defeated);
        var rest = new GameFixture { Round = 15, BossHp = 10000, Victories = 1 };
        rest.Scene(3);
        var previous = decoder.Decode(302, rest.Bytes, 800)!;
        Assert.Equal(1, previous.DefeatedMask);
        Assert.Equal(14, previous.Combat!.Round);
        Assert.Null(decoder.Hits(hits.Bytes, 810));
        Assert.Null(decoder.Decode(310, runtime.Bytes, 820));
        Assert.Null(decoder.Decode(348, kill.Bytes, 830));
        var hidden = new GameFixture { Round = 15, BossHp = 20000, Victories = 1 };
        hidden.Scene(104);
        var current = decoder.Decode(302, hidden.Bytes, 900)!.Combat!;
        Assert.Equal(15, current.Round);
        Assert.False(current.Defeated);
        Assert.Empty(current.Units);
        Assert.Equal(20000, current.BossMaxHp);
        var end = new GameFixture { Round = 15, BossHp = 20000, Victories = 3 };
        end.Scene(7);
        var final = decoder.Decode(302, end.Bytes, 950)!;
        Assert.Equal(3, final.DefeatedMask);
        Assert.True(final.Combat!.Defeated);
        Assert.Null(decoder.Hits(hits.Bytes, 990));
    }

    [Fact]
    public async Task PlanRoundTripIsBoundedAndCarriesOnlyNumericSpawnRows()
    {
        var body = GameFixture.Plan([.. Enumerable.Range(0, 600).Select(i =>
            ("enemy_1007_slime", (byte)(i % 40), (byte)2, (byte)(1 + i / 40)))]);
        var plan = GameDecoder.DecodePlan(body);
        Assert.Equal(600, plan.Preview.Length);
        var bytes = CaptureContract.Encode(new(1, 1, 1, plan));
        Assert.InRange(bytes.Length, 3600, CaptureContract.HeaderSize + CaptureContract.MaxPayload);
        Assert.DoesNotContain("enemy_", Encoding.ASCII.GetString(bytes));
        var copy = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
        Assert.Equal(EventKind.Plan, copy.Event.Kind);
        Assert.Equal(plan.Preview.ToArray(), copy.Event.Preview);
        foreach (var invalid in new[]
        {
            plan with { Preview = plan.Preview.Add(plan.Preview[0]) }, plan with { Seat = 1 },
            plan with { Round = new(1, 3) }, plan with { Hp = 1 }, plan with { HpCost = 1 },
            plan with { Escaped = [new(0, 1)] }, plan with { Bans = [1] }, plan with { Pieces = [] },
            plan with { Economy = new(1, 1, 1, 1, []) }, plan with { MatchBonds = [] },
            plan with { Equips = [] }, plan with { Effects = [] }, plan with { Diy = [new(0, 1)] },
            plan with { TeammatePresets = [new(1, 1)] }, plan with { Pools = new(1, 1, 1) }
        }) Assert.Throws<InvalidDataException>(() => CaptureContract.Encode(new(1, 1, 1, invalid)));
        foreach (int offset in new[] { CaptureContract.HeaderSize + 2, bytes.Length - 5, bytes.Length - 2, bytes.Length - 1 })
        {
            var corrupt = bytes.ToArray();
            corrupt[offset] = offset == bytes.Length - 2 ? (byte)0 : byte.MaxValue;
            if (offset == bytes.Length - 5) corrupt[offset + 1] = 255;
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                CaptureContract.ReadAsync(new MemoryStream(corrupt), default).AsTask());
        }
        Assert.Throws<InvalidDataException>(() => GameDecoder.DecodePlan(body[..^1]));
        Assert.Throws<InvalidDataException>(() => GameDecoder.DecodePlan([.. body, 1]));
        foreach (var (count, round) in new (byte, byte)[] { (0, 1), (2, 0), (2, 16) })
            Assert.Throws<InvalidDataException>(() => GameDecoder.DecodePlan(GameFixture.Plan(("unknown", 1, count, round))));
        WriteUInt16BigEndian(body, 601);
        Assert.Throws<InvalidDataException>(() => GameDecoder.DecodePlan(body));
    }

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
        Assert.Empty(e.TeammatePresets);
    }

    [Theory]
    [InlineData(288)]
    [InlineData(299)]
    [InlineData(300)]
    [InlineData(311)]
    [InlineData(312)]
    public async Task ScenesOnlyShareSummedPresetCopies(int excluded)
    {
        var decoder = new GameDecoder();
        var fixture = new GameFixture { OtherPieces = (287, excluded) };
        fixture.Scene(3, players: 4, initial: true, mode: "mode_multi_normal", custom: "char_615_acspec");
        var opening = decoder.Decode(300, fixture.Bytes, 0)!;
        var bytes = CaptureContract.Encode(new(1, 1, 1, opening));
        Assert.DoesNotContain("discard-example", Encoding.ASCII.GetString(bytes));
        var state = new PassiveMatchSnapshot().Apply(await CaptureContract.ReadAsync(new MemoryStream(bytes), default));
        Assert.Equal(new PresetCount(143, 9), Assert.Single(state.TeammatePresets));
        Assert.Single(state.Diy);
        var next = new GameFixture { OtherPieces = (0, 1) };
        next.Scene(3, players: 4);
        var scene = decoder.Decode(302, next.Bytes, 0)!;
        bytes = CaptureContract.Encode(new(1, 2, 2, scene));
        state = state.Apply(await CaptureContract.ReadAsync(new MemoryStream(bytes), default));
        state = state.Apply(new(1, 3, 3, new(EventKind.Movement, View: ViewOwnership.Own, Seat: 2)));
        Assert.Equal(new PresetCount(0, 12), Assert.Single(DualSourceFusion.Read(state, 0, 0).TeammatePresets));
        Assert.True(state.Invalidate(false).TeammatePresets.IsDefaultOrEmpty);
        Assert.True(state.Apply(new(1, 4, 4, scene with { Round = new(3, 7) })).TeammatePresets.IsDefaultOrEmpty);
        var solo = new GameFixture();
        solo.Scene(3, initial: true, mode: "mode_single_1");
        Assert.Empty(decoder.Decode(300, solo.Bytes, 0)!.TeammatePresets);
        Assert.Empty(decoder.Decode(302, next.Bytes, 0)!.TeammatePresets);
    }

    [Fact]
    public async Task InvalidPresetCountsAreRejected()
    {
        var scene = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Seat: 1, Round: new(1, 3),
            TeammatePresets: [new(1, 3)]);
        foreach (var invalid in new[] { scene with { TeammatePresets = [new(144, 1)] },
            scene with { TeammatePresets = [new(0, 0)] }, scene with { TeammatePresets = [new(1, 1), new(1, 2)] },
            scene with { View = ViewOwnership.Spectating } })
        {
            var bytes = CaptureContract.Encode(new(1, 1, 1, invalid));
            await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(bytes), default).AsTask());
        }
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
        Assert.Equal(9, own.Economy.UpgradeCost);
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
        Assert.Equal(9, incoming.Event.Economy.UpgradeCost);
        Assert.Equal(own.Pools, incoming.Event.Pools);
        f = new();
        f.Move(2);
        var moved = decoder.Decode(328, f.Bytes, 20)!;
        Assert.Equal(new Piece(42, -3, [400]), moved.Pieces[0]);
        Assert.Equal(new Piece(48, 0x10003, Direction: 3), moved.Pieces[1]);
    }

    [Fact]
    public void DeploymentAndPartialMovesUseHighByteAndClearUnknownDirections()
    {
        var decoder = new GameDecoder();
        foreach (var (id, direction) in new[] { (300, 0), (302, 1), (306, 2), (328, 3), (328, 4), (328, 255) })
        {
            var f = new GameFixture { Direction = (byte)direction };
            if (id is 300 or 302) f.Scene(3, initial: id == 300);
            else if (id == 306) f.Player(2, 12);
            else
            {
                f.B(2); f.N(1); f.I(20); f.I(0x00030006); f.B((byte)direction, 1); f.N(0);
            }
            var pieces = decoder.Decode(id, f.Bytes, 0)!.Pieces;
            Assert.Equal(new Piece(42, id == 328 ? 0x30006 : 0x20005, [400],
                direction <= 3 ? (byte)direction : byte.MaxValue), pieces[0]);
            Assert.Equal(new Piece(48, -1), pieces[1]);
        }
    }

    [Fact]
    public async Task OwnEquipmentHealthAndEscapesRoundTripWithoutInstanceOrForeignData()
    {
        var decoder = new GameDecoder();
        var state = new PassiveMatchSnapshot();
        foreach (int id in new[] { 300, 302, 306, 354, 328 })
        {
            var f = new GameFixture { Gear = true };
            if (id is 300 or 302) f.Scene(3, initial: id == 300);
            else if (id == 328) { f.B(2); f.N(1); f.I(24); f.I(-1); f.Zero(4); }
            else { if (id == 354) { f.Zero(6); f.B(1); } f.Player(2, 11); }
            var e = decoder.Decode(id, f.Bytes, 0)!;
            var bytes = CaptureContract.Encode(new(1, state.BattleSequence + 1, 1, e));
            Assert.DoesNotContain("enemy_", Encoding.ASCII.GetString(bytes));
            Assert.DoesNotContain("discard-example", Encoding.ASCII.GetString(bytes));
            var frame = await CaptureContract.ReadAsync(new MemoryStream(bytes), default);
            state = state.Apply(frame);
            Assert.Equal(new ushort[] { 400, 352 }, state.Roster.Value[0].Equipment);
            Assert.Equal<StoredEquipment>([new(427, 0), new(313, id == 328 ? -1 : -2)], state.Equips);
            Assert.Equal<short?>(30, state.Hp);
            Assert.Equal<ushort?>(6, state.HpCost);
            var escaped = Assert.Single(state.Escaped);
            Assert.Equal("猎狗pro", CaptureContract.Enemies[escaped.Enemy].Normal);
            Assert.Equal(2, escaped.Count);
        }
        var runtime = new GameFixture { RuntimeOnly = true };
        runtime.Scene(7);
        var end = decoder.Decode(302, runtime.Bytes, 0)!;
        Assert.Equal<short?>(20, end.Hp);
        Assert.Empty(end.Escaped);
        Assert.Null(end.HpCost);
        Assert.True(state.Apply(new(1, 6, 2, end)).Equips.IsDefault);
        Assert.True(state.Invalidate(false).Equips.IsDefault);
        var ending = new GameFixture { Gear = true };
        ending.Scene(8, initial: true);
        var settled = decoder.Decode(300, ending.Bytes, 3)!;
        Assert.True(settled.Equips.IsDefault);
        Assert.True(settled.Pieces.IsDefault);
    }

    [Fact]
    public async Task InvalidEquipmentSlotsAndEscapeIndicesAreRejected()
    {
        var scene = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Seat: 1, Round: new(1, 3));
        foreach (var invalid in new[] { scene with { Pieces = [new(1, 0, [311])] }, scene with { Equips = [new(428, 0)] },
            scene with { Pieces = [new(1, 0, [.. Enumerable.Repeat((ushort)312, 128)])], Equips = [new(313, 0)] },
            scene with { Equips = [new(312, 1)] }, scene with { Escaped = [new(65535, 1)] },
            scene with { Escaped = [new(1, 0)] }, scene with { Escaped = [new(1, 1), new(1, 2)] },
            scene with { View = ViewOwnership.Spectating, Hp = 1 }, scene with { View = ViewOwnership.Spectating, Equips = [new(312, 0)] } })
        {
            var bytes = CaptureContract.Encode(new(1, 1, 1, invalid));
            await Assert.ThrowsAsync<InvalidDataException>(() => CaptureContract.ReadAsync(new MemoryStream(bytes), default).AsTask());
        }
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
        Assert.True(other.Equips.IsDefault);
        Assert.Null(other.Hp);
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
