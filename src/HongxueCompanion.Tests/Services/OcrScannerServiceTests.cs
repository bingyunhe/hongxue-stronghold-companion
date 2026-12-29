using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.GameState;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;
using Moq;

namespace HongxueCompanion.Tests.Services;

public class OcrScannerServiceTests
{
    [Theory]
    [InlineData(100, 155)]
    [InlineData(126, 205)]
    public void MovingBossBoardControlsRequireIndependentEvidence(int background, int ink)
    {
        using var frame = new Bitmap(1280, 720);
        using var g = Graphics.FromImage(frame);
        (bool Shop, bool Spectating) Read() => BoardRecognizer.BoardControls(BmpPixels.TryRead(ImageBytes.Encode(frame))!);
        Assert.Equal((false, false), Read());
        using var bar = new SolidBrush(Color.FromArgb(background, background, background));
        using var eye = new SolidBrush(Color.FromArgb(ink, ink, ink));
        g.FillRectangle(bar, 481, 596, 318, 40);
        g.FillEllipse(eye, 500, 608, 30, 16);
        Assert.Equal((false, false), Read());
        g.FillRectangle(Brushes.White, 20, 136, 75, 75);
        g.FillRectangle(Brushes.Black, 40, 157, 30, 6);
        g.FillRectangle(Brushes.Black, 47, 171, 22, 6);
        Assert.Equal((false, true), Read());
        g.FillRectangle(Brushes.White, 1133, 633, 20, 43);
        Assert.Equal((false, false), Read());
        g.FillRectangle(Brushes.Black, 0, 100, 900, 620);
        Assert.Equal((true, false), Read());
    }

    internal static bool TimerEnabled(OcrScannerService scanner, string field) =>
        ((System.Timers.Timer)typeof(OcrScannerService).GetField(field,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(scanner)!).Enabled;

    [Fact]
    public async Task RecognitionOffStopsAllProducersAndKeepsManualInformationAvailable()
    {
        int captures = 0;
        byte[]? Capture() { captures++; return null; }
        using var scanner = new OcrScannerService(Capture, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []),
            _ocr.Object, new(), [], intervalMs: 60000)
        {
            CaptureEnemyPanelFrame = Capture, AutomaticRoundEnemies = true, AutomaticPurchaseTracking = true
        };
        Assert.True(scanner.AutoRecognitionEnabled);
        scanner.Start();
        Assert.True(TimerEnabled(scanner, "_scanTimer"));
        Assert.True(TimerEnabled(scanner, "_panelProbeTimer"));
        scanner.AutoRecognitionEnabled = false;
        scanner.Start();
        await scanner.ScanAsync(periodic: true);
        await scanner.ScanNowAsync();
        scanner.ProbeBusyRound();
        scanner.SampleOpenShop();
        Assert.False(TimerEnabled(scanner, "_scanTimer"));
        Assert.False(TimerEnabled(scanner, "_panelProbeTimer"));
        Assert.False(TimerEnabled(scanner, "_shopFrameTimer"));
        Assert.Equal(0, captures);
        int recorded = 0;
        Assert.True(await scanner.RecordInformationFromSceneAsync(() => Task.FromResult(Capture()),
            () => throw new InvalidOperationException(), () => Task.FromResult(++recorded == 1)));
        Assert.Equal(1, captures);
        Assert.Equal(1, recorded);
        Assert.False(TimerEnabled(scanner, "_scanTimer"));

        scanner.AutoRecognitionEnabled = true;
        Assert.True(TimerEnabled(scanner, "_scanTimer"));
        Assert.True(TimerEnabled(scanner, "_panelProbeTimer"));
        Assert.True(scanner.AutomaticPurchaseTracking && scanner.AutomaticRoundEnemies);
        await scanner.ScanAsync(periodic: true);
        Assert.Equal(2, captures);
    }

