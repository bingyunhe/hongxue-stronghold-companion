// Modified for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.ViewModels;

public sealed record AutoRouteSourceDetails(string MainCovenant, string StyleName, string PeopleLabel,
    string StrategyLabel, string Reason, IReadOnlyList<string> BannedCovenants, IReadOnlyList<string> BannedOperators,
    string LockedOperatorsLabel);

/// <summary>
/// 阵容编辑会话的临时 view-model：每阶段持有 15 个干员槽位。
/// 带森蚺“暴躁铁皮”策略时，每个阶段的 15 个槽位里有一个是铁皮（占 1 人口，单独显示）。
/// 所有修改后调用 <see cref="Recalculate"/> 刷新激活盟约统计。
/// </summary>
public partial class LineupEditorViewModel : ObservableObject
{
    public const int MaxSlots = 20;
    private const int MinimumVisibleSlots = 8;
    public const int MaxStrategySlots = 9;
    public const int MaxTagsPerSlot = 2;

    private readonly CovenantCalculator _calculator;
    private readonly string _initialName;
    private readonly List<TargetCovenant> _initialTargets;
    private readonly List<TerminalUpgradeReminder> _initialUpgradeReminders;
    private readonly bool _initialUpgradeNotificationsEnabled;
    private readonly Dictionary<LineupPhase, List<LineupSlot>> _initialSlots;
    private readonly Dictionary<LineupPhase, ObservableCollection<LineupSlot>> _phaseSlots = [];
    private readonly LineupPhase _initialPhase;
    private readonly List<LineupStrategySlot> _initialStrategies;

    private SklandGuideContent? _guide;
    private readonly SklandGuideContent? _initialGuide;
    private readonly Dictionary<LineupPhase, int> _guidePhases = [];
    private List<SklandGuideStage> _stages = [];
    private readonly List<SklandGuideStage> _initialStages;
    private bool _localStageEdits;
    private readonly bool _initialLocalStageEdits;
    public bool HasGuide => _guide is not null;
    public SklandGuideContent? Guide => _guide;
    public SklandGuideStage CurrentStage => _stages[_guidePhases[CurrentPhase]];
    public SklandGuideStage? CurrentGuideStage => HasGuide ? CurrentStage : null;
    public IReadOnlyDictionary<LineupPhase, string> PhaseLabels => _guidePhases.OrderBy(p => p.Value).ToDictionary(p => p.Key, p => _stages[p.Value].Name);

    public ObservableCollection<LineupStrategySlot> StrategySlots { get; } = [];

    public LineupPhase CurrentPhase { get; private set; }

    public IReadOnlyList<Operator> AllOperators { get; }
    public IReadOnlyList<Equipment> AllEquipment { get; }
    public LineupEquipmentService EquipmentRules => _calculator.EquipmentRules;
    public bool HasMechStrategy => StrategySlots.Any(s => s.StrategyId == LineupEquipmentService.MechStrategy);
    public bool CanSelectOperator(Operator op) => op.RequiredStrategyId.Length == 0 || StrategySlots.Any(s => s.StrategyId == op.RequiredStrategyId);

    public string ValidationError
    {
        get
        {
            var reminderError = TerminalUpgradeReminder.ValidationError(UpgradeReminders);
            if (reminderError.Length > 0) return reminderError;
            foreach (var (phase, slots) in _phaseSlots)
                foreach (var slot in slots.Where(s => s.OperatorName.Length > 0))
                {
                    var op = AllOperators.FirstOrDefault(o => o.Name == slot.OperatorName);
                    if (op is not null && !CanSelectOperator(op))
                        return op.RequiredStrategyId == PlannerStrategies.PithId
                            ? $"{phase}的{slot.OperatorName}需要在策略中添加Pith的“优等生”策略"
                            : $"{phase}的{slot.OperatorName}需要在策略中添加森蚺的“暴躁铁皮”策略";
                    if (!string.IsNullOrEmpty(slot.TransformedCovenant))
                        return $"{slot.OperatorName}的旧转职“{slot.TransformedCovenant}”没有对应装备，请重新选择或清除";
                    if (slot.Equipments.Count > LineupEquipmentService.Capacity(slot))
                        return $"{slot.OperatorName}的装备超过{LineupEquipmentService.Capacity(slot)}件，请移除多余装备或启用精锐";
                }
            foreach (var (phase, slots) in _phaseSlots)
                if (slots.Count(s => s.OperatorName.Length > 0) > MaxSlots)
                    return $"{PhaseLabels.GetValueOrDefault(phase, phase.ToString())}超过 {MaxSlots} 人（暴躁铁皮也占 1 人口），请移除多余干员后保存";
            foreach (var stage in _stages)
                {
                    if (string.IsNullOrWhiteSpace(stage.Name)) return "请填写阶段名称。";
                    if (stage.StartRound.HasValue != stage.EndRound.HasValue) return "开始和结束回合需同时填写，也可以同时留空。";
                    if (stage.StartRound < 1 || stage.EndRound > 15 || stage.StartRound > stage.EndRound) return "阶段开始回合不能晚于结束回合，且必须位于1–15回合。";
                }
            var rounds = _stages.Where(s => !s.IsFinal && s.StartRound.HasValue).OrderBy(s => s.StartRound).ToList();
            for (int i = 1; i < rounds.Count; i++)
                if (rounds[i].StartRound <= rounds[i - 1].EndRound)
                    return $"阶段“{rounds[i - 1].Name}”（{rounds[i - 1].StartRound}–{rounds[i - 1].EndRound}回合）与“{rounds[i].Name}”（{rounds[i].StartRound}–{rounds[i].EndRound}回合）冲突，请重新设置回合。";
            return "";
        }
    }

