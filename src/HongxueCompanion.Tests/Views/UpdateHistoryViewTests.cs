using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class UpdateHistoryViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task RendersAndFoldsVersions(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => Verify(theme, night), $"UpdateHistory-{theme}-{night}");

    internal static void Verify(GameShopTheme theme, bool night)
    {
        var appearance = new SidebarAppearance(); WindowUiScale.Initialize(appearance);
        ThemeManager.Apply(theme, night);
        var entries = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"));
        entries.Should().HaveCount(36); entries[0].Version.Should().Be("v1.13.1"); entries[^1].Version.Should().Be("v1.0.0");
        entries.Single(entry => entry.Version == "v1.9.4").Content.Should().Contain("HongxueCompanion.exe").And.Contain("反馈与诊断").And.Contain("新增").And.Contain("修复").And.Contain("修改");
        entries.Single(entry => entry.Version == "v1.9.3").Content.Should().Contain("单阶段支持最大15人");
        entries[0].Content.Should().Contain("## 下载与使用").And.Contain("HongxueCompanion.CaptureHelper.exe")
            .And.Contain("免装系统 .NET 运行时即可正常运行")
            .And.Contain("v1.12.3、v1.12.4、v1.13.0 用户可在助手内直接检查并自动增量更新");
        entries[1].Version.Should().Be("v1.13.0");
        entries[1].Content.Should().Contain("## 下载与使用").And.Contain("旁路实时监听").And.Contain("逐回合复盘")
            .And.Contain("v1.12.2、v1.12.3、v1.12.4 用户可在助手内直接检查并自动增量更新；如手动下载完整包覆盖旧目录，请先完全退出旧版助手（包括托盘中的实例）。");
        entries[2].Version.Should().Be("v1.12.4");
        entries[2].Content.Should().Contain("## 下载与使用")
            .And.Contain("v1.12.1、v1.12.2、v1.12.3 用户可在助手内直接检查并自动增量更新；如手动下载完整包覆盖旧目录，请先完全退出旧版助手（包括托盘中的实例）。");
        entries[3].Content.Should().Contain("## 下载与使用").And.Contain("v1.12.1、v1.12.2 用户可在助手内检查更新，支持增量更新");
        entries[4].Content.Should().Contain("## 下载与使用").And.Contain("v1.12.1 用户可在助手内检查更新，支持增量更新");
        entries[5].Content.Should().Contain("## 下载与使用").And.Contain("v1.12.0 用户可在助手内检查更新，支持增量更新");
        entries[6].Content.Should().Contain("## 下载与使用").And.Contain("v1.11.0 用户可在助手内检查更新，支持增量更新");
        entries[7].Content.Should().Contain("## 下载与使用").And.Contain("v1.10.5 用户可在助手内检查更新，支持增量更新");
        entries[8].Content.Should().Contain("## 下载与使用").And.Contain("v1.10.4 用户可在助手内检查更新，支持增量更新");
        entries[9].Content.Should().Contain("## 下载与使用").And.Contain("v1.10.3 用户可在助手内检查更新，支持增量更新");
        entries[10].Content.Should().Contain("## 下载与使用").And.Contain("v1.10.2 用户可在助手内检查更新（支持增量更新）");
        entries[11].Content.Should().Contain("v1.10.1 用户可在助手内检查更新（支持增量更新）");
        entries.Skip(12).Should().OnlyContain(entry => !entry.Content.Contains("## 下载"));
        var directory = Path.Combine(TestOutput.Directory, "update-history"); Directory.CreateDirectory(directory);
        var window = new UpdateHistoryWindow(entries) { Height = 600, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            window.Show(); Pump();
            var list = (ItemsControl)window.FindName("HistoryItems");
            var expanders = Descendants<Expander>(list).ToArray();
            expanders.Should().HaveCount(entries.Count); expanders[0].IsExpanded.Should().BeTrue();
            expanders.Skip(1).Should().OnlyContain(item => !item.IsExpanded);
            Save(window, Path.Combine(directory, $"{theme}-{night}-latest.png"));
            var toggle = Descendants<ToggleButton>(expanders[0]).First();
            toggle.FocusVisualStyle.Should().BeNull();
            var header = (TextBlock)expanders[0].Header;
            InlineText(header).Should().Contain(entries[0].Version).And.Contain($"{entries[0].PublishedDate:yyyy-MM-dd}");
            Descendants<TextBlock>(expanders[0]).Select(InlineText).Should().OnlyContain(t => !t.Contains(entries[0].Title));
            var linksCard = Descendants<TextBlock>(expanders[0]).Single(item => item.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any());
            var history = (ScrollViewer)window.FindName("HistoryScroll");
            Assert.Same(window.FindResource("SidePanelScrollViewer"), history.Style);
            history.ScrollToVerticalOffset(linksCard.TransformToAncestor(history).Transform(new Point()).Y - 20);
            Pump();
            Save(window, Path.Combine(directory, $"{theme}-{night}-links.png"));
            history.ScrollToTop(); Pump();
            toggle.IsChecked = false; Pump(); expanders[0].IsExpanded.Should().BeFalse();
            Descendants<ToggleButton>(expanders[1]).First().IsChecked = true; Pump(); expanders[1].IsExpanded.Should().BeTrue();
            Save(window, Path.Combine(directory, $"{theme}-{night}-previous.png"));
            expanders[0].IsExpanded = true; Pump(); expanders[1].IsExpanded.Should().BeTrue("versions fold independently");
            var text = Descendants<TextBlock>(expanders[0]).First(item => item.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any());
            text.Inlines.OfType<System.Windows.Documents.Hyperlink>().Select(link => link.NavigateUri.Host).Should().Equal("qm.qq.com", "mirrorchyan.com");
            var background = ((SolidColorBrush)window.FindResource("CardBackgroundBrush")).Color;
            var ratio = Ratio(((SolidColorBrush)text.Foreground).Color, background);
            ratio.Should().BeGreaterThanOrEqualTo(4.5);
            var hint = (TextBlock)window.FindName("HintText");
            var footer = (Border)hint.Parent;
            var footerRatio = Ratio(((SolidColorBrush)hint.Foreground).Color,
                Composite(((SolidColorBrush)footer.Background).Color, ((SolidColorBrush)window.Background).Color));
            footerRatio.Should().BeGreaterThanOrEqualTo(4.5);
            File.WriteAllText(Path.Combine(directory, $"contrast-{theme}-{night}.json"), JsonSerializer.Serialize(new { Content = ratio, Hint = footerRatio }));
            window.Width = 300; window.Height = 360; Pump();
            foreach (var scale in new[] { .75, 1.5 })
            {
                appearance.UiScale = scale; WindowUiScale.Refresh(appearance); Pump();
                WindowUiScale.ScaleOf(window).Should().BeApproximately(scale, .001);
                var scroll = (ScrollViewer)window.FindName("HistoryScroll");
                scroll.ScrollableHeight.Should().BeGreaterThan(0);
                Save(window, Path.Combine(directory, $"{theme}-{night}-small-{scale}.png"));
            }
        }
        finally { window.Close(); appearance.UiScale = 1; WindowUiScale.Refresh(appearance); }
    }

    internal static string InlineText(TextBlock text) => new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text;
    internal static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    internal static void Save(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(root.RenderSize));
        bitmap.Render(background); bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
    internal static Color Composite(Color a, Color b) => Color.FromRgb((byte)Math.Round(a.R * a.A / 255.0 + b.R * (1 - a.A / 255.0)),
        (byte)Math.Round(a.G * a.A / 255.0 + b.G * (1 - a.A / 255.0)), (byte)Math.Round(a.B * a.A / 255.0 + b.B * (1 - a.A / 255.0)));
    internal static double Ratio(Color a, Color b)
    {
        static double Channel(byte value) { var x = value / 255.0; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); }
        static double L(Color x) => .2126 * Channel(x.R) + .7152 * Channel(x.G) + .0722 * Channel(x.B);
        return (Math.Max(L(a), L(b)) + .05) / (Math.Min(L(a), L(b)) + .05);
    }
}
