using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class UpdateProxyViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task SaveClearAndRecover(GameShopTheme theme, bool night)
        => ui.RunAsync(() => UpdateAndTrayTests.VerifyUpdateProxy(theme, night), $"UpdateProxy-{theme}-{night}");
}

internal static class UpdateAndTrayTests
{
    internal static void VerifyUpdateProxy(GameShopTheme theme, bool night)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var directory = Directory.CreateTempSubdirectory("update-proxy-");
        var settings = new SettingsManager(directory.FullName);
        var original = UpdateService.CustomProxy;
        var panel = CreatePanel(settings, new SidebarAppearance { Theme = theme, Night = new() { [theme] = night } });
        try
        {
            panel.Width = 376;
            panel.Height = 600;
            panel.InitUpdateProxy(Await(settings.LoadUpdateProxyAsync()));
            panel.Show();
            ThemeManager.Apply(theme, night);
            panel.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.SettingsCategoryList.SelectedIndex = 3;
            WaitForAnimation();
            var box = panel.UpdateProxyBox;
            var save = panel.SaveUpdateProxyButton;
            var status = panel.UpdateProxyStatus;
            var hint = Descendants<TextBlock>((Grid)box.Parent).Single(t => t.Text == "例如：http://127.0.0.1:7890");
            hint.IsVisible.Should().BeTrue();
            box.ActualHeight.Should().Be(28);
            box.ActualWidth.Should().Be(panel.MirrorChyanCdkBox.ActualWidth);
            save.ActualHeight.Should().Be(box.ActualHeight);
            status.Text.Should().Contain("自动跟随系统代理");
            Capture("empty");
            VerifyGitHubToken(panel, settings, theme, night);

            Submit(" http://127.0.0.1:7890 ");
            UpdateService.CustomProxy.Should().Be(new Uri("http://127.0.0.1:7890"));
            hint.IsVisible.Should().BeFalse();
            Submit("socks5://127.0.0.1:1080");
            var saved = Await(new SettingsManager(directory.FullName).LoadUpdateProxyAsync());
            saved.Should().Be(new Uri("socks5://127.0.0.1:1080"));
            UpdateService.CustomProxy.Should().Be(saved);
            panel.InitUpdateProxy(null);
            panel.InitUpdateProxy(saved);
            box.Text.Should().Be("socks5://127.0.0.1:1080");
            status.Text.Should().Contain("已启用更新代理");
            Capture("saved");

            Submit("ftp://localhost:1080");
            status.Text.Should().Contain("代理地址无效");
            status.Foreground.Should().BeSameAs(panel.FindResource("DangerBrush"));
            UpdateService.CustomProxy.Should().Be(saved);
            Await(settings.LoadUpdateProxyAsync()).Should().Be(saved);
            Capture("invalid");

            using (File.Open(Path.Combine(directory.FullName, "settings", "update-proxy.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                Submit("127.0.0.1:7891");
            status.Text.Should().Contain("保存失败");
            status.Foreground.Should().BeSameAs(panel.FindResource("DangerBrush"));
            UpdateService.CustomProxy.Should().Be(saved);
            Await(settings.LoadUpdateProxyAsync()).Should().Be(saved);

            Submit("  ");
            box.Text.Should().BeEmpty();
            hint.IsVisible.Should().BeTrue();
            status.Foreground.Should().BeSameAs(panel.FindResource("TextSecondaryBrush"));
            status.Text.Should().Contain("自动跟随系统代理");
            UpdateService.CustomProxy.Should().BeNull();
            Await(settings.LoadUpdateProxyAsync()).Should().BeNull();

            void Submit(string input)
            {
                box.Text = input;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AwaitWhen(() => save.IsEnabled && box.IsEnabled);
                Pump();
            }

            void Capture(string state)
            {
                panel.SettingsScroll.ScrollToTop();
                Pump();
                var root = panel.SidebarRoot;
                var size = root.RenderSize;
                size.Width.Should().Be(376);
                var full = new Size(size.Width, Math.Ceiling(size.Height + panel.SettingsScroll.ScrollableHeight) + 2);
                root.Measure(full);
                root.Arrange(new Rect(full));
                Save(root, $"UpdateProxy-{theme}-{night}-{state}");
                root.Measure(size);
                root.Arrange(new Rect(size));
                Pump();
            }
        }
        finally
        {
            UpdateService.SetCustomProxy(original);
            panel.Close();
            directory.Delete(true);
        }
    }

    private static void VerifyGitHubToken(SidePanelWindow panel, SettingsManager settings, GameShopTheme theme, bool night)
    {
        var box = panel.GitHubTokenBox;
        var button = panel.SaveGitHubTokenButton;
        var status = panel.GitHubTokenStatus;
        Assert.Same(panel.MirrorChyanCdkBox.Style, box.Style);
        Assert.Equal(panel.MirrorChyanCdkBox.ActualHeight, box.ActualHeight);
        Assert.Equal(panel.MirrorChyanCdkBox.ActualWidth, box.ActualWidth);
        Assert.Equal(Visibility.Collapsed, status.Visibility);
        Assert.Equal("https://github.com/settings/tokens/new?description=HongxueCompanion", panel.GitHubTokenLink.NavigateUri.AbsoluteUri);
        Assert.Equal("获取 Token", Assert.IsType<Run>(panel.GitHubTokenLink.Inlines.Single()).Text);
        var title = Descendants<TextBlock>(panel.AboutSettingsPage).Single(t => t.Text == "更新与网络");
        var heading = Descendants<TextBlock>(panel.AboutSettingsPage).Single(t => t.Text == "GitHub Token（选填）");
        Assert.True(heading.TranslatePoint(new Point(), panel.UpdateProxyBox).Y > panel.UpdateProxyBox.ActualHeight);
        var store = new GitHubTokenStore(settings.PreferencesDirectory);
        var input = Guid.NewGuid().ToString("N");
        box.Password = input;
        SaveInput();
        Assert.True(Await(store.LoadAsync()) == input);
        Assert.Equal(Visibility.Visible, status.Visibility);
        Assert.Contains("已保存（本机加密）", status.Text);
        Assert.DoesNotContain(input, status.Text);
        var scroll = panel.SettingsScroll;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + title.TranslatePoint(new Point(), scroll).Y - 8);
        Pump();
        Assert.True(title.TranslatePoint(new Point(), scroll).Y >= 0);
        var card = (Border)((StackPanel)status.Parent).Parent;
        Assert.True(card.TranslatePoint(new Point(0, card.ActualHeight), scroll).Y <= scroll.ActualHeight);
        Save(panel.SidebarRoot, $"UpdateNetwork-{theme}-{night}");
        SaveInput();
        Assert.False(store.HasSavedToken);
        Assert.Equal(Visibility.Collapsed, status.Visibility);

        void SaveInput()
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitWhen(() => button.IsEnabled && box.IsEnabled);
            Pump();
            Assert.True(box.Password.Length == 0);
        }
    }

