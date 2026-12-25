using System.Collections.Immutable;
using System.Diagnostics;
using System.Drawing;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using Moq;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

[Collection("Native OCR")]
public class PassiveScannerTests(ShopReaderFixture fixture, Xunit.Abstractions.ITestOutputHelper output)
    : IClassFixture<ShopReaderFixture>
{
    private static PassiveMatchSnapshot Shelf(byte level, params ShopSlot[] items) => new()
    {
        ViewOwnership = ViewOwnership.Own, MatchGeneration = 1, Mode = "规程等级7", Diy = [],
        Round = FieldGroup<RoundState>.Complete(new(6, 3), 1),
        Roster = FieldGroup<ImmutableArray<Piece>>.Complete([new(38, 0)], 1),
        Economy = FieldGroup<EconomyState>.Complete(new(30, level, 0, 5, [.. items]), 1)
    };

    [Theory]
    [InlineData("shop-terminal-tier1-color.png", GameShopTheme.Terminal, 4)]
    [InlineData("shop-frontier-tier1-color.png", GameShopTheme.Ursus, 4)]
    [InlineData("shop-tier2-color.png", GameShopTheme.Closure, 5)]
    [InlineData("shop-frontier-tier2-frozen-gray.png", GameShopTheme.Ursus, 5)]
    [InlineData("shop-terminal-tier2-duplicates.png", GameShopTheme.Terminal, 5)]
    [InlineData("shop-terminal-tier4-frozen-gray.png", GameShopTheme.Terminal, 6)]
    [InlineData("shop-tier6-glow-b.png", GameShopTheme.Closure, 6)]
    public async Task LayoutMatchesRealCardsAndSkipsUnchangedButton(string file, GameShopTheme theme, int count)
    {
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample(file))))!;
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] image, int x, int y, int w, int h) => fixture.Engine.RecognizeRegionAsync(image, x, y, w, h));
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] image, int x, int y, int w, int h) => fixture.Engine.RecognizeLineAsync(image, x, y, w, h));
        var reader = new ShopReader(ocr.Object, fixture.Names) { Theme = theme };
        var clock = Stopwatch.StartNew();
        var visual = await reader.ReadFreshAsync(pixels, fixture.Names, 0);
        output.WriteLine($"Visual {file} calls={ocr.Invocations.Count} ms={clock.Elapsed.TotalMilliseconds:F1}");
        Assert.Equal(count, visual.Count);
        Assert.True(ocr.Invocations.Count > 1);
        ocr.Invocations.Clear();
        clock.Restart();
        var layout = await reader.LocateAsync(pixels, count);
        Assert.NotNull(layout);
        Assert.Single(ocr.Invocations);
        output.WriteLine($"Locate calls=1 ms={clock.Elapsed.TotalMilliseconds:F1}");
        clock.Restart();
        Assert.Equal(layout, await reader.LocateAsync(pixels, count));
        output.WriteLine($"Cached calls={ocr.Invocations.Count - 1} ms={clock.Elapsed.TotalMilliseconds:F1}");
        Assert.Single(ocr.Invocations);
        for (int i = 0; i < count; i++)
        {
            var slot = layout.Slot(count - 1 - i);
            var region = visual[i].OcrRegion;
            Assert.InRange(region.X + region.Width / 2, slot.Left, slot.Left + slot.Width);
            Assert.InRange(Math.Abs(region.Y - layout.NameTop), 0, .025);
        }
        using var closed = new Bitmap(fixture.Sample(file));
        using (var g = Graphics.FromImage(closed)) g.FillRectangle(Brushes.Black, 200, 830, 1390, 111);
        var sold = BmpPixels.TryRead(ImageBytes.Encode(closed))!;
        Assert.Empty(ShopReader.DetectSlots(sold, sold.Width).Lefts);
        Assert.Same(layout, await reader.LocateAsync(sold, count));
        Assert.Single(ocr.Invocations);
        using (var g = Graphics.FromImage(closed)) g.FillRectangle(Brushes.Black, 1660, 810, 260, 270);
        Assert.Null(await reader.LocateAsync(BmpPixels.TryRead(ImageBytes.Encode(closed))!, count));
        Assert.False(reader.IsShopOpen);
        Assert.Equal(2, ocr.Invocations.Count);
    }

    [Fact]
    public async Task RightAnchorSurvivesSoldEdgesButRequiresRevalidationAfterThemeOrSizeChange()
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new("收起", (510, 165, 55, 30))]);
        var reader = new ShopReader(ocr.Object, []);
        using var frame = new Bitmap(1920, 1080);
        using (var g = Graphics.FromImage(frame))
        {
            g.Clear(Color.Black);
            for (int i = 0; i <= 5; i++) g.FillRectangle(Brushes.White, 1448 - i * 243, 820, 1, 130);
        }
        BmpPixels Pixels() => BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        Assert.Null(await reader.LocateAsync(Pixels(), 5)); // Missing the rightmost border.
        using (var g = Graphics.FromImage(frame)) g.FillRectangle(Brushes.White, 1691, 820, 1, 130);
        var edges = ShopReader.DetectSlots(Pixels(), frame.Width);
        Assert.Equal(6, edges.Lefts.Count);
        Assert.Equal(.121, edges.Lefts[0] / (double)frame.Width, .001);
        var layout = await reader.LocateAsync(Pixels(), 5);
        Assert.NotNull(layout);
        Assert.Equal(.754, layout.Slot(0).Left, .001);
        using (var g = Graphics.FromImage(frame)) g.Clear(Color.Black);
        Assert.Same(layout, await reader.LocateAsync(Pixels(), 6));
        Assert.Equal(.121, reader.Slots[0].Left, .001);
        var shelf = Shelf(6, new(5, 1, 38, false), new(0, 2, 162, false));
        var mapped = DualSourceFusion.Read(shelf, 0, 0).ShopItems(layout)!;
        Assert.Equal(["风絮", "卡达"], mapped.Select(card => card.Name));
        Assert.Equal(reader.Slots[0], Assert.IsType<ShopOffer>(mapped[0]).Slot);
        Assert.Equal(2, ocr.Invocations.Count);
        reader.Theme = GameShopTheme.Closure;
        Assert.Null(await reader.LocateAsync(Pixels(), 6));
        Assert.Equal(3, ocr.Invocations.Count);
        using (var g = Graphics.FromImage(frame))
            for (int i = -1; i <= 5; i++) g.FillRectangle(Brushes.White, 1448 - i * 243, 820, 1, 130);
        Assert.NotNull(await reader.LocateAsync(Pixels(), 6));
        using var resized = new Bitmap(1280, 720);
        Assert.Null(await reader.LocateAsync(BmpPixels.TryRead(ImageBytes.Encode(resized))!, 6));
        Assert.Equal(5, ocr.Invocations.Count);
    }

    [Fact]
    public async Task ScannerPublishesImmediatelyWithoutPurchaseOrLevelOcrAndFallsBackAfterLoss()
    {
        var image = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")));
        var levels = new Mock<IOcrEngine>();
        levels.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        levels.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        int captures = 0, purchases = 0, numeralCrops = 0;
        long tick = 100;
        var reader = new ShopReader(fixture.Engine, fixture.Names);
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(),
            reader, fixture.Engine, new(), fixture.Names)
        {
            AutomaticPurchaseTracking = true, CaptureTick = () => tick,
            PurchaseTargets = () => { purchases++; return new HashSet<string>(); },
            TerminalReader = new(levels.Object, (_, _, _, w, h) => { numeralCrops++; return new int[w * h]; }),
            EconomyReader = new(fixture.Engine)
        };
        var shelf = Shelf(1, new(3, 1, 312, false), new(2, 2, 162, false), new(1, 3, 116, false), new(0, 3, 130, false))
            with { RunRevision = scanner.RunRevision };
        var changes = new List<ShopItem[]>();
        scanner.GameStateUpdated += state => changes.Add([.. state.ShopItems]);
        scanner.ApplyPassiveSnapshot(shelf);
        await scanner.ScanNowAsync();
        Assert.Null(scanner.VisualEconomy);
        var first = Assert.Single(changes);
        Assert.Equal(["卡达", "慕斯", "角峰"], first.Select(c => c.Name));
        Assert.Empty(levels.Invocations);
        Assert.Equal(0, numeralCrops);
        Assert.Equal(5, scanner.CurrentEconomy?.UpgradeCost);
        Assert.Equal(0, purchases);
        scanner.EnqueueShopFrame(new(image, ++tick, 0, scanner.RunRevision, []));
        Assert.Null(scanner.TakeShopFrame(0, scanner.RunRevision));
        Assert.DoesNotContain("分段名称带", reader.DiagnosticText);
        var sold = shelf with { Economy = FieldGroup<EconomyState>.Complete(new(27, 1, 0, 5,
            [new(2, 2, 162, false), new(0, 3, 130, false)]), 2) };
        scanner.ApplyPassiveSnapshot(sold);
        Assert.Equal(["卡达", "角峰"], changes.Last().Select(c => c.Name));
        Assert.Equal(first[2].OcrRegion, changes.Last()[1].OcrRegion);
        scanner.ApplyPassiveSnapshot(sold with { Economy = FieldGroup<EconomyState>.Complete(new(25, 1, 0, 5,
            [new(0, 4, 38, false), new(3, 2, 38, false)]), 3) });
        Assert.Equal(["风絮@0", "风絮@1"], changes.Last().Select(c => c.Id));
        Assert.Equal(1, captures);
        scanner.ApplyPassiveSnapshot(shelf with { Round = FieldGroup<RoundState>.Complete(new(6, 4), 4) });
        Assert.Empty(changes.Last());
        scanner.ApplyPassiveSnapshot(shelf);
        Assert.Empty(changes.Last());
        await scanner.ScanNowAsync();
        Assert.Equal(3, changes.Last().Length);
        scanner.ApplyPassiveSnapshot(shelf with { ViewOwnership = ViewOwnership.Spectating });
        Assert.Empty(changes.Last());
        scanner.ApplyPassiveSnapshot(null);
        await scanner.ScanNowAsync();
        Assert.Equal(["虹彩活血饮料", "卡达", "慕斯", "角峰"], changes.Last().Select(c => c.Name));
        Assert.Contains("分段名称带", reader.DiagnosticText);
        Assert.Equal(1, numeralCrops);
        Assert.NotEmpty(levels.Invocations);
        Assert.Equal(1, purchases);
        scanner.EnqueueShopFrame(new(image, ++tick, 0, scanner.RunRevision, []));
        Assert.NotNull(scanner.TakeShopFrame(0, scanner.RunRevision));
    }

    [Fact]
    public async Task OnlyFreshOwnBattleSleepsAndFirstTickResumesOnFallback()
    {
        int captures = 0;
        var ocr = new Mock<IOcrEngine>();
        using var scanner = new OcrScannerService(() => { captures++; return null; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, new(), []) { EconomyReader = new(ocr.Object) };
        var rest = Shelf(2);
        foreach (byte phase in new byte[] { 4, 6, 100, 101, 104 })
        {
            scanner.ApplyPassiveSnapshot(rest with { Round = FieldGroup<RoundState>.Complete(new(6, phase), 2) });
            await scanner.ScanAsync(true);
            await scanner.ScanNowAsync();
        }
        Assert.Equal(0, captures);
        Assert.Empty(ocr.Invocations);
        var battle = rest with { Round = FieldGroup<RoundState>.Complete(new(6, 4), 3) };
        foreach (var next in new PassiveMatchSnapshot?[] { rest, rest with { Round = FieldGroup<RoundState>.Complete(new(6, 102), 4) },
            battle with { Round = battle.Round.Stale() }, battle with { ViewOwnership = ViewOwnership.Spectating }, null })
        {
            int before = captures;
            scanner.ApplyPassiveSnapshot(battle);
            await scanner.ScanAsync(true);
            Assert.Equal(before, captures);
            scanner.ApplyPassiveSnapshot(next);
            await scanner.ScanAsync(true);
            Assert.Equal(before + 1, captures);
        }
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("spectating")]
    [InlineData("loading")]
    [InlineData("disconnect")]
    public async Task FreshEconomySkipsDueHudAndChangedWalletUntilFallback(string reason)
    {
        using var bitmap = new Bitmap(fixture.Sample("shop-terminal-tier1-color.png"));
        using (var g = Graphics.FromImage(bitmap))
        {
            g.FillRectangle(Brushes.Black, 1700, 750, 220, 120);
            g.FillRectangle(Brushes.Gold, 1760, 805, 100, 40);
        }
        var frame = ImageBytes.Encode(bitmap);
        var hud = new Mock<IOcrEngine>();
        hud.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        hud.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new("10", default)]);
        var economy = new ShopEconomyReader(hud.Object);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(fixture.Engine, fixture.Names), fixture.Engine, new(), fixture.Names) { EconomyReader = economy };
        var active = Shelf(1, new ShopSlot(0, 1, 38, false));
        scanner.ApplyPassiveSnapshot(active);
        await scanner.ScanNowAsync();
        Assert.Empty(hud.Invocations);
        Assert.Equal(5, scanner.CurrentEconomy!.UpgradeCost);
        Assert.Equal(10, await economy.ReadWalletAsync(frame, 1920, 1080, 6, active.Mode, false));
        using (var g = Graphics.FromImage(bitmap)) g.FillRectangle(Brushes.Black, 1820, 815, 18, 13);
        frame = ImageBytes.Encode(bitmap);
        Assert.True(economy.WalletPixelsChanged(BmpPixels.TryRead(frame)!));
        hud.Invocations.Clear();
        await scanner.ScanAsync(periodic: true);
        Assert.Empty(hud.Invocations);
        scanner.ApplyPassiveSnapshot(active with { Economy = FieldGroup<EconomyState>.Complete(active.Economy.Value! with { Level = 6 }, 2) });
        await scanner.ScanNowAsync();
        Assert.True(scanner.CurrentEconomy!.UpgradeMaxed);
        Assert.Null(scanner.CurrentEconomy.UpgradeCost);
        Assert.Empty(hud.Invocations);
        scanner.ApplyPassiveSnapshot(reason switch
        {
            "stale" => active with { Economy = active.Economy.Stale() },
            "spectating" => active with { ViewOwnership = ViewOwnership.Spectating },
            "loading" => active with { Round = FieldGroup<RoundState>.Complete(new(6, 1), 3),
                Economy = FieldGroup<EconomyState>.Complete(active.Economy.Value! with { UpgradeCost = 0 }, 3) },
            _ => null
        });
        await scanner.ScanAsync(periodic: true);
        Assert.NotEmpty(hud.Invocations);
    }

    [Fact]
    public async Task UpgradeChangesPublishImmediatelyAndUnchangedFrameResumesHudOnLoss()
    {
        var frame = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")));
        var hud = new Mock<IOcrEngine>();
        hud.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        hud.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(fixture.Engine, fixture.Names), fixture.Engine, new(), fixture.Names) { EconomyReader = new(hud.Object) };
        var active = Shelf(1, new ShopSlot(0, 1, 38, false));
        var costs = new List<int?>();
        scanner.EconomyChanged += value => costs.Add(value?.UpgradeCost);
        scanner.ApplyPassiveSnapshot(active);
        await scanner.ScanAsync(periodic: true);
        scanner.ApplyPassiveSnapshot(active with { Economy = FieldGroup<EconomyState>.Complete(active.Economy.Value! with { UpgradeCost = 4 }, 2) });
        Assert.Equal([5, 4], costs);
        Assert.Empty(hud.Invocations);
        scanner.PublishEconomyReading(new(6, 30, 8, false, active.Mode, true), null, scanner.RunRevision, 0, fullHud: true);
        scanner.ApplyPassiveSnapshot(null);
        await scanner.ScanAsync(periodic: true);
        Assert.NotEmpty(hud.Invocations);
    }

    [Fact]
    public async Task ConfirmedOpeningBypassesVisualCustomAndRegulationReadsUntilDisconnect()
    {
        using var frame = new Bitmap(1280, 720);
        frame.SetPixel(1010, 631, Color.White);
        frame.SetPixel(1168, 631, Color.White);
        var image = ImageBytes.Encode(frame);
        var ocr = new Mock<IOcrEngine>();
        int customReads = 0, levelReads = 0;
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] _, int x, int y, int w, int h) =>
            {
                if ((x, y, w, h) == (545, 17, 290, 53)) customReads++;
                if ((x, y, w, h) == (89, 0, 320, 86))
                {
                    levelReads++;
                    return new[] { new OcrTextResult("规程等级9", (100, 10, 120, 30)) };
                }
                return Array.Empty<OcrTextResult>();
            });
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, new(), []) { CustomRosterReader = new(ocr.Object, []) };
        scanner.ApplyPassiveSnapshot(Shelf(1));
        await scanner.ScanNowAsync();
        Assert.Equal((0, 0), (customReads, levelReads));
        Assert.Equal(7, scanner.RegulationLevel);
        scanner.ApplyPassiveSnapshot(null);
        await scanner.ScanNowAsync();
        Assert.Equal((1, 1), (customReads, levelReads));
        Assert.Equal(9, scanner.RegulationLevel);
        scanner.ApplyPassiveSnapshot(Shelf(1) with { Mode = "标准模拟" });
        Assert.Null(scanner.RegulationLevel);
    }

    [Fact]
    public async Task BonusSixthCardUsesRightAnchorAndInvalidSlotFallsBack()
    {
        var frame = File.ReadAllBytes(fixture.Sample("shop-terminal-tier4-frozen-gray.png"));
        var reader = new ShopReader(fixture.Engine, fixture.Names);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), reader, fixture.Engine, new(), fixture.Names);
        scanner.ApplyPassiveSnapshot(Shelf(4, new(5, 1, 312, false), new(4, 2, 162, false), new(0, 1, 38, false)));
        List<ShopItem> items = [];
        scanner.GameStateUpdated += state => items = state.ShopItems;
        await scanner.ScanNowAsync();
        Assert.Equal(["卡达", "风絮"], items.Select(i => i.Name));
        Assert.Equal(6, reader.Slots.Count);
        Assert.Equal(reader.Slots[^1], Assert.IsType<ShopOffer>(items[1]).Slot);
        Assert.DoesNotContain("分段名称带", reader.DiagnosticText);
        scanner.ApplyPassiveSnapshot(Shelf(4, new ShopSlot(6, 1, 38, false)));
        await scanner.ScanNowAsync();
        Assert.Equal(6, items.Count);
        Assert.Equal("随身身份牌", items[0].Name);
        Assert.Contains("分段名称带", reader.DiagnosticText);
    }

    [Fact]
    public async Task OpeningSuppressesLensAndRosterSkipsAutomaticReadButRetainsProjection()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var image = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-ui100-2000x1125.png")));
        var lens = File.ReadAllBytes(fixture.Sample("ursus-round9-information-hud.png"));
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Pc }, 0, _ => [], findPcWindow: () => 0);
        int captures = 0, recaptures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return null; }, new GarrisonOcrStrategy(),
            new ShopReader(fixture.Engine, []), fixture.Engine, new(), [], getConnection: () => connection)
        {
            CaptureScanFrame = () => (image, false), CaptureRosterWindow = _ => { recaptures++; return image; },
            BoardRecognizer = new(maps), EconomyReader = new(fixture.Engine), LiveReader = new(data, maps), AutomaticLiveField = true,
            StartupInformationEnabled = true, RecordStartupInformationAsync = () => Task.FromResult(true)
        };
        var active = Shelf(2) with { CaptureRevision = connection.CaptureRevision, Economy = default };
        scanner.ApplyPassiveSnapshot(active);
        async Task TryLens() => Assert.False(await scanner.TryStartupInformationAsync(lens, connection, scanner.RunRevision, connection.CaptureRevision));
        await TryLens();
        Assert.Equal(0, captures);
        var (width, height) = ImageBytes.GetDimensions(image);
        var hud = await scanner.EconomyReader.ReadPreparationAsync(image, width, height);
        scanner.PublishEconomyReading(hud, connection, scanner.RunRevision, connection.CaptureRevision, true, confirmRound: true);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        Assert.Equal(0, recaptures);
        Assert.Equal("desert_crates", scanner.CurrentBoard?.Map.Id);
        Assert.Equal("desert_crates", scanner.LiveRoster.Map);
        Assert.True(scanner.HasPassiveRoster);
        scanner.ApplyPassiveSnapshot(null);
        await TryLens();
        Assert.Equal(1, captures);
        scanner.CancelStartupInformation();
        await scanner.ScanNowAsync();
        Assert.Equal(1, recaptures);
        Assert.False(scanner.HasPassiveRoster);
        Assert.False(scanner.LiveRoster.Observations.Last().Passive);
    }
}
