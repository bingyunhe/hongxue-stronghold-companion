using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record FieldOwnership(FieldObservation Frame, IReadOnlyList<LiveUnit> Units,
    long? ConfirmedTrack = null, string? PreviousName = null, string? Sold = null)
{
    public long Sequence { get; init; }
    public IReadOnlySet<string>? Excluded { get; init; }
    public bool ClearedSlot { get; init; }
    public bool SyncReviewedNames { get; init; }
}

/// <summary>Shop/manual evidence and simultaneous board copies describe the same holdings.</summary>
public sealed class DeployOwnership(DeployPoolState pool)
{
    private Guid _game;
    private int _boardRevision;
    private readonly Dictionary<(bool Personal, long Track), (string Name, bool Reviewed)> _fieldTracks = [];

    public void Clear(DateTimeOffset at)
    {
        pool.OwnershipClearedAt = at;
        pool.Owned.Clear();
        pool.Counts.Clear();
        pool.Elite.Clear();
        pool.Extra.Clear();
        pool.FieldCopies.Clear();
        pool.ManualLimits.Clear();
        _fieldTracks.Clear();
    }

    public void SetManualCount(string name, int count, int? round = null, Guid game = default)
    {
        var before = pool.CountOf(name);
        pool.SetCount(name, count);
        pool.FieldCopies.Remove(name);
        foreach (var track in _fieldTracks.Where(p => p.Value.Name == name).Select(p => p.Key).ToArray()) _fieldTracks.Remove(track);
        if (count < before) pool.ManualLimits[name] = new(pool.CountOf(name), DateTimeOffset.UtcNow);
        else if (count > before) pool.ManualLimits.Remove(name);
        Log(name, before, round, "手动设置", game);
    }

    public bool Purchase(string name, DateTimeOffset lastOffer, int? round, Guid game = default)
    {
        if (lastOffer <= pool.OwnershipClearedAt) return false;
        int before = pool.CountOf(name);
        if (pool.ManualLimits.TryGetValue(name, out var limit) && lastOffer <= limit.ChangedAt)
        {
            Log(name, before, round, "旧商店记录，保留手动数量", game);
            return false;
        }
        bool changed = pool.ManualLimits.Remove(name);
        // A purchase proves possession. Copies may have merged; only simultaneous units prove an extra deployed copy.
        if (before == 0) { pool.SetCount(name, 1); changed = true; }
        else if (pool.FieldCopies.GetValueOrDefault(name) == before)
        {
            SetFieldCopies(name, before - 1);
            changed = true;
        }
        Log(name, before, round, before == 0 ? "商店确认" : "商店确认，已有持有记录", game);
        return changed;
    }

    private static Dictionary<string, int> FieldCounts(IReadOnlyList<LiveUnit> units) =>
        units.Where(u => u.Name != null).GroupBy(u => u.Name!).ToDictionary(g => g.Key, g => Math.Min(9, g.Count()));

    public bool HasFieldDifference(IReadOnlyList<LiveUnit> units)
    {
        var counts = FieldCounts(units);
        return counts.Count != pool.Owned.Count || counts.Any(p => pool.CountOf(p.Key) != p.Value);
    }

    public (int Added, int Removed, int Pending)? ReconcileFromField(FieldOwnership evidence)
    {
        if (!evidence.Frame.PersonalBoard || evidence.Units.Count == 0) return null;
        var counts = FieldCounts(evidence.Units);
        int pending = evidence.Units.Count(u => u.Name == null);
        int added = 0, removed = 0;
        foreach (var name in counts.Keys.Union(pool.Owned).ToArray())
        {
            int before = pool.CountOf(name), after = counts.GetValueOrDefault(name);
            if (after == before || (pending > 0 && after < before)) continue;
            SetManualCount(name, after, evidence.Frame.Round, evidence.Frame.Game);
            if (after == 0) pool.Extra.Remove(name);
            added += Math.Max(0, after - before);
            removed += Math.Max(0, before - after);
        }
        return (added, removed, pending);
    }

