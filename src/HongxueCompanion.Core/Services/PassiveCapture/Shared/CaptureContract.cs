using System.Collections.Immutable;
using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.Core.Services.PassiveCapture;

public enum ViewOwnership : byte { Unknown, Own, Spectating }
public enum CaptureState : byte
{
    Off, Starting, Waiting, Pc, Emulator, Proxy, Conflict, Permission, Unavailable,
    IdentityFailed, JobFailed, Interrupted, Busy, CleanupFailed, LoopbackPc, LoopbackEmulator
}

public enum FieldSide : byte { Left, Right }
public sealed record RoundState(byte Round, byte? Phase, FieldSide? Side = null);
public readonly record struct ShopSlot(byte Slot, byte Price, ushort ChessId, bool Frozen);
public sealed record EconomyState(byte Money, byte Level, byte FreeRefresh, byte UpgradeCost, ImmutableArray<ShopSlot> Slots);
public readonly record struct StoredEquipment(ushort EquipId, int Position);
public readonly record struct EscapedEnemy(ushort Enemy, ushort Count);
public readonly record struct Piece(ushort ChessId, int Position, ImmutableArray<ushort> Equipment = default,
    byte Direction = byte.MaxValue)
{
    public bool Equals(Piece other) => ChessId == other.ChessId && Position == other.Position && Direction == other.Direction
        && Equipment.AsSpan().SequenceEqual(other.Equipment.AsSpan());
    public override int GetHashCode() => HashCode.Combine(ChessId, Position, Direction);
    public bool Bench => Position <= 0;
    public int? BenchIndex => Bench ? -Position : null;
    public int? Row => Bench ? null : Position >> 16;
    public int? Column => Bench ? null : Position & 65535;
}
public sealed record Pools(ushort Enemies, ushort Decisions, ushort Options);

internal enum EventKind : ushort
{
    Status = 1, RoomLost, BattleLost, View, BossCombat, Opening = 300, Scene = 302, Plan = 303, Preparation = 306,
    Movement = 328, Purchase = 354, Bans = 802
}

public readonly record struct WaveForecast(byte Round, byte Type)
{
    public string Category => Type > 0 && Type <= CaptureContract.Training.Length
        ? CaptureContract.Training[Type - 1].Name : "未知波次";
}
public readonly partial record struct MatchBond(byte Id, bool Active, ushort Layers, byte Count);
public readonly record struct MatchEffect(byte Index, int Value);
internal readonly record struct PresetCount(ushort PresetIndex, byte Copies);

internal readonly record struct SpawnPreview(byte Type, ushort Enemy, byte ActionIndex, byte Count, byte Number);

internal sealed record CaptureEvent(EventKind Kind, CaptureState Status = CaptureState.Off,
    ViewOwnership View = ViewOwnership.Unknown, byte Seat = 0, RoundState? Round = null,
    EconomyState? Economy = null, ImmutableArray<Piece> Pieces = default,
    ImmutableArray<byte> Bans = default, Pools? Pools = null, ImmutableArray<DiySlot> Diy = default,
    byte Mode = byte.MaxValue, byte Boss = byte.MaxValue, ImmutableArray<byte> Training = default,
    ImmutableArray<SpawnPreview> Preview = default, bool UnknownEnemy = false, byte Stage = byte.MaxValue,
    byte HiddenBoss = byte.MaxValue, ImmutableArray<WaveForecast> Waves = default,
    ImmutableArray<MatchBond> MatchBonds = default, ImmutableArray<MatchEffect> Effects = default,
    ImmutableArray<PresetCount> TeammatePresets = default, ImmutableArray<StoredEquipment> Equips = default,
    short? Hp = null, ushort? HpCost = null, ImmutableArray<EscapedEnemy> Escaped = default,
    ushort IncompleteRounds = 0, BossCombat? Combat = null, byte DefeatedMask = 0)
{
    internal bool Room => Kind is EventKind.Bans or EventKind.RoomLost;
}

internal readonly record struct Envelope(long Generation, long Sequence, long Timestamp, CaptureEvent Event);

