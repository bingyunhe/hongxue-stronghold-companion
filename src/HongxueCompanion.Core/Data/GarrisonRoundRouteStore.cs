using System.Text.Json;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Data;

public sealed record GarrisonRoundPath(string Lane, bool Flying, bool Approx, BoardCell[][] Segments);
public sealed record GarrisonRouteSource(string Level, string Route, string Enemy, bool Candidate = false);
public readonly record struct SpawnCount(int Min, int Max)
{
    public override string ToString() => Min == Max ? Min.ToString() : $"{Min}–{Max}";
}
public sealed record GarrisonRoundRoute(GarrisonRoundPath Path, bool Candidate, IReadOnlyList<GarrisonRouteSource> Sources)
{
    public IReadOnlyDictionary<string, SpawnCount> Enemies { get; init; } = new Dictionary<string, SpawnCount>();
    public bool Overlaps { get; init; }
}
public enum GarrisonRouteStatus { Confirmed, Candidates, WaitingForEnemies, Unmatched, Uncovered }
public sealed record GarrisonRoundRouteMatch(GarrisonRouteStatus Status, IReadOnlyList<GarrisonRoundRoute> Routes, string[]? Grid = null)
{
    public IReadOnlyDictionary<string, SpawnCount> GateTotals { get; init; } = new Dictionary<string, SpawnCount>();
    public bool RosterMismatch { get; init; }
}

public sealed class GarrisonRoundRouteStore
{
    private sealed record Group(string Key, Dictionary<string, Dictionary<string, int>> Units);
    private sealed record Board(int? Grid, Dictionary<string, int> Routes);
    private sealed record Level(Dictionary<string, Board> Maps, Group[] Groups);
    private sealed record Mode(HashSet<string> Maps, HashSet<string> Inactive, Dictionary<int, string[]> Rounds, HashSet<int>? BossRounds);
    private sealed record Dataset(Dictionary<string, string> BountyMotion, Dictionary<string, Mode> Modes,
        Dictionary<string, Level> Levels, GarrisonRoundPath[] Paths, string[][] Grids, Dictionary<string, string[]>? BossBoards);
    private readonly Dataset _data;
    private readonly Dictionary<(string Mode, int Round), HashSet<string>> _rosters = [];
    private readonly Dictionary<(GarrisonMap Map, bool Tutorial), GarrisonMap> _bossMaps = [];

    public GarrisonMap BossMapFor(GarrisonMap map, string? mode, int? round)
    {
        if (mode is null || round is null || !_data.Modes.TryGetValue(mode, out var rules) ||
            rules.BossRounds?.Contains(round.Value) != true || !rules.Maps.Contains(map.Id) || _data.BossBoards is null)
            return map;

        bool tutorial = mode == "入门协议";
        lock (_bossMaps)
        {
            if (_bossMaps.TryGetValue((map, tutorial), out var existing)) return existing;
            var rows = _data.BossBoards[tutorial ? "tutorial" : map.Id];
            var cells = new BoardCellType[rows.Length, rows[0].Length];
            for (int row = 0; row < rows.Length; row++)
                for (int col = 0; col < rows[row].Length; col++)
                    cells[row, col] = GarrisonBoardStore.CellType(rows[row][col]);
            return _bossMaps[(map, tutorial)] = new GarrisonMap(map.Id, map.Name, -1, cells, map.Routes);
        }
    }

    internal bool ConfirmsOrdinaryRoster(string? mode, int round, IReadOnlySet<string> names)
    {
        if (names.Count == 0 || mode is null || !_data.Modes.TryGetValue(mode, out var rules) ||
            rules.BossRounds is not { } bosses || bosses.Contains(round) || !rules.Rounds.TryGetValue(round, out var levels))
            return false;
        bool matched = false;
        foreach (var group in levels.SelectMany(id => _data.Levels[id].Groups))
        {
            if (rules.Inactive.Contains(group.Key) || !names.All(group.Units.ContainsKey)) continue;
            if (group.Units.Count != names.Count) return false;
            matched = true;
        }
        return matched;
    }

