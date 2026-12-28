using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using FluentAssertions;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class UpdateDialogTests(WpfTestHost ui)
{
    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task RendersScrollableNotesAndShortcuts(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var entries = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"));
        var entry = entries.Single(item => item.Version == "v1.10.3");
        var info = new UpdateInfo(entry.Version, entry.Version[1..], entry.Content, "https://example.test/a.zip", "a.zip", null)
        {
            PreviousReleases = entries.SkipWhile(r => r != entry).Skip(1).Take(2)
                .Select(r => new PreviousRelease(r.Version, r.PublishedDate, r.Content + "\n## 下载与使用\n不应出现")).ToArray()
        };
        var opened = new List<string>();
        var dialog = new UpdateDialog(info, opened.Add) { ShowActivated = false, Opacity = 0, Left = -20000, Top = -20000 };
        try
        {
            Assert.Equal(540, dialog.Width);
            Assert.NotEmpty(dialog.CurrentVersionText.Text);
            Assert.Equal(info.Version, dialog.LatestVersionText.Text);
            // Pair the fixture with its preceding release instead of displaying the test host's version.
            dialog.CurrentVersionText.Text = "1.10.2";
            dialog.Show();
            Pump();
            var host = dialog.ReleaseNotesHost;
            var texts = Descendants<TextBlock>(host).ToArray();
            string.Join("\n", texts.Select(InlineText)).Should().Contain("赛季信息").And.NotContain("**")
                .And.NotContain(entry.Title).And.NotContain("下载与使用").And.NotContain(".zip");
            var body = texts.Single(t => InlineText(t).StartsWith("赛季信息"));
            body.FontSize.Should().Be(11);
            body.LineHeight.Should().Be(18);
            Assert.True(dialog.DownloadButton.IsVisible);
            Assert.Equal("下载更新", dialog.DownloadButton.Content);
            Assert.False(dialog.RestartActions.IsVisible);
            Save(dialog, Path.Combine(TestOutput.Directory, $"update-dialog-{theme}-{night}.png"));
            var scroll = Descendants<ScrollViewer>(dialog).Single();
            Assert.Equal(340, scroll.MaxHeight);
            Assert.Same(dialog.FindResource("SidePanelScrollViewer"), scroll.Style);
            var actionsRow = Assert.IsType<DockPanel>(dialog.DownloadActions.Parent);
            Assert.Same(dialog.FindResource("DialogFooter"), Assert.IsType<Border>(actionsRow.Parent).Style);
            Assert.Same(dialog.FindResource("SuccessTintBrush"), Assert.IsType<Border>(dialog.LatestVersionText.Parent).Background);
            scroll.ScrollableHeight.Should().BePositive();
            scroll.ScrollToBottom();
            Pump();
            scroll.ScrollableWidth.Should().Be(0);
            var links = texts.Single(t => t.Inlines.OfType<Hyperlink>().Any());
            links.TransformToAncestor(scroll).TransformBounds(new Rect(links.RenderSize)).Bottom.Should().BeLessThanOrEqualTo(scroll.ActualHeight);
            links.Inlines.OfType<Hyperlink>().Last().RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            opened.Should().ContainSingle().Which.Should().StartWith("https://mirrorchyan.com/");
            Save(dialog, Path.Combine(TestOutput.Directory, $"update-dialog-links-{theme}-{night}.png"));
            var history = Descendants<Expander>(dialog.HistorySection).ToArray();
            Assert.Equal(2, history.Length);
            Assert.All(history, item => Assert.False(item.IsExpanded));
            var height = dialog.ActualHeight;
            foreach (var item in history)
            {
                var release = Assert.IsType<PreviousRelease>(item.DataContext);
                var header = Descendants<TextBlock>(item).Select(InlineText).ToArray();
                Assert.Contains(release.TagName, header);
                Assert.Contains(release.PublishedDate!.Value.ToString("yyyy-MM-dd"), header);
                var toggle = Assert.Single(Descendants<System.Windows.Controls.Primitives.ToggleButton>(item));
                toggle.IsChecked = true;
                Pump();
                Assert.True(item.IsExpanded);
                item.BringIntoView(new Rect(0, 0, 1, 1));
                Pump();
                var previous = string.Join("\n", Descendants<TextBlock>((Border)item.Content).Select(InlineText));
                previous.Should().NotBeEmpty().And.NotContain("下载与使用").And.NotContain("不应出现").And.NotContain("**");
                Assert.Equal(height, dialog.ActualHeight);
                Assert.Equal(0, scroll.ScrollableWidth);
                Save(dialog, Path.Combine(TestOutput.Directory, $"history-{release.TagName}-{theme}-{night}.png"));
                toggle.IsChecked = false;
                Pump();
                Assert.False(item.IsExpanded);
            }
            scroll.ScrollToTop();
            dialog.ReportProgress(1);
            Pump();
            Assert.False(dialog.DownloadButton.IsVisible);
            Assert.False(dialog.DialogProgress.IsVisible);
            Assert.False(dialog.ProgressPercentText.IsVisible);
            Assert.True(dialog.RestartButton.IsVisible);
            Assert.True(dialog.LaterButton.IsVisible);
            Assert.Equal("立即重启", dialog.RestartButton.Content);
            Assert.Equal("稍后", dialog.LaterButton.Content);
            Assert.Same(dialog.FindResource("DialogPrimaryButton"), dialog.RestartButton.Style);
            Assert.Same(dialog.FindResource("DialogSecondaryButton"), dialog.LaterButton.Style);
            Save(dialog, Path.Combine(TestOutput.Directory, $"update-dialog-ready-{theme}-{night}.png"));
        }
        finally { dialog.Close(); }
    }, $"UpdateDialog-{theme}-{night}");

    [Fact]
    public Task ShortNotesKeepTheirHeightWhenHistoryExpands() => ui.RunAsync(() =>
    {
        var info = new UpdateInfo("v2.0", "2.0", "短公告", "", "", null)
        {
            PreviousReleases = [new("v1.9", null, string.Join("\n", Enumerable.Repeat("历史更新", 30)))]
        };
        var dialog = new UpdateDialog(info) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        try
        {
            dialog.Show();
            Pump();
            var height = dialog.ActualHeight;
            Assert.True(dialog.NotesScroll.ActualHeight < 340);
            Assert.Single(Descendants<Expander>(dialog.HistorySection)).IsExpanded = true;
            Pump();
            Assert.Equal(height, dialog.ActualHeight);
            Assert.True(dialog.NotesScroll.ScrollableHeight > 0);
        }
        finally { dialog.Close(); }
    }, nameof(ShortNotesKeepTheirHeightWhenHistoryExpands));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ReadyActionsCloseAndOnlyRestartRequestsInstallation(bool restart) => ui.RunAsync(() =>
    {
        var info = new UpdateInfo("v9.0", "9.0", "短公告", "https://example.test/u.zip", "u.zip", null);
        var dialog = new UpdateDialog(info) { ShowActivated = false, Opacity = 0 };
        Assert.Equal(Visibility.Collapsed, dialog.HistorySection.Visibility);
        var requests = 0;
        dialog.RestartRequested += () =>
        {
            Assert.False(dialog.IsVisible);
            requests++;
        };
        try
        {
            dialog.Show();
            Pump();
            var scroll = Descendants<ScrollViewer>(dialog).Single();
            Assert.InRange(scroll.ActualHeight, 1, scroll.MaxHeight - 1);
            dialog.ReportTransfer(new(100, 100, 100));
            Assert.False(dialog.RestartActions.IsVisible);
            dialog.ReportProgress(0.99);
            Assert.True(dialog.DialogProgress.IsVisible);
            Assert.True(dialog.ProgressPercentText.IsVisible);
            Assert.False(dialog.DownloadButton.IsVisible);
            Assert.False(dialog.RestartButton.IsVisible);
            dialog.ReportProgress(1);
            Pump();
            (restart ? dialog.RestartButton : dialog.LaterButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(dialog.IsVisible);
            Assert.Equal(restart ? 1 : 0, requests);
        }
        finally { dialog.Close(); }
    }, $"UpdateDialog-action-{restart}");

    [Theory]
    [InlineData(0.75, false)]
    [InlineData(1.0, false)]
    [InlineData(1.25, true)]
    [InlineData(1.5, true)]
    public Task ProgressAndRetryFit(double scale, bool night) =>
        ui.RunAsync(() => PageScaleDialogViewTests.VerifyUpdateLayout(scale, night), $"UpdateProgress-{scale}-{night}");
}
