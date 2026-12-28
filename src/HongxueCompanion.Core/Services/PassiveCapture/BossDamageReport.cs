using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace HongxueCompanion.Core.Services.PassiveCapture;

public sealed record BossSeatDamage(byte Seat, int? Damage, byte Milestone);
public sealed record BossUnitDamage(byte Seat, string Name, bool IsSelf, bool IsElite, bool IsEnvironment,
    int Damage, int? TopRank);

public sealed record BossDamageReport(int Round, string BossName, bool Solo, byte OwnSeat, int? MaxHp,
    int? RemainHp, bool Defeated, ImmutableArray<BossSeatDamage> Seats, ImmutableArray<BossUnitDamage> Units)
{
    [JsonIgnore] public BossSeatDamage Own => Seats.First(s => s.Seat == OwnSeat);
    [JsonIgnore] public long? Dealt => MaxHp is int max && RemainHp is int hp
        ? Solo && Defeated ? Math.Max(max, Own.Damage ?? 0) : max - hp
        : Seats.Any(s => s.Damage.HasValue) ? Seats.Sum(s => (long)s.Damage.GetValueOrDefault()) : null;
    [JsonIgnore] public string Remaining => Defeated ? "已击杀" :
        RemainHp == null ? "未击杀" : MaxHp == null ? $"余 {RemainHp}" : $"余 {Share(RemainHp, MaxHp)}";
    [JsonIgnore] public string OwnShare => SeatShare(Own);

    public static int Percent(int damage, int total) =>
        Math.Clamp((int)MathF.Floor((float)damage / (float)total * 100f), 0, 100);

    public static string Share(int? damage, int? total) =>
        damage.HasValue && total > 0 ? $"{Percent(damage.Value, total.Value)}%" : "—";

    public string SeatShare(BossSeatDamage seat)
    {
        if (seat.Milestone == 0) return Share(seat.Damage, MaxHp);
        return $"{Math.Max((int)seat.Milestone, MaxHp > 0 ? Percent(seat.Damage ?? 0, MaxHp.Value) : 0)}%";
    }

    internal bool Valid(int round) => Round == round && Round is >= 1 and <= 15 && !string.IsNullOrWhiteSpace(BossName) &&
        OwnSeat is >= 1 and <= 4 && MaxHp is not <= 0 && RemainHp is not < 0 && !(RemainHp > MaxHp) &&
        Defeated == (RemainHp == 0) && !Seats.IsDefault && Seats.Length == (Solo ? 1 : 4) &&
        Seats.All(s => s != null && s.Seat is >= 1 and <= 4 && s.Damage is not < 0 && s.Milestone is 0 or 20 or 50 or 80) &&
        Seats.Any(s => s.Seat == OwnSeat) && Seats.DistinctBy(s => s.Seat).Count() == Seats.Length &&
        !Units.IsDefault && Units.Length <= 160 && Units.All(u => u != null && !string.IsNullOrWhiteSpace(u.Name) &&
            u.Seat is >= 1 and <= 4 && u.IsSelf == (u.Seat == OwnSeat) && u.Damage >= 0 &&
            (u.IsSelf || !Solo && u.TopRank.HasValue) && (!u.IsEnvironment || u.IsSelf && u.Name == "场地/策略") &&
            (u.TopRank == null || u.TopRank is >= 1 and <= 3 && u.Damage > 0)) &&
        (MaxHp.HasValue || RemainHp.HasValue || Seats.Any(s => s.Damage > 0 || s.Milestone > 0) || Units.Any(u => u.Damage > 0)) &&
        Units.Where(u => u.TopRank.HasValue).GroupBy(u => u.TopRank).All(g => g.Count() == 1);

    internal BossDamageReport Killed() => this with
    {
        Defeated = true, RemainHp = 0,
        Seats = Solo && MaxHp is int max ? [Own with { Damage = Math.Max(max, Own.Damage ?? 0) }] : Seats
    };

    internal static BossDamageReport? Create(BossCombat c, byte own, string? mode, string? name,
        ImmutableArray<DiySlot> diy, ImmutableArray<Piece> roster, BossDamageReport? previous)
    {
        if (previous?.OwnSeat != own) previous = null;
        if (c.BossMaxHp == null && c.BossRemainHp == null && c.Units.IsEmpty && c.Top.IsEmpty &&
            !c.Seats.Any(s => s.ServerDamage > 0 || s.Uplink > 0 || s.Milestone > 0)) return previous;
        bool solo = previous?.Solo ?? CaptureContract.Modes.Any(m => m.Name == mode &&
            !m.Key.StartsWith("mode_multi_", StringComparison.Ordinal));
        var units = new Dictionary<(byte, string), BossUnitDamage>();
        void Add(byte seat, ushort id, int damage, int? rank = null, byte custom = byte.MaxValue)
        {
            bool self = seat == own;
            if (solo && !self) return;
            bool environment = id == ushort.MaxValue;
            var unit = PassiveChessCatalog.Resolve(id, self ? diy : custom == byte.MaxValue ? [] :
                [new DiySlot((byte)((id - 288) % DiyOperators.Slots), custom)]);
            string label = environment ? "场地/策略" : unit?.OperatorName ?? $"自选槽 {(id - 288) % 12 + 1}";
            var prior = units.GetValueOrDefault((seat, label));
            units[(seat, label)] = new(seat, label, self, unit?.IsElite == true || prior?.IsElite == true,
                environment, Math.Max(damage, prior?.Damage ?? 0), prior?.TopRank ?? rank);
        }

        foreach (var hit in c.Units) Add(own, hit.ChessId, hit.Damage);
        for (int i = 0; i < c.Top.Length; i++)
        {
            var hit = c.Top[i];
            Add(hit.Seat, hit.ChessId, hit.Damage, i + 1, hit.DiyOperator);
        }
        foreach (var piece in roster.AsSpan())
            if (!piece.Bench && piece.ChessId < CaptureContract.FirstEquipment && PassiveChessCatalog.Slot(piece) != null)
                Add(own, piece.ChessId, 0);
        if (previous != null)
            foreach (var old in previous.Units)
            {
                if (!old.IsSelf && !c.Top.IsEmpty) continue;
                var key = (old.Seat, old.Name);
                int? rank = c.Top.IsEmpty ? old.TopRank : null;
                if (!units.TryGetValue(key, out var current)) units[key] = old with { TopRank = rank };
                else units[key] = current with { Damage = Math.Max(old.Damage, current.Damage), TopRank = current.TopRank ?? rank };
            }
        int? max = c.BossMaxHp ?? previous?.MaxHp;
        var seats = ImmutableArray.CreateBuilder<BossSeatDamage>();
        for (byte seat = 1; seat <= 4; seat++)
        {
            if (solo && seat != own) continue;
            var sample = c.Seats[seat - 1];
            long observed = units.Values.Where(u => u.Seat == seat).Sum(u => (long)u.Damage);
            var old = previous?.Seats.FirstOrDefault(s => s.Seat == seat);
            byte milestone = Math.Max(sample.Milestone, old?.Milestone ?? 0);
            int lower = (int)Math.Min(int.MaxValue, Math.Max(observed, sample.Uplink));
            if (milestone > 0 && max.HasValue) lower = Math.Max(lower, (int)((max.Value * (long)milestone + 99) / 100));
            int? damage = sample.ServerDamage ?? (lower > 0 ? Math.Max(lower, old?.Damage ?? 0) : old?.Damage);
            seats.Add(new(seat, damage, milestone));
        }
        long sum = seats.Sum(s => (long)s.Damage.GetValueOrDefault());
        int? remaining = c.BossRemainHp ?? (max > sum ? max - (int)sum : previous?.RemainHp);
        if (remaining > max) remaining = null;
        var result = new BossDamageReport(c.Round, !string.IsNullOrEmpty(name) ? name : previous?.BossName ??
            (c.Round == 15 ? "隐秘首领" : "常规首领"), solo, own, max, remaining, false, seats.ToImmutable(),
            [.. units.Values.OrderByDescending(u => u.Damage).ThenBy(u => u.Seat)]);
        return c.Defeated || previous?.Defeated == true ? result.Killed() : result;
    }

    public static string? HighlightFor(RunTimeline? timeline) => timeline?.Rounds
        .OrderByDescending(r => r.Round).Select(r => r.BossDamage?.Highlight()).FirstOrDefault(text => text != null);

    public string? Highlight()
    {
        string suffix = Defeated ? "" : $" · {Remaining}";
        if (!Solo)
        {
            var top = Units.Where(u => u.IsSelf && u.TopRank.HasValue).MinBy(u => u.TopRank);
            return top == null ? null : $"Top{top.TopRank} · R{Round} {top.Name} {Share(top.Damage, MaxHp)} · 我方 {OwnShare}{suffix}";
        }
        string title = Round == 15 ? "隐秘" : $"R{Round}";
        if (!Defeated) title += " " + Remaining;
        var leaders = Units.Where(u => u.Damage > 0 && !u.IsEnvironment).Take(2);
        return string.Join(" · ", leaders.Select(u => $"{u.Name} {Share(u.Damage, MaxHp)}").Prepend(title));
    }
}
