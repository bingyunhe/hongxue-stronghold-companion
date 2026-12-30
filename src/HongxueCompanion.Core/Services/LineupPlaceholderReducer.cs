using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

/// <summary>Projects the already solved team onto interchangeable slots. Never changes the search or its score.</summary>
internal static class LineupPlaceholderReducer
{
    internal static PlannedLineup Reduce(PlannedLineup lineup, IReadOnlyList<Operator> pool, IReadOnlyList<CovenantInfo> covenants)
        => lineup with
        {
            Placeholders = Reduce(lineup.Operators, lineup.Counts, lineup.Goals, pool, covenants,
                lineup.HasPith, null, [])
        };

    internal static IReadOnlyList<CovenantPlaceholder> Reduce(IReadOnlyList<PlannedOperator> members,
        IReadOnlyDictionary<string, int> counts, IEnumerable<PlannerGoal> goals, IReadOnlyList<Operator> pool,
        IEnumerable<CovenantInfo> covenants, bool pith, RouteStageDefinition? stage, IReadOnlyList<Operator> reserved)
    {
        var minimum = new Dictionary<string, int>();
        var cores = new HashSet<string>();
        foreach (var goal in goals)
        {
            minimum[goal.Name] = Math.Max(minimum.GetValueOrDefault(goal.Name), Math.Min(goal.Count, counts.GetValueOrDefault(goal.Name)));
            if (goal.IsCore) cores.Add(goal.Name);
        }
        foreach (var c in covenants)
        {
            var count = counts.GetValueOrDefault(c.Name);
            if (count < (c.ActivateCount ?? (c.BondType == "SEASON" ? 3 : 2))) continue;
            var threshold = LineupPlanner.CreateGoal(c, 2).Count;
            if (count < threshold) threshold = LineupPlanner.CreateGoal(c, 1).Count;
            minimum[c.Name] = Math.Max(minimum.GetValueOrDefault(c.Name), threshold);
            if (c.BondType == "SEASON") cores.Add(c.Name);
        }

        var names = members.Select(o => o.Name).ToArray();
        var team = pool.Where(o => names.Contains(o.Name)).DistinctBy(o => o.Name).ToDictionary(o => o.Name);
        if (team.Count != names.Length || team.Values.Count(o => Holds(o, LineupPlanner.SoloCovenant)) > 1) return [];
        var healers = team.Values.Count(o => o.Profile?.IsHealer == true);
        var harmony = members.Count(m => m.IsHarmony) + (pith ? 1 : 0);
        var remaining = new Dictionary<string, int>(counts);
        if (remaining.GetValueOrDefault(LineupPlanner.SoloCovenant) == 1) minimum[LineupPlanner.SoloCovenant] = 1;

        // Spend each surplus only once. After a fold only the promised covenant is guaranteed,
        // even if the default member also happens to cover several other goals.
        var slots = new List<CovenantPlaceholder>();
        foreach (var m in members)
        {
            var op = team[m.Name];
            if (m.IsLocked || m.TransformedCovenant != null || IsPiece(op)
                || op.IsCustom && op.CoreCovenants.Any(c => BossCovenantRanking.CoreCustomOperators(c).Contains(m.Name))
                || op.Profile?.IsHealer == true && healers == 1
                || m.IsHarmony && harmony == 1) continue;

            // A native core plus 调和 can count twice towards that same target.
            if (m.IsHarmony && m.NativeCovenants.Any(cores.Contains)) continue;
            var losses = m.NativeCovenants.ToHashSet();
            if (m.IsHarmony) losses.UnionWith(cores.Where(c => remaining.GetValueOrDefault(c) > 0));
            var needs = losses.Where(c => minimum.GetValueOrDefault(c) > 0 &&
                (remaining.GetValueOrDefault(c) <= minimum[c] ||
                 cores.Contains(c) && m.NativeCovenants.Contains(c) && remaining[c] <= harmony + 1)).ToArray();
            if (needs.Length > 1 || needs.Length == 1 && !m.NativeCovenants.Contains(needs[0])) continue;
            var required = needs.FirstOrDefault();
            if (required == LineupPlanner.HealingCovenant && healers == 0) continue;
            slots.Add(new(m.Name, required, []));
            if (op.Profile?.IsHealer == true) healers--;
            if (m.IsHarmony && required != CovenantCalculator.HarmonyCovenant) harmony--;
            foreach (var c in losses)
                if (c != required && remaining.ContainsKey(c)) remaining[c]--;
        }
        return Refresh(slots, names, pool, stage, reserved);
    }

