using System.Drawing;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

[Collection("Native OCR")]
public class StartupInformationTests
{
    [Theory]
    [InlineData("shop-terminal-ui100-2000x1125.png", 579, 46)]
    [InlineData("shop-ui100-2000x1125.png", 528, 40)]
    [InlineData("shop-ursus-ui100-2000x1125.png", 573, 45)]
    [InlineData("shop-closure-round1-1600x1024.png", 459, 30)]
    public void RecordedShopThemesTargetTheRingBesideTheRound(string file, int x, int y)
    {
        var pixels = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        var point = OcrScannerService.InformationControl(pixels, false)!.Value.Point;
        Assert.InRange(point.X, x - 3, x + 3);
        Assert.InRange(point.Y, y - 3, y + 3);
    }

    [Theory]
    [InlineData("ban-sample-1920x1080.png")]
    [InlineData("gameplay-markers-1920x1080.png")]
    [InlineData("info-ingame-1920x1080.png")]
    public void UnrelatedAndOpenInformationScreensHaveNoLensTarget(string file)
    {
        var pixels = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        Assert.Null(OcrScannerService.InformationControl(pixels, false));
    }

    [Theory]
    [InlineData(0x471833, 0xB44F80, true)]
    [InlineData(0x8C7060, 0xFFDB87, true)]
    [InlineData(0x202030, 0x282233, false)]
    public void RingAndHandleUseLocalContrastAcrossPalettes(int backdrop, int stroke, bool expected)
    {
        using var board = new Bitmap(1434, 807);
        using (var g = Graphics.FromImage(board))
        using (var pen = new Pen(Color.FromArgb(stroke | (255 << 24)), 3))
        {
            g.Clear(Color.FromArgb(backdrop | (255 << 24)));
            g.DrawEllipse(pen, 372, 29, 12, 12);
            g.DrawLine(pen, 382, 39, 389, 46);
        }
        var lens = OcrScannerService.InformationControl(ImageBytes.Encode(board), false);
        Assert.Equal(expected, lens.HasValue);
        if (lens is { } match)
        {
            Assert.InRange(match.Point.X, 377, 379);
            Assert.InRange(match.Point.Y, 34, 36);
        }
    }