    public int PlacementWaveRound(string? mode, int round)
    {
        if (mode is null || !_data.Modes.TryGetValue(mode, out var rules) || !rules.Rounds.ContainsKey(round)) return 0;
        if (rules.BossRounds is { Count: > 0 } bosses && bosses.Contains(round)) return round == bosses.Min() ? 14 : 15;
        return mode.StartsWith("规程等级", StringComparison.Ordinal) && round is >= 1 and <= 13 ? round : 0;
    }

    public int LastRound(string? mode, bool includeHidden = true)
    {
        if (mode is null || !_data.Modes.TryGetValue(mode, out var rules)) return 0;
        return !includeHidden && rules.BossRounds is { Count: > 1 } bosses ? bosses.Min() : rules.Rounds.Keys.Max();
    }

    private static bool MatchesForecast(Group group, IReadOnlySet<string> keys, string? boss) =>
        keys.Contains(group.Key) && (string.IsNullOrEmpty(boss) || group.Units.ContainsKey(boss));

    internal string[] ForecastGroups(string mode, int round, IReadOnlySet<string> keys, string? boss)
    {
        var rules = _data.Modes[mode];
        return rules.Rounds[round].SelectMany(id => _data.Levels[id].Groups)
            .Where(g => !rules.Inactive.Contains(g.Key) && MatchesForecast(g, keys, boss))
            .Select(g => string.Join("、", g.Units.Keys)).Distinct().ToArray();
    }

    internal IReadOnlySet<string>? PossibleEnemies(string? mode, int round)
    {
        if (mode is null || !_data.Modes.TryGetValue(mode, out var rules) || !rules.Rounds.TryGetValue(round, out var ids))
            return null;
        lock (_rosters)
        {
            if (!_rosters.TryGetValue((mode, round), out var names))
                _rosters[(mode, round)] = names = ids.SelectMany(id => _data.Levels[id].Groups)
                    .Where(g => !rules.Inactive.Contains(g.Key)).SelectMany(g => g.Units.Keys).ToHashSet(StringComparer.Ordinal);
            return names;
        }
    }

    private GarrisonRoundRouteStore(Dataset data) => _data = data;

    public static Task<GarrisonRoundRouteStore?> LoadAsync(string dataDirectory) => LoadAsync(new DataAssetResolver(dataDirectory));

