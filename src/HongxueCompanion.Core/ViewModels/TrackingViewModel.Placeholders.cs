using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.ViewModels;

public partial class TrackingViewModel
{
    // A route can use the same covenant with different pools and counts at different stages.
    private static IEnumerable<(string Name, TrackingOrigin Origin)> ExpandTargets(
        IEnumerable<(string Name, TrackingOrigin Origin)> targets, IReadOnlyList<CovenantPlaceholder>? slots)
    {
        if (slots == null || slots.Count == 0) return targets;
        var members = targets.ToDictionary(t => t.Name, t => t.Origin);
        var expanded = new List<(string, TrackingOrigin)>();
        foreach (var group in slots.Where(s => !s.IsSelected).GroupBy(s => s.RequiredCovenant))
        {
            var defaults = group.Select(s => s.Representative).ToHashSet();
            var source = members[group.First().Representative];
            var metadata = new TrackingPlaceholder(Guid.NewGuid().ToString("N"), group.First().Label, defaults.Count, false);
            foreach (var name in group.SelectMany(s => s.Candidates).Distinct())
                expanded.Add((name, source with { Placeholder = metadata with { IsRepresentative = defaults.Contains(name) } }));
            foreach (var name in defaults) members.Remove(name);
        }
        return members.Select(p => (p.Key, p.Value)).Concat(expanded);
    }

    private readonly Dictionary<string, int> _ownedByGroup = [];

    private void CountOwnedPlaceholders()
    {
        _ownedByGroup.Clear();
        if (_deployPool == null) return;
        // Each name has one tracking entry and each group emits each candidate exactly once.
        foreach (var entry in TrackedOperators)
        {
            if (!_deployPool.IsOwned(entry.Name)) continue;
            foreach (var origin in entry.Origins)
                if (origin.Placeholder is { } group)
                    _ownedByGroup[group.GroupKey] = _ownedByGroup.GetValueOrDefault(group.GroupKey) + 1;
        }
    }

    private bool IsActiveOrigin(TrackingOrigin origin) => origin.StageId.Length == 0
        || _trackedLineups.Any(l => l.Id == origin.LineupId && l.SelectedStageId == origin.StageId);

    private void SetPlaceholderProgress(TrackingEntry entry, bool allStages)
    {
        var labels = new List<string>();
        bool satisfied = true, alternative = true;
        foreach (var origin in entry.Origins)
        {
            if (!allStages && !IsActiveOrigin(origin)) continue;
            if (origin.ExpiresAt > 0 && TerminalLevel >= origin.ExpiresAt) continue;
            if (origin.Placeholder is not { } group)
            {
                // A fixed target in any active source takes precedence over all optional memberships.
                satisfied = alternative = false;
                continue;
            }
            var owned = _ownedByGroup.GetValueOrDefault(group.GroupKey);
            labels.Add($"{group.Label} {Math.Min(owned, group.RequiredCount)}/{group.RequiredCount}");
            satisfied &= owned >= group.RequiredCount;
            alternative &= !group.IsRepresentative;
        }
        entry.PlaceholderProgress = string.Join(" · ", labels.Distinct());
        entry.PlaceholderSatisfied = labels.Count > 0 && satisfied;
        entry.IsPlaceholderAlternative = labels.Count > 0 && alternative;
    }
}