// Only numeric game fields cross the boundary. There is deliberately no string,
// blob, extension dictionary or arbitrary command in either direction.
internal static partial class CaptureContract
{
    private const ushort Version = 3;
    internal const byte Start = 1, Stop = 2;
    internal const int HeaderSize = 32, MaxPayload = 4096;
    internal const int PlanLimit = 600;
    internal const int PresetCountLimit = 144;
    internal const ushort FirstEquipment = 312, LastEquipment = 427;
    internal static bool IsEquipment(ushort id) => id is >= FirstEquipment and <= LastEquipment;
    internal const string Prefix = "HongxueCompanion.Capture.";
    internal const string Helper = "HongxueCompanion.CaptureHelper.exe";
    internal static readonly (string Key, string MapId)[] Stages =
    [
        ("act3autochess_m01", "desert_crates"), ("act3autochess_m02", "desert_cactus"),
        ("act3autochess_m03", "desert_steel"), ("act3autochess_m04", "desert_laser"),
        ("act3autochess_m05", "city"), ("act3autochess_m06", "desert_camo"),
        ("act3autochess_m09", "snow"), ("act3autochess_m10", "palace"),
        ("act3autochess_m11", "snow_ice"), ("act3autochess_m12", "palace_arrows")
    ];
    internal static readonly string[] Bonds =
    [
        "yanShip", "sargonShip", "victoriaShip", "kjeragShip", "egirShip", "siracusaShip",
        "kazimierzShip", "ursusShip", "iberiaShip", "lethaniaShip", "preciShip", "swiftShip",
        "skillfulShip", "steadShip", "deputShip", "visiShip", "miraShip", "investShip", "raidShip",
        "indomShip", "maniShip", "emptyShip", "soloShip", "suntShip", "docShip", "arcaneShip"
    ];

    internal static string? PhaseName(int code) => code switch
    {
        1 => "加载", 2 or 103 => "决策", 3 or 102 => "休整", 4 => "战斗", 5 => "协防",
        6 or 104 => "首领战斗", 7 => "结算", 8 => "结束", 9 => "暂停",
        100 => "等待战斗", 101 => "等待首领战斗", _ => null
    };

    private static byte CheckedDirection(byte direction) =>
        direction is <= 3 or byte.MaxValue ? direction : throw new InvalidDataException();

