using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

internal static class SklandQueryAssertions
{
    internal static bool MatchesRequest(this SklandGuideQuery query, Uri uri)
    {
        var values = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return (values["titleKeyword"] ?? "") == query.Title && values["seasonBondId"] == query.Core
            && values["strategyId"] == query.Strategy && query.Extra.Order().SequenceEqual((values.GetValues("regularBondIds") ?? []).Order());
    }
}

public class SklandGuideQueryTests
{
    [Theory]
    [InlineData("""{"hasMore":true,"list":[]}""")]
    [InlineData("""{"hasMore":true,"list":[],"pageToken":null}""")]
    [InlineData("""{"hasMore":true,"list":[],"pageToken":""}""")]
    [InlineData("""{"hasMore":true,"list":[],"pageToken":"current"}""")]
    public void MorePagesRequireANewCursor(string json)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(json);
        var error = Assert.Throws<InvalidDataException>(() => SklandGuideCatalogue.ReadPage(data, "current"));
        Assert.Equal("森空岛返回了无效的下一页。", error.Message);
    }

    [Theory]
    [InlineData("""{"hasMore":false,"list":[]}""", null)]
    [InlineData("""{"hasMore":false,"list":[],"pageToken":null}""", null)]
    [InlineData("""{"hasMore":true,"list":[],"pageToken":"next"}""", "next")]
    public void OnlyContinuingPagesReturnACursor(string json, string? next)
    {
        var page = SklandGuideCatalogue.ReadPage(JsonSerializer.Deserialize<JsonElement>(json), "current");
        Assert.Equal(next, page.Next);
    }

    internal static JsonObject BrowsePage()
    {
        var response = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "skland-guide-import.json")))!.AsObject();
        var data = response["data"]!;
        var item = data["guide"]!;
        var guide = item["guide"]!;
        var resource = data["seasonResourceMap"]!["act3autochess"]!["versionResourceMap"]!["V3_1"]!;
        item["rts"] = JsonNode.Parse("""{"collected":"45","liked":"12"}""");
        item["rel"] = JsonNode.Parse("""{"collected":true,"liked":false}""");
        guide["title"] = "6维3精3奥2灵2坚";
        guide["applicableScope"] = string.Join("\n", Enumerable.Repeat("根据当前回合与可用干员调整阵容。", 5));
        guide["strategyIds"]!.AsArray().Add("band_amiya");
        resource["strategies"]!["band_amiya"] = new JsonObject { ["name"] = "众志合一" };
        var formation = guide["tabs"]!.AsArray().Single(t => (int)t!["tabType"]! == 1)!;
        JsonArray Members(params (string Name, int Tier)[] members)
        {
            var entries = new JsonArray();
            foreach (var (name, tier) in members)
            {
                resource["chars"]![name] = new JsonObject { ["name"] = name, ["shopLevel"] = tier };
                entries.Add(new JsonObject { ["charId"] = name });
            }
            return entries;
        }
        formation["recChars"] = Members(("Miss.Christine", 2), ("空弦", 3), ("水灯心", 3), ("涤火杰西卡", 4),
            ("霍尔海雅", 4), ("华法琳", 4), ("塞雷娅", 5), ("莫菲丝", 0), ("逻各斯", 6));
        resource["bonds"]!["victoria"] = new JsonObject { ["name"] = "维多利亚" };
        formation["activeBonds"] = JsonNode.Parse("""{"seasonBondIds":["victoria"],"regularBondIds":["arcaneShip","preciShip","suntShip"]}""");
        var solo = item.DeepClone();
        solo["guide"]!["guideId"] = "2134306579252783906";
        solo["guide"]!["title"] = "独行大队";
        var stage = formation.DeepClone();
        stage["activeBonds"] = null;
        stage["recChars"] = Members(("拉普兰德", 1), ("地灵", 1), ("艾丝黛尔", 1), ("艾丽妮", 5), ("水灯心", 3));
        solo["guide"]!["tabs"] = new JsonArray(stage);
        data["list"] = new JsonArray(item.DeepClone(), solo);
        data["hasMore"] = false;
        return response;
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"seasonBondIds\":null,\"regularBondIds\":null}")]
    [InlineData("{\"seasonBondIds\":[],\"regularBondIds\":[]}")]
    public async Task EmptyBondsInferOnlyActivatedNativeMemberships(string activeBonds)
    {
        var data = BrowsePage()["data"]!;
        data["list"]![1]!["guide"]!["tabs"]![0]!["activeBonds"] = JsonNode.Parse(activeBonds);
        var page = SklandGuideCatalogue.ReadPage(JsonSerializer.SerializeToElement(data), null);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = (await store.LoadOperatorsAsync()).Concat(await store.LoadCustomOperatorsAsync()).ToDictionary(o => o.Name);
        var covenants = (await store.LoadCovenantsAsync()).Covenants.ToDictionary(c => c.Name);
        SklandGuideBond[] Describe(SklandBrowseStage stage) => stage.DescribeBonds(
            n => operators.GetValueOrDefault(n), n => covenants.GetValueOrDefault(n));
        var annotated = page.Guides[0].Formation!;
        Assert.Equal([new SklandGuideBond("维多利亚", 4, true, false), new("奥术", 3, false, false),
            new("精准", 2, false, false), new("绝技", 0, false, false)], Describe(annotated));
        Assert.Equal("莫菲丝", Assert.Single(annotated.Portraits, p => p.IsCustom).Name);
        var solo = page.Guides[1].Formation!;
        Assert.Equal(new SklandGuideBond("独行", 5, false, true), Assert.Single(Describe(solo)));
        Assert.Empty(solo.Bonds);
        Assert.Empty(Describe(solo with { Operators = ["未收录", "空弦", "空弦"] }));
    }

    [Fact]
    public void OriginalLinkEscapesTheWholeGuideId()
    {
        var data = BrowsePage()["data"]!;
        data["list"]![0]!["guide"]!["guideId"] = "id +&/?#";
        var page = SklandGuideCatalogue.ReadPage(JsonSerializer.SerializeToElement(data), null);
        const string prefix = "https://game.skland.com/arknights/stronghold-guide/detail?header=0&guideId=";
        Assert.Equal(prefix + "id%20%2B%26%2F%3F%23", page.Guides[0].OriginalUrl);
        Assert.Equal(prefix + "2134306579252783906", page.Guides[1].OriginalUrl);
    }

    [Fact]
    public async Task PageAfterFirstKeepsTitleAndEveryFilter()
    {
        var query = new SklandGuideQuery("谢拉格 + A&B", "kjeragShip", ["preciShip", "skillfulShip"], "band_amiya");
        using var encoded = new FormUrlEncodedContent(query.Parameters());
        var uri = new Uri("https://zonai.skland.com/index?pageToken=second&" + await encoded.ReadAsStringAsync());
        Assert.True(query.MatchesRequest(uri));
        Assert.False((query with { Title = "" }).MatchesRequest(uri));
        Assert.False((query with { Extra = ["preciShip"] }).MatchesRequest(uri));
        Assert.False(SklandGuideQuery.Empty.MatchesRequest(uri));
    }
}
