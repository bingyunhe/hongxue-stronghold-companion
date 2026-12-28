using System.Collections.Immutable;

namespace HongxueCompanion.Core.Services.PassiveCapture;

// Four fixed slots in seat order. Missing server samples are distinct from a measured zero.
internal readonly record struct CombatSeat(int? ServerDamage, int Uplink, byte Milestone, bool Finished);
internal readonly record struct CombatUnit(ushort ChessId, int Damage);
internal readonly record struct RankedUnit(byte Seat, ushort ChessId, int Damage, byte DiyOperator = byte.MaxValue);
internal sealed record BossCombat(byte Round, int? BossMaxHp, int? BossRemainHp, bool Defeated,
    ImmutableArray<CombatSeat> Seats, ImmutableArray<CombatUnit> Units, ImmutableArray<RankedUnit> Top)
{
    // SceneTail uses bit 0 for the regular boss and bit 1 for the hidden boss.
    internal static bool IsDefeated(byte mask, int round) => (mask & (round == 15 ? 2 : 1)) != 0;

    private void Validate()
    {
        if (Round is < 1 or > 15 || BossMaxHp is <= 0 || BossRemainHp is < 0 || BossRemainHp > BossMaxHp ||
            Defeated != (BossRemainHp == 0) || Seats.IsDefault || Seats.Length != 4 ||
            Seats.Any(s => s.ServerDamage < 0 || s.Uplink < 0 || s.Milestone is not (0 or 20 or 50 or 80)) ||
            Units.IsDefault || Units.Length > 129 || Units.Any(u => u.Damage <= 0 ||
                u.ChessId >= CaptureContract.FirstEquipment && u.ChessId != ushort.MaxValue) ||
            Units.DistinctBy(u => u.ChessId).Count() != Units.Length ||
            Top.IsDefault || Top.Length > 3 || Top.Any(u => u.Seat is < 1 or > 4 || u.Damage <= 0 ||
                u.ChessId >= CaptureContract.FirstEquipment || u.DiyOperator != byte.MaxValue &&
                (u.ChessId < 288 || u.DiyOperator >= DiyOperators.Entries.Length)))
            throw new InvalidDataException();
    }

    internal void Write(BinaryWriter w)
    {
        Validate();
        w.Write(Round);
        w.Write(BossMaxHp ?? -1);
        w.Write(BossRemainHp ?? -1);
        w.Write(Defeated);
        foreach (var seat in Seats)
        {
            w.Write(seat.ServerDamage ?? -1);
            w.Write(seat.Uplink);
            w.Write(seat.Milestone);
            w.Write(seat.Finished);
        }
        w.Write((byte)Units.Length);
        foreach (var unit in Units) { w.Write(unit.ChessId); w.Write(unit.Damage); }
        w.Write((byte)Top.Length);
        foreach (var unit in Top)
        {
            w.Write(unit.Seat);
            w.Write(unit.ChessId);
            w.Write(unit.Damage);
            w.Write(unit.DiyOperator);
        }
    }

    internal static BossCombat Read(BinaryReader r)
    {
        int? Optional() => r.ReadInt32() switch { -1 => null, int value => value };
        bool Flag() => r.ReadByte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException() };
        byte round = r.ReadByte();
        int? max = Optional(), remain = Optional();
        bool defeated = Flag();
        var seats = ImmutableArray.CreateBuilder<CombatSeat>(4);
        for (int i = 0; i < 4; i++) seats.Add(new(Optional(), r.ReadInt32(), r.ReadByte(), Flag()));
        int n = r.ReadByte();
        if (n > 129) throw new InvalidDataException();
        var units = ImmutableArray.CreateBuilder<CombatUnit>(n);
        for (int i = 0; i < n; i++) units.Add(new(r.ReadUInt16(), r.ReadInt32()));
        int count = r.ReadByte();
        if (count > 3) throw new InvalidDataException();
        var top = ImmutableArray.CreateBuilder<RankedUnit>(count);
        for (int i = 0; i < count; i++) top.Add(new(r.ReadByte(), r.ReadUInt16(), r.ReadInt32(), r.ReadByte()));
        var result = new BossCombat(round, max, remain, defeated, seats.MoveToImmutable(),
            units.MoveToImmutable(), top.MoveToImmutable());
        result.Validate();
        return result;
    }
}
