using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public interface IPlacementPlanService
{
    PlacementPlan Plan(PlacementPlanRequest request, CancellationToken cancellation);
    PlacementPlan Evaluate(GarrisonMap map, IReadOnlyList<PlacementCandidate> pool,
        IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)> placement, PlacementOptions options);
    IReadOnlyList<PlacementAlternative> Alternatives(GarrisonMap map, IReadOnlyList<PlacementCandidate> pool,
        IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)> placement, string name, PlacementOptions options,
        int count = 2);
    bool IsMelee(string name);
}

public sealed record PlacementPlanRequest(GarrisonMap Map, IReadOnlyList<PlacementCandidate> Pool, PlacementOptions Options)
{
    public static List<PlacementCandidate> Candidates(DeployPoolState state, IReadOnlyDictionary<string, Operator> operators,
        LiveRoster roster, string? map, int? round)
    {
        var pool = new List<PlacementCandidate>();
        foreach (var name in state.Owned.Distinct().Where(operators.ContainsKey))
        {
            int count = state.CountOf(name);
            var units = count > 1 && CurrentFrame(roster, map, round) is { Passive: true } frame
                ? OrderedUnits(roster, frame).Where(unit => unit.Name == name && unit.Passive).ToArray() : [];
            // Ownership stores only one elite flag per name. A complete mixed roster identifies each copy.
            bool mixed = units.Length == count && units.Any(u => u.IsElite) && units.Any(u => !u.IsElite);
            for (int i = 0; i < count; i++)
                pool.Add(new(name, mixed ? units[i].IsElite : state.IsElite(name), i));
        }
        return pool;
    }

    private static FieldObservation? CurrentFrame(LiveRoster roster, string? map, int? round) =>
        map != null && roster.Map == map && (!round.HasValue || roster.Round == round) &&
        roster.Observations.LastOrDefault() is { PersonalBoard: true, Spectating: false } frame &&
        frame.Map == map && frame.Round == roster.Round ? frame : null;

    private static IEnumerable<LiveUnit> OrderedUnits(LiveRoster roster, FieldObservation frame) =>
        roster.Units.Where(u => u.Name != null && !u.NeedsReview && !frame.UncertainSlots.Contains(u.Mark.Slot))
            .OrderBy(u => u.Mark.Slot.Bench).ThenBy(u => u.Mark.Slot.Row).ThenBy(u => u.Mark.Slot.Col);

    public static PlacementPlanRequest Create(GarrisonMap map, IReadOnlyList<PlacementCandidate> candidates,
        DeployPoolState state, IReadOnlyDictionary<string, PlacementPin> pins, TrackedLineup? lineup,
        IEnumerable<TrackingEntry> tracked, LiveRoster roster, bool minimizeMoves, int? round, int wave,
        string? boss, GarrisonRoundRouteMatch? routes)
    {
        var pool = candidates.ToArray();
        var keys = pool.Select(c => c.Key).ToHashSet();
        var live = ReadLive(map, roster, round, keys);
        var preferred = lineup != null && state.MapLineupId == lineup.Id
            ? tracked.SelectMany(e => e.Origins.Where(o => o.LineupId == lineup.Id && o.StageId == lineup.SelectedStageId)
                .Select((_, copy) => PlacementKeys.Of(e.Name, copy))).ToHashSet() : null;
        return new(map, pool, new()
        {
            FieldCount = state.FieldCount, Mode = state.Mode, Live = live,
            MinimizeMoves = minimizeMoves && live.Count > 0,
            Pins = pins.Where(p => keys.Contains(p.Key)).ToDictionary(),
            PreferredMembers = preferred,
            WaveRound = wave, BossName = boss, RoundRoutes = routes
        });
    }

    public static Dictionary<string, LivePlacement> ReadLive(GarrisonMap map, LiveRoster roster, int? round,
        HashSet<string> keys)
    {
        Dictionary<string, LivePlacement> live = [];
        if (CurrentFrame(roster, map.Id, round) is not { } frame) return live;
        var copies = new Dictionary<string, int>();
        foreach (var unit in OrderedUnits(roster, frame))
        {
            var slot = unit.Mark.Slot;
            if (slot.Bench) continue;
            string name = unit.Name!;
            var cell = new BoardCell(slot.Col, slot.Row);
            if (!GarrisonMap.CanDeploy(map.At(cell), false)) continue;
            int copy = copies.GetValueOrDefault(name);
            copies[name] = copy + 1;
            string key = PlacementKeys.Of(name, copy);
            if (keys.Contains(key)) live[key] = new(cell, unit.Facing, unit.Passive ? unit.Equipment.Count > 0 : null);
        }
        return live;
    }
}