    public Lineup? Source { get; }
    public string LineupId { get; }
    public string? SourceUrl { get; }
    public string? SourceContentHash { get; set; }

    [ObservableProperty]
    private string _name = "新阵容";

    [ObservableProperty]
    private bool _upgradeNotificationsEnabled;

    /// <summary>15 个槽位，空槽位的 OperatorName 为空字符串。</summary>
    [ObservableProperty]
    private ObservableCollection<LineupSlot> _slots = [];

    /// <summary>仅展示当前阵容内出现过的盟约（Count &gt; 0）。</summary>
    [ObservableProperty]
    private ObservableCollection<CovenantStat> _activeStats = [];

    [ObservableProperty]
    private int _activatedCount;

    [ObservableProperty]
    private int _filledSlotCount;
    private readonly AutoRouteArchive? _autoRoute;
    public string AutoRouteContext { get; } = "";
    public AutoRouteSourceDetails? AutoRouteSource { get; }

    public LineupEditorViewModel(
        Lineup? source,
        IEnumerable<Operator> operators,
        IEnumerable<Equipment> equipment,
        CovenantCalculator calculator)
    {
        _autoRoute = source?.AutoRoute?.ForEditing(source);
        if (_autoRoute is { Error.Length: 0 } archive)
        {
            var plan = archive.Plan;
            var conditions = archive.Conditions;
            AutoRouteContext = LineupPlannerViewModel.FormatAutoRouteContext(plan, conditions);
            const string prefix = "推荐理由：";
            var reason = plan.Candidate.StyleReason.Trim();
            AutoRouteSource = new(plan.Candidate.MainCovenant, plan.Candidate.StyleName(plan.Style), $"{conditions.People} 人",
                $"策略：{LineupPlannerViewModel.StrategyName(conditions.Strategy)}",
                reason.StartsWith(prefix, StringComparison.Ordinal) ? reason[prefix.Length..].TrimStart() : reason,
                Array.AsReadOnly(conditions.BannedCovenants), Array.AsReadOnly(conditions.BannedOperators),
                conditions.LockedOperators.Length == 0 ? "" : $"当时必带：{string.Join("、", conditions.LockedOperators)}");
        }
        _calculator = calculator;
        AllOperators = [.. operators];
        AllEquipment = [.. equipment];

        Source = source;
        LineupId = source?.Id ?? Guid.NewGuid().ToString("N");
        SourceUrl = source?.SourceUrl;
        SourceContentHash = source?.SourceContentHash;
        if (!string.IsNullOrWhiteSpace(source?.Name))
            _name = source!.Name;

        foreach (var phase in Enum.GetValues<LineupPhase>())
        {
            IEnumerable<LineupSlot> sourceSlots = source is null ? [] : phase switch
            {
                LineupPhase.前期 => source.EarlySlots,
                LineupPhase.中期 => source.MidSlots,
                LineupPhase.后期 => source.Slots,
                LineupPhase.挂件 => source.SupportSlots,
                _ => throw new ArgumentOutOfRangeException(nameof(phase)),
            };
            _phaseSlots.Add(phase, new ObservableCollection<LineupSlot>(
                sourceSlots.Where(s => !IsMech(s)).Concat(sourceSlots.Where(IsMech).Take(1)).Select(CloneSlot)));
        }
        if (source?.SklandGuide is { } guide)
        {
            _guide = JsonSerializer.Deserialize<SklandGuideContent>(JsonSerializer.Serialize(guide))!;
            _stages = _guide.Stages;
        }
        else
        {
            _localStageEdits = _initialLocalStageEdits = source?.EditorStages is not null;
            _stages = source?.EditorStages is { } definitions
                ? JsonSerializer.Deserialize<List<SklandGuideStage>>(JsonSerializer.Serialize(definitions))!
                : Enum.GetValues<LineupPhase>().Select(p => new SklandGuideStage { Id = LegacyStageId(p),
                    Name = p == LineupPhase.后期 ? "成型阵容" : p.ToString(), IsFinal = p == LineupPhase.后期 }).ToList();
        }
        var finalStage = _stages.Single(s => s.IsFinal);
        _stages.Remove(finalStage);
        _stages.Insert(0, finalStage);
        foreach (var (stage, index) in _stages.Select((stage, index) => (stage, index)))
        {
            // Old imported lineups keep their final identity while adopting the current display name.
            if (stage.IsFinal && stage.Name == "大成") stage.Name = "成型阵容";
            var key = StagePhase(stage, index);
            _guidePhases.Add(key, index);
            if (_guide is not null || (int)key >= 10)
            {
                _phaseSlots[key] = new ObservableCollection<LineupSlot>(stage.Slots.Select(CloneSlot));
            }
            else if (stage.Slots.Any(s => s.IsReserve))
            {
                // Canonical slots may have been repaired outside the editor; only restore the saved reserves.
                var slots = _phaseSlots[key].Where(s => s.OperatorName.Length > 0).ToList();
                foreach (var reserve in stage.Slots.Where(s => s.IsReserve && !slots.Any(current => current.OperatorName == s.OperatorName)))
                    slots.Add(CloneSlot(reserve));
                _phaseSlots[key] = new ObservableCollection<LineupSlot>(slots);
            }
        }
        _initialStages = JsonSerializer.Deserialize<List<SklandGuideStage>>(JsonSerializer.Serialize(_stages))!;
        _initialGuide = _guide is null ? null : JsonSerializer.Deserialize<SklandGuideContent>(JsonSerializer.Serialize(_guide))!;
        _initialName = Name;
        StrategySlots = new ObservableCollection<LineupStrategySlot>(
            (source?.Strategies ?? []).Select(s => new LineupStrategySlot { StrategyId = s.StrategyId, Tags = [.. s.Tags] }));
        while (StrategySlots.Count < MaxStrategySlots)
            StrategySlots.Add(new LineupStrategySlot());
        SyncMechSlots();
        _initialStrategies = StrategySlots.Select(s => new LineupStrategySlot { StrategyId = s.StrategyId, Tags = [.. s.Tags] }).ToList();
        _initialSlots = _phaseSlots.ToDictionary(pair => pair.Key, pair => pair.Value.Select(CloneSlot).ToList());
        _initialPhase = source is null ? LineupPhase.前期 : LineupPhase.后期;
        // Lineups saved before target covenants existed get them from their late-game slots.
        TargetCovenants = [.. source is null ? [] : source.TargetCovenants.Count > 0
            ? source.TargetCovenants.Where(t => t.Name != CovenantCalculator.StuntName).Select(t => t.Clone())
            : LineupTargets.Derive(new Lineup { Slots = ExportPhase(LineupPhase.后期) }, calculator)];
        _initialTargets = [.. TargetCovenants.Select(t => t.Clone())];
        UpgradeReminders = [.. source?.UpgradeReminders ?? []];
        _initialUpgradeReminders = [.. UpgradeReminders];
        _upgradeNotificationsEnabled = _initialUpgradeNotificationsEnabled = source?.UpgradeNotificationsEnabled ?? false;
        SelectPhase(_initialPhase);
    }

