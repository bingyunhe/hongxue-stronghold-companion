using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.GameState;

public static class GameStateUpdater
{
    public static void UpdateShopTracking(List<ShopItem> shopItems, List<TrackingEntry> tracked, ShopMarkerSettings? markers = null)
    {
        markers ??= ShopMarkerSettings.Defaults;
        // ShopTrackingEntries already projects the selected stages (including the all-stage view).
        var active = tracked.Where(t => (!t.IsAcquired || t.AlwaysTrack) && t.IsStageActive && !t.IsExpired).ToLookup(t => t.Name);
        foreach (var item in shopItems)
        {
            var entries = active[item.Name];
            item.IsTracked = active.Contains(item.Name);
            item.IsTransition = item.IsTracked && !entries.Any(e => e.Role == TrackingRole.Final);
            item.Marker = item.IsTracked ? markers.Resolve(entries, item.IsTransition) : default;
        }

        AppLogger.Info("ShopScan",
            $"UpdateShopTracking: trackedNames=[{string.Join(", ", active.Select(g => g.Key))}] " +
            $"shopItems=[{string.Join(", ", shopItems.Select(i => $"{i.Name}→tracked={i.IsTracked}{(i.IsTransition ? "(过渡)" : "")}"))}]");
    }

    public static Dictionary<string, int> ComputeCovenantCounts(
        List<(string Name, int Count)> ownedOperators,
        IReadOnlyList<Operator> operatorDatabase)
    {
        var counts = new Dictionary<string, int>();
        var dbLookup = operatorDatabase
            .GroupBy(o => o.Name)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var (name, count) in ownedOperators)
        {
            if (!dbLookup.TryGetValue(name, out var op))
                continue;

            foreach (var coreCov in op.CoreCovenants)
            {
                counts.TryGetValue(coreCov, out var existing);
                counts[coreCov] = existing + count;
            }

            foreach (var covenant in op.AdditionalCovenants)
            {
                counts.TryGetValue(covenant, out var existing);
                counts[covenant] = existing + count;
            }
        }

        return counts;
    }
}
