using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

/// <summary>
/// Searches complete lineups (8/9 people × 0/1/2 transforms) that reach the selected covenant targets.
/// Feasible lineups are ranked by the number and level of additional covenants they activate.
/// </summary>
public sealed class LineupPlanner
{
    /// <summary>Covenants the 变形同构体 transform cannot grant.</summary>
    public static readonly IReadOnlySet<string> NoTransform = new HashSet<string> { "灵巧", "协防干员", "奇迹", "远见", "独行", "绝技", "调和" };
    /// <summary>Additional covenants whose level II is simply "3 operators".</summary>
    public static readonly IReadOnlySet<string> PeopleSecond = new HashSet<string> { "精准", "坚守", "助力", "不屈", "聚合", "奥术" };
    /// <summary>Covenants without a level II.</summary>
    public static readonly IReadOnlySet<string> NoSecond = new HashSet<string> { "独行", "调和", "协防干员" };
    /// <summary>These covenants apply in the preparation area and are not counted as lineup bonuses.</summary>
    public static readonly IReadOnlySet<string> NoAdditionalScore = new HashSet<string> { "奇迹", "投资人", "远见", "独行", "调和" };
    public const string SoloCovenant = "独行";
    public const int MaxLockedOperators = 9;
    /// <summary>Active 聚合 counts as a 奶位 like a healer.</summary>
    public const string HealingCovenant = "聚合";
    /// <summary>暴躁铁皮's own covenant.</summary>
    public const string MechCovenant = "协防干员";
    private const int MaxBranches = 48;

    private readonly IReadOnlyList<Operator> _operators;
    private readonly IReadOnlyList<CovenantInfo> _covenants;
    private readonly HashSet<string> _coreNames;

    public LineupPlanner(IEnumerable<Operator> operators, IEnumerable<CovenantInfo> covenants)
        : this(operators, covenants, PlacementSampleProvider.Builtin)
    {
    }

    public LineupPlanner(IEnumerable<Operator> operators, IEnumerable<CovenantInfo> covenants,
        IPlacementSampleProvider samples)
    {
        Samples = samples;
        _operators = [.. operators.Where(o => o.RequiredStrategyId.Length == 0)];
        _covenants = [.. covenants];
        _coreNames = _covenants.Where(c => c.BondType == "SEASON").Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
    }

    internal IPlacementSampleProvider Samples { get; }
    public IReadOnlyList<CovenantInfo> Covenants => _covenants;

    // ── Goal helpers (shared with the UI) ───────────────────────────────────

    public static bool HasSecondLevel(CovenantInfo covenant) => !NoSecond.Contains(covenant.Name);

    /// <summary>True when level II depends on stacks / elites / other conditions the planner cannot verify.</summary>
    public static bool IsSecondLevelManual(CovenantInfo covenant)
        => covenant.BondType != "SEASON" && HasSecondLevel(covenant) && !PeopleSecond.Contains(covenant.Name);

    public static PlannerGoal CreateGoal(CovenantInfo covenant, int level)
    {
        var isCore = covenant.BondType == "SEASON";
        var basic = covenant.ActivateCount ?? (isCore ? 3 : 2);
        if (level < 2 || !HasSecondLevel(covenant)) return new PlannerGoal(covenant.Name, 1, basic, false, isCore);
        if (isCore) return new PlannerGoal(covenant.Name, 2, 6, false, true);
        if (PeopleSecond.Contains(covenant.Name)) return new PlannerGoal(covenant.Name, 2, 3, false, false);
        // The planner cannot verify stack/elite conditions for these II levels,
        // so a requested II behaves as the safely verifiable I level.
        return new PlannerGoal(covenant.Name, 1, basic, false, false);
    }

    public IReadOnlySet<string> DefaultTransformAllowed(IReadOnlySet<string>? bannedCovenants = null, IReadOnlySet<string>? missingCovenants = null)
        => _covenants.Where(c => !NoTransform.Contains(c.Name) && missingCovenants?.Contains(c.Name) != true
                && (c.BondType != "SEASON" || bannedCovenants?.Contains(c.Name) != true))
            .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>Operators that cannot appear because of covenant bans (see <see cref="CovenantBanRules"/>).</summary>
    public bool IsExcludedByBans(Operator op, IReadOnlySet<string> bannedCovenants)
        => CovenantBanRules.IsExcluded(op, bannedCovenants);

    // ── Search ──────────────────────────────────────────────────────────────

