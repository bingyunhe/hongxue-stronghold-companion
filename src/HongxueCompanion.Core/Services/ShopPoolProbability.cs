using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record ShopPool(int Remaining, int Initial, int Slots, IReadOnlyDictionary<string, ShopPoolOdds> Odds);

internal static class ShopPoolProbability
{
    private static readonly int[] Copies = [0, 12, 14, 18, 16, 8, 5];

    internal static ShopPool Calculate(bool multiplayer, int level, IEnumerable<Operator> presets,
        IEnumerable<CustomRosterEntry> carried, IReadOnlyDictionary<string, int> own,
        IReadOnlyDictionary<string, int>? teammates, int observedSlots)
    {
        int slots = Math.Max(observedSlots, level switch { 1 => 3, 6 => 5, _ => 4 });
        int remaining = 0, initial = 0;
        var cards = new List<(string Name, int Tier, int Total, int Own, int Team, bool Custom)>();
        foreach (var op in presets) Add(op.Name, op.Tier, false);
        foreach (var op in carried)
            if (op.Tier is 5 or 6) Add(op.Name, op.Tier.Value, true);

        var odds = new Dictionary<string, ShopPoolOdds>(cards.Count, StringComparer.Ordinal);
        foreach (var card in cards)
            odds.Add(card.Name, new(card.Tier, card.Total, card.Own, card.Team, card.Custom, card.Tier <= level,
                remaining, slots, multiplayer, teammates != null));
        return new(remaining, initial, slots, odds);

        void Add(string name, int tier, bool custom)
        {
            int total = (name == "缪尔赛思" ? 4 : Copies[tier]) * (multiplayer ? 2 : 1);
            int held = own.GetValueOrDefault(name);
            int team = multiplayer && !custom ? teammates?.GetValueOrDefault(name) ?? 0 : 0;
            cards.Add((name, tier, total, held, team, custom));
            if (tier > level) return;
            initial += total;
            // A stale estimate for one operator must not consume another operator's cards.
            remaining += Math.Max(0, total - held - team);
        }
    }
}
