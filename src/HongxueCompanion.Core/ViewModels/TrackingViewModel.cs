// Modified for ASP Assistant Regulation on 2026-11-13; see NOTICE.
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Core.ViewModels;

public partial class TrackingViewModel : ObservableObject
{
    private DeployPoolState? _deployPool;
    public IReadOnlySet<string>? OwnedOperatorNames => _deployPool?.Owned.ToHashSet(StringComparer.Ordinal);
    private List<TrackedLineup> _trackedLineups = [];
    public IReadOnlyCollection<Lineup> SavedLineups { private get; set; } = [];
    public IReadOnlySet<string> TrackedLineupIds => LinkedLineupIds;
    public IReadOnlySet<string> LinkedLineupIds => _trackedLineups.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
    public bool IsLineupTracked(string id) => _trackedLineups.Any(l => l.Id == id);
    public event Action<bool>? SourcesChanged;

    public TrackingState CaptureState() => new()
    {
        Entries = [.. AllEntries], Lineups = [.. _trackedLineups], StageLineupId = _stageLineupId,
        ShowAllStages = ShowAllStages, PurchasedEquipment = [.. _purchasedEquipment],
        UpgradeReminderLineupId = _upgradeReminderLineupId, UpgradeReminderProgress = [.. _upgradeProgress.Values]
    };

    public void ClearLineupTracking() => UpdateTrackingSources(() =>
    {
        RemoveLineupOrigins(origin => origin.LineupId.Length > 0);
        _trackedLineups.Clear();
        RefreshTargets(keepAcquiredEquipment: false);
    });

    private void UpdateTrackingSources(Action update, bool scanIfEmpty = false)
    {
        StageTargetsUpdating = true;
        try { update(); }
        finally { StageTargetsUpdating = false; }
        NotifySourcesChanged(scanIfEmpty);
    }

    private void NotifySourcesChanged(bool scanIfEmpty = false)
    {
        var ids = TrackedOperators.SelectMany(e => e.Origins).Select(o => o.LineupId).ToHashSet();
        _trackedLineups.RemoveAll(l => !ids.Contains(l.Id) && l.UpgradeReminders.Count == 0 && !l.Stages.Any(s => s.RecommendedEquipments.Count > 0));
        RefreshStageChoices();
        RefreshUpgradeReminderSources();
        OnPropertyChanged(nameof(LinkedLineupIds));
        OnPropertyChanged(nameof(TrackedLineupIds));
        SourcesChanged?.Invoke(scanIfEmpty);
    }

    private TrackingEntry MergeOrigins(TrackingEntry entry, List<TrackingOrigin> origins, bool allStages = false)
    {
        var allOrigins = origins;
        var active = origins.Where(o => allStages || IsActiveOrigin(o)).ToList();
        bool stageActive = active.Count > 0;
        if (stageActive) origins = active;

        var preferred = origins.LastOrDefault(o => o.Role == TrackingRole.Final) ?? origins[^1];
        var merged = Copy(entry, false);
        merged.Origins = allOrigins;
        merged.IsStageActive = stageActive;
        merged.IsManual = origins.Any(o => o.LineupId.Length == 0);
        merged.Role = preferred.Role;
        merged.IsElite = origins.Any(o => o.IsElite);
        merged.AlwaysTrack = origins.Any(o => o.AlwaysTrack) || entry.AlwaysTrack;
        if (merged.AlwaysTrack) merged.IsAcquired = false;
        if (_deployPool is null && merged.IsElite && !entry.IsElite) merged.IsAcquired = false;
        merged.TransformedCovenant = preferred.TransformedCovenant;
        merged.Equipments = origins.SelectMany(o => o.Equipments).Distinct().ToList();
        merged.CandidateEquipments = origins.SelectMany(o => o.CandidateEquipments)
            .Where(c => !merged.Equipments.Contains(c.Name)).GroupBy(c => c.Name)
            .Select(g => new CandidateEquipment { Name = g.Key, IsPriority = g.Any(c => c.IsPriority) }).ToList();
        merged.Stages = preferred.Role == TrackingRole.Final ? "" : string.Join(" · ", origins.Select(o => o.Stages).Where(s => s.Length > 0).Distinct());
        merged.ExpiresAt = merged.Role == TrackingRole.Final || origins.Any(o => o.ExpiresAt == 0) ? 0 : origins.Max(o => o.ExpiresAt);
        if (entry.PlaceholderProgress.Length > 0 || allOrigins.Any(o => o.Placeholder != null))
            SetPlaceholderProgress(merged, allStages);
        return merged;
    }

    [ObservableProperty]
    private bool _trackMultipleLineups;

    [ObservableProperty]
    private ObservableCollection<TrackingEntry> _trackedOperators = [];

