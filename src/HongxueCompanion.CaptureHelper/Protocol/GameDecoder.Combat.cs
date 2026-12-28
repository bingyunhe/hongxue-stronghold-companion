using System.Collections.Immutable;
using static System.Buffers.Binary.BinaryPrimitives;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.CaptureHelper;

internal sealed partial class GameDecoder
{
    private CombatAccumulator? _combat;
    private bool _betweenBosses;
    private Dictionary<(byte Seat, byte Slot), byte> _teamDiy = [];
    private readonly record struct RuntimeRow(short Hp, bool Finished, int Damage);
    private readonly record struct Hit(int Damage, int Instance, int Source, byte Seat);
    private readonly record struct Batch(int Seq, byte Uid, ImmutableArray<Hit> Hits)
    {
        public bool Equals(Batch other) => Seq == other.Seq && Uid == other.Uid &&
            Hits.AsSpan().SequenceEqual(other.Hits.AsSpan());
        public override int GetHashCode() => HashCode.Combine(Seq, Uid, Hits.Length, Hits[0]);
    }

    private static Dictionary<byte, RuntimeRow> Runtime(ref Reader r)
    {
        var result = new Dictionary<byte, RuntimeRow>();
        for (int n = r.Count(4); n > 0; n--)
        {
            byte seat = r.Seat();
            var status = r.Take(13);
            if (!result.TryAdd(seat, new(ReadInt16BigEndian(status[3..5]), status[0] != 0,
                ReadInt32BigEndian(status[9..13])))) throw new InvalidDataException();
        }
        return result;
    }

    private sealed class CombatAccumulator(byte round)
    {
        internal readonly byte Round = round;
        internal readonly CombatSeat[] Seats = new CombatSeat[4];
        internal readonly Dictionary<ushort, int> Units = [];
        internal readonly HashSet<Batch> Seen = [];
        internal int HitCount;
        internal (int, int) HealthStep = (int.MinValue, -1), RankStep = (int.MinValue, -1);
        internal ImmutableArray<RankedUnit> Top = [];
        internal int? Max, Remain;
        internal short? Hp;
        internal bool Dirty;
        internal long? LastSent;

        internal void Update(Dictionary<byte, RuntimeRow> rows)
        {
            foreach (var (seat, row) in rows)
            {
                ref var s = ref Seats[seat - 1];
                var next = s with { Finished = row.Finished,
                    ServerDamage = row.Damage < 0 ? s.ServerDamage : Math.Max(row.Damage, s.ServerDamage ?? 0) };
                Dirty |= s != next;
                s = next;
            }
        }

        internal BossCombat Snapshot() => new(Round, Max, Remain, Remain == 0, [.. Seats],
            [.. Units.Select(u => new CombatUnit(u.Key, u.Value))], Top);
    }

    private BossCombat? SceneCombat(byte round, byte phase, int? max, byte mask, Dictionary<byte, RuntimeRow> rows)
    {
        if (_round == 14 && round == 15 && phase is not (4 or 6 or 104)) _betweenBosses = true;
        if (round != 15 || phase is 4 or 6 or 104) _betweenBosses = false;
        if (round == 0 || _seat == 0 || _view != ViewOwnership.Own)
        {
            if (_round != round) _combat = null;
            return null;
        }
        // A preparation can carry the previous battle's final runtime counters.
        bool settlement = _betweenBosses && _round == 14;
        if (_betweenBosses && !settlement) return null;
        if (!settlement && _combat?.Round != round) _combat = null;
        byte battle = settlement ? (byte)14 : round;
        // Runtime counters and hits alone cannot distinguish ordinary waves.
        if (_combat == null && phase is not (6 or 104))
        {
            if (!settlement && phase is not (4 or 7 or 8)) return null;
            if (max == null && !(BossCombat.IsDefeated(mask, battle) && rows.Values.Any(s => s.Damage > 0))) return null;
        }
        var c = _combat ??= new(battle);
        if (max.HasValue && (!settlement || c.Max == null) && !(max < c.Remain)) c.Max = max;
        if (BossCombat.IsDefeated(mask, c.Round)) c.Remain = 0;
        if (!settlement || rows.Values.Any(s => s.Damage > 0)) c.Update(rows);
        c.Dirty = false;
        c.Hp = null;
        var snapshot = c.Snapshot();
        if (settlement) _combat = null;
        return snapshot;
    }

    internal CaptureEvent? Flush(long now, bool force = false)
    {
        if (_combat is not { Dirty: true } c || _seat == 0 || _view != ViewOwnership.Own ||
            !force && c.LastSent is long last && now - last < 250) return null;
        c.Dirty = false;
        c.LastSent = now;
        return new(EventKind.BossCombat, Seat: _seat, View: _view, Combat: c.Snapshot(), Hp: c.Hp);
    }