    /// <summary>Backwards-compatible flat list of every lineup found.</summary>
    public IReadOnlyList<PlannedLineup> Solve(PlannerRequest request, int maxResultsPerVariant = 3, int maxNodes = 40000)
        => Plan(request, CancellationToken.None, maxResultsPerVariant, maxNodes).AllLineups.ToList();

    public PlannerResult Plan(PlannerRequest request, CancellationToken cancellationToken = default,
        int maxResultsPerVariant = 3, int maxNodes = 40000)
    {
        var pool = Candidates(request);
        var result = Search(request, pool, cancellationToken, maxResultsPerVariant, maxNodes);
        if (result.Variants.Count == 0) return result;
        return new PlannerResult
        {
            CandidateCount = result.CandidateCount,
            Variants = result.Variants.Select(v => v with
            {
                Lineups = v.Lineups.Select(l => LineupPlaceholderReducer.Reduce(l, pool, _covenants)).ToArray()
            }).ToArray()
        };
    }

    private List<Operator> Candidates(PlannerRequest request) => _operators.Where(o => o.IsAvailableForPlanning)
        .Where(o => !request.BannedOperators.Contains(o.Name) && !CovenantBanRules.HasMissingCovenant(o, request.MissingCovenants))
        .Where(o => !request.ExcludeMixedBannedOperators || !IsExcludedByBans(o, request.BannedCovenants))
        .ToList();

    internal PlannedLineup UpdateMembers(PlannedLineup lineup, PlannerRequest request,
        IReadOnlyList<CovenantPlaceholder> choices)
    {
        var pool = Candidates(request);
        var ctx = new SearchContext(this, request, pool, [], _covenants, [], 0, 0, default);
        return ctx.UpdateMembers(lineup, choices);
    }

    // Automatic planning reduces just the winner, after ranking all search alternatives.
    internal PlannerResult Search(PlannerRequest request, List<Operator> candidates, CancellationToken cancellationToken,
        int maxResultsPerVariant, int maxNodes = 40000)
    {
        if (request.Goals.Count == 0) return new PlannerResult();
        // A banned additional covenant removes coreless operators when all their additional covenants are banned; the rest can still
        // reach its activation count, so only banned core covenants are rejected as targets.
        var absent = request.Goals.FirstOrDefault(g => request.MissingCovenants.Contains(g.Name));
        if (absent is not null) return new PlannerResult { Error = $"盟约“{absent.Name}”本局未出现。" };
        var bannedGoal = request.Goals.FirstOrDefault(g => g.IsCore && request.BannedCovenants.Contains(g.Name));
        if (bannedGoal is not null) return new PlannerResult { Error = $"核心盟约“{bannedGoal.Name}”本局已被 Ban。" };
        if (request.LockedOperators.Count > MaxLockedOperators) return new PlannerResult { Error = $"必带干员不能超过 {MaxLockedOperators} 人。" };

        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < candidates.Count; i++) indexByName.TryAdd(candidates[i].Name, i);

        var missingLocked = request.LockedOperators.FirstOrDefault(n => !indexByName.ContainsKey(n));
        if (missingLocked is not null)
            return new PlannerResult { Error = $"必带干员“{missingLocked}”本局不可用（被禁用），请解除锁定。", CandidateCount = candidates.Count };

        var excess = request.LockedOperators.Select(n => candidates[indexByName[n]]).Where(o => o.IsCustom)
            .GroupBy(o => o.Tier).FirstOrDefault(g => g.Count() > 2);
        if (excess != null) return new PlannerResult { Error = $"自选{excess.Key}阶最多携带 2 人：{string.Join("、", excess.Select(o => o.Name))}" };
        var allowed = _covenants.Where(c => c.BondType != "SEASON" || !request.BannedCovenants.Contains(c.Name)).Select(c => c.Name)
            .Where(n => request.TransformAllowed.Contains(n) && !request.MissingCovenants.Contains(n) && !NoTransform.Contains(n))
            .ToList();
        // Transform targets that are not in covenant data (tests, custom data) still count.
        allowed.AddRange(request.TransformAllowed.Where(n => !allowed.Contains(n) && !request.MissingCovenants.Contains(n) && !NoTransform.Contains(n) && _covenants.All(c => c.Name != n)));

