using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Tests.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using CultureInfo = System.Globalization.CultureInfo;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Theory]
    [InlineData(710, 400, 80, 800, 0, 1080, 400)]
    [InlineData(-120, 300, -400, 0, -900, 0, -300)]
    [InlineData(500, 900, 100, 700, 0, 800, 0)]
    [InlineData(800, 600, 700, 900, 0, 1080, 300)]
    [InlineData(970, 400, 50, 1200, 0, 1000, 600)]
    [InlineData(150, 160, 100, 700, 0, 800, 150)]
    public void LongTooltipFitsSidebarAndMonitor(double trigger, double height, double top, double bottom, double workTop, double workBottom, double expected) =>
        Assert.Equal(expected, PanelToolTip.ClampTop(trigger, height, top, bottom, workTop, workBottom));

    [Theory]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task SklandHistory_RendersSeasonAndRecordsAtNarrowWidths(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => SklandHistoryViewTests.VerifyTheme(theme, night), $"Skland-history-{theme}-{night}");

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "I")]
    [InlineData(5, "II")]
    public Task SklandHistory_DerivesStuntGradeFromMatchMembers(int elites, string grade) =>
        ui.RunAsync(() => SklandHistoryViewTests.VerifyStunt(elites, grade), $"Skland-history-stunt-{elites}");

    [Fact]
    public Task SklandHistory_DefaultChartShowsPlayableDataAndAllowsAnEmptyDifficulty() =>
        ui.RunAsync(SklandHistoryViewTests.VerifyChartDefaults, nameof(SklandHistory_DefaultChartShowsPlayableDataAndAllowsAnEmptyDifficulty));

    [Fact]
    public Task SklandHistory_FiltersCachedRecordsAndOpensTheRealLineupEditor() =>
        ui.RunAsync(SklandHistoryViewTests.VerifyFiltersAndImport, nameof(SklandHistory_FiltersCachedRecordsAndOpensTheRealLineupEditor));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task SklandHistory_SyncCapturesRawResponseAndKeepsAccountArchives(bool useEditor, bool rejectDirect) =>
        ui.RunAsync(() => SklandHistoryViewTests.VerifySync(useEditor, rejectDirect), $"Skland-history-sync-{useEditor}-{rejectDirect}");

    [Fact]
    public Task SklandHistory_AutoSyncKeepsArchiveOnSecondRejection() =>
        ui.RunAsync(SklandHistoryViewTests.VerifyRejectedSync, nameof(SklandHistory_AutoSyncKeepsArchiveOnSecondRejection));

    [Theory]
    [InlineData("NORMAL", "规程等级 5-8")]
    [InlineData("HARD", "规程等级 9-14")]
    [InlineData("ABYSS", "规程等级 15-20")]
    [InlineData("8", "规程等级 8")]
    public Task SklandHistory_DisplaysSoloDifficulty(string code, string label) =>
        ui.RunAsync(() => SklandHistoryViewTests.VerifySoloDifficulty(code, label), $"Skland-difficulty-{code}");

    [Fact]
    public Task SklandHistory_LoginImmediatelySyncsWithoutASecondClick() =>
        ui.RunAsync(SklandHistoryViewTests.VerifyLoginSync, nameof(SklandHistory_LoginImmediatelySyncsWithoutASecondClick));

    [Fact]
    public Task SklandHistory_PublishLogsInBeforeOpeningPreview() =>
        ui.RunAsync(SklandHistoryViewTests.VerifyPublishLogin, nameof(SklandHistory_PublishLogsInBeforeOpeningPreview));
}