    public static void Verify()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Path.Combine(Path.GetTempPath(), "update-tray-ui-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsManager(folder);
        var panel = CreatePanel(settings);
        panel.Height = 600;
        var overlay = new Window { ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        var oldFeed = Environment.GetEnvironmentVariable(UpdateService.FeedOverrideVariable);
        try
        {
            panel.Show();
            overlay.Show();
            Pump();
            var hwnd = new WindowInteropHelper(panel).Handle;
            using (var tray = new AssistantTray(panel, overlay))
            {
                tray.VisibilityChanged += () => { if (!panel.IsAssistantHidden) overlay.Show(); };
                var iconField = typeof(AssistantTray).GetField("_icon", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var originalIcon = iconField.GetValue(tray)!;
                var noIcon = iconField.GetValue(tray)!;
                noIcon.GetType().GetField("Icon")!.SetValue(noIcon, IntPtr.Zero);
                iconField.SetValue(tray, noIcon);
                tray.Toggle();
                panel.IsAssistantHidden.Should().BeFalse("without a tray recovery icon the panel must stay visible");
                IsWindowVisible(hwnd).Should().BeTrue();
                iconField.SetValue(tray, originalIcon);
                Await(panel.InitAssistantHotkeyAsync());
                ((TextBox)panel.FindName("AssistantHotkeyBox")).Text.Should().Contain("未设置");
                var keys = new List<AssistantHotkey>();
                using var blocker = new HwndSource(new HwndSourceParameters("shortcut conflict test"));
                for (uint key = 0x70; key < 0x7B && keys.Count < 3; key++)
                {
                    if (!User32.RegisterHotKey(blocker.Handle, (int)key, 7 | 0x4000, key)) continue;
                    keys.Add(new AssistantHotkey(7, key));
                }
                keys.Should().HaveCount(3, "need three unused test shortcuts");
                Await(settings.SaveAssistantHotkeyAsync(keys[1]));
                Await(panel.InitAssistantHotkeyAsync());
                ((TextBlock)panel.FindName("AssistantHotkeyStatus")).Text.Should().Contain("未生效").And.Contain("占用");
                Await(panel.SaveAssistantHotkeyAsync(null));
                Await(settings.LoadAssistantHotkeyAsync()).Should().BeNull("an occupied saved shortcut must still be clearable");
                User32.UnregisterHotKey(blocker.Handle, (int)keys[0].VirtualKey);
                User32.UnregisterHotKey(blocker.Handle, (int)keys[2].VirtualKey);
                try
                {
                    Await(panel.SaveAssistantHotkeyAsync(keys[0]));
                    Await(settings.LoadAssistantHotkeyAsync()).Should().Be(keys[0]);
                    Await(panel.SaveAssistantHotkeyAsync(keys[1]));
                    ((TextBlock)panel.FindName("AssistantHotkeyStatus")).Text.Should().Contain("占用").And.Contain("原设置保留");
                    Await(settings.LoadAssistantHotkeyAsync()).Should().Be(keys[0]);
                    Await(panel.SaveRecognitionHotkeyAsync(keys[2]));
                    Await(panel.SaveAssistantHotkeyAsync(keys[2]));
                    ((TextBlock)panel.FindName("AssistantHotkeyStatus")).Text.Should().Contain("截屏录入");
                    Await(settings.LoadAssistantHotkeyAsync()).Should().Be(keys[0]);
                    Await(panel.SaveRecognitionHotkeyAsync(null));
                    var activeId = panel.AssistantShortcutId;
                    SendMessage(hwnd, User32.WM_HOTKEY, activeId, IntPtr.Zero);
                    panel.IsAssistantHidden.Should().BeTrue();
                    IsWindowVisible(hwnd).Should().BeFalse();
                    overlay.IsVisible.Should().BeTrue("hiding the assistant keeps in-game tracking visible");
                    SendMessage(hwnd, User32.WM_HOTKEY, activeId, IntPtr.Zero);
                    panel.IsAssistantHidden.Should().BeFalse();
                    IsWindowVisible(hwnd).Should().BeTrue();
                    overlay.IsVisible.Should().BeTrue();
                    using (var lockedSettings = new FileStream(Path.Combine(folder, "settings", "assistant-hotkey.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        Await(panel.SaveAssistantHotkeyAsync(keys[2]));
                        ((TextBlock)panel.FindName("AssistantHotkeyStatus")).Text.Should().Contain("保存失败").And.Contain("原设置保留");
                    }
                    Await(settings.LoadAssistantHotkeyAsync()).Should().Be(keys[0]);
                    Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
                    Await(panel.SaveAssistantHotkeyAsync(keys[2]));
                    User32.RegisterHotKey(blocker.Handle, (int)keys[0].VirtualKey, 7, keys[0].VirtualKey).Should().BeTrue("changing releases the old shortcut");
                    User32.UnregisterHotKey(blocker.Handle, (int)keys[0].VirtualKey);
                    panel.ReleaseAssistantHotkey();
                    Await(panel.InitAssistantHotkeyAsync());
                    ((TextBlock)panel.FindName("AssistantHotkeyStatus")).Text.Should().Be("快捷键已启用");
                    Await(panel.SaveAssistantHotkeyAsync(null));
                    Await(settings.LoadAssistantHotkeyAsync()).Should().BeNull();
                    User32.RegisterHotKey(blocker.Handle, (int)keys[2].VirtualKey, 7, keys[2].VirtualKey).Should().BeTrue("clearing releases the shortcut");
                    User32.UnregisterHotKey(blocker.Handle, (int)keys[2].VirtualKey);

                    var guideLineup = new Lineup { Name = "快捷键测试", Slots = [new() { OperatorName = "鸿雪" }] };
                    panel.TrackingVm.TrackLineup(guideLineup);
                    Await(panel.SaveGuideHotkeyAsync(keys[2]));
                    var guideId = panel.GuideShortcutId;
                    var foreground = User32.GetForegroundWindow();
                    SendMessage(hwnd, User32.WM_HOTKEY, guideId, IntPtr.Zero); Pump();
                    var guide = Application.Current.Windows.OfType<TrackingGuideWindow>().Single();
                    User32.GetForegroundWindow().Should().Be(foreground, "reading a guide must not take keyboard focus");
                    ((TextBox)guide.FindName("Notes")).Text = "托盘前的草稿";
                    tray.Toggle(); guide.IsVisible.Should().BeFalse();
                    SendMessage(hwnd, User32.WM_HOTKEY, guideId, IntPtr.Zero); Pump();
                    guide.IsVisible.Should().BeTrue();
                    IsWindowVisible(hwnd).Should().BeFalse("only the guide is restored from the tray");
                    SendMessage(hwnd, User32.WM_HOTKEY, guideId, IntPtr.Zero);
                    tray.Restore(); guide.IsVisible.Should().BeFalse();
                    var savedWindowCount = Application.Current.Windows.OfType<TrackingGuideWindow>().Count();
                    panel.ShowTrackingGuide(false); panel.ShowTrackingGuide(false); Pump();
                    Application.Current.Windows.OfType<TrackingGuideWindow>().Should().HaveCount(savedWindowCount);
                    ((TextBox)guide.FindName("Notes")).Text.Should().Be("托盘前的草稿");
                    guide.Close(); panel.ReleaseGuideHotkey();

                    var editor = new Window { Owner = panel, ShowActivated = false, ShowInTaskbar = false, Opacity = 0,
                        Content = new TextBox { Text = "未保存的阵容" }, Left = -20000, Top = -20000 };
                    var modalReturned = false;
                    panel.Dispatcher.BeginInvoke(() =>
                    {
                        tray.Toggle();
                        IsWindowVisible(new WindowInteropHelper(editor).Handle).Should().BeFalse();
                        Pump();
                        modalReturned.Should().BeFalse("hiding must not end the modal editor");
                        SendMessage(hwnd, 0x8000 + 73, IntPtr.Zero, new IntPtr(0x400));
                        panel.IsAssistantHidden.Should().BeFalse("tray activation restores");
                        ((TextBox)editor.Content).Text.Should().Be("未保存的阵容");
                        IsWindowVisible(new WindowInteropHelper(editor).Handle).Should().BeTrue();
                        editor.Close();
                    });
                    editor.ShowDialog();
                    modalReturned = true;
                    // Screenshot capture may temporarily hide the panel before the shortcut arrives.
                    panel.Hide();
                    tray.Toggle();
                    tray.Restore();
                    panel.IsVisible.Should().BeTrue();
                }
                finally { User32.UnregisterHotKey(blocker.Handle, (int)keys[1].VirtualKey); }
            }

            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            var address = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}";
            Environment.SetEnvironmentVariable(UpdateService.FeedOverrideVariable, address + "/latest");
            var feed = Task.Run(() => Respond(server, 200, JsonSerializer.Serialize(new
            {
                tag_name = "v99.9.9", body = "测试版本说明", assets = new[] {
                    new { name = "test-win-x64.zip", browser_download_url = address + "/package.zip" } }
            })));
            Await(panel.CheckForUpdatesAsync(true));
            Await(feed);
            server.Pending().Should().BeFalse("detection must not download the package");
            ((TextBlock)panel.FindName("UpdateStatusText")).Text.Should().Contain("选择下载");
            var bannerAction = Descendants<Button>(panel).Single(b => Descendants<TextBlock>(b).Any(t => t.Name == "UpdateActionText"));
            var requestServed = false;
            Assert.True(panel.UpdateBanner.IsVisible);
            VerifyBannerColors(panel);
            ((Button)panel.FindName("SkipVersionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // The click handler collapses the banner only after the write finishes.
            AwaitWhen(() => panel.UpdateBanner.Visibility == Visibility.Collapsed);
            Assert.Equal("v99.9.9", Await(settings.LoadSkippedVersionAsync()));
            ((Border)panel.FindName("UpdateBanner")).Visibility.Should().Be(Visibility.Collapsed);
            server.Pending().Should().BeFalse("skipping the version must not download");
            panel.PresentAvailableUpdate(new UpdateInfo("v99.9.9", "99.9.9", "测试版本说明", address + "/package.zip", "test-win-x64.zip", address + "/checksums"));
            panel.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<UpdateDialog>().Single();
                ((ProgressBar)dialog.FindName("DialogProgress")).Visibility.Should().Be(Visibility.Collapsed);
                server.Pending().Should().BeFalse("viewing release notes must not download");
                dialog.Close();
            });
            bannerAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            server.Pending().Should().BeFalse("closing notes must not download");
            panel.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<UpdateDialog>().Single();
                var request = Task.Run(() => Respond(server, 404, "unavailable"));
                ((Button)dialog.FindName("DownloadButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Await(request);
                requestServed = true;
                var download = (Task)typeof(SidePanelWindow).GetField("_downloadTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
                Await(download);
                Pump();
                ((TextBlock)dialog.FindName("DownloadHintText")).Text.Should().Contain("404").And.Contain("重试");
                ((Button)dialog.FindName("DownloadButton")).Visibility.Should().Be(Visibility.Visible);
                dialog.Close();
            });
            bannerAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            requestServed.Should().BeTrue("only the explicit download action requests the package");
            // Simulate a ready dialog with no staged script. Both entry points must leave the app open.
            var ready = typeof(SidePanelWindow).GetField("_isDownloadReady", BindingFlags.Instance | BindingFlags.NonPublic)!;
            panel.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<UpdateDialog>().Single();
                ready.SetValue(panel, true);
                dialog.ReportProgress(1);
                dialog.RestartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.IsVisible.Should().BeFalse();
            });
            bannerAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.UpdateStatusText.Text.Should().Contain("更新文件已失效");
            var restartError = panel.UpdateStatusText.Text;
            panel.UpdateStatusText.Text = "";
            ready.SetValue(panel, true);
            bannerAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.UpdateStatusText.Text.Should().Be(restartError);
            panel.IsVisible.Should().BeTrue();
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(GameShopTheme.Closure, night);
                var info = new UpdateInfo("v1.9.5", "1.9.5", "测试更新", address, "full.zip", null)
                {
                    FromMirrorChyan = true, FullSize = 209144815, Delta = new UpdateDelta("delta.zip", address, 7185940)
                };
                var dialog = new UpdateDialog(info) { Owner = panel };
                dialog.Show();
                Pump();
                var hint = (TextBlock)dialog.FindName("DownloadHintText");
                hint.Text.Should().Be("预计下载 7.19 MB（增量包）");
                Save((FrameworkElement)dialog.Content, $"Delta-size-{night}");
                dialog.ReportFailure("本机文件与旧版不一致。重试将下载完整包（209.14 MB）");
                dialog.UpdateLayout();
                Save((FrameworkElement)dialog.Content, $"Delta-fallback-{night}");
                dialog.ReportProgress(0.8);
                dialog.ShowTransferStatus("连接中断，3 秒后自动重试（1/1）");
                dialog.UpdateLayout();
                Save((FrameworkElement)dialog.Content, $"Transfer-retry-{night}");
                dialog.ReportFailure("网络未恢复", true);
                ((Button)dialog.FindName("DownloadButton")).Content.Should().Be("继续下载");
                dialog.UpdateLayout();
                Save((FrameworkElement)dialog.Content, $"Transfer-resume-{night}");
                dialog.Close();
            }
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitForAnimation();
                var settingsPanel = (Border)panel.FindName("SettingsPanel");
                ((TabControl)panel.FindName("SettingsCategoryList")).SelectedIndex = 2;
                Descendants<ScrollViewer>(settingsPanel).First().ScrollToBottom();
                Pump();
                var hotkeyBox = (TextBox)panel.FindName("AssistantHotkeyBox");
                var bounds = hotkeyBox.TransformToAncestor(panel).TransformBounds(new Rect(hotkeyBox.RenderSize));
                bounds.Right.Should().BeLessThanOrEqualTo(panel.ActualWidth);
                bounds.Bottom.Should().BeLessThanOrEqualTo(panel.ActualHeight);
                var title = (Border)panel.FindName("StatusChip");
                Descendants<TextBlock>(title).Should().Contain(t => t.Name == "StatusTerminalText" && t.Text == "终端 ? · 回合 ?");
                var titleBounds = title.TransformToAncestor(panel).TransformBounds(new Rect(title.RenderSize));
                var settingsBounds = ((Button)panel.FindName("SettingsButton")).TransformToAncestor(panel)
                    .TransformBounds(new Rect(((Button)panel.FindName("SettingsButton")).RenderSize));
                titleBounds.Right.Should().BeLessThanOrEqualTo(settingsBounds.Left + 1);
                Save((FrameworkElement)panel.Content, $"{theme}-{night}-settings-280");
                ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitForAnimation();
            }
            var exitTray = new AssistantTray(panel, overlay);
            panel.Close();
            exitTray.Dispose();
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateService.FeedOverrideVariable, oldFeed);
            panel.ReleaseAssistantHotkey();
            panel.ReleaseRecognitionHotkey();
            User32.UnregisterHotKey(new WindowInteropHelper(panel).Handle, 0x4153);
            panel.Close();
            overlay.Close();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static void VerifyBannerColors(SidePanelWindow panel)
    {
        var hover = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",
            BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var action = panel.UpdateActionButton;
        var root = (FrameworkElement)panel.Content;
        var ratios = new Dictionary<string, double>();
        foreach (var theme in Enum.GetValues<GameShopTheme>())
        foreach (var night in new[] { false, true })
        {
            ThemeManager.Apply(theme, night);
            foreach (var over in new[] { true, false })
            {
                action.SetValue(hover, over);
                Pump();
                var bg = Assert.IsType<Border>(action.Template.FindName("bg", action));
                Assert.Same(panel.FindResource("PrimaryActionBrush"), bg.Background);
                Assert.True(panel.SkipVersionButton.TranslatePoint(new Point(panel.SkipVersionButton.ActualWidth, 0), action).X <= 0);
                Assert.True(action.TranslatePoint(new Point(action.ActualWidth, 0), root).X <= root.ActualWidth);
                var key = $"update-{theme}-{night}-{over}";
                var bottom = panel.UpdateBanner.TranslatePoint(new Point(0, panel.UpdateBanner.ActualHeight), root).Y;
                var image = Save(root, key, new Size(root.ActualWidth, bottom));
                UiVisualAssertions.VerifyContrast(ratios, key, image, bg, root, panel.UpdateActionText.Foreground,
                    new Point(4, bg.ActualHeight / 2));
            }
        }
    }

    public static void VerifyMirrorChyanSettings()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Directory.CreateTempSubdirectory("mirrorchyan-settings-ui-").FullName;
        var panel = CreatePanel(new SettingsManager(folder));
        try
        {
            panel.Show();
            ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((TabControl)panel.FindName("SettingsCategoryList")).SelectedIndex = 3;
            WaitForAnimation();
            var cdk = (PasswordBox)panel.FindName("MirrorChyanCdkBox");
            var save = (Button)panel.FindName("SaveMirrorChyanCdkButton");
            var status = (TextBlock)panel.FindName("MirrorChyanCdkStatus");
            var footer = (DockPanel)status.Parent;
            var card = (Border)((StackPanel)footer.Parent).Parent;
            var title = Descendants<TextBlock>(card).Single(text => text.Text == "MirrorChyan CDK（选填）");
            var linkText = (TextBlock)footer.Children[0];
            var link = (Hyperlink)linkText.Inlines.Single();
            ((Run)link.Inlines.Single()).Text.Should().Be("获取CDK");
            link.NavigateUri.AbsoluteUri.Should().Be("https://mirrorchyan.com/?source=hongxue_stronghold_companion_settings");
            const string emptyStatus = "国内下载更快，需要 CDK；不填也能检查更新，下载走 GitHub。";
            status.Text.Should().Be(emptyStatus);
            var slider = (Slider)panel.FindName("UiScaleSlider");
            foreach (var night in new[] { false, true })
            foreach (var scale in new[] { 100, 125 })
            {
                ThemeManager.Apply(GameShopTheme.Closure, night);
                slider.Value = scale;
                panel.Width = scale == 100 ? 310 : 280;
                cdk.Password = "masked-demo";
                Pump();
                cdk.IsVisible.Should().BeTrue();
                cdk.Template.FindName("PART_ContentHost", cdk).Should().BeOfType<ScrollViewer>();
                cdk.CaretBrush.Should().BeSameAs(panel.FindResource("TextPrimaryBrush"));
                cdk.Foreground.Should().BeSameAs(cdk.CaretBrush);
                cdk.ActualHeight.Should().Be(save.ActualHeight);
                cdk.ActualWidth.Should().BeGreaterThan(100);
                var position = save.TransformToAncestor(panel).TransformBounds(new Rect(save.RenderSize));
                position.Right.Should().BeLessThanOrEqualTo(panel.ActualWidth);
                position.Bottom.Should().BeLessThanOrEqualTo(panel.ActualHeight);
                var input = cdk.TranslatePoint(new Point(), card);
                var help = status.TranslatePoint(new Point(), card);
                var action = linkText.TranslatePoint(new Point(), card);
                title.TranslatePoint(new Point(), card).Y.Should().BeLessThan(input.Y);
                help.Y.Should().BeGreaterThanOrEqualTo(input.Y + cdk.ActualHeight);
                action.Y.Should().BeApproximately(help.Y, .5);
                action.X.Should().BeGreaterThanOrEqualTo(help.X + status.ActualWidth - .5);
                (action.X + linkText.ActualWidth).Should().BeLessThanOrEqualTo(card.ActualWidth);
                (help.Y + status.ActualHeight).Should().BeLessThanOrEqualTo(card.ActualHeight);
                status.TextWrapping.Should().Be(TextWrapping.Wrap);
                status.ActualHeight.Should().BeGreaterThan(status.FontSize * 2);
                var panelColor = ((SolidColorBrush)((Border)panel.FindName("SettingsPanel")).Background).Color;
                var surface = Composite(((SolidColorBrush)card.Background).Color, panelColor);
                var background = Luminance(surface);
                foreach (var brush in new[] { title.Foreground, status.Foreground, link.Foreground })
                {
                    var foreground = Luminance(Composite(((SolidColorBrush)brush).Color, surface));
                    ((Math.Max(foreground, background) + .05) / (Math.Min(foreground, background) + .05))
                        .Should().BeGreaterThanOrEqualTo(4.5);
                }
                Save((FrameworkElement)panel.Content, $"MirrorChyan-{night}-settings-{scale}", panel.RenderSize);
            }

            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitWhen(() => save.IsEnabled);
            status.Text.Should().Be("已保存 · 留空保存可清除");
            cdk.Password.Should().BeEmpty();
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitWhen(() => save.IsEnabled);
            status.Text.Should().Be(emptyStatus);
        }
        finally
        {
            panel.Close();
            Directory.Delete(folder, true);
        }

        static Color Composite(Color ink, Color paper)
        {
            var alpha = ink.A / 255.0;
            byte Blend(byte top, byte bottom) => (byte)Math.Round(top * alpha + bottom * (1 - alpha));
            return Color.FromRgb(Blend(ink.R, paper.R), Blend(ink.G, paper.G), Blend(ink.B, paper.B));
        }
        static double Luminance(Color color)
        {
            static double Linear(byte value)
            {
                var normalized = value / 255.0;
                return normalized <= .04045 ? normalized / 12.92 : Math.Pow((normalized + .055) / 1.055, 2.4);
            }
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }
    }

