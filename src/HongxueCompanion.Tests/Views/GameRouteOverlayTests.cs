using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Tests.Services;
using Moq;
using Path = System.IO.Path;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class GameRouteOverlayTests(WpfTestHost ui)
{
    private static readonly string Data = GarrisonRoundRoutesTests.DataDirectory;

    private static DeployView Deploy(GarrisonBoardData maps, string map)
    {
        var deploy = new DeployView();
        deploy.Initialize(new Dictionary<string, Operator>(), [], maps, new TrackingViewModel(),
            new SettingsManager(TestOutput.Directory), new DeployPoolState { ManualMap = map }, false,
            GarrisonRoundRouteStore.LoadAsync(Data).GetAwaiter().GetResult());
        return deploy;
    }

    private static OverlayWindow Show()
    {
        var window = new OverlayWindow { Width = 800, Height = 450, Left = -20000, Top = -20000, Topmost = false };
        window.ShowForGame();
        window.UpdateLayout();
        return window;
    }

    private static Canvas Board(OverlayWindow window) => (Canvas)((Canvas)window.FindName("OverlayCanvas")).Children[0];
    private static Canvas Routes(OverlayWindow window) => Assert.Single(Board(window).Children.OfType<Canvas>());

    private static void ReferenceLines(OverlayWindow window, GarrisonMap map)
    {
        var layer = Board(window);
        Assert.Empty(layer.Children.OfType<Canvas>());
        Assert.Empty(layer.Children.OfType<Polygon>());
        Assert.Equal(map.Routes.Count(r => r.Count >= 2), layer.Children.OfType<Polyline>().Count());
        Assert.All(layer.Children.OfType<Polyline>(), line =>
        {
            Assert.Equal(.75, line.Opacity);
            Assert.Equal(new double[] { 3, 2 }, line.StrokeDashArray);
            Assert.False(line.IsHitTestVisible);
        });
    }

    [Fact]
    public Task RecognitionRefreshesGameEvenWhenDeployIsHidden() => ui.RunAsync(() =>
    {
        var maps = GarrisonBoardStore.LoadAsync(Data).GetAwaiter().GetResult()!;
        var map = maps.Find("desert_crates")!;
        var image = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-terminal-ui100-2000x1125.png"));
        var ocr = new Mock<IOcrEngine>();
        ocr.Setup(o => o.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([]);
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(ocr.Object, []),
            ocr.Object, new(), []) { BoardRecognizer = new BoardRecognizer(maps) };
        scanner.SetManualMap(map);
        scanner.ScanNowAsync().GetAwaiter().GetResult();
        Assert.Equal(map.Id, scanner.CurrentBoard?.Map.Id);
        var deploy = Deploy(maps, map.Id);
        var overlay = Show();
        bool enabled = true;
        void Draw()
        {
            HongxueCompanion.App.App.DrawGameOverlay(overlay, scanner, maps, false, false, enabled, deploy.CurrentBoardRoutes);
            overlay.UpdateLayout();
        }
        deploy.BoardRoutesChanged += Draw;
        scanner.BoardMarkerVisibilityChanged += Draw;
        var hud = new ShopEconomy(1, 0, 0, false, "规程等级7", true);
        var enemies = new RoundEnemyInfo(1, ["源石虫", "普通囚犯"]);
        Draw();
        ReferenceLines(overlay, map);
        deploy.SetRoundRouteContext(hud, enemies);
        var line = Assert.Single(Routes(overlay).Children.OfType<Polyline>());
        Assert.Same(deploy.FindResource("DangerBrush"), line.Stroke);
        Assert.True(line.StrokeDashArray == null || line.StrokeDashArray.Count == 0);
        var model = Assert.IsType<BoardRoutes>(deploy.CurrentBoardRoutes);
        Assert.True(model.Clock.Running);
        deploy.SetRoundRouteContext(hud with { Money = 2 }, enemies);
        Assert.Same(model, deploy.CurrentBoardRoutes);
        Assert.Null(scanner.CurrentEconomy);
        var plan = new PlacementPlan
        {
            Map = map, Placed = [new("风絮", new(1, 2), Facing.Right, PlacementRole.Damage, false, [], "风絮")],
            Bench = [], Checks = [], ActiveCovenants = []
        };
        overlay.UpdatePlacements(plan);
        void AssertPlan()
        {
            Assert.Equal(new[] { 4, 3 }, Board(overlay).Children.OfType<Polygon>().Select(p => p.Points.Count));
            Assert.Equal("风絮", Assert.IsType<TextBlock>(Assert.Single(Board(overlay).Children.OfType<Border>()).Child).Text);
        }
        AssertPlan();
        scanner.EconomyChanged += _ => Draw();
        void Phase(byte phase) => scanner.ApplyPassiveSnapshot(new()
        {
            RunRevision = scanner.RunRevision, ViewOwnership = ViewOwnership.Own,
            Round = FieldGroup<RoundState>.Complete(new(1, phase), 1)
        });
        foreach (byte phase in new byte[] { 3, 102 })
        {
            Phase(4);
            Assert.False(model.Clock.Running);
            Assert.Empty(Board(overlay).Children);
            overlay.UpdatePlacements(plan);
            Draw();
            Assert.Empty(Board(overlay).Children);
            Phase(phase);
            Assert.True(model.Clock.Running);
            AssertPlan();
            Assert.Single(Routes(overlay).Children.OfType<Polyline>());
        }
        Phase(4);
        scanner.ApplyPassiveSnapshot(null);
        Assert.True(model.Clock.Running);
        AssertPlan();
        overlay.UpdatePlacements(null);
        using (scanner.HideBoardMarkers())
        {
            Assert.Empty(Board(overlay).Children);
            Assert.False(model.Clock.Running);
        }
        Assert.True(model.Clock.Running);
        enabled = false;
        Draw();
        Assert.Empty(Board(overlay).Children);
        Assert.False(model.Clock.Running);
        enabled = true;
        Draw();
        Assert.True(model.Clock.Running);
        scanner.AutoRecognitionEnabled = false;
        Draw();
        Assert.Empty(Board(overlay).Children);
        Assert.False(model.Clock.Running);
        scanner.AutoRecognitionEnabled = true;
        scanner.ScanNowAsync().GetAwaiter().GetResult();
        Draw();
        Assert.True(model.Clock.Running);
        deploy.SetRoundRouteContext(hud, null);
        Assert.False(model.Clock.Running);
        ReferenceLines(overlay, map);
        deploy.SetRoundRouteContext(hud, new RoundEnemyInfo(1, ["源石虫"]));
        var candidates = Routes(overlay).Children.OfType<Polyline>().ToList();
        Assert.Contains(candidates, p => p.Stroke == deploy.FindResource("AccentBrush"));
        Assert.All(candidates, p => Assert.Equal(new double[] { 3, 2 }, p.StrokeDashArray));
        deploy.SetRoundRouteContext(hud, new RoundEnemyInfo(1, ["未匹配"]));
        ReferenceLines(overlay, map);
        deploy.SetRoundRouteContext(hud, enemies);
        deploy.SetRoundRouteContext(hud with { Round = 2 }, enemies);
        ReferenceLines(overlay, map);
        deploy.SetRoundRouteContext(hud with { Round = 14 },
            new RoundEnemyInfo(14, []) { Leaders = ["假想敌：胄"], IsPartial = true });
        Assert.Contains(((Canvas)deploy.FindName("BoardCanvas")).Children.OfType<Polyline>(), p => p.Tag is GarrisonRoundRoute);
        Assert.Null(deploy.CurrentBoardRoutes);
        ReferenceLines(overlay, map);
        overlay.Close();
    }, nameof(RecognitionRefreshesGameEvenWhenDeployIsHidden));

    [Fact]
    public Task BountyPlaybackSharesPhaseAndStopsWhenHidden() => ui.RunAsync(() =>
    {
        var maps = GarrisonBoardStore.LoadAsync(Data).GetAwaiter().GetResult()!;
        var map = maps.Find("desert_cactus")!;
        var deploy = Deploy(maps, map.Id);
        var host = new Window { Content = deploy, Width = 340, Height = 590, Top = -20000, Left = -20000,
            ShowActivated = false, ShowInTaskbar = false };
        host.Show();
        var overlay = Show();
        var hud = new ShopEconomy(4, 0, 0, false, "规程等级13", true);
        deploy.SetRoundRouteContext(hud, new RoundEnemyInfo(4, ["萨卡兹刀兵", "萨卡兹大剑手", "萨卡兹大剑组长"])
            { Bounties = ["遮天面包机"], BountyLanes = new Dictionary<string,string> { ["遮天面包机"] = "lower" } });
        var model = Assert.IsType<BoardRoutes>(deploy.CurrentBoardRoutes);
        var camera = maps.Cameras[BoardCamera.Expanded];
        overlay.UpdateBoard(map, camera, false, true, model);
        overlay.UpdateLayout();
        var routes = Routes(overlay);
        Assert.All(routes.Children.Cast<UIElement>(), element => Assert.False(element.IsHitTestVisible));
        var lines = routes.Children.OfType<Polyline>().ToArray();
        Assert.Contains(lines, p => p.Tag is BoardRoute { Bounty: true } && p.Stroke == deploy.FindResource("AccentBrush")
            && p.StrokeDashArray.SequenceEqual(new double[] { 3, 2 }));
        var arrow = Assert.Single(routes.Children.OfType<Polygon>(), p => p.Fill != null);
        var gate = Assert.Single(routes.Children.OfType<Polygon>(), p => p.Fill == null);
        var transform = Assert.IsType<MatrixTransform>(arrow.RenderTransform);
        Assert.True(transform.HasAnimatedProperties);
        var details = (StackPanel)deploy.FindName("RouteDetails");
        for (int step = 0; step < 2; step++)
        {
            if (step > 0)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (model.Clock.Step == 0 && watch.Elapsed < TimeSpan.FromSeconds(3)) Pump(40);
            }
            Pump(180);
            Assert.Equal(step, model.Clock.Step);
            var active = Assert.Single(details.Children.OfType<Border>(), b => b.Background != null);
            var path = Assert.IsType<GarrisonRoundRoute>(active.Tag).Path;
            foreach (var p in lines)
                Assert.Equal(((BoardRoute)p.Tag).Path == path ? 1 : .22, p.Opacity);
            var first = lines.First(p => p.Opacity == 1);
            Assert.Same(first.Stroke, arrow.Fill);
            Assert.Same(first.Stroke, gate.Stroke);
            Assert.Equal(4, gate.Points.Count);
            var matrix = transform.Matrix;
            Assert.True((new Point(matrix.OffsetX, matrix.OffsetY) - first.Points[0]).Length > 1);
            Assert.NotEqual(Matrix.Identity, matrix);
            SaveRoutes(overlay, $"game-route-phase-{step}.png");
        }
        host.Hide();
        Assert.True(model.Clock.Running);
        overlay.HideForGame("游戏最小化");
        Assert.False(model.Clock.Running);
        Assert.False(transform.HasAnimatedProperties);
        overlay.ShowForGame();
        overlay.UpdateLayout();
        Assert.True(model.Clock.Running);
        var other = maps.Find("palace")!;
        overlay.UpdateBoard(other, camera, false, true, model);
        ReferenceLines(overlay, other);
        Assert.False(model.Clock.Running);
        overlay.UpdateBoard(map, camera, false, true, model);
        overlay.Close();
        Assert.False(model.Clock.Running);
        Assert.False(transform.HasAnimatedProperties);
        host.Close();
    }, nameof(BountyPlaybackSharesPhaseAndStopsWhenHidden));

    [Fact]
    public Task SegmentsAvoidRecognitionSamplesAndPauseWhileCloaked() => ui.RunAsync(() =>
    {
        var map = GarrisonBoardStore.LoadAsync(Data).GetAwaiter().GetResult()!.Find("desert_crates")!;
        var projection = new BoardProjection([((0, 0), (0, 0)), ((8, 0), (1, 0)), ((8, 5), (1, 1)), ((0, 5), (0, 1))]);
        var flight = new GarrisonRoundPath("upper", true, false, [[new(1, 2), new(2, 1)], [new(3, 3), new(4, 3)]]);
        var stop = new GarrisonRoundPath("lower", false, false, [[new(6, 4), new(6, 4)]]);
        var model = new BoardRoutes(map.Id, [new(flight, false, false), new(stop, false, false)], new());
        var overlay = Show();
        overlay.UpdateBoard(map, projection, false, true, model);
        overlay.UpdateLayout();
        var routes = Routes(overlay);
        Assert.Equal(2, routes.Children.OfType<Polyline>().Count());
        Assert.Same(overlay.FindResource("DangerBrush"), Assert.Single(routes.Children.OfType<Ellipse>()).Stroke);
        Assert.All(routes.Children.OfType<Polyline>(), p => Assert.Same(overlay.FindResource("AccentBrush"), p.Stroke));
        var canvas = (Canvas)overlay.FindName("OverlayCanvas");
        var image = SaveRoutes(overlay, "game-route-segments.png");
        var pixels = new byte[800 * 450 * 4];
        image.CopyPixels(pixels, 800 * 4, 0);
        bool Ink(int x, int y) => pixels[(y * 800 + x) * 4 + 3] != 0;
        Assert.True(Ink(200, 180));
        Assert.True(Ink(400, 315));
        Assert.False(Ink(300, 225)); // No connector across the teleport.
        for (int y = 201; y <= 215; y++)
        for (int x = 164; x <= 180; x++)
            Assert.False(Ink(x, y)); // The diagonal goes through the (1.72, 2.32) sample.

        var layer = Board(overlay);
        Assert.True(model.Clock.Running);
        canvas.Children.Remove(layer);
        overlay.UpdateLayout();
        Assert.Equal("画布为空", overlay.CaptureSnapshot().Reason);
        Assert.False(model.Clock.Running);
        canvas.Children.Add(layer);
        overlay.UpdateLayout();
        Assert.True(model.Clock.Running);
        overlay.Close();
        Assert.False(model.Clock.Running);
    }, nameof(SegmentsAvoidRecognitionSamplesAndPauseWhileCloaked));

    private static RenderTargetBitmap SaveRoutes(OverlayWindow overlay, string name)
    {
        var image = new RenderTargetBitmap(800, 450, 96, 96, PixelFormats.Pbgra32);
        image.Render((Canvas)overlay.FindName("OverlayCanvas"));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(TestOutput.Directory, name));
        png.Save(output);
        return image;
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