    [ObservableProperty]
    private ObservableCollection<TrackingEntry> _trackedEquipment = [];

    [ObservableProperty]
    private Dictionary<string, int> _covenantCounts = new();

    [ObservableProperty]
    private object? _gameState;

    public IReadOnlyList<TrackingEntry> AllEntries =>
        [.. TrackedOperators, .. TrackedEquipment];

    /// <summary>Entries the shop should mark: 过渡 operators whose route stages are behind the player are left out.</summary>
    public IReadOnlyList<TrackingEntry> ActiveEntries => [.. AllEntries.Where(e => e.IsStageActive && !e.IsExpired)];

    // ── Terminal level ──────────────────────────────────────────────────────

    /// <summary>Level read from the shop's upgrade card (null = not seen yet this run).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TerminalLevel), nameof(TerminalLevelText))]
    private int? _detectedTerminalLevel;

    /// <summary>True while the level is the one saved by the last session and the shop has not shown it yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TerminalLevelText))]
    private bool _isTerminalLevelRestored;

    /// <summary>Player override (null = 自动).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TerminalLevel), nameof(TerminalLevelText), nameof(TerminalLevelChoice))]
    private int? _manualTerminalLevel;

    /// <summary>Effective level; 0 = unknown (nothing expires).</summary>
    /// <summary>Round, funds and upgrade price read from the shop HUD; null until a shop has been seen this game.</summary>
    [ObservableProperty]
    private ShopEconomy? _economy;

    public int TerminalLevel => ManualTerminalLevel ?? DetectedTerminalLevel ?? 0;

    private ShopPool? _shopPool;
    public ShopPool? ShopPool => _shopPool;
    public string? ShopPoolSummary { get; private set; }

    public void UpdateShopPool(IReadOnlyList<Operator> operators, BanViewModel bans, PassiveMatchSnapshot? snapshot,
        int run, long capture, bool ended, int observedSlots, string? fallbackMode = null)
    {
        var live = DualSourceFusion.Read(snapshot, run, capture);
        if (ended || live.Ended || Economy?.Round is not > 0 || TerminalLevel == 0 ||
            IsTerminalLevelRestored && ManualTerminalLevel == null)
        {
            if (_shopPool == null) return;
            _shopPool = null;
            ShopPoolSummary = null;
            OnPropertyChanged(nameof(ShopPool));
            return;
        }

        string? modeName = live.Mode ?? Economy.Mode ?? fallbackMode;
        int mode = Array.FindIndex(CaptureContract.Modes, m => m.Name == modeName);
        bool multi = mode < 0 ? !live.TeammatePresets.IsDefaultOrEmpty
            : CaptureContract.Modes[mode].Key.StartsWith("mode_multi_", StringComparison.Ordinal);
        var missing = PassiveBanSync.MissingForMode(mode < 0 ? byte.MaxValue : (byte)mode);
        var presets = operators.Where(o => !o.IsCustom && !o.IsRotatedOut && o.RequiredStrategyId.Length == 0
            && !bans.IsBanned(o.Name) && !CovenantBanRules.HasMissingCovenant(o, missing)
            && !CovenantBanRules.HasMissingCovenant(o, bans.MissingCovenants)
            && !CovenantBanRules.IsExcluded(o, bans.BannedCovenants));
        var team = multi ? live.SharedCopies() : null;
        var pool = ShopPoolProbability.Calculate(multi, TerminalLevel, presets, _deployPool?.CarriedCustom ?? [],
            live.HeldCopies(_deployPool), team, live.Economy == null ? observedSlots : live.OperatorSlots);
        string note = mode < 0 && !multi ? " · 按单人估算" : multi && team == null ? " · 未计队友"
            : live.Roster.IsDefault ? " · 持有估算" : "";
        string summary = $"可用池剩余 {pool.Remaining}/{pool.Initial} 张 · 每刷 {pool.Slots} 格{note}";
        if (summary == ShopPoolSummary && _shopPool != null && _shopPool.Odds.Count == pool.Odds.Count
            && pool.Odds.All(p => _shopPool.Odds.GetValueOrDefault(p.Key) == p.Value)) return;
        _shopPool = pool;
        ShopPoolSummary = summary;
        OnPropertyChanged(nameof(ShopPool));
    }

    public string TerminalLevelText => TerminalLevel == 0 ? "终端等级：未识别"
        : ManualTerminalLevel is not null ? $"终端 {TerminalLevel} 级（手动）"
        : IsTerminalLevelRestored ? $"终端 {TerminalLevel} 级（上次记录，打开商店后确认）"
        : $"终端 {TerminalLevel} 级（自动识别）";

    /// <summary>Choices for the override box: 0 = 自动, 1–6.</summary>
    public IReadOnlyList<int> TerminalLevelChoices { get; } = [0, 1, 2, 3, 4, 5, 6];

