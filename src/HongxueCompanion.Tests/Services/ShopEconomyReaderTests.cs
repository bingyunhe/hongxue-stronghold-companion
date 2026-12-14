// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Drawing;
using System.Drawing.Drawing2D;
using HongxueCompanion.Core.Services;
using FluentAssertions;
using Moq;

namespace HongxueCompanion.Tests.Services;

/// <summary>Real bundled OCR on shop frames: round and mode at the top, funds and upgrade price at the bottom.</summary>
[Collection("Native OCR")]
public class ShopEconomyReaderTests(ShopReaderFixture fixture) : IClassFixture<ShopReaderFixture>
{
    [Theory]
    [InlineData("回合71", "7", 7)]
    [InlineData("回合71", "71", null)]
    [InlineData("回合0", "0", null)]
    [InlineData("回合1", "1", 1)]
    [InlineData("回合25", "25", 25)]
    [InlineData("回合26", "26", null)]
    public async Task RoundBadgeRejectsOutOfRangeDigitsBeforeUpdatingTheTracker(string label, string digit, int? expected)
    {
        var ocr = new Mock<IOcrEngine>();
        byte[] frame = [];
        ocr.Setup(e => e.RecognizeRegionAsync(frame, 0, 0, 960, 81))
            .ReturnsAsync([new(label, (582, 27, 86, 20)), new("休息一下", (785, 25, 79, 19))]);
        ocr.Setup(e => e.RecognizeLineAsync(frame, 625, 27, 30, 20)).ReturnsAsync([new(digit, default)]);
        var reader = new ShopEconomyReader(ocr.Object);
        var evidence = await reader.ReadPreparationEvidenceAsync(frame, 1600, 900);
        Assert.Equal(expected, evidence.Hud.Round);
        if (label == "回合71")
        {
            Assert.Equal(expected, await reader.ReadActionRoundAsync(frame, evidence.RoundBox));
            var tracker = new ShopEconomyTracker();
            tracker.Observe(new(7, null, null, false, null, true), confirmRound: true);
            tracker.Observe(evidence.Hud, confirmRound: true);
            Assert.Equal(7, tracker.Current!.Round);
        }
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(1280, 720)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    public async Task HiddenRoundReplaysTheRealPreparationHud(int width, int height)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_HIDDEN_ROUND") is not { } path) return;
        using var source = new Bitmap(path);
        using var frame = new Bitmap(source, width, height);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var hud = await new ShopEconomyReader(ocr).ReadPreparationAsync(ImageBytes.Encode(frame), width, height);
        Assert.True(hud.IsPreparation);
        Assert.Equal(15, hud.Round);
        var enemyPanel = RoundEnemyReader.Inspect(frame, locateButton: true);
        Assert.True(enemyPanel.Title.IsEmpty);
        Assert.InRange(enemyPanel.Button!.Value.X / (double)width, .72, .76);
    }

