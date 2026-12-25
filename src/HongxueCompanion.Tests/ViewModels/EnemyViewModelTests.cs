using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Tests.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.ViewModels;

public class EnemyViewModelTests
{
    [Fact]
    public async Task RegulationUsesPlansAndActualWavesReplaceThem()
    {
        var routes = await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var vm = new EnemyViewModel();
        vm.ConfigureForecast(routes, new());
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        var opening = new PassiveMatchSnapshot
        {
            Mode = "规程等级20", OpeningEnemies = new("假想敌：械", [], []) { HiddenBossName = "假想敌：管" },
            Round = FieldGroup<RoundState>.Complete(new(1, 3), 1),
            Waves = [new(2, 2), new(3, 5), new(14, 1), new(15, 1)]
        };
        vm.UpdateForecast(opening, catalog);
        Assert.Empty(vm.Forecast[1].Detail);
        Assert.Empty(vm.Forecast[1].Enemies);
        Assert.Empty(vm.ForecastSourceHint);
        var plan = opening with { PlannedRounds = opening.PlannedRounds
            .Add(2, new(2, ["妖怪"]) { Counts = new Dictionary<string, int> { ["妖怪"] = 6 } })
            .Add(14, new(14, ["乌萨斯突击者队长"]))
            .Add(15, new(15, ["联合政府军犬pro"]) { Leaders = ["假想敌：管"] }) };
        vm.UpdateForecast(plan, catalog);
        Assert.Equal("妖怪 ×6", vm.Forecast[1].Detail);
        Assert.Equal(new ForecastEnemy("妖怪", 6, false, false), Assert.Single(vm.Forecast[1].Enemies));
        Assert.Equal("飞行", vm.Forecast[1].Category);
        Assert.Null(vm.Forecast[1].Recorded);
        Assert.Equal("持续", vm.Forecast[2].Category);
        Assert.Null(vm.Forecast[2].Planned);
        Assert.Equal("假想敌：械", Assert.Single(vm.Forecast[13].Planned!.Leaders));
        Assert.Equal(new ForecastEnemy("假想敌：械", null, true, false), vm.Forecast[13].Enemies[^1]);
        Assert.Equal("假想敌：管", Assert.Single(vm.Forecast[14].Planned!.Leaders));
        var bossScene = new RoundEnemyInfo(15, ["联合政府军犬pro", "“裂管之音”/“断弦之音”", "假想敌：再生"]);
        vm.UpdateForecast(plan with { KnownRounds = plan.KnownRounds.Add(15, bossScene) }, catalog);
        Assert.Empty(bossScene.Leaders);
        var bossRow = vm.Forecast[14];
        Assert.Null(bossRow.Planned);
        Assert.Equal("假想敌：管", Assert.Single(bossRow.Recorded!.Leaders));
        var match = routes!.Find("desert_cactus", plan.Mode, 15, bossRow.Recorded.RouteNames);
        Assert.Equal(GarrisonRouteStatus.Confirmed, match.Status);
        Assert.False(match.RosterMismatch);
        var actual = new RoundEnemyInfo(2, ["妖怪"]) { Bounties = ["鸭爵"],
            Counts = new Dictionary<string, int> { ["妖怪"] = 7, ["鸭爵"] = 1 } };
        vm.UpdateForecast(plan with { Mode = "规程等级1", KnownRounds = plan.KnownRounds.Add(2, actual) }, catalog);
        Assert.Same(actual, vm.Forecast[1].Recorded);
        Assert.Null(vm.Forecast[1].Planned);
        Assert.Equal("妖怪 ×7、鸭爵 ×1", vm.Forecast[1].Detail);
        Assert.Equal([new ForecastEnemy("妖怪", 7, false, false), new ForecastEnemy("鸭爵", 1, false, true)], vm.Forecast[1].Enemies);
    }