    // ── 目标盟约 ──────────────────────────────────────────────────────────

    /// <summary>What this lineup is built to reach (core first); 本局推荐 and the 筛选 work from these.</summary>
    public List<TargetCovenant> TargetCovenants { get; private set; }
    public List<TerminalUpgradeReminder> UpgradeReminders { get; private set; }

    /// <summary>Each target against the current late-game slots: 已满足 or how many people are missing.</summary>
    public IReadOnlyList<TargetState> TargetStates => TargetCovenants.Count == 0 ? []
        : LineupTargets.States(new Lineup { Slots = ExportPhase(LineupPhase.后期), TargetCovenants = TargetCovenants },
            _calculator, _ => false, new HashSet<string>());

    public IReadOnlyList<CovenantInfo> AllCovenants => _calculator.AllCovenants;

    /// <summary>People per covenant in the current phase with place <paramref name="slotIndex"/> holding <paramref name="operatorName"/> ("" = empty).</summary>
    public IReadOnlyDictionary<string, int> CountsWith(int slotIndex, string operatorName)
    {
        var replacement = CloneSlot(Slots[slotIndex]);
        replacement.OperatorName = operatorName;
        var slots = Slots.Select((s, i) => i == slotIndex ? replacement : s)
            .Where(s => s.OperatorName.Length > 0).ToList();
        return _calculator.Compute(new Lineup { Slots = slots }).ToDictionary(s => s.Name, s => s.Count, StringComparer.Ordinal);
    }

    /// <summary>People per covenant in the late-game slots.</summary>
    public IReadOnlyDictionary<string, int> ComputeLate()
        => _calculator.Compute(new Lineup { Slots = ExportPhase(LineupPhase.后期) }).ToDictionary(s => s.Name, s => s.Count, StringComparer.Ordinal);

