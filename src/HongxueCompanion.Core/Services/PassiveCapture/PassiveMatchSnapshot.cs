using System.Collections.Immutable;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services.PassiveCapture;

public readonly partial record struct MatchBond
{
    public string Name => PassiveBanSync.Names[CaptureContract.Bonds[Id - 1]];
}

public enum DataFreshness { Missing, Complete, Stale }

public readonly record struct FieldGroup<T>(T? Value, long UpdatedAtMs, DataFreshness Freshness)
{
    internal static FieldGroup<T> Complete(T value, long now) => new(value, now, DataFreshness.Complete);
    internal FieldGroup<T> Stale() => Freshness == DataFreshness.Missing ? this : this with { Freshness = DataFreshness.Stale };
}

public sealed record PassiveMatchSnapshot
{
    public int RunRevision { get; init; }
    public long CaptureRevision { get; init; }
    public long MatchGeneration { get; init; }
    public long RoomStreamGeneration { get; init; }
    public long BattleStreamGeneration { get; init; }
    public long RoomSequence { get; init; }
    public long BattleSequence { get; init; }
    public long Events { get; init; }
    public ViewOwnership ViewOwnership { get; init; }
    public byte? OwnSeat { get; init; }
    public FieldGroup<RoundState> Round { get; init; }
    public FieldGroup<EconomyState> Economy { get; init; }
    public FieldGroup<ImmutableArray<string>> Bans { get; init; }
    public FieldGroup<ImmutableArray<Piece>> Roster { get; init; }
    public ImmutableArray<StoredEquipment> Equips { get; init; }
    public short? Hp { get; init; }
    public ushort? HpCost { get; init; }
    public ImmutableArray<EscapedEnemy> Escaped { get; init; } = [];
    public FieldGroup<Pools> EnemyPool { get; init; }
    public ImmutableArray<WaveForecast> Waves { get; init; } = [];
    public ImmutableArray<MatchBond> Bonds { get; init; } = [];
    public ImmutableArray<MatchEffect> Effects { get; init; } = [];
    public ImmutableDictionary<int, RoundEnemyInfo> KnownRounds { get; init; } = ImmutableDictionary<int, RoundEnemyInfo>.Empty;
    internal ImmutableArray<DiySlot> Diy { get; init; }
    internal ImmutableArray<PresetCount> TeammatePresets { get; init; }
    internal string? Mode { get; init; }
    internal string? MapId { get; init; }
    internal byte BanMode { get; init; } = byte.MaxValue;
    internal IReadOnlySet<string> MissingCovenants => PassiveBanSync.MissingForMode(BanMode);
    internal EnemyResult? OpeningEnemies { get; init; }
    internal RoundEnemyInfo? Preview { get; init; }
    internal bool MatchBans { get; init; }

