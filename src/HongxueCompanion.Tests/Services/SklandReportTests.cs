using System.Net;
using System.Net.Http;
using System.Text.Json;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class SklandReportTests
{
    [Theory]
    [InlineData("""{"url":"https://example.org/image"}""", "https://example.org/image")]
    [InlineData("\"https://example.org/image\"", "https://example.org/image")]
    [InlineData("{}", null)]
    [InlineData("null", null)]
    public void ParseMasterVictoriesAndAvatar(string avatar, string? expected)
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""
            {"history":{"records":[]},"career":{"bandBadges":[{"id":"a","masterVictor":true},
                {"id":"b","masterVictor":false},{"id":"c"},{"id":"a","masterVictor":true},{"masterVictor":true}]},
                "gameUserInfo":{"avatar":
            """ + avatar + "}}");
        var career = SklandHistoryService.ParseGarrison(info, JsonSerializer.Deserialize<JsonElement>("{}"), "season").Career;
        Assert.Equal(["a"], career.MasterStrategyIds!);
        Assert.True(career.IsMaster("a"));
        Assert.False(career.IsMaster("b"));
        Assert.Equal(expected, career.AvatarUrl);
    }

    [Theory]
    [InlineData("""[{"id":"band_amiya","masterVictor":false},{"id":"band_bonus","masterVictor":false}]""", true, false)]
    [InlineData("""[{"id":"band_amiya","masterVictor":true},{"id":"band_bonus","masterVictor":false}]""", true, true)]
    [InlineData("[]", false, false)]
    public void ReportUsesCurrentSeasonBadgesWithoutRequiringMasterVictory(string badges, bool earned, bool master)
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""
            {"history":{"records":[]},"career":{"bandBadges":
            """ + badges + "}}");
        var career = SklandHistoryService.ParseGarrison(info, JsonSerializer.Deserialize<JsonElement>("{}"), "season").Career;
        var catalogue = new SklandHistoryService([], [], [], new CovenantCalculator([], [], new Dictionary<string, string>()),
            new Dictionary<string, string>());
        var main = SklandHistoryServiceTests.Row("one", "SINGLE") with { StrategyId = "band_amiya" };
        var report = SklandReport.Create([main, main with { Id = "two" }, main with { Id = "three", StrategyId = "band_bonus" }],
            career, catalogue, []);
        Assert.Equal(earned, report.Strategy!.HasSpecialBadge);
        Assert.Equal(earned, report.Alternate!.HasSpecialBadge);
        Assert.Equal(master, report.Strategy.IsMaster);
        Assert.False(report.Alternate.IsMaster);
    }

    [Fact]
    public void SeasonPeakIsIndependentOfBestClearAndFavorites()
    {
        Operator[] operators = [new() { Name = "角峰", IconPath = "yak.png", Tier = 5 }];
        var catalogue = new SklandHistoryService(operators, [], [new() { Id = "core", Name = "众志合一", IconPath = "core.png" }],
            new CovenantCalculator(operators, [], new Dictionary<string, string>()), new Dictionary<string, string>());
        var career = SklandHistoryService.ParseGarrison(JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.BattleInfo),
            JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.NestedResource), "").Career with { MasterStrategyIds = ["core"] };
        var end = DateTimeOffset.Now;
        var loss = SklandHistoryServiceTests.Row("loss", "SINGLE") with
        {
            StrategyId = "core", Operators = [new("角峰", false, "", "")], Covenants = [new("yan", 420)],
            EndTime = end, StartTime = end.AddHours(-1)
        };
        var clear = loss with
        {
            Id = "clear", Success = true, PassRound = 15, ModeLabel = "规程等级 15", StrategyId = "other",
            Operators = [new("角峰", true, "", ""), .. Enumerable.Range(0, 9).Select(i => new SklandHistoryOperator($"op-{i}", false, "", ""))],
            Bosses = [new("boss_1", true, true), new("boss_2", true), new("boss_3", false)],
            Covenants = [new("sunt", 999), new("ursus", 366)], SyncCnt = 3, CoinSpent = 151, Kills = 250
        };
        var report = SklandReport.Create([loss, clear, loss with { Id = "win", Success = true, Covenants = [new("ursus", 180)] }],
            career, catalogue, [new() { EnemyId = "enemy_9013_acstmk", Name = "隐秘", IconPath = "hidden.png" }]);
        Assert.Equal((107, 64, 67, 1, 1), (report.Trophies, report.Likes, report.Totals.Rate, report.Totals.Hidden, report.Totals.Ordinary));
        Assert.Equal(TimeSpan.FromHours(3), report.Totals.Duration);
        Assert.Contains("蚀刻章 4/10 · BP 已满级", report.Progress);
        Assert.Equal(new ReportStrategy("众志合一", "core.png", 2, 50, true, true), report.Strategy);
        Assert.Equal(100, report.Alternate!.WinRate);
        Assert.False(report.Alternate.IsMaster);
        Assert.False(report.Alternate.HasSpecialBadge);
        Assert.Equal(new ReportCovenant("炎", 420, 1), report.Peak);
        Assert.Equal(new ReportCovenant("乌萨斯", 366, 2), Assert.Single(report.Common));
        Assert.Equal(5, report.TopOperators.Length);
        Assert.Equal(new ReportOperator("角峰", "yak.png", 3), report.TopOperators[0]);
        var match = Assert.IsType<ReportHighlight>(report.Highlight);
        Assert.Equal(("规程等级 15", 15, "other", 366, 151, 250, 3),
            (match.Difficulty, match.Round, match.Strategy, match.Peak!.Layer, match.Coins, match.Kills, match.SyncCount));
        Assert.Equal(8, match.Squad.Length);
        Assert.True(match.Squad[0].IsElite);
        Assert.Equal(2, match.Bosses.Length);
        Assert.Equal(new ReportBoss("boss_2", null, false), match.Bosses[0]);
        Assert.Equal(new ReportBoss("隐秘", "hidden.png", true), match.Bosses[1]);
        var interrupted = SklandReport.Create([loss, clear with { Success = false }], null, catalogue, []);
        Assert.False(interrupted.Highlight!.Success);
        Assert.Equal(420, interrupted.Highlight.Peak!.Layer);
        Assert.Null(SklandReport.Create([], null, catalogue, []).Highlight);
    }

    [Fact]
    public void ReportKeepsSourceOrderWithinEachBossGroupAndOmitsSurvivors()
    {
        var catalogue = new SklandHistoryService([], [], [], new CovenantCalculator([], [], new Dictionary<string, string>()),
            new Dictionary<string, string>());
        var row = SklandHistoryServiceTests.Row("clear", "SINGLE") with
        {
            Success = true, Covenants = [new("ursus", 120)],
            Bosses = [new("boss_8", true), new("boss_7", true), new("boss_1", true, true),
                new("boss_3", false), new("boss_2", true), new("boss_10", false, true)]
        };
        var bosses = SklandReport.Create([row], null, catalogue, []).Highlight!.Bosses;
        Assert.Equal(["boss_7", "boss_2", "boss_8", "boss_1"], bosses.Select(b => b.Name));
        Assert.Equal([false, false, true, true], bosses.Select(b => b.IsHidden));
    }

    [Fact]
    public async Task AvatarOnlyDownloadsChangedHttpsUrlsAndFallsBackOnInvalidImages()
    {
        var folder = Directory.CreateTempSubdirectory("skland-avatar-");
        try
        {
            const string url = "https://zonai.skland.com/avatar.png";
            int calls = 0;
            using var client = new HttpClient(new SklandDirectClientTests.Handler(request =>
            {
                calls++;
                Assert.False(request.Headers.Contains("cred"));
                var bytes = request.RequestUri!.AbsoluteUri == url
                    ? File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "icons", "operators", "角峰.png"))
                    : new byte[] { 1, 2, 3 };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            }));
            var cache = new SklandAvatarCache(folder.FullName, client);
            Assert.Null(cache.Read(url));
            Assert.Null(await cache.DownloadChangedAsync(null, "file:///avatar.png"));
            Assert.Null(await cache.DownloadChangedAsync(null, null));
            Assert.NotNull(await cache.DownloadChangedAsync(null, url));
            Assert.Null(await cache.DownloadChangedAsync(url, url));
            Assert.True(new SklandAvatarCache(folder.FullName).Read(url)!.IsFrozen);
            Assert.Equal(1, calls);
            Assert.Null(await cache.DownloadChangedAsync(url, url + "/broken"));
            Assert.Null(cache.Read(url + "/broken"));
            Assert.Equal(2, calls);
        }
        finally { folder.Delete(true); }
    }
}