    [Theory]
    [InlineData("极速模拟", 9)]
    [InlineData("入门协议", 4)]
    [InlineData("标准模拟", 14)]
    [InlineData("险境模拟", 14)]
    [InlineData("绝境模拟", 14)]
    [InlineData("终极模拟", 14)]
    public async Task PlansAndRecordedWavesUseTheModesOpeningBoss(string mode, int round)
    {
        var vm = new EnemyViewModel();
        vm.ConfigureForecast(await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory), new());
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        var opening = new PassiveMatchSnapshot
        {
            Mode = mode, OpeningEnemies = new("盐风主教昆图斯", [], []),
            Round = FieldGroup<RoundState>.Complete(new(1, 3), 1)
        };
        var plan = opening with { PlannedRounds = opening.PlannedRounds.Add(round, new(round, ["妖怪"])) };
        vm.UpdateForecast(plan, catalog);
        var row = vm.Forecast[round - 1];
        Assert.True(row.IsPlanned);
        Assert.Equal("预看", row.Action);
        Assert.Null(row.Recorded);
        Assert.Equal(["妖怪", "盐风主教昆图斯"], row.Planned!.RouteNames);
        Assert.Contains("盐风主教昆图斯", row.Detail);

        var actual = new RoundEnemyInfo(round, ["潜水员"]) { Bounties = ["鸭爵"] };
        vm.UpdateForecast(plan with
        {
            Round = FieldGroup<RoundState>.Complete(new((byte)round, 3), 2),
            KnownRounds = plan.KnownRounds.Add(round, actual)
        }, catalog);
        row = vm.Forecast[round - 1];
        Assert.True(row.Current);
        Assert.Null(row.Planned);
        Assert.Equal(["潜水员", "盐风主教昆图斯"], row.Recorded!.RouteNames);
        Assert.Contains("鸭爵", row.Detail);
        Assert.DoesNotContain("妖怪", row.Detail);
        Assert.Empty(actual.Leaders);
    }

    [Theory]
    [InlineData("规程等级16", "假想敌：械", 15)]
    [InlineData("规程等级16", "", 14)]
    [InlineData("规程等级1", "", 14)]
    [InlineData("极速模拟", "", 9)]
    public async Task SoloOpeningUsesOnlyThisRunsTrainingAndBosses(string mode, string hidden, int last)
    {
        var source = GarrisonRoundRoutesTests.DataDirectory;
        var routes = (await GarrisonRoundRouteStore.LoadAsync(source))!;
        var types = new EnemyTypeDataService();
        await types.LoadAsync(source);
        var vm = new EnemyViewModel();
        vm.ConfigureForecast(routes, types);
        var snapshot = new PassiveMatchSnapshot
        {
            Mode = mode, OpeningEnemies = new("盐风主教昆图斯", ["特训敌人·飞行", "特训敌人·元素"], []) { HiddenBossName = hidden },
            Round = FieldGroup<RoundState>.Complete(new(2, 3), 1)
        };
        snapshot = snapshot with { KnownRounds = snapshot.KnownRounds
            .Add(1, new(1, ["源石虫", "妖怪"])).Add(2, new(2, ["潜水员"]) { Counts = new Dictionary<string, int> { ["潜水员"] = 5 } }) };
        var effects = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        vm.UpdateForecast(snapshot, effects);
        Assert.Equal(last, vm.Forecast.Length);
        Assert.Equal("实录", vm.Forecast[0].Category);
        Assert.Equal("潜水员 ×5", Assert.Single(vm.Forecast, row => row.Current).Detail);
        Assert.Contains("飞行、元素", vm.Forecast[2].Detail);
        Assert.Contains("妖怪MKII", vm.Forecast[2].Groups);
        Assert.Contains("潜水员", vm.Forecast[2].Groups);
        Assert.DoesNotContain("隐形弩手", vm.Forecast[2].Groups);
        foreach (var row in vm.Forecast.Skip(2))
        {
            Assert.Equal("候选", row.Category);
            Assert.Contains("", row.Keys!);
            var map = mode == "规程等级16" ? "palace" : "desert_crates";
            var match = routes.Find(map, mode, row.Round, [], forecastKeys: row.Keys, forecastBoss: row.Boss);
            Assert.Equal(GarrisonRouteStatus.Candidates, match.Status);
            Assert.Contains(match.Routes, r => r.Path.Segments.Length > 0 && r.Enemies.Count > 0);
            var names = match.Routes.SelectMany(r => r.Enemies.Keys).ToHashSet();
            Assert.DoesNotContain("隐形弩手", names);
            Assert.DoesNotContain("假想敌：胄", names);
            if (row.Round is 14 || mode == "极速模拟" && row.Round == 9) Assert.Contains("盐风主教昆图斯", names);
            if (row.Round == 15) Assert.Contains(hidden, names);
        }
        var rows = vm.Forecast;
        vm.UpdateForecast(snapshot with { Events = 10 }, effects);
        Assert.Same(rows, vm.Forecast);
        vm.UpdateForecast(snapshot with { Round = FieldGroup<RoundState>.Complete(new((byte)last, 7), 2) }, effects);
        Assert.False(vm.HasForecast);
    }

    [Fact]
    public async Task ForecastHintDistinguishesCandidatesPlansAndRecordedWaves()
    {
        var vm = new EnemyViewModel();
        vm.ConfigureForecast(await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory), new());
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        var mid = new PassiveMatchSnapshot
        {
            Mode = "极速模拟", OpeningEnemies = new("矩兽", ["特训敌人·隐匿"], []),
            Round = FieldGroup<RoundState>.Complete(new(3, 3), 1)
        };
        var hints = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.ForecastSourceHint)) hints.Add(vm.ForecastSourceHint);
        };
        const string hint = "· 中途接入，未来回合按候选显示";
        vm.UpdateForecast(mid, catalog);
        var plan = mid with { PlannedRounds = mid.PlannedRounds.Add(4, new(4, ["妖怪"])) };
        vm.UpdateForecast(plan, catalog);
        Assert.True(vm.HasPlannedWaves);
        vm.UpdateForecast(plan with { KnownRounds = mid.KnownRounds.Add(4, new(4, ["妖怪MKII"])) }, catalog);
        Assert.False(vm.HasPlannedWaves);
        vm.UpdateForecast(mid, catalog);
        vm.UpdateForecast(mid with { Waves = [new(4, 2)] }, catalog);
        Assert.Equal([hint, "· 含开局计划", "", hint, ""], hints);
    }

    [Fact]
    public async Task VisualOpeningAndRoundReadingsWorkWithoutPassiveSnapshots()
    {
        var source = GarrisonRoundRoutesTests.DataDirectory;
        var types = new EnemyTypeDataService();
        await types.LoadAsync(source);
        var vm = new EnemyViewModel();
        vm.ConfigureForecast(await GarrisonRoundRouteStore.LoadAsync(source), types);
        vm.Update(new("矩兽", ["特训敌人·隐匿"], []), null, [types.LookupByTypeName("隐匿")]);
        Assert.Empty(vm.Forecast);
        vm.CurrentMode = "极速模拟";
        vm.UpdateRound(1, new(1, ["源石虫"]));
        vm.UpdateRound(2, new(2, ["宿主士兵"]));
        Assert.Equal(9, vm.Forecast.Length);
        Assert.Equal("· 中途接入，未来回合按候选显示", vm.ForecastSourceHint);
        Assert.Equal("源石虫", vm.Forecast[0].Detail);
        Assert.True(vm.Forecast[1].Current);
        Assert.Contains("隐形弩手", vm.Forecast[2].Groups);
        Assert.DoesNotContain("妖怪MKII", vm.Forecast[2].Groups);
        vm.Clear();
        Assert.Empty(vm.Forecast);
        Assert.Empty(vm.ForecastSourceHint);
    }

    [Fact]
    public void HiddenBossFollowsModeAndClearsBetweenMatches()
    {
        var vm = new EnemyViewModel { CurrentMode = "标准模拟" };
        var boss = new BossInfo { Name = "甲" };
        var hidden = new BossInfo { Name = "乙", Hp = [
            new() { Name = "标准模拟", Group = "multi", Hp = 120000, HiddenHp = 270000 },
            new() { Name = "规程等级20", Hp = 310000 }
        ] };
        var result = new EnemyResult("甲", ["特训敌人·元素"], []);
        vm.Update(result with { HiddenBossName = "乙" }, boss, [new()], hidden);
        Assert.True(vm.HasHiddenBoss);
        Assert.Equal("27 万", vm.HiddenBoss!.CurrentBossHp!.HiddenRoundHp);
        vm.RegulationLevel = 20;
        Assert.Equal("31 万", vm.HiddenBoss.CurrentBossHp!.HiddenRoundHp);
        vm.CurrentMode = "标准模拟";
        Assert.Equal("27 万", vm.HiddenBoss.CurrentBossHp!.HiddenRoundHp);
        vm.Update(result, boss, [new()]);
        Assert.False(vm.HasHiddenBoss);
        vm.Update(result with { HiddenBossName = "乙" }, boss, [new()], hidden);
        vm.Clear();
        Assert.Null(vm.HiddenBoss);
        Assert.False(vm.HasHiddenBoss);
    }

    [Fact]
    public void RecognitionFailureEndsBusyState()
    {
        var vm = new EnemyViewModel();
        vm.BeginRecognition();
        vm.IsRecognizing.Should().BeTrue();
        vm.RecognitionFailed("未获取到游戏画面");
        vm.IsRecognizing.Should().BeFalse();
        vm.RecognitionStatus.Should().Be("未获取到游戏画面");
    }

    [Fact]
    public void UnknownRecordsStayVisible_AndAreReportedAsPartial()
    {
        var vm = new EnemyViewModel();
        vm.Update(new("假想敌：鳍", ["特训敌人·元素", "特训敌人·致命"], ["假想敌：鳍", "特训敌人·致命"]),
            null, [new() { TypeName = "元素" }, null]);
        vm.BossName.Should().Be("假想敌：鳍");
        vm.EnemyTypes.Should().HaveCount(2);
        vm.EnemyTypeDetails.Should().ContainSingle().Which.TypeName.Should().Be("元素");
        vm.UnmatchedEntries.Should().HaveCount(2);
        vm.UnmatchedEntries.Should().Contain(s => s.Contains("致命"));
        vm.RawTexts.Should().Contain("假想敌：鳍");
        vm.RecognitionStatus.Should().StartWith("部分识别");
    }

    [Fact]
    public void EmptyRetryPreservesPreviousEnemyDetails()
    {
        var vm = new EnemyViewModel();
        vm.Update(new("假想敌：胄", ["特训敌人·元素"], ["假想敌：胄"]),
            new() { Name = "假想敌：胄", Description = "旧资料", AbilityList = ["旧技能"] }, [new() { TypeName = "元素" }]);
        vm.RecognitionStatus.Should().StartWith("识别完成");
        vm.BeginRecognition();
        vm.Update(new("", [], []), null, []);
        vm.RecognitionStatus.Should().Contain("保留上次录入结果");
        vm.Panel!.Boss.AbilityList.Should().Equal("旧技能");
        vm.Panel!.Boss.Description.Should().Be("旧资料");
        vm.EnemyTypeDetails.Should().ContainSingle();
        vm.UnmatchedEntries.Should().BeEmpty();
    }

    [Fact]
    public void CaptureFailureKeepsPreviousResultsAndAllowsRetry()
    {
        var vm = new EnemyViewModel();
        vm.Update(new("未知首领", ["特训敌人·复苏"], ["未知首领"]), null, [null]);
        vm.BeginRecognition();
        vm.RecognitionFailed("请恢复游戏窗口后重试");
        vm.BossName.Should().Be("未知首领");
        vm.RawTexts.Should().Contain("未知首领");
        vm.UnmatchedEntries.Should().HaveCount(2);
        vm.IsRecognizing.Should().BeFalse();
    }

    [Fact]
    public void ValidRetryReplacesOldDetailsOnlyAfterCompletion()
    {
        var vm = new EnemyViewModel();
        vm.Update(new("旧首领", ["特训敌人·元素"], ["旧首领"]),
            new() { Name = "旧首领", AbilityList = ["旧技能"] }, [new() { TypeName = "元素" }]);
        vm.BeginRecognition();
        vm.BossName.Should().Be("旧首领");
        vm.RecognitionStatus.Should().Contain("上次录入结果");
        vm.Update(new("新首领", ["特训敌人·隐匿"], ["新首领"]),
            new() { Name = "新首领", AbilityList = ["新技能"] }, [new() { TypeName = "隐匿" }]);
        vm.BossName.Should().Be("新首领");
        vm.Panel!.Boss.AbilityList.Should().Equal("新技能");
        vm.EnemyTypeDetails.Should().ContainSingle().Which.TypeName.Should().Be("隐匿");
    }
}