    public int TerminalLevelChoice
    {
        get => ManualTerminalLevel ?? 0;
        set => ManualTerminalLevel = value is >= 1 and <= 6 ? value : null;
    }

    partial void OnDetectedTerminalLevelChanged(int? value)
    {
        // The terminal only goes up within a run: once the reading catches up with a manual value, the override has
        // done its job and automatic tracking takes over again (otherwise it would pin the level for the whole run).
        if (ManualTerminalLevel is { } manual && value >= manual) ManualTerminalLevel = null;
        RefreshExpiry();
        RefreshUpgradeReminder();
    }
    partial void OnManualTerminalLevelChanged(int? value)
    {
        RefreshExpiry();
        RefreshUpgradeReminder();
    }

    /// <summary>New run: forget the level read in the previous one.</summary>
    public void ResetTerminalLevel()
    {
        ManualTerminalLevel = null;
        DetectedTerminalLevel = null;
        IsTerminalLevelRestored = false;
    }

    public void StartNewRun()
    {
        Economy = null;
        _purchasedEquipment.Clear();
        _upgradeProgress.Clear();
        if (_deployPool is not null)
        {
            _deployPool.Owned.Clear();
            _deployPool.Elite.Clear();
            _deployPool.Counts.Clear();
            _deployPool.FieldCopies.Clear();
            _deployPool.ManualLimits.Clear();
        }
        ResetTerminalLevel();
        foreach (var entry in AllEntries.Where(e => e.IsAcquired).ToList())
        {
            var entries = entry.Type == TrackingType.Operator ? TrackedOperators : TrackedEquipment;
            var pending = Copy(entry, entry.IsExpired);
            pending.IsAcquired = false;
            entries[entries.IndexOf(entry)] = pending;
        }
        RefreshEquipmentRequirements();
        SyncDeployPool();
        RefreshUpgradeReminder();
        UpgradeReminderStateChanged?.Invoke();
    }

    /// <summary>Marks 过渡 entries whose stages are behind the current terminal level (replaced so lists and saves refresh).</summary>
    private void RefreshExpiry()
    {
        var level = TerminalLevel;
        for (var i = 0; i < TrackedOperators.Count; i++)
        {
            var e = TrackedOperators[i];
            var expired = e.ExpiredAt(level);
            if (e.IsExpired == expired) continue;
            TrackedOperators[i] = Copy(e, expired);
        }
        if (!StageTargetsUpdating && TrackedOperators.Any(e => e.Origins.Any(o => o.Placeholder != null))) SyncDeployPool();
        OnPropertyChanged(nameof(ActiveEntries));
    }

    private static TrackingEntry Copy(TrackingEntry e, bool expired) => new()
    {
        Name = e.Name, Type = e.Type, TransformedCovenant = e.TransformedCovenant, Equipments = [.. e.Equipments],
        CandidateEquipments = [.. e.CandidateEquipments.Select(c => c.Clone())], EquipmentKind = e.EquipmentKind,
        IsElite = e.IsElite, AlwaysTrack = e.AlwaysTrack, IsManual = e.IsManual, Role = e.Role, Stages = e.Stages, ExpiresAt = e.ExpiresAt, IsExpired = expired,
        PlaceholderProgress = e.PlaceholderProgress, PlaceholderSatisfied = e.PlaceholderSatisfied,
        IsPlaceholderAlternative = e.IsPlaceholderAlternative,
        IsAcquired = e.IsAcquired, IsStageActive = e.IsStageActive, Origins = [.. e.Origins]
    };

    public TrackedLineup? CurrentMapLineup => _trackedLineups.FirstOrDefault(l => l.Id == _stageLineupId) ?? _trackedLineups.LastOrDefault();

    public (int Operators, int Equipment) TrackLineup(Lineup lineup) => TrackLineup(lineup, TrackMultipleLineups);

    public (int Operators, int Equipment) TrackLineup(Lineup lineup, bool keepOthers) =>
        ApplyLineupTargets(lineup, preserveCompletion: false, keepOthers);

    public void UntrackLineup(string id) => UpdateTrackingSources(() =>
    {
        RemoveLineupOrigins(origin => origin.LineupId == id);
        _trackedLineups.RemoveAll(l => l.Id == id);
        RefreshTargets();
    });

    private void RemoveLineupOrigins(Predicate<TrackingOrigin> remove)
    {
        foreach (var existing in TrackedOperators.Where(e => e.Origins.Exists(remove)).ToList())
        {
            var remaining = existing.Origins.FindAll(origin => !remove(origin));
            if (remaining.Count == 0) TrackedOperators.Remove(existing);
            else TrackedOperators[TrackedOperators.IndexOf(existing)] = MergeOrigins(existing, remaining);
        }
    }

