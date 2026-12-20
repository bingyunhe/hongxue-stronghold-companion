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
}
