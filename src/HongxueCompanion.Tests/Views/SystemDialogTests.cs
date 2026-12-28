using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class SystemDialogTests(WpfTestHost ui)
{
    [Trait("Layer", "ThemeMatrix")]
    [Fact]
    public Task UpdateAndTray() => ui.RunAsync(UpdateAndTrayTests.Verify, nameof(UpdateAndTray));

    [Trait("Layer", "ThemeMatrix")]
    [Fact]
    public Task GameConnection() => ui.RunAsync(EmulatorFixViewTests.VerifyConnectionLayout, nameof(GameConnection));

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    public Task Feedback(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => FeedbackViewTests.Verify(theme, night), $"Feedback-{theme}-{night}");

    [Fact]
    public Task FeedbackPausesOnlyItsOwnDesktopScans() => ui.RunAsync(() =>
    {
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Pc });
        var engine = Moq.Mock.Of<IOcrEngine>();
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return null; }, new GarrisonOcrStrategy(),
            new ShopReader(engine, []), engine, new(), [], getConnection: () => connection);
        foreach (bool alreadyPaused in new[] { false, true })
        {
            scanner.SetDesktopDialogVisible(alreadyPaused);
            int before = scanner.DesktopDialogEpoch;
            var dialog = new FeedbackWindow(new("环境", "日志", null))
                { Opacity = 0, ShowActivated = false, Left = -20000, Top = -20000 };
            int during = -1;
            dialog.Loaded += (_, _) =>
            {
                dialog.FeedbackTabs.SelectedIndex = 2;
                during = scanner.DesktopDialogEpoch;
                scanner.ScanAsync(true).GetAwaiter().GetResult();
                dialog.Close();
            };
            dialog.ShowFeedbackDialog(scanner);
            Assert.Equal(1, during & 1);
            Assert.Equal(0, captures);
            Assert.Equal(alreadyPaused ? before : before + 2, scanner.DesktopDialogEpoch);
        }
    }, nameof(FeedbackPausesOnlyItsOwnDesktopScans));

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task ShareLink(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => ProjectSharingViewTests.VerifyShareLinks(theme, night), $"ShareLink-{theme}-{night}");

    [Fact]
    public Task SameProcessWindowsBlockCaptureButNotGameOverlay() => ui.RunAsync(() =>
    {
        static Window Fixture() => new()
        {
            ShowActivated = false, ShowInTaskbar = false, Topmost = true, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Left = 32, Top = 32, Width = 100, Height = 80
        };
        var game = Fixture();
        var ordinary = Fixture();
        var layer = Fixture();
        var overlay = new OverlayWindow();
        try
        {
            game.Show();
            ordinary.Title = @"private-title C:\Users\private\document.txt";
            ordinary.Show();
            layer.AllowsTransparency = true;
            layer.Background = System.Windows.Media.Brushes.Transparent;
            layer.Show();
            Pump();
            var target = new WindowInteropHelper(game).Handle;
            var blocker = new WindowInteropHelper(ordinary).Handle;
            var floating = new WindowInteropHelper(layer).Handle;
            var style = User32.GetWindowLong(floating, User32.GWL_EXSTYLE);
            Assert.NotEqual(0, style & User32.WS_EX_LAYERED);
            User32.SetWindowLong(floating, User32.GWL_EXSTYLE, style | User32.WS_EX_TRANSPARENT);
            // GW_HWNDPREV walks upward from the game. Encounter the click-through layer first.
            User32.SetWindowLayer(floating, blocker);
            User32.SetWindowLayer(target, floating);
            var bounds = User32.GetClientRectScreen(target)!.Value;
            Assert.False(ScreenCaptureService.IsUncoveredGameClient(target, bounds, default, default, false, out var captureCover));
            Assert.Equal(floating, captureCover);
            Assert.True(HongxueCompanion.App.App.CanShowGameOverlay(target, bounds, target, default, default, false, out var overlayCover));
            Assert.Equal(IntPtr.Zero, overlayCover);
            Assert.True(ScreenCaptureService.IsUncoveredGameClient(target, bounds, ignoreClickThrough: true));
            Assert.False(ScreenCaptureService.IsUncoveredGameClient(target, bounds, floating, default, ignoreClickThrough: false, out var cover));
            Assert.Equal(blocker, cover);
            var buffer = new StringBuilder(256);
            Assert.True(User32.GetClassName(blocker, buffer, buffer.Capacity) > 0);
            using var process = Process.GetCurrentProcess();
            var description = $"{process.ProcessName} ({buffer})";
            Assert.Equal(description, ScreenCaptureService.DescribeCoveringWindow(cover));
            Assert.DoesNotContain("private", description);
            Assert.Equal("unknown", ScreenCaptureService.DescribeCoveringWindow(IntPtr.Zero));
            overlay.HideForGame("游戏被遮挡", cover);
            Assert.Equal($"游戏被遮挡（{description}）", overlay.CaptureSnapshot().Reason);
            ordinary.Hide();
            Assert.True(HongxueCompanion.App.App.CanShowGameOverlay(target, bounds, target, default, default, false));
            Assert.False(ScreenCaptureService.IsUncoveredGameClient(target, bounds));
            using var capture = new ScreenCaptureService();
            Assert.Null(capture.CaptureUncoveredGameClient(target));
        }
        finally { overlay.Close(); layer.Close(); ordinary.Close(); game.Close(); }
    }, nameof(SameProcessWindowsBlockCaptureButNotGameOverlay));

    [Fact]
    public Task OverlayWindowReplacesTrackedMarkersImmediately() => ui.RunAsync(() =>
    {
        var overlay = new OverlayWindow { Width = 400, Height = 300, Left = -20000, Top = -20000, Opacity = 0 };
        try
        {
            overlay.ShowForGame();
            var canvas = overlay.OverlayCanvas;
            var original = canvas.Children.Count;
            for (int i = 0; i < 10; i++)
            {
                overlay.UpdateShopItems([new() { Id = $"slot-{i}", IsTracked = true, IsTransition = i % 2 == 0 }]);
                Assert.Equal(original + 1, canvas.Children.Count);
                var marker = canvas.Children[original];
                Assert.Equal(1, marker.Opacity);
                Assert.False(marker.HasAnimatedProperties);
            }
            overlay.UpdateShopItems([]);
            Assert.Equal(original, canvas.Children.Count);
        }
        finally { overlay.Close(); }
    }, nameof(OverlayWindowReplacesTrackedMarkersImmediately));

    [Fact]
    public Task OverlaySnapshotTracksDrawnMarkersAndVisibility() => ui.RunAsync(() =>
    {
        var overlay = new OverlayWindow { Width = 400, Height = 300, Left = -20000, Top = -20000, Opacity = 0 };
        try
        {
            Assert.Equal("未连接游戏", overlay.CaptureSnapshot().Reason);
            overlay.ShowForGame();
            var map = new GarrisonMap("test", "测试", 0, new BoardCellType[2, 2],
                [[new(0, 0)], [new(0, 0), new(1, 0)]]);
            var projection = new BoardProjection([((0, 0), (0, 0)), ((2, 0), (1, 0)), ((2, 2), (1, 1)), ((0, 2), (0, 1))]);
            overlay.UpdateShopItems([new() { Id = "a", IsTracked = true }, new() { Id = "b" },
                new() { Id = "c", IsTracked = true, IsTransition = true }]);
            overlay.UpdateBoard(map, projection, false, true);
            overlay.UpdatePlacements(new()
            {
                Map = map, Placed = [new("测试", new(0, 1), Facing.Right, PlacementRole.Damage, false, [], "a")],
                Bench = [], ActiveCovenants = [], Checks = []
            });
            Pump();
            var drawn = overlay.CaptureSnapshot();
            Assert.True(drawn.IsVisible && drawn.Topmost);
            Assert.Equal("正常显示", drawn.Reason);
            Assert.Equal((1, 1, 1), (drawn.ShopMarkers, drawn.Placements, drawn.Routes));
            overlay.UpdateBoard(map, projection, false, false);
            Assert.Equal(0, overlay.CaptureSnapshot().Routes);
            overlay.UpdateBoard(null, null, false, true);
            overlay.UpdateShopItems([]);
            overlay.HideForGame("游戏最小化");
            var hidden = overlay.CaptureSnapshot();
            Assert.False(hidden.IsVisible);
            Assert.Equal("游戏最小化", hidden.Reason);
            Assert.Equal((0, 0, 0), (hidden.ShopMarkers, hidden.Placements, hidden.Routes));
            overlay.InformationCaptureActive = true;
            overlay.ShowForGame();
            Assert.Equal("截图临时隐藏", overlay.CaptureSnapshot().Reason);
        }
        finally { overlay.Close(); }
    }, nameof(OverlaySnapshotTracksDrawnMarkersAndVisibility));

    [Fact]
    public Task SimplePickerScrollAndSearch() => ui.RunAsync(() =>
    {
        var items = Enumerable.Range(1, 80).Select(i => new SimplePickerDialog.PickerItem(i.ToString(), $"装备 {i}", null));
        var picker = new SimplePickerDialog("选择装备", items, null, "搜索装备")
            { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            picker.Show();
            Pump();
            var list = picker.ItemsList;
            var scroll = Assert.IsType<ScrollViewer>(list.Template.FindName("PART_ScrollViewer", list));
            Assert.Same(picker.FindResource("SidePanelScrollViewer"), scroll.Style);
            Assert.True(scroll.CanContentScroll && VirtualizingPanel.GetIsVirtualizing(list));
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToEnd();
            Pump();
            var last = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(79));
            Assert.Equal("装备 80", Assert.IsType<SimplePickerDialog.PickerItem>(last.Content).Display);
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(0));
            picker.SearchBox.Text = "80";
            Pump();
            Assert.Single(list.Items);
            Assert.Equal(0, scroll.VerticalOffset);
            Assert.Equal("80", Assert.IsType<SimplePickerDialog.PickerItem>(list.Items[0]).Key);
        }
        finally { picker.Close(); }
    }, nameof(SimplePickerScrollAndSearch));
}
