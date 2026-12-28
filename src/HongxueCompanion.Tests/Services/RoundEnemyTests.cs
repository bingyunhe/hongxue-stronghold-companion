using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.Data;
using System.Runtime.InteropServices;
using System.Drawing;
using Moq;
using System.Drawing.Imaging;
using System.Reflection;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed partial class RoundEnemyTests
{
    [Theory]
    [InlineData("palace-round1-enemy-panel.png", true)]
    [InlineData("palace-round4-expanded-board.png", false)]
    public void PalaceHeadingDistinguishesThePanelFromCovenantIcons(string file, bool open)
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        using var probe = frame.Clone(RoundEnemyReader.ProbeArea(frame.Size), frame.PixelFormat);
        Assert.Equal(open, RoundEnemyReader.ProbeVisible(probe, frame.Size));
        Assert.Equal(open, !RoundEnemyReader.Inspect(frame, false).Title.IsEmpty);
    }

    [Fact]
    public void PalaceTwoEnemyPanelEndsAtTheRimAboveTheTileShadow()
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "palace-round1-enemy-panel.png"));
        var layout = RoundEnemyReader.Inspect(frame, false);
        Assert.InRange(layout.Names.Bottom, 344, 346);
        Assert.True(layout.StartsAtTop);
        Assert.False(layout.FullHeightWithoutThumb);
        Assert.False(layout.Scrolled);
        Assert.False(layout.MoreBelow);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ThreeEnemiesReturnAfterAtMostOneDownwardProbe(bool brokenRim, bool manualOnly)
    {
        string samples = Path.Combine(AppContext.BaseDirectory, "TestData");
        using var panel = new Bitmap(Path.Combine(samples, "palace-round8-enemy-panel.png"));
        if (brokenRim)
        {
            using var graphics = Graphics.FromImage(panel);
            graphics.FillRectangle(Brushes.Black, 1166, 457, 10, 7);
        }
        var layout = RoundEnemyReader.Inspect(panel, false);
        if (!brokenRim) Assert.Equal(460, layout.Names.Bottom);
        Assert.Equal((0, 0), (layout.ThumbTop, layout.ThumbBottom));
        Assert.True(layout.StartsAtTop);
        Assert.Equal(!brokenRim, layout.EndsAtBottom);

        // The return frame is simulated: keep the round-eight HUD and replace the open panel with the palace board.
        using var board = new Bitmap(panel);
        using (var closed = new Bitmap(Path.Combine(samples, "palace-round4-expanded-board.png")))
        using (var graphics = Graphics.FromImage(board))
        {
            var area = new Rectangle(730, 58, 465, 420);
            graphics.DrawImage(closed, area, area, GraphicsUnit.Pixel);
        }
        var open = ImageBytes.Encode(panel);
        var returned = ImageBytes.Encode(board);
        var live = manualOnly ? returned : open;
        var clicks = new List<Point>();
        int scrolls = 0;
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        int captures = 0, backgroundFrames = 0;
        using var connection = manualOnly
            ? new GameConnectionService(new() { Source = HongxueCompanion.Core.Models.GameCaptureSource.Adb })
            : new GameConnectionService();
        using var scanner = new OcrScannerService(() => { captures++; return live; }, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], intervalMs: 120, getConnection: () => connection)
        {
            AutoRecognitionEnabled = !manualOnly, AutomaticRoundEnemies = manualOnly,
            CaptureScanFrame = () => { backgroundFrames++; return (live, false); },
            RoundEnemyReader = new(ocr, routes), EconomyReader = new(ocr),
            RoundEnemyScroll = (_, _, _, _, pulses) => { Assert.True(pulses > 0); scrolls++; return true; },
            SendCapturedClick = (_, point, _, _) => { clicks.Add(point); live = manualOnly && clicks.Count == 1 ? open : returned; return ClickResult.Sent; }
        };
        if (manualOnly)
        {
            Assert.Null(await scanner.RequestRoundEnemyReadAsync());
            Assert.True(SpinWait.SpinUntil(() => !OcrScannerServiceTests.TimerEnabled(scanner, "_scanTimer"), 15000));
            int finished = captures;
            await scanner.ScanAsync(periodic: true);
            await scanner.ScanNowAsync();
            Assert.Equal(finished, captures);
            Assert.Equal(0, backgroundFrames);
            Assert.False(OcrScannerServiceTests.TimerEnabled(scanner, "_panelProbeTimer"));
            Assert.False(OcrScannerServiceTests.TimerEnabled(scanner, "_shopFrameTimer"));
        }
        else
        {
            var hud = await scanner.EconomyReader.ReadPreparationAsync(open, panel.Width, panel.Height);
            Assert.Equal(8, hud.Round);
            var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
            tracker.Observe(hud);
            tracker.Observe(hud);
            Assert.Null(scanner.RequestRoundEnemyRead());
            await scanner.ObserveRoundEnemiesAsync(open, hud, true, connection, scanner.RunRevision,
                connection.CaptureRevision, Environment.TickCount64);
        }
        Assert.Equal(["Dor-1号失败品", "莱茵生命防卫科高级成员", "弧光镜卫"], scanner.CurrentRoundEnemies!.Names);
        Assert.True(scanner.CurrentRoundEnemies.HasCompleteList);
        Assert.Equal(brokenRim ? 1 : 0, scrolls);
        if (manualOnly) Assert.Equal(RoundEnemyReader.Inspect(board, true).Button, clicks[0]);
        var click = Assert.Single(clicks.Skip(manualOnly ? 1 : 0));
        Assert.InRange(click.X, 479, 485);
        Assert.InRange(click.Y, 29, 35);
        Assert.Equal("已返回棋盘。", scanner.CurrentRoundEnemies.Hint);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualOnlyReadStopsOnCaptureLossOrTimeout(bool timeout)
    {
        using var frame = new Bitmap(1280, 720);
        var bytes = ImageBytes.Encode(frame);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(engine => engine.RecognizeRegionAsync(bytes, 0, 0, 768, 64))
            .ReturnsAsync([new("回合14", default), new("休息一下", default)]);
        int captures = 0;
        using var scanner = new OcrScannerService(() => ++captures == 1 ? bytes : null,
            new GarrisonOcrStrategy(), new ShopReader(ocr.Object, []), ocr.Object, new(), [])
        {
            AutoRecognitionEnabled = false, ShowPlacementOverlay = true, EconomyReader = new(ocr.Object), RoundEnemyReader = new(ocr.Object),
            CaptureTick = () => Environment.TickCount64 + (timeout ? 16000 : 0)
        };
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scanner.PlacementOverlayPauseChanged += () => { if (!scanner.PlacementOverlayPaused) resumed.TrySetResult(); };
        Assert.Null(await scanner.RequestRoundEnemyReadAsync());
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(SpinWait.SpinUntil(() => !OcrScannerServiceTests.TimerEnabled(scanner, "_scanTimer"), 5000));
        Assert.False(scanner.CurrentRoundEnemies!.IsReading);
        Assert.Contains(timeout ? "超时" : "未取得游戏画面", scanner.CurrentRoundEnemies.Hint);
        await scanner.ScanAsync(periodic: true);
        Assert.Equal(timeout ? 1 : 2, captures);
    }

    [Theory]
    [InlineData("clipped")]
    [InlineData("unread")]
    [InlineData("portrait-moved")]
    public void StationaryProbeCannotCompleteAnUnverifiedPage(string scene)
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "palace-round8-enemy-panel.png"));
        var layout = RoundEnemyReader.Inspect(frame, false);
        var image = ImageBytes.Encode(frame);
        var stamp = RoundEnemyReader.PageStamp(frame, layout);
        var read = new RoundEnemyReadResult(["弧光镜卫"], [], true, false, scene == "unread", "敌人", 0)
        {
            Rows = [new("敌人", "弧光镜卫", .45, scene == "clipped")]
        };
        var wheel = new PendingEnemyWheel(default, image, layout, read, false, 0) { Settlement = new(stamp, 0, 0) };
        Assert.False(wheel.ObservePosition(image, frame, layout, stamp, 100));
        if (scene == "portrait-moved")
        {
            using var g = Graphics.FromImage(frame);
            g.FillRectangle(Brushes.White, layout.Title.Left, layout.Names.Bottom - 12, 24, 8);
        }
        Assert.False(wheel.ObservePosition(ImageBytes.Encode(frame), frame, layout, stamp, 700));
        Assert.False(wheel.AtBottom);
    }

    [Theory]
    [InlineData("track")]
    [InlineData("thumb")]
    [InlineData("broken-rim")]
    [InlineData("full-height")]
    public void WidePalacePanelNeedsAnIntactRimAndClearTrackAboveTheViewportLimit(string scene)
    {
        using var panel = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "palace-round8-enemy-panel.png"));
        using (var graphics = Graphics.FromImage(panel))
        {
            if (scene == "full-height")
            {
                using var foot = panel.Clone(new Rectangle(0, 435, panel.Width, 65), panel.PixelFormat);
                graphics.DrawImageUnscaled(foot, 0, 450);
            }
            else if (scene == "broken-rim") graphics.FillRectangle(Brushes.Black, 1166, 457, 10, 7);
            else
            {
                using var ink = new SolidBrush(scene == "track" ? Color.FromArgb(42, 42, 42) : Color.Gray);
                graphics.FillRectangle(ink, 1170, 160, 4, 190);
            }
        }
        var layout = RoundEnemyReader.Inspect(panel, false);
        Assert.False(layout.Title.IsEmpty);
        Assert.Equal(scene != "thumb", layout.StartsAtTop);
        Assert.False(layout.EndsAtBottom);
        Assert.Equal(scene == "thumb", layout.Scrolled);
        Assert.Equal(scene != "thumb", layout.FullHeightWithoutThumb);
        if (scene == "full-height") Assert.InRange(layout.Names.Bottom, 474, 476);
    }

    [Theory]
    [InlineData("palace-round1-enemy-panel.png", 1)]
    [InlineData("palace-round4-expanded-board.png", 4)]
    public async Task PalaceReturnTargetIsTheDarkDigitInsideTheRecognizedRound(string file, int round)
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        var bytes = ImageBytes.Encode(frame);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var (hud, label, _) = await new ShopEconomyReader(ocr).ReadPreparationEvidenceAsync(bytes, frame.Width, frame.Height);
        Assert.Equal(round, hud.Round);
        var badge = OcrScannerService.RoundDigitBadge(BmpPixels.TryRead(bytes)!, label);
        Assert.InRange(badge.Left + badge.Width / 2, 479, 485);
        Assert.InRange(badge.Top + badge.Height / 2, 29, 35);

        using (var graphics = Graphics.FromImage(frame))
            graphics.FillRectangle(Brushes.LightGray, 459, 22, 46, 20);
        Assert.True(OcrScannerService.RoundDigitBadge(BmpPixels.TryRead(ImageBytes.Encode(frame))!, label).IsEmpty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstDesktopRequestFocusesAndConfirmsTheRoundFromOneFrame(bool preparation)
    {
        using var frame = new Bitmap(1280, 720);
        var bytes = ImageBytes.Encode(frame);
        var ocr = new Moq.Mock<IOcrEngine>();
        ocr.Setup(engine => engine.RecognizeRegionAsync(bytes, 0, 0, 768, 64)).ReturnsAsync(preparation
            ? [new("回合14", default), new("休息一下", default)] : [new("回合14", default)]);
        using var connection = new GameConnectionService();
        var game = new IntPtr(123);
        var focused = IntPtr.Zero;
        int captures = 0;
        using var scanner = new OcrScannerService(() =>
        {
            Assert.Equal(game, focused);
            captures++;
            return bytes;
        }, new GarrisonOcrStrategy(), new ShopReader(ocr.Object, []), ocr.Object, new(), [], getConnection: () => connection)
        { EconomyReader = new ShopEconomyReader(ocr.Object) };
        Assert.Null(scanner.CurrentEconomy);
        var hint = await scanner.RequestDesktopRoundEnemyReadAsync(connection, game, () => focused, window =>
        { Assert.True(scanner.BoardMarkersHidden); focused = window; return true; });
        Assert.Equal(preparation, scanner.BoardMarkersHidden);
        Assert.Equal(1, captures);
        if (!preparation)
        {
            Assert.Contains("整备阶段", hint);
            Assert.Null(scanner.CurrentRoundEnemies);
            return;
        }
        Assert.Null(hint);
        Assert.Equal(14, scanner.CurrentEconomy!.Round);
        Assert.True(scanner.CurrentRoundEnemies!.IsReading);
    }

    [Fact]
    public async Task ManualRequestRefreshesCompletedRoundFourteenBeforeReadingHiddenRound()
    {
        using var frame = new Bitmap(1280, 720);
        DrawEnemyButton(frame, 255);
        using (var graphics = Graphics.FromImage(frame))
        {
            ShopEconomyReaderTests.DrawBadge(graphics, new(485, 22, 32, 18), Brushes.Cyan, Brushes.Black);
        }
        var bytes = ImageBytes.Encode(frame);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(engine => engine.RecognizeRegionAsync(bytes, 0, 0, 768, 64))
            .ReturnsAsync([new("回合", (445, 21, 31, 21)), new("??", (485, 22, 32, 18)),
                new("休息一下", (623, 21, 70, 21))]);
        using var connection = new GameConnectionService();
        var clicks = new List<Point>();
        using var scanner = new OcrScannerService(() => bytes, new GarrisonOcrStrategy(), new ShopReader(ocr.Object, []),
            ocr.Object, new(), [], getConnection: () => connection)
        {
            EconomyReader = new ShopEconomyReader(ocr.Object), RoundEnemyReader = new RoundEnemyReader(ocr.Object),
            SendCapturedClick = (_, point, _, _) => { clicks.Add(point); return ClickResult.Sent; }
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(new(14, null, null, false, "规程等级15", true), confirmRound: true);
        var state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        state.Observe(14);
        state.ApplyRead(new(["源石虫"], [], true, true, false, "敌人", 0));
        Assert.True(scanner.CurrentRoundEnemies!.HasCompleteList);

        var game = new IntPtr(123);
        Assert.Null(await scanner.RequestDesktopRoundEnemyReadAsync(connection, game, () => game, _ => false));
        Assert.Equal(15, scanner.CurrentEconomy!.Round);
        Assert.Equal(15, scanner.CurrentRoundEnemies!.Round);
        Assert.True(scanner.CurrentRoundEnemies.IsReading);
        Assert.Empty(scanner.CurrentRoundEnemies.Names);
        await scanner.ObserveRoundEnemiesAsync(bytes, null, sceneRecognized: false, connection,
            scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
        Assert.Equal(RoundEnemyReader.Inspect(frame, locateButton: true).Button!.Value, Assert.Single(clicks));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DarkEdgeAndBrightIconsRequireThePanelGutter(bool panel)
    {
        using var frame = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(frame))
        {
            graphics.Clear(Color.FromArgb(30, 29, 28));
            graphics.FillRectangle(Brushes.White, 1184, 117, 30, 14);
            if (!panel) graphics.FillRectangle(Brushes.Tan, 1265, 164, 30, 84);
        }
        using var probe = frame.Clone(RoundEnemyReader.ProbeArea(frame.Size), frame.PixelFormat);
        Assert.Equal(panel, RoundEnemyReader.ProbeVisible(probe, frame.Size));
        Assert.Equal(panel, !RoundEnemyReader.Inspect(frame, false).Title.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoopExclusionsKeepRotationAndBansAndAllowTheOtherPlayersCustomOperators(bool withBan)
    {
        var engine = new Moq.Mock<IOcrEngine>().Object;
        IReadOnlySet<string> rotated = new HashSet<string> { "矩", "乌有" };
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(engine, []), engine, new(), [])
        { RotatedOutFieldOperators = rotated };
        Assert.Same(rotated, scanner.ReviewExclusions(personal: false));
        Assert.Same(rotated, scanner.ReviewExclusions(personal: true));

        scanner.SetReviewExclusions(new HashSet<string> { "仅个人未携带" }, withBan ? new HashSet<string> { "全局禁用" } : null);
        var global = withBan ? rotated.Append("全局禁用") : rotated;
        Assert.True(scanner.ReviewExclusions(personal: false)!.SetEquals(global));
        Assert.True(scanner.ReviewExclusions(personal: true)!.SetEquals(global.Append("仅个人未携带")));

        scanner.SetReviewExclusions(null);
        Assert.True(scanner.ReviewExclusions(personal: false)!.SetEquals(rotated));
        Assert.True(scanner.ReviewExclusions(personal: true)!.SetEquals(rotated));
    }

    [Theory]
    [InlineData((int)ClickResult.Sent, (int)ClickResult.Sent, true)]
    [InlineData((int)ClickResult.NotForeground, (int)ClickResult.Sent, false)]
    [InlineData((int)ClickResult.Covered, (int)ClickResult.Sent, false)]
    [InlineData((int)ClickResult.MouseBusy, (int)ClickResult.Sent, false)]
    [InlineData((int)ClickResult.Sent, (int)ClickResult.Covered, false)]
    public void NativeWheelRechecksItsTargetAndRestoresThePointer(int before, int after, bool expected)
    {
        var initial = new Point(30, 50);
        var target = new Point(-80, 250);
        Point cursor = initial;
        var checks = 0;
        var sent = new List<(int Delta, int Pulses)>();
        for (int i = 0; i < 2; i++)
        {
            checks = 0;
            Assert.Equal((ClickResult)(before != (int)ClickResult.Sent ? before : after), MaaScrollService.Dispatch((IntPtr)1, target, -480, 2,
                (_, x, y) =>
                {
                    Assert.Equal(target, new Point(x, y));
                    return (ClickResult)(checks++ == 0 ? before : after);
                }, () => cursor, point => { cursor = point; return true; },
                (delta, pulses) => { sent.Add((delta, pulses)); return true; }));
            Assert.Equal(initial, cursor);
            Assert.Equal(before == (int)ClickResult.Sent ? 2 : 1, checks);
        }
        Assert.Equal(expected ? [(-480, 2), (-480, 2)] : [], sent);
    }

    [Fact]
    public void NativeWheelLeavesThePointerWhereThePlayerMovedIt()
    {
        var pointer = new Point(30, 50);
        var target = new Point(130, 250);
        var playerPosition = new Point(50, 300);
        Assert.Equal(ClickResult.Sent, MaaScrollService.Dispatch((IntPtr)1, target, -480, 1,
            (_, _, _) => ClickResult.Sent, () => pointer, point => { pointer = point; return true; },
            (_, _) => { pointer = playerPosition; return true; }));
        Assert.Equal(playerPosition, pointer);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesktopBossHeadingBelowThumbDoesNotFinishEnemyList()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_BOSS_ENEMY_PANEL") is not { } path) return;
        var image = File.ReadAllBytes(path);
        using var stream = new MemoryStream(image);
        using var frame = new Bitmap(stream);
        var layout = RoundEnemyReader.Inspect(frame, true);
        Assert.InRange(layout.Names.Bottom, 534, 536);
        Assert.True(layout.Scrolled);
        Assert.True(layout.MoreBelow);
        Assert.False(layout.EndsAtBottom);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var page = await new RoundEnemyReader(ocr, routes).ReadAsync(image, frame, layout, mode: "规程等级10", round: 14);
        Assert.NotNull(page);
        Assert.Contains("访问团新兵", page.Names);
        Assert.False(page.EndsAtBottom);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesktopRoundFourSmallScrollFramesIncreaseNextWheelStep()
    {
        string dir = Environment.GetEnvironmentVariable("ASPASSISTANT_DESKTOP_BOARD_REPLAY")
            ?? Path.Combine(AppContext.BaseDirectory, "TestData", "desktop-board-replay");
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var reader = new RoundEnemyReader(ocr);
        RoundEnemyReader.Layout? previous = null;
        RoundEnemyReadResult? read = null;
        for (int page = 3; page <= 6; page++)
        {
            string path = Path.Combine(dir, $"enemy4-page{page}.png");
            using var image = new Bitmap(path);
            var layout = RoundEnemyReader.Inspect(image, false);
            Assert.True(layout.MoreBelow);
            if (previous is { } prior)
                Assert.InRange(OcrScannerService.NextWheelPulses(1, prior.ThumbBottom - prior.ThumbTop,
                    layout.ThumbTop - prior.ThumbTop), 2, 8);
            read = await reader.ReadAsync(File.ReadAllBytes(path), image, layout, read, "终极模拟", 4);
            Assert.Contains("码头水手", read!.Names);
            previous = layout;
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesktopRoundNineSyncsReviewedRosterFromOneCapture()
    {
        string dir = Environment.GetEnvironmentVariable("ASPASSISTANT_DESKTOP_BOARD_REPLAY")
            ?? Path.Combine(AppContext.BaseDirectory, "TestData", "desktop-board-replay");
        var bytes = File.ReadAllBytes(Path.Combine(dir, "field9.png"));
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await HongxueCompanion.Core.Data.GarrisonBoardStore.LoadAsync(data))!;
        var store = new HongxueCompanion.Core.Data.JsonDataStore(data);
        var operators = (await store.LoadOperatorsAsync()).ToDictionary(o => o.Name);
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = HongxueCompanion.Core.Models.GameCaptureSource.Adb });
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return bytes; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
            FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier)
        };
        var pool = new HongxueCompanion.Core.Models.DeployPoolState();
        var ownership = new DeployOwnership(pool);
        scanner.FieldOwnershipChanged += evidence => ownership.Observe(evidence);
        await scanner.ReadLiveFieldAsync();
        var frame = Assert.Single(scanner.LiveRoster.Observations);
        Assert.Equal(9, frame.Round);
        Assert.Equal(7, scanner.LiveRoster.Units.Count(u => !u.Mark.Slot.Bench));
        Assert.Equal(4, scanner.LiveRoster.Units.Count(u => u.Mark.Slot.Bench));
        foreach (var (slot, name) in new[] { ("B5","乌啾"), ("B6","烈夏"), ("A6","赫拉格") })
            Assert.True(scanner.SetLiveIdentity(scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == slot), name));
        Assert.Empty(pool.Owned);
        Assert.False(scanner.SyncDisplayedField(frame));
        var reviewed = Assert.Single(scanner.LiveRoster.Observations);
        Assert.Same(frame.Frame, reviewed.Frame);
        Assert.True(scanner.SyncDisplayedField(reviewed));
        var bench = scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "整备区右起第4席");
        Assert.True(scanner.SetLiveIdentity(bench, "怒潮凛冬"));
        var candidates = pool.Owned.SelectMany(n => Enumerable.Range(0, pool.CountOf(n))
            .Select(copy => new HongxueCompanion.Core.Models.PlacementCandidate(n, false, copy))).ToList();
        var (covenants, _) = await store.LoadCovenantsAsync();
        var plan = new PlacementPlanner(operators, covenants).Plan(maps.Find(frame.Map)!, candidates,
            new PlacementOptions { FieldCount = 8, Seed = 1 });
        Assert.Contains(candidates, c => c.Name == "怒潮凛冬");
        Assert.Equal(11, candidates.Count);
        Assert.Equal(8, plan.Placed.Count);
        Assert.Equal(3, plan.Bench.Count);
        Assert.Equal(1, captures);
    }

    [Theory]
    [InlineData(1, 320, 10, 8)]
    [InlineData(8, 320, 96, 8)]
    [InlineData(4, 320, 288, 2)]
    [InlineData(1, 320, 0, 1)]
    public void DesktopWheelUsesMeasuredTravelToKeepPagesOverlapping(int sent, int height, int travel, int next)
        => Assert.Equal(next, OcrScannerService.NextWheelPulses(sent, height, travel));

    [Theory]
    [InlineData(false, 322, 457, 2)]
    [InlineData(false, 120, 457, 1)]
    [InlineData(false, 0, 457, 1)]
    [InlineData(true, 322, 457, 1)]
    public void InitialWheelOnlyUsesTwoPulsesWhenTheDesktopThumbGuaranteesOverlap(bool adb, int thumb, int track, int expected)
        => Assert.Equal(expected, OcrScannerService.InitialWheelPulses(adb, thumb, track));

    [Theory]
    [InlineData(623, 1108, 1680, true)]
    [InlineData(642, 1108, 1680, false)]
    [InlineData(623, 1110, 1665, false)]
    public void TallListNeedsAnOuterRimAboveTheScrollLimit(int bottom, int left, int right, bool endsAtBottom)
    {
        using var panel = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.White, 1174, 110, 32, 12);
            graphics.FillRectangle(Brushes.Gray, left, bottom, right - left + 1, 1);
        }

        var layout = RoundEnemyReader.Inspect(panel, false);
        Assert.False(layout.Title.IsEmpty);
        Assert.Equal(0, layout.ThumbBottom);
        Assert.False(layout.BottomUnknown);
        Assert.True(layout.StartsAtTop);
        Assert.Equal(endsAtBottom, layout.EndsAtBottom);
        Assert.Equal(!endsAtBottom, layout.FullHeightWithoutThumb);
    }

    [Theory]
    [InlineData("规程等级13", 5, "敌人", false)]
    [InlineData("规程等级13", 5, "悬赏", false)]
    [InlineData("规程等级13", 14, "敌人", false)]
    [InlineData("极速模拟", 9, "领袖", false)]
    public async Task HeadingAloneCannotFinishAnUnverifiedRoster(string mode, int round, string heading, bool singlePage)
    {
        using var panel = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var reader = new RoundEnemyReader(new OversizedNameOcr { Heading = heading }, routes);
        var layout = RoundEnemyReader.Inspect(panel, false) with { BottomUnknown = true };
        var read = await reader.ReadAsync(ImageBytes.Encode(panel), panel, layout, mode: mode, round: round);
        Assert.Equal(singlePage, read!.EndsAtBottom);
        Assert.True(read.StartsAtTop);
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DesertRoundFourteenKeepsTheEnemySectionAcrossSmallScroll(int attempt)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } directory) return;
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var reader = new RoundEnemyReader(ocr, routes);
        RoundEnemyReadResult? previous = null;
        var pages = new List<RoundEnemyReadResult>();
        foreach (int step in new[] { 3, 4 })
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, $"enemy-{attempt}-{step}.png"));
            using var stream = new MemoryStream(bytes);
            using var frame = new Bitmap(stream);
            var layout = RoundEnemyReader.Inspect(frame, true);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var read = await reader.ReadAsync(bytes, frame, layout, previous, "规程等级4", 14);
            Assert.NotNull(read);
            File.AppendAllText(Path.Combine(TestOutput.Directory, $"desert-enemy-{attempt}.txt"),
                $"{step}: {layout}, names={string.Join(",",read.Names)}, leaders={string.Join(",",read.Leaders)}, bottom={read.EndsAtBottom}, time={watch.ElapsedMilliseconds}ms\n");
            pages.Add(read);
            previous = read;
        }
        Assert.All(pages, page =>
        {
            Assert.Contains("萨卡兹枯朽辟路前锋", page.Names);
            Assert.False(page.EndsAtBottom);
        });
        Assert.Contains(pages[0].Leaders,n=>n.Contains("萨米的意志"));
        Assert.Contains("冰爆源石虫",pages[1].Names);

        var board = File.ReadAllBytes(Path.Combine(directory, $"enemy-{attempt}-0.png"));
        var top = File.ReadAllBytes(Path.Combine(directory, $"enemy-{attempt}-3.png"));
        var scrolled = File.ReadAllBytes(Path.Combine(directory, $"enemy-{attempt}-4.png"));
        var live = board;
        int clicks = 0, scrolls = 0;
        using var connection = new GameConnectionService();
        using var scanner = new OcrScannerService(() => live, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = reader, EconomyReader = new(ocr),
            SendCapturedClick = (_, _, _, _) => { live = ++clicks == 1 ? top : board; return ClickResult.Sent; },
            RoundEnemyScroll = (_, _, _, _, _) =>
            {
                // The recording ends on this page. Further wheel input has no recorded frame.
                live = scrolled;
                return ++scrolls == 1;
            }
        };
        var hud = new ShopEconomy(14, 0, 0, false, "规程等级4", true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        Task Observe(byte[] frame) => scanner.ObserveRoundEnemiesAsync(frame, hud, true, connection,
            scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
        await Observe(board);
        Assert.Equal(1, clicks);
        await Observe(top);
        Assert.Equal(2, scrolls);
        Assert.True(scanner.CurrentRoundEnemies!.IsPartial);
        Assert.Contains("冰爆源石虫", scanner.CurrentRoundEnemies.Names);
    }

    [Theory]
    [InlineData("10")]
    [InlineData("11")]
    [InlineData("12")]
    [InlineData("13")]
    [InlineData("14")]
    public void PaleBadgeRequiresInkAndRejectsAnOpenRimAroundDisconnectedFill(string digits)
    {
        using var frame = new Bitmap(180, 80);
        var badge = new Rectangle(57, 19, 39, 20);
        var label = new Rectangle(31, 20, 61, 18);
        Rectangle Locate() => OcrScannerService.RoundDigitBadge(BmpPixels.TryRead(ImageBytes.Encode(frame))!, label);
        using var g = Graphics.FromImage(frame);
        g.Clear(Color.Black);
        g.FillRectangle(Brushes.LightGray, badge);
        Assert.True(Locate().IsEmpty);
        using var font = new Font("Arial", 19, FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(digits, font, Brushes.Black, badge, center);
        Assert.Equal(badge, Locate());
        if (digits != "10") return;

        // Closed zero and a heavy one leave less than 72% in the outside component.
        g.FillRectangle(Brushes.LightGray, badge);
        g.FillRectangle(Brushes.Black, 66, 22, 4, 14);
        g.FillRectangle(Brushes.Black, 74, 21, 15, 16);
        g.FillRectangle(Brushes.LightGray, 77, 24, 9, 10);
        Assert.Equal(badge, Locate());
        g.FillRectangle(Brushes.Black, 80, 19, 2, 5);
        Assert.True(Locate().IsEmpty);
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(5, "ASPASSISTANT_DESERT_ROUND5", "妖怪、妖怪MKII、御4")]
    [InlineData(7, "ASPASSISTANT_ROUND7_PANEL", "普通囚犯、老练囚犯、拳师囚犯")]
    [InlineData(10, "ASPASSISTANT_ROUND10_PANEL", "萨卡兹子裔工匠组长、萨卡兹子裔改装补给车、萨卡兹子裔链术师组长")]
    public async Task DesertReadsThreeUnclippedEnemiesAndVerifiesTheReturn(int round, string variable, string names)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { } path) return;
        using var panel = new Bitmap(path);
        await VerifyDesertReturn(panel, round, names, $"desert-round{round}");
    }

    [Theory]
    [InlineData(1280, 720, 1)]
    [InlineData(1600, 900, 1)]
    [InlineData(1920, 1080, 1)]
    [InlineData(3200, 1800, 2)]
    public void RoundEnemyReturnOnlyToleratesBottomRimNoise(int width, int height, int allowance)
    {
        var size = new Size(width, height);
        var layout = new RoundEnemyReader.Layout(new(10, 10, 50, 30), new(50, 60, 300, height / 2),
            null, false, true, false) { ThumbTop = 117, ThumbBottom = 356 };
        bool Same(RoundEnemyReader.Layout changed) => OcrScannerService.SameReturnLayout(layout, changed, size);
        var names = layout.Names;
        names.Height += allowance;
        var jitter = layout with { Names = names, Button = new Point(18, 18) };
        Assert.True(Same(jitter));
        Assert.True(OcrScannerService.SameReturnLayout(jitter, layout, size));
        Assert.False(Same(jitter with { Title = new(10, 11, 50, 30) }));
        Assert.False(Same(jitter with { ThumbTop = 118, ThumbBottom = 357 }));
        Assert.False(Same(jitter with { Scrolled = false }));
        Assert.False(Same(jitter with { BottomUnknown = true }));
        Assert.False(Same(jitter with { MoreBelow = true }));
        Assert.False(Same(jitter with { HasBountyHeading = true }));
        Assert.False(Same(jitter with { WideScrollablePanel = true }));
        names.Height++;
        Assert.False(Same(layout with { Names = names }));
        Assert.False(OcrScannerService.SameReturnLayout(jitter, layout with { Names = names }, size, layout.Names.Bottom));
        names = layout.Names;
        names.Y++;
        Assert.False(Same(layout with { Names = names }));
        names = layout.Names;
        names.Width++;
        Assert.False(Same(layout with { Names = names }));
    }

    [Fact]
    public void SameWheelPageIgnoresOnlyTheUnsharedBottomRim()
    {
        using var frame = new Bitmap(160, 90);
        using var graphics = Graphics.FromImage(frame);
        graphics.Clear(Color.Black);
        var prior = new RoundEnemyReader.Layout(new(10, 5, 50, 10), new(40, 20, 100, 50), null, false, false, true);
        var original = ImageBytes.Encode(frame);
        var taller = prior with { Names = new(40, 20, 100, 51) };
        graphics.FillRectangle(Brushes.White, 10, 70, 130, 1);
        var jitter = ImageBytes.Encode(frame);
        bool Same(RoundEnemyReader.Layout layout) => OcrScannerService.SameWheelPage(original, prior, jitter, frame, layout);

        Assert.True(Same(taller));
        Assert.True(OcrScannerService.SameWheelPage(jitter, taller, original, frame, prior));
        Assert.False(Same(prior with { Names = new(40, 20, 100, 52) }));
        Assert.False(Same(prior with { Names = new(41, 20, 100, 50) }));
        Assert.False(Same(prior with { Names = new(40, 21, 100, 50) }));
        Assert.False(Same(prior with { Names = new(40, 20, 101, 50) }));
        Assert.False(Same(taller with { Title = new(10, 6, 50, 10) }));
        Assert.False(Same(taller with { ThumbTop = 1 }));
        Assert.False(Same(taller with { ThumbBottom = 1 }));
        foreach (int x in new[] { 20, 60 })
        {
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.White, x, 69, 5, 1);
            Assert.False(OcrScannerService.SameWheelPage(original, prior, ImageBytes.Encode(frame), frame, taller));
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task RoundTenFeedbackFramesReturnExactlyOnce()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_ROUND10_MARKS") is not { } files) return;
        foreach (var path in files.Split(Path.PathSeparator))
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            foreach (int index in new[] { 4, 5 })
            {
                using var stream = archive.GetEntry($"frame-{index}")!.Open();
                using var image = new MemoryStream();
                await stream.CopyToAsync(image);
                image.Position = 0;
                using var frame = new Bitmap(image);
                await VerifyDesertReturn(frame, 10, "萨卡兹子裔工匠组长、萨卡兹子裔改装补给车、萨卡兹子裔链术师组长",
                    $"desert-round10-{File.GetLastWriteTime(path):HHmmss}-{index}");
            }
        }
    }

    [Theory]
    [InlineData("悬赏", false)]
    [InlineData("领袖", false)]
    [InlineData("悬赏", true)]
    public void SmallScrollNeedsNewHeadingToReplaceSpecialSection(string kind, bool newHeading)
    {
        const string tank = "尖端萨卡兹枯朽战车";
        var state = new RoundEnemyState();
        state.Observe(11);
        state.ApplyRead(new([], kind == "悬赏" ? [tank] : [], true, false, false, kind, 0)
        {
            Leaders = kind == "领袖" ? [tank] : [],
            Rows = [new(kind, tank, .20, false) { HasHeading = true }],
            ScrollTop = .10, ScrollBottom = .50, ViewHeight = .5
        });
        state.ApplyRead(new([tank, "普通"], [], false, true, false, "敌人", 0)
        {
            Rows = [new("敌人", tank, .175, false) { HasHeading = newHeading }, new("敌人", "普通", .35, false)],
            ScrollTop = .12, ScrollBottom = .52, ViewHeight = .5
        });
        var info = state.Info!;
        Assert.True(info.HasCompleteList);
        Assert.Equal(newHeading ? new[] { tank, "普通" } : ["普通"], info.Names);
        Assert.Equal(!newHeading && kind == "悬赏" ? new[] { tank } : [], info.Bounties);
        Assert.Equal(!newHeading && kind == "领袖" ? new[] { tank } : [], info.Leaders);
    }

    [Fact]
    public async Task MergedTankNeedsAUniqueCompleteOrdinaryGroupBeforeReclassification()
    {
        const string mode = "规程等级10", tank = "尖端萨卡兹枯朽战车";
        string[] ordinary = ["萨卡兹子裔工匠组长", "萨卡兹子裔改装补给车", "萨卡兹子裔链术师组长"];
        var routes = (await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var reader = new RoundEnemyReader(Mock.Of<IOcrEngine>(), routes, new HashSet<string> { tank });
        RoundEnemyInfo Merge(string[] tail)
        {
            var state = new RoundEnemyState();
            state.Observe(11);
            state.ApplyRead(new([tank, tail[0]], [], true, false, false, "敌人", 0)
            {
                Rows = [new("敌人", tank, .18, false), new("敌人", tail[0], .33, false)],
                ScrollTop = .10, ScrollBottom = .50, ViewHeight = .5
            }, reader, mode);
            Assert.Contains(tank, state.Info!.Names);
            state.ApplyRead(new(tail, [], false, true, false, "敌人", 0)
            {
                Rows = tail.Select((name, i) => new RoundEnemyRow("敌人", name, .18 + i * .15, false)).ToArray(),
                ScrollTop = .22, ScrollBottom = .62, ViewHeight = .5
            }, reader, mode);
            Assert.True(state.Info!.HasCompleteList);
            return state.Info;
        }
        Assert.Equal(GarrisonRouteStatus.Unmatched, routes.Find("desert_steel", mode, 11, [tank, .. ordinary]).Status);
        var info = Merge(ordinary);
        Assert.Equal(ordinary, info.Names);
        Assert.Equal([tank], info.Bounties);
        Assert.True(routes.Find("desert_steel", mode, 11, info.RouteNames).Status is GarrisonRouteStatus.Confirmed or GarrisonRouteStatus.Candidates);
        var regular = Merge(["萨卡兹枯朽战士组长", "疯狂的逐腐兽"]);
        Assert.Empty(regular.Bounties);
        Assert.Contains(tank, regular.Names);
        Assert.True(routes.Find("desert_steel", mode, 11, regular.RouteNames).Status is GarrisonRouteStatus.Confirmed or GarrisonRouteStatus.Candidates);
        Assert.Empty(Merge(ordinary[..2]).Bounties);
    }

    [Theory]
    [InlineData(.30, true, false, true)]
    [InlineData(.30, false, false, true)]
    [InlineData(.50, true, false, false)]
    [InlineData(.30, true, true, false)]
    [InlineData(0, false, false, false)]
    [InlineData(0, true, false, true)]
    public void LeaderToEnemyPagesRequireContinuity(double top, bool heading, bool clipped, bool complete)
    {
        var state = new RoundEnemyState();
        state.Observe(14);
        state.ApplyRead(new([], [], true, false, false, "领袖", 0)
        {
            Leaders = ["矩兽"], Rows = [new("领袖", "矩兽", .18, false)],
            ScrollTop = .10, ScrollBottom = .45
        });
        state.ApplyRead(new(["访问团新兵", "山海众秘使"], [], false, true, false, "敌人", 0)
        {
            Rows = [new("敌人", "访问团新兵", .36, clipped) { HasHeading = heading }, new("敌人", "山海众秘使", .52, false)],
            ScrollTop = top, ScrollBottom = top == 0 ? 0 : top + .35
        });
        Assert.Equal(complete, state.Info!.HasCompleteList);
        Assert.Equal(["矩兽"], state.Info.Leaders);
        Assert.Equal(["访问团新兵", "山海众秘使"], state.Info.Names);
        Assert.Empty(state.Info.Bounties);
    }

    [Fact]
    public void ReturningToLeaderClearsStaleBountyFromClippedPage()
    {
        var state = new RoundEnemyState();
        state.Observe(14);
        state.ApplyRead(new([], ["矩兽"], false, false, true, "敌人", 0) { Rows = [new("悬赏", "矩兽", .14, true)] });
        state.ApplyRead(new([], [], true, false, true, "敌人", 0)
            { Leaders = ["矩兽"], Rows = [new("领袖", "矩兽", .18, false)] });
        Assert.Equal(["矩兽"], state.Info!.Leaders);
        Assert.Empty(state.Info.Bounties);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task RoundFourteenLeaderPagesReturnInOneScroll()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_ROUND14_PANELS") is not { } files) return;
        static byte[] Frame(string path, int index)
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            using var input = archive.GetEntry($"frame-{index}")!.Open();
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            return bytes.ToArray();
        }
        var paths = files.Split(Path.PathSeparator);
        Assert.Equal(8, paths.Length);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var reader = new RoundEnemyReader(ocr, routes, HongxueCompanion.App.Views.CodexBounty.Load()
            .Select(b => b.Title).ToHashSet(StringComparer.Ordinal));
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var locked = new BoardRecognizer(maps).ForMap(maps.Find("desert_steel")!);
        var pages = new List<RoundEnemyReadResult>();
        foreach (var path in paths)
        {
            var image = Frame(path, 3);
            Assert.Null(locked.RecognizeDesertPreparation(BmpPixels.TryRead(ImageBytes.ToBmp(image))!));
            using var stream = new MemoryStream(image);
            using var bitmap = new Bitmap(stream);
            var layout = RoundEnemyReader.Inspect(bitmap, false);
            var page = await reader.ReadAsync(image, bitmap, layout, pages.LastOrDefault(), "规程等级10", 14);
            Assert.NotNull(page);
            Assert.Empty(page.Bounties);
            if (layout.HasLeaderHeading) Assert.Equal(["矩兽"], page.Leaders);
            else Assert.Equal(["访问团新兵", "山海众秘使"], page.Names);
            Console.WriteLine($"thumb={layout.ThumbTop}-{layout.ThumbBottom} leaders={page.Leaders.Length} names={page.Names.Length} bounties={page.Bounties.Length}");
            pages.Add(page);
        }
        var live = Frame(paths[1], 3);
        int scrolls = 0, clicks = 0;
        using var connection = new GameConnectionService(new() { Source = HongxueCompanion.Core.Models.GameCaptureSource.Adb });
        using var scanner = new OcrScannerService(() => live, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = reader, EconomyReader = new(ocr), SaveRoundEnemySample = (_, _) => { },
            RoundEnemyScroll = (_, _, _, _, pulses) =>
            {
                scrolls++;
                Assert.True(pulses > 0);
                Assert.Equal(1, scrolls);
                live = Frame(paths[2], 3);
                return true;
            },
            SendCapturedClick = (_, _, _, _) => { clicks++; live = Frame(paths[7], 4); return ClickResult.Sent; }
        };
        var hud = new ShopEconomy(14, 12, 0, false, "规程等级10", true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud, confirmRound: true);
        Assert.Null(scanner.RequestRoundEnemyRead());
        await scanner.ObserveRoundEnemiesAsync(live, hud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64);
        var info = scanner.CurrentRoundEnemies!;
        Assert.True(info.HasCompleteList, info.Hint);
        Assert.Equal(["矩兽"], info.Leaders);
        Assert.Equal(["访问团新兵", "山海众秘使"], info.Names);
        Assert.Empty(info.Bounties);
        Assert.Equal((1, 1), (scrolls, clicks));
        Assert.Equal("已返回棋盘。", info.Hint);
        Assert.Equal(4, pages.Count(page => page.Leaders.Length == 1));
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("083931")]
    [InlineData("084020")]
    public async Task RoundElevenFeedbackReturnsAcrossRimJitter(string time)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_ROUND11_MARKS") is not { } files) return;
        var path = files.Split(Path.PathSeparator).Single(file => File.GetLastWriteTime(file).ToString("HHmmss") == time);
        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        var frames = new List<byte[]>();
        var layouts = new List<RoundEnemyReader.Layout>();
        using var log = new StreamWriter(Path.Combine(TestOutput.Directory, $"desert-round11-{time}.txt"));
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        foreach (int i in Enumerable.Range(0, 7))
        {
            using var input = archive.GetEntry($"frame-{i}")!.Open();
            using var bytes = new MemoryStream();
            await input.CopyToAsync(bytes);
            frames.Add(bytes.ToArray());
            bytes.Position = 0;
            using var bitmap = new Bitmap(bytes);
            var layout = RoundEnemyReader.Inspect(bitmap, true);
            layouts.Add(layout);
            log.WriteLine($"frame-{i} bottom={layout.Names.Bottom} thumb={layout.ThumbTop}-{layout.ThumbBottom} {layout}");
        }
        Assert.Equal(1, Math.Abs(layouts[5].Names.Bottom - layouts[6].Names.Bottom));
        Assert.Equal(layouts[5] with { Names = layouts[6].Names }, layouts[6]);
        Assert.NotNull(new BoardRecognizer(maps).Recognize(frames[0]));
        Assert.NotNull(layouts[0].Button);
        Assert.True(layouts[0].Title.IsEmpty);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        using var connection = new GameConnectionService();
        int page = 1, clicks = 0, checks = 0, captures = 0;
        bool opening = true;
        int opens = 0, openChecks = 0;
        bool scannerComplete = false;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        byte[] Capture()
        {
            // Simulate a missed first click, or delivery only after the retry's HUD read.
            if (opening) return frames[++openChecks == 2 && time == "084020" ? 1 : 0];
            captures++;
            if (clicks > 0) return frames[0];
            if (page == 4 && scannerComplete)
            {
                // The records contain two return frames. Repeat one to exercise both validation stages.
                checks++;
                return frames[checks == 1 || checks == 2 && time == "083931" ? 5 : 6];
            }
            return frames[page];
        }
        using var scanner = new OcrScannerService(Capture, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr, routes, HongxueCompanion.App.Views.CodexBounty.Load()
                .Select(b => b.Title).ToHashSet(StringComparer.Ordinal)),
            BoardRecognizer = new(maps), AutomaticRoundEnemies = true, EnemyInputWindow = (_, _, _) => 11,
            EconomyReader = new(ocr), SaveRoundEnemySample = (_, _) => { },
            RoundEnemyScroll = (_, _, _, _, pulses) => { Assert.True(pulses > 0 && page < 4); page++; return true; },
            SendCapturedClick = (_, point, size, _) =>
            {
                if (opening)
                {
                    Assert.Equal(layouts[0].Button, point);
                    opens++;
                    return ClickResult.Sent;
                }
                Assert.True(scannerComplete);
                Assert.Equal(3, checks);
                Assert.InRange(point.X, size.Width * 36 / 100, size.Width * 42 / 100);
                clicks++;
                return ClickResult.Sent;
            }
        };
        scanner.RoundEnemiesChanged += () => scannerComplete = scanner.CurrentRoundEnemies?.HasCompleteList == true;
        var (width, height) = ImageBytes.GetDimensions(frames[1]);
        var hud = await scanner.EconomyReader.ReadPreparationAsync(frames[1], width, height);
        log.WriteLine($"round={hud.Round} mode={hud.Mode}");
        Assert.Equal(11, hud.Round);
        Assert.True(hud.IsPreparation);
        var mainHud = await scanner.EconomyReader.ReadPreparationAsync(frames[0], width, height);
        Assert.Equal(11, mainHud.Round);
        Assert.True(mainHud.IsPreparation);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud, confirmRound: true);
        Assert.Null(scanner.RequestRoundEnemyRead());
        var tick = Environment.TickCount64;
        foreach (var delay in new[] { 0, 500, 4500 })
            await scanner.ObserveRoundEnemiesAsync(frames[0], mainHud, true, connection, scanner.RunRevision,
                connection.CaptureRevision, tick + delay);
        log.WriteLine($"opens={opens} openChecks={openChecks} late={time == "084020"}");
        Assert.Equal(2, openChecks);
        Assert.Equal(time == "084020" ? 1 : 2, opens);
        opening = false;
        timer.Restart();
        await scanner.ObserveRoundEnemiesAsync(frames[1], hud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, tick + 5000);
        var info = scanner.CurrentRoundEnemies!;
        log.WriteLine($"pages={page} complete={info.HasCompleteList} checks={checks} clicks={clicks} captures={captures} elapsed={timer.ElapsedMilliseconds}ms {info.Hint}");
        log.WriteLine($"names={string.Join("、", info.Names)} leaders={string.Join("、", info.Leaders)}");
        Assert.Equal(["萨卡兹子裔工匠组长", "萨卡兹子裔改装补给车", "萨卡兹子裔链术师组长"], info.RouteNames);
        Assert.Equal(["尖端萨卡兹枯朽战车"], info.Bounties);
        Assert.True(routes!.Find("desert_steel", "规程等级10", 11, info.RouteNames).Status is GarrisonRouteStatus.Confirmed or GarrisonRouteStatus.Candidates);
        Assert.True(info.HasCompleteList);
        Assert.Equal(4, page);
        Assert.Equal(1, clicks);
        Assert.Equal("已返回棋盘。", info.Hint);
    }

    private static async Task VerifyDesertReturn(Bitmap panel, int round, string names, string evidence)
    {
        var layout = RoundEnemyReader.Inspect(panel, false);
        Assert.True(layout.StartsAtTop);
        Assert.Equal(0, layout.ThumbBottom);
        var open = ImageBytes.Encode(panel);
        using var board = new Bitmap(panel.Width, panel.Height);
        DrawEnemyButton(board, 255);
        using (var graphics = Graphics.FromImage(board))
        {
            var header = new Rectangle(0, 0, panel.Width * 6 / 10, panel.Height * 9 / 100);
            graphics.DrawImage(panel, header, header, GraphicsUnit.Pixel);
        }
        var closed = ImageBytes.Encode(board);
        var live = closed;
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        using var connection = new GameConnectionService();
        int scrolls = 0, opens = 0, closes = 0;
        using var scanner = new OcrScannerService(() => live, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr, routes), EconomyReader = new(ocr), SaveRoundEnemySample = (_, _) => { },
            RoundEnemyScroll = (_, _, _, _, pulses) => { Assert.True(pulses > 0); scrolls++; return true; },
            SendCapturedClick = (_, point, _, _) =>
            {
                if (live == closed)
                {
                    Assert.True(RoundEnemyReader.EnemyButtonArea(board.Size).Contains(point));
                    opens++;
                    live = open;
                    return ClickResult.Sent;
                }
                Assert.True(new Rectangle(618, 27, 39, 21).Contains(point));
                closes++;
                live = closed;
                return ClickResult.Sent;
            }
        };
        var hud = await scanner.EconomyReader.ReadPreparationAsync(live, panel.Width, panel.Height);
        Assert.Equal(round, hud.Round);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        await scanner.ObserveRoundEnemiesAsync(live, hud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64);
        Assert.Equal(1, opens);
        var panelHud = await scanner.EconomyReader.ReadPreparationAsync(live, panel.Width, panel.Height);
        Assert.Equal(round, panelHud.Round);
        tracker.Observe(panelHud, confirmRound: true);
        await scanner.ObserveRoundEnemiesAsync(live, panelHud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64);
        var info = scanner.CurrentRoundEnemies!;
        Assert.Equal(round, info.Round);
        Assert.Equal(names.Split('、'), info.Names);
        Assert.Equal((3, 3, 0), (info.VisibleRows, info.NamedVisibleRows, info.ClippedRows));
        Assert.True(info.HasCompleteList, info.Hint);
        Assert.Equal(layout.EndsAtBottom ? 0 : 1, scrolls);
        Assert.Equal(1, closes);
        Assert.Equal("已返回棋盘。", info.Hint);
        await scanner.ObserveRoundEnemiesAsync(open, panelHud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64);
        Assert.Equal((1, 1), (opens, closes));
        File.WriteAllText(Path.Combine(TestOutput.Directory, $"{evidence}.txt"),
            $"{layout} names={string.Join("、", info.Names)} opens={opens} scrolls={scrolls} closes={closes} {info.Hint}");
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task FifthRoundCapturedOrdinaryListReturnsWithoutScrolling()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_ORDINARY_REPLAY") is not { } directory) return;
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var hud = new ShopEconomy(5, 0, 0, false, "规程等级13", true);
        var board = File.ReadAllBytes(Path.Combine(directory, "board.png"));
        foreach (var image in new[] { "capture", "attachment" })
        {
            var panel = File.ReadAllBytes(Path.Combine(directory, image + ".png"));
            var live = board;
            using var connection = new GameConnectionService();
            int clicks = 0, scrolls = 0, confirmations = 0;
            using var scanner = new OcrScannerService(() =>
            {
                if (clicks == 2 && live == board) confirmations++;
                return live;
            }, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
            {
                RoundEnemyReader = new(ocr, routes), EconomyReader = new(ocr),
                RoundEnemyScroll = (_, _, _, _, _) => { scrolls++; return false; },
                SendCapturedClick = (_, _, _, _) => { live = ++clicks == 1 ? panel : board; return ClickResult.Sent; }
            };
            var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
            tracker.Observe(hud);
            tracker.Observe(hud);
            Assert.Null(scanner.RequestRoundEnemyRead());
            Task Observe(byte[] frame) => scanner.ObserveRoundEnemiesAsync(frame, hud, true, connection,
                scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
            await Observe(board);
            await Observe(panel);
            var info = scanner.CurrentRoundEnemies!;
            Assert.Equal(["萨卡兹子裔战士", "萨卡兹子裔轰击者", "萨卡兹子裔责罚者"], info.Names);
            Assert.True(info.HasCompleteList, image + " " + info.Hint);
            Assert.Equal(0, scrolls);
            Assert.Equal(2, clicks);
            Assert.Equal(1, confirmations);
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task EleventhRoundReadsBountyAndSecondPageAfterSlowCapture()
    {
        var directory = Environment.GetEnvironmentVariable("ASPASSISTANT_ROUND11_ENEMY_PAGES")
            ?? Path.Combine(AppContext.BaseDirectory, "TestData", "round11-enemy-pages");
        var top = File.ReadAllBytes(Path.Combine(directory, "top.png"));
        var bottom = File.ReadAllBytes(Path.Combine(directory, "bottom.png"));
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var reader = new RoundEnemyReader(ocr, routes, HongxueCompanion.App.Views.CodexBounty.Load()
            .Select(b => b.Title).ToHashSet(StringComparer.Ordinal));
        using var connection = new GameConnectionService();
        var live = top;
        int scrolls = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var scanner = new OcrScannerService(() =>
        {
            var remainingDelay = TimeSpan.FromSeconds(8.25) - watch.Elapsed;
            if (scrolls == 0 && remainingDelay > TimeSpan.Zero) Thread.Sleep(remainingDelay);
            return live;
        }, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = reader, EconomyReader = new(ocr), SaveRoundEnemySample = (_, _) => { },
            RoundEnemyScroll = (_, _, _, _, _) => { scrolls++; live = bottom; return true; },
            SendCapturedClick = (_, _, _, _) => ClickResult.Sent
        };
        var hud = new ShopEconomy(11, 0, 0, false, "规程等级13", true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud); tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        watch.Restart();
        await scanner.ObserveRoundEnemiesAsync(top, hud, true, connection, scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
        var result = scanner.CurrentRoundEnemies!;
        File.WriteAllText(Path.Combine(TestOutput.Directory, "round11-enemy-result.txt"),
            $"round={result.Round} complete={result.HasCompleteList} scrolls={scrolls} elapsed={watch.ElapsedMilliseconds}ms names={string.Join("、",result.Names)} bounty={string.Join("、",result.Bounties)} hint={result.Hint}");
        Assert.Equal(1, scrolls);
        Assert.True(result.HasCompleteList, result.Hint);
        Assert.Equal(["假想敌：蚀裂"], result.Bounties);
        Assert.Equal(["萨卡兹枯朽战士", "萨卡兹枯朽战士组长", "疯狂的逐腐兽"], result.Names);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task FourthRoundCapturedBountyPages()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_ENEMY_PAGES") is not { } directory) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        using var ocr = new MaaOcrEngine(data);
        var routes = await HongxueCompanion.Core.Data.GarrisonRoundRouteStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var reader = new RoundEnemyReader(ocr, routes, new HashSet<string> { "遮天面包机" });
        var state = new RoundEnemyState();
        state.Observe(4);
        foreach (var page in new[] { "open", "changed", "top", "bottom" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, page + ".png"));
            using var stream = new MemoryStream(bytes);
            using var frame = new Bitmap(stream);
            var layout = RoundEnemyReader.Inspect(frame, true);
            var read = await reader.ReadAsync(bytes, frame, layout, state.CoveredPage, "规程等级13", 4);
            Assert.NotNull(read);
            state.ApplyRead(read);
            File.AppendAllText(Path.Combine(TestOutput.Directory, "round-enemy-pages.txt"),
                $"{page} {layout} names={string.Join("、",read.Names)} bounty={string.Join("、",read.Bounties)} top={read.StartsAtTop} bottom={read.EndsAtBottom} unread={read.HasUnreadRows} anchor={read.UnreadTailAnchor} hint={state.Info!.Hint}\n");
        }
        Assert.Equal(["萨卡兹刀兵", "萨卡兹大剑手", "萨卡兹大剑组长"], state.Info!.Names);
        Assert.Equal(["遮天面包机"], state.Info.Bounties);
        Assert.True(state.Info.HasCompleteList);

        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(directory, name + ".png"));
        var board = Load("board");
        var top = Load("top");
        var bottom = Load("bottom");
        var live = Load("changed");
        var (width, height) = ImageBytes.GetDimensions(bottom);
        var bottomHud = await new ShopEconomyReader(ocr).ReadPreparationEvidenceAsync(bottom, width, height);
        var hud = new ShopEconomy(4, 0, 0, false, "规程等级13", true);
        using var connection = new GameConnectionService();
        int clicks = 0, verifiedFrames = 0;
        using var scanner = new OcrScannerService(() =>
        {
            if (ReferenceEquals(live, board)) verifiedFrames++;
            return live;
        }, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = reader, EconomyReader = new(ocr),
            RoundEnemyScroll = (_, _, _, _, _) =>
            {
                live = bottom;
                return true;
            },
            SendCapturedClick = (_, point, _, _) =>
            {
                if (++clicks == 1) Assert.Equal(new Point(945, 32), point);
                else
                {
                    Assert.True(bottomHud.RoundBox.Contains(point));
                    live = board;
                }
                return ClickResult.Sent;
            }
        };
        var economy = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        economy.Observe(hud);
        economy.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        Task Observe(byte[] frame) => scanner.ObserveRoundEnemiesAsync(frame, hud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64);
        await Observe(board);
        Assert.True(clicks == 1, $"board clicks={clicks}, state={scanner.CurrentRoundEnemies}");
        await Observe(Load("open"));
        Assert.True(scanner.CurrentRoundEnemies!.IsPartial, $"opening frame: clicks={clicks}, state={scanner.CurrentRoundEnemies}");
        live = top;
        await Observe(top);
        Assert.Same(board, live);
        await Observe(board);
        Assert.True(scanner.CurrentRoundEnemies!.HasCompleteList);
        Assert.Equal(state.Info.Names, scanner.CurrentRoundEnemies.Names);
        Assert.Equal(["遮天面包机"], scanner.CurrentRoundEnemies.Bounties);
        Assert.Equal(2, clicks);
        Assert.Equal(1, verifiedFrames);
        var confirmation = Assert.Single(RecognitionDiagnostics.Samples.Freeze(),
            sample => sample.Frames.Any(f => ReferenceEquals(f.Image, board) && f.Step.EndsWith("已返回棋盘")));
        File.AppendAllLines(Path.Combine(TestOutput.Directory, "round-enemy-pages.txt"), confirmation.Actions);

    }

    [Theory]
    [InlineData(70, "upper")]
    [InlineData(179, "lower")]
    [InlineData(100, null)]
    public void BountyLaneRequiresVisibleGatesAndClearProximity(int y, string? expected)
    {
        using var board = new Bitmap(358, 202);
        using (var g = Graphics.FromImage(board))
        {
            g.FillRectangle(Brushes.Red, 65, 52, 14, 15);
            g.FillRectangle(Brushes.Red, 50, 134, 14, 15);
        }
        var rim = Color.FromArgb(135,180,180);
        board.SetPixel(65,y,Color.White);
        board.SetPixel(58,y,rim);
        board.SetPixel(72,y-2,rim);
        board.SetPixel(62,y-6,rim);
        Assert.Equal(expected, RoundEnemyReader.LocateBountyLanes(board, ["遮天面包机"]).GetValueOrDefault("遮天面包机"));
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_BOUNTY_REPLAY") is { } path) // Optional screenshot: synthetic lane assertion already ran.
        {
            using var actual = new Bitmap(path);
            var layout = RoundEnemyReader.Inspect(actual, true);
            Assert.False(layout.Title.IsEmpty);
            Assert.InRange(layout.Button!.Value.X, 1025, 1090);
            Assert.InRange(layout.Button.Value.Y, 20, 55);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Assert.Equal("lower", RoundEnemyReader.LocateBountyLanes(actual, ["遮天面包机"])["遮天面包机"]);
            File.WriteAllText(Path.Combine(TestOutput.Directory, "round-enemy-bounty-replay.txt"), $"遮天面包机 lower {timer.Elapsed.TotalMilliseconds:F2} ms");
        }
    }

    [Fact]
    public void WindowsInputMatchesNativeLayout()
    {
        Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<User32.MouseInput>());
        Assert.Equal(IntPtr.Size, Marshal.OffsetOf<User32.MouseInput>("Mouse").ToInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundEnemyMarkersRequireFreshBoardAfterClearOrTimeout(bool clear)
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var board = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-terminal-ui100-2000x1125.png"));
        using var panel = new Bitmap(1280, 720);
        DrawEnemyButton(panel, 255);
        using (var g = Graphics.FromImage(panel))
        {
            g.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var open = ImageBytes.Encode(panel);
        byte[]? current = null;
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService();
        long now = Environment.TickCount64;
        using var scanner = new OcrScannerService(() => current, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            BoardRecognizer = new(maps), RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            ShowPlacementOverlay = true, CaptureTick = () => now,
            SaveRoundEnemySample = (_, _) => { }, SendCapturedClick = (_, _, _, _) => throw new InvalidOperationException()
        };
        scanner.SetManualMap(maps.Find("desert_crates"));
        await scanner.ScanNowAsync();
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        tracker.Observe(hud, confirmRound: true);
        Assert.Null(scanner.RequestRoundEnemyRead());
        now = Environment.TickCount64 + 1;
        await scanner.ObserveRoundEnemiesAsync(open, hud, true, connection, scanner.RunRevision, connection.CaptureRevision, now);
        Assert.True(scanner.CurrentRoundEnemies!.HasCompleteList);
        Assert.True(scanner.BoardMarkersHidden);
        if (clear) scanner.ClearRoundEnemies(2);
        else now += 6000;
        current = open;
        await scanner.ScanNowAsync();
        Assert.True(scanner.BoardMarkersHidden);
        if (clear) Assert.Empty(scanner.CurrentRoundEnemies!.Names);
        else Assert.Contains("超时", scanner.CurrentRoundEnemies!.Hint);
        current = board;
        await scanner.ScanNowAsync();
        Assert.NotNull(scanner.CurrentBoard);
        Assert.False(scanner.BoardMarkersHidden);
    }

    [Fact]
    public async Task ClearDropsUnsentReturnIgnoresVisiblePanelAndAllowsManualReread()
    {
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        var closed = ImageBytes.Encode(board);
        using var panel = new Bitmap(board);
        using (var g = Graphics.FromImage(panel))
        {
            g.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var open = ImageBytes.Encode(panel);
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService();
        int clicks = 0;
        bool available = false;
        using var scanner = new OcrScannerService(() => !available ? null : clicks == 0 ? open : closed,
            new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), ShowPlacementOverlay = true,
            AutomaticRoundEnemies = true, SaveRoundEnemySample = (_, _) => { },
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        tracker.Observe(hud, confirmRound: true);
        Task Observe(byte[] frame) => scanner.ObserveRoundEnemiesAsync(frame, hud, true, connection,
            scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
        Assert.Null(scanner.RequestRoundEnemyRead());
        scanner.ClearRoundEnemies(2);
        Assert.True(scanner.CurrentRoundEnemies!.IsReading);
        await Observe(open);
        Assert.NotNull(state.ReturnWatch);
        Assert.NotNull(state.PendingReturn);
        Assert.True(scanner.PlacementOverlayPaused);
        var version = state.ManualVersion;
        scanner.ClearRoundEnemies(1);
        Assert.True(state.Info!.HasCompleteList);
        scanner.ClearRoundEnemies(2);
        Assert.True(state.ManualVersion > version);
        Assert.False(scanner.PlacementOverlayPaused);
        Assert.Null(state.ReturnWatch);
        Assert.Null(state.PendingReturn);
        Assert.Null(state.CoveredPage);
        Assert.False(state.NeedsPanelFrame(2));
        Assert.True(scanner.AutomaticRoundEnemies && scanner.ShowPlacementOverlay);
        available = true;
        int reads = ocr.Reads;
        await Observe(open);
        await Observe(closed);
        Assert.Equal(reads, ocr.Reads);
        Assert.Equal(0, clicks);
        Assert.Empty(state.Info!.RouteNames);
        Assert.Null(state.Info.Hint);
        Assert.Null(scanner.RequestRoundEnemyRead());
        await Observe(open);
        Assert.Equal(["猎狗pro"], state.Info!.Names);
        Assert.Equal("已返回棋盘。", state.Info.Hint);
        Assert.Equal(1, clicks);
        scanner.ClearRoundEnemies(2);
        hud = hud with { Round = 3 };
        tracker.Observe(hud, confirmRound: true);
        await Observe(closed);
        Assert.Equal(2, clicks);
        Assert.Equal(3, state.Info!.Round);
    }

    [Fact]
    public void ClearDropsPartialRoutesAndUnsentOpenRetry()
    {
        var state = new RoundEnemyState();
        state.Observe(7);
        state.TryAutoOpen();
        state.RetryUnsent(DateTime.UtcNow);
        state.ApplyRead(new(["敌人"], ["悬赏"], true, false, false, "敌人", 0)
        {
            Leaders = ["领袖"], BountyLanes = new Dictionary<string, string> { ["悬赏"] = "lower" }
        });
        state.ContinuePartial(true);
        state.ClearCurrent(7);
        Assert.Empty(state.Info!.RouteNames);
        Assert.Empty(state.Info.BountyLanes);
        Assert.Empty(state.Info.Bounties);
        Assert.False(state.Info.IsPartial);
        Assert.False(state.HasUnsentRetry || state.ManualContinuation || state.CanClosePanel);
        Assert.False(state.CanOpen(true, true, DateTime.MaxValue));
        Assert.True(state.RequestManual());
        Assert.True(state.CanOpen(false, true, DateTime.UtcNow));
    }

    [Fact]
    public void UnsentClicksCanRetryTwiceWithBackoffInTheSameRound()
    {
        var state = new RoundEnemyState();
        var now = DateTime.UtcNow;
        state.Observe(1);
        for (int i = 1; i <= 2; i++)
        {
            Assert.True(state.TryAutoOpen());
            Assert.True(state.RetryUnsent(now));
            Assert.False(state.CanOpen(true, true, now));
            now = now.AddSeconds(2 * i);
            Assert.True(state.CanOpen(true, true, now));
        }
        Assert.True(state.TryAutoOpen());
        Assert.False(state.RetryUnsent(now));
        Assert.False(state.CanOpen(true, true, now.AddMinutes(1)));
        state.Observe(2);
        Assert.True(state.CanOpen(true, true, now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisablingWhileHidingMarkersCancelsOnlyTheUnsentAutoOpen(bool manual)
    {
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService();
        int clicks = 0;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = true,
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        var hud = new ShopEconomy(2, 5, 4, false, "规程等级7", true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        var state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        using var frame = new Bitmap(1920, 1080);
        DrawEnemyButton(frame, 255);
        var image = ImageBytes.Encode(frame);
        Task Observe() => scanner.ObserveRoundEnemiesAsync(image, hud, true, connection,
            scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
        scanner.BoardMarkerVisibilityChanged += () => scanner.AutomaticRoundEnemies = false;
        await Observe();
        Assert.False(scanner.AutomaticRoundEnemies);
        Assert.Equal(0, clicks);
        Assert.False(state.AwaitingPanel);
        Assert.False(state.AutoAttempted);

        if (manual) Assert.Null(scanner.RequestRoundEnemyRead());
        else scanner.AutomaticRoundEnemies = true;
        await Observe();
        Assert.Equal(1, clicks);
        Assert.True(state.AwaitingPanel);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task OpensOnceOnTheConfirmedFrameForAutomaticAndManualRequests(bool automatic, bool sceneRecognized)
    {
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService();
        var clicks = 0;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = automatic,
            SendCapturedClick = (target, point, frame, revision) =>
            {
                Assert.Same(connection, target);
                Assert.Equal(connection.CaptureRevision, revision);
                Assert.InRange(point.X, 1370, 1400);
                clicks++;
                return ClickResult.Sent;
            },
        };
        var hud = new ShopEconomy(2, 5, 4, false, "规程等级7", true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        if (!automatic) Assert.Null(scanner.RequestRoundEnemyRead());

        using var frame = new Bitmap(1920, 1080);
        DrawEnemyButton(frame, 255);
        var bytes = ImageBytes.Encode(frame);
        long tick = Environment.TickCount64;
        Task Observe(ShopEconomy sample) =>
            scanner.ObserveRoundEnemiesAsync(bytes, sample, sceneRecognized, connection, scanner.RunRevision, connection.CaptureRevision, tick);

        await Observe(hud with { Round = 1 });
        await Observe(hud with { IsPreparation = false });
        Assert.Equal(0, clicks);
        await Observe(hud);
        await Observe(hud);
        Assert.Equal(automatic || sceneRecognized ? 1 : 0, clicks);
        Assert.Equal(0, ocr.Reads);
        if (automatic || !sceneRecognized) return;

        // A confirmed main screen allows retry. A late panel still belongs to this request.
        tick += 9000;
        await Observe(hud);
        Assert.False(scanner.CurrentRoundEnemies!.IsReading);
        Assert.Contains("打开后会继续识别", scanner.CurrentRoundEnemies.Hint);
        await Observe(hud);
        using var panel = new Bitmap(frame);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.FillRectangle(Brushes.White, 1192, 120, 60, 18);
            graphics.FillRectangle(Brushes.White, 1293, 183, 69, 28);
        }
        var panelBytes = ImageBytes.Encode(panel);
        await scanner.ObserveRoundEnemiesAsync(panelBytes, hud, true, connection, scanner.RunRevision, connection.CaptureRevision, ++tick);
        Assert.Equal(["猎狗pro"], scanner.CurrentRoundEnemies!.Names);
        Assert.Equal(1, clicks);
    }

    [Theory]
    [InlineData("stable")]
    [InlineData("manual-only")]
    [InlineData("late")]
    [InlineData("during-ocr")]
    [InlineData("transition")]
    [InlineData("missing")]
    [InlineData("missing-final")]
    [InlineData("no-button")]
    [InlineData("wrong-round")]
    [InlineData("battle")]
    [InlineData("window")]
    [InlineData("covered")]
    [InlineData("dialog")]
    [InlineData("cancel")]
    [InlineData("cached")]
    [InlineData("unsent")]
    [InlineData("uncertain")]
    public async Task RoundEnemyManualResendRequiresSameLiveBoardAndRequest(string scenario)
    {
        var maps = (await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var board = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-terminal-ui100-2000x1125.png"));
        using var stream = new MemoryStream(board);
        using var image = new Bitmap(stream);
        var button = RoundEnemyReader.Inspect(image, true).Button!.Value;
        using var changed = new Bitmap(image);
        using (var g = Graphics.FromImage(changed))
        {
            if (scenario == "no-button") g.FillRectangle(Brushes.Black, RoundEnemyReader.EnemyButtonArea(image.Size));
            else
            {
                g.FillRectangle(Brushes.Black, RoundEnemyReader.ProbeArea(image.Size));
                if (scenario != "transition")
                {
                    g.ScaleTransform(image.Width / 1280f, image.Height / 720f);
                    g.FillRectangle(Brushes.White, 795, 80, 40, 12);
                    g.FillRectangle(Brushes.White, 862, 122, 46, 19);
                }
            }
        }
        var other = ImageBytes.Encode(changed);
        if (scenario is "late" or "during-ocr")
        {
            var layout = RoundEnemyReader.Inspect(changed, true);
            Assert.False(layout.Title.IsEmpty);
            Assert.Equal(button, layout.Button);
        }
        var ocr = new Mock<IOcrEngine>();
        RoundEnemyState? state = null;
        ocr.Setup(engine => engine.RecognizeRegionAsync(It.IsAny<byte[]>(), 0, 0, It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(() =>
            {
                if (scenario == "cancel") state!.CancelManualOnCaptureLoss();
                return (IReadOnlyList<OcrTextResult>)[new(scenario == "wrong-round" ? "回合3" : "回合2", (700, 30, 80, 30)),
                    new(scenario == "battle" ? "作战中" : "休息一下", (990, 30, 70, 30))];
            });
        int clicks = 0, captures = 0;
        using var connection = new GameConnectionService();
        byte[]? Capture() => (++captures, scenario) switch
        {
            (1, "missing") or (2, "missing-final") => null,
            (1, "late" or "transition" or "no-button") or (2, "during-ocr") => other,
            _ => board
        };
        using var scanner = new OcrScannerService(Capture, new GarrisonOcrStrategy(), new ShopReader(ocr.Object, []),
            ocr.Object, new(), [], getConnection: () => connection)
        {
            AutomaticRoundEnemies = scenario != "manual-only", BoardRecognizer = new(maps),
            RoundEnemyReader = new(ocr.Object), EconomyReader = new(ocr.Object), SaveRoundEnemySample = (_, _) => { },
            EnemyInputWindow = (_, _, _) => captures == 0 ? 11 : scenario == "window" ? 22 : scenario == "covered" ? 0 : 11,
            SendCapturedClick = (_, target, _, _) =>
            {
                Assert.Equal(button, target);
                clicks++;
                return scenario == "unsent" ? ClickResult.Covered :
                    scenario == "uncertain" ? ClickResult.ReleaseUnconfirmed : ClickResult.Sent;
            }
        };
        state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        tracker.Observe(hud, confirmRound: true);
        Assert.Null(scanner.RequestRoundEnemyRead());
        long start = Environment.TickCount64;
        Task Observe(long elapsed, bool buffered = false) => scanner.ObserveRoundEnemiesAsync(board, hud, true,
            connection, scanner.RunRevision, connection.CaptureRevision, start + elapsed, buffered: buffered);
        await Observe(0);
        await Observe(500);
        await Observe(4499);
        Assert.Equal((1, 0), (clicks, captures));
        if (scenario == "dialog")
        {
            scanner.SetDesktopDialogVisible(true);
            scanner.SetDesktopDialogVisible(false);
        }
        await Observe(4500, scenario == "cached");
        bool retry = scenario is "stable" or "manual-only";
        Assert.Equal(retry ? 2 : 1, clicks);
        if (retry)
        {
            Assert.Equal(2, captures);
            Assert.True(scanner.CurrentRoundEnemies!.IsReading);
            Assert.True(scanner.BoardMarkersHidden);
        }
        await Observe(5000);
        await Observe(9000);
        await Observe(14000);
        Assert.Equal(retry ? 2 : 1, clicks);
        Assert.False(scanner.CurrentRoundEnemies!.IsReading);
        if (scenario == "cancel") Assert.Contains("未取得游戏画面", state.Info!.Hint);
        if (!retry) return;
        var hint = state.Info!.Hint;
        Assert.Contains("尚未看到敌人面板", hint);
        Assert.True(state.CancelManualOnCaptureLoss());
        Assert.Equal(hint, state.Info.Hint);
        Assert.False(state.ManualContinuation);
        Assert.Null(scanner.RequestRoundEnemyRead());
        await Observe(15000);
        Assert.Equal(3, clicks);
        Assert.True(state.CancelManualOnCaptureLoss());
        Assert.Contains("未取得游戏画面", state.Info.Hint);
    }

    [Theory]
    [InlineData("delayed")]
    [InlineData("fading")]
    [InlineData("frozen-fade")]
    [InlineData("release-unconfirmed")]
    [InlineData("retry-panel")]
    [InlineData("retry-board")]
    public async Task CompleteRosterReturnWaitsForTheBoardAndOnlyRetriesOnRequest(string sequence)
    {
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        using var panel = new Bitmap(board);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var open = ImageBytes.Encode(panel);
        var closed = ImageBytes.Encode(board);
        using var fading = new Bitmap(board);
        using (var graphics = Graphics.FromImage(fading))
            graphics.FillRectangle(Brushes.DimGray, 862, 122, 46, 19);
        var faded = ImageBytes.Encode(fading);
        Assert.True(RoundEnemyReader.Inspect(fading, true).Title.IsEmpty);
        bool boardAppears = sequence is "delayed" or "release-unconfirmed" or "fading";
        int captures = 0, boardAt = boardAppears ? 6 : int.MaxValue;
        List<Point> clicks = [];
        List<string?> statuses = [];
        var ocr = new OversizedNameOcr();
        var hud = new ShopEconomy(2, 5, 4, false, "规程等级7", true);
        using var connection = new GameConnectionService();
        byte[] Capture()
        {
            if (++captures >= boardAt) return closed;
            return captures > 3 && sequence is ("fading" or "frozen-fade") ? faded : open;
        }
        using var scanner = new OcrScannerService(Capture,
            new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), SaveRoundEnemySample = (_, _) => { },
            RoundEnemyScroll = (_, _, _, _, _) => throw new InvalidOperationException("完整名单不应再滚动"),
            SendCapturedClick = (_, point, _, _) =>
            {
                clicks.Add(point);
                return sequence == "release-unconfirmed" ? ClickResult.ReleaseUnconfirmed : ClickResult.Sent;
            }
        };
        scanner.RoundEnemiesChanged += () =>
        {
            Assert.True(scanner.BoardMarkersHidden);
            statuses.Add(scanner.CurrentRoundEnemies?.Hint);
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        Task Observe(byte[] image) => scanner.ObserveRoundEnemiesAsync(image, hud, true, connection,
            scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);

        Assert.Null(scanner.RequestRoundEnemyRead());
        await Observe(open);
        Assert.True(scanner.CurrentRoundEnemies!.HasCompleteList);
        Assert.Equal(new Point(481, 30), Assert.Single(clicks));
        Assert.Contains(sequence == "release-unconfirmed" ? "返回输入已尝试，投递结果待确认。" : "已发送返回点击，尚未确认回到棋盘。", statuses);
        if (boardAppears)
        {
            Assert.Equal(6, captures);
            Assert.Equal("已返回棋盘。", scanner.CurrentRoundEnemies.Hint);
        }
        else
        {
            Assert.Equal(9, captures);
            Assert.Equal("已发送返回点击，尚未确认回到棋盘。", scanner.CurrentRoundEnemies.Hint);
            int reads = ocr.RosterReads;
            await Observe(open);
            Assert.Equal(9, captures);
            Assert.Single(clicks);
            Assert.Null(scanner.RequestRoundEnemyRead());
            if (sequence == "frozen-fade")
            {
                await Observe(faded);
                Assert.Equal(9, captures);
                Assert.Single(clicks);
                Assert.Contains("尚未确认", scanner.CurrentRoundEnemies.Hint);
                return;
            }
            boardAt = captures + 5;
            await Observe(sequence == "retry-board" ? closed : open);
            Assert.Equal(reads, ocr.RosterReads);
            Assert.Equal(sequence == "retry-board" ? 1 : 2, clicks.Count);
            Assert.All(clicks, p => Assert.Equal(new Point(481, 30), p));
            Assert.Equal(sequence == "retry-board" ? "已在棋盘，未发送返回点击。" : "已返回棋盘。", scanner.CurrentRoundEnemies.Hint);
        }
        Assert.Contains("名单已识别", scanner.RequestRoundEnemyRead());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("off")]
    [InlineData("lost")]
    [InlineData("spectating")]
    [InlineData("capture")]
    [InlineData("run")]
    [InlineData("missing")]
    public async Task CompletePreviewSkipsAutomaticInputUntilVisualFallback(string reason)
    {
        using var closed = new Bitmap(1280, 720);
        DrawEnemyButton(closed, 255);
        var image = ImageBytes.Encode(closed);
        var hud = new ShopEconomy(2, 5, 4, false, "规程等级7", true);
        var ocr = new OversizedNameOcr(true);
        using var connection = new GameConnectionService();
        int clicks = 0, scrolls = 0, waves = 0, openings = 0;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = true,
            SaveRoundEnemySample = (_, _) => { },
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; },
            RoundEnemyScroll = (_, _, _, _, _) => { scrolls++; return true; }
        };
        int run = scanner.RunRevision;
        long capture = connection.CaptureRevision;
        var game = scanner.OwnershipContext.Game;
        for (int i = 0; i < 3; i++) scanner.PublishEconomyReading(hud, connection, run, capture, true);
        scanner.RoundEnemiesChanged += () => waves++;
        scanner.OpeningEnemiesDetected += _ => openings++;
        var e = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Round: new(2, 3),
            Mode: (byte)Array.FindIndex(CaptureContract.Modes, x => x.Key == "mode_single_funny"),
            Boss: 1, Training: [1, 2, 3],
            Preview: [new(0, (ushort)Array.FindIndex(CaptureContract.Enemies, x => x.Key == "enemy_1116_liprr"), 1, 1, 1)]);
        var snapshot = new PassiveMatchSnapshot { RunRevision = run, CaptureRevision = capture }.Apply(new(1, 1, 1, e));
        scanner.ApplyPassiveSnapshot(snapshot);
        var scene = e with { Kind = EventKind.Scene };
        scanner.ApplyPassiveSnapshot(snapshot.Apply(new(1, 2, 2, scene)));
        Assert.Equal(1, openings);
        Assert.Equal(1, waves);
        Assert.Equal("极速模拟", scanner.CurrentEconomy!.Mode);
        Assert.Equal(hud, scanner.VisualEconomy);
        Assert.Equal(["普通囚犯"], scanner.CurrentRoundEnemies!.Names);
        Assert.True(scanner.CurrentRoundEnemies.HasCompleteList);
        Task Observe() => scanner.ObserveRoundEnemiesAsync(image, hud, false, connection, run, capture, Environment.TickCount64);
        await Observe();
        Assert.Equal((0, 0, 0), (clicks, scrolls, ocr.Reads));
        scanner.ApplyPassiveSnapshot(reason switch
        {
            "unknown" => snapshot.Apply(new(1, 2, 2, scene with { UnknownEnemy = true })),
            "lost" => snapshot.Invalidate(false),
            "spectating" => snapshot with { ViewOwnership = ViewOwnership.Spectating },
            "capture" => snapshot with { CaptureRevision = capture + 1 },
            "run" => snapshot with { RunRevision = run + 1 },
            "missing" => snapshot.Apply(new(1, 2, 2, scene with { Preview = [] })),
            _ => null
        });
        Assert.Equal(2, waves);
        Assert.Null(scanner.CurrentRoundEnemies);
        Assert.Equal(reason is "unknown" or "missing" ? "极速模拟" : hud.Mode, scanner.CurrentEconomy!.Mode);
        await Observe();
        Assert.Equal(1, clicks);
        Assert.Equal(run, scanner.RunRevision);
        Assert.Equal(game, scanner.OwnershipContext.Game);
        Assert.False(scanner.RunEnded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticallyOpenedPanelClosesOnlyAfterPublishingACompleteList(bool hasNames)
    {
        using var closed = new Bitmap(1280, 720);
        DrawEnemyButton(closed, 255);
        using var open = new Bitmap(closed);
        using (var graphics = Graphics.FromImage(open))
        {
            graphics.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var openBytes = ImageBytes.Encode(open);
        var hud = new ShopEconomy(2, 5, 4, false, "规程等级7", true);
        var ocr = new OversizedNameOcr(hasNames);
        using var connection = new GameConnectionService();
        var clicks = 0;
        string[] published = [];
        using var scanner = new OcrScannerService(() => openBytes, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = true,
            SaveRoundEnemySample = (_, _) => { },
            SendCapturedClick = (_, _, _, _) =>
            {
                if (++clicks == 2) Assert.Equal(["猎狗pro"], published);
                return ClickResult.Sent;
            },
        };
        scanner.RoundEnemiesChanged += () => published = scanner.CurrentRoundEnemies!.Names.ToArray();
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        Task Observe(byte[] screenshot, ShopEconomy? exactHud) =>
            scanner.ObserveRoundEnemiesAsync(screenshot, exactHud, false, connection, scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);

        await Observe(ImageBytes.Encode(closed), hud);
        Assert.Equal(1, clicks);
        await Observe(openBytes, null);
        var reads = ocr.Reads;
        await scanner.ObserveRoundEnemiesAsync(openBytes, null, false, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64 + 1);
        Assert.Equal(reads, ocr.Reads);
        Assert.Equal(hasNames, scanner.CurrentRoundEnemies!.HasCompleteList);
        if (!hasNames)
        {
            Assert.Empty(scanner.CurrentRoundEnemies.Names);
            Assert.True(scanner.CurrentRoundEnemies.IsPartial);
        }
        reads = ocr.Reads;
        await Observe(openBytes, null);
        Assert.Equal(reads, ocr.Reads);
        Assert.Equal(hasNames ? 2 : 1, clicks);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("closed")]
    [InlineData("next-round")]
    [InlineData("manual")]
    [InlineData("passive")]
    public async Task EmptyAutomaticReadWaitsForOneNewLivePanel(string scene)
    {
        var ocr = new OversizedNameOcr(hudRound: 3);
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        using var panel = new Bitmap(board);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
        }
        var empty = ImageBytes.Encode(panel);
        using (var graphics = Graphics.FromImage(panel))
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        var full = ImageBytes.Encode(panel);
        var closed = ImageBytes.Encode(board);
        var hud = new ShopEconomy(3, 4, 5, false, null, true);
        using var connection = new GameConnectionService();
        List<Point> clicks = [];
        using var scanner = new OcrScannerService(() => full, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = scene is not ("passive" or "manual"),
            SaveRoundEnemySample = (_, _) => { },
            SendCapturedClick = (_, point, _, _) => { clicks.Add(point); return ClickResult.Sent; }
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        long tick = Environment.TickCount64;
        Task Observe(byte[] bytes, bool buffered = false) => scanner.ObserveRoundEnemiesAsync(bytes, hud, true,
            connection, scanner.RunRevision, connection.CaptureRevision, tick, buffered: buffered);
        if (scene == "manual") Assert.Null(scanner.RequestRoundEnemyRead());
        tick = Environment.TickCount64;
        if (scene != "passive")
        {
            await Observe(closed);
            Assert.Single(clicks);
            clicks.Clear();
        }
        await Observe(empty);
        int reads = ocr.Reads;
        Assert.True(reads > 0);
        await Observe(full); // The same scan cannot spend the retry on an older frame.
        tick = Environment.TickCount64 + 1;
        await Observe(full, buffered: true);
        Assert.Equal(reads, ocr.Reads);
        if (scene == "next-round") hud = hud with { Round = 4 };
        await Observe(scene == "closed" ? closed : full);
        if (scene is "open" or "manual")
        {
            Assert.Equal(["猎狗pro"], scanner.CurrentRoundEnemies!.Names);
            Assert.Equal(new Point(481, 30), Assert.Single(clicks));
        }
        else if (scene == "passive")
        {
            Assert.Equal(["猎狗pro"], scanner.CurrentRoundEnemies!.Names);
            Assert.Empty(clicks);
        }
        else
        {
            Assert.Equal(reads, ocr.Reads);
            Assert.Empty(clicks);
            Assert.Empty(scanner.CurrentRoundEnemies!.Names);
            if (scene == "closed")
            {
                tick += 5000;
                await Observe(closed);
                Assert.Empty(clicks);
            }
        }
    }

    [Theory]
    [InlineData(false, "board")]
    [InlineData(false, "round")]
    [InlineData(false, "phase")]
    [InlineData(false, "page")]
    [InlineData(true, "board")]
    [InlineData(true, "round")]
    [InlineData(true, "phase")]
    [InlineData(true, "page")]
    [InlineData(false, "connection")]
    [InlineData(true, "connection")]
    [InlineData(false, "request")]
    [InlineData(true, "request")]
    [InlineData(false, "dialog-board")]
    [InlineData(true, "dialog-board")]
    public async Task HudWaitCannotAuthorizeInputOnAChangedFrame(bool scrolling, string change)
    {
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        using var panel = new Bitmap(board);
        using (var g = Graphics.FromImage(panel))
        {
            g.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var layout = RoundEnemyReader.Inspect(panel, false);
        using var changed = new Bitmap(change is "board" or "dialog-board" ? board : panel);
        if (change == "round") changed.SetPixel(477, 30, Color.White);
        if (change == "phase") changed.SetPixel(645, 31, Color.White);
        if (change == "page") changed.SetPixel(layout.Names.Left, layout.Title.Top, Color.White);
        var first = ImageBytes.Encode(panel);
        var next = ImageBytes.Encode(changed);
        byte[] live = first;
        int captures = 0, inputs = 0;
        var ocr = new OversizedNameOcr
        {
            WaitForRead = async () => { if (captures > 0) { await Task.Yield(); live = next; } },
            LocalHudLine = (image, x) => Task.FromResult(x == 450
                ? ReferenceEquals(image, next) && change == "round" ? "3" : "2"
                : ReferenceEquals(image, next) && change == "phase" ? "作战中" : "休息一下")
        };
        using var connection = new GameConnectionService();
        using var replacement = new GameConnectionService();
        var active = connection;
        Action? supersede = null;
        using var scanner = new OcrScannerService(() =>
        {
            if (++captures == 2)
            {
                if (change == "connection") active = replacement;
                if (change is "request" or "dialog-board") supersede!();
            }
            return live;
        }, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => active)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            RoundEnemyScroll = (_, _, _, _, _) => { inputs++; return false; },
            SendCapturedClick = (_, _, _, _) => { inputs++; return ClickResult.Sent; },
            SaveRoundEnemySample = (_, _) => { }
        };
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        supersede = () =>
        {
            if (change == "dialog-board")
            {
                scanner.SetDesktopDialogVisible(true);
                live = next;
                scanner.SetDesktopDialogVisible(false);
                return;
            }
            var nextHud = hud with { Round = 3 };
            tracker.Observe(nextHud); tracker.Observe(nextHud);
            Assert.Null(scanner.RequestRoundEnemyRead());
        };
        await scanner.ObserveRoundEnemiesAsync(first, hud, false, connection, scanner.RunRevision, connection.CaptureRevision,
            Environment.TickCount64, (panel, layout with { MoreBelow = scrolling }));
        Assert.Same(next, live);
        Assert.Equal(2, captures);
        Assert.Equal(!scrolling && change != "request", scanner.CurrentRoundEnemies!.HasCompleteList);
        Assert.Equal(0, inputs);
    }

    [Theory]
    [InlineData(false, "stable")]
    [InlineData(true, "stable")]
    [InlineData(false, "unreadable")]
    [InlineData(true, "different-round")]
    [InlineData(true, "unreadable-latest-round")]
    [InlineData(false, "unreadable-latest-phase")]
    [InlineData(false, "battle")]
    [InlineData(true, "board")]
    [InlineData(false, "page")]
    [InlineData(true, "late-round")]
    [InlineData(false, "late-phase")]
    [InlineData(false, "revalidated-phase")]
    [InlineData(true, "revalidated-phase")]
    [InlineData(false, "icon")]
    [InlineData(true, "icon")]
    [InlineData(true, "request")]
    [InlineData(true, "late-phase")]
    [InlineData(true, "icon-and-phase")]
    [InlineData(false, "icon-unreadable")]
    [InlineData(false, "icon-after-round-read")]
    [InlineData(true, "connection")]
    [InlineData(false, "request")]
    [InlineData(false, "clear")]
    public async Task RechecksPanelAfterLocalHudOcr(bool scroll, string change)
    {
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        using var before = new Bitmap(board);
        using (var g = Graphics.FromImage(before))
        {
            g.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
            g.FillRectangle(Brushes.White, 475, 27, 5, 9);
            g.FillRectangle(Brushes.White, 638, 25, 5, 9);
            if (change.StartsWith("icon")) g.FillRectangle(Brushes.White, 631, 25, 3, 2);
        }
        var first = ImageBytes.Encode(before);
        var layout = RoundEnemyReader.Inspect(before, false);
        using var during = new Bitmap(before);
        during.SetPixel(455, 30, Color.DimGray);
        if (change != "icon-after-round-read") during.SetPixel(650, 32, Color.DimGray);
        var changed = ImageBytes.Encode(during);
        using var last = new Bitmap(change == "board" ? board : during);
        if (change == "page") last.SetPixel(layout.Names.Left, layout.Title.Top, Color.White);
        if (change == "late-round") last.SetPixel(477, 30, Color.Black);
        if (change.StartsWith("icon")) last.SetPixel(632, 25, Color.Black);
        if (change is "late-phase" or "revalidated-phase" or "icon-and-phase") last.SetPixel(640, 30, Color.Black);
        if (change == "stable") last.SetPixel(650, 32, Color.Gray);
        var after = ImageBytes.Encode(last);
        using var connection = new GameConnectionService();
        using var replacement = new GameConnectionService();
        var active = connection;
        int captures = 0, labels = 0, inputs = 0;
        byte[] live = changed;
        Action? supersede = null;
        var ocr = new OversizedNameOcr { LocalHudLine = async (bytes, x) =>
        {
            if (ReferenceEquals(bytes, after))
            {
                labels++;
                if (x == 450) return change == "unreadable" ? "" : change == "late-round" ? "3" : "2";
                return change == "icon-unreadable" ? "" : change is "late-phase" or "icon-and-phase" ? "作战中" : "休息一下";
            }
            Assert.Same(changed, bytes);
            if (change.StartsWith("unreadable-latest") && labels >= 2)
            {
                labels++;
                return change == "unreadable-latest-round" ? "" : x == 450 ? "2" : "";
            }
            if (x != 450 && change.StartsWith("icon")) Assert.Equal(634, x);
            labels++;
            await Task.Yield();
            live = change.StartsWith("unreadable-latest") ? changed : after;
            if (change == "connection") active = replacement;
            if (change is "request" or "clear" && labels == 1) supersede!();
            return x == 450 ? change == "different-round" ? "3" : change == "unreadable" ? "" : "2"
                : change == "battle" ? "作战中" : change == "icon-unreadable" ? "" : "休息一下";
        } };
        using var scanner = new OcrScannerService(() => ++captures == 1 ? first : live, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => active)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            RoundEnemyScroll = (_, _, _, _, _) => { Assert.True(scroll); inputs++; return false; },
            SendCapturedClick = (_, _, _, _) => { Assert.False(scroll); inputs++; return ClickResult.Covered; },
            SaveRoundEnemySample = (_, _) => { }
        };
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud); tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        supersede = () =>
        {
            if (change == "clear")
            {
                Assert.True(scanner.CurrentRoundEnemies!.HasCompleteList);
                scanner.ClearRoundEnemies(2);
                return;
            }
            var next = hud with { Round = 3 };
            tracker.Observe(next); tracker.Observe(next);
            Assert.Null(scanner.RequestRoundEnemyRead());
        };
        await scanner.ObserveRoundEnemiesAsync(first, hud, false, connection, scanner.RunRevision, connection.CaptureRevision,
            Environment.TickCount64, (before, layout with { MoreBelow = scroll }));
        if (change == "clear")
        {
            Assert.Empty(scanner.CurrentRoundEnemies!.Names);
            Assert.Null(scanner.CurrentRoundEnemies.Hint);
            Assert.False(scanner.PlacementOverlayPaused);
        }
        bool firstLabelStops = change is "unreadable" or "different-round" or "connection" or "request" or "clear";
        bool finalHud = change is "stable" or "late-phase" or "late-round" or "icon-and-phase" or "icon" or "icon-after-round-read" or "revalidated-phase";
        Assert.Equal(change == "unreadable-latest-round" ? 5 : change == "unreadable-latest-phase" ? 8 : change == "unreadable" ? 3 : change == "icon-unreadable" ? 6 : finalHud ? change == "late-round" ? 3 : 4 : firstLabelStops ? 1 : 2, labels);
        Assert.Equal(change.StartsWith("unreadable-latest") ? 5 : change is "unreadable" or "icon-unreadable" ? 4 : firstLabelStops || change == "battle" ? 2 : 3, captures);
        Assert.Equal(change is "stable" or "icon" or "icon-after-round-read" or "revalidated-phase" ? 1 : 0, inputs);
    }

    [Theory]
    [InlineData("manual-board", 1280, "open")]
    [InlineData("manual-panel", 1600, "open")]
    [InlineData("automatic", 1920, "open")]
    [InlineData("passive", 1600, "open")]
    [InlineData("manual-panel", 1280, "no-button")]
    [InlineData("manual-panel", 1600, "closed")]
    [InlineData("automatic", 1280, "next-round")]
    [InlineData("manual-panel", 1280, "partial")]
    [InlineData("automatic", 1280, "partial")]
    [InlineData("manual-panel", 1280, "changed-ink")]
    [InlineData("manual-panel", 1280, "scroll-by-player")]
    public async Task ReturnsToBoardOnlyWhenTheRequestedManualListIsComplete(string entry, int latestWidth, string lastScene)
    {
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        var boardBytes = ImageBytes.Encode(board);
        using var panel = new Bitmap(1280, 720);
        if (lastScene != "no-button") DrawEnemyButton(panel, 255);
        using (var graphics = Graphics.FromImage(panel))
        {
            graphics.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var panelBytes = ImageBytes.Encode(panel);
        using var latest = new Bitmap(lastScene == "closed" ? board : panel, latestWidth, latestWidth * 9 / 16);
        if (lastScene is "changed-ink" or "scroll-by-player")
        {
            // An animated pixel behind the translucent panel changes its page stamp.
            var area = RoundEnemyReader.Inspect(latest, false);
            latest.SetPixel(area.Names.Left, area.Title.Top, Color.White);
            Assert.NotEqual(RoundEnemyReader.PageStamp(panel, RoundEnemyReader.Inspect(panel, false)),
                RoundEnemyReader.PageStamp(latest, area));
        }
        var latestBytes = ImageBytes.Encode(latest);
        var ocr = new OversizedNameOcr { NextRoundFrame = lastScene == "next-round" ? latestBytes : null };
        using var connection = new GameConnectionService();
        List<Point> clicks = [];
        int captures = 0;
        bool returned = false;
        bool observingPanel = false;
        using var scanner = new OcrScannerService(() => { captures++; return returned ? boardBytes : latestBytes; },
            new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = entry == "automatic",
            ShowPlacementOverlay = lastScene != "changed-ink",
            SaveRoundEnemySample = (game, sample) => FieldFeedback.Save(Path.Combine(TestOutput.Directory, "partial-panel-marks"), game, sample),
            RoundEnemyScroll = (_, _, _, _, _) => false,
            SendCapturedClick = (_, point, size, _) =>
            {
                clicks.Add(point);
                returned = observingPanel; // Simulated acknowledgement for this input-routing test.
                return ClickResult.Sent;
            }
        };
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        bool requested = entry.StartsWith("manual", StringComparison.Ordinal);
        if (requested) Assert.Null(scanner.RequestRoundEnemyRead());
        Assert.Equal(requested && scanner.ShowPlacementOverlay, scanner.PlacementOverlayPaused);
        if (requested && lastScene == "changed-ink")
        {
            scanner.ShowPlacementOverlay = true;
            Assert.True(scanner.PlacementOverlayPaused);
        }
        Task Board(bool recognized) => scanner.ObserveRoundEnemiesAsync(boardBytes, hud, recognized, connection,
            scanner.RunRevision, connection.CaptureRevision, Environment.TickCount64);
        if (entry is "manual-board" or "automatic")
        {
            await Board(true);
            Assert.InRange(Assert.Single(clicks).X, 900, 950);
            await Board(false); // Animation between opening and the first retained panel.
            Assert.Single(clicks);
            clicks.Clear();
        }
        var layout = RoundEnemyReader.Inspect(panel, false) with { MoreBelow = lastScene is "partial" or "scroll-by-player" };
        Task ObservePanel() => scanner.ObserveRoundEnemiesAsync(panelBytes, hud, false, connection, scanner.RunRevision,
            connection.CaptureRevision, Environment.TickCount64, (panel, layout), buffered: entry == "automatic");
        observingPanel = true;
        await ObservePanel();
        if (lastScene == "scroll-by-player")
        {
            Assert.True(scanner.CurrentRoundEnemies!.IsPartial);
            Assert.Empty(clicks);
            await scanner.ObserveRoundEnemiesAsync(latestBytes, hud, false, connection, scanner.RunRevision,
                connection.CaptureRevision, Environment.TickCount64 + 1);
        }
        Assert.Equal(["猎狗pro"], scanner.CurrentRoundEnemies!.Names);
        Assert.Equal(lastScene == "partial", scanner.CurrentRoundEnemies.IsPartial);
        if (lastScene == "partial") Assert.DoesNotContain("已返回棋盘", scanner.CurrentRoundEnemies.Hint);
        int reads = ocr.Reads;
        await ObservePanel();
        Assert.Equal(reads, ocr.Reads);
        bool shouldClose = entry != "passive" && lastScene is ("open" or "changed-ink" or "scroll-by-player");
        int scrollChecks = lastScene == "partial" ? 3 : lastScene == "scroll-by-player" ? 1 : 0;
        int returnChecks = shouldClose ? 4 : lastScene == "no-button" ? 3 : entry == "passive" || lastScene == "partial" ? 0 : 1;
        Assert.Equal(scrollChecks + returnChecks, captures);
        if (requested && shouldClose) Assert.False(scanner.PlacementOverlayPaused);
        if (requested && lastScene == "no-button") Assert.True(scanner.PlacementOverlayPaused);
        if (shouldClose)
        {
            var point = Assert.Single(clicks);
            Assert.InRange(point.X, 481 * latestWidth / 1280 - 1, 481 * latestWidth / 1280 + 1);
            Assert.InRange(point.Y, 30 * latestWidth / 1280 - 1, 30 * latestWidth / 1280 + 1);
        }
        else Assert.Empty(clicks);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task MultiPageWheelRetriesOnlyUnsentAndObservesLateMotion(bool automatic, bool unavailable)
    {
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        var boardBytes = ImageBytes.Encode(board);
        using var top = new Bitmap(board);
        using (var g = Graphics.FromImage(top))
        {
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
            g.FillRectangle(Brushes.Gray, 742, 345, 385, 14);
            g.FillRectangle(Brushes.Gray, 1118, 69, 3, 150);
        }
        using var bottom = new Bitmap(top);
        using (var g = Graphics.FromImage(bottom))
        {
            g.FillRectangle(Brushes.Black, 1118, 69, 3, 150);
            g.FillRectangle(Brushes.Gray, 1118, 191, 3, 150);
            g.FillRectangle(Brushes.White, 865, 150, 32, 5);
        }
        var first = ImageBytes.Encode(top);
        var last = ImageBytes.Encode(bottom);
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService();
        int grabs = 0, scrolls = 0;
        bool hidden = false;
        var clicks = new List<Point>();
        var screens = new Queue<byte[]>();
        byte[]? Capture()
        {
            if (++grabs == 1 || unavailable) return null;
            return screens.Count > 0 ? screens.Dequeue() : first;
        }
        using var scanner = new OcrScannerService(Capture, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            AutomaticRoundEnemies = automatic, RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            RoundEnemyScroll = (_, _, _, _, pulses) => { Assert.True(hidden); Assert.True(pulses > 0); scrolls++; return true; },
            SendCapturedClick = (_, point, _, _) => { Assert.True(hidden); clicks.Add(point); return ClickResult.Sent; },
            SaveRoundEnemySample = (_, _) => { }
        };
        scanner.BoardMarkerVisibilityChanged += () => hidden = scanner.BoardMarkersHidden;
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scanner)!;
        tracker.Observe(hud); tracker.Observe(hud);
        long tick = Environment.TickCount64 + 10;
        Task Observe(byte[] image) => scanner.ObserveRoundEnemiesAsync(image, hud, true, connection,
            scanner.RunRevision, connection.CaptureRevision, tick += 200);
        if (automatic) await Observe(boardBytes);
        else Assert.Null(scanner.RequestRoundEnemyRead());
        Assert.True(hidden);
        await Observe(first);
        Assert.Equal(0, scrolls);
        await Observe(first);
        await Observe(first);
        await Observe(first);
        Assert.True(scanner.CurrentRoundEnemies!.IsPartial);
        Assert.Equal(automatic ? 1 : 0, clicks.Count);
        if (unavailable)
        {
            Assert.Equal(3, grabs);
            Assert.Equal(0, scrolls);
            return;
        }
        Assert.Equal(1, scrolls);
        Assert.Contains("尚未确认页面移动", scanner.CurrentRoundEnemies.Hint);
        await Observe(last);
        Assert.True(scanner.CurrentRoundEnemies.IsPartial);
        screens.Enqueue(last); screens.Enqueue(last); screens.Enqueue(last); screens.Enqueue(boardBytes);
        await Observe(last);
        Assert.True(scanner.CurrentRoundEnemies.HasCompleteList);
        Assert.Equal("已返回棋盘。", scanner.CurrentRoundEnemies.Hint);
        Assert.Equal(1, scrolls);
        Assert.Equal(automatic ? 2 : 1, clicks.Count);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RecoveryAfterCaptureLossChecksPanelAndCurrentRound(bool panelOpened, bool roundChanged)
    {
        var ocr = new OversizedNameOcr(hudRound: roundChanged ? 2 : 1);
        using var connection = new GameConnectionService();
        using var closed = new Bitmap(1280, 720);
        DrawEnemyButton(closed, 255);
        using var opened = new Bitmap(closed);
        using (var graphics = Graphics.FromImage(opened))
        {
            graphics.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var closedBytes = ImageBytes.Encode(closed);
        var openBytes = ImageBytes.Encode(opened);
        byte[]? capture = null;
        int clicks = 0;
        using var scanner = new OcrScannerService(() => capture, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            AutomaticRoundEnemies = true, RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        await scanner.ScanNowAsync();
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(1, 4, 5, false, "规程等级13", true);
        tracker.Observe(hud);
        tracker.Observe(hud);
        Task Observe(byte[] image, long tick) => scanner.ObserveRoundEnemiesAsync(image, hud, true,
            connection, scanner.RunRevision, connection.CaptureRevision, tick);
        await Observe(closedBytes, 0);
        await Observe(closedBytes, 200);
        await scanner.ScanNowAsync(); // PC foreground mismatch: capture returns null.
        Assert.Equal(1, clicks);

        if (roundChanged && !panelOpened)
        {
            hud = hud with { Round = 2 };
            await Observe(closedBytes, 14000); // HUD moved ahead of the stabilized tracker.
            Assert.Equal(1, clicks);
            tracker.Observe(hud);
            tracker.Observe(hud);
            await Observe(closedBytes, 14500);
            Assert.Equal(2, scanner.CurrentRoundEnemies!.Round);
            Assert.Equal(2, clicks);
            return;
        }
        if (panelOpened)
        {
            capture = openBytes; // An unexpected auto-close would be observable.
            await scanner.ScanNowAsync();
            if (roundChanged)
            {
                Assert.Empty(scanner.CurrentRoundEnemies!.Names);
                await scanner.ScanNowAsync();
            }
            Assert.Equal(roundChanged ? 2 : 1, scanner.CurrentRoundEnemies!.Round);
            Assert.Equal(["猎狗pro"], scanner.CurrentRoundEnemies!.Names);
            var reads = ocr.Reads;
            await Observe(openBytes, 14500);
            Assert.Equal(reads, ocr.Reads);
            Assert.Equal(1, clicks);
            return;
        }
        await Observe(closedBytes, 14000);
        await Observe(closedBytes, 17500);
        Assert.Equal(1, clicks);
        await Observe(closedBytes, 18000);
        Assert.Equal(2, clicks);
        await Observe(closedBytes, 18500);
        await Observe(closedBytes, 22500);
        await Observe(closedBytes, 23000);
        Assert.Contains("未确认敌人面板", scanner.CurrentRoundEnemies!.Hint);
        Assert.Equal(2, clicks);
        Assert.Equal(0, ocr.Reads);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task BriefPanelDuringBusyScanBelongsOnlyToItsRound(bool probe, bool newRound, bool automatic)
    {
        using var closed = new Bitmap(1280, 720);
        using var open = new Bitmap(closed);
        using (var g = Graphics.FromImage(open))
        {
            g.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var panel = ImageBytes.Encode(open);
        var shop = ImageBytes.Encode(closed);
        var ocr = new OversizedNameOcr(hudRound: 1) { NextRoundFrame = newRound ? shop : null };
        using var connection = new GameConnectionService();
        Action? duringCapture = null;
        byte[]? live = null;
        int fullCaptures = 0;
        using var scanner = new OcrScannerService(() => { duringCapture?.Invoke(); return live; },
            new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            AutomaticRoundEnemies = automatic, RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            SaveRoundEnemySample = (_, _) => { },
            CaptureEnemyPanelFrame = probe ? () => { fullCaptures++; return panel; } : null,
            SendCapturedClick = (_, _, _, _) => throw new InvalidOperationException("Unexpected input")
        };
        await scanner.ScanNowAsync(); // Attach the source before stabilizing the preparation HUD.
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(1, 4, 5, false, null, true);
        tracker.Observe(hud);
        tracker.Observe(hud);
        scanner.ProbeBusyRound();
        Assert.Equal(0, fullCaptures);
        duringCapture = () => { scanner.ProbeBusyRound(); scanner.ProbeBusyRound(); };
        await scanner.ScanNowAsync();
        Assert.Equal(0, ocr.Reads);
        live = shop;
        await scanner.ScanNowAsync();
        Assert.Equal(probe ? 1 : 0, fullCaptures);
        if (probe && !newRound)
        {
            Assert.Equal(["猎狗pro"], scanner.CurrentRoundEnemies!.Names);
            await scanner.ScanNowAsync();
            Assert.Equal(1, fullCaptures);
        }
        else Assert.Empty(scanner.CurrentRoundEnemies?.Names ?? []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DropsBufferedPanelWhenSourceOrRunChanges(bool changeSource)
    {
        var ocr = new OversizedNameOcr();
        using var first = new GameConnectionService();
        using var second = new GameConnectionService();
        var active = first;
        Action? duringCapture = null;
        using var frame = new Bitmap(1280, 720);
        var bytes = ImageBytes.Encode(frame);
        int fullCaptures = 0;
        using var scanner = new OcrScannerService(() => { duringCapture?.Invoke(); return null; },
            new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => active)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            CaptureEnemyPanelFrame = () => { fullCaptures++; return bytes; }
        };
        await scanner.ScanNowAsync();
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(1, 4, 5, false, null, true);
        tracker.Observe(hud);
        tracker.Observe(hud);
        duringCapture = scanner.ProbeBusyRound;
        await scanner.ScanNowAsync();
        var slot = typeof(OcrScannerService).GetField("_bufferedPanel", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.NotNull(slot.GetValue(scanner));
        if (changeSource) active = second;
        else scanner.ResetEconomy();
        await scanner.ScanNowAsync();
        Assert.Null(slot.GetValue(scanner));
        Assert.Equal(1, fullCaptures);
        Assert.Equal(0, ocr.Reads);
    }

    [Fact]
    public void ManualRetryWorksWithAutomaticDisabledAndDoesNotRepeatAfterSuccess()
    {
        var state = new RoundEnemyState();
        var now = DateTime.UtcNow;
        state.Observe(2);
        Assert.False(state.CanOpen(automatic: false, sceneRecognized: true, now));
        Assert.True(state.CanOpen(automatic: true, sceneRecognized: true, now));
        Assert.False(state.CanOpen(automatic: true, sceneRecognized: false, now));
        Assert.True(state.TryAutoOpen());
        state.BeginConfirmation();
        state.PanelRead = true;
        Assert.True(state.RequestManual());
        Assert.False(state.PanelRead);
        Assert.False(state.RequestManual());
        Assert.False(state.CanOpen(automatic: false, sceneRecognized: true, now));
        state.EndConfirmation();
        Assert.True(state.CanOpen(automatic: false, sceneRecognized: true, now.AddSeconds(3)));
        Assert.True(state.TryManualOpen());
        Assert.False(state.CanOpen(automatic: false, sceneRecognized: true, now.AddSeconds(3)));
        Assert.True(state.Info!.IsReading);
        Assert.True(state.CancelManualOnCaptureLoss());
        Assert.False(state.Info!.IsReading);
        Assert.True(state.RequestManual());
        state.ApplyRead(new(["猎狗pro"], [], true, true, false, "敌人", 0));
        Assert.False(state.RequestManual());
        Assert.Equal("猎狗pro", Assert.Single(state.Info!.Names));
        Assert.True(state.Observe(3));
        Assert.Empty(state.Info!.Names);
    }

    [Fact]
    [Trait("Category", "LocalScreenshot")]
    public async Task LiveFieldSwitchFreezesTheLastSingleFrameRead()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await HongxueCompanion.Core.Data.GarrisonBoardStore.LoadAsync(data))!;
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = HongxueCompanion.Core.Models.GameCaptureSource.Adb });
        var samples = Path.Combine(AppContext.BaseDirectory, "TestData", "Board");
        byte[]? frame = File.ReadAllBytes(Path.Combine(samples, "manual-roster-round5.png"));
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps)
        };
        Assert.False(scanner.AutomaticLiveField);
        await scanner.ScanNowAsync();
        Assert.Empty(scanner.LiveRoster.Observations);
        int before = captures;
        Assert.Contains("上场", await scanner.ReadLiveFieldAsync());
        Assert.Equal(1, captures - before);
        var manual = scanner.LiveRoster.Observations.Last();
        Assert.Equal(5, manual.Round);
        frame = File.ReadAllBytes(Path.Combine(samples, "manual-roster-round6.png"));
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var (width, height) = ImageBytes.GetDimensions(frame);
        var hud = await scanner.EconomyReader.ReadPreparationAsync(frame, width, height);
        Assert.Equal(6, hud.Round);
        tracker.Observe(hud);
        tracker.Observe(hud);
        await scanner.ScanNowAsync();
        Assert.Same(manual, scanner.LiveRoster.Observations.Last());
        scanner.AutomaticLiveField = true;
        await scanner.ScanNowAsync();
        var automatic = scanner.LiveRoster.Observations.Last();
        Assert.Equal(6, automatic.Round);
        scanner.AutomaticLiveField = false;
        await scanner.ScanNowAsync();
        Assert.Same(automatic, scanner.LiveRoster.Observations.Last());
        frame = null;
        before = captures;
        Assert.Contains("未取得", await scanner.ReadLiveFieldAsync());
        Assert.Equal(1, captures - before);
        Assert.Same(automatic, scanner.LiveRoster.Observations.Last());
    }

    [Theory]
    [Trait("Category", "LocalScreenshot")]
    [InlineData("C5")]
    [InlineData("B7-hidden")]
    [InlineData("B7-neighbor")]
    [InlineData("C5-unknown")]
    public async Task CityFieldReviewUsesConfirmedSlotAndSavesFailedClicks(string scenario)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await HongxueCompanion.Core.Data.GarrisonBoardStore.LoadAsync(data))!;
        var dir = Path.Combine(AppContext.BaseDirectory, "TestData", "Board");
        var board = File.ReadAllBytes(Path.Combine(dir, "city-expanded-a6-174304.png"));
        var detail = File.ReadAllBytes(Path.Combine(dir, "city-c5-detail-1750.png"));
        if (scenario == "C5-unknown")
        {
            using var stream = new MemoryStream(detail);
            using var bitmap = new Bitmap(stream);
            using (var g = Graphics.FromImage(bitmap)) g.FillRectangle(Brushes.Black,bitmap.Width*.38f,0,bitmap.Width*.62f,bitmap.Height);
            detail = ImageBytes.Encode(bitmap);
        }
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = HongxueCompanion.Core.Models.GameCaptureSource.Adb });
        var live = board;
        var clicks = new List<Point>();
        RecognitionSample? saved = null;
        using var scanner = new OcrScannerService(() => live, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), LiveReader = new(data,maps), BoardRecognizer = new(maps),
            FieldTiers = new Dictionary<string,int> { ["卡达"]=1, ["奥尔佳"]=3, ["烈夏"]=1, ["地灵"]=1, ["陨星"]=1, ["“暴躁铁皮”"]=5 },
            SaveFieldReview = (_, sample) => saved = sample,
            SendCapturedClick = (_, point, _, _) =>
            {
                clicks.Add(point);
                if (scenario != "B7-hidden") live = clicks.Count == 1 ? detail : board;
                return ClickResult.Sent;
            }
        };
        Assert.Contains("上场 6 人", await scanner.ReadLiveFieldAsync());
        var slot = scenario.StartsWith("B7") ? new FieldSlot(4,1) : new FieldSlot(2,2);
        var unit = scanner.LiveRoster.Units.Single(u => u.Mark.Slot == slot);
        var result = await scanner.ReadLiveFieldAsync(unit);
        if (scenario == "C5")
        {
            Assert.Contains("已核实为卡达", result);
            Assert.Contains("已返回棋盘", result);
            Assert.Equal(2, clicks.Count);
            Assert.Null(saved);
            return;
        }
        Assert.NotNull(saved);
        Assert.Contains(saved.Frames, f => f.Step == "点击前" && f.Image.Length > 0);
        Assert.Contains(saved.Frames, f => f.Step.Contains(slot.ToString()) && f.Image.Length > 0);
        Assert.Contains(saved.Actions, a => a.Contains("点击 {X="));
        Assert.Contains(scenario switch { "B7-hidden" => "panel-hidden", "B7-neighbor" => "focus=C5", _ => "focus=unknown" }, saved.Result);
        Assert.Equal(scenario == "B7-hidden" ? 2 : 1, clicks.Count);
        Assert.Equal(clicks.Count, clicks.Distinct().Count());
        Assert.DoesNotContain(scanner.LiveRoster.Units, u => u.Mark.Slot == new FieldSlot(4,1) && u.Name == "卡达");
    }

    [Fact]
    [Trait("Layer", "Benchmark")]
    public async Task SlowCaptureLeavesEnemyRequestActiveWhileFieldRecognitionTimesOut()
    {
        var ocr = new OversizedNameOcr();
        var folder = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await HongxueCompanion.Core.Data.GarrisonBoardStore.LoadAsync(folder))!;
        using var connection = new GameConnectionService(new() { Source = HongxueCompanion.Core.Models.GameCaptureSource.Adb });
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        var clicks = 0;
        using var scanner = new OcrScannerService(() =>
        {
            Interlocked.Increment(ref reads);
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(16));
            return null;
        }, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), LiveReader = new(folder, maps), BoardRecognizer = new(maps),
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        tracker.Observe(hud);
        tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        var field = scanner.ReadLiveFieldAsync();
        try
        {
            Assert.True(entered.Wait(2000));
            Assert.Contains("8 秒", await field.WaitAsync(TimeSpan.FromSeconds(12)));
            Assert.True(scanner.CurrentRoundEnemies!.IsReading);
            Assert.Null(scanner.RequestRoundEnemyRead());
        }
        finally { release.Set(); }
        Assert.DoesNotContain("正在识别", await scanner.ReadLiveFieldAsync());
        Assert.Empty(scanner.LiveRoster.Units);
        Assert.Equal(2, reads);
        Assert.Equal(0, clicks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BattleCancelsManualReadingAndRejectsLatePanelOcr(bool automatic)
    {
        using var panel = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(panel))
        {
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var image = ImageBytes.Encode(panel);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ocr = new OversizedNameOcr { WaitForRead = async () => { entered.TrySetResult(); await release.Task; } };
        using var connection = new GameConnectionService();
        var hud = new OversizedNameOcr();
        int clicks = 0, captures = 0, changes = 0;
        using var scanner = new OcrScannerService(() => { captures++; return image; }, new GarrisonOcrStrategy(),
            new ShopReader(hud, []), hud, new(), [], intervalMs: 60000, getConnection: () => connection)
        {
            AutoRecognitionEnabled = automatic, ShowPlacementOverlay = true,
            RoundEnemyReader = new(ocr), EconomyReader = new(hud),
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        var prep = new PassiveMatchSnapshot
        {
            RunRevision = scanner.RunRevision, CaptureRevision = connection.CaptureRevision, MatchGeneration = 1,
            ViewOwnership = ViewOwnership.Own, Round = FieldGroup<RoundState>.Complete(new(2, 3), 1)
        };
        scanner.ApplyPassiveSnapshot(prep);
        var pauses = new List<bool>();
        scanner.PlacementOverlayPauseChanged += () => pauses.Add(scanner.PlacementOverlayPaused);
        scanner.RoundEnemiesChanged += () => changes++;
        Assert.Null(scanner.RequestRoundEnemyRead());
        var read = scanner.ScanAsync(true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            scanner.ApplyPassiveSnapshot(prep with { Round = FieldGroup<RoundState>.Complete(new(2, 4), 2) });
        }
        finally { release.TrySetResult(); }
        await read;
        await scanner.ScanAsync(true);
        Assert.Equal([true, false], pauses);
        Assert.Equal(2, changes);
        Assert.False(scanner.CurrentRoundEnemies!.IsReading);
        Assert.Contains("已进入战斗", scanner.CurrentRoundEnemies.Hint);
        Assert.Empty(scanner.CurrentRoundEnemies.Names);
        Assert.Equal(1, ocr.Reads);
        Assert.Equal(0, clicks);
        Assert.Equal(1, captures);
        Assert.NotNull(scanner.RequestRoundEnemyRead());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LatePanelOcrCannotWriteToANewManualRequest(bool clear)
    {
        using var panel = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(panel))
        {
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        var image = ImageBytes.Encode(panel);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ocr = new OversizedNameOcr { WaitForRead = async () => { entered.TrySetResult(); await release.Task; } };
        using var connection = new GameConnectionService();
        int clicks = 0;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr,
            new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr),
            SendCapturedClick = (_, _, _, _) => { clicks++; return ClickResult.Sent; }
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        var hud = new ShopEconomy(2, 4, 5, false, null, true);
        tracker.Observe(hud); tracker.Observe(hud);
        if (!clear) Assert.Null(scanner.RequestRoundEnemyRead());
        var old = scanner.ObserveRoundEnemiesAsync(image, hud, false, connection, scanner.RunRevision, connection.CaptureRevision,
            Environment.TickCount64, (panel, RoundEnemyReader.Inspect(panel, false)));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (clear) scanner.ClearRoundEnemies(2);
            else
            {
                var next = hud with { Round = 3 };
                tracker.Observe(next);
                tracker.Observe(next);
                Assert.Null(scanner.RequestRoundEnemyRead());
            }
        }
        finally { release.TrySetResult(); }
        await old;
        Assert.Equal(!clear, scanner.CurrentRoundEnemies!.IsReading);
        Assert.Equal(clear ? 2 : 3, scanner.CurrentRoundEnemies.Round);
        Assert.Empty(scanner.CurrentRoundEnemies.Names);
        if (!clear) Assert.Equal(1, ocr.Reads);
        Assert.Equal(0, clicks);
    }

    [Fact]
    public async Task OversizedOcrBoxInSmallMixedScriptNameGetsOneEnlargedRetry()
    {
        var ocr = new OversizedNameOcr();
        using var frame = new Bitmap(1280, 720);
        using (var graphics = Graphics.FromImage(frame))
        {
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.Gray, 742, 250, 385, 14);
            graphics.FillRectangle(Brushes.White, 795, 80, 40, 12);
            graphics.FillRectangle(Brushes.White, 862, 122, 46, 19);
        }
        using var stream = new MemoryStream();
        frame.Save(stream, ImageFormat.Png);
        var layout = RoundEnemyReader.Inspect(frame, locateButton: false);
        var result = await new RoundEnemyReader(ocr).ReadAsync(stream.ToArray(), frame, layout);
        Assert.Equal(new[] { "猎狗pro" }, result!.Names);
        Assert.Equal(3, ocr.Reads);
    }

    [Fact]
    public void CompletedListAndAutomaticAttemptAreSharedForTheRound()
    {
        var state = new RoundEnemyState();
        Assert.True(state.Observe(5));
        Assert.Empty(state.Info!.Names);
        Assert.True(state.TryAutoOpen());
        Assert.False(state.TryAutoOpen());
        state.PanelRead = true;
        state.ApplyRead(new(["源石虫"], [], true, true, false, "敌人", 0));
        state.PanelClosed();
        Assert.False(state.Observe(5));
        Assert.False(state.Observe(4));
        Assert.Equal("源石虫", Assert.Single(state.Info!.Names));
        Assert.True(state.Observe(6));
        Assert.Empty(state.Info!.Names);
        Assert.True(state.TryAutoOpen());
        state.Reset();
        Assert.True(state.Observe(1));
        Assert.False(state.AutoAttempted);
    }

    [Fact]
    public void CompletesScrolledListOnlyAfterReadingOverlappingPagesFromTheTop()
    {
        var state = new RoundEnemyState();
        state.Observe(3);
        state.ApplyRead(new(["宿主士兵", "步兵"], ["磨砻"], true, false, false, "敌人", 0));
        Assert.True(state.Info!.IsPartial);
        Assert.Equal("敌人", state.CoveredPage!.LastSection);
        Assert.True(state.RequestManual());
        state.ApplyRead(new(["源石虫"], [], false, true, false, "敌人", 0));
        Assert.True(state.Info!.IsPartial);
        Assert.Contains("源石虫", state.Info.Names);
        state.ApplyRead(new(["步兵", "源石虫"], [], false, true, false, "敌人", 0));
        Assert.True(state.Info!.HasCompleteList);
        Assert.Equal(new[] { "宿主士兵", "步兵", "源石虫" }, state.Info.Names);
        Assert.Equal("磨砻", Assert.Single(state.Info.Bounties));
    }

    [Fact]
    public void FourthRoundEnemyPagePreservesBountyFromFirstPage()
    {
        var state = new RoundEnemyState();
        state.Observe(4);
        state.ApplyRead(new(["萨卡兹刀兵", "萨卡兹大剑手"], ["遮天面包机"], true, false, false, "敌人", 0));
        state.ApplyRead(new(["萨卡兹刀兵", "萨卡兹大剑手", "萨卡兹大剑组长"], [], true, true, false, "敌人", 0));
        Assert.True(state.Info!.HasCompleteList);
        Assert.Equal(["遮天面包机"], state.Info.Bounties);
        Assert.Equal(3, state.Info.RouteNames.Count);
    }

    [Fact]
    public void BountyAloneAndAnUnresolvedMiddleRowCannotCompleteTheRoster()
    {
        var state = new RoundEnemyState();
        state.Observe(11);
        state.ApplyRead(new([], ["异质裂兽·α"], true, true, false, "悬赏", 0));
        Assert.True(state.Info!.IsPartial);
        state.ApplyRead(new(["磨砻"], ["异质裂兽·α"], true, false, true, "敌人", 1));
        state.ApplyRead(new(["磨砻", "俗心"], [], false, true, false, "敌人", 0));
        Assert.False(state.Info.HasCompleteList);
        state.Observe(14);
        state.ApplyRead(new(["宿主重装士兵"], [], true, false, false, "敌人", 0) { Leaders = ["假想敌：管"] });
        state.ApplyRead(new(["宿主重装士兵", "堂皇", "“余音”"], [], false, true, false, "敌人", 0));
        Assert.True(state.Info.HasCompleteList);
        Assert.Equal(["假想敌：管"], state.Info.Leaders);
        Assert.Equal(3, state.Info.Names.Count);
    }

    [Fact]
    public void MatchingNameCannotBridgeAGapBetweenTwoKnownThumbPositions()
    {
        var state = new RoundEnemyState();
        state.Observe(9);
        state.ApplyRead(new(["猎狗pro"], [], true, false, false, "敌人", 0) { ScrollTop = .10, ScrollBottom = .22 });
        state.ApplyRead(new(["猎狗pro"], [], false, true, false, "敌人", 0) { ScrollTop = .34, ScrollBottom = .46 });
        Assert.False(state.Info!.HasCompleteList);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true, "same-panel")]
    [InlineData(true, false, true, "same-panel")]
    [InlineData(false, false, true, "player-closed")]
    [InlineData(false, false, true, "capture-lost")]
    [InlineData(false, false, true, null, 1)]
    [InlineData(false, false, true, null, 5)]
    public async Task ScrollsOwnedPanelsOnlyAndRequiresAnOverlappingStableBottom(bool adb, bool passive, bool moves, string? interruption = null, int intermediatePages = 0)
    {
        using var top = new Bitmap(1280, 720);
        using (var g = Graphics.FromImage(top))
        {
            DrawEnemyButton(top, 255);
            g.FillRectangle(Brushes.White, 795, 80, 40, 12);
            g.FillRectangle(Brushes.White, 862, 122, 46, 19);
            g.FillRectangle(Brushes.Gray, 742, 345, 385, 14);
            g.FillRectangle(Brushes.Gray, 1118, 69, 3, 150);
        }
        using var bottom = new Bitmap(top);
        using (var g = Graphics.FromImage(bottom))
        {
            g.FillRectangle(Brushes.Black, 1118, 69, 3, 150);
            g.FillRectangle(Brushes.Gray, 1118, 191, 3, 150);
            // A changed visible row footprint accompanies the moved thumb.
            g.FillRectangle(Brushes.White, 865, 150, 32, 5);
        }
        var hud = new ShopEconomy(2, 5, 4, false, "规程等级7", true);
        var first = ImageBytes.Encode(top);
        var last = ImageBytes.Encode(bottom);
        var live = first;
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService(new()
        {
            Source = adb ? HongxueCompanion.Core.Models.GameCaptureSource.Adb : HongxueCompanion.Core.Models.GameCaptureSource.Pc
        });
        using var board = new Bitmap(1280, 720);
        DrawEnemyButton(board, 255);
        var boardBytes = ImageBytes.Encode(board);
        RoundEnemyState? state = null;
        int scrolls = 0, closes = 0, opens = 0, returnedFrames = 0;
        using var scanner = new OcrScannerService(() => { if (live == boardBytes) returnedFrames++; return live; }, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            RoundEnemyReader = new(ocr), EconomyReader = new(ocr), AutomaticRoundEnemies = false,
            SaveRoundEnemySample = (_, _) => { },
            RoundEnemyScroll = (target, point, size, revision, pulses) =>
            {
                Assert.Equal(adb, target.IsAdb);
                Assert.Equal(connection.CaptureRevision, revision);
                Assert.True(RoundEnemyReader.Inspect(top, false).Names.Contains(point));
                scrolls++;
                if (moves) live = last;
                if (scrolls <= intermediatePages)
                {
                    Assert.Equal(scrolls == 1 ? 1 : 8, pulses);
                    using var intermediate = new Bitmap(top);
                    using (var graphics = Graphics.FromImage(intermediate))
                    {
                        graphics.FillRectangle(Brushes.Black, 1118, 69, 3, 150);
                        graphics.FillRectangle(Brushes.CadetBlue, 1118, 69 + scrolls * 4, 3, 150);
                    }
                    live = ImageBytes.Encode(intermediate);
                }
                // The player can move the panel before the injected scroll is acknowledged.
                return interruption == null;
            },
            SendCapturedClick = (_, point, _, _) =>
            {
                if (interruption != null && opens == 0)
                {
                    Assert.Equal(RoundEnemyReader.Inspect(board, true).Button, point);
                    opens++;
                }
                else { Assert.Equal(new Point(481, 30), point); closes++; live = boardBytes; }
                return ClickResult.Sent;
            }
        };
        var tracker = (ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);
        tracker.Observe(hud);
        if (!passive) Assert.Null(scanner.RequestRoundEnemyRead());
        long captureTick = Environment.TickCount64;
        Task Observe(byte[] bytes) => scanner.ObserveRoundEnemiesAsync(bytes, hud, true, connection, scanner.RunRevision,
            connection.CaptureRevision, ++captureTick);
        if (interruption != null)
        {
            state = (RoundEnemyState)typeof(OcrScannerService).GetField("_roundEnemyState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scanner)!;
            await Observe(boardBytes);
            Assert.Equal(1, opens);
        }
        await Observe(first);
        if (interruption != null)
        {
            Assert.True(scanner.CurrentRoundEnemies!.IsPartial);
            Assert.Equal(0, closes);
            if (interruption == "player-closed") await Observe(boardBytes);
            if (interruption == "capture-lost") Assert.True(state!.CancelManualOnCaptureLoss());
            await Observe(last);
            await Observe(last);
            Assert.Equal(interruption == "same-panel" ? 1 : 0, closes);
            Assert.Equal(closes, returnedFrames);
            Assert.True(scanner.CurrentRoundEnemies!.HasCompleteList);
            Assert.Equal(1, scrolls);
            return;
        }
        if (passive)
        {
            Assert.True(scanner.CurrentRoundEnemies!.IsPartial);
            await Observe(last);
        }
        Assert.Equal(passive ? 0 : intermediatePages + 1, scrolls);
        Assert.Equal(passive || !moves ? 0 : 1, closes);
        Assert.Equal(moves, scanner.CurrentRoundEnemies!.HasCompleteList);
    }

    [Theory]
    [InlineData("shop-closure-round1-1600x1024.png", 1144)]
    [InlineData("shop-terminal-ui100-2000x1125.png", 1430)]
    [InlineData("shop-ui100-2000x1125.png", 1474)]
    [InlineData("shop-ursus-ui100-2000x1125.png", 1431)]
    public void FindsEnemyButtonWithoutMistakingTheShopForTheEnemyPanel(string file, int expectedX)
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        var layout = RoundEnemyReader.Inspect(frame, locateButton: true);
        Assert.True(layout.Title.IsEmpty);
        Assert.InRange(layout.Button!.Value.X, expectedX - 17, expectedX + 17);
    }

    [Theory]
    [InlineData(1280, 720, 255)]
    [InlineData(1434, 807, 160)]
    [InlineData(1920, 1080, 255)]
    public void FindsTheGlyphsInsideAGlowingBorder(int width, int height, int brightness)
    {
        using var frame = new Bitmap(width, height);
        DrawEnemyButton(frame, brightness);
        var layout = RoundEnemyReader.Inspect(frame, locateButton: true);
        Assert.NotNull(layout.Button);
        Assert.InRange(layout.Button.Value.X, (int)(1375 * width / 1920d), (int)(1395 * width / 1920d));
    }

    [Theory]
    [InlineData("ban-sample-1920x1080.png")]
    [InlineData("info-ingame-1920x1080.png")]
    [InlineData("gameplay-markers-1920x1080.png")]
    public void IgnoresFramesWithoutEnemyButton(string file)
    {
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        Assert.Null(RoundEnemyReader.Inspect(frame, locateButton: true).Button);
    }

    private static void DrawEnemyButton(Bitmap frame, int brightness)
    {
        using var graphics = Graphics.FromImage(frame);
        graphics.Clear(Color.Black);
        graphics.ScaleTransform(frame.Width / 1280f, frame.Height / 720f);
        graphics.FillRectangle(Brushes.Cyan, 469, 21, 24, 18);
        graphics.FillRectangle(Brushes.Black, 479, 25, 4, 11);
        graphics.ResetTransform();
        graphics.ScaleTransform(frame.Width / 1920f, frame.Height / 1080f);
        using var outline = new Pen(Color.FromArgb(brightness, brightness * 4 / 5, 25), 3);
        using var glyph = new SolidBrush(outline.Color);
        graphics.DrawRectangle(outline, 1343, 28, 91, 34);
        graphics.DrawEllipse(outline, 1356, 37, 20, 18);
        graphics.FillRectangle(glyph, 1370, 47, 7, 11);
        foreach (var x in new[] { 1387, 1403 })
            graphics.FillPolygon(glyph, new[] { new Point(x, 42), new Point(x + 13, 48), new Point(x, 54) });
    }

    private sealed class OversizedNameOcr(bool hasNames = true, int hudRound = 2) : IOcrEngine
    {
        public string Heading { get; init; } = "敌人";
        public int Reads { get; private set; }
        public int RosterReads { get; private set; }
        public byte[]? NextRoundFrame { get; init; }
        public Func<Task>? WaitForRead { get; init; }
        public Func<byte[], int, Task<string>>? LocalHudLine { get; init; }

        public async Task<IReadOnlyList<OcrTextResult>> RecognizeRegionAsync(byte[] png, int x, int y, int w, int h)
        {
            Reads++;
            if (WaitForRead is not null) await WaitForRead();
            if (!(y == 0 && w > 700)) RosterReads++;
            IReadOnlyList<OcrTextResult> result = y == 0 && w > 700 ? [new($"回合{(ReferenceEquals(png, NextRoundFrame) ? hudRound + 1 : hudRound)}", (450*w/768, 26*w/768, 40*w/768, 13*w/768)), new("休息一下", (631*w/768, 24*w/768, 54*w/768, 16*w/768))]
                : x != 0 ? [new(Heading, (x + 15, y, 35, 16))]
                : !hasNames ? []
                : w < 300 ? [new("措狗pro", (20, 3, 50, 36))]
                : [new("猎狗pro", (20, 17, 76, 24))];
            return result;
        }

        public async Task<IReadOnlyList<OcrTextResult>> RecognizeLineAsync(byte[] png, int x, int y, int w, int h)
        {
            Reads++;
            var (width, _) = ImageBytes.GetDimensions(png);
            int scaledX = (int)Math.Round(x * 1280d / width);
            if (scaledX == 450 || scaledX is >= 630 and <= 664 && y <= width / 32)
            {
                string value = LocalHudLine != null ? await LocalHudLine(png, x) : scaledX == 450
                    ? (ReferenceEquals(png, NextRoundFrame) ? hudRound + 1 : hudRound).ToString() : "休息一下";
                return [new(value, (x, y, w, h))];
            }
            return hasNames ? [new("猎狗pro", (x, y, w, h))] : [];
        }

        public Task<string?> FindCandidateInRegionAsync(byte[] png, int x, int y, int w, int h, IReadOnlyList<string> candidates)
            => throw new NotSupportedException();
    }
}
