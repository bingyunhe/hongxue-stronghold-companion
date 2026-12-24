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
