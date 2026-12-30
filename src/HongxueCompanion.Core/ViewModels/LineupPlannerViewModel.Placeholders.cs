using CommunityToolkit.Mvvm.ComponentModel;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.ViewModels;

public sealed record PlaceholderOption(string? Name, string Text)
{
    public bool IsReset => Name is null;
    public string DisplayName => Name ?? Text;
    public string IconPath { get; init; } = "";
    public int Tier { get; init; }
    public bool IsOwned { get; init; }
    public bool IsCustom { get; init; }
    public bool IsTriple { get; init; }
}

public sealed class PlannerPlaceholderItem(CovenantPlaceholder slot, IReadOnlyDictionary<string, Operator> operators,
    IReadOnlySet<string>? owned, int? maxTier) : ObservableObject
{
    public CovenantPlaceholder Slot { get; } = slot;
    public int Columns => Slot.Candidates.Count >= 9 ? 2 : 1;
    public PlaceholderOption? ResetOption { get; } = slot.IsSelected ? new(null, "恢复占位") : null;
    public string ShortName => Slot.RequiredCovenant is { Length: > 2 } name ? name[..2] : Slot.RequiredCovenant ?? "补位";
    public string Title => Slot.IsSelected ? Slot.Representative : Slot.Label;
    public string Caption => Slot.IsSelected ? "已选 · 改选" : $"{Slot.Candidates.Count} 可选";
    public string Summary => Slot.IsSelected ? $"{Slot.Label}   已选 {Slot.Representative}" : $"{Slot.Label}   默认 {Slot.Representative}";
    public IEnumerable<PlaceholderOption> Options
    {
        get
        {
            if (ResetOption != null) yield return ResetOption;
            foreach (var option in CandidateOptions) yield return option;
        }
    }

    public IEnumerable<PlaceholderOption> CandidateOptions
    {
        get
        {
            foreach (var name in Slot.Candidates)
            {
                var op = operators[name];
                var triple = op.Tier > maxTier;
                var held = owned?.Contains(name) == true;
                var text = $"{op.Tier} 阶  {name}";
                if (op.IsCustom) text += " · 自选";
                if (triple) text += " · 三连";
                if (held) text += " · 已持有";
                yield return new(name, text)
                {
                    IconPath = op.IconPath, Tier = op.Tier, IsOwned = held, IsCustom = op.IsCustom, IsTriple = triple
                };
            }
        }
    }

    internal void RefreshOwned(IReadOnlySet<string>? current)
    {
        owned = current;
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(CandidateOptions));
    }

    // 先排骨架，再按槽位顺序排方块或手选头像，改选时保持原位置。
    internal static IReadOnlyList<object> Formation<T>(IReadOnlyList<T> members,
        IReadOnlyList<PlannerPlaceholderItem> slots, Func<T, string> name) where T : class =>
    [
        .. members.Where(o => !slots.Any(p => p.Slot.Representative == name(o))),
        .. slots.Select(p => p.Slot.IsSelected
            ? (object)members.First(o => name(o) == p.Slot.Representative) : p)
    ];
}

public partial class LineupPlannerViewModel
{
    [ObservableProperty] private bool _trackAllPlaceholders = true;
    public bool HasRoutePlaceholders => RouteStages.Any(s => s.Placeholders.Any(p => !p.Slot.IsSelected));

    private PlannerPlaceholderItem[] BuildPlaceholders(IReadOnlyList<CovenantPlaceholder> slots, int? maxTier = null)
        => slots.Select(p => new PlannerPlaceholderItem(p, _operatorByName, _autoRunState.Owned, maxTier)).ToArray();