    [Theory]
    [InlineData(1280, "??", true, true, false, 15)]
    [InlineData(1600, "？？", true, true, false, 15)]
    [InlineData(1920, "？7", true, true, true, 15)]
    [InlineData(1280, "7?", true, true, false, 15)]
    [InlineData(1600, "??", false, true, false, null)]
    [InlineData(1920, "??", true, false, false, null)]
    [InlineData(1280, "?", true, true, false, null)]
    [InlineData(1600, "?7", false, true, true, null)]
    [InlineData(1600, "??回合", true, true, true, null)]
    [InlineData(1600, "7!", true, true, false, null)]
    [InlineData(1600, "14", false, true, true, 14)]
    public async Task HiddenRoundRequiresTwoRecognizableHooksInTheRoundBadge(int width, string badge,
        bool cyan, bool label, bool inline, int? expected)
    {
        int height = width * 9 / 16;
        int x = width * 728 / 1920, y = height * 34 / 1080;
        int w = width * 48 / 1920, h = height * 28 / 1080;
        using var image = new Bitmap(width, height);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(Color.Black);
        if (cyan) DrawBadge(graphics, new(x, y, w, h), Brushes.Cyan, Brushes.Black);
        var frame = ImageBytes.Encode(image);
        var top = new List<OcrTextResult> { new("休息一下", (width / 2, y, w, h)) };
        if (label && inline) top.Add(new($"回合 {badge}", (x - w, y, 2 * w, h)));
        else
        {
            if (label) top.Add(new("回合", (x - w - 4, y, w, h)));
            top.Add(new(badge, (x, y, w, h)));
        }
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(frame, 0, 0, (int)(width * .6), (int)(height * .09))).ReturnsAsync(top);
        ocr.Setup(e => e.RecognizeLineAsync(frame, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        var hud = await new ShopEconomyReader(ocr.Object).ReadPreparationAsync(frame, width, height);
        Assert.True(hud.IsPreparation);
        Assert.Equal(expected, hud.Round);
    }

    internal static void DrawBadge(Graphics graphics, Rectangle box, Brush background, Brush ink)
    {
        graphics.FillRectangle(background, box);
        using var font = new Font("Arial", box.Height * .92f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        graphics.DrawString("??", font, ink, box, format);
    }

    [Theory]
    [InlineData("gray", "??", 15)]
    [InlineData("cyan", "？7", 15)]
    [InlineData("inverted", "7?", 15)]
    [InlineData("blank", "??", null)]
    [InlineData("noise", "??", null)]
    [InlineData("gray", "?", null)]
    [InlineData("gray", "X?", null)]
    [InlineData("gray", "77", null)]
    public async Task FixedBadgeAndActionReadRequireContrastingQuestionMarks(string style, string text, int? expected)
    {
        using var image = new Bitmap(1600, 900);
        var box = new Rectangle(625, 27, 30, 20);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.Black);
            if (style == "blank") g.FillRectangle(Brushes.Cyan, box);
            else if (style == "inverted") DrawBadge(g, box, Brushes.DarkViolet, Brushes.White);
            else DrawBadge(g, box, style == "cyan" ? Brushes.Cyan : Brushes.LightGray, Brushes.Black);
        }
        if (style == "noise")
        {
            var random = new Random(15);
            for (int y = box.Top; y < box.Bottom; y++)
            for (int x = box.Left; x < box.Right; x++)
                image.SetPixel(x, y, random.Next(2) == 0 ? Color.Black : Color.White);
        }
        var frame = ImageBytes.Encode(image);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(frame, 0, 0, 960, 81)).ReturnsAsync([new("休息一下", (785, 25, 79, 19))]);
        ocr.Setup(e => e.RecognizeLineAsync(frame, box.X, box.Y, box.Width, box.Height)).ReturnsAsync([new(text, default)]);
        var reader = new ShopEconomyReader(ocr.Object);
        var evidence = await reader.ReadPreparationEvidenceAsync(frame, 1600, 900);
        Assert.Equal(box, evidence.RoundBox);
        Assert.Equal(expected, evidence.Hud.Round);
        Assert.Equal(expected, await reader.ReadActionRoundAsync(frame, box));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task HiddenRoundAnchorsHeaderAndWalletOnBothClients()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_HIDDEN_ROUND_DIR") is not { } directory) return;
        var samples = Directory.GetFiles(directory, "*.png");
        Assert.Equal(4, samples.Length);
        foreach (var file in samples)
        {
            var png = File.ReadAllBytes(file);
            var frame = ImageBytes.ToBmp(png);
            var (width, height) = ImageBytes.GetDimensions(frame);
            long now = 0;
            var reader = new ShopEconomyReader(fixture.Engine) { WalletTick = () => now };
            var evidence = await reader.ReadPreparationEvidenceAsync(frame, width, height);
            Assert.Equal(15, await reader.ReadActionRoundAsync(frame, evidence.RoundBox));
            var hud = await reader.ReadAsync(png, width, height);
            Assert.True(hud.IsPreparation);
            Assert.Equal(15, hud.Round);
            Assert.Equal(0, hud.Money);
            Assert.True(reader.HasPurchaseHeader(width, height, hud.Mode!), file);
            now = 2000;
            Assert.Equal(hud, await reader.ReadAsync(frame, width, height, reuseIdleFunds: true));
            Assert.Equal(6000, reader.WalletRemainingMs);
            var fresh = await reader.ReadPurchaseAsync(frame, width, height, hud);
            Assert.Equal(hud, fresh);
            Assert.Equal(8000, reader.WalletRemainingMs);
        }
    }

    [Fact]
    public async Task OrdinaryRoundLabelsKeepTheirNumber()
    {
        var ocr = new Mock<IOcrEngine>();
        byte[] frame = [];
        var reader = new ShopEconomyReader(ocr.Object);
        for (int round = 1; round <= 15; round++)
        {
            ocr.Setup(e => e.RecognizeRegionAsync(frame, 0, 0, 960, 81))
                .ReturnsAsync([new($"回合 {round}", (578, 24, 80, 24)), new("休息一下", (781, 20, 87, 28))]);
            Assert.Equal(round, (await reader.ReadPreparationAsync(frame, 1600, 900)).Round);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExtendedGoldBorderRequiresVisibleWalletStrokes(bool hasDigits)
    {
        using var image = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.Gold, 1120, 513, 110, 3);
            g.FillRectangle(Brushes.Gold, 1152, 541, 70, 2);
            if (hasDigits)
            {
                using var pen = new Pen(Color.Gold, 3);
                g.DrawEllipse(pen, 1193, 521, 11, 13);
            }
        }
        var reader = new ShopEconomyReader(Mock.Of<IOcrEngine>());
        var sample = reader.SampleMoneyPixels(BmpPixels.TryRead(ImageBytes.Encode(image))!);
        Assert.Equal(hasDigits, sample.Length > 0);
    }

    [Fact]
    public async Task PurchaseHudReadsNewRoundAndMoneyWithoutRereadingMatchingLabels()
    {
        const int width = 1920, height = 1080;
        byte[] Frame(int number, bool differentMode = false)
        {
            using var image = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(image);
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.Red, 36, 20, differentMode ? 90 : 116, 24);
            graphics.FillRectangle(Brushes.White, 925, 29, 84, 22);
            graphics.FillRectangle(Brushes.Cyan, 748, 24, number, 16);
            return ImageBytes.Encode(image);
        }
        var original = Frame(7);
        var sameRound = Frame(7);
        var nextRound = Frame(8);
        var changedMode = Frame(7, true);
        var ocr = new Mock<IOcrEngine>();
        int topReads = 0, amountReads = 0, roundReads = 0;
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync((byte[] frame, int _, int _, int _, int _) =>
            {
                topReads++;
                return (IReadOnlyList<OcrTextResult>)[new(ReferenceEquals(frame, changedMode) ? "规程等级15" : "规程等级13", (36, 20, 116, 24)),
                    new("回合7", (710, 22, 71, 22)), new("休息一下", (925, 29, 84, 22))];
            });
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, It.Is<int>(y => y > 800), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new("已满级", (300, 979, 60, 32))]);
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(() => { amountReads++; return (IReadOnlyList<OcrTextResult>)[new("6", default)]; });
        ocr.Setup(e => e.RecognizeLineAsync(nextRound, 710, 22, 89, 22))
            .ReturnsAsync(() => { roundReads++; return (IReadOnlyList<OcrTextResult>)[new("回合8", default)]; });
        ocr.Setup(e => e.RecognizeLineAsync(changedMode, 36, 20, 134, 24))
            .ReturnsAsync([new("规程等级15", default)]);

        var reader = new ShopEconomyReader(ocr.Object);
        var previous = await reader.ReadAsync(original, width, height);
        var same = await reader.ReadPurchaseAsync(sameRound, width, height, previous);
        Assert.Equal(6, same.Money);
        Assert.Equal(1, topReads);
        Assert.Equal(2, amountReads);
        var advanced = await reader.ReadPurchaseAsync(nextRound, width, height, previous);
        Assert.Equal(8, advanced.Round);
        Assert.Null(advanced.Money);
        Assert.Equal(1, roundReads);
        Assert.Equal(1, topReads);
        var mode = await reader.ReadPurchaseAsync(changedMode, width, height, previous);
        Assert.Equal("规程等级15", mode.Mode);
        Assert.Null(mode.Money);
        Assert.Equal(2, topReads);
        Assert.Equal(2, amountReads);
    }

    [Fact]
    public async Task IdleFundsReuseRequiresTheSameAnchoredDigitsAndNeverAppliesToConfirmation()
    {
        byte[] Frame(bool changed)
        {
            using var image = new Bitmap(1920, 1080);
            using var graphics = Graphics.FromImage(image);
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.Red, 36, 20, 116, 24);
            graphics.FillRectangle(Brushes.White, 925, 29, 84, 22);
            graphics.FillRectangle(Brushes.Cyan, 748, 24, 7, 16);
            graphics.FillRectangle(Brushes.Gold, 1760, 805, 100, 40);
            if (changed) graphics.FillRectangle(Brushes.Black, 1820, 815, 18, 13);
            return ImageBytes.Encode(image);
        }
        var original = Frame(false);
        var changed = Frame(true);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync([new("规程等级13", (36, 20, 116, 24)), new("回合7", (710, 22, 71, 22)),
                new("休息一下", (925, 29, 84, 22))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, It.Is<int>(y => y > 800), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new("已满级", (300, 979, 60, 32))]);
        int reads = 0;
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] frame, int _, int _, int _, int _) =>
            {
                reads++;
                return (IReadOnlyList<OcrTextResult>)[new(ReferenceEquals(frame, changed) ? "7" : "10", default)];
            });
        long now = 0;
        var reader = new ShopEconomyReader(ocr.Object) { WalletTick = () => now };
        Assert.Equal(10, (await reader.ReadAsync(original, 1920, 1080)).Money);
        Assert.False(reader.WalletPixelsChanged(BmpPixels.TryRead(original)!));
        Assert.True(reader.WalletPixelsChanged(BmpPixels.TryRead(changed)!));
        foreach (long tick in new long[] { 2000, 6000, 7999 })
        {
            now = tick;
            Assert.Equal(10, (await reader.ReadAsync(original, 1920, 1080, reuseIdleFunds: true)).Money);
        }
        Assert.Equal(1, reads);
        now = 8000;
        Assert.Equal(10, (await reader.ReadAsync(original, 1920, 1080, reuseIdleFunds: true)).Money);
        Assert.Equal(2, reads);
        now += 100;
        var current = await reader.ReadAsync(changed, 1920, 1080, reuseIdleFunds: true);
        Assert.Equal(7, current.Money);
        Assert.Equal(3, reads);
        Assert.Equal(7, (await reader.ReadPurchaseAsync(changed, 1920, 1080, current)).Money);
        Assert.Equal(4, reads);
    }
    [Trait("Category", "LocalScreenshot")]
    [Theory]
    [InlineData(1449, 815)]
    [InlineData(1280, 720)]
    public async Task MultiplayerFirstRoundReadsTheVisibleUpgradePrice(int width, int height)
    {
        using var original = new Bitmap(fixture.Sample("shop-round1-multiplayer-1449x815.png"));
        using var image = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.DrawImage(original, 0, 0, width, height);
        }
        var bytes = ImageBytes.Encode(image);
        var actual = await new ShopEconomyReader(fixture.Engine).ReadAsync(bytes, width, height);
        actual.Should().Be(new ShopEconomy(1, 4, 5, false, "险境模拟", true));
    }

    [Trait("Category", "LocalScreenshot")]
    [Fact]
    public async Task RecentLocalShopReadsTheConfirmedDifficultyAndVisibleEconomy()
    {
        var bytes = File.ReadAllBytes(fixture.Sample("regulation-level-shop-1449x815.png"));
        var (width, height) = ImageBytes.GetDimensions(bytes);
        var read = await new ShopEconomyReader(fixture.Engine).ReadAsync(bytes, width, height);
        read.Should().Be(new ShopEconomy(1, 4, 5, false, "规程等级7", true));
    }

    [Theory]
    [InlineData("shop-terminal-ui100-2000x1125.png", 2000, 1125)]
    [InlineData("shop-ursus-ui100-2000x1125.png", 2000, 1125)]
    [InlineData("shop-ui100-2000x1125.png", 2000, 1125)]
    [InlineData("shop-closure-round1-1600x1024.png", 1600, 1024)]
    public async Task ReadsFullFramesInEveryTheme(string file, int width, int height)
    {
        var read = await new ShopEconomyReader(fixture.Engine).ReadAsync(File.ReadAllBytes(fixture.Sample(file)), width, height);
        read.Should().Be(new ShopEconomy(1, 4, 5, false, "规程等级1", true));
    }

    [Theory]
    [InlineData("shop-terminal-tier1-color.png", 4, 5, false)]
    [InlineData("shop-terminal-tier2-duplicates.png", 2, 8, false)]
    [InlineData("shop-terminal-tier4-gray.png", 0, 12, false)]
    [InlineData("shop-terminal-tier4-frozen-gray.png", 0, 12, false)]
    [InlineData("shop-frontier-tier1-color.png", 4, 5, false)]
    [InlineData("shop-frontier-tier2-glow.png", 6, 7, false)]
    [InlineData("shop-frontier-tier2-frozen-gray.png", 0, 7, false)]
    [InlineData("shop-frontier-tier4-gray-glow.png", 0, 12, false)]
    [InlineData("shop-tier2-color.png", null, 6, false)]
    [InlineData("shop-tier4-gray.png", null, 12, false)]
    [InlineData("shop-tier6-frozen-gray-glow.png", 0, null, true)]
    [InlineData("shop-tier6-glow-a.png", 11, null, true)]
    [InlineData("shop-tier6-glow-b.png", 11, null, true)]
    public async Task ReadsFundsAndPrice_AndNeverGuessesTheMaskedTop(string file, int? money, int? cost, bool maxed)
    {
        var read = await new ShopEconomyReader(fixture.Engine).ReadAsync(File.ReadAllBytes(fixture.Sample(file)), 1920, 1080);
        read.Should().Be(new ShopEconomy(null, money, cost, maxed, null, false));
    }

    [Theory]
    [InlineData("休息一下", true)]
    [InlineData("作战中", false)]
    public async Task ReadsPhaseBadgeWhenCoopHudOmitsIt(string phase, bool preparing)
    {
        var image = Array.Empty<byte>();
        var ocr = new Mock<IOcrEngine>(MockBehavior.Strict);
        ocr.Setup(o => o.RecognizeRegionAsync(image, 0, 0, 768, 64)).ReturnsAsync(
            new OcrTextResult[] { new("终极模拟", default), new("回合2", default) });
        ocr.Setup(o => o.RecognizeLineAsync(image, 622, 18, 81, 24)).ReturnsAsync(
            new OcrTextResult[] { new(phase, default) });
        var result = await new ShopEconomyReader(ocr.Object).ReadPreparationAsync(image, 1280, 720);
        Assert.Equal(2, result.Round);
        Assert.Equal(preparing, result.IsPreparation);
    }

    [Fact]
    public async Task BanScreenHasNoShopHud()
    {
        var read = await new ShopEconomyReader(fixture.Engine).ReadAsync(File.ReadAllBytes(fixture.Sample("ban-sample-1920x1080.png")), 1920, 1080);
        read.UpgradeCost.Should().BeNull();
        read.UpgradeMaxed.Should().BeFalse();
    }
}

