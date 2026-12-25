using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameState;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class ShopMarkerViewTests(WpfTestHost ui)
{
    [Fact]
    public Task MeasuredShopSlotsKeepAllFourAnchorsClearOfPrices() => ui.RunAsync(() =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "TestData", "shop-terminal-ui100-2000x1125.png");
        using var frame = new System.Drawing.Bitmap(file);
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        var (lefts, pitch) = ShopReader.DetectSlots(pixels, frame.Width);
        Assert.True(lefts.Count >= 4);
        var layout = new ShopLayout(frame.Width, frame.Height, GameShopTheme.Terminal, lefts[^1], pitch);
        var backdrop = new BitmapImage(new Uri(file));
        var folder = Path.Combine(TestOutput.Directory, "shop-markers");
        Directory.CreateDirectory(folder);
        foreach (var mode in Enum.GetValues<ShopMarkerMode>())
        {
            var canvas = new Canvas { Background = new ImageBrush(backdrop) };
            var size = new Size(frame.Width / 1.5, frame.Height / 1.5);
            for (int i = 0; i < 4; i++)
            {
                var slot = layout.Slot(3 - i);
                var item = new ShopOffer { Slot = slot, OcrRegion = (slot.Left + slot.Width * .18,
                    layout.NameTop, slot.Width * .64, layout.NameHeight) };
                var marker = new ResolvedShopMarker(true, mode, (ShopMarkerAnchor)i, (ShopMarkerIcon)i,
                    new[] { "必抓", "过渡", "优先获取", "后期" }[i], new[] { "#4CAF50", "#FF9800", "#7B41CC", "#007F87" }[i]);
                var badge = new ShopMarkerBadge(marker);
                var (x, y) = WindowGeometry.ShopMarkerPosition(item, marker.Position, size.Width, size.Height, badge.Width, badge.Height);
                Assert.InRange(x, slot.Left * size.Width - .01, (slot.Left + slot.Width) * size.Width - badge.Width + .01);
                if (i != 0) Assert.True((y + badge.Height) * 1.5 < 840);
                Canvas.SetLeft(badge, x);
                Canvas.SetTop(badge, y);
                canvas.Children.Add(badge);
            }
            canvas.Measure(size);
            canvas.Arrange(new Rect(size));
            var bitmap = new RenderTargetBitmap(frame.Width, frame.Height, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            UiVisualAssertions.Save(new CroppedBitmap(bitmap, new Int32Rect(785, 755, 995, 365)),
                Path.Combine(folder, $"overlay-{mode}.png"));
        }
    }, nameof(MeasuredShopSlotsKeepAllFourAnchorsClearOfPrices));

    [Fact]
    public Task OverlayUpdatesSameCardWithoutAnimationOrHitTesting() => ui.RunAsync(() =>
    {
        var overlay = new OverlayWindow { Width = 640, Height = 360, Left = -20000, Top = -20000, Opacity = 0 };
        try
        {
            overlay.ShowForGame();
            var card = new ShopOffer { Id = "折光@0", Name = "折光", Slot = (.34, .15), OcrRegion = (.4, .93, .04, .03) };
            var settings = new ShopMarkerSettings();
            var shapes = new HashSet<string>();
            void Update()
            {
                GameStateUpdater.UpdateShopTracking([card], [new() { Name = card.Name }], settings);
                overlay.UpdateShopItems([card]);
            }
            ShopMarkerBadge Badge()
            {
                var badge = Assert.Single(overlay.OverlayCanvas.Children.OfType<ShopMarkerBadge>());
                Assert.False(badge.IsHitTestVisible || badge.HasAnimatedProperties);
                Assert.Equal(1, badge.Opacity);
                Assert.Equal(Brushes.White, badge.BorderBrush);
                Assert.Equal(card.Marker, badge.Marker);
                return badge;
            }
            foreach (var icon in Enum.GetValues<ShopMarkerIcon>())
            {
                settings.Main.Icon = icon;
                Update();
                var badge = Badge();
                var path = Assert.IsType<System.Windows.Shapes.Path>(badge.Child);
                Assert.True(shapes.Add(path.Data.ToString()));
                Update();
                Assert.Same(badge, Badge());
            }
            settings.Mode = ShopMarkerMode.Text;
            settings.Main.Label = "优先获取";
            settings.Main.Color = "#123456";
            settings.Position = ShopMarkerAnchor.CardTopRight;
            Update();
            var text = Badge();
            Assert.Equal("优先获取", Assert.IsType<TextBlock>(text.Child).Text);
            Assert.Equal(Color.FromRgb(18, 52, 86), Assert.IsType<SolidColorBrush>(text.Background).Color);
            Assert.Equal(.49 * overlay.ActualWidth, Canvas.GetLeft(text) + text.Width, 5);
            settings.Main.Enabled = false;
            Update();
            Assert.Empty(overlay.OverlayCanvas.Children.OfType<ShopMarkerBadge>());
            Assert.True(card.IsTracked);
        }
        finally { overlay.Close(); }
    }, nameof(OverlayUpdatesSameCardWithoutAnimationOrHitTesting));

    [Theory]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task NarrowSettingsPreviewAndEditing(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        var directory = Directory.CreateTempSubdirectory("shop-markers-").FullName;
        var manager = new SettingsManager(directory);
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(directory, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(directory, "share")), [], [], [], manager,
            theme, new SidePanelPositionSettings { FreeMovement = true },
            appearance: new SidebarAppearance { Theme = theme, Night = new() { [theme] = night } })
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, Width = 280, Height = 600 };
        try
        {
            var card = panel.ShopMarkers;
            var settings = new ShopMarkerSettings();
            card.Initialize(settings);
            card.Changed += value => settings = value;
            panel.Show();
            ThemeManager.Apply(theme, night);
            GameStartSettingsViewTests.OpenSettings(panel);
            Assert.True(card.IsVisible);
            ShopMarkerRow Row(int index) => (ShopMarkerRow)card.Rows.Children[index];
            static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            static ShopMarkerBadge Sample(Grid grid) => (ShopMarkerBadge)((Viewbox)grid.Children[0]).Child;
            void Save(string state)
            {
                panel.UpdateLayout();
                panel.SettingsScroll.ScrollToVerticalOffset(card.TranslatePoint(default, panel.GameSettingsPage).Y);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                UiVisualAssertions.EnsureVisibleForContrast(card.MainSample, panel.SettingsScroll);
                UiVisualAssertions.EnsureVisibleForContrast(Row(0).Palette, panel.SettingsScroll);
                var folder = Path.Combine(TestOutput.Directory, "shop-markers");
                Directory.CreateDirectory(folder);
                UpdateHistoryViewTests.Save(panel, Path.Combine(folder, $"{theme}-{night}-{state}.png"));
                if (state == "stage")
                {
                    panel.SettingsScroll.ScrollToEnd();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    UiVisualAssertions.EnsureVisibleForContrast(Row(2).Palette, panel.SettingsScroll);
                    UpdateHistoryViewTests.Save(panel, Path.Combine(folder, $"{theme}-{night}-styles.png"));
                }
                Assert.InRange(card.ActualWidth, 200, 280);
                foreach (ShopMarkerRow row in card.Rows.Children)
                foreach (var element in new FrameworkElement[] { row.Toggle, row.Title, row.Target, row.Label, row.Icon, row.Palette })
                {
                    if (!element.IsVisible) continue;
                    var bounds = element.TransformToAncestor(card).TransformBounds(new Rect(element.RenderSize));
                    Assert.InRange(bounds.Right, 1, card.ActualWidth);
                    Assert.True(bounds.Left >= 0);
                }
            }
            Assert.Equal(2, card.Rows.Children.Count);
            Assert.Equal(Visibility.Collapsed, Row(0).Actions.Visibility);
            Save("default");
            Click(card.AddRule);
            Row(0).Target.SelectedIndex = 4;
            Row(0).Stage.Text = "自选阶段";
            Row(0).Icon.SelectedIndex = 2;
            Assert.Equal(ShopMarkerIcon.Diamond, Sample(card.TransitionSample).Marker.Icon);
            card.Mode.SelectedIndex = 1;
            card.Position.SelectedIndex = 2;
            Row(0).Label.Text = "优先获取";
            Click((Button)Row(0).Palette.Children[4]);
            Assert.Equal("优先获取", Sample(card.TransitionSample).Marker.Label);
            Assert.Equal("#7B41CC", Sample(card.TransitionSample).Marker.Color);
            Assert.Equal(ShopMarkerAnchor.CardTopLeft, settings.Position);
            Save("stage");
            Click(card.AddRule);
            Row(1).Target.SelectedIndex = 6;
            Row(1).Label.Text = "候选";
            Assert.Equal("候选", Sample(card.EquipmentSample).Marker.Label);
            Click(Row(1).Up);
            Assert.Equal(ShopMarkerTarget.AlternativeEquipment, settings.Rules[0].BindTarget);
            Row(0).Toggle.IsChecked = false;
            Click(Row(0).Toggle);
            Assert.Empty(card.EquipmentSample.Children);
            Click(Row(0).Down);
            Assert.Equal("自选阶段", settings.Rules[0].Stage);
            Click(Row(0).Delete);
            Assert.Single(settings.Rules);
            if (theme == GameShopTheme.Closure && !night)
            {
                for (int i = 1; i < ShopMarkerSettings.MaxRules; i++) Click(card.AddRule);
                Assert.False(card.AddRule.IsEnabled);
                Assert.Equal(14, card.Rows.Children.Count);
            }
            Click(card.Reset);
            Assert.Empty(settings.Rules);
            Assert.Equal(ShopMarkerMode.Icon, settings.Mode);
            Assert.Equal(ShopMarkerAnchor.NameTop, settings.Position);
            Assert.Equal("#FF9800", Sample(card.TransitionSample).Marker.Color);
        }
        finally { panel.Close(); Directory.Delete(directory, true); }
    }, $"ShopMarkers-{theme}-{night}");
}
