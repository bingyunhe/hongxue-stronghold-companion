namespace HongxueCompanion.Core.Models;

/// <summary>
/// One stage of a route. A terminal at level <see cref="TerminalLevel"/> only offers operators up to
/// tier <see cref="MaxTier"/>; up to <see cref="TripleSlots"/> operators one tier higher can come from 三连.
/// </summary>
public sealed record RouteStageDefinition(string Name, int TerminalLevel, int MaxTier, int TripleSlots, int People)
{
    /// <summary>
    /// A stacking lineup (后期, six-terminal 叠层): keeps the 成型阵容 covenants active and fields as many stackers for them as
    /// possible; swapped for the boss lineup before the boss fight. Its people count follows the 成型阵容 lineup.
    /// </summary>
    public bool Stacking { get; init; }

    /// <summary>
    /// 自动规划 “先小后大”: the stage builds these 小盟约 instead of the route's goals (the 本家 waits for the
    /// terminal level that offers its stackers) and does not pursue other core covenants. Null = the route's
    /// goals; an empty list = whichever 小盟约 are strongest. Ignored by a <see cref="Stacking"/> stage.
    /// </summary>
    public IReadOnlyList<PlannerGoal>? SmallGoals { get; init; }

    /// <summary>
    /// Covenants the stage has to reach as far as its shop allows (自动规划: the 本家 in every 先大后小 stage and
    /// in the 成型 stage of 先小后大). A missing member weighs more than any stacker or 小盟约.
    /// Ignored by a <see cref="Stacking"/> stage, which already holds the route's goals at their planned counts.
    /// </summary>
    public IReadOnlyList<PlannerGoal> Required { get; init; } = [];

    /// <summary>
    /// Default stages, modelled on the common “公式化运营” guides: 开局 → 前期 → 中期 (四本对对碰) → 后期 (六本叠层) → 成型阵容.
    /// 成型阵容 (the boss lineup) is the chosen final lineup itself and is not part of this list.
    /// </summary>
    public static IReadOnlyList<RouteStageDefinition> Defaults { get; } =
    [
        new("开局", 2, 2, 1, 6),
        new("前期", 3, 3, 1, 8),
        new("中期", 4, 4, 2, 8),
        new("后期", 6, 6, 0, 8) { Stacking = true },
    ];
}

/// <summary>Stage names saved by earlier versions (tracking entries keep the names of the stages that used them).</summary>
public static class RouteStageNames
{
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.Ordinal)
    {
        ["四本对对碰"] = "中期",
        ["六本叠层"] = "后期",
    };

    /// <summary>“开局 · 四本对对碰 · 六本叠层” → “开局 · 中期 · 后期” (the old separate 中期 merges into 中期).</summary>
    public static string Normalize(string stages)
    {
        if (string.IsNullOrEmpty(stages)) return stages;
        var names = stages.Split(" · ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => Renamed.GetValueOrDefault(n, n)).Distinct(StringComparer.Ordinal);
        return string.Join(" · ", names);
    }
}

public sealed class RouteRequest
{
    /// <summary>The 成型阵容 lineup the route leads to (normally a planner result).</summary>
    public required PlannedLineup Final { get; init; }
    public IReadOnlySet<string> MissingCovenants { get; init; } = new HashSet<string>();
    public IReadOnlyList<PlannerGoal> Goals { get; init; } = [];
    public IReadOnlySet<string> BannedCovenants { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> BannedOperators { get; init; } = new HashSet<string>();
    public bool ExcludeMixedBannedOperators { get; init; } = true;
    public IReadOnlyList<RouteStageDefinition> Stages { get; init; } = RouteStageDefinition.Defaults;
}

public enum RouteOperatorRole
{
    /// <summary>Stays until 成型阵容 (part of the final lineup).</summary>
    Final,
    /// <summary>Only used on the way; replaced before 成型阵容.</summary>
    Transition,
}

public sealed record RouteOperator(string Name, int Tier, string IconPath, RouteOperatorRole Role)
{
    /// <summary>Tier above what this stage's terminal offers: obtained by 三连.</summary>
    public bool ViaTriple { get; init; }
    /// <summary>Not in the previous stage.</summary>
    public bool IsNew { get; init; }
    /// <summary>Planned transformation (成型阵容 only).</summary>
    public string? TransformedCovenant { get; init; }
    public IReadOnlyList<string> Covenants { get; init; } = [];
    public bool IsTank { get; init; }
    public bool IsHealer { get; init; }
    public bool IsStacker { get; init; }
}

/// <summary>Count of one covenant in a stage. <see cref="Level"/>: 0 = not active, 1 = Ⅰ, 2 = Ⅱ (by people count).</summary>
public sealed record RouteCovenantStatus(string Name, int Count, int Target, int Level, bool IsGoal, bool IsCore);

/// <summary>Strength and role check of one stage. <see cref="Points"/>: core 3 = 2, core 6 = 4, additional Ⅰ = 1, Ⅱ = 3.</summary>
public sealed record RouteStageSummary(int Points, int Tanks, int Healers, bool HealingCovenant, int Stackers,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Estimated layers per round stacked on covenants the 成型阵容 lineup activates.</summary>
    public double FinalLayers { get; init; }
    /// <summary>Per operator: estimated layers per round on 成型阵容 covenants (stackers and amplifiers only).</summary>
    public IReadOnlyDictionary<string, double> OperatorLayers { get; init; } = new Dictionary<string, double>();
}

public sealed record RouteStage(RouteStageDefinition Definition, IReadOnlyList<RouteOperator> Operators,
    IReadOnlyList<RouteCovenantStatus> Covenants)
{
    public RouteStageSummary Summary { get; init; } = new(0, 0, 0, false, 0, []);
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<CovenantPlaceholder> Placeholders { get; init; } = [];
    /// <summary>Operators of the previous stage that are no longer used here.</summary>
    public IReadOnlyList<string> Removed { get; init; } = [];
    public bool IsFinal { get; init; }
}

public sealed class PlannedRoute
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool TrackAllPlaceholders { get; init; }

    public IReadOnlyList<RouteStage> Stages { get; init; } = [];

    /// <summary>
    /// Terminal level from which a stage is behind the player: the first higher terminal level of a later stage
    /// (开局 → 3, 前期 → 4, 中期 → 6). 0 = never (后期, 成型阵容).
    /// </summary>
    public int ExpiresAt(int stageIndex)
    {
        var stage = Stages[stageIndex];
        if (stage.IsFinal) return 0;
        var own = stage.Definition.TerminalLevel;
        var later = Stages.Skip(stageIndex + 1).Select(s => s.Definition.TerminalLevel).Where(t => t > own).ToList();
        return later.Count == 0 ? 0 : later.Min();
    }

    public bool IsPast(int stageIndex, int terminalLevel)
        => ExpiresAt(stageIndex) is var at and > 0 && terminalLevel >= at;
}