    /// <summary>Whether a covenant has a second tier (core covenants and the 人数 ones).</summary>
    public bool HasSecondTier(string covenant)
        => _calculator.AllCovenants.FirstOrDefault(c => c.Name == covenant) is { } info && LineupPlanner.CreateGoal(info, 2).Level == 2;

    public void AddTarget(string covenant)
    {
        if (TargetCovenants.Any(t => t.Name == covenant)) return;
        TargetCovenants.Add(new TargetCovenant { Name = covenant, Tier = 1 });
        SortTargets();
    }

    public void RemoveTarget(string covenant) => TargetCovenants.RemoveAll(t => t.Name == covenant);

    public void SetTargetTier(string covenant, int tier)
    {
        if (TargetCovenants.FirstOrDefault(t => t.Name == covenant) is { } target)
            target.Tier = tier >= 2 && HasSecondTier(covenant) ? 2 : 1;
    }

    /// <summary>按后期配置填写: the late-game slots' active covenants become the targets.</summary>
    public void FillTargetsFromLate()
        => TargetCovenants = LineupTargets.Derive(new Lineup { Slots = ExportPhase(LineupPhase.后期) }, _calculator);

    private void SortTargets()
    {
        var order = _calculator.AllCovenants.Select((c, i) => (c, i)).ToDictionary(x => x.c.Name, x => (x.c.BondType == "SEASON" ? 0 : 1000) + x.i);
        TargetCovenants = [.. TargetCovenants.OrderBy(t => order.GetValueOrDefault(t.Name, int.MaxValue))];
    }

    private static bool IsMech(LineupSlot slot) => slot.OperatorName == LineupEquipmentService.MechName;

    /// <summary>Index of the 暴躁铁皮 slot in <see cref="Slots"/> (−1 when there is none).</summary>
    public int MechSlotIndex => Slots.ToList().FindIndex(IsMech);

    /// <summary>Indices of the places other than 暴躁铁皮 (the grid).</summary>
    public IReadOnlyList<int> RegularSlotIndices => Enumerable.Range(0, Slots.Count).Where(i => !IsMech(Slots[i])).ToList();

    /// <summary>People of a phase, 暴躁铁皮 included (for the phase switch).</summary>
    public int FilledCount(LineupPhase phase) => _phaseSlots[phase].Count(s => s.OperatorName.Length > 0);

    /// <summary>
    /// With the 暴躁铁皮 strategy every phase gets the mech in one of its places;
    /// without the strategy an unused mech gives its place back.
    /// </summary>
    private void SyncMechSlots()
    {
        foreach (var slots in _phaseSlots.Values)
        {
            var mech = slots.FirstOrDefault(IsMech);
            if (HasMechStrategy && mech is null)
                slots.Add(new LineupSlot { OperatorName = LineupEquipmentService.MechName });
            else if (!HasMechStrategy && mech is not null && !mech.AlwaysTrack && mech.Equipments.Count == 0 && mech.CandidateEquipments.Count == 0)
                slots.Remove(mech);
            ResizeSlots(slots);
        }
    }

    private static void ResizeSlots(ObservableCollection<LineupSlot> slots)
    {
        var filled = slots.Count(s => s.OperatorName.Length > 0);
        var minimum = MinimumVisibleSlots + (slots.Any(IsMech) ? 1 : 0);
        var desired = Math.Max(filled, Math.Clamp(filled + 1, minimum, MaxSlots));
        for (int i = slots.Count - 1; i >= 0 && slots.Count > desired; i--)
            if (slots[i].OperatorName.Length == 0) slots.RemoveAt(i);
        while (slots.Count < desired)
            slots.Add(new LineupSlot());
        if (filled >= MinimumVisibleSlots && desired > filled && slots[^1].OperatorName.Length > 0)
            slots.Move(slots.IndexOf(slots.First(s => s.OperatorName.Length == 0)), slots.Count - 1);
    }

    public void SelectPhase(LineupPhase phase)
    {
        CurrentPhase = phase;
        Slots = _phaseSlots[phase];
        Recalculate();
    }

