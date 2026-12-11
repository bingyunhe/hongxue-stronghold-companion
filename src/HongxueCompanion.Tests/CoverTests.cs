using System.Drawing;
using Moq;
using System.Reflection;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed partial class RoundEnemyTests
{
    [Theory]
    [InlineData(true,true,"助手")]
    [InlineData(true,false,"其他窗口")]
    [InlineData(false,true,"其他窗口")]
    [InlineData(false,false,"助手")]
    [InlineData(true,false,null)]
    public async Task DesktopCoverageOnEnemyOpen(bool manual,bool draw,string? owner)
    {
        var ocr=new OversizedNameOcr();
        using var connection=new GameConnectionService(new(){ Source=GameCaptureSource.Pc });
        int input=0,modals=0;
        using var scanner=new OcrScannerService(()=>null,new GarrisonOcrStrategy(),new ShopReader(ocr,[]),
            ocr,new(),[],getConnection:()=>connection)
        {
            RoundEnemyReader=new(ocr),EconomyReader=new(ocr),AutomaticRoundEnemies=!manual,
            CoverAt=(_,_,_,_)=>owner,
            SendCapturedClick=(_,_,_,_)=>{input++;return ClickResult.Covered;}
        };
        scanner.EnemyObstructed+=(_,_,_,text)=>{Assert.Contains(owner!,text);modals++;};
        var hud=new ShopEconomy(2,5,4,false,"规程等级7",true);
        var tracker=(ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud);tracker.Observe(hud);
        using var frame=new Bitmap(1920,1080);
        if(draw) DrawEnemyButton(frame,255);
        var bytes=ImageBytes.Encode(frame);
        if(manual)Assert.Null(scanner.RequestRoundEnemyRead());
        for(int i=0;i<3;i++) await scanner.ObserveRoundEnemiesAsync(bytes,hud,true,connection,scanner.RunRevision,connection.CaptureRevision,Environment.TickCount64+1);
        Assert.Equal(owner!=null?1:0,modals);
        Assert.Equal(draw?1:0,input);
        Assert.Contains(owner??"未找到黄色放大镜",scanner.CurrentRoundEnemies!.Hint);
    }
    [Fact]
    public void DesktopCoveragePassiveWaitsAndClears()
    {
        var ocr=new OversizedNameOcr();
        using var scanner=new OcrScannerService(()=>null,new GarrisonOcrStrategy(),new ShopReader(ocr,[]),ocr,new(),[]);
        var notices = new List<string>();
        void Sample(string? hit, long tick) => scanner.ObservePassiveRegion("棋盘区域", hit, "地图和阵容暂未更新", tick, notices);
        Sample("助手",0); Sample("",1000); Sample("助手",2000); Sample("助手",3999);
        Assert.Empty(notices);
        Sample("助手",4000); Sample(null,4200); Sample("助手",5000);
        Assert.Single(notices);
        Sample("",5100); Sample("其他窗口",6000); Sample("其他窗口",8000);
        Assert.Equal(2, notices.Count);
        Assert.Contains("地图和阵容", notices[0]); Assert.Contains("其他窗口", notices[1]);
    }

    [Fact]
    public async Task DesktopCoverageActivationRejectedOnce()
    {
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService(new(){Source=GameCaptureSource.Pc});
        using var scanner = new OcrScannerService(()=>throw new InvalidOperationException("unexpected capture"),
            new GarrisonOcrStrategy(),new ShopReader(ocr,[]),ocr,new(),[]);
        int attempts=0;
        var hint = await scanner.RequestDesktopRoundEnemyReadAsync(connection,new IntPtr(123),()=>IntPtr.Zero,
            _=>{attempts++;return false;});
        Assert.Equal(1,attempts); Assert.Contains("前台",hint);
    }

    [Theory]
    [InlineData(GameCaptureSource.Pc,0)]
    [InlineData(GameCaptureSource.Adb,1)]
    public async Task DesktopCoveragePopupSuppressesDesktopInputOnly(GameCaptureSource source, int expected)
    {
        var ocr = new OversizedNameOcr();
        using var connection = new GameConnectionService(new(){ Source=source });
        int clicks=0, notices=0;
        using var scanner = new OcrScannerService(()=>null,new GarrisonOcrStrategy(),new ShopReader(ocr,[]),
            ocr,new(),[],getConnection:()=>connection)
        {
            RoundEnemyReader=new(ocr),EconomyReader=new(ocr),
            CoverAt=(_,_,_,_)=>throw new InvalidOperationException("unexpected desktop probe"),
            SendCapturedClick=(_,_,_,_)=>{clicks++;return ClickResult.Sent;}
        };
        scanner.EnemyObstructed+=(_,_,_,_)=>notices++;
        var hud=new ShopEconomy(2,5,4,false,"规程等级7",true);
        var tracker=(ShopEconomyTracker)typeof(OcrScannerService).GetField("_economy",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(scanner)!;
        tracker.Observe(hud); tracker.Observe(hud);
        Assert.Null(scanner.RequestRoundEnemyRead());
        using var image = new Bitmap(1920,1080);
        DrawEnemyButton(image,255);
        scanner.SetDesktopDialogVisible(true);
        await scanner.ObserveRoundEnemiesAsync(ImageBytes.Encode(image),hud,true,connection,scanner.RunRevision,connection.CaptureRevision,Environment.TickCount64+1);
        scanner.SetDesktopDialogVisible(false);
        Assert.Equal(expected,clicks);
        Assert.Equal(0,notices);
    }

    [Theory]
    [InlineData(GameCaptureSource.Pc, true, 1)]
    [InlineData(GameCaptureSource.Pc, false, 0)]
    [InlineData(GameCaptureSource.Adb, true, 0)]
    public async Task DesktopCoverageMissingBlueLens(GameCaptureSource source, bool bothCovered, int expected)
    {
        using var image = new Bitmap(1434,807);
        var frame = ImageBytes.Encode(image);
        var ocr = new Moq.Mock<IOcrEngine>();
        ocr.Setup(e=>e.RecognizeRegionAsync(frame,It.IsAny<int>(),It.IsAny<int>(),It.IsAny<int>(),It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<OcrTextResult>());
        ocr.Setup(e=>e.RecognizeRegionAsync(frame,0,0,860,72)).ReturnsAsync(
            [new("回合2",default), new("休息一下",default)]);
        using var connection = new GameConnectionService(new(){Source=source});
        using var scanner = new OcrScannerService(()=>frame,new GarrisonOcrStrategy(),new ShopReader(ocr.Object,[]),
            ocr.Object,new(),[],getConnection:()=>connection)
        {
            EconomyReader=new(ocr.Object),
            CoverAt=(_,point,_,_)=>source==GameCaptureSource.Adb ? throw new InvalidOperationException() :
                point.X==412 || bothCovered ? "助手" : null
        };
        int notices=0,records=0;
        Task<byte[]?> Capture()=>Task.FromResult<byte[]?>(frame);
        await scanner.RecordInformationFromSceneAsync(Capture,Capture,()=>{records++;return Task.FromResult(true);},
            message=>{Assert.Contains("放大镜按钮区域",message);notices++;});
        Assert.Equal(expected,notices); Assert.Equal(1-expected,records);
    }
}
