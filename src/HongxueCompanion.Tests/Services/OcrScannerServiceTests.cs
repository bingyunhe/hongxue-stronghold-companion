using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.GameState;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;
using Moq;

namespace HongxueCompanion.Tests.Services;

public class OcrScannerServiceTests
{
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
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            CaptureScanFrame = () => (image, uncovered),
            CaptureRosterWindow = _ => { recaptures++; return image; },
            BoardRecognizer = new(maps), EconomyReader = new(ocr), LiveReader = new(data, maps), AutomaticLiveField = true
        };
        var (width, height) = ImageBytes.GetDimensions(image);
        var hud = await scanner.EconomyReader.ReadPreparationAsync(image, width, height);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud, confirmRound: true);
        await scanner.ScanNowAsync();
        Assert.Equal(6, scanner.LiveRoster.Observations.Last().Round);
        Assert.Equal(uncovered ? 0 : 1, recaptures);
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
            intervalMs: 500, getConnection: () => connection) { AutomaticPurchaseTracking = true };
        ReadInterval(scanner).Should().Be(500);
        await scanner.ScanNowAsync();
        ReadInterval(scanner).Should().Be(300);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public async Task SameRoundPurchaseSurvivesAnEnemyPanelOrBriefShopFold(bool enemyPanel, bool prolongedFold, bool expectedPurchase)
    {
        var reader = CreateEconomyReader();
        int money = 4;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x,y,20,30))]));
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
            { CaptureTick = () => _purchaseTick, EconomyReader = reader, AutomaticPurchaseTracking = true, PurchaseTargets = () => _names.ToHashSet() };
        var purchased = new List<string>();
        scanner.PurchasesDetected += (names, _, _) => purchased.AddRange(names);
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        var state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
        if (enemyPanel) state.BeginConfirmation();
        var offers = _shopTexts;
        _shopTexts = [];
        await scanner.ScanNowAsync();
        if (prolongedFold) await Task.Delay(3600);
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
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>(
                x == 0 && y == 0 ? _shopTexts : []));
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
            .Returns(() => { entered.TrySetResult(); return release.Task; });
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
            .Returns(() => { entered.TrySetResult(); return release.Task; });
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
        var reader = CreateEconomyReader();
        var money = 4;
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.Is<int>(x => x > 1700), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int _, int _) => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(money.ToString(), (x, y, 20, 30))]));
        var catalog = eligible ? _names.ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
        using var scanner = new OcrScannerService(NextPurchaseFrame, new GarrisonOcrStrategy(),
            new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure }, _ocr.Object, new(), _names)
        {
            CaptureTick = () => _purchaseTick, EconomyReader = reader,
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
            var sample = RecognitionDiagnostics.Samples.Freeze().First(s => s.Kind == "商店购买核对" &&
                s.Frames.Any(f => f.Image.Length == _purchaseBmp!.Length) && s.Result.Contains(purchased));
            sample.Frames.Length.Should().BeGreaterThan(1);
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
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 3840, 540), Times.Exactly(6));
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

    private ShopEconomyReader CreateEconomyReader()
    {
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 1152, 97))
            .ReturnsAsync([new("回合1", (600, 20, 80, 25)), new("规程等级7", (160, 40, 150, 25)), new("休息一下", (700, 20, 150, 25))]);
        _ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 896, 1152, 184))
            .ReturnsAsync([new("升级", (500, 979, 100, 30))]);
        _ocr.Setup(e => e.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int _, int _, int _) =>
                Task.FromResult<IReadOnlyList<OcrTextResult>>([new(x > 1700 ? "4" : "5", (x, 807, 20, 30))]));
        return new ShopEconomyReader(_ocr.Object);
    }

    private OcrScannerService CreateScanner(Func<byte[]?> capture, HongxueCompanion.Core.GameState.GameState state,
        Func<GameConnectionService>? getConnection = null, ShopEconomyReader? economyReader = null) => new(
        capture, new GarrisonOcrStrategy(), new ShopReader(_ocr.Object, _names) { Theme = GameShopTheme.Closure },
        _ocr.Object, state, _names, getConnection: getConnection) { EconomyReader = economyReader };

    [Theory]
    [InlineData("peek", 200, true)]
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
        await scanner.ScanNowAsync();
        now = 1400;
        money = 2;
        _shopTexts = offers.Where(t => t.Text != "坚守盾牌").ToArray();
        var candidate = ShelfFrame(3, true);
        scanner.EnqueueShopFrame(new(candidate, 400, connection.CaptureRevision, scanner.RunRevision, [70]));
        var second = followUp == "duplicate" ? candidate.ToArray() : ShelfFrame(4, true, followUp == "refresh");
        if (followUp == "peek")
            scanner.EnqueueShopFrame(new(second, 400 + span, connection.CaptureRevision, scanner.RunRevision, [70]));
        await scanner.ScanNowAsync();
        liveCaptures.Should().Be(2, "historical evidence must never request a live recheck");
        if (followUp != "peek")
        {
            purchased.Should().BeEmpty();
            if (followUp == "refresh")
                _shopTexts = _shopTexts.Select(t => t.Text == "角峰" ? t with { Text = "棘刺" } : t).ToArray();
            scanner.EnqueueShopFrame(new(second, 400 + span, connection.CaptureRevision, scanner.RunRevision, [70]));
            await scanner.ScanNowAsync();
        }
        purchased.Should().Equal(expectedPurchase ? ["坚守盾牌"] : []);
        liveCaptures.Should().Be(2);
        _ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, 3840, 540),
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