    public bool Observe(FieldOwnership evidence)
    {
        var frame = evidence.Frame;
        if (!frame.PersonalBoard || frame.Frame.Time <= pool.OwnershipClearedAt) return false;
        if (_game != frame.Game || _boardRevision != frame.BoardRevision)
        {
            _fieldTracks.Clear();
            _game = frame.Game;
            _boardRevision = frame.BoardRevision;
        }
        if (evidence.Sold is string sold)
        {
            var before = pool.CountOf(sold);
            if (before == 0) return false;
            pool.SetCount(sold, before - 1);
            var provisional = pool.FieldCopies.GetValueOrDefault(sold);
            bool credited = evidence.ConfirmedTrack is long soldTrack && _fieldTracks.Remove((frame.PersonalRoster, soldTrack));
            SetFieldCopies(sold, Math.Min(before - 1, Math.Max(0, provisional - (credited ? 1 : 0))));
            pool.ManualLimits[sold] = new(before - 1, DateTimeOffset.UtcNow);
            Log(sold, before, frame.Round, "实况确认出售", frame.Game);
            return true;
        }
        bool changed = false;
        var units = evidence.Units.Where(u => u.Name != null && !u.NeedsReview &&
            (u.Final || evidence.Excluded?.Contains(u.Name) != true) &&
            (u.Final || u.MemberId.HasValue || u.Name == u.Mark.StandaloneName || u.FromPair || u.FromPurchaseList || u.Name == u.Purchase)).ToList();
        var confirmed = evidence.ConfirmedTrack is long track ? units.FirstOrDefault(u => u.Id == track) : null;
        if ((confirmed != null || evidence.ClearedSlot) && evidence.ConfirmedTrack is long correctedId &&
            _fieldTracks.TryGetValue((frame.PersonalRoster, correctedId), out var prior) && prior.Name != confirmed?.Name &&
            (evidence.PreviousName == null || evidence.PreviousName == prior.Name))
        {
            string old = prior.Name;
            _fieldTracks.Remove((frame.PersonalRoster, correctedId));
            int before = pool.CountOf(old), provisional = pool.FieldCopies.GetValueOrDefault(old);
            if (provisional > 0 && units.Count(u => u.Name == old) < before)
            {
                pool.SetCount(old, before - 1);
                SetFieldCopies(old, provisional - 1);
                if (!evidence.ClearedSlot) pool.ManualLimits[old] = new(before - 1, DateTimeOffset.UtcNow);
                Log(old, before, frame.Round, evidence.ClearedSlot ? "实况纠正为空格" : $"{confirmed!.Mark.Slot} 纠正为{confirmed.Name}", frame.Game);
                changed = true;
            }
        }
        foreach (var unit in units.Where(u => u.Final && pool.FieldCopies.GetValueOrDefault(u.Name!) > 0))
            _fieldTracks[(frame.PersonalRoster, unit.Id)] = (unit.Name!, true);
        if (evidence.Excluded is { Count: > 0 } excluded)
        {
            foreach (var group in _fieldTracks.Where(p => !p.Value.Reviewed && excluded.Contains(p.Value.Name))
                .GroupBy(p => p.Value.Name).ToArray())
            {
                string name = group.Key;
                int before = pool.CountOf(name), provisional = pool.FieldCopies.GetValueOrDefault(name);
                int reviewed = Math.Max(units.Count(u => u.Final && u.Name == name),
                    _fieldTracks.Where(p => p.Value.Reviewed && p.Value.Name == name)
                        .GroupBy(p => p.Key.Personal).Select(g => g.Count()).DefaultIfEmpty().Max());
                int retract = Math.Min(group.Count(), Math.Min(provisional, before - reviewed));
                foreach (var item in group) _fieldTracks.Remove(item.Key);
                if (retract <= 0) continue;
                pool.SetCount(name, before - retract);
                SetFieldCopies(name, provisional - retract);
                Log(name, before, frame.Round, "本局名单排除外观推断", frame.Game);
                changed = true;
            }
        }
        foreach (var group in units.GroupBy(u => u.Name!))
        {
            string name = group.Key;
            int before = pool.CountOf(name);
            int seen = Math.Min(9, group.Count());
            if (pool.ManualLimits.TryGetValue(name, out var limit))
            {
                if (evidence.SyncReviewedNames && frame.Frame.Time >= limit.ChangedAt && group.Any(u => u.Manual) && seen > limit.Count)
                {
                    seen = Math.Min(seen, limit.Count + group.Count(u => u.Manual));
                    pool.ManualLimits[name] = new(seen, DateTimeOffset.UtcNow);
                    changed = true;
                }
                else if (confirmed?.Name == name && seen > limit.Count)
                {
                    seen = Math.Min(seen, limit.Count + 1);
                    pool.ManualLimits[name] = new(seen, DateTimeOffset.UtcNow);
                    changed = true;
                }
                else seen = Math.Min(seen, limit.Count);
            }
            if (seen <= before)
            {
                if (confirmed?.Name == name) Log(name, before, frame.Round, $"{confirmed.Mark.Slot} · {confirmed.IdentitySource}", frame.Game);
                continue;
            }
            // Every unit in the simultaneous observation contributed to its lower bound.
            // Either of two visually identical copies may be the one the player later corrects.
            foreach (var unit in group)
            {
                var key = (frame.PersonalRoster, unit.Id);
                _fieldTracks[key] = (name, unit.Final || _fieldTracks.GetValueOrDefault(key) == (name, true));
            }
            pool.SetCount(name, seen);
            SetFieldCopies(name, pool.FieldCopies.GetValueOrDefault(name) + seen - before);
            Log(name, before, frame.Round, $"实况 {string.Join('、', group.Select(u => u.Mark.Slot))} · {group.First().IdentitySource}", frame.Game);
            changed = true;
        }
        return changed;
    }

    private void SetFieldCopies(string name, int value)
    {
        if (value == 0) pool.FieldCopies.Remove(name);
        else pool.FieldCopies[name] = value;
    }

    private void Log(string name, int before, int? round, string source, Guid game) =>
        AppLogger.Info("DeployOwnership", $"对局 {game:N} · 回合 {round?.ToString() ?? "?"} · {name} {before} → {pool.CountOf(name)} · {source}");
}
