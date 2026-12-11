using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using Path = System.IO.Path;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Theory]
    [InlineData(false, 1.0)]
    [InlineData(false, 1.5)]
    [InlineData(true, 1.0)]
    [InlineData(true, 1.5)]
    public Task OverlayOptionsKeepTwoRowsAcrossHints(bool night, double scale) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var maps = GarrisonBoardStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")).GetAwaiter().GetResult()!;
        var snow = maps.Find("snow")!;
        var view = new DeployView { LayoutTransform = new ScaleTransform(scale, scale) };
        view.Initialize(new Dictionary<string, Operator>(), [], maps, new TrackingViewModel(),
            new SettingsManager(Path.Combine(Path.GetTempPath(), $"overlay-options-{Guid.NewGuid():N}")),
            new DeployPoolState { ManualMap = "snow" }, false);
        var root = new Border { Child = view };
        root.SetResourceReference(Border.BackgroundProperty, "PanelBackgroundBrush");
        var host = new Window { Content = root, Width = 330 * scale, Height = 620 * scale, Opacity = 0,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, WindowStyle = WindowStyle.None };
        host.Show();
        var footer = (Border)view.FindName("MapFooter");
        var placements = (CheckBox)view.FindName("InGameToggle");
        var routes = (CheckBox)view.FindName("EnemyRouteToggle");
        var hint = (TextBlock)view.FindName("InGameHint");
        var plan = typeof(DeployView).GetField("_plan", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var output = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "overlay-options")).FullName;

        view.UpdateLayout();
        double height = footer.ActualHeight, routeTop = routes.TranslatePoint(new Point(), footer).Y;
        Capture("off", "格子 · 名字 · 朝向");
        placements.IsChecked = true;
        Capture("waiting-board", "等待己方棋盘");
        view.SetRecognizedBoard(new(snow, BoardCamera.Expanded, 1, 10));
        Capture("waiting-plan", "等待推荐站位");
        SetPlan(maps.Find("palace")!);
        Capture("wrong-map", "等待方案对应的地图");
        SetPlan(snow);
        Capture("matched", "格子 · 名字 · 朝向");
        host.Close();

        void SetPlan(GarrisonMap map)
        {
            plan.SetValue(view, new PlacementPlan
            {
                Map = map, Placed = [new("泡泡", new(2, 1), Facing.Right, PlacementRole.Tank, false, [], "泡泡")],
                Bench = [], ActiveCovenants = [], Checks = []
            });
            view.SetRecognizedBoard(new(snow, BoardCamera.Expanded, 1, 10));
        }

        void Capture(string state, string text)
        {
            view.UpdateLayout();
            Assert.Equal(text, hint.Text);
            Assert.InRange(Math.Abs(footer.ActualHeight - height), 0, .1);
            Assert.InRange(Math.Abs(routes.TranslatePoint(new Point(), footer).Y - routeTop), 0, .1);
            Assert.True(routeTop >= placements.TranslatePoint(new Point(), footer).Y + placements.ActualHeight);
            var glyphs = new FormattedText(text, System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                FlowDirection.LeftToRight, new Typeface(hint.FontFamily, hint.FontStyle, hint.FontWeight, hint.FontStretch),
                hint.FontSize, hint.Foreground, VisualTreeHelper.GetDpi(hint).PixelsPerDip);
            Assert.True(hint.ActualWidth >= glyphs.Width, $"Hint clipped at {scale}: {hint.ActualWidth:F1} < {glyphs.Width:F1}");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, $"{night}-{scale * 100:F0}-{state}.png"));
            png.Save(file);
        }
    }, $"{nameof(OverlayOptionsKeepTwoRowsAcrossHints)}-{night}-{scale}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ManualMapFollowsRecognitionOnlyAfterNewRunOrDifferentExplicitRead(bool newRun)
        => ui.RunAsync(() =>
        {
            var data = Path.Combine(AppContext.BaseDirectory, "data");
            var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
            var settings = new SettingsManager(Path.Combine(Path.GetTempPath(), $"map-auto-{Guid.NewGuid():N}"));
            var state = new DeployPoolState { ManualMap = "desert_crates" };
            settings.SaveDeployPoolAsync(state).GetAwaiter().GetResult();
            var view = new DeployView();
            view.Initialize(new Dictionary<string, Operator>(), [], maps, new TrackingViewModel(), settings, state, false);
            var follow = (Button)view.FindName("FollowRecognitionButton");
            var label = (TextBlock)view.FindName("MapName");
            var source = (TextBlock)view.FindName("MapSourceText");
            var snow = maps.Find("snow")!;
            var desert = maps.Find("desert_crates")!;

            view.SetRecognizedBoard(new(snow, BoardCamera.Expanded, 1, 1));
            view.ShowLiveRoster(new("snow", 1, []));
            view.ShowLiveRoster(new("desert_crates", 1, []), explicitRead: true);
            Assert.Equal("desert_crates", state.ManualMap);
            Assert.Equal(Visibility.Visible, follow.Visibility);
            Assert.Equal(desert.Name, label.Text);
            if (newRun)
            {
                view.StartNewRunAsync().GetAwaiter().GetResult();
                view.SetRecognizedBoard(new(snow, BoardCamera.Expanded, 1, 1));
            }
            else
            {
                view.SetRecognizedBoard(new(desert, BoardCamera.Expanded, 1, 1));
                view.ShowLiveRoster(new("snow", 1, []), explicitRead: true);
            }

            Assert.Null(state.ManualMap);
            Assert.Equal(Visibility.Collapsed, follow.Visibility);
            Assert.Equal(snow.Name, label.Text);
            Assert.Equal("自动识别地图", source.Text);
            // Wait for the in-flight save before opening the file it atomically replaces.
            var saveLock = (SemaphoreSlim)typeof(SettingsManager).GetField("_deployPoolLock",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(settings)!;
            Assert.True(saveLock.Wait(TimeSpan.FromSeconds(2)));
            saveLock.Release();
            Assert.Null(settings.LoadDeployPoolAsync().GetAwaiter().GetResult().ManualMap);
        }, nameof(ManualMapFollowsRecognitionOnlyAfterNewRunOrDifferentExplicitRead));

    [Trait("Category", "LocalScreenshot")]
    [Theory]
    [InlineData(false, 400)]
    [InlineData(true, 280)]
    public Task MapPivotActionsOnRecordedBoard(bool night, int width) => ui.RunAsync(() =>
    {
        var context = SynchronizationContext.Current;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var operators = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var (bonds, equipmentMap) = store.LoadCovenantsAsync().GetAwaiter().GetResult();
        var calc = new CovenantCalculator(operators, bonds, equipmentMap);
        var ops = operators.ToDictionary(o => o.Name);
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var boardFrames = Path.Combine(AppContext.BaseDirectory, "TestData", "Board");
        var frame = File.ReadAllBytes(Path.Combine(boardFrames, "short-field-r10.png"));
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        int captures = 0;
        var saved = new System.Collections.Concurrent.ConcurrentQueue<RecognitionSample>();
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            SaveFieldReview = (_, sample) => saved.Enqueue(sample),
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
            FieldTiers = ops.ToDictionary(p => p.Key, p => p.Value.Tier)
        };
        var tmp = Path.Combine(Path.GetTempPath(), "map-pivot-" + Guid.NewGuid().ToString("N"));
        var tracking = new TrackingViewModel { ManualTerminalLevel = 4 };
        var bans = new BanViewModel();
        var planner = new LineupPlannerViewModel(new(operators, bonds), operators, bans, calc.EquipmentRules);
        planner.SetBossContext("假想敌：茧", 20);
        var library = new LineupViewModel(new LineupStore(Path.Combine(tmp, "lineups"), calc.EquipmentRules), calc);
        Lineup Team(string name, params string[] members) => new() { Name = name, Slots = members.Select(n => new LineupSlot { OperatorName = n }).ToList() };
        var old = Team("原阵容", "夜莺", "山");
        var next = Team("抓牌转型", "蛇屠箱", "灰喉", "华法琳", "维伊");
        library.LoadLineups([old, next]);
        tracking.TrackLineup(old);
        var holdings = new DeployPoolState();
        holdings.SetCount("灰喉", 1);
        holdings.SetElite("灰喉", true);
        var host = new SidePanelWindow(new OperatorBrowseViewModel(), new EquipmentBrowseViewModel(), tracking,
            new GameStateViewModel(), bans, new EnemyViewModel(), library, new LineupShareService(calc.EquipmentRules, tmp),
            operators, [], [], new SettingsManager(tmp), GameShopTheme.Closure,
            new SidePanelPositionSettings { FreeMovement = true }, covenants: bonds)
            { Width = width, Height = 1000, ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000 };
        var trackingView = (TrackingView)host.FindName("TrackingView");
        var view = trackingView.DeployPage;
        view.Initialize(ops, bonds, maps, tracking, new SettingsManager(tmp), holdings, false);
        view.ConnectMapPlanner(planner, library);
        view.ConnectLiveField(scanner);
        T Get<T>(string n) where T : FrameworkElement => (T)view.FindName(n);
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        void Until(Func<bool> check)
        {
            var timer = Stopwatch.StartNew();
            while (!check() && timer.Elapsed < TimeSpan.FromSeconds(15)) { Pump(); Thread.Sleep(5); }
            Assert.True(check());
        }
        void Click(string name)
        {
            var button = Get<Button>(name);
            Assert.True(button.IsVisible && button.IsEnabled, name);
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            Pump();
        }
        void Save(string page)
        {
            var transition = Stopwatch.StartNew();
            while (transition.ElapsedMilliseconds < 350) { Pump(); Thread.Sleep(10); }
            view.UpdateLayout();
            var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(TestOutput.Directory, $"map-pivot-{page}-{width}-{night}.png"));
            png.Save(file);
        }
        try
        {
            ThemeManager.Apply(GameShopTheme.Closure, night);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            host.Show(); Pump();
            ((TabControl)host.FindName("MainTabs")).SelectedIndex = 1;
            ((ListBox)trackingView.FindName("TrackingPageList")).SelectedIndex = 2; Pump();
            var timer = Stopwatch.StartNew();
            Task.Run(() => scanner.ReadLiveFieldAsync(ownBoard: true)).GetAwaiter().GetResult(); Pump();
            Get<ListBox>("ModeList").SelectedIndex = 0; Pump();
            Click("MapGuideButton");
            var guide = Application.Current.Windows.OfType<TrackingGuideWindow>().Single();
            ((TextBox)guide.FindName("Notes")).Text = "先保留过渡前排";
            Assert.True(host.IsEnabled && guide.IsVisible);
            var captured = scanner.LiveRoster;
            var place = captured.Observations[^1].Readings.Keys.First(s => !s.Bench && captured.Units.All(u => u.Mark.Slot != s));
            var canvas = Get<Canvas>("BoardCanvas");
            void Tap(FieldSlot slot)
            {
                var rect = canvas.Children.OfType<Rectangle>().Single(r => Equals(r.Tag, slot));
                rect.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                Pump();
            }
            Tap(place);
            var options = Get<WrapPanel>("CorrectionChoices");
            var emptyChoices = options.Children.OfType<Button>().Select(b => (string)b.Content).ToArray();
            var grey = options.Children.OfType<Button>().Single(b => Equals(b.Content, "灰喉"));
            grey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Assert.Contains("定位到", Get<Button>("ConfirmCorrectionButton").Content.ToString());
            Save("locate");
            if (night)
            {
                Task.Run(() => scanner.ReadLiveFieldAsync(ownBoard: true)).GetAwaiter().GetResult();
                Pump();
            }
            Click("ConfirmCorrectionButton");
            Until(() => saved.Count == 1);
            var empty = saved.First();
            Assert.Same(captured.Observations[^1].Frame, Assert.Single(empty.Frames));
            Assert.Equal(1, empty.InputFrame);
            Assert.Equal(emptyChoices, empty.Correction!.Candidates);
            Assert.Equal((place.ToString(), "空格补记·快捷确认", "灰喉"), (empty.Correction.Slot, empty.Correction.Entry, empty.Correction.Chosen));
            var evidenceDir = Path.Combine(tmp, "correction-case");
            FieldFeedback.Save(evidenceDir,empty.Game!.Value,empty);
            var loaded = Assert.Single(Assert.Single(FieldFeedback.LoadGames(evidenceDir)).GameRecords);
            Assert.Equal(emptyChoices, loaded.Correction!.Candidates);
            Assert.Equal(frame, Assert.Single(loaded.Frames).Image);
            Assert.Equal("灰喉", scanner.LiveRoster.Units.Single(u => u.Mark.Slot == place).Name);
            Assert.Equal(1, holdings.CountOf("灰喉"));
            Assert.True(holdings.IsElite("灰喉"));
            Assert.False(scanner.PlaceMissedUnit(captured, place, "夜莺"));
            var snake = scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "D7");
            Assert.Equal("蛇屠箱", snake.Name);
            var pending = scanner.LiveRoster.Units.Single(u => u.Mark.Slot == new FieldSlot(5, -1));
            Assert.Null(pending.Name);
            var seat = Get<System.Windows.Controls.Primitives.UniformGrid>("BenchRow").Children[pending.Mark.Slot.Col];
            seat.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            const string quickChoice = "波登可";
            Until(() => options.Children.OfType<Button>().Any(b => Equals(b.Content, quickChoice)));
            options.Children.OfType<Button>().Single(b => Equals(b.Content, quickChoice)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Save("review");
            var reviewChoices = options.Children.OfType<Button>().Select(b => (string)b.Content).ToArray();
            if (night)
            {
                host.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    var picker = host.OwnedWindows.OfType<OperatorPickerWindow>().Single();
                    try
                    {
                        var filters = (OperatorBrowseViewModel)picker.DataContext;
                        filters.TierChips.Single(c => c.Value == ops["蛇屠箱"].Tier.ToString()).IsSelected = true;
                        filters.SearchText = "蛇屠箱";
                        picker.UpdateLayout();
                        var list = (ListBox)picker.FindName("OperatorsList");
                        var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.Items.Cast<Operator>().Single(op => op.Name == "蛇屠箱"));
                        OperatorPickerTests.RaiseMouse(row, Mouse.PreviewMouseDownEvent);
                        OperatorPickerTests.RaiseMouse(row, Mouse.MouseUpEvent);
                    }
                    finally { if (picker.IsVisible) picker.Close(); }
                });
                Click("PickCorrectionButton");
                Assert.Single(saved);
            }
            Click("ConfirmCorrectionButton");
            Until(() => saved.Count == 2);
            var review = saved.Last().Correction!;
            Assert.Equal(reviewChoices, review.Candidates);
            var chosen = night ? "蛇屠箱" : quickChoice;
            Assert.Equal(("整备区右起第5席", night ? "地图复核·选其他干员" : "地图复核·快捷确认", chosen), (review.Slot, review.Entry, review.Chosen));
            Assert.Equal(chosen, scanner.LiveRoster.Units.Single(u => u.Mark.Slot == pending.Mark.Slot).Name);
            Assert.Equal(night ? 2 : 1, holdings.CountOf(chosen));
            Tap(snake.Mark.Slot);
            Assert.Empty(options.Children.OfType<Button>());
            Assert.Contains("蛇屠箱", Get<Button>("ConfirmCorrectionButton").Content.ToString());
            Click("LeaveCorrectionButton");
            var nextSlot = captured.Observations[^1].Readings.Keys.First(s => !s.Bench && scanner.LiveRoster.Units.All(u => u.Mark.Slot != s));
            holdings.SetCount("维伊", 1);
            Tap(nextSlot);
            var wei = options.Children.OfType<Button>().Single(b => Equals(b.Content, "维伊"));
            wei.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Click("CountOnlyButton");
            Assert.Equal(2, saved.Count);
            Assert.Equal(2, holdings.CountOf("维伊"));
            Assert.DoesNotContain(scanner.LiveRoster.Units, u => u.Mark.Slot == nextSlot);
            int requestedReads = night ? 2 : 1;
            Assert.Equal(requestedReads, captures);
            Get<ListBox>("ModeList").SelectedIndex = 2; Pump();
            var before = timer.ElapsedMilliseconds;
            Click("MapSwitchButton");
            var list = Get<ListBox>("PivotChoices");
            Until(() => list.Items.Count > 0);
            var searchMilliseconds = timer.ElapsedMilliseconds - before;
            Assert.Contains(list.Items.Cast<MapPivotChoice>(), c => c.Source == "规划");
            list.SelectedItem = list.Items.Cast<MapPivotChoice>().Single(c => c.Lineup.Id == next.Id);
            Pump(); Save("choices");
            var text = string.Join("\n", Get<StackPanel>("PivotDetails").Children.OfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("原阵容持有", text); Assert.Contains("灰喉", ((MapPivotChoice)list.SelectedItem).Held);
            Assert.Contains("停止提醒", text); Assert.Contains("夜莺", text);
            Click(night ? "PivotAppendButton" : "PivotReplaceButton");
            Until(() => !Get<Border>("PivotPanel").IsVisible);
            Assert.Equal(next.Id, tracking.CurrentMapLineup!.Id);
            Assert.Equal(night, tracking.IsLineupTracked(old.Id));
            Assert.Equal(2, holdings.CountOf("维伊")); Assert.True(holdings.IsElite("灰喉"));
            Assert.Equal(2, Get<ListBox>("ModeList").SelectedIndex);
            Assert.Equal(requestedReads, captures);
            Until(() => view.CurrentPlan is { } plan && plan.Placed.Any(p => p.Name == "灰喉") && plan.Placed.Any(p => p.Name == "维伊"));
            Save("switched");
            var readButton = Get<Button>("ReadFieldButton");
            Click("ReadFieldOptions");
            Assert.True(readButton.ContextMenu.IsOpen);
            Assert.Equal(requestedReads, captures);
            readButton.ContextMenu.IsOpen = false;
            // The previous frame's last pending seat was confirmed. The next capture has a fresh review at C6.
            frame = File.ReadAllBytes(Path.Combine(boardFrames, "redfloor-memory-r2.png"));
            readButton.ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "识别我的棋盘并同步"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Until(() => readButton.IsEnabled && Get<Border>("CorrectionPanel").IsVisible);
            Assert.Equal("复核 C6", Get<TextBlock>("CorrectionTitle").Text);
            Click("LeaveCorrectionButton");
            Assert.Equal(2, Get<ListBox>("ModeList").SelectedIndex);
            Task.Run(() => scanner.ReadLiveFieldAsync()).GetAwaiter().GetResult(); Pump();
            Assert.True(guide.IsVisible);
            Assert.Contains(next.Name, ((TextBlock)guide.FindName("Following")).Text);
            Assert.Equal("先保留过渡前排", ((TextBox)guide.FindName("Notes")).Text);
            var save = guide.SaveAsync(false);
            Until(() => save.IsCompleted); save.GetAwaiter().GetResult();
            Assert.Equal("先保留过渡前排", library.Lineups.Single(l => l.Id == old.Id).EditorStages!.Single(s => s.IsFinal).OperationIdea);
            Assert.Equal(next.Id, tracking.CurrentMapLineup!.Id);
            Assert.False(scanner.PlaceMissedUnit(captured, nextSlot, "灰喉"));
            Assert.False(scanner.PlaceMissedUnit(scanner.LiveRoster, nextSlot, "灰喉"));
            File.WriteAllText(Path.Combine(TestOutput.Directory, $"map-pivot-timing-{width}.txt"),
                $"candidate search and WPF rendering: {searchMilliseconds} ms; locate, count and switch: 0 additional captures");
        }
        finally { host.Close(); SynchronizationContext.SetSynchronizationContext(context); }
    }, $"map-pivot-{night}");
}
