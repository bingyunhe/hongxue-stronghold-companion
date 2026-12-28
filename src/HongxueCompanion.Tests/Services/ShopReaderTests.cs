using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Text.Json;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;
using Moq;

namespace HongxueCompanion.Tests.Services;

[Collection("Native OCR")]
public class ShopReaderTests(ShopReaderFixture fixture, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<ShopReaderFixture>
{
    [Fact]
    public async Task ThreeDimSeamsLocateFourOffersAndKeepVisualSlotsAfterEdgesDisappear()
    {
        using var frame = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(frame))
        using (var seam = new SolidBrush(Color.FromArgb(18, 18, 18)))
        {
            g.Clear(Color.Black);
            for (int i = 1; i <= 3; i++) g.FillRectangle(seam, 448 + i * 162 - 1, 540, 2, 104);
        }
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        var edges = ShopReader.DetectSlots(pixels, 1280);
        Assert.Equal([448, 610, 772, 934], edges.Lefts);
        Assert.Equal(162, edges.Pitch);
        OcrTextResult[] labels = [new("慕斯", (2410, 390, 90, 45)), new("收起", (3472, 358, 200, 72))];
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] b, int x, int y, int w, int h) => Task.FromResult(SimulatedShopRegion(labels, b, x, y, w, h)));
        var reader = new ShopReader(ocr.Object, ["慕斯"]);
        var layout = Assert.IsType<ShopLayout>(await reader.LocateAsync(pixels, 4));
        Assert.False(layout.Estimated);
        Assert.Equal(934, layout.RightmostLeft);
        Assert.Equal(162, layout.Pitch);
        using (var g = Graphics.FromImage(frame)) g.Clear(Color.Black);
        var blank = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        Assert.Same(layout, await reader.LocateAsync(blank, 4));
        Assert.Single(ocr.Invocations);
        var visual = Assert.IsType<ShopOffer>(Assert.Single(await reader.ReadFreshAsync(blank, ["慕斯"], 1)));
        Assert.Equal(layout.Slot(1), visual.Slot);
    }

    [Theory]
    [InlineData(90, 934)]
    [InlineData(192, 934)]
    [InlineData(162, 790)]
    public void InvalidPitchOrMisplacedThreeSeamsDoNotEstablishAShelf(int pitch, int right)
    {
        using var frame = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(frame))
            for (int i = 0; i < 3; i++) g.FillRectangle(Brushes.White, right - i * pitch - 1, 540, 2, 104);
        Assert.Empty(ShopReader.DetectSlots(BmpPixels.TryRead(ImageBytes.Encode(frame))!, 1280).Lefts);
    }

    [Fact]
    public async Task LockedSlotsSurviveGlowAndButtonNoiseButRequireValidSizeThemeAndCount()
    {
        var engine = new Mock<IOcrEngine>();
        bool open = true;
        engine.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(() => open ? [new OcrTextResult("收起", (510, 165, 55, 30))] : []);
        var reader = new ShopReader(engine.Object, []);
        using var frame = new Bitmap(1920, 1080);
        BmpPixels Frame(int pitch, int light, int edges = 6, int? right = null)
        {
            using (var g = Graphics.FromImage(frame))
            {
                g.Clear(Color.Black);
                using var brush = new SolidBrush(Color.FromArgb(light, light, light));
                g.FillRectangle(brush, 1740, 960, 100, 60);
                if (edges == 0) g.FillRectangle(Brushes.Gold, 200, 811, 1450, 240);
                else for (int i = -1; i < edges; i++)
                    g.FillRectangle(Brushes.White, (right ?? 1920 - 2 * pitch) - i * pitch, 820, 1, 130);
            }
            return BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        }

        var stable = Frame(238, 170);
        var layout = Assert.IsType<ShopLayout>(await reader.LocateAsync(stable, 6));
        var slots = reader.Slots.ToArray();
        var glow = Frame(238, 176, 0);
        Assert.Empty(ShopReader.DetectSlots(glow, 1920).Lefts);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++)
            Assert.Same(layout, await reader.LocateAsync(glow, 6));
        output.WriteLine($"100 glow frames: {watch.Elapsed.TotalMilliseconds:F2} ms, additional OCR={engine.Invocations.Count - 1}");
        Assert.Single(engine.Invocations);
        Assert.Equal(slots, reader.Slots);
        Assert.Same(layout, await reader.LocateAsync(Frame(220, 210), 6));
        Assert.Equal(2, engine.Invocations.Count);
        Assert.Equal(slots, reader.Slots);
        open = false;
        Assert.Null(await reader.LocateAsync(Frame(220, 0, 0), 6));
        Assert.False(reader.IsShopOpen);
        open = true;
        Assert.Same(layout, await reader.LocateAsync(Frame(220, 170, 0), 6));
        reader.Theme = GameShopTheme.Closure;
        var changed = Assert.IsType<ShopLayout>(await reader.LocateAsync(Frame(220, 170), 6));
        Assert.Equal(220, changed.Pitch);
        Assert.Equal(GameShopTheme.Closure, changed.Theme);
        using var smaller = new Bitmap(1280, 720);
        var resized = Assert.IsType<ShopLayout>(await reader.LocateAsync(BmpPixels.TryRead(ImageBytes.Encode(smaller))!, 6));
        Assert.True(resized.Estimated);
        Assert.Equal((1280, 720, 162d), (resized.Width, resized.Height, resized.Pitch));
        Assert.Equal(238, (await reader.LocateAsync(stable, 6))!.Pitch);
        Assert.Null(await reader.LocateAsync(stable, 7));
        Assert.Equal(220, (await reader.LocateAsync(Frame(220, 170), 6))!.Pitch);
        foreach (var weak in new[] { Frame(220, 150, 3), Frame(220, 150, 5, 1500) })
        {
            var tentative = new ShopReader(engine.Object, []);
            Assert.NotNull(await tentative.LocateAsync(weak, 5));
            Assert.Equal(238, (await tentative.LocateAsync(stable, 5))!.Pitch);
        }
    }

    [Fact]
    [Trait("Layer", "Benchmark")]
    public Task ProfileSegmentedAuto() => ProfileSegmentedShop(false);

    [Fact]
    [Trait("Layer", "Benchmark")]
    public Task ProfileSegmentedCpu() => ProfileSegmentedShop(true);

    [Fact]
    [Trait("Layer", "Benchmark")]
    public async Task StaticDesktopFrameProfilesEightSecondIdleChecks()
    {
        var frame = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample("gameplay-markers-1920x1080.png")));
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names);
        long now = 0;
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), reader, engine, new(), fixture.Names,
            intervalMs: 500) { EconomyReader = new(engine), CaptureTick = () => now };
        await scanner.ScanAsync(true);
        Assert.False(reader.IsShopOpen);
        Assert.NotNull(OcrScannerService.FrameFingerprint(frame));
        var pixels = BmpPixels.TryRead(frame)!;
        var title = scanner.SampleBanTitle(pixels);
        Assert.NotNull(title);
        Assert.NotEmpty(title);
        Assert.Same(title, scanner.SampleBanTitle(pixels, title));
        engine.Calls = 0;
        engine.TitleCalls = engine.ShopProbes = 0;
        int checkedFrames = 0;
        for (int tick = 1; tick <= 24; tick++)
        {
            int calls = engine.Calls;
            now = 500 * tick;
            await scanner.ScanAsync(true);
            Assert.Equal(tick % 8 == 0, calls != engine.Calls);
            if (calls != engine.Calls) checkedFrames++;
        }
        Assert.Equal(3, checkedFrames);
        Assert.Equal(3, engine.TitleCalls);
        Assert.Equal(1, engine.ShopProbes);

        var times = new double[1000];
        for (int i = 0; i < times.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var fingerprint = OcrScannerService.FrameFingerprint(frame);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.NotNull(fingerprint);
        }
        Array.Sort(times);
        output.WriteLine($"24 ticks, {checkedFrames} normal checks; fingerprint p95={times[949]:F4} ms");

        for (int i = 0; i < 1000; i++) Assert.Same(title, scanner.SampleBanTitle(pixels, title));
        var p95 = new double[5];
        for (int round = 0; round < p95.Length; round++)
        {
            for (int i = 0; i < times.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                var sample = scanner.SampleBanTitle(pixels, title);
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.Same(title, sample);
            }
            Array.Sort(times);
            p95[round] = times[949];
            output.WriteLine($"Title round {round + 1} median={(times[499] + times[500]) / 2:F4} ms, p95={p95[round]:F4} ms");
        }
        Array.Sort(p95);
        Assert.True(p95[2] < 0.1, $"Median title p95={p95[2]:F6} ms, expected < 0.1 ms");
    }

    private async Task ProfileSegmentedShop(bool useCpu)
    {
        using var engine = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"), useCpu);
        var tasker = typeof(MaaOcrEngine).GetField("_tasker", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.Null(tasker.GetValue(engine));
        var reader = new ShopReader(engine, fixture.Names);
        var scenes = new[]
        {
            ("shop-tier2-color.png", GameShopTheme.Closure, "聚合急救箱|渡桥|杰克|陨星|艾丝黛尔"),
            ("shop-frontier-tier2-frozen-gray.png", GameShopTheme.Ursus, "卫戍推荐信|砾|哈洛德|雪猎|云迹"),
            ("shop-terminal-tier4-frozen-gray.png", GameShopTheme.Terminal, "随身身份牌|斯卡蒂|深巡|复奏|风絮|耶拉")
        };
        var frames = scenes.Select(s => ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample(s.Item1)))).ToArray();
        using var process = Process.GetCurrentProcess();
        long start = process.PrivateMemorySize64, peak = start, working = process.WorkingSet64;
        using var stop = new CancellationTokenSource();
        var sampling = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                process.Refresh();
                peak = Math.Max(peak, process.PrivateMemorySize64);
                working = Math.Max(working, process.WorkingSet64);
                await Task.Delay(10);
            }
        });
        List<double> warm = [];
        try
        {
            for (int i = 0; i < 15; i++)
            {
                int index = i % scenes.Length;
                reader.Theme = scenes[index].Item2;
                var watch = Stopwatch.StartNew();
                var cards = await reader.ReadAsync(frames[index], 1920, 1080, fixture.Names);
                double ms = watch.Elapsed.TotalMilliseconds;
                Assert.Equal(scenes[index].Item3.Split('|'), cards.Select(c => c.Name));
                if (i >= scenes.Length) warm.Add(ms);
            }
            Assert.NotNull(tasker.GetValue(engine));
        }
        finally { stop.Cancel(); await sampling; }
        warm.Sort();
        output.WriteLine($"cpu={useCpu} start={start / 1048576d:F1} privatePeak={peak / 1048576d:F1} workingPeak={working / 1048576d:F1} MiB; warm median={(warm[5] + warm[6]) / 2:F1} ms mean={warm.Average():F1} ms");
    }

    // Fixture boxes use the original double-resolution bottom-quarter coordinates.
    internal static IReadOnlyList<OcrTextResult> SimulatedShopRegion(IReadOnlyList<OcrTextResult> words,
        byte[] image, int x, int y, int w, int h)
    {
        var control = words.FirstOrDefault(t => t.Text == "收起");
        if (control == null) return [];
        var size = ImageBytes.GetDimensions(image);
        if (size == (672, 270))
            return [control with { Box = (control.Box.X / 2 - 1248, control.Box.Y / 2, control.Box.W / 2, control.Box.H / 2) }];
        if (size.Width != 3840) return [];
        int top = 2 * (control.Box.Y / 2 - control.Box.H / 2);
        return words.Where(t => t.Box.X + t.Box.W / 2 >= x && t.Box.X + t.Box.W / 2 < x + w &&
                t.Box.Y + t.Box.H / 2 >= y + top && t.Box.Y + t.Box.H / 2 < y + top + h)
            .Select(t => t with { Box = (t.Box.X, t.Box.Y - top, t.Box.W, t.Box.H) }).ToArray();
    }

    [Fact]
    public async Task RepeatedOriginalSkinsPreserveTheNamedSlots()
    {
        var timings = new List<object>();
        foreach (var (file, theme) in new[]
        {
            ("shop-tier2-color.png", GameShopTheme.Closure),
            ("shop-tier6-glow-b.png", GameShopTheme.Closure),
            ("shop-frontier-tier1-color.png", GameShopTheme.Ursus),
            ("shop-frontier-tier2-frozen-gray.png", GameShopTheme.Ursus),
            ("shop-terminal-tier1-color.png", GameShopTheme.Terminal),
            ("shop-terminal-tier4-frozen-gray.png", GameShopTheme.Terminal)
        })
        {
            var reader = new ShopReader(fixture.Engine, fixture.Names) { Theme = theme };
            var frame = ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample(file)));
            var (width, height) = ImageBytes.GetDimensions(frame);
            var cold = await reader.ReadAsync(frame, width, height, fixture.Names);
            Assert.True(reader.IsShopOpen);
            Assert.NotEmpty(cold);
            for (int repeat = 0; repeat < 5; repeat++)
            {
                var watch = Stopwatch.StartNew();
                var warm = await reader.ReadAsync(frame, width, height, fixture.Names);
                timings.Add(new { file, repeat, ms = watch.Elapsed.TotalMilliseconds, reader.DiagnosticText });
                Assert.True(reader.IsShopOpen);
                Assert.Equal(cold.Select(c => c.Name), warm.Select(c => c.Name));
                Assert.True(cold.Zip(warm).All(pair => ShopPurchaseDetector.SameNamedSlot(pair.First, pair.Second)));
            }
        }
        File.WriteAllText(Path.Combine(TestOutput.Directory, "shop-originals-timing.json"), JsonSerializer.Serialize(timings));
    }

    [Theory]
    [InlineData("gameplay-markers-1920x1080.png", 0)]
    [InlineData("shop-terminal-tier4-frozen-gray.png", 6)]
    public async Task BoardAnimationDoesNotRepeatShopOcr(string file, int expectedCards)
    {
        using var image = new Bitmap(fixture.Sample(file));
        var frame = ImageBytes.Encode(image);
        using (var g = Graphics.FromImage(image))
            g.FillRectangle(Brushes.Red, 400, 200, 500, 300);
        var animated = ImageBytes.Encode(image);
        Assert.NotEqual(OcrScannerService.FrameFingerprint(frame), OcrScannerService.FrameFingerprint(animated));
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names);
        var first = await reader.ReadAsync(frame, image.Width, image.Height, fixture.Names);
        Assert.Equal(expectedCards, first.Count);
        int initialCalls = engine.Calls;
        Assert.True(initialCalls > 0);
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 6; i++)
        {
            var next = await reader.ReadAsync(i % 2 == 0 ? animated : frame, image.Width, image.Height, fixture.Names);
            Assert.Equal(first.Select(c => c.Name), next.Select(c => c.Name));
            Assert.Equal(expectedCards > 0, reader.IsShopOpen);
        }
        output.WriteLine($"initial={initialCalls}, 6 repeats={engine.Calls - initialCalls}, elapsed={watch.Elapsed.TotalMilliseconds:F3} ms, CPU={(process.TotalProcessorTime - cpu).TotalMilliseconds:F1} ms");
        Assert.Equal(initialCalls, engine.Calls);
        if (expectedCards != 0) return;

        var timings = new double[1000];
        for (int i = 0; i < timings.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            await reader.ReadAsync(animated, image.Width, image.Height, fixture.Names);
            timings[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(timings);
        output.WriteLine($"Closed BMP read median={timings[499]:F4} ms, p95={timings[949]:F4} ms");
        Assert.Equal(initialCalls, engine.Calls);
    }

    [Fact]
    public async Task AnimatedCardBordersAndRefreshButtonKeepTheSixRealOffers()
    {
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names) { Theme = GameShopTheme.Closure };
        byte[] Frame(string suffix) => ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample($"shop-tier6-glow-{suffix}.png")));
        var first = await reader.ReadAsync(Frame("a"), 1920, 1080, fixture.Names);
        Assert.Equal(6, first.Count);
        int calls = engine.Calls;
        var next = await reader.ReadAsync(Frame("b"), 1920, 1080, fixture.Names);
        Assert.Equal(first.Select(c => c.Name), next.Select(c => c.Name));
        Assert.Equal(calls, engine.Calls);

        // The first Closure card has dark lettering over a moving gold background.
        using var image = new Bitmap(fixture.Sample("shop-tier6-glow-b.png"));
        using var gold = new SolidBrush(Color.FromArgb(187, 165, 134));
        using (var g = Graphics.FromImage(image))
            g.FillRectangle(gold, 412, 1006, 90, 26);
        await reader.ReadAsync(ImageBytes.Encode(image), 1920, 1080, fixture.Names);
        Assert.True(engine.Calls > calls);
    }

    [Fact]
    public async Task BenchAndGoldPortraitAnimationsNeverInvalidateTheNameStrip()
    {
        using var image = new Bitmap(fixture.Sample("shop-terminal-tier4-frozen-gray.png"));
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names);
        var original = ImageBytes.Encode(image);
        var first = await reader.ReadAsync(original, 1920, 1080, fixture.Names);
        Assert.Equal(6, first.Count);
        int calls = engine.Calls;
        using (var g = Graphics.FromImage(image))
        {
            g.FillRectangle(Brushes.OrangeRed, 0, 756, 1920, 65);
            g.FillRectangle(Brushes.Gold, 360, 821, 1310, 140);
        }
        var animated = ImageBytes.Encode(image);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 6; i++)
        {
            var next = await reader.ReadAsync(i % 2 == 0 ? animated : original, 1920, 1080, fixture.Names);
            Assert.Equal(first.Select(c => c.Name), next.Select(c => c.Name));
        }
        output.WriteLine($"Bench and gold animation, 6 frames: extra OCR={engine.Calls - calls}, elapsed={watch.Elapsed.TotalMilliseconds:F3} ms");
        Assert.Equal(calls, engine.Calls);
        var name = first[0].OcrRegion;
        using (var g = Graphics.FromImage(image))
            g.FillRectangle(Brushes.Black, (int)(name.X * 1920), (int)(name.Y * 1080), 100, 30);
        await reader.ReadAsync(ImageBytes.Encode(image), 1920, 1080, fixture.Names);
        Assert.True(engine.Calls > calls);
    }

    [Fact]
    public async Task SoldCardInvalidatesTheShelfEvenWhenOtherCardsKeepGlowing()
    {
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names) { Theme = GameShopTheme.Closure };
        byte[] Frame(string file) => ImageBytes.ToBmp(File.ReadAllBytes(fixture.Sample(file)));
        var offers = await reader.ReadAsync(Frame("shop-tier6-glow-a.png"), 1920, 1080, fixture.Names);
        Assert.Equal(6, offers.Count);
        int calls = engine.Calls;
        var sold = Frame("shop-tier6-frozen.png");
        Assert.Null(reader.TryReuse(BmpPixels.TryRead(sold)!, Environment.TickCount64, fixture.Names));
        var remaining = await reader.ReadAsync(sold, 1920, 1080, fixture.Names);
        Assert.True(engine.Calls > calls);
        Assert.Equal(offers.Skip(2).Select(c => c.Name), remaining.Select(c => c.Name));
    }

    [Fact]
    public async Task FoldedShopIgnoresBenchEdgesButRechecksTheButtonImmediately()
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270)).ReturnsAsync([]);
        var reader = new ShopReader(ocr.Object, fixture.Names);
        using var image = new Bitmap(1920, 1080);
        Task<IReadOnlyList<ShopItem>> Read() => reader.ReadAsync(ImageBytes.Encode(image), 1920, 1080, fixture.Names);
        Assert.Empty(await Read());
        using (var g = Graphics.FromImage(image))
        {
            g.FillRectangle(Brushes.Red, 0, 0, 1574, 1080);
            g.FillRectangle(Brushes.Gold, 0, 0, 1920, 842);
        }
        Assert.Empty(await Read());
        Assert.Single(ocr.Invocations);
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.White, 1750, 995, 80, 30);
        Assert.Empty(await Read());
        Assert.Equal(2, ocr.Invocations.Count);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task LockedMapSkipsAnimatedShopButStillChecksTheCamera()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        using var image = new Bitmap(fixture.Sample("shop-round1-multiplayer-1449x815.png"));
        var frame = ImageBytes.Encode(image);
        var original = frame;
        var theme = new GameShopThemeDetector(Path.Combine(data, "shop_theme_refs.json")).Detect(frame);
        var reader = new ShopReader(fixture.Engine, fixture.Names) { Theme = theme!.Value };
        int fullScans = 0;
        long tick = 0;
        var names = fixture.Names.ToHashSet();
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), reader,
            fixture.Engine, new(), fixture.Names)
        {
            BoardRecognizer = new(maps), CaptureTick = () => tick, EconomyReader = new(fixture.Engine),
            AutomaticPurchaseTracking = true, PurchaseTargets = () => { fullScans++; return names; }
        };
        await scanner.ScanAsync(true);
        tick = 300;
        await scanner.ScanAsync(true);
        Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        Assert.Equal(2, fullScans);
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Red, 350, 200, 100, 80);
        var animated = ImageBytes.Encode(image);
        Assert.NotEqual(OcrScannerService.FrameFingerprint(original), OcrScannerService.FrameFingerprint(animated));
        for (int i = 1; i <= 5; i++)
        {
            tick += 300;
            frame = i % 2 == 1 ? animated : original;
            await scanner.ScanAsync(true);
            Assert.Equal(i < 5 ? 2 : 3, fullScans);
        }
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
    }

    [Fact]
    public async Task AnimatedShortNameGlintKeepsEightSecondDeadline()
    {
        using var image = new Bitmap(fixture.Sample("shop-terminal-tier4-frozen-gray.png"));
        var original = ImageBytes.Encode(image);
        using (var g = Graphics.FromImage(image))
        {
            g.FillRectangle(Brushes.Red, 400, 200, 500, 300);
            // A sweep above 风絮 and a few dim particles beside the lettering.
            g.FillRectangle(Brushes.White, 1240, 996, 120, 5);
            g.FillRectangle(Brushes.Gray, 1340, 1016, 24, 6);
        }
        var glint = ImageBytes.Encode(image);
        var frame = original;
        long tick = 0;
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), reader,
            engine, new(), fixture.Names) { CaptureTick = () => tick };
        await scanner.ScanAsync(true);
        Assert.Equal(6, reader.Slots.Count);
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var allocated = GC.GetTotalAllocatedBytes();
        var start = Stopwatch.GetTimestamp();
        int calls = engine.Calls;
        for (int i = 1; i <= 26; i++)
        {
            tick = i * 300;
            frame = i % 2 == 1 ? glint : original;
            await scanner.ScanAsync(true);
        }
        output.WriteLine($"26 animated ticks: probes={engine.ShopProbes - 1}, OCR={engine.Calls - calls}, elapsed={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, CPU={(process.TotalProcessorTime - cpu).TotalMilliseconds:F1} ms, allocated={GC.GetTotalAllocatedBytes() - allocated}");
        Assert.Equal(1, engine.ShopProbes);
        tick = 8000;
        await scanner.ScanAsync(true);
        Assert.Equal(2, engine.ShopProbes);
    }

    [Fact]
    public async Task SixOffersTolerateInkJitterPerSlotButImmediatelyRejectAChangedName()
    {
        using var image = new Bitmap(fixture.Sample("shop-terminal-tier4-frozen-gray.png"));
        var engine = new CountingOcr(fixture.Engine);
        var reader = new ShopReader(engine, fixture.Names);
        BmpPixels Pixels() => BmpPixels.TryRead(ImageBytes.Encode(image))!;
        // Put the edge just above the two-character names one level below NameInk.
        using (var g = Graphics.FromImage(image))
        using (var edge = new SolidBrush(Color.FromArgb(124, 124, 124)))
            g.FillRectangle(edge, 810, 998, 800, 1);
        long start = Environment.TickCount64;
        var offers = await reader.ReadFreshAsync(Pixels(), fixture.Names, start);
        Assert.Equal(6, reader.Slots.Count);
        Assert.Equal(["随身身份牌", "斯卡蒂", "深巡", "复奏", "风絮", "耶拉"], offers.Select(c => c.Name));
        int calls = engine.Calls;
        void Flip(int slot, int count)
        {
            var band = reader.Slots[slot];
            int left = (int)((band.Left + .10 * band.Width) * image.Width);
            for (int i = 0; i < count; i++)
                image.SetPixel(left + 18 + i * 6, 998, Color.FromArgb(125, 125, 125));
        }
        for (int flips = 5; flips <= 8; flips++)
        {
            Flip(4, flips);
            Assert.Same(offers, reader.TryReuse(Pixels(), start + 500 * flips, fixture.Names));
        }
        Flip(2, 8);
        Assert.Same(offers, reader.TryReuse(Pixels(), start + 4500, fixture.Names));
        Assert.Equal(calls, engine.Calls);

        // Replace only 风絮 with the neighbouring 耶拉 text, leaving the portrait intact.
        using var replacement = image.Clone(new Rectangle(1488, 1010, 64, 36), image.PixelFormat);
        using (var g = Graphics.FromImage(image)) g.DrawImageUnscaled(replacement, 1269, 1010);
        var changed = Pixels();
        Assert.Null(reader.TryReuse(changed, start + 5000, fixture.Names));
        var refreshed = await reader.ReadAsync(changed.EncodedFrame, image.Width, image.Height, fixture.Names);
        Assert.Equal(["随身身份牌", "斯卡蒂", "深巡", "复奏", "耶拉", "耶拉"], refreshed.Select(c => c.Name));
        Assert.True(engine.Calls > calls);
    }

    [Fact]
    public async Task GoldGlowBehindWhiteLettersKeepsTheShelfUntilTheNameChangesOrSells()
    {
        string[] names = ["甲", "乙", "丙"];
        OcrTextResult[] shop = [new("甲", (1100, 390, 60, 40)), new("乙", (1800, 390, 60, 40)),
            new("收起", (3500, 370, 160, 60))];
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] b, int x, int y, int w, int h) =>
                Task.FromResult(SimulatedShopRegion(shop, b, x, y, w, h)));
        var reader = new ShopReader(ocr.Object, names);
        using var image = new Bitmap(1920, 1080);
        Task<IReadOnlyList<ShopItem>> Read(Brush background, int? stroke)
        {
            using (var g = Graphics.FromImage(image))
            {
                g.FillRectangle(background, 490, 980, 150, 60);
                if (stroke is int x) g.FillRectangle(Brushes.White, x, 1005, 12, 26);
            }
            return reader.ReadAsync(ImageBytes.Encode(image), 1920, 1080, names);
        }
        var original = await Read(Brushes.Black, 550);
        Assert.Equal(["甲", "乙"], original.Select(i => i.Name));
        int calls = ocr.Invocations.Count;
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Gold, 1750, 995, 80, 30);
        foreach (var glow in new[] { Brushes.Gold, Brushes.Orange, Brushes.Goldenrod, Brushes.Black })
            Assert.Same(original, await Read(glow, 550));
        Assert.Equal(calls, ocr.Invocations.Count);

        shop[0] = new("丙", shop[0].Box);
        Assert.Equal(["丙", "乙"], (await Read(Brushes.Gold, 570)).Select(i => i.Name));
        Assert.True(ocr.Invocations.Count > calls);
        calls = ocr.Invocations.Count;
        shop = shop[1..];
        Assert.Equal("乙", Assert.Single(await Read(Brushes.Black, null)).Name);
        Assert.True(ocr.Invocations.Count > calls);
    }

    [Fact]
    public async Task ShopCacheFollowsControlSlotNamesThemeAndSize()
    {
        string[] names = ["甲", "乙"];
        OcrTextResult[] shop = [new("甲", (1100, 390, 60, 40)), new("乙", (1800, 390, 60, 40)),
            new("收起", (3500, 370, 160, 60))];
        bool open = false;
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] b, int x, int y, int w, int h) =>
                Task.FromResult(SimulatedShopRegion(open ? shop : [], b, x, y, w, h)));
        int Probes() => ocr.Invocations.Count(i => (int)i.Arguments[3] == 672 && (int)i.Arguments[4] == 270);
        var reader = new ShopReader(ocr.Object, names);
        using var image = new Bitmap(1920, 1080);
        Task<IReadOnlyList<ShopItem>> Read() => reader.ReadAsync(ImageBytes.Encode(image), 1920, 1080, names);
        Assert.Empty(await Read());
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Red, 500, 300, 400, 200);
        Assert.Empty(await Read());
        Assert.Equal(1, Probes());

        open = true;
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.White, 1750, 995, 80, 30);
        Assert.Equal(names, (await Read()).Select(c => c.Name));
        Assert.Equal(2, Probes());
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Gold, 550, 875, 18, 16);
        Assert.Equal(names, (await Read()).Select(c => c.Name));
        Assert.Equal(2, Probes());
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.White, 550, 1005, 24, 16);
        await Read();
        Assert.Equal(3, Probes());
        names[0] = "丙";
        Assert.Equal("乙", Assert.Single(await Read()).Name);
        Assert.Equal(4, Probes());
        reader.Theme = GameShopTheme.Ursus;
        await Read();
        Assert.Equal(5, Probes());
        open = false;
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Black, 1750, 995, 80, 30);
        Assert.Empty(await Read());
        Assert.False(reader.IsShopOpen);
        Assert.Empty(reader.Slots);
        Assert.Null(reader.Upgrade);
        Assert.Equal(6, Probes());
        using var smaller = new Bitmap(1280, 720);
        Assert.Empty(await reader.ReadAsync(ImageBytes.Encode(smaller), 1280, 720, names));
        Assert.Equal(7, Probes());
    }

    [Fact]
    public async Task ClosedShopOnlyProbesTheRightCorner()
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .Returns((byte[] image, int x, int y, int w, int h) =>
            {
                Assert.Equal((672, 270), ImageBytes.GetDimensions(image));
                return Task.FromResult<IReadOnlyList<OcrTextResult>>([]);
            });
        var reader = new ShopReader(ocr.Object, fixture.Names);
        Assert.Empty(await reader.ReadAsync(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")), 1920, 1080, fixture.Names));
        Assert.False(reader.IsShopOpen);
        Assert.Single(ocr.Invocations);
    }

    [Fact]
    [Trait("Layer", "Benchmark")]
    public async Task AdaptivePurchaseSchedulingMeasuresNativeOcrResourceCost()
    {
        var bytes = File.ReadAllBytes(fixture.Sample("shop-tier2-color.png"));
        var results = new List<object>();
        var scanGate = typeof(OcrScannerService).GetField("_scanning", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var automatic in new[] { false, true })
        {
            var captures = 0;
            var engine = new CountingOcr(fixture.Engine);
            var reader = new ShopReader(engine, fixture.Names) { Theme = GameShopTheme.Closure };
            using var scanner = new OcrScannerService(() => { Interlocked.Increment(ref captures); return bytes; },
                new GarrisonOcrStrategy(), reader, engine, new(), fixture.Names, intervalMs: 500)
                { AutomaticPurchaseTracking = automatic };
            await scanner.ScanNowAsync(); reader.IsShopOpen.Should().BeTrue();
            captures = 0; engine.Calls = 0;
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var allocated = GC.GetTotalAllocatedBytes();
            var beforeMemory = process.WorkingSet64;
            var wall = Stopwatch.StartNew();
            scanner.Start();
            await Task.Delay(2200);
            scanner.Dispose();
            var drain = Stopwatch.StartNew();
            while ((int)scanGate.GetValue(scanner)! != 0)
            {
                if (drain.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Native scanner did not finish after stopping its timer");
                await Task.Delay(5);
            }
            wall.Stop(); process.Refresh();
            var cpuSeconds = (process.TotalProcessorTime - cpu).TotalSeconds;
            captures.Should().BeGreaterThan(0);
            engine.MaximumActive.Should().Be(1, "faster scheduling never overlaps native recognition");
            results.Add(new { AutomaticPurchases = automatic, TargetIntervalMs = automatic ? 300 : 500, Captures = captures, OcrCalls = engine.Calls,
                MaximumConcurrentOcr = engine.MaximumActive, WallSeconds = wall.Elapsed.TotalSeconds,
                ScansPerSecond = captures / wall.Elapsed.TotalSeconds, CpuSeconds = cpuSeconds,
                CpuPercentOfOneCore = cpuSeconds / wall.Elapsed.TotalSeconds * 100,
                CpuPercentOfMachine = cpuSeconds / wall.Elapsed.TotalSeconds * 100 / Environment.ProcessorCount,
                AllocatedBytes = GC.GetTotalAllocatedBytes() - allocated, WorkingSetBefore = beforeMemory, WorkingSetAfter = process.WorkingSet64 });
        }
        Directory.CreateDirectory(TestOutput.Directory);
        File.WriteAllText(Path.Combine(TestOutput.Directory, "purchase-speed-performance.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task ThreeThemeReplay()
    {
        var root = Environment.GetEnvironmentVariable("SHOP_MAT");
        var report = Environment.GetEnvironmentVariable("SHOP_REPORT");
        Assert.NotNull(root);
        report ??= Path.Combine(TestOutput.Directory, "shop-replay.jsonl");
        var files = Directory.GetFiles(fixture.Sample(""), "shop-*.png")
            .Where(f => !f.EndsWith("-1449.png") && !f.EndsWith("-1449x815.png")).Order()
            .Append(Path.Combine(root, "棋盘识别", "商店购买", "1797158588.png"))
            .Concat(Directory.GetFiles(Path.Combine(root, "分辨率与UI缩放"), "*商店*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f) is ".png" or ".jpg").Order()).ToArray();
        Assert.Equal(32, files.Length);
        var detector = new GameShopThemeDetector(Path.Combine(AppContext.BaseDirectory, "data", "shop_theme_refs.json"));
        var ocr = new CountingOcr(fixture.Engine);
        using var process = Process.GetCurrentProcess();
        int slotCount = 0, sold = 0;
        foreach (var path in files)
        {
            using var image = new Bitmap(path);
            var client = image.Size == new Size(1616, 939) ? new Rectangle(8, 31, 1600, 900) : new Rectangle(Point.Empty, image.Size);
            int w = Math.Min(client.Width, 1920), h = client.Height * w / client.Width;
            using var bitmap = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(image, new Rectangle(0, 0, w, h), client, GraphicsUnit.Pixel);
            }
            var frame = ImageBytes.Encode(bitmap);
            var p = BmpPixels.TryRead(frame)!;
            var theme = detector.Detect(frame);
            var reader = new ShopReader(ocr, fixture.Names) { Theme = theme ?? GameShopTheme.Terminal };
            ocr.Calls = 0;
            var cpu = process.TotalProcessorTime;
            var alloc = GC.GetTotalAllocatedBytes();
            var watch = Stopwatch.StartNew();
            var items = await reader.ReadAsync(frame, w, h, fixture.Names);
            var full = watch.Elapsed.TotalMilliseconds;
            int calls = ocr.Calls;
            var hud = await new ShopEconomyReader(ocr).ReadAsync(frame, w, h, false, reader.Upgrade);
            var level = await new TerminalLevelReader(ocr).ReadAsync(frame, w, h, reader.Theme, reader.Upgrade);
            var elapsed = watch.Elapsed.TotalMilliseconds;
            var bytes = GC.GetTotalAllocatedBytes() - alloc;
            var used = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            var total = ocr.Calls;
            watch.Restart();
            IReadOnlyList<ShopItem>? fast = null;
            for (int i = 0; i < 30; i++) fast = reader.CompareOpenShelf(p, p, items);
            var ms = watch.Elapsed.TotalMilliseconds / 30;
            Assert.Equal(total, ocr.Calls);
            var slots = reader.Slots;
            var prices = new List<int>();
            foreach (var item in items.Cast<ShopOffer>())
                prices.Add(await reader.ReadOfferPriceAsync(frame, item, item.Slot.Width));
            var buttons = items.Where(item => ShopPurchaseDetector.HasPurchaseButton(p, item)).Select(item => item.Name).ToArray();
            var empty = slots.Select(slot => ShopPurchaseDetector.IsEmpty(p, reader.SlotLocation(slot))).ToArray();
            File.AppendAllText(report, JsonSerializer.Serialize(new { file = Path.GetFileName(path), w, h, theme = theme?.ToString(),
                full, calls, elapsed, bytes, used, total, ms, fast = fast?.Count, hud, level,
                prices, buttons, upgrade = reader.Upgrade, slots = slots.Select(s => Math.Round(s.Left*w)), pitch = slots.FirstOrDefault().Width*w, empty,
                names = items.Select(i => i.Name), x = items.Select(i => Math.Round(i.OcrRegion.X*w)),
                reader.DiagnosticText }) + Environment.NewLine);
            int[] missing = Path.GetFileName(path) switch
            {
                "shop-tier6-frozen.png" => [1, 2],
                "shop-ursus-two-sold-1280x720.png" => [1, 4],
                "1797158588.png" => [2],
                "金币花完商店冻结.jpg" or "金币花完商店普通.jpg" => [3, 5],
                _ => []
            };
            Assert.True(reader.IsShopOpen);
            Assert.NotNull(theme);
            Assert.NotNull(reader.Upgrade);
            Assert.NotNull(level);
            Assert.Empty(buttons);
            Assert.Equal(missing, Enumerable.Range(1, slots.Count).Where(i => empty[i - 1]));
            Assert.Equal(slots.Where((_, i) => !empty[i]), items.Cast<ShopOffer>().Select(c => c.Slot));
            Assert.Equal(items, fast);
            Assert.All(prices, price => Assert.InRange(price, 1, 6));
            slotCount += slots.Count;
            sold += missing.Length;
        }
        Assert.Equal(166, slotCount);
        Assert.Equal(9, sold);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task CarnelianSlowPurchaseUsesIndependentEvidenceOnce()
    {
        var root = Environment.GetEnvironmentVariable("SHOP_MAT");
        Assert.NotNull(root);
        using var original = new Bitmap(Path.Combine(root, "棋盘识别", "商店购买", "1797158588.png"));
        var paid = ImageBytes.Encode(original);
        var p = BmpPixels.TryRead(paid)!;
        Assert.True(ShopPurchaseDetector.IsEmpty(p, new ShopItem { OcrRegion = (.437, .945, .045, .022) }));
        using var simulation = (Bitmap)original.Clone();
        using var donor = new Bitmap(fixture.Sample("shop-frontier-tier4-gray-glow.png"));
        using var font = new Font("Arial", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        using var gold = new SolidBrush(Color.FromArgb(255, 190, 0));
        // Independent simulated capture with a moving highlight on a surviving card.
        using (var g = Graphics.FromImage(simulation))
            g.FillEllipse(Brushes.Gold, 948, 718, 6, 6);
        var followUp = ImageBytes.Encode(simulation);
        using (var g = Graphics.FromImage(simulation))
        {
            g.FillRectangle(Brushes.Black, 1493, 672, 33, 23);
            g.DrawString("12", font, gold, 1494, 670);
            g.FillRectangle(Brushes.Teal, 666, 683, 175, 207);
        }
        var selecting = ImageBytes.Encode(simulation);
        using (var g = Graphics.FromImage(simulation))
            g.DrawImage(donor, new Rectangle(663, 669, 182, 230), 577, 804, 219, 276, GraphicsUnit.Pixel);
        var before = ImageBytes.Encode(simulation);
        var reader = new ShopReader(fixture.Engine, fixture.Names);
        var offers = await reader.ReadAsync(before, 1600, 900, fixture.Names);
        Assert.Equal(["突袭手雷", "卡涅利安", "砾", "镜匠", "宴"], offers.Select(c => c.Name));
        var hud = new ShopEconomyReader(fixture.Engine);
        Assert.Equal(12, (await hud.ReadAsync(before, 1600, 900)).Money);
        Assert.Equal(9, await hud.ReadRefreshMoneyAsync(p));
        var remaining = reader.CompareOpenShelf(BmpPixels.TryRead(before)!, p, offers);
        Assert.NotNull(remaining);
        Assert.Equal(["突袭手雷", "砾", "镜匠", "宴"], remaining.Select(c => c.Name));
        var state = new LiveFieldState(new Dictionary<string, int> { ["卡涅利安"] = 3 });
        state.Observe("test", 8, [], 1);
        var economy = new ShopEconomy(8, 12, 9, false, "规程等级10", true);
        state.Shop(BmpPixels.TryRead(before)!, offers, economy, true, 100);
        state.Shop(BmpPixels.TryRead(selecting)!, remaining, economy, true, 500);
        state.Shop(p, remaining, economy with { Money = 9 }, true, 3600);
        state.Shop(p, remaining, economy with { Money = 9 }, true, 3800);
        Assert.False(state.PublishPurchases(8));
        state.Shop(BmpPixels.TryRead(followUp)!, remaining, economy with { Money = 9 }, true, 4000);
        Assert.True(state.PublishPurchases(8));
        Assert.Equal(["卡涅利安"], state.Roster.Bought);
        Assert.False(state.PublishPurchases(8));

        var pool = new DeployPoolState();
        var ownership = new DeployOwnership(pool);
        var events = new List<string>();
        var frames = new Queue<(byte[] Image, long Tick)>([(before, 100), (before, 300), (selecting, 500),
            (paid, 3600), (followUp, 4000), (followUp, 4200)]);
        long tick = 0;
        using var scanner = new OcrScannerService(() =>
        {
            var next = frames.Dequeue();
            tick = next.Tick;
            return next.Image;
        }, new GarrisonOcrStrategy(), reader, fixture.Engine, new(), fixture.Names)
        {
            CaptureTick = () => tick, AutomaticPurchaseTracking = true, EconomyReader = hud,
            PurchaseTargets = () => new HashSet<string> { "卡涅利安" }
        };
        int changes = 0;
        scanner.PurchasesDetected += (names, _, _) =>
        {
            events.AddRange(names);
            foreach (var name in names)
                if (ownership.Purchase(name, scanner.LastPurchase.OfferedAt, scanner.LastPurchase.Round)) changes++;
        };
        for (int i = 0; i < 3; i++) await scanner.ScanNowAsync();
        Assert.Empty(events);
        await scanner.ScanNowAsync();
        Assert.Equal(["卡涅利安"], events);
        Assert.Equal(8, scanner.LastPurchase.Round);
        await scanner.ScanNowAsync();
        Assert.Empty(frames);
        Assert.Single(events);
        Assert.Equal(1, changes);
        Assert.Equal(1, pool.CountOf("卡涅利安"));
    }

    private sealed class CountingOcr(IOcrEngine engine) : IOcrEngine
    {
        public int Calls;
        public int TitleCalls, ShopProbes;
        public int MaximumActive;
        private int _active;
        private async Task<T> Count<T>(Func<Task<T>> read)
        {
            Interlocked.Increment(ref Calls);
            var active = Interlocked.Increment(ref _active);
            MaximumActive = Math.Max(MaximumActive, active);
            try { return await read(); }
            finally { Interlocked.Decrement(ref _active); }
        }
        public Task<IReadOnlyList<OcrTextResult>> RecognizeRegionAsync(byte[] bytes, int x, int y, int width, int height)
        {
            if ((x, y, width, height) == (480, 0, 960, 108)) Interlocked.Increment(ref TitleCalls);
            if ((width, height) == (672, 270)) Interlocked.Increment(ref ShopProbes);
            return Count(() => engine.RecognizeRegionAsync(bytes, x, y, width, height));
        }
        public Task<IReadOnlyList<OcrTextResult>> RecognizeLineAsync(byte[] bytes, int x, int y, int width, int height)
            => Count(() => engine.RecognizeLineAsync(bytes, x, y, width, height));
        public Task<string?> FindCandidateInRegionAsync(byte[] bytes, int x, int y, int width, int height, IReadOnlyList<string> candidates)
            => Count(() => engine.FindCandidateInRegionAsync(bytes, x, y, width, height, candidates));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleLetterOperatorMustBeOnTheNameRow(bool realOperator)
    {
        using var bitmap = new Bitmap(1920, 1080);
        using var stream = new MemoryStream(); bitmap.Save(stream, ImageFormat.Png);
        OcrTextResult[] texts = [new("甲", (1300, 390, 60, 40)), new("乙", (1800, 390, 60, 40)),
            new("W", (1000, realOperator ? 390 : 450, 60, 40)), new("收起", (3500, 370, 160, 60))];
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] b, int x, int y, int w, int h) => Task.FromResult(SimulatedShopRegion(texts, b, x, y, w, h)));
        var reader = new ShopReader(ocr.Object, ["甲", "乙", "W"]);
        var cards = await reader.ReadAsync(stream.ToArray(), 1920, 1080, ["甲", "乙", "W"]);
        cards.Select(c => c.Name).Should().BeEquivalentTo(realOperator ? ["甲", "乙", "W"] : new[] { "甲", "乙" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshControlAtTheRightOfFiveCardsIsNotAnOperator(bool detectSlots)
    {
        using var frame = new Bitmap(1920, 1080, PixelFormat.Format24bppRgb);
        if (detectSlots)
        {
            using var graphics = Graphics.FromImage(frame);
            for (int x = 440; x <= 1650; x += 242)
                graphics.FillRectangle(Brushes.White, x, 830, 3, 112);
            graphics.FillRectangle(Brushes.White, 440, 974, 1210, 4);
        }

        string[] names = ["灰喉", "宴", "伺夜", "拜松", "地灵"];
        var words = names.Select((name, i) => new OcrTextResult(name, (944 + i * 484, 390, 56, 56))).ToArray();
        OcrTextResult[] controls = [new("山", (3216, 390, 56, 56)), new("收起", (3468, 370, 200, 76))];
        if (detectSlots) controls = [.. controls, new("左", (420, 390, 56, 56))];
        var ocr = new Mock<IOcrEngine>();
        int passes = 0;
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] b, int x, int y, int w, int h) =>
            {
                if (x == 0 && ImageBytes.GetDimensions(b).Width == 3840) passes++;
                return Task.FromResult(SimulatedShopRegion([.. (passes == 1 ? words[..^1] : words), .. controls], b, x, y, w, h));
            });
        var catalogue = names.Concat(["山", "左"]).ToArray();
        var reader = new ShopReader(ocr.Object, catalogue) { Theme = GameShopTheme.Closure };

        var cards = await reader.ReadAsync(ImageBytes.Encode(frame), 1920, 1080, catalogue);

        cards.Select(c => c.Name).Should().Equal(names);
        Assert.Equal(2, passes);
    }

    [Theory]
    [InlineData("shop-tier2-color.png", GameShopTheme.Closure)]
    [InlineData("shop-frontier-tier1-color.png", GameShopTheme.Ursus)]
    [InlineData("shop-terminal-tier1-color.png", GameShopTheme.Terminal)]
    public async Task CompleteFirstPassUsesBoundedNameSegments(string file, GameShopTheme theme)
    {
        var ocr = ForwardingEngine();
        var reader = new ShopReader(ocr.Object, fixture.Names) { Theme = theme };
        var bytes = File.ReadAllBytes(fixture.Sample(file));
        var cards = await reader.ReadAsync(bytes, 1920, 1080, fixture.Names);
        cards.Should().NotBeEmpty();
        Assert.DoesNotContain("增强识别", reader.DiagnosticText);
        Assert.All(ocr.Invocations, call => Assert.InRange((int)call.Arguments[3], 1, 1280));
        var largest = ocr.Invocations.MaxBy(call => (int)call.Arguments[3] * (int)call.Arguments[4])!.Arguments;
        using var native = new MaaFramework.Binding.Buffers.MaaImageBuffer();
        Assert.True(ImageBytes.TrySetRecognitionImage(native, (byte[])largest[0],
            new Rectangle((int)largest[1], (int)largest[2], (int)largest[3], (int)largest[4]), out _, out _));
        Assert.True(native.TryGetRawData(out _, out var w, out var h, out _));
        Assert.Equal(((int)largest[3], (int)largest[4]), (w, h));
        Assert.InRange(w * h, 1, 3840 * 540 / 6);
        output.WriteLine($"Largest native input: {w}x{h} ({3840d * 540 / (w * h):F1}x smaller area)");
    }

    [Fact]
    public async Task FirstPassMissingAnOccupiedSlotStillRunsRecovery()
    {
        var ocr = ForwardingEngine();
        var passes = 0;
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns(async (byte[] bytes, int x, int y, int w, int h) =>
            {
                var texts = await fixture.Engine.RecognizeRegionAsync(bytes, x, y, w, h);
                if (x == 0 && ImageBytes.GetDimensions(bytes).Width == 3840) passes++;
                return passes == 1 ? texts.Where(t => !t.Text.Contains("慕斯")).ToArray() : texts;
            });
        var reader = new ShopReader(ocr.Object, fixture.Names) { Theme = GameShopTheme.Terminal };
        var cards = await reader.ReadAsync(File.ReadAllBytes(fixture.Sample("shop-terminal-tier1-color.png")), 1920, 1080, fixture.Names);
        cards.Select(c => c.Name).Should().Equal("虹彩活血饮料", "卡达", "慕斯", "角峰");
        passes.Should().BeGreaterThanOrEqualTo(2);
    }

    [Theory]
    [InlineData("shop-tier2-color.png", GameShopTheme.Closure)]
    [InlineData("shop-frontier-tier1-color.png", GameShopTheme.Ursus)]
    [InlineData("shop-terminal-tier1-color.png", GameShopTheme.Terminal)]
    public async Task LightweightRecheckRereadsDynamicNamesAndRejectsRefreshesAndMissingControl(string file, GameShopTheme theme)
    {
        var ocr = ForwardingEngine();
        var reader = new ShopReader(ocr.Object, fixture.Names) { Theme = theme };
        var bytes = File.ReadAllBytes(fixture.Sample(file));
        var cards = await reader.ReadAsync(bytes, 1920, 1080, fixture.Names);
        ocr.Invocations.Clear();
        (await reader.IsSameOpenShopAsync(bytes, bytes, cards)).Should().BeTrue();
        ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.Is<int>(w => w < 300), It.Is<int>(h => h < 160)), Times.Once);
        ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        using var stream = new MemoryStream(bytes);
        using var changed = new Bitmap(stream);
        var card = cards[0];
        int x = (int)(card.OcrRegion.X * 1920) - 2, y = (int)(card.OcrRegion.Y * 1080) + 2;
        var old = changed.GetPixel(x, y);
        changed.SetPixel(x, y, Color.FromArgb(255 - old.R, 255 - old.G, 255 - old.B));
        using var output = new MemoryStream(); changed.Save(output, ImageFormat.Png);
        ocr.Invocations.Clear();
        (await reader.IsSameOpenShopAsync(bytes, output.ToArray(), cards)).Should().BeTrue("background animation must not reject a still-identical name");
        ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Exactly(2));
        ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        (await reader.IsSameOpenShopAsync(bytes, bytes, [])).Should().BeFalse("an empty whole shop may be a refresh transition");
        var replacement = cards[1];
        using (var original = new Bitmap(new MemoryStream(bytes)))
        using (var graphics = Graphics.FromImage(changed))
        {
            var target = new Rectangle((int)(card.OcrRegion.X * 1920), (int)(card.OcrRegion.Y * 1080),
                (int)Math.Ceiling(card.OcrRegion.Width * 1920), (int)Math.Ceiling(card.OcrRegion.Height * 1080));
            graphics.FillRectangle(Brushes.White, target);
            graphics.DrawImage(original, target.X, target.Y, new Rectangle((int)(replacement.OcrRegion.X * 1920),
                (int)(replacement.OcrRegion.Y * 1080), (int)Math.Ceiling(replacement.OcrRegion.Width * 1920),
                (int)Math.Ceiling(replacement.OcrRegion.Height * 1080)), GraphicsUnit.Pixel);
        }
        output.SetLength(0); changed.Save(output, ImageFormat.Png);
        (await reader.IsSameOpenShopAsync(bytes, output.ToArray(), cards)).Should().BeFalse("a new identity at the same position is a refresh");
        using (var graphics = Graphics.FromImage(changed)) graphics.FillRectangle(Brushes.Black, 1680, 790, 240, 290);
        // The missing shop control must reject the frame even before changed names are read.
        changed.SetPixel(x, y, old); output.SetLength(0); changed.Save(output, ImageFormat.Png);
        (await reader.IsSameOpenShopAsync(bytes, output.ToArray(), cards)).Should().BeFalse();
    }

    private Mock<IOcrEngine> ForwardingEngine()
    {
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] image, int x, int y, int w, int h) => fixture.Engine.RecognizeRegionAsync(image, x, y, w, h));
        ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] image, int x, int y, int w, int h) => fixture.Engine.RecognizeLineAsync(image, x, y, w, h));
        return ocr;
    }

    [Theory]
    [InlineData("shop-frontier-tier1-color.png", GameShopTheme.Ursus)]
    [InlineData("shop-terminal-tier1-color.png", GameShopTheme.Terminal)]
    public async Task LightweightRecheckSupportsSmallCapturesAndRejectsResolutionChanges(string file, GameShopTheme theme)
    {
        using var original = new Bitmap(fixture.Sample(file));
        using var small = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(small))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(original, new Rectangle(0, 0, 1280, 720));
        }
        using var stream = new MemoryStream(); small.Save(stream, ImageFormat.Png);
        var bytes = stream.ToArray();
        var reader = new ShopReader(fixture.Engine, fixture.Names) { Theme = theme };
        var cards = await reader.ReadAsync(bytes, 1280, 720, fixture.Names);
        (await reader.IsSameOpenShopAsync(bytes, bytes, cards)).Should().BeTrue();
        (await reader.IsSameOpenShopAsync(bytes, File.ReadAllBytes(fixture.Sample(file)), cards)).Should().BeFalse();
    }

    [Theory]
    [InlineData("shop-terminal-tier1-color.png")]
    [InlineData("shop-terminal-tier4-frozen-gray.png")]
    [InlineData("shop-frontier-tier2-frozen-gray.png")]
    [InlineData("shop-tier6-frozen.png")]
    public async Task ExistingDarkAndFrozenCardsAreNotEmptyPurchaseSlots(string file)
    {
        fixture.SelectTheme(file);
        var bytes = File.ReadAllBytes(fixture.Sample(file));
        var cards = await fixture.Reader.ReadAsync(bytes, 1920, 1080, fixture.Names);
        fixture.Reader.IsShopOpen.Should().BeTrue();
        using var bitmap = new Bitmap(fixture.Sample(file));
        cards.Should().NotBeEmpty();
        foreach (var card in cards)
            ShopPurchaseDetector.IsEmpty(bitmap, card).Should().BeFalse($"{file}: {card.Name} is visibly still on sale");
    }

    // These run the real bundled PaddleOCR models against anonymized client crops.
    [Theory]
    [InlineData("shop-tier2-color.png", "聚合急救箱|渡桥|杰克|陨星|艾丝黛尔")]
    [InlineData("shop-tier4-gray.png", "卫戍推荐信|摆渡人|Miss.Christine|奥斯塔|空弦|山")]
    [InlineData("shop-tier6-frozen.png", "奥斯塔|拉普兰德|斥罪|鸿雪")]
    [InlineData("shop-tier6-glow-a.png", "突袭手雷|可露希尔|奥斯塔|拉普兰德|斥罪|鸿雪")]
    [InlineData("shop-tier6-glow-b.png", "突袭手雷|可露希尔|奥斯塔|拉普兰德|斥罪|鸿雪")]
    [InlineData("shop-tier6-frozen-gray-glow.png", "护盾无人机|奥斯塔|水灯心|忍冬|鸿雪|空弦")]
    [InlineData("shop-frontier-tier1-color.png", "坚守盾牌|野鬃|角峰|褐果")]
    [InlineData("shop-frontier-tier2-glow.png", "紧急调度券|承曦格雷伊|幽灵鲨|角峰|慕斯")]
    [InlineData("shop-frontier-tier2-frozen-gray.png", "卫戍推荐信|砾|哈洛德|雪猎|云迹")]
    [InlineData("shop-frontier-tier4-gray-glow.png", "伊比利亚骨刺刀|卡涅利安|极光|艾雅法拉|瑕光|云迹")]
    [InlineData("shop-terminal-tier1-color.png", "虹彩活血饮料|卡达|慕斯|角峰")]
    [InlineData("shop-terminal-tier2-duplicates.png", "源石溶剂|地灵|陨星|褐果|地灵")]
    [InlineData("shop-terminal-tier4-gray.png", "随身身份牌|斯卡蒂|深巡|复奏|风絮|耶拉")]
    [InlineData("shop-terminal-tier4-frozen-gray.png", "随身身份牌|斯卡蒂|深巡|复奏|风絮|耶拉")]
    public async Task RealShopSamples_ReadEquipmentAndOperators(string file, string expected)
    {
        fixture.SelectTheme(file);
        var items = await fixture.Reader.ReadAsync(File.ReadAllBytes(fixture.Sample(file)), 1920, 1080, fixture.Names);
        items.Select(i => i.Name).Should().Equal(expected.Split('|'));
        items.Select(i => i.Id).Should().OnlyHaveUniqueItems();
        items.Should().OnlyContain(i => i.OcrRegion.Y > .91 && i.OcrRegion.Y < .97
            && i.OcrRegion.X >= 0 && i.OcrRegion.X + i.OcrRegion.Width <= 1);
        if (file == "shop-tier6-frozen.png")
            items[0].OcrRegion.X.Should().BeGreaterThan(.40, "two sold slots must not shift the remaining names left");
        if (file.StartsWith("shop-frontier-", StringComparison.Ordinal) || file.StartsWith("shop-terminal-", StringComparison.Ordinal))
            for (int i = 0; i < items.Count; i++)
            {
                double left = 360 + (6 - items.Count + i) * 220;
                ((items[i].OcrRegion.X + items[i].OcrRegion.Width / 2) * 1920)
                    .Should().BeInRange(left, left + 220, "each marker must stay on its own card");
            }
    }

    [Theory]
    [InlineData("shop-tier6-glow-a.png", "突袭手雷|可露希尔|奥斯塔|拉普兰德|斥罪|鸿雪", 1280, 720, 0)]
    [InlineData("shop-tier6-glow-a.png", "突袭手雷|可露希尔|奥斯塔|拉普兰德|斥罪|鸿雪", 2560, 1080, 320)]
    [InlineData("shop-frontier-tier1-color.png", "坚守盾牌|野鬃|角峰|褐果", 1280, 720, 0)]
    [InlineData("shop-frontier-tier2-frozen-gray.png", "卫戍推荐信|砾|哈洛德|雪猎|云迹", 1280, 720, 0)]
    [InlineData("shop-frontier-tier2-frozen-gray.png", "卫戍推荐信|砾|哈洛德|雪猎|云迹", 2560, 1080, 320)]
    [InlineData("shop-terminal-tier4-frozen-gray.png", "随身身份牌|斯卡蒂|深巡|复奏|风絮|耶拉", 1280, 720, 0)]
    [InlineData("shop-terminal-tier4-frozen-gray.png", "随身身份牌|斯卡蒂|深巡|复奏|风絮|耶拉", 2560, 1080, 320)]
    public async Task SyntheticResizeAndLetterbox_KeepNamePositions(string file, string expected, int width, int height, int padding)
    {
        fixture.SelectTheme(file);
        using var source = new Bitmap(fixture.Sample(file));
        using var resized = new Bitmap(width, height);
        using (var g = Graphics.FromImage(resized))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(padding, 0, width - 2 * padding, height));
        }
        using var stream = new MemoryStream();
        resized.Save(stream, ImageFormat.Png);
        var items = await fixture.Reader.ReadAsync(stream.ToArray(), width, height, fixture.Names);
        items.Select(i => i.Name).Should().Equal(expected.Split('|'));
        double left = 360 + (6 - items.Count) * 220;
        ((items[0].OcrRegion.X + items[0].OcrRegion.Width / 2) * width)
            .Should().BeInRange(padding + left * height / 1080, padding + (left + 220) * height / 1080);
    }

    [Fact]
    public async Task SyntheticDuplicateCards_KeepTwoMarkersAfterMergingNameBands()
    {
        fixture.SelectTheme("shop-frontier-tier2-glow.png");
        using var original = new Bitmap(fixture.Sample("shop-frontier-tier2-glow.png"));
        using var shop = (Bitmap)original.Clone();
        using (var graphics = Graphics.FromImage(shop))
            graphics.DrawImage(original, new Rectangle(1020, 800, 220, 280), 1240, 800, 220, 280, GraphicsUnit.Pixel);
        using var stream = new MemoryStream();
        shop.Save(stream, ImageFormat.Png);
        var items = await fixture.Reader.ReadAsync(stream.ToArray(), 1920, 1080, ["角峰"]);
        items.Select(i => i.Id).Should().Equal("角峰@0", "角峰@1");
        (items[1].OcrRegion.X - items[0].OcrRegion.X).Should().BeGreaterThan(.08);
    }

    [Theory]
    [InlineData("shop-terminal-tier1-color.png")]
    [InlineData("shop-frontier-tier1-color.png")]
    [InlineData("shop-tier2-color.png")]
    public async Task NameStripWithoutShopControl_DoesNotProduceMarkers(string file)
    {
        fixture.SelectTheme(file);
        using var shop = new Bitmap(fixture.Sample(file));
        using (var graphics = Graphics.FromImage(shop))
            graphics.FillRectangle(Brushes.Black, 1680, 790, 240, 290);
        using var stream = new MemoryStream();
        shop.Save(stream, ImageFormat.Png);
        (await fixture.Reader.ReadAsync(stream.ToArray(), 1920, 1080, fixture.Names)).Should().BeEmpty();
    }

    [Fact]
    public async Task SyntheticTier1_FourSlots_AreNotTreatedAsFive()
    {
        fixture.SelectTheme("shop-tier2-color.png");
        using var source = new Bitmap(fixture.Sample("shop-tier2-color.png"));
        using var fourSlots = new Bitmap(1920, 1080);
        using (var g = Graphics.FromImage(fourSlots))
        {
            g.Clear(Color.Black);
            g.DrawImage(source, new Rectangle(1700, 990, 220, 50), 1700, 990, 220, 50, GraphicsUnit.Pixel);
            for (int slot = 0; slot < 4; slot++)
                g.DrawImage(source, new Rectangle(795 + slot * 220, 990, 220, 50),
                    575 + slot * 220, 990, 220, 50, GraphicsUnit.Pixel);
        }
        using var stream = new MemoryStream();
        fourSlots.Save(stream, ImageFormat.Png);
        var items = await fixture.Reader.ReadAsync(stream.ToArray(), 1920, 1080, fixture.Names);
        items.Select(i => i.Name).Should().Equal("聚合急救箱", "渡桥", "杰克", "陨星");
    }

    [Fact]
    public void Match_DuplicateNamesHaveSeparateStableIds()
    {
        var reader = new ShopReader(Mock.Of<IOcrEngine>(), ["奥斯塔"]);
        var items = reader.Match([
            new("奥斯塔", (1200, 390, 100, 40)),
            new("奥斯塔", (1640, 390, 100, 40)),
            new("收起", (3500, 370, 160, 60))], 1920, 1080, 810, ["奥斯塔"]);
        items.Should().HaveCount(2);
        items.Select(i => i.Id).Should().OnlyHaveUniqueItems();
        items[1].OcrRegion.X.Should().BeGreaterThan(items[0].OcrRegion.X);
    }

    [Fact]
    public void Match_UntrackedLongerEquipmentDoesNotMatchTrackedSuffix()
    {
        var reader = new ShopReader(Mock.Of<IOcrEngine>(), ["维式重锤", "终极维式重锤"]);
        OcrTextResult[] texts = [new("品终极维式重锤", (740, 390, 220, 40)),
            new("收起", (3500, 370, 160, 60))];
        reader.Match(texts, 1920, 1080, 810, ["维式重锤"]).Should().BeEmpty();
        reader.Match(texts, 1920, 1080, 810, ["维式重锤", "终极维式重锤"])
            .Select(i => i.Name).Should().Equal("终极维式重锤");
    }

    [Fact]
    public void Match_ClosedShopHasNoMarkers()
    {
        var reader = new ShopReader(Mock.Of<IOcrEngine>(), ["山"]);
        reader.Match([new("山", (740, 390, 30, 40))], 1920, 1080, 810, ["山"]).Should().BeEmpty();
    }
}

public sealed class ShopReaderFixture : IDisposable
{
    private readonly MaaOcrEngine _engine = new(Path.Combine(AppContext.BaseDirectory, "data"));
    public MaaOcrEngine Engine => _engine;
    public IReadOnlyList<string> Names { get; }
    public ShopReader Reader { get; }
    public void SelectTheme(string file) => Reader.Theme = file.StartsWith("shop-terminal-", StringComparison.Ordinal)
        ? GameShopTheme.Terminal : file.StartsWith("shop-frontier-", StringComparison.Ordinal) ? GameShopTheme.Ursus : GameShopTheme.Closure;
    public string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "TestData", file);

    public ShopReaderFixture()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        Names = store.LoadOperatorsAsync().GetAwaiter().GetResult().Select(o => o.Name)
            .Concat(store.LoadEquipmentAsync().GetAwaiter().GetResult().Equipment.Select(e => e.Name)).Distinct().ToList();
        Reader = new ShopReader(_engine, Names);
    }

    public void Dispose() => _engine.Dispose();
}
