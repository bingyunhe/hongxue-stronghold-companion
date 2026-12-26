using System.Drawing;
using System.Drawing.Imaging;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

public class ShopPurchaseDetectorTests
{
    private static ShopItem Card(string name, double x) => new() { Name = name, Id = name + "@0", OcrRegion = (x, .94, .06, .025) };
    private static ShopEconomy Funds(int money, int round = 1) => new(round, money, 5, false, "规程等级7", true);

    [Theory]
    [InlineData(289, true)]  // sold equipment
    [InlineData(451, false)] // 波登可
    [InlineData(614, false)] // 折光
    [InlineData(775, true)]  // sold operator
    [InlineData(938, false)] // 地灵
    public void UrsusShelfNeedsEmptyPixelsAtBothTheLayoutAndNameAnchors(int slotLeft, bool empty)
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-ursus-two-sold-1280x720.png"));
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        // ShopReader also checks a slot for which the current OCR supplied no name.
        var slot = new ShopItem { OcrRegion = ((slotLeft + 162 * .14) / frame.Width, 0, 0, 0) };
        Assert.Equal(empty, ShopPurchaseDetector.IsEmpty(pixels, slot));
        Assert.Equal(empty, ShopPurchaseDetector.IsEmpty(frame, Card("", (slotLeft + 39d) / frame.Width)));
    }

    [Fact]
    public void DimmingTheUrsusShopDoesNotTurnRemainingMerchandiseIntoEmptySlots()
    {
        using var source = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-ursus-two-sold-1280x720.png"));
        using var dimmed = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var attributes = new ImageAttributes())
        using (var graphics = Graphics.FromImage(dimmed))
        {
            attributes.SetColorMatrix(new ColorMatrix { Matrix00 = .35f, Matrix11 = .35f, Matrix22 = .35f });
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(dimmed))!;
        foreach (int x in new[] { 328, 490, 652, 814, 976 })
            Assert.Equal(x is 328 or 814, ShopPurchaseDetector.IsEmpty(pixels, Card("", x / (double)source.Width)));
    }

    [Fact]
    public void OriginalFrozenShopStillRevealsItsTwoDarkEmptySlots()
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-tier6-frozen.png"));
        foreach (int x in new[] { 400, 620 })
            Assert.True(ShopPurchaseDetector.IsEmpty(frame, Card("", x / (double)frame.Width)));
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(2, false)]
    [InlineData(0, false)]
    public void FirstRefreshPurchaseNeedsMatchingPriceAndTwoEmptyFrames(int readPrice, bool confirmed)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] refresh = [Card("承曦格雷伊", .33), Card("波登可", .46), Card("伺夜", .59)];
        var targets = refresh.Select(c => c.Name).ToHashSet();
        Observe(detector, Frame(), [Card("灰喉", .33)], true, Funds(9, 6), targets);
        var offer = Frame();
        Observe(detector, offer, refresh, true, Funds(8, 6), targets);
        var remaining = refresh[1..];
        var probe = detector.PriceToVerify(remaining, Funds(5, 6));
        Assert.NotNull(probe);
        Assert.Same(offer, probe.Value.Frame);
        Assert.Equal("承曦格雷伊", probe.Value.Card.Name);
        probe.Value.Card.Price = readPrice;
        Observe(detector, Frame(false), remaining, true, Funds(5, 6), targets).Should().BeEmpty();
        Assert.Equal(confirmed, detector.NeedsConfirmation);
        var first = Observe(detector, Frame(false), remaining, true, Funds(5, 6), targets);
        if (confirmed) first.Should().Equal("承曦格雷伊"); else first.Should().BeEmpty();
        Observe(detector, Frame(false, false), remaining[1..], true, Funds(2, 6), targets).Should().BeEmpty();
        Observe(detector, Frame(false, false), remaining[1..], true, Funds(2, 6), targets).Should().Equal("波登可");
    }

    [Fact]
    public void SameNamedCardsAreDistinctAcrossSlotsAndRefreshes()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("黑键", .33), Card("黑键", .46), Card("山", .59)];
        var targets = new HashSet<string> { "黑键" };
        var sync = new DeployOwnership(new());
        var game = Guid.NewGuid();
        Guid? firstBatch = null;
        foreach (int money in new[] { 14, 7 })
        {
            Observe(detector, Frame(), cards, true, Funds(money, 9), targets);
            Observe(detector, Frame(), cards, true, Funds(money, 9), targets);
            Observe(detector, Frame(false, false), cards[2..], true, Funds(money - 6, 9), targets);
            Assert.Equal(["黑键", "黑键"], Observe(detector, Frame(false, false), cards[2..], true, Funds(money - 6, 9), targets));
            var batch = Assert.Single(detector.Confirmed.Select(c => c.Batch).Distinct());
            Assert.NotEqual(firstBatch, batch);
            firstBatch = batch;
            Assert.Equal(2, detector.Confirmed.Select(c => c.Slot).Distinct().Count());
            foreach (var card in detector.Confirmed)
            {
                Assert.True(sync.Purchase("黑键", card.OfferedAt, 9, game, card));
                Assert.False(sync.Purchase("黑键", card.OfferedAt, 9, game, card));
            }
        }
    }

    [Theory]
    [InlineData(7, 3, true)]
    [InlineData(null, 3, false)]
    [InlineData(8, 3, false)]
    [InlineData(7, 0, false)]
    public void RoundNineRefreshRequiresMeasuredFundsOnAnIntactOffer(int? measured, int price, bool expected)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("卡涅利安", .33), Card("山", .46), Card("玛恩纳", .59)];
        var targets = new HashSet<string> { "卡涅利安" };
        Observe(detector, Frame(), [Card("白铁", .33)], true, Funds(8, 9), targets);
        var original = Frame();
        Observe(detector, original, cards, true, Funds(8, 9) with { Money = null }, targets);
        if (measured.HasValue)
            Observe(detector, Frame(), cards, true, Funds(measured.Value, 9), targets);
        var probe = detector.PriceToVerify(cards[1..], Funds(4, 9));
        if (probe is { } offer)
        {
            Assert.Same(original, offer.Frame);
            offer.Card.Price = price;
        }
        Assert.Empty(Observe(detector, Frame(false), cards[1..], true, Funds(4, 9), targets));
        Assert.Equal(expected ? ["卡涅利安"] : Array.Empty<string>(),
            Observe(detector, Frame(false), cards[1..], true, Funds(4, 9), targets));
    }

    [Fact]
    public void IncompleteShelfWithWrongPitchCannotReplaceOrConfirmTheNamedOffers()
    {
        var detector = new ShopPurchaseDetector();
        var cards = new[] { "紧急调度券", "宴", "卡涅利安", "灰喉", "泡泡" }.Select((string name, int i) =>
            (ShopItem)new ShopOffer { Name = name, Slot = (.23 + i * .126, .126),
                OcrRegion = (.253 + i * .126, .94, .05, .025) }).ToArray();
        var targets = new HashSet<string> { "泡泡" };
        Observe(detector, Frame(), cards, true, Funds(10, 7), targets);
        Observe(detector, Frame(), cards, true, Funds(10, 7), targets);
        var partial = cards[1..4].Select(c => new ShopOffer
            { Name = c.Name, Slot = (c.OcrRegion.X - .023, .18), OcrRegion = c.OcrRegion }).ToArray();
        Assert.Empty(Observe(detector, Frame(), partial, true, Funds(10, 7), targets));
        Assert.False(detector.NeedsConfirmation);
        Assert.Empty(Observe(detector, Frame(), cards[..4], true, Funds(10, 7), targets));
        Assert.Empty(Observe(detector, Frame(), cards[..4], true, Funds(7, 7), targets));
        Assert.Equal(["泡泡"], Observe(detector, Frame(), cards[..4], true, Funds(7, 7), targets));
    }

    [Fact]
    public void RefreshDebitWithAnObscuredSlotWaitsForTwoRevealedFrames()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("卡涅利安", .33), Card("山", .46), Card("玛恩纳", .59)];
        var targets = new HashSet<string> { "卡涅利安" };
        Observe(detector, Frame(), [Card("白铁", .33)], true, Funds(8, 9), targets);
        Observe(detector, Frame(), cards, true, Funds(7, 9), targets);
        cards[0].Price = 3;
        Assert.Empty(Observe(detector, Frame(), cards[1..], true, Funds(4, 9), targets));
        Assert.False(detector.NeedsConfirmation);
        Assert.Empty(Observe(detector, Frame(false), cards[1..], true, Funds(4, 9), targets));
        Assert.Equal(["卡涅利安"], Observe(detector, Frame(false), cards[1..], true, Funds(4, 9), targets));
    }

    [Fact]
    public void ReplayedOrPrematureEvidenceDoesNotConfirmOrReplaceTheCandidate()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { cards[0].Name };
        var before = Frame();
        var paid = Frame(false);
        var independent = DistinctFrame(paid, 11);
        detector.Observe(before, cards, true, Funds(5), targets, 0);
        detector.Observe(before, cards, true, Funds(5), targets, 200);
        detector.Observe(paid, cards[1..], true, Funds(3), targets, 400).Should().BeEmpty();
        detector.Observe(independent, cards[1..], true, Funds(3), targets, 519).Should().BeEmpty();
        detector.Observe(paid.ToArray(), cards[1..], true, Funds(3), targets, 600).Should().BeEmpty();
        detector.Observe(independent, cards[1..], true, Funds(3), targets, 700).Should().Equal("角峰");
    }

    [Fact]
    public void EarlyDebitAndFundsBudgetUseElapsedEvidenceTime()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { cards[0].Name };
        var before = Frame();
        var paid = Frame(false);
        detector.Observe(before, cards, true, Funds(5), targets, 0);
        detector.Observe(before, cards, true, Funds(5), targets, 200);
        for (int tick = 300; tick <= 900; tick += 20)
            detector.Observe(before, cards, true, Funds(3), targets, tick).Should().BeEmpty();
        detector.Observe(paid, cards[1..], true, Funds(3), targets, 950).Should().BeEmpty();
        for (int tick = 960; tick < 1070; tick += 10)
            detector.NeedsFundsRead(cards[1..], true, tick).Should().BeFalse();
        detector.NeedsFundsRead(cards[1..], true, 1070).Should().BeTrue();
        detector.NeedsFundsRead(cards[1..], true, 2951).Should().BeFalse();
        detector.Observe(DistinctFrame(paid, 12), cards[1..], true, Funds(3), targets, 1070).Should().Equal("角峰");
    }

    [Fact]
    public void SlowDebitGetsOnlyItsOwnIndependentRecheckAfterThePollingBudget()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        var targets = new HashSet<string> { "角峰" };
        detector.Observe(Frame(), cards, true, Funds(12), targets, 0);
        detector.Observe(Frame(), cards, true, Funds(12), targets, 300);
        detector.Observe(Frame(), cards[1..], true, Funds(12), targets, 500);
        Assert.False(detector.NeedsFundsRead(cards[1..], true, 3600));
        var paid = Frame(false);
        Assert.Empty(detector.Observe(paid, cards[1..], true, Funds(9), targets, 3600));
        Assert.False(detector.NeedsFastScan(3750));
        Assert.False(detector.CanRecheckFunds(3600, 3719));
        Assert.False(detector.CanRecheckFunds(3600, 5601));
        Assert.True(detector.CanRecheckFunds(3600, 3800));
        Assert.Empty(detector.Observe(paid.ToArray(), cards[1..], true, Funds(9), targets, 3800));
        Assert.False(detector.CanRecheckFunds(3800, 4000));
        Assert.Equal(["角峰"], detector.Observe(DistinctFrame(paid, 2), cards[1..], true, Funds(9), targets, 4000));
        Assert.False(detector.CanRecheckFunds(3600, 4200));
    }

    [Fact]
    public void AFlatCoverCannotStandInForTheRevealedShelf()
    {
        var card = new ShopOffer { Slot = (.3, .115), Theme = GameShopTheme.Terminal };
        using var bitmap = new Bitmap(960, 540);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Black);
        Assert.False(ShopPurchaseDetector.IsEmpty(bitmap, card));
        graphics.FillRectangle(Brushes.LightGoldenrodYellow, 310, 450, 80, 80);
        Assert.False(ShopPurchaseDetector.HasPurchaseButton(BmpPixels.TryRead(ImageBytes.Encode(bitmap))!, card));
        graphics.FillRectangle(Brushes.Black, 335, 485, 12, 20);
        Assert.True(ShopPurchaseDetector.HasPurchaseButton(BmpPixels.TryRead(ImageBytes.Encode(bitmap))!, card));
    }

    private long _tick;

    private IReadOnlyList<string> Observe(ShopPurchaseDetector detector, byte[] frame, IReadOnlyList<ShopItem> cards,
        bool open, ShopEconomy? economy, IReadOnlySet<string> targets, bool freshFunds = true, DateTimeOffset? capturedAt = null)
    {
        _tick += 200;
        if (!detector.NeedsConfirmation) return detector.Observe(frame, cards, open, economy, targets, _tick, freshFunds, capturedAt);
        return detector.Observe(DistinctFrame(frame, (int)(_tick / 200) % 256), cards, open, economy, targets, _tick, freshFunds, capturedAt);
    }

    private static byte[] DistinctFrame(byte[] frame, int stamp)
    {
        using var stream = new MemoryStream(frame);
        using var image = new Bitmap(stream);
        image.SetPixel(0, 0, Color.FromArgb(stamp, 0, 0));
        return ImageBytes.ToBmp(ImageBytes.Encode(image));
    }

    private static byte[] Frame(bool first = true, bool second = true)
    {
        using var bitmap = new Bitmap(960, 540);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(15, 25, 40));
        if (first) g.FillRectangle(Brushes.LightGray, 300, 420, 90, 120);
        if (second) g.FillRectangle(Brushes.LightGray, 420, 420, 90, 120);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstCardSelectionRequiresItsPurchaseButtonToCompleteTheBaseline(bool buttonVisible)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("地灵", .33), Card("深靛", .46)];
        using var image = new Bitmap(960, 540);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.DarkGray);
            if (buttonVisible) g.FillRectangle(Brushes.Cyan, 315, 462, 32, 58);
        }
        var selected = ImageBytes.Encode(image);
        var targets = new HashSet<string> { "地灵" };
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, selected, [cards[1]], true, Funds(4), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets).Should().BeEmpty();
        var bought = Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets);
        if (buttonVisible) bought.Should().Equal("地灵");
        else bought.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoIdenticalPurchasesRetainTheirSlotsAcrossABriefFold(bool fold)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("地灵", .33), Card("地灵", .46), Card("野鬃", .65)];
        var targets = cards.Select(c => c.Name).ToHashSet();
        Observe(detector, Frame(), cards, true, Funds(5), targets);
        Observe(detector, Frame(), cards, true, Funds(5), targets);
        var paid = Frame(false, false);
        Observe(detector, paid, [cards[2]], true, Funds(1), targets).Should().BeEmpty();
        if (fold) Observe(detector, paid, [], false, Funds(1), targets).Should().BeEmpty();
        Observe(detector, paid, [cards[2]], true, Funds(1), targets).Should().Equal("地灵", "地灵");
        Observe(detector, paid, [cards[2]], true, Funds(1), targets).Should().BeEmpty();
    }

    [Theory]
    [InlineData("purchase", 3499)]
    [InlineData("purchase", 3500)]
    [InlineData("expired", 3501)]
    [InlineData("refresh", 0)]
    [InlineData("round-change", 0)]
    [InlineData("name-missed", 0)]
    [InlineData("unchanged-funds", 0)]
    [InlineData("multiple-missing", 0)]
    public void RoundEightWeiPurchaseAcrossHiddenShopRequiresMatchingSlots(string scenario, int hiddenMs)
    {
        long now = 1000;
        var detector = new ShopPurchaseDetector { Clock = () => now };
        ShopItem[] offers = [Card("突袭手雷", .124), Card("风絮", .252), Card("维伊", .377),
            Card("仇白", .504), Card("赫拉格", .633), Card("维伊", .757)];
        var targets = new HashSet<string> { "维伊" };
        var before = Frame();
        var funds = Funds(2, 8);
        var offeredAt = DateTimeOffset.UtcNow.AddSeconds(-5);
        Observe(detector, before, offers, true, funds, targets, capturedAt: offeredAt);
        Observe(detector, before, offers, true, funds, targets, capturedAt: offeredAt);
        Observe(detector, before, [], false, funds, targets, freshFunds:false).Should().BeEmpty();
        var remaining = offers.Where((_, i) => i != 2 && (scenario != "multiple-missing" || i != 5)).ToArray();
        if (scenario == "refresh") remaining[1] = Card("卡达", .252);
        now += hiddenMs;
        detector.NeedsFundsRead(remaining,true, _tick + 200).Should().BeTrue();
        detector.CanReuseHudLayout(remaining,960,540).Should().BeFalse();
        var after = scenario == "name-missed" ? before : Frame(false);
        var paid = Funds(scenario == "unchanged-funds" ? 2 : 0, scenario == "round-change" ? 9 : 8);
        Observe(detector, after,remaining,true,paid,targets).Should().BeEmpty();
        var result = Observe(detector, after,remaining,true,paid,targets);
        if (scenario == "purchase")
        {
            result.Should().Equal("维伊");
            detector.ConfirmedOfferAt.Should().Be(offeredAt);
        }
        else result.Should().BeEmpty();
        Observe(detector, after,remaining,true,paid,targets).Should().BeEmpty();
    }

    [Theory]
    [InlineData(3499, true)]
    [InlineData(3500, true)]
    [InlineData(3501, false)]
    public void RepeatedHiddenFramesKeepStableOffersOnlyWithinTheFoldWindow(int hiddenMs, bool stable)
    {
        long now = 1000;
        var detector = new ShopPurchaseDetector { Clock = () => now };
        ShopItem[] cards = [Card("砾", .33), Card("霜叶", .46)];
        var targets = cards.Select(c => c.Name).ToHashSet();
        var frame = Frame();
        Observe(detector, frame, cards, true, Funds(10), targets);
        Observe(detector, frame, cards, true, Funds(10), targets);
        Observe(detector, frame, [], false, Funds(10), targets).Should().BeEmpty();
        Assert.True(detector.HasStableOffer);
        now += hiddenMs;
        Observe(detector, frame, [], false, Funds(10), targets).Should().BeEmpty();
        Assert.Equal(stable, detector.HasStableOffer);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("refresh")]
    [InlineData("round")]
    [InlineData("all-empty")]
    public void PendingGravelPurchaseRequiresTheSameRemainingOffersAfterTheShopReopens(string scene)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] offers = [Card("砾", .33), Card("霜叶", .46)];
        var targets = offers.Select(c => c.Name).ToHashSet();
        Observe(detector, Frame(), offers, true, Funds(10, 5), targets);
        Observe(detector, Frame(), offers, true, Funds(10, 5), targets);
        var paid = Frame(false);
        Observe(detector, paid, [offers[1]], true, Funds(7, 5), targets).Should().BeEmpty();
        Observe(detector, paid, [], false, Funds(7, 5), targets).Should().BeEmpty();
        ShopItem[] remaining = scene switch { "all-empty" => [], "refresh" => [Card("锡人", .46)], _ => [offers[1]] };
        var result = Observe(detector, paid, remaining, true, Funds(7, scene == "round" ? 6 : 5), targets);
        if (scene == "same") result.Should().Equal("砾");
        else result.Should().BeEmpty();
    }

    [Fact]
    public void BlankPaidRefreshAfterAnEnemyPanelCannotConfirmTheOldOffers()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("地灵", .33), Card("深靛", .46)];
        var targets = cards.Select(c => c.Name).ToHashSet();
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        detector.PauseForEnemyPanel();
        Observe(detector, Frame(false, false), [], true, Funds(3), targets).Should().BeEmpty();
        Observe(detector, Frame(false, false), [], true, Funds(3), targets).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void EmptySlotDecorationIsNotTreatedAsACardBorder(int nameJitter)
    {
        using var stream = new MemoryStream(Frame(false));
        using var bitmap = new Bitmap(stream);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(Color.FromArgb(40, 70, 120)))
            graphics.FillRectangle(brush, 320, 485, 16, 6);
        ShopPurchaseDetector.IsEmpty(bitmap, Card("随身身份牌", (316 + nameJitter) / 960.0)).Should().BeTrue();
    }

    [Fact]
    public void DarkCardWithAFullWidthBottomBorderIsNotAnEmptySlot()
    {
        using var stream = new MemoryStream(Frame(false));
        using var bitmap = new Bitmap(stream);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(Color.FromArgb(40, 70, 120)))
            graphics.FillRectangle(brush, 300, 532, 90, 3);
        ShopPurchaseDetector.IsEmpty(bitmap, Card("冻结装备", .33)).Should().BeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void PurchaseNeedsStableCardsTwoEmptyFramesAndFundsDecrease(int price)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { "角峰" };
        Observe(detector, Frame(), cards, true, Funds(20), targets).Should().BeEmpty();
        detector.NeedsFundsRead(cards, true, _tick + 200).Should().BeTrue("the baseline needs a second independent balance read");
        Observe(detector, Frame(), cards, true, Funds(20), targets).Should().BeEmpty();
        detector.NeedsFundsRead(cards, true, _tick + 200).Should().BeFalse("a confirmed baseline can be reused while cards stay unchanged");
        detector.NeedsFundsRead([cards[1]], true, _tick + 200).Should().BeTrue();
        Observe(detector, Frame(false), [cards[1]], true, Funds(20 - price), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(20 - price), targets).Should().Equal("角峰");
        Observe(detector, Frame(false), [cards[1]], true, Funds(20 - price), targets).Should().BeEmpty();
    }

    [Theory]
    [InlineData("ocr")]
    [InlineData("closed")]
    [InlineData("round")]
    [InlineData("refresh")]
    [InlineData("money")]
    [InlineData("reset")]
    public void OtherTransitionsCannotMarkAnOperatorAcquired(string transition)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { "角峰" };
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        if (transition == "reset") detector.Reset("test-reset");
        var image = Frame(transition == "ocr");
        var next = transition == "refresh" ? new[] { Card("拜松", .33), cards[1] } : [cards[1]];
        var funds = transition == "round" ? Funds(19, 2) : Funds(transition == "money" ? 20 : 19);
        Observe(detector, image, next, transition != "closed", funds, targets).Should().BeEmpty();
        Observe(detector, image, next, transition != "closed", funds, targets).Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(6, 0)]
    [InlineData(6, 1)]
    public void FundsCanDecreaseBeforeThePurchasedCardDisappears(int price, int unchangedScans)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { "角峰" };
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        Observe(detector, Frame(), cards, true, Funds(20 - price), targets).Should().BeEmpty();
        for (var i = 0; i < unchangedScans; i++)
            Observe(detector, Frame(), cards, true, Funds(20 - price), targets).Should().BeEmpty();
        detector.NeedsFundsRead(cards, true, _tick + 200).Should().BeFalse();
        Observe(detector, Frame(false), [cards[1]], true, Funds(20 - price), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(20 - price), targets).Should().Equal("角峰");
        Observe(detector, Frame(false), [cards[1]], true, Funds(20 - price), targets).Should().BeEmpty();
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("refresh")]
    [InlineData("closed")]
    [InlineData("round")]
    [InlineData("reset")]
    public void EarlierFundsDecreaseCannotSurviveUnrelatedChanges(string change)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { "角峰" };
        Observe(detector, Frame(), cards, true, Funds(5), targets);
        Observe(detector, Frame(), cards, true, Funds(5), targets);
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        if (change == "expired") _tick += 1001;
        if (change == "reset") detector.Reset("test-reset");
        if (change == "closed") Observe(detector, Frame(), cards, false, Funds(4), targets);
        if (change == "round") Observe(detector, Frame(), cards, true, Funds(4, 2), targets);
        if (change == "refresh") Observe(detector, Frame(), [Card("新卡", .33), cards[1]], true, Funds(4), targets);
        for (var i = 0; i < (change == "expired" ? 2 : 1); i++)
            Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, Frame(false), [cards[1]], true, Funds(4), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(4), targets).Should().BeEmpty();
    }

    [Fact]
    public void UntrackedPurchaseConsumesTheEarlierFundsDecrease()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("未追踪装备", .33), Card("角峰", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { "角峰" };
        Observe(detector, Frame(), cards, true, Funds(5), targets);
        Observe(detector, Frame(), cards, true, Funds(5), targets);
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, Frame(false), [cards[1]], true, Funds(4), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(4), targets);
        Observe(detector, Frame(false, false), [], true, Funds(4), targets).Should().BeEmpty();
        Observe(detector, Frame(false, false), [], true, Funds(4), targets).Should().BeEmpty();
    }

    [Fact]
    public void SameNamedCardsUsePositionsAndOnlyTrackedEquipmentIsEligible()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("源石溶剂", .33), Card("源石溶剂", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { "源石溶剂" };
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        Observe(detector, Frame(false), [cards[1]], true, Funds(19), targets);
        Observe(detector, Frame(false), [cards[1]], true, Funds(19), targets).Should().Equal("源石溶剂");
        Observe(detector, Frame(false, false), [], true, Funds(18), new HashSet<string>());
        Observe(detector, Frame(false, false), [], true, Funds(18), new HashSet<string>()).Should().BeEmpty();
    }

    [Fact]
    public void BalanceMisreadDoesNotReplaceTheConfirmedBaselineOrCountAsFreshEvidence()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        var targets = new HashSet<string> { cards[0].Name };
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, Frame(), cards, true, Funds(20), targets);
        Observe(detector, Frame(), cards, true, Funds(20), targets, freshFunds: false);
        Observe(detector, Frame(false), [cards[1]], true, Funds(4), targets).Should().BeEmpty();
        detector.NeedsFundsRead([cards[1]], true, _tick + 200).Should().BeTrue();
        Observe(detector, Frame(false), [cards[1]], true, Funds(20), targets).Should().BeEmpty();
        detector.NeedsFundsRead([cards[1]], true, _tick + 200).Should().BeTrue();
        Observe(detector, Frame(false), [cards[1]], true, Funds(2), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(2), targets, freshFunds: false).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(2), targets).Should().Equal("角峰");
    }

    [Theory]
    [InlineData(16)]
    [InlineData(null)]
    public void EquipmentPurchaseSurvivesUnreliableFundsUntilTwoValidEmptyFrames(int? badMoney)
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("虹彩活血饮料", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { cards[0].Name };
        Observe(detector, Frame(), cards, true, Funds(2), targets);
        Observe(detector, Frame(), cards, true, Funds(2), targets);
        Observe(detector, Frame(false), [cards[1]], true, Funds(2) with { Money = badMoney }, targets).Should().BeEmpty();
        detector.NeedsFundsRead([cards[1]], true, _tick + 200).Should().BeTrue("a pending purchase gets a short burst of balance-only reads");
        Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets).Should().Equal("虹彩活血饮料");
        Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets).Should().BeEmpty();
    }

    [Fact]
    public void PersistentUnreadableFundsReturnToPeriodicReadsAfterFourAttempts()
    {
        var detector = new ShopPurchaseDetector();
        ShopItem[] cards = [Card("角峰", .33), Card("霜叶", .46)];
        var targets = new HashSet<string> { cards[0].Name };
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        Observe(detector, Frame(), cards, true, Funds(4), targets);
        for (int i = 0; i < 4; i++)
        {
            detector.NeedsFundsRead([cards[1]], true, _tick + 200).Should().BeTrue();
            Observe(detector, Frame(false), [cards[1]], true, Funds(20), targets).Should().BeEmpty();
        }
        detector.NeedsFundsRead([cards[1]], true, _tick + 200).Should().BeFalse();
        Observe(detector, Frame(false), [cards[1]], true, Funds(2), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(2), targets).Should().Equal("角峰");
    }

    [Fact]
    public void WaitingForFundsStillRejectsARefreshAndDoesNotForgetThePurchaseDuringAnAnimation()
    {
        ShopItem[] cards = [Card("虹彩活血饮料", .33), Card("霜叶", .46)];
        IReadOnlySet<string> targets = new HashSet<string> { cards[0].Name };
        var detector = new ShopPurchaseDetector();
        Observe(detector, Frame(), cards, true, Funds(2), targets);
        Observe(detector, Frame(), cards, true, Funds(2), targets);
        Observe(detector, Frame(), [cards[1]], true, Funds(1), targets).Should().BeEmpty("the card animation still covers the empty slot");
        Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets).Should().BeEmpty();
        Observe(detector, Frame(false), [cards[1]], true, Funds(1), targets).Should().Equal("虹彩活血饮料");
        detector.Reset("test-reset");
        Observe(detector, Frame(), cards, true, Funds(2), targets);
        Observe(detector, Frame(), cards, true, Funds(2), targets);
        Observe(detector, Frame(false), [cards[1]], true, Funds(16), targets);
        ShopItem[] refreshed = [Card("新卡", .33), cards[1]];
        Observe(detector, Frame(), refreshed, true, Funds(1), targets).Should().BeEmpty();
        Observe(detector, Frame(), refreshed, true, Funds(1), targets).Should().BeEmpty();
    }
}