    [Theory]
    [InlineData("palace-round4-expanded-board.png", 1280, 720)]
    [InlineData("ursus-round9-information-hud.png", 1280, 720)]
    [InlineData("ursus-round9-information-hud.png", 1920, 1080)]
    public void UrsusLensTargetsTheCenterOfTheGrayRing(string file, int width, int height)
    {
        using var source = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        using var board = new Bitmap(source, width, height);
        var bytes = ImageBytes.Encode(board);
        var lens = OcrScannerService.InformationControl(bytes, false)!.Value;
        Assert.Equal(board.Size, lens.Size);
        Assert.InRange(lens.Point.X, 336 * width / 1280 - 2, 336 * width / 1280 + 2);
        Assert.InRange(lens.Point.Y, 31 * height / 720 - 2, 31 * height / 720 + 2);
        Assert.Null(OcrScannerService.InformationControl(bytes, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GrayRingRequiresItsHandleAndDarkButton(bool eraseHandle)
    {
        using var board = new Bitmap(Path.Combine(AppContext.BaseDirectory, "TestData", "ursus-round9-information-hud.png"));
        using (var g = Graphics.FromImage(board))
        {
            if (eraseHandle) g.FillRectangle(Brushes.Black, 341, 38, 8, 6);
            else g.FillRectangle(Brushes.Silver, 311, 19, 13, 28);
        }
        Assert.Null(OcrScannerService.InformationControl(ImageBytes.Encode(board), false));
    }

    [Theory]
    [InlineData("preparation", 2, true)]
    [InlineData("preparation", 2, false)]
    [InlineData("no-preparation-hud", 0, true)]
    [InlineData("already-open", 0, true)]
    public async Task ManualUrsusRecordingOnlyOpensFromTheFreshPreparationBoard(string scene, int expectedClicks, bool automatic)
    {
        var samples = Path.Combine(AppContext.BaseDirectory, "TestData");
        using var board = new Bitmap(Path.Combine(samples, "ursus-round9-information-hud.png"));
        using var source = new Bitmap(Path.Combine(samples, "info-ingame-1920x1080.png"));
        using var modal = new Bitmap(source, board.Size);
        var initial = ImageBytes.Encode(board);
        if (scene == "already-open")
        {
            // Even a still-visible lens behind the modal must not trigger another click.
            using var g = Graphics.FromImage(modal);
            var lensArea = new Rectangle(308, 19, 63, 29);
            g.DrawImage(board, lensArea, lensArea, GraphicsUnit.Pixel);
        }
        if (scene == "no-preparation-hud")
        {
            using var g = Graphics.FromImage(board);
            g.FillRectangle(Brushes.Black, 400, 0, 880, 144);
        }
        var page = ImageBytes.Encode(modal);
        var freshBoard = ImageBytes.Encode(board);
        Assert.Null(OcrScannerService.InformationControl(page, false));
        Assert.NotNull(OcrScannerService.InformationControl(freshBoard, false));
        var live = scene == "already-open" ? page : freshBoard;
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        using var connection = new GameConnectionService();
        var clicks = new List<Point>();
        using var scanner = new OcrScannerService(() => live, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            AutoRecognitionEnabled = automatic, EconomyReader = new(ocr),
            SendCapturedClick = (_, point, _, _) =>
            {
                clicks.Add(point);
                live = clicks.Count == 1 ? page : freshBoard;
                return ClickResult.Sent;
            }
        };
        int records = 0;
        var recorded = await scanner.RecordInformationFromSceneAsync(
            () => Task.FromResult<byte[]?>(scene == "already-open" ? page : initial),
            () => Task.FromResult<byte[]?>(live), () =>
            {
                records++;
                return Task.FromResult(ReferenceEquals(live, page));
            });
        Assert.Equal(1, records);
        Assert.Equal(scene != "no-preparation-hud", recorded);
        Assert.Equal(expectedClicks, clicks.Count);
        if (scene == "preparation")
        {
            Assert.Equal(OcrScannerService.InformationControl(initial, false)!.Value.Point, clicks[0]);
            Assert.Equal(OcrScannerService.InformationControl(page, true)!.Value.Point, clicks[1]);
            Assert.Same(freshBoard, live);
        }
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1434, 807)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    public void InformationControlsMatchBothBoardLayoutsAndTheModal(int width, int height)
    {
        foreach (var lensX in new[] { 378, 412 })
        {
            var board = DrawControl(close: false, width, height, lensX);
            var lens = OcrScannerService.InformationControl(board, false)!.Value;
            Assert.Equal(new Size(width, height), lens.Size);
            Assert.InRange(lens.Point.X, lensX * width / 1434 - 3, lensX * width / 1434 + 3);
            Assert.Null(OcrScannerService.InformationControl(board, true));
        }
        var modal = DrawControl(close: true, width, height);
        var cross = OcrScannerService.InformationControl(modal, true)!.Value.Point;
        Assert.InRange(cross.X, 1355 * width / 1434 - 3, 1355 * width / 1434 + 3);
        Assert.Null(OcrScannerService.InformationControl(modal, false));
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(1280, 720)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    public async Task RealBoardAndInformationPageKeepDistinctControlsAtEachScale(int width, int height)
    {
        var testData = Path.Combine(AppContext.BaseDirectory, "TestData");
        var desktop = Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_BOSS_FIELD");
        var android = Environment.GetEnvironmentVariable("ASPASSISTANT_EMU_BOSS_FIELD");
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var detector = new InformationScreenDetector(ocr, new GarrisonOcrStrategy());
        foreach (var (board, modal, lensRatio, crossRatio) in new[]
        {
            (android, "solo-no-title-info.png", .263, .939),
            (desktop, "info-ingame-1920x1080.png", .287, .944)
        })
        {
            if (board is not null)
            {
                var pixels = Resize(board);
                Assert.InRange(OcrScannerService.InformationControl(pixels, false)!.Value.Point.X / (double)width,
                    lensRatio - .003, lensRatio + .003);
                Assert.Null(OcrScannerService.InformationControl(pixels, true));
            }
            var page = Resize(Path.Combine(testData, modal));
            Assert.InRange(OcrScannerService.InformationControl(page, true)!.Value.Point.X / (double)width,
                crossRatio - .003, crossRatio + .003);
            Assert.Null(OcrScannerService.InformationControl(page, false));
            Assert.True(await detector.IsInformationScreenAsync(page, width, height));
        }

        byte[] Resize(string path)
        {
            using var source = new Bitmap(path);
            using var scaled = new Bitmap(source, width, height);
            return ImageBytes.Encode(scaled);
        }
    }

    internal static byte[] DrawControl(bool close, int width = 1434, int height = 807, int lensX = 412)
    {
        using var frame = new Bitmap(1434, 807);
        using var graphics = Graphics.FromImage(frame);
        graphics.Clear(Color.FromArgb(32, 36, 39));
        if (close)
        {
            using var white = new Pen(Color.White, 4);
            graphics.DrawLine(white, 1341, 31, 1369, 59);
            graphics.DrawLine(white, 1341, 59, 1369, 31);
        }
        else
        {
            using var cyan = new Pen(Color.FromArgb(45, 209, 219), 4);
            graphics.DrawEllipse(cyan, lensX - 8, 21, 16, 14);
            graphics.DrawLine(cyan, lensX + 4, 34, lensX + 7, 43);
            graphics.DrawLine(cyan, lensX - 15, 23, lensX - 14, 28);
            using var white = new Pen(Color.White, 4);
            graphics.DrawLine(white, 1314, 44, 1342, 72);
            graphics.DrawLine(white, 1314, 72, 1342, 44);
        }
        using var resized = new Bitmap(frame, width, height);
        return ImageBytes.Encode(resized);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task ReplayBlueLensRecordAndClose()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_STARTUP_BOARD") is not { } path) return;
        var board = File.ReadAllBytes(path);
        var modal = File.ReadAllBytes(Environment.GetEnvironmentVariable("ASPASSISTANT_STARTUP_MODAL")!);
        var lens = OcrScannerService.InformationControl(board, false)!.Value.Point;
        var cross = OcrScannerService.InformationControl(modal, true)!.Value.Point;
        Assert.InRange(lens.X, 369, 387);
        Assert.InRange(cross.X, 1338, 1358);
        Assert.Null(OcrScannerService.InformationControl(board, true));
        Assert.Null(OcrScannerService.InformationControl(modal, false));
        using (var source = new Bitmap(path))
        using (var resized = new Bitmap(source, 1280, 720))
            Assert.NotNull(OcrScannerService.InformationControl(ImageBytes.Encode(resized), false));
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        using var ocr = new MaaOcrEngine(data);
        var store = new JsonDataStore(data);
        var (covenants, _) = await store.LoadCovenantsAsync();
        var strategy = new GarrisonOcrStrategy();
        var boss = new BossDataService();
        await boss.LoadAsync(GarrisonRoundRoutesTests.DataDirectory);
        var live = board;
        var analyzer = new BanScreenAnalyzer(() => Task.FromResult<byte[]?>(live), ocr, strategy,
            new EnemyRecognizer(ocr, strategy, boss), await store.LoadOperatorsAsync(),
            covenants.Where(c => c.BondType == "SEASON").Select(c => c.Name).ToList(),
            covenants.Where(c => c.BondType != "SEASON").Select(c => c.Name).ToList());
        var timer = new System.Diagnostics.Stopwatch();
        long recognizedMs = 0, openedMs = 0, closedMs = 0;
        analyzer.AnalysisCompleted += result =>
        {
            Assert.Equal("矩兽", result.EnemyFaction);
            recognizedMs = timer.ElapsedMilliseconds;
        };
        var economy = new ShopEconomyReader(ocr);
        int gameMessages = 0;
        analyzer.ShowGameOverlayMessageRequested += _ => gameMessages++;

        List<Point> clicks = [];
        using var connection = new GameConnectionService();
        using var scanner = new OcrScannerService(() => live, strategy, new ShopReader(ocr, []), ocr, new(), [],
            getConnection: () => connection)
        {
            StartupInformationEnabled = true, EconomyReader = economy,
            BoardRecognizer = new BoardRecognizer((await GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!),
            RecordStartupInformationAsync = () => analyzer.RunAnalysisAsync(showGameResult: false),
            SendCapturedClick = (_, point, _, _) =>
            {
                if (point == lens) openedMs = timer.ElapsedMilliseconds;
                else closedMs = timer.ElapsedMilliseconds;
                clicks.Add(point);
                live = point == lens ? modal : board;
                return ClickResult.Sent;
            }
        };
        Task<bool> Observe(byte[] frame) => scanner.TryStartupInformationAsync(frame,
            connection, scanner.RunRevision, connection.CaptureRevision);
        Assert.False(await Observe(modal));

        Assert.Null(scanner.CurrentEconomy);
        timer.Start();
        await scanner.ScanNowAsync();
        timer.Stop();
        Assert.Equal(0, gameMessages);
        Assert.Equal([lens, cross], clicks);
        Assert.False(await Observe(board));
        var success = Assert.Single(RecognitionDiagnostics.Samples.Freeze(), e => e.Kind == "中途启动录入" && e.Result == "已返回棋盘");
        File.WriteAllText(Path.Combine(TestOutput.Directory, "startup-first-scan-ms.txt"), $"首次扫描至打开 {openedMs} ms，录入完成至关闭 {closedMs - recognizedMs} ms，完整流程 {timer.ElapsedMilliseconds} ms");
        File.WriteAllLines(Path.Combine(TestOutput.Directory, "startup-information-replay.txt"), success.Actions);
        foreach (var scenario in new[] { "disabled", "already-recorded", "cancelled", "failed" })
        {
            live = board;
            int inputs = 0;
            using var other = new OcrScannerService(() => live, strategy, new ShopReader(ocr, []), ocr, new(), [],
                getConnection: () => connection)
            {
                StartupInformationEnabled = scenario != "disabled", EconomyReader = economy,
                RecordStartupInformationAsync = () => Task.FromResult(false),
                SendCapturedClick = (_, point, _, _) => { inputs++; live = modal; return ClickResult.Sent; }
            };
            if (scenario == "already-recorded") other.MarkInformationRecorded();
            if (scenario == "cancelled") other.CancelStartupInformation();
            await other.TryStartupInformationAsync(board, connection, other.RunRevision, connection.CaptureRevision);
            Assert.Equal(scenario == "failed" ? 1 : 0, inputs);
        }
    }
}
