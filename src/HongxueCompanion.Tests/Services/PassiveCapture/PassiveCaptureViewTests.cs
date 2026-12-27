using System.Windows;
using System.Windows.Automation;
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
            var rows = ((StackPanel)row.Parent).Children.OfType<DockPanel>().ToList();
            Assert.Same(panel.AutoRecognitionToggle.Parent, rows[0]);
            Assert.Same(row, rows[1]);
            var text = ((StackPanel)status.Parent).Children.OfType<TextBlock>().Single(b => b.Text.Contains("直连"));
            Assert.Contains("模式、首领与特训敌人、每波小怪、本席干员", text.Text);
            Assert.Contains("禁用盟约与观战归属", text.Text);
            Assert.Contains("断流自动回退视觉识别", text.Text);
            Assert.False(toggle.IsChecked);
            Assert.Equal("未开启", status.Text);
            Assert.Empty(events);
            var lamp = panel.PassiveCaptureIndicator;
            var dot = panel.PassiveCaptureLight;
            Assert.Equal(Visibility.Collapsed, lamp.Visibility);
            Assert.Equal("旁路监听状态", AutomationProperties.GetName(lamp));
            var tip = Assert.IsType<TextBlock>(lamp.ToolTip);
            panel.StatusTerminalText.Text = "终端 6 · 回合 15";
            panel.UpdateLayout();
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(panel.SidebarRoot)
                .TransformBounds(new Rect(element.RenderSize));
            var buttons = ((StackPanel)panel.PinTopmostButton.Parent).Children.OfType<System.Windows.Controls.Primitives.ButtonBase>().ToArray();
            Assert.Equal(4, buttons.Length);
            var originalButtons = buttons.Select(Bounds).ToArray();
            var chipWidth = panel.StatusChip.ActualWidth;
            void CheckLight(PassiveStatus current, string brushKey)
            {
                panel.ShowPassiveCaptureStatus(current);
                panel.UpdateLayout();
                Assert.True(lamp.IsVisible);
                Assert.Same(panel.FindResource(brushKey), Assert.IsType<SolidColorBrush>(dot.Fill));
                Assert.Equal(current.Summary, status.Text);
                Assert.Equal(current.Summary, tip.Text);
                Assert.Equal(current.Summary, AutomationProperties.GetHelpText(lamp));
                Assert.Equal(8, dot.ActualWidth);
                Assert.Equal(dot.ActualWidth, dot.ActualHeight);
                Assert.Equal(chipWidth, panel.StatusChip.ActualWidth);
                Assert.Equal(width == 400, panel.BrandTitleText.IsVisible);
                Assert.True(Bounds(panel.StatusChip).Right <= Bounds(dot).Left);
                Assert.True(Bounds(dot).Right < Bounds(panel.PinTopmostButton).Left);
                Assert.Equal(Bounds(panel.PinTopmostButton).Top + 14, Bounds(dot).Top + 4, 1);
                Assert.Equal(originalButtons, buttons.Select(Bounds));
            }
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
                if (enabled)
                {
                    Assert.Equal(Visibility.Visible, lamp.Visibility);
                    Assert.Same(panel.FindResource("WarningBrush"), Assert.IsType<SolidColorBrush>(dot.Fill));
                    CheckLight(new(CaptureState.Emulator, 12345, 14, 104, ViewOwnership.Spectating), "SuccessBrush");
                    foreach (var theme in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus, GameShopTheme.Closure })
                    {
                        ThemeManager.Apply(theme, night);
                        Assert.Same(panel.FindResource("SuccessBrush"), Assert.IsType<SolidColorBrush>(dot.Fill));
                        // Each title bar has its own decoration thickness. Compare against its unlit layout.
                        panel.ShowPassiveCaptureStatus(new(CaptureState.Off, 0, null, null, ViewOwnership.Unknown));
                        panel.UpdateLayout();
                        originalButtons = buttons.Select(Bounds).ToArray();
                        chipWidth = panel.StatusChip.ActualWidth;
                        CheckLight(new(CaptureState.Unavailable, 0, null, null, ViewOwnership.Unknown), "DangerBrush");
                        CheckLight(new(CaptureState.Waiting, 0, null, null, ViewOwnership.Unknown), "WarningBrush");
                        CheckLight(new(CaptureState.Emulator, 12345, 14, 104, ViewOwnership.Spectating), "SuccessBrush");
                    }
                }
                else
                {
                    Assert.Equal(Visibility.Collapsed, lamp.Visibility);
                    panel.UpdateLayout();
                    Assert.True(panel.BrandTitleText.IsVisible);
                    panel.ShowPassiveCaptureStatus(new(CaptureState.Pc, 99, 1, 3, ViewOwnership.Own));
                    Assert.Equal(Visibility.Collapsed, lamp.Visibility);
                    Assert.Equal("未开启", status.Text);
                }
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
                Save(enabled.ToString());
                if (enabled)
                {
                    foreach (var state in new[] { CaptureState.Starting, CaptureState.Waiting })
                        CheckLight(new(state, 0, null, null, ViewOwnership.Unknown), "WarningBrush");
                    Save("waiting");
                    foreach (var state in new[] { CaptureState.Pc, CaptureState.Emulator, CaptureState.LoopbackPc, CaptureState.LoopbackEmulator })
                    {
                        var connected = new PassiveStatus(state, 0, null, null, ViewOwnership.Unknown);
                        CheckLight(connected, "WarningBrush");
                        Assert.Equal("已检测到连接 · 等待明文数据包", tip.Text);
                        if (state == CaptureState.Pc) Save("zero");
                        CheckLight(connected with { DataTimedOut = true }, "DangerBrush");
                        Assert.Contains("路由/虚拟网卡模式，如雷神模式 3", tip.Text);
                        if (state == CaptureState.Pc) Save("timeout");
                        CheckLight(connected with { Events = 1 }, "SuccessBrush");
                        Assert.Contains("已连接", tip.Text);
                    }
                    CheckLight(new(CaptureState.Pc, 32, 1, 3, ViewOwnership.Own), "SuccessBrush");
                    Assert.Contains("ETW", tip.Text);
                    CheckLight(new(CaptureState.Pc, 51, 2, 4, ViewOwnership.Own), "SuccessBrush");
                    foreach (var state in new[] { CaptureState.LoopbackPc, CaptureState.LoopbackEmulator })
                    {
                        CheckLight(new(state, 72, 4, 3, ViewOwnership.Own), "SuccessBrush");
                        Assert.Contains("本地回环", status.Text);
                        Assert.Contains(state == CaptureState.LoopbackPc ? "PC" : "模拟器", status.Text);
                        Assert.DoesNotContain("ETW", status.Text);
                    }
                    Save("loopback");
                    foreach (var state in new[] { CaptureState.Conflict, CaptureState.Permission, CaptureState.Unavailable,
                        CaptureState.IdentityFailed, CaptureState.JobFailed, CaptureState.Interrupted, CaptureState.Busy,
                        CaptureState.CleanupFailed, CaptureState.Proxy })
                    {
                        CheckLight(new(state, 0, null, null, ViewOwnership.Unknown), "DangerBrush");
                        Assert.Contains("沿用视觉识别", status.Text);
                    }
                    Assert.True(status.ActualHeight > status.FontSize);
                    Assert.Contains("虚拟网卡", status.Text);
                    Save("proxy");
                    panel.ShowPassiveCaptureStatus(new(CaptureState.Off, 0, null, null, ViewOwnership.Unknown));
                    Assert.Equal(Visibility.Collapsed, lamp.Visibility);
                    CheckLight(new(CaptureState.Waiting, 0, null, null, ViewOwnership.Unknown), "WarningBrush");
                }
                void Save(string name)
                {
                    panel.UpdateLayout();
                    status.BringIntoView();
                    panel.UpdateLayout();
                    var screen = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
                        96, 96, PixelFormats.Pbgra32);
                    screen.Render(content);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(screen));
                    using var file = File.Create(Path.Combine(folder, $"passive-{night}-{width}-{name}.png"));
                    png.Save(file);
                }
            }
            Assert.Equal([true, false], events);
            Assert.False(((CheckBox)panel.FindName("AutoRecognitionToggle")).IsChecked);
        }
        finally { panel.Close(); }
    }, $"PassiveCapture-{night}-{width}");
}