    public static async Task<GarrisonRoundRouteStore?> LoadAsync(DataAssetResolver resolver)
    {
        string json;
        try { json = await File.ReadAllTextAsync(resolver.RequirePath("garrison_round_routes.json")); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        var data = JsonSerializer.Deserialize<Dataset>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new JsonException("本回合路线数据为空");
        if (resolver.IsHotDataActive)
        {
            if (data.Modes is not { Count: > 0 } || data.Levels is not { Count: > 0 } ||
                data.Paths == null || data.Grids == null || data.BountyMotion == null)
                throw new InvalidDataException("回合路线缺少模式、关卡或路径索引");
            foreach (var mode in data.Modes.Values)
                if (mode.Rounds is not { Count: > 0 } || mode.Maps == null || mode.Inactive == null ||
                    mode.Rounds.Values.SelectMany(ids => ids).Any(id => !data.Levels.ContainsKey(id)))
                    throw new InvalidDataException("回合路线引用未知关卡");
            foreach (var level in data.Levels.Values)
                foreach (var board in level.Maps.Values)
                    if (board.Grid is int grid && (uint)grid >= data.Grids.Length ||
                        board.Routes.Values.Any(index => (uint)index >= data.Paths.Length))
                        throw new InvalidDataException("回合路线的棋盘或路径索引越界");
        }
        return new(data);
    }

    public GarrisonRoundRouteMatch Find(string map, string? mode, int round, IReadOnlyList<string> roster, bool rosterComplete = true,
        BoardSide? side = null, IReadOnlySet<string>? forecastKeys = null, string? forecastBoss = null)
    {
        if (mode is null || !_data.Modes.TryGetValue(mode, out var rules) || !rules.Maps.Contains(map)
            || !rules.Rounds.TryGetValue(round, out var levels)) return new(GarrisonRouteStatus.Uncovered, []);
        // A right-side battle uses the multiplayer routes, including any distinct
        // boss movement in that half. Solo mode data only contains the left route.
        if (side == BoardSide.Right && rules.BossRounds?.Contains(round) == true)
            levels = levels.Select(id => id.EndsWith("_s", StringComparison.Ordinal) && _data.Levels.ContainsKey(id[..^2])
                ? id[..^2] : id).ToArray();
        var names = roster.ToHashSet(StringComparer.Ordinal);
        bool forecast = names.Count == 0 && forecastKeys is { Count: > 0 };
        var matches = names.Count == 0 && !forecast ? [] : (from id in levels
                       let level = _data.Levels[id]
                       from candidate in level.Groups
                       where !rules.Inactive.Contains(candidate.Key) && names.All(candidate.Units.ContainsKey)
                           && (!forecast || MatchesForecast(candidate, forecastKeys!, forecastBoss))
                       select (Id: id, Board: level.Maps[map], Group: candidate)).ToList();
        if (matches.Count == 0)
        {
            // These shapes are referenced by spawn actions. An enemy name can only be
            // attached after a roster matches, particularly on rounds with several bosses.
            var boards = levels.Select(id => _data.Levels[id].Maps[map]).ToArray();
            var paths = boards.SelectMany(board => board.Routes.Values).Distinct()
                .Select(shape => new GarrisonRoundRoute(_data.Paths[shape], true, [])).ToArray();
            return new(names.Count == 0 && !forecast ? GarrisonRouteStatus.WaitingForEnemies : GarrisonRouteStatus.Unmatched,
                paths, boards.FirstOrDefault()?.Grid is int baseGrid ? _data.Grids[baseGrid] : null);
        }
        bool exact = matches.Any(m => m.Group.Units.Count == names.Count);
        if (rosterComplete && exact) matches.RemoveAll(m => m.Group.Units.Count != names.Count);

        var sources = new Dictionary<int, Dictionary<GarrisonRouteSource, int>>();
        var occurrences = new Dictionary<int, int>();
        var scenarios = new List<Dictionary<(int Shape, string Enemy), int>>();
        var gateTotals = new List<Dictionary<string, int>>();
        foreach (var (level, board, group) in matches)
        {
            var counts = new Dictionary<(int, string), int>();
            var gates = new Dictionary<string, int>();
            var seen = new HashSet<int>();
            foreach (var (enemy, refs) in group.Units)
                foreach (var (route, count) in refs)
                {
                    int shape = board.Routes[route];
                    counts[(shape, enemy)] = counts.GetValueOrDefault((shape, enemy)) + count;
                    string gate = _data.Paths[shape].Lane;
                    gates[gate] = gates.GetValueOrDefault(gate) + count;
                    seen.Add(shape);
                    if (!sources.TryGetValue(shape, out var entries)) sources[shape] = entries = [];
                    var source = new GarrisonRouteSource(level, route, enemy);
                    entries[source] = entries.GetValueOrDefault(source) + 1;
                }
            foreach (int shape in seen) occurrences[shape] = occurrences.GetValueOrDefault(shape) + 1;
            scenarios.Add(counts);
            gateTotals.Add(gates);
        }

        // A boss preview may omit a fixed spawn. Different random keys can
        // still describe the same level with identical spawns on every route.
        var first = matches[0];
        bool rosterMismatch = !forecast && rosterComplete && !exact &&
            (rules.BossRounds?.Contains(round) != true || matches.Skip(1).Any(m =>
                m.Id != first.Id || !SameSpawns(first.Group, m.Group)));
        var lines = sources.Select(kv => new GarrisonRoundRoute(_data.Paths[kv.Key],
            rosterMismatch || occurrences[kv.Key] != matches.Count || _data.Paths[kv.Key].Approx,
            kv.Value.Select(s => s.Key with { Candidate = forecast || s.Value != matches.Count || rosterMismatch })
                .OrderBy(s => s.Enemy).ThenBy(s => s.Level).ThenBy(s => s.Route).ToArray())
            {
                Enemies = kv.Value.Keys.Select(s => s.Enemy).Distinct().ToDictionary(name => name,
                    name => Range(scenarios, (kv.Key, name))),
                Overlaps = sources.Keys.Any(other => other != kv.Key && SharesSegment(_data.Paths[kv.Key], _data.Paths[other]))
            }).OrderBy(l => l.Path.Lane == "upper" ? 0 : 1).ThenBy(l => l.Path.Flying)
              .ThenBy(l => l.Sources.Min(s => int.Parse(s.Route.Split('/')[1]))).ToArray();
        return new(forecast || lines.Any(l => l.Candidate) ? GarrisonRouteStatus.Candidates : GarrisonRouteStatus.Confirmed,
            lines, matches[0].Board.Grid is int grid ? _data.Grids[grid] : null)
        {
            GateTotals = gateTotals.SelectMany(g => g.Keys).Distinct().ToDictionary(g => g, g => Range(gateTotals, g)),
            RosterMismatch = rosterMismatch
        };
    }

    private static bool SameSpawns(Group a, Group b) =>
        a.Units.Count == b.Units.Count && a.Units.All(unit =>
            b.Units.TryGetValue(unit.Key, out var routes) && routes.Count == unit.Value.Count &&
            unit.Value.All(pair => routes.TryGetValue(pair.Key, out int count) && count == pair.Value));

    public GarrisonRoundRoute[] FindBountyPaths(string map, string? mode, int round, string name, string? lane)
    {
        if (!_data.BountyMotion.TryGetValue(name, out var motion) || mode is null ||
            !_data.Modes.TryGetValue(mode, out var rules) || !rules.Maps.Contains(map) ||
            !rules.Rounds.TryGetValue(round, out var levels)) return [];
        return levels.Select(id => _data.Levels[id].Maps[map]).Where(board => board.Grid is null)
            .SelectMany(board => board.Routes.Where(r => r.Key.StartsWith("routes/")).Select(r => r.Value))
            .Distinct().Select(index => _data.Paths[index])
            .Where(path => path.Flying == (motion == "FLY") && (lane is null || path.Lane == lane))
            .OrderBy(path => path.Lane == "upper" ? 0 : 1)
            .Select(path => new GarrisonRoundRoute(path, true, [])).ToArray();
    }

    private static SpawnCount Range<TKey>(List<Dictionary<TKey, int>> scenarios, TKey key) where TKey : notnull
    {
        int min = int.MaxValue, max = 0;
        foreach (var scenario in scenarios)
        {
            int count = scenario.GetValueOrDefault(key);
            min = Math.Min(min, count);
            max = Math.Max(max, count);
        }
        return new(min, max);
    }

    internal static bool SharesSegment(GarrisonRoundPath first, GarrisonRoundPath second)
    {
        foreach (var part in first.Segments)
        for (int i = 1; i < part.Length; i++)
        {
            var a = part[i - 1];
            var b = part[i];
            if (a == b) continue;
            int dx = b.Col - a.Col, dy = b.Row - a.Row;
            foreach (var other in second.Segments)
            for (int j = 1; j < other.Length; j++)
            {
                var c = other[j - 1];
                var d = other[j];
                if (dx * (c.Row - a.Row) != dy * (c.Col - a.Col) ||
                    dx * (d.Row - a.Row) != dy * (d.Col - a.Col)) continue;
                int u = dx == 0 ? a.Row : a.Col, v = dx == 0 ? b.Row : b.Col;
                int w = dx == 0 ? c.Row : c.Col, z = dx == 0 ? d.Row : d.Col;
                if (Math.Max(Math.Min(u, v), Math.Min(w, z)) < Math.Min(Math.Max(u, v), Math.Max(w, z))) return true;
            }
        }
        return false;
    }
}
