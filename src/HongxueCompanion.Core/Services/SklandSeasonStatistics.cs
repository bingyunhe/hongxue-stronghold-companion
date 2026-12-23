namespace HongxueCompanion.Core.Services;

public sealed record HistoryChoice(string Id, string Label);
public sealed record HistoryPhaseChoice(string Id, string Name, string Dates = "")
{
    public string Label => (Name + " " + Dates).TrimEnd();
}
public sealed record HistoryTotals(int Games, int Completed, int Hidden, int Ordinary, TimeSpan Duration)
{
    public int Rate => Games == 0 ? 0 : (int)Math.Round(100d * Completed / Games, MidpointRounding.AwayFromZero);
}
public sealed record HistoryPreference(string Id, int Games, int Completed, SklandHistoryRecord Best, int Layer);
public sealed record HistoryOperatorPreference(string Id, string Name, int Games, int Completed, int PickRate, int WinRate, SklandHistoryRecord Record);
public sealed record HistoryLayerPoint(SklandHistoryRecord Record, SklandHistoryCovenant Covenant);

public static class SklandSeasonStatistics
{
    public const string SequenceOne = "act3autochess";
    public static readonly string[] Multi = ["标准模拟", "险境模拟", "绝境模拟", "终极模拟"];
    public static readonly string[] Solo = ["极速模拟", "规程等级 1-4", "规程等级 5-8", "规程等级 9-14", "规程等级 15-20"];

    public static string Difficulty(SklandHistoryRecord row)
    {
        bool solo = row.Mode == SklandHistoryMode.Solo;
        return row.Difficulty.ToUpperInvariant() switch
        {
            "FAST" when solo => Solo[0],
            "FUNNY" => solo ? Solo[1] : Multi[0],
            "NORMAL" => solo ? Solo[2] : Multi[1],
            "HARD" => solo ? Solo[3] : Multi[2],
            "ABYSS" => solo ? Solo[4] : Multi[3],
            "" => "难度未记录",
            _ => int.TryParse(row.Difficulty, out int level) ? $"规程等级 {level}" : row.Difficulty
        };
    }