    /// <summary>设置某个槽位的干员（空字符串 = 清空槽位，包括其装备/标签）。</summary>
    public void SetSlotOperator(int slotIndex, string operatorName)
    {
        if (slotIndex < 0 || slotIndex >= Slots.Count) return;

        if (string.IsNullOrEmpty(operatorName))
        {
            Slots[slotIndex] = new LineupSlot();
        }
        else
        {
            var op = AllOperators.FirstOrDefault(o => o.Name == operatorName);
            if (op is not null && !CanSelectOperator(op))
                throw new InvalidOperationException(op.RequiredStrategyId == PlannerStrategies.PithId
                    ? "必须在策略中添加Pith的“优等生”策略"
                    : "必须在策略中添加森蚺的“暴躁铁皮”策略");
            var slot = Slots[slotIndex];
            if (slot.OperatorName != operatorName)
            {
                slot.GuideLoadout = null;
                slot.AlwaysTrack = false;
            }
            slot.OperatorName = operatorName;
            // 触发 ItemsControl 刷新（LineupSlot 是 POCO，集合变更通知更可靠）
            Slots[slotIndex] = CloneSlot(slot);
            if (IsMech(slot))
            {
                // Only one 暴躁铁皮: the unused automatic one gives its place back.
                var other = Slots.Where((s, i) => i != slotIndex && IsMech(s) && s.Equipments.Count == 0).ToList();
                foreach (var o in other) Slots.Remove(o);
            }
        }
        ResizeSlots(Slots);
        Recalculate();
    }

