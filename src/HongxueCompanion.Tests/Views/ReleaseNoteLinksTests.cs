using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FluentAssertions;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class ReleaseNoteLinksTests(WpfTestHost ui)
{
    private const string Invite = "https://qm.qq.com/q/x5Z2uPdJRK";
    private const string Mirror = "https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion";
    private const string Shortcuts = $"[QQ群]({Invite})\n\n已有 CDK [Mirror酱]({Mirror})";

    [Fact]
    public Task RendersNestedMarkdownAndLegacyHistory() => ui.RunAsync(() =>
    {
        var panel = new StackPanel();
        ReleaseNoteLinks.RenderBlocks(panel, "\r\n# v1.12.1\r\n## 新增\r\n- 条目\r\n  - **标题**和`code`", Assert.Fail, Assert.Fail);
        panel.Children.Count.Should().Be(3);
        var first = (Grid)panel.Children[1];
        var nested = (Grid)panel.Children[2];
        nested.Margin.Left.Should().BeGreaterThan(first.Margin.Left);
        nested.ColumnDefinitions[0].Width.IsAbsolute.Should().BeTrue();
        ((TextBlock)nested.Children[0]).Text.Should().Be("◦");
        var body = (TextBlock)nested.Children[1];
        Grid.GetColumn(body).Should().Be(1);
        body.TextWrapping.Should().Be(TextWrapping.Wrap);
        body.Inlines.OfType<Bold>().Should().ContainSingle();
        body.Inlines.OfType<Run>().Should().Contain(run => run.Text == "code" && run.FontWeight == FontWeights.SemiBold);
        InlineText(body).Should().Be("标题和code");

        var entries = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"));
        foreach (var entry in entries)
        {
            ReleaseNoteLinks.RenderBlocks(panel, entry.Content, Assert.Fail, Assert.Fail);
            var rows = panel.Children.OfType<Grid>().ToArray();
            rows.Should().HaveCount(entry.Content.Split('\n').Count(line => line.TrimStart().StartsWith("- ") ||
                line.TrimStart().StartsWith('•')), entry.Version);
            var texts = Descendants<TextBlock>(panel).Select(InlineText).ToArray();
            texts.Should().NotBeEmpty();
            string.Join("\n", texts).Should().NotContain("## ").And.NotContain("**").And.NotContain("`").And.NotContain("](https:");
            if (entry.Version == "v1.10.1")
            {
                panel.Children.OfType<Border>().Select(b => b.Child).OfType<TextBlock>()
                    .Select(t => t.Text).Should().ContainInOrder("新增", "修改", "修复");
                ((TextBlock)rows[0].Children[0]).Text.Should().Be("•");
                InlineText((TextBlock)rows[0].Children[1]).Should().StartWith("游戏连接");
            }
        }
    }, nameof(RendersNestedMarkdownAndLegacyHistory));

    [Fact]
    public Task OnlyWhitelistedLinksOpenAndClientFallsBackToInvite() => ui.RunAsync(() =>
    {
        var panel = new StackPanel();
        var opened = new List<string>();
        var errors = new List<string>();
        bool failClient = false, failBrowser = false;
        ReleaseNoteLinks.RenderBlocks(panel, Shortcuts + "\n[其他](https://example.org/)", address =>
        {
            opened.Add(address);
            if (address.StartsWith("mqqapi:") ? failClient : failBrowser) throw new Win32Exception(1155);
        }, errors.Add);
        var links = Descendants<TextBlock>(panel).SelectMany(t => t.Inlines.OfType<Hyperlink>()).ToArray();
        links.Select(link => link.NavigateUri.AbsoluteUri).Should().Equal(Invite, Mirror);
        links[0].Parent.Should().BeSameAs(links[1].Parent);
        opened.Should().BeEmpty();
        links[0].RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        opened.Should().ContainSingle().Which.Should().StartWith("mqqapi:").And.Contain("uin=1104531618");
        failClient = true;
        links[0].RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        links[1].RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        opened.Skip(1).Should().Equal(opened[0], Invite, Mirror);
        errors.Should().BeEmpty();
        failBrowser = true;
        foreach (var link in links) link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        errors.Should().HaveCount(2);
        errors[0].Should().Contain("1104531618");
        errors[1].Should().Contain(Mirror);
    }, nameof(OnlyWhitelistedLinksOpenAndClientFallsBackToInvite));

    [Fact]
    public Task ContrastFollowsAllSixPalettes() => ui.RunAsync(() =>
    {
        var panel = new StackPanel();
        ReleaseNoteLinks.RenderBlocks(panel, $"## 新增\n## 修改\n## 修复\n{Shortcuts}\n## 下载与使用\n运行 `app.exe`", Assert.Fail, Assert.Fail);
        var contrasts = new Dictionary<string, double>();
        foreach (var theme in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus, GameShopTheme.Closure })
        foreach (var night in new[] { false, true })
        {
            ThemeManager.Apply(theme, night);
            Pump();
            var card = ((SolidColorBrush)panel.FindResource("CardBackgroundBrush")).Color;
            var ratios = new List<double>();
            foreach (var border in panel.Children.OfType<Border>())
            {
                var brush = (SolidColorBrush)border.Background;
                var tint = brush.Color;
                tint.A = (byte)Math.Round(tint.A * brush.Opacity);
                var background = Composite(tint, card);
                foreach (var text in Descendants<TextBlock>(border))
                {
                    ratios.Add(Ratio(((SolidColorBrush)text.Foreground).Color, background));
                    foreach (var link in text.Inlines.OfType<Hyperlink>())
                        ratios.Add(Ratio(((SolidColorBrush)link.Foreground).Color, background));
                }
            }
            ratios.Should().HaveCount(8);
            contrasts[$"{theme}-{night}"] = ratios.Min();
            ratios.Min().Should().BeGreaterThanOrEqualTo(4.5, $"{theme}-{night}");
        }
        File.WriteAllText(Path.Combine(TestOutput.Directory, "contrast-release-notes.json"), JsonSerializer.Serialize(contrasts));
    }, nameof(ContrastFollowsAllSixPalettes));
}
