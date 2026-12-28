using System.Collections.Immutable;
using System.Diagnostics;
using System.Drawing;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Interop;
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

    private static Mock<IOcrEngine> EmptyOcr()
    {
        var engine = new Mock<IOcrEngine>();
        engine.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        engine.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        return engine;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewPassiveShelfWakesOnceAndClosingClearsWithoutOcrOrNormalTicks(bool emptyFirst)
    {
        var ocr = EmptyOcr();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).Returns(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return [new OcrTextResult("收起", (510, 165, 55, 30))];
        });
        using var source = new Bitmap(fixture.Sample("shop-terminal-tier1-color.png"));
        var frame = ImageBytes.Encode(source);
        using (var g = Graphics.FromImage(source)) g.FillRectangle(Brushes.Black, 1700, 940, 180, 120);
        var closed = ImageBytes.Encode(source);
        int captures = 0;
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => { Interlocked.Increment(ref captures); return Volatile.Read(ref frame); },
            new GarrisonOcrStrategy(), new ShopReader(ocr.Object, fixture.Names), ocr.Object, state, fixture.Names, intervalMs: 60000);
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scanner.GameStateUpdated += game => (game.ShopItems.Count == 0 ? hidden : shown).TrySetResult();
        scanner.Start();
        var watch = Stopwatch.StartNew();
        scanner.ApplyPassiveSnapshot(emptyFirst ? Shelf(1) : Shelf(1, new ShopSlot(0, 2, 162, false)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        scanner.ApplyPassiveSnapshot(Shelf(1, new ShopSlot(0, 1, 38, false)));
        Assert.Equal(1, captures);
        release.SetResult();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(3));
        output.WriteLine($"Shelf wake {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Equal("风絮", Assert.Single(state.ShopItems).Name);
        Assert.True(OcrScannerServiceTests.TimerEnabled(scanner, "_shopCloseTimer"));
        watch.Restart();
        Volatile.Write(ref frame, closed);
        await hidden.Task.WaitAsync(TimeSpan.FromSeconds(2));
        output.WriteLine($"Close {watch.Elapsed.TotalMilliseconds:F1} ms, captures={captures}, OCR={ocr.Invocations.Count}");
        Assert.Empty(state.ShopItems);
        Assert.False(OcrScannerServiceTests.TimerEnabled(scanner, "_shopCloseTimer"));
        Assert.Single(ocr.Invocations);
        int stopped = captures;
        await Task.Delay(260);
        Assert.Equal(stopped, captures);
    }

    [Theory]
    [InlineData("round")]
    [InlineData("match")]
    [InlineData("closed")]
    public async Task ConflictingDesktopAndRegularFramesStopFastTimerUntilShopChanges(string change)
    {
        var open = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")));
        using var screen = new Bitmap(1920, 1080);
        var desktop = ImageBytes.Encode(screen);
        var frame = open;
        var ocr = EmptyOcr();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .ReturnsAsync(() => frame == open ? [new OcrTextResult("收起", (510, 165, 55, 30))] : []);
        int probes = 0, captures = 0;
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => { Interlocked.Increment(ref probes); return desktop; },
            new GarrisonOcrStrategy(), new ShopReader(ocr.Object, fixture.Names), EmptyOcr().Object, state, fixture.Names,
            intervalMs: 60000) { CaptureScanFrame = () => { captures++; return (frame, true); } };
        var shelf = Shelf(1, new ShopSlot(0, 1, 38, false));
        var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scanner.ApplyPassiveSnapshot(shelf);
        await scanner.ScanAsync(true);
        scanner.GameStateUpdated += game => (game.ShopItems.Count == 0 ? hidden : restored).TrySetResult();
        scanner.Start();
        await hidden.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(2, probes);
        await scanner.ScanAsync(true);
        Assert.Single(state.ShopItems);
        bool Enabled() => OcrScannerServiceTests.TimerEnabled(scanner, "_shopCloseTimer");
        Assert.False(Enabled());
        scanner.ApplyPassiveSnapshot(Shelf(1, new ShopSlot(0, 2, 162, false)));
        for (int i = 0; i < 4; i++)
        {
            await Task.Delay(150);
            await scanner.ScanAsync(true);
            Assert.Single(state.ShopItems);
            Assert.False(Enabled());
        }
        output.WriteLine($"Mismatch: desktop={probes}, regular={captures}, shop OCR={ocr.Invocations.Count}");
        Assert.Equal(2, probes);
        Assert.Equal(6, captures);
        Assert.Single(ocr.Invocations);
        restored = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (change == "closed")
        {
            frame = desktop;
            await scanner.ScanAsync(true);
            Assert.Empty(state.ShopItems);
            frame = open;
            await scanner.ScanAsync(true);
        }
        else
        {
            scanner.ApplyPassiveSnapshot(change == "round" ? shelf with
            {
                Round = FieldGroup<RoundState>.Complete(new(7, 3), 2)
            } : shelf with { MatchGeneration = 2 });
        }
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(Enabled());
        Assert.Single(state.ShopItems);
    }

    [Theory]
    [InlineData(960)]
    [InlineData(1449)]
    [InlineData(2560)]
    public async Task CroppedControlStillMatchesScaledViewportButNotAnEmptyButton(int width)
    {
        using var original = new Bitmap(fixture.Sample("shop-terminal-tier1-color.png"));
        var reader = new ShopReader(fixture.Engine, fixture.Names);
        Assert.NotNull(await reader.LocateAsync(BmpPixels.TryRead(ImageBytes.Encode(original))!, 4));
        var button = Assert.IsType<ShopReader.ShopButton>(reader.OpenButton);
        using var viewport = new Bitmap(original, width, (int)Math.Round(width * 9d / 16));
        int X(int x) => (int)Math.Round((double)x * width / original.Width);
        int Y(int y) => (int)Math.Round((double)y * viewport.Height / original.Height);
        var box = button.Box;
        var area = Rectangle.FromLTRB(X(box.Left), Y(box.Top), X(box.Right), Y(box.Bottom));
        using var crop = viewport.Clone(area, viewport.PixelFormat);
        Assert.True(button.Matches(BmpPixels.TryRead(ImageBytes.Encode(crop))!, cropped: true));
        using (var g = Graphics.FromImage(crop)) g.Clear(Color.Black);
        Assert.False(button.Matches(BmpPixels.TryRead(ImageBytes.Encode(crop))!, cropped: true));
    }

    [Theory]
    [InlineData("battle")]
    [InlineData("ended")]
    [InlineData("off")]
    [InlineData("loss")]
    public async Task ShopCloseProbeStopsWithPassivePreparation(string reason)
    {
        var image = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")));
        var ocr = EmptyOcr();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .ReturnsAsync([new("收起", (510, 165, 55, 30))]);
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, state, [], intervalMs: 60000);
        var shelf = Shelf(1, new ShopSlot(0, 2, 162, false));
        scanner.ApplyPassiveSnapshot(shelf);
        await scanner.ScanAsync(true);
        scanner.Start();
        Assert.True(OcrScannerServiceTests.TimerEnabled(scanner, "_shopCloseTimer"));
        Assert.Single(state.ShopItems);
        if (reason == "off") scanner.AutoRecognitionEnabled = false;
        else scanner.ApplyPassiveSnapshot(reason == "loss" ? null : shelf with
        {
            Round = FieldGroup<RoundState>.Complete(new(6, reason == "battle" ? (byte)4 : (byte)7), 2)
        });
        Assert.False(OcrScannerServiceTests.TimerEnabled(scanner, "_shopCloseTimer"));
        Assert.Empty(state.ShopItems);
    }

    [Fact]
    public async Task ClosedPassiveShopProbesOnceUntilControlPixelsChangeAndVisualReadsResumeOnLoss()
    {
        var shop = EmptyOcr();
        var other = EmptyOcr();
        bool open = false;
        shop.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .ReturnsAsync(() => open ? [new OcrTextResult("收起", (510, 165, 55, 30))] : []);
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        var reader = new ShopReader(shop.Object, fixture.Names);
        var state = new Core.GameState.GameState();
        long now = 0;
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(), reader,
            other.Object, state, fixture.Names) { CaptureTick = () => now };
        var shelf = Shelf(1, new ShopSlot(0, 2, 162, false));
        scanner.ApplyPassiveSnapshot(shelf);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            scanner.ApplyPassiveSnapshot(shelf with { Events = i + 1 });
            now += 500;
            await scanner.ScanAsync(true);
            Assert.False(reader.IsShopOpen);
            Assert.False(reader.HasFreshRead(now, fixture.Names));
        }
        output.WriteLine($"10 folded passive frames: captures={captures}, shop OCR={shop.Invocations.Count}, other OCR={other.Invocations.Count}, elapsed={watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Equal(10, captures);
        Assert.Equal(2, other.Invocations.Count);
        Assert.Single(shop.Invocations);
        screen.SetPixel(1247, 810, Color.Red);
        image = ImageBytes.Encode(screen);
        await scanner.ScanAsync(true);
        Assert.Single(shop.Invocations);
        screen.SetPixel(1248, 810, Color.Blue);
        image = ImageBytes.Encode(screen);
        await scanner.ScanAsync(true);
        Assert.Equal(2, shop.Invocations.Count);
        screen.SetPixel(1919, 1079, Color.White);
        image = ImageBytes.Encode(screen);
        await scanner.ScanAsync(true);
        Assert.Equal(3, shop.Invocations.Count);
        reader.Theme = GameShopTheme.Closure;
        await scanner.ScanAsync(true);
        Assert.Equal(4, shop.Invocations.Count);
        using var smaller = new Bitmap(1280, 720);
        image = ImageBytes.Encode(smaller);
        await scanner.ScanAsync(true);
        Assert.Equal(5, shop.Invocations.Count);
        image = ImageBytes.Encode(screen);
        await scanner.ScanAsync(true);
        Assert.Equal(6, shop.Invocations.Count);
        open = true;
        image = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")));
        await scanner.ScanAsync(true);
        Assert.Equal(7, shop.Invocations.Count);
        Assert.True(reader.IsShopOpen);
        Assert.Equal("卡达", Assert.Single(state.ShopItems).Name);
        int Titles() => other.Invocations.Count(i => (int)i.Arguments[1] == 480 && (int)i.Arguments[2] == 0);
        int before = Titles();
        now += 5000;
        await scanner.ScanAsync(true);
        Assert.Equal(before, Titles());
        Assert.Equal(7, shop.Invocations.Count);
        open = false;
        image = ImageBytes.Encode(screen);
        await scanner.ScanAsync(true);
        Assert.Empty(state.ShopItems);
        Assert.Equal(8, shop.Invocations.Count);
        scanner.ApplyPassiveSnapshot(null);
        await scanner.ScanAsync(true);
        Assert.True(reader.HasFreshRead(now, fixture.Names));
        Assert.Equal(9, shop.Invocations.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingEdgesKeepPassiveShelfButDisconnectResumesVisualShop(bool disconnect)
    {
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        var ocr = EmptyOcr();
        var reader = new ShopReader(ocr.Object, fixture.Names);
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), reader, ocr.Object, state, fixture.Names);
        int probes = 0;
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).ReturnsAsync(() =>
        {
            probes++;
            if (probes == 1 && disconnect) scanner.ApplyPassiveSnapshot(null);
            return probes == 1 && !disconnect ? [new OcrTextResult("收起", (510, 165, 55, 30))] : [];
        });
        scanner.ApplyPassiveSnapshot(Shelf(1, new(3, 1, 350, false), new(2, 1, 160, false),
            new(1, 2, 116, false), new(0, 2, 168, false)));
        await scanner.ScanAsync(true);
        if (!disconnect)
        {
            var layout = Assert.IsType<ShopReader.ShopButton>(reader.OpenButton).Layout;
            Assert.True(layout.Estimated);
            Assert.Equal(243, layout.Pitch);
            Assert.Equal(1402, layout.RightmostLeft);
            Assert.Equal(4, reader.Slots.Count);
            Assert.Equal(["源石溶剂", "深靛", "慕斯", "摆渡人"], state.ShopItems.Select(i => i.Name));
            Assert.False(reader.HasLockedLayout);
            await scanner.ScanAsync(true);
            Assert.Equal(1, probes);
            Assert.Equal(reader.Slots, state.ShopItems.Cast<ShopOffer>().Select(c => c.Slot));
            Assert.False(reader.HasFreshRead(scanner.CaptureTick(), fixture.Names));
            Assert.DoesNotContain("分段名称带", reader.DiagnosticText);
            return;
        }
        Assert.Equal(2, probes);
        Assert.True(reader.HasFreshRead(scanner.CaptureTick(), fixture.Names));
    }

    [Fact]
    public async Task ConfirmedPassiveThemeWaitsFiveSecondsAndResetsOnManualChangeOrNewMatch()
    {
        var ocr = EmptyOcr();
        var reader = new ShopReader(ocr.Object, []);
        var closure = File.ReadAllBytes(fixture.Sample("shop-tier2-color.png"));
        var terminal = File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png"));
        var image = closure;
        long now = 0;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), reader, ocr.Object, new(), [])
        {
            ThemeDetector = new(Path.Combine(AppContext.BaseDirectory, "data", "shop_theme_refs.json")),
            AutomaticGameTheme = true, CaptureTick = () => now
        };
        scanner.ApplyPassiveSnapshot(Shelf(1));
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Terminal, reader.Theme);
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Closure, reader.Theme);
        image = terminal;
        now = 4999;
        await scanner.ScanAsync(true);
        now++;
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Closure, reader.Theme);
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Terminal, reader.Theme);
        reader.Theme = GameShopTheme.Ursus;
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Ursus, reader.Theme);
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Terminal, reader.Theme);
        image = closure;
        scanner.ApplyPassiveSnapshot(Shelf(1) with { MatchGeneration = 2 });
        await scanner.ScanAsync(true);
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Closure, reader.Theme);
    }

    private sealed class CameraProbe(GarrisonBoardData maps) : Dictionary<BoardCamera, BoardProjection>(maps.Cameras),
        IReadOnlyDictionary<BoardCamera, BoardProjection>
    {
        public int Reads { get; private set; }
        IEnumerator<KeyValuePair<BoardCamera, BoardProjection>>
            IEnumerable<KeyValuePair<BoardCamera, BoardProjection>>.GetEnumerator()
        {
            Reads++;
            return GetEnumerator();
        }
    }

    [Theory]
    [InlineData(BoardSide.Left)]
    [InlineData(BoardSide.Right)]
    public async Task PersonalBossSideIsBoundToCaptureMatchMapAndRound(BoardSide side)
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        const BoardCamera camera = BoardCamera.Expanded;
        using var frame = new Bitmap(1280, 720);
        var projection = BoardRecognizerTests.Pan(maps.Cameras[camera], .029, 0, side);
        BoardRecognizerTests.DrawTerrain(frame, projection, maps.Fingerprints["desert_camo"][camera],
            (.73, .76, .77), (4, 4, 8));
        using (var g = Graphics.FromImage(frame))
            g.FillRectangle(Brushes.Red, side == BoardSide.Left ? 890 : 191, 252, 186, 7);
        var image = ImageBytes.Encode(frame);
        var ocr = EmptyOcr();
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, new(), [])
        {
            BoardRecognizer = new(maps), RoundEnemyReader = new(ocr.Object, routes)
        };
        var prep = Shelf(2) with { MapId = "desert_camo", Mode = "险境模拟",
            Round = FieldGroup<RoundState>.Complete(new(14, 3), 1) };
        scanner.ApplyPassiveSnapshot(prep);
        await scanner.ScanAsync(true);
        var battle = prep with { Round = FieldGroup<RoundState>.Complete(new(14, 6), 2) };
        Assert.Equal(side, scanner.ReadBossSide(battle));
        Assert.Null(scanner.ReadBossSide(battle with { CaptureRevision = 1 }));
        Assert.Null(scanner.ReadBossSide(battle with { RunRevision = 1 }));
        Assert.Null(scanner.ReadBossSide(battle with { MatchGeneration = 2 }));
        Assert.Null(scanner.ReadBossSide(battle with { ViewOwnership = ViewOwnership.Spectating }));
        Assert.Null(scanner.ReadBossSide(battle with { MapId = "palace" }));
        Assert.Null(scanner.ReadBossSide(battle with { Round = FieldGroup<RoundState>.Complete(new(15, 6), 3) }));
        Assert.True(scanner.RoundEnemyReader.IsBossRound("极速模拟", 9));
        Assert.True(scanner.RoundEnemyReader.IsBossRound("入门协议", 4));
        Assert.False(scanner.RoundEnemyReader.IsBossRound("极速模拟", 8));
    }

    [Fact]
    public async Task StaticPassiveBoardReusesOnlyIdenticalFramesAndSkipsOpeningUntilLost()
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var cameras = new CameraProbe(maps);
        var ocr = EmptyOcr();
        using var screen = new Bitmap(fixture.Sample("shop-terminal-ui100-2000x1125.png"));
        var image = ImageBytes.Encode(screen);
        long now = 0;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, new(), [])
        {
            BoardRecognizer = new(new() { Cameras = cameras, Maps = maps.Maps, Bench = maps.Bench, Fingerprints = maps.Fingerprints }),
            CaptureTick = () => now
        };
        scanner.ApplyPassiveSnapshot(Shelf(2) with { MapId = "desert_crates" });
        int Titles() => ocr.Invocations.Count(i => (int)i.Arguments[1] == 500 && (int)i.Arguments[2] == 0);
        for (int i = 0; i < 10; i++)
        {
            now += 500;
            await scanner.ScanAsync(true);
            Assert.Equal("desert_crates", scanner.CurrentBoard?.Map.Id);
        }
        output.WriteLine($"10 static passive frames: {cameras.Reads} camera passes, {Titles()} opening probes");
        Assert.Equal(1, cameras.Reads);
        Assert.Equal(1, Titles());
        screen.SetPixel(911, 501, Color.Magenta);
        image = ImageBytes.Encode(screen);
        await scanner.ScanAsync(true);
        Assert.Equal(2, cameras.Reads);
        await scanner.ScanAsync(false);
        Assert.Equal(3, cameras.Reads);
        Assert.Equal(2, Titles());
        using var blank = new Bitmap(screen.Size.Width, screen.Size.Height);
        image = ImageBytes.Encode(blank);
        now += 5000;
        await scanner.ScanAsync(true);
        await scanner.ScanAsync(true);
        Assert.Null(scanner.CurrentBoard);
        await scanner.ScanAsync(true);
        Assert.Equal(3, Titles());

        for (int y = 68; y <= 70; y += 2)
            for (int x = 48; x < 120; x += 2)
                screen.SetPixel(screen.Width * x / 160, screen.Height * y / 90, Color.Cyan);
        for (int y = 14; y <= 16; y += 2)
            for (int x = 48; x < 113; x += 2)
                screen.SetPixel(screen.Width * x / 160, screen.Height * y / 90, Color.Lime);
        image = ImageBytes.Encode(screen);
        Assert.True(LiveFieldReader.IsDragging(BmpPixels.TryRead(image)!));
        int beforeDrag = cameras.Reads;
        await scanner.ScanAsync(true);
        Assert.NotNull(scanner.CurrentBoard);
        await scanner.ScanAsync(true);
        Assert.Equal(beforeDrag + 2, cameras.Reads);
    }

    [Theory]
    [InlineData("disconnect", 2)]
    [InlineData("missing-diy", 2)]
    [InlineData("missing-economy", 2)]
    [InlineData("duplicate-slot", 2)]
    [InlineData("next-match", 1)]
    [InlineData("next-round", 1)]
    [InlineData("battle", 1)]
    [InlineData("spectating", 1)]
    [InlineData("settlement", 1)]
    [InlineData("reset", 1)]
    [InlineData("connection", 1)]
    [InlineData("paused", 1)]
    [InlineData("disabled", 1)]
    [InlineData("theme", 1)]
    public async Task DelayedShopLocationOnlyFallsBackForIncompleteData(string change, int expectedProbes)
    {
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        using var connection = new GameConnectionService();
        using var replacement = new GameConnectionService();
        var active = connection;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop = EmptyOcr();
        int captures = 0, probes = 0;
        shop.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).Returns(async () =>
        {
            if (++probes > 1) return Array.Empty<OcrTextResult>();
            entered.SetResult();
            await release.Task;
            return [new OcrTextResult("收起", (510, 165, 55, 30))];
        });
        var reader = new ShopReader(shop.Object, fixture.Names) { Theme = GameShopTheme.Terminal };
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(),
            reader, EmptyOcr().Object, state, fixture.Names, getConnection: () => active);
        var shelf = Shelf(1, new ShopSlot(0, 2, 311, false)) with
        {
            CaptureRevision = connection.CaptureRevision, Diy = [new(11, 1)]
        };
        scanner.ApplyPassiveSnapshot(shelf);
        var scan = scanner.ScanAsync(true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            switch (change)
            {
                case "connection": active = replacement; break;
                case "reset": scanner.ResetEconomy(); break;
                case "paused": scanner.SetBanScreenDetectionPaused(true); break;
                case "disabled": scanner.AutoRecognitionEnabled = false; break;
                case "theme": reader.Theme = GameShopTheme.Closure; break;
                default:
                    scanner.ApplyPassiveSnapshot(change switch
                    {
                        "disconnect" => null,
                        "missing-diy" => shelf with { Diy = default },
                        "missing-economy" => shelf with { Economy = default },
                        "duplicate-slot" => shelf with { Economy = Shelf(1, new(0, 1, 38, false), new(0, 1, 38, false)).Economy },
                        "next-match" => shelf with { MatchGeneration = 2 },
                        "next-round" => shelf with { Round = FieldGroup<RoundState>.Complete(new(7, 3), 2) },
                        "battle" => shelf with { Round = FieldGroup<RoundState>.Complete(new(6, 4), 2) },
                        "settlement" => shelf with { Round = FieldGroup<RoundState>.Complete(new(6, 7), 2) },
                        "spectating" => shelf with { ViewOwnership = ViewOwnership.Spectating },
                        _ => throw new ArgumentException(change)
                    });
                    break;
            }
        }
        finally { release.TrySetResult(); }
        await scan;
        output.WriteLine($"{change}: captures={captures}, shop OCR={shop.Invocations.Count}, probes={probes}");
        Assert.Equal(1, captures);
        Assert.Equal(expectedProbes, probes);
        Assert.Equal(expectedProbes == 2, reader.HasFreshRead(scanner.CaptureTick(), fixture.Names));
        Assert.Empty(state.ShopItems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedVisualShopCannotStartPurchaseTrackingAfterReset(bool reset)
    {
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop = EmptyOcr();
        shop.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).Returns(async () =>
        {
            entered.SetResult();
            await release.Task;
            return [];
        });
        int captures = 0, purchases = 0;
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(),
            new ShopReader(shop.Object, fixture.Names), EmptyOcr().Object, new(), fixture.Names)
        {
            AutomaticPurchaseTracking = true,
            PurchaseTargets = () => { purchases++; return new HashSet<string>(); }
        };
        var scan = scanner.ScanAsync(true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (reset) scanner.ResetEconomy();
        }
        finally { release.TrySetResult(); }
        await scan;
        Assert.Equal(1, captures);
        Assert.Single(shop.Invocations);
        Assert.Equal(reset ? 0 : 1, purchases);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThemeDiscardClearsExistingShelfAndRewakesOnlyWhileWatching(bool watching)
    {
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop = EmptyOcr();
        int probes = 0;
        shop.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).Returns(async () =>
        {
            if (++probes == 2)
            {
                entered.SetResult();
                await release.Task;
            }
            return [new OcrTextResult("收起", (510, 165, 55, 30))];
        });
        var reader = new ShopReader(shop.Object, fixture.Names);
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), reader, EmptyOcr().Object,
            state, fixture.Names, intervalMs: 60000);
        scanner.ApplyPassiveSnapshot(Shelf(1, new ShopSlot(0, 1, 38, false)));
        await scanner.ScanAsync(true);
        Assert.Equal(GameShopTheme.Terminal, Assert.IsType<ShopOffer>(Assert.Single(state.ShopItems)).Theme);

        bool? pendingAtClear = null;
        scanner.GameStateUpdated += game =>
        {
            if (game.ShopItems.Count == 0)
                pendingAtClear = (bool)typeof(OcrScannerService).GetField("_shopWakePending",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
            else if (game.ShopItems[0] is ShopOffer { Theme: GameShopTheme.Closure }) restored.TrySetResult();
        };
        reader.Theme = GameShopTheme.Ursus;
        var scan = scanner.ScanAsync(true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (watching) scanner.Start();
            reader.Theme = GameShopTheme.Closure;
        }
        finally { release.TrySetResult(); }
        await scan;
        Assert.Equal(watching, pendingAtClear);
        if (watching) await restored.Task.WaitAsync(TimeSpan.FromSeconds(5));
        else Assert.Empty(state.ShopItems);
        Assert.Equal(watching, OcrScannerServiceTests.TimerEnabled(scanner, "_shopCloseTimer"));
        Assert.Equal(watching ? 3 : 2, shop.Invocations.Count);
    }

    [Fact]
    public async Task DelayedShopLocationReacquiresNewThemeWithoutWaitingForNextTick()
    {
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shown = new TaskCompletionSource<GameShopTheme>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop = EmptyOcr();
        shop.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).Returns(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return [new OcrTextResult("收起", (510, 165, 55, 30))];
        });
        int captures = 0;
        var reader = new ShopReader(shop.Object, fixture.Names) { Theme = GameShopTheme.Terminal };
        using var scanner = new OcrScannerService(() => { Interlocked.Increment(ref captures); return image; },
            new GarrisonOcrStrategy(), reader, EmptyOcr().Object, new(), fixture.Names, intervalMs: 60000);
        scanner.GameStateUpdated += game =>
        {
            if (game.ShopItems.FirstOrDefault() is ShopOffer { Theme: { } theme }) shown.TrySetResult(theme);
        };
        scanner.Start();
        scanner.ApplyPassiveSnapshot(Shelf(1, new ShopSlot(0, 2, 38, false)));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            reader.Theme = GameShopTheme.Closure;
        }
        finally { release.TrySetResult(); }
        Assert.Equal(GameShopTheme.Closure, await shown.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, shop.Invocations.Count);
        Assert.True(captures >= 2);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("reset-run")]
    [InlineData("end-run")]
    [InlineData("connection")]
    [InlineData("reset-level")]
    [InlineData("restore-level")]
    [InlineData("passive-level")]
    [InlineData("pause")]
    public async Task DelayedTerminalReadOnlyConfirmsTheOriginalContext(string change)
    {
        using var screen = new Bitmap(1920, 1080);
        var image = ImageBytes.Encode(screen);
        var shop = EmptyOcr();
        shop.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .ReturnsAsync([new("收起", (510, 165, 55, 30))]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var levels = EmptyOcr();
        levels.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns(async () =>
            {
                entered.SetResult();
                await release.Task;
                return [new OcrTextResult("已满级", default)];
            });
        using var connection = new GameConnectionService();
        using var replacement = new GameConnectionService();
        var active = connection;
        int captures = 0;
        var state = new Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(),
            new ShopReader(shop.Object, fixture.Names), EmptyOcr().Object, state, fixture.Names, getConnection: () => active)
        { TerminalReader = new(levels.Object) };
        var shelf = Shelf(2) with { CaptureRevision = connection.CaptureRevision };
        scanner.ApplyPassiveSnapshot(shelf with { Economy = default });
        scanner.RestoreTerminalLevel(6);
        var changes = new List<int>();
        scanner.TerminalLevelChanged += changes.Add;
        var scan = scanner.ScanAsync(true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            switch (change)
            {
                case "reset-run": scanner.ResetEconomy(); break;
                case "end-run": scanner.ApplyPassiveSnapshot(shelf with { Round = FieldGroup<RoundState>.Complete(new(6, 8), 2) }); break;
                case "connection": active = replacement; break;
                case "reset-level": scanner.ResetTerminalLevel(); break;
                case "restore-level": scanner.RestoreTerminalLevel(6); break;
                case "passive-level": scanner.ApplyPassiveSnapshot(shelf); break;
                case "pause": scanner.SetBanScreenDetectionPaused(true); break;
            }
        }
        finally { release.TrySetResult(); }
        await scan;
        if (change == "passive-level") scanner.ApplyPassiveSnapshot(null);
        output.WriteLine($"{change}: captures={captures}, terminal OCR={levels.Invocations.Count}, events={string.Join(",", changes)}");
        Assert.Equal(1, captures);
        Assert.Single(levels.Invocations);
        Assert.Equal(change == "reset-level" ? 0 : 6, state.TerminalLevel);
        Assert.Equal(change is not ("unchanged" or "reset-level"), scanner.TerminalLevelRestored);
        Assert.Equal<int>(change switch { "passive-level" => [2, 6], "unchanged" => [6], _ => [] }, changes);
        var next = (DateTime)typeof(OcrScannerService).GetField("_nextTerminalRead",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        Assert.Equal(change == "unchanged", next != default);
    }

    [Fact]
    public async Task ColdPassiveEconomyWithoutRosterReadsTheLiveBoard()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var image = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-ui100-2000x1125.png")));
        int captures = 0;
        var hud = EmptyOcr();
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(),
            new ShopReader(fixture.Engine, []), fixture.Engine, new(), [])
        {
            BoardRecognizer = new(maps), EconomyReader = new(hud.Object), LiveReader = new(data, maps), AutomaticLiveField = true
        };
        var shelf = Shelf(2) with { Roster = default, MapId = "desert_crates" };
        scanner.ApplyPassiveSnapshot(shelf);
        await scanner.ScanNowAsync();
        output.WriteLine($"captures={captures}, economy OCR={hud.Invocations.Count}, observations={scanner.LiveRoster.Observations.Length}");
        Assert.Equal(1, captures);
        Assert.Empty(hud.Invocations);
        Assert.Null(scanner.VisualEconomy);
        Assert.Equal(6, scanner.LiveRoster.Round);
        Assert.False(scanner.LiveRoster.Observations.Last().Passive);
        scanner.PublishEconomyReading(new(6, 10, 4, false, null, true), null, scanner.RunRevision, 0, true, confirmRound: true);
        scanner.ApplyPassiveSnapshot(shelf with { Round = FieldGroup<RoundState>.Complete(new(7, 3), 2) });
        await scanner.ScanNowAsync();
        Assert.Equal(7, scanner.LiveRoster.Round);
        Assert.Equal(7, scanner.OwnershipContext.Round);
        Assert.Equal(6, scanner.VisualEconomy?.Round);
    }

    [Fact]
    public async Task PurchaseToggleKeepsPassiveSourcesAndResetsVisualPurchases()
    {
        var image = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")));
        var reader = new ShopReader(fixture.Engine, fixture.Names);
        var state = new Core.GameState.GameState();
        using var connection = new GameConnectionService();
        int clicks = 0, changes = 0;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), reader,
            fixture.Engine, state, fixture.Names, intervalMs: 60000, getConnection: () => connection)
        {
            AutomaticPurchaseTracking = true, AutomaticRoundEnemies = true,
            RoundEnemyReader = new(fixture.Engine), EconomyReader = new(fixture.Engine),
            CaptureEnemyPanelFrame = () => image,
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        var shelf = Shelf(1, new ShopSlot(0, 3, 130, false)) with
        {
            RunRevision = scanner.RunRevision, CaptureRevision = connection.CaptureRevision, BattleSequence = 2,
            Preview = new(6, ["源石虫"]) { FromPreview = true }
        };
        scanner.ApplyPassiveSnapshot(shelf);
        scanner.Start();
        await scanner.ScanAsync(true);
        scanner.RoundEnemiesChanged += () => changes++;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object? Field(string name) => typeof(OcrScannerService).GetField(name, flags)!.GetValue(scanner);
        var purchases = Assert.IsType<ShopPurchaseDetector>(Field("_purchases"));
        var hud = new ShopEconomy(6, 30, 5, false, "规程等级7", true);
        ShopItem[] cards = [new() { Name = "角峰", Id = "角峰@0" }];
        for (int i = 0; i < 2; i++) purchases.Observe(image, cards, true, hud, new HashSet<string>(), i);
        Assert.True(purchases.HasStableOffer);
        typeof(OcrScannerService).GetField("_purchaseEconomy", flags)!.SetValue(scanner, hud);
        foreach (bool enabled in new[] { false, true })
        {
            int run = scanner.RunRevision;
            scanner.AutomaticPurchaseTracking = enabled;
            Assert.Equal(run + 1, scanner.RunRevision);
            Assert.False(purchases.HasStableOffer);
            Assert.Null(Field("_purchaseEconomy"));
            Assert.Null(scanner.PublishEconomyReading(hud, connection, run, connection.CaptureRevision, true));
            Assert.Same(shelf.Preview, scanner.CurrentRoundEnemies);
            Assert.Equal(30, scanner.CurrentEconomy?.Money);
            Assert.False(OcrScannerServiceTests.TimerEnabled(scanner, "_panelProbeTimer"));
            await scanner.ScanAsync(true);
            Assert.Equal("角峰", Assert.Single(state.ShopItems).Name);
            Assert.DoesNotContain("分段名称带", reader.DiagnosticText);
            foreach (var source in new[] { "_lastShop", "_lastEconomy", "_lastEnemies", "_lastOpening", "_lastBoard" })
            {
                var decision = Assert.IsType<RecognitionDecision>(Field(source));
                Assert.Equal("passive-ready", decision.Reason);
                if (source == "_lastBoard")
                    Assert.True(decision.Needs(FrameEvidence.PassiveRoster | FrameEvidence.ProjectBoard));
                else Assert.Equal(DisplaySource.Passive, decision.DisplaySource);
            }
            Assert.Equal(0, changes);
            Assert.Equal(0, clicks);
        }
        scanner.ApplyPassiveSnapshot(shelf with { RunRevision = scanner.RunRevision, BattleSequence = 3,
            Round = FieldGroup<RoundState>.Complete(new(6, 7), 2) });
        Assert.True(scanner.RunEnded);
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("economy")]
    [InlineData("regulation")]
    public void PurchaseToggleCannotReviveAnotherConnectionOrRun(string change)
    {
        using var connection = new GameConnectionService();
        using var replacement = new GameConnectionService();
        var active = connection;
        var ocr = EmptyOcr().Object;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => active);
        var shelf = Shelf(1) with { CaptureRevision = active.CaptureRevision, Preview = new(6, ["源石虫"]) };
        scanner.ApplyPassiveSnapshot(shelf);
        Assert.Same(shelf.Preview, scanner.CurrentRoundEnemies);
        if (change == "capture") active = replacement;
        if (change == "economy") scanner.ResetEconomy();
        if (change == "regulation") scanner.ResetRegulationLevel();
        scanner.AutomaticPurchaseTracking = true;
        scanner.ApplyPassiveSnapshot(shelf);
        Assert.Null(scanner.CurrentRoundEnemies);
        Assert.Null(scanner.CurrentEconomy);
        scanner.ApplyPassiveSnapshot(shelf with { RunRevision = scanner.RunRevision,
            Round = FieldGroup<RoundState>.Complete(new(6, 7), 2) });
        Assert.False(scanner.RunEnded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoredEnemiesFollowVisualRoundUntilLivePreview(bool manual)
    {
        var ocr = EmptyOcr().Object;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), []);
        scanner.PublishEconomyReading(new(2, 30, 5, false, "规程等级7", true), null, 0, 0, true, confirmRound: true);
        var now = DateTimeOffset.Now;
        var draft = new RunTimelineDraft(now, now, "规程等级7", "", "", "", [], [], byte.MaxValue, [], [], [], [],
            [new(2, [new("猎狗", "常规", 4)])]);
        var restored = new PassiveMatchSnapshot().Apply(new(1, 1, 1, new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1)))
            .RestoreOpening(draft, null, null);
        Assert.Null(restored.Round.Value);
        scanner.ApplyPassiveSnapshot(restored with { ViewOwnership = ViewOwnership.Spectating });
        Assert.Null(scanner.CurrentRoundEnemies);
        scanner.ApplyPassiveSnapshot(restored with { ViewOwnership = ViewOwnership.Unknown });
        Assert.Null(scanner.CurrentRoundEnemies);
        var changes = new List<RoundEnemyInfo?>();
        scanner.RoundEnemiesChanged += () => changes.Add(scanner.CurrentRoundEnemies);
        scanner.ApplyPassiveSnapshot(restored);
        Assert.Same(restored.PlannedRounds[2], Assert.Single(changes));
        var known = restored.RestoreOpening(draft with
        {
            Rounds = [new() { Round = 2, Enemies = [new("源石虫", "常规", 3)] }]
        }, null, null);
        scanner.ApplyPassiveSnapshot(known);
        scanner.ApplyPassiveSnapshot(known);
        Assert.Equal(2, changes.Count);
        Assert.Same(known.KnownRounds[2], changes.Last());
        if (manual)
        {
            Assert.Null(scanner.RequestRoundEnemyRead());
            Assert.True(scanner.CurrentRoundEnemies?.IsReading);
        }
        else
        {
            scanner.ClearRoundEnemies(2);
            Assert.Equal(3, changes.Count);
            Assert.Empty(changes.Last()!.Names);
        }
        var live = known.Apply(new(1, 2, 2, new(EventKind.Scene, View: ViewOwnership.Own, Seat: 1,
            Round: new(2, 3), Preview: [new(1, 0, 0, 3, 1)])));
        scanner.ApplyPassiveSnapshot(live);
        Assert.NotNull(live.Preview);
        Assert.Same(live.Preview, scanner.CurrentRoundEnemies);
        Assert.Same(live.Preview, changes.Last());
    }

    [Fact]
    public async Task PassivePreviewStopsAutomaticProbesButManualAndLossWakeThem()
    {
        using var blank = new Bitmap(1280, 720);
        var image = ImageBytes.Encode(blank);
        var ocr = EmptyOcr();
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, new(), [], intervalMs: 60000)
        {
            RoundEnemyReader = new(ocr.Object), EconomyReader = new(ocr.Object), CaptureEnemyPanelFrame = () => image
        };
        bool Enabled() => OcrScannerServiceTests.TimerEnabled(scanner, "_panelProbeTimer");
        DateTime ProbeTime() => (DateTime)typeof(OcrScannerService).GetField("_nextRoundEnemyProbe",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        var rest = Shelf(1);
        var known = rest with { Preview = new(6, ["源石虫"]) { FromPreview = true } };
        scanner.ApplyPassiveSnapshot(rest);
        // Start with the shelf already present so this test can drive the panel scanner synchronously.
        scanner.Start();
        Assert.True(Enabled());
        scanner.ApplyPassiveSnapshot(known);
        Assert.False(Enabled());
        await scanner.ScanAsync(true);
        Assert.Equal(default, ProbeTime());
        scanner.ApplyPassiveSnapshot(rest);
        Assert.True(Enabled());
        await scanner.ScanAsync(true);
        Assert.Equal(6, scanner.CurrentRoundEnemies?.Round);
        Assert.Null(scanner.VisualEconomy);
        Assert.Equal(default, ProbeTime());
        scanner.ApplyPassiveSnapshot(known);
        Assert.False(Enabled());
        scanner.ApplyPassiveSnapshot(null);
        Assert.True(Enabled());
        Assert.Equal(default, ProbeTime());
        await scanner.ScanAsync(true);
        Assert.NotEqual(default, ProbeTime());
        scanner.ApplyPassiveSnapshot(known);
        Assert.False(Enabled());
        scanner.PublishEconomyReading(new(6, 30, 5, false, "规程等级7", true), null, 0, 0, true, confirmRound: true);
        scanner.ClearRoundEnemies(6);
        Assert.False(Enabled());
        Assert.Null(scanner.RequestRoundEnemyRead());
        Assert.True(Enabled());
        Assert.True(scanner.CurrentRoundEnemies?.IsReading);
        scanner.ClearRoundEnemies(6);
        Assert.False(Enabled());
        scanner.ApplyPassiveSnapshot(null);
        Assert.True(Enabled());
    }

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
        // The missing right border must not shift the shelf by a whole slot.
        var estimate = Assert.IsType<ShopLayout>(await reader.LocateAsync(Pixels(), 5));
        Assert.True(estimate.Estimated);
        Assert.NotEqual(1448 - 243, estimate.RightmostLeft);
        using (var g = Graphics.FromImage(frame)) g.FillRectangle(Brushes.White, 1691, 820, 1, 130);
        var edges = ShopReader.DetectSlots(Pixels(), frame.Width);
        Assert.Equal(6, edges.Lefts.Count);
        Assert.Equal(.121, edges.Lefts[0] / (double)frame.Width, .001);
        var layout = await reader.LocateAsync(Pixels(), 5);
        Assert.NotNull(layout);
        Assert.False(layout.Estimated);
        Assert.Equal(.754, layout.Slot(0).Left, .001);
        using (var g = Graphics.FromImage(frame)) g.Clear(Color.Black);
        Assert.Same(layout, await reader.LocateAsync(Pixels(), 6));
        Assert.Equal(.121, reader.Slots[0].Left, .001);
        var shelf = Shelf(6, new(5, 1, 38, false), new(0, 2, 162, false));
        var mapped = DualSourceFusion.Read(shelf, 0, 0).ShopItems(layout)!;
        Assert.Equal(["风絮", "卡达"], mapped.Select(card => card.Name));
        Assert.Equal(reader.Slots[0], Assert.IsType<ShopOffer>(mapped[0]).Slot);
        Assert.Single(ocr.Invocations);
        reader.Theme = GameShopTheme.Closure;
        var changed = Assert.IsType<ShopLayout>(await reader.LocateAsync(Pixels(), 6));
        Assert.True(changed.Estimated);
        Assert.Equal(GameShopTheme.Closure, changed.Theme);
        Assert.Equal(2, ocr.Invocations.Count);
        using (var g = Graphics.FromImage(frame))
            for (int i = -1; i <= 5; i++) g.FillRectangle(Brushes.White, 1448 - i * 243, 820, 1, 130);
        Assert.False(Assert.IsType<ShopLayout>(await reader.LocateAsync(Pixels(), 6)).Estimated);
        using var resized = new Bitmap(1280, 720);
        var scaled = Assert.IsType<ShopLayout>(await reader.LocateAsync(BmpPixels.TryRead(ImageBytes.Encode(resized))!, 6));
        Assert.True(scaled.Estimated);
        Assert.Equal((1280, 720, 162d), (scaled.Width, scaled.Height, scaled.Pitch));
        Assert.Equal(3, ocr.Invocations.Count);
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
        Assert.Equal(["炎国短刀", "卡达", "慕斯", "角峰"], first.Select(c => c.Name));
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
        Assert.Equal(first[3].OcrRegion, changes.Last()[1].OcrRegion);
        scanner.ApplyPassiveSnapshot(sold with { Economy = FieldGroup<EconomyState>.Complete(new(25, 1, 0, 5,
            [new(0, 4, 38, false), new(3, 2, 38, false)]), 3) });
        Assert.Equal(["风絮@0", "风絮@1"], changes.Last().Select(c => c.Id));
        Assert.Equal(1, captures);
        scanner.ApplyPassiveSnapshot(shelf with { Round = FieldGroup<RoundState>.Complete(new(6, 4), 4) });
        Assert.Empty(changes.Last());
        scanner.ApplyPassiveSnapshot(shelf);
        Assert.Empty(changes.Last());
        await scanner.ScanNowAsync();
        Assert.Equal(4, changes.Last().Length);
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
        Assert.Equal(["炎国短刀", "卡达", "风絮"], items.Select(i => i.Name));
        Assert.Equal(6, reader.Slots.Count);
        Assert.Equal(reader.Slots[^1], Assert.IsType<ShopOffer>(items[2]).Slot);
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
        int manual = 0;
        Assert.True(await scanner.RecordInformationFromSceneAsync(() => Task.FromResult<byte[]?>(null),
            () => throw new InvalidOperationException(), () => { manual++; return Task.FromResult(true); }));
        Assert.Equal(1, manual);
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
