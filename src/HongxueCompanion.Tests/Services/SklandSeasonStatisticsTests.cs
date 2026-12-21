using HongxueCompanion.Core.Services;
using static HongxueCompanion.Core.Services.SklandSeasonStatistics;
using static HongxueCompanion.Tests.Services.SklandHistoryServiceTests;

namespace HongxueCompanion.Tests.Services;

public sealed class SklandSeasonStatisticsTests
{
    [Fact]
    public void PhaseLabelsAndGuideVersionNames()
    {
        Assert.Equal(["全部阶段", "协议开放 11-08~12-02 · 24天", "1.0.1 12-02~？"],
            Phases(SequenceOne, []).Select(p => p.Label));
        Assert.Equal("协议开放", VersionName("V3_1"));
        Assert.Equal("1.0.1", VersionName("V3_1_1"));
        Assert.Equal("V4_1", VersionName("V4_1"));
    }

    [Fact]
    public void OnlyStackingBondsEnterSeasonStatistics()
    {
        var row = Row("test", "SINGLE") with { EndTime = DateTimeOffset.Now,
            Covenants = [new("sunt", 12), new("suntShip", 5), new("zero", 0), new("ursus", 3)] };
        Assert.Equal("ursus", Assert.Single(Covenants([row])).Id);
        Assert.Equal("ursus", Assert.Single(Layers([row], Difficulty(row), "")).Covenant.Id);
        Assert.Empty(Layers([row], Difficulty(row), "zero"));
    }

    [Theory]
    [InlineData("SINGLE", "FAST", "极速模拟")]
    [InlineData("SINGLE", "FUNNY", "规程等级 1-4")]
    [InlineData("SINGLE", "NORMAL", "规程等级 5-8")]
    [InlineData("SINGLE", "HARD", "规程等级 9-14")]
    [InlineData("SINGLE", "ABYSS", "规程等级 15-20")]
    [InlineData("MULTI", "FUNNY", "标准模拟")]
    [InlineData("MULTI", "NORMAL", "险境模拟")]
    [InlineData("MULTI", "HARD", "绝境模拟")]
    [InlineData("MULTI", "ABYSS", "终极模拟")]
    [InlineData("SINGLE", "7", "规程等级 7")]
    public void MapsModeAndDifficultyTogether(string mode, string code, string label) =>
        Assert.Equal(label, Difficulty(Row("game", mode) with { Difficulty = code }));

    [Theory]
    [InlineData("2026-11-07T15:59:59Z", "", "", "")]
    [InlineData("2026-11-07T16:00:00Z", "", "P0", "协议开放")]
    [InlineData("2026-12-02T04:44:00+08:00", "", "P0", "协议开放")]
    [InlineData("2026-12-02T01:59:59Z", "V3_1", "P0", "协议开放")]
    [InlineData("2026-12-02T10:00:00+08:00", "V3_1", "P1", "1.0.1")]
    [InlineData("2026-12-02T04:44:00+08:00", "V3_1_1", "P1", "1.0.1")]
    [InlineData(null, "V3_1_1", "P1", "1.0.1")]
    [InlineData("2027-04-30T15:59:59Z", "", "P1", "1.0.1")]
    [InlineData("2027-04-30T16:00:00Z", "", "P1", "1.0.1")]
    public void UsesSeasonTimestampAndVersionWithoutDoubleCounting(string? time, string version, string phase, string label)
    {
        var row = Row("game", "SINGLE") with { EndTime = time is null ? null : DateTimeOffset.Parse(time), VersionId = version };
        Assert.True(InPhase(row, SequenceOne, ""));
        Assert.Equal(phase == "P0", InPhase(row, SequenceOne, "P0"));
        Assert.Equal(phase == "P1", InPhase(row, SequenceOne, "P1"));
        Assert.Equal(label, RecordVersionName(row));
        Assert.False(InPhase(row, "next", ""));
        var future = row with { SeasonId = "next", VersionId = "new", EndTime = null };
        Assert.Equal(["", "version:new"], Phases("next", [row, future]).Select(p => p.Id));
        Assert.True(InPhase(future, "next", "version:new"));
        Assert.False(InPhase(row with { EndTime = null }, SequenceOne, "P0"));
    }

