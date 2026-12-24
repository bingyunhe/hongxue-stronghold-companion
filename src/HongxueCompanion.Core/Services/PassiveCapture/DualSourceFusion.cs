using System.Collections.Immutable;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services.PassiveCapture;

// This projection never feeds network values back into either visual tracker.
internal readonly record struct DualSourceFusion(ViewOwnership View, RoundState? Round, EconomyState? Economy,
    ImmutableArray<Piece> Roster = default, ImmutableArray<DiySlot> Diy = default, long MatchGeneration = 0,
    string? Mode = null, EnemyResult? OpeningEnemies = null, RoundEnemyInfo? Preview = null, string? MapId = null)
{
    internal static DualSourceFusion Read(PassiveMatchSnapshot? snapshot, int run, long capture)
    {
        if (snapshot == null || snapshot.RunRevision != run || snapshot.CaptureRevision != capture)
            return default;
        if (snapshot.ViewOwnership != ViewOwnership.Own)
            return new(snapshot.ViewOwnership, null, null);
        var round = snapshot.Round.Freshness == DataFreshness.Complete &&
            snapshot.Round.Value is { Round: >= 1 and <= 15 } stage ? stage : null;
        return new(ViewOwnership.Own, round,
            round != null && snapshot.Economy.Freshness == DataFreshness.Complete ? snapshot.Economy.Value : null,
            snapshot.Roster.Freshness == DataFreshness.Complete ? snapshot.Roster.Value : default,
            snapshot.Diy, snapshot.MatchGeneration, snapshot.Mode, snapshot.OpeningEnemies,
            round != null && snapshot.Preview?.Round == round.Round ? snapshot.Preview : null, snapshot.MapId);
    }

    internal int? Level => Economy?.Level is >= 1 and <= TerminalLevelTracker.MaxLevel ? Economy.Level : null;

    internal ShopEconomy? Merge(ShopEconomy? visual)
    {
        if (Round == null) return Mode != null && visual != null ? visual with { Mode = Mode } : visual;
        // 306/354 can arrive before the first phase-bearing scene.
        bool preparation = Round.Phase switch
        {
            3 or 102 => true,
            1 or 2 or 4 or 5 or 6 or 7 or 8 or 9 or 100 or 101 or 103 or 104 => false,
            _ => visual?.IsPreparation ?? false
        };
        return new(Round.Round, Economy?.Money ?? visual?.Money, visual?.UpgradeCost,
            visual?.UpgradeMaxed ?? false, Mode ?? visual?.Mode, preparation);
    }

    internal (bool Personal, bool Spectating) Board(bool visualPersonal, bool visualSpectating)
    {
        if (visualSpectating || View == ViewOwnership.Spectating) return (false, true);
        return (View == ViewOwnership.Own || visualPersonal, false);
    }
}