    public void ChoosePlaceholder(PlannerPlaceholderItem item, string? name)
    {
        var slot = item.Slot;
        if (name != null && !slot.Candidates.Contains(name) || !ShowAuto && PendingSearch is { IsCompleted: false }) return;
        if (ShowRoute)
        {
            var stage = RouteStages.FirstOrDefault(s => s.Placeholders.Contains(item));
            if (stage != null && _currentRoute != null && _savedAutoSource == null)
                ChooseStage(RouteStages.IndexOf(stage), slot, name);
            return;
        }
        if (ShowAuto)
        {
            var plan = AutoPlans.FirstOrDefault(p => p.Placeholders.Contains(item));
            if (plan == null) return;
            var final = ChangeFinal(plan.Source.Final, slot, name);
            var updated = plan.Source with { Final = final, RouteComparison = plan.Source.HasCoreSample
                ? PlannerReplayEvidence.Compare(plan.MainCovenant, final) : null };
            _unrankedCandidates = _unrankedCandidates.Select(c => ReferenceEquals(c, plan.Source) ? updated : c).ToArray();
            var replacement = BuildAutoItem(updated, plan.Rank, plan.BossNote);
            replacement.IsExpanded = plan.IsExpanded;
            AutoPlans[AutoPlans.IndexOf(plan)] = replacement;
            return;
        }
        var card = VisibleLineups.FirstOrDefault(l => l.Placeholders.Contains(item));
        if (card == null || IsBusy || _lastResult == null) return;
        var lineup = ChangeFinal(card.Source, slot, name);
        _lastResult = new PlannerResult
        {
            CandidateCount = _lastResult.CandidateCount,
            Variants = _lastResult.Variants.Select(v => v with
            {
                Lineups = v.Lineups.Select(l => ReferenceEquals(l, card.Source) ? lineup : l).ToArray()
            }).ToArray()
        };
        var next = BuildItem(lineup, card.Rank - 1);
        next.IsExpanded = card.IsExpanded;
        next.RefreshSubstitutions(_operatorByName, _autoRunState);
        VisibleLineups[VisibleLineups.IndexOf(card)] = next;
    }

    private PlannedLineup ChangeFinal(PlannedLineup final, CovenantPlaceholder slot, string? name)
    {
        var choices = LineupPlaceholderReducer.Choose(final.Placeholders, slot, name);
        return _planner.UpdateMembers(final, new PlannerRequest
        {
            Goals = final.Goals, Strategy = final.Strategy, MechElite = final.MechElite,
            BannedCovenants = _banVm.BannedCovenants.ToHashSet(), MissingCovenants = _banVm.MissingCovenants.ToHashSet(),
            BannedOperators = _banVm.BannedNames.ToHashSet(), IncludeSubstitutes = !ShowAuto
        }, choices);
    }

    private void ChooseStage(int index, CovenantPlaceholder slot, string? name)
    {
        var stage = _currentRoute!.Stages[index];
        var choices = LineupPlaceholderReducer.Choose(stage.Placeholders, slot, name);
        var final = _routeItem!.Source;
        if (stage.IsFinal)
        {
            final = ChangeFinal(final with { Placeholders = stage.Placeholders }, slot, name);
            _routeItem = new PlannerLineupItem { Source = final, LineupName = _routeItem.LineupName };
        }
        var request = new RouteRequest
        {
            Final = final, Goals = _currentAutoRoute?.Candidate.Goals ?? final.Goals,
            BannedCovenants = _banVm.BannedCovenants.ToHashSet(), MissingCovenants = _banVm.MissingCovenants.ToHashSet(),
            BannedOperators = _banVm.BannedNames.ToHashSet()
        };
        _currentRoute = _pool.Routes.UpdateStage(request, _currentRoute, index, choices);
        if (_currentAutoRoute is { } plan)
        {
            var candidate = plan.Candidate with { Final = final };
            _currentAutoRoute = new AutoPlanRoute
            {
                Candidate = candidate, Style = plan.Style, Route = _currentRoute,
                Advice = _pool.Auto.Advise(_currentRoute, plan.Style, candidate, new(0, null, null))
            };
            _autoAdviceDirty = true;
        }
        for (var i = 0; i < _currentRoute.Stages.Count; i++)
        {
            var updated = BuildStageItem(_currentRoute.Stages[i], _currentRoute.ExpiresAt(i), final, _currentAutoRoute?.Advice[i]);
            updated.IsExpanded = RouteStages[i].IsExpanded;
            RouteStages[i] = updated;
            RouteSteps[i] = new() { Name = updated.ShortTitle, Stage = updated, Number = i + 1, HasLine = i + 1 < RouteStages.Count };
        }
        RefreshRouteProgress(expandCurrent: false);
        OnPropertyChanged(nameof(HasRoutePlaceholders));
        RefreshAutoAdvice();
    }
}
