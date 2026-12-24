using System.Drawing;
using System.Text.Json;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using Moq;

namespace HongxueCompanion.Tests.Services;

public sealed class RoundEnemyReaderTests
{
    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("第4回合小怪识别失败", 2)]
    [InlineData("第14回合小怪识别失败", 14)]
    public async Task MovingBossEnemyPanels(string file, int round)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_MOVING_BOSS") is not { } dir) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var image = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(dir, file + ".png")));
        using var stream = new MemoryStream(image);
        using var frame = new Bitmap(stream);
        using var ocr = new MaaOcrEngine(data);
        var hud = await new ShopEconomyReader(ocr).ReadPreparationAsync(image, frame.Width, frame.Height);
        Assert.Equal(round, hud.Round);
        var routes = await GarrisonRoundRouteStore.LoadAsync(data);
        var reader = new RoundEnemyReader(ocr, routes, CodexBounty.Load().Select(b => b.Title).ToHashSet());
        var layout = RoundEnemyReader.Inspect(frame, false);
        Assert.True(layout.WideScrollablePanel);
        Assert.True(layout.EndsAtBottom);
        var state = new RoundEnemyState();
        state.Observe(round);
        if (round == 2)
        {
            Assert.Equal(230, layout.Names.Bottom);
            var page = await reader.ReadAsync(image, frame, layout, mode: hud.Mode, round: round);
            Assert.NotNull(page);
            Assert.False(Assert.Single(page.Rows).Clipped);
            state.ApplyRead(page, reader, hud.Mode);
            Assert.True(state.Info!.HasCompleteList);
            Assert.Equal(["萨卡兹枯朽战士"], state.Info.Names);
            Assert.Empty(state.Info.Bounties);
            return;
        }
        Assert.Equal((297, 466, 475), (layout.ThumbTop, layout.ThumbBottom, layout.Names.Bottom));
        var isolated = await reader.ReadAsync(image, frame, layout, mode: hud.Mode, round: round);
        Assert.NotNull(isolated);
        Assert.False(isolated.StartsAtTop);
        Assert.True(isolated.HasUnreadRows);
        // Only the bottom frame was captured. Simulate connected pages up to the
        // last position in the log (thumb y=279), then read the actual bottom.
        var top = new RoundEnemyReadResult(["新生血裔"], [], true, false, false, "敌人", 0)
        {
            Leaders = ["假想敌：管"], HasPortraits = true, ViewHeight = 413d/720,
            ScrollTop = 74d/720, ScrollBottom = 243d/720,
            Rows = [new("领袖", "假想敌：管", .17, false), new("敌人", "新生血裔", 421d/720, false)]
        };
        var middle = new RoundEnemyReadResult(["新生血裔","堂皇"], [], false, false, false, "敌人", 0)
        {
            HasPortraits = true, ViewHeight = 413d/720, ScrollTop = 181d/720, ScrollBottom = 350d/720,
            Rows = [new("敌人", "新生血裔", 160d/720, false), new("敌人", "堂皇", 344d/720, false)]
        };
        var previous = new RoundEnemyReadResult(["堂皇","“余音”"], [], false, false, false, "敌人", 0)
        {
            HasPortraits = true, ViewHeight = 413d/720, ScrollTop = 279d/720, ScrollBottom = 448d/720,
            Rows = [new("敌人", "堂皇", 104d/720, false), new("敌人", "“余音”", 221d/720, false)]
        };
        state.ApplyRead(top);
        state.ApplyRead(middle);
        state.ApplyRead(previous);
        Assert.False(state.Info!.HasCompleteList);
        var bottom = await reader.ReadAsync(image, frame, layout, previous, hud.Mode, round);
        Assert.NotNull(bottom);
        Assert.True(bottom.Rows[0].Clipped);
        Assert.False(bottom.HasUnreadRows);
        Assert.Equal(["堂皇", "“余音”"], bottom.Names);
        var stamp = RoundEnemyReader.PageStamp(frame, layout);
        var wheel = new PendingEnemyWheel(default, image, layout, bottom, false, 0)
            { Settlement = new(stamp, layout.ThumbTop, layout.ThumbBottom) };
        Assert.False(wheel.ObservePosition(image, frame, layout, stamp, 100));
        Assert.True(wheel.ObservePosition(image, frame, layout, stamp, 600));
        Assert.True(wheel.AtBottom);
        Assert.False(wheel.ObservePosition(image, frame, layout with { MoreBelow = true }, stamp, 1200));
        Assert.False(wheel.AtBottom);
        state.ApplyRead(bottom, reader, hud.Mode);
        Assert.True(state.Info!.HasCompleteList);
        Assert.Equal(["新生血裔", "堂皇", "“余音”", "假想敌：管"], state.Info.RouteNames);
    }

    [Fact]
    public void MovingBossCarryoverRequiresUnambiguousPortraitTravel()
    {
        var prior = new RoundEnemyReadResult(["堂皇"], [], false, false, false, "敌人", 0)
        {
            HasPortraits = true, ScrollTop = .3, ScrollBottom = .5, ViewHeight = .6,
            Rows = [new("敌人", "堂皇", .25, false)]
        };
        Assert.Equal("堂皇", prior.PreviousPortrait(.1, .35, .55)?.Name);
        Assert.Null(prior.PreviousPortrait(.1, .31, .51));
        Assert.Null(prior.PreviousPortrait(.1, .5, .7));
        Assert.Null(prior.PreviousPortrait(.1, .35, .65));
        Assert.Null((prior with { Rows = [.. prior.Rows, new("敌人", "其他", .26, false)] }).PreviousPortrait(.1, .35, .55));
        var info = new RoundEnemyInfo(14, ["新生血裔", "堂皇", "堂皇"]) { Leaders = ["新生血裔", "堂皇", "“余音”", "假想敌：管"] };
        Assert.Equal(["新生血裔", "堂皇", "堂皇", "“余音”", "假想敌：管"], info.RouteNames);
    }

    [Theory]
    [InlineData("敌人", 5, "冰爆源石虫•α", "", "冰爆源石虫·α", false, 0)]
    [InlineData("敌人", 5, "冰爆源石虫·a", "冰爆源石虫•α", "冰爆源石虫·α", false, 1)]
    [InlineData("敌人", 5, "护障•P", "", "护障·P", false, 0)]
    [InlineData("悬赏", 4, "无人机护障•P", "", "无人机护障·P", true, 0)]
    [InlineData("悬赏", 4, "异质裂兽•α", "", "异质裂兽·α", true, 0)]
    [InlineData("悬赏", 4, "转译基底•α", "", "转译基底·α", true, 0)]
    [InlineData("悬赏", 4, "杰斯顿•威廉姆斯", "", "杰斯顿·威廉姆斯", true, 0)]
    [InlineData("敌人", 4, "萨卡兹子裔集很者", "萨卡兹子裔集很者", "萨卡兹子裔集恨者", false, 1)]
    [InlineData("敌人", 4, "萨卡兹子裔集很者", "萨卡兹子裔补给车", "萨卡兹子裔补给车", false, 1)]
    [InlineData("敌人", 4, "深池喑影术师队长", "深池喑影术师队长", "深池暗影术师队长", true, 1)]
    [InlineData("悬赏", 4, "高准度伦蒂尼姆城坊自行炮", "高准度伦蒂尼姆城坊自行炮", "高准度伦蒂尼姆城防自行炮", true, 1)]
    [InlineData("敌人", 4, "深池侦察X", "深池侦察X", null, false, 1)]
    [InlineData("敌人", 4, "法术大师A3", "法术大师A3", null, false, 1)]
    [InlineData("悬赏", 4, "法术大师A3", "法术大师A3", null, false, 1)]
    [InlineData("悬赏", 4, "法术大师A1", "法术大师A1", null, false, 1)]
    [InlineData("敌人", 14, "假想敌：X", "假想敌：X", null, false, 1)]
    [InlineData("敌人", 14, "假想敌：胃", "", "假想敌：胄", false, 0)]
    [InlineData("敌人", 4, "磨茗", "", "磨砻", false, 0)]
    [InlineData("敌人", 4, "深池侦察兵", "", "深池侦察兵", false, 0)]
    [InlineData("敌人", 4, "萨卡兹子裔集很者", "", null, false, 1)]
    public async Task SingleCharacterCorrectionRunsAfterTheLineRetry(string heading, int round, string pageText,
        string lineText, string? expected, bool bounty, int retries)
    {
        using var panel = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(panel))
            graphics.FillRectangle(Brushes.White, 862, 126, 108, 18);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 769, 62, 82, 442))
            .ReturnsAsync([new(heading, (798, 79, 36, 25))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 263, 396))
            .ReturnsAsync([new(pageText, (14, 15, 101, 22))]);
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(lineText.Length == 0 ? [] : [new(lineText, (0, 0, 101, 22))]);
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var bountyNames = CodexBounty.Load().Select(b => b.Title).ToHashSet(StringComparer.Ordinal);
        var reader = new RoundEnemyReader(ocr.Object, routes, bountyNames);
        var layout = new RoundEnemyReader.Layout(new(769, 62, 82, 44), new(833, 108, 277, 396), null, heading == "悬赏", false, true);

        var read = await reader.ReadAsync(ImageBytes.Encode(panel), panel, layout, mode: "规程等级15", round: round);

        Assert.NotNull(read);
        Assert.Equal(expected is not null && !bounty ? [expected] : [], read.Names);
        Assert.Equal(expected is not null && bounty ? [expected] : [], read.Bounties);
        Assert.Equal(expected is null, read.HasUnreadRows);
        Assert.Equal(retries, read.Retries);
        ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()), Times.Exactly(retries));
    }

    [Theory]
    [InlineData("妖拐", "妖怪")]
    [InlineData("磨垄", "磨砻")]
    [InlineData("「微龙」", "威龙")]
    [InlineData("\"重甲术\"", "重甲兵")]
    [InlineData("萨卡兹子裔集恨者•", "萨卡兹子裔集恨者")]
    [InlineData("萨卡兹子裔集恨•", "萨卡兹子裔集恨者")]
    [InlineData("萨卡兹子裔X！根者", "萨卡兹子裔集恨者")]
    [InlineData("萨咔兹子裔集很者", "萨卡兹子裔集恨者")]
    [InlineData("法术大师A", "法术大师A1")]
    public void ShortNamesLengthChangesMultipleErrorsAndDescriptionPunctuationAreRejected(string read, string candidate)
    {
        Assert.Null(RoundEnemyReader.CorrectSingleCharacter(read, new HashSet<string> { candidate }, null, false));
    }

    [Fact]
    public void OverlappingRowsKeepSeparateEntriesWithTheSameName()
    {
        var state = new RoundEnemyState();
        state.Observe(3);
        state.ApplyRead(new(["同名", "同名"], [], true, false, false, "敌人", 0)
        {
            ScrollTop = .1, ScrollBottom = .4, ViewHeight = .6, HasPortraits = true,
            Rows = [new("敌人", "同名", .2, false), new("敌人", "同名", .4, true)]
        });
        state.ApplyRead(new(["同名", "同名"], [], false, true, false, "敌人", 0)
        {
            ScrollTop = .2, ScrollBottom = .5, ViewHeight = .6, HasPortraits = true,
            Rows = [new("敌人", "同名", .2, false), new("敌人", "同名", .4, false)]
        });
        Assert.True(state.Info!.HasCompleteList);
        Assert.Equal(["同名", "同名", "同名"], state.Info.Names);
    }

    [Fact]
    public void QuotedCorrectionReturnsTheCatalogSpelling()
    {
        var candidates = new HashSet<string> { "“萨科塔之眼”" };
        Assert.Equal("“萨科塔之眼”", RoundEnemyReader.CorrectSingleCharacter("\"萨科塔之艰\"", candidates, null, false));
        Assert.Null(RoundEnemyReader.CorrectSingleCharacter("萨科塔之眼", candidates, null, false));
        Assert.Equal("杰斯顿·威廉姆斯", RoundEnemyReader.CorrectSingleCharacter(
            "杰斯屯·威廉姆斯", null, new HashSet<string> { "杰斯顿·威廉姆斯" }, true));
    }

    [Fact]
    public void EnemyPriorityAppliesOnlyToAnUnambiguousEdit()
    {
        var candidates = new HashSet<string> { "甲乙丙丁" };
        var bounties = new HashSet<string> { "甲乙庚戊" };
        Assert.Equal("甲乙丙丁", RoundEnemyReader.CorrectSingleCharacter("甲乙丙戊", candidates, bounties, false));
        Assert.Equal("甲乙庚戊", RoundEnemyReader.CorrectSingleCharacter("甲乙丙戊", candidates, bounties, true));
        bounties.Add("甲乙丙己");
        Assert.Null(RoundEnemyReader.CorrectSingleCharacter("甲乙丙戊", candidates, bounties, false));
        Assert.Null(RoundEnemyReader.CorrectSingleCharacter("甲乙丙戊", null, bounties, false));
    }

    [Fact]
    public void RealCatalogNeverReplacesAnExactNameOrGuessesASiblingDistinction()
    {
        using var routes = JsonDocument.Parse(File.ReadAllText(Path.Combine(GarrisonRoundRoutesTests.DataDirectory, "garrison_round_routes.json")));
        var names = routes.RootElement.GetProperty("levels").EnumerateObject()
            .SelectMany(level => level.Value.GetProperty("groups").EnumerateArray())
            .SelectMany(group => group.GetProperty("units").EnumerateObject())
            .Select(unit => unit.Name).Concat(CodexBounty.Load().Select(b => b.Title))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var name in names)
            Assert.Null(RoundEnemyReader.CorrectSingleCharacter(name, names, null, false));

        var siblings = names.Select(name => (Original: name, Text: name.Trim('“', '”', '‘', '’', '「', '」', '『', '』', '"', '\'')))
            .Where(name => name.Text.Length >= 4)
            .SelectMany(name => name.Text.Select((_, index) => (name.Original, name.Text, Index: index, Key: name.Text.Remove(index, 1))))
            .GroupBy(edit => (edit.Index, edit.Key))
            .Where(group => group.Select(edit => edit.Text[edit.Index]).Distinct().Count() > 1).ToArray();
        Assert.NotEmpty(siblings);
        foreach (var group in siblings)
        {
            char replacement = "龘齉麤鱻".First(c => group.All(edit => edit.Text[edit.Index] != c));
            var typo = group.Key.Key.Insert(group.Key.Index, replacement.ToString());
            Assert.Null(RoundEnemyReader.CorrectSingleCharacter(typo, names, null, false));
            // Also exercise the full-pool sibling check when each section is unique by itself.
            var first = group.First();
            var second = group.First(edit => edit.Text[edit.Index] != first.Text[first.Index]);
            var regular = new HashSet<string> { first.Original };
            var bounty = new HashSet<string> { second.Original };
            Assert.Null(RoundEnemyReader.CorrectSingleCharacter(typo, regular, bounty, false));
            Assert.Null(RoundEnemyReader.CorrectSingleCharacter(typo, regular, bounty, true));
        }
    }

    [Theory]
    [InlineData(63, 100, 406, true)]
    [InlineData(80, 100, 406, true)]
    [InlineData(63, 56, 525, false)]
    public void ScrollablePanelRequiresTheRimToReachTheScrollbar(int heading, int rim, int thumbBottom, bool more)
    {
        using var panel = new Bitmap(1600, 900);
        using (var g = Graphics.FromImage(panel))
        {
            using var section = new SolidBrush(Color.FromArgb(heading, heading, heading));
            using var border = new SolidBrush(Color.FromArgb(rim, rim, rim));
            g.FillRectangle(Brushes.Gray, 1394, 105, 3, thumbBottom - 104);
            // The internal heading also covers the left edge sample, but stops short of the track.
            g.FillRectangle(section, 936, 407, 445, 24);
            g.FillRectangle(border, 920, 535, 480, 1);
        }
        var layout = RoundEnemyReader.Inspect(panel, false);
        Assert.True(layout.Scrolled);
        Assert.Equal(thumbBottom, layout.ThumbBottom);
        Assert.Equal(535, layout.Names.Bottom);
        Assert.Equal(more, layout.MoreBelow);
        Assert.Equal(!more, layout.EndsAtBottom);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(250, true)]
    [InlineData(420, false)]
    [InlineData(250, false, true)]
    public async Task OrdinaryRosterNeedsIndependentBottomEvidence(int panelBottom, bool complete, bool singleColumn = false)
    {
        using var panel = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(panel))
        {
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            foreach (int y in new[] { 126, 200 }) g.FillRectangle(Brushes.White, 862, y, 108, 18);
            if (singleColumn)
            {
                for (int y = panelBottom; y < panelBottom + 8; y += 2) panel.SetPixel(751, y, Color.Gray);
            }
            else if (panelBottom != 0) g.FillRectangle(Brushes.Gray, 742, panelBottom, 385, 14);
        }
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] _, int x, int y, int w, int h) => (IReadOnlyList<OcrTextResult>)(x != 0
                ? [new("敌人", (798, 79, 36, 25))]
                : [new("Dor-1号失败品", (14, 18, 101, 18)), new("莱茵生命防卫科高级成员", (14, 92, 101, 18))]));
        var routes = await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var layout = RoundEnemyReader.Inspect(panel, false);
        var read = await new RoundEnemyReader(ocr.Object, routes).ReadAsync(ImageBytes.Encode(panel), panel, layout, mode: "规程等级10", round: 3);
        Assert.Equal(panelBottom == 0 || singleColumn, layout.BottomUnknown);
        if (singleColumn) Assert.True(layout.Names.Bottom > panelBottom);
        Assert.Equal(complete, read!.EndsAtBottom);
        Assert.True(read.StartsAtTop);
        var state = new RoundEnemyState();
        state.Observe(3);
        state.ApplyRead(read);
        Assert.Equal(["Dor-1号失败品", "莱茵生命防卫科高级成员"], state.Info!.Names);
        Assert.Equal(complete, state.Info.HasCompleteList);
    }

    [Fact]
    public async Task UncertainBottomRequiresEveryCompatibleGroupToEndAtTheObservedRow()
    {
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var names = new HashSet<string> { "Dor-1号失败品" };
        Assert.False(routes.ConfirmsOrdinaryRoster("规程等级10", 3, names));
        names.Add("莱茵生命防卫科高级成员");
        Assert.True(routes.ConfirmsOrdinaryRoster("规程等级10", 3, names));
        Assert.False(routes.ConfirmsOrdinaryRoster(null, 3, names));
        Assert.False(routes.ConfirmsOrdinaryRoster("规程等级10", 14, names));
    }

    [Fact]
    public async Task RoundFourSarkazPrefixVariantsMatchTheRouteCatalogWithoutRetries()
    {
        using var panel = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(panel))
            foreach (int y in new[] { 126, 200, 274 })
                graphics.FillRectangle(Brushes.White, 862, y, 108, 18);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 769, 62, 82, 442))
            .ReturnsAsync([new("敌人", (798, 79, 36, 25))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 263, 396))
            .ReturnsAsync([new("萨卡茲子裔战士", (14, 15, 101, 22)), new("萨卡兹子商补给车", (14, 89, 101, 22)),
                new("萨卡茲子商集恨者", (14, 163, 101, 22))]);
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var reader = new RoundEnemyReader(ocr.Object, routes);
        var layout = new RoundEnemyReader.Layout(new(769, 62, 82, 44), new(833, 108, 277, 396), null, false, false, false);
        var read = await reader.ReadAsync(ImageBytes.Encode(panel), panel, layout, mode: "规程等级15", round: 4);
        Assert.NotNull(read);
        Assert.Equal(["萨卡兹子裔战士", "萨卡兹子裔补给车", "萨卡兹子裔集恨者"], read.Names);
        Assert.False(read.HasUnreadRows);
        Assert.Equal(0, read.Retries);
        Assert.Equal(GarrisonRouteStatus.Confirmed, routes.Find("city", "规程等级15", 4, read.Names).Status);
    }

    [Fact]
    public async Task ClippedRedLeaderAboveEnemyHeadingIsNotABounty()
    {
        using var frame = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(frame))
        {
            graphics.FillRectangle(Brushes.Red, 798, 70, 32, 9);
            graphics.FillRectangle(Brushes.White, 862, 106, 54, 18);
        }
        var layout = RoundEnemyReader.Inspect(frame, false);
        Assert.True(layout.HasLeaderHeading);
        var image = ImageBytes.Encode(frame);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(image, 769, 62, 82, 442))
            .ReturnsAsync([new("敌人", (798, 370, 36, 25))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 263, 442))
            .ReturnsAsync([new("矩兽", (14, 44, 54, 18))]);
        var reader = new RoundEnemyReader(ocr.Object, null, new HashSet<string> { "矩兽" });
        var read = await reader.ReadAsync(image, frame, layout with
        {
            Title = new(769, 62, 82, 44), Names = new(833, 108, 277, 396), Scrolled = true
        }, new(["访问团新兵"], [], false, true, false, "敌人", 0));
        Assert.NotNull(read);
        Assert.Equal(["矩兽"], read.Leaders);
        Assert.Empty(read.Bounties);
        Assert.Empty(read.Names);
        Assert.True(read.HasUnreadRows);
    }

    [Theory]
    [InlineData("假想敌：胃")]
    [InlineData("假想敌:胃")]
    public async Task LeaderDescriptionCanBridgeToTheEnemyPage(string rawLeader)
    {
        using var topImage = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(topImage))
            graphics.FillRectangle(Brushes.White, 862, 126, 108, 18);
        byte[] topFrame = ImageBytes.Encode(topImage), midFrame = ImageBytes.Encode(topImage);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.Is<byte[]>(b => ReferenceEquals(b, topFrame)), 769, 62, 82, 442))
            .ReturnsAsync([new("领袖", (798, 79, 36, 25))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.Is<byte[]>(b => ReferenceEquals(b, midFrame)), 769, 62, 82, 442))
            .ReturnsAsync([new(",", (769, 62, 82, 442))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 263, 396))
            .ReturnsAsync([new(rawLeader, (14, 15, 101, 22))]);
        var reader = new RoundEnemyReader(ocr.Object);
        var layout = new RoundEnemyReader.Layout(new(769, 62, 82, 44), new(833, 108, 277, 396), null, false, false, true)
            { ThumbTop = 75, ThumbBottom = 247 };

        var top = await reader.ReadAsync(topFrame, topImage, layout);
        Assert.NotNull(top);
        Assert.Equal("假想敌：胄", Assert.Single(top.Leaders));
        var mid = await reader.ReadAsync(midFrame, topImage, layout with { Scrolled = true, ThumbTop = 157, ThumbBottom = 330 }, top);
        Assert.NotNull(mid);
        Assert.True(mid.HasProgress);
        Assert.False(mid.HasNames);
        Assert.False(mid.HasUnreadRows);
        Assert.False(RoundEnemyReadResult.OverlapsLeader(top, .40, .64));

        var state = new RoundEnemyState();
        state.Observe(14);
        state.ApplyRead(top);
        state.ApplyRead(mid);
        Assert.False(state.Info!.HasCompleteList);
        state.ApplyRead(new(["宿主重装士兵", "重装防御组长"], [], false, true, false, "敌人", 0)
            { LeaderContinuation = true, ScrollTop = .407, ScrollBottom = .646 });
        Assert.True(state.Info!.HasCompleteList);
        Assert.Equal(["宿主重装士兵", "重装防御组长", "假想敌：胄"], state.Info.RouteNames);
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var route = routes.Find("snow", "规程等级13", 14, state.Info.RouteNames);
        Assert.Contains(route.Routes.SelectMany(line => line.Sources), source => source.Level == "level_act3autochess_h07_01_s");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesertTankAboveEnemyHeadingStaysBountyAcrossDesktopScrolls(bool readEnemyHeadingOnFirstPage)
    {
        const string mode = "规程等级10", tank = "尖端萨卡兹枯朽战车";
        string[] ordinary = ["萨卡兹子裔工匠组长", "萨卡兹子裔改装补给车", "萨卡兹子裔链术师组长"];
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        Assert.Contains(tank, routes.PossibleEnemies(mode, 11)!);
        var ocr = new Mock<IOcrEngine>();
        var reader = new RoundEnemyReader(ocr.Object, routes, CodexBounty.Load().Select(b => b.Title).ToHashSet());
        var state = new RoundEnemyState();
        state.Observe(11);
        RoundEnemyReadResult? previous = null;
        foreach (int thumb in new[] { 84, 106, 196, 209 })
        {
            using var panel = new Bitmap(1600, 900);
            int shift = (int)Math.Round((thumb - 84) * 457d / 315);
            int top = thumb == 84 ? 135 : 78;
            var words = new List<OcrTextResult>();
            using (var graphics = Graphics.FromImage(panel))
            {
                if (thumb == 84) graphics.FillRectangle(Brushes.Gold, 990, 94, 40, 14);
                foreach (var (name, y) in new[] { (tank, 160), (ordinary[0], 300), (ordinary[1], 425), (ordinary[2], 570) })
                {
                    if (y - shift < top || y - shift + 20 > 535) continue;
                    graphics.FillRectangle(Brushes.White, 1100, y - shift, 100, 20);
                    words.Add(new(name, (15, y - shift - top, 100, 20)));
                }
            }
            var gold = RoundEnemyReader.Inspect(panel, false).HasBountyHeading;
            Assert.Equal(thumb == 84, gold);
            var layout = new RoundEnemyReader.Layout(new(961, 78, 103, 55), new(1041, 135, 346, thumb == 209 ? 399 : 400),
                null, gold, thumb != 84, thumb != 209) { ThumbTop = thumb, ThumbBottom = thumb + 315 };
            OcrTextResult[] headings = thumb == 106 || thumb == 84 && readEnemyHeadingOnFirstPage
                ? [new("敌人", (975, 235 - shift, 50, 22))] : [];
            ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 961, 78, 103, It.IsAny<int>())).ReturnsAsync(headings);
            ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(words);
            ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
            var read = await reader.ReadAsync(ImageBytes.Encode(panel), panel, layout, previous, mode, 11);
            Assert.NotNull(read);
            if (thumb <= 106) Assert.Equal([tank], read.Bounties);
            state.ApplyRead(read, reader, mode);
            previous = read;
        }
        var info = state.Info!;
        Assert.True(info.HasCompleteList);
        Assert.Equal(ordinary, info.Names);
        Assert.Equal([tank], info.Bounties);
        Assert.True(routes.Find("desert_steel", mode, 11, info.RouteNames).Status is GarrisonRouteStatus.Confirmed or GarrisonRouteStatus.Candidates);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesertRoundElevenMuMuFirstPageSeparatesTank()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_ROUND11_MUMU") is not { } file) return;
        using var archive = System.IO.Compression.ZipFile.OpenRead(file);
        using var input = archive.GetEntry("frame-3")!.Open();
        using var bytes = new MemoryStream();
        await input.CopyToAsync(bytes);
        bytes.Position = 0;
        using var panel = new Bitmap(bytes);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var reader = new RoundEnemyReader(ocr, routes, CodexBounty.Load().Select(b => b.Title).ToHashSet());
        var read = await reader.ReadAsync(bytes.ToArray(), panel, RoundEnemyReader.Inspect(panel, false), mode: "规程等级10", round: 11);
        Assert.NotNull(read);
        Assert.Equal(["尖端萨卡兹枯朽战车"], read.Bounties);
        Assert.Equal(["萨卡兹子裔工匠组长", "萨卡兹子裔改装补给车"], read.Names);
    }

    [Fact]
    public async Task CarryoverBountyDoesNotChangeTheRouteRoster()
    {
        using var panel = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(panel))
            foreach (int y in new[] { 126, 285, 402, 452 })
                graphics.FillRectangle(Brushes.White, 862, y, 60, 18);
        OcrTextResult[] headings = [new("悬赏", (800, 80, 34, 20)), new("敌人", (798, 240, 34, 22))];
        OcrTextResult[] names = [new("骇笑看客", (13, 14, 82, 24)),
            new("深池侦察犬", (13, 173, 82, 24)), new("深池方阵战士", (13, 290, 82, 24)),
            new("深池暗影术师", (13, 340, 82, 24))];
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 769, 62, 82, 460)).ReturnsAsync(headings);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 261, 414)).ReturnsAsync(names);
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var reader = new RoundEnemyReader(ocr.Object, routes, new HashSet<string> { "骇笑看客", "深池方阵战士", "深池暗影术师" });
        var layout = new RoundEnemyReader.Layout(new(769, 62, 82, 44), new(833, 108, 277, 414), null, true, false, false);

        var read = await reader.ReadAsync(ImageBytes.Encode(panel), panel, layout, mode: "规程等级13", round: 4);

        Assert.NotNull(read);
        Assert.Equal(["深池侦察犬", "深池暗影术师"], read.Names);
        Assert.Equal(["骇笑看客", "深池方阵战士"], read.Bounties);
        Assert.False(read.HasUnreadRows);
        Assert.Equal(0, read.Retries);
        var route = routes.Find("snow", "规程等级13", 4, read.Names);
        Assert.Equal(GarrisonRouteStatus.Candidates, route.Status);
        Assert.Contains(route.Routes.SelectMany(path => path.Sources), source => source.Enemy == "深池侦察犬");
        Assert.DoesNotContain(route.Routes.SelectMany(path => path.Sources), source => source.Enemy == "深池方阵战士");
    }

    [Fact]
    public async Task NameRetryDoesNotStartInPortraitWhenHeadingBoxExtendsLeft()
    {
        using var panel = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.FillRectangle(Brushes.White, 821, 125, 10, 18);
            graphics.FillRectangle(Brushes.White, 821, 167, 10, 24);
            graphics.FillRectangle(Brushes.White, 872, 125, 105, 18);
            graphics.FillRectangle(Brushes.White, 861, 241, 80, 17);
            graphics.FillRectangle(Brushes.White, 872, 355, 105, 18);
        }
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 769, 62, 82, 418))
            .ReturnsAsync([new("敌人", (769, 76, 66, 32))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), 372))
            .ReturnsAsync((byte[] _, int x, int y, int width, int height) =>
                [new("“萨科塔之翼”", (width - 241, 10, 121, 29)),
                new("妖怪MKII", (width - 250, 128, 90, 25)),
                new("“萨科塔之眼", (width - 241, 240, 116, 27))]);
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] _, int x, int y, int width, int height) =>
                width > 100 ? [new("“萨科塔之翼”", (x, y, width, height))] : []);
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var layout = new RoundEnemyReader.Layout(new(769, 62, 82, 44), new(833, 108, 277, 372), null, false, false, true);

        var read = await new RoundEnemyReader(ocr.Object, routes)
            .ReadAsync(ImageBytes.Encode(panel), panel, layout, mode: "规程等级13", round: 5);

        Assert.NotNull(read);
        Assert.Equal(["“萨科塔之翼”", "妖怪MKII", "“萨科塔之眼”"], read.Names);
        Assert.False(read.HasUnreadRows);
        Assert.Equal(1, read.Retries);
    }
}