    private static bool IsPiece(Operator op) => op.RequiredStrategyId.Length > 0 ||
        op.Name is PlannerStrategies.PithName or LineupEquipmentService.MechName or "暴躁铁皮" or "Pith";

    private static bool Holds(Operator op, string name) => op.CoreCovenants.Contains(name) || op.AdditionalCovenants.Contains(name);

    internal static IReadOnlyList<CovenantPlaceholder> Refresh(IReadOnlyList<CovenantPlaceholder> slots, string[] names,
        IReadOnlyList<Operator> pool, RouteStageDefinition? stage = null, IReadOnlyList<Operator>? reserved = null)
    {
        if (slots.Count == 0) return [];
        var available = pool.Where(o => !IsPiece(o) && o.IsAvailableForPlanning &&
            (stage == null || o.Tier <= stage.MaxTier + (stage.TripleSlots > 0 ? 1 : 0)))
            .DistinctBy(o => o.Name).OrderBy(o => o.Tier).ThenBy(o => o.Name, StringComparer.Ordinal).ToArray();
        var team = available.Where(o => names.Contains(o.Name)).ToDictionary(o => o.Name);
        static bool Fits(CovenantPlaceholder slot, Operator op) => slot.RequiredCovenant == null || Holds(op, slot.RequiredCovenant);
        var replacements = new Dictionary<string, Operator[]>();
        foreach (var slot in slots)
        {
            var others = team.Values.Where(o => o.Name != slot.Representative).ToArray();
            var solo = others.Any(o => Holds(o, LineupPlanner.SoloCovenant));
            var triplesFull = stage != null && others.Count(o => o.Tier > stage.MaxTier) >= stage.TripleSlots;
            var custom = others.Concat(reserved ?? []).Where(o => o.IsCustom).DistinctBy(o => o.Name).ToArray();
            bool CanUse(Operator op) =>
                (!solo || !Holds(op, LineupPlanner.SoloCovenant))
                && (!triplesFull || op.Tier <= stage!.MaxTier)
                && (!op.IsCustom || custom.Any(o => o.Name == op.Name) || custom.Count(o => o.Tier == op.Tier) < 2);

            // An unbound group of N distinct defaults needs at least one further legal purchase.
            var extra = available.Where(o => !team.ContainsKey(o.Name) && CanUse(o)).ToArray();
            if (slot.IsSelected || extra.Any(o => Fits(slot, o))) replacements.Add(slot.Representative, extra);
        }
        var result = slots.Where(s => replacements.ContainsKey(s.Representative)).ToArray();
        return result.Select(slot =>
        {
            var current = team[slot.Representative];
            var extra = replacements[slot.Representative];
            var allowed = extra.Where(o => Fits(slot, o)).Select(o => o.Name).ToHashSet();
            allowed.Add(slot.Representative);
            var moves = new Dictionary<string, string>();
            // Taking another unbound default either swaps the two defaults or fills the vacated
            // role with a spare. In both cases only the current member can leave the team.
            foreach (var other in result)
            {
                if (other.IsSelected || other == slot || !Fits(slot, team[other.Representative])) continue;
                var fallback = Fits(other, current) ? current : extra.FirstOrDefault(o => Fits(other, o));
                if (fallback == null) continue;
                moves[other.Representative] = fallback.Name;
                allowed.Add(other.Representative);
            }
            return slot with
            {
                Candidates = available.Where(o => allowed.Contains(o.Name)).Select(o => o.Name).ToArray(),
                Reassignments = moves
            };
        }).ToArray();
    }

    internal static IReadOnlyList<CovenantPlaceholder> Choose(IReadOnlyList<CovenantPlaceholder> slots,
        CovenantPlaceholder slot, string? name)
    {
        var next = name ?? (slot.Candidates.Contains(slot.DefaultName) ? slot.DefaultName : slot.Representative);
        return slots.Select(s => s == slot ? s with { Representative = next, IsSelected = name != null }
            : s.Representative == next ? s with { Representative = slot.Reassignments[next] } : s).ToArray();
    }

    internal static string[] Replace(IEnumerable<string> members, IReadOnlyList<CovenantPlaceholder> before,
        IReadOnlyList<CovenantPlaceholder> after)
    {
        var replacements = before.Zip(after).ToDictionary(p => p.First.Representative, p => p.Second.Representative);
        return members.Select(n => replacements.GetValueOrDefault(n, n)).ToArray();
    }
}
