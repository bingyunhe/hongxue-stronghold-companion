using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record FieldOwnership(FieldObservation Frame, IReadOnlyList<LiveUnit> Units,
    long? ConfirmedTrack = null, string? PreviousName = null, string? Sold = null)
{
    internal bool FirstPassive { get; init; }
    public long Sequence { get; init; }
    public IReadOnlySet<string>? Excluded { get; init; }
    public bool ClearedSlot { get; init; }
    public bool SyncReviewedNames { get; init; }
    public DateTimeOffset? ActionAt { get; init; }
}

/// <summary>Shop/manual evidence and simultaneous board copies describe the same holdings.</summary>
public sealed class DeployOwnership(DeployPoolState pool)
{
    private Guid _game;
    private int _boardRevision;
    private Dictionary<string, (int Count, bool Elite)> _passiveCounts = [];
    private readonly Dictionary<(bool Personal, long Track), (string Name, bool Reviewed)> _fieldTracks = [];
    private readonly HashSet<(Guid Batch, double Slot)> _receipts = [];
    private readonly Dictionary<string, DateTimeOffset> _lastPurchase = [];
    private readonly Dictionary<string, DateTimeOffset> _edited = [];
    private readonly Dictionary<string, List<(int Round, DateTimeOffset At)>> _fieldAdds = [];

    private void EnterGame(Guid game)
    {
        if (game == default || game == _game) return;
        if (_game != default) ResetEvidence();
        _game = game;
    }

    private void ResetEvidence()
    {
        _fieldTracks.Clear();
        _receipts.Clear();
        _passiveCounts.Clear();
        _lastPurchase.Clear();
        _edited.Clear();
        _fieldAdds.Clear();
    }

    private void Protect(string name, DateTimeOffset at)
    {
        _edited[name] = at;
        _fieldAdds.Remove(name);
    }

    private bool IsOld(string name, DateTimeOffset at) => at <= _edited.GetValueOrDefault(name) ||
        pool.ManualLimits.TryGetValue(name, out var limit) && at <= limit.ChangedAt;

    public void Clear(DateTimeOffset at)
    {
        pool.OwnershipClearedAt = at;
        pool.Owned.Clear();
        pool.Counts.Clear();
        pool.Elite.Clear();
        pool.Extra.Clear();
        pool.FieldCopies.Clear();
        pool.ManualLimits.Clear();
        ResetEvidence();
    }

    public void SetManualCount(string name, int count, int? round = null, Guid game = default)
    {
        EnterGame(game);
        SetCount(name, count, round, game, DateTimeOffset.UtcNow);
    }

    private void SetCount(string name, int count, int? round, Guid game, DateTimeOffset at)
    {
        Protect(name, at);
        var before = pool.CountOf(name);
        pool.SetCount(name, count);
        pool.FieldCopies.Remove(name);
        foreach (var track in _fieldTracks.Where(p => p.Value.Name == name).Select(p => p.Key).ToArray()) _fieldTracks.Remove(track);
        if (count < before) pool.ManualLimits[name] = new(pool.CountOf(name), at);
        else if (count > before) pool.ManualLimits.Remove(name);
        Log(name, before, round, "手动设置", game);
    }

    public bool Purchase(string name, DateTimeOffset lastOffer, int? round, Guid game = default, ShopPurchase? card = null)
    {
        EnterGame(game);
        var paid = card?.PaidAt ?? lastOffer;
        if (paid <= pool.OwnershipClearedAt || IsOld(name, paid)) return false;
        if (card is { } receipt && !_receipts.Add((receipt.Batch, receipt.Slot))) return false;
        if (card == null && paid == _lastPurchase.GetValueOrDefault(name)) return false;
        if (pool.ManualLimits.Remove(name, out var limit) && limit.ChangedAt > _edited.GetValueOrDefault(name))
            _edited[name] = limit.ChangedAt;
        if (paid > _lastPurchase.GetValueOrDefault(name)) _lastPurchase[name] = paid;
        int before = pool.CountOf(name);
        // Only a new simultaneous copy first seen after this offer can already
        // represent this payment. Persisted field counts have no timing evidence.
        var offered = card?.OfferedAt ?? lastOffer;
        _fieldAdds.TryGetValue(name, out var adds);
        int index = adds?.FindIndex(a => a.Round == round && a.At > offered) ?? -1;
        if (index >= 0)
        {
            adds!.RemoveAt(index);
            SetFieldCopies(name, pool.FieldCopies[name] - 1);
            Log(name, before, round, "商店确认，阵容已新增", game);
            return true;
        }
        if (before >= 9) return false;
        pool.SetCount(name, before + 1);
        Log(name, before, round, "商店确认", game);
        return true;
    }

