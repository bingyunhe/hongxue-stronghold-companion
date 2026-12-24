using System.Collections.Immutable;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services.PassiveCapture;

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
    public FieldGroup<Pools> EnemyPool { get; init; }
    internal ImmutableArray<DiySlot> Diy { get; init; }
    internal string? Mode { get; init; }
    internal string? MapId { get; init; }
    internal byte BanMode { get; init; } = byte.MaxValue;
    internal IReadOnlySet<string> MissingCovenants => PassiveBanSync.MissingForMode(BanMode);
    internal EnemyResult? OpeningEnemies { get; init; }
    internal RoundEnemyInfo? Preview { get; init; }
    internal bool MatchBans { get; init; }

    internal PassiveMatchSnapshot Invalidate(bool room)
    {
        if (room) return MatchBans ? this : this with { Bans = Bans.Stale() };
        return this with
        {
            Round = Round.Stale(), Economy = Economy.Stale(), Roster = Roster.Stale(), Diy = default,
            EnemyPool = EnemyPool.Stale(), ViewOwnership = ViewOwnership.Unknown, OwnSeat = null,
            Mode = null, MapId = null, OpeningEnemies = null, Preview = null,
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
                Roster = default, EnemyPool = default, Diy = e.Diy, Preview = null,
                Mode = PassiveEnemyCatalog.Mode(e) ?? (next.BanMode != byte.MaxValue && next.Bans.Freshness == DataFreshness.Complete
                    ? CaptureContract.Modes[next.BanMode].Name : null),
                MapId = PassiveEnemyCatalog.MapId(e), OpeningEnemies = PassiveEnemyCatalog.Opening(e) };
        next = next with { ViewOwnership = e.View, OwnSeat = e.Seat == 0 ? null : e.Seat };
        if (e.Round is { } round)
        {
            if (next.Round.Value?.Round != round.Round)
                next = next with { Preview = null, Economy = next.Economy.Stale(), Roster = next.Roster.Stale(), EnemyPool = next.EnemyPool.Stale() };
            if (round.Phase == null && next.Round.Freshness == DataFreshness.Complete && next.Round.Value?.Round == round.Round)
                round = next.Round.Value;
            next = next with { Round = FieldGroup<RoundState>.Complete(round, at) };
        }
        if (e.Round?.Phase is 7 or 8) next = next with { Diy = default, Mode = null, MapId = null, OpeningEnemies = null };
        if (e.View != ViewOwnership.Own || e.Round?.Phase is 7 or 8)
            return next with { Preview = null, Economy = next.Economy.Stale(), Roster = next.Roster.Stale(), EnemyPool = next.EnemyPool.Stale() };
        // Combat scenes stop advertising the wave once it starts.
        bool keepPreview = e.Kind == EventKind.Scene && e.Preview.IsDefaultOrEmpty && !e.UnknownEnemy &&
            e.Round is { Phase: not (null or 3 or 102) } stage && next.Preview?.Round == stage.Round;
        if (!keepPreview && e.Kind is (EventKind.Opening or EventKind.Scene))
            next = next with { Preview = PassiveEnemyCatalog.Preview(e, next.Preview,
                routes?.PossibleEnemies(next.Mode, e.Round!.Round)) };
        if (e.Economy != null) next = next with { Economy = FieldGroup<EconomyState>.Complete(e.Economy, at) };
        if (!e.Pieces.IsDefault) next = next with { Roster = FieldGroup<ImmutableArray<Piece>>.Complete(e.Pieces, at) };
        else if (e.Economy != null || e.Kind == EventKind.Movement) next = next with { Roster = next.Roster.Stale() };
        if (e.Pools != null) next = next with { EnemyPool = FieldGroup<Pools>.Complete(e.Pools, at) };
        return next;
    }
}