public class ShopEconomyNumberTests
{
    [Fact]
    public async Task UnchangedUpgradePriceReusesVotesWhileBalanceAndChangedPriceAreReread()
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync([new("回合1", (600, 20, 90, 30)), new("休息一下", (900, 20, 100, 30))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 896, 1152, 184))
            .ReturnsAsync([new("升级", (300, 979, 60, 32))]);
        int votes = 0, money = 8, cost = 5;
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int w, int h) =>
            {
                if (x < 500) votes++;
                return Task.FromResult<IReadOnlyList<OcrTextResult>>([new((x < 500 ? cost : money).ToString(), (x, y, w, h))]);
            });
        using var frame = new Bitmap(1920, 1080);
        var reader = new ShopEconomyReader(ocr.Object);
        Assert.Equal(5, (await reader.ReadAsync(ImageBytes.Encode(frame), 1920, 1080)).UpgradeCost);
        money = 2;
        var stable = await reader.ReadAsync(ImageBytes.Encode(frame), 1920, 1080);
        Assert.Equal(2, stable.Money);
        Assert.Equal(5, stable.UpgradeCost);
        Assert.Equal(3, votes);
        frame.SetPixel(330, 820, Color.White);
        cost = 4;
        Assert.Equal(4, (await reader.ReadAsync(ImageBytes.Encode(frame), 1920, 1080)).UpgradeCost);
        Assert.Equal(6, votes);
    }

    [Theory]
    [InlineData("🎆终极模拟", "终极模拟")]
    [InlineData("◆ 险境模拟", "险境模拟")]
    [InlineData("终极模拟", "终极模拟")]
    [InlineData("★规程等级7", "规程等级7")]
    [InlineData("说明终极模拟", null)]
    [InlineData("A终极模拟", null)]
    [InlineData("1终极模拟", null)]
    [InlineData("终极模拟说明", null)]
    public async Task ModeAllowsLeadingIconButRejectsOtherWords(string text, string? expected)
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<OcrTextResult>());
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<OcrTextResult>());
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync([new(text, (150, 20, 200, 40)), new("回合??", (600, 20, 100, 40))]);
        using var frame = new Bitmap(1920, 1080);
        var read = await new ShopEconomyReader(ocr.Object).ReadAsync(ImageBytes.Encode(frame), 1920, 1080);
        read.Mode.Should().Be(expected);
        read.Round.Should().BeNull();
    }

    [Theory]
    [InlineData("⑤", 5)]
    [InlineData("⓪", 0)]
    [InlineData("⑩", 10)]
    [InlineData("１２", 12)]
    [InlineData("5", 5)]
    [InlineData("O", 0)]
    [InlineData("⑤x", null)]
    [InlineData("１２３４", null)]
    [InlineData("", null)]
    public void NumericOcrFormsAreNormalizedWithoutAcceptingExtraText(string text, int? expected)
        => ShopEconomyReader.Number([new(text, (0, 0, 20, 20))]).Should().Be(expected);

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, null)]
    public async Task CircledPriceVotesAreCountedButConflictingPricesAreStillRejected(bool conflict, int? expected)
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 869, 73))
            .ReturnsAsync([new("回合1", (505, 25, 70, 21)), new("险境模拟", (163, 25, 76, 20))]);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 676, 869, 138))
            .ReturnsAsync([new("升级", (413, 729, 48, 28))]);
        var priceIndex = 0;
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int w, int h) =>
            {
                if (y < 100) return Task.FromResult<IReadOnlyList<OcrTextResult>>([]);
                var text = x > 1000 ? "4" : conflict ? new[] { "⑤", "⑥", "5", "6", "?" }[priceIndex++] : "⑤";
                return Task.FromResult<IReadOnlyList<OcrTextResult>>([new(text, (x, y, w, h))]);
            });
        var read = await new ShopEconomyReader(ocr.Object).ReadAsync([], 1449, 815);
        read.UpgradeCost.Should().Be(expected);
        read.Money.Should().Be(4);
        read.Round.Should().Be(1);
    }
}
