using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class RecognitionHotkeyViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task TrackingGuideAndRecognitionShortcuts(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => Verify(theme, night), $"TrackingGuideHotkeys-{theme}-{night}");

    [Fact]
    public Task ConfigurationPage() =>
        ui.RunAsync(() => ConfigurationViewTests.Verify(GameShopTheme.Closure, false), nameof(ConfigurationPage));

    internal static void Verify(GameShopTheme theme, bool night)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Path.Combine(Path.GetTempPath(), "recognition-keys-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsManager(folder);
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new OperatorBrowseViewModel(), new EquipmentBrowseViewModel(), new TrackingViewModel(),
            new GameStateViewModel(), new BanViewModel(), new EnemyViewModel(),
            new LineupViewModel(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new LineupShareService(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], settings,
            theme, new SidePanelPositionSettings { FreeMovement = true },
            appearance: new SidebarAppearance { Theme = theme, Night = new() { [theme] = night } })
        { ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000, Height = 600, Width = 376 };
        using var blocker = new HwndSource(new HwndSourceParameters("recognition key test"));
        var keys = new List<AssistantHotkey>();
        try
        {
            for (uint key = 0x70; key < 0x7B && keys.Count < 4; key++)
                if (User32.RegisterHotKey(blocker.Handle, (int)key, 7 | 0x4000, key)) keys.Add(new(7, key));
            keys.Should().HaveCount(4);
            for (var i = 0; i < 3; i++) User32.UnregisterHotKey(blocker.Handle, (int)keys[i].VirtualKey);
            panel.Show(); ThemeManager.Apply(theme, night); Pump();
            var hwnd = new WindowInteropHelper(panel).Handle;
            var scans = 0; var hides = 0;
            panel.ManualScanRequested += () => scans++;
            panel.ToggleAssistantVisibilityRequested += () => hides++;
            void Dispatch(int id) => User32.SendMessage(hwnd, User32.WM_HOTKEY, new IntPtr(id), IntPtr.Zero);
            Await(settings.SaveRecognitionHotkeyAsync(keys[0]));
            Await(panel.InitRecognitionHotkeyAsync());
            Await(panel.SaveAssistantHotkeyAsync(keys[1]));
            var status = (TextBlock)panel.FindName("RecognitionHotkeyStatus");
            var box = (TextBox)panel.FindName("RecognitionHotkeyBox");
            status.Text.Should().Be("快捷键已启用");
            Await(panel.InitGuideHotkeyAsync());
            Await(panel.SaveGuideHotkeyAsync(keys[0]));
            var guideStatus = (TextBlock)panel.FindName("GuideHotkeyStatus");
            guideStatus.Text.Should().Contain("截屏录入").And.Contain("冲突");
            Await(panel.SaveGuideHotkeyAsync(keys[1]));
            guideStatus.Text.Should().Contain("助手").And.Contain("冲突");
            Await(panel.SaveGuideHotkeyAsync(keys[2]));
            Await(panel.SaveGuideHotkeyAsync(keys[3]));
            guideStatus.Text.Should().Contain("占用");
            Await(settings.LoadGuideHotkeyAsync()).Should().Be(keys[2]);
            Dispatch(panel.GuideShortcutId);
            ((TextBlock)panel.FindName("ToastText")).Text.Should().Be("请先追踪一个阵容");
            Await(panel.InitEnemyHotkeyAsync());
            Assert.Equal("未设置（点击录入）", panel.EnemyHotkeyBox.Text);
            foreach (var (key, conflict) in new[] { (keys[0], "截屏录入"), (keys[1], "助手"), (keys[2], "攻略讲解") })
            {
                Await(panel.SaveEnemyHotkeyAsync(key));
                panel.EnemyHotkeyStatus.Text.Should().Contain(conflict).And.Contain("冲突");
                Assert.Null(Await(settings.LoadEnemyHotkeyAsync()));
            }
            Await(panel.SaveGuideHotkeyAsync(null));
            var originalId = panel.RecognitionShortcutId;
            Dispatch(originalId); scans.Should().Be(1); hides.Should().Be(0);
            Dispatch(panel.AssistantShortcutId); hides.Should().Be(1); scans.Should().Be(1);

            Await(panel.SaveRecognitionHotkeyAsync(keys[1]));
            status.Text.Should().Contain("冲突");
            Await(settings.LoadRecognitionHotkeyAsync()).Should().Be(keys[0]);
            Await(panel.SaveRecognitionHotkeyAsync(keys[3]));
            status.Text.Should().Contain("占用").And.Contain("原设置保留");
            Await(settings.LoadRecognitionHotkeyAsync()).Should().Be(keys[0]);
            using (var locked = new FileStream(Path.Combine(folder, "settings", "recognition-hotkey.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Await(panel.SaveRecognitionHotkeyAsync(keys[2]));
                status.Text.Should().Contain("保存失败");
            }
            Await(settings.LoadRecognitionHotkeyAsync()).Should().Be(keys[0]);
            Dispatch(originalId); scans.Should().Be(2);
            Await(panel.SaveRecognitionHotkeyAsync(keys[2]));
            Await(settings.LoadRecognitionHotkeyAsync()).Should().Be(keys[2]);
            Dispatch(originalId); scans.Should().Be(2, "the old message id must no longer trigger a scan");
            Dispatch(panel.RecognitionShortcutId); scans.Should().Be(3);
            var scanButton = (Button)((RunBanView)panel.FindName("RunBanView")).FindName("ManualScanButton");
            scanButton.ToolTip.ToString().Should().Contain(box.Text);

            Assert.Equal("截屏录入快捷键", AutomationProperties.GetName(box));
            Assert.Equal("清除截屏录入快捷键", panel.ClearRecognitionHotkeyButton.ToolTip);
            Assert.Equal("识别小怪快捷键", AutomationProperties.GetName(panel.EnemyHotkeyBox));
            VerifyGuide(panel, theme, night, keys[0]);
            var reads = 0;
            panel.EnemyVm.RoundEnemyReadRequested += () => { reads++; return Task.CompletedTask; };
            var readButton = panel.TrackingView.DeployPage.RoundEnemyPanel.ReadButton;
            Assert.Same(readButton.Command, panel.EnemyVm.RequestRoundEnemyReadCommand);
            Await(panel.SaveEnemyHotkeyAsync(keys[0]));
            Assert.Equal(keys[0], Await(new SettingsManager(folder).LoadEnemyHotkeyAsync()));
            Assert.DoesNotContain("未设置", panel.EnemyHotkeyBox.Text);
            Await(panel.SaveGuideHotkeyAsync(keys[0]));
            guideStatus.Text.Should().Contain("识别小怪").And.Contain("冲突");
            Await(panel.SaveGuideHotkeyAsync(null));
            panel.ReleaseEnemyHotkey();
            Await(panel.InitEnemyHotkeyAsync());
            Assert.Equal("快捷键已启用", panel.EnemyHotkeyStatus.Text);
            var enemyId = panel.EnemyShortcutId;
            Dispatch(enemyId);
            Assert.Equal(1, reads);
            panel.EnemyVm.RoundEnemies = new RoundEnemyInfo(3, []) { IsReading = true };
            Dispatch(enemyId);
            Assert.Equal(1, reads);
            panel.EnemyVm.RoundEnemies = null;
            panel.EnemyHotkeyBox.Focus(); Pump();
            var invalid = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), Environment.TickCount, Key.F12)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            panel.EnemyHotkeyBox.RaiseEvent(invalid);
            Assert.True(invalid.Handled);
            Assert.Contains("原设置保留", panel.EnemyHotkeyStatus.Text);
            Assert.Equal(keys[0], Await(settings.LoadEnemyHotkeyAsync()));
            Dispatch(panel.AssistantShortcutId);
            panel.EnemyHotkeyStatus.Text.Should().Contain("助手").And.Contain("冲突");
            Dispatch(enemyId);
            Assert.Equal(1, reads);
            panel.ClearEnemyHotkeyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!panel.EnemyHotkeyBox.IsEnabled && DateTime.UtcNow < deadline) Pump();
            Assert.True(panel.EnemyHotkeyBox.IsEnabled);
            Assert.Equal("未设置（点击录入）", panel.EnemyHotkeyBox.Text);
            Assert.Null(Await(settings.LoadEnemyHotkeyAsync()));
            panel.ClearEnemyHotkeyButton.Focus(); Pump();
            Dispatch(enemyId);
            Assert.Equal(1, reads);
            Assert.Equal(3, scans);
            var section = (FrameworkElement)panel.FindName("QuickRecognitionPanel");
            section.BringIntoView(); Pump();
            box.Focus(); Pump();
            box.IsKeyboardFocusWithin.Should().BeTrue();
            Dispatch(panel.RecognitionShortcutId); scans.Should().Be(3, "recording a shortcut must not start recognition");
            Dispatch(panel.AssistantShortcutId); hides.Should().Be(1);
            status.Text.Should().Contain("冲突");
            ((Button)panel.FindName("ClearRecognitionHotkeyButton")).Focus(); Pump();
            panel.ReleaseRecognitionHotkey();
            Await(panel.InitRecognitionHotkeyAsync());
            status.Text.Should().Be("快捷键已启用");
            foreach (var width in new[] { 280, 360, 400 })
            {
                panel.Width = width; Pump(); section.BringIntoView(); Pump();
                Desc<TextBlock>(section).Select(t => t.Text).Should().Contain("窗口显隐", "隐藏 / 显示助手", "隐藏 / 显示攻略讲解", "对局识别", "截屏录入", "识别小怪");
                foreach (var input in Desc<TextBox>(section))
                {
                    input.ActualHeight.Should().Be(28);
                    input.Padding.Should().Be(new Thickness(8, 3, 8, 3));
                    var bounds = input.TransformToAncestor(section).TransformBounds(new Rect(0, 0, input.ActualWidth, input.ActualHeight));
                    bounds.Right.Should().BeLessThanOrEqualTo(section.ActualWidth + 0.5);
                }
                Save(section, theme, night, width.ToString());
            }
            panel.Width = 376;
            panel.Height = Math.Min(650, SystemParameters.WorkArea.Height);
            panel.SettingsScroll.ScrollToTop(); Pump();
            var toastDeadline = DateTime.UtcNow.AddSeconds(5);
            while (panel.ToastBorder.IsVisible && DateTime.UtcNow < toastDeadline) { Pump(); Thread.Sleep(10); }
            Assert.False(panel.ToastBorder.IsVisible);
            if (theme == GameShopTheme.Terminal && night)
            {
                Assert.Same(panel.FindResource("TitleChipBrush"), panel.SettingsButton.Background);
                Assert.Equal(((SolidColorBrush)panel.FindResource("AccentBrush")).Color,
                    ((SolidColorBrush)panel.SettingsButton.Foreground).Color);
            }
            Save((FrameworkElement)panel.Content, theme, night, "Settings-376");
            ((Button)panel.FindName("ClearRecognitionHotkeyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!box.IsEnabled && DateTime.UtcNow < until) Pump();
            box.IsEnabled.Should().BeTrue();
            status.Text.Should().Be("已清除快捷键");
            Await(settings.LoadRecognitionHotkeyAsync()).Should().BeNull();
            box.Text.Should().Contain("未设置");
            Dispatch(panel.RecognitionShortcutId); scans.Should().Be(3);
            scanButton.ToolTip.ToString().Should().Contain("未设置快捷键");
            Await(settings.LoadAssistantHotkeyAsync()).Should().Be(keys[1]);
        }
        finally
        {
            panel.ReleaseEnemyHotkey(); panel.ReleaseGuideHotkey(); panel.ReleaseRecognitionHotkey(); panel.ReleaseAssistantHotkey();
            foreach (var key in keys) User32.UnregisterHotKey(blocker.Handle, (int)key.VirtualKey);
            panel.Close(); Directory.Delete(folder, true);
        }
    }

    private static void VerifyGuide(SidePanelWindow panel, GameShopTheme theme, bool night, AssistantHotkey key)
    {
        var lineup = new Lineup
        {
            Name = "6维3精3奥2灵2坚", Slots = [new() { OperatorName = "鸿雪" }],
            EditorStages = [
                new() { Id = "opening", Name = "开局", StartRound = 1, EndRound = 2 },
                new() { Id = "early", Name = "前期", StartRound = 3, EndRound = 5,
                    OperationIdea = "1. 第 3 回合先升 3 本，拿维多利亚与奥术过渡。\n2. 留住卡达和蛇屠箱扛前排，经济留够利息再搜。" },
                new() { Id = "mid", Name = "中期", StartRound = 6, EndRound = 9 },
                new() { Id = "final", Name = "成型阵容", IsFinal = true }
            ]
        };
        Await(panel.LineupVm.AddOrUpdateAsync(lineup));
        panel.TrackingVm.TrackLineup(lineup);
        panel.ShowTrackingGuide(false);
        var guide = Assert.Single(Application.Current.Windows.OfType<TrackingGuideWindow>());
        guide.Opacity = 0;
        guide.ShowInTaskbar = false;
        try
        {
            Pump();
            var chip = guide.GuideHotkeyChip;
            Assert.Equal("显隐快捷键：未设置 · 去设置", chip.Content);
            Assert.Contains("设置 → 按键", chip.ToolTip.ToString());
            guide.Tabs.Children.OfType<Button>().Single(b => b.Content.ToString()!.StartsWith("前期")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Contains("维多利亚", guide.Notes.Text);
            Assert.Equal("已置顶", guide.PinButton.Content);
            if (theme == GameShopTheme.Ursus && !night)
            {
                Assert.Equal(((SolidColorBrush)guide.FindResource("TitleDecorBrush")).Color,
                    ((SolidColorBrush)guide.PinButton.Background).Color);
                Assert.Equal(Colors.White, ((SolidColorBrush)guide.PinButton.Foreground).Color);
            }
            Save((FrameworkElement)guide.Content, theme, night, "TrackingGuideWindow-unset");
            panel.Hide();
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Assert.True(panel.IsVisible && panel.SettingsPanel.IsVisible && panel.KeySettingsPage.IsVisible);
            Assert.Equal(2, panel.SettingsCategoryList.SelectedIndex);
            panel.SettingsCategoryList.SelectedIndex = 1;
            panel.WindowState = WindowState.Minimized;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Assert.Equal(WindowState.Normal, panel.WindowState);
            Assert.True(panel.KeySettingsPage.IsVisible);
            Await(panel.SaveGuideHotkeyAsync(key));
            Assert.Equal($"显隐：{panel.GuideHotkeyBox.Text}", chip.Content);
            Assert.Contains(panel.GuideHotkeyBox.Text, chip.ToolTip.ToString());
            guide.Notes.AppendText("\n3. 中期优先补齐前排。");
            Save((FrameworkElement)guide.Content, theme, night, "TrackingGuideWindow-set");
            panel.ReleaseGuideHotkey();
            Await(panel.InitGuideHotkeyAsync());
            Assert.Equal($"显隐：{panel.GuideHotkeyBox.Text}", chip.Content);
            Await(panel.SaveGuideHotkeyAsync(null));
            Assert.Equal("显隐快捷键：未设置 · 去设置", chip.Content);
            guide.Width = guide.MinWidth;
            guide.PinButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(guide.Topmost);
            Assert.Equal("置顶", guide.PinButton.Content);
            guide.Notes.Text = string.Join("\n", Enumerable.Repeat("测试多行讲解", 40));
            Pump();
            var scroll = Assert.IsType<ScrollViewer>(guide.Notes.Template.FindName("PART_ContentHost", guide.Notes));
            Assert.Same(guide.FindResource("SidePanelScrollViewer"), scroll.Style);
            Assert.True(scroll.ScrollableHeight > 0);
            Assert.True(chip.ActualWidth > 0);
            Assert.True(guide.FollowButton.TranslatePoint(new Point(guide.FollowButton.ActualWidth, 0), guide).X
                < guide.FontValue.TranslatePoint(new Point(), guide).X);
            Save((FrameworkElement)guide.Content, theme, night, "TrackingGuideWindow-narrow");
        }
        finally { guide.Close(); Pump(); }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Await(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump();
        task.IsCompleted.Should().BeTrue(); task.GetAwaiter().GetResult();
    }
    private static T Await<T>(Task<T> task) { Await((Task)task); return task.GetAwaiter().GetResult(); }
    private static IEnumerable<T> Desc<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T item) yield return item;
            foreach (var nested in Desc<T>(child)) yield return nested;
        }
    }
    private static void Save(FrameworkElement view, GameShopTheme theme, bool night, string name)
    {
        var until = DateTime.UtcNow.AddMilliseconds(300);
        while (DateTime.UtcNow < until) { Pump(); Thread.Sleep(5); }
        var directory = Path.Combine(TestOutput.Directory, "recognition-hotkey"); Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(view.RenderSize);
            context.DrawRectangle((Brush)view.FindResource("PanelBackgroundBrush"), null, bounds);
            context.DrawRectangle(new VisualBrush(view), null, bounds);
        }
        bitmap.Render(drawing);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] > 0).Should().BeGreaterThan(pixels.Length / 40, "the preview must contain the rendered settings cards");
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, $"{theme}-{night}-{name}.png")); encoder.Save(file);
    }
}