        var ctx = new SearchContext(this, request, candidates, allowed, _covenants,
            [.. request.LockedOperators.Select(n => indexByName[n])], maxResultsPerVariant, maxNodes, cancellationToken);
        var variants = new List<PlannerVariantResult>();
        foreach (var transforms in request.TransformOptions)
            foreach (var people in request.PeopleOptions)
                variants.Add(ctx.SolveVariant(people, transforms));
        return new PlannerResult { Variants = variants, CandidateCount = candidates.Count };
    }

    private long Damage(string name) => Samples.GetDamage(name)?.Normal ?? 0;

    internal PlannedLineup? BestCoreTeam(IEnumerable<PlannedLineup> teams, PlannedLineup baseline,
        IReadOnlyCollection<string> core)
    {
        if (core.Count == 0) return null;
        // Each SP8 core custom has no small covenants. Allow one level-I point per member
        // within this goal / people / transform variant, without changing the displayed score.
        return teams.Where(t => !t.MissingHealer && t.FreeSlots <= baseline.FreeSlots &&
                t.ForcedTransforms <= baseline.ForcedTransforms)
            .Select(t => (Team: t, Count: t.Operators.Count(o => core.Contains(o.Name))))
            .Where(x => x.Count > 0 && x.Team.AdditionalScore + x.Count >= baseline.AdditionalScore)
            .OrderBy(x => x.Team.ForcedTransforms).ThenBy(x => x.Team.FreeSlots)
            .ThenByDescending(x => x.Count).ThenByDescending(x => x.Team.AdditionalScore)
            .ThenByDescending(x => x.Team.Operators.Sum(o => Damage(o.Name)))
            .Select(x => x.Team).FirstOrDefault();
    }

    /// <summary>
    /// Depth-first search over native covenant holders. Transforms are not branched on: once the remaining
    /// deficits can be covered by the transforms left, <see cref="TryFinish"/> assigns them to picked operators
    /// (adding a carrier operator only when nobody picked can take one).
    /// </summary>
    private sealed class SearchContext
    {
        private readonly LineupPlanner _planner;
        private readonly PlannerRequest _request;
        private readonly List<Operator> _ops;
        private readonly IReadOnlyList<CovenantInfo> _covenants;
        private readonly HashSet<string> _coreNames;
        private readonly HashSet<string>[] _native;
        private readonly bool[] _harmony;
        private readonly List<string> _allowedOrdered;
        private readonly HashSet<string> _allowed;
        private readonly List<int> _locked;
        private readonly HashSet<int> _lockedSet;
        private readonly int[] _coreCustom;
        private readonly int _maxResults;
        private readonly int _maxNodes;
        private readonly CancellationToken _ct;
        private readonly Dictionary<string, int> _rarity;
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        /// <summary>暴躁铁皮 (takes one place): transformations it can carry (0 without the strategy).</summary>
        private readonly int _mechCap;
        /// <summary>Pith's 调和 piece (takes one place, not searched): counts like one more 调和 holder.</summary>
        private readonly int _extraHarmony;
        private readonly HashSet<string> _goalNames;
        private readonly HashSet<string> _additionalNames;
        private readonly bool _hasSoloGoal;
        // 奶位: every final lineup keeps at least one healer (or an active 聚合). Only enforced when the
        // operator data carries roles; if no lineup can have one, the search is repeated without it.
        private readonly bool[] _healer;
        private readonly bool _healerData;
        private readonly int _healingNeed;
        private bool _requireHealer;

        // per-variant state
        private int _people, _teamSize, _transforms, _nodes;
        private bool _limited;
        private List<PlannedLineup> _found = [];
        private readonly List<int> _picked = [];
        private readonly bool[] _used;
        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private static readonly IReadOnlyDictionary<int, string> NoTransforms = new Dictionary<int, string>();

        public SearchContext(LineupPlanner planner, PlannerRequest request, List<Operator> ops, List<string> allowed,
            IReadOnlyList<CovenantInfo> covenants,
            List<int> locked, int maxResults, int maxNodes, CancellationToken ct)
        {
            _planner = planner;
            _request = request; _ops = ops; _covenants = covenants; _coreNames = covenants
                .Where(c => c.BondType == "SEASON").Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            _allowedOrdered = allowed; _allowed = [.. allowed];
            _locked = locked; _lockedSet = [.. locked]; _maxResults = maxResults; _maxNodes = maxNodes; _ct = ct;
            _coreCustom = request.Goals.Where(g => g.IsCore)
                .SelectMany(g => BossCovenantRanking.CoreCustomOperators(g.Name)
                    .Select(name => ops.FindIndex(o => o.IsCustom && o.Name == name && o.CoreCovenants.Contains(g.Name))))
                .Where(i => i >= 0 && !_lockedSet.Contains(i) && locked.Count(j => ops[j].IsCustom && ops[j].Tier == ops[i].Tier) < 2)
                .OrderByDescending(i => _planner.Damage(ops[i].Name)).ToArray();
            _native = ops.Select(o => o.CoreCovenants.Concat(o.AdditionalCovenants).ToHashSet(StringComparer.Ordinal)).ToArray();
            _harmony = _native.Select(c => c.Contains(CovenantCalculator.HarmonyCovenant)).ToArray();
            _used = new bool[ops.Count];
            _rarity = request.Goals.ToDictionary(g => g.Name, g => _native.Count(n => n.Contains(g.Name)));
            _goalNames = request.Goals.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
            _additionalNames = _covenantNames.Where(n => !_goalNames.Contains(n)
                && !_coreNames.Contains(n) && !NoAdditionalScore.Contains(n)).ToHashSet(StringComparer.Ordinal);
            _hasSoloGoal = request.Goals.Any(g => g.Name == SoloCovenant);
            _healer = ops.Select(o => o.Profile?.IsHealer == true).ToArray();
            _healerData = _healer.Any(h => h);
            var healing = covenants.FirstOrDefault(c => c.Name == HealingCovenant);
            _healingNeed = healing is null ? 0 : CreateGoal(healing, 1).Count;
            _mechCap = request.Strategy == PlannerStrategy.Mech ? PlannerStrategies.MechTransformCap(request.MechElite) : 0;
            _extraHarmony = request.Strategy == PlannerStrategy.Pith ? 1 : 0;
        }

        private bool HasHealer(IReadOnlyList<int> team, Dictionary<string, int> counts)
            => !_requireHealer || team.Any(i => _healer[i])
               || _healingNeed > 0 && counts.GetValueOrDefault(HealingCovenant) >= _healingNeed;

        private IReadOnlyList<string> _covenantNames => _covenants.Select(c => c.Name).ToList();

        public PlannerVariantResult SolveVariant(int people, int transforms)
        {
            _ct.ThrowIfCancellationRequested();
            // 暴躁铁皮 / Pith take one of the places themselves.
            var places = people - PlannerStrategies.PiecePlaces(_request.Strategy);
            _people = people; _teamSize = Math.Min(places, _ops.Count); _transforms = transforms;
            _nodes = 0; _limited = false; _found = [];
            _picked.Clear(); _visited.Clear(); Array.Clear(_used);
            if (_locked.Count > places) return new PlannerVariantResult(people, transforms, [], false);
            foreach (var i in _locked) { _picked.Add(i); _used[i] = true; }
            _requireHealer = _healerData;
            Visit();
            if (_found.Count == 0 && _requireHealer)
            {
                // Targets leave no room for a healer: return the best lineups anyway, flagged.
                _requireHealer = false;
                _nodes = 0; _visited.Clear();
                Visit();
                _found = [.. _found.Select(f => f with { MissingHealer = true })];
            }
            if (_coreCustom.Length > 0 && _locked.Count < _teamSize)
                AddCoreTeams();
            var limited = _limited;
            return new PlannerVariantResult(people, transforms,
                _found.Select(f => f with
                {
                    SearchLimited = limited,
                    Substitutes = _request.IncludeSubstitutes ? FindSubstitutes(f) : []
                }).ToList(), limited);
        }

        private void AddCoreTeams()
        {
            var names = _coreCustom.Select(i => _ops[i].Name).ToArray();
            bool Ordinary(PlannedLineup team) => !team.Operators.Any(o => names.Contains(o.Name));
            var teams = _found;
            _requireHealer = _healerData;

            void Search(int[] seeds)
            {
                _ct.ThrowIfCancellationRequested();
                _nodes = 0;
                _visited.Clear();
                _found = [];
                foreach (var i in seeds) { _picked.Add(i); _used[i] = true; }
                Visit();
                foreach (var i in seeds) _used[i] = false;
                _picked.RemoveRange(_locked.Count, seeds.Length);
                teams.AddRange(_found);
            }

            // Preserve a comparison even when the regular search fills its quota with customs.
            if (_maxResults > 1 && teams.Count > 0 && !teams.Any(Ordinary) && _ops.Count - names.Length >= _teamSize)
            {
                foreach (var i in _coreCustom) _used[i] = true;
                Search([]);
                foreach (var i in _coreCustom) _used[i] = false;
            }
            var baseline = teams.OrderBy(t => t.MissingHealer).ThenBy(t => t.ForcedTransforms)
                .ThenBy(t => t.FreeSlots).ThenByDescending(t => t.AdditionalScore).FirstOrDefault();
            if (_locked.Count + _coreCustom.Length <= _teamSize && !_locked.Concat(_coreCustom)
                .Where(i => _ops[i].IsCustom).GroupBy(i => _ops[i].Tier).Any(g => g.Count() > 2))
                Search(_coreCustom);

            PlannedLineup? Preferred() => (baseline ?? teams.FirstOrDefault()) is { } best
                ? _planner.BestCoreTeam(teams, best, names) : null;
            var preferred = Preferred();
            if (_coreCustom.Length > 1 && (preferred == null || preferred.Operators.Count(o => names.Contains(o.Name)) < _coreCustom.Length))
            {
                foreach (var i in _coreCustom) Search([i]);
                preferred = Preferred();
            }
            _requireHealer = _healerData && teams.Any(t => !t.MissingHealer);
            if (_requireHealer) teams.RemoveAll(t => t.MissingHealer);
            var ranked = teams.OrderBy(t => t.ForcedTransforms).ThenBy(t => t.FreeSlots)
                .ThenByDescending(t => ReferenceEquals(t, preferred))
                .ThenByDescending(t => t.AdditionalScore)
                .ThenByDescending(t => t.Operators.Sum(o => _planner.Damage(o.Name)))
                .ToList();
            _found = ranked.Take(_maxResults).ToList();
            if (_found.Count < 2) return;
            var first = _found[0];
            bool Alternative(PlannedLineup team) => Ordinary(team) != Ordinary(first) &&
                team.ForcedTransforms <= first.ForcedTransforms && team.FreeSlots <= first.FreeSlots;
            if (!_found.Any(Alternative) && ranked.FirstOrDefault(Alternative) is { } alternative)
                _found[^1] = alternative;
        }

        public PlannedLineup UpdateMembers(PlannedLineup final, IReadOnlyList<CovenantPlaceholder> choices)
        {
            var names = LineupPlaceholderReducer.Replace(final.Operators.Select(o => o.Name), final.Placeholders, choices);
            var team = names.Select(n => _ops.FindIndex(o => o.Name == n)).ToArray();
            var transforms = new Dictionary<int, string>();
            var members = final.Operators.ToArray();
            for (var i = 0; i < team.Length; i++)
            {
                var index = team[i];
                if (members[i].TransformedCovenant is { } transform) transforms[index] = transform;
                if (members[i].Name != names[i])
                    members[i] = new(names[i], null, [.. _native[index]]) { IsHarmony = _harmony[index], IconPath = _ops[index].IconPath };
            }
            var (counts, bonus) = Count(team, transforms, final.MechCovenants);
            var (score, levels) = Score(counts);
            _requireHealer = _healerData;
            var updated = final with
            {
                Operators = members, Counts = counts, HarmonyBonus = bonus, AdditionalScore = score,
                AdditionalCovenants = levels, MissingHealer = !HasHealer(team, counts),
                Placeholders = LineupPlaceholderReducer.Refresh(choices, names, _ops)
            };
            _requireHealer &= !updated.MissingHealer;
            return updated with { Substitutes = _request.IncludeSubstitutes ? FindSubstitutes(updated) : [] };
        }

        private List<LineupSubstitute> FindSubstitutes(PlannedLineup final)
        {
            var results = new List<LineupSubstitute>();
            var team = final.Operators.Select(o => _ops.FindIndex(x => x.Name == o.Name)).ToArray();
            var names = final.Operators.Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
            var transforms = new Dictionary<int, string>();
            for (int slot = 0; slot < team.Length; slot++)
                if (final.Operators[slot].TransformedCovenant is { } target) transforms[team[slot]] = target;

            for (int slot = 0; slot < team.Length; slot++)
            {
                _ct.ThrowIfCancellationRequested();
                var missing = final.Operators[slot];
                // A temporary purchase must not use up somebody else's planned transformation.
                if (missing.IsLocked || missing.TransformedCovenant is not null) continue;
                if (!missing.IsHarmony && !missing.NativeCovenants.Any(_goalNames.Contains)) continue;
                int original = team[slot];
                for (int i = 0; i < _ops.Count; i++)
                {
                    if (names.Contains(_ops[i].Name)) continue;
                    team[slot] = i;
                    if (_ops[i].IsCustom && team.Count(j => _ops[j].IsCustom && _ops[j].Tier == _ops[i].Tier) > 2) continue;
                    var (counts, _) = Count(team, transforms, final.MechCovenants);
                    if (_request.Goals.Any(g => counts[g.Name] < g.Count) || _hasSoloGoal && counts[SoloCovenant] != 1
                        || !HasHealer(team, counts)) continue;
                    results.Add(new(missing.Name, _ops[i].Name, Score(counts).Score)
                    {
                        Changes = [.. _covenants.Where(c => counts[c.Name] != final.Counts[c.Name])
                            .Select(c => new CovenantCountChange(c, final.Counts[c.Name], counts[c.Name]))]
                    });
                }
                team[slot] = original;
            }
            return results;
        }

        private (Dictionary<string, int> Counts, Dictionary<string, int> Bonus) Count(IReadOnlyList<int> team,
            IReadOnlyDictionary<int, string> tr, IReadOnlyCollection<string>? mech = null)
        {
            var counts = _covenants.Select(c => c.Name).Distinct(StringComparer.Ordinal)
                .ToDictionary(n => n, _ => 0, StringComparer.Ordinal);
            foreach (var target in tr.Values.Concat(mech ?? []))
                if (!counts.ContainsKey(target)) counts[target] = 0;
            foreach (var goal in _request.Goals)
                counts.TryAdd(goal.Name, 0);
            var present = new HashSet<string>(StringComparer.Ordinal);
            var harmony = 0;
            foreach (var i in team)
            {
                var op = _ops[i];
                foreach (var c in op.CoreCovenants)
                {
                    if (c == CovenantCalculator.HarmonyCovenant) continue;
                    if (counts.ContainsKey(c)) counts[c]++;
                    present.Add(c);
                }
                foreach (var c in op.AdditionalCovenants)
                    if (c != CovenantCalculator.HarmonyCovenant && counts.ContainsKey(c)) counts[c]++;
                if (_harmony[i])
                {
                    harmony++;
                    if (counts.ContainsKey(CovenantCalculator.HarmonyCovenant)) counts[CovenantCalculator.HarmonyCovenant]++;
                }
                if (tr.TryGetValue(i, out var t))
                {
                    if (counts.ContainsKey(t)) counts[t]++;
                    present.Add(t);
                }
            }
            // 暴躁铁皮 itself is a 协防干员 (another one activates it).
            if (_mechCap > 0 && counts.ContainsKey(MechCovenant)) counts[MechCovenant]++;
            foreach (var t in mech ?? [])
            {
                counts[t]++;
                present.Add(t);
            }
            if (_extraHarmony > 0)
            {
                harmony += _extraHarmony;
                if (counts.ContainsKey(CovenantCalculator.HarmonyCovenant)) counts[CovenantCalculator.HarmonyCovenant] += _extraHarmony;
            }
            var bonus = new Dictionary<string, int>(StringComparer.Ordinal);
            if (harmony > 0)
                foreach (var g in _request.Goals.Where(g => g.IsCore && present.Contains(g.Name)))
                {
                    counts[g.Name] += harmony;
                    bonus[g.Name] = harmony;
                }
            return (counts, bonus);
        }

        private bool Done => _nodes > _maxNodes;

        private int TransformDeficit(PlannerGoal goal, Dictionary<string, int> counts)
        {
            var deficit = Math.Max(0, goal.Count - counts[goal.Name]);
            return goal.IsCore && counts[goal.Name] == 0 && deficit > 0
                ? Math.Max(1, deficit - _picked.Count(i => _harmony[i]) - _extraHarmony)
                : deficit;
        }

        private bool Contributes(int i, PlannerGoal g, Dictionary<string, int> counts)
            => _native[i].Contains(g.Name) || (g.IsCore && _harmony[i]
                && (counts[g.Name] > 0 || _transforms > 0 && _allowed.Contains(g.Name)));

        private void Visit()
        {
            if (_found.Count >= _maxResults) return;
            if (++_nodes > _maxNodes) { _limited = true; return; }
            if ((_nodes & 63) == 0) _ct.ThrowIfCancellationRequested();

            var (counts, _) = Count(_picked, NoTransforms);
            if (_hasSoloGoal && counts[SoloCovenant] > 1) return;
            var missing = _request.Goals.Where(g => counts[g.Name] < g.Count).ToList();
            var slots = _teamSize - _picked.Count;
            var trLeft = _transforms;

            // Once targets are reachable, keep branching until the whole lineup is
            // filled. This is what lets the score see the operators in the free slots.
            var transformDeficit = missing.Sum(g => TransformDeficit(g, counts));
            var needHealer = !HasHealer(_picked, counts);
            if (slots <= 0)
            {
                if (missing.All(g => _allowed.Contains(g.Name)) && transformDeficit <= trLeft)
                    TryFinish(counts);
                return;
            }
            // Last free slot and still no 奶位: it has to be a healer (a transform into 聚合 is checked at finish).
            if (!CanStillReach(missing, counts, slots, trLeft)) return;
            if (!_visited.Add(StateKey())) return;

            // Branch on the hardest goal: ones that cannot be transformed first, then the rarest.
            // If transforms can cover every remaining deficit, the next operator
            // is selected for the score rather than for a target covenant.
            var pivot = missing.Count > 0 && !(missing.All(g => _allowed.Contains(g.Name)) && transformDeficit <= trLeft) ? missing
                .OrderBy(g => _allowed.Contains(g.Name) ? 1 : 0)
                .ThenBy(g => _rarity[g.Name])
                .ThenByDescending(g => g.Count - counts[g.Name])
                .First() : null;

            var branches = new List<(int Index, double Score)>();
            for (var i = 0; i < _ops.Count; i++)
            {
                if (_used[i]) continue;
                if (_ops[i].IsCustom && _picked.Count(j => _ops[j].IsCustom && _ops[j].Tier == _ops[i].Tier) >= 2) continue;
                if (_hasSoloGoal && _native[i].Contains(SoloCovenant) && counts[ SoloCovenant ] >= 1) continue;
                if (pivot is not null && !Contributes(i, pivot, counts)
                    && (!_allowed.Contains(pivot.Name) || !missing.Any(g => Contributes(i, g, counts)))) continue;
                if (needHealer && slots == 1 && !_healer[i] && trLeft == 0) continue;
                var gain = missing.Count(g => Contributes(i, g, counts));
                var extra = _native[i].Count(c => _additionalNames.Contains(c));
                var heal = needHealer && _healer[i] ? 5 : 0;
                branches.Add((i, 10 * gain + heal + 0.8 * extra + (i * 13 % 31) / 50.0));
            }

            // A solo covenant can make the requested people count impossible to
            // fill with valid operators. Keep the best partial lineup in that case.
            if (branches.Count == 0 && missing.Count == 0)
            {
                TryFinish(counts);
                return;
            }

            var expanded = 0;
            foreach (var b in branches.OrderByDescending(b => b.Score).ThenBy(b => b.Index))
            {
                if (Done) break;
                if (expanded++ >= MaxBranches) { if (pivot is not null) _limited = true; break; }
                _picked.Add(b.Index); _used[b.Index] = true;
                Visit();
                _picked.RemoveAt(_picked.Count - 1); _used[b.Index] = false;
            }
        }

        /// <summary>Optimistic bound: can the remaining slots and transforms still cover every deficit?</summary>
        private bool CanStillReach(List<PlannerGoal> missing, Dictionary<string, int> counts, int slots, int trLeft)
        {
            var maxCover = 0;
            var unusedNative = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < _ops.Count; i++)
            {
                if (_used[i]) continue;
                var cover = 0;
                foreach (var g in missing)
                {
                    if (!_native[i].Contains(g.Name) && !(g.IsCore && _harmony[i])) continue;
                    cover++;
                    unusedNative[g.Name] = unusedNative.GetValueOrDefault(g.Name) + 1;
                }
                if (cover > maxCover) maxCover = cover;
            }
            var totalDeficit = 0;
            foreach (var g in missing)
            {
                var deficit = TransformDeficit(g, counts);
                totalDeficit += deficit;
                var reach = Math.Min(slots, unusedNative.GetValueOrDefault(g.Name));
                if (_allowed.Contains(g.Name)) reach += trLeft;
                if (deficit > reach) return false;
            }
            return totalDeficit <= slots * maxCover + trLeft;
        }

        private string StateKey()
        {
            var ids = _picked.ToArray();
            Array.Sort(ids);
            return string.Join(',', ids);
        }

        /// <summary>Assigns transforms and records a complete, scored lineup.</summary>
        private bool TryFinish(Dictionary<string, int> nativeCounts)
        {
            var team = new List<int>(_picked);
            var tr = new Dictionary<int, string>();
            var mech = new List<string>();
            int Used() => tr.Count + mech.Count;

            var deficits = _request.Goals.SelectMany(g => Enumerable.Repeat(g.Name, TransformDeficit(g, nativeCounts))).ToArray();
            if (deficits.Length > _transforms || deficits.Any(n => !_allowed.Contains(n))) return false;
            var carriers = team.OrderBy(i => _lockedSet.Contains(i)).ToArray();
            bool Assign(int slot)
            {
                if (slot == deficits.Length) return true;
                var name = deficits[slot];
                if (mech.Count < _mechCap && !mech.Contains(name))
                {
                    mech.Add(name);
                    if (Assign(slot + 1)) return true;
                    mech.Remove(name);
                }
                foreach (var i in carriers)
                {
                    if (tr.ContainsKey(i) || _native[i].Contains(name)) continue;
                    tr.Add(i, name);
                    if (Assign(slot + 1)) return true;
                    tr.Remove(i);
                }
                return false;
            }
            if (!Assign(0)) return false;

            var forced = 0;
            while (Used() < _transforms)
            {
                var (current, _) = Count(team, tr, mech);
                int Gain(string name)
                {
                    if (!_additionalNames.Contains(name)) return 0;
                    var count = current.GetValueOrDefault(name);
                    if (IsKnownSecond(name) && count == 2) return 2;
                    return count + 1 == (_covenants.First(c => c.Name == name).ActivateCount ?? 2) ? 1 : 0;
                }
                var placed = false;
                foreach (var name in _allowedOrdered.OrderByDescending(Gain)
                    .ThenByDescending(n => mech.Count < _mechCap && !mech.Contains(n)))
                {
                    if (mech.Count < _mechCap && !mech.Contains(name)) mech.Add(name);
                    else
                    {
                        var i = carriers.FirstOrDefault(i => !tr.ContainsKey(i) && !_native[i].Contains(name), -1);
                        if (i < 0) continue;
                        tr.Add(i, name);
                    }
                    if (Gain(name) == 0) forced++;
                    placed = true;
                    break;
                }
                if (!placed) break;
            }
            if (Used() != _transforms) return false;

            var (counts, bonus) = Count(team, tr, mech);
            if (_request.Goals.Any(g => counts[g.Name] < g.Count)) return false;
            if (!HasHealer(team, counts)) return false;
            if (_hasSoloGoal && counts[SoloCovenant] != 1) return false;

            var key = string.Join(',', team.Select(i => _ops[i].Name).Order(StringComparer.Ordinal)) + '|' +
                      string.Join(',', tr.Select(x => _ops[x.Key].Name + ':' + x.Value).Order(StringComparer.Ordinal)) + '|' +
                      string.Join(',', mech.Order(StringComparer.Ordinal));
            if (!_seen.Add(key)) return true;

            var (additionalScore, additionalLevels) = Score(counts);

            var operators = team
                .OrderBy(i => _lockedSet.Contains(i) ? 0 : 1)
                .Select(i => new PlannedOperator(_ops[i].Name, tr.GetValueOrDefault(i), [.. _native[i]])
                {
                    IsLocked = _lockedSet.Contains(i),
                    IsHarmony = _harmony[i],
                    IconPath = _ops[i].IconPath
                }).ToList();
            var lineup = new PlannedLineup(_people, _transforms, operators, counts, false)
            {
                Goals = _request.Goals,
                ForcedTransforms = forced,
                HarmonyBonus = bonus,
                AdditionalScore = additionalScore,
                AdditionalCovenants = additionalLevels,
                Strategy = _request.Strategy,
                MechCovenants = mech,
                MechElite = _request.MechElite
            };
            _found.Add(lineup);
            _found = _found
                .OrderBy(x => x.ForcedTransforms)
                .ThenByDescending(x => x.AdditionalScore)
                .ThenByDescending(x => x.AdditionalCovenants.Count)
                .ThenBy(x => x.Operators.Sum(o => o.IsLocked ? 0 : 1))
                .Take(_maxResults)
                .ToList();
            return true;
        }

        private (int Score, IReadOnlyDictionary<string, int> Levels) Score(IReadOnlyDictionary<string, int> counts)
        {
            var levels = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var covenant in _covenants)
            {
                if (!_additionalNames.Contains(covenant.Name)) continue;
                var count = counts.GetValueOrDefault(covenant.Name);
                var threshold = covenant.ActivateCount ?? 2;
                if (count < threshold) continue;
                var level = IsKnownSecond(covenant.Name) && count >= 3 ? 3 : 1;
                levels[covenant.Name] = level;
            }
            return (levels.Values.Sum(), levels);
        }

        private static bool IsKnownSecond(string covenant)
            => PeopleSecond.Contains(covenant);
    }
}
