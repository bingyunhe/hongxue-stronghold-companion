using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

// Both consumers belong to non-parallel collections because AppLogger is process-wide.
internal sealed class DiagnosticLog : IDisposable
{
    private const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
    private readonly FieldInfo path = typeof(AppLogger).GetField("_logFilePath", Flags)!;
    private readonly string? previous = AppLogger.LogFilePath;
    private readonly Func<bool> presence = (Func<bool>)typeof(AppLogger).GetField("_isGamePresent", Flags)!.GetValue(null)!;
    private readonly string file = Path.GetTempFileName();

    public DiagnosticLog()
    {
        path.SetValue(null, file);
        AppLogger.SetGamePresenceCheck(static () => true);
    }

    public string[] Lines => File.ReadAllLines(file);

    public void Dispose()
    {
        AppLogger.SetGamePresenceCheck(presence);
        path.SetValue(null, previous);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), Path.GetDirectoryName(Path.GetFullPath(file)));
        File.Delete(file);
    }
}

[Collection("Application logging")]
public sealed class SklandDirectClientTests
{
    internal sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Contains(request.RequestUri.Host, new[] { "as.hypergryph.com", "zonai.skland.com" });
            if (request.RequestUri.Host == "as.hypergryph.com") Assert.False(request.Headers.Contains("cred"));
            return respond(request);
        }
    }

    internal static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task FailureLogsContainOnlyMethodPathStatusAndExceptionType()
    {
        using var log = new DiagnosticLog();
        static string Marker() => Guid.NewGuid().ToString("N");
        var cred = Marker();
        var token = Marker();
        var uid = Marker();
        var scanId = Marker();
        var scanCode = Marker();
        var responseText = Marker();
        var forbidden = new List<string> { cred, token, uid, scanId, scanCode, responseText, "?" };
        int polls = 0, requests = 0, refreshes = 0;
        const string info = "/api/ms/game/arknights/garrison/info";
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.Headers.TryGetValues("sign", out var signatures)) forbidden.AddRange(signatures);
            var response = request.RequestUri!.AbsolutePath switch
            {
                "/general/v1/scan_status" => ++polls switch
                {
                    <= 3 => Json(JsonSerializer.Serialize(new { status = 99 + polls })),
                    4 => Json(JsonSerializer.Serialize(new { status = 0, data = new { scanCode } })),
                    _ => throw new HttpRequestException(responseText)
                },
                "/user/auth/v1/token_by_scan_code" => Json(JsonSerializer.Serialize(new { status = 0, data = new { token } })),
                "/user/oauth2/v2/grant" => Json(JsonSerializer.Serialize(new { status = 0, data = new { code = responseText } })),
                "/api/v1/user/auth/generate_cred_by_code" => Json(JsonSerializer.Serialize(new { code = 0, data = new { cred } })),
                "/api/v1/auth/refresh" => Json(JsonSerializer.Serialize(new { code = 0, data = new { token }, timestamp = ++refreshes })),
                info => ++requests switch
                {
                    1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    2 => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                    3 => new HttpResponseMessage(HttpStatusCode.Forbidden)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { code = 10001, message = responseText }))
                    },
                    4 => Json("{" + responseText),
                    5 => throw new HttpRequestException(responseText),
                    6 => throw new TaskCanceledException(responseText),
                    _ => throw new InvalidOperationException()
                },
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(response);
        }));
        var client = new SklandDirectClient(http);
        for (int i = 0; i < 3; i++) await client.PollAsync(scanId, default);
        var login = await client.PollAsync(scanId, default);
        Assert.Empty(log.Lines);
        void AssertRedacted(string text)
        {
            foreach (var value in forbidden)
                if (text.Contains(value)) Assert.Fail("Sensitive data found in diagnostics.");
        }
        var pollError = await Assert.ThrowsAsync<InvalidDataException>(() => client.PollAsync(scanId, default));
        AssertRedacted(pollError.ToString());
        for (int i = 0; i < 5; i++)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => client.LoadAsync(login.Cred!, uid, ""));
            AssertRedacted(error.ToString());
        }
        Assert.Equal((6, 2), (requests, refreshes));
        var lines = log.Lines;
        AssertRedacted(string.Join(Environment.NewLine, lines));
        Assert.Equal(new[]
        {
            "[WARN ] [Skland] GET /general/v1/scan_status transport error: HttpRequestException",
            $"[WARN ] [Skland] GET {info} failed: HTTP 503",
            $"[WARN ] [Skland] GET {info} failed: HTTP 401",
            $"[INFO ] [Skland] Signing token refreshed and retrying GET {info}",
            $"[WARN ] [Skland] GET {info} failed: HTTP 403",
            $"[WARN ] [Skland] GET {info} rejected: code=10001",
            $"[WARN ] [Skland] GET {info} parse failed: JsonException",
            $"[WARN ] [Skland] GET {info} transport error: HttpRequestException",
            $"[WARN ] [Skland] GET {info} transport error: TaskCanceledException"
        }, lines.Select(line => line[(line.IndexOf(']') + 2)..]));
    }

    internal const string BattleInfo = """
        {"activityId":"act3autochess","gameUserInfo":{"nickName":"测试博士","level":120,"channelName":"官服"},
         "career":{"totalTrophyCnt":107,"totalSingleBattleCnt":68,"totalSingleBattleWinCnt":42,"totalSingleBattleHardWinCnt":18,
                   "totalMultiBattleCnt":32,"totalMultiBattleWinCnt":19,"totalMultiBattleHardWinCnt":9,"totalBeLikeCnt":64,
                   "medal":{"current":4,"count":10},"bp":{"current":7890,"count":6000,"percent":131.5},
                   "normalTitles":[{"count":5},{"count":4}],"specialTitles":["first","second","third"]},
         "history":{"records":[{"id":"synced","versionId":"V3_1_1","modeType":"SINGLE","modeDifficulty":"HARD","bandId":"core",
           "gameEndTs":1796253600,"completeState":1,"killCnt":73,"passRound":15,
           "mode":"<color=#fff>规程等级 12</color>","titleId":"t","trophyBefore":30,"trophyAfter":42,
           "sceneId":"A","teamComplete":1,"syncCnt":3,"acBossInfo":[{"bossId":"boss_7","isHidden":true,"isKilled":true}],
           "chessSquad":[{"charId":"char_4098_vvana","equips":["gear"]},{"charId":"char_180_amgoat"}],
           "bondInfo":[{"bondId":"docShip","layer":30},{"bondId":"sniper","layer":12},
                       {"bondId":"assassin","layer":8},{"bondId":"swift","layer":5}]}],
           "favourRecords":[{"id":"synced"}]}}
        """;

    internal const string NestedResource = """
        {"resources":[
          {"versionInfo":{"versionId":"V3_1","activityId":"act3autochess","seasonName":"序列 I"},
           "chessInfo":{"old":{"charId":"char_4098_vvana","charName":"旧版名称"}},
           "titleInfo":{"t":{"name":"旧版称号"}},"bondInfo":{"legacyShip":{"name":"远见"}}},
          {"versionInfo":{"versionId":"V3_1_1","activityId":"act3autochess","seasonName":"序列 I"},
           "chessInfo":{"chess_1":{"chessId":"chess_1","charId":"char_4098_vvana","charName":"薇薇安娜","name":"棋子一"},
                        "chess_2":{"chessId":"chess_2","charId":"char_180_amgoat","charName":"艾雅法拉"},
                        "chess_3":{"charId":"char_1044_hsgma2","charName":"斩业星熊"},
                        "chess_4":{"charId":"char_1050_chen3","charName":"赤刃明霄陈"}},
           "bondInfo":{"docShip":{"name":"协防干员"},"sniper":{"name":"精准"},"assassin":{"name":"突袭"},"swift":{"name":"迅捷"}},
           "titleInfo":{"t":{"name":"一往无前"}},"equipInfo":{"gear":{"name":"人事部文档"}},
           "bandInfo":{"core":{"name":"众志合一"}},"bossInfo":{"boss_7":{"name":"隐秘敌人"}}},
          {"versionInfo":{"versionId":"V4","activityId":"second","seasonName":"序列 II"},
           "operatorMap":{"extra":{"name":"角峰"}}}]}
        """;

    [Fact]
    public void MatchingVersionFillsOnlyMissingSquadNamesFromOtherVersions()
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""
            {"career":{},"history":{"records":[{"id":"old","versionId":"V3_1","chessSquad":[
                {"charId":"char_4098_vvana"},{"charId":"char_1044_hsgma2"},{"charId":"char_1050_chen3"}]}]}}
            """);
        var result = SklandHistoryService.ParseGarrison(info, JsonSerializer.Deserialize<JsonElement>(NestedResource), "");
        var names = Assert.Single(result.Records).Names!.Operators;
        Assert.Equal(3, names.Count);
        Assert.Equal("旧版名称", names["char_4098_vvana"]);
        Assert.Equal("斩业星熊", names["char_1044_hsgma2"]);
        Assert.Equal("赤刃明霄陈", names["char_1050_chen3"]);
    }

    [Fact]
    public void ResolvesNestedVersionTablesAndBattleCounters()
    {
        var result = SklandHistoryService.ParseGarrison(JsonSerializer.Deserialize<JsonElement>(BattleInfo),
            JsonSerializer.Deserialize<JsonElement>(NestedResource), "");
        var row = Assert.Single(result.Records);
        Assert.Equal("薇薇安娜", row.Names!.Operators["char_4098_vvana"]);
        Assert.Equal("艾雅法拉", row.Names.Operators["char_180_amgoat"]);
        Assert.Equal(["协防干员", "精准", "突袭", "迅捷"], row.Covenants.Select(b => row.Names.Covenants[b.Id]));
        Assert.Equal("一往无前", row.Title);
        Assert.Equal("人事部文档", row.Names.Equipment["gear"]);
        Assert.Equal("众志合一", row.Names.Strategies["core"]);
        Assert.Equal("隐秘敌人", row.Names.Bosses["boss_7"]);
        var career = result.Career;
        Assert.Equal((68, 42, 18), (career.SingleGames, career.SingleWins, career.SingleHardWins));
        Assert.Equal((32, 19, 9), (career.MultiGames, career.MultiWins, career.MultiHardWins));
        Assert.Equal((9, 3), (career.NormalTitles, career.SpecialTitles));
        Assert.Equal([new HistoryChoice("act3autochess", "序列 I"), new HistoryChoice("second", "序列 II")], career.Seasons);
        Assert.Equal(7890, career.Bp.Current);
        Assert.Equal(6000, career.Bp.Count);
        Assert.Equal(100, career.Bp.Percent);
        Assert.Equal(40, career.Medals.Percent);
    }

    [Theory]
    [InlineData("""{"titleTypeCnt":{"NORMAL":9,"SPECIAL":3}}""")]
    [InlineData("""{"normalTitleCnt":9,"specialTitleCnt":3}""")]
    [InlineData("""{"normalTitles":[{"count":9}],"specialTitles":[{"count":2},{}]}""")]
    public void ReadsTitleCountsAndCapsCachedBp(string career)
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""{"history":{"records":[]},"career":""" + career + "}");
        var result = SklandHistoryService.ParseGarrison(info, JsonSerializer.Deserialize<JsonElement>("{}"), "");
        Assert.Equal((9, 3), (result.Career.NormalTitles, result.Career.SpecialTitles));
        var cached = JsonSerializer.Deserialize<SklandProgress>("""{"Current":7890,"Count":6000,"Percent":131.5}""");
        Assert.Equal(100, cached!.Percent);
    }

    [Fact]
    public void SignsRawEscapedQueryAndOrderedHeader()
    {
        Assert.Equal("0d3f744026c214c3fb93dfee2369c5c9",
            SklandDirectClient.Signature("sample", "/binding", "uid=1%202", "1700000000"));
        Assert.True(SklandDirectClient.CleanCred("  'sample,discard' ") == "sample");
        Assert.True(SklandDirectClient.CleanCred(" \"sample\" ") == "sample");
        Assert.Throws<InvalidDataException>(() => SklandDirectClient.CleanCred("a\r\nb"));
    }

    [Fact]
    public async Task ExchangesScanOnlyAfterConfirmationAndListsOnlyArknights()
    {
        var status = new Queue<int>([100, 101, 102, 0]);
        using var http = new HttpClient(new Handler(async request =>
        {
            var uri = request.RequestUri!;
            var body = request.Content == null ? default : JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync());
            switch (uri.AbsolutePath)
            {
                case "/general/v1/gen_scan/login":
                    Assert.Equal("4ca99fa6b56cc2ba", body.GetProperty("appCode").GetString());
                    return Json("""{"status":0,"data":{"scanId":"scan"}}""");
                case "/general/v1/scan_status":
                    Assert.True(uri.Query == "?scanId=scan");
                    return Json(JsonSerializer.Serialize(new { status = status.Dequeue(), data = new { scanCode = "confirmed" } }));
                case "/user/auth/v1/token_by_scan_code":
                    Assert.True(body.GetProperty("scanCode").GetString() == "confirmed");
                    return Json("""{"status":0,"data":{"token":"temporary"}}""");
                case "/user/oauth2/v2/grant":
                    Assert.Equal(0, body.GetProperty("type").GetInt32());
                    Assert.True(body.GetProperty("token").GetString() == "temporary");
                    return Json("""{"status":0,"data":{"code":"grant"}}""");
                case "/api/v1/user/auth/generate_cred_by_code":
                    Assert.Equal(1, body.GetProperty("kind").GetInt32());
                    Assert.True(body.GetProperty("code").GetString() == "grant");
                    return Json("""{"code":0,"data":{"cred":"sample"}}""");
                case "/api/v1/auth/refresh":
                    return new(HttpStatusCode.NotFound);
                case "/web/v1/auth/refresh":
                    Assert.True(request.Headers.GetValues("cred").Single() == "sample");
                    return Json("""{"code":0,"timestamp":1700000000,"data":{"token":"key"}}""");
                case "/api/v1/game/player/binding":
                    Assert.InRange(long.Parse(request.Headers.GetValues("timestamp").Single()), 1700000000, 1700000010);
                    Assert.True(request.Headers.Contains("sign"));
                    return Json("""
                        {"code":0,"data":{"list":[{"appCode":"other"},{"appCode":"arknights","bindingList":[
                          {"uid":"player","nickName":"博士","channelMasterId":"2","isDefault":true}]}]}}
                        """);
                default: throw new InvalidOperationException();
            }
        }));
        var client = new SklandDirectClient(http);
        var id = await client.BeginScanAsync(default);
        foreach (var expected in new[] { SklandScanState.Waiting, SklandScanState.Scanned, SklandScanState.Expired })
            Assert.Equal(expected, (await client.PollAsync(id, default)).State);
        var login = await client.PollAsync(id, default);
        Assert.Equal(SklandScanState.Authorized, login.State);
        var role = Assert.Single(await client.RolesAsync(login.Cred!, default));
        Assert.Equal("博士 · B服（默认）", role.Label);
        Assert.Equal("2", role.ChannelMasterId);
        Assert.Equal("1_player_2", role.SkGameRole);
    }

    [Theory]
    [InlineData("官服", "", "1")]
    [InlineData("渠道B服", "", "2")]
    [InlineData("BiLiBiLi", "", "2")]
    [InlineData("官服", "7", "7")]
    public void RoleHeaderUsesExplicitChannelOrLegacyServer(string server, string channel, string expected)
    {
        var role = JsonSerializer.Deserialize<SklandRole>(JsonSerializer.Serialize(new { Uid = "u", Nickname = "博士", Server = server, IsDefault = true }))!;
        if (channel.Length != 0) role = role with { ChannelMasterId = channel };
        Assert.Equal("1_u_" + expected, role.SkGameRole);
    }

    [Fact]
    public async Task GuideRequestsUseSignedEscapedQueryAndExactCompactBody()
    {
        var role = new SklandRole("game", "博士", "B服", false);
        var paths = new List<string>();
        int refresh = 0;
        const string prefix = "/web/v1/game/garrison/guide/";
        var query = new SklandGuideQuery("甲 /乙", "core", ["a", "b"], "strategy") { SortType = 2 };
        using var http = new HttpClient(new Handler(async request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v1/auth/refresh")
            {
                refresh++;
                return Json("""{"code":0,"data":{"token":"test"}}""");
            }
            Assert.StartsWith(prefix, uri.AbsolutePath);
            var action = uri.AbsolutePath[prefix.Length..];
            paths.Add(action);
            Assert.Equal("1_game_2", request.Headers.GetValues("sk-game-role").Single());
            Assert.Equal("https://game.skland.com", request.Headers.GetValues("Origin").Single());
            Assert.Equal("https://game.skland.com/", request.Headers.Referrer!.AbsoluteUri);
            var payload = request.Content == null ? uri.Query.TrimStart('?') : await request.Content.ReadAsStringAsync();
            var timestamp = request.Headers.GetValues("timestamp").Single();
            Assert.True(request.Headers.GetValues("sign").Single() == SklandDirectClient.Signature("test", uri.AbsolutePath, payload, timestamp));
            if (action is "index" or "collected" or "my-guides")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                const string page = "seasonId=s%201&pageSize=10&pageToken=next%2B%2F";
                if (action == "index")
                {
                    Assert.StartsWith("source=COMMUNITY&sortType=2&" + page, payload);
                    Assert.True(query.MatchesRequest(uri));
                }
                else Assert.Equal(page, payload);
                return Json("""{"code":0,"data":{"list":[],"hasMore":true,"pageToken":"more"}}""");
            }
            if (action is "can-create" or "resource")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Json(action == "can-create" ? """{"code":0,"data":{"canCreate":true,"reason":""}}"""
                    : """{"code":0,"data":{"chars":[{"charId":"op","name":"角峰"}],"items":[],"strategies":[]}}""");
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(Encoding.UTF8.GetBytes(payload), await request.Content.ReadAsByteArrayAsync());
            if (action == "create")
            {
                var body = JsonSerializer.Deserialize<JsonElement>(payload);
                Assert.Equal("阵容", body.GetProperty("title").GetString());
                Assert.Equal("op", body.GetProperty("tabs")[0].GetProperty("recChars")[0].GetProperty("charId").GetString());
                Assert.Equal(JsonSerializer.Serialize(body), payload);
                return Json("""{"code":0,"data":{"guideId":"created"}}""");
            }
            Assert.Equal("""{"guideId":"g"}""", payload);
            return Json("""{"code":0,"data":null}""");
        }));
        var client = new SklandDirectClient(http);
        foreach (var section in new[] { "square", "collected", "published" })
            Assert.Equal("more", (await client.LoadGuidePageAsync("sample,ignored", role, section, "next+/", query, "s 1", default)).Next);
        foreach (var kind in new[] { "liked", "collected" })
            foreach (var active in new[] { true, false })
                await client.SetGuideReactionAsync("sample", role, "g", kind, active, default);
        Assert.True((await client.CanCreateGuideAsync("sample", role, default)).CanCreate);
        var resource = await client.LoadGuideResourceAsync("sample", role, default);
        var draft = new SklandPublishDraft("阵容", "", [], [new("成型", true, null, null, [new("角峰", false, "", "")], [], "")]);
        Assert.Equal("created", await client.CreateGuideAsync("sample", role, draft, resource, default));
        Assert.Equal(["index", "collected", "my-guides", "like", "cancel-like", "collect", "cancel-collect", "can-create", "resource", "create"], paths);
        Assert.Equal(1, refresh);
        client.ClearSigningCache("sample");
        await client.CanCreateGuideAsync("sample", role, default);
        Assert.Equal(2, refresh);
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(422, true)]
    [InlineData(408, false)]
    [InlineData(500, false)]
    public async Task OnlyGuideParameterRefusalsAreDefinitive(int status, bool rejected)
    {
        int posts = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/refresh"))
                return Task.FromResult(Json(JsonSerializer.Serialize(new { code = 0, data = new { token = "fixture" } })));
            if (request.Method == HttpMethod.Post) posts++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
        }));
        var client = new SklandDirectClient(http);
        SklandRole role = new("u", "", "官服", false);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CanCreateGuideAsync("sample", role, default));
        Task Create() => client.CreateGuideAsync("sample", role, new("阵容", "", [], []), default, default);
        if (rejected)
            Assert.Contains($"HTTP {status}", (await Assert.ThrowsAsync<SklandGuideRejectedException>(Create)).Message);
        else await Assert.ThrowsAsync<InvalidDataException>(Create);
        Assert.Equal(1, posts);
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(10000, false)]
    [InlineData(403, false)]
    [InlineData(401, true)]
    [InlineData(10000, true)]
    [InlineData(403, true)]
    public async Task CachedRejectionRetriesOriginalPostExactlyOnce(int error, bool rejectAgain)
    {
        int refresh = 0, posts = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/refresh"))
                return Json(JsonSerializer.Serialize(new { code = 0, data = new { token = (++refresh).ToString() } }));
            if (path.EndsWith("/can-create")) return Json("""{"code":0,"data":{"canCreate":false,"reason":"资格不足"}}""");
            Assert.EndsWith("/like", path);
            var body = await request.Content!.ReadAsStringAsync();
            Assert.Equal("""{"guideId":"g"}""", body);
            var timestamp = request.Headers.GetValues("timestamp").Single();
            Assert.True(request.Headers.GetValues("sign").Single() == SklandDirectClient.Signature(refresh.ToString(), path, body, timestamp));
            if (++posts > 1 && !rejectAgain) return Json("""{"code":0,"data":{}}""");
            if (error == 401) return new(HttpStatusCode.Unauthorized);
            return Json(JsonSerializer.Serialize(new { code = error, message = error == 403 ? "签名失败" : "过期" }));
        }));
        var client = new SklandDirectClient(http);
        SklandRole role = new("u", "", "官服", false);
        Assert.Equal((false, "资格不足"), await client.CanCreateGuideAsync("sample", role, default));
        Task Send() => client.SetGuideReactionAsync("sample", role, "g", "liked", true, default);
        if (rejectAgain)
            Assert.Contains(error == 403 ? "签名" : "重新登录", (await Assert.ThrowsAsync<InvalidDataException>(Send)).Message);
        else await Send();
        Assert.Equal((2, 2), (refresh, posts));
    }

    internal const string Info = """
        {"activityId":"act3autochess","gameUserInfo":{"nickName":"测试博士","level":120,"channelName":"官服"},
         "career":{"totalTrophyCnt":350,"singleGameCnt":20,"singleWinCnt":15,"singleHardWinCnt":7,
                   "multiGameCnt":10,"multiWinCnt":8,"multiHardWinCnt":4,"totalBeLikeCnt":12,
                   "medal":{"current":3,"count":4},"bp":{"current":12,"count":30,"percent":40},
                   "titleInfo":{"normalCnt":5,"specialCnt":2}},
         "history":{"records":[{"id":"synced","modeType":"SINGLE","modeDifficulty":"HARD","bandId":"core",
           "gameEndTs":1796253600,"completeState":1,"killCnt":73,"passRound":15,
           "mode":"<color=#fff>规程等级 12</color>","titleId":"t","trophyBefore":30,"trophyAfter":42,
           "sceneId":"A","teamComplete":1,"syncCnt":3,"acBossInfo":[{"bossId":"boss_7","isHidden":true,"isKilled":true}],
           "chessSquad":[{"charId":"op","equips":["gear"]},{"charId":"char_1044_hsgma2"},{"charId":"char_1050_chen3"}],
           "bondInfo":[{"bondId":"ursusShip","activate":3,"layer":30}]}],
           "favourRecords":[{"id":"synced"},{"id":"old-star"}]}}
        """;
    internal const string Resource = """
        {"titleInfo":{"t":{"name":"一往无前"}},"charInfo":{"op":{"name":"角峰"}},"equipInfo":{"gear":"人事部文档"},
         "bossInfo":{"boss_7":"隐秘敌人"},"bandInfo":{"core":"众志合一"},"bondInfo":{"ursusShip":"乌萨斯"},
         "versionList":[{"activityId":"act3autochess","name":"序列 I"},{"activityId":"second","name":"序列 II"}]}
        """;

    [Fact]
    public async Task DecodesBase64JoinsDictionariesAndMergesOfficialFavorites()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/refresh")) return Task.FromResult(Json("""{"code":0,"data":{"token":"sample"}}"""));
            if (uri.AbsolutePath.EndsWith("/resource"))
            {
                Assert.True(uri.Query == "?activityId=act3autochess");
                return Task.FromResult(Json("""{"code":0,"data":""" + Resource + "}"));
            }
            Assert.True(uri.Query == "?uid=example%20id&activityId=act3autochess");
            var response = Json(JsonSerializer.Serialize(new { code = 0, data = new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes(Info)) } }));
            response.Headers.Add("x-transformed", "base64");
            return Task.FromResult(response);
        }));
        var game = await new SklandDirectClient(http).LoadAsync("sample", "example id", "act3autochess");
        Assert.Equal(2, game.Records.Length);
        Assert.All(game.Records, r => Assert.True(r.IsOfficialFavorite));
        var row = game.Records[0];
        Assert.Equal("规程等级 12", row.DifficultyLabel);
        Assert.Equal("规程等级 9-14", (row with { ModeLabel = "" }).DifficultyLabel);
        Assert.Equal("+12", row.TrophyBadge);
        foreach (int? after in new int?[] { null, 30, 29 }) Assert.Empty((row with { TrophyAfter = after }).TrophyBadge);
        Assert.Equal(("一往无前", "A", 1, 3), (row.Title, row.SceneId, row.TeamComplete, row.SyncCnt));
        Assert.True(row.Bosses.Single().IsHidden);
        Assert.Equal(3, row.Covenants.Single().Activate);
        Assert.Equal("隐秘敌人", row.Names!.Bosses["boss_7"]);
        Assert.Equal("角峰", row.Names.Operators["op"]);
        Assert.Equal("乌萨斯", row.Names.Covenants["ursus"]);
        Assert.Equal("人事部文档", row.Names.Equipment["gear"]);
        Assert.Equal("众志合一", row.Names.Strategies["core"]);
        var career = game.Career;
        Assert.Equal(("测试博士", 120, "官服"), (career.Nickname, career.Level, career.Server));
        Assert.Equal((350, 12, 5, 2), (career.TotalTrophyCnt, career.TotalBeLikeCnt, career.NormalTitles, career.SpecialTitles));
        Assert.Equal((20, 15, 7), (career.SingleGames, career.SingleWins, career.SingleHardWins));
        Assert.Equal((10, 8, 4), (career.MultiGames, career.MultiWins, career.MultiHardWins));
        Assert.Equal(2, career.Seasons.Length);
        Assert.Equal(new SklandProgress(3, 4, 75), career.Medals);
        Assert.Equal(new SklandProgress(12, 30, 40), career.Bp);
    }

    [Theory]
    [InlineData(401, "失效")]
    [InlineData(10001, "失效")]
    [InlineData(403, "签名")]
    [InlineData(-1, "网络")]
    public async Task NeverEchoesErrorsOrCredentials(int code, string hint)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(code switch
        {
            401 => new HttpResponseMessage(HttpStatusCode.Unauthorized),
            -1 => throw new HttpRequestException("sensitive-marker"),
            _ => Json(JsonSerializer.Serialize(new { code, message = (code == 403 ? "签名" : "") + "sensitive-marker" }))
        })));
        var failed = await Assert.ThrowsAsync<InvalidDataException>(() => new SklandDirectClient(http).RolesAsync("sensitive-marker", default));
        Assert.Contains(hint, failed.Message);
        Assert.DoesNotContain("sensitive-marker", failed.ToString());
    }

    [Fact]
    public async Task DpapiRoundTripIsLocalAndExcludedFromPortableFiles()
    {
        var directory = Directory.CreateTempSubdirectory("skland-protection-");
        try
        {
            var settings = Path.Combine(directory.FullName, "settings");
            var store = new SklandCredentialStore(settings);
            var value = new SklandCredential("private-marker", new("role-marker", "测试", "官服", true), "season");
            await store.SaveAsync(value);
            Assert.True(value == await store.LoadAsync());
            var bytes = await File.ReadAllBytesAsync(Path.Combine(settings, SklandCredentialStore.FileName));
            Assert.DoesNotContain("private-marker", Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain("role-marker", Encoding.UTF8.GetString(bytes));
            var cache = new SklandHistoryCache(Path.Combine(directory.FullName, "data", "skland-history.json"));
            cache.MergeAndSave(value.ArchiveKey, [SklandHistoryServiceTests.Row("one", "SINGLE")]);
            var export = Path.Combine(directory.FullName, "config.zip");
            var report = Path.Combine(directory.FullName, "feedback.zip");
            ConfigurationArchive.Export(directory.FullName, export, ConfigurationScope.Full);
            new FeedbackReport("test", "", null).Export(report, "test", "cred: private-marker\ntoken=private-marker",
                """{"uid":"role-marker"}""", false);
            foreach (var file in new[] { export, report })
            {
                using var zip = ZipFile.OpenRead(file);
                Assert.NotEmpty(zip.Entries);
                foreach (var entry in zip.Entries)
                {
                    Assert.DoesNotContain(SklandCredentialStore.FileName, entry.FullName);
                    using var reader = new StreamReader(entry.Open());
                    var text = await reader.ReadToEndAsync();
                    Assert.False(text.Contains("private-marker") || text.Contains("role-marker"));
                }
            }
            await store.ClearAsync();
            Assert.Null(await store.LoadAsync());
        }
        finally { directory.Delete(true); }
    }
}
