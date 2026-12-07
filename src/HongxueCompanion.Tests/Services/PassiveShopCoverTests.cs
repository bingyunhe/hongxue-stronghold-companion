using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Interop;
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
        var foreground = User32.GetForegroundWindow();
        var bounds = User32.GetClientRectScreen(foreground)!.Value;
        var size = new Size(bounds.Width,bounds.Height);
        using var connection = new GameConnectionService(new(){Source=GameCaptureSource.Pc},
            IntPtr.Zero,_=>[],findPcWindow:()=>foreground);
        var ocr = new OversizedNameOcr();
        using var scanner = new OcrScannerService(()=>null,new GarrisonOcrStrategy(),new ShopReader(ocr,[]),
            ocr,new(),[],getConnection:()=>connection);
        var notices = new List<string>();
        scanner.PassiveCaptureStatus += notices.Add;
        var windows = new List<IntPtr>();
        void ProbePoint(double x, double y, bool cover)
        {
            var point = new Point((int)(size.Width*x),(int)(size.Height*y));
            if (cover)
            {
                int left=bounds.Left+point.X-4, top=bounds.Top+point.Y-4;
                var window=CreateWindowExW(0x08000080,"BUTTON","",0x80000000,left,top,8,8,
                    IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero,window);
                windows.Add(window);
                Assert.True(SetWindowPos(window,new IntPtr(-1),left,top,8,8,0x50));
            }
            Assert.Equal(cover ? "助手" : "",OcrScannerService.DesktopWindowAt(connection,point,size,connection.CaptureRevision));
        }
        var observe=typeof(OcrScannerService).GetMethod("ObservePassiveCover",BindingFlags.NonPublic|BindingFlags.Instance)!;
        void Tick(long tick) => observe.Invoke(scanner,[connection,connection.CaptureRevision,size,tick,mapMissing,fieldMissing]);
        try
        {
            ProbePoint(.35,.88,shelf);
            ProbePoint(.60,.88,shelf);
            ProbePoint(.93,.76,wallet);
            ProbePoint(.43,.45,board);
            ProbePoint(.57,.45,false);
            Tick(0); Tick(1999); Assert.Empty(notices);
            Tick(2000); Tick(5500);
            if (expected==null) Assert.Empty(notices);
            else Assert.Equal($"棋盘区域被助手遮挡，{expected}。",Assert.Single(notices));
        }
        finally {foreach(var window in windows) DestroyWindow(window);}
    }

    [DllImport("user32",CharSet=CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int ex,string cls,string name,uint style,int x,int y,int w,int h,
        IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32")]
    private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32")]
    private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
}