    public void ApplyTrackedLineup(Lineup lineup)
    {
        if (!IsLineupTracked(lineup.Id)) throw new InvalidOperationException("该阵容尚未关联追踪");
        ApplyLineupTargets(lineup, preserveCompletion: true, keepOthers: true);
    }

    private (int Operators, int Equipment) ApplyLineupTargets(Lineup lineup, bool preserveCompletion, bool keepOthers)
    {
        var previousOperators = TrackedOperators.Where(e => keepOthers && !e.IsComplete).Select(e => e.Name).ToHashSet();
        var previousEquipment = TrackedEquipment.Where(e => keepOthers && !e.IsAcquired).Select(e => e.Name).ToHashSet();
        UpdateTrackingSources(() =>
        {
            if (!keepOthers) ClearTrackingTargets();
            SetLineupTargets(lineup, preserveCompletion);
        }, scanIfEmpty: true);
        return (TrackedOperators.Count(e => !e.IsComplete && !previousOperators.Contains(e.Name)),
            TrackedEquipment.Count(e => !e.IsAcquired && !previousEquipment.Contains(e.Name)));
    }

    private void SetLineupTargets(Lineup lineup, bool preserveCompletion)
    {
        var oldEntries = TrackedOperators.DistinctBy(e => e.Name).ToDictionary(e => e.Name);
        var previousSource = _trackedLineups.FirstOrDefault(l => l.Id == lineup.Id);
        var stageSlots = LineupStages(lineup);
        RemoveLineupOrigins(origin => origin.LineupId == lineup.Id);
        foreach (var key in _upgradeProgress.Keys.Where(k => k.LineupId == lineup.Id
                     && !lineup.UpgradeReminders.Any(r => r.TargetLevel == k.Level && previousSource?.UpgradeReminders.Contains(r) == true)).ToList())
            _upgradeProgress.Remove(key);
        _trackedLineups.RemoveAll(l => l.Id == lineup.Id);
        var stages = stageSlots.Select(s => new TrackedLineupStage(s.Id, s.Name, s.IsFinal, s.StartRound, s.EndRound) { RecommendedEquipments = [.. s.RecommendedEquipments] }).ToList();
        var selected = stages.FirstOrDefault(s => s.Id == previousSource?.SelectedStageId) ?? stages.Single(s => s.IsFinal);
        _trackedLineups.Add(new TrackedLineup(lineup.Id, lineup.Name, true)
        {
            GuideSource = SavedLineups.Any(l => l.Id == lineup.Id) ? null : lineup,
            Stages = stages, SelectedStageId = selected.Id, AutomaticStageSwitch = previousSource?.AutomaticStageSwitch == true,
            UpgradeReminders = [.. lineup.UpgradeReminders], UpgradeNotificationsEnabled = lineup.UpgradeNotificationsEnabled
        });
        _stageLineupId = lineup.Id;
        var targets = stageSlots.SelectMany(stage => ExpandTargets(
            stage.Slots.Where(slot => slot.OperatorName.Length > 0).Select(slot =>
                (slot.OperatorName, new TrackingOrigin { LineupId = lineup.Id, StageId = stage.Id,
                    Role = stage.IsFinal ? TrackingRole.Final : TrackingRole.Transition, Stages = stage.IsFinal ? "" : stage.Name,
                    IsElite = slot.IsElite, AlwaysTrack = slot.AlwaysTrack,
                    TransformedCovenant = slot.TransformedCovenant, Equipments = [.. slot.Equipments],
                    CandidateEquipments = slot.CandidateEquipments.Where(c => !slot.Equipments.Contains(c.Name)).Select(c => c.Clone()).ToList() })),
            lineup.TrackingPlaceholders.GetValueOrDefault(stage.Id)));
        foreach (var group in targets.GroupBy(t => t.Name))
        {
            var existing = TrackedOperators.FirstOrDefault(e => e.Name == group.Key);
            var entry = preserveCompletion && oldEntries.TryGetValue(group.Key, out var previous) ? previous
                : new TrackingEntry { Name = group.Key, Type = TrackingType.Operator };
            var origins = existing is null ? new List<TrackingOrigin>() : existing.Origins.Count > 0
                ? existing.Origins.ToList() : [TrackingOrigin.From(existing, "")];
            origins.AddRange(group.Select(t => t.Origin));
            var merged = MergeOrigins(entry, origins);
            if (existing is null) TrackedOperators.Add(merged);
            else TrackedOperators[TrackedOperators.IndexOf(existing)] = merged;
        }
        if (UpdateFollowedStages()) MergeStageOrigins();
        RefreshTargets();
    }