    public static string Season(SklandHistoryRecord row) => string.IsNullOrEmpty(row.SeasonId) ? SequenceOne : row.SeasonId;
    private sealed record Phase(string Id, string Version, string Name, DateTimeOffset Start, DateTimeOffset? End)
    {
        public string Dates => End is null
            ? $"{Start:MM-dd}~？"
            : $"{Start:MM-dd}~{End:MM-dd} · {(End.Value.Date - Start.Date).Days}天";
    }

    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);
    private static readonly DateTimeOffset PatchStart = new(2026, 12, 2, 10, 0, 0, ChinaOffset);
    private static readonly Phase[] KnownPhases =
    [
        new("P0", "V3_1", "协议开放", new(2026, 11, 8, 0, 0, 0, ChinaOffset), PatchStart),
        new("P1", CurrentVersion, "1.0.1", PatchStart, null)
    ];

    public const string CurrentVersion = "V3_1_1";
    public static string VersionName(string version) => KnownPhases.FirstOrDefault(p => p.Version == version)?.Name
        ?? (version.StartsWith("V3_1_", StringComparison.Ordinal) && uint.TryParse(version.AsSpan(5), out var patch) ? $"1.0.{patch}" : version);

    public static string RecordVersionName(SklandHistoryRecord row) =>
        (Season(row) == SequenceOne ? PhaseFor(row)?.Name : null) ?? VersionName(row.VersionId);

    private static Phase? PhaseFor(SklandHistoryRecord row)
    {
        if (row.VersionId == CurrentVersion) return KnownPhases[1];
        return row.PlayedAt is { } time ? KnownPhases.FirstOrDefault(p => time >= p.Start && (p.End is null || time < p.End.Value)) : null;
    }

    public static HistoryPhaseChoice[] Phases(string season, IEnumerable<SklandHistoryRecord> rows)
    {
        List<HistoryPhaseChoice> choices = [new("", "全部阶段")];
        if (season == SequenceOne)
            choices.AddRange(KnownPhases.Select(p => new HistoryPhaseChoice(p.Id, p.Name, p.Dates)));
        choices.AddRange(rows.Where(r => Season(r) == season).Select(r => r.VersionId).Distinct().Order()
            .Where(id => id.Length > 0 && (season != SequenceOne || !KnownPhases.Any(p => p.Version == id)))
            .Select(id => new HistoryPhaseChoice("version:" + id, VersionName(id))));
        return choices.ToArray();
    }

    public static bool InPhase(SklandHistoryRecord row, string season, string phase)
    {
        if (Season(row) != season) return false;
        if (phase == "") return true;
        if (phase.StartsWith("version:", StringComparison.Ordinal)) return row.VersionId == phase[8..];
        return season == SequenceOne && PhaseFor(row)?.Id == phase;
    }

    public static TimeSpan Duration(SklandHistoryRecord row) =>
        row.EndTime - row.StartTime is { Ticks: > 0 } duration ? duration : TimeSpan.Zero;

    public static string FormatDuration(TimeSpan duration) => duration.TotalHours >= 1
        ? $"{(long)duration.TotalHours} 小时 {duration.Minutes} 分" : $"{duration.Minutes} 分";

    public static bool IsHiddenBoss(SklandHistoryBoss boss) =>
        boss.IsHidden || boss.Id is "boss_8" or "boss_9" or "boss_10" or "boss_14" or "boss_15" or "boss_16";

    public static HistoryTotals Totals(IEnumerable<SklandHistoryRecord> rows)
    {
        int games = 0, completed = 0, hidden = 0, ordinary = 0;
        var duration = TimeSpan.Zero;
        foreach (var row in rows)
        {
            games++;
            if (row.Success) completed++;
            duration += Duration(row);
            foreach (var boss in row.Bosses.Where(b => b.IsKilled))
                if (IsHiddenBoss(boss)) hidden++;
                else ordinary++;
        }
        return new(games, completed, hidden, ordinary, duration);
    }

    public static HistoryPreference[] Strategies(IEnumerable<SklandHistoryRecord> rows, bool byWinRate = false)
    {
        var strategies = rows.Where(r => r.StrategyId.Length > 0).GroupBy(r => r.StrategyId)
            .Select(g => new HistoryPreference(g.Key, g.Count(), g.Count(r => r.Success), g.First(), 0));
        return RankByGamesOrWins(strategies, byWinRate);
    }

    private static HistoryPreference[] RankByGamesOrWins(IEnumerable<HistoryPreference> entries, bool byWinRate)
    {
        static double Rate(HistoryPreference p) => p.Completed / (double)p.Games;
        var ranked = byWinRate ? entries.OrderByDescending(Rate).ThenByDescending(p => p.Games)
            : entries.OrderByDescending(p => p.Games).ThenByDescending(Rate);
        return ranked.ThenBy(p => p.Id, StringComparer.Ordinal).Take(5).ToArray();
    }

    public static HistoryPreference[] Covenants(IEnumerable<SklandHistoryRecord> rows, bool byMaxLayer = false)
    {
        var covenants = rows.SelectMany(r => r.Covenants.Where(c => c.IsStacking).GroupBy(c => c.Id).Select(g => new HistoryLayerPoint(r, g.MaxBy(c => c.Layer)!)))
            .GroupBy(p => p.Covenant.Id).Select(g =>
            {
                var best = g.OrderByDescending(p => p.Covenant.Layer).ThenByDescending(p => p.Record.PlayedAt)
                    .ThenBy(p => p.Record.Id, StringComparer.Ordinal).First();
                return new HistoryPreference(g.Key, g.Count(), g.Count(p => p.Record.Success), best.Record, best.Covenant.Layer);
            });
        var ranked = byMaxLayer ? covenants.OrderByDescending(p => p.Layer).ThenByDescending(p => p.Games)
            : covenants.OrderByDescending(p => p.Games).ThenByDescending(p => p.Layer);
        return ranked.ThenBy(p => p.Id, StringComparer.Ordinal).Take(5).ToArray();
    }

    public static HistoryOperatorPreference[] Operators(IEnumerable<SklandHistoryRecord> rows, bool byWinRate = false)
    {
        var games = rows.ToArray();
        var names = new Dictionary<string, string>();
        foreach (var row in games)
            foreach (var member in row.Operators)
                if (row.Names?.Operators.GetValueOrDefault(member.CharId) is { Length: > 0 } name)
                    names.TryAdd(member.CharId, name);

        var appearances = games.SelectMany(row => row.Operators.Where(m => m.CharId.Length > 0)
            .Select(m => (m.CharId, Name: names.GetValueOrDefault(m.CharId, m.CharId), Record: row))
            .DistinctBy(a => a.Name));
        var entries = appearances.GroupBy(a => a.Name)
            .Select(g => new HistoryPreference(g.First().CharId, g.Count(), g.Count(a => a.Record.Success), g.First().Record, 0));
        return RankByGamesOrWins(entries, byWinRate).Select(p =>
            new HistoryOperatorPreference(p.Id, names.GetValueOrDefault(p.Id, p.Id), p.Games, p.Completed,
                (int)Math.Round(100d * p.Games / games.Length), (int)Math.Round(100d * p.Completed / p.Games), p.Best)).ToArray();
    }

    public static HistoryLayerPoint[] Layers(IEnumerable<SklandHistoryRecord> rows, string difficulty, string covenant) =>
        rows.Where(r => Difficulty(r) == difficulty && r.PlayedAt.HasValue)
            .OrderByDescending(r => r.PlayedAt).ThenBy(r => r.Id, StringComparer.Ordinal)
            .SelectMany(r => r.Covenants.Where(c => c.IsStacking && (covenant.Length == 0 || c.Id == covenant))
                .OrderByDescending(c => c.Layer).ThenBy(c => c.Id, StringComparer.Ordinal).Take(1)
                .Select(c => new HistoryLayerPoint(r, c))).Take(10).Reverse().ToArray();
}
