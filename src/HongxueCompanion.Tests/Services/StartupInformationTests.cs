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
