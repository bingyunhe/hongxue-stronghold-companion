using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using Moq;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class LiveSlotCorrectionTests(WpfTestHost ui)
{
    [Theory, Trait("Category", "UI")]
    [InlineData(false, 400)]
    [InlineData(true, 280)]
    public Task ConfirmDisplayedBoardThenEditBoardAndBench(bool night, int width) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        using var field = new Field(width);
        var view = field.View;
        var bench = new FieldSlot(0, -1);
        var panel = field.Get<Border>("CorrectionPanel");
        var message = field.Get<TextBlock>("LiveMessage");
        var confirm = field.Get<Button>("ConfirmPersonalBoardButton");
        var editor = field.Get<StackPanel>("CorrectionEditor");
        var cell = field.Cell;
        var slot = new FieldSlot(cell.Col, cell.Row);
        var blocked = field.Map.AllCells().First(p => !GarrisonMap.CanDeploy(p.Type, false)).Cell;
        Assert.DoesNotContain(view.CreateBoardMenu(blocked).Items.OfType<MenuItem>(), m => Equals(m.Header, "补录干员到此格"));

        field.Tap();
        Assert.True(message.IsVisible);
        Assert.Contains("识别阵容", message.Text);
        Assert.False(panel.IsVisible);
        field.Observe(field.Frame with { Map = "palace" });
        field.Tap();
        Assert.Contains("地图不一致", message.Text);
        Assert.False(panel.IsVisible);
        field.Observe(field.Frame);
        field.Tap();
        Assert.True(message.IsVisible);
        Assert.Contains("确认", message.Text);
        Assert.True(panel.IsVisible && confirm.IsVisible && !editor.IsVisible);
        Assert.Equal("确认这是我的棋盘并补录", confirm.Content);
        Assert.False(field.Scanner.LiveRoster.Observations.Single().PersonalBoard);
        field.Save($"confirm-{night}");
        field.Click("LeaveCorrectionButton");
        Assert.False(panel.IsVisible);
        Assert.False(field.Scanner.LiveRoster.Observations.Single().PersonalBoard);

        Add(view.CreateBoardMenu(cell));
        Assert.True(confirm.IsVisible);
        field.Click("ConfirmPersonalBoardButton");
        Assert.True(field.Scanner.LiveRoster.Observations.Single().PersonalBoard);
        Assert.True(panel.IsVisible && editor.IsVisible && !confirm.IsVisible);
        Assert.Equal($"补录 {slot}", field.Get<TextBlock>("CorrectionTitle").Text);
        field.Save($"edit-{night}");
        field.Click("LeaveCorrectionButton");

        var tile = (Border)field.Get<UniformGrid>("BenchRow").Children[bench.Col];
        Add(tile.ContextMenu);
        Assert.True(editor.IsVisible);
        Assert.Equal($"补录 {bench}", field.Get<TextBlock>("CorrectionTitle").Text);
        field.Click("LeaveCorrectionButton");
        Add(view.CreateBoardMenu(field.EmptyCell));
        Assert.True(editor.IsVisible);
        Assert.Equal($"补录 {new FieldSlot(field.EmptyCell.Col, field.EmptyCell.Row)}", field.Get<TextBlock>("CorrectionTitle").Text);
        field.Get<ListBox>("ModeList").SelectedIndex = 2;
        Assert.DoesNotContain(view.CreateBoardMenu(cell).Items.OfType<MenuItem>(), i => Equals(i.Header, "补录干员到此格"));

        static void Add(ContextMenu menu)
        {
            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal("补录干员到此格", items[0].Header);
            Assert.Equal("这格识别有误", items[1].Header);
            items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
    }, $"live-slot-{night}");

    [Theory, Trait("Category", "UI")]
    [InlineData(false)]
    [InlineData(true)]
    public Task ConfirmationRejectsReplacedFrameOrChangedRound(bool nextRound) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, nextRound);
        using var field = new Field(280);
        field.Observe(field.Frame);
        field.Tap();
        var current = field.Frame;
        if (nextRound)
        {
            var economy = (ShopEconomyTracker)field.ScannerField("_economy").GetValue(field.Scanner)!;
            economy.Observe(new ShopEconomy(3, 1, 1, false, "规程等级7", true), confirmRound: true);
            Assert.Equal(3, field.Scanner.CurrentEconomy?.Round);
        }
        else
        {
            current = field.Frame with { Frame = new(DateTimeOffset.Now, "新画面", []) };
            field.Observe(current);
        }
        field.Click("ConfirmPersonalBoardButton");
        Assert.Same(current, field.Scanner.LiveRoster.Observations.Single());
        Assert.False(current.PersonalBoard);
        Assert.False(field.Get<Border>("CorrectionPanel").IsVisible);
        var message = field.Get<TextBlock>("LiveMessage");
        Assert.True(message.IsVisible);
        Assert.Contains("重新识别", message.Text);
        field.Save($"stale-{nextRound}");
    }, $"live-slot-expired-{nextRound}");

    [Fact]
    public Task PassiveChangesReachBenchBoardAndPoolWithoutManualRead() => ui.RunAsync(() =>
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        var ocr = Mock.Of<IOcrEngine>();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [])
        {
            FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier), BoardRecognizer = new(maps)
        };
        var view = new DeployView();
        var pool = new DeployPoolState { ManualMap = "desert_crates" };
        view.Initialize(operators, [], maps, new TrackingViewModel(),
            new SettingsManager(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"))), pool, false);
        view.ConnectLiveField(scanner);
        ((ListBox)view.FindName("ModeList")).SelectedIndex = 0;
        var host = new Window { Content = view, Width = 400, Height = 580, Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            void Update(params Piece[] pieces)
            {
                scanner.ApplyPassiveSnapshot(new()
                {
                    ViewOwnership = ViewOwnership.Own, RunRevision = scanner.RunRevision,
                    Round = FieldGroup<RoundState>.Complete(new(6, 3), 1),
                    Roster = FieldGroup<System.Collections.Immutable.ImmutableArray<Piece>>.Complete([.. pieces], 1)
                });
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            var bench = (UniformGrid)view.FindName("BenchRow");
            Update(new(38, 0), new(38, -1, [352]), new(38, -9));
            Assert.Equal(3, pool.CountOf("风絮"));
            Assert.Equal(10, bench.Children.Count);
            for (int col = 0; col < 10; col++)
            {
                var cell = Assert.IsType<Border>(bench.Children[col]);
                if (col is 0 or 8 or 9)
                    Assert.StartsWith($"整备区右起第{10 - col}席 · 风絮", Assert.IsType<string>(cell.ToolTip));
                else Assert.Null(cell.Child);
            }
            Assert.Equal((ushort)352, Assert.Single(scanner.LiveRoster.Units.Single(u => u.Mark.Slot.Col == 8).Equipment));
            Assert.IsType<HongxueCompanion.App.Controls.Avatar>(((Border)bench.Children[8]).Child);
            Assert.Null(view.FindName("EquipmentRack"));
            view.ApplyRecognizedPurchases(["风絮"]);
            Assert.Equal(3, pool.CountOf("风絮"));
            Update(new Piece(39, 0x50003));
            Assert.Equal(1, pool.CountOf("风絮"));
            Assert.True(pool.IsElite("风絮"));
            Assert.All(bench.Children.OfType<Border>(), b => Assert.Null(b.Child));
            var board = (Canvas)view.FindName("BoardCanvas");
            Assert.Contains(board.Children.OfType<Border>(), b => b.ToolTip?.ToString()?.Contains("A3 · 风絮 · 精锐") == true);
            Update();
            Assert.False(pool.IsOwned("风絮"));
            scanner.ApplyPassiveSnapshot(null);
            view.ApplyRecognizedPurchases(["风絮"]);
            Assert.Equal(1, pool.CountOf("风絮"));
        }
        finally { host.Close(); }
    }, nameof(PassiveChangesReachBenchBoardAndPoolWithoutManualRead));

    [Fact]
    public Task PassiveRecommendationTracksOnlyCandidateAndMapChangesWhileVisible() => ui.RunAsync(() =>
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        var ocr = Mock.Of<IOcrEngine>();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [])
        {
            FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier), BoardRecognizer = new(maps)
        };
        var view = new DeployView();
        var pool = new DeployPoolState();
        view.Initialize(operators, [], maps, new TrackingViewModel(),
            new SettingsManager(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"))), pool, true);
        view.ConnectLiveField(scanner);
        scanner.BoardChanged += view.SetRecognizedBoard;
        var mode = (ListBox)view.FindName("ModeList");
        int selected = mode.SelectedIndex;
        Assert.NotEqual(0, selected);
        var host = new Window { Content = view, Width = 400, Height = 580, Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            var timer = (DispatcherTimer)typeof(DeployView).GetField("_replanTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            void Update(string map, params Piece[] pieces)
            {
                scanner.ApplyPassiveSnapshot(new()
                {
                    MapId = map, ViewOwnership = ViewOwnership.Own, RunRevision = scanner.RunRevision,
                    Round = FieldGroup<RoundState>.Complete(new(6, 3), 1),
                    Roster = FieldGroup<System.Collections.Immutable.ImmutableArray<Piece>>.Complete([.. pieces], 1)
                });
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(selected, mode.SelectedIndex);
            }
            void WaitForPlan(PlacementPlan? old, int count)
            {
                var limit = System.Diagnostics.Stopwatch.StartNew();
                while (limit.ElapsedMilliseconds < 10000 && (ReferenceEquals(old, view.CurrentPlan) ||
                    count > 0 && view.CurrentPlan == null || timer.IsEnabled))
                    WpfTestHost.WaitPastDetailsCloseDelay();
                Assert.NotSame(old, view.CurrentPlan);
                Assert.Equal(count, view.CurrentPlan?.Placed.Count ?? 0);
            }
            Update("desert_crates", new Piece(38, 0));
            WaitForPlan(null, 1);
            var first = view.CurrentPlan;
            Assert.Equal("desert_crates", first!.Map.Id);
            Update("desert_crates", new Piece(38, -2));
            Assert.False(timer.IsEnabled);
            Assert.Same(first, view.CurrentPlan);
            Update("desert_crates", new(38, 0), new(38, -1), new(38, -2));
            WaitForPlan(first, 3);
            var bought = view.CurrentPlan;
            Update("desert_crates", new Piece(39, 0));
            WaitForPlan(bought, 1);
            Assert.True(pool.IsElite("风絮"));
            var elite = view.CurrentPlan;
            Update("desert_crates", new Piece(38, 0));
            WaitForPlan(elite, 1);
            Assert.False(pool.IsElite("风絮"));
            var normal = view.CurrentPlan;
            Update("snow", new Piece(38, 0));
            WaitForPlan(normal, 1);
            var snow = view.CurrentPlan;
            Assert.Equal("snow", snow!.Map.Id);
            view.ShowLiveRoster(new LiveRoster("city", 6, []));
            Assert.False(timer.IsEnabled);
            Assert.Same(snow, view.CurrentPlan);
            Update("snow");
            WaitForPlan(snow, 0);
            Assert.Null(view.CurrentPlan);
        }
        finally { host.Close(); }
    }, nameof(PassiveRecommendationTracksOnlyCandidateAndMapChangesWhileVisible));

    private sealed class Field : IDisposable
    {
        public DeployView View { get; } = new();
        public GarrisonMap Map { get; }
        public BoardCell Cell { get; }
        public BoardCell EmptyCell { get; }
        public FieldObservation Frame { get; }
        public OcrScannerService Scanner { get; }
        private readonly Window _host;

        public Field(int width)
        {
            var data = Path.Combine(AppContext.BaseDirectory, "data");
            var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
            Map = maps.Find("city")!;
            var ground = Map.AllCells().Where(c => c.Type == BoardCellType.Ground).Select(c => c.Cell).ToArray();
            Cell = ground[0];
            EmptyCell = ground[1];
            var engine = new Mock<IOcrEngine>().Object;
            Scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(engine, []), engine, new(), []);
            View.Initialize(new Dictionary<string, Operator>(), [], maps, new TrackingViewModel(),
                new SettingsManager(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"))),
                new DeployPoolState { ManualMap = Map.Id }, false);
            View.ConnectLiveField(Scanner);
            Get<ListBox>("ModeList").SelectedIndex = 0;
            var state = new LiveFieldState(new Dictionary<string, int>());
            state.Observe(Map.Id, 2, [], 100);
            ScannerField("_liveState").SetValue(Scanner, state);
            Frame = new FieldObservation(Scanner.OwnershipContext.Game, new(DateTimeOffset.Now, "棋盘", []),
                Map.Id, 2, state.Roster.Units, []) { RunRevision = Scanner.RunRevision, PersonalBoard = false,
                    UncertainSlots = [new(Cell.Col, Cell.Row)] };
            _host = new Window { Content = View, Width = width, Height = 780, Left = -20000, Top = -20000,
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            _host.Show();
            Pump();
        }

        public FieldInfo ScannerField(string name) =>
            Scanner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        public T Get<T>(string name) where T : FrameworkElement => (T)View.FindName(name);
        public void Observe(FieldObservation frame)
        {
            ScannerField("_fieldObservations").SetValue(Scanner, new[] { frame });
            View.ShowLiveRoster(Scanner.LiveRoster);
            Pump();
        }

        public void Tap()
        {
            var rect = Get<Canvas>("BoardCanvas").Children.OfType<Rectangle>()
                .Single(r => Equals(r.Tag, new FieldSlot(Cell.Col, Cell.Row)));
            rect.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Pump();
        }

        public void Click(string name)
        {
            var button = Get<Button>(name);
            Assert.True(button.IsVisible && button.IsEnabled, name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }

        private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        public void Save(string name)
        {
            Pump();
            View.UpdateLayout();
            var image = new RenderTargetBitmap((int)View.ActualWidth, (int)View.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(View);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.Combine(TestOutput.Directory, $"live-slot-{name}.png"));
            encoder.Save(output);
        }

        public void Dispose()
        {
            _host.Close();
            Scanner.Dispose();
        }
    }
}
