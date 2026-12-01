using System.Drawing;
using ASPAssistant.Core.Data;
using ASPAssistant.Core.Services;
using Moq;

namespace ASPAssistant.Tests.Services;

public sealed class RoundEnemyReaderTests
{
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
