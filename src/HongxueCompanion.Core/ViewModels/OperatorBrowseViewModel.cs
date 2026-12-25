// Modified for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.ViewModels;

public enum AvailabilityFilter
{
    All,
    Available,
    Unavailable
}

public enum OperatorSourceFilter { All, Default, Custom, CustomCandidates }

public partial class OperatorBrowseViewModel : ObservableObject
{
    private readonly MissingCovenantFilters _missing;
    public OperatorBrowseViewModel() => _missing = new(OnChipToggled);

    private List<Operator> _allOperators = [];
    private BanScreenResult? _pickerRun;
    [ObservableProperty]
    private OperatorSourceFilter _selectedOperatorSource;

    [ObservableProperty] private string _carryStatus = "";
    public string CarrySummary => $"本局携带 {_allOperators.Count(o => o.CarriedThisRun == true)} 人　·　V 阶 {_allOperators.Count(o => o.CarriedThisRun == true && o.Tier == 5)}/2　 VI 阶 {_allOperators.Count(o => o.CarriedThisRun == true && o.Tier == 6)}/2";
    public int CustomSelectionCount => _allOperators.Count(o => o.IsCustom && o.IsSelectedCustom);

    /// <summary>Show all non-rotated custom candidates in the codex (without affecting planner/pool availability).</summary>
    public bool IncludeUnselectedCustom { get; init; }

    [ObservableProperty]
    private bool _mergeCustomOperators;

    partial void OnMergeCustomOperatorsChanged(bool value)
    {
        var target = value ? OperatorSourceFilter.All : OperatorSourceFilter.Default;
        if (SelectedOperatorSource == target) ApplyFilters();
        else SelectedOperatorSource = target;
    }

    private bool MatchesSource(Operator op) => SelectedOperatorSource == OperatorSourceFilter.CustomCandidates ? op.IsCustom
        : (IncludeUnselectedCustom ? !op.IsRotatedOut : op.IsAvailableForSelection)
        && (SelectedOperatorSource == OperatorSourceFilter.All || op.IsCustom == (SelectedOperatorSource == OperatorSourceFilter.Custom));

    partial void OnSelectedOperatorSourceChanged(OperatorSourceFilter value)
    {
        LoadOperators(_allOperators, _pickerRun);
    }
    private Func<string, bool>? _isBannedCheck;
    private Func<string, bool>? _isCovenantBanned;

    // ── Filter card chips (nothing selected in a section = all) ────────────
    public ObservableCollection<FilterChip> TierChips { get; } = [];
    public ObservableCollection<FilterChip> CoreChips { get; } = [];
    public ObservableCollection<FilterChip> OtherChips { get; } = [];
    public ObservableCollection<FilterChip> TraitChips { get; } = [];
    public ObservableCollection<FilterChip> TimingChips { get; } = [];

    /// <summary>Selected chips, ready to show as removable tags when their controls are hidden.</summary>
    public IReadOnlyList<FilterChip> ActiveChips =>
        TierChips.Concat(CoreChips).Concat(OtherChips).Concat(TraitChips).Concat(TimingChips).Where(c => c.IsSelected).ToList();

    public bool HasActiveChips => ActiveChips.Count > 0;

    /// <summary>Filter badge count: chips only (the 全部 / 本局可用 / 不可用 switch and search are visible on their own).</summary>
    public int ChipFilterCount => ActiveChips.Count;

    public int MatchedCount => FilteredOperators.Count;

    [ObservableProperty]
    private ObservableCollection<Operator> _filteredOperators = [];

    [ObservableProperty]
    private string _searchText = "";

    /// <summary>Selected tiers (multi-select; empty = 全部).</summary>
    public List<int> SelectedTierFilters
    {
        get => _selectedTierFilters;
        set
        {
            _selectedTierFilters = (value ?? []).Distinct().OrderBy(t => t).ToList();
            ApplyFilters();
        }
    }

    private List<int> _selectedTierFilters = [];

    public bool IndependentCovenantGroups { get; init; }
    private bool _coreCovenantMatchAll;
    private bool _otherCovenantMatchAll;