    [Fact]
    public void TotalsCountOnlyKilledBossesAndPositiveDurations()
    {
        var start = DateTimeOffset.UtcNow;
        var row = Row("a", "SINGLE") with { Success = true, StartTime = start, EndTime = start.AddHours(206).AddMinutes(14),
            Bosses = [new("boss_8", true), new("boss_9", true), new("boss_10", true), new("boss_14", true),
                new("boss_15", true), new("boss_16", true), new("boss_1", true), new("boss_17", false), new("boss_8", false)] };
        var totals = Totals([row, Row("b", "MULTI"), Row("c", "SINGLE") with { StartTime = start, EndTime = start.AddDays(-1) }]);
        Assert.Equal((3, 33, 6, 1), (totals.Games, totals.Rate, totals.Hidden, totals.Ordinary));
        Assert.Equal("206 小时 14 分", FormatDuration(totals.Duration));
        Assert.Equal("27 分", FormatDuration(TimeSpan.FromMinutes(27)));
        Assert.Equal(0, Totals([]).Rate);
    }

    [Fact]
    public void PreferencesDeduplicatePerGameAndLinkTheHighestGame()
    {
        var rows = Enumerable.Range(0, 7).Select(i => Row(i.ToString(), "MULTI") with { StrategyId = "s" + i,
            Success = i % 2 == 0, Covenants = [new("common", i), new("common", 1), new("bond" + i, i)] }).ToList();
        rows.Add(rows[0] with { Id = "extra", Success = false });
        var strategies = Strategies(rows);
        Assert.Equal(5, strategies.Length);
        Assert.Equal(("s0", 2, 1), (strategies[0].Id, strategies[0].Games, strategies[0].Completed));
        var bonds = Covenants(rows);
        Assert.Equal(5, bonds.Length);
        Assert.Equal(("common", 8, 6, "6"), (bonds[0].Id, bonds[0].Games, bonds[0].Layer, bonds[0].Best.Id));
    }

    [Fact]
    public void RankingsBreakTiesAndTakeFiveAfterSorting()
    {
        (string Id, int Games, int Wins, int Layer)[] entries =
            [("a", 3, 1, 3), ("b", 2, 1, 4), ("c", 2, 2, 7), ("f", 1, 1, 8), ("e", 1, 1, 7), ("d", 1, 1, 7)];
        var rows = entries.SelectMany(entry => Enumerable.Range(0, entry.Games).Select(i => Row(entry.Id + i, "MULTI") with
            {
                StrategyId = entry.Id, Success = i < entry.Wins, Covenants = [new(entry.Id, entry.Layer)],
                Operators = [new(entry.Id, false, "", "")]
            })).ToArray();
        Assert.Equal(["a", "c", "b", "d", "e"], Strategies(rows).Select(p => p.Id));
        Assert.Equal(["c", "d", "e", "f", "b"], Strategies(rows, byWinRate: true).Select(p => p.Id));
        Assert.Equal(["a", "c", "b", "d", "e"], Operators(rows).Select(p => p.Id));
        Assert.Equal(["c", "d", "e", "f", "b"], Operators(rows, byWinRate: true).Select(p => p.Id));
        Assert.Equal(["a", "c", "b", "f", "d"], Covenants(rows).Select(p => p.Id));
        Assert.Equal(["f", "c", "d", "e", "b"], Covenants(rows, byMaxLayer: true).Select(p => p.Id));
        Assert.Empty(Strategies([Row("missing", "SINGLE")]));
        Assert.Empty(Covenants([]));
        Assert.Empty(Operators([]));
    }