    internal CaptureEvent? Hits(ReadOnlySpan<byte> data, long now)
    {
        if (_betweenBosses || _combat is not { } c || _seat == 0 || _view != ViewOwnership.Own) return null;
        var r = new Reader(data);
        int seq = r.Int();
        byte uid = r.Byte();
        var hits = ImmutableArray.CreateBuilder<Hit>();
        for (int n = r.Count(); n > 0; n--)
        {
            byte op = r.Byte();
            int size = r.Short();
            if (op != 3 || size != 4) { r.Take(size * 4); continue; }
            int damage = r.Int(), instance = r.Int(), source = r.Int(), seat = r.Int();
            if (damage is > 0 and < 300_000 && seat is >= 1 and <= 4)
                hits.Add(new(damage, instance, source, (byte)seat));
        }
        r.Finish();
        if (hits.Count == 0) return null;
        // Bound replay history even on a malformed, endlessly repeating combat stream.
        if (c.HitCount + hits.Count > 65536 || !c.Seen.Add(new(seq, uid, hits.ToImmutable()))) return null;
        c.HitCount += hits.Count;
        foreach (var hit in hits)
        {
            ref var seat = ref c.Seats[hit.Seat - 1];
            if (seat.Uplink > int.MaxValue - hit.Damage) continue;
            seat = seat with { Uplink = seat.Uplink + hit.Damage };
            c.Dirty = true;
            if (hit.Seat != _seat) continue;
            ushort id = hit.Instance >= 0 && _pieces.TryGetValue(hit.Instance, out var piece) &&
                piece < CaptureContract.FirstEquipment ? piece : ushort.MaxValue;
            if (c.Units.Count >= 128 && !c.Units.ContainsKey(id)) id = ushort.MaxValue;
            c.Units[id] = c.Units.GetValueOrDefault(id) + hit.Damage;
        }
        return Flush(now);
    }

    private CaptureEvent? CombatUpdate(int id, ref Reader r, long now)
    {
        if (_betweenBosses || _combat is not { } c || _seat == 0 || _view != ViewOwnership.Own) return null;
        bool force = false;
        if (id == 310)
        {
            var rows = Runtime(ref r);
            r.Finish();
            force = rows.Any(pair => pair.Value.Finished && !c.Seats[pair.Key - 1].Finished);
            c.Update(rows);
            if (rows.TryGetValue(_seat, out var own))
            {
                c.Dirty |= c.Hp != own.Hp;
                c.Hp = own.Hp;
            }
        }
        else if (id == 366)
        {
            byte seat = r.Byte();
            int code = ReadInt16BigEndian(r.Take(2));
            if (seat is < 1 or > 4 || code is < 7 or > 9) return null;
            r.Skip(r.Count());
            r.Rows(4);
            r.Finish();
            byte percent = (byte)(20 + (code - 7) * 30);
            ref var row = ref c.Seats[seat - 1];
            if (row.Milestone >= percent) return null;
            row = row with { Milestone = percent };
            c.Dirty = true;
        }
        else
        {
            var health = c.HealthStep;
            var rank = c.RankStep;
            var remain = c.Remain;
            var top = c.Top;
            for (int n = id == 344 ? r.Count() : 1; n > 0; n--)
            {
                int seq = r.Int();
                r.Int();
                int count = r.Count();
                for (int i = 0; i < count; i++)
                {
                    byte op = r.Byte();
                    int size = r.Short();
                    var values = r.Take(size * 4);
                    var step = (seq, i);
                    if (op == 8 && size >= 2 && step.CompareTo(health) > 0 && remain != 0)
                    {
                        int hp = ReadInt32BigEndian(values);
                        if (hp < 0 || hp > c.Max) continue;
                        remain = hp;
                        health = step;
                    }
                    if (op != 20 || size == 0 || size % 3 != 0 || step.CompareTo(rank) <= 0) continue;
                    var entries = ImmutableArray.CreateBuilder<RankedUnit>(3);
                    while (!values.IsEmpty && entries.Count < 3)
                    {
                        int seat = ReadInt32BigEndian(values), chess = ReadInt32BigEndian(values[4..]);
                        int damage = ReadInt32BigEndian(values[8..]);
                        values = values[12..];
                        if (seat is < 1 or > 4 || chess is < 0 or >= CaptureContract.FirstEquipment || damage <= 0) continue;
                        byte diy = chess >= 288 && _teamDiy.TryGetValue(((byte)seat, (byte)((chess - 288) % 12)), out byte opId)
                            ? opId : byte.MaxValue;
                        entries.Add(new((byte)seat, (ushort)chess, damage, diy));
                    }
                    if (entries.Count == 0) continue;
                    top = entries.ToImmutable();
                    rank = step;
                }
            }
            r.Finish();
            force = remain == 0 && c.Remain != 0 || c.Top.IsEmpty && !top.IsEmpty;
            c.Dirty |= remain != c.Remain || !top.AsSpan().SequenceEqual(c.Top.AsSpan());
            c.Remain = remain;
            c.HealthStep = health;
            c.Top = top;
            c.RankStep = rank;
        }
        return Flush(now, force);
    }
}
