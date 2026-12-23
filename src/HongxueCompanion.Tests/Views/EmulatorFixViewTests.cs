using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;
using MaaFramework.Binding;

namespace HongxueCompanion.Tests.Views;

internal static class EmulatorFixViewTests
{
    public static void VerifyEquipmentPurchase()
    {
        const string gear = "虹彩活血饮料";
        Operator[] operators = [new() { Name = "角峰" }];
        Equipment[] equipment = [new() { Name = gear }];
        foreach (var manual in new[] { false, true })
        {
            var folder = Path.Combine(Path.GetTempPath(), "equipment-purchase-" + Guid.NewGuid().ToString("N"));
            var settings = new SettingsManager(folder);
            var tracking = new TrackingViewModel();
            if (manual) tracking.AddTracking(gear, TrackingType.Equipment);
            else tracking.TrackLineup(new Lineup { Id = "test", Slots = [new() { OperatorName = "角峰", Equipments = [gear] }] });
            var calculator = new CovenantCalculator(operators, [], new Dictionary<string, string>());
            var view = new TrackingView { DataContext = tracking };
            view.SetOperators(operators); view.SetEquipment(equipment); view.SetCovenantCalculator(calculator);
            view.DeployPage.Initialize(operators.ToDictionary(o => o.Name), [], null, tracking, settings, new(), false);
            var host = new Window { Content = view, Height = 900, Width = 400, Opacity = 0,
                ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
            host.Show();
            ((ListBox)view.FindName("CompletionFilterList")).SelectedIndex = 2;
            view.DeployPage.ApplyRecognizedPurchases([gear]);
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[] { false, true })
            foreach (var width in new[] { 280, 360, 400 })
            {
                HongxueCompanion.App.ThemeManager.Apply(theme, night);
                host.Width = width;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
                var cell = Descendants<HongxueCompanion.App.Controls.EquipmentCell>((ItemsControl)view.FindName("EquipmentCells")).Single();
                cell.IsAcquired.Should().BeTrue();
                var button = (Button)cell.FindName("AcquireButton");
                button.Content.Should().Be("已获取");
                button.IsEnabled.Should().BeFalse();
                button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize)).Right.Should().BeLessThanOrEqualTo(width + 1);
            }
            settings.SaveTrackingStateAsync(tracking.CaptureState()).GetAwaiter().GetResult();
            var restored = new TrackingViewModel();
            restored.LoadState(settings.LoadTrackingStateAsync(calculator.EquipmentRules).GetAwaiter().GetResult());
            restored.TrackedEquipment.Single().IsAcquired.Should().BeTrue();
            view.DeployPage.ApplyRecognizedPurchases([gear]);
            tracking.TrackedEquipment.Single().IsAcquired.Should().BeTrue();
            host.Close();
        }
    }

    public static void VerifyConnectionLayout()
    {
        var appearance = new SidebarAppearance();
        WindowUiScale.Initialize(appearance);
        var dialog = new GameConnectionWindow(new ScreenCaptureService(), new SettingsManager(Path.Combine(Path.GetTempPath(), "connection-layout")))
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual };
        dialog.Show();
        var output = Path.Combine(TestOutput.Directory, "emulator-connection");
        Directory.CreateDirectory(output);
        var content = (FrameworkElement)dialog.Content;
        var pcMode = (RadioButton)dialog.FindName("PcMode");
        var adbMode = (RadioButton)dialog.FindName("AdbMode");
        var manual = (System.Windows.Controls.Primitives.ToggleButton)dialog.FindName("ManualToggle");
        var path = (TextBox)dialog.FindName("AdbPathBox");
        var mumuEnhanced = (CheckBox)dialog.FindName("MuMuEnhancedCaptureToggle");
        var ldEnhanced = (CheckBox)dialog.FindName("LDPlayerEnhancedCaptureToggle");
        var options = (StackPanel)dialog.FindName("EnhancedCaptureOptions");
        var adbPanel = (StackPanel)dialog.FindName("AdbSettings");
        var children = adbPanel.Children;
        children[children.IndexOf(options) - 1].Should().BeSameAs(dialog.FindName("ManualPanel"));
        ((DockPanel)children[children.IndexOf(options) + 1]).Children.OfType<TextBlock>().Should().Contain(t => t.Text == "游戏窗口");
        options.Children.Cast<CheckBox>().Should().Equal(mumuEnhanced, ldEnhanced);
        var body = (ScrollViewer)dialog.FindName("ConnectionBody");
        Assert.Same(dialog.FindResource("SidePanelScrollViewer"), body.Style);
        var windows = (ComboBox)dialog.FindName("WindowSelector");
        using var emulator = new HwndSource(new HwndSourceParameters("连接测试实例")
            { Width = 640, Height = 360, PositionX = -20000, PositionY = -20000, WindowStyle = unchecked((int)0x80000000) });
        using var emulatorDisplay = new HwndSource(new HwndSourceParameters("nemudisplay")
            { ParentWindow = emulator.Handle, Width = 640, Height = 360, WindowStyle = 0x40000000 });
        var windowChoice = new GameConnectionWindow.WindowChoice(new DesktopWindowInfo(emulator.Handle, "连接测试实例", "", default, default, default));
        using var ldEmulator = new HwndSource(new HwndSourceParameters("雷电连接测试实例")
            { Width = 640, Height = 360, PositionX = -20000, PositionY = -20000, WindowStyle = unchecked((int)0x80000000) });
        using var ldDisplay = new HwndSource(new HwndSourceParameters("TheRender")
            { ParentWindow = ldEmulator.Handle, Width = 640, Height = 360, WindowStyle = 0x40000000 });
        var ldWindowChoice = new GameConnectionWindow.WindowChoice(new DesktopWindowInfo(ldEmulator.Handle, "雷电连接测试实例", "", default, default, default));
        var devices = (ListBox)dialog.FindName("DeviceSelector");
        adbMode.IsChecked = true;
        devices.ItemsSource = new GameConnectionWindow.DeviceChoice[]
        {
            new(new("MuMu · 连接测试实例", "", "127.0.0.1:16384", default, default, "{}", "")),
            new(new("LDPlayer · 连接测试实例", "", "emulator-5554", default, default, "{}", "")),
            new(new("未知设备", "", "127.0.0.1:5555", default, default, "{}", "")),
        };
        devices.SelectedIndex = 0;
        windows.SelectedIndex = -1;
        AssertOptions(EmulatorKind.MuMu);
        mumuEnhanced.IsChecked = true;
        devices.SelectedIndex = 1;
        windows.SelectedIndex = -1;
        AssertOptions(EmulatorKind.LDPlayer);
        ldEnhanced.IsChecked.Should().BeFalse();
        ldEnhanced.IsChecked = true;
        devices.SelectedIndex = 0;
        mumuEnhanced.IsChecked.Should().BeTrue();
        mumuEnhanced.IsChecked = false;
        devices.SelectedIndex = 2;
        windows.SelectedIndex = -1;
        AssertOptions(EmulatorKind.Unknown);
        devices.SelectedIndex = -1;
        devices.ItemsSource = devices.Items.Cast<GameConnectionWindow.DeviceChoice>().Take(2).ToArray();
        manual.IsChecked = false;
        var measurements = new List<object>();
        foreach (var scale in new[] { 1.0, 1.25, 1.5 })
        {
            appearance.UiScale = scale;
            pcMode.IsChecked = true;
            path.Text = "";
            WindowUiScale.Refresh(appearance);
            if (scale == 1.25)
            {
                dialog.MaxHeight = Math.Min(dialog.MaxHeight, 720);
                dialog.FitContentHeight(scale);
            }
            Layout();
            double pcHeight = dialog.ActualHeight;
            AssertOptions(EmulatorKind.Unknown);

            adbMode.IsChecked = true;
            windows.SelectedIndex = -1;
            AssertOptions(EmulatorKind.Unknown);
            windows.ItemsSource = new[] { windowChoice, ldWindowChoice };
            windows.SelectedIndex = 0;
            AssertOptions(EmulatorKind.MuMu);
            windows.SelectedIndex = 1;
            AssertOptions(EmulatorKind.LDPlayer);
            ldEnhanced.IsChecked.Should().BeTrue();
            path.Text = @"C:\LDPlayer\adb.exe";
            windows.SelectedIndex = -1;
            AssertOptions(EmulatorKind.LDPlayer);
            path.Text = @"C:\MuMu Player\adb.exe";
            AssertOptions(EmulatorKind.MuMu);
            mumuEnhanced.IsChecked.Should().BeFalse();
            path.Text = @"C:\LDPlayer\adb.exe";
            windows.ItemsSource = new[] { ldWindowChoice };
            windows.SelectedIndex = 0;
            ldEnhanced.IsChecked.Should().BeTrue();
            var displays = (ComboBox)dialog.FindName("DisplaySelector");
            displays.ItemsSource = new[] { new AdbGameDisplay(0, null, "com.hypergryph.arknights", true) };
            displays.SelectedIndex = 0;
            Layout();
            double adbHeight = dialog.ActualHeight;
            adbHeight.Should().BeGreaterThan(pcHeight + 80 * scale);
            double collapsedOverflow = body.ScrollableHeight;
            if (collapsedOverflow > 1)
            {
                adbHeight.Should().BeApproximately(dialog.MaxHeight, 1);
                body.ComputedVerticalScrollBarVisibility.Should().Be(Visibility.Visible);
            }
            var bounds = User32.ReadWindowRect(new WindowInteropHelper(dialog).Handle);
            var work = User32.GetMonitorGeometry(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2).WorkArea;
            WindowGeometry.ClampBounds(bounds, work).Should().Be(bounds);
            foreach (var name in new[] { "DeviceSelector", "LDPlayerEnhancedCaptureToggle", "WindowSelector", "DisplaySelector", "FollowFocusedGameToggle", "StatusStrip" })
            {
                var element = (FrameworkElement)dialog.FindName(name);
                element.IsVisible.Should().BeTrue();
                if (collapsedOverflow > 1)
                {
                    element.BringIntoView();
                    Layout();
                }
                Bounds(element).Top.Should().BeGreaterThanOrEqualTo(Bounds(body).Top - 1);
                Bounds(element).Bottom.Should().BeLessThanOrEqualTo(Bounds(body).Bottom + 1);
            }
            manual.IsChecked = true;
            Layout();
            if (adbHeight < dialog.MaxHeight - 1)
                dialog.ActualHeight.Should().BeGreaterThan(adbHeight);
            else
            {
                dialog.ActualHeight.Should().BeApproximately(adbHeight, 1);
                body.ScrollableHeight.Should().BeGreaterThan(collapsedOverflow);
            }
            manual.IsChecked = false;
            body.ScrollToTop();
            Layout();
            dialog.ActualHeight.Should().BeApproximately(adbHeight, 1);
            measurements.Add(new { scale, pcHeight, adbHeight, adbWidth = dialog.ActualWidth, dialog.MaxHeight, collapsedOverflow, WorkWidth = work.Width, WorkHeight = work.Height });
            foreach (var night in new[] { false, true })
            {
                HongxueCompanion.App.ThemeManager.Apply(GameShopTheme.Closure, night);
                Layout();
                var box = (Border)ldEnhanced.Template.FindName("box", ldEnhanced);
                var surface = ((SolidColorBrush)dialog.Background).Color;
                var outline = Composite(((SolidColorBrush)box.BorderBrush).Color, surface);
                Contrast(outline, surface).Should().BeGreaterThanOrEqualTo(3);
                Contrast(((SolidColorBrush)ldEnhanced.Foreground).Color, surface).Should().BeGreaterThanOrEqualTo(4.5);
                Bounds(ldEnhanced).Right.Should().BeLessThanOrEqualTo(Bounds(body).Right + 1);
                Save($"Connection-LD-Closure-{night}-{scale * 100:0}.png");
            }
        }
        File.WriteAllText(Path.Combine(output, "measurements.json"), System.Text.Json.JsonSerializer.Serialize(measurements));
        appearance.UiScale = 1;
        WindowUiScale.Refresh(appearance);
        manual.IsChecked = true;
        Layout();
        foreach (var theme in Enum.GetValues<GameShopTheme>())
        foreach (var night in new[] { false, true })
        {
            HongxueCompanion.App.ThemeManager.Apply(theme, night);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            dialog.UpdateLayout();
            content.ActualHeight.Should().BeLessThan(900);
            foreach (var name in new[] { "WindowSelector", "DisplaySelector", "FollowFocusedGameToggle", "ApplyButton" })
            {
                var element = (FrameworkElement)dialog.FindName(name);
                element.IsVisible.Should().BeTrue();
                var bounds = element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
                bounds.Right.Should().BeLessThanOrEqualTo(content.ActualWidth + 1);
                bounds.Bottom.Should().BeLessThanOrEqualTo(content.ActualHeight + 1);
            }
            Save($"{theme}-{night}.png");
        }

        var apply = (Button)dialog.FindName("ApplyButton");
        var cancel = (Button)dialog.FindName("CancelButton");
        var status = (Border)dialog.FindName("StatusStrip");
        var statusTitle = (TextBlock)dialog.FindName("StatusTitle");
        var statusText = (TextBlock)dialog.FindName("StatusText");
        var preview = (Border)dialog.FindName("PreviewFrame");
        appearance.UiScale = 1.25;
        WindowUiScale.Refresh(appearance);
        Layout();
        foreach (var night in new[] { false, true })
        {
            HongxueCompanion.App.ThemeManager.Apply(GameShopTheme.Closure, night);
            Layout();
            dialog.MaxHeight = 380;
            dialog.FitContentHeight(appearance.UiScale);
            path.Text = "adb.exe";
            ((ComboBox)dialog.FindName("WindowSelector")).SelectedIndex = -1;
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            statusTitle.Text.Should().Be("还没选游戏窗口");
            path.Text = "  ";
            Descendants<Button>(dialog).Single(b => Equals(b.Content, "刷新屏幕")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            statusTitle.Text.Should().Be("刷新屏幕失败");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            statusTitle.Text.Should().Be("测试画面失败");
            statusText.Text.Should().Contain("ADB 路径为空").And.Contain("发现设备").And.Contain("浏览…");
            body.ScrollToTop();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var applyPosition = Bounds(apply);
            var cancelPosition = Bounds(cancel);
            applyPosition.Bottom.Should().BeLessThanOrEqualTo(content.ActualHeight + 1);
            cancelPosition.Bottom.Should().BeLessThanOrEqualTo(content.ActualHeight + 1);
            File.WriteAllText(Path.Combine(output, "compact-geometry.txt"),
                $"Window={dialog.Width}×{dialog.Height}, actual={dialog.ActualWidth}×{dialog.ActualHeight}, cap={dialog.MaxHeight}; body={body.ActualHeight}, max={body.MaxHeight}, extent={body.ExtentHeight}, viewport={body.ViewportHeight}; manual={manual.IsChecked}");
            body.ComputedVerticalScrollBarVisibility.Should().Be(Visibility.Visible);
            var bar = (System.Windows.Controls.Primitives.ScrollBar)body.Template.FindName("PART_VerticalScrollBar", body);
            bar.IsVisible.Should().BeTrue();
            body.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.MouseWheelEvent });
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            body.VerticalOffset.Should().BeGreaterThan(0);
            body.ScrollToBottom();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Bounds(status).Bottom.Should().BeLessThan(Bounds(body).Bottom);
            Bounds(apply).Should().Be(applyPosition);
            Bounds(cancel).Should().Be(cancelPosition);
            var composed = Composite(((SolidColorBrush)status.Background).Color, ((SolidColorBrush)dialog.Background).Color);
            foreach (var text in new[] { statusTitle, statusText })
                Contrast(((SolidColorBrush)text.Foreground).Color, composed).Should().BeGreaterThanOrEqualTo(4.5);
            Save($"Closure-{night}-compact-error.png");

            preview.Visibility = Visibility.Visible;
            body.ScrollToBottom();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Bounds(preview).Bottom.Should().BeLessThan(Bounds(body).Bottom);
            preview.Visibility = Visibility.Collapsed;
        }
        dialog.Close();

        void AssertOptions(EmulatorKind kind)
        {
            mumuEnhanced.Visibility.Should().Be(kind == EmulatorKind.MuMu ? Visibility.Visible : Visibility.Collapsed);
            ldEnhanced.Visibility.Should().Be(kind == EmulatorKind.LDPlayer ? Visibility.Visible : Visibility.Collapsed);
            if (kind == EmulatorKind.MuMu) mumuEnhanced.Content.Should().Be("优先使用 MuMu 增强截图");
            if (kind == EmulatorKind.LDPlayer)
            {
                ldEnhanced.Content.Should().Be("优先使用雷电增强截图");
                ((string)ldEnhanced.ToolTip).Should().Contain("主屏幕 0").And.Contain("自动回退普通 ADB");
            }
        }

        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
        void Layout()
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            dialog.UpdateLayout();
        }

        void Save(string name) => SaveConnection(content, dialog.Background, Path.Combine(output, name));
    }

    private sealed class PcFrame : IGameWin32Controller
    {
        public byte[] Capture(int maxWidth)
        {
            using var frame = new System.Drawing.Bitmap(5, 3, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            frame.SetPixel(1, 1, System.Drawing.Color.Blue);
            return ImageBytes.Encode(frame);
        }

        public void Dispose() { }
    }

    public static void VerifyAutoConnectionLayout()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var appearance = new SidebarAppearance();
        WindowUiScale.Initialize(appearance);
        var folder = Path.Combine(Path.GetTempPath(), "auto-connection-" + Guid.NewGuid().ToString("N"));
        var pc = new IntPtr(1);
        var hasEmulator = true;
        var emulator = new GameConnectionService.EmulatorWindow(new IntPtr(2), "MuMu 测试实例", 2, EmulatorKind.MuMu);
        using var capture = new ScreenCaptureService(new GameConnectionService(new()
            { Source = GameCaptureSource.Pc, PcCaptureMethod = PcCaptureMethod.Legacy }));
        var dialog = new GameConnectionWindow(capture, new SettingsManager(folder),
            settings => new(settings, IntPtr.Zero, _ => [], findPcWindow: () => pc,
                findAutoEmulator: configured => hasEmulator ? new(configured, emulator) : null))
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual };
        dialog.Show();
        var content = (FrameworkElement)dialog.Content;
        var cards = new[] { "AutoMode", "PcMode", "AdbMode" }.Select(name => (RadioButton)dialog.FindName(name)).ToArray();
        var apply = (Button)dialog.FindName("ApplyButton");
        var retry = (Button)dialog.FindName("DetectAutoButton");
        var strip = (Border)dialog.FindName("StatusStrip");
        var statusTitle = (TextBlock)dialog.FindName("StatusTitle");
        var statusText = (TextBlock)dialog.FindName("StatusText");

        cards[0].IsChecked = true;
        WaitForDetection();
        statusTitle.Text.Should().Be("已找到明日方舟 PC 客户端");
        statusText.Text.Should().BeEmpty();
        capture.Connection.CapturePcWin32Screen(pc, 720);
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitForDetection();
        statusTitle.Text.Should().Be("已找到明日方舟 PC 客户端");
        statusText.Text.Should().Be("Legacy · 传统截图");
        pc = new WindowInteropHelper(dialog).Handle;
        capture.SetConnection(new GameConnectionService(new() { Source = GameCaptureSource.Pc }, default, _ => [],
            connectWin32: (_, _) => new PcFrame()));
        capture.Connection.CapturePcWin32Screen(pc, 720);
        var details = capture.Connection.ConnectionStatus.CaptureDetails;
        details.Should().MatchRegex(@"^FramePool · 截图耗时 · \d+ ms$");
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitForDetection();
        statusTitle.Text.Should().Be("已找到明日方舟 PC 客户端");
        statusText.Text.Should().Be(details);
        cards[1].IsChecked = true;
        statusTitle.Text.Should().Be("已找到游戏窗口");
        statusText.Text.Should().Be($"商店、Ban 位和地图识别都从这个窗口截图\n{details}");
        pc = IntPtr.Zero;
        cards[0].IsChecked = true;
        WaitForDetection();
        statusTitle.Text.Should().Contain("已匹配模拟器").And.Contain(emulator.Name);
        statusText.Text.Should().BeEmpty();
        hasEmulator = false;
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitForDetection();
        statusTitle.Text.Should().Contain("暂未找到");

        var output = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "auto-game-connection")).FullName;
        var ratios = new Dictionary<string, double>();
        foreach (var scale in new[] { 1d, 1.25 })
        foreach (var night in new[] { false, true })
        {
            appearance.UiScale = scale;
            WindowUiScale.Refresh(appearance);
            HongxueCompanion.App.ThemeManager.Apply(GameShopTheme.Closure, night);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            dialog.UpdateLayout();
            var bounds = cards.Select(card => Bounds(card, content)).ToArray();
            bounds[0].Right.Should().BeLessThan(bounds[1].Left);
            bounds[1].Right.Should().BeLessThan(bounds[2].Left);
            bounds[2].Right.Should().BeLessThan(content.ActualWidth);
            var background = ((SolidColorBrush)dialog.Background).Color;
            foreach (var radio in cards)
            {
                var card = (Border)radio.Template.FindName("card", radio);
                var surface = Composite(((SolidColorBrush)card.Background).Color, background);
                foreach (var item in Descendants<TextBlock>(card))
                {
                    Check(item, surface);
                    Bounds(item, card).Right.Should().BeLessThan(card.ActualWidth);
                }
            }
            var statusSurface = Composite(((SolidColorBrush)strip.Background).Color, background);
            Check(statusTitle, statusSurface);
            Check(statusText, statusSurface);
            foreach (var button in new[] { retry, apply })
            {
                var surface = Composite(((SolidColorBrush)button.Background).Color, background);
                var contrast = Contrast(((SolidColorBrush)button.Foreground).Color, surface);
                ratios[$"{scale}-{night}-{button.Content}"] = contrast;
                contrast.Should().BeGreaterThanOrEqualTo(4.5);
            }
            SaveConnection(content, dialog.Background, Path.Combine(output, $"Connection-Auto-Closure-{night}-{scale * 100:0}.png"));

            void Check(TextBlock label, Color surface)
            {
                var contrast = Contrast(((SolidColorBrush)label.Foreground).Color, surface);
                ratios[$"{scale}-{night}-{label.Text}"] = contrast;
                contrast.Should().BeGreaterThanOrEqualTo(4.5);
            }
        }
        File.WriteAllText(Path.Combine(output, "contrast.json"), System.Text.Json.JsonSerializer.Serialize(ratios));
        dialog.Close();

        static Rect Bounds(FrameworkElement item, Visual parent) => item.TransformToAncestor(parent).TransformBounds(new Rect(item.RenderSize));
        void WaitForDetection()
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!apply.IsEnabled && timer.ElapsedMilliseconds < 5000)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(5);
            }
            apply.IsEnabled.Should().BeTrue();
        }
    }

    public static void VerifyConnectionStatus()
    {
        var folder = Path.Combine(Path.GetTempPath(), "connection-status-" + Guid.NewGuid().ToString("N"));
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], new SettingsManager(folder),
            GameShopTheme.Closure, new())
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Width = 310, Height = 690 };
        var output = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "emulator-connection")).FullName;
        panel.Show();
        ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var settings = (Border)panel.FindName("SettingsPanel");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (settings.Opacity < .999 && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
        settings.Opacity.Should().BeGreaterThanOrEqualTo(.999);
        var card = (Border)panel.FindName("GameConnectionCard");
        var title = (TextBlock)panel.FindName("GameConnectionTitle");
        var text = (TextBlock)panel.FindName("GameConnectionStatus");
        var glyph = (TextBlock)panel.FindName("GameConnectionGlyph");
        var contrast = new Dictionary<string, double>();
        var examples = new (GameConnectionStatus Status, string Glyph)[]
        {
            (new(GameConnectionState.Pc, "PC 窗口截图"), "PC"),
            (new(GameConnectionState.Connecting, "正在连接游戏屏幕…"), "…"),
            (new(GameConnectionState.Connected, "ADB 已连接 · 官服 · 屏幕 0 · 1280×720 · MuMu 增强截图", "MuMu 增强截图 · 截图耗时 · 34 ms"), "✓"),
            (new(GameConnectionState.Connected, "ADB 已连接 · B服 · 屏幕 0 · 1280×720 · 普通 ADB", "普通 ADB（MuMu 增强截图重连后仍失败） · 截图耗时 · 480 ms"), "✓"),
            (new(GameConnectionState.Connected, "ADB 已连接 · 官服 · 屏幕 0 · 1280×720 · 雷电增强截图", "雷电增强截图 · 截图耗时 · 17 ms"), "✓"),
            (new(GameConnectionState.Connected, "ADB 已连接 · 官服 · 屏幕 0 · 1280×720 · 普通 ADB", "普通 ADB（雷电增强截图重连后仍失败） · 截图耗时 · 480 ms"), "✓"),
            (new(GameConnectionState.Failed, "ADB 截图失败，请检查模拟器与连接地址（5 秒后重试）"), "!"),
        };
        var scaleSlider = (Slider)panel.FindName("UiScaleSlider");
        foreach (var scale in new[] { 100, 150 })
        foreach (var night in new[] { false, true })
        foreach (var (example, index) in examples.Select((value, index) => (value, index)))
        {
            scaleSlider.Value = scale;
            HongxueCompanion.App.ThemeManager.Apply(GameShopTheme.Closure, night);
            panel.UpdateGameConnectionStatus(example.Status);
            card.BringIntoView();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            panel.UpdateLayout();
            glyph.Text.Should().Be(example.Glyph);
            text.Text.Should().Be(example.Status.Message);
            text.ToolTip.Should().Be(example.Status.CaptureDetails is { } details ? $"{example.Status.Message}\n{details}" : example.Status.Message);
            text.TextWrapping.Should().Be(TextWrapping.Wrap);
            var root = (FrameworkElement)panel.Content;
            var surface = Composite(((SolidColorBrush)card.Background).Color, ((SolidColorBrush)settings.Background).Color);
            foreach (var label in new[] { title, text })
            {
                var bounds = label.TransformToAncestor(card).TransformBounds(new Rect(label.RenderSize));
                bounds.Right.Should().BeLessThanOrEqualTo(card.ActualWidth);
                bounds.Bottom.Should().BeLessThanOrEqualTo(card.ActualHeight);
                var ratio = Contrast(((SolidColorBrush)label.Foreground).Color, surface);
                contrast[$"{scale}-{night}-{index}-{label.Name}"] = ratio;
                ratio.Should().BeGreaterThanOrEqualTo(4.5);
            }
            SaveConnection(root, panel.Background, Path.Combine(output, $"Sidebar-Closure-{night}-{scale}-{index}.png"), scale / 100.0);
        }
        panel.UpdateGameConnectionStatus(examples[0].Status, GameCaptureSource.Auto, GameCaptureSource.Pc);
        title.Text.Should().Be("截图来源 · 自动（PC 客户端）");
        panel.UpdateGameConnectionStatus(examples[2].Status, GameCaptureSource.Auto, GameCaptureSource.Adb);
        title.Text.Should().Be("截图来源 · 自动（模拟器 / ADB）");
        File.WriteAllText(Path.Combine(output, "sidebar-contrast.json"), System.Text.Json.JsonSerializer.Serialize(contrast));
        panel.Close();
    }

    private static void SaveConnection(FrameworkElement content, Brush background, string path, double scale = 1)
    {
        var size = new Size(content.ActualWidth * scale, content.ActualHeight * scale);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        var surface = new DrawingVisual();
        using (var drawing = surface.RenderOpen()) drawing.DrawRectangle(background, null, new Rect(size));
        bitmap.Render(surface);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static Color Composite(Color tint, Color background)
    {
        var alpha = tint.A / 255.0;
        byte Blend(byte a, byte b) => (byte)Math.Round(a * alpha + b * (1 - alpha));
        return Color.FromRgb(Blend(tint.R, background.R), Blend(tint.G, background.G), Blend(tint.B, background.B));
    }

    private static double Contrast(Color text, Color surface)
    {
        static double Linear(byte value) => value / 255.0 <= .04045
            ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + .055) / 1.055, 2.4);
        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        var (front, back) = (Luminance(text), Luminance(surface));
        return (Math.Max(front, back) + .05) / (Math.Min(front, back) + .05);
    }

    public static void VerifyPicker()
    {
        var operators = new List<Operator> { new() { Name = "最终", Tier = 6, CoreCovenants = ["乌萨斯"] },
            new() { Name = "过渡", Tier = 2 }, new() { Name = "其他", Tier = 3 } };
        operators.AddRange(Enumerable.Range(1, 6).Select(t => new Operator { Name = "扩展" + t, Tier = t, CoreCovenants = ["乌萨斯"] }));
        var tracking = new TrackingViewModel();
        tracking.TrackLineup(new Lineup { Slots = [new() { OperatorName = "最终" }], EarlySlots = [new() { OperatorName = "过渡" }] });
        var view = new DeployView();
        var state = new DeployPoolState();
        view.Initialize(operators.ToDictionary(o => o.Name), [], null, tracking,
            new SettingsManager(Path.Combine(Path.GetTempPath(), "picker-exclusions-" + Guid.NewGuid().ToString("N"))), state, false);
        var host = new Window { Content = view, Width = 400, Height = 900, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        host.Show();
        Exception? error = null;
        var checkedPicker = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            var picker = Application.Current.Windows.OfType<OperatorPickerWindow>().Single();
            try
            {
                checkedPicker = true;
                ((ListBox)picker.FindName("OperatorsList")).Items.Cast<Operator>().Select(o => o.Name).Should().Equal("其他");
                ((ListBox)picker.FindName("ScopeList")).Visibility.Should().Be(Visibility.Collapsed);
            }
            catch (Exception exception) { error = exception; }
            finally { picker.Close(); }
        }, DispatcherPriority.Loaded);
        Descendants<Button>(view).Single(b => Equals(b.Content, "＋ 添加")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        checkedPicker.Should().BeTrue();
        if (error is not null) throw error;
        var editor = new OperatorPickerWindow(operators, "", new HashSet<string>(), new("后期", "", new HashSet<string>(),
            new Dictionary<string, int>(), _ => new Dictionary<string, int>(), [], []));
        ((ListBox)editor.FindName("ScopeList")).Visibility.Should().Be(Visibility.Collapsed);
        tracking.AddTracking("追踪装备", TrackingType.Equipment);
        view.ApplyRecognizedPurchases(["最终", "其他", "追踪装备", "未追踪装备"]);
        state.IsOwned("最终").Should().BeTrue();
        state.IsOwned("其他").Should().BeTrue();
        state.IsElite("最终").Should().BeFalse();
        state.CountOf("最终").Should().Be(1);
        tracking.TrackedOperators.Single(e => e.Name == "最终").IsAcquired.Should().BeTrue();
        tracking.TrackedEquipment.Single(e => e.Name == "追踪装备").IsAcquired.Should().BeTrue();
        tracking.TrackedEquipment.Should().NotContain(e => e.Name == "未追踪装备");
        tracking.CaptureState().PurchasedEquipment.Should().BeEquivalentTo("追踪装备", "未追踪装备");
        view.ApplyRecognizedPurchases(["最终", "追踪装备"]);
        state.CountOf("最终").Should().Be(2);
        tracking.TrackedEquipment.Single(e => e.Name == "追踪装备").IsAcquired.Should().BeTrue();
        tracking.ClearAllTracking();
        tracking.TrackLineup(new Lineup { Slots = [new() { OperatorName = "最终", Equipments = ["未追踪装备"] }] });
        tracking.TrackedEquipment.Single().IsAcquired.Should().BeTrue();
        editor.Close(); host.Close();
    }

    public static void VerifyPanel()
    {
        var folder = Path.Combine(Path.GetTempPath(), "panel-layer-" + Guid.NewGuid().ToString("N"));
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], new(folder), GameShopTheme.Terminal, new())
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        var game = new Window { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        var other = new Window { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        panel.Show(); game.Show(); other.Show();
        var hwnd = new WindowInteropHelper(panel).Handle;
        var gameHwnd = new WindowInteropHelper(game).Handle;
        panel.Topmost.Should().BeFalse();
        panel.UpdateTopmost(gameHwnd, gameHwnd);
        panel.Topmost.Should().BeTrue();
        var dialog = new Window { Owner = panel, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        dialog.Show();
        panel.UpdateTopmost(gameHwnd, new WindowInteropHelper(dialog).Handle);
        panel.Topmost.Should().BeTrue();
        panel.UpdateTopmost(gameHwnd, new WindowInteropHelper(other).Handle);
        panel.Topmost.Should().BeFalse();
        (User32.GetWindowLong(hwnd, User32.GWL_EXSTYLE) & 8).Should().Be(0);
        panel.UpdateTopmost(gameHwnd, hwnd);
        panel.Topmost.Should().BeTrue("Issue 32: focusing the assistant restores topmost after another app was active");
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        // Verify the visible ordering of both windows in the owned group.
        var precedingOther = new List<IntPtr>();
        for (var window = User32.GetWindow(new WindowInteropHelper(other).Handle, 3); window != IntPtr.Zero; window = User32.GetWindow(window, 3)) precedingOther.Add(window);
        precedingOther.Should().Contain(hwnd, "the focused assistant must appear above the other app");
        var dialogHwnd = new WindowInteropHelper(dialog).Handle;
        precedingOther.Should().Contain(dialogHwnd);
        precedingOther.IndexOf(hwnd).Should().BeLessThan(precedingOther.IndexOf(dialogHwnd),
            "walking upward from the other app must reach the owner before its dialog");
        ((User32.GetWindowLong(hwnd, User32.GWL_EXSTYLE)
            | User32.GetWindowLong(new WindowInteropHelper(dialog).Handle, User32.GWL_EXSTYLE)) & 8).Should().Be(8);
        panel.UpdateTopmost(gameHwnd, new WindowInteropHelper(other).Handle);
        // An owned popup can remain topmost while its owner has already yielded to another app.
        User32.SetWindowLayer(dialogHwnd, new IntPtr(-1));
        panel.UpdateTopmost(gameHwnd, dialogHwnd);
        panel.Topmost.Should().BeTrue("an owned dialog also restores topmost from the inactive state");
        panel.UpdateTopmost(gameHwnd, gameHwnd);
        panel.UpdateTopmost(IntPtr.Zero, gameHwnd);
        panel.Topmost.Should().BeFalse();
        dialog.Close();

        var work = User32.GetMonitorGeometry(300, 300).WorkArea;
        var scale = User32.GetWindowDpiScale(hwnd);
        var start = new RECT { Left = work.Left + 80, Top = work.Top + 100, Right = work.Left + 80 + (int)(310 * scale), Bottom = work.Top + 100 + (int)(400 * scale) };
        User32.SetWindowBounds(hwnd, start);
        User32.SendMessage(hwnd, User32.WM_ENTERSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
        var near = start; near.Left = work.Left + 5; near.Right = near.Left + start.Width;
        User32.SetWindowBounds(hwnd, near);
        User32.SendMessage(hwnd, User32.WM_EXITSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
        User32.ReadWindowRect(hwnd).Left.Should().Be(work.Left);
        var control = (CheckBox)panel.FindName("FreeSidePanelMovementToggle");
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!control.IsEnabled && DateTime.UtcNow < timeout)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        control.IsEnabled.Should().BeTrue();
        var saved = new SettingsManager(folder).LoadSidePanelPositionAsync().GetAwaiter().GetResult();
        saved.Placement!.Left.Should().Be(work.Left);
        // Resizing near an edge must preserve the user's exact position.
        User32.SendMessage(hwnd, User32.WM_ENTERSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
        near.Right += 30;
        User32.SetWindowBounds(hwnd, near);
        User32.SendMessage(hwnd, User32.WM_EXITSIZEMOVE, IntPtr.Zero, IntPtr.Zero);
        User32.ReadWindowRect(hwnd).Left.Should().Be(near.Left);
        panel.Close(); game.Close(); other.Close();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
