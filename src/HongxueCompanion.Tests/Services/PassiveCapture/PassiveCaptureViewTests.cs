using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Tests.Views;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

[Collection("WPF")]
public sealed class PassiveCaptureViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(false, 280)]
    [InlineData(true, 280)]
    [InlineData(false, 400)]
    [InlineData(true, 400)]
    public Task ToggleIsIndependentAndShowsSanitizedStatus(bool night, int width) => ui.RunAsync(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Path.Combine(TestOutput.Directory, $"passive-ui-{night}-{width}");
        var settings = new SettingsManager(folder);
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], settings, GameShopTheme.Closure,
            new() { FreeMovement = true })
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, Width = width, Height = 580 };
        var events = new List<bool>();
        panel.PassiveCaptureChanged += events.Add;
        panel.InitAutoRecognition(false);
        panel.InitPassiveCapture(false);
        try
        {
            panel.Show();
            ThemeManager.Apply(GameShopTheme.Closure, night);
            ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var toggle = (CheckBox)panel.FindName("PassiveCaptureToggle");
            var status = (TextBlock)panel.FindName("PassiveCaptureStatus");
            var row = (DockPanel)toggle.Parent;
            var text = ((StackPanel)status.Parent).Children.OfType<TextBlock>().Single(b => b.Text.Contains("直连"));
            Assert.Contains("模式、首领与特训敌人、每波小怪、本席干员", text.Text);
            Assert.Contains("禁用盟约与观战归属", text.Text);
            Assert.Contains("断流自动回退视觉识别", text.Text);
            Assert.False(toggle.IsChecked);
            Assert.Equal("未开启", status.Text);
            Assert.Empty(events);
            foreach (bool enabled in new[] { true, false })
            {
                Assert.True(toggle.IsEnabled);
                toggle.IsChecked = enabled;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var limit = DateTime.UtcNow.AddSeconds(4);
                while (!toggle.IsEnabled && DateTime.UtcNow < limit)
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(toggle.IsEnabled);
                Assert.Equal(enabled, Task.Run(settings.LoadPassiveCaptureEnabledAsync).GetAwaiter().GetResult());
                panel.ShowPassiveCaptureStatus(enabled
                    ? new PassiveStatus(CaptureState.Emulator, 12345, 14, 104, ViewOwnership.Spectating).Summary
                    : "未开启");
                // A fast settings save may complete before the first layout pass.
                // BringIntoView needs the wrapped row's measured bounds.
                panel.UpdateLayout();
                row.BringIntoView();
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(frame);
                var content = (FrameworkElement)panel.Content;
                content.UpdateLayout();
                var bounds = row.TransformToAncestor(content).TransformBounds(new Rect(row.RenderSize));
                Assert.InRange(bounds.Top, 0, content.ActualHeight - bounds.Height);
                Assert.True(status.ActualWidth > 90);
                Assert.True(status.TranslatePoint(new(0, 0), row).X + status.ActualWidth <= toggle.TranslatePoint(new(0, 0), row).X);
                var screen = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                screen.Render(content);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(screen));
                using var file = File.Create(Path.Combine(folder, $"passive-{night}-{width}-{enabled}.png"));
                png.Save(file);
            }
            Assert.Equal([true, false], events);
            Assert.False(((CheckBox)panel.FindName("AutoRecognitionToggle")).IsChecked);
        }
        finally { panel.Close(); }
    }, $"PassiveCapture-{night}-{width}");
}