    /// <summary>
    /// Tracks every operator of a 道中路线 in one list: 成型阵容 operators as <see cref="TrackingRole.Final"/>,
    /// operators only used on the way as <see cref="TrackingRole.Transition"/> (with the stages that use them).
    /// An operator already tracked as 成型阵容 stays 成型阵容. Returns (new 成型阵容, new 过渡) counts.
    /// </summary>
    public (int Final, int Transition) TrackRoute(PlannedRoute route, LineupEquipmentService? equipmentRules = null)
    {
        var finalStage = route.Stages.LastOrDefault(s => s.IsFinal) ?? route.Stages.LastOrDefault();
        if (finalStage is null)
        {
            if (!TrackMultipleLineups) ClearAllTracking();
            return (0, 0);
        }

        (int Final, int Transition) added = default;
        UpdateTrackingSources(() =>
        {
            if (!TrackMultipleLineups) ClearTrackingTargets();
            added = TrackRouteTargets(route, finalStage, equipmentRules);
        }, scanIfEmpty: true);
        return added;
    }

    private (int Final, int Transition) TrackRouteTargets(PlannedRoute route, RouteStage finalStage, LineupEquipmentService? equipmentRules)
    {
        IEnumerable<(string Name, TrackingOrigin Origin)> StageTargets(RouteStage stage, int index)
        {
            var final = ReferenceEquals(stage, finalStage);
            var expiresAt = final ? 0 : route.ExpiresAt(index);
            var targets = stage.Operators.Select(op =>
            {
                var covenant = final ? op.TransformedCovenant : null;
                var equipment = !string.IsNullOrEmpty(covenant) && equipmentRules?.CanTransformInto(covenant) == true;
                return (op.Name, new TrackingOrigin
                {
                    IsRoute = true, Role = final ? TrackingRole.Final : TrackingRole.Transition,
                    Stages = final ? "" : stage.Definition.Name, ExpiresAt = expiresAt,
                    TransformedCovenant = equipment ? null : covenant,
                    Equipments = equipment ? [LineupEquipmentService.Shapeshifter, equipmentRules!.EquipmentFor(covenant!)] : []
                });
            });
            return ExpandTargets(targets, route.TrackAllPlaceholders ? stage.Placeholders : null);
        }

        int newFinal = 0, newTransition = 0;
        var targets = route.Stages.SelectMany(StageTargets).OrderBy(t => t.Origin.Role).GroupBy(t => t.Name);
        foreach (var group in targets)
        {
            var existing = TrackedOperators.FirstOrDefault(e => e.Name == group.Key);
            var final = group.Any(t => t.Origin.Role == TrackingRole.Final);
            var origins = existing?.Origins.Where(o => !o.IsRoute || !final && o.Role == TrackingRole.Final
                || route.TrackAllPlaceholders && o.Placeholder == null).ToList() ?? [];
            if (existing is { Origins.Count: 0 }) origins.Add(TrackingOrigin.From(existing, ""));
            var added = group.Select(t => t.Origin).Where(o => !final || route.TrackAllPlaceholders || o.Role == TrackingRole.Final).ToList();
            if (added.All(o => o.ExpiresAt > 0 && TerminalLevel >= o.ExpiresAt)) continue;
            origins.AddRange(added);
            var entry = MergeOrigins(new TrackingEntry { Name = group.Key }, origins);
            entry.IsExpired = entry.ExpiredAt(TerminalLevel);
            if (existing != null) TrackedOperators[TrackedOperators.IndexOf(existing)] = entry;
            else
            {
                if (final) newFinal++; else newTransition++;
                TrackedOperators.Add(entry);
            }
        }
        RefreshEquipmentRequirements();
        SyncDeployPool();
        return (newFinal, newTransition);
    }

    public void AddTracking(string name, TrackingType type)
    {
        var entries = type == TrackingType.Operator ? TrackedOperators : TrackedEquipment;
        var existing = entries.FirstOrDefault(e => e.Name == name);
        if (existing is null)
        {
            entries.Add(new TrackingEntry { Name = name, Type = type, IsAcquired = type == TrackingType.Operator ? _deployPool?.IsOwned(name) == true : _purchasedEquipment.Contains(name) });
            return;
        }
        if (type == TrackingType.Operator && existing.Origins.Count > 0 && existing.Origins.All(o => o.LineupId.Length > 0 || o.IsRoute))
        {
            var manual = MergeOrigins(existing, [.. existing.Origins, TrackingOrigin.From(existing, "")]);
            manual.IsExpired = manual.ExpiredAt(TerminalLevel);
            entries[entries.IndexOf(existing)] = manual;
            existing = manual;
        }
        if (!existing.IsAcquired && (type != TrackingType.Equipment || existing.IsManual)) return;
        // Tracked again (or an automatic equipment entry tracked by hand): keep 成型阵容 / 过渡 and the stages.
        var again = Copy(existing, existing.IsExpired);
        again.IsAcquired = type == TrackingType.Operator && MeetsOperatorTarget(existing);
        again.IsManual = true;
        if (type == TrackingType.Equipment) _purchasedEquipment.Remove(name);
        entries[entries.IndexOf(existing)] = again;
        if (type == TrackingType.Operator) RefreshEquipmentRequirements();
    }

