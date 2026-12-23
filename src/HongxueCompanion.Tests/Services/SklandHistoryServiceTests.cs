using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class SklandHistoryServiceTests
{
    [Fact]
    public void SpecialBadgesIncludeNonMastersAndLegacyIdsWithoutDuplicates()
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""
            {"history":{"records":[]},"career":{
              "bandBadges":[{"id":"band_amiya","masterVictor":false},{"id":"band_bonus","masterVictor":true},
                            {"id":"band_bonus","masterVictor":false},{"id":"band_copy"},{"masterVictor":true}],
              "specialBandIds":["band_amiya","legacy","legacy","",null]}}
            """);
        var career = SklandHistoryService.ParseGarrison(info, JsonSerializer.Deserialize<JsonElement>("{}"), "season").Career;
        Assert.Equal(["band_amiya", "band_bonus", "band_copy", "legacy"], career.SpecialStrategyIds!);
        Assert.Equal(["band_bonus"], career.MasterStrategyIds!);
        Assert.All(career.SpecialStrategyIds!, id => Assert.True(career.HasSpecialBadge(id)));
        Assert.False(career.IsMaster("band_amiya"));
        Assert.True(career.IsMaster("band_bonus"));
        Assert.False(career.IsMaster("legacy"));
        Assert.False(career.HasSpecialBadge("unknown"));
    }

    [Fact]
    public void OlderCareerWithOnlyMasterIdsStillHasSpecialBadges()
    {
        var career = JsonSerializer.Deserialize<SklandCareerSummary>("""
            {"ActivityId":"season","Nickname":"博士","Server":"官服","Medals":{},"Bp":{},"Seasons":[],
             "MasterStrategyIds":["band_amiya"]}
            """)!;
        Assert.Null(career.SpecialStrategyIds);
        Assert.True(career.HasSpecialBadge("band_amiya"));
        Assert.True(career.IsMaster("band_amiya"));
        Assert.False(career.HasSpecialBadge("band_bonus"));
    }

    [Fact]
    public void OfficialDimensionsOverrideTypeSumsAndTitlesKeepOrderAndZeroCounts()
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""
            {"history":{"records":[]},"career":{"TitleTypeCNT":{"coin":0,"Kill":"8","DAMAGE":3,"other":9},
            "normalTitles":[{"id":"a","type":"COIN","name":"优先名称","count":5},
                            {"id":"b","type":"bond","name":" ","count":0},
                            {"id":"c","type":"BOND","name":"称号三","count":4},
                            {"id":"d","type":"BOND","name":"称号四","count":6},
                            {"id":"e","type":"CHAR","name":"称号五","count":7}],
            "specialTitles":[{"id":"s","count":0},{"id":"t","name":"称号七","type":"EQUIP","count":2}]}}
            """);
        var resource = JsonSerializer.Deserialize<JsonElement>("""
            {"titleInfo":{"a":"备用名称","b":{"name":"称号二"},"s":"称号六"}}
            """);
        var career = SklandHistoryService.ParseGarrison(info, resource, "season").Career;
        Assert.Equal(["COIN", "KILL", "DAMAGE", "BOND", "CHAR", "EQUIP"], SklandCareerSummary.Dimensions.Select(d => d.Key));
        Assert.Equal(["资金管理", "补救能力", "领袖挑战", "盟约理解", "人力调度", "装备活用"],
            SklandCareerSummary.Dimensions.Select(d => d.Name));
        Assert.Equal([0, 8, 3, 10, 7, 0], SklandCareerSummary.Dimensions.Select(d => career.TitleTypeCounts![d.Key]));
        Assert.Equal((22, 2), (career.NormalTitles, career.SpecialTitles));
        Assert.Equal(["优先名称", "称号二", "称号三", "称号四", "称号五"], career.NormalTitleItems!.Select(t => t.Name));
        Assert.Equal(new SklandCareerTitleItem("b", "称号二", 0, "bond"), career.NormalTitleItems![1]);
        Assert.Equal([new SklandCareerTitleItem("s", "称号六", 0), new("t", "称号七", 2, "EQUIP")], career.SpecialTitleItems!);
    }

    [Fact]
    public void OldCareerArchiveWithoutDimensionFieldsCanBeReadAndUpdated()
    {
        var directory = Directory.CreateTempSubdirectory("skland-titles-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.json");
            File.WriteAllText(path, """
                {"LastAccount":"profile","Accounts":{"profile":[]},"Careers":{"profile":{"season":{
                "ActivityId":"season","Nickname":"博士","Server":"官服","NormalTitles":5,"SpecialTitles":2,
                "Medals":{},"Bp":{},"Seasons":[]}}}}
                """);
            var cache = new SklandHistoryCache(path);
            var career = cache.Snapshot(null).Careers["season"];
            Assert.Null(career.TitleTypeCounts);
            Assert.Null(career.NormalTitleItems);
            Assert.Null(career.SpecialTitleItems);
            Assert.Null(career.MasterStrategyIds);
            Assert.Null(career.SpecialStrategyIds);
            Assert.False(career.HasSpecialBadge("band_amiya"));
            Assert.Null(career.AvatarUrl);
            Assert.Equal((5, 2), (career.NormalTitles, career.SpecialTitles));
            var updated = career with { TitleTypeCounts = new() { ["COIN"] = 5 },
                NormalTitleItems = [new("a", "称号一", 5, "COIN")], SpecialTitleItems = [new("b", "称号二", 2)] };
            cache.SaveGarrison("profile", new(updated, []), new("博士", null, DateTimeOffset.Now));
            var saved = new SklandHistoryCache(path).Snapshot(null).Careers["season"];
            Assert.Equal(5, saved.TitleTypeCounts!["COIN"]);
            Assert.Equal(updated.NormalTitleItems, saved.NormalTitleItems);
            Assert.Equal(updated.SpecialTitleItems, saved.SpecialTitleItems);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void ReadsOfficialRecordAndSquadEquipment()
    {
        var row = Assert.Single(Parse("""
            {"code":0,"data":{"records":[{"id":"game-1","bandId":"strategy","completeState":1,
             "gameStartTs":"1796250000","gameEndTs":"1796253600000","coinSpent":108,"kills":"75",
             "modeType":"MULTI","modeDifficulty":"HARD","passRound":"15","versionId":"v1","activityId":"season",
             "equips":["loose"],"chessSquad":[{"charId":"char_1","mergeLevel":1,"skillId":"sk1","moduleId":"m1","equips":[{"equipId":"gear"},"another"]},
                           {"charId":"char_2","mergeLevel":0,"equips":null}],
             "bondInfo":[{"bondId":"ursusShip","layer":25}],
             "acBossInfo":[{"bossId":"enemy_9013_acstmk","isKilled":true},{"bossId":"unknown","isKilled":false}]}]}}
            """));
        Assert.Equal("game-1", row.Id);
        Assert.Equal("strategy", row.StrategyId);
        Assert.Equal("v1", row.VersionId);
        Assert.Equal("season", row.SeasonId);
        Assert.True(row.Success);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796250000), row.StartTime);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796253600), row.EndTime);
        Assert.Equal(108, row.CoinSpent);
        Assert.Equal(75, row.Kills);
        Assert.Equal("HARD", row.Difficulty);
        Assert.Equal(15, row.PassRound);
        Assert.Equal("char_1", row.Operators[0].CharId);
        Assert.True(row.Operators[0].IsElite);
        Assert.Equal("sk1", row.Operators[0].SkillId);
        Assert.Equal("m1", row.Operators[0].ModuleId);
        Assert.Equal(["gear", "another"], row.Operators[0].EquipmentIds);
        Assert.Empty(row.Operators[1].EquipmentIds);
        Assert.Equal(["loose", "gear", "another"], row.EquipmentIds);
        Assert.Equal(new("ursus", 25), Assert.Single(row.Covenants));
        Assert.Equal(new("enemy_9013_acstmk", true), row.Bosses[0]);
        Assert.Equal(new("unknown", false), row.Bosses[1]);
        BossInfo[] bosses = [new() { EnemyId = "enemy_9013_acstmk", EnemyIndex = "SP08", Name = "假想敌：胄" }];
        Assert.Equal("假想敌：胄", SklandHistoryService.BossName(row.Bosses[0].Id, bosses));
        Assert.Equal("假想敌：胄", SklandHistoryService.BossName("SP08", bosses));
        Assert.Equal("unknown", SklandHistoryService.BossName(row.Bosses[1].Id, bosses));
    }

    [Fact]
    public void OfficialCountersTakePrecedenceIncludingZero()
    {
        var record = Assert.Single(Parse("""{"code":0,"data":{"records":[{"id":"one","coinCost":0,"coinSpent":15,"killCnt":"42","kills":1}]}}"""));
        Assert.Equal(0, record.CoinSpent);
        Assert.Equal(42, record.Kills);
    }

    [Fact]
    public async Task OfficialBossIdsResolveBundledEnemiesAndIcons()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var catalogue = new BossDataService();
        await catalogue.LoadAsync(data);
        string?[] ids = ["enemy_9013_acstmk", "enemy_9017_achunt", "enemy_9021_acduml", "enemy_1521_dslily",
            null, "enemy_9032_aclionk", "enemy_9033_acdeer", "enemy_9013_acstmk", "enemy_9017_achunt", "enemy_9021_acduml",
            "enemy_9029_acfnc", "enemy_9035_acspider", "enemy_9037_aceel", "enemy_9029_acfnc", "enemy_9035_acspider",
            "enemy_9037_aceel", "enemy_2124_dyjsfg"];
        for (int i = 0; i < ids.Length; i++)
        {
            var id = $"boss_{i + 1}";
            var boss = SklandHistoryService.FindBoss(id, catalogue.Bosses);
            Assert.Equal(ids[i], boss?.EnemyId);
            if (boss != null) Assert.True(File.Exists(Path.Combine(data, boss.IconPath!)), id);
            else Assert.Equal(id, SklandHistoryService.BossName(id, catalogue.Bosses));
        }
    }

    [Fact]
    public void OldArchiveWithoutMemberEquipmentIsReadable()
    {
        var json = JsonSerializer.SerializeToNode(Row("old", "SINGLE") with
        {
            Operators = [new("first", true, "skill", "module")], EquipmentIds = ["old-gear"]
        })!;
        json["Operators"]![0]!.AsObject().Remove("EquipmentIds");
        foreach (var key in new[] { "ModeLabel", "TrophyBefore", "TrophyAfter", "Title", "IsOfficialFavorite", "SceneId", "TeamComplete", "SyncCnt" })
            json.AsObject().Remove(key);
        var old = json.Deserialize<SklandHistoryRecord>()!;
        Assert.Empty(old.ModeLabel);
        Assert.Empty(old.TrophyBadge);
        Assert.False(old.IsOfficialFavorite);
        Assert.Equal(SklandSeasonStatistics.Difficulty(old), old.DifficultyLabel);
        Assert.Equal(["old-gear"], old.EquipmentIds);
        Assert.Empty(Assert.Single(old.Operators).EquipmentIds);
    }

    [Fact]
    public void UnknownVersionCombinesResourcesButExactVersionKeepsItsOwnNames()
    {
        var info = JsonSerializer.Deserialize<JsonElement>("""
            {"career":{},"history":{"records":[{"id":"old","versionId":"V3_1","titleId":"t",
             "chessSquad":[{"charId":"char_4098_vvana"}]}],"favourRecords":[{"id":"unknown","versionId":"future",
             "chessSquad":[{"charId":"char_180_amgoat"},{"charId":"extra"}],
             "bondInfo":[{"bondId":"legacyShip"},{"bondId":"sniper"}]}]}}
            """);
        var resource = JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.NestedResource);
        var rows = SklandHistoryService.ParseGarrison(info, resource, "act3autochess").Records;
        Assert.Equal("旧版名称", rows[0].Names!.Operators["char_4098_vvana"]);
        Assert.Equal("旧版称号", rows[0].Title);
        var names = rows[1].Names!;
        Assert.Equal("艾雅法拉", names.Operators["char_180_amgoat"]);
        Assert.Equal("角峰", names.Operators["extra"]);
        Assert.Equal("远见", names.Covenants["legacy"]);
        Assert.Equal("精准", names.Covenants["sniper"]);
        Assert.True(rows[1].IsOfficialFavorite);
    }

    [Fact]
    public void OneResyncRepairsOneHundredEmptyNameTablesAndPreservesLocalStars()
    {
        var directory = Directory.CreateTempSubdirectory("skland-repair-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.json");
            var game = SklandHistoryService.ParseGarrison(JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.BattleInfo),
                JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.NestedResource), "");
            var rows = Enumerable.Range(0, 100).Select(i => game.Records[0] with { Id = $"game-{i}" }).ToArray();
            var empty = new SklandHistoryNames([], [], [], [], []);
            var cache = new SklandHistoryCache(path);
            cache.MergeAndSave("role:fixture", rows.Select((row, i) => row with { Names = empty, IsFavorite = i == 7 }));
            cache.SaveGarrison("role:fixture", game with { Records = rows }, new("博士", null, DateTimeOffset.Now));
            var restored = new SklandHistoryCache(path).Read(null);
            Assert.Equal(100, restored.Length);
            Assert.Equal("game-7", Assert.Single(restored, row => row.IsFavorite).Id);
            Assert.All(restored, row =>
            {
                Assert.Equal("薇薇安娜", row.Names!.Operators["char_4098_vvana"]);
                Assert.Equal("协防干员", row.Names.Covenants["doc"]);
            });
            var retained = SklandHistoryService.Merge(restored, [rows[0] with { Names = empty }]);
            Assert.Equal("精准", retained.Single(r => r.Id == "game-0").Names!.Covenants["sniper"]);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void DirectArchiveKeepsLegacyFavoritesAndSeparatesRolesAndSeasons()
    {
        var directory = Directory.CreateTempSubdirectory("skland-archive-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.json");
            var cache = new SklandHistoryCache(path);
            cache.MergeAndSave("legacy", [Row("synced", "SINGLE") with { IsFavorite = true }, Row("other", "MULTI")]);
            var game = SklandHistoryService.ParseGarrison(JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.Info),
                JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.Resource), "");
            var profile = new SklandHistoryAccount("测试", null, DateTimeOffset.Now);
            cache.SaveGarrison("role:first", game, profile);
            cache.SaveGarrison("role:first", new(game.Career with { ActivityId = "second" }, []), profile);
            cache.SaveGarrison("role:second", new(game.Career, []), profile);
            var saved = new SklandHistoryCache(path).Snapshot("role:first");
            Assert.Equal(2, saved.Careers.Count);
            Assert.Equal(350, saved.Careers["act3autochess"].TotalTrophyCnt);
            Assert.Equal(3, saved.Records.Length);
            var match = saved.Records.Single(r => r.Id == "synced");
            Assert.True(match.IsFavorite && match.IsOfficialFavorite);
            Assert.Empty(cache.Read("role:second"));
            Assert.Equal(2, cache.Read("legacy").Length);
            cache.SaveGarrison("role:first", new(game.Career, []), profile);
            Assert.All(cache.Read("role:first"), row => Assert.False(row.IsOfficialFavorite));
            Assert.True(cache.Read("role:first").Single(r => r.Id == "synced").IsFavorite);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ArchivedSquadUsesLocalCustomSourceIdsWithoutResourceOrSkinNames()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var operators = await store.LoadOperatorsAsync();
        operators.AddRange(await store.LoadCustomOperatorsAsync());
        var service = new SklandHistoryService(operators, [], [], new(operators, [], new Dictionary<string, string>()), new Dictionary<string, string>());
        var record = Row("old", "SINGLE") with { VersionId = "V3_1", Names = new([], [], [], [], []) };
        foreach (var (id, name) in new[] { ("char_1044_hsgma2", "斩业星熊"), ("char_1050_chen3", "赤刃明霄陈") })
        {
            var op = Assert.IsType<Operator>(service.FindOperator(record, id));
            Assert.Equal(name, op.Name);
            Assert.Equal($"icons/operators/{name}.png", op.IconPath);
            Assert.True(File.Exists(Path.Combine(data, op.IconPath)));
        }
    }

    [Fact]
    public void SortsByTierAndKeepsSquadOrderAtTheSameTier()
    {
        Operator[] operators = [new() { Name = "low", Tier = 1 }, new() { Name = "first", Tier = 6 }, new() { Name = "second", Tier = 6 }];
        var service = new SklandHistoryService(operators, [], [], new(operators, [], new Dictionary<string, string>()), new Dictionary<string, string>());
        var row = Row("sorted", "SINGLE") with
        {
            Operators = [new("low", false, "", ""), new("second", false, "", ""), new("unknown", true, "", ""), new("first", true, "", "")]
        };
        Assert.Equal(["second", "first", "low", "unknown"], service.SortOperators(row).Select(pair => pair.Member.CharId));
    }

    [Fact]
    public async Task LoadoutIndexResolvesBundledPathsAndKeepsNamesWhenArtworkIsMissing()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var index = await LoadoutIconIndex.LoadAsync(data);
        Assert.StartsWith("icons/skills/", index.Skills["skchr_yak_1"].IconPath);
        Assert.StartsWith("icons/modules/", index.Modules["uniequip_002_yak"].IconPath);
        Assert.All(index.Skills.Values.Concat(index.Modules.Values).Where(icon => icon.IconPath != null),
            icon => Assert.True(File.Exists(Path.Combine(data, icon.IconPath!)), icon.IconPath));
        Assert.Contains(index.Modules.Values, icon => icon.Name.Length > 0 && icon.IconPath == null);
        Assert.Null(index.Modules.GetValueOrDefault("unknown"));
    }

    [Theory]
    [InlineData("""{"id":"game"}""")]
    [InlineData("""{"id":"game","chessSquad":null,"bondInfo":null,"acBossInfo":null,"equips":null}""")]
    public void AllowsAbsentOrNullCollections(string record)
    {
        var row = Assert.Single(Parse($$$"""{"code":0,"data":{"records":[{{{record}}}]}}"""));
        Assert.Empty(row.Operators);
        Assert.Empty(row.EquipmentIds);
        Assert.Empty(row.Covenants);
        Assert.Empty(row.Bosses);
        Assert.Null(row.PlayedAt);
        Assert.Null(row.Kills);
        Assert.False(row.Success);
    }

    [Theory]
    [InlineData("""{"code":1,"data":{"records":[]}}""")]
    [InlineData("""{"code":0,"data":{"records":null}}""")]
    [InlineData("""{"code":0,"data":{"records":[{"chessSquad":[]}]}}""")]
    [InlineData("""{"code":0,"data":{"records":[{"id":"game","chessSquad":{}}]}}""")]
    [InlineData("""{"code":0,"data":{"records":[{"id":"game","gameEndTs":"broken"}]}}""")]
    public void RejectsIncompleteOrMalformedResponses(string json) => Assert.Throws<InvalidDataException>(() => Parse(json));

    [Theory]
    [InlineData("SINGLE", SklandHistoryMode.Solo)]
    [InlineData("LOCAL", SklandHistoryMode.Solo)]
    [InlineData("MULTI", SklandHistoryMode.Cooperative)]
    [InlineData("COOP", SklandHistoryMode.Cooperative)]
    [InlineData("MULTI_HARD", SklandHistoryMode.Cooperative)]
    public void ClassifiesModes(string mode, SklandHistoryMode expected) => Assert.Equal(expected, Row("a", mode).Mode);

    [Theory]
    [InlineData(SklandHistoryDates.All, 0)]
    [InlineData(SklandHistoryDates.Today, 1)]
    [InlineData(SklandHistoryDates.Last7Days, 7)]
    [InlineData(SklandHistoryDates.Last30Days, 30)]
    public void PresetsIncludeTodayAndUseInclusiveLocalDates(SklandHistoryDates preset, int days)
    {
        var today = new DateOnly(2026, 12, 3);
        var (start, end) = SklandHistoryService.DateRange(preset, today);
        if (days == 0) Assert.Equal((null, null), (start, end));
        else Assert.Equal((today.AddDays(1 - days), today), (start, end));
    }

    [Fact]
    public void FiltersWithLocalEndDateAndFallsBackToStartWhenMissing()
    {
        var midnight = new DateTimeOffset(new DateTime(2026, 12, 3, 0, 0, 0)).ToUniversalTime();
        var records = new[] { Row("a", "SINGLE") with { EndTime = midnight, StartTime = midnight.AddDays(-1) },
            Row("b", "COOP") with { StartTime = midnight.AddHours(23) },
            Row("c", "SINGLE") with { EndTime = midnight.AddTicks(-1) }, Row("d", "COOP") };
        var date = new DateOnly(2026, 12, 3);
        Assert.Equal(["a", "b"], SklandHistoryService.Filter(records, SklandHistoryMode.All, date, date).Select(r => r.Id));
        Assert.Equal("a", Assert.Single(SklandHistoryService.Filter(records, SklandHistoryMode.Solo, date, null)).Id);
        Assert.Equal("b", Assert.Single(SklandHistoryService.Filter(records, SklandHistoryMode.Cooperative, null, date)).Id);
        Assert.Equal(4, SklandHistoryService.Filter(records, SklandHistoryMode.All, null, null).Count());
    }

    [Fact]
    public void MergesAtomicallyAndKeepsSeparateAccountBuckets()
    {
        var folder = Directory.CreateTempSubdirectory("skland-history-");
        try
        {
            var path = Path.Combine(folder.FullName, "skland-history.json");
            var cache = new SklandHistoryCache(path);
            var old = Row("alpha", "SINGLE") with { EndTime = DateTimeOffset.Now.AddDays(-2) };
            var newer = Row("beta", "COOP") with { EndTime = DateTimeOffset.Now.AddDays(-1) };
            Assert.Empty(cache.Read(null));
            cache.MergeAndSave("account-a", [old, newer]);
            cache.MergeAndSave("account-b", [Row("alpha", "MULTI")]);
            Assert.Equal("MULTI", Assert.Single(new SklandHistoryCache(path).Read(null)).ModeType);
            Assert.Empty(cache.Read("unknown"));
            Assert.Equal(["beta", "alpha"], cache.SelectAccount("account-a").Select(r => r.Id));
            var update = old with { EndTime = DateTimeOffset.Now, Success = true };
            var merged = new SklandHistoryCache(path).MergeAndSave("account-a", [update, update]);
            Assert.Equal(["alpha", "beta"], merged.Select(r => r.Id));
            Assert.True(cache.Read(null)[0].Success);
            Assert.False(Assert.Single(cache.Read("account-b")).Success);
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task ParallelWritersKeepBothBuckets()
    {
        var folder = Directory.CreateTempSubdirectory("skland-concurrent-");
        try
        {
            var path = Path.Combine(folder.FullName, "skland-history.json");
            await Task.WhenAll(Task.Run(() => new SklandHistoryCache(path).MergeAndSave("alice", [Row("a", "SINGLE")])),
                Task.Run(() => new SklandHistoryCache(path).MergeAndSave("bob", [Row("b", "MULTI")])));
            var cache = new SklandHistoryCache(path);
            Assert.Equal("a", Assert.Single(cache.Read("alice")).Id);
            Assert.Equal("b", Assert.Single(cache.Read("bob")).Id);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void CorruptArchiveIsLeftInPlace()
    {
        var folder = Directory.CreateTempSubdirectory("skland-corrupt-");
        try
        {
            var path = Path.Combine(folder.FullName, "skland-history.json");
            File.WriteAllText(path, """{"Accounts":{"account":null}}""");
            var cache = new SklandHistoryCache(path);
            Assert.Throws<InvalidDataException>(() => cache.MergeAndSave("account", [Row("a", "SINGLE")]));
            Assert.Equal("""{"Accounts":{"account":null}}""", File.ReadAllText(path));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void BuildsEditableFormationWithKnownGearAndReportsOmissions()
    {
        Operator[] operators = [new() { Name = "角峰", CoreCovenants = ["乌萨斯"] }, new() { Name = "轮替干员", IsRotatedOut = true }];
        Equipment[] equipment = [new() { Name = "常驻装备" }, new() { Name = "一次性装备", Normal = new() { EffectDescription = "使用后销毁，获得金币" } },
            new() { Name = "人事部文档", Normal = new() { EffectDescription = "使用后销毁" } }];
        var calc = new CovenantCalculator(operators, [new() { Name = "乌萨斯", BondType = "SEASON", ActivateCount = 1 }], new Dictionary<string, string>());
        var service = new SklandHistoryService(operators, equipment, [new() { Id = "strategy", Name = "策略" }], calc,
            new Dictionary<string, string> { ["char_199_yak.png"] = "角峰" });
        var record = Row("draft", "SINGLE") with
        {
            StrategyId = "strategy",
            Operators = [new("char_199_yak", true, "skill", "module"), new("missing-char", false, "", ""), new("轮替干员", false, "", "")],
            EquipmentIds = ["known", "known", "一次性装备", "人事部文档", "missing-gear"],
            Covenants = [new("ursus", 50), new("missing-bond", 2)],
            Names = new([], new() { ["known"] = "常驻装备" }, [], new() { ["skill"] = "技能名" }, new() { ["module"] = "模组名" })
        };
        var result = service.ToLineupDraft(record);
        Assert.Equal(record.VersionId, result.Lineup.VersionId);
        Assert.Equal(record.SeasonId, result.Lineup.SeasonId);
        Assert.NotNull(result.Lineup.CreatedAt);
        Assert.Equal(result.Lineup.CreatedAt, result.Lineup.UpdatedAt);
        var slot = Assert.Single(result.Lineup.Slots);
        Assert.True(slot.IsElite);
        Assert.Equal("角峰", slot.OperatorName);
        Assert.Equal("skill", slot.GuideLoadout!.SkillId);
        Assert.Equal("技能名", Assert.Single(slot.GuideLoadout.Skills).Name);
        Assert.Equal("module", slot.GuideLoadout.ModuleId);
        Assert.Equal("strategy", Assert.Single(result.Lineup.Strategies).StrategyId);
        var stage = Assert.Single(result.Lineup.EditorStages!);
        Assert.True(stage.IsFinal);
        Assert.Equal(["常驻装备", "人事部文档"], stage.RecommendedEquipments);
        Assert.Equal(["乌萨斯"], stage.ActiveCovenants);
        Assert.Equal(1, Assert.Single(result.Lineup.TargetCovenants).Tier);
        Assert.Equal("module", Assert.Single(Assert.Single(SklandPublishDraft.FromLineup(result.Lineup).Tabs).Operators).Module);
        Assert.Contains("missing-char", result.Notice);
        Assert.Contains("missing-gear", result.Notice);
        Assert.Contains("missing-bond", result.Notice);
        Assert.Contains("轮替干员", result.Notice);
        Assert.Contains("一次性装备", result.Notice);
        var old = service.ToLineupDraft(record with { StrategyId = "missing-strategy" });
        Assert.Empty(old.Lineup.Strategies);
        Assert.Contains("missing-strategy", old.Notice);
    }

    internal static SklandHistoryRecord Row(string id, string mode) =>
        new(id, "", [], [], false, null, null, null, null, [], [], mode, "", null, "");

    private static SklandHistoryRecord[] Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return SklandHistoryService.Parse(document.RootElement);
    }
}