    internal PassiveMatchSnapshot RestoreOpening(RunTimelineDraft draft, Envelope frame, GarrisonRoundRouteStore? routes)
    {
        var mode = draft.Mode.Length == 0 ? null : draft.Mode;
        var known = KnownRounds;
        foreach (var row in draft.Rounds.Where(r => r.Enemies.Length > 0))
        {
            string[] Names(string kind) => [.. row.Enemies.Where(e => e.Kind == kind).Select(e => e.Name)];
            known = known.SetItem(row.Round, new RoundEnemyInfo(row.Round, Names("常规"))
            {
                Leaders = Names("领袖"), Bounties = Names("悬赏"), FromPreview = true,
                Counts = row.Enemies.GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.First().Count)
            });
        }
        var e = frame.Event;
        int round = Round.Value!.Round;
        // A live preview takes precedence and needs the recovered mode to identify rewards.
        var preview = !e.Preview.IsDefaultOrEmpty || e.UnknownEnemy
            ? PassiveEnemyCatalog.Preview(e, null, routes?.PossibleEnemies(mode, round))
            : known.GetValueOrDefault(round);
        known = preview == null ? known.Remove(round) : known.SetItem(round, preview);
        return this with
        {
            Mode = mode, MapId = draft.MapId.Length == 0 ? null : draft.MapId,
            OpeningEnemies = draft.Boss == "" && draft.HiddenBoss == "" && draft.Training.Length == 0 ? null :
                new(draft.Boss, draft.Training, []) { HiddenBossName = draft.HiddenBoss },
            Bans = FieldGroup<ImmutableArray<string>>.Complete([.. draft.Bans], frame.Timestamp),
            BanMode = draft.BanMode, MatchBans = true, Diy = [.. draft.Diy], Waves = [.. draft.Waves],
            Effects = e.Effects.IsDefault ? [.. draft.Effects] : Effects, KnownRounds = known, Preview = preview
        };
    }

    internal PassiveMatchSnapshot Invalidate(bool room)
    {
        if (room) return MatchBans ? this : this with { Bans = Bans.Stale() };
        return this with
        {
            Round = Round.Stale(), Economy = Economy.Stale(), Roster = Roster.Stale(), Diy = default, TeammatePresets = default,
            Equips = default, Hp = null, HpCost = null, Escaped = [],
            EnemyPool = EnemyPool.Stale(), ViewOwnership = ViewOwnership.Unknown, OwnSeat = null,
            Mode = null, MapId = null, OpeningEnemies = null, Preview = null,
            Waves = [], Bonds = [], Effects = [], KnownRounds = KnownRounds.Clear(),
            Bans = MatchBans ? Bans.Stale() : Bans
        };
    }

    internal PassiveMatchSnapshot Apply(Envelope frame, GarrisonRoundRouteStore? routes = null)
    {
        var e = frame.Event;
        if (e.Kind == EventKind.Status) return this;
        long generation = e.Room ? RoomStreamGeneration : BattleStreamGeneration;
        long sequence = e.Room ? RoomSequence : BattleSequence;
        if (frame.Generation < generation || frame.Generation == generation && frame.Sequence <= sequence) return this;
        bool changed = frame.Generation != generation;
        bool gap = frame.Sequence != (changed ? 1 : sequence + 1);
        var next = changed || gap ? Invalidate(e.Room) : this;
        next = e.Room
            ? next with { RoomStreamGeneration = frame.Generation, RoomSequence = frame.Sequence }
            : next with { BattleStreamGeneration = frame.Generation, BattleSequence = frame.Sequence };
        if (gap || e.Kind is EventKind.RoomLost or EventKind.BattleLost)
        {
            if (!e.Room && changed && generation != 0)
                next = next with { MatchGeneration = MatchGeneration + 1 };
            return next.Invalidate(e.Room);
        }
        long at = frame.Timestamp;
        next = next with { Events = Events + 1 };
        if (!e.Bans.IsDefault)
            next = next with
            {
                Bans = FieldGroup<ImmutableArray<string>>.Complete([.. e.Bans.Select(i => CaptureContract.Bonds[i])], at),
                BanMode = e.Mode == byte.MaxValue && !MatchBans && Bans.Freshness == DataFreshness.Complete &&
                    (e.Kind == EventKind.Opening || e.Room && !changed) ? BanMode : e.Mode,
                MatchBans = !e.Room
            };
        if (e.Room) return next;

        if (e.Kind == EventKind.Opening || MatchGeneration == 0 || changed && generation != 0)
            next = next with { MatchGeneration = MatchGeneration + 1, Round = default, Economy = default,
                Roster = default, EnemyPool = default, Preview = null, TeammatePresets = default,
                Equips = default, Hp = null, HpCost = null, Escaped = [],
                Waves = e.Waves.IsDefault ? [] : e.Waves, Bonds = [], Effects = [], KnownRounds = KnownRounds.Clear(),
                // The helper omits the optional DIY tail for an empty opening pool.
                Diy = e.Kind == EventKind.Opening && e.View == ViewOwnership.Own && e.Diy.IsDefault ? [] : e.Diy,
                Mode = PassiveEnemyCatalog.Mode(e) ?? (next.BanMode != byte.MaxValue && next.Bans.Freshness == DataFreshness.Complete
                    ? CaptureContract.Modes[next.BanMode].Name : null),
                MapId = PassiveEnemyCatalog.MapId(e), OpeningEnemies = PassiveEnemyCatalog.Opening(e) };
        next = next with { ViewOwnership = e.View, OwnSeat = e.Seat == 0 ? null : e.Seat };
        if (e.Round is { } round)
        {
            if (next.Round.Value?.Round != round.Round)
                next = next with { Preview = null, Economy = next.Economy.Stale(), Roster = next.Roster.Stale(),
                    Equips = default, Hp = null, HpCost = null, Escaped = [], EnemyPool = next.EnemyPool.Stale() };
            if (round.Phase == null && next.Round.Freshness == DataFreshness.Complete && next.Round.Value?.Round == round.Round)
                round = next.Round.Value;
            next = next with { Round = FieldGroup<RoundState>.Complete(round, at) };
        }
        if (e.Round?.Phase is 7 or 8) next = next with { Diy = default, Mode = null, MapId = null, OpeningEnemies = null, Waves = [], KnownRounds = KnownRounds.Clear() };
        if (e.View == ViewOwnership.Own)
            next = next with { Hp = e.Hp ?? next.Hp, HpCost = e.HpCost ?? next.HpCost,
                Escaped = e.Escaped.IsDefaultOrEmpty ? next.Escaped : e.Escaped };
        if (e.View != ViewOwnership.Own || e.Round?.Phase is 7 or 8)
            return next with { Preview = null, Bonds = [], Effects = [], TeammatePresets = default, Equips = default,
                Hp = e.View == ViewOwnership.Own ? next.Hp : null, HpCost = e.View == ViewOwnership.Own ? next.HpCost : null,
                Escaped = e.View == ViewOwnership.Own ? next.Escaped : [],
                Economy = next.Economy.Stale(), Roster = next.Roster.Stale(), EnemyPool = next.EnemyPool.Stale() };
        if (e.Kind is EventKind.Opening or EventKind.Scene)
            next = next with { TeammatePresets = e.TeammatePresets };
        // Combat scenes stop advertising the wave once it starts.
        bool keepPreview = e.Kind == EventKind.Scene && e.Preview.IsDefaultOrEmpty && !e.UnknownEnemy &&
            e.Round is { Phase: not (null or 3 or 102) } stage && next.Preview?.Round == stage.Round;
        if (!keepPreview && e.Kind is (EventKind.Opening or EventKind.Scene))
            next = next with { Preview = PassiveEnemyCatalog.Preview(e, next.Preview,
                routes?.PossibleEnemies(next.Mode, e.Round!.Round)) };
        if (next.Preview is { } exact && !ReferenceEquals(next.KnownRounds.GetValueOrDefault(exact.Round), exact))
            next = next with { KnownRounds = next.KnownRounds.SetItem(exact.Round, exact) };
        if (!e.MatchBonds.IsDefault)
        {
            var bonds = e.Kind == EventKind.Movement
                ? e.MatchBonds.Concat(next.Bonds).DistinctBy(b => b.Id) : e.MatchBonds.AsEnumerable();
            next = next with { Bonds = [.. bonds.OrderBy(b => b.Id)] };
        }
        if (!e.Effects.IsDefault) next = next with { Effects = e.Effects };
        if (e.Economy != null) next = next with { Economy = FieldGroup<EconomyState>.Complete(e.Economy, at) };
        if (!e.Pieces.IsDefault) next = next with { Roster = FieldGroup<ImmutableArray<Piece>>.Complete(e.Pieces, at), Equips = e.Equips };
        else if (e.Economy != null || e.Kind == EventKind.Movement) next = next with { Roster = next.Roster.Stale(), Equips = default };
        if (e.Pools != null) next = next with { EnemyPool = FieldGroup<Pools>.Complete(e.Pools, at) };
        return next;
    }
}
