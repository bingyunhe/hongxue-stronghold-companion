using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

internal static class ExperimentalPurchaseViewTests
{
    public static void Verify(GameShopTheme theme, bool night, double scale)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Path.Combine(Path.GetTempPath(), "purchase-toggle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var settings = new SettingsManager(folder);
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], settings, theme,
            new() { FreeMovement = true }, appearance: new() { UiScale = scale })
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, Width = 280 * scale, Height = 720 };
        var events = new List<bool>();
        panel.AutomaticPurchaseTrackingChanged += events.Add;
        panel.InitAutomaticPurchaseTracking(Task.Run(settings.LoadAutomaticPurchaseTrackingAsync).GetAwaiter().GetResult());
        try
        {
            panel.Show(); ThemeManager.Apply(theme, night); Pump();
            ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            var toggle = (CheckBox)panel.FindName("AutomaticPurchaseTrackingToggle");
            var peer = (CheckBox)panel.FindName("MultiLineupTrackingToggle");
            panel.FindName("PurchaseSpeedSelector").Should().BeNull();
            panel.FindName("PurchaseSpeedControls").Should().BeNull();
            var hint = (TextBlock)panel.FindName("AutomaticPurchaseTrackingHint");
            hint.Text.Should().Be("商店展开时自动识别已购买的干员与装备，并同步更新购买清单与干员持有状态。");
            toggle.IsChecked.Should().BeFalse(); events.Should().BeEmpty();
            toggle.Style.Should().BeSameAs(peer.Style);
            System.Windows.Automation.AutomationProperties.GetName(toggle).Should().Be("自动标记购买");
            Desc<TextBlock>((DockPanel)toggle.Parent).Select(text => text.Text).Should().Contain("自动标记购买");
            foreach (var width in new[] { 280, 360, 400 })
            {
                panel.Width = width * scale;
                foreach (var enabled in new[] { true, false })
                {
                    toggle.IsChecked = enabled;
                    var until = DateTime.UtcNow.AddSeconds(5);
                    while (!toggle.IsEnabled && DateTime.UtcNow < until) Pump();
                    toggle.IsEnabled.Should().BeTrue();
                    Task.Run(settings.LoadAutomaticPurchaseTrackingAsync).GetAwaiter().GetResult().Should().Be(enabled);
                    events.Last().Should().Be(enabled);
                    toggle.ActualWidth.Should().BeApproximately(peer.ActualWidth, .5);
                    toggle.ActualHeight.Should().BeApproximately(peer.ActualHeight, .5);
                    var row = (DockPanel)VisualTreeHelper.GetParent(toggle);
                    foreach (var text in Desc<TextBlock>(row))
                    {
                        var bounds = text.TransformToAncestor(row).TransformBounds(new Rect(text.RenderSize));
                        bounds.Right.Should().BeLessThanOrEqualTo(row.ActualWidth + .5);
                    }
                    Save(row, theme, night, width, enabled, scale);
                }
            }
            events.Should().Equal(true, false, true, false, true, false);
            var foreground = ((SolidColorBrush)hint.Foreground).Color;
            var background = ((SolidColorBrush)panel.FindResource("CardBackgroundBrush")).Color;
            static double Channel(byte value) { var n = value / 255.0; return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4); }
            static double Luminance(Color color) => .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
            var a = Luminance(foreground); var b = Luminance(background);
            var ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
            ratio.Should().BeGreaterThanOrEqualTo(4.5);
            File.WriteAllText(Path.Combine(TestOutput.Directory, "experimental-purchases", $"contrast-{theme}-{night}-{scale * 100:F0}.json"), JsonSerializer.Serialize(new { Hint = ratio }));
        }
        finally { panel.Close(); Directory.Delete(folder, true); }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static IEnumerable<T> Desc<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T item) yield return item;
            foreach (var nested in Desc<T>(child)) yield return nested;
        }
    }
    private static void Save(DockPanel row, GameShopTheme theme, bool night, int width, bool enabled, double scale)
    {
        var dir = Path.Combine(TestOutput.Directory, "experimental-purchases"); Directory.CreateDirectory(dir);
        var card = (Border)((StackPanel)row.Parent).Parent;
        var controls = row.TransformToAncestor(card).TransformBounds(new Rect(row.RenderSize));
        controls.Inflate(0, 8);
        card.BringIntoView(new Rect(0, controls.Top, card.ActualWidth, controls.Height));
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(240) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
        var root = (FrameworkElement)Window.GetWindow(card)!.Content;
        root.UpdateLayout();
        var layout = root.LayoutTransform;
        layout.Value.M11.Should().BeApproximately(scale, .01);
        var rendered = layout.TransformBounds(new Rect(root.RenderSize));
        var full = new RenderTargetBitmap((int)Math.Ceiling(rendered.Width), (int)Math.Ceiling(rendered.Height), 96, 96, PixelFormats.Pbgra32);
        full.Render(root);
        var transform = card.TransformToAncestor(root);
        var shownControls = transform.TransformBounds(controls);
        shownControls.Top.Should().BeGreaterThanOrEqualTo(0);
        shownControls.Bottom.Should().BeLessThanOrEqualTo(root.ActualHeight);
        var bounds = layout.TransformBounds(transform.TransformBounds(new Rect(0, controls.Top, card.ActualWidth, controls.Height)));
        bounds.Intersect(new Rect(0, 0, full.PixelWidth, full.PixelHeight));
        var crop = new Int32Rect((int)Math.Floor(bounds.Left), (int)Math.Floor(bounds.Top),
            (int)Math.Ceiling(bounds.Right) - (int)Math.Floor(bounds.Left), (int)Math.Ceiling(bounds.Bottom) - (int)Math.Floor(bounds.Top));
        var bitmap = new CroppedBitmap(full, crop);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, $"{theme}-{night}-{scale * 100:F0}-{width}-{enabled}.png")); encoder.Save(file);
    }
}
