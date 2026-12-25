using System.Collections.Immutable;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services.PassiveCapture;

// This projection never feeds network values back into either visual tracker.
internal readonly record struct DualSourceFusion(ViewOwnership View, RoundState? Round, EconomyState? Economy,
    ImmutableArray<Piece> Roster = default, ImmutableArray<DiySlot> Diy = default, long MatchGeneration = 0,
    string? Mode = null, EnemyResult? OpeningEnemies = null, RoundEnemyInfo? Preview = null, string? MapId = null,
    ImmutableArray<PresetCount> TeammatePresets = default, ImmutableArray<StoredEquipment> Equips = default)
{
    internal bool EconomyStale { get; init; }
    internal bool RosterStale { get; init; }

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
            round != null && snapshot.Preview?.Round == round.Round ? snapshot.Preview : null, snapshot.MapId,
            snapshot.TeammatePresets, snapshot.Roster.Freshness == DataFreshness.Complete ? snapshot.Equips : default)
        {
            EconomyStale = snapshot.Economy.Freshness == DataFreshness.Stale,
            RosterStale = snapshot.Roster.Freshness == DataFreshness.Stale
        };
    }

    internal int? Level => Economy?.Level is >= 1 and <= TerminalLevelTracker.MaxLevel ? Economy.Level : null;

    internal int? RegulationLevel => Mode is { } mode && mode.StartsWith("规程等级", StringComparison.Ordinal)
        && int.TryParse(mode.AsSpan(4), System.Globalization.NumberStyles.None, null, out var value)
        && value is >= 1 and <= 20 ? value : null;
    internal int? MergeRegulation(int? visual) => Mode == null ? visual : RegulationLevel;
    internal bool Ended => Round?.Phase is 7 or 8;
    internal bool HasOpening => !Diy.IsDefault || OpeningEnemies != null;
    internal bool Battle => Round?.Phase is 4 or 6 or 100 or 101 or 104;
    internal int OperatorSlots => Economy is { Slots.IsDefault: false }
        ? Economy.Slots.Where(s => s.ChessId < CaptureContract.FirstEquipment).DistinctBy(s => s.Slot).Count() : 0;

    internal Dictionary<string, int> HeldCopies(DeployPoolState? fallback)
    {
        Dictionary<string, int> held = [];
        if (Roster.IsDefault)
        {
            // Manual/visual ownership records one elite flag per name, not per instance.
            if (fallback != null)
                foreach (var name in fallback.Owned)
                    held[name] = fallback.CountOf(name) + (fallback.IsElite(name) ? 2 : 0);
            return held;
        }
        foreach (var piece in Roster)
            if (PassiveChessCatalog.Resolve(piece.ChessId, Diy) is { } op)
                held[op.OperatorName] = held.GetValueOrDefault(op.OperatorName) + (op.IsElite ? 3 : 1);
        return held;
    }

    internal Dictionary<string, int>? SharedCopies()
    {
        if (TeammatePresets.IsDefault) return null;
        Dictionary<string, int> held = [];
        foreach (var item in TeammatePresets)
            if (PassiveChessCatalog.Resolve((ushort)(item.PresetIndex * 2)) is { } op)
                held.Add(op.OperatorName, item.Copies);
        return held;
    }

    // The loading scene sends a placeholder cost of zero. A maxed terminal needs no price.
    internal bool HasCompleteEconomy => Economy != null && Round != null &&
        (Round.Phase != 1 || Economy.Level >= TerminalLevelTracker.MaxLevel);
    internal int ShopSize
    {
        get
        {
            if (Round?.Phase is not (3 or 102) || Level == null || Economy is not { Slots.IsDefault: false }) return 0;
            int count = Level switch { 1 => 4, 6 => 6, _ => 5 };
            foreach (var slot in Economy.Slots)
            {
                if (slot.Slot >= 6) return 0;
                count = Math.Max(count, slot.Slot + 1);
            }
            return count;
        }
    }

    // Check the shelf without constructing cards or sorting on every scan tick.
    internal string? ShopFailure(ShopLayout? layout = null)
    {
        if (View != ViewOwnership.Own) return View == ViewOwnership.Spectating ? "spectating" : "disconnected";
        if (Round?.Phase is not (3 or 102)) return Battle ? "battle" : "not-preparation";
        if (Economy is not { Slots.IsDefault: false }) return EconomyStale ? "economy-stale" : "missing-economy";
        if (Level == null) return "invalid-level";
        int seen = 0;
        foreach (var slot in Economy.Slots)
        {
            if (slot.Slot >= 6) return "invalid-slot";
            int bit = 1 << slot.Slot;
            if ((seen & bit) != 0) return "duplicate-slot";
            seen |= bit;
            if (slot.ChessId < CaptureContract.FirstEquipment && PassiveChessCatalog.Resolve(slot.ChessId, Diy) == null)
                return "missing-diy";
        }
        return layout != null && !layout.Fits(ShopSize) ? "layout-mismatch" : null;
    }

    internal List<ShopItem>? ShopItems(ShopLayout layout)
    {
        if (ShopFailure(layout) != null) return null;
        var cards = new List<ShopItem>();
        foreach (var slot in Economy!.Slots.OrderByDescending(s => s.Slot))
        {
            string name;
            if (slot.ChessId >= CaptureContract.FirstEquipment)
            {
                if (!CaptureContract.IsEquipment(slot.ChessId)) continue;
                name = PassiveEquipmentCatalog.Resolve(slot.ChessId).Name;
            }
            else
            {
                name = PassiveChessCatalog.Resolve(slot.ChessId, Diy)!.Value.OperatorName;
            }
            var position = layout.Slot(slot.Slot);
            cards.Add(new ShopOffer
            {
                Id = $"{name}@{cards.Count(c => c.Name == name)}", Name = name, Price = slot.Price,
                Slot = position, Theme = layout.Theme,
                OcrRegion = (position.Left + position.Width * .18, layout.NameTop, position.Width * .64, layout.NameHeight)
            });
        }
        return cards;
    }

    internal CustomRosterReading CustomOpening() => new(CustomRosterPage.Prepared,
        Diy.OrderBy(d => d.Slot).Select(d => new CustomRosterEntry(DiyOperators.Entries[d.Operator].Name,
            d.Slot < 6 ? 5 : 6, Slot: d.Slot % 6)).ToList(), []) { ConfirmedEmpty = Diy.IsEmpty };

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
        int? cost = visual?.UpgradeCost;
        bool maxed = visual?.UpgradeMaxed ?? false;
        if (HasCompleteEconomy)
        {
            maxed = Economy!.Level >= TerminalLevelTracker.MaxLevel;
            cost = maxed ? null : Economy.UpgradeCost;
        }
        return new(Round.Round, Economy?.Money ?? visual?.Money, cost, maxed, Mode ?? visual?.Mode, preparation);
    }

    internal (bool Personal, bool Spectating) Board(bool visualPersonal, bool visualSpectating)
    {
        if (visualSpectating || View == ViewOwnership.Spectating) return (false, true);
        return (View == ViewOwnership.Own || visualPersonal, false);
    }
}