    private bool MeetsOperatorTarget(TrackingEntry entry) => !entry.AlwaysTrack && _deployPool is not null
        && (entry.IsElite ? _deployPool.IsElite(entry.Name) : _deployPool.IsOwned(entry.Name));

    public void ToggleAlwaysTrack(string name)
    {
        var entry = DisplayOperators.FirstOrDefault(e => e.Name == name);
        if (entry is not null) SetAlwaysTrack(name, !entry.AlwaysTrack);
    }

    public void SetAlwaysTrack(string name, bool alwaysTrack)
    {
        var entry = TrackedOperators.FirstOrDefault(e => e.Name == name);
        if (entry is null || (entry.AlwaysTrack == alwaysTrack && entry.Origins.All(o => o.AlwaysTrack == alwaysTrack))) return;

        var updated = Copy(entry, entry.IsExpired);
        updated.AlwaysTrack = alwaysTrack;
        updated.Origins = entry.Origins.Select(o => o with { AlwaysTrack = alwaysTrack }).ToList();
        updated.IsAcquired = MeetsOperatorTarget(updated);
        TrackedOperators[TrackedOperators.IndexOf(entry)] = updated;
        SourcesChanged?.Invoke(false);
    }

    public void SetOperatorAcquired(string name, bool acquired)
    {
        var entry = TrackedOperators.FirstOrDefault(e => e.Name == name);
        if (entry is null || entry.IsAcquired == acquired) return;
        ToggleAcquired(name);
    }

    public void SetDeployPool(DeployPoolState state)
    {
        _deployPool = state;
        SyncDeployPool();
    }

    public string OperatorProgress(TrackingEntry entry) => entry.IsExpired ? "已过期"
        : entry.AlwaysTrack ? "持续追踪" : entry.IsAcquired ? "已完成" : entry.PlaceholderSatisfied ? "已满足"
        : entry.IsElite && _deployPool?.IsOwned(entry.Name) == true ? "待精锐" : "待获取";

    public void SyncDeployPool()
    {
        CountOwnedPlaceholders();
        bool changed = false;
        var updating = StageTargetsUpdating;
        StageTargetsUpdating = true;
        try
        {
            for (int i = 0; i < TrackedOperators.Count; i++)
            {
                var entry = TrackedOperators[i];
                bool acquired = _deployPool == null ? entry.IsAcquired : MeetsOperatorTarget(entry);
                if (entry.IsAcquired == acquired && !entry.Origins.Any(o => o.Placeholder != null)) continue;
                var updated = Copy(entry, entry.IsExpired);
                updated.IsAcquired = acquired;
                SetPlaceholderProgress(updated, false);
                if (entry.IsAcquired == acquired && entry.PlaceholderProgress == updated.PlaceholderProgress
                    && entry.PlaceholderSatisfied == updated.PlaceholderSatisfied
                    && entry.IsPlaceholderAlternative == updated.IsPlaceholderAlternative) continue;
                TrackedOperators[i] = updated;
                changed = true;
            }
        }
        finally { StageTargetsUpdating = updating; }
        if (changed && !updating)
        {
            OnPropertyChanged(nameof(TrackedOperators));
            SourcesChanged?.Invoke(false);
        }
        OnPropertyChanged(nameof(OperatorProgress));
    }

    public void ToggleAcquired(string name)
    {
        var entries = TrackedOperators.Any(e => e.Name == name) ? TrackedOperators : TrackedEquipment;
        var entry = entries.FirstOrDefault(e => e.Name == name);
        if (entry is null)
        {
            if (!_purchasedEquipment.Remove(name)) _purchasedEquipment.Add(name);
            OnPropertyChanged(nameof(DisplayEquipment));
            SourcesChanged?.Invoke(false);
            return;
        }
        if (entry.IsAcquired)
        {
            var resumed = Copy(entry, entry.IsExpired);
            resumed.IsAcquired = entry.Type == TrackingType.Operator && MeetsOperatorTarget(entry);
            if (entry.Type == TrackingType.Equipment) { resumed.IsManual = true; _purchasedEquipment.Remove(name); }
            entries[entries.IndexOf(entry)] = resumed;
            if (entry.Type == TrackingType.Operator) RefreshEquipmentRequirements();
            else SourcesChanged?.Invoke(false);
            return;
        }
        if (entry.AlwaysTrack) return;
        var acquired = Copy(entry, entry.IsExpired);
        acquired.IsAcquired = true;
        if (entry.Type == TrackingType.Equipment) _purchasedEquipment.Add(name);
        entries[entries.IndexOf(entry)] = acquired;
        if (entry.Type == TrackingType.Equipment) RemoveCandidateRequirement(name);
        if (entry.Type == TrackingType.Operator) RefreshEquipmentRequirements();
        else SourcesChanged?.Invoke(false);
    }

