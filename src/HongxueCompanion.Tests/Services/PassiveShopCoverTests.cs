using System.Drawing;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed partial class RoundEnemyTests
{
    [Theory]
    [InlineData(true,false,false,true,false,null)]
    [InlineData(false,true,false,true,false,null)]
    [InlineData(true,true,false,true,false,null)]
    [InlineData(false,false,true,true,false,"地图暂未更新")]
    [InlineData(true,true,true,true,false,"地图暂未更新")]
    [InlineData(true,true,true,false,true,"阵容暂未更新")]
    [InlineData(true,true,true,true,true,"地图和阵容暂未更新")]
    public void PassiveShopCoverNeverAlerts(bool shelf, bool wallet, bool board,
        bool mapMissing, bool fieldMissing, string? expected)
    {
        var size = new Size(1280, 720);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Pc });
        var ocr = new OversizedNameOcr();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection);
        var notices = new List<string>();
        scanner.PassiveCaptureStatus += notices.Add;
        var covered = new HashSet<Point>();
        if (shelf)
        {
            covered.Add(new((int)(size.Width * .35), (int)(size.Height * .88)));
            covered.Add(new((int)(size.Width * .60), (int)(size.Height * .88)));
        }
        if (wallet) covered.Add(new((int)(size.Width * .93), (int)(size.Height * .76)));
        if (board) covered.Add(new((int)(size.Width * .43), (int)(size.Height * .45)));
        void Tick(long tick) => scanner.ObservePassiveCover((_, p, _, _) => covered.Contains(p) ? "助手" : "",
            connection, connection.CaptureRevision, size, tick, mapMissing, fieldMissing);

        Tick(0);
        Tick(1999);
        Assert.Empty(notices);
        Tick(2000);
        Tick(5500);
        if (expected == null) Assert.Empty(notices);
        else Assert.Equal($"棋盘区域被助手遮挡，{expected}。", Assert.Single(notices));
    }
}