    public static void VerifyBulkLineupDeletion()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Directory.CreateTempSubdirectory("lineup-delete-");
        var settings = new SettingsManager(folder.FullName);
        var panel = CreatePanel(settings);
        try
        {
            panel.Show();
            var vm = panel.LineupVm;
            foreach (var name in new[] { "批量甲", "保留", "批量乙" })
                Await(vm.AddOrUpdateAsync(new Lineup { Id = name, Name = name }));
            vm.SearchText = "批量"; Pump();
            var view = (HongxueCompanion.App.Views.LineupListView)panel.FindName("LineupView");
            void Click(string key) => ((Button)view.FindName(key)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("BulkMode");
            Click("BulkAll");
            foreach (bool confirm in new[] { false, true })
            {
                string message = "";
                panel.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.OfType<ConfirmDialog>().Single();
                    message = ((TextBlock)dialog.FindName("MessageText")).Text;
                    ((Button)dialog.FindName(confirm ? "OkButton" : "CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Click("BulkDelete");
                message.Should().Contain("2 套");
                AwaitWhen(() => view.IsEnabled);
                vm.Lineups.Count.Should().Be(confirm ? 1 : 3);
            }
            var store = new LineupStore(Path.Combine(folder.FullName, "lineups"), vm.Calculator.EquipmentRules);
            Await(store.LoadAllAsync()).Select(l => l.Name).Should().Equal("保留");
            Directory.GetFiles(Path.Combine(folder.FullName, "backups", "lineups"), "*.deleted.bak").Should().HaveCount(2);
        }
        finally { panel.Close(); folder.Delete(true); }
    }

    internal static SidePanelWindow CreatePanel(SettingsManager settings, SidebarAppearance? appearance = null)
    {
        var folder = settings.DirectoryPath;
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        return new SidePanelWindow(new OperatorBrowseViewModel(), new EquipmentBrowseViewModel(), new TrackingViewModel(),
            new GameStateViewModel(), new BanViewModel(), new EnemyViewModel(),
            new LineupViewModel(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new LineupShareService(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], settings,
            GameShopTheme.Terminal, new SidePanelPositionSettings { FreeMovement = true }, appearance: appearance)
        {
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000, Width = 280, Height = 900
        };
    }

    private static void Respond(TcpListener server, int status, string body)
    {
        using var client = server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
        while (!string.IsNullOrEmpty(reader.ReadLine())) { }
        var bytes = Encoding.UTF8.GetBytes(body);
        var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        stream.Write(headers);
        stream.Write(bytes);
    }

    private static void WaitForAnimation()
    {
        var delay = Task.Delay(300);
        Await(delay);
        Pump();
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void AwaitWhen(Func<bool> complete)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!complete() && DateTime.UtcNow < deadline) Pump();
        complete().Should().BeTrue();
    }
    private static void Await(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump();
        task.IsCompleted.Should().BeTrue("asynchronous operation must finish");
        task.GetAwaiter().GetResult();
    }
    private static T Await<T>(Task<T> task) { Await((Task)task); return task.GetAwaiter().GetResult(); }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }
    private static BitmapSource Save(FrameworkElement view, string name, Size? viewport = null)
    {
        var folder = Path.Combine(TestOutput.Directory, "update-tray-previews");
        Directory.CreateDirectory(folder);
        var size = viewport ?? view.RenderSize;
        var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(output);
        return image;
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
}