    public bool CoreCovenantMatchAll
    {
        get => _coreCovenantMatchAll;
        set => SetCovenantMatchModes(value, _otherCovenantMatchAll);
    }

    public bool OtherCovenantMatchAll
    {
        get => _otherCovenantMatchAll;
        set => SetCovenantMatchModes(_coreCovenantMatchAll, value);
    }

    public bool CovenantMatchAll
    {
        get => _coreCovenantMatchAll && _otherCovenantMatchAll;
        set => SetCovenantMatchModes(value, value);
    }

    private void SetCovenantMatchModes(bool core, bool other)
    {
        var coreChanged = _coreCovenantMatchAll != core;
        var otherChanged = _otherCovenantMatchAll != other;
        if (!coreChanged && !otherChanged) return;
        var wasAll = CovenantMatchAll;
        _coreCovenantMatchAll = core;
        _otherCovenantMatchAll = other;
        ApplyFilters();
        if (coreChanged) OnPropertyChanged(nameof(CoreCovenantMatchAll));
        if (otherChanged) OnPropertyChanged(nameof(OtherCovenantMatchAll));
        if (wasAll != CovenantMatchAll) OnPropertyChanged(nameof(CovenantMatchAll));
    }

    [ObservableProperty]
    private AvailabilityFilter _selectedAvailabilityFilter = AvailabilityFilter.All;

    private readonly HashSet<string> _selectedCoreCovenantFilters = [];
    private readonly HashSet<string> _selectedOtherCovenantFilters = [];

    [ObservableProperty]
    private IReadOnlySet<string> _highlightedCovenants = new HashSet<string>();

    [ObservableProperty]
    private bool _onlyCurrentRun;

