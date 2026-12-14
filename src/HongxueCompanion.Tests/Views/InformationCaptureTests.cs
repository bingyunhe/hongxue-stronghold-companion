using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Tests.Services;
using Moq;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, uint size);

    [Fact]
    public Task InformationCaptureHidesOnlyBoardMarkersUntilBothOperationsEnd() => ui.RunAsync(() =>
    {
        var maps = GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory).GetAwaiter().GetResult()!;
        var file = Path.Combine(AppContext.BaseDirectory, "TestData", "shop-terminal-ui100-2000x1125.png");
        var board = File.ReadAllBytes(file);
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(o => o.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        using var scanner = new OcrScannerService(() => board, new GarrisonOcrStrategy(), new ShopReader(ocr.Object, []),
            ocr.Object, new(), []) { BoardRecognizer = new BoardRecognizer(maps) };
        scanner.SetManualMap(maps.Find("desert_crates"));
        scanner.ScanNowAsync().GetAwaiter().GetResult();
        var match = Assert.IsType<BoardMatch>(scanner.CurrentBoard);
        var overlay = new OverlayWindow { Width = 800, Height = 450, Left = -20000, Top = -20000, Topmost = false };
        overlay.ShowForGame();
        overlay.UpdateLayout();
        bool cells = true, routes = true;
        void Draw() => HongxueCompanion.App.App.DrawGameOverlay(overlay, scanner, maps, true, cells, routes);
        scanner.BoardMarkerVisibilityChanged += Draw;
        Draw();
        var canvas = (Canvas)overlay.FindName("OverlayCanvas");
        var layer = (Canvas)canvas.Children[0];
        var plan = new PlacementPlan { Map = match.Map, ActiveCovenants = [], Checks = [], Bench = [],
            Placed = [new("波登可", new(1, 2), Facing.Right, PlacementRole.Support, false, [], "波登可")] };
        overlay.UpdatePlacements(plan);
        overlay.UpdateShopItems([new ShopItem { Id = "card", Name = "波登可", IsTracked = true, OcrRegion = (.7, .84, .07, .03) }]);
        var shop = (FrameworkElement)canvas.Children[1];
        shop.BeginAnimation(UIElement.OpacityProperty, null);
        shop.Opacity = 1;
        Assert.NotEmpty(layer.Children.OfType<TextBlock>());
        Assert.NotEmpty(layer.Children.OfType<System.Windows.Shapes.Polyline>());
        Assert.Single(layer.Children.OfType<Border>());
        Save("before");
        using var information = scanner.HideBoardMarkers();
        Assert.Empty(layer.Children);
        Assert.True(overlay.IsVisible);
        Assert.Same(shop, canvas.Children[1]);
        Save("hidden");
        using var enemies = scanner.HideBoardMarkers();
        overlay.ShowBanInputBlockOverlay();
        overlay.ShowBanTimedMessageOverlay("本局信息已录入");
        var retained = canvas.Children.Cast<UIElement>().Skip(1).ToArray();
        Assert.Equal(3, retained.Length);
        information.Dispose();
        cells = false;
        Draw();
        overlay.UpdatePlacements(plan);
        overlay.Width = 780;
        overlay.UpdateLayout();
        Assert.Empty(layer.Children);
        Assert.Equal(retained, canvas.Children.Cast<UIElement>().Skip(1));
        Save("notice");
        overlay.HideBanTimedMessageOverlay();
        overlay.HideBanInputBlockOverlay();
        overlay.Width = 800;
        overlay.UpdateLayout();
        enemies.Dispose();
        Assert.True(scanner.ShowPlacementOverlay);
        Assert.Empty(layer.Children.OfType<TextBlock>());
        Assert.NotEmpty(layer.Children.OfType<System.Windows.Shapes.Polyline>());
        Assert.Single(layer.Children.OfType<Border>());
        Save("restored");
        overlay.Close();

        void Save(string name)
        {
            overlay.UpdateLayout();
            var size = new Rect(canvas.RenderSize);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(new BitmapImage(new Uri(file)), size);
                dc.DrawRectangle(new VisualBrush(canvas) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = size }, null, size);
            }
            var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.Combine(TestOutput.Directory, $"board-markers-{name}.png"));
            png.Save(output);
        }
    }, nameof(InformationCaptureHidesOnlyBoardMarkersUntilBothOperationsEnd));

    [Fact]
    public Task PlacementGridSurvivesPanelFocusAndRecoversAfterCoverAndMinimize() => ui.RunAsync(() =>
    {
        var maps = GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory).GetAwaiter().GetResult()!;
        static Window Fixture(int left, int width) => new()
        {
            ShowActivated = false, ShowInTaskbar = false, Topmost = true, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Left = left, Top = 60, Width = width, Height = 180
        };
        var game = Fixture(60, 320);
        var panel = Fixture(390, 90);
        var blocker = Fixture(160, 80);
        var overlay = new OverlayWindow();
        try
        {
            game.Show();
            panel.Show();
            var target = new WindowInteropHelper(game).Handle;
            var assistant = new WindowInteropHelper(panel).Handle;
            var bounds = User32.GetClientRectScreen(target)!.Value;
            overlay.UpdatePosition(bounds);
            overlay.ShowForGame();
            overlay.UpdateBoard(maps.Find("palace")!, maps.Cameras[BoardCamera.Expanded], true, false);
            overlay.UpdateLayout();
            overlay.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var layer = (Canvas)((Canvas)overlay.FindName("OverlayCanvas")).Children[0];
            Assert.NotEmpty(layer.Children);
            var handle = new WindowInteropHelper(overlay).Handle;
            bool Visible(IntPtr foreground, bool adb = false) =>
                HongxueCompanion.App.App.CanShowGameOverlay(target, bounds, foreground, assistant, handle, adb);
            Assert.False(ScreenCaptureService.IsUncoveredGameClient(target, bounds));
            Assert.True(Visible(target));
            Assert.True(Visible(assistant));
            Assert.True(Visible(target));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) Assert.True(Visible(i % 2 == 0 ? assistant : target));
            timer.Stop();
            File.WriteAllText(Path.Combine(TestOutput.Directory, "overlay-visible.txt"),
                $"100 alternating foreground checks: {timer.Elapsed.TotalMilliseconds:F2} ms");
            blocker.Show();
            Assert.False(Visible(new WindowInteropHelper(blocker).Handle));
            Assert.False(Visible(assistant));
            Assert.False(Visible(target));
            Assert.True(Visible(assistant, adb: true));
            overlay.Hide();
            blocker.Hide();
            Assert.True(Visible(assistant));
            overlay.ShowForGame();
            Assert.True(Visible(assistant));
            game.WindowState = WindowState.Minimized;
            Assert.False(Visible(assistant));
            overlay.Hide();
            game.WindowState = WindowState.Normal;
            Assert.True(Visible(assistant));
            overlay.ShowForGame();
            Assert.NotEmpty(layer.Children);
            Assert.True(Visible(assistant));
        }
        finally
        {
            overlay.Close();
            blocker.Close();
            panel.Close();
            game.Close();
        }
    }, nameof(PlacementGridSurvivesPanelFocusAndRecoversAfterCoverAndMinimize));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OverlayWindowRestoresInputAfterInformationScroll(bool sent) => ui.RunAsync(() =>
    {
        var overlay = new OverlayWindow { Left = -10000, Top = -10000, Width = 120, Height = 80, ShowActivated = false };
        overlay.ShowForGame();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
        bool ClickThrough() => (User32.GetWindowLong(hwnd, User32.GWL_EXSTYLE) & User32.WS_EX_TRANSPARENT) != 0;
        overlay.ShowBanInputBlockOverlay();
        Assert.False(ClickThrough());

        Assert.Equal(sent, HongxueCompanion.App.App.WithInformationScrollBypass(overlay, () =>
        {
            Assert.True(ClickThrough());
            Assert.Throws<System.IO.IOException>(() => HongxueCompanion.App.App.WithInformationScrollBypass(overlay,
                () => throw new System.IO.IOException("wheel failed")));
            Assert.True(ClickThrough());
            return sent;
        }));
        Assert.False(ClickThrough());

        Assert.Throws<System.IO.IOException>(() => HongxueCompanion.App.App.WithInformationScrollBypass(overlay,
            () => throw new System.IO.IOException("wheel failed")));
        Assert.False(ClickThrough());
        HongxueCompanion.App.App.WithInformationScrollBypass(overlay, () =>
        {
            overlay.HideBanInputBlockOverlay();
            return true;
        });
        Assert.True(ClickThrough());
    }, nameof(OverlayWindowRestoresInputAfterInformationScroll));

    [Fact]
    public Task EmptyOverlayBecomesAnOccluderWhileDrawing() => ui.RunAsync(() =>
    {
        var overlay = new OverlayWindow { Left = -10000, Top = -10000, Width = 120, Height = 80 };
        overlay.ShowForGame();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
        bool IsCloaked()
        {
            overlay.UpdateLayout();
            overlay.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)));
            return (cloaked & 1) != 0; // DWM_CLOAKED_APP
        }
        Assert.True(IsCloaked());
        overlay.ShowBanTimedMessageOverlay("capture fixture");
        Assert.False(IsCloaked());
        overlay.HideBanTimedMessageOverlay();
        Assert.True(IsCloaked());
    }, nameof(EmptyOverlayBecomesAnOccluderWhileDrawing));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OverlappingInformationCapturesRestoreOnlyAfterLastExit(bool hideAtEnd) => ui.RunAsync(() =>
    {
        var panel = new Window { ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000, Width = 8, Height = 8 };
        var overlay = new OverlayWindow { ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000, Width = 8, Height = 8 };
        panel.Show();
        overlay.ShowForGame();
        var visibility = new InformationCaptureVisibility();
        int refreshes = 0;
        bool hidden = false;
        Task Start(Task<bool> work) => visibility.RunAsync(panel, overlay, () => hidden, () =>
        {
            refreshes++;
            if (!hidden) overlay.ShowForGame();
        }, () => work);
        void Await(Task work)
        {
            var frame = new DispatcherFrame();
            work.GetAwaiter().OnCompleted(() => panel.Dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            work.GetAwaiter().GetResult();
        }
        var outer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Start(outer.Task);
        var b = Start(inner.Task);
        panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        outer.SetException(new System.IO.IOException("capture failed"));
        Assert.Throws<System.IO.IOException>(() => Await(a));
        visibility.ShowPanel(panel);
        overlay.ShowForGame();
        Assert.False(panel.IsVisible);
        Assert.False(overlay.IsVisible);
        Assert.Equal(0, refreshes);
        hidden = hideAtEnd;
        inner.SetCanceled();
        Assert.ThrowsAny<OperationCanceledException>(() => Await(b));
        Assert.Equal(!hidden, panel.IsVisible);
        Assert.Equal(!hidden, overlay.IsVisible);
        Assert.Equal(1, refreshes);
    }, nameof(OverlappingInformationCapturesRestoreOnlyAfterLastExit));

    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(false, true, true, 0)]
    [InlineData(true, false, true, 1)]
    [InlineData(true, true, true, 0)]
    public void InformationCaptureFocusRequiresManualIntent(bool manual, bool focused, bool allowed, int expectedActivations)
    {
        int activations = 0;
        IntPtr game = 11;
        bool result = HongxueCompanion.App.App.CanCaptureInformation(game, manual, () => focused ? game : 22,
            target => { Assert.Equal(game, target); activations++; return true; });
        Assert.Equal(allowed, result);
        Assert.Equal(expectedActivations, activations);
    }
}