    private static Dictionary<string, int> FieldCounts(IReadOnlyList<LiveUnit> units) =>
        units.Where(u => u.Name != null && !u.NeedsReview).GroupBy(u => u.Name!).ToDictionary(g => g.Key, g => Math.Min(9, g.Count()));

    public bool HasFieldDifference(IReadOnlyList<LiveUnit> units)
    {
        var counts = FieldCounts(units);
        return counts.Count != pool.Owned.Count || counts.Any(p => pool.CountOf(p.Key) != p.Value);
    }

    public (int Added, int Removed, int Pending)? ReconcileFromField(FieldOwnership evidence)
    {
        var at = evidence.ActionAt ?? evidence.Frame.Frame.Time;
        if (!evidence.Frame.PersonalBoard || evidence.Units.Count == 0 || at <= pool.OwnershipClearedAt) return null;
        EnterGame(evidence.Frame.Game);
        var counts = FieldCounts(evidence.Units);
        int pending = evidence.Units.Count(u => u.Name == null || u.NeedsReview) + evidence.Frame.UncertainSlots.Length;
        int added = 0, removed = 0;
        foreach (var name in counts.Keys.Union(pool.Owned).ToArray())
        {
            int before = pool.CountOf(name), after = counts.GetValueOrDefault(name);
            if (IsOld(name, at) ||
                after < before && (pending > 0 || at < _lastPurchase.GetValueOrDefault(name))) continue;
            if (after == before)
            {
                if (pending == 0 && evidence.ActionAt.HasValue &&
                    pool.ManualLimits.TryGetValue(name, out var limit) && limit.Count != after)
                    pool.ManualLimits[name] = new(after, at);
                continue;
            }
            SetCount(name, after, evidence.Frame.Round, evidence.Frame.Game, at);
            if (after == 0) pool.Extra.Remove(name);
            added += Math.Max(0, after - before);
            removed += Math.Max(0, before - after);
        }
        return (added, removed, pending);
    }

    private bool ObservePassive(FieldOwnership evidence)
    {
        var counts = evidence.Units.GroupBy(u => u.Name!).ToDictionary(g => g.Key,
            g => (Count: Math.Min(9, g.Count()), Elite: g.Any(u => u.IsElite)));
        bool changed = false;
        // Position-only updates must not undo manual count or elite corrections.
        foreach (var name in counts.Keys.Union(pool.Owned).Union(_passiveCounts.Keys).ToArray())
        {
            var current = counts.GetValueOrDefault(name);
            if (!evidence.FirstPassive && _passiveCounts.GetValueOrDefault(name) == current) continue;
            if (current.Count == 0 && evidence.Frame.UncertainSlots.Length > 0 && !_passiveCounts.ContainsKey(name))
                continue;
            if (pool.CountOf(name) != current.Count || pool.IsElite(name) != current.Elite)
            {
                pool.SetCount(name, current.Count);
                pool.SetElite(name, current.Elite);
                changed = true;
            }
            changed |= pool.FieldCopies.Remove(name);
            changed |= pool.ManualLimits.Remove(name);
            Protect(name, evidence.Frame.Frame.Time);
        }
        _fieldTracks.Clear();
        _passiveCounts = counts;
        return changed;
    }