    public bool HasRunInfo => HighlightedCovenants.Count > 0 ||
        SelectedOperatorSource is OperatorSourceFilter.Custom or OperatorSourceFilter.All && _allOperators.Any(o => o.CarriedThisRun.HasValue);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTraitFilter))]
    private string? _selectedTraitTypeFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimingFilter))]
    private string? _selectedTriggerTimingFilter;

    public bool HasTraitFilter => !string.IsNullOrEmpty(SelectedTraitTypeFilter);
    public bool HasTimingFilter => !string.IsNullOrEmpty(SelectedTriggerTimingFilter);

    public List<int?> AvailableTiers { get; private set; } = [];
    public ObservableCollection<string?> AvailableCoreCovenants { get; private set; } = [];
    public ObservableCollection<string?> AvailableOtherCovenants { get; private set; } = [];
    public List<string?> AvailableTraitTypes { get; private set; } = [];
    public List<string?> AvailableTriggerTimings { get; private set; } = [];

    /// <summary>
    /// Number of individual filter values currently applied — shown in the filter pill badge.
    /// "|" items are dimension separators produced for <see cref="ActiveFilterTags"/>.
    /// </summary>
    public int ActiveFilterCount => ActiveFilterTags.Count(t => t != "|");

    /// <summary>
    /// Individual tag strings for the active-filter summary bar.
    /// Regular tags are the filter values; "|" items are dimension separators.
    /// </summary>
    public List<string> ActiveFilterTags
    {
        get
        {
            var groups = new List<List<string>>();
            if (SelectedAvailabilityFilter != AvailabilityFilter.All)
                groups.Add([SelectedAvailabilityFilter == AvailabilityFilter.Available ? "本局可用" : "本局不可用"]);
            if (SelectedTierFilters.Count > 0)
                groups.Add([.. SelectedTierFilters.Select(TierToRoman)]);
            var allCovenants = _selectedCoreCovenantFilters.Concat(_selectedOtherCovenantFilters).Order().ToList();
            allCovenants.AddRange(_missing.Chips.Where(c => c.IsSelected).Select(c => c.Label));
            if (allCovenants.Count > 0)
                groups.Add(allCovenants);
            if (!string.IsNullOrEmpty(SelectedTraitTypeFilter))
                groups.Add([SelectedTraitTypeFilter]);
            if (!string.IsNullOrEmpty(SelectedTriggerTimingFilter))
                groups.Add([$"<{SelectedTriggerTimingFilter}>"]);

            var result = new List<string>();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0) result.Add("|");
                result.AddRange(groups[i]);
            }
            return result;
        }
    }

    private static readonly string[] _romanNumerals = ["", "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ"];
    private static string TierToRoman(int tier) =>
        tier >= 1 && tier <= 6 ? _romanNumerals[tier] : tier.ToString();

    public void LoadOperators(List<Operator> operators, BanScreenResult? pickerRun = null)
    {
        _allOperators = operators;
        _pickerRun = pickerRun;
        operators = operators.Where(MatchesSource).ToList();
        OnPropertyChanged(nameof(CustomSelectionCount));
        OnPropertyChanged(nameof(CarrySummary));
        OnPropertyChanged(nameof(HasRunInfo));

        AvailableTiers = [null, .. operators.Where(o => o.Tier > 0).Select(o => o.Tier).Union(_selectedTierFilters).Order().Cast<int?>()];

        var coreSet = operators
            .SelectMany(o => o.CoreCovenants)
            .Where(c => !string.IsNullOrEmpty(c))
            .ToHashSet();
        var coreChoices = pickerRun is null ? coreSet.Where(c => !OnlyCurrentRun || HighlightedCovenants.Count == 0 || HighlightedCovenants.Contains(c))
            : pickerRun.CoreCovenants.Where(c => !c.IsBanned).Select(c => c.Name);
        var extraChoices = pickerRun is null ? operators.SelectMany(o => o.AdditionalCovenants)
            .Where(c => !string.IsNullOrEmpty(c) && !coreSet.Contains(c) && (!OnlyCurrentRun || !_missingCovenants.Contains(c)))
            : pickerRun.AdditionalCovenants.Select(c => c.Name);
        AvailableCoreCovenants = ["", .. coreChoices.Union(_selectedCoreCovenantFilters).Order()];
        AvailableOtherCovenants = ["", .. extraChoices.Union(_selectedOtherCovenantFilters).Order()];

        AvailableTraitTypes = [null, .. operators
            .SelectMany(o => o.Normal.Traits.Select(t => t.TraitType)
                .Concat(o.Elite.Traits.Select(t => t.TraitType)))
            .Append(SelectedTraitTypeFilter)
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct().Order()];

        var timingRegex = new Regex(@"<([^>]+)>");
        AvailableTriggerTimings = [null, .. operators
            .SelectMany(o => o.Normal.Traits.Select(t => t.TraitDescription)
                .Concat(o.Elite.Traits.Select(t => t.TraitDescription)))
            .SelectMany(desc => timingRegex.Matches(desc).Select(m => m.Groups[1].Value))
            .Append(SelectedTriggerTimingFilter).Where(t => !string.IsNullOrEmpty(t))
            .Distinct().Order()];

        BuildChips();

        OnPropertyChanged(nameof(AvailableTiers));
        OnPropertyChanged(nameof(AvailableCoreCovenants));
        OnPropertyChanged(nameof(AvailableOtherCovenants));
        OnPropertyChanged(nameof(AvailableTraitTypes));
        OnPropertyChanged(nameof(AvailableTriggerTimings));

        ApplyFilters();
    }

    public void SetBanChecker(Func<string, bool> checker)
    {
        _isBannedCheck = checker;
        RefreshChipCounts();
        ApplyFilters();
    }

    /// <summary>Which covenants this run's info screen banned (for the chips' ban state).</summary>
    public void SetCovenantBanChecker(Func<string, bool> checker)
    {
        _isCovenantBanned = checker;
        RefreshChipCounts();
    }

    /// <summary>
    /// Called when the ban set changes externally (e.g. new bans detected or bans cleared).
    /// Re-runs the filter so the operator list reflects the updated ban state.
    /// </summary>
    public void NotifyBansChanged()
    {
        RefreshChipCounts();
        ApplyFilters();
    }

    private static readonly string[] RomanLabels = ["", "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ"];

    private void BuildChips()
    {
        static void Fill(ObservableCollection<FilterChip> target, IEnumerable<FilterChip> chips)
        {
            target.Clear();
            foreach (var chip in chips) target.Add(chip);
        }
        Fill(TierChips, (SelectedOperatorSource == OperatorSourceFilter.Custom ? Enumerable.Range(1, 6) : AvailableTiers.OfType<int>()).Select(t =>
            new FilterChip(FilterChipKind.Tier, t.ToString(), t is >= 1 and <= 6 ? RomanLabels[t] : t.ToString(), OnChipToggled)));
        Fill(CoreChips, AvailableCoreCovenants.Where(c => !string.IsNullOrEmpty(c))
            .Select(c => new FilterChip(FilterChipKind.CoreCovenant, c!, c!, OnChipToggled)));
        Fill(OtherChips, AvailableOtherCovenants.Where(c => !string.IsNullOrEmpty(c))
            .Select(c => new FilterChip(FilterChipKind.OtherCovenant, c!, c!, OnChipToggled)));
        CoreChips.Add(_missing.Core);
        OtherChips.Add(_missing.Additional);
        Fill(TraitChips, AvailableTraitTypes.Where(c => !string.IsNullOrEmpty(c))
            .Select(c => new FilterChip(FilterChipKind.TraitType, c!, c!, OnChipToggled)));
        Fill(TimingChips, AvailableTriggerTimings.Where(c => !string.IsNullOrEmpty(c))
            .Select(c => new FilterChip(FilterChipKind.TriggerTiming, c!, c!, OnChipToggled)));
        foreach (var chip in CoreChips.Concat(OtherChips)) chip.IsHighlighted = HighlightedCovenants.Contains(chip.Value);
        RefreshChipCounts();
    }

    /// <summary>Covenant chips count the holders usable this run; trait chips count all operators having them.</summary>
    private void RefreshChipCounts()
    {
        bool Usable(Operator o) => MatchesSource(o) && _isBannedCheck?.Invoke(o.Name) != true;
        foreach (var chip in TierChips) chip.Count = _allOperators.Count(o => MatchesSource(o) && o.Tier == int.Parse(chip.Value) && !o.IsTierPending);
        foreach (var chip in CoreChips.Where(c => c != _missing.Core))
        {
            chip.Count = _allOperators.Count(o => o.CoreCovenants.Contains(chip.Value) && Usable(o));
            chip.Ban = _isCovenantBanned?.Invoke(chip.Value) == true ? FilterChipBan.Reduced : FilterChipBan.None;
        }
        foreach (var chip in OtherChips.Where(c => c != _missing.Additional))
        {
            chip.Count = _allOperators.Count(o => o.AdditionalCovenants.Contains(chip.Value) && Usable(o));
            chip.Ban = _isCovenantBanned?.Invoke(chip.Value) == true ? FilterChipBan.Reduced : FilterChipBan.None;
        }
        foreach (var chip in TraitChips)
            chip.Count = _allOperators.Count(o => MatchesSource(o) && o.Normal.Traits.Concat(o.Elite.Traits).Any(t => t.TraitType == chip.Value));
        foreach (var chip in TimingChips)
        {
            var tag = $"<{chip.Value}>";
            chip.Count = _allOperators.Count(o => MatchesSource(o) && o.Normal.Traits.Concat(o.Elite.Traits).Any(t => t.TraitDescription.Contains(tag)));
        }
    }

    private void OnChipToggled(FilterChip chip)
    {
        switch (chip.Kind)
        {
            case FilterChipKind.Tier:
                _selectedTierFilters = TierChips.Where(c => c.IsSelected).Select(c => int.Parse(c.Value)).Order().ToList();
                break;
            case FilterChipKind.CoreCovenant:
                SelectCovenant(chip, _missing.Core, _selectedCoreCovenantFilters);
                break;
            case FilterChipKind.OtherCovenant:
                SelectCovenant(chip, _missing.Additional, _selectedOtherCovenantFilters);
                break;
            case FilterChipKind.TraitType:
                // single choice: picking one releases the others
                SelectedTraitTypeFilter = chip.IsSelected ? chip.Value : null; // re-runs the filter
                return;
            case FilterChipKind.TriggerTiming:
                SelectedTriggerTimingFilter = chip.IsSelected ? chip.Value : null;
                return;
        }
        ApplyFilters();
    }

    private static void SelectCovenant(FilterChip chip, FilterChip missing, HashSet<string> selected)
    {
        if (chip == missing)
        {
            if (chip.IsSelected) selected.Clear();
        }
        else if (chip.IsSelected)
        {
            missing.SetSelected(false);
            selected.Add(chip.Value);
        }
        else selected.Remove(chip.Value);
    }

    /// <summary>Mirrors the filter state onto the chips (after external changes such as 重置 or the planner).</summary>
    private void SyncChips()
    {
        foreach (var c in TierChips) c.SetSelected(int.TryParse(c.Value, out var t) && _selectedTierFilters.Contains(t));
        foreach (var c in CoreChips.Where(c => c != _missing.Core)) c.SetSelected(_selectedCoreCovenantFilters.Contains(c.Value));
        foreach (var c in OtherChips.Where(c => c != _missing.Additional)) c.SetSelected(_selectedOtherCovenantFilters.Contains(c.Value));
        foreach (var c in TraitChips) c.SetSelected(c.Value == SelectedTraitTypeFilter);
        foreach (var c in TimingChips) c.SetSelected(c.Value == SelectedTriggerTimingFilter);
    }

    /// <summary>Removes one condition (the ✕ on a collapsed tag).</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void RemoveChip(FilterChip chip) => chip.IsSelected = false;

    private IReadOnlySet<string> _missingCovenants = new HashSet<string>();

    public void SetAvailableCovenants(IEnumerable<string> names, IReadOnlySet<string>? missing = null)
    {
        _missingCovenants = missing ?? new HashSet<string>();
        HighlightedCovenants = names.ToHashSet(StringComparer.Ordinal);
    }

    public void ClearCovenantHighlights()
        => SetAvailableCovenants([]);

    partial void OnHighlightedCovenantsChanged(IReadOnlySet<string> value)
    {
        if (value.Count == 0) OnlyCurrentRun = false;
        OnPropertyChanged(nameof(HasRunInfo));
        RefreshCovenantChoices();
        foreach (var chip in CoreChips.Concat(OtherChips)) chip.IsHighlighted = value.Contains(chip.Value);
    }

    partial void OnOnlyCurrentRunChanged(bool value) => RefreshCovenantChoices();

    private void RefreshCovenantChoices()
    {
        var core = _allOperators.Where(MatchesSource).SelectMany(o => o.CoreCovenants).Where(c => c.Length > 0).ToHashSet();
        var other = _allOperators.Where(MatchesSource).SelectMany(o => o.AdditionalCovenants).Where(c => c.Length > 0 && !core.Contains(c));
        UpdateChoices(AvailableCoreCovenants, ["", .. core.Where(c => !OnlyCurrentRun || HighlightedCovenants.Contains(c)).Order()]);
        UpdateChoices(AvailableOtherCovenants, ["", .. other.Where(c => !OnlyCurrentRun || !_missingCovenants.Contains(c)).Distinct().Order()]);
        _selectedCoreCovenantFilters.RemoveWhere(c => !AvailableCoreCovenants.Contains(c));
        _selectedOtherCovenantFilters.RemoveWhere(c => !AvailableOtherCovenants.Contains(c));
        // 只看本局: the covenant chips follow the choices, keeping existing chips (and their state) in place
        SyncCovenantChips(CoreChips, AvailableCoreCovenants, FilterChipKind.CoreCovenant);
        SyncCovenantChips(OtherChips, AvailableOtherCovenants, FilterChipKind.OtherCovenant);
        RefreshChipCounts();
        ApplyFilters();
    }

    private void SyncCovenantChips(ObservableCollection<FilterChip> chips, IEnumerable<string?> choices, FilterChipKind kind)
    {
        var wanted = choices.Where(c => !string.IsNullOrEmpty(c)).Select(c => c!).ToList();
        var missing = kind == FilterChipKind.CoreCovenant ? _missing.Core : _missing.Additional;
        foreach (var chip in chips.Where(c => c != missing && !wanted.Contains(c.Value)).ToList()) chips.Remove(chip);
        for (var i = 0; i < wanted.Count; i++)
        {
            var index = chips.ToList().FindIndex(c => c.Value == wanted[i]);
            if (index < 0)
                chips.Insert(i, new FilterChip(kind, wanted[i], wanted[i], OnChipToggled) { IsHighlighted = HighlightedCovenants.Contains(wanted[i]) });
            else if (index != i) chips.Move(index, i);
        }
    }

    private static void UpdateChoices(ObservableCollection<string?> choices, List<string?> wanted)
    {
        foreach (var item in choices.Where(c => !wanted.Contains(c)).ToList()) choices.Remove(item);
        for (var i = 0; i < wanted.Count; i++)
        {
            var oldIndex = choices.IndexOf(wanted[i]);
            if (oldIndex < 0) choices.Insert(i, wanted[i]);
            else if (oldIndex != i) choices.Move(oldIndex, i);
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilters();
    partial void OnSelectedTraitTypeFilterChanged(string? value) => ApplyFilters();
    partial void OnSelectedTriggerTimingFilterChanged(string? value) => ApplyFilters();
    partial void OnSelectedAvailabilityFilterChanged(AvailabilityFilter value) => ApplyFilters();

    public void SetCoreCovenantFilters(IEnumerable<string> covenants)
    {
        _missing.Core.SetSelected(false);
        _selectedCoreCovenantFilters.Clear();
        foreach (var c in covenants)
            _selectedCoreCovenantFilters.Add(c);
        ApplyFilters();
    }

    public void SetOtherCovenantFilters(IEnumerable<string> covenants)
    {
        _missing.Additional.SetSelected(false);
        _selectedOtherCovenantFilters.Clear();
        foreach (var c in covenants)
            _selectedOtherCovenantFilters.Add(c);
        ApplyFilters();
    }

    private static bool MatchesGroup(List<string> bonds, HashSet<string> selected, bool all, bool missing) =>
        missing ? bonds.Count == 0 : selected.Count == 0 || (all ? selected.IsSubsetOf(bonds) : selected.Overlaps(bonds));

    private void ApplyFilters()
    {
        var filtered = _allOperators.Where(MatchesSource);
        if (OnlyCurrentRun && SelectedOperatorSource == OperatorSourceFilter.Custom)
            filtered = filtered.Where(o => o.CarriedThisRun != false && (!IncludeUnselectedCustom || o.IsAvailableForSelection));
        else if (OnlyCurrentRun && SelectedOperatorSource == OperatorSourceFilter.All && IncludeUnselectedCustom)
            filtered = filtered.Where(o => !o.IsCustom || (o.IsAvailableForSelection && o.CarriedThisRun != false));
        if (OnlyCurrentRun && _missingCovenants.Count > 0)
            filtered = filtered.Where(o => !CovenantBanRules.HasMissingCovenant(o, _missingCovenants));

        if ((OnlyCurrentRun || SelectedAvailabilityFilter != AvailabilityFilter.All) && _isBannedCheck != null)
        {
            filtered = SelectedAvailabilityFilter == AvailabilityFilter.Unavailable
                ? filtered.Where(o => _isBannedCheck(o.Name))
                : filtered.Where(o => !_isBannedCheck(o.Name));
        }

        if (SelectedTierFilters.Count > 0)
        {
            var tiers = SelectedTierFilters;
            filtered = filtered.Where(o => !o.IsTierPending && tiers.Contains(o.Tier));
        }

        if (!string.IsNullOrEmpty(SelectedTraitTypeFilter))
            filtered = filtered.Where(o =>
                o.Normal.Traits.Any(t => t.TraitType == SelectedTraitTypeFilter) ||
                o.Elite.Traits.Any(t => t.TraitType == SelectedTraitTypeFilter));

        if (!string.IsNullOrEmpty(SelectedTriggerTimingFilter))
        {
            var tag = $"<{SelectedTriggerTimingFilter}>";
            filtered = filtered.Where(o =>
                o.Normal.Traits.Any(t => t.TraitDescription.Contains(tag)) ||
                o.Elite.Traits.Any(t => t.TraitDescription.Contains(tag)));
        }

        if (!string.IsNullOrEmpty(SearchText))
            filtered = filtered.Where(o => SearchMatch.Matches(SearchText, o.Name));

        var matches = new List<Operator>();
        bool anyAcrossGroups = !CoreCovenantMatchAll && !OtherCovenantMatchAll && !IndependentCovenantGroups;
        bool hasCore = _missing.Core.IsSelected || _selectedCoreCovenantFilters.Count > 0;
        bool hasAdditional = _missing.Additional.IsSelected || _selectedOtherCovenantFilters.Count > 0;
        int noCore = 0, noAdditional = 0;
        foreach (var op in filtered)
        {
            bool core = MatchesGroup(op.CoreCovenants, _selectedCoreCovenantFilters, CoreCovenantMatchAll, _missing.Core.IsSelected);
            bool additional = MatchesGroup(op.AdditionalCovenants, _selectedOtherCovenantFilters, OtherCovenantMatchAll, _missing.Additional.IsSelected);
            if ((anyAcrossGroups || additional) && op.CoreCovenants.Count == 0) noCore++;
            if ((anyAcrossGroups || core) && op.AdditionalCovenants.Count == 0) noAdditional++;
            if (anyAcrossGroups && hasCore && hasAdditional ? core || additional : core && additional) matches.Add(op);
        }
        _missing.Core.Count = noCore;
        _missing.Additional.Count = noAdditional;
        if (IncludeUnselectedCustom && SelectedOperatorSource == OperatorSourceFilter.Custom)
            matches = [.. matches.OrderByDescending(o => o.IsSelectedCustom)];
        SyncList(FilteredOperators, matches);
        SyncChips();
        OnPropertyChanged(nameof(ActiveChips));
        OnPropertyChanged(nameof(HasActiveChips));
        OnPropertyChanged(nameof(ChipFilterCount));
        OnPropertyChanged(nameof(MatchedCount));
        OnPropertyChanged(nameof(ActiveFilterTags));
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(EmptyListMessage));
    }

    /// <summary>
    /// Updates the shown list in place: only operators that leave or join are removed / inserted, so switching
    /// 全部 / 本局可用 / 不可用 keeps every unchanged row (and its rendered card) instead of rebuilding the list.
    /// </summary>
    internal static void SyncList<T>(ObservableCollection<T> target, IReadOnlyList<T> wanted) where T : class
    {
        var keep = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], wanted[i])) continue;
            var at = -1;
            for (var j = i + 1; j < target.Count; j++)
                if (ReferenceEquals(target[j], wanted[i])) { at = j; break; }
            if (at >= 0) target.Move(at, i);
            else target.Insert(i, wanted[i]);
        }
        while (target.Count > wanted.Count) target.RemoveAt(target.Count - 1);
    }

    /// <summary>提示文案：勾选「同时选中」而结果为空时，说明是“同时满足”导致的。</summary>
    public string EmptyListMessage => !IncludeUnselectedCustom && SelectedOperatorSource == OperatorSourceFilter.Custom && CustomSelectionCount == 0
        ? "还未选择自选干员"
        : CoreCovenantMatchAll || OtherCovenantMatchAll
            ? "没有同时满足所选条件的干员"
            : "没有符合条件的干员";

    /// <summary>把全部筛选恢复为默认（各行回到“全部”、搜索清空、同时选中取消）。可用盟约高亮不属于筛选，保持不动。</summary>
    public void ResetFilters()
    {
        SearchText = "";
        SelectedAvailabilityFilter = AvailabilityFilter.All;
        _selectedTierFilters = [];
        _missing.Clear();
        _selectedCoreCovenantFilters.Clear();
        _selectedOtherCovenantFilters.Clear();
        SelectedTraitTypeFilter = null;
        SelectedTriggerTimingFilter = null;
        CovenantMatchAll = false;
        ApplyFilters();
    }
}
