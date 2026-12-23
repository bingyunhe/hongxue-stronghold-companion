using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class SklandActivityTests
{
    [Theory]
    [InlineData(14)]
    [InlineData(16)]
    public void CalendarUsesLocalDatesAndCountsStreaksAcrossWeeks(int weeks)
    {
        var today = new DateTime(2026, 12, 23);
        var first = today.AddDays(-2 - 7 * (weeks - 1));
        var row = SklandHistoryServiceTests.Row("game", "SINGLE");
        SklandHistoryRecord At(DateTime date)
        {
            var end = new DateTimeOffset(date.AddMinutes(10)).ToUniversalTime();
            return row with { StartTime = end.AddMinutes(-30), EndTime = end, Success = true };
        }
        var map = SklandActivityHeatmap.Create([
            row, At(first.AddDays(-1)), At(first), At(today.AddDays(1)), At(today.AddDays(-4)),
            At(today.AddDays(-3)), At(today.AddDays(-2)), At(today.AddDays(-2)) with
            {
                Success = false, Covenants = [new("sunt", 100), new("ursus", 34), new("yan", 21)]
            },
            row with { StartTime = new DateTimeOffset(today) }
        ], weeks, today);
        Assert.Equal(weeks * 7, map.Days.Length);
        Assert.Equal(first, map.Days[0].Date);
        Assert.Equal(today.AddDays(4), map.Days[^1].Date);
        Assert.Equal(new SklandActivityDay(today.AddDays(-2), 2, 1, 34), map.Days[^7]);
        Assert.Equal((5, 3, 2, 6), (map.ActiveDays, map.LongestStreak, map.PeakGames, map.TotalGames));
        Assert.Equal(TimeSpan.FromMinutes(150), map.Duration);
    }

    [Fact]
    public void SundayEndsTheCalendarAndIntensityHasFiveLevels()
    {
        var sunday = new DateTime(2026, 12, 20);
        var rows = new[] { 0, 1, 3, 4, 9 }.SelectMany((games, index) =>
            Enumerable.Range(0, games).Select(i => SklandHistoryServiceTests.Row($"{index}-{i}", "MULTI") with
            {
                EndTime = new DateTimeOffset(sunday.AddDays(index - 4))
            }));
        var map = SklandActivityHeatmap.Create(rows, 14, sunday);
        Assert.Equal(sunday, map.Days[^1].Date);
        Assert.Equal([0, 1, 2, 3, 4], map.Days.TakeLast(5).Select(day => day.Intensity));
    }
}
