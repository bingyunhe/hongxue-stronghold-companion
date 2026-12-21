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
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task RendersScrollableNotesAndShortcuts(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var entries = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"));
        var entry = entries.Single(item => item.Version == "v1.10.3");
        var info = new UpdateInfo(entry.Version, entry.Version[1..], entry.Content, "https://example.test/a.zip", "a.zip", null);
        var opened = new List<string>();
        var dialog = new UpdateDialog(info, opened.Add) { ShowActivated = false, Opacity = 0, Left = -20000, Top = -20000 };
        try
        {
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
            Save(dialog, Path.Combine(TestOutput.Directory, $"update-dialog-{theme}-{night}.png"));
            var scroll = Descendants<ScrollViewer>(dialog).Single();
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
        }
        finally { dialog.Close(); }
    }, $"UpdateDialog-{theme}-{night}");

    [Theory]
    [InlineData(0.75, false)]
    [InlineData(1.0, false)]
    [InlineData(1.25, true)]
    [InlineData(1.5, true)]
    public Task ProgressAndRetryFit(double scale, bool night) =>
        ui.RunAsync(() => PageScaleDialogViewTests.VerifyUpdateLayout(scale, night), $"UpdateProgress-{scale}-{night}");
}