    public void RemoveTracking(string name)
    {
        var opEntry = TrackedOperators.FirstOrDefault(e => e.Name == name);
        if (opEntry != null)
        {
            TrackedOperators.Remove(opEntry);
            if (opEntry.Origins.Any(o => o.Placeholder != null)) SyncDeployPool();
            NotifySourcesChanged();
            RefreshEquipmentRequirements();
            return;
        }

        var eqEntry = TrackedEquipment.FirstOrDefault(e => e.Name == name);
        if (eqEntry != null)
        {
            TrackedEquipment.Remove(eqEntry);
        }
        RemoveEquipmentRequirement(name);
        NotifySourcesChanged();
    }

    private void RemoveEquipmentRequirement(string name)
    {
        for (int index = 0; index < _trackedLineups.Count; index++)
        {
            var lineup = _trackedLineups[index];
            if (!lineup.Stages.Any(s => s.RecommendedEquipments.Contains(name))) continue;
            _trackedLineups[index] = lineup with { Stages = lineup.Stages.Select(s => s with
                { RecommendedEquipments = s.RecommendedEquipments.Where(n => n != name).ToList() }).ToList() };
        }
        RemoveCandidateRequirement(name);
        foreach (var entry in TrackedOperators.Where(e => e.Equipments.Contains(name) || e.Origins.Any(o => o.Equipments.Contains(name))).ToList())
        {
            var without = Copy(entry, entry.IsExpired);
            without.Equipments = entry.Equipments.Where(e => e != name).ToList();
            without.Origins = entry.Origins.Select(o => o with { Equipments = o.Equipments.Where(e => e != name).ToList() }).ToList();
            TrackedOperators[TrackedOperators.IndexOf(entry)] = without;
        }
    }

    private void RemoveCandidateRequirement(string name)
    {
        foreach (var entry in TrackedOperators.Where(e => e.CandidateEquipments.Any(c => c.Name == name)
            || e.Origins.Any(o => o.CandidateEquipments.Any(c => c.Name == name))).ToList())
        {
            var without = Copy(entry, entry.IsExpired);
            without.CandidateEquipments.RemoveAll(c => c.Name == name);
            without.Origins = entry.Origins.Select(o => o with
            {
                CandidateEquipments = o.CandidateEquipments.Where(c => c.Name != name).ToList()
            }).ToList();
            TrackedOperators[TrackedOperators.IndexOf(entry)] = without;
        }
    }

    /// <summary>Operators who want <paramref name="equipment"/>, and how (for the tracking list's subtitle).</summary>
    public IReadOnlyList<(string Operator, TrackedEquipmentKind Kind)> EquipmentWanters(string equipment)
        => [.. DisplayOperators.SelectMany(e => e.Equipments.Contains(equipment)
                ? [(e.Name, TrackedEquipmentKind.Planned)]
                : e.CandidateEquipments.Where(c => c.Name == equipment)
                    .Select(c => (e.Name, c.IsPriority ? TrackedEquipmentKind.Priority : TrackedEquipmentKind.Candidate)))];

    public void ClearAllTracking() => UpdateTrackingSources(ClearTrackingTargets);

    private void ClearTrackingTargets()
    {
        TrackedOperators.Clear();
        TrackedEquipment.Clear();
        _trackedLineups.Clear();
        _upgradeProgress.Clear();
    }

    public void ClearPlannedTransformation(string name, string equipmentName, LineupEquipmentService equipmentRules)
    {
        var entry = TrackedOperators.Single(e => e.Name == name);
        var slot = new LineupSlot { OperatorName = name, Equipments = [.. entry.Equipments], IsElite = entry.IsElite };
        if (equipmentName.Length > 0)
        {
            var index = equipmentRules.Transformations(slot).FindIndex(t => t.EquipmentName == equipmentName);
            equipmentRules.SetTransformation(slot, index, "");
        }
        var cleared = Copy(entry, entry.IsExpired);
        cleared.TransformedCovenant = null;
        cleared.Equipments = slot.Equipments;
        cleared.Origins = entry.Origins.Select(o => o with { TransformedCovenant = null,
            Equipments = o.Equipments.Where(slot.Equipments.Contains).ToList() }).ToList();
        TrackedOperators[TrackedOperators.IndexOf(entry)] = cleared;
        RefreshEquipmentRequirements();
    }

