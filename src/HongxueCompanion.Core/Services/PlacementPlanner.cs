using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record PlacementOptions
{
    /// <summary>Operators on the field (8 unless the player says 9).</summary>
    public int FieldCount { get; init; } = 8;
    public PlacementMode Mode { get; init; } = PlacementMode.Balanced;
    /// <summary>Operators the player fixed by hand.</summary>
    public IReadOnlyDictionary<string, PlacementPin> Pins { get; init; } = new Dictionary<string, PlacementPin>();
    public IReadOnlySet<string>? PreferredMembers { get; init; }
    public IReadOnlyDictionary<string, LivePlacement> Live { get; init; } = new Dictionary<string, LivePlacement>();
    public bool MinimizeMoves { get; init; }
    public int Seed { get; init; } = 1;
    public int Iterations { get; init; } = 5000;
    public int Restarts { get; init; } = 5;
    /// <summary>Reference trace: 0 when unknown, 1–13 ordinary, 14 final assault, 15 hidden boss.</summary>
    public int WaveRound { get; init; }
    public string? BossName { get; init; }
    public GarrisonRoundRouteMatch? RoundRoutes { get; init; }

    public double StackWeight => Mode switch
    {
        PlacementMode.Combat => 0.25,
        PlacementMode.Stacking => 2.5,
        _ => 1.0,
    };
}

/// <summary>
/// Picks which operators of the pool go on the field and where they stand, by simulated annealing over a
/// hand-tuned score. Ported from the positioning prototype; the weights are estimates, not game numbers:
/// <list type="bullet">
/// <item>Each route's block point is the first operator on it. Tanks belong there, melee damage dealers right
/// behind (they also refill the line), ranged operators and healers further back. The lower route gets about
/// twice the enemies of the upper one.</item>
/// <item>Damage is the time enemies spend in an operator's range, weighted towards the block point and the
/// 1–2 cells in front of it, times how much the operator gains from damage buffs.</item>
/// <item>Tiles that buff enemies (红地板, 蓝箭头) buff them whenever they walk over, so the defence line
/// should be in front of those cells; 沼泽 slows both sides, so operators avoid standing on it.</item>
/// <item>Stacking from positional traits (身前 / 身后一格, 周围四格 / 八格, 同一行, 攻击范围内), worth more the
/// more the stacked covenant's stat helps the lineup.</item>
/// </list>
/// 阿戈尔's devour and the snow map's stealth cells are not modelled.
/// </summary>
public sealed partial class PlacementPlanner : IPlacementPlanService
{
    public PlacementPlan Plan(PlacementPlanRequest request, CancellationToken cancellation) =>
        Plan(request.Map, request.Pool, request.Options, cancellation);

    private readonly IReadOnlyDictionary<string, Operator> _operators;
    private readonly IReadOnlyDictionary<string, CovenantInfo> _covenants;
    private readonly IPlacementSampleProvider _samples;

    public PlacementPlanner(IReadOnlyDictionary<string, Operator> operators, IEnumerable<CovenantInfo> covenants)
        : this(operators, covenants, PlacementSampleProvider.Builtin)
    {
    }

    public PlacementPlanner(IReadOnlyDictionary<string, Operator> operators, IEnumerable<CovenantInfo> covenants,
        IPlacementSampleProvider samples)
    {
        _samples = samples;
        _operators = operators;
        _covenants = covenants.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>Operators the planner can use (they need class, block and range data).</summary>
    public bool CanPlace(string name) =>
        _operators.TryGetValue(name, out var op) && op.Profile is { } p && p.NormalRange?.BaseRange is not null;

    public bool IsMelee(string name) => _operators.TryGetValue(name, out var op) && op.Profile?.IsMelee == true;

    /// <summary>Chooses the field operators from <paramref name="pool"/> and arranges them.</summary>
    public PlacementPlan Plan(GarrisonMap map, IReadOnlyList<PlacementCandidate> pool, PlacementOptions options,
        CancellationToken cancel = default)
    {
        var job = new Job(this, map, pool, options);
        var best = job.Solve(cancel);
        return job.Explain(best);
    }

    /// <summary>Scores a given arrangement (e.g. after the player dragged someone), without moving anyone.</summary>
    public PlacementPlan Evaluate(GarrisonMap map, IReadOnlyList<PlacementCandidate> pool,
        IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)> placement, PlacementOptions options)
    {
        var job = new Job(this, map, pool, options);
        return job.Explain(job.Normalise(placement));
    }

    /// <summary>The best other cells for <paramref name="name"/> with everyone else where they are.</summary>
    public IReadOnlyList<PlacementAlternative> Alternatives(GarrisonMap map, IReadOnlyList<PlacementCandidate> pool,
        IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)> placement, string name, PlacementOptions options,
        int count = 2)
    {
        var job = new Job(this, map, pool, options);
        var pl = job.Normalise(placement);
        if (!pl.TryGetValue(name, out var here)) return [];
        double current = job.LayoutScore(pl);
        var occupied = pl.Where(kv => kv.Key != name).Select(kv => kv.Value.Cell).ToHashSet();
        var result = new List<PlacementAlternative>();
        foreach (var cell in job.Board.Deployable)
        {
            if (cell == here.Cell || occupied.Contains(cell) || !job.Board.Legal(job.Info[name], cell)) continue;
            (double Score, Facing Facing) best = (double.MinValue, Facing.Right);
            foreach (var f in Faces)
            {
                pl[name] = (cell, f);
                double s = job.LayoutScore(pl);
                if (s > best.Score) best = (s, f);
            }
            pl[name] = (cell, best.Facing);
            var notes = job.NotesFor(pl, name);
            result.Add(new PlacementAlternative(cell, best.Facing, Math.Round(best.Score - current, 1),
                notes.FirstOrDefault() ?? PlacementCells.FacingText(best.Facing)));
        }
        pl[name] = here;
        return [.. result.OrderByDescending(a => a.Delta).Take(count)];
    }
}