    public bool Observe(FieldOwnership evidence)
    {
        var frame = evidence.Frame;
        if (!frame.PersonalBoard || frame.Frame.Time <= pool.OwnershipClearedAt) return false;
        EnterGame(frame.Game);
        if (frame.Passive) return ObservePassive(evidence);
        if (_boardRevision != frame.BoardRevision)
        {
            _fieldTracks.Clear();
            _boardRevision = frame.BoardRevision;
        }
        var at = frame.Frame.Time;
        var action = evidence.ActionAt ?? at;
        if (evidence.Sold is string sold)
        {
            var before = pool.CountOf(sold);
            if (before == 0 || IsOld(sold, action) || action < _lastPurchase.GetValueOrDefault(sold)) return false;
            Protect(sold, action);
            pool.SetCount(sold, before - 1);
            var provisional = pool.FieldCopies.GetValueOrDefault(sold);
            bool credited = evidence.ConfirmedTrack is long soldTrack && _fieldTracks.Remove((frame.PersonalRoster, soldTrack));
            SetFieldCopies(sold, Math.Min(before - 1, Math.Max(0, provisional - (credited ? 1 : 0))));
            pool.ManualLimits[sold] = new(before - 1, action);
            Log(sold, before, frame.Round, "实况确认出售", frame.Game);
            return true;
        }
        bool changed = false;
        var reviewed = evidence.ConfirmedTrack is long id ? evidence.Units.FirstOrDefault(u => u.Id == id)?.Name : null;
        var units = evidence.Units.Where(u => u.Name != null && !u.NeedsReview &&
            !IsOld(u.Name, u.Name == reviewed ? action : at) &&
            (u.Final || evidence.Excluded?.Contains(u.Name) != true) &&
            (u.Final || u.MemberId.HasValue || u.Name == u.Mark.StandaloneName || u.FromPair || u.FromPurchaseList || u.Name == u.Purchase)).ToList();
        var confirmed = evidence.ConfirmedTrack is long track ? units.FirstOrDefault(u => u.Id == track) : null;
        if ((confirmed != null || evidence.ClearedSlot) && evidence.ConfirmedTrack is long correctedId &&
            _fieldTracks.TryGetValue((frame.PersonalRoster, correctedId), out var prior) && prior.Name != confirmed?.Name &&
            (evidence.PreviousName == null || evidence.PreviousName == prior.Name) && !IsOld(prior.Name, action))
        {
            string old = prior.Name;
            Protect(old, action);
            _fieldTracks.Remove((frame.PersonalRoster, correctedId));
            int before = pool.CountOf(old), provisional = pool.FieldCopies.GetValueOrDefault(old);
            if (provisional > 0 && units.Count(u => u.Name == old) < before)
            {
                pool.SetCount(old, before - 1);
                SetFieldCopies(old, provisional - 1);
                if (!evidence.ClearedSlot) pool.ManualLimits[old] = new(before - 1, action);
                Log(old, before, frame.Round, evidence.ClearedSlot ? "实况纠正为空格" : $"{confirmed!.Mark.Slot} 纠正为{confirmed.Name}", frame.Game);
                changed = true;
            }
        }
        if (confirmed?.Name is string reviewedName) Protect(reviewedName, action);
        foreach (var unit in units.Where(u => u.Final && pool.FieldCopies.GetValueOrDefault(u.Name!) > 0))
            _fieldTracks[(frame.PersonalRoster, unit.Id)] = (unit.Name!, true);
        if (evidence.Excluded is { Count: > 0 } excluded)
        {
            foreach (var group in _fieldTracks.Where(p => !p.Value.Reviewed && excluded.Contains(p.Value.Name) && !IsOld(p.Value.Name, at))
                .GroupBy(p => p.Value.Name).ToArray())
            {
                string name = group.Key;
                int before = pool.CountOf(name), provisional = pool.FieldCopies.GetValueOrDefault(name);
                int reviewedCopies = Math.Max(units.Count(u => u.Final && u.Name == name),
                    _fieldTracks.Where(p => p.Value.Reviewed && p.Value.Name == name)
                        .GroupBy(p => p.Key.Personal).Select(g => g.Count()).DefaultIfEmpty().Max());
                int retract = Math.Min(group.Count(), Math.Min(provisional, before - reviewedCopies));
                foreach (var item in group) _fieldTracks.Remove(item.Key);
                if (retract <= 0) continue;
                _fieldAdds.Remove(name);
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
                    pool.ManualLimits[name] = new(seen, at);
                    Protect(name, at);
                    changed = true;
                }
                else if (confirmed?.Name == name && seen > limit.Count)
                {
                    seen = Math.Min(seen, limit.Count + 1);
                    pool.ManualLimits[name] = new(seen, action);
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
            if (at > _edited.GetValueOrDefault(name))
            {
                if (!_fieldAdds.TryGetValue(name, out var adds)) _fieldAdds[name] = adds = [];
                for (int i = before; i < seen; i++) adds.Add((frame.Round, at));
            }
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