    [Fact]
    public async Task DisablingDuringCaptureDiscardsTheFrameAndDoesNotScheduleAnother()
    {
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int captures = 0;
        using var scanner = new OcrScannerService(() =>
        {
            Interlocked.Increment(ref captures);
            captured.SetResult();
            release.Wait(TimeSpan.FromSeconds(5));
            return _screenshot;
        }, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []), _ocr.Object, new(), [], intervalMs: 60000);
        scanner.Start();
        var scanning = scanner.ScanNowAsync();
        await captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scanner.AutoRecognitionEnabled = false;
        release.Set();
        await scanning;
        await scanner.ScanAsync(periodic: true);
        Assert.Equal(1, captures);
        Assert.Empty(_ocr.Invocations);
        Assert.False(TimerEnabled(scanner, "_scanTimer"));
    }

    // Instrument the collections at the actual candidate loops, including boss and overlay searches.
    private sealed class MapCandidates(IEnumerable<GarrisonMap> maps) : List<GarrisonMap>(maps), IReadOnlyList<GarrisonMap>
    {
        public int Searches { get; private set; }
        IEnumerator<GarrisonMap> IEnumerable<GarrisonMap>.GetEnumerator()
        {
            Searches++;
            return GetEnumerator();
        }
    }

    private sealed class Fingerprints(GarrisonBoardData data)
        : Dictionary<string, IReadOnlyDictionary<BoardCamera, byte[][]>>(data.Fingerprints),
          IReadOnlyDictionary<string, IReadOnlyDictionary<BoardCamera, byte[][]>>
    {
        public int Searches { get; private set; }
        IEnumerator<KeyValuePair<string, IReadOnlyDictionary<BoardCamera, byte[][]>>>
            IEnumerable<KeyValuePair<string, IReadOnlyDictionary<BoardCamera, byte[][]>>>.GetEnumerator()
        {
            Searches++;
            return GetEnumerator();
        }
    }

    internal sealed class BoardSearchProbe(GarrisonBoardData data)
    {
        private readonly MapCandidates _maps = new(data.Maps);
        private readonly Fingerprints _prints = new(data);
        public int Searches => _maps.Searches + _prints.Searches;
        public BoardRecognizer Reader() => new(new GarrisonBoardData
        {
            Maps = _maps, Fingerprints = _prints, Cameras = data.Cameras, Bench = data.Bench
        });
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(GameCaptureSource.Pc)]
    [InlineData(GameCaptureSource.Adb)]
    public async Task ConfirmedMapSurvivesMissesPanelsAndNewViewsWithoutSearching(GameCaptureSource source)
    {
        var data = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var probe = new BoardSearchProbe(data);
        var directory = Path.Combine(AppContext.BaseDirectory, "TestData");
        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(directory, name));
        var steel = Load("shop-round1-multiplayer-1449x815.png");
        byte[]? frame = steel;
        using var first = new GameConnectionService(new() { Source = source }, 0, _ => [], findPcWindow: () => 0);
        using var next = new GameConnectionService(new() { Source = source }, 0, _ => [], findPcWindow: () => 0);
        var connection = first;
        long tick = 0;
        int windows = 0, clicks = 0;
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []),
            _ocr.Object, new(), [], getConnection: () => connection)
        {
            BoardRecognizer = probe.Reader(), CaptureTick = () => tick, EconomyReader = new(_ocr.Object),
            CaptureBoardWindow = _ => { windows++; return ImageBytes.ToBmp(steel); },
            RoundEnemyReader = new(_ocr.Object),
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        async Task Scan(byte[]? bytes)
        {
            frame = bytes;
            tick += 6500;
            await scanner.ScanAsync(periodic: true);
        }

        await Scan(steel);
        Assert.Null(scanner.ConfirmedMap);
        Assert.Null(scanner.CurrentBoard);
        Assert.True(probe.Searches > 0);
        await Scan(steel);
        Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        var searches = probe.Searches;
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        foreach (int round in new[] { 8, 9 })
        {
            tracker.Observe(new(round, null, null, false, "规程等级10", true), confirmRound: true);
            Assert.Equal(round, scanner.CurrentEconomy?.Round);
            scanner.AutomaticPurchaseTracking = round == 8;
            await Scan(steel);
            Assert.Equal("desert_steel", scanner.CurrentBoard?.Map.Id);
        }
        scanner.AutomaticRoundEnemies = true;
        foreach (var lost in new byte[]?[] { null, null, null, null, null, _screenshot, Load("info-ingame-1920x1080.png"),
            Load("palace-round8-enemy-panel.png"), Load("Board/short-field-r3.png"), Load("shop-terminal-ui100-2000x1125.png") })
        {
            await Scan(lost);
            Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
            Assert.Null(scanner.CurrentBoard);
        }
        Assert.Equal(0, clicks);
        scanner.AutomaticRoundEnemies = false;
        Assert.Equal(source == GameCaptureSource.Pc, windows > 0);
        await Scan(steel);
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        scanner.SetBanScreenDetectionPaused(true);
        await Scan(steel);
        Assert.Null(scanner.CurrentBoard);
        scanner.SetBanScreenDetectionPaused(false);
        await Scan(steel);
        Assert.Equal("desert_steel", scanner.CurrentBoard?.Map.Id);
        Assert.Equal(searches, probe.Searches);
        Console.WriteLine($"{source} discovery={searches}, after confirmation={probe.Searches-searches}, window reads={windows}");

        connection = next;
        await Scan(Load("Board/palace-field-r3.png"));
        Assert.Null(scanner.ConfirmedMap);
        Assert.Null(scanner.CurrentBoard);
        Assert.True(probe.Searches > searches);
        await Scan(Load("Board/palace-field-r3.png"));
        Assert.Equal("palace", scanner.ConfirmedMap?.Id);
        searches = probe.Searches;
        await Scan(Load("Board/palace-field-r4.png"));
        Assert.Equal(BoardCamera.Collapsed, scanner.CurrentBoard?.Camera);
        await Scan(Load("Board/palace-field-r7.png"));
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        Assert.Equal(searches, probe.Searches);
        scanner.ResetEconomy();
        Assert.Null(scanner.CurrentBoard);
        Assert.Null(scanner.ConfirmedMap);
        await Scan(steel);
        Assert.Null(scanner.ConfirmedMap);
        await Scan(steel);
        Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task LockedViewDebouncesOnlyOrdinaryMisses()
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        byte[] Load(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        var folded = Load("Board/palace-field-r4.png");
        var expanded = Load("Board/palace-field-r7.png");
        var frame = folded;
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, []), _ocr.Object, new(), []) { BoardRecognizer = new(maps) };
        async Task Scan(byte[] image)
        {
            frame = image;
            await scanner.ScanAsync(periodic: true);
        }
        await Scan(folded);
        await Scan(folded);
        Assert.Equal(BoardCamera.Collapsed, scanner.CurrentBoard?.Camera);
        Assert.Null(scanner.CurrentBoard?.Side);
        var changes = new List<BoardCamera?>();
        scanner.BoardChanged += board => changes.Add(board?.Camera);
        await Scan(_screenshot);
        Assert.Equal(BoardCamera.Collapsed, scanner.CurrentBoard?.Camera);
        await Scan(expanded);
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        await Scan(_screenshot);
        await Scan(expanded);
        await Scan(_screenshot);
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        Assert.Equal([BoardCamera.Expanded], changes);
        await Scan(_screenshot);
        Assert.Null(scanner.CurrentBoard);
        Assert.Equal([BoardCamera.Expanded, null], changes);
        foreach (var page in new[] { "palace-round8-enemy-panel.png", "info-ingame-1920x1080.png" })
        {
            await Scan(folded);
            Assert.Equal(BoardCamera.Collapsed, scanner.CurrentBoard?.Camera);
            await Scan(Load(page));
            Assert.Null(scanner.CurrentBoard);
            Assert.Equal("palace", scanner.ConfirmedMap?.Id);
        }
        await Scan(expanded);
        Assert.NotNull(scanner.CurrentBoard);
        scanner.SetBanScreenDetectionPaused(true);
        Assert.Null(scanner.CurrentBoard);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task BufferedShopUsesOnlyFreshBoardsCapturedAfterMarkerActions()
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        byte[] Load(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        var expanded = Load("Board/palace-field-r7.png");
        var folded = Load("Board/palace-field-r4.png");
        var panel = Load("palace-round8-enemy-panel.png");
        var frame = expanded;
        using var connection = new GameConnectionService(new()
        {
            Source = GameCaptureSource.Adb, Emulator = EmulatorKind.MuMu, PreferMuMuEnhancedCapture = true,
            AdbPath = typeof(OcrScannerServiceTests).Assembly.Location, AdbSerial = "replay"
        }, IntPtr.Zero, _ => [new(0, null, "com.hypergryph.arknights", true)],
            (_, _, _) => (new MuMuCaptureConfig("replay", 0, null), ""),
            (_, _, _, _, _) => new StubGameAdbController(() => new([1], 1280, 720, 20)));
        Assert.NotNull(await connection.CaptureForConnectionTestAsync(1280));
        Assert.True(connection.IsUsingMuMuEnhancedCapture);
        _ocr.Setup(o => o.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        long now = 100;
        int captures = 0;
        var shop = new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure };
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            shop, _ocr.Object, new(), _names,
            getConnection: () => connection)
        {
            BoardRecognizer = new(maps), CaptureTick = () => now, AutomaticPurchaseTracking = true,
            ShowPlacementOverlay = true
        };
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        var locked = scanner.CurrentBoard;
        Assert.Equal(BoardCamera.Expanded, locked?.Camera);
        void Sample(byte[] image)
        {
            Assert.True(shop.IsShopOpen, shop.DiagnosticText);
            int before = captures;
            now += 200;
            frame = image;
            scanner.SampleOpenShop();
            Assert.Equal(before + 1, captures);
        }
        async Task Consume(int age = 94)
        {
            now += age;
            int before = captures;
            await scanner.ScanAsync(periodic: true);
            Assert.Equal(before, captures);
        }
        async Task Hide()
        {
            await scanner.RecordInformationFromSceneAsync(() => Task.FromResult<byte[]?>(null),
                () => Task.FromResult<byte[]?>(null), () => Task.FromResult(true));
            Assert.True(scanner.BoardMarkersHidden);
        }
        for (int i = 0; i < 5; i++)
        {
            Sample(expanded);
            await Consume();
            Assert.Same(locked, scanner.CurrentBoard);
        }
        Sample(expanded);
        await Hide();
        await Consume();
        Assert.True(scanner.BoardMarkersHidden);
        using (scanner.HideBoardMarkers()) Sample(expanded);
        await Consume();
        Assert.True(scanner.BoardMarkersHidden);
        Sample(folded);
        await Consume(351);
        Assert.Same(locked, scanner.CurrentBoard);
        Assert.True(scanner.BoardMarkersHidden);
        now += 200;
        scanner.EnqueueShopFrame(new(folded, now, connection.CaptureRevision, scanner.RunRevision, [], DuringManual: true));
        await Consume();
        Assert.Same(locked, scanner.CurrentBoard);
        Assert.True(scanner.BoardMarkersHidden);
        Sample(panel);
        await Consume(351);
        Assert.Same(locked, scanner.CurrentBoard);
        Sample(panel);
        await Consume();
        Assert.Null(scanner.CurrentBoard);
        Assert.True(scanner.BoardMarkersHidden);
        Sample(expanded);
        await Consume(350);
        Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        Assert.False(scanner.BoardMarkersHidden);
        Sample(folded);
        await Consume();
        Assert.Equal(BoardCamera.Collapsed, scanner.CurrentBoard?.Camera);
    }

    [Fact]
    public void ManualCorrectionClearsOnlyTheAcceptedSlotBeforePublishingOwnership()
    {
        var tiers = new Dictionary<string, int> { ["蛇屠箱"] = 2, ["卡达"] = 3 };
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, []), _ocr.Object, new(), []) { FieldTiers = tiers };
        var state = new LiveFieldState(tiers);
        var first = new FieldMark(new(2, 6), 2, default, [8, 16], null);
        var second = new FieldMark(new(4, 2), 3, default, [30, 60], null);
        state.Observe("desert_steel", 13, [first, second], 1000);
        var observation = new FieldObservation(scanner.OwnershipContext.Game,
            new(DateTimeOffset.UtcNow.AddMinutes(-1), "测试棋盘", []), "desert_steel", 13, state.Roster.Units, [])
        {
            RunRevision = scanner.RunRevision, PersonalBoard = true, UncertainSlots = [first.Slot, second.Slot]
        };
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(OcrScannerService).GetField("_liveState", flags)!.SetValue(scanner, state);
        typeof(OcrScannerService).GetField("_fieldObservations", flags)!.SetValue(scanner, new[] { observation });
        var pool = new DeployPoolState { Owned = ["杰克"] };
        var ownership = new DeployOwnership(pool);
        var sent = new List<FieldOwnership>();
        scanner.FieldOwnershipChanged += sent.Add;
        var original = scanner.LiveRoster;
        var target = original.Units.Single(u => u.Mark.Slot == first.Slot);
        Assert.False(scanner.SetLiveIdentity(target, "未知干员"));
        Assert.Same(observation, scanner.LiveRoster.Observations[^1]);
        Assert.True(scanner.SetLiveIdentity(target, "蛇屠箱"));
        Assert.Equal([second.Slot], Assert.Single(sent).Frame.UncertainSlots);
        Assert.Same(sent[0].Frame.Units, sent[0].Units);
        Assert.Null(scanner.ReconcileDisplayedField(original, ownership));
        Assert.True(scanner.ReconcileDisplayedField(scanner.LiveRoster, ownership) is { Pending: > 0, Removed: 0 });
        Assert.True(pool.IsOwned("杰克"));
        var remaining = scanner.LiveRoster.Units.Single(u => u.Mark.Slot == second.Slot);
        Assert.True(scanner.ConfirmMapUnit(scanner.LiveRoster, remaining, "卡达"));
        Assert.Empty(sent[1].Frame.UncertainSlots);
        Assert.Equal((1, 1, 0), scanner.ReconcileDisplayedField(scanner.LiveRoster, ownership));
        Assert.False(pool.IsOwned("杰克"));
        Assert.False(ownership.HasFieldDifference(scanner.LiveRoster.Units));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task BossPreparationSharesCameraBetweenScanningAndManualRoster()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_BOSS_REPLAY") is not { } directory) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        using var ocr = new MaaOcrEngine(data);
        byte[] frame = [];
        foreach (var device in new[] { "模拟器", "桌面端" })
        {
            var probe = new BoardSearchProbe(maps);
            using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
                ocr, new(), [], getConnection: () => connection)
            {
                BoardRecognizer = probe.Reader(), EconomyReader = new(ocr), LiveReader = new(data, maps),
                SaveFieldReview = (_, _) => { }
            };
            var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
            frame = File.ReadAllBytes(Path.Combine(directory, device + "商店展开.png"));
            await scanner.ScanNowAsync();
            Assert.Null(scanner.ConfirmedMap);
            await scanner.ScanNowAsync();
            Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
            int searches = probe.Searches;
            foreach (var (suffix, camera) in new[] { ("展开", BoardCamera.Expanded), ("收起", BoardCamera.Collapsed) })
            {
                frame = File.ReadAllBytes(Path.Combine(directory, device + "商店" + suffix + ".png"));
                var (width, height) = ImageBytes.GetDimensions(frame);
                var hud = await scanner.EconomyReader.ReadPreparationAsync(frame, width, height);
                Assert.True(hud.IsPreparation);
                Assert.Equal(14, hud.Round);
                tracker.Observe(hud, confirmRound: true);
                await scanner.ScanNowAsync();
                Assert.Equal(camera, scanner.CurrentBoard?.Camera);
                Assert.Equal(BoardSide.Left, scanner.CurrentBoard?.Side);
                var summary = await scanner.ReadLiveFieldAsync(ownBoard: true);
                Assert.StartsWith("上场", summary);
                var fresh = scanner.LiveRoster.Observations.Last();
                Assert.Same(frame, fresh.Frame.Image);
                Assert.Contains(camera.ToString(), fresh.Frame.Step);
                Assert.NotEmpty(scanner.LiveRoster.Units);
                Console.WriteLine($"{device} {camera} {summary}");
            }
            tracker.Observe(new(15, null, null, false, "规程等级10", true), confirmRound: true);
            Assert.Equal(15, scanner.CurrentEconomy?.Round);
            frame = File.ReadAllBytes(Path.Combine(directory, device + "商店展开.png"));
            await scanner.ScanNowAsync();
            Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
            Assert.Equal(searches, probe.Searches);
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task ManualFieldReadsCurrentCameraAndRejectsStaleMapSources()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var probe = new BoardSearchProbe(maps);
        byte[] Load(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        var frame = Load("Board/palace-field-r3.png");
        var pc = IntPtr.Zero;
        using var first = new GameConnectionService(new() { Source = GameCaptureSource.Auto }, 0, _ => [],
            findPcWindow: () => pc, findAutoEmulator: settings => new(settings, new(200, "MuMu", 201, EmulatorKind.MuMu)));
        await first.DetectAutoSourceAsync();
        using var next = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var connection = first;
        int ownership = 0;
        Action? duringCapture = null;
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => { duringCapture?.Invoke(); return frame; },
            new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []), _ocr.Object, new(), [], getConnection: () => connection)
        {
            BoardRecognizer = probe.Reader(), EconomyReader = new(_ocr.Object), LiveReader = new(data, maps),
            SaveFieldReview = (_, _) => { }
        };
        scanner.FieldOwnershipChanged += _ => ownership++;
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        Assert.Equal("palace", scanner.ConfirmedMap?.Id);
        int searches = probe.Searches;
        IReadOnlyList<OcrTextResult> header = [new("回合 7", default)];
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(() => header);
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        Assert.Contains("未识别到休整阶段", await scanner.ReadLiveFieldAsync(ownBoard: true));
        header = [new("休整", default)];
        Assert.Contains("未读出回合数", await scanner.ReadLiveFieldAsync(ownBoard: true));
        Assert.Empty(scanner.LiveRoster.Observations);
        header = [new("回合 7", default), new("休整", default)];
        foreach (var (name, camera) in new[] { ("palace-field-r4", "Collapsed"), ("palace-field-r7", "Expanded") })
        {
            frame = Load($"Board/{name}.png");
            Assert.StartsWith("上场", await scanner.ReadLiveFieldAsync());
            var fresh = scanner.LiveRoster.Observations.Last();
            Assert.Same(frame, fresh.Frame.Image);
            Assert.Contains(camera, fresh.Frame.Step);
            Assert.False(fresh.PersonalBoard);
        }
        var last = scanner.LiveRoster.Observations.Last();
        foreach (var file in new[] { "palace-round8-enemy-panel.png", "Board/city-c5-detail-1750.png", "info-ingame-1920x1080.png" })
        {
            frame = Load(file);
            Assert.DoesNotContain("上场", await scanner.ReadLiveFieldAsync(ownBoard: true));
            Assert.Same(last, scanner.LiveRoster.Observations.Last());
        }
        frame = Load("Board/palace-field-r7.png");
        connection = next;
        Assert.Contains("来源已切换", await scanner.ReadLiveFieldAsync(ownBoard: true));
        Assert.Same(last, scanner.LiveRoster.Observations.Last());
        connection = first;
        pc = 100;
        await first.DetectAutoSourceAsync();
        pc = 0;
        await first.DetectAutoSourceAsync();
        Assert.True(first.IsAdb);
        Assert.NotEqual(last.CaptureRevision, first.CaptureRevision);
        Assert.Contains("来源已切换", await scanner.ReadLiveFieldAsync(ownBoard: true));
        Assert.Same(last, scanner.LiveRoster.Observations.Last());
        duringCapture = scanner.ResetEconomy;
        Assert.Contains("未取得", await scanner.ReadLiveFieldAsync(ownBoard: true));
        Assert.Empty(scanner.LiveRoster.Observations);
        Assert.Null(scanner.ConfirmedMap);
        Assert.Equal(0, ownership);
        Assert.Equal(searches, probe.Searches);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task LateCaptureCannotConfirmTheNextRunsMap()
    {
        var data = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Board", "desert_camo_expanded.bmp"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []),
            _ocr.Object, new(), []) { BoardRecognizer = new(data) };
        await scanner.ScanNowAsync();
        _ocr.Setup(e => e.RecognizeRegionAsync(frame, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns(() => { entered.TrySetResult(); return release.Task; });
        var late = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            scanner.ResetEconomy();
        }
        finally
        {
            release.TrySetResult([]);
            await late;
        }
        Assert.Null(scanner.ConfirmedMap);
        await scanner.ScanNowAsync();
        Assert.Null(scanner.ConfirmedMap);
        await scanner.ScanNowAsync();
        Assert.Equal("desert_camo", scanner.ConfirmedMap?.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnimatedBoardChecksHeaderOnlyOnChangeOrDeadlineAndSkipsHiddenTerminal(bool preparation)
    {
        using var image = new Bitmap(1920, 1080);
        long now = 0;
        _shopTexts = [];
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        var frame = ImageBytes.Encode(image);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names), _ocr.Object, new(), _names)
        {
            CaptureTick = () => now, TerminalReader = new(_ocr.Object), TerminalReadInterval = TimeSpan.Zero
        };
        if (preparation)
        {
            var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
            tracker.Observe(new(14, 7, null, false, "规程等级7", true), confirmRound: true);
        }
        Assert.True(scanner.TryStartNewRun(false));
        int Calls(int x, int y, int w, int h) => _ocr.Invocations.Count(i =>
            i.Method.Name == nameof(IOcrEngine.RecognizeRegionAsync) &&
            ((int)i.Arguments[1], (int)i.Arguments[2], (int)i.Arguments[3], (int)i.Arguments[4]) == (x, y, w, h));
        for (int i = 0; i < 10; i++)
        {
            now = i * 500;
            using (var g = Graphics.FromImage(image))
                g.FillRectangle(i % 2 == 0 ? Brushes.Red : Brushes.Black, 400, 300, 360, 180);
            frame = ImageBytes.Encode(image);
            await scanner.ScanAsync(true);
            Assert.Equal(now < 4000 ? 1 : 2, Calls(480, 0, 960, 108));
        }
        Assert.Equal(preparation ? 0 : 2, Calls(652, 0, 249, 108));
        Assert.Equal(preparation ? 0 : 2, Calls(1132, 756, 768, 313));
        Assert.Equal(0, Calls(0, 950, 1440, 80));
        Assert.DoesNotContain(_ocr.Invocations, i => i.Method.Name == nameof(IOcrEngine.RecognizeLineAsync));
        // The title change falls between whole-frame fingerprint samples.
        int openings = 0;
        scanner.BanScreenDetected += () => openings++;
        var previous = OcrScannerService.FrameFingerprint(frame);
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.White, 590, 22, 24, 18);
        frame = ImageBytes.Encode(image);
        Assert.Equal(previous, OcrScannerService.FrameFingerprint(frame));
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108))
            .ReturnsAsync([new("确认本局信息", default)]);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 38, 388, 1344, 367))
            .ReturnsAsync([new("附加盟约", default)]);
        now += 100;
        await scanner.ScanAsync(true);
        Assert.Equal(3, Calls(480, 0, 960, 108));
        Assert.Equal(0, openings);
        now += 100;
        await scanner.ScanAsync(true);
        Assert.Equal(4, Calls(480, 0, 960, 108));
        Assert.Equal(preparation ? 1 : 0, openings);
    }

    [Fact]
    public async Task HeaderMissIsBoundToCaptureSizeConnectionAndRun()
    {
        using var first = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        using var second = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var connection = first;
        var frame = _screenshot;
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names), _ocr.Object, new(), _names, getConnection: () => connection)
            { CaptureTick = () => 100 };
        await scanner.ScanAsync(true);
        await scanner.ScanAsync(true);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108), Times.Once);
        connection = second;
        await scanner.ScanAsync(true);
        scanner.ResetEconomy();
        await scanner.ScanAsync(true);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108), Times.Exactly(3));
        using var small = new Bitmap(1280, 720);
        frame = ImageBytes.Encode(small);
        await scanner.ScanAsync(true);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 320, 0, 640, 72), Times.Once);
    }

    [Fact]
    public async Task CurrentOpenShopRearmsWithoutExtraGameplayOrLobbyOcr()
    {
        long now = 0;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 220, 962, 110, 40))
            .ReturnsAsync([new("已满级", default)]);
        using var scanner = new OcrScannerService(() => _screenshot, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names), _ocr.Object, new(), _names)
            { CaptureTick = () => now, TerminalReader = new(_ocr.Object) };
        Assert.True(scanner.TryStartNewRun(false));
        await scanner.ScanAsync(true);
        Assert.False(scanner.TryStartNewRun(false));
        now = 500;
        await scanner.ScanAsync(true);
        Assert.True(scanner.TryStartNewRun(false));
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 652, 0, 249, 108), Times.Never);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 1132, 756, 768, 313), Times.Never);
        _ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 220, 962, 110, 40), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PeriodicUnchangedFrameSkipsUntilChangeDeadlineOrPendingWork(bool png)
    {
        long tick = 0;
        using var bitmap = new Bitmap(1920, 1080);
        byte[] Capture()
        {
            if (!png) return ImageBytes.Encode(bitmap);
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        var frame = Capture();
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, _names),
            _ocr.Object, new(), _names) { CaptureTick = () => tick };
        int Probes() => _ocr.Invocations.Count(i => i.Method.Name == nameof(IOcrEngine.RecognizeRegionAsync)
            && (int)i.Arguments[3] == 672 && (int)i.Arguments[4] == 270);
        await scanner.ScanAsync(true);
        Assert.Equal(1, Probes());
        tick = 7999;
        await scanner.ScanAsync(true);
        Assert.Equal(1, Probes());
        tick++;
        await scanner.ScanAsync(true);
        Assert.Equal(2, Probes());
        using (var g = Graphics.FromImage(bitmap)) g.FillRectangle(Brushes.Red, 1750, 950, 100, 100);
        frame = Capture();
        tick++;
        await scanner.ScanAsync(true);
        Assert.Equal(3, Probes());
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var purchases = (ShopPurchaseDetector)typeof(OcrScannerService).GetField("_purchases", flags)!.GetValue(scanner)!;
        typeof(ShopPurchaseDetector).GetField("_emptyEvidence", flags)!.SetValue(purchases, new PurchaseFrameEvidence(tick, frame));
        await scanner.ScanAsync(true);
        Assert.Equal(4, Probes());
        await scanner.ScanNowAsync();
        Assert.Equal(5, Probes());
        scanner.ResetRegulationLevel();
        await scanner.ScanAsync(true);
        Assert.Equal(6, Probes());
    }

    [Fact]
    public void SampleBanTitleRequiresThreePixelsWithRgbDifferenceAtLeast72()
    {
        using var scanner = CreateScanner(() => null, new());
        using var image = new Bitmap(100, 100);
        BmpPixels Pixels() => BmpPixels.TryRead(ImageBytes.Encode(image))!;
        var original = scanner.SampleBanTitle(Pixels())!;
        Assert.Equal(50 * 10, original.Length);
        Assert.Same(original, scanner.SampleBanTitle(Pixels(), original));

        // At this resolution the title starts at (25, 0) and every pixel is sampled.
        var strong = Color.FromArgb(24, 24, 24);
        image.SetPixel(25, 0, strong);
        image.SetPixel(26, 0, strong);
        Assert.Same(original, scanner.SampleBanTitle(Pixels(), original));
        image.SetPixel(27, 0, Color.FromArgb(24, 24, 23));
        Assert.Same(original, scanner.SampleBanTitle(Pixels(), original));
        image.SetPixel(27, 0, strong);
        var changed = Pixels();
        Assert.Null(scanner.SampleBanTitle(changed, original));
        var rebuilt = scanner.SampleBanTitle(changed)!;
        Assert.NotSame(original, rebuilt);
        Assert.Same(rebuilt, scanner.SampleBanTitle(changed, rebuilt));
    }

    [Fact]
    public void SampleBanTitleAllowsCumulativeDifferenceOfNinePerSample()
    {
        using var scanner = CreateScanner(() => null, new());
        using var image = new Bitmap(100, 100);
        BmpPixels Pixels() => BmpPixels.TryRead(ImageBytes.Encode(image))!;
        var original = scanner.SampleBanTitle(Pixels())!;
        using (var g = Graphics.FromImage(image)) g.Clear(Color.FromArgb(3, 3, 3));
        Assert.Same(original, scanner.SampleBanTitle(Pixels(), original));
        image.SetPixel(25, 0, Color.FromArgb(3, 3, 4));
        Assert.Null(scanner.SampleBanTitle(Pixels(), original));
    }

    [Theory]
    [InlineData(0, 6000)]
    [InlineData(3500, 4500)]
    public async Task AnimatedShopSkipsFullScansUntilHudDeadlineAndWakesOnWalletOrTitle(int walletAgeMs, int expectedIntervalMs)
    {
        long now = 0;
        long walletTick = 0;
        int scans = 0;
        using var image = new Bitmap(1920, 1080);
        using (var g = Graphics.FromImage(image))
            g.FillRectangle(Brushes.Gold, 1760, 805, 100, 40);
        var frame = ImageBytes.Encode(image);
        var economy = CreateEconomyReader(() => walletTick);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names), _ocr.Object, new(), _names)
        {
            CaptureTick = () => now, EconomyReader = economy, AutomaticPurchaseTracking = true,
            PurchaseTargets = () => _names.ToHashSet(), TerminalReader = new(_ocr.Object),
            TerminalReadInterval = TimeSpan.Zero, ThemeProvider = () => { scans++; return GameShopTheme.Terminal; }
        };
        int Funds() => _ocr.Invocations.Count(i => i.Method.Name == nameof(IOcrEngine.RecognizeLineAsync) &&
            (int)i.Arguments[1] > 1700);
        int Probes() => _ocr.Invocations.Count(i => i.Method.Name == nameof(IOcrEngine.RecognizeRegionAsync) &&
            (int)i.Arguments[3] == 672 && (int)i.Arguments[4] == 270);
        await scanner.ScanAsync(true);
        now = 300;
        await scanner.ScanAsync(true);
        Assert.Equal(2, Funds());
        Assert.Equal(2, scans);
        var deadline = typeof(OcrScannerService).GetField("_nextEconomyRead",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        deadline.SetValue(scanner, DateTime.MaxValue);
        var originalHash = OcrScannerService.FrameFingerprint(frame);
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Red, 400, 300, 360, 180);
        frame = ImageBytes.Encode(image);
        Assert.NotEqual(originalHash, OcrScannerService.FrameFingerprint(frame));
        now = 600;
        await scanner.ScanAsync(true);
        Assert.Equal(2, scans);

        deadline.SetValue(scanner, DateTime.MinValue);
        walletTick = walletAgeMs;
        now = 2300;
        var started = DateTime.UtcNow;
        await scanner.ScanAsync(true);
        var finished = DateTime.UtcNow;
        Assert.Equal(3, scans);
        Assert.Equal(2, Funds());
        Assert.Equal(8000 - walletAgeMs, economy.WalletRemainingMs);
        Assert.InRange((DateTime)deadline.GetValue(scanner)!, started.AddMilliseconds(expectedIntervalMs),
            finished.AddMilliseconds(expectedIntervalMs));
        Assert.Equal(1, Probes());

        deadline.SetValue(scanner, DateTime.MaxValue);
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Black, 1820, 815, 18, 13);
        frame = ImageBytes.Encode(image);
        now += 200;
        await scanner.ScanAsync(true);
        Assert.Equal(3, Funds());
        Assert.Equal(2, Probes());
        Assert.Equal(200, ReadInterval(scanner));
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.White, 590, 22, 24, 18);
        frame = ImageBytes.Encode(image);
        now += 900;
        await scanner.ScanAsync(true);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108), Times.Exactly(2));
    }

    [Fact]
    public async Task OpenShelfRefreshesOnDeadlineManualScanAndPendingConfirmation()
    {
        var frame = ImageBytes.ToBmp(_screenshot);
        long now = 0;
        var reader = new ShopReader(_ocr.Object, _names);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), reader,
            _ocr.Object, new(), _names) { CaptureTick = () => now };
        int Probes() => _ocr.Invocations.Count(i => i.Method.Name == nameof(IOcrEngine.RecognizeRegionAsync)
            && (int)i.Arguments[3] == 672 && (int)i.Arguments[4] == 270);
        await scanner.ScanAsync(true);
        now = 7999;
        await scanner.ScanAsync(true);
        Assert.Equal(1, Probes());
        now++;
        await scanner.ScanAsync(true);
        Assert.Equal(2, Probes());
        await scanner.ScanNowAsync();
        Assert.Equal(3, Probes());
        reader.Theme = GameShopTheme.Closure;
        await scanner.ScanAsync(true);
        Assert.Equal(4, Probes());
        _names[0] = "山";
        await scanner.ScanAsync(true);
        Assert.Equal(5, Probes());
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var purchases = (ShopPurchaseDetector)typeof(OcrScannerService).GetField("_purchases", flags)!.GetValue(scanner)!;
        typeof(ShopPurchaseDetector).GetField("_emptyEvidence", flags)!.SetValue(purchases, new PurchaseFrameEvidence(now, frame));
        await scanner.ScanAsync(true);
        Assert.Equal(6, Probes());
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopAutomaticFieldRecapturesOnlyCoveredFrames(bool uncovered)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var image = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Board", "manual-roster-round6.png")));
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Pc }, 0, _ => [], findPcWindow: () => 0);
        int recaptures = 0;
        var probe = new BoardSearchProbe(maps);
        var clean = image;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            CaptureScanFrame = () => (image, uncovered),
            CaptureRosterWindow = _ => { recaptures++; return clean; },
            BoardRecognizer = probe.Reader(), EconomyReader = new(ocr), LiveReader = new(data, maps), AutomaticLiveField = true
        };
        var (width, height) = ImageBytes.GetDimensions(image);
        var hud = await scanner.EconomyReader.ReadPreparationAsync(image, width, height);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud, confirmRound: true);
        await scanner.ScanNowAsync();
        Assert.Equal(6, scanner.LiveRoster.Observations.Last().Round);
        Assert.Equal(uncovered ? 0 : 1, recaptures);
        await scanner.ScanNowAsync();
        Assert.Equal("city", scanner.ConfirmedMap?.Id);
        int searches = probe.Searches;
        await scanner.ScanNowAsync();
        Assert.Equal(uncovered ? 0 : 3, recaptures);
        Assert.Equal(searches, probe.Searches);
        if (uncovered) return;
        var last = scanner.LiveRoster.Observations.Last();
        clean = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "palace-round8-enemy-panel.png")));
        await scanner.ScanNowAsync();
        Assert.Equal(4, recaptures);
        Assert.Same(last, scanner.LiveRoster.Observations.Last());
        Assert.Equal(searches, probe.Searches);
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(GameCaptureSource.Pc)]
    [InlineData(GameCaptureSource.Adb)]
    public async Task AssistantFocusKeepsOnlyAnAvailableDesktopBoard(GameCaptureSource source)
    {
        var data = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var probe = new BoardSearchProbe(data);
        var samples = Path.Combine(AppContext.BaseDirectory, "TestData");
        var steel = File.ReadAllBytes(Path.Combine(samples, "shop-round1-multiplayer-1449x815.png"));
        var panel = File.ReadAllBytes(Path.Combine(samples, "palace-round8-enemy-panel.png"));
        IntPtr game = 123;
        using var connection = new GameConnectionService(new() { Source = source }, 0, _ => [], findPcWindow: () => game);
        byte[]? frame = steel;
        long tick = 0;
        int reads = 0, changes = 0, checks = 0;
        uint foreground = (uint)Environment.ProcessId;
        bool visible = true, minimized = false;
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []),
            _ocr.Object, new(), [], getConnection: () => connection)
        {
            BoardRecognizer = probe.Reader(), EconomyReader = new(_ocr.Object), CaptureTick = () => tick,
            CaptureBoardWindow = _ => { reads++; return ImageBytes.ToBmp(panel); },
            BoardWindowState = _ => { checks++; return (foreground, visible, minimized); }
        };
        scanner.BoardChanged += _ => changes++;
        async Task Scan(byte[]? image)
        {
            frame = image;
            tick += 500;
            await scanner.ScanAsync(periodic: true);
            if (image == steel && scanner.ConfirmedMap != null)
                Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
        }

        await Scan(steel);
        await Scan(steel);
        var locked = scanner.CurrentBoard;
        Assert.Equal(BoardCamera.Expanded, locked?.Camera);
        int searches = probe.Searches;
        scanner.ShowPlacementOverlay = true;
        await Scan(null);
        if (source == GameCaptureSource.Adb)
        {
            Assert.Null(scanner.CurrentBoard);
            Assert.Equal(0, checks);
            Assert.Equal(0, reads);
            Assert.Equal(2, changes);
            return;
        }

        Assert.Same(locked, scanner.CurrentBoard);
        for (int cycle = 0; cycle < 3; cycle++)
        {
            for (int i = 0; i < 8; i++)
            {
                await Scan(null);
                Assert.Same(locked, scanner.CurrentBoard);
            }
            await Scan(steel);
            Assert.Same(locked, scanner.CurrentBoard);
        }
        Assert.Equal(1, changes);
        Assert.Equal(0, reads);
        Assert.Equal(25, checks);
        Console.WriteLine($"PC assistant null frames={checks}, focus cycles=3, extra events={changes - 1}, window reads={reads}");

        foreground = 0;
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        await Scan(steel);
        foreground = (uint)Environment.ProcessId + 1;
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        await Scan(steel);
        foreground = (uint)Environment.ProcessId;
        minimized = true;
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        minimized = false;
        await Scan(steel);
        visible = false;
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        visible = true;
        await Scan(steel);
        game = 0;
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        game = 123;
        await Scan(steel);
        Assert.NotNull(scanner.CurrentBoard);
        await Scan(panel);
        Assert.Null(scanner.CurrentBoard);
        await Scan(null);
        Assert.Equal(1, reads);
        Assert.Null(scanner.CurrentBoard);
        Assert.Equal(searches, probe.Searches);
        await Scan(steel);
        Assert.NotNull(scanner.CurrentBoard);
        var enemies = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        enemies.BeginConfirmation();
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        Assert.Equal(1, reads);
        enemies.EndConfirmation();
        await Scan(steel);
        Assert.NotNull(scanner.CurrentBoard);
        scanner.ResetEconomy();
        await Scan(null);
        Assert.Null(scanner.CurrentBoard);
        Assert.Null(scanner.ConfirmedMap);
    }

    [Fact]
    public async Task UnlockedBoardSearchBacksOffAfterThreeMissesAndWakesOnChanges()
    {
        var data = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var probe = new BoardSearchProbe(data);
        using var image = new Bitmap(1920, 1080);
        long now = 0;
        var offers = _shopTexts;
        _shopTexts = [];
        int frame = 0;
        byte[] Capture()
        {
            using (var g = Graphics.FromImage(image))
                g.FillRectangle(++frame % 2 == 0 ? Brushes.Black : Brushes.White, 120, 300, 90, 90);
            return ImageBytes.Encode(image);
        }
        using var scanner = new OcrScannerService(Capture, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names), _ocr.Object, new(), _names)
            { BoardRecognizer = probe.Reader(), CaptureTick = () => now };
        async Task Scan(long tick, bool search, bool periodic = true)
        {
            now = tick;
            int before = probe.Searches;
            await scanner.ScanAsync(periodic);
            Assert.True((probe.Searches > before) == search, $"tick={tick}, searches={probe.Searches - before}");
        }
        await Scan(0, true);
        await Scan(500, true);
        await Scan(1000, true);
        await Scan(1500, false);
        await Scan(2499, false);
        await Scan(2500, true);
        await Scan(3000, false);
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Gray, 200, 200, 1200, 540);
        await Scan(3100, true);
        await Scan(3600, true);
        await Scan(4100, true);
        await Scan(4600, false);
        _shopTexts = offers;
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.White, 1750, 995, 80, 30);
        await Scan(4700, true);
        await Scan(5200, true);
        await Scan(5700, true);
        await Scan(6200, false);
        await Scan(6300, true, periodic: false);
        await Scan(6800, true);
        await Scan(7300, true);
        await Scan(7800, false);
        await scanner.RecordInformationFromSceneAsync(() => Task.FromResult<byte[]?>(null),
            () => Task.FromResult<byte[]?>(null), () => Task.FromResult(true));
        await Scan(7900, true);
        int Probes() => _ocr.Invocations.Count(i => i.Method.Name == nameof(IOcrEngine.RecognizeRegionAsync)
            && (int)i.Arguments[3] == 672 && (int)i.Arguments[4] == 270);
        int probes = Probes();
        await Scan(8400, true);
        await Scan(8900, true);
        await Scan(9400, false);
        Assert.True(scanner.BoardMarkersHidden);
        Assert.Equal(probes, Probes());
        scanner.ResetEconomy();
        await Scan(9500, true);
        await Scan(10000, true);
        await Scan(10500, true);
        await Scan(11999, false);
        await Scan(12000, true);
        await Scan(14999, false);
        await Scan(15000, true);
        await Scan(19999, false);
        await Scan(20000, true);
    }

    [Fact]
    public async Task DesktopWindowBoardBackoffResetsForANewRun()
    {
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Pc }, 0, _ => [], findPcWindow: () => 0);
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        long tick = 0;
        var reads = new List<long>();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []),
            _ocr.Object, new(), [], getConnection: () => connection)
        {
            BoardRecognizer = new(maps), EconomyReader = new(_ocr.Object), CaptureTick = () => tick,
            CaptureBoardWindow = _ => { reads.Add(tick); return null; }
        };
        foreach (var stamp in new long[] { 0, 1499, 1500, 4499, 4500, 10499, 10500, 16499, 16500 })
        {
            tick = stamp;
            await scanner.ScanNowAsync();
        }
        scanner.ResetEconomy();
        await scanner.ScanNowAsync();
        Assert.Equal(new long[] { 0, 1500, 4500, 10500, 16500, 16500 }, reads);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task BackgroundScansPublishBoardWithOverlayDisabled()
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Board", "desert_camo_expanded.bmp"));
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, []),
            _ocr.Object, new(), []) { BoardRecognizer = new BoardRecognizer(maps) };
        var notified = new List<BoardMatch?>();
        scanner.BoardChanged += match => notified.Add(match);
        Assert.False(scanner.ShowPlacementOverlay);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        Assert.Equal("desert_camo", Assert.Single(notified, match => match is not null)!.Map.Id);
    }

    [Theory]
    [InlineData(false, 300)]
    [InlineData(true, 500)]
    public async Task AdaptiveCadenceAcceleratesOnlyAnOpenShop(bool plainAdb, int interval)
    {
        using var connection = new GameConnectionService(new() { Source = plainAdb ? GameCaptureSource.Adb : GameCaptureSource.Pc });
        var available = true;
        using var scanner = new OcrScannerService(() => available ? _screenshot : null, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names,
            intervalMs: 500, getConnection: () => connection) { AutomaticPurchaseTracking = true };
        ReadInterval(scanner).Should().Be(500);
        await scanner.ScanNowAsync(); ReadInterval(scanner).Should().Be(interval);
        scanner.AutomaticPurchaseTracking = false; ReadInterval(scanner).Should().Be(500);
        scanner.AutomaticPurchaseTracking = true; ReadInterval(scanner).Should().Be(interval);
        scanner.SetBanScreenDetectionPaused(true); ReadInterval(scanner).Should().Be(500);
        scanner.SetBanScreenDetectionPaused(false);
        await scanner.ScanNowAsync(); ReadInterval(scanner).Should().Be(interval);
        available = false;
        await scanner.ScanNowAsync(); ReadInterval(scanner).Should().Be(500);
        available = true;
        await scanner.ScanNowAsync(); ReadInterval(scanner).Should().Be(interval);
        _shopTexts = [];
        await scanner.ScanNowAsync(); ReadInterval(scanner).Should().Be(500);
    }

    private static double ReadInterval(OcrScannerService scanner) => ((System.Timers.Timer)typeof(OcrScannerService)
        .GetField("_scanTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(scanner)!).Interval;

    [Fact]
    public async Task AnimatedLobbyBacksOffAndWakesOnManualConnectionPassiveAndBoardEvidence()
    {
        using var first = new GameConnectionService(new() { Source = GameCaptureSource.Pc });
        using var second = new GameConnectionService(new() { Source = GameCaptureSource.Pc });
        var connection = first;
        var maps = (await GarrisonBoardStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")))!;
        using var blank = new Bitmap(400, 225);
        var dark = ImageBytes.Encode(blank);
        using (var g = Graphics.FromImage(blank)) g.FillRectangle(Brushes.Red, 50, 60, 180, 50);
        var animated = ImageBytes.Encode(blank);
        var frame = dark;
        long tick = 0;
        _shopTexts = [];
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, _names),
            _ocr.Object, new(), _names, 500, () => connection) { CaptureTick = () => tick, BoardRecognizer = new(maps) };
        async Task Idle()
        {
            for (int i = 1; i <= 8; i++)
            {
                frame = i % 2 == 0 ? animated : dark;
                tick += (long)ReadInterval(scanner);
                await scanner.ScanAsync(true);
                Assert.Equal(i < 4 ? 500 : i < 8 ? 1500 : 2000, ReadInterval(scanner));
            }
        }

        await Idle();
        await scanner.ScanNowAsync();
        Assert.Equal(500, ReadInterval(scanner));
        await Idle();
        connection = second;
        scanner.RefreshPassiveContext();
        Assert.Equal(500, ReadInterval(scanner));
        await Idle();
        var own = new PassiveMatchSnapshot { RunRevision = scanner.RunRevision, CaptureRevision = connection.CaptureRevision,
            ViewOwnership = ViewOwnership.Own, MatchGeneration = 1 };
        scanner.ApplyPassiveSnapshot(own with { RunRevision = scanner.RunRevision - 1 });
        Assert.Equal(2000, ReadInterval(scanner));
        scanner.ApplyPassiveSnapshot(own);
        Assert.Equal(500, ReadInterval(scanner));
        scanner.ApplyPassiveSnapshot(null);
        await Idle();
        frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-terminal-ui100-2000x1125.png"));
        tick += 2000;
        await scanner.ScanAsync(true);
        Assert.Equal(500, ReadInterval(scanner));
        tick += 500;
        await scanner.ScanAsync(true);
        Assert.Equal("desert_crates", scanner.CurrentBoard?.Map.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StaticLobbyWakesOnFirstOpeningOrShopFrame(bool opening)
    {
        long now = 0;
        var offers = _shopTexts;
        _shopTexts = [];
        var frame = ImageBytes.ToBmp(_screenshot);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names), _ocr.Object, new(), _names, 500) { CaptureTick = () => now };
        for (int i = 0; i < 8; i++)
        {
            now += 500;
            await scanner.ScanAsync(true);
        }
        Assert.Equal(2000, ReadInterval(scanner));
        if (opening)
        {
            _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108))
                .ReturnsAsync([new("确认本局信息", default)]);
            _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 38, 388, 1344, 367))
                .ReturnsAsync([new("附加盟约", default)]);
        }
        else _shopTexts = offers;
        now += 8000;
        await scanner.ScanAsync(true);
        Assert.Equal(500, ReadInterval(scanner));
    }

    [Fact]
    public async Task IdleScanReleasesNamedShelfAndFramesAndThrottlesHeapCollection()
    {
        string[] names = ["角峰", "隐现", "山", "坚守盾牌"];
        _shopTexts = [new("角峰", (800, 390, 90, 40)), new("隐现", (1260, 390, 90, 40)),
            new("山", (1720, 390, 90, 40)), new("坚守盾牌", (2180, 390, 90, 40)), new("收起", (3500, 370, 160, 60))];
        var open = ShelfFrame(1, false);
        byte[]? capture = open;
        long now = 0;
        using var scanner = new OcrScannerService(() => capture, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), names)
            { CaptureTick = () => now, AutomaticPurchaseTracking = true };
        object? Field(string name) => typeof(OcrScannerService).GetField(name,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(scanner);
        await scanner.ScanNowAsync();
        Assert.NotNull(Field("_namedShelf"));
        capture = null;
        now = 59_999;
        await scanner.ScanNowAsync();
        Assert.NotNull(Field("_namedShelf"));
        Assert.Null(Field("_lastHeapCollectionTick"));
        now++;
        scanner.EnqueueShopFrame(new(open, 1, 0, scanner.RunRevision, []));
        await scanner.ScanNowAsync();
        Assert.Null(Field("_namedShelf"));
        Assert.Empty((List<OcrScannerService.ShopFrame>)Field("_shopFrames")!);
        Assert.Equal(now, Field("_lastHeapCollectionTick"));
        now += 120_000;
        await scanner.ScanNowAsync();
        Assert.Equal(60_000L, Field("_lastHeapCollectionTick"));
        capture = open;
        await scanner.ScanNowAsync();
        Assert.NotNull(Field("_namedShelf"));
        capture = null;
        now += 100;
        await scanner.ScanNowAsync();
        capture = _screenshot;
        _shopTexts = [];
        now += 5_000;
        await scanner.ScanNowAsync();
        Assert.Null(Field("_namedShelf"));
        Assert.Equal(now, Field("_lastHeapCollectionTick"));
        now += 1000;
        capture = open;
        _shopTexts = [new("收起", (3500, 370, 160, 60))];
        await scanner.ScanNowAsync();
        _shopTexts = [];
        await scanner.ScanNowAsync();
        Assert.Equal(now - 1000, Field("_lastHeapCollectionTick"));
    }

    [Theory]
    [InlineData(EmulatorKind.MuMu)]
    [InlineData(EmulatorKind.LDPlayer)]
    public async Task EnhancedCaptureUsesTheAdaptiveShopInterval(EmulatorKind kind)
    {
        EmulatorCaptureConfig config = kind == EmulatorKind.MuMu
            ? new MuMuCaptureConfig("replay", 0, null) : new LDPlayerCaptureConfig("replay", 0, 1, "capture.dll");
        using var connection = new GameConnectionService(new()
        {
            Source = GameCaptureSource.Adb, Emulator = kind, PreferMuMuEnhancedCapture = true, PreferLDPlayerEnhancedCapture = true,
            AdbPath = typeof(OcrScannerServiceTests).Assembly.Location, AdbSerial = "replay"
        }, IntPtr.Zero, _ => [new(0, null, "com.hypergryph.arknights", true)],
            (_, _, _) => (config, ""), (_, _, _, _, _) => new StubGameAdbController(() => new([1], 1280, 720, 20)));
        Assert.NotNull(await connection.CaptureForConnectionTestAsync(1280));
        using var scanner = new OcrScannerService(() => _screenshot, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names,
            intervalMs: 500, getConnection: () => connection)
        {
            AutomaticPurchaseTracking = true, EconomyReader = CreateEconomyReader(),
            PurchaseTargets = () => _names.ToHashSet()
        };
        ReadInterval(scanner).Should().Be(500);
        await scanner.ScanNowAsync();
        ReadInterval(scanner).Should().Be(300);
        await scanner.ScanNowAsync();
        ReadInterval(scanner).Should().Be(kind == EmulatorKind.MuMu ? 500 : 300);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, true)]
    [InlineData(false, 3500, true)]
    [InlineData(false, 3501, false)]
    public async Task SameRoundPurchaseSurvivesAnEnemyPanelOrBriefShopFold(bool enemyPanel, int hiddenMs, bool expectedPurchase)
    {
        var reader = CreateEconomyReader();
        int money = 4;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x,y,20,30))]));
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
            { CaptureTick = () => _purchaseTick, EconomyReader = reader, AutomaticPurchaseTracking = true, PurchaseTargets = () => _names.ToHashSet() };
        long now = 1000;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(OcrScannerService).GetField("_purchases", flags)!.SetValue(scanner, new ShopPurchaseDetector { Clock = () => now });
        var purchased = new List<string>();
        scanner.PurchasesDetected += (names, _, _) => purchased.AddRange(names);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        var state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState", flags)!.GetValue(scanner)!;
        if (enemyPanel) state.BeginConfirmation();
        var offers = _shopTexts;
        _shopTexts = [];
        await scanner.ScanNowAsync();
        now += hiddenMs;
        if (enemyPanel) state.EndConfirmation();
        _shopTexts = offers.Where(t => t.Text != "坚守盾牌").ToArray();
        money = 2;
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        if (expectedPurchase) purchased.Should().Equal("坚守盾牌");
        else purchased.Should().BeEmpty();
    }

    [Fact]
    public async Task DisposedScannerDoesNotCaptureAgain()
    {
        var captures = 0;
        var scanner = CreateScanner(() => { captures++; return _screenshot; }, new());
        scanner.Dispose();
        await scanner.ScanNowAsync();
        captures.Should().Be(0);
    }

    [Fact]
    public void DisposedScannerRejectsLateHudReadingsEvenWithTheCurrentRevision()
    {
        using var connection = new GameConnectionService();
        var scanner = CreateScanner(() => null, new(), () => connection);
        using var active = CreateScanner(() => null, new(), () => connection);
        var run = scanner.RunRevision;
        var capture = connection.CaptureRevision;
        var hud = new ShopEconomy(1, 4, 5, false, "规程等级7", true);
        int visual = 0, fused = 0, activeVisual = 0, activeFused = 0;
        scanner.VisualEconomyChanged += () => visual++;
        scanner.EconomyChanged += _ => fused++;
        active.VisualEconomyChanged += () => activeVisual++;
        active.EconomyChanged += _ => activeFused++;
        scanner.Dispose();
        Assert.Equal(run + 1, scanner.RunRevision);
        for (int i = 0; i < 3; i++)
        {
            Assert.Null(scanner.PublishEconomyReading(hud, connection, run, capture, true));
            Assert.Null(scanner.PublishEconomyReading(hud, connection, scanner.RunRevision, capture, true));
            Assert.Same(hud, active.PublishEconomyReading(hud, connection, active.RunRevision, capture, true));
        }
        Assert.Null(scanner.VisualEconomy);
        Assert.Equal((0, 0), (visual, fused));
        Assert.Equal(hud, active.VisualEconomy);
        Assert.Equal((1, 1), (activeVisual, activeFused));
    }

    [Fact]
    public async Task ShopEconomyPublishesOnlyConfirmedValuesAndResetClearsThem()
    {
        using var scanner = CreateScanner(() => _screenshot, new(), economyReader: CreateEconomyReader());
        var updates = new List<ShopEconomy?>();
        scanner.EconomyChanged += updates.Add;
        await scanner.ScanNowAsync();
        scanner.CurrentEconomy.Should().BeNull();
        await Task.Delay(TimeSpan.FromSeconds(2.1));
        await scanner.ScanNowAsync();
        scanner.CurrentEconomy.Should().Be(new ShopEconomy(1, 4, 5, false, "规程等级7", true));
        updates.Should().ContainSingle();
        scanner.ResetEconomy();
        scanner.CurrentEconomy.Should().BeNull();
        updates.Last().Should().BeNull();
        await scanner.ScanNowAsync();
        scanner.CurrentEconomy.Should().BeNull("the previous run's confirmed values must not act as candidates");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateEconomyReadCannotSurviveARunResetOrConnectionSwitch(bool switchConnection)
    {
        using var previous = new GameConnectionService();
        using var next = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var connection = previous;
        var economyReader = CreateEconomyReader();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .Returns(() => { entered.TrySetResult(); return release.Task; });
        using var scanner = CreateScanner(() => _screenshot, new(), () => connection, economyReader);
        var scan = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (switchConnection) connection = next;
            else scanner.ResetEconomy();
        }
        finally
        {
            release.TrySetResult([new("回合1", (600, 20, 80, 25)), new("规程等级7", (160, 40, 150, 25))]);
            await scan;
        }
        scanner.CurrentEconomy.Should().BeNull();
        await scanner.ScanNowAsync();
        scanner.CurrentEconomy.Should().BeNull("the stale frame must not count as the first matching read");
    }

    [Fact]
    public async Task DifficultyIsReadOnTheOpeningEvenWhenTheShopScanIsSuppressed()
    {
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108))
            .ReturnsAsync([new("确认本局信息", (600, 20, 200, 30))]);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 38, 388, 1344, 367))
            .ReturnsAsync([new("附加盟约", (100, 440, 200, 30))]);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .ReturnsAsync([new("规程等级7", (160, 40, 150, 25))]);
        using var scanner = CreateScanner(() => _screenshot, new());
        await scanner.ScanNowAsync();
        scanner.RegulationLevel.Should().Be(7);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task DifficultySurvivesCaptureLossAndResetsBeforeTheNextRun()
    {
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .ReturnsAsync([new("规程等级7", (160, 40, 150, 25))]);
        byte[]? shot = _screenshot;
        using var scanner = CreateScanner(() => shot, new());
        var levels = new List<int?>();
        scanner.RegulationLevelChanged += () => levels.Add(scanner.RegulationLevel);
        await scanner.ScanNowAsync();
        shot = null;
        await scanner.ScanNowAsync();
        scanner.RegulationLevel.Should().Be(7);
        scanner.ResetRegulationLevel();
        scanner.RegulationLevel.Should().BeNull();
        shot = _screenshot;
        await scanner.ScanNowAsync();
        levels.Should().Equal(7, null, 7);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129), Times.Exactly(2));
    }

    [Fact]
    public async Task ConfirmedDifficultySkipsOcrUntilEconomyReset()
    {
        int level = 7;
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .ReturnsAsync(() => [new($"规程等级{level}", (160, 40, 150, 25))]);
        using var scanner = CreateScanner(() => _screenshot, new());
        await scanner.ScanNowAsync();
        Assert.Equal(7, scanner.RegulationLevel);
        level = 10;
        typeof(OcrScannerService).GetField("_nextRegulationRead",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(scanner, DateTime.MinValue);
        await scanner.ScanNowAsync();
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129), Times.Once);
        Assert.Equal(7, scanner.RegulationLevel);
        scanner.ResetEconomy();
        Assert.Null(scanner.RegulationLevel);
        await scanner.ScanNowAsync();
        Assert.Equal(10, scanner.RegulationLevel);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129), Times.Exactly(2));
    }

    [Fact]
    public async Task PeriodicDifficultyCorrectsADifferentManualReadWithoutRecollapsingAnUnchangedLevel()
    {
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .ReturnsAsync([new("规程等级7", (160, 40, 150, 25))]);
        using var scanner = CreateScanner(() => _screenshot, new());
        var vm = new EnemyViewModel();
        vm.Update(new("假想敌：胄", [], []),
            new() { Hp = [new() { Name = "规程等级7", Group = "single", Hp = 400000 }] }, []);
        scanner.RegulationLevelChanged += () => vm.RegulationLevel = scanner.RegulationLevel;
        await scanner.ScanNowAsync();
        vm.OtherBossHpExpanded = true;
        await Task.Delay(TimeSpan.FromSeconds(3.1));
        await scanner.ScanNowAsync();
        vm.OtherBossHpExpanded.Should().BeTrue("an unchanged confirmed level must preserve manual expansion");
        vm.RegulationLevel = 8;
        await Task.Delay(TimeSpan.FromSeconds(3.1));
        await scanner.ScanNowAsync();
        vm.RegulationLevel.Should().Be(7);
        vm.HasCurrentBossHp.Should().BeTrue();
    }

    [Fact]
    public async Task NewRunRejectsADifficultyReadStartedBeforeTheReset()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .Returns(() => { entered.TrySetResult(); return release.Task; });
        using var scanner = CreateScanner(() => _screenshot, new());
        var scan = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            scanner.ResetRegulationLevel();
        }
        finally
        {
            release.TrySetResult([new("规程等级7", (160, 40, 150, 25))]);
            await scan;
        }
        scanner.RegulationLevel.Should().BeNull();
        await scanner.ScanNowAsync();
        scanner.RegulationLevel.Should().Be(7);
    }

    [Fact]
    public async Task NewRunRejectsTheFrameCapturedBeforeOpeningDetectionCompletes()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 480, 0, 960, 108))
            .Returns(() => { entered.TrySetResult(); return release.Task; });
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .ReturnsAsync([new("规程等级7", (160, 40, 150, 25))]);
        using var scanner = CreateScanner(() => _screenshot, new());
        var scan = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            scanner.ResetRegulationLevel();
        }
        finally
        {
            release.TrySetResult([]);
            await scan;
        }
        scanner.RegulationLevel.Should().BeNull();
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129), Times.Never);
        await scanner.ScanNowAsync();
        scanner.RegulationLevel.Should().Be(7);
    }

    [Fact]
    public async Task SwitchingCaptureConnectionRejectsThePreviousDifficulty()
    {
        using var previous = new GameConnectionService();
        using var next = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var connection = previous;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 134, 0, 480, 129))
            .Returns(() => { entered.TrySetResult(); return release.Task; });
        using var scanner = CreateScanner(() => _screenshot, new(), () => connection);
        var scan = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            connection = next;
        }
        finally
        {
            release.TrySetResult([new("规程等级7", (160, 40, 150, 25))]);
            await scan;
        }
        scanner.RegulationLevel.Should().BeNull();
        await scanner.ScanNowAsync();
        scanner.RegulationLevel.Should().Be(7);
    }

    [Fact]
    public async Task FirstAutomaticScanKeepsTheRunAlreadyStartedByManualRecording()
    {
        using var connection = new GameConnectionService();
        using var scanner = CreateScanner(() => _screenshot, new(), () => connection);
        scanner.TryStartNewRun(false).Should().BeTrue();
        scanner.MarkInformationRecorded();
        scanner.SetBanScreenDetectionPaused(true);
        await scanner.ScanNowAsync();
        scanner.TryStartNewRun(false).Should().BeFalse("the first scan is still using the same capture connection");
    }

    private readonly byte[] _screenshot;
    private readonly string[] _names = ["角峰", "隐现", "坚守盾牌"];
    private readonly Mock<IOcrEngine> _ocr = new();
    private IReadOnlyList<OcrTextResult> _shopTexts =
    [
        new("角峰", (1000, 390, 100, 40)),
        new("隐现", (1500, 390, 100, 40)),
        new("坚守盾牌", (2000, 390, 200, 40)),
        new("收起", (3500, 370, 160, 60))
    ];

    public OcrScannerServiceTests()
    {
        using var bitmap = new Bitmap(1920, 1080);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        _screenshot = stream.ToArray();
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] b, int x, int y, int w, int h) => Task.FromResult(ShopReaderTests.SimulatedShopRegion(_shopTexts, b, x, y, w, h)));
    }

    [Fact]
    public async Task CachedShopCanSwitchLineupsAndEquipmentWithoutAnotherCapture()
    {
        var captures = 0;
        var state = new HongxueCompanion.Core.GameState.GameState();
        var tracking = new TrackingViewModel();
        using var scanner = CreateScanner(() => { captures++; return _screenshot; }, state);
        await scanner.ScanNowAsync();
        state.ShopItems.Select(i => i.Name).Should().Equal(_names);
        state.ShopItems.Should().OnlyContain(i => !i.IsTracked);
        var positions = state.ShopItems.Select(i => i.OcrRegion).ToArray();

        tracking.TrackLineup(new Lineup { Slots = [new() { OperatorName = "角峰" }] });
        GameStateUpdater.UpdateShopTracking(state.ShopItems, tracking.AllEntries.ToList());
        state.ShopItems.Where(i => i.IsTracked).Select(i => i.Name).Should().Equal("角峰");
        tracking.TrackLineup(new Lineup { Slots = [new() { OperatorName = "隐现", Equipments = ["坚守盾牌"] }] });
        GameStateUpdater.UpdateShopTracking(state.ShopItems, tracking.AllEntries.ToList());
        state.ShopItems.Where(i => i.IsTracked).Select(i => i.Name).Should().Equal("隐现", "坚守盾牌");
        tracking.ClearAllTracking();
        GameStateUpdater.UpdateShopTracking(state.ShopItems, tracking.AllEntries.ToList());

        state.ShopItems.Should().OnlyContain(i => !i.IsTracked);
        state.ShopItems.Select(i => i.OcrRegion).Should().Equal(positions);
        captures.Should().Be(1);
    }

    [Fact]
    public async Task TemporaryCaptureFailureKeepsCacheButActualClosedShopClearsIt()
    {
        byte[]? capture = _screenshot;
        var state = new HongxueCompanion.Core.GameState.GameState();
        using var scanner = CreateScanner(() => capture, state);
        var updates = 0;
        scanner.GameStateUpdated += _ => updates++;
        await scanner.ScanNowAsync();
        updates.Should().Be(1);

        capture = null;
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        state.ShopItems.Select(i => i.Name).Should().Equal(_names);
        updates.Should().Be(1);

        capture = _screenshot;
        await scanner.ScanNowAsync();
        updates.Should().Be(2, "returning to the game must publish a fresh result even if its names are unchanged");
        _shopTexts = [];
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        state.ShopItems.Should().BeEmpty("a successfully captured closed shop must remove old highlights");
    }

    [Fact]
    public async Task RepeatedImmediateRequestsShareTheRunningScan()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .Returns(async (byte[] b, int x, int y, int w, int h) => { entered.TrySetResult(); return ShopReaderTests.SimulatedShopRegion(await release.Task, b, x, y, w, h); });
        var captures = 0;
        var state = new HongxueCompanion.Core.GameState.GameState();
        using var scanner = CreateScanner(() => { Interlocked.Increment(ref captures); return _screenshot; }, state);
        var tracking = new TrackingViewModel();
        scanner.GameStateUpdated += result => GameStateUpdater.UpdateShopTracking(result.ShopItems, tracking.AllEntries.ToList());
        var first = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            tracking.TrackLineup(new Lineup { Slots = [new() { OperatorName = "隐现", Equipments = ["坚守盾牌"] }] });
            await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => scanner.ScanNowAsync()));
            captures.Should().Be(1);
        }
        finally
        {
            release.TrySetResult(_shopTexts);
            await first;
        }
        state.ShopItems.Should().HaveCount(3);
        state.ShopItems.Where(i => i.IsTracked).Select(i => i.Name).Should().Equal("隐现", "坚守盾牌");
        await scanner.ScanNowAsync();
        captures.Should().Be(2, "the scan gate must be released after completion");
    }

    [Fact]
    public async Task InformationOverlaySuppressesCachedShopHighlights()
    {
        var state = new HongxueCompanion.Core.GameState.GameState();
        using var scanner = CreateScanner(() => _screenshot, state);
        await scanner.ScanNowAsync();
        scanner.SetBanScreenDetectionPaused(true);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        state.ShopItems.Should().BeEmpty();
    }

    [Fact]
    public async Task AdbCaptureFailureClearsCachedShop()
    {
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        byte[]? capture = _screenshot;
        var state = new HongxueCompanion.Core.GameState.GameState();
        using var scanner = CreateScanner(() => capture, state, () => connection);
        await scanner.ScanNowAsync();
        state.ShopItems.Select(i => i.Name).Should().Equal(_names);

        capture = null;
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();

        state.ShopItems.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchingConnectionDiscardsInFlightShopResult(bool switchDisplay)
    {
        using var previous = new GameConnectionService();
        using var next = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var connection = previous;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .Returns(async (byte[] b, int x, int y, int w, int h) => { entered.TrySetResult(); return ShopReaderTests.SimulatedShopRegion(await release.Task, b, x, y, w, h); });
        var state = new HongxueCompanion.Core.GameState.GameState();
        using var scanner = CreateScanner(() => _screenshot, state, () => connection);
        var scan = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (switchDisplay)
                typeof(GameConnectionService).GetField("_captureRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(previous, previous.CaptureRevision + 10000);
            else connection = next;
        }
        finally
        {
            release.TrySetResult(_shopTexts);
            await scan;
        }

        state.ShopItems.Should().BeEmpty();
        await scanner.ScanNowAsync();
        state.ShopItems.Select(i => i.Name).Should().Equal(_names);
    }

    [Theory]
    [InlineData("角峰", true, false)]
    [InlineData("坚守盾牌", true, false)]
    [InlineData("坚守盾牌", false, false)]
    [InlineData("坚守盾牌", true, true)]
    [InlineData("坚守盾牌", false, true)]
    public async Task PurchasePipelineReadsPendingFundsWithoutWaitingForPeriodicHud(string purchased, bool eligible, bool unreliableFunds)
    {
        var reader = CreateEconomyReader(() => _purchaseTick);
        var money = 4;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        var catalog = eligible ? _names.ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader,
            EconomyUtcNow = () => DateTime.UnixEpoch.AddMilliseconds(_purchaseTick),
            // Other scanners can change the shared recent frames between Observe and Begin.
            ScanSamples = new(),
            PurchaseTargets = () => catalog,
            AutomaticPurchaseTracking = true,
        };
        var results = new List<string>();
        scanner.PurchasesDetected += (names, _, _) => results.AddRange(names);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        _ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Exactly(2));
        _shopTexts = _shopTexts.Where(t => t.Text != purchased).ToList();
        var elapsed = Stopwatch.StartNew();
        if (unreliableFunds)
        {
            await scanner.ScanNowAsync();
            results.Should().BeEmpty();
            money = 20;
            await scanner.ScanNowAsync();
            results.Should().BeEmpty();
        }
        money = 2;
        await scanner.ScanNowAsync();
        results.Should().BeEmpty();
        await scanner.ScanNowAsync();
        results.Should().Equal(eligible ? new[] { purchased } : []);
        if (eligible)
        {
            var sample = scanner.ScanSamples.Freeze().Single(s => s.Kind == "商店购买核对" &&
                s.Frames.Any(f => f.Image.Length == _purchaseBmp!.Length) && s.Result.Contains(purchased));
            sample.Frames.Length.Should().BeGreaterThan(1);
            Assert.Contains(sample.Frames, f => !f.Image.AsSpan().SequenceEqual(sample.Frames[^1].Image));
        }
        int expectedCalls = eligible && unreliableFunds ? 6 : 4;
        _ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()),
            Times.Exactly(expectedCalls));
        if (eligible && unreliableFunds)
            File.WriteAllText(Path.Combine(TestOutput.Directory, "purchase-funds-replay.json"),
                System.Text.Json.JsonSerializer.Serialize(new { ElapsedMs = elapsed.Elapsed.TotalMilliseconds, PurchaseStageBalanceOcrCalls = expectedCalls - 2, BalanceReads = new[] { 4, 20, 2, 2 } }));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("run")]
    [InlineData("connection")]
    public async Task PurchasePipelineKeepsFundsThatDropBeforeCardDisappearance(string reset)
    {
        using var previous = new GameConnectionService();
        using var next = new GameConnectionService();
        var connection = previous;
        var reader = CreateEconomyReader();
        var money = 3;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names, getConnection: () => connection)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader,
            PurchaseTargets = () => new HashSet<string> { "坚守盾牌" },
            AutomaticPurchaseTracking = true,
        };
        var results = new List<string>();
        scanner.PurchasesDetected += (names, _, _) => results.AddRange(names);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        money = 1;
        await Task.Delay(2100);
        await scanner.ScanNowAsync();
        results.Should().BeEmpty();
        if (reset == "run") scanner.ResetEconomy();
        if (reset == "connection") connection = next;
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToList();
        await scanner.ScanNowAsync();
        results.Should().BeEmpty();
        await scanner.ScanNowAsync();
        results.Should().Equal(reset == "none" ? new[] { "坚守盾牌" } : []);
        await scanner.ScanNowAsync();
        _ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Exactly(5));
    }

    [Fact]
    public async Task AutomaticPurchasesDefaultOffAndTogglingRequiresFreshEvidence()
    {
        var reader = CreateEconomyReader();
        var money = 3;
        var targetsRead = 0;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader,
            PurchaseTargets = () => { targetsRead++; return new HashSet<string> { "坚守盾牌" }; },
        };
        var results = new List<string>();
        scanner.PurchasesDetected += (names, _, _) => results.AddRange(names);
        var original = _shopTexts.ToList();
        scanner.AutomaticPurchaseTracking.Should().BeFalse();
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        _shopTexts = original.Where(t => t.Text != "坚守盾牌").ToList(); money = 1;
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        results.Should().BeEmpty(); targetsRead.Should().Be(0);
        _ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Once);
        scanner.AutomaticPurchaseTracking = true;
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        results.Should().BeEmpty("enabling must not apply purchases made while disabled");
        _shopTexts = original; money = 3;
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        _shopTexts = original.Where(t => t.Text != "坚守盾牌").ToList(); money = 1;
        await scanner.ScanNowAsync();
        results.Should().BeEmpty();
        var revision = scanner.RunRevision;
        var economy = scanner.CurrentEconomy;
        scanner.AutomaticPurchaseTracking = false;
        scanner.AutomaticPurchaseTracking = true;
        scanner.RunRevision.Should().BeGreaterThan(revision, "queued purchase events must become stale");
        scanner.CurrentEconomy.Should().BeSameAs(economy, "the toggle does not clear the displayed economy");
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        results.Should().BeEmpty("the partly confirmed purchase must not survive off/on");
    }

    [Fact]
    public async Task DisablingAutomaticPurchasesRejectsAnInFlightFundsRead()
    {
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = CreateEconomyReader(), AutomaticPurchaseTracking = true,
            PurchaseTargets = () => new HashSet<string> { "坚守盾牌" },
        };
        var results = new List<string>();
        scanner.PurchasesDetected += (names, _, _) => results.AddRange(names);
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<OcrTextResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns(() => { entered.TrySetResult(); return release.Task; });
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToList();
        var scan = scanner.ScanNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            scanner.AutomaticPurchaseTracking = false;
        }
        finally { release.TrySetResult([new("1", (1800, 807, 20, 30))]); await scan; }
        await scanner.ScanNowAsync();
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task PendingFastFundsReadsCalibrateOnceAndReturnToReadingOnlyFunds()
    {
        var reader = CreateEconomyReader();
        var money = 2;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader,
            PurchaseTargets = () => new HashSet<string> { "坚守盾牌" },
            AutomaticPurchaseTracking = true,
        };
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        typeof(OcrScannerService).GetField("_nextEconomyRead", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(scanner, DateTime.MinValue);
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToList();
        money = 16;
        for (int i = 0; i < 3; i++) await scanner.ScanNowAsync();
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97), Times.Exactly(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingPurchaseCapturesFreshEvidenceWithoutAnotherWholeShopPass(bool duplicate)
    {
        var money = 2;
        var reader = CreateEconomyReader();
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new("收起", (0, 0, 80, 30))]);
        var captures = 0;
        byte[]? candidate = null;
        using var scanner = new OcrScannerService(() =>
        {
            captures++;
            var frame = NextPurchaseFrame();
            if (captures == 3) candidate = frame;
            return duplicate && captures == 4 ? candidate!.ToArray() : frame;
        }, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
        { CaptureTick = () => _purchaseTick, EconomyReader = reader, AutomaticPurchaseTracking = true, PurchaseTargets = () => new HashSet<string> { "坚守盾牌" } };
        var acquired = new List<string>(); scanner.PurchasesDetected += (names, _, _) => acquired.AddRange(names);
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToArray(); money = 1;
        await scanner.ScanNowAsync();
        if (duplicate)
        {
            acquired.Should().BeEmpty("the immediate recheck returned the same source bytes");
            ReadInterval(scanner).Should().Be(200);
            await scanner.ScanNowAsync();
            acquired.Should().Equal("坚守盾牌");
            ReadInterval(scanner).Should().Be(300);
            return;
        }
        acquired.Should().Equal("坚守盾牌");
        captures.Should().Be(4, "baseline scans plus the missing frame and an independent confirmation frame");
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270), Times.Exactly(3));
        _ocr.Verify(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Exactly(4));
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("round")]
    [InlineData("funds")]
    [InlineData("refresh")]
    [InlineData("prefix-refresh")]
    [InlineData("preparation")]
    [InlineData("connection")]
    [InlineData("display")]
    [InlineData("disabled")]
    [InlineData("unavailable")]
    public async Task LightweightConfirmationRejectsNewOrInvalidEvidence(string change)
    {
        using var previous = new GameConnectionService(); using var next = new GameConnectionService();
        var connection = previous;
        var money = 2; var fresh = false; var buying = false; var postChangeCaptures = 0;
        var reader = CreateEconomyReader();
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new((fresh && change == "funds" ? 2 : money).ToString(), (x, y, 20, 30))]));
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .Returns(() => Task.FromResult<IReadOnlyList<OcrTextResult>>(change == "closed" ? [] : [new("收起", (0, 0, 80, 30))]));
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .Returns(() => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(fresh && change == "round" ? "回合2" : "回合1", (600, 20, 80, 25)),
                new("规程等级7", (160, 40, 150, 25)), new(fresh && change == "preparation" ? "战斗中" : "休息一下", (700, 20, 150, 25))]));
        using var changed = new Bitmap(1920, 1080);
        changed.SetPixel(change == "prefix-refresh" ? 804 : 750, 1005, Color.White);
        using var changedStream = new MemoryStream(); changed.Save(changedStream, ImageFormat.Png);
        OcrScannerService? active = null;
        using var scanner = new OcrScannerService(() =>
        {
            if (!buying || ++postChangeCaptures != 2) return NextPurchaseFrame();
            fresh = true;
            if (change == "connection") connection = next;
            if (change == "display")
                typeof(GameConnectionService).GetField("_captureRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(previous, previous.CaptureRevision + 1);
            if (change == "disabled") active!.AutomaticPurchaseTracking = false;
            return change == "unavailable" ? null : change is "refresh" or "prefix-refresh" ? changedStream.ToArray() : NextPurchaseFrame();
        }, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names,
            getConnection: () => connection)
        { CaptureTick = () => _purchaseTick, EconomyReader = reader, AutomaticPurchaseTracking = true, PurchaseTargets = () => new HashSet<string> { "坚守盾牌" } };
        active = scanner;
        var acquired = new List<string>(); scanner.PurchasesDetected += (names, _, _) => acquired.AddRange(names);
        await scanner.ScanNowAsync(); await scanner.ScanNowAsync();
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToArray(); money = 1; buying = true;
        await scanner.ScanNowAsync();
        postChangeCaptures.Should().Be(2);
        acquired.Should().BeEmpty();
    }

    private long _purchaseTick = Environment.TickCount64;
    private byte[]? _purchaseBmp;

    private byte[] NextPurchaseFrame()
    {
        var frame = (_purchaseBmp ??= ImageBytes.ToBmp(_screenshot)).ToArray();
        _purchaseTick += 200;
        frame[BitConverter.ToInt32(frame, 10)] = (byte)(_purchaseTick / 200);
        return frame;
    }

    private ShopEconomyReader CreateEconomyReader(Func<long>? walletTick = null)
    {
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync([new("回合1", (600, 20, 80, 25)), new("规程等级7", (160, 40, 150, 25)), new("休息一下", (700, 20, 150, 25))]);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 896, 1152, 184))
            .ReturnsAsync([new("升级", (500, 979, 100, 30))]);
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int _, int _, int _) =>
                Task.FromResult<IReadOnlyList<OcrTextResult>>([new(x > 1700 ? "4" : "5", (x, 807, 20, 30))]));
        return walletTick == null ? new ShopEconomyReader(_ocr.Object) : new ShopEconomyReader(_ocr.Object) { WalletTick = walletTick };
    }

    private OcrScannerService CreateScanner(Func<byte[]?> capture, HongxueCompanion.Core.GameState.GameState state,
        Func<GameConnectionService>? getConnection = null, ShopEconomyReader? economyReader = null) => new(
        capture, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure },
        _ocr.Object, state, _names, getConnection: getConnection) { EconomyReader = economyReader };

    [Theory]
    [InlineData(GameCaptureSource.Pc, true)]
    [InlineData(GameCaptureSource.Adb, true)]
    [InlineData(GameCaptureSource.Pc, false)]
    [InlineData(GameCaptureSource.Adb, false)]
    public async Task RoundNineRefreshReadsFirstWalletBeforeFastPurchase(GameCaptureSource source, bool readable)
    {
        using var connection = new GameConnectionService(new() { Source = source });
        var reader = CreateEconomyReader();
        var names = new[] { "黑键", "山", "玛恩纳", "水灯心", "哈洛德", "卡涅利安", "卫戍推荐信" };
        _shopTexts = [new("黑键", (1000, 390, 100, 40)), new("收起", (3500, 370, 160, 60))];
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync([new("回合9", (600, 20, 80, 25)), new("规程等级10", (160, 40, 150, 25)), new("休息一下", (700, 20, 150, 25))]);
        using var image = new Bitmap(1920, 1080);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.Black);
            g.DrawRectangle(Pens.Gold, 1760, 805, 100, 40);
            g.FillRectangle(Brushes.Gold, 1820, 812, 8, 25);
        }
        _purchaseBmp = ImageBytes.Encode(image);
        int? money = 8;
        int probes = 0;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] _, int x, int y, int w, int h) =>
            {
                string? text = x > 1700 ? money?.ToString() : "3";
                if (x == 0 && y == 0 && h > 80) { probes++; text = readable ? "7" : null; }
                else if (x == 0 && y == 0) text = "收起";
                return (IReadOnlyList<OcrTextResult>)(text == null ? [] : [new(text, (x, y, w, h))]);
            });
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), names, getConnection: () => connection)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader, AutomaticPurchaseTracking = true,
            PurchaseTargets = () => names.ToHashSet()
        };
        var purchased = new List<string>();
        scanner.PurchasesDetected += (items, _, _) => purchased.AddRange(items);
        await scanner.ScanNowAsync();
        _shopTexts = [.. names[1..].Select((name, i) => new OcrTextResult(name, (800 + 436 * i, 390, 150, 40))), _shopTexts[^1]];
        money = null;
        await scanner.ScanNowAsync();
        Assert.Equal(1, probes);
        _shopTexts = _shopTexts.Where(t => t.Text != "卡涅利安").ToArray();
        money = 4;
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        Assert.Equal(readable ? ["卡涅利安"] : Array.Empty<string>(), purchased);
        if (readable)
        {
            Assert.Equal(9, scanner.LastPurchase.Round);
            var receipt = Assert.Single(scanner.LastPurchase.Cards);
            Assert.True(receipt.PaidAt > receipt.OfferedAt);
        }
    }

    [Theory]
    [InlineData(GameCaptureSource.Pc)]
    [InlineData(GameCaptureSource.Adb)]
    public async Task ChangedShelfKeepsOneIntermediateCaptureWhileNamesAreBeingRead(GameCaptureSource source)
    {
        using var connection = new GameConnectionService(new() { Source = source, Emulator = EmulatorKind.MuMu });
        _shopTexts = [new("角峰", (800, 390, 90, 40)), new("隐现", (1260, 390, 90, 40)),
            new("山", (1720, 390, 90, 40)), new("坚守盾牌", (2180, 390, 90, 40)),
            new("收起", (3500, 370, 160, 60))];
        string[] names = ["角峰", "隐现", "山", "坚守盾牌"];
        var reader = CreateEconomyReader();
        int captures = 0;
        long now = 0;
        using var scanner = new OcrScannerService(() => ++captures == 1 ? ShelfFrame(1, false) : _screenshot,
            new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, names) { Theme = GameShopTheme.Closure },
            _ocr.Object, new(), names, getConnection: () => connection)
        {
            CaptureTick = () => now, EconomyReader = reader, AutomaticPurchaseTracking = true,
            PurchaseTargets = () => names.ToHashSet()
        };
        await scanner.ScanNowAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .Returns(async (byte[] b, int x, int y, int w, int h) =>
            {
                started.TrySetResult();
                await release.Task;
                return ShopReaderTests.SimulatedShopRegion(_shopTexts, b, x, y, w, h);
            });
        now = 300;
        var scan = scanner.ScanNowAsync();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            int calls = _ocr.Invocations.Count;
            now = 600;
            await scanner.ScanAsync(true);
            now = 900;
            await scanner.ScanAsync(true);
            Assert.Equal(calls, _ocr.Invocations.Count);
            Assert.Equal(3, captures);
        }
        finally { release.SetResult(); await scan; }
        Assert.Equal(600, scanner.TakeShopFrame(connection.CaptureRevision, scanner.RunRevision)?.Tick);
    }

    [Theory]
    [InlineData(GameCaptureSource.Pc)]
    [InlineData(GameCaptureSource.Adb)]
    public async Task ManualFieldTicksBufferWithoutOcrAndReplayInOrder(GameCaptureSource source)
    {
        using var connection = new GameConnectionService(new() { Source = source });
        var reader = CreateEconomyReader();
        int money = 4, captures = 0;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(() => [new(money.ToString(), (1800, 810, 20, 30))]);
        using var scanner = new OcrScannerService(() => { captures++; return NextPurchaseFrame(); }, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names, getConnection: () => connection)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader, AutomaticPurchaseTracking = true,
            PurchaseTargets = () => _names.ToHashSet()
        };
        var purchased = new List<string>();
        scanner.PurchasesDetected += (items, _, _) => purchased.AddRange(items);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var manual = typeof(OcrScannerService).GetField("_manualField", flags)!;
        var queue = (List<OcrScannerService.ShopFrame>)typeof(OcrScannerService).GetField("_shopFrames", flags)!.GetValue(scanner)!;
        manual.SetValue(scanner, 1);
        int calls = _ocr.Invocations.Count;
        money = 1;
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToArray();
        await scanner.ScanAsync(true);
        await scanner.ScanAsync(true);
        await scanner.ScanNowAsync();
        Assert.Equal(calls, _ocr.Invocations.Count);
        Assert.Equal(4, captures);
        Assert.Equal([_purchaseTick - 200, _purchaseTick], queue.Select(f => f.Tick));
        Assert.Empty(purchased);
        manual.SetValue(scanner, 0);
        await scanner.ScanNowAsync();
        Assert.Equal(["坚守盾牌"], purchased);
        Assert.Equal(4, captures);
        Assert.False(scanner.AutomaticLiveField);
        scanner.AutomaticPurchaseTracking = false;
        manual.SetValue(scanner, 1);
        await scanner.ScanAsync(true);
        Assert.Empty(queue);
        Assert.Equal(4, captures);
    }

    [Fact]
    public async Task SlowShopOcrDefersSteadyBacklogButAcceptsDebitAndIndependentPurchaseEvidence()
    {
        var reader = CreateEconomyReader();
        int money = 4;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) =>
                Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        long now = 0;
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names, 500)
        {
            CaptureTick = () => now, EconomyReader = reader, AutomaticPurchaseTracking = true,
            PurchaseTargets = () => _names.ToHashSet()
        };
        var purchased = new List<string>();
        scanner.PurchasesDetected += (items, _, _) => purchased.AddRange(items);
        void Buffer(long tick, byte balance) =>
            scanner.EnqueueShopFrame(new(NextPurchaseFrame(), tick, 0, scanner.RunRevision, [balance]));
        await scanner.ScanNowAsync();
        Buffer(200, 80);
        now = 200;
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270))
            .Returns((byte[] b, int x, int y, int w, int h) =>
            {
                now += 600;
                return Task.FromResult(ShopReaderTests.SimulatedShopRegion(_shopTexts, b, x, y, w, h));
            });
        await scanner.ScanNowAsync();
        Assert.Equal(800, now);
        Buffer(400, 80);
        Buffer(600, 80);
        Buffer(800, 80);
        int calls = _ocr.Invocations.Count;
        await scanner.ScanAsync(true);
        Assert.Equal(calls, _ocr.Invocations.Count);
        var queue = (List<OcrScannerService.ShopFrame>)typeof(OcrScannerService).GetField("_shopFrames",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        Assert.Equal([400L, 800L], queue.Select(f => f.Tick));
        money = 2;
        _shopTexts = _shopTexts.Where(t => t.Text != "坚守盾牌").ToArray();
        Buffer(900, 40);
        Buffer(1050, 40);
        now = 1050;
        await scanner.ScanAsync(true);
        Assert.Equal(["坚守盾牌"], purchased);
    }

    [Fact]
    public async Task StableBufferedShelfReusesOnlyUntilMoneyOrCardChanges()
    {
        string[] names = ["角峰", "隐现", "山", "坚守盾牌"];
        _shopTexts = [new("角峰", (800, 390, 90, 40)), new("隐现", (1260, 390, 90, 40)),
            new("山", (1720, 390, 90, 40)), new("坚守盾牌", (2180, 390, 90, 40)),
            new("收起", (3500, 370, 160, 60))];
        long now = 0;
        using var scanner = new OcrScannerService(() => ShelfFrame(1, false), new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), names)
        {
            CaptureTick = () => now, EconomyReader = CreateEconomyReader(), AutomaticPurchaseTracking = true,
            PurchaseTargets = () => names.ToHashSet()
        };
        int Probes() => _ocr.Invocations.Count(i => i.Method.Name == nameof(IOcrEngine.RecognizeRegionAsync)
            && (int)i.Arguments[3] == 672 && (int)i.Arguments[4] == 270);
        async Task Buffer(byte money, bool refresh = false)
        {
            now += 200;
            scanner.EnqueueShopFrame(new(ShelfFrame((int)(now / 200), false, refresh), now, 0, scanner.RunRevision, [money]));
            await scanner.ScanAsync(true);
        }
        await scanner.ScanAsync(true);
        await Buffer(80);
        var purchases = (ShopPurchaseDetector)typeof(OcrScannerService).GetField("_purchases",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        Assert.True(purchases.HasStableOffer);
        await Buffer(80);
        await Buffer(80);
        Assert.Equal(1, Probes());
        await Buffer(40);
        Assert.Equal(2, Probes());
        await Buffer(40, refresh: true);
        Assert.Equal(3, Probes());
    }

    [Theory]
    [InlineData("peek", 200, true)]
    [InlineData("intervening-refresh", 200, false)]
    [InlineData("next", 120, true)]
    [InlineData("short", 119, false)]
    [InlineData("duplicate", 200, false)]
    [InlineData("refresh", 200, false)]
    public async Task HistoricalPurchaseUsesTheNamedShelfAndOnlyIndependentBufferedEvidence(string followUp, int span, bool expectedPurchase)
    {
        string[] names = ["角峰", "隐现", "山", "坚守盾牌", "棘刺"];
        OcrTextResult[] offers =
        [
            new("角峰", (800, 390, 90, 40)), new("隐现", (1260, 390, 90, 40)),
            new("山", (1720, 390, 90, 40)), new("坚守盾牌", (2180, 390, 90, 40)),
            new("收起", (3500, 370, 160, 60))
        ];
        _shopTexts = offers;
        var reader = CreateEconomyReader();
        int money = 4;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) =>
                Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb, Emulator = EmulatorKind.MuMu });
        var data = (await GarrisonBoardStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")))!;
        int liveCaptures = 0;
        long now = 0;
        using var scanner = new OcrScannerService(() => ShelfFrame(++liveCaptures, false), new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), names, getConnection: () => connection)
        {
            CaptureTick = () => now, EconomyReader = reader, AutomaticPurchaseTracking = true,
            BoardRecognizer = new(data), PurchaseTargets = () => names.ToHashSet(),
        };
        var purchased = new List<string>();
        scanner.PurchasesDetected += (items, _, _) => purchased.AddRange(items);
        await scanner.ScanNowAsync();
        now = 200;
        // Establish the second observation on the normal timer. Manual scans always reread.
        await scanner.ScanAsync(true);
        now = 1400;
        money = 2;
        _shopTexts = offers.Where(t => t.Text != "坚守盾牌").ToArray();
        var candidate = ShelfFrame(3, true);
        scanner.EnqueueShopFrame(new(candidate, 400, connection.CaptureRevision, scanner.RunRevision, [70]));
        var second = followUp == "duplicate" ? candidate.ToArray() : ShelfFrame(4, true, followUp == "refresh");
        if (followUp == "peek")
            scanner.EnqueueShopFrame(new(second, 400 + span, connection.CaptureRevision, scanner.RunRevision, [70]));
        if (followUp == "intervening-refresh")
        {
            scanner.EnqueueShopFrame(new(ShelfFrame(5, true, true), 460, connection.CaptureRevision, scanner.RunRevision, [90]));
            scanner.EnqueueShopFrame(new(second, 600, connection.CaptureRevision, scanner.RunRevision, [70]));
        }
        await scanner.ScanNowAsync();
        liveCaptures.Should().Be(2, "historical evidence must never request a live recheck");
        if (followUp is not ("peek" or "intervening-refresh"))
        {
            purchased.Should().BeEmpty();
            if (followUp == "refresh")
                _shopTexts = _shopTexts.Select(t => t.Text == "角峰" ? t with { Text = "棘刺" } : t).ToArray();
            scanner.EnqueueShopFrame(new(second, 400 + span, connection.CaptureRevision, scanner.RunRevision, [70]));
            await scanner.ScanNowAsync();
        }
        purchased.Should().Equal(expectedPurchase ? ["坚守盾牌"] : []);
        liveCaptures.Should().Be(2);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 672, 270),
            Times.Exactly(followUp == "refresh" ? 2 : 1));
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(7_000_000, 7)]
    public async Task ShopQueueKeepsBalanceEdgesAndFoldsRedundantFramesWithinItsLimits(int bytesPerFrame, int capacity)
    {
        long now = 0;
        using var scanner = new OcrScannerService(() => _screenshot, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
            { CaptureTick = () => now, AutomaticPurchaseTracking = true };
        await scanner.ScanNowAsync();
        var run = scanner.RunRevision;
        void Enqueue(int tick, byte money, byte marker) => scanner.EnqueueShopFrame(new([marker], tick, 0, run, [money]));
        Enqueue(200, 10, 1); Enqueue(400, 10, 2); Enqueue(600, 10, 3); Enqueue(800, 10, 4);
        Enqueue(1000, 17, 5); Enqueue(1200, 17, 6); Enqueue(1400, 17, 5);
        Enqueue(1600, 24, 7); Enqueue(1800, 24, 8); Enqueue(2000, 24, 9);
        now = 2200;
        List<long> ticks = [];
        while (scanner.TakeShopFrame(0, run) is { } observed) ticks.Add(observed.Tick);
        ticks.Should().Equal(200, 800, 1000, 1200, 1400, 1600, 2000);

        var largeFrame = new byte[bytesPerFrame];
        for (int i = 1; i <= 12; i++)
            scanner.EnqueueShopFrame(new(largeFrame, now + 200 * i, 0, run, [(byte)(10 * i)]));
        now += 2600;
        ticks.Clear();
        while (scanner.TakeShopFrame(0, run) is { } observed) ticks.Add(observed.Tick);
        ticks.Should().Equal(Enumerable.Range(13 - capacity, capacity).Select(i => 2200L + 200 * i));
    }

    private static byte[] ShelfFrame(int marker, bool empty, bool refreshed = false)
    {
        using var bitmap = new Bitmap(1920, 1080);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Black);
        for (int edge = 350; edge <= 1270; edge += 230)
            graphics.FillRectangle(Brushes.White, edge, 830, 2, 109);
        for (int slot = 0; slot < (empty ? 3 : 4); slot++)
        {
            var left = 400 + slot * 230;
            for (int stripe = 0; stripe < 12; stripe++)
            {
                var tone = stripe % 2 == 0 ? 100 : 148;
                using var brush = new SolidBrush(Color.FromArgb(tone, tone, tone));
                graphics.FillRectangle(brush, left + stripe * 8, 842, 8, 35);
            }
            graphics.FillRectangle(Brushes.DimGray, left, 945, 90, 128);
            if (refreshed && slot == 0)
                graphics.FillRectangle(Brushes.White, left + 8, 1005, 6, 19);
            else
                graphics.FillRectangle(Brushes.White, left + 5, 1010, 26, 5);
        }
        for (int x = 1750; x < 1830; x += 8)
            graphics.FillRectangle(Brushes.White, x, 995, 4, 30);
        using var markerBrush = new SolidBrush(Color.FromArgb(marker, 0, 0));
        graphics.FillRectangle(markerBrush, 0, 0, 1, 1);
        return ImageBytes.Encode(bitmap);
    }
}
