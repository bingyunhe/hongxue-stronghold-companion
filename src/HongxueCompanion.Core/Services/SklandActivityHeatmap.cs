namespace HongxueCompanion.Core.Services;

public sealed record SklandActivityDay(DateTime Date, int Games, int Wins, int HighestLayer)
{
    public int Intensity => Games switch { 0 => 0, 1 => 1, <= 3 => 2, <= 5 => 3, _ => 4 };
}

public sealed record SklandActivityHeatmap(int Weeks, SklandActivityDay[] Days, int ActiveDays,
    int LongestStreak, int PeakGames, int TotalGames, TimeSpan Duration)
{
    // Chronological order, starting on Monday. The last column includes the current week.
    public static SklandActivityHeatmap Create(IEnumerable<SklandHistoryRecord> records, int weeks, DateTime today)
    {
        today = today.Date;
        var start = today.AddDays(-((int)today.DayOfWeek + 6) % 7 - (weeks - 1) * 7);
        var days = Enumerable.Range(0, weeks * 7).Select(i => new SklandActivityDay(start.AddDays(i), 0, 0, 0)).ToArray();
        var duration = TimeSpan.Zero;
        int games = 0, peak = 0, active = 0, streak = 0, longest = 0;
        foreach (var row in records)
        {
            if (row.PlayedAt is not { } played) continue;
            var date = played.LocalDateTime.Date;
            if (date < start || date > today) continue;
            int index = (date - start).Days;
            var day = days[index];
            var highest = day.HighestLayer;
            foreach (var bond in row.Covenants)
                if (bond.IsStacking) highest = Math.Max(highest, bond.Layer);
            days[index] = new(date, day.Games + 1, day.Wins + (row.Success ? 1 : 0), highest);
            games++;
            duration += SklandSeasonStatistics.Duration(row);
        }
        foreach (var day in days)
        {
            if (day.Games == 0)
            {
                streak = 0;
                continue;
            }
            active++;
            longest = Math.Max(longest, ++streak);
            peak = Math.Max(peak, day.Games);
        }
        return new(weeks, days, active, longest, peak, games, duration);
    }
}