    /// <summary>
    /// Equipment entries follow the tracked operators: slot equipment is 装备, candidates are 优先 / 候选, and the
    /// strongest reason wins when several operators want the same piece. Manual and acquired entries are left alone.
    /// </summary>
    private Dictionary<string, TrackedEquipmentKind> EquipmentRequirements(IEnumerable<TrackingEntry> operators, bool allStages = false)
    {
        var required = new Dictionary<string, TrackedEquipmentKind>(StringComparer.Ordinal);
        void Want(string name, TrackedEquipmentKind kind)
        {
            if (!required.TryGetValue(name, out var had) || kind < had) required[name] = kind;
        }
        foreach (var op in operators)
        {
            foreach (var name in op.Equipments) Want(name, TrackedEquipmentKind.Planned);
            foreach (var c in op.CandidateEquipments)
                Want(c.Name, c.IsPriority ? TrackedEquipmentKind.Priority : TrackedEquipmentKind.Candidate);
        }
        foreach (var lineup in _trackedLineups)
            foreach (var stage in lineup.Stages.Where(s => allStages || s.Id == lineup.SelectedStageId))
                foreach (var name in stage.RecommendedEquipments) Want(name, TrackedEquipmentKind.Candidate);
        return required;
    }

    private void RefreshTargets(bool keepAcquiredEquipment = true)
    {
        RefreshExpiry();
        RefreshEquipmentRequirements(keepAcquiredEquipment);
        SyncDeployPool();
    }

    private void RefreshEquipmentRequirements(bool keepAcquired = true)
    {
        var required = EquipmentRequirements(TrackedOperators.Where(e => e.IsStageActive));
        foreach (var entry in TrackedEquipment.Where(e => !e.IsManual && !(keepAcquired && e.IsAcquired) && !required.ContainsKey(e.Name)).ToList())
            TrackedEquipment.Remove(entry);
        foreach (var entry in TrackedEquipment.ToList())
        {
            bool active = entry.IsManual || required.ContainsKey(entry.Name);
            if (entry.IsStageActive == active) continue;
            var updated = Copy(entry, entry.IsExpired);
            updated.IsStageActive = active;
            TrackedEquipment[TrackedEquipment.IndexOf(entry)] = updated;
        }
        foreach (var (name, kind) in required)
        {
            var existing = TrackedEquipment.FirstOrDefault(e => e.Name == name);
            if (existing is null)
                TrackedEquipment.Add(new TrackingEntry { Name = name, Type = TrackingType.Equipment, IsManual = false, EquipmentKind = kind, IsAcquired = _purchasedEquipment.Contains(name) });
            else if ((!existing.IsManual && existing.EquipmentKind != kind) || (!existing.IsAcquired && _purchasedEquipment.Contains(name)))
            {
                var updated = Copy(existing, existing.IsExpired);
                if (!existing.IsManual) updated.EquipmentKind = kind;
                updated.IsAcquired = existing.IsAcquired || _purchasedEquipment.Contains(name);
                TrackedEquipment[TrackedEquipment.IndexOf(existing)] = updated;
            }
        }
    }

    public bool IsTracked(string name)
    {
        return TrackedOperators.Any(e => e.Name == name && e.IsStageActive && !e.IsComplete)
            || TrackedEquipment.Any(e => e.Name == name && e.IsStageActive && !e.IsAcquired);
    }

    public void LoadState(TrackingState state)
    {
        LoadEntries(state.Entries);
        _trackedLineups = state.Lineups.ToList();
        _stageLineupId = state.StageLineupId;
        _showAllStages = state.ShowAllStages;
        _purchasedEquipment.UnionWith(state.PurchasedEquipment);
        RefreshStageTargets();
        _upgradeReminderLineupId = state.UpgradeReminderLineupId;
        foreach (var progress in state.UpgradeReminderProgress)
            _upgradeProgress[(progress.LineupId, progress.TargetLevel)] = progress;
        NotifySourcesChanged();
        OnPropertyChanged(nameof(ShowAllStages));
    }

    public void LoadEntries(List<TrackingEntry> entries)
    {
        _upgradeProgress.Clear();
        _purchasedEquipment.Clear();
        _purchasedEquipment.UnionWith(entries.Where(e => e.Type == TrackingType.Equipment && e.IsAcquired).Select(e => e.Name));
        _upgradeReminderLineupId = null;
        _trackedLineups.Clear();
        TrackedOperators.Clear();
        TrackedEquipment.Clear();
        foreach (var entry in entries)
        {
            entry.Stages = RouteStageNames.Normalize(entry.Stages);
            if (entry.Type == TrackingType.Operator)
            {
                if (entry.AlwaysTrack) entry.IsAcquired = false;
                TrackedOperators.Add(entry);
            }
            else
                TrackedEquipment.Add(entry);
        }
        RefreshEquipmentRequirements();
        RefreshExpiry();
        SyncDeployPool();
        NotifySourcesChanged();
    }
}