    [Fact]
    public void OperatorsCountEachNameOncePerGameAndIncludeEmptySquadsInPickRate()
    {
        var row = Row("a", "MULTI") with
        {
            Success = true,
            Operators = [new("yak", false, "", ""), new("yak", true, "", ""), new("alias", false, "", "")],
            Names = new(new() { ["yak"] = "角峰", ["alias"] = "角峰" }, [], [], [], [])
        };
        var second = row with { Id = "b", Success = false, Names = null, Operators = [row.Operators[0]] };
        var all = Assert.Single(Operators([second, row]));
        Assert.Equal(("角峰", 2, 1, 100, 50), (all.Name, all.Games, all.Completed, all.PickRate, all.WinRate));
        var some = Assert.Single(Operators([row, second, Row("empty", "MULTI")], byWinRate: true));
        Assert.Equal((67, 50), (some.PickRate, some.WinRate));
    }

    [Fact]
    public void WinRateOrderingUsesUnroundedFractions()
    {
        var rows = Enumerable.Range(0, 201).Select(i => Row(i.ToString(), "SINGLE") with
        {
            StrategyId = i < 101 ? "a" : "b", Success = i < 50 || i is >= 101 and < 151,
            Operators = [new(i < 101 ? "a" : "b", false, "", "")]
        }).ToArray();
        Assert.Equal("b", Strategies(rows, true)[0].Id);
        Assert.Equal("b", Operators(rows, true)[0].Id);
    }

    [Fact]
    public void LayerSelectionFiltersBeforeTakingTenThenSortsChronologically()
    {
        var start = DateTimeOffset.UtcNow;
        var rows = Enumerable.Range(0, 24).Select(i => Row(i.ToString(), i == 23 ? "SINGLE" : "MULTI") with {
            Difficulty = "HARD", StartTime = start.AddHours(i), Covenants = i % 2 == 0 ? [new("a", i), new("b", i + 5)] : [new("b", i)] }).ToArray();
        var all = Layers(rows, "绝境模拟", "");
        Assert.Equal(10, all.Length);
        Assert.Equal(("13", "22", 27), (all[0].Record.Id, all[^1].Record.Id, all[^1].Covenant.Layer));
        var selected = Layers(rows.Reverse(), "绝境模拟", "a");
        Assert.Equal(Enumerable.Range(2, 10).Select(i => i * 2), selected.Select(p => p.Covenant.Layer));
        Assert.Equal(13, selected.Average(p => p.Covenant.Layer));
        Assert.Empty(Layers(rows, "极速模拟", ""));
    }

    [Fact]
    public void OldArchiveCanBeStarredAndKeepsAccountMetadataAcrossSync()
    {
        var dir = Directory.CreateTempSubdirectory("season-cache-");
        var path = Path.Combine(dir.FullName, "skland-history.json");
        try
        {
            var row = Row("same", "MULTI");
            var cache = new SklandHistoryCache(path);
            var oldRow = System.Text.Json.JsonSerializer.SerializeToNode(row)!.AsObject();
            oldRow.Remove("IsFavorite");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { LastAccount = "a", Accounts = new { a = new[] { oldRow } } }));
            Assert.Null(cache.Snapshot(null).Profile);
            cache.ToggleFavorite("a", "same");
            var profile = new SklandHistoryAccount("昵称", "https://example.test/icon.png", DateTimeOffset.UtcNow);
            cache.MergeAndSave("a", [row with { Success = true }], profile);
            cache.MergeAndSave("b", [row]);
            var reopened = new SklandHistoryCache(path);
            Assert.False(Assert.Single(reopened.Read(null)).IsFavorite);
            Assert.Equal(profile, reopened.Snapshot("a").Profile);
            Assert.True(Assert.Single(reopened.Read("a")).IsFavorite);
            Assert.True(Assert.Single(reopened.Read("a")).Success);
            reopened.ToggleFavorite("a", "same");
            Assert.False(Assert.Single(reopened.Read("a")).IsFavorite);
        }
        finally { File.Delete(path); dir.Delete(); }
    }
}
