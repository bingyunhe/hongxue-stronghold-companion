using System.Drawing;
using System.Drawing.Imaging;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using Moq;

namespace HongxueCompanion.Tests.Services;

public sealed class RunEndScreenTests
{
    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task ResultButtonChecksOnlyConfirmedMapThenEndsItsLifetime()
    {
        var maps = (await HongxueCompanion.Core.Data.GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory))!;
        var probe = new OcrScannerServiceTests.BoardSearchProbe(maps);
        var board = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Board", "desert_camo_expanded.bmp"));
        var result = Frame(true);
        var current = board;
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(board, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        ocr.Setup(e => e.RecognizeRegionAsync(result, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] _, int x, int y, int w, int h) => x == 985
                ? [new("返回主页", (1050, 637, 103, 25))] : [new("模拟完成", (180, 230, 220, 43))]);
        using var scanner = new OcrScannerService(() => current, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, new(), []) { BoardRecognizer = probe.Reader() };
        await scanner.ScanNowAsync();
        await scanner.ScanNowAsync();
        Assert.Equal("desert_camo", scanner.ConfirmedMap?.Id);
        int searches = probe.Searches;
        current = result;
        await scanner.ScanNowAsync();
        Assert.True(scanner.RunEnded);
        Assert.Null(scanner.ConfirmedMap);
        Assert.Null(scanner.CurrentBoard);
        Assert.Equal(searches, probe.Searches);
    }

    [Fact]
    public async Task ResultsPauseScansUntilAnOpeningPage()
    {
        byte[] gameplay = Frame(false), result = Frame(true), opening = Frame(true);
        byte[] current = gameplay;
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] bytes, int x, int y, int w, int h) =>
                ReferenceEquals(bytes, result)
                    ? x == 985 ? [new("返回主页", (1050, 637, 103, 25))] : [new("模拟完成", (180, 230, 220, 43))]
                    : ReferenceEquals(bytes, opening) ? x == 985 ? [new("准备就绪", (1050, 637, 103, 25))]
                        : [new("确认本局信息", (400, 150, 90, 15)), new("附加盟约", (200, 340, 150, 20))] : []);
        var state = new HongxueCompanion.Core.GameState.GameState();
        using var scanner = new OcrScannerService(() => current, new GarrisonOcrStrategy(),
            new ShopReader(ocr.Object, []), ocr.Object, state, [], intervalMs: 500);
        var processedShop = new List<int>();
        var boardCleared = false;
        scanner.GameStateUpdated += snapshot => processedShop.Add(snapshot.ShopItems.Count);
        scanner.BoardChanged += match => boardCleared |= match is null;
        await scanner.ScanNowAsync();
        Assert.False(scanner.RunEnded);
        ocr.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 985, 619, 281, 79), Times.Never);
        var game = scanner.OwnershipContext.Game;
        state.ShopItems = [new ShopItem { Name = "泡泡" }];
        processedShop.Clear();
        boardCleared = false;

        current = result;
        await scanner.ScanNowAsync();
        Assert.True(scanner.RunEnded);
        Assert.True(boardCleared);
        Assert.Equal([0], processedShop);
        Assert.Equal(game, scanner.OwnershipContext.Game);
        Assert.Contains("本局已结束", scanner.RequestRoundEnemyRead());
        Assert.Contains("本局已结束", await scanner.ReadLiveFieldAsync());
        int calls = ocr.Invocations.Count;
        await scanner.ScanNowAsync();
        Assert.Equal(calls + 1, ocr.Invocations.Count);
        ocr.Verify(e => e.RecognizeRegionAsync(result, 985, 619, 281, 79), Times.Exactly(2));

        current = gameplay;
        await scanner.ScanNowAsync();
        Assert.True(scanner.RunEnded);
        current = opening;
        await scanner.ScanNowAsync();
        Assert.False(scanner.RunEnded);
    }

    [Fact]
    public async Task TealButtonWithoutResultsTextDoesNotEndTheRun()
    {
        var frame = Frame(true);
        var mock = new Mock<IOcrEngine>();
        mock.Setup(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((byte[] _, int x, int y, int w, int h) => x == 985
                ? [new("返回主页", (1050, 637, 103, 25))] : [new("规程等级", (160, 100, 100, 25))]);
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(mock.Object, []), mock.Object, new(), []);

        await scanner.ScanNowAsync();

        Assert.False(scanner.RunEnded);
        mock.Verify(e => e.RecognizeRegionAsync(It.IsAny<byte[]>(), 985, 619, 281, 79), Times.Once);
    }

    private static byte[] Frame(bool teal)
    {
        using var bitmap = new Bitmap(1280, 720, PixelFormat.Format24bppRgb);
        if (teal)
        {
            using var graphics = Graphics.FromImage(bitmap);
            using var brush = new SolidBrush(Color.FromArgb(11, 196, 169));
            graphics.FillRectangle(brush, 982, 625, 270, 60);
        }
        return ImageBytes.Encode(bitmap);
    }
}