    public void ClearSlotTransformation(int slotIndex, int transformationIndex)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        EquipmentRules.SetTransformation(slot, transformationIndex, "");
        Slots[slotIndex] = slot;
        Recalculate();
    }

    public void ClearLegacyTransformation(int slotIndex)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        slot.TransformedCovenant = null;
        Slots[slotIndex] = slot;
        Recalculate();
    }

    public LineupSlot PreviewTransformation(int slotIndex, int transformationIndex, string equipmentName)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        EquipmentRules.SetTransformation(slot, transformationIndex, equipmentName);
        return slot;
    }

    public void SetSlotTransformation(int slotIndex, int transformationIndex, string equipmentName, IReadOnlyList<string> replacedEquipment)
    {
        var slot = PreviewTransformation(slotIndex, transformationIndex, equipmentName);
        slot.Equipments.RemoveAll(replacedEquipment.Contains);
        slot.CoreEquipments.RemoveAll(e => !slot.Equipments.Contains(e));
        slot.CandidateEquipments.RemoveAll(c => slot.Equipments.Contains(c.Name));
        if (slot.Equipments.Count > LineupEquipmentService.Capacity(slot))
            throw new InvalidOperationException("装备位不足，请先选择需要替换的装备");
        Slots[slotIndex] = slot;
        Recalculate();
    }

    /// <summary>
    /// Copies a slot (operator, gear, tags) into <paramref name="phase"/>: over the same operator if it is there,
    /// else into its first empty place. False when the phase is full.
    /// </summary>
    public bool CopySlotToPhase(int slotIndex, LineupPhase phase)
    {
        if (slotIndex < 0 || slotIndex >= Slots.Count || phase == CurrentPhase) return false;
        var source = Slots[slotIndex];
        if (string.IsNullOrEmpty(source.OperatorName)) return false;
        var target = _phaseSlots[phase];
        var index = target.ToList().FindIndex(s => s.OperatorName == source.OperatorName);
        if (index < 0) index = target.ToList().FindIndex(s => s.OperatorName.Length == 0);
        if (index < 0) return false;
        target[index] = CloneSlot(source);
        ResizeSlots(target);
        return true;
    }

    /// <summary>Replaces the strategies, preserving their tags and keeping 9 places.</summary>
    public void SetStrategies(IEnumerable<LineupStrategySlot> picked)
    {
        var selected = picked.Where(s => s.StrategyId.Length > 0).Take(MaxStrategySlots)
            .Select(s => new LineupStrategySlot { StrategyId = s.StrategyId, Tags = [.. s.Tags] }).ToList();
        StrategySlots.Clear();
        foreach (var slot in selected) StrategySlots.Add(slot);
        while (StrategySlots.Count < MaxStrategySlots) StrategySlots.Add(new LineupStrategySlot());
        SyncMechSlots();
        OnPropertyChanged(nameof(HasMechStrategy));
        Recalculate();
    }

    public void SetSlotAlwaysTrack(int slotIndex, bool alwaysTrack)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        slot.AlwaysTrack = alwaysTrack;
        Slots[slotIndex] = slot;
    }

    public void SetSlotElite(int slotIndex, bool isElite)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        slot.IsElite = isElite;
        Slots[slotIndex] = slot;
        Recalculate();
    }

    /// <summary>切换装备：若已装备则移除；若未装备则在不超过上限时追加。</summary>
    public void ToggleSlotEquipment(int slotIndex, string equipName)
    {
        if (slotIndex < 0 || slotIndex >= Slots.Count) return;
        if (string.IsNullOrEmpty(equipName)) return;
        var slot = CloneSlot(Slots[slotIndex]);
        if (string.IsNullOrEmpty(slot.OperatorName)) return;

        if (slot.Equipments.Contains(equipName))
        {
            slot.Equipments.Remove(equipName);
        }
        else
        {
            if (slot.Equipments.Count >= LineupEquipmentService.Capacity(slot))
                throw new InvalidOperationException("装备位已满，请选择需要替换的装备");
            slot.Equipments.Add(equipName);
            slot.CandidateEquipments.RemoveAll(c => c.Name == equipName);
        }
        slot.CoreEquipments.RemoveAll(name => !slot.Equipments.Contains(name));
        Slots[slotIndex] = slot;
        Recalculate();
    }

    public void SetSlotEquipment(int slotIndex, int equipmentIndex, string equipmentName, bool isCore)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        if (equipmentName.Length > 0 && equipmentIndex >= slot.Equipments.Count
            && slot.Equipments.Count >= LineupEquipmentService.Capacity(slot))
            throw new InvalidOperationException("装备位已满，请选择需要替换的装备");
        if (equipmentIndex < slot.Equipments.Count)
            slot.Equipments.RemoveAt(equipmentIndex);
        if (equipmentName.Length > 0)
        {
            slot.Equipments.Remove(equipmentName);
            slot.Equipments.Insert(Math.Min(equipmentIndex, slot.Equipments.Count), equipmentName);
        }
        slot.CoreEquipments.RemoveAll(name => !slot.Equipments.Contains(name) || name == equipmentName);
        if (equipmentName.Length > 0 && isCore)
            slot.CoreEquipments.Add(equipmentName);
        slot.CandidateEquipments.RemoveAll(c => slot.Equipments.Contains(c.Name));
        Slots[slotIndex] = slot;
        Recalculate();
    }

    /// <summary>Replaces the candidates (picker result). Pieces already in the equipment slots are dropped.</summary>
    public void SetSlotCandidates(int slotIndex, IEnumerable<CandidateEquipment> candidates)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        if (string.IsNullOrEmpty(slot.OperatorName)) return;
        slot.CandidateEquipments = [.. candidates.Where(c => c.Name.Length > 0 && !slot.Equipments.Contains(c.Name))
            .DistinctBy(c => c.Name).Select(c => c.Clone())];
        Slots[slotIndex] = slot;
    }

    public void ToggleCandidatePriority(int slotIndex, string name)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        if (slot.CandidateEquipments.FirstOrDefault(c => c.Name == name) is not { } candidate) return;
        candidate.IsPriority = !candidate.IsPriority;
        Slots[slotIndex] = slot;
    }

    public void RemoveCandidate(int slotIndex, string name)
    {
        var slot = CloneSlot(Slots[slotIndex]);
        if (slot.CandidateEquipments.RemoveAll(c => c.Name == name) == 0) return;
        Slots[slotIndex] = slot;
    }

    /// <summary>Moves a candidate into the first free equipment slot; throws when the slots are full.</summary>
    public void MoveCandidateToSlot(int slotIndex, string name)
    {
        var slot = Slots[slotIndex];
        if (slot.Equipments.Count >= LineupEquipmentService.Capacity(slot))
            throw new InvalidOperationException("装备位已满，请先移除一件装备");
        SetSlotEquipment(slotIndex, slot.Equipments.Count, name, isCore: false);
    }

    public void Reset()
    {
        _guide = _initialGuide is null ? null : JsonSerializer.Deserialize<SklandGuideContent>(JsonSerializer.Serialize(_initialGuide));
        _stages = _guide?.Stages ?? JsonSerializer.Deserialize<List<SklandGuideStage>>(JsonSerializer.Serialize(_initialStages))!;
        _localStageEdits = _initialLocalStageEdits;
        _guidePhases.Clear();
        foreach (var (stage, index) in _stages.Select((stage, index) => (stage, index))) _guidePhases.Add(StagePhase(stage, index), index);
        _phaseSlots.Clear();
        Name = _initialName;
        StrategySlots.Clear();
        foreach (var slot in _initialStrategies)
            StrategySlots.Add(new LineupStrategySlot { StrategyId = slot.StrategyId, Tags = [.. slot.Tags] });
        foreach (var (phase, slots) in _initialSlots)
            _phaseSlots[phase] = new ObservableCollection<LineupSlot>(slots.Select(CloneSlot));
        TargetCovenants = [.. _initialTargets.Select(t => t.Clone())];
        UpgradeReminders = [.. _initialUpgradeReminders];
        UpgradeNotificationsEnabled = _initialUpgradeNotificationsEnabled;
        SelectPhase(_initialPhase);
    }

    public void Clear()
    {
        var keepMech = HasMechStrategy;
        Slots.Clear();
        if (keepMech) Slots.Add(new LineupSlot { OperatorName = LineupEquipmentService.MechName });
        ResizeSlots(Slots);
        Recalculate();
    }

    public void SetStrategy(int slotIndex, string strategyId)
    {
        StrategySlots[slotIndex] = new LineupStrategySlot
        {
            StrategyId = strategyId,
            Tags = strategyId.Length == 0 ? [] : [.. StrategySlots[slotIndex].Tags],
        };
        SyncMechSlots();
        OnPropertyChanged(nameof(HasMechStrategy));
        Recalculate();
    }

    public void ToggleStrategyTag(int slotIndex, StrategyTag tag)
    {
        var slot = StrategySlots[slotIndex];
        if (slot.Tags.Contains(tag))
            slot.Tags.Remove(tag);
        else
            slot.Tags.Add(tag);
    }

    public void ClearStrategies()
    {
        for (var i = 0; i < StrategySlots.Count; i++)
            StrategySlots[i] = new LineupStrategySlot();
        SyncMechSlots();
        OnPropertyChanged(nameof(HasMechStrategy));
        Recalculate();
    }

    public void ToggleSlotTag(int slotIndex, LineupTag tag)
    {
        if (slotIndex < 0 || slotIndex >= Slots.Count) return;
        var slot = CloneSlot(Slots[slotIndex]);
        if (string.IsNullOrEmpty(slot.OperatorName)) return;

        if (slot.Tags.Contains(tag))
        {
            slot.Tags.Remove(tag);
        }
        else
        {
            if (slot.Tags.Count >= MaxTagsPerSlot)
                slot.Tags.RemoveAt(0);
            slot.Tags.Add(tag);
        }
        Slots[slotIndex] = slot;
        Recalculate();
    }

    public void Recalculate()
    {
        var allStats = _calculator.Compute(new Lineup { Slots = Slots.ToList() });
        var visible = allStats.Where(s => s.Visible)
                              .OrderByDescending(s => s.Activated)
                              .ThenBy(s => s.BondType == "SEASON" ? 0 : 1)
                              .ThenByDescending(s => s.Count)
                              .ThenBy(s => s.Name)
                              .ToList();
        ActiveStats = new ObservableCollection<CovenantStat>(visible);
        ActivatedCount = allStats.Count(s => s.Activated);
        FilledSlotCount = Slots.Count(s => !string.IsNullOrEmpty(s.OperatorName));
        OnPropertyChanged(nameof(ValidationError));
    }

    public Lineup ToLineup() => new()
    {
        Id = LineupId,
        SourceUrl = SourceUrl,
        SourceContentHash = SourceContentHash,
        SklandGuide = ExportGuide(),
        EditorStages = _guide is null && _localStageEdits ? ExportStages() : null,
        AutoRoute = _autoRoute,
        Name = string.IsNullOrWhiteSpace(Name) ? "未命名阵容" : Name.Trim(),
        Slots = ExportPhase(LineupPhase.后期),
        EarlySlots = ExportPhase(LineupPhase.前期),
        MidSlots = ExportPhase(LineupPhase.中期),
        SupportSlots = ExportPhase(LineupPhase.挂件),
        Strategies = [.. StrategySlots.Where(s => s.StrategyId.Length > 0)
            .Select(s => new LineupStrategySlot { StrategyId = s.StrategyId, Tags = [.. s.Tags] })],
        TargetCovenants = [.. TargetCovenants.Select(t => t.Clone())],
        UpgradeReminders = [.. UpgradeReminders.OrderBy(r => r.TargetLevel)],
        UpgradeNotificationsEnabled = UpgradeNotificationsEnabled,
        CreatedAt = Source?.CreatedAt,
        UpdatedAt = Source?.UpdatedAt,
        SeasonId = Source?.SeasonId,
        VersionId = Source?.VersionId,
    };

    // An untouched 暴躁铁皮 slot (no gear, candidates or tags) is not worth saving.
    private List<LineupSlot> ExportPhase(LineupPhase phase) => !_phaseSlots.TryGetValue(phase, out var slots) ? [] : [.. slots
        .Where(s => !string.IsNullOrEmpty(s.OperatorName) && (!IsMech(s) || s.AlwaysTrack || s.Equipments.Count > 0 || s.CandidateEquipments.Count > 0 || s.Tags.Count > 0)).Select(CloneSlot)];

    public void SetGuideLoadout(int index, string skillId, string moduleId)
    {
        var slot = CloneSlot(Slots[index]);
        slot.GuideLoadout!.SkillId = skillId;
        slot.GuideLoadout.ModuleId = moduleId;
        Slots[index] = slot;
    }

    private static string LegacyStageId(LineupPhase phase) => phase switch
    {
        LineupPhase.前期 => "early", LineupPhase.中期 => "mid", LineupPhase.后期 => "final", LineupPhase.挂件 => "support",
        _ => throw new ArgumentOutOfRangeException(nameof(phase))
    };

    private static LineupPhase StagePhase(SklandGuideStage stage, int index) => stage.IsFinal ? LineupPhase.后期 : stage.Id switch
    {
        "early" => LineupPhase.前期, "mid" => LineupPhase.中期, "support" => LineupPhase.挂件, _ => (LineupPhase)(10 + index)
    };

    public void AddStage(string name, int? startRound, int? endRound)
    {
        var key = (LineupPhase)Math.Max(10, _phaseSlots.Keys.Max(k => (int)k) + 1);
        var stage = new SklandGuideStage { Id = Guid.NewGuid().ToString("N"), Name = name, StartRound = startRound, EndRound = endRound };
        _guidePhases.Add(key, _stages.Count);
        _stages.Add(stage);
        _phaseSlots[key] = [];
        _localStageEdits = true;
        SyncMechSlots();
        SelectPhase(key);
    }

    public bool MoveStage(LineupPhase phase, int targetIndex)
    {
        if (phase == LineupPhase.后期) return false;
        int sourceIndex = _guidePhases[phase];
        targetIndex = Math.Clamp(targetIndex, 1, _stages.Count - 1);
        if (sourceIndex == targetIndex) return false;
        var phases = _guidePhases.ToDictionary(p => _stages[p.Value].Id, p => p.Key);
        var stage = _stages[sourceIndex];
        _stages.RemoveAt(sourceIndex);
        _stages.Insert(targetIndex, stage);
        for (int index = 0; index < _stages.Count; index++)
            _guidePhases[phases[_stages[index].Id]] = index;
        _localStageEdits = true;
        OnPropertyChanged(nameof(PhaseLabels));
        return true;
    }

    public void DeleteStage(LineupPhase phase)
    {
        if (phase == LineupPhase.后期) return;
        var index = _guidePhases[phase];
        _stages.RemoveAt(index);
        _guidePhases.Remove(phase);
        _phaseSlots.Remove(phase);
        foreach (var key in _guidePhases.Where(p => p.Value > index).Select(p => p.Key).ToArray())
            _guidePhases[key]--;
        _localStageEdits = true;
        var next = Math.Min(index, _stages.Count - 1);
        SelectPhase(_guidePhases.Single(p => p.Value == next).Key);
        OnPropertyChanged(nameof(PhaseLabels));
    }

    public void DuplicateStage(LineupPhase phase)
    {
        int index = _guidePhases[phase] + 1;
        var stage = JsonSerializer.Deserialize<SklandGuideStage>(JsonSerializer.Serialize(_stages[index - 1]))!;
        stage.Id = Guid.NewGuid().ToString("N");
        stage.Name += " 副本";
        stage.IsFinal = false;
        var key = (LineupPhase)Math.Max(10, _phaseSlots.Keys.Max(k => (int)k) + 1);
        _phaseSlots[key] = new ObservableCollection<LineupSlot>(_phaseSlots[phase].Select(CloneSlot));
        stage.Slots = _phaseSlots[key].Where(s => s.OperatorName.Length > 0).ToList();
        foreach (var existing in _guidePhases.Keys.ToList())
            if (_guidePhases[existing] >= index) _guidePhases[existing]++;
        _stages.Insert(index, stage);
        _guidePhases.Add(key, index);
        _localStageEdits = true;
        SelectPhase(key);
    }

    public void UpdateStage(LineupPhase phase, string name, int? startRound, int? endRound)
    {
        var stage = _stages[_guidePhases[phase]];
        stage.Name = name; stage.StartRound = startRound; stage.EndRound = endRound;
        _localStageEdits = true;
        Recalculate();
    }

    public void SetStageNotes(string text) { CurrentStage.OperationIdea = text; _localStageEdits = true; }

    private List<SklandGuideStage> ExportStages()
    {
        var stages = JsonSerializer.Deserialize<List<SklandGuideStage>>(JsonSerializer.Serialize(_stages))!;
        foreach (var (phase, index) in _guidePhases)
            stages[index].Slots = _phaseSlots[phase].Where(s => s.OperatorName.Length > 0).Select(CloneSlot).ToList();
        return stages;
    }

    private SklandGuideContent? ExportGuide()
    {
        if (_guide is null) return null;
        var guide = JsonSerializer.Deserialize<SklandGuideContent>(JsonSerializer.Serialize(_guide))!;
        guide.Stages = ExportStages();
        return guide;
    }

    private static LineupSlot CloneSlot(LineupSlot s) => new()
    {
        OperatorName = s.OperatorName,
        GuideLoadout = s.GuideLoadout is { } loadout ? new SklandLoadout { CharId = loadout.CharId, SkillId = loadout.SkillId,
            ModuleId = loadout.ModuleId, Skills = [.. loadout.Skills], Modules = [.. loadout.Modules] } : null,
        TransformedCovenant = s.TransformedCovenant,
        IsElite = s.IsElite,
        AlwaysTrack = s.AlwaysTrack,
        Equipments   = [.. s.Equipments],
        CoreEquipments = [.. s.CoreEquipments],
        CandidateEquipments = [.. s.CandidateEquipments.Select(c => c.Clone())],
        Tags         = [.. s.Tags],
    };
}
