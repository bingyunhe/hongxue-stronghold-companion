using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Polyline = System.Windows.Shapes.Polyline;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Tests.Services;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class RoundRoutesViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    public Task EnemyDetailsUseSharedHoverAndFitNarrowRows(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var deploy = new DeployView();
        var mode = night ? "规程等级8" : "极速模拟";
        deploy.SetRoundRouteContext(new(1, 30, 5, false, mode, true), null);
        var normal = deploy.RouteEnemyChip("猎狗pro", new(10, 13));
        var leader = deploy.RouteEnemyChip("阿利斯泰尔，帝国余晖", new(1, 1));
        var bounty = deploy.RouteEnemyChip("遮天面包机", new(2, 2), bounty: true);
        var row = new WrapPanel { Children = { normal, leader, bounty } };
        var window = new Window { Width = 220, Height = 450, Content = row, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        window.SetResourceReference(Window.BackgroundProperty, "PanelBackgroundBrush");
        try
        {
            window.Show();
            Pump();
            foreach (var chip in new[] { normal, leader, bounty })
            {
                Assert.True(chip.TranslatePoint(new Point(chip.ActualWidth, 0), row).X <= row.ActualWidth);
                Assert.NotNull(Assert.Single(Descendants<Avatar>(chip)).Source);
            }
            Assert.Same(window.FindResource("AccentBrush"), leader.BorderBrush);
            Assert.Same(window.FindResource("WarningTextBrush"), bounty.BorderBrush);
            Save(window, Path.Combine(TestOutput.Directory, $"enemy-chips-{theme}-{night}.png"));
            Open(normal, "ordinary", "1700");
            Open(leader, "leader", "阿利斯泰尔，帝国余晖");
            Open(bounty, "bounty", "悬赏敌人");
            var model = new EnemyViewModel { CurrentMode = mode };
            model.EnemyTypes.Add("特训敌人·特异");
            var variant = new EnemyVariant { SpecialEnemyId = "enemy_1010_demon_2", EnemyName = "萨卡兹大剑组长",
                IconPath = "icons/enemies/enemy_1010_demon_2.png" };
            model.EnemyTypeDetails.Add(new() { TypeName = "特异", FirstHalfVariants = [variant] });
            window.Content = new EnemyView { DataContext = model };
            Pump();
            var representative = Assert.Single(Descendants<Border>(window), b => b.ToolTip as string == variant.EnemyName);
            Open(representative, "training", "特训·特异");

            window.Width = 380;
            window.Height = 600;
            var forecast = Assert.IsType<EnemyView>(window.Content);
            var snapshot = new PassiveMatchSnapshot
            {
                Round = FieldGroup<RoundState>.Complete(new(1, 3), 1),
                Waves = [new(1, 2), new(2, 4), new(4, 5)]
            };
            model.UpdateForecast(snapshot with
            {
                KnownRounds = snapshot.KnownRounds.Add(1, new(1, ["猎狗pro"])
                {
                    Leaders = ["阿利斯泰尔，帝国余晖"], Bounties = ["遮天面包机"],
                    Counts = new Dictionary<string, int> { ["猎狗pro"] = 10, ["遮天面包机"] = 2 }
                }),
                PlannedRounds = snapshot.PlannedRounds.Add(2, new(2, ["尖端萨卡兹枯朽战车", "妖怪MKII"])
                {
                    Counts = new Dictionary<string, int> { ["尖端萨卡兹枯朽战车"] = 12, ["妖怪MKII"] = 4 }
                })
            }, new(new Dictionary<string, RunEffect>()));
            Pump();
            var list = forecast.ForecastList;
            var chips = Descendants<Border>(list).Where(b => b.Style == list.FindResource("RouteEnemyChip")).ToArray();
            Assert.Equal(3, chips.Length);
            var labels = Descendants<Border>(list).Where(b => b.Style == list.FindResource("ForecastEnemyLabel")).ToArray();
            Assert.Equal(2, labels.Length);
            Assert.All(labels, b => Assert.Empty(Descendants<Avatar>(b)));
            Assert.Equal(new ForecastEnemy("猎狗pro", 10, false, false), model.Forecast[0].Enemies[0]);
            Assert.True(model.Forecast[1].IsPlanned);
            Assert.Empty(model.Forecast[2].Enemies);
            Assert.Empty(model.Forecast[3].Enemies);
            Assert.Contains(Descendants<TextBlock>(list), b => b.IsVisible && b.Text == "暂无实录");
            Assert.Same(window.FindResource("AccentBrush"), chips[1].BorderBrush);
            Assert.Same(window.FindResource("WarningTextBrush"), chips[2].BorderBrush);
            Assert.Contains(Descendants<TextBlock>(labels[0]), b => b.Text == "×12");
            foreach (var chip in chips)
            {
                Assert.IsType<WrapPanel>(chip.Parent);
                Assert.Equal(20, Assert.Single(Descendants<Avatar>(chip)).ActualWidth);
                Assert.InRange(chip.TranslatePoint(new Point(chip.ActualWidth, 0), list).X, 1, list.ActualWidth);
            }
            Save(window, Path.Combine(TestOutput.Directory, $"forecast-{theme}-{night}.png"));
            Open(chips[0], "forecast", "1700");
            Open(chips[1], "leader-forecast", "阿利斯泰尔，帝国余晖");
            Open(labels[0], "forecast-compact", "尖端萨卡兹枯朽战车");
        }
        finally
        {
            HoverDetails.Current?.Close();
            window.Close();
        }

        void Open(Border target, string kind, string expected)
        {
            Assert.Equal(250, ToolTipService.GetInitialShowDelay(target));
            var args = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [true], null)!;
            target.RaiseEvent(args);
            Pump();
            Assert.True(args.Handled);
            var tip = Assert.IsType<HoverDetails>(HoverDetails.Current);
            Assert.Same(target, tip.PlacementTarget);
            Assert.True(tip.IsOpen);
            Assert.InRange(tip.ActualWidth, 285, 300);
            Assert.DoesNotContain(Descendants<TextBlock>(tip), t => t.Text is "单击固定" or "已固定");
            Assert.Contains(Descendants<TextBlock>(tip), t => InlineText(t).Contains(expected));
            var scroll = Descendants<ScrollViewer>(tip).First();
            if (kind is "leader" or "leader-forecast")
            {
                var health = Assert.IsType<BossDetails>(Assert.IsType<EnemyDetails>(tip.Content).Content).Health;
                Assert.Equal(mode, health.CurrentMode);
                Assert.True(health.HasCurrentBossHp);
                Assert.Equal(mode, health.CurrentBossHp!.Name);
                Assert.False(health.OtherBossHpExpanded);
            }
            else
            {
                Assert.Equal(360, scroll.MaxHeight);
                Assert.True(scroll.ActualHeight <= 360);
            }
            Assert.Same(window.FindResource("SidePanelScrollViewer"), scroll.Style);
            Assert.Equal(0, scroll.ScrollableWidth);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(tip.ActualWidth), (int)Math.Ceiling(tip.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(tip);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(TestOutput.Directory, $"enemy-{kind}-{theme}-{night}.png"));
            png.Save(file);
            if (kind == "leader")
            {
                Assert.True(scroll.ScrollableHeight > 0);
                var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
                    { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                tip.RaiseEvent(wheel);
                Pump();
                Assert.True(wheel.Handled && scroll.VerticalOffset > 0);
            }
            tip.Close();
        }
    }, $"EnemyDetails-{theme}-{night}");

    [Theory, Trait("Category", "UI")]
    [InlineData(false, 280)]
    [InlineData(true, 310)]
    public Task BalancedPlanFollowsCurrentBossAndForecast(bool night, int width) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var data = GarrisonRoundRoutesTests.DataDirectory;
        var view = new DeployView();
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(o => o.Name);
        view.Initialize(operators, [], GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult(),
            new TrackingViewModel(), new SettingsManager(Path.Combine(Path.GetTempPath(), $"boss-plan-{Guid.NewGuid():N}")),
            new DeployPoolState { ManualMap = "desert_steel", Owned = ["塔露拉", "灰喉", "角峰", "乌啾"] },
            false, GarrisonRoundRouteStore.LoadAsync(data).GetAwaiter().GetResult());
        var host = new Window { Content = view, Width = width, Height = 600, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        host.SetResourceReference(Window.BackgroundProperty, "PanelBackgroundBrush");
        try
        {
            host.Show();
            var hud = new ShopEconomy(14, 4, 5, false, "规程等级8", true);
            var forecast = Enumerable.Range(1, 15).Select(r => new ForecastRow(r, "", "", r == 14)
                { Boss = r == 14 ? "假想敌：胄" : null }).ToArray();
            view.SetRoundRouteContext(hud, new(14, []));
            WaitFor("首领 ·");
            view.SetForecast(forecast);
            WaitFor("首领覆盖 2/2 名输出");
            var row = (WrapPanel)view.FindName("ChecksRow");
            var label = Assert.Single(Descendants<TextBlock>(row), t =>
                t.Inlines.OfType<System.Windows.Documents.Run>().Any(run => run.Text == "首领覆盖 2/2 名输出"));
            label.BringIntoView();
            Pump();
            var card = (Border)view.FindName("BoardCard");
            var background = Composite(((SolidColorBrush)card.Background).Color, ((SolidColorBrush)host.Background).Color);
            double contrast = Contrast(((SolidColorBrush)label.Foreground).Color, background);
            Assert.True(contrast >= 4.5, $"Coverage contrast {contrast:F2}");
            Assert.True(label.TranslatePoint(new Point(label.ActualWidth, 0), row).X <= row.ActualWidth + 1);
            Save(host, Path.Combine(TestOutput.Directory, $"boss-coverage-{night}-{width}.png"));

            view.SetRoundRouteContext(hud, new(14, []) { Leaders = ["假想敌：铳"], IsPartial = true });
            WaitFor("首领 ·");
            Assert.Contains(view.CurrentPlan!.Placed, p => p.Notes.Any(n => n.Contains("首领移动路线")));
            view.SetRoundRouteContext(hud with { Round = 15 }, new(15, []) { Leaders = ["假想敌：茧"] });
            WaitFor("隐秘核心");
            Assert.Contains(view.CurrentPlan!.Checks, c => c.Text == "首领覆盖 2/2 名输出");
        }
        finally { host.Close(); }

        void WaitFor(string prefix)
        {
            var previous = view.CurrentPlan;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Pump();
                return view.CurrentPlan is { } plan && !ReferenceEquals(plan, previous) &&
                    plan.Checks.Any(c => c.Text.StartsWith(prefix, StringComparison.Ordinal));
            }, 6000), prefix);
        }
    }, $"BalancedBoss-{night}");

    [Fact, Trait("Category", "UI")]
    public Task MovingBossManualBoardChangesSideWithoutAutomaticScan() => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, false);
        var data = GarrisonRoundRoutesTests.DataDirectory;
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult();
        var routes = GarrisonRoundRouteStore.LoadAsync(data).GetAwaiter().GetResult();
        var view = new DeployView();
        view.Initialize(new Dictionary<string, Operator>(), [], maps, new TrackingViewModel(),
            new SettingsManager(Path.Combine(Path.GetTempPath(), $"manual-side-{Guid.NewGuid():N}")),
            new DeployPoolState { ManualMap = "palace" }, false, routes);
        ((ListBox)view.FindName("ModeList")).SelectedIndex = 0;
        var button = (Button)view.FindName("BossSideButton");
        var frame = new FieldObservation(Guid.NewGuid(), new(DateTimeOffset.Now, "", []), "palace", 14, [], [])
        {
            ManualPreparation = new(14, null, null, false, "绝境模拟", true),
            Side = BoardSide.Right, PersonalBoard = true
        };
        view.ShowLiveRoster(new("palace", 14, []) { Observations = [frame] }, explicitRead: true);
        Assert.Equal("右侧战区 ⇄", button.Content);
        var other = frame with { Side = BoardSide.Left, PersonalBoard = false, Spectating = true };
        view.ShowLiveRoster(new("palace", 14, []) { Observations = [other] }, explicitRead: true);
        Assert.Equal("左侧战区 ⇄", button.Content);
    }, nameof(MovingBossManualBoardChangesSideWithoutAutomaticScan));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RoundEnemyRecognition_OnlyOnMap(bool night)
        => ui.RunAsync(() => VerifyRecognitionCards(night), $"{nameof(RoundEnemyRecognition_OnlyOnMap)}-{night}");

    internal static void VerifyDesertOverlay(bool night)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } dir) return;
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var maps = GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory).GetAwaiter().GetResult()!;
        var imagePath = Path.Combine(dir,"enemy-2-0.png");
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(imagePath)))!;
        var match = new BoardRecognizer(maps).RecognizePannedDesertOverlay(pixels)!;
        var camera = match.OverlayProjection!;
        var overlay = new HongxueCompanion.App.Windows.OverlayWindow();
        try
        {
            var canvas = (Canvas)overlay.FindName("OverlayCanvas");
            overlay.Left = overlay.Top = -20000; overlay.Opacity = 0; overlay.Topmost = false;
            overlay.Width = 1600; overlay.Height = 900;
            overlay.Show(); overlay.UpdateLayout();
            overlay.Measure(new Size(1600,900)); overlay.Arrange(new Rect(0,0,1600,900));
            overlay.UpdateBoard(match.Map,camera,true,true);
            var plan = new PlacementPlan { Map = match.Map, ActiveCovenants = [], Checks = [], Bench = [],
                Placed = [new("摆渡人",new(2,0),Facing.Right,PlacementRole.Damage,false,[],"摆渡人")] };
            overlay.UpdatePlacements(plan);
            var layer = (Canvas)canvas.Children[0];
            int gridAndPlan = layer.Children.Count;
            overlay.UpdateBoard(match.Map,camera,false,true);
            Assert.NotEmpty(layer.Children.OfType<Polyline>());
            Assert.DoesNotContain(layer.Children.OfType<TextBlock>(), t => t.Text is "地" or "高" or "特");
            Assert.Single(layer.Children.OfType<Border>());
            overlay.UpdatePlacements(null);
            Assert.NotEmpty(layer.Children.OfType<Polyline>());
            Assert.Empty(layer.Children.OfType<Border>());
            overlay.UpdateBoard(match.Map,camera,false,false);
            Assert.Empty(layer.Children);
            overlay.UpdatePlacements(plan);
            overlay.UpdateBoard(match.Map,camera,true,false);
            Assert.Empty(layer.Children.OfType<Polyline>());
            Assert.Contains(layer.Children.OfType<TextBlock>(), t => t.Text is "地" or "高" or "特");
            overlay.UpdateBoard(match.Map,camera,false,false);
            int onlyPlan = layer.Children.Count;
            Assert.True(gridAndPlan > onlyPlan && onlyPlan >= 3);
            overlay.UpdateBoard(null,null,false,false);
            Assert.Empty(layer.Children);
            overlay.UpdateBoard(match.Map,camera,true,true);
            Assert.Equal(gridAndPlan,layer.Children.Count);
            canvas.Measure(new Size(1600,900)); canvas.Arrange(new Rect(0,0,1600,900)); canvas.UpdateLayout();
            var transparent = new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);
            transparent.Render(canvas);
            var visual = new DrawingVisual();
            using (var ctx = visual.RenderOpen())
            {
                ctx.DrawImage(new BitmapImage(new Uri(imagePath)),new Rect(0,0,1600,900));
                ctx.DrawImage(transparent,new Rect(0,0,1600,900));
            }
            var result = new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);
            result.Render(visual);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(result));
            using var output = File.Create(Path.Combine(TestOutput.Directory,$"desert-overlay-{night}.png")); png.Save(output);
        }
        finally { overlay.Close(); }
    }

    internal static void VerifyPalaceOverlay()
    {
        var maps = GarrisonBoardStore.LoadAsync(GarrisonRoundRoutesTests.DataDirectory).GetAwaiter().GetResult()!;
        var map = maps.Find("palace")!;
        var window = new HongxueCompanion.App.Windows.OverlayWindow { Width = 1280, Height = 720,
            Left = -20000, Top = -20000, Opacity = 0, Topmost = false, ShowActivated = false };
        try
        {
            window.Show();
            var canvas = (Canvas)window.FindName("OverlayCanvas");
            var projection = maps.Cameras[BoardCamera.Expanded];
            window.UpdateBoard(map, projection, false, false);
            window.UpdatePlacements(new PlacementPlan { Map = map, ActiveCovenants = [], Checks = [], Bench = [],
                Placed = [new("承曦格雷伊",new(1,1),Facing.Right,PlacementRole.Damage,false,[],"承曦格雷伊"),
                          new("波登可",new(1,2),Facing.Right,PlacementRole.Support,false,[],"波登可")] });
            var layer = (Canvas)canvas.Children[0];
            Assert.Equal(6, layer.Children.Count);
            Assert.Equal(2, layer.Children.OfType<Border>().Count());
            if (Environment.GetEnvironmentVariable("ASPASSISTANT_PALACE_OVERLAY_FRAME") is not { } file) return; // Optional screenshot: overlay assertions already ran.
            canvas.Measure(new Size(1280,720)); canvas.Arrange(new Rect(0,0,1280,720)); canvas.UpdateLayout();
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawImage(new BitmapImage(new Uri(file)), new Rect(0,0,1280,720));
                context.DrawRectangle(new VisualBrush(canvas) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0,0,1280,720) },
                    null, new Rect(0,0,1280,720));
            }
            var result = new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);
            result.Render(visual);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(result));
            using var output = File.Create(Path.Combine(TestOutput.Directory,"palace-plan-only.png")); png.Save(output);
        }
        finally { window.Close(); }
    }

    internal static void VerifyLiveRecommendations(bool night)
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var source = GarrisonRoundRoutesTests.DataDirectory;
        var maps = GarrisonBoardStore.LoadAsync(source).GetAwaiter().GetResult();
        var operators = new JsonDataStore(source).LoadOperatorsAsync().GetAwaiter().GetResult()
            .GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First());
        var manual = new DeployPoolState { Owned = ["灰喉", "砾", "烈夏", LineupEquipmentService.MechName], Extra = ["灰喉"] };
        var deploy = new DeployView();
        var dir = Path.Combine(Path.GetTempPath(), $"live-plans-{Guid.NewGuid():N}");
        var store = GarrisonRoundRouteStore.LoadAsync(source).GetAwaiter().GetResult();
        deploy.Initialize(operators, [], maps, new TrackingViewModel(), new SettingsManager(dir), manual, false, store);
        var canvas = (Canvas)deploy.FindName("BoardCanvas");
        var recompute = (Button)deploy.FindName("RecomputeButton");
        var host = new Window { Content = deploy, Width = 330, Height = 590, Opacity = 0, ShowInTaskbar = false, ShowActivated = false,
            Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            var modes = (ListBox)deploy.FindName("ModeList");
            modes.SelectedIndex = 0;
            var field = new FieldMark(new(1, 3), 1, new(400, 330), [], null);
            var bench = field with { Slot = new(3, -1) };
            var units = new LiveUnit[] { new(field, 1, "灰喉", null, false, false),
                new(bench, 2, null, null, false, false), new(field with { Slot = new(3,3) }, 3, "杰克", null, false, false),
                new(field with { Slot = new(4,2), Tier = 5 }, 4, LineupEquipmentService.MechName, null, false, false),
                new(field with { Slot = new(4,1) }, 5, "烈夏", null, false, false),
                new(field with { Slot = new(2,3) }, 6, "烈夏", "烈夏", false, false) };
            var evidence = units.Where(u => u.Name == "烈夏").Select(u => u with { Mark = u.Mark with { StandaloneName = "烈夏" } }).ToArray();
            var scan = new FieldObservation(Guid.NewGuid(), new(DateTimeOffset.Now, "实况", []), "desert_crates", 8, evidence, []) { PersonalBoard = true };
            new DeployOwnership(manual).Observe(new(scan, evidence));
            deploy.ShowLiveRoster(new("desert_crates", 8, units));
            for (int mode = 1; mode <= 3; mode++)
            {
                AwaitPlan(mode == 1 ? 5 : 4, () => modes.SelectedIndex = mode);
                if (mode == 1)
                {
                    units = [.. units.Select(u => u.Mark.Slot.Bench ? u with { Name = "风丸", Manual = true } : u)];
                    var current = deploy.CurrentPlan;
                    deploy.ShowLiveRoster(new("desert_crates", 8, units));
                    Pump(650);
                    Assert.Same(current, deploy.CurrentPlan);
                    Assert.Contains(current!.Placed, p => p.Name == "灰喉");
                    AwaitPlan(4, () => SetGreyThroatOwned(false));
                }
                var plan = deploy.CurrentPlan!;
                Assert.Contains(plan.Placed, p => p.Name == LineupEquipmentService.MechName);
                Assert.Equal(2, plan.Placed.Count(p => p.Name == "烈夏"));
                var names = plan.Placed.Select(u => u.Key).Concat(plan.Bench.Select(u => u.Name)).ToList();
                Assert.DoesNotContain("杰克", names);
                Assert.DoesNotContain("灰喉", names);
                Assert.DoesNotContain("风丸", names);
                Assert.Contains("砾", names);
                Assert.NotEmpty(((System.Windows.Controls.Primitives.UniformGrid)deploy.FindName("OperatorGrid")).Children);
                Assert.Contains(deploy.CreateBoardMenu(plan.Placed[0].Cell).Items.OfType<MenuItem>(),
                    item => Equals(item.Header, "出售干员"));
                host.UpdateLayout();
                var image = new RenderTargetBitmap((int)deploy.ActualWidth, (int)deploy.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(deploy);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(TestOutput.Directory, $"recommendation-{mode}-Closure-{night}.png"));
                png.Save(file);
            }
            modes.SelectedIndex = 0;
            var benchRow = (System.Windows.Controls.Primitives.UniformGrid)deploy.FindName("BenchRow");
            Assert.Contains(benchRow.Children.OfType<Border>(), tile => tile.ToolTip?.ToString()?.Contains("风丸") == true);
            AwaitPlan(4, () => modes.SelectedIndex = 1);
            AwaitPlan(5, () => SetGreyThroatOwned(true));
            Assert.Contains(deploy.CurrentPlan!.Placed,p => p.Name == "灰喉");
            modes.SelectedIndex = 0;
            deploy.ShowLiveRoster(new(null, null, []));
            deploy.SetRecognizedBoard(new(maps!.Find("desert_crates")!, BoardCamera.Expanded, 1, 1));
            Assert.Equal("自动识别地图", ((TextBlock)deploy.FindName("MapSourceText")).Text);
            AwaitPlan(5, () => modes.SelectedIndex = 3);
            Assert.DoesNotContain("杰克", manual.Owned);
            var match = new BoardMatch(maps!.Find("desert_crates")!, BoardCamera.Expanded, 0, 10);
            var hud = new ShopEconomy(14, 4, 5, false, "标准模拟", true);
            var boss = new RoundEnemyInfo(14, []) { Leaders = ["假想敌：铳"], IsPartial = true };
            var side = (Button)deploy.FindName("BossSideButton");
            const string duplicate = "烈夏#2";
            Grid Tile() => canvas.Children.OfType<Grid>().Single(child => Equals(child.Tag, duplicate));
            var contrast = new Dictionary<string, double>();
            AwaitPlan(5, () => deploy.SetRoundRouteContext(hud, boss));
            CheckBoss("左侧战区 ⇄", 9, 0, BoardSide.Left, interact: true);
            SaveBossPlan("left");
            ClickSide();
            CheckBoss("右侧战区 ⇄", 9, 8, BoardSide.Right, interact: true);
            SaveBossPlan("right");
            ClickSide();
            CheckBoss("全场战区 ⇄", 17, 0, BoardSide.Left, interact: true);
            deploy.SetRecognizedBoard(match with { Side = BoardSide.Right });
            CheckBoss("全场战区 ⇄", 17, 0, BoardSide.Right);
            SaveBossPlan("full");
            File.WriteAllText(Path.Combine(TestOutput.Directory, $"contrast-boss-plan-Closure-{night}.json"),
                JsonSerializer.Serialize(contrast));
            ClickSide();
            CheckBoss("左侧战区 ⇄", 9, 0, BoardSide.Left);
            AwaitPlan(5, () => deploy.SetRecognizedBoard(match with { Map = maps.Find("desert_camo")!, Side = BoardSide.Right }));
            AwaitPlan(5, () => deploy.SetRoundRouteContext(hud with { Mode = "绝境模拟" }, boss));
            CheckBoss("右侧战区 ⇄", 9, 8, BoardSide.Right);
            ClickSide();
            CheckBoss("全场战区 ⇄", 17, 0, BoardSide.Right);
            ClickSide();
            CheckBoss("左侧战区 ⇄", 9, 0, BoardSide.Left);
            ClickSide();
            CheckBoss("右侧战区 ⇄", 9, 8, BoardSide.Right);

            // This round-15 boss crosses the centre twice. In the right crop
            // those two excursions stay separate, while full view joins them.
            deploy.SetRoundRouteContext(hud with { Mode = "绝境模拟", Round = 15 },
                new RoundEnemyInfo(15, ["“碎铳之簧”"]) { IsPartial = true });
            Assert.Equal("右侧战区 ⇄", side.Content);
            var crossing = CrossingLine().ToArray();
            Assert.Equal(2, crossing.Length);
            Assert.All(crossing, line =>
            {
                Assert.Equal(11.5, line.Points[0].X);
                Assert.Equal(11.5, line.Points[^1].X);
            });
            ClickSide();
            Assert.Equal("全场战区 ⇄", side.Content);
            var whole = Assert.Single(CrossingLine());
            Assert.Equal(new Point(7.5 * 23, 2.5 * 23), whole.Points[0]);
            Assert.Equal(new Point(1.5 * 23, 4.5 * 23), whole.Points[^1]);
            CheckBoss("全场战区 ⇄", 17, 0, BoardSide.Right, interact: true);
            SaveBossPlan("round-15-full");

            deploy.SetRoundRouteContext(hud with { Mode = "规程等级15" }, null);
            CheckBoss(null, 9, 0, BoardSide.Left, interact: true);

            AwaitPlan(5, () => deploy.SetRecognizedBoard(match with { Side = BoardSide.Right }));
            foreach (var (mode, round, width, height, origin) in new[]
            {
                ("极速模拟", 9, 9, 6, new BoardCell(1, 1)),
                ("入门协议", 4, 11, 19, new BoardCell(3, 13))
            })
            {
                AwaitPlan(5, () => deploy.SetRoundRouteContext(hud with { Mode = mode, Round = round }, null));
                CheckBoss(null, width, 0, BoardSide.Left, interact: true, origin: origin, rows: height);
            }
            deploy.SetRoundRouteContext(hud with { Round = 8 }, null);
            AwaitPlan(5, () => deploy.SetRoundRouteContext(hud, boss));
            CheckBoss("左侧战区 ⇄", 9, 0, BoardSide.Left);
            ClickSide();
            CheckBoss("右侧战区 ⇄", 9, 8, BoardSide.Right);
            ClickSide();
            CheckBoss("全场战区 ⇄", 17, 0, BoardSide.Left);
            var saleMenu = deploy.CreateBoardMenuAt(Center(deploy.CurrentPlan!.Find(duplicate)!.Cell, BoardSide.Left, 0, new(1, 1)))!;
            Assert.Contains(saleMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "标记推荐站位有误"));
            Assert.Single(saleMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "出售干员"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, manual.CountOf("烈夏"));
            Pump(30);
            Assert.Contains("已出售 烈夏（2 → 1）", ((TextBlock)deploy.FindName("LiveMessage")).Text);
            Assert.Single(deploy.CurrentPlan!.Placed, p => p.Name == "烈夏");

            manual.FieldCount = 3;
            AwaitPlan(4, () => modes.SelectedIndex = 2);
            var reserve = Assert.Single(deploy.CurrentPlan!.Bench);
            var reserveTile = Assert.IsType<DockPanel>(Assert.Single(benchRow.Children.Cast<UIElement>()));
            string reserveName = PlacementKeys.NameOf(reserve.Name);
            int before = manual.CountOf(reserveName);
            Assert.Single(reserveTile.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "出售干员"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(before - 1, manual.CountOf(reserveName));

            void ClickSide() => side.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            IEnumerable<Polyline> CrossingLine() => canvas.Children.OfType<Polyline>().Where(line =>
                line.Tag is GarrisonRoundRoute route && route.Sources.Any(source => source.Route == "routes/1" &&
                    source.Level.EndsWith("h08_02", StringComparison.Ordinal) && source.Enemy == "“碎铳之簧”"));

            static Point Center(BoardCell cell, BoardSide own, int offset, BoardCell origin)
            {
                int col = cell.Col + origin.Col;
                return new Point(((own == BoardSide.Right ? 16 - col : col) - offset + .5) * 23,
                    (cell.Row + origin.Row + .5) * 23);
            }

            void CheckBoss(string? label, int cols, int offset, BoardSide own, bool interact = false, BoardCell? origin = null, int rows = 6)
            {
                var anchor = origin ?? new BoardCell(1, 1);
                Assert.Equal(label is null ? Visibility.Collapsed : Visibility.Visible, side.Visibility);
                if (label != null) Assert.Equal(label, side.Content);
                Assert.Equal(cols * 23, canvas.Width);
                Assert.Equal(rows * 23, canvas.Height);
                Assert.Equal(Visibility.Collapsed, ((Viewbox)deploy.FindName("StageRoutesBox")).Visibility);
                Assert.Empty(((Canvas)deploy.FindName("StageRoutesCanvas")).Children);
                var stageTiles = canvas.Children.Cast<UIElement>().Take(rows * cols).Cast<System.Windows.Shapes.Rectangle>().ToArray();
                Assert.Equal(rows * cols, stageTiles.Length);
                for (int i = 0; i < stageTiles.Length; i++)
                {
                    Assert.Equal(i % cols * 23 + 1, Canvas.GetLeft(stageTiles[i]));
                    Assert.Equal(i / cols * 23 + 1, Canvas.GetTop(stageTiles[i]));
                }
                var gates = canvas.Children.OfType<System.Windows.Shapes.Rectangle>().Where(g =>
                    g.Stroke is SolidColorBrush { Color: var color } && color == Color.FromRgb(0x00, 0x7e, 0xac)).ToArray();
                var blue = Center(Assert.Single(deploy.CurrentPlan!.Map.AllCells(), p => p.Type == BoardCellType.Defense).Cell, own, offset, anchor);
                var ownGate = Assert.Single(gates, g => g.StrokeThickness == 2);
                Assert.Equal(blue.X - 10.5, Canvas.GetLeft(ownGate));
                Assert.Equal(blue.Y - 10.5, Canvas.GetTop(ownGate));
                Assert.Equal(cols == 17 ? 2 : 1, gates.Length);
                if (cols == 17)
                    Assert.Equal(canvas.Width - blue.X - 10.5, Canvas.GetLeft(Assert.Single(gates, g => g.StrokeThickness == 1)));
                Assert.Contains(canvas.Children.OfType<System.Windows.Shapes.Rectangle>(), g => g.StrokeThickness == 1.5 &&
                    Canvas.GetLeft(g) == ((cols == 11 ? 10 : 8) - offset) * 23 + 1);

                var lines = canvas.Children.OfType<Polyline>().ToArray();
                Assert.NotEmpty(lines);
                Assert.All(lines, line => Assert.All(line.Points, p => Assert.InRange(p.X, 11.5, canvas.Width - 11.5)));
                Assert.Contains(lines, line => line.Points[^1] == blue);
                if (cols == 17) Assert.Contains(lines, line => line.Points[^1] == new Point(canvas.Width - blue.X, blue.Y));
                if (label != null)
                {
                    var activeGate = Assert.Single(canvas.Children.OfType<System.Windows.Shapes.Rectangle>(), g => g.StrokeThickness == 2.4);
                    var start = new Point(Canvas.GetLeft(activeGate) + activeGate.Width / 2, Canvas.GetTop(activeGate) + activeGate.Height / 2);
                    Assert.Contains(lines, line => line.Points[0] == start);
                    Assert.Equal(Visibility.Visible, Assert.Single(canvas.Children.OfType<System.Windows.Shapes.Polygon>()).Visibility);
                }
                var current = deploy.CurrentPlan!.Find(duplicate)!;
                var center = Center(current.Cell, own, offset, anchor);
                Assert.Equal(center.X - 10.5, (double)Tile().GetAnimationBaseValue(Canvas.LeftProperty));
                Assert.Equal(center.Y - 10.5, (double)Tile().GetAnimationBaseValue(Canvas.TopProperty));
                var facing = own == BoardSide.Right && current.Facing is Facing.Left or Facing.Right
                    ? (current.Facing == Facing.Left ? Facing.Right : Facing.Left) : current.Facing;
                Assert.EndsWith(PlacementCells.FacingText(facing), Tile().ToolTip.ToString());
                CheckMenu(center);
                if (!interact) return;

                Press();
                deploy.ReleaseBoardPointer(center);
                Assert.Equal(2.5, ((Border)Tile().Children[0]).BorderThickness.Top);
                var target = deploy.CurrentPlan.Map.AllCells().First(pair => pair.Cell.Row == 3 && pair.Type == BoardCellType.Ground &&
                    deploy.CurrentPlan.Placed.All(p => p.Cell != pair.Cell)).Cell;
                Press();
                var destination = Center(target, own, offset, anchor);
                deploy.MoveBoardPointer(destination);
                deploy.ReleaseBoardPointer(destination);
                Assert.Equal(target, deploy.CurrentPlan.Find(duplicate)!.Cell);
                CheckMenu(destination);
                Press();
                deploy.ReleaseBoardPointer(destination);

                void Press() => Tile().RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
                    System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                void CheckMenu(Point point) => Assert.Contains(deploy.CreateBoardMenuAt(point)!.Items.OfType<MenuItem>(),
                    item => Equals(item.Header, "出售干员"));
            }

            void SaveBossPlan(string suffix)
            {
                Pump(480);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (!recompute.IsEnabled || canvas.Opacity < .999)
                {
                    Assert.True(timer.Elapsed < TimeSpan.FromSeconds(6), "Boss recommendation did not finish rendering");
                    Pump(25);
                }
                double height = host.Height;
                host.Height = 660;
                host.UpdateLayout();
                var surface = (SolidColorBrush)deploy.FindResource("PanelBackgroundBrush");
                var card = (SolidColorBrush)((Border)deploy.FindName("BoardCard")).Background;
                var background = Composite(card.Color, surface.Color);
                double ratio = Contrast(((SolidColorBrush)side.Foreground).Color, background);
                Assert.True(ratio >= 4.5, $"Boss view button contrast is {ratio:F2}");
                contrast[$"{suffix}-button"] = ratio;
                var blue = Color.FromRgb(0x00, 0x7e, 0xac);
                var raised = ((SolidColorBrush)deploy.FindResource("SectionBackgroundBrush")).Color;
                var line = ((SolidColorBrush)deploy.FindResource("LineBrush")).Color;
                double gateRatio = Math.Min(Contrast(blue, Composite(raised, background)), Contrast(blue, Composite(line, background)));
                Assert.True(gateRatio >= 3, $"Boss blue gate contrast is {gateRatio:F2}");
                contrast[$"{suffix}-gate"] = gateRatio;
                var image = new RenderTargetBitmap((int)deploy.ActualWidth, (int)deploy.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(deploy);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(TestOutput.Directory, $"boss-plan-Closure-{night}-{suffix}.png"));
                png.Save(file);
                host.Height = height;
            }
        }
        finally { host.Close(); }

        void SetGreyThroatOwned(bool owned)
        {
            deploy.FocusOperator("灰喉");
            var groups = (Panel)deploy.FindName("PoolGroups");
            var card = groups.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>()
                .SelectMany(grid => grid.Children.OfType<Grid>()).Single(g => g.ToolTip?.ToString()?.StartsWith("灰喉 ·") == true);
            UIElement target = card;
            if (!owned)
            {
                var dock = card.Children.OfType<Border>().Select(b => b.Child).OfType<DockPanel>().Single();
                var panels = dock.Children.OfType<StackPanel>();
                var nameRow = panels.SelectMany(p => p.Children.OfType<DockPanel>()).Single();
                Assert.Equal("灰喉", nameRow.Children.OfType<TextBlock>().Single(t => t.Name == "OperatorName").Text);
                target = panels.SelectMany(p => p.Children.OfType<Border>()).Select(b => b.Child).OfType<StackPanel>()
                    .SelectMany(p => p.Children.OfType<TextBlock>()).Single(t => t.Text == "−");
            }
            target.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Assert.Equal(owned, manual.IsOwned("灰喉"));
            deploy.ShowPage(false);
        }

        void AwaitPlan(int count, Action change)
        {
            var previous = deploy.CurrentPlan;
            change();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (ReferenceEquals(previous, deploy.CurrentPlan) || deploy.CurrentPlan is not { } plan ||
                plan.Placed.Count + plan.Bench.Count != count || !recompute.IsEnabled || canvas.Opacity < .999)
            {
                Assert.True(timer.Elapsed < TimeSpan.FromSeconds(6), $"推荐阵容未更新到 {count} 人");
                Pump(25);
            }
        }

        static void Pump(int milliseconds)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            tick.Tick += (_, _) => { tick.Stop(); frame.Continue = false; };
            tick.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }

    internal static void VerifyPlayback()
    {
        ThemeManager.Apply(GameShopTheme.Closure, false);
        string data = GarrisonRoundRoutesTests.DataDirectory;
        var deploy = new DeployView();
        deploy.Initialize(new Dictionary<string, Operator>(), [], GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult(),
            new TrackingViewModel(), new SettingsManager(Path.Combine(Path.GetTempPath(), "route-playback")),
            new DeployPoolState { ManualMap = "desert_cactus" }, false, GarrisonRoundRouteStore.LoadAsync(data).GetAwaiter().GetResult());
        // Keep the native window fixed while the animated surface changes scale, even on a small CI desktop.
        var surface = new Border { Child = deploy, Width = 280, Height = 660 };
        surface.SetResourceReference(Border.BackgroundProperty, "PanelBackgroundBrush");
        var host = new Window { Content = new Canvas { Children = { surface } }, Width = 350, Height = 600, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        host.Show();
        var hud = new ShopEconomy(9, 0, 0, false, "规程等级13", true);
        var card = (RoundEnemyCard)deploy.FindName("RoundEnemyPanel");
        var details = card.RouteDetails;
        var canvas = (Canvas)deploy.FindName("BoardCanvas");
        foreach (bool flying in new[] { false, true })
        {
            var roster = flying ? new RoundEnemyInfo(9, ["妖怪", "妖怪MKII", "威龙"])
                : new RoundEnemyInfo(9, ["深池逐火战士", "深池逐火精锐战士", "深池逐火护卫"]) { Bounties = ["未收录悬赏"] };
            card.DataContext = new EnemyViewModel { RoundEnemies = roster };
            deploy.SetRoundRouteContext(hud, roster);
            host.UpdateLayout();
            Assert.True(details.IsVisible);
            Assert.Equal("本回合敌人 · 第 9 回合", card.TitleText.Text);
            Assert.False(card.SummaryText.IsVisible);
            Assert.True(card.ReadButton.IsVisible && card.ClearButton.IsVisible);
            int phases = flying ? 3 : 2;
            var headers = details.Children.OfType<DockPanel>().SelectMany(Descendants<TextBlock>).Select(t => t.Text).ToArray();
            Assert.Contains(flying ? "上口 · 12 只" : "上口 · 6 只", headers);
            Assert.Contains(flying ? "下口 · 7 只" : "下口 · 14 只", headers);
            if (!flying)
            {
                var reward = Assert.Single(details.Children.OfType<WrapPanel>());
                Assert.Contains(Descendants<TextBlock>(reward), t => t.Text == "未收录悬赏");
                Assert.Contains(details.Children.OfType<TextBlock>(), t => t.Text == "额外敌人，关卡数据未标明出怪口");
            }
            Assert.Empty(Descendants<Button>(details));
            foreach (var row in details.Children.OfType<Border>())
            {
                var route = Assert.IsType<GarrisonRoundRoute>(row.Tag);
                var chips = Assert.IsType<WrapPanel>(row.Child).Children.OfType<Border>().ToArray();
                Assert.Equal(route.Enemies.Count, chips.Length);
                Assert.All(chips, chip =>
                {
                    Assert.True(chip.IsVisible);
                    Assert.Same(deploy.FindResource("RouteEnemyChip"), chip.Style);
                    var content = Assert.IsType<DockPanel>(chip.Child);
                    var icon = Assert.Single(content.Children.OfType<Avatar>());
                    Assert.Equal(new Size(20, 20), icon.RenderSize);
                    Assert.Equal(new CornerRadius(0), icon.CornerRadius);
                    var name = Assert.Single(content.Children.OfType<TextBlock>()).Text;
                    var quantity = Assert.IsType<TextBlock>(Assert.Single(content.Children.OfType<Border>()).Child);
                    Assert.Equal($"×{route.Enemies[name]}", quantity.Text);
                });
            }
            var arrow = Assert.Single(canvas.Children.OfType<System.Windows.Shapes.Polygon>());
            for (int i = 0; i < phases; i++)
            {
                if (i > 0) WaitForNextPhase();
                Pump(180);
                var active = Assert.Single(details.Children.OfType<Border>(), r => r.Background is not null);
                Assert.Same(details.Children.OfType<Border>().ElementAt(i), active);
                Assert.Equal(Visibility.Visible, arrow.Visibility);
                Assert.Equal($"{i + 1} / {phases}", ((TextBlock)deploy.FindName("RoutePhaseNumber")).Text);
                var matrix = ((MatrixTransform)arrow.RenderTransform).Matrix;
                var routeLine = canvas.Children.OfType<Polyline>().First(p => ReferenceEquals(p.Tag, active.Tag));
                Assert.True((new Point(matrix.OffsetX, matrix.OffsetY) - routeLine.Points[0]).Length > 1);
                foreach (bool night in new[] { false, true })
                {
                    ThemeManager.Apply(GameShopTheme.Closure, night);
                    Assert.Same(deploy.FindResource("AccentSoftBrush"), active.Background);
                    Assert.Same(routeLine.Stroke, arrow.Fill);
                    foreach (var scale in new[] { 1d, 1.25 })
                    {
                        deploy.LayoutTransform = new ScaleTransform(scale, scale);
                        surface.Width = 280 * scale;
                        surface.Height = 660 * scale;
                        host.UpdateLayout();
                        Assert.Equal(new Size(280 * scale, 660 * scale), surface.RenderSize);
                        var view = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        view.Render(surface);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(view));
                        using var file = File.Create(Path.Combine(TestOutput.Directory, $"gate-{flying}-{night}-{i}-{scale}.png"));
                        png.Save(file);
                        Assert.True(active.ActualWidth <= details.ActualWidth + 1);
                    }
                }
            }
            deploy.Visibility = Visibility.Collapsed;
            Assert.False(((MatrixTransform)arrow.RenderTransform).HasAnimatedProperties);
            deploy.Visibility = Visibility.Visible;
        }
        var bounty = new RoundEnemyInfo(4, ["萨卡兹刀兵", "萨卡兹大剑手", "萨卡兹大剑组长"]) { Bounties = ["遮天面包机"] };
        deploy.SetRoundRouteContext(hud with { Round = 4 }, bounty);
        host.UpdateLayout();
        var candidates = details.Children.OfType<Border>().Where(r => r.Child is TextBlock).ToArray();
        Assert.Equal(2, candidates.Length);
        Assert.Contains("上口", ((TextBlock)candidates[0].Child).Text);
        Assert.Contains("下口", ((TextBlock)candidates[1].Child).Text);
        var played = new HashSet<string>();
        // Ordinary routes can share the same timer. Observe one full cycle.
        for (int i = 0; i <= details.Children.OfType<Border>().Count() && played.Count < 2; i++)
        {
            foreach (var row in details.Children.OfType<Border>().Where(r => r.Background != null && r.Child is TextBlock))
                played.Add(((TextBlock)row.Child).Text);
            if (played.Count < 2) WaitForNextPhase();
        }
        Assert.True(played.Count == 2, $"已播放 {string.Join("、", played)}，地图可见 {canvas.IsVisible}，行数 {details.Children.OfType<Border>().Count()}，箭头 {canvas.Children.OfType<System.Windows.Shapes.Polygon>().Count()}");
        foreach (bool night in new[] { false, true })
        {
            ThemeManager.Apply(GameShopTheme.Closure, night);
            host.UpdateLayout();
            var bountyView = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bountyView.Render(surface);
            var bountyPng = new PngBitmapEncoder();
            bountyPng.Frames.Add(BitmapFrame.Create(bountyView));
            using (var file = File.Create(Path.Combine(TestOutput.Directory, $"bounty-routes-Closure-{night}.png"))) bountyPng.Save(file);
        }
        deploy.SetRoundRouteContext(hud with { Round = 4 }, bounty with { BountyLanes = new Dictionary<string,string> { ["遮天面包机"] = "lower" } });
        Assert.Contains("下口", ((TextBlock)Assert.Single(details.Children.OfType<Border>(), r => r.Child is TextBlock).Child).Text);
        Assert.Contains(Descendants<TextBlock>(details), t => t.Text == "上口 · 3 只");
        Assert.Contains(Descendants<TextBlock>(details), t => t.Text == "下口 · 7 只");
        for (int i = 0; i <= 3; i++)
        {
            if (i == 0) Pump(180); else WaitForNextPhase();
            var active = Assert.Single(details.Children.OfType<Border>(), r => r.Background != null);
            var route = Assert.IsType<GarrisonRoundRoute>(active.Tag);
            Assert.Equal(i == 2, route.Path.Flying);
            Assert.Equal($"{i % 3 + 1} / 3", ((TextBlock)deploy.FindName("RoutePhaseNumber")).Text);
            var arrow = Assert.Single(canvas.Children.OfType<System.Windows.Shapes.Polygon>());
            Assert.Equal(Visibility.Visible, arrow.Visibility);
            Assert.True(((MatrixTransform)arrow.RenderTransform).HasAnimatedProperties);
        }
        deploy.SetRoundRouteContext(hud with { Round = 10 }, null);
        Assert.Empty(details.Children);
        host.Close();

        void WaitForNextPhase()
        {
            var number = (TextBlock)deploy.FindName("RoutePhaseNumber");
            string previous = number.Text;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (number.Text == previous && watch.Elapsed < TimeSpan.FromSeconds(3)) Pump(30);
            Assert.NotEqual(previous, number.Text);
        }

        static void Pump(int milliseconds)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }
    internal static void VerifyRecognitionCards(bool night)
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var model = new EnemyViewModel();
        var deploy = new DeployView();
        var info = new EnemyView { DataContext = model };
        var card = (RoundEnemyCard)deploy.FindName("RoundEnemyPanel");
        Assert.Null(info.FindName("RoundEnemyPanel"));
        card.DataContext = model;
        var source = GarrisonRoundRoutesTests.DataDirectory;
        deploy.Initialize(new Dictionary<string, Operator>(), [], GarrisonBoardStore.LoadAsync(source).GetAwaiter().GetResult(),
            new TrackingViewModel(), new SettingsManager(Path.Combine(Path.GetTempPath(), "enemy-card-test")),
            new DeployPoolState { ManualMap = "desert_crates" }, false);
        var window = new Window { Width = 280, Height = 550, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            ShowActivated = false, Opacity = 0, Left = -20000, Top = -20000, Content = deploy };
        window.Show();
        var clicks = 0;
        var clears = 0;
        model.RoundEnemyClearRequested += round =>
        {
            clears++;
            model.RoundEnemies = new(round, []);
        };
        TaskCompletionSource? pending = null;
        model.RoundEnemyReadRequested += () =>
        {
            clicks++;
            pending = new TaskCompletionSource();
            return pending.Task;
        };
        var button = (Button)card.FindName("ReadButton");
        var clear = (Button)card.FindName("ClearButton");
        Assert.Equal("清除本回合敌人录入", clear.ToolTip);
        var text = (TextBlock)card.FindName("SummaryText");
        model.RoundEnemies = new(2, []);
        window.UpdateLayout();
        Assert.True(button.IsEnabled);
        button.Command.Execute(null);
        window.UpdateLayout();
        Assert.False(clear.IsEnabled);
        model.RoundEnemies = new RoundEnemyInfo(2, []) { IsReading = true, Hint = "正在识别小怪，请保持游戏窗口可见。" };
        pending!.SetResult();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.Contains("正在识别", text.Text);
        Assert.False(button.IsEnabled);
        Assert.False(clear.IsEnabled);
        model.RoundEnemies = new(2, ["猎狗pro"]);
        Assert.Equal("第 2 回合 · 猎狗pro", text.Text);
        model.RoundEnemies = new(14, ["宿主重装士兵", "堂皇", "“余音”"]) { Leaders = ["假想敌：管"] };
        Assert.Contains("领袖 · 假想敌：管", text.Text);
        model.RoundEnemies = new(3, ["宿主士兵", "步兵"])
        {
            Bounties = ["磨砻"], IsPartial = true, Hint = "尚未确认到底，向下滚动可继续补录。"
        };
        foreach (var scale in new[] { 1d, 1.25 })
        {
            window.Width = 280 * scale;
            deploy.LayoutTransform = new ScaleTransform(scale, scale);
            window.UpdateLayout();
            Assert.Contains("悬赏 · 磨砻", text.Text);
            Assert.Contains("部分识别", text.Text);
            Assert.True(button.IsVisible);
            var bounds = button.TransformToAncestor(card).TransformBounds(new Rect(button.RenderSize));
            Assert.True(bounds.Right <= card.ActualWidth + 1);
            var clearBounds = clear.TransformToAncestor(card).TransformBounds(new Rect(clear.RenderSize));
            Assert.True(clear.IsEnabled && clear.IsVisible);
            Assert.Equal(new Size(24, 24), clearBounds.Size);
            Assert.InRange(clearBounds.Left - bounds.Right, 3, 5);
            Assert.True(clearBounds.Right <= card.ActualWidth + 1);
            var header = (Border)deploy.FindName("MapHeaderCard");
            var modes = (ListBox)deploy.FindName("ModeList");
            Assert.True(header.TranslatePoint(new Point(0, header.ActualHeight), deploy).Y <= modes.TranslatePoint(new Point(), deploy).Y);
            Assert.True(modes.TranslatePoint(new Point(0, modes.ActualHeight), deploy).Y <= deploy.BoardCard.TranslatePoint(new Point(), deploy).Y);
            Assert.True(deploy.BoardCard.TranslatePoint(new Point(0, deploy.BoardCard.ActualHeight), deploy).Y <= card.TranslatePoint(new Point(), deploy).Y);
            Assert.True(text.IsVisible);
            card.BringIntoView();
            window.UpdateLayout();
            var size = new Rect(deploy.RenderSize);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawRectangle((Brush)deploy.FindResource("PanelBackgroundBrush"), null, size);
                dc.DrawRectangle(new VisualBrush(deploy), null, size);
            }
            var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(TestOutput.Directory, $"round-enemy-map-Closure-{night}-{scale}.png"));
            encoder.Save(stream);
        }
        clear.Command.Execute(null);
        window.UpdateLayout();
        Assert.Equal("第 3 回合 · 待确认，可点击「识别小怪」", text.Text);
        Assert.True(button.IsEnabled);
        Assert.Equal(1, clicks);
        Assert.Equal(1, clears);
        deploy.SetRoundRouteContext(new(3, 0, 0, false, "规程等级7", true), new(3, ["源石虫"]));
        deploy.PreviewRound(4);
        window.UpdateLayout();
        Assert.True(card.PreviewFallback.IsVisible);
        Assert.Equal("暂无该回合的敌人名单", card.PreviewFallback.Text);
        Assert.False(text.IsVisible);
        deploy.PreviewRound(3);
        window.UpdateLayout();
        Assert.True(text.IsVisible && button.IsVisible);
        window.Close();
    }

    internal static void Verify(bool night)
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var source = GarrisonRoundRoutesTests.DataDirectory;
        var board = GarrisonBoardStore.LoadAsync(source).GetAwaiter().GetResult();
        var store = GarrisonRoundRouteStore.LoadAsync(source).GetAwaiter().GetResult();
        var deploy = new DeployView();
        var actualOps = new JsonDataStore(source).LoadOperatorsAsync().GetAwaiter().GetResult().GroupBy(o=>o.Name).ToDictionary(g=>g.Key,g=>g.First());
        deploy.Initialize(actualOps, [], board, new TrackingViewModel(),
            new SettingsManager(Path.Combine(Path.GetTempPath(), $"round-routes-{Guid.NewGuid():N}")),
            new DeployPoolState { ManualMap = "desert_crates" }, false, store);
        var panel = (Brush)deploy.FindResource("PanelBackgroundBrush");
        var surface = new Border { Background = panel, Child = deploy };
        var host = new Window { Content = surface, Width = 294, Height = 520, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Left = -20000, Top = -20000 };
        host.Show();
        var canvas = (Canvas)deploy.FindName("BoardCanvas");
        var status = (TextBlock)deploy.FindName("RoundRouteStatus");
        var card = (Border)deploy.FindName("BoardCard");
        var help = (Border)deploy.FindName("BoardHelp");
        var hud = new ShopEconomy(1, 4, 5, false, "规程等级7", true);
        var roster = new RoundEnemyInfo(1, ["源石虫", "普通囚犯"]);
        GarrisonRoundRoute[] Lines() => canvas.Children.OfType<Polyline>().Select(line => line.Tag)
            .OfType<GarrisonRoundRoute>().ToArray();

        deploy.SetRoundRouteContext(hud, null);
        Assert.Contains("等待敌人名单", status.Text);
        Assert.NotEmpty(Lines());
        Assert.All(Lines(), line => Assert.True(line.Candidate));
        Save("pending");

        var mismatch = new RoundEnemyInfo(1, ["误读"]);
        deploy.RoundEnemyPanel.DataContext = new EnemyViewModel { RoundEnemies = mismatch };
        deploy.SetRoundRouteContext(hud, mismatch);
        host.UpdateLayout();
        Assert.True(deploy.RoundEnemyPanel.SummaryText.IsVisible);
        Assert.Contains("误读", deploy.RoundEnemyPanel.SummaryText.Text);
        Assert.False(deploy.RoundEnemyPanel.RouteDetails.IsVisible);
        Assert.Contains("名单未匹配", status.Text);
        Assert.NotEmpty(Lines());
        Assert.All(canvas.Children.OfType<Polyline>(), line => Assert.NotEmpty(line.StrokeDashArray));
        Save("unmatched");

        var knownMismatch = new RoundEnemyInfo(1, ["妖怪MKII"]);
        deploy.RoundEnemyPanel.DataContext = new EnemyViewModel { RoundEnemies = knownMismatch };
        deploy.SetRoundRouteContext(hud, knownMismatch);
        host.UpdateLayout();
        Assert.Equal("妖怪MKII", Assert.Single(deploy.RoundEnemyPanel.UnroutedEnemies.Children.OfType<Border>()).ToolTip);
        Assert.False(deploy.RoundEnemyPanel.SummaryText.IsVisible);

        deploy.RoundEnemyPanel.DataContext = new EnemyViewModel { RoundEnemies = roster };
        deploy.SetRoundRouteContext(hud, roster with { IsPartial = true });
        Assert.False(Assert.Single(Lines()).Candidate);
        Assert.Contains("按怪组推算，名单待补全", status.Text);
        Save("inferred");

        deploy.SetRoundRouteContext(hud, roster);
        var confirmed = Assert.Single(Lines());
        Assert.Equal("第 1 回合 · 下路地面路线", status.Text);
        Assert.False(confirmed.Candidate);
        var rendered = Assert.Single(canvas.Children.OfType<Polyline>());
        deploy.SetRoundRouteContext(hud with { Money = 3 }, new RoundEnemyInfo(1, roster.Names.ToArray()));
        Assert.Same(rendered, Assert.Single(canvas.Children.OfType<Polyline>()));
        Save("confirmed");

        deploy.SetRoundRouteContext(hud, new RoundEnemyInfo(1, []));
        Assert.Contains("等待敌人名单", status.Text);
        Assert.All(Lines(), line => Assert.True(line.Candidate));
        deploy.SetRoundRouteContext(hud, roster);
        Assert.False(Assert.Single(Lines()).Candidate);

        deploy.SetRoundRouteContext(hud with { Round = 2 }, roster);
        Assert.Contains("等待敌人名单", status.Text);
        Assert.NotEmpty(Lines());
        Assert.DoesNotContain(rendered, canvas.Children.OfType<Polyline>());
        Assert.All(Lines(), line => Assert.True(line.Candidate));
        Save("next-round");

        var express = hud with { Round = 9, Mode = "极速模拟" };
        var wave = new RoundEnemyInfo(9, ["深池侦察队长", "山海众秘使"]);
        var details = deploy.RoundEnemyPanel.RouteDetails;
        deploy.SetRoundRouteContext(express, wave);
        Assert.Equal("战区 · 25 只", Assert.Single(Descendants<TextBlock>(Assert.Single(details.Children.OfType<DockPanel>()))).Text);
        var bossLine = Assert.Single(canvas.Children.OfType<Polyline>(), line =>
            line.Tag is GarrisonRoundRoute r && r.Sources.Any(s => s.Route == "routes/9"));
        Assert.True(bossLine.StrokeDashArray is null or { Count: 0 });
        Assert.Equal(27, bossLine.Points.Count);
        Assert.Equal(bossLine.Points[13], bossLine.Points[15]);
        deploy.SetRoundRouteContext(express with { IsPreparation = false }, wave);
        Assert.Contains(bossLine, canvas.Children.OfType<Polyline>());
        Save("express-boss");
        deploy.SetRoundRouteContext(express, wave with { Leaders = ["矩兽"] });
        Assert.All(Lines(), line => Assert.False(line.Candidate));
        deploy.SetRoundRouteContext(express, new RoundEnemyInfo(9, ["山海众秘使"]) { Leaders = ["矩兽"] });
        var stageHeader = Assert.Single(details.Children.OfType<DockPanel>());
        var title = Assert.IsType<TextBlock>(Assert.Single(stageHeader.Children.OfType<Viewbox>()).Child);
        Assert.Contains("候选", title.Text);
        Assert.Equal("展开 ▾", Assert.Single(stageHeader.Children.OfType<Button>()).Content);
        Assert.All(details.Children.OfType<Border>(), r => Assert.Equal(Visibility.Collapsed, r.Visibility));
        Assert.All(canvas.Children.OfType<Polyline>(), line => Assert.NotEmpty(line.StrokeDashArray));

        deploy.SetRoundRouteContext(hud with { Round = 14 }, null);
        var stage = (Canvas)deploy.FindName("StageRoutesCanvas");
        var side = (Button)deploy.FindName("BossSideButton");
        Assert.Empty(stage.Children);
        Assert.NotEmpty(canvas.Children.OfType<Polyline>());
        Assert.All(canvas.Children.OfType<Polyline>(), line => Assert.NotEmpty(line.StrokeDashArray));
        Assert.Equal(Visibility.Collapsed, side.Visibility);
        Assert.Equal(9 * 23, canvas.Width);
        deploy.SetRoundRouteContext(hud with { Round = 14 }, new RoundEnemyInfo(14, []) { Leaders = ["假想敌：胄"], IsPartial = true });
        Assert.True(canvas.Children.Count > 54);
        Assert.Contains("routes/", status.ToolTip.ToString());
        Save("boss");
        deploy.SetRoundRouteContext(hud with { Round = 14, Mode = "标准模拟" },
            new RoundEnemyInfo(14, []) { Leaders = ["假想敌：胄"], IsPartial = true });
        side.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("右侧战区", (string)side.Content);
        Assert.Contains(canvas.Children.OfType<Polyline>(), route => route.Points[^1].X > canvas.Width * .8);
        Assert.Contains(Lines().SelectMany(line => line.Sources), source => !source.Level.EndsWith("_s", StringComparison.Ordinal));
        Save("boss-right");

        var helpTip = (ToolTip)help.ToolTip;
        var helpText = (TextBlock)helpTip.Content;
        Assert.Contains("出售干员", helpText.Text);
        Assert.Contains("标记推荐站位有误", helpText.Text);
        SaveHelp("recommendation-help");

        deploy.SetRoundRouteContext(hud,roster);
        var modes = (ListBox)deploy.FindName("ModeList");
        modes.SelectedIndex = 0;
        var unknown = new FieldMark(new(2,1),2,new(100,200),[],null);
        var gravel = new FieldMark(new(7,-1),2,new(500,400),[],"砾");
        deploy.ShowLiveRoster(new("desert_crates",1,[new(unknown,1,null,null,false,false),new(gravel,2,"砾","砾",false,false),
            new(new(new(0,2),1,new(450,350),[],null),3,"陨星",null,false,false) { FromPurchaseList = true } ])
            { Observations = [new(Guid.Empty, new(new DateTimeOffset(2026,11,20,17,2,0,TimeSpan.FromHours(8)), "识别原帧", []), "desert_crates", 1, [], []) { UncertainSlots = [new(3,1)] }] });
        Assert.Contains(canvas.Children.OfType<Border>(), tile => tile.ToolTip?.ToString() == "B6 · 占用待确认");
        Assert.Equal("上次识别：第 1 回合 17:02", ((TextBlock)deploy.FindName("LastFieldRead")).Text);
        Assert.Null(deploy.FindName("AutomaticFieldToggle"));
        Assert.Equal("识别阵容", deploy.ReadFieldButton.Content);
        Assert.Equal("▾", deploy.ReadFieldOptions.Content);
        Assert.False(((ListBox)deploy.FindName("FieldCountList")).IsEnabled);
        var bench = (System.Windows.Controls.Primitives.UniformGrid)deploy.FindName("BenchRow");
        Assert.Equal(10,bench.Children.Count);
        Assert.Contains(((Border)bench.Children[7]).ContextMenu.Items.OfType<MenuItem>(),
            item => Equals(item.Header, "忽略（召唤物/非干员）"));
        Assert.Contains("忽略（召唤物/非干员）", helpText.Text);
        SaveHelp("live-help");
        Assert.Contains("右起第3席",((Border)bench.Children[7]).ToolTip.ToString());
        Assert.Contains("购买与棋子外观匹配",((Border)bench.Children[7]).ToolTip.ToString());
        Assert.Contains(canvas.Children.OfType<Border>(), t => t.ToolTip?.ToString()?.Contains("购买名单唯一匹配") == true);
        Assert.Contains(canvas.Children.OfType<Border>(),t=>t.ToolTip?.ToString()?.Contains("身份待确认")==true);
        Assert.True(((Button)deploy.FindName("ReadFieldButton")).IsEnabled);
        Save("live-field");
        var hint=new FieldMemoryLocation(7,"星极",new(2,2));
        deploy.ShowLiveRoster(new("desert_crates",9,[new LiveUnit(unknown,20,null,null,false,false){Suggestion=hint}])
            {Unlocated=[hint]});
        var grid=(System.Windows.Controls.Primitives.UniformGrid)deploy.FindName("OperatorGrid");
        var row=(DockPanel)((Border)grid.Children[0]).Child;
        var button=((StackPanel)row.Children[^1]).Children.OfType<Button>().Single();
        Assert.Equal("确认星极",button.Content);
        var pending=((WrapPanel)deploy.FindName("ChecksRow")).Children.OfType<TextBlock>()
            .Single(t=>t.Text.Contains("上次 C5"));
        Assert.Contains(pending.ContextMenu.Items.OfType<MenuItem>(),item=>Equals(item.Header,"出售干员"));
        ((Border)grid.Children[0]).BringIntoView();
        host.UpdateLayout();
        Assert.InRange(button.TranslatePoint(new Point(),surface).Y,0,surface.ActualHeight-button.ActualHeight);
        Save("memory");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("候选已变化",((TextBlock)deploy.FindName("LiveMessage")).Text);
        ((Button)deploy.FindName("ReadFieldButton")).BringIntoView();
        Save("manual-field-options");
        deploy.ShowLiveRoster(new("desert_crates",1,[
            new(new(new(0,3),1,new(450,350),[],"地灵"),8,"地灵",null,false,false),
            new LiveUnit(new(new(1,3),1,new(520,350),[],null),9,"艾丝黛尔",null,false,false) { FromPurchaseList = true }
        ]));
        var inferredTile = Assert.Single(canvas.Children.OfType<Border>(), t => t.ToolTip?.ToString()?.Contains("购买名单唯一匹配") == true);
        var tip = new ToolTip { Content = inferredTile.ToolTip, Style = (Style)deploy.FindResource(typeof(ToolTip)) };
        // ToolTips live in a separate popup. Composite its rendered pixels over the real board.
        tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        tip.Arrange(new Rect(tip.DesiredSize));
        tip.UpdateLayout();
        var popup = new System.Windows.Shapes.Rectangle { Width = tip.ActualWidth, Height = tip.ActualHeight, Fill = new VisualBrush(tip) };
        Canvas.SetLeft(popup, 2);
        Canvas.SetTop(popup, 36);
        canvas.Children.Add(popup);
        Save("live-identity");
        canvas.Children.Remove(popup);
        modes.SelectedIndex = 2;
        Assert.True(((ListBox)deploy.FindName("FieldCountList")).IsEnabled);
        Assert.DoesNotContain(canvas.Children.OfType<Border>(),t=>t.ToolTip?.ToString()?.Contains("身份待确认")==true);

        var text = ((SolidColorBrush)status.Foreground).Color;
        var cardColor = ((SolidColorBrush)card.Background).Color;
        var panelColor = ((SolidColorBrush)panel).Color;
        double alpha = cardColor.A / 255d;
        var background = Color.FromRgb(
            (byte)Math.Round(cardColor.R * alpha + panelColor.R * (1 - alpha)),
            (byte)Math.Round(cardColor.G * alpha + panelColor.G * (1 - alpha)),
            (byte)Math.Round(cardColor.B * alpha + panelColor.B * (1 - alpha)));
        double a = Luminance(text), b = Luminance(background);
        double ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        Assert.True(ratio >= 4.5, $"Route label contrast is {ratio:F2}");
        File.WriteAllText(Path.Combine(TestOutput.Directory, $"contrast-round-routes-Closure-{night}.json"),
            JsonSerializer.Serialize(new { RouteStatus = ratio }));

        void Save(string label, ToolTip? popup = null)
        {
            foreach (var scale in new[] { 1d, 1.25 })
            {
                deploy.LayoutTransform = new ScaleTransform(scale, scale);
                host.Width = 294 * scale;
                host.Height = 520 * scale;
                host.UpdateLayout();
                var caption = (WrapPanel)deploy.FindName("MapCaption");
                var sourceText = (TextBlock)deploy.FindName("MapSourceText");
                if (caption.IsVisible)
                    Assert.InRange(sourceText.TranslatePoint(new Point(sourceText.ActualWidth, 0), caption).X, 0, caption.ActualWidth + 1);
                var image = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(surface);
                if (popup != null)
                {
                    var visual = new DrawingVisual();
                    using (var context = visual.RenderOpen())
                    {
                        var anchor = help.TranslatePoint(new Point(0, help.ActualHeight + 3), surface);
                        var size = new Size(popup.ActualWidth * scale, popup.ActualHeight * scale);
                        var left = Math.Clamp(anchor.X, 3, surface.ActualWidth - size.Width - 3);
                        context.DrawRectangle(new VisualBrush(popup), null, new Rect(new Point(left, anchor.Y), size));
                    }
                    image.Render(visual);
                }
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(TestOutput.Directory, $"round-routes-Closure-{night}-{label}-{scale}.png"));
                encoder.Save(file);
            }
        }

        void SaveHelp(string label)
        {
            helpTip.Style = (Style)deploy.FindResource(typeof(ToolTip));
            helpTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            helpTip.Arrange(new Rect(helpTip.DesiredSize));
            helpTip.UpdateLayout();
            Save(label, helpTip);

            var foreground = ((SolidColorBrush)helpText.Foreground).Color;
            var underlay = Composite(((SolidColorBrush)card.Background).Color, ((SolidColorBrush)panel).Color);
            var background = Composite(((SolidColorBrush)helpTip.Background).Color, underlay);
            var badgeText = ((SolidColorBrush)((TextBlock)help.Child).Foreground).Color;
            var badgeColor = Composite(((SolidColorBrush)help.Background).Color, underlay);
            double popupContrast = Contrast(foreground, background), badgeContrast = Contrast(badgeText, badgeColor);
            Assert.True(popupContrast >= 4.5 && badgeContrast >= 4.5);
            File.WriteAllText(Path.Combine(TestOutput.Directory, $"contrast-{label}-Closure-{night}.json"),
                JsonSerializer.Serialize(new { Tooltip = popupContrast, Badge = badgeContrast }));
        }

    }

    private static Color Composite(Color ink, Color paper)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round((a * ink.A + b * (255 - ink.A)) / 255d);
        return Color.FromRgb(Mix(ink.R, paper.R), Mix(ink.G, paper.G), Mix(ink.B, paper.B));
    }

    private static double Contrast(Color text, Color background)
    {
        double a = Luminance(text), b = Luminance(background);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static double Luminance(Color c)
    {
        static double Linear(byte value) => value / 255d <= .04045 ? value / 255d / 12.92
            : Math.Pow((value / 255d + .055) / 1.055, 2.4);
        return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
    }
}
