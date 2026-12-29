using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;
using static HongxueCompanion.Tests.Views.GameDataHotReloadTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class CrashRecoveryViewTests(WpfTestHost ui)
{
    private static readonly string Folder = Path.Combine(TestOutput.Directory, "crash-recovery");

    [Fact]
    [Trait("Layer", "ThemeMatrix")]
    public Task BannerAndChecksAcrossThemes() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var settings = new SettingsManager(folder.FullName);
        WindowUiScale.Initialize(new SidebarAppearance());
        var panel = UpdateAndTrayTests.CreatePanel(settings);
        panel.Height = 520;
        var crash = CrashReportStore.TrySave(folder.FullName, new InvalidOperationException("模拟异常"), "Dispatcher", true)!;
        const string checks = "旁路组件：在位 · 普通权限 · 已启用，未连接\n数字签名：未签名\n配置目录：可写　目录隔离：已隔离";
        var report = new FeedbackReport("本机环境自检\n" + checks, "", new(DateTimeOffset.Now, "商店", [], "模拟结果"))
            { LocalChecks = checks, Crash = crash };
        var dialog = new FeedbackWindow(report) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            await panel.InitCrashRecoveryAsync();
            panel.Show();
            dialog.ShowCrashIssue();
            dialog.Show();
            Pump();
            Assert.Equal(1, dialog.FeedbackTabs.SelectedIndex);
            Assert.Equal(crash.Summary, dialog.DescriptionBox.Text);
            Assert.True(panel.CrashBanner.IsVisible);
            var root = (Border)dialog.Content;
            Directory.CreateDirectory(Folder);
            foreach (var theme in new[] { GameShopTheme.Closure, GameShopTheme.Terminal, GameShopTheme.Ursus })
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                Pump();
                var label = $"{theme}-{(night ? "dark" : "light")}";
                var contrast = new Dictionary<string, double>();
                foreach (var width in new[] { 280, 310, 400 })
                {
                    panel.Width = width;
                    panel.UpdateLayout();
                    Assert.Equal(width, panel.SidebarRoot.ActualWidth, 0);
                    Assert.True(panel.CrashLabel.ActualWidth >= panel.CrashLabel.DesiredSize.Width - 6.5);
                    double right = 0;
                    foreach (FrameworkElement item in new FrameworkElement[] { panel.CrashLabel, panel.ExportCrash, panel.DismissCrash })
                    {
                        var rect = item.TransformToAncestor(panel.CrashBanner).TransformBounds(new Rect(item.RenderSize));
                        Assert.InRange(rect.Left, right - .5, panel.CrashBanner.ActualWidth - rect.Width + .5);
                        Assert.InRange(rect.Top, -.5, panel.CrashBanner.ActualHeight - rect.Height + .5);
                        right = rect.Right;
                    }
                    if (width == 310)
                        Check(panel.SidebarRoot, "banner-310", (panel.CrashLabel, -3), (panel.ExportCrash, 4), (panel.DismissCrash, 3));
                    else if (theme == GameShopTheme.Closure && width == (night ? 400 : 280))
                        UiVisualAssertions.SaveOptional(Render(panel.SidebarRoot), Path.Combine(Folder, $"{label}-banner-{width}.png"));
                }
                Assert.True(dialog.EnvironmentDetails.IsVisible);
                Assert.True(dialog.DescriptionBox.ActualHeight >= 89);
                Check(root, "issue", (dialog.EnvironmentTitle, -3), (dialog.EnvironmentDetails, -3));
                File.WriteAllText(Path.Combine(Folder, $"contrast-{label}.json"), JsonSerializer.Serialize(contrast));

                void Check(FrameworkElement surface, string name, params (FrameworkElement Element, double X)[] items)
                {
                    foreach (var (element, _) in items) UiVisualAssertions.EnsureVisibleForContrast(element);
                    var image = Render(surface);
                    if (theme == GameShopTheme.Closure)
                        UiVisualAssertions.SaveOptional(image, Path.Combine(Folder, $"{label}-{name}.png"));
                    foreach (var (element, x) in items)
                    {
                        var ink = element is TextBlock text ? text.Foreground : ((Button)element).Foreground;
                        UiVisualAssertions.VerifyContrast(contrast, element.Name, image, element, surface, ink,
                            new Point(x, element.ActualHeight / 2));
                    }
                }
            }
            var panelDpi = VisualTreeHelper.GetDpi(panel);
            var dialogDpi = VisualTreeHelper.GetDpi(dialog);
            panel.Width = 280;
            dialog.Width = 500;
            dialog.Height = 360;
            var scroller = (ScrollViewer)((TabItem)dialog.FeedbackTabs.Items[1]).Content;
            foreach (var dpi in new[] { 96, 120, 144 })
            {
                var scale = new DpiScale(dpi / 96d, dpi / 96d);
                VisualTreeHelper.SetRootDpi(dialog, scale);
                VisualTreeHelper.SetRootDpi(panel, scale);
                Pump();
                Assert.Equal(dpi, VisualTreeHelper.GetDpi(panel.CrashLabel).PixelsPerInchX, 2);
                Assert.True(panel.CrashLabel.TranslatePoint(new Point(panel.CrashLabel.ActualWidth, 0), panel.ExportCrash).X <= 0);
                Assert.True(panel.ExportCrash.TranslatePoint(new Point(panel.ExportCrash.ActualWidth, 0), panel.DismissCrash).X <= 0);
                UiVisualAssertions.EnsureVisibleForContrast(dialog.EnvironmentDetails, scroller);
                Assert.True(dialog.ExportButton.IsVisible);
            }
            VisualTreeHelper.SetRootDpi(dialog, dialogDpi);
            VisualTreeHelper.SetRootDpi(panel, panelDpi);
            Pump(); // Complete the queued WindowUiScale update before closing the HWND.
            dialog.FeedbackTabs.SelectedIndex = 2;
            Assert.Contains("崩溃摘要", dialog.PreviewBox.Text);
            Assert.Contains(checks, dialog.PreviewBox.Text);
            dialog.Close();
            Assert.True(panel.CrashBanner.IsVisible);
            panel.DismissCrash.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => !panel.CrashBanner.IsVisible);
            Assert.Null(CrashReportStore.TryRead(folder.FullName));
        }
        finally { dialog.Close(); panel.Close(); folder.Delete(true); }
    }), nameof(BannerAndChecksAcrossThemes));

    private static RenderTargetBitmap Render(FrameworkElement root)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen())
            drawing.DrawRectangle((Brush)root.FindResource("PanelBackgroundBrush"), null, new Rect(root.RenderSize));
        image.Render(background);
        image.Render(root);
        return image;
    }
}