    internal static byte[] Encode(Envelope frame)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        var e = frame.Event;
        w.Write(Version);
        w.Write((ushort)e.Kind);
        w.Write(0);
        w.Write(frame.Generation);
        w.Write(frame.Sequence);
        w.Write(frame.Timestamp);
        w.Write((byte)e.Status);
        w.Write((byte)e.View);
        w.Write(e.Seat);
        w.Write(e.Round?.Round ?? byte.MaxValue);
        w.Write(e.Round?.Phase ?? byte.MaxValue);
        if (e.Economy is { } economy)
        {
            w.Write(checked((byte)economy.Slots.Length));
            w.Write(economy.Money);
            w.Write(economy.Level);
            w.Write(economy.FreeRefresh);
            w.Write(economy.UpgradeCost);
            foreach (var slot in economy.Slots)
            {
                w.Write(slot.Slot);
                w.Write(slot.Price);
                w.Write(slot.ChessId);
                w.Write(slot.Frozen);
            }
        }
        else w.Write(byte.MaxValue);
        if (e.Pieces.IsDefault) w.Write(byte.MaxValue);
        else
        {
            w.Write(checked((byte)e.Pieces.Length));
            foreach (var piece in e.Pieces)
            {
                w.Write(piece.ChessId);
                w.Write(piece.Position);
                w.Write(CheckedDirection(piece.Direction));
                w.Write(checked((byte)piece.Equipment.AsSpan().Length));
                foreach (var id in piece.Equipment.AsSpan()) w.Write(id);
            }
        }
        w.Write(e.Equips.IsDefault ? byte.MaxValue : checked((byte)e.Equips.Length));
        foreach (var item in e.Equips.AsSpan()) { w.Write(item.EquipId); w.Write(item.Position); }
        w.Write(e.Hp.HasValue);
        if (e.Hp is short hp) w.Write(hp);
        w.Write(e.HpCost.HasValue);
        if (e.HpCost is ushort cost) w.Write(cost);
        w.Write(checked((ushort)e.Escaped.AsSpan().Length));
        foreach (var escaped in e.Escaped.AsSpan())
        {
            w.Write(escaped.Enemy);
            w.Write(escaped.Count);
        }
        if (e.Bans.IsDefault) w.Write(byte.MaxValue);
        else { w.Write(checked((byte)e.Bans.Length)); w.Write(e.Bans.AsSpan()); }
        w.Write(e.Pools != null);
        if (e.Pools is { } pools) { w.Write(pools.Enemies); w.Write(pools.Decisions); w.Write(pools.Options); }
        if (e.Kind is EventKind.Bans or EventKind.Opening) w.Write(e.Mode);
        if (e.Kind == EventKind.Opening)
        {
            w.Write(e.Stage);
            w.Write(e.Boss);
            w.Write(e.HiddenBoss);
            w.Write(checked((byte)e.Training.AsSpan().Length));
            w.Write(e.Training.AsSpan());
            w.Write(checked((byte)e.Waves.AsSpan().Length));
            foreach (var wave in e.Waves.AsSpan()) { w.Write(wave.Round); w.Write(wave.Type); }
        }
        if (e.Kind is EventKind.Opening or EventKind.Scene or EventKind.Plan)
        {
            if (e.Kind == EventKind.Plan)
            {
                if (e != new CaptureEvent(EventKind.Plan, Preview: e.Preview, IncompleteRounds: e.IncompleteRounds)
                    || e.Preview.AsSpan().Length > PlanLimit) throw new InvalidDataException();
                w.Write(e.IncompleteRounds);
                w.Write((ushort)e.Preview.AsSpan().Length);
            }
            else
            {
                // Reuse the scene flag byte so full non-boss scenes still fit MaxPayload.
                w.Write((byte)((e.UnknownEnemy ? 1 : 0) | e.DefeatedMask << 1 | (e.Combat != null ? 8 : 0)));
                w.Write(checked((byte)e.Preview.AsSpan().Length));
            }
            foreach (var row in e.Preview.AsSpan())
            {
                w.Write(row.Type);
                w.Write(row.Enemy);
                w.Write(row.ActionIndex);
                w.Write(row.Count);
                w.Write(row.Number);
            }
        }
        if (e.Kind is EventKind.Opening or EventKind.Scene)
        {
            w.Write(checked((byte)e.TeammatePresets.AsSpan().Length));
            foreach (var item in e.TeammatePresets.AsSpan()) { w.Write(item.PresetIndex); w.Write(item.Copies); }
        }
        if (e.Kind is EventKind.Opening or EventKind.Scene or EventKind.Preparation or EventKind.Purchase or EventKind.Movement)
        {
            w.Write(e.MatchBonds.IsDefault ? byte.MaxValue : checked((byte)e.MatchBonds.Length));
            foreach (var bond in e.MatchBonds.AsSpan())
            {
                w.Write(bond.Id); w.Write(bond.Active); w.Write(bond.Layers); w.Write(bond.Count);
            }
            w.Write(e.Effects.IsDefault ? byte.MaxValue : checked((byte)e.Effects.Length));
            foreach (var effect in e.Effects.AsSpan()) { w.Write(effect.Index); w.Write(effect.Value); }
        }
        if (e.Kind is EventKind.Opening or EventKind.Scene or EventKind.BossCombat)
        {
            if (e.Kind == EventKind.BossCombat && (e.Combat == null || e.DefeatedMask != 0 ||
                e != new CaptureEvent(e.Kind, View: ViewOwnership.Own, Seat: e.Seat, Hp: e.Hp, Combat: e.Combat)) ||
                e.DefeatedMask > 3) throw new InvalidDataException();
            e.Combat?.Write(w);
        }
        else if (e.Combat != null || e.DefeatedMask != 0) throw new InvalidDataException();
        if (!e.Diy.IsDefaultOrEmpty)
        {
            w.Write(checked((byte)e.Diy.Length));
            foreach (var entry in e.Diy) { w.Write(entry.Slot); w.Write(entry.Operator); }
        }
        if (buffer.Length > MaxPayload + HeaderSize) throw new InvalidDataException();
        var bytes = buffer.ToArray();
        WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - HeaderSize);
        return bytes;
    }

    internal static async ValueTask<Envelope> ReadAsync(Stream stream, CancellationToken cancellation)
    {
        var header = new byte[HeaderSize];
        await stream.ReadExactlyAsync(header, cancellation).ConfigureAwait(false);
        var kind = (EventKind)ReadUInt16LittleEndian(header.AsSpan(2));
        var length = ReadInt32LittleEndian(header.AsSpan(4));
        long gen = ReadInt64LittleEndian(header.AsSpan(8)), sequence = ReadInt64LittleEndian(header.AsSpan(16));
        long time = ReadInt64LittleEndian(header.AsSpan(24));
        if (ReadUInt16LittleEndian(header) != Version || !Enum.IsDefined(kind) ||
            length is < 9 or > MaxPayload || gen < 1 || sequence < 1 || time < 0)
            throw new InvalidDataException();
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, cancellation).ConfigureAwait(false);
        using var r = new BinaryReader(new MemoryStream(bytes));
        var status = (CaptureState)r.ReadByte();
        var view = (ViewOwnership)r.ReadByte();
        byte seat = r.ReadByte(), number = r.ReadByte(), code = r.ReadByte();
        if (!Enum.IsDefined(status) || !Enum.IsDefined(view) || seat > 4 ||
            number is > 15 and not 255 || code != 255 && (number == 255 || PhaseName(code) == null))
            throw new InvalidDataException();
        RoundState? round = number == 255 ? null : new(number, code == 255 ? null : code);
        EconomyState? economy = null;
        int goods = r.ReadByte();
        if (goods != 255)
        {
            if (goods > 32) throw new InvalidDataException();
            byte money = r.ReadByte(), level = r.ReadByte(), free = r.ReadByte(), upgradeCost = r.ReadByte();
            var slots = ImmutableArray.CreateBuilder<ShopSlot>(goods);
            for (int i = 0; i < goods; i++)
                slots.Add(new(r.ReadByte(), r.ReadByte(), r.ReadUInt16(), Flag()));
            economy = new(money, level, free, upgradeCost, slots.MoveToImmutable());
        }
        ImmutableArray<Piece> pieces = default;
        int equipmentCount = 0;
        int count = r.ReadByte();
        if (count != 255)
        {
            if (count > 128) throw new InvalidDataException();
            var list = ImmutableArray.CreateBuilder<Piece>(count);
            for (int i = 0; i < count; i++)
            {
                ushort chess = r.ReadUInt16();
                int position = r.ReadInt32();
                byte direction = CheckedDirection(r.ReadByte());
                int attached = r.ReadByte();
                equipmentCount += attached;
                if (equipmentCount > 128) throw new InvalidDataException();
                var ids = ImmutableArray.CreateBuilder<ushort>(attached);
                for (int j = 0; j < attached; j++) ids.Add(ReadEquipment());
                list.Add(new(chess, position, ids.MoveToImmutable(), direction));
            }
            pieces = list.MoveToImmutable();
        }
        ImmutableArray<StoredEquipment> equips = default;
        int stored = r.ReadByte();
        if (stored != byte.MaxValue)
        {
            if (equipmentCount + stored > 128) throw new InvalidDataException();
            var items = ImmutableArray.CreateBuilder<StoredEquipment>(stored);
            for (int i = 0; i < stored; i++)
            {
                ushort id = ReadEquipment();
                int position = r.ReadInt32();
                if (position is > 0 or < -127) throw new InvalidDataException();
                items.Add(new(id, position));
            }
            equips = items.MoveToImmutable();
        }
        short? hp = Flag() ? r.ReadInt16() : null;
        ushort? cost = Flag() ? r.ReadUInt16() : null;
        int leaks = r.ReadUInt16();
        if (leaks > Enemies.Length || (leaks > 0 || cost.HasValue) && kind is not (EventKind.Scene or EventKind.Opening)
            || hp.HasValue && kind is not (EventKind.BossCombat or EventKind.Opening or EventKind.Scene or EventKind.Preparation or EventKind.Purchase))
            throw new InvalidDataException();
        var escaped = ImmutableArray.CreateBuilder<EscapedEnemy>(leaks);
        for (int i = 0; i < leaks; i++)
        {
            ushort index = r.ReadUInt16(), total = r.ReadUInt16();
            if (index >= Enemies.Length || total == 0 || i > 0 && index <= escaped[i - 1].Enemy) throw new InvalidDataException();
            escaped.Add(new(index, total));
        }
        int bansCount = r.ReadByte();
        ImmutableArray<byte> bans = default;
        if (bansCount != 255)
        {
            if (bansCount > Bonds.Length) throw new InvalidDataException();
            bans = [.. r.ReadBytes(bansCount)];
            if (bans.Any(b => b >= Bonds.Length)) throw new InvalidDataException();
        }
        Pools? pools = Flag() ? new(r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16()) : null;
        byte mode = kind is EventKind.Bans or EventKind.Opening ? r.ReadByte() : byte.MaxValue;
        if (mode != byte.MaxValue && mode >= Modes.Length) throw new InvalidDataException();
        byte stage = byte.MaxValue, boss = byte.MaxValue, hiddenBoss = byte.MaxValue;
        ImmutableArray<WaveForecast> waves = default;
        ImmutableArray<byte> training = default;
        if (kind == EventKind.Opening)
        {
            stage = r.ReadByte();
            boss = r.ReadByte();
            hiddenBoss = r.ReadByte();
            int size = r.ReadByte();
            if (stage != byte.MaxValue && stage >= Stages.Length || boss != byte.MaxValue && boss >= Bosses.Length ||
                hiddenBoss != byte.MaxValue && hiddenBoss >= Bosses.Length ||
                size > 3) throw new InvalidDataException();
            if (size > 0)
            {
                training = [.. r.ReadBytes(size)];
                if (training.Any(i => i >= Training.Length) || training.Distinct().Count() != size)
                    throw new InvalidDataException();
            }
            int total = r.ReadByte();
            if (total > 15) throw new InvalidDataException();
            var forecasts = ImmutableArray.CreateBuilder<WaveForecast>(total);
            int seen = 0;
            for (int i = 0; i < total; i++)
            {
                byte wave = r.ReadByte(), type = r.ReadByte();
                if (wave is < 1 or > 15 || (seen & (1 << wave)) != 0 || type == 0 || type > Training.Length)
                    throw new InvalidDataException();
                seen |= 1 << wave;
                forecasts.Add(new(wave, type));
            }
            waves = forecasts.MoveToImmutable();
        }
        ImmutableArray<SpawnPreview> preview = default;
        ImmutableArray<PresetCount> teammates = default;
        bool unknown = false, hasCombat = kind == EventKind.BossCombat;
        byte defeatedMask = 0;
        ushort incomplete = 0;
        if (kind is EventKind.Opening or EventKind.Scene or EventKind.Plan)
        {
            int size;
            if (kind == EventKind.Plan)
            {
                incomplete = r.ReadUInt16();
                size = r.ReadUInt16();
                if ((incomplete & 1) != 0 || size == 0 && incomplete == 0 || size > PlanLimit ||
                    length - r.BaseStream.Position != size * 6) throw new InvalidDataException();
            }
            else
            {
                byte flags = r.ReadByte();
                if (flags > 15) throw new InvalidDataException();
                unknown = (flags & 1) != 0;
                defeatedMask = (byte)((flags >> 1) & 3);
                hasCombat = (flags & 8) != 0;
                size = r.ReadByte();
            }
            var rows = ImmutableArray.CreateBuilder<SpawnPreview>(size);
            for (int i = 0; i < size; i++)
            {
                byte type = r.ReadByte();
                ushort enemy = r.ReadUInt16();
                if (enemy >= Enemies.Length) throw new InvalidDataException();
                byte action = r.ReadByte(), amount = r.ReadByte(), wave = r.ReadByte();
                if (kind == EventKind.Plan && (amount == 0 || wave is < 1 or > 15)) throw new InvalidDataException();
                rows.Add(new(type, enemy, action, amount, wave));
            }
            preview = rows.MoveToImmutable();
        }
        if (kind is EventKind.Opening or EventKind.Scene)
        {
            int size = r.ReadByte();
            if (size > PresetCountLimit) throw new InvalidDataException();
            var counts = ImmutableArray.CreateBuilder<PresetCount>(size);
            for (int i = 0; i < size; i++)
            {
                ushort index = r.ReadUInt16();
                byte copies = r.ReadByte();
                if (index >= PresetCountLimit || copies == 0 || i > 0 && index <= counts[i - 1].PresetIndex)
                    throw new InvalidDataException();
                counts.Add(new(index, copies));
            }
            teammates = counts.MoveToImmutable();
        }
        ImmutableArray<MatchBond> bonds = default;
        ImmutableArray<MatchEffect> effects = default;
        if (kind is EventKind.Opening or EventKind.Scene or EventKind.Preparation or EventKind.Purchase or EventKind.Movement)
        {
            int size = r.ReadByte();
            if (size != byte.MaxValue)
            {
                if (size > Bonds.Length) throw new InvalidDataException();
                var entries = ImmutableArray.CreateBuilder<MatchBond>(size);
                int seen = 0;
                for (int i = 0; i < size; i++)
                {
                    byte id = r.ReadByte();
                    if (id == 0 || id > Bonds.Length || (seen & (1 << id)) != 0) throw new InvalidDataException();
                    seen |= 1 << id;
                    entries.Add(new(id, Flag(), r.ReadUInt16(), r.ReadByte()));
                }
                bonds = entries.MoveToImmutable();
            }
            size = r.ReadByte();
            if (size != byte.MaxValue)
            {
                if (size > 128 || kind == EventKind.Movement) throw new InvalidDataException();
                var entries = ImmutableArray.CreateBuilder<MatchEffect>(size);
                for (int i = 0; i < size; i++)
                {
                    byte index = r.ReadByte();
                    if (index != byte.MaxValue && index >= EffectKeys.Length) throw new InvalidDataException();
                    entries.Add(new(index, r.ReadInt32()));
                }
                effects = entries.MoveToImmutable();
            }
        }
        var combat = hasCombat ? BossCombat.Read(r) : null;
        if (combat != null && kind != EventKind.BossCombat && round?.Round != combat.Round &&
            !(kind == EventKind.Scene && round is { Round: 15, Phase: not (4 or 6 or 104) } && combat.Round == 14)) throw new InvalidDataException();
        ImmutableArray<DiySlot> diy = default;
        if (kind == EventKind.Opening && r.BaseStream.Position < length)
        {
            int size = r.ReadByte();
            if (size is 0 or > DiyOperators.Slots || length - r.BaseStream.Position != size * 2)
                throw new InvalidDataException();
            var slots = ImmutableArray.CreateBuilder<DiySlot>(size);
            int seen = 0;
            for (int i = 0; i < size; i++)
            {
                byte slot = r.ReadByte(), op = r.ReadByte();
                if (slot >= DiyOperators.Slots || op >= DiyOperators.Entries.Length || (seen & (1 << slot)) != 0)
                    throw new InvalidDataException();
                seen |= 1 << slot;
                slots.Add(new(slot, op));
            }
            diy = slots.MoveToImmutable();
        }
        bool personal = combat != null || economy != null || !pieces.IsDefault || !diy.IsDefault || !bonds.IsDefault || !effects.IsDefault
            || !teammates.IsDefaultOrEmpty || !equips.IsDefault || hp.HasValue || cost.HasValue || leaks > 0;
        bool valid = kind switch
        {
            EventKind.Status => status != CaptureState.Off,
            EventKind.Bans => !bans.IsDefault,
            EventKind.BossCombat => combat != null && defeatedMask == 0 && round == null && pools == null &&
                economy == null && pieces.IsDefault && equips.IsDefault,
            EventKind.Plan => !personal && seat == 0 && view == ViewOwnership.Unknown && round == null && pools == null,
            EventKind.Opening or EventKind.Scene => round?.Phase != null,
            EventKind.Preparation or EventKind.Purchase => economy != null && round != null,
            EventKind.Movement => seat > 0,
            _ => true
        };
        if (!valid || r.BaseStream.Position != length || personal && (seat == 0 || view != ViewOwnership.Own) ||
            kind != EventKind.Status && status != CaptureState.Off ||
            kind is not (EventKind.Opening or EventKind.Bans) && !bans.IsDefault ||
            kind is EventKind.Status or EventKind.Bans or EventKind.RoomLost or EventKind.BattleLost or EventKind.View &&
            (personal || round != null || pools != null))
            throw new InvalidDataException();
        return new(gen, sequence, time, new(kind, status, view, seat, round, economy, pieces, bans, pools, diy,
            mode, boss, training, preview, unknown, stage, hiddenBoss, waves, bonds, effects, teammates,
            equips, hp, cost, kind == EventKind.Plan ? default : escaped.MoveToImmutable(), incomplete, combat, defeatedMask));

        ushort ReadEquipment()
        {
            ushort id = r.ReadUInt16();
            return IsEquipment(id) ? id : throw new InvalidDataException();
        }

        bool Flag() => r.ReadByte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException() };
    }
}