[Collection("WPF")]
public sealed class SklandHistoryViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task NarrowHistoryCards(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture("ABYSS", extraMatches: 10);
        var archive = fixture.Cache.Read("fixture");
        fixture.Cache.MergeAndSave("fixture", archive.Where(r => r.Id.StartsWith("older-", StringComparison.Ordinal))
            .Select((row, i) => row with { StrategyId = i < 6 ? "band_copy" : "band_bonus",
                Covenants = i == 0 ? [new("精准", 999)] : row.Covenants }));
        ThemeManager.Apply(theme, night);
        var panel = fixture.Panel;
        panel.Width = 376;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        var root = (FrameworkElement)panel.Content;
        var view = panel.HistoryView;
        var folder = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "history-376"));
        var contrasts = new Dictionary<string, double>();
        RenderTargetBitmap Capture(string page)
        {
            Pump(panel);
            var image = Render(root, panel.Background);
            Save(image, Path.Combine(folder.FullName, $"{theme}-{night}-{page}.png"));
            return image;
        }

        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.RunInfoTab.Content).Opacity >= 0.999);
        view.SectionTabs.SelectedIndex = 0;
        var season = Capture("season");
        VerifyContrast(contrasts, "nickname", season, view.Nickname, root, view.Nickname.Foreground, new Point(-2, 1));
        Assert.True(view.Status.IsVisible);
        Assert.InRange(root.ActualWidth, 374, 378);
        Assert.Equal("12", view.Games.Text);
        Assert.Equal("8%", view.Completion.Text);
        if (theme == GameShopTheme.Closure)
        {
            Assert.Contains("#Barlow Semi Condensed", view.Games.FontFamily.Source);
            Assert.Equal(view.Games.FontFamily, view.Completion.FontFamily);
        }
        AssertWithin(root, view.GameTime);
        AssertWithin(root, view.DistributionButton);
        view.Status.Text = "同步完成 · 读取 100 局";
        view.SyncBadge.Visibility = Visibility.Visible;
        view.Updated.Text = "更新于 12-21 02:45";
        Capture("synced");
        Assert.False(view.Status.IsVisible);
        AssertWithin(root, view.SyncBadge);
        var size = root.RenderSize;
        var full = new Size(size.Width, size.Height + view.SeasonScroll.ScrollableHeight);
        root.Measure(full);
        root.Arrange(new Rect(full));
        Save(Render(root, panel.Background), Path.Combine(folder.FullName, $"{theme}-{night}-overview.png"));
        root.Measure(size);
        root.Arrange(new Rect(size));
        Click(view.DistributionButton);
        view.DistributionPanel.BringIntoView();
        Capture("distribution");
        Assert.Equal("收起 ▴", view.DistributionButton.Content);
        Assert.Equal(9, Descendants<ProgressBar>(view.DistributionPanel).Count(p => p.ActualHeight == 5));
        Click(view.DistributionButton);
        view.Bonds.BringIntoView();
        Capture("preferences");
        Assert.Equal("幻画为真", Descendants<TextBlock>(view.Strategies).First(t => t.Text is "幻画为真" or "众志合一").Text);
        Assert.Equal("乌萨斯", Descendants<TextBlock>(view.Bonds).First(t => t.Text is "乌萨斯" or "精准").Text);
        Assert.Equal(5, view.Operators.Items.Count);
        Assert.True(view.Operators.TranslatePoint(new Point(), view.Bonds).Y > view.Bonds.ActualHeight);
        Assert.True(view.ChartTitle.TranslatePoint(new Point(), view.Operators).Y > view.Operators.ActualHeight);
        var faces = Descendants<Image>(view.Operators).Where(i => i.Name == "Face").ToArray();
        Assert.Equal(5, faces.Length);
        Assert.All(faces, face => Assert.Null(face.OpacityMask));
        double CenterX(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth / 2, 0), root).X;
        var center = CenterX(faces[0]);
        var strategy = Descendants<Image>(view.Strategies).First();
        var bond = Descendants<CovenantIcon>(view.Bonds).First();
        Assert.Equal(new Size(22, 22), strategy.RenderSize);
        Assert.Equal(new Size(20, 20), bond.RenderSize);
        Assert.Equal(center, CenterX(strategy), 0.1);
        Assert.Equal(center, CenterX(bond), 0.1);
        double Left(FrameworkElement element) => element.TranslatePoint(new Point(), root).X;
        double Right(FrameworkElement element) => Left(element) + element.ActualWidth;
        void CheckMetrics()
        {
            var first = Descendants<Border>(view.Strategies).First(b => b.Name == "Metric");
            foreach (var section in new[] { view.Strategies, view.Bonds, view.Operators })
            {
                var metrics = Descendants<Border>(section).Where(b => b.Name is "Metric" or "WinRate").ToArray();
                Assert.Equal(section.Items.Count, metrics.Length);
                foreach (var metric in metrics)
                {
                    Assert.Equal(Left(first), Left(metric), 0.1);
                    Assert.Equal(Right(first), Right(metric), 0.1);
                    var text = Assert.IsType<TextBlock>(metric.Child);
                    Assert.Equal(CenterX(metric), CenterX(text), 0.1);
                    text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(text.DesiredSize.Width <= metric.ActualWidth - metric.Padding.Left - metric.Padding.Right, text.Text);
                    var row = (DockPanel)metric.Parent;
                    var count = row.Children.OfType<TextBlock>().Single(t => t.Text.EndsWith(" 场", StringComparison.Ordinal));
                    Assert.Equal(Left(first) - 10, Right(count), 0.1);
                    var arrow = row.Children.OfType<TextBlock>().Single(t => t.Text == "›");
                    Assert.Equal(section == view.Bonds ? Visibility.Visible : Visibility.Hidden, arrow.Visibility);
                }
            }
        }
        CheckMetrics();
        var pick = Descendants<TextBlock>(view.Operators).Single(t => t.Text == "出场 100%");
        Assert.Equal(center + 21, Left(pick), 0.1);
        Assert.Contains(Descendants<TextBlock>(view.Operators), t => t.Text == "12 场");
        Assert.Contains(Descendants<TextBlock>(view.Bonds), t => t.Text == "最高 999");
        foreach (var (section, name) in new[] { (view.Strategies, "幻画为真"), (view.Bonds, "乌萨斯"), (view.Operators, "角峰") })
        {
            var label = Descendants<TextBlock>(section).Single(t => t.IsVisible && t.Text == name);
            Assert.Equal(center + 14 + 7, label.TranslatePoint(new Point(), root).X, 0.1);
        }
        Assert.All(faces, face =>
        {
            Assert.NotNull(face.Source);
            Assert.Equal(28, face.ActualWidth, 0.1);
            Assert.Equal(28, face.ActualHeight, 0.1);
        });
        foreach (var order in new[] { view.StrategyOrder, view.BondOrder, view.OperatorOrder })
        {
            Assert.Equal(0, order.SelectedIndex);
            order.SelectedIndex = 1;
            Pump(panel);
            var header = (DockPanel)order.Parent;
            Assert.Equal(((ListBoxItem)order.SelectedItem).Content, header.Children.OfType<TextBlock>().Single().Text);
            AssertWithin(root, order);
        }
        view.Operators.BringIntoView();
        Capture("strongest");
        CheckMetrics();
        Assert.Equal("众志合一", Descendants<TextBlock>(view.Strategies).First(t => t.Text is "幻画为真" or "众志合一").Text);
        Assert.Equal("精准", Descendants<TextBlock>(view.Bonds).First(t => t.Text is "乌萨斯" or "精准").Text);
        Assert.Contains(Descendants<TextBlock>(view.Operators), t => t.Text == "胜率 100%");
        Click(Descendants<Button>(view.Bonds).First());
        Assert.True(view.DetailsCard.IsVisible);
        Click(view.BackButton);
        view.SectionTabs.SelectedIndex = 1;
        var records = Capture("records");
        AssertWithin(root, view.StrategyFilter);
        AssertWithin(root, view.CountText);
        Assert.Equal("全部策略", view.StrategyFilter.Text);
        Assert.True(view.Status.IsVisible);
        var match = MatchCards(view).First();
        var next = MatchCards(view).Skip(1).First();
        var rounds = new[] { match, next }.Select(card => Descendants<TextBlock>(card)
            .Single(t => t.Text.EndsWith(" 回合", StringComparison.Ordinal))).ToArray();
        Assert.Equal(["15 回合", "9 回合"], rounds.Select(t => t.Text));
        Assert.Equal(48, rounds[0].ActualWidth, 0.1);
        Assert.Equal(rounds[0].ActualWidth, rounds[1].ActualWidth, 0.1);
        Assert.Equal(Left(Descendants<Image>(match).Single(i => i.Name == "LabelImage")),
            Left(Descendants<Image>(next).Single(i => i.Name == "LabelImage")), 0.1);
        Assert.Equal(Left(Descendants<TextBlock>(match).Single(t => t.Text == "众志合一")),
            Left(Descendants<TextBlock>(next).Single(t => t.Text == "众志合一")), 0.1);
        var result = Descendants<TextBlock>(match).Single(t => t.Text == "模拟完成");
        VerifyContrast(contrasts, "result", records, result, root, result.Foreground, new Point(-2, 1));
        AssertWithin(root, match);
        var slots = Descendants<Border>(match).Where(b => b.Name == "Slot").ToArray();
        Assert.Equal(8, slots.Length);
        AvatarStripAssertions.Check(slots, 8);
        Assert.All(slots, slot => Assert.Equal(new CornerRadius(0), slot.CornerRadius));
        Assert.Contains(slots, b => b.BorderThickness == new Thickness(1.5));
        Assert.Contains(Descendants<Border>(match), b => b.Name == "Elite" && b.IsVisible);
        Assert.Contains(Descendants<CovenantIcon>(match), icon => icon.Covenant == "乌萨斯");
        Click(Descendants<Button>(match).Single(b => Equals(b.Content, "☆")));
        Pump(panel);
        match = MatchCards(view).First();
        Assert.Contains(Descendants<Button>(match), b => Equals(b.Content, "★"));
        Click(match);
        var details = Capture("details");
        var badges = Descendants<Border>(view.DetailsCard).Where(b => b.Name == "Tier" && b.IsVisible).ToArray();
        var frames = Descendants<Border>(view.DetailsCard).Where(b => b.Name == "Slot" || view.EquipmentIcons.IsAncestorOf(b) && b.Width == 40).ToArray();
        Assert.Contains(frames, b => b.Name == "Slot");
        Assert.Contains(frames, b => b.Width == 40);
        Assert.All(frames, b => Assert.Equal(new CornerRadius(0), b.CornerRadius));
        Assert.Contains(badges, b => view.EquipmentIcons.IsAncestorOf(b));
        Assert.Contains(badges, b => !view.EquipmentIcons.IsAncestorOf(b));
        Assert.All(badges, badge =>
        {
            Assert.Equal(new Thickness(0), badge.Margin);
            Assert.Equal(new Thickness(0), badge.BorderThickness);
            Assert.Equal(new CornerRadius(0), badge.CornerRadius);
            Assert.Equal(new Point(), badge.TranslatePoint(new Point(), (Grid)badge.Parent));
        });
        var import = Descendants<Button>(view.DetailsCard).Single(b => Equals(b.Content, "导入到我的阵容"));
        VerifyContrast(contrasts, "import", details, import, root, import.Foreground, new Point(8, 8));
        File.WriteAllText(Path.Combine(folder.FullName, $"contrast-{theme}-{night}.json"), JsonSerializer.Serialize(contrasts));
        Assert.False(view.MemberDetails.IsExpanded);
        Assert.All(Descendants<Button>(view.DetailsCard), button => AssertWithin(view.DetailsCard, button));
        view.MemberDetails.IsExpanded = true;
        view.DetailsScroll.ScrollToBottom();
        Capture("expanded");
        Assert.True(view.DetailsScroll.ScrollableHeight > 0);
        Assert.Contains(Descendants<TextBlock>(view.MemberDetails), text => text.Text == "体能强化");
        Click(view.BackButton);
        Assert.False(view.DetailsCard.IsVisible);
        Assert.Equal(1, view.SectionTabs.SelectedIndex);
        Click(MatchCards(view).Skip(1).First());
        Capture("interrupted");
        Assert.Contains(Descendants<TextBlock>(view.DetailsCard), t => t.Text == "最终阵容");
    }, $"HistoryCards-{theme}-{night}");

    [Fact]
    public Task StrategyCombinesWithModeResultAndFavoritesAndTracksPhase() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var solo = fixture.Cache.Read("fixture").Single(r => r.Id == "solo");
        fixture.Cache.MergeAndSave("fixture", [
            solo with { Id = "other", StrategyId = "other", IsFavorite = true },
            solo with { Id = "missing", StrategyId = "" }
        ]);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        Assert.Equal(["全部策略", "众志合一（2 场）", "other（1 场）"], view.StrategyFilter.Items.Cast<HistoryChoice>().Select(s => s.Label));
        view.StrategyFilter.SelectedValue = "core";
        Assert.Equal("显示 2 / 4 局", view.CountText.Text);
        view.ModeFilter.SelectedIndex = 2;
        Assert.Single(view.Cards.Items);
        view.ResultFilter.SelectedIndex = 2;
        Assert.Empty(view.Cards.Items);
        view.ResultFilter.SelectedIndex = 1;
        Assert.Single(view.Cards.Items);
        view.ResultFilter.SelectedIndex = 3;
        Assert.Empty(view.Cards.Items);
        view.StrategyFilter.SelectedValue = "other";
        Assert.Single(view.Cards.Items);
        view.PhaseFilter.SelectedValue = "P0";
        Assert.Equal("other", view.StrategyFilter.SelectedValue);
        view.PhaseFilter.SelectedValue = "P1";
        Assert.Equal("", view.StrategyFilter.SelectedValue);
        Assert.Equal("显示 0 / 1 局", view.CountText.Text);
    }, nameof(StrategyCombinesWithModeResultAndFavoritesAndTracksPhase));

    [Fact]
    public Task AutoSyncRefreshesOpenDetailsWhenUpdatedMatchLeavesFilter() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var cached = fixture.Cache.Read("fixture").Single(r => r.Id == "solo");
        fixture.Cache.MergeAndSave("fixture", [cached with { Id = "synced", Success = false, Kills = 1 }]);
        using var http = new HttpClient(new CatalogueFixture());
        var (session, web) = fixture.StartBrowser(http, useEditor: false);
        Execute(web, "localStorage.setItem('fixture-account', 'fixture')");
        Complete(session.RestoreAccountAsync());
        CoreWebView2Deferral? pending = null;
        web.WebResourceRequested += (_, e) =>
        {
            if (new Uri(e.Request.Uri).AbsolutePath.EndsWith("/history-log", StringComparison.Ordinal))
                pending = e.GetDeferral();
        };
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        WaitFor(() => pending != null);
        view.StrategyFilter.SelectedValue = "core";
        view.ModeFilter.SelectedIndex = 2;
        view.ResultFilter.SelectedIndex = 2;
        Pump(fixture.Panel);
        Click(Assert.Single(MatchCards(view)));
        Pump(fixture.Panel);
        Assert.True(view.DetailsCard.IsVisible);
        string Kills() => Descendants<TextBlock>(view.DetailsCard)
            .SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Run>())
            .Single(run => run.GetBindingExpression(System.Windows.Documents.Run.TextProperty)?.ParentBinding.Path.Path == "Kills").Text;
        Assert.Equal("1", Kills());
        view.MemberDetails.IsExpanded = true;
        pending!.Complete();
        WaitFor(() => view.AccountAction.IsEnabled);
        Pump(fixture.Panel);
        Assert.Contains("同步完成", view.Status.Text);
        Assert.True(view.DetailsCard.IsVisible);
        Assert.True(view.MemberDetails.IsExpanded);
        Assert.Equal("73", Kills());
        Assert.Equal("core", view.StrategyFilter.SelectedValue);
        Assert.Empty(view.Cards.Items);
        view.PhaseFilter.SelectedValue = "P1";
        Assert.False(view.DetailsCard.IsVisible);
    }, nameof(AutoSyncRefreshesOpenDetailsWhenUpdatedMatchLeavesFilter));

    internal static void VerifyStunt(int elites, string grade)
    {
        using var fixture = new SidebarFixture();
        var first = fixture.Cache.Read("fixture").First();
        fixture.Cache.MergeAndSave("fixture", [first with {
            Id = "stunt", EndTime = first.EndTime!.Value.AddHours(1),
            Operators = Enumerable.Range(1, elites).Select(i => new SklandHistoryOperator($"干员{i}", true, "", "")).ToArray(),
            Covenants = elites == 1 ? [new("sunt", 8)] : []
        }]);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        Click(MatchCards(view).First());
        Pump(view.DetailsCard);
        var badges = Descendants<CovenantIcon>(view.CovenantIcons).Where(icon => icon.Covenant == "绝技").ToArray();
        if (grade.Length == 0) Assert.Empty(badges);
        else
            Assert.Contains(Descendants<TextBlock>((FrameworkElement)Assert.Single(badges).Parent), t => t.Text == grade);
    }

    internal static void VerifyChartDefaults()
    {
        using var fixture = new SidebarFixture();
        var rows = fixture.Cache.Read("fixture");
        var empty = rows[0] with { Difficulty = "ABYSS", Covenants = [] };
        fixture.Cache.MergeAndSave("fixture", [empty with { Id = "a" }, empty with { Id = "b" },
            rows[1] with { Id = "next", SeasonId = "act2autochess", VersionId = "V4_2" }]);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        view.SeasonFilter.SelectedValue = SklandSeasonStatistics.SequenceOne;
        view.SectionTabs.SelectedIndex = 0;
        Pump(view);
        Assert.NotEmpty(view.Chart.Children.OfType<Button>());
        Click(view.ChartFilter);
        view.ChartDifficulty.SelectedValue = "规程等级 15-20";
        Assert.Empty(view.Chart.Children.OfType<Button>());
        Assert.Contains("暂无", view.ChartHint.Text);
        view.SeasonFilter.SelectedValue = "act2autochess";
        view.PhaseFilter.SelectedValue = "version:V4_2";
        Assert.Equal("1", view.Games.Text);
        Assert.Single(view.Cards.Items);
        Assert.Equal("绝境模拟 ▾", view.ChartFilter.Content);
    }

    internal static void VerifySoloDifficulty(string code, string label)
    {
        using var fixture = new SidebarFixture(code);
        fixture.OpenHistory();
        Assert.Contains(Descendants<TextBlock>(MatchCards(fixture.Panel.HistoryView).First()), text => text.Text == label);
    }

    internal static void VerifyTheme(GameShopTheme theme, bool night)
    {
        using var fixture = new SidebarFixture("ABYSS", extraMatches: 10);
        ThemeManager.Apply(theme, night);
        var output = Path.Combine(TestOutput.Directory, "skland-history");
        Directory.CreateDirectory(output);
        Dictionary<string, double> contrasts = [];
        var panel = fixture.Panel;
        var view = panel.HistoryView;
        var root = (FrameworkElement)panel.Content;
        foreach (var width in new[] { 380, 420 })
        {
            panel.Width = width;
            panel.MainTabs.SelectedItem = panel.RunInfoTab;
            panel.RunInfoSegment.SelectedIndex = 0;
            WaitFor(() => ((FrameworkElement)panel.RunInfoTab.Content).Opacity >= 0.999);
            Pump(panel);
            Assert.True(panel.RunBanView.IsVisible);
            Assert.True(panel.EnemyView.IsVisible);
            Save(Render(root, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-current.png"));

            panel.RunInfoSegment.SelectedIndex = 1;
            WaitFor(() => view.Cards.Items.Count == 12);
            Pump(panel);
            Assert.False(panel.RunBanView.IsVisible);
            Assert.False(panel.EnemyView.IsVisible);
            Assert.True(view.IsVisible);
            Assert.InRange(root.ActualWidth, width - 2, width + 2);
            view.SectionTabs.SelectedIndex = 0;
            Pump(panel);
            Assert.Equal("12", view.Games.Text);
            view.SeasonScroll.ScrollToTop();
            Pump(panel);
            var seasonImage = Render(root, panel.Background);
            VerifyContrast(contrasts, $"{width}-season-account", seasonImage, view.Nickname, root, view.Nickname.Foreground, new Point(1, 0));
            VerifyContrast(contrasts, $"{width}-season-total", seasonImage, view.Games, root, view.Games.Foreground, new Point(-1, 2));
            Save(seasonImage, Path.Combine(output, $"{theme}-{night}-{width}-season.png"));
            Click(view.DistributionButton);
            Assert.Equal(9, view.Distribution.Items.Count);
            view.DistributionPanel.BringIntoView();
            Pump(panel);
            Save(Render(root, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-distribution.png"));
            Click(view.DistributionButton);
            Assert.Equal("绝境模拟 ▾", view.ChartFilter.Content);
            Assert.False(view.ResetChart.IsEnabled);
            view.ChartFilter.BringIntoView();
            Click(view.ChartFilter);
            Pump(panel);
            Assert.True(view.LayerPopup.IsOpen);
            Save(Render(view.LayerPanel, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-layer-filter.png"));
            view.ChartDifficulty.SelectedValue = "规程等级 15-20";
            Assert.Equal("规程等级 15-20 ▾", view.ChartFilter.Content);
            Assert.True(view.ResetChart.IsEnabled);
            Assert.Contains("30 层", Assert.Single(view.Chart.Children.OfType<Button>()).ToolTip.ToString());
            view.ChartBond.SelectedValue = "精准";
            Assert.Contains("12 层", Assert.Single(view.Chart.Children.OfType<Button>()).ToolTip.ToString());
            view.ChartBond.SelectedValue = "ursus";
            Assert.True(view.LayerPopup.IsOpen);
            Assert.DoesNotContain(Descendants<Button>(view.LayerPanel), b => Equals(b.Content, "确定"));
            view.LayerPopup.IsOpen = false;
            view.Chart.BringIntoView();
            Pump(panel);
            Assert.Contains("乌萨斯", view.ChartFilter.Content.ToString());
            var point = Assert.Single(view.Chart.Children.OfType<Button>());
            var header = (DockPanel)view.ChartTitle.Parent;
            var titleCenter = view.ChartTitle.TranslatePoint(new Point(0, view.ChartTitle.ActualHeight / 2), header).Y;
            foreach (var button in new[] { view.ResetChart, view.ChartFilter })
            {
                Assert.Equal(titleCenter, button.TranslatePoint(new Point(0, button.ActualHeight / 2), header).Y, 0.1);
                Assert.Equal(view.ChartFilter.ActualHeight, button.ActualHeight, 0.1);
            }
            Assert.Equal(6, view.ChartFilter.TranslatePoint(new Point(), header).X
                - view.ResetChart.TranslatePoint(new Point(view.ResetChart.ActualWidth, 0), header).X, 0.1);
            var chartImage = Render(root, panel.Background);
            Save(chartImage, Path.Combine(output, $"{theme}-{night}-{width}-chart.png"));
            var mouseOver = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            point.SetValue(mouseOver, true);
            Pump(panel);
            var highlight = Assert.IsType<Border>(point.Template.FindName("Highlight", point));
            Assert.Equal(point.FindResource("AccentSoftBrush"), highlight.Background);
            Assert.True(highlight.CornerRadius.TopLeft > 0);
            Assert.InRange(highlight.ActualWidth, 14, 24);
            var hoverImage = Render(root, panel.Background);
            var sample = highlight.TranslatePoint(new Point(3, highlight.ActualHeight / 2), root);
            var pixel = new Int32Rect((int)sample.X, (int)sample.Y, 1, 1);
            var normalColor = new byte[4];
            var hoverColor = new byte[4];
            chartImage.CopyPixels(pixel, normalColor, 4, 0);
            hoverImage.CopyPixels(pixel, hoverColor, 4, 0);
            Assert.False(normalColor.SequenceEqual(hoverColor));
            Save(hoverImage, Path.Combine(output, $"{theme}-{night}-{width}-chart-hover.png"));
            point.ClearValue(mouseOver);
            Click(point);
            Assert.True(view.DetailsCard.IsVisible);
            view.CloseDetails();
            Click(view.ResetChart);
            Assert.Equal("绝境模拟", view.ChartDifficulty.SelectedValue);
            Assert.Equal("", view.ChartBond.SelectedValue);
            Assert.False(view.ResetChart.IsEnabled);
            var preference = Descendants<Button>(view.Bonds).First();
            var seasonOffset = view.SeasonScroll.VerticalOffset;
            Hover(preference, Mouse.MouseEnterEvent);
            Assert.False(view.DetailsCard.IsVisible);
            Click(preference);
            Pump(panel);
            Assert.True(view.DetailsCard.IsVisible);
            Assert.Contains(Descendants<TextBlock>(view.DetailsCard), t => t.Text == "62 层");
            Click(view.BackButton);
            Pump(panel);
            Assert.Equal(0, view.SectionTabs.SelectedIndex);
            Assert.Equal(seasonOffset, view.SeasonScroll.VerticalOffset);
            // A real hover can queue another ToolTipOpening for the shared popup
            // before our synthetic MouseLeave. Isolate both the list and details.
            view.IsHitTestVisible = false;
            view.SectionTabs.SelectedIndex = 1;
            Pump(panel);
            var firstCard = MatchCards(view).First();
            var secondCard = MatchCards(view).Skip(1).First();
            Assert.NotSame(firstCard, secondCard);
            AssertWithin(root, firstCard);
            Hover(firstCard, Mouse.MouseEnterEvent);
            Assert.False(view.DetailsCard.IsVisible);
            var status = Descendants<TextBlock>(firstCard).Single(text => text.Text == "模拟完成");
            var difficulty = Descendants<TextBlock>(firstCard).Single(text => text.Text == "规程等级 15-20");
            var version = Descendants<TextBlock>(firstCard).Single(text => text.Name == "MatchVersion");
            Assert.Equal("协议开放", version.Text);
            Assert.Equal("1.0.1", Descendants<TextBlock>(secondCard).Single(text => text.Name == "MatchVersion").Text);
            var versionPosition = version.TranslatePoint(new Point(0, version.ActualHeight / 2), firstCard);
            Assert.InRange(Math.Abs(status.TranslatePoint(new Point(0, status.ActualHeight / 2), firstCard).Y - versionPosition.Y), 0, 1);
            Assert.True(versionPosition.X >= difficulty.TranslatePoint(new Point(difficulty.ActualWidth, 0), firstCard).X);
            Assert.InRange(firstCard.ActualWidth - versionPosition.X - version.ActualWidth, 1, 14);
            var strategy = Descendants<TextBlock>(firstCard).Single(text => text.Text == "众志合一");
            var resultInterrupted = Descendants<TextBlock>(secondCard).Single(text => text.Text == "模拟中断");
            var detail = view.DetailsCard;
            var portraits = Descendants<ItemsControl>(firstCard).Single(grid => grid.Items.Count == 8);
            Assert.Equal(8, Descendants<Border>(portraits).Count(border => border.Name == "Slot"));
            Assert.DoesNotContain(Descendants<TextBlock>(portraits), text => text.Text == "II" && text.IsVisible);
            Assert.Contains(Descendants<TextBlock>(portraits), text => text.Text == "精" && text.IsVisible);
            AssertIcon(portraits, "icons/operators/角峰.png");
            Assert.DoesNotContain(Descendants<CovenantIcon>(firstCard), icon => icon.Covenant is "绝技" or "零层");
            var icons = Descendants<CovenantIcon>(firstCard).ToArray();
            Assert.Equal(["乌萨斯", "精准"], icons.Select(i => i.Covenant));
            var centers = icons.Select(i => i.TranslatePoint(new Point(0, i.ActualHeight / 2), firstCard).Y).ToArray();
            Assert.Equal(centers[0], centers[1], 1);
            AssertWithin(root, view.SeasonFilter);
            AssertWithin(root, view.PhaseFilter);
            var history = Render(root, panel.Background);
            VerifyContrast(contrasts, $"{width}-result", history, status, root, status.Foreground, new Point(-2, 1));
            VerifyContrast(contrasts, $"{width}-version", history, version, root, version.Foreground, new Point(-2, 1));
            VerifyContrast(contrasts, $"{width}-strategy", history, strategy, root, strategy.Foreground, new Point(-2, 1));
            VerifyContrast(contrasts, $"{width}-interrupted", history, resultInterrupted, root, resultInterrupted.Foreground, new Point(-2, 1));
            Save(history, Path.Combine(output, $"{theme}-{night}-{width}-history.png"));

            Click(firstCard);
            Pump(panel);
            Assert.Same(firstCard.DataContext, detail.DataContext);
            AssertWithin(root, detail);
            Assert.Contains(Descendants<CovenantIcon>(detail), icon => icon.Covenant == "绝技");
            AssertIcon(detail, "icons/bosses/enemy_9033_acdeer.png");

            Assert.All(Descendants<Button>(detail), button => AssertWithin(detail, button));
            AssertIcon(detail, "icons/equipment/人事部文档.png");
            Assert.False(view.MemberDetails.IsExpanded);
            Assert.Equal("技能与模组明细（2 人）", view.MemberDetails.Header);
            var squad = Descendants<ItemsControl>(detail).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "2×5 干员头像");
            Assert.Equal(10, squad.Items.Count);
            Assert.Contains(Descendants<TextBlock>(detail), t => t.Text == "金框为精锐");
            Assert.DoesNotContain(Descendants<TextBlock>(squad), t => t.Text == "精");
            var slots = Descendants<Border>(squad).Where(b => b.Name == "Slot").ToArray();
            Assert.Equal(2, slots.Length);
            Assert.All(slots, slot =>
            {
                Assert.Same(view.FindResource("EliteBrush"), slot.BorderBrush);
                Assert.Equal(new Thickness(2), slot.BorderThickness);
                Assert.InRange(Math.Abs(slot.ActualWidth - slot.ActualHeight), 0, 1);
            });
            var gearSlots = Descendants<ItemsControl>(squad).Where(c => c.Name == "GearSlots").ToArray();
            Assert.Equal(2, gearSlots.Length);
            Assert.All(gearSlots, row => Assert.Equal(2, row.Items.Count));
            Assert.Single(gearSlots.SelectMany(row => row.Items.Cast<object?>()), item => item != null);
            Assert.Equal(3, Descendants<System.Windows.Shapes.Rectangle>(squad).Count(r => r.Name == "Empty" && r.IsVisible));
            Assert.All(gearSlots.SelectMany(row => Descendants<ContentControl>(row)).Where(c => c.IsVisible),
                item => Assert.InRange(Math.Abs(item.ActualWidth - item.ActualHeight), 0, 1));
            Assert.Equal(8, Descendants<System.Windows.Shapes.Rectangle>(squad).Count(r => r.IsVisible && r.Opacity == 0.45));
            Save(Render(detail, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-collapsed.png"));
            var toggle = Assert.Single(Descendants<ToggleButton>(view.MemberDetails));
            toggle.IsChecked = true;
            Pump(detail);
            Assert.True(view.MemberDetails.IsExpanded);
            Assert.Contains(Descendants<TextBlock>(view.MemberDetails), text => text.Text == "收起 ▴");
            Assert.Equal(2, Descendants<Grid>(view.MemberDetails).Count(g => g.ColumnDefinitions.Count == 3));
            Assert.DoesNotContain(Descendants<TextBlock>(view.MemberDetails), text => text.Text == "人事部文档");
            AssertIcon(detail, "icons/skills/skill_icon_skchr_yak_1.png");
            AssertIcon(detail, "icons/modules/uniequip_002_yak.png");
            var covenantIcon = Descendants<CovenantIcon>(detail).Single(icon => icon.Covenant == "乌萨斯");
            Assert.IsType<ImageBrush>(((Border)covenantIcon.Children[0]).OpacityMask);
            Assert.Contains(Descendants<TextBlock>(detail), text => text.Text == "I");
            Assert.DoesNotContain(Descendants<TextBlock>(detail), text => text.Text == "0 层");
            AssertIcon(detail, "icons/strategies/band_amiya.png");
            Assert.Contains(Descendants<TextBlock>(detail), text => text.Text == "已击杀");
            Assert.Contains(Descendants<TextBlock>(detail), text => text.Text == "未击杀");
            Assert.Contains(Descendants<TextBlock>(detail), text => text.Text == "未知模组");
            var skillName = Descendants<TextBlock>(detail).Single(text => text.Text == "体能强化");
            var moduleName = Descendants<TextBlock>(detail).Single(text => text.Text == "父亲的袍子");
            var squadTitle = Descendants<TextBlock>(detail).Single(text => text.Text == "通关干员");
            if (width == 380)
            {
                view.DetailsScroll.MaxHeight = 340;
                Pump(detail);
                Assert.True(view.DetailsScroll.ScrollableHeight > 0);
            }
            foreach (var text in new[] { squadTitle, skillName, moduleName })
            {
                text.BringIntoView();
                Pump(detail);
                Assert.InRange(text.TranslatePoint(new Point(), view.DetailsScroll).Y, -0.5,
                    view.DetailsScroll.ViewportHeight - text.ActualHeight + 0.5);
                var detailImage = Render(detail, panel.Background);
                VerifyContrast(contrasts, $"{width}-detail-{text.Text}", detailImage, text, detail, text.Foreground, new Point(1, 1));
            }
            Save(Render(detail, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-details.png"));
            view.DetailsScroll.ClearValue(FrameworkElement.MaxHeightProperty);
            view.DetailsScroll.ScrollToBottom();
            Pump(detail);
            var footer = Descendants<Button>(detail).Where(b => b.Content is "导入到我的阵容" or "发布到森空岛" or "收藏").ToArray();
            Assert.Equal(3, footer.Length);
            Assert.All(footer, b => Assert.False(view.DetailsScroll.IsAncestorOf(b)));
            var scrolled = Render(detail, panel.Background);
            var covenant = Descendants<TextBlock>(detail).Single(text => text.Text == "乌萨斯");
            VerifyContrast(contrasts, $"{width}-covenant", scrolled, covenant, detail, covenant.Foreground, new Point(-1, 1));
            Save(scrolled, Path.Combine(output, $"{theme}-{night}-{width}-details-scrolled.png"));
            if (width == 380) VerifySecondaryTips(view, firstCard, output, $"{theme}-{night}");
            view.IsHitTestVisible = true;
            Click(view.BackButton);
            Pump(panel);
            Assert.False(view.MemberDetails.IsExpanded);
            Click(secondCard);
            Pump(panel);
            Assert.False(view.MemberDetails.IsExpanded);
            Assert.Contains(Descendants<TextBlock>(detail), t => t.Text == "最终阵容");
            var rows = Descendants<ItemsControl>(detail).Where(c => c.Name == "GearSlots").ToArray();
            Assert.Contains(rows, row => row.Items.Count == 2 && row.Items.Cast<object?>().All(item => item != null));
            Assert.Contains(Descendants<Border>(detail), slot => slot.Name == "Slot" && slot.BorderThickness == new Thickness(1)
                && slot.BorderBrush == view.FindResource("BorderBrush"));
            Save(Render(detail, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-squad.png"));
            Click(view.BackButton);
            Pump(panel);
            var bar = Descendants<ScrollBar>(view.Cards).Single(b => b.IsVisible && b.Orientation == Orientation.Vertical);
            Assert.Equal(12, bar.ActualWidth);
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            Assert.Equal(12, track.Thumb.ActualWidth);
            Assert.IsAssignableFrom<DependencyObject>(track.Thumb.InputHitTest(new Point(1, track.Thumb.ActualHeight / 2)));
            var fill = Descendants<Border>(track.Thumb).Single();
            var rail = (Border)bar.Template.FindName("Rail", bar);
            Assert.True(track.Thumb.ActualHeight > 0 && fill.ActualWidth == rail.ActualWidth,
                $"Thumb {track.Thumb.RenderSize}, fill {fill.RenderSize}, rail {rail.RenderSize}, brush {fill.Background}");
            var right = firstCard.TranslatePoint(new Point(firstCard.ActualWidth, 0), view).X;
            Assert.InRange(view.ActualWidth - right, 9, 11);
            Assert.InRange(rail.TranslatePoint(new Point(), view).X - right, 1, 3);
            var edgeGap = view.ActualWidth - bar.TranslatePoint(new Point(bar.ActualWidth, 0), view).X;
            Assert.InRange(edgeGap, 1, 3);
            var dragState = typeof(Thumb).GetProperty(nameof(Thumb.IsDragging))!;
            dragState.SetValue(track.Thumb, true);
            WaitFor(() => Math.Abs(rail.ActualWidth - 8) < .01 && Math.Abs(fill.ActualWidth - 8) < .01);
            Assert.True(rail.TranslatePoint(new Point(), view).X >= right);
            Save(Render(root, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-scrollbar.png"));
            dragState.SetValue(track.Thumb, false);
            var scroller = Descendants<ScrollViewer>(view.Cards).Single();
            ScrollBar.PageDownCommand.Execute(null, track.IncreaseRepeatButton);
            Pump(panel);
            Assert.True(scroller.VerticalOffset > 0);
            var recordOffset = scroller.VerticalOffset;
            var visibleCard = MatchCards(view).First(b => b.TranslatePoint(new Point(), view.Cards).Y >= 0);
            Click(visibleCard);
            Pump(panel);
            view.BackButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump(panel);
            Assert.False(detail.IsVisible);
            Assert.Equal(1, view.SectionTabs.SelectedIndex);
            Assert.Equal(recordOffset, scroller.VerticalOffset);
            scroller.ScrollToTop();
            Pump(panel);
            panel.RunInfoSegment.SelectedIndex = 0;
            Assert.False(view.DetailsCard.IsVisible);
            panel.RunInfoSegment.SelectedIndex = 1;
            Pump(panel);

        }
        File.WriteAllText(Path.Combine(output, $"contrast-{theme}-{night}.json"), JsonSerializer.Serialize(contrasts));
    }

    internal static void VerifyFiltersAndImport()
    {
        using var fixture = new SidebarFixture();
        var panel = fixture.Panel;
        fixture.OpenHistory();
        var view = panel.HistoryView;
        Assert.Equal("显示 2 / 2 局", view.CountText.Text);
        Assert.Contains("上次账号", view.Status.Text);
        Assert.Equal("同步战绩", view.AccountAction.Content);
        view.PhaseFilter.SelectedValue = "P0";
        Assert.Single(view.Cards.Items);
        Assert.Equal("1", view.Games.Text);
        Assert.Equal("100%", view.Completion.Text);
        view.SectionTabs.SelectedIndex = 0;
        view.PhaseFilter.SelectedValue = "P1";
        Assert.Equal("1", view.Games.Text);
        Assert.Equal("0%", view.Completion.Text);
        view.SectionTabs.SelectedIndex = 1;
        Assert.Single(view.Cards.Items);
        view.PhaseFilter.SelectedValue = "";
        view.ModeFilter.SelectedIndex = 1;
        Assert.Single(view.Cards.Items);
        view.ModeFilter.SelectedIndex = 2;
        Assert.Single(view.Cards.Items);
        view.ModeFilter.SelectedIndex = 3;
        Assert.Empty(view.Cards.Items);
        view.ModeFilter.SelectedIndex = 0;
        view.ResultFilter.SelectedIndex = 1;
        Assert.Single(view.Cards.Items);
        view.ResultFilter.SelectedIndex = 2;
        Assert.Single(view.Cards.Items);
        view.ResultFilter.SelectedIndex = 3;
        Assert.Empty(view.Cards.Items);
        view.ResultFilter.SelectedIndex = 0;
        Pump(panel);
        Click(Descendants<Button>(MatchCards(view).First()).Single(b => Equals(b.Content, "☆")));
        Assert.False(view.DetailsCard.IsVisible);
        view.ResultFilter.SelectedIndex = 3;
        Assert.Single(view.Cards.Items);
        Pump(panel);
        Click(CardAction(view, "已收藏"));
        Assert.Empty(view.Cards.Items);
        Assert.False(view.DetailsCard.IsVisible);
        view.ResultFilter.SelectedIndex = 0;
        Pump(panel);

        Click(MatchCards(view).First());
        Click(view.BackButton);
        Assert.False(view.DetailsCard.IsVisible);
        Pump(panel);
        CardAction(view, "导入到我的阵容").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var editor = Assert.Single(panel.OwnedWindows.OfType<LineupEditorWindow>());
        Assert.Empty(panel.LineupVm.Lineups);
        Assert.Contains("已读取成型阵容 1 人", ((TextBlock)editor.FindName("ImportNoticeText")).Text);
        Assert.Contains("旧干员", ((TextBlock)editor.FindName("ImportNoticeText")).Text);
        ((Button)editor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => panel.LineupVm.Lineups.Count == 1);
        var saved = Assert.Single(panel.LineupVm.Lineups);
        var slot = Assert.Single(saved.Slots);
        Assert.True(slot.IsElite);
        Assert.Equal("skchr_yak_1", slot.GuideLoadout?.SkillId);
        Assert.Equal(["人事部文档"], Assert.Single(saved.EditorStages!).RecommendedEquipments);
    }

    internal static void VerifySync(bool useEditor, bool rejectDirect)
    {
        using var fixture = new SidebarFixture();
        using var http = new HttpClient(new CatalogueFixture());
        fixture.RejectDirect = rejectDirect;
        var (session, web) = fixture.StartBrowser(http, useEditor);
        Execute(web, "localStorage.setItem('fixture-account', 'fixture')");
        var browse = fixture.Panel.SklandView;
        var view = fixture.Panel.HistoryView;
        if (useEditor)
        {
            browse.RestoreAccountOnFirstVisit = true;
            bool displayedRestore = false;
            browse.AccountRestoreChanged += () =>
            {
                if (!browse.IsRestoringAccount) return;
                Assert.Equal(2, view.Cards.Items.Count);
                Assert.Equal("正在连接…", view.AccountAction.Content);
                Assert.False(view.AccountAction.IsEnabled);
                displayedRestore = true;
            };
            fixture.OpenHistory();
            Assert.True(displayedRestore);
        }
        else
        {
            Complete(session.RestoreAccountAsync());
            Assert.Same(session, browse.SignedSession);
            fixture.OpenHistory();
        }
        WaitFor(() => Equals(view.AccountAction.Content, "同步战绩") && view.AccountAction.IsEnabled);
        Assert.Same(session, browse.SignedSession);
        Assert.Contains("同步完成", view.Status.Text);
        Assert.Equal(3, view.Cards.Items.Count);
        var fetched = fixture.Cache.Read("fixture").Single(row => row.Id == "synced");
        Assert.Equal("测试账号", fixture.Cache.Snapshot("fixture").Profile?.Nickname);
        Assert.StartsWith("更新于 ", view.Updated.Text);
        Assert.Equal(73, fetched.Kills);
        Assert.Equal("人事部文档", fetched.Names?.Equipment["gear_id"]);
        Assert.Equal("测试技能", fetched.Names?.Skills["skill_id"]);
        Assert.Equal(useEditor ? 1 : 0, fixture.EditorNavigations);
        Assert.EndsWith("/stronghold-guide", web.Source);
        var requests = fixture.HistoryRequests;
        Assert.Equal(1, requests);
        fixture.Panel.RunInfoSegment.SelectedIndex = 0;
        fixture.OpenHistory();
        Assert.True(view.AccountAction.IsEnabled);
        Assert.Equal(requests, fixture.HistoryRequests);

        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("同步完成", view.Status.Text);
        Assert.Equal(requests + 1, fixture.HistoryRequests);
        Assert.Equal(3, fixture.Cache.Read("fixture").Length);

        fixture.MalformedHistory = true;
        view.AccountAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("同步失败", view.Status.Text);
        Assert.Equal(3, view.Cards.Items.Count);
        Assert.DoesNotContain(fixture.Cache.Read("fixture"), row => row.Id == "malformed");

        fixture.Cache.MergeAndSave("second", [SklandHistoryServiceTests.Row("other-match", "COOP")]);
        Execute(web, "localStorage.setItem('fixture-account', 'second')");
        view.AccountAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => browse.SignedSession == null && view.AccountAction.IsEnabled);
        view.AccountAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => Equals(view.AccountAction.Content, "同步战绩") && view.AccountAction.IsEnabled);
        Assert.Contains("同步失败", view.Status.Text);
        Assert.Single(view.Cards.Items);
        Assert.Equal(3, fixture.Cache.Read("fixture").Length);
        Assert.Equal("other-match", Assert.Single(fixture.Cache.Read(null)).Id);

        Complete(fixture.Panel.SklandView.DisconnectAsync());
        Assert.Equal("同步战绩", view.AccountAction.Content);
        Assert.Single(view.Cards.Items);
        Assert.Equal(3, fixture.Cache.Read("fixture").Length);
        Assert.Equal("other-match", Assert.Single(fixture.Cache.Read("second")).Id);
    }

    internal static void VerifyRejectedSync()
    {
        using var fixture = new SidebarFixture { RejectDirect = true, RejectEditor = true };
        using var http = new HttpClient(new CatalogueFixture());
        var (session, web) = fixture.StartBrowser(http, false);
        Execute(web, "localStorage.setItem('fixture-account', 'fixture')");
        Complete(session.RestoreAccountAsync());
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("已保留本地战绩", view.Status.Text);
        Assert.Equal(0, fixture.EditorNavigations);
        Assert.Equal(1, fixture.HistoryRequests);
        Assert.Equal(2, view.Cards.Items.Count);
        Assert.Equal(2, fixture.Cache.Read("fixture").Length);
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("业务码 403", view.Status.Text);
        Assert.DoesNotContain("绑定", view.Status.Text);
        Execute(web, "window.fixtureNoReply = true");
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("未收到新的战绩响应", view.Status.Text);
        Execute(web, "window.fixtureUnbound = true");
        var requests = fixture.HistoryRequests;
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("未返回已绑定", view.Status.Text);
        Assert.Equal(requests, fixture.HistoryRequests);
        Assert.Equal(2, fixture.Cache.Read("fixture").Length);
        Assert.EndsWith("/stronghold-guide", web.Source);
    }

    internal static void VerifyLoginSync()
    {
        using var fixture = new SidebarFixture();
        using var http = new HttpClient(new CatalogueFixture());
        var (session, web) = fixture.StartBrowser(http, useEditor: false);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        Assert.Equal("同步战绩", view.AccountAction.Content);
        WaitFor(() => web.IsSuspended);
        var cancelled = session.LoginAsync();
        WaitFor(() => session.IsVisible);
        Assert.False(web.IsSuspended);
        session.Close();
        Complete(cancelled);
        Assert.False(cancelled.Result);
        WaitFor(() => web.IsSuspended);
        Click(view.AccountAction);
        WaitFor(() => session.IsVisible);
        Assert.False(view.AccountAction.IsEnabled);
        WaitFor(() => Execute(web, "typeof window.completeFixtureLogin") == "\"function\"");
        Execute(web, "window.completeFixtureLogin()");
        WaitFor(() => Equals(view.AccountAction.Content, "同步战绩") && view.AccountAction.IsEnabled);
        Assert.Contains("同步完成", view.Status.Text);
        Assert.Equal(1, fixture.HistoryRequests);
        Assert.Contains(fixture.Cache.Read("fixture"), row => row.Id == "synced");
        WaitFor(() => web.IsSuspended);
        Complete(session.LoadHistoryAsync("fixture"));
        Assert.Equal(2, fixture.HistoryRequests);
        WaitFor(() => web.IsSuspended);
    }

    internal static void VerifyPublishLogin()
    {
        using var fixture = new SidebarFixture();
        using var http = new HttpClient(new CatalogueFixture());
        var (session, web) = fixture.StartBrowser(http, useEditor: false);
        fixture.OpenHistory();
        var panel = fixture.Panel;
        Assert.Null(panel.SklandView.SignedSession);
        CardAction(panel.HistoryView, "发布到森空岛").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => session.IsVisible);
        Assert.Empty(panel.OwnedWindows.OfType<SklandPublishWindow>());
        WaitFor(() => Execute(web, "typeof window.completeFixtureLogin") == "\"function\"");

        bool prepared = false;
        string? title = null;
        var started = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            var preview = panel.OwnedWindows.OfType<SklandPublishWindow>().FirstOrDefault(window => window.IsVisible);
            if (preview is null || !preview.Submit.IsEnabled && started.Elapsed < TimeSpan.FromSeconds(8)) return;
            prepared = preview.Submit.IsEnabled;
            title = preview.DraftTitle.Text;
            preview.Close();
            timer.Stop();
        };
        timer.Start();
        try
        {
            Execute(web, "window.completeFixtureLogin()");
            WaitFor(() => title != null);
        }
        finally { timer.Stop(); }
        Assert.True(prepared);
        Assert.StartsWith("卫戍战绩", title);
        Assert.Same(session, panel.SklandView.SignedSession);
        WaitFor(() => Equals(panel.HistoryView.AccountAction.Content, "同步战绩") && panel.HistoryView.AccountAction.IsEnabled);
        Assert.Empty(panel.LineupVm.Lineups);
        Assert.Equal("0", Execute(web, "window.fixtureSubmissions"));
    }

    private sealed class CatalogueFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("/resource", StringComparison.Ordinal)
                ? """{"code":0,"data":{"versionInfo":{"seasonId":"season"},"bonds":[],"strategies":[]}}"""
                : """{"code":0,"data":{"list":[],"seasonResourceMap":{},"pageToken":"","hasMore":false}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static IEnumerable<Button> MatchCards(SklandHistoryView view) =>
        Descendants<Button>(view.Cards).Where(button => button.Name == "MatchCard");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Hover(FrameworkElement target, RoutedEvent routedEvent) =>
        target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = routedEvent });

    private static void AssertIcon(DependencyObject root, string path)
    {
        var expected = LocalPathToImageConverter.LoadCached(path);
        Assert.NotNull(expected);
        Assert.Contains(Descendants<Image>(root), image => ReferenceEquals(image.Source, expected));
    }

    private static Button CardAction(SklandHistoryView view, string name)
    {
        Click(MatchCards(view).First());
        Pump(view.DetailsCard);
        return Descendants<Button>(view.DetailsCard).Single(button => Equals(button.Content, name));
    }

    private static void VerifySecondaryTips(SklandHistoryView view, Button firstCard, string output, string theme)
    {
        var disconnected = new ContentControl
        {
            Style = (Style)view.FindResource("HistoryHover"),
            Content = System.Windows.Data.BindingOperations.DisconnectedSource
        };
        var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [true], culture: null)!;
        disconnected.RaiseEvent(opening);
        Assert.True(opening.Handled);

        var cases = new (FrameworkElement Root, string Name, string Template)[]
        {
            (firstCard, "众志合一", "HistoryStrategyDetails"), (firstCard, "角峰", "HistoryOperatorDetails"),
            (view.DetailsCard, "角峰", "HistoryOperatorDetails"), (view.DetailsCard, "“萨米的意志”", "HistoryBossDetails"), (view.DetailsCard, "乌萨斯", "ScrollableCovenantDetails"),
            (view.DetailsCard, "人事部文档", "HistoryEquipmentDetails")
        };
        foreach (var (root, name, template) in cases)
        {
            if (root == firstCard && view.DetailsCard.IsVisible) Click(view.BackButton);
            if (root == view.DetailsCard && !view.DetailsCard.IsVisible) Click(firstCard);
            Pump(view);
            var target = Descendants<ContentControl>(root).First(control => System.Windows.Automation.AutomationProperties.GetName(control) == name);
            var tip = Assert.IsType<HoverDetails>(target.ToolTip);
            var args = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, args: [true], culture: null)!;
            target.RaiseEvent(args);
            Assert.True(args.Handled);
            Assert.True(tip.IsOpen);
            Assert.Same(view.FindResource(template), tip.ContentTemplate);
            Assert.Equal(System.Windows.Controls.Primitives.PlacementMode.Custom, tip.Placement);
            Assert.Same(target, tip.PlacementTarget);
            Pump(tip);
            Assert.True(tip.IsVisible);
            Assert.True(tip.ActualWidth > 0);
            tip.BeginAnimation(UIElement.OpacityProperty, null);
            Assert.Same(tip.Content, tip.DataContext);
            if (tip.DataContext is BossDetails boss)
            {
                Assert.Equal(6, boss.Health.HistoryBossHp.Count);
                Assert.False(boss.Health.OtherBossHpExpanded);
                Assert.Equal(0, Descendants<ScrollViewer>(tip).Single(s => s.Name == "BossDetailsScroll").ScrollableHeight);
            }
            if (template == "HistoryOperatorDetails")
            {
                var context = Assert.IsType<OperatorHoverContext>(tip.DataContext);
                Assert.Empty(context.Equipment);
                var op = context.Operator;
                Assert.Equal(name, op.Name);
                Assert.Equal(2, op.Tier);
                var card = Assert.Single(Descendants<OperatorDetailCard>(tip));
                AssertWithin(tip, card);
                Assert.False(card.IsPinned);
                Assert.True(card.SkillBadge.IsVisible && card.ModuleSection.IsVisible);
                Assert.Equal("本局携带", card.SkillBadgeText.Text);
                Assert.Equal("体能强化", card.SkillName.Text);
                Assert.Equal("本局模组", card.ModuleBadgeText.Text);
                Assert.Equal("父亲的袍子", card.ModuleName.Text);
                Assert.Contains("阻挡四个敌人", card.ModuleText.Text);
                AssertIcon(card.ModuleSection, "icons/modules/uniequip_002_yak.png");
                Assert.False(card.EquipmentSection.IsVisible);
                Assert.Same(card.BodyScroll, Assert.Single(Descendants<ScrollViewer>(tip)));
                Assert.Equal(Visibility.Collapsed, card.HintRow.Visibility);
                Assert.Contains(Descendants<TextBlock>(card), t => t.Text == name);
                Assert.Contains(Descendants<TextBlock>(card), t => t.Text == "Ⅱ");
                var avatar = Assert.Single(Descendants<Avatar>(card));
                var portrait = Assert.Single(Descendants<Border>(avatar), b => b.Background is ImageBrush);
                Assert.Same(LocalPathToImageConverter.LoadCached(op.IconPath), ((ImageBrush)portrait.Background).ImageSource);
                Assert.All(Descendants<ScrollViewer>(tip), s => Assert.Equal(ScrollBarVisibility.Disabled, s.HorizontalScrollBarVisibility));
            }
            Save(Render(tip, SystemColors.DesktopBrush), Path.Combine(output, $"{theme}-tip-{template}-{(root == firstCard ? "card" : "detail")}.png"));
            if (template == "HistoryOperatorDetails" && root == view.DetailsCard)
            {
                var card = Assert.Single(Descendants<OperatorDetailCard>(tip));
                card.ModuleText.Text = string.Concat(Enumerable.Repeat(card.ModuleText.Text, 25));
                Pump(tip);
                Assert.True(card.BodyScroll.ScrollableHeight > 0);
                Save(Render(tip, SystemColors.DesktopBrush), Path.Combine(output, $"{theme}-long-hover.png"));
                Hover(target, Mouse.MouseLeaveEvent);
                Hover(tip, Mouse.MouseEnterEvent);
                WpfTestHost.WaitPastDetailsCloseDelay();
                Assert.True(tip.IsOpen);
                Assert.NotNull(tip.InputHitTest(new Point(tip.ActualWidth / 2, tip.ActualHeight / 2)));
                view.DetailsScroll.MaxHeight = 340;
                Pump(view);
                Assert.True(view.DetailsScroll.ScrollableHeight > 0);
                var before = view.DetailsScroll.VerticalOffset;
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                card.ModuleText.RaiseEvent(wheel);
                Pump(tip);
                Assert.True(wheel.Handled);
                Assert.True(card.BodyScroll.VerticalOffset > 0);
                Assert.Equal(before, view.DetailsScroll.VerticalOffset);
                Assert.True(tip.IsOpen);
                WpfTestHost.WithPointerOutsideDetails(target, () =>
                {
                    view.DetailsScroll.ScrollToBottom();
                    Pump(view);
                    Assert.True(view.DetailsScroll.VerticalOffset > before);
                    Assert.False(tip.IsOpen);
                });
                view.DetailsScroll.ClearValue(FrameworkElement.MaxHeightProperty);
            }
            else if (template == "HistoryEquipmentDetails")
            {
                AssertIcon(tip, "icons/equipment/人事部文档.png");
                Click(view.BackButton);
                Assert.False(tip.IsOpen);
                Assert.False(view.MemberDetails.IsExpanded);
                Click(firstCard);
                Pump(view);
            }
            else if (template == "HistoryOperatorDetails")
            {
                WpfTestHost.WithPointerOutsideDetails(target, () =>
                {
                    Hover(target, Mouse.MouseLeaveEvent);
                    WpfTestHost.WaitPastDetailsCloseDelay();
                    Assert.False(tip.IsOpen, $"After MouseLeave: target over={target.IsMouseOver}, popup over={tip.IsMouseOver}, " +
                        $"same target={ReferenceEquals(target, tip.PlacementTarget)}, content={tip.Content?.GetType().Name}");
                });
            }
            else tip.Close();
            Assert.Null(tip.Content);
            Assert.Null(tip.DataContext);
            Assert.Null(tip.PlacementTarget);
        }
    }

    private sealed class SidebarFixture : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("skland-history-ui-");
        public SidePanelWindow Panel { get; }
        public SklandHistoryCache Cache { get; }
        private Task? browserExit;
        public int EditorNavigations { get; private set; }
        public int HistoryRequests { get; private set; }
        public bool RejectDirect { get; set; }
        public bool RejectEditor { get; init; }
        public bool MalformedHistory { get; set; }

        public SidebarFixture(string soloDifficulty = "FUNNY", int extraMatches = 0)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var directory = Path.Combine(AppContext.BaseDirectory, "data");
            var all = Task.Run(() => new JsonDataStore(directory).LoadOperatorsAsync()).GetAwaiter().GetResult();
            var yak = all.Single(o => o.Name == "角峰");
            Operator[] operators = [new() { Name = yak.Name, Tier = 2, IconPath = yak.IconPath, CoreCovenants = ["乌萨斯"],
                Normal = yak.Normal, Elite = yak.Elite, Profile = yak.Profile }];
            if (extraMatches > 0)
                operators = [.. operators, .. all.Where(o => o.Name is "烛煌" or "引星棘刺" or "纯烬艾雅法拉" or "黍" or "黑键" or "艾雅法拉" or "蓝毒")];
            var calculator = new CovenantCalculator(operators,
                [new() { Name = "乌萨斯", BondType = "SEASON", ActivateCount = 1 }], new Dictionary<string, string>());
            var lineups = new LineupViewModel(new LineupStore(Path.Combine(folder.FullName, "lineups"), calculator.EquipmentRules), calculator);
            var operatorVm = new OperatorBrowseViewModel();
            operatorVm.LoadOperators(operators.ToList());
            Panel = new SidePanelWindow(operatorVm, new EquipmentBrowseViewModel(), new TrackingViewModel(), new GameStateViewModel(),
                new BanViewModel(), new EnemyViewModel(), lineups, new LineupShareService(calculator.EquipmentRules, Path.Combine(folder.FullName, "share")),
                operators, [new() { Name = "人事部文档", Tier = 4, IconPath = "icons/equipment/人事部文档.png" }],
                [new() { Id = "core", Name = "众志合一", IconPath = "icons/strategies/band_amiya.png" },
                 new() { Id = "band_copy", Name = "幻画为真", IconPath = "icons/strategies/band_copy.png" },
                 new() { Id = "band_bonus", Name = "二重奏", IconPath = "icons/strategies/band_bonus.png" }],
                new SettingsManager(folder.FullName), GameShopTheme.Terminal, new SidePanelPositionSettings { FreeMovement = true },
                covenants: calculator.AllCovenants)
            { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = 480, Top = 30, MaxWidth = 420, Width = 360,
                LoadoutIcons = Task.Run(() => LoadoutIconIndex.LoadAsync(directory)).GetAwaiter().GetResult() };
            var bossData = new BossDataService();
            Task.Run(() => bossData.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data"))).GetAwaiter().GetResult();
            Panel.SetCodexBosses(bossData.Bosses);
            Cache = new SklandHistoryCache(Path.Combine(folder.FullName, "data", "skland-history.json"));
            var solo = SklandHistoryServiceTests.Row("solo", "SINGLE") with
            {
                StartTime = DateTimeOffset.Parse("2026-12-01T15:41:00+08:00"), EndTime = DateTimeOffset.Parse("2026-12-02T04:44:00+08:00"), Operators = [new("角峰", true, "skchr_yak_1", "uniequip_002_yak") { EquipmentIds = ["人事部文档"] },
                    new("旧干员", true, "", "未知模组")],
                EquipmentIds = ["人事部文档", "old-gear-id"], StrategyId = "core", Difficulty = soloDifficulty, PassRound = 15, Success = true,
                Covenants = [new("ursus", 30), new("sunt", 0), new("零层", 0), new("精准", 12)], Bosses = [new("boss_7", true), new("boss_5", false)],
                CoinSpent = 108, Kills = 75
            };
            var multi = solo with { Id = "multi", ModeType = "MULTI", Difficulty = "HARD", VersionId = SklandSeasonStatistics.CurrentVersion,
                Success = false, StartTime = solo.StartTime!.Value.AddDays(-5), EndTime = solo.EndTime!.Value.AddDays(-5), PassRound = 9 };
            if (extraMatches > 0)
                multi = multi with
                {
                    Operators = [solo.Operators[0], .. operators.Skip(1).Select((op, index) =>
                        new SklandHistoryOperator(op.Name, index % 3 == 1, op.Details?.SkillId ?? "", op.Details?.Modules.FirstOrDefault()?.Id ?? "")
                        { EquipmentIds = index % 3 == 0 ? ["人事部文档", "人事部文档"] : [] })]
                };
            Cache.MergeAndSave("fixture", [solo, multi, .. Enumerable.Range(0, extraMatches)
                .Select(i => multi with { Id = $"older-{i}", EndTime = multi.EndTime!.Value.AddMinutes(-i - 1), Covenants = [new("ursus", 20 + i % 4 * 14)] })]);
            Panel.Show();
        }

        public void OpenHistory()
        {
            Panel.MainTabs.SelectedItem = Panel.RunInfoTab;
            Panel.RunInfoSegment.SelectedIndex = 1;
            Panel.HistoryView.SectionTabs.SelectedIndex = 1;
            WaitFor(() => Panel.HistoryView.Cards.Items.Count > 0);
            Pump(Panel);
        }

        public (SklandSessionWindow Session, CoreWebView2 Web) StartBrowser(HttpClient http, bool useEditor)
        {
            Panel.SklandView.Configure(new SklandGuideCatalogue(http), () => 1, (_, _) => new(""), _ => Task.CompletedTask, (_, _) => null);
            var profile = Path.Combine(folder.FullName, "Browser");
            var session = new SklandSessionWindow(Panel, profile) { Left = -20000, Top = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, Opacity = 0 };
            typeof(SklandBrowseView).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Panel.SklandView, session);
            session.AccountInvalidated += () => typeof(SklandBrowseView).GetMethod("UpdateAccount", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Panel.SklandView, null);
            session.Show();
            session.UpdateLayout();
            var browser = Descendants<WebView2>(session).Single();
            var create = CoreWebView2Environment.CreateAsync(userDataFolder: profile,
                options: new CoreWebView2EnvironmentOptions("--disable-background-networking"));
            Complete(create);
            var environment = create.Result;
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
            Complete(browser.EnsureCoreWebView2Async(environment));
            browserExit = exited.Task;
            var web = browser.CoreWebView2;
            Complete(web.AddScriptToExecuteOnDocumentCreatedAsync("""
                Object.defineProperty(navigator, 'onLine', { value: true });
                window.fixtureSubmissions = 0;
                window.requestFixtureHistory = () => {
                    if (window.fixtureRole !== 'fixture-role') throw Error('missing fixture role');
                    return fetch('/web/v1/game/garrison/guide/history-log?seasonId=season')
                    .then(response => response.json()).then(data => data.data.records.map(row => ({ id: row.id }))); };
                """));
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) =>
            {
                var path = new Uri(e.Request.Uri).AbsolutePath;
                const string modules = """
                    <!doctype html><meta charset="utf-8">
                    <script type="module" src="https://assets.skland.com/_static_assets/game-tools-arknights/entry_index-fixture.js"></script>
                    <script type="module" src="https://assets.skland.com/_static_assets/game-tools-arknights/dist-fixture.js"></script>
                    """;
                if (path.EndsWith("/edit", StringComparison.Ordinal)) EditorNavigations++;
                if (path.EndsWith("/history-log", StringComparison.Ordinal)) HistoryRequests++;
                var body = path switch
                {
                    "/arknights/stronghold-guide" => modules,
                    "/arknights/stronghold-guide/edit" => modules + """
                        <button onclick="window.requestFixtureHistory()">导入历史战绩</button>
                        """,
                    "/_static_assets/game-tools-arknights/entry_index-fixture.js" => """
                        export function a() { throw Error('unrelated initializer called'); }
                        export const aStyled = new Proxy(() => {}, {
                            get(target, key) {
                                if (!(key in target)) throw Error('not tagName or tagName is not exist');
                                return Reflect.get(target, key);
                            }
                        });
                        let GamePlayer;
                        function init_GamePlayer() { GamePlayer = Player; }
                        class Player {
                            ready(done) { setTimeout(done, 25); }
                            async getGameRole() {
                                window.roleReads = (window.roleReads || 0) + 1;
                                return {code: 0, data: window.fixtureUnbound ? null : {uid: 'fixture-role'}};
                            }
                        }
                        export { init_GamePlayer as i, GamePlayer as r };
                        export const t = {
                            ready() {},
                            get isLogin() { return !!localStorage.getItem('fixture-account'); },
                            get userInfo() { return { user: { id: localStorage.getItem('fixture-account'), nickname: '测试账号' } }; },
                            login() { return new Promise(resolve => window.completeFixtureLogin = () => {
                                localStorage.setItem('fixture-account', 'fixture'); resolve();
                            }); }
                        };
                        """ + (useEditor ? "init_GamePlayer();" : ""),
                    "/_static_assets/game-tools-arknights/dist-fixture.js" => """
                        export { aStyled } from './entry_index-fixture.js';
                        const page = { list: [], seasonResourceMap: {}, pageToken: '', hasMore: false };
                        export const client = {
                            getStaticInfo() { return { latestSeasonId: 'season',
                                operatorMap: { char_199_yak: { id: 'char_199_yak', name: '角峰',
                                    skills: [{ id: 'skill_id', name: '测试技能' }], modules: [{ id: 'module_id', name: '测试模组' }] } },
                                equipMap: { gear_id: { id: 'gear_id', name: '人事部文档' } },
                                factionMap: { ursusShip: { name: '乌萨斯' } }, strategyMap: { core: { name: '众志合一' } } }; },
                            setGameRole(uid) { window.fixtureRole = uid; },
                            getGuideList: () => page,
                            getMyCollectedList: () => page,
                            canCreateGuide: () => ({ canCreate: true }),
                            calculateActiveFactions: () => [{ id: 'ursusShip' }],
                            createGuide() { window.fixtureSubmissions++; return { guideId: 'never-publish' }; }
                        };
                        """ + (RejectDirect ? "client.fetchGameHistoryRecord = async () => window.roleReads % 2 === 1 ? { code: 10001 } : window.fixtureNoReply ? undefined : window.requestFixtureHistory();" : useEditor ? "" : "client.fetchGameHistoryRecord = window.requestFixtureHistory;"),
                    "/web/v1/game/garrison/guide/history-log" when RejectEditor => """{"code":403}""",
                    "/web/v1/game/garrison/guide/history-log" => MalformedHistory
                        ? """{"code":0,"data":{"records":[{"id":"malformed","bondInfo":{}}]}}"""
                        : """
                            {"code":0,"data":{"records":[{"id":"synced","bandId":"core","modeType":"MULTI","completeState":1,
                              "killCnt":73,"passRound":15,"activityId":"act3autochess","versionId":"version",
                              "chessSquad":[{"charId":"char_199_yak","mergeLevel":1,"skillId":"skill_id","moduleId":"module_id",
                                             "equips":[{"equipId":"gear_id"}]}],
                              "bondInfo":[{"bondId":"ursusShip","layer":60}]}]}}
                            """,
                    _ => ""
                };
                var type = path.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript"
                    : path.Contains("/web/", StringComparison.Ordinal) ? "application/json" : "text/html";
                e.Response = environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)), 200, "OK",
                    $"Content-Type: {type}; charset=utf-8\r\nAccess-Control-Allow-Origin: https://game.skland.com\r\nCache-Control: no-store\r\n");
            };
            session.Hide();
            Complete(session.InitializeAsync());
            return (session, web);
        }

        public void Dispose()
        {
            Panel.Close();
            if (browserExit != null) Complete(browserExit);
            folder.Delete(recursive: true);
        }
    }

    private static void AssertWithin(FrameworkElement root, FrameworkElement element)
    {
        Assert.True(element.IsVisible);
        var bounds = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        Assert.InRange(bounds.Left, -0.5, root.ActualWidth);
        Assert.InRange(bounds.Right, 0, root.ActualWidth + 0.5);
    }

    private static void Pump(UIElement element)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        element.UpdateLayout();
    }

    private static void WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(10))
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.True(condition(), "WPF state was not reached within 10 seconds.");
    }

    private static void Complete(Task task)
    {
        WaitFor(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static string Execute(CoreWebView2 web, string script)
    {
        var call = web.ExecuteScriptAsync(script);
        Complete(call);
        return call.Result;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }

    private static RenderTargetBitmap Render(FrameworkElement root, Brush? background, BitmapSource? popup = null, Point origin = default)
    {
        var drawing = new DrawingVisual();
        var bounds = new Rect(root.RenderSize);
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(background, null, bounds);
            context.DrawRectangle(new VisualBrush(root), null, bounds);
            if (popup != null) context.DrawImage(popup, new Rect(origin, new Size(popup.Width, popup.Height)));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        return bitmap;
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void VerifyContrast(IDictionary<string, double> ratios, string key, BitmapSource image,
        FrameworkElement element, Visual root, Brush foreground, Point sample)
    {
        var point = element.TranslatePoint(sample, (UIElement)root);
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
        Assert.Equal(255, pixel[3]);
        var ink = Assert.IsType<SolidColorBrush>(foreground).Color;
        static double Linear(double channel) => channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        static double Luminance(double r, double g, double b) => .2126 * Linear(r / 255) + .7152 * Linear(g / 255) + .0722 * Linear(b / 255);
        var alpha = ink.A / 255d;
        var light = Luminance(ink.R * alpha + pixel[2] * (1 - alpha), ink.G * alpha + pixel[1] * (1 - alpha), ink.B * alpha + pixel[0] * (1 - alpha));
        var dark = Luminance(pixel[2], pixel[1], pixel[0]);
        var ratio = (Math.Max(light, dark) + .05) / (Math.Min(light, dark) + .05);
        ratios[key] = Math.Round(ratio, 2);
        Assert.True(ratio >= 4.5, $"{key} contrast {ratio:F2} with ink {ink} and background {Color.FromRgb(pixel[2], pixel[1], pixel[0])}");
    }
}
