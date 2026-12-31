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
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Tests.Services;
using static HongxueCompanion.Tests.Views.UiVisualAssertions;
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

    [Trait("Layer", "ThemeMatrix")]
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
    [InlineData("NORMAL", "规程等级 5-8")]
    [InlineData("HARD", "规程等级 9-14")]
    [InlineData("ABYSS", "规程等级 15-20")]
    [InlineData("8", "规程等级 8")]
    public Task SklandHistory_DisplaysSoloDifficulty(string code, string label) =>
        ui.RunAsync(() => SklandHistoryViewTests.VerifySoloDifficulty(code, label), $"Skland-difficulty-{code}");

    [Fact]
    public Task SklandHistory_PublishLogsInBeforeOpeningPreview() =>
        ui.RunAsync(SklandHistoryViewTests.VerifyPublishLogin, nameof(SklandHistory_PublishLogsInBeforeOpeningPreview));
}

[Collection("WPF")]
public sealed partial class SklandHistoryViewTests(WpfTestHost ui)
{
    private static void CheckBossMarkers(FrameworkElement owner, params (bool Hidden, bool Killed)[] expected)
    {
        var frames = Descendants<Border>(owner).Where(b => b.Name == "BossFrame").ToArray();
        Assert.Equal(expected.Length, frames.Length);
        for (int i = 0; i < frames.Length; i++)
        {
            var (hidden, killed) = expected[i];
            var frame = frames[i];
            var grid = Assert.IsType<Grid>(frame.Parent);
            Assert.Equal(new Size(24, 24), frame.RenderSize);
            Assert.Equal(new CornerRadius(0), frame.CornerRadius);
            Assert.Equal(new Thickness(hidden ? 2 : 1), frame.BorderThickness);
            Assert.Same(owner.FindResource(hidden ? "EliteBrush" : "LineBrush"), frame.BorderBrush);
            Assert.DoesNotContain(Descendants<TextBlock>(grid), t => t.Text == "隐");
            if (i > 0) Assert.True(frame.TranslatePoint(default, frames[i - 1]).X >= 24);
            if (owner is Button)
            {
                var face = Assert.Single(Descendants<ContentControl>(grid), c => c.Name == "BossPortrait");
                Assert.Equal(killed ? 1 : 0.5, face.Opacity);
                Assert.IsType<HoverDetails>(face.ToolTip);
            }
            var mark = Assert.Single(Descendants<Border>(grid), b => b.Name == "Killed");
            Assert.Equal(killed, mark.IsVisible);
            if (!killed) continue;
            Assert.Equal(new Size(9, 9), mark.RenderSize);
            Assert.Equal(new Vector(17, 17), VisualTreeHelper.GetOffset(mark));
            Assert.Equal(new CornerRadius(4.5), mark.CornerRadius);
            Assert.Same(owner.FindResource("SuccessTextBrush"), mark.Background);
            var check = Assert.IsType<TextBlock>(mark.Child);
            Assert.Equal("✓", check.Text);
            Assert.Same(owner.FindResource("CardBackgroundBrush"), check.Foreground);
            AssertWithin(owner, mark);
        }
    }

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task HistoryBossOrderAndBadges(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var rows = fixture.Cache.Read("fixture");
        var first = rows.Single(r => r.Id == "solo");
        var second = rows.Single(r => r.Id == "multi");
        fixture.Cache.MergeAndSave("fixture", [
            first with { Bosses = [new("boss_1", true, true), new("boss_2", true)] },
            second with { Bosses = [new("boss_2", true)] },
            second with { Id = "survivor", EndTime = second.EndTime!.Value.AddMinutes(-1), Bosses = [new("boss_8", false), new("boss_2", true)] }
        ]);
        ThemeManager.Apply(theme, night);
        var panel = fixture.Panel;
        var view = panel.HistoryView;
        var root = (FrameworkElement)panel.Content;
        // Prevent the desktop pointer from retargeting the shared popup during synthetic hover.
        view.IsHitTestVisible = false;
        var folder = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "history-boss"));
        var contrasts = new Dictionary<string, double>();
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity >= 0.999);
        view.SectionTabs.SelectedIndex = 1;
        foreach (int width in new[] { 280, 310, 376 })
        {
            panel.Width = width;
            Pump(panel);
            var cards = MatchCards(view).ToArray();
            CheckBossMarkers(cards[0], (false, true), (true, true));
            CheckBossMarkers(cards[1], (false, true));
            CheckBossMarkers(cards[2], (false, true), (true, false));
            var image = Render(root, panel.Background, useLayoutBounds: true);
            SaveOptional(image, Path.Combine(folder.FullName, $"{theme}-{night}-{width}.png"));
            var mark = Descendants<Border>(cards[0]).First(b => b.Name == "Killed");
            VerifyContrast(contrasts, $"check-{width}", image, mark, root, ((TextBlock)mark.Child).Foreground, new Point(4, 1));
            cards[2].BringIntoView();
            Pump(panel);
            var survivor = Descendants<Border>(cards[2]).Last(b => b.Name == "BossFrame");
            Assert.True(new Rect(root.RenderSize).Contains(survivor.TransformToAncestor(root).TransformBounds(new Rect(survivor.RenderSize))));
            SaveOptional(Render(root, panel.Background, useLayoutBounds: true),
                Path.Combine(folder.FullName, $"{theme}-{night}-{width}-survivor.png"));
            cards[0].BringIntoView();
            Pump(panel);
        }
        File.WriteAllText(Path.Combine(folder.FullName, $"contrast-{theme}-{night}.json"), JsonSerializer.Serialize(contrasts));
        var match = MatchCards(view).First();
        var faces = Descendants<ContentControl>(match).Where(c => c.Name == "BossPortrait").ToArray();
        string[] names = ["假想敌：铳", "隐秘 · 假想敌：胄"];
        Assert.Equal(names, faces.Select(System.Windows.Automation.AutomationProperties.GetName));
        var tip = Assert.IsType<HoverDetails>(faces[1].ToolTip);
        var args = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [true], culture: null)!;
        faces[1].RaiseEvent(args);
        Pump(tip);
        Assert.True(tip.IsOpen);
        Assert.Same(faces[1], tip.PlacementTarget);
        Assert.Same(view.FindResource("HistoryBossDetails"), tip.ContentTemplate);
        var title = Assert.Single(Descendants<TextBlock>(tip), t => t.Name == "BossTitle");
        Assert.Equal(names[1], title.Text);
        Assert.Equal("假想敌：胄", Assert.IsType<BossDetails>(tip.Content).Boss.Name);
        tip.BeginAnimation(UIElement.OpacityProperty, null);
        SaveOptional(Render(tip, panel.Background), Path.Combine(folder.FullName, $"{theme}-{night}-hover.png"));
        tip.Close();
        Click(match);
        Pump(panel);
        var states = Descendants<Border>(view.DetailsCard).Where(b => b.Name == "KillState").ToArray();
        Assert.Equal(faces.Select(c => c.Content), states.Select(b => b.DataContext));
        SaveOptional(Render(root, panel.Background), Path.Combine(folder.FullName, $"{theme}-{night}-detail.png"));
    }, $"HistoryBossOrderAndBadges-{theme}-{night}");

    private static void CheckEliteFrame(Border frame)
    {
        Assert.Equal(new Thickness(2), frame.BorderThickness);
        Assert.Equal(new CornerRadius(0), frame.CornerRadius);
        Assert.Same(frame.FindResource("EliteBrush"), frame.BorderBrush);
        Assert.DoesNotContain(Descendants<TextBlock>(frame), t => t.Text is "精" or "★");
    }

    private static void CheckCompactFrames(Border[] slots)
    {
        Assert.Equal(8, slots.Length);
        var elite = slots.Where(slot => slot.BorderBrush == slot.FindResource("EliteBrush")).ToArray();
        Assert.Equal(2, elite.Length);
        Assert.All(elite, CheckEliteFrame);
        Assert.All(slots, slot => Assert.DoesNotContain(Descendants<TextBlock>(slot), t => t.Text is "精" or "★"));
    }

    [Fact]
    public Task OfficialSoloHistoryPromotesAndDisplaysSuspendedRounds() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var view = fixture.Panel.HistoryView;
        var store = view.TimelineStore = new LocalRunTimelineStore(fixture.DirectoryPath);
        var end = DateTimeOffset.Now;
        var start = end.AddHours(-4);
        var official = fixture.Cache.Read("fixture").Single(r => r.Id == "solo") with
        {
            StartTime = start, EndTime = end, PassRound = 1
        };
        fixture.Cache.MergeAndSave("fixture", [official]);
        store.SaveDraft(new(start, start.AddMinutes(6), "规程等级3", "palace", "“萨米的意志”", "", [], [],
            byte.MaxValue, [], [], [new() { Round = 1, Locked = true, Units = [new("角峰", true, 1, 1)] },
                new() { Round = 2 }], []));
        using var capture = new PassiveCaptureCoordinator(() => (1, 1), store: store);
        view.TimelineCapture = capture;
        fixture.OpenHistory();
        view.RefreshLocalRuns();
        Pump(fixture.Panel);
        Assert.False(store.HasLocalDraft);
        var run = Assert.Single(store.Read());
        Assert.Equal(end, run.End);
        Assert.Equal([true, false], run.Rounds.Select(r => r.Locked));
        Assert.Equal(2, view.Cards.Items.Count);
        Click(MatchCards(view).First());
        Pump(fixture.Panel);
        Assert.True(view.DetailTabs.IsVisible);
        Assert.Equal("逐回合复盘 (2)", view.ReplayTab.Content);
    }, nameof(OfficialSoloHistoryPromotesAndDisplaysSuspendedRounds));

    [Fact]
    public void TimelineMergesOnlyAdjacentActionsWithTheSameTarget()
    {
        RunAction[] actions = [new("买入", "摆渡人", -2), new("买入", "摆渡人", -2), new("买入", "角峰", -3),
            new("卖出", "角峰", 1), new("买入", "摆渡人", -2), new("换位", "", 0), new("换位", "", 0)];
        Assert.Equal([(new RunAction("买入", "摆渡人", -4), 2), (actions[2], 1), (actions[3], 1), (actions[4], 1), (actions[5], 2)],
            SklandHistoryView.MergeActions(actions));
    }

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunTimelinePages(bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture(timelineGear: true);
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var panel = fixture.Panel;
        panel.Width = 376;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        var root = (FrameworkElement)panel.Content;
        var folder = Path.Combine(TestOutput.Directory, "timeline");
        void Capture(string name)
        {
            Pump(panel);
            SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"{(night ? "night" : "day")}-{name}.png"));
        }
        var view = panel.HistoryView;
        var source = GarrisonRoundRoutesTests.DataDirectory;
        var board = view.Boards = Task.Run(() => GarrisonBoardStore.LoadAsync(source)).GetAwaiter().GetResult();
        var routes = view.Routes = Task.Run(() => GarrisonRoundRouteStore.LoadAsync(source)).GetAwaiter().GetResult();
        var store = view.TimelineStore = new LocalRunTimelineStore(fixture.DirectoryPath);
        var now = DateTimeOffset.Now;
        var initial = new RunRound
        {
            Round = 1, Locked = true, MapId = "palace", Category = "常规", ActiveMs = 12000, Operations = 6,
            Actions = [new("获取", "", 18), new("升级", "", -1), new("升级", "", -1), new("买入", "角峰", -3),
                new("买入", "角峰", -3), new("换位", "", 0), new("换位", "", 0)],
            Enemies = [new("源石虫", "常规", 5), new("普通囚犯", "常规", 2)],
            Bonds = [new("坚守", true, 2, 1, 1, false)],
            Level = 2, Upgraded = true, Balance = 10, PaidRefreshes = 0, FreeRefreshes = 0,
            StartHp = 0, Hp = 26, Units = [new("角峰", false, 2, 2), new("角峰", false, 4, 1)]
        };
        var sample = new RunRound
        {
            Round = 2, Locked = true, MapId = "palace", Category = "飞行",
            ActiveMs = 15000, Operations = 6,
            Actions = [new("获取", "", 24), new("买入", "角峰", -3), new("卖出", "角峰", 1), new("刷新", "", -18)],
            Enemies = [new("妖怪", "常规", 2), new("心虚设计师", "悬赏", 1)],
            Bonds = [new("炎", false, 1, 0, 0, false), new("乌萨斯", true, 3, 22, 0, true),
                new("迅捷", false, 1, 0, -2, true), new("坚守", true, 2, 33, 33, false)],
            Effects = [new("自愈", "我方单位每次受到伤害时回复50点生命值", false)],
            Level = 4, Upgraded = true, Balance = 18, PaidRefreshes = 2, FreeRefreshes = 1,
            StartHp = 26, Hp = 20, HpCost = 6, Escaped = [new("妖怪", "漏怪", 2)],
            Stored = [313, 402], GearChanges = [new("获得", 313), new("合成精锐", 352), new("穿戴", 352, "角峰")],
            Units = [new("角峰", true, 3, 1) { Equipment = [352, 321], Facing = Facing.Down },
                new("蓝毒", true, 2, 1) { Facing = Facing.Right, Equipment = [313] },
                new("黍", true, 3, 2) { Facing = Facing.Left, Equipment = [313, 321] },
                new("黑键", true, 4, 2) { Facing = Facing.Up },
                new("角峰", false, 9, -1) { Equipment = [313], Facing = Facing.Up }]
        };
        var run = new RunTimeline(Guid.NewGuid(), now.AddMinutes(-20), now, "规程等级16", "假想敌：铳", "假想敌：管",
            [initial, sample, .. Enumerable.Range(3, 13).Select(n => new RunRound { Round = n, Locked = true, Boss = n >= 14,
                MapId = "palace", Enemies = n == 14 ? [new("假想敌：铳", "领袖", 1)] : [],
                Level = n >= 8 ? 6 : 5, Upgraded = n is 3 or 8, Hp = 20, StartHp = 20, Balance = 6,
                Units = n == 14 ? [.. sample.Units.Select(u => u with { Equipment = [352, 321, 313] }),
                    new("蓝毒", false, 0, 0) { Facing = Facing.Right, Equipment = [352, 321, 313] }] : sample.Units,
                Bonds = [new("乌萨斯", true, 3, 22, 2, true)] })])
            { Bans = ["炎", "萨尔贡", "迅捷"], Diy = ["令", "伊内丝"] };
        store.Save(run);
        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity > 0.99);
        Capture("local");
        var match = MatchCards(view).First();
        Assert.Contains(Descendants<TextBlock>(match), x => x.Text == "本地记录");
        Click(match);
        Capture("folded");
        Assert.True(view.DetailTabs.IsVisible);
        Assert.Equal(1, view.DetailTabs.SelectedIndex);
        Assert.Equal("逐回合复盘 (15)", view.ReplayTab.Content);
        Assert.False(view.OverviewPanel.IsVisible);
        var cards = view.TimelinePanel.Children.OfType<Expander>().ToArray();
        Assert.Equal(15, cards.Length);
        Assert.All(cards, c => Assert.Null(c.Content));
        var labels = Descendants<TextBlock>(view.TimelinePanel).ToArray();
        var metrics = Descendants<UniformGrid>(view.TimelinePanel).Single(g => g.Columns == 3 && g.Rows == 2);
        Assert.Equal(6, metrics.Children.Count);
        Assert.Contains(labels, l => l.Text == "总掉血 6");
        Assert.Contains(labels, l => l.Text == "R8 达最高本");
        Assert.Contains(labels, l => l.Text == "生命 26");
        Assert.DoesNotContain(labels, l => l.Text.Contains("+26"));
        var env = Assert.Single(labels, l => l.Text.StartsWith("开局环境"));
        Assert.Contains("迅捷", Assert.IsType<TextBlock>(env.ToolTip).Text);
        Assert.Contains("令、伊内丝", ((TextBlock)env.ToolTip).Text);
        Assert.Contains(labels, l => l.Text.StartsWith("升本 Lv.4"));
        Assert.Same(view.FindResource("DangerBrush"), Assert.Single(labels, l => l.Text == "生命 20（-6）").Foreground);
        cards[0].IsExpanded = true;
        Capture("expanded");
        void CaptureCard(Expander card, string name)
        {
            Pump(panel);
            SaveOptional(Render(card, panel.Background, useLayoutBounds: true),
                Path.Combine(folder, $"{(night ? "night" : "day")}-{name}.png"));
        }
        CaptureCard(cards[0], "round1");
        Assert.Equal(2, Descendants<Avatar>(cards[0]).Count());
        var legacy = Descendants<Border>(cards[0]).Where(b => Equals(b.ToolTip, "角峰")).ToArray();
        Assert.Equal(2, legacy.Length);
        Assert.All(legacy, tile => Assert.Empty(Descendants<System.Windows.Shapes.Polygon>(tile)));
        Assert.All(legacy, tile => Assert.Empty(Descendants<System.Windows.Shapes.Line>(tile)));
        var terrain = Descendants<System.Windows.Shapes.Rectangle>(cards[0]).Where(t => t.Tag is BoardCellType).ToArray();
        Assert.Equal(36, terrain.Length);
        Assert.Single(terrain, t => t.Tag is BoardCellType.Defense);
        Assert.Equal(2, terrain.Count(t => t.Tag is BoardCellType.Spawn));
        Assert.Contains(terrain, t => t.Tag is BoardCellType.High);
        Assert.Contains(terrain, t => t.Tag is BoardCellType.Ground);
        Assert.NotEmpty(Descendants<System.Windows.Shapes.Polyline>(cards[0]));
        Assert.NotEmpty(Descendants<System.Windows.Shapes.Polygon>(cards[0]));
        var texts = Descendants<TextBlock>(cards[0]).Select(l => l.Text).ToArray();
        foreach (string text in new[] { "A", "D", "2", "10", "升级 ×2 (-2)", "买入 角峰 ×2 (-6)", "换位 ×2", "整备席空" })
            Assert.Contains(text, texts);
        Assert.DoesNotContain(texts, t => t.Contains("付费 0 次"));
        Assert.Empty(Descendants<UniformGrid>(cards[0]));
        cards[0].IsExpanded = false;
        cards[1].IsExpanded = true;
        CaptureCard(cards[1], "damage");
        CheckFacing(cards[1]);
        CheckBonds();
        foreach (var theme in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus })
        {
            ThemeManager.Apply(theme, night);
            CaptureCard(cards[1], $"damage-{theme}");
            CheckFacing(cards[1]);
        }
        ThemeManager.Apply(GameShopTheme.Closure, !night);
        Pump(panel);
        CheckFacing(cards[1]);
        CheckBonds();
        ThemeManager.Apply(GameShopTheme.Closure, night);
        Pump(panel);
        var replayBench = Assert.Single(Descendants<UniformGrid>(cards[1]));
        Assert.Equal(10, replayBench.Children.Count);
        Assert.Single(Descendants<Avatar>(replayBench.Children[9]));
        Assert.Equal("角峰", ((Border)replayBench.Children[9]).ToolTip);
        Assert.Empty(Descendants<System.Windows.Shapes.Polygon>(replayBench));
        Assert.Empty(Descendants<System.Windows.Shapes.Line>(replayBench));
        Assert.Empty(Descendants<Avatar>(replayBench.Children[0]));
        Assert.Contains(Descendants<TextBlock>(cards[1]), l => l.Text.Contains("妖怪 ×2") && l.Text.Contains("漏怪"));
        Assert.Contains(Descendants<TextBlock>(cards[1]), l => l.Text == "虚线为候选路线");
        Assert.DoesNotContain(Descendants<TextBlock>(cards[1]), l => l.Text is "精" or "★");
        Assert.Contains(Descendants<System.Windows.Shapes.Polyline>(cards[1]), line => line.Stroke == view.FindResource("AccentBrush"));
        Assert.Contains(Descendants<TextBlock>(cards[1]), l => l.Text == "刷店 3 次 · 付费 2 次 · 免费 1 次");
        Assert.Contains(Descendants<TextBlock>(cards[1]), l => l.Text.Contains("维式重锤 → 角峰"));
        var rack = Descendants<WrapPanel>(cards[1]).Single(p => p.Children.OfType<StackPanel>().Any(b => b.Tag is ushort));
        rack.BringIntoView();
        Capture("position");
        CheckIcons(cards[1], 8);
        AssertWithin(root, rack);
        cards[13].IsExpanded = true;
        CaptureCard(cards[13], "boss-board");
        var bossBoard = Assert.Single(Descendants<Canvas>(cards[13]));
        Assert.Equal(9 * 36, bossBoard.Width);
        Assert.Equal(Assert.Single(Descendants<Canvas>(cards[0])).Width - 16, bossBoard.Width);
        foreach (var theme in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus, GameShopTheme.Closure })
        {
            ThemeManager.Apply(theme, night);
            CaptureCard(cards[1], $"{theme}-formation");
            CheckFacing(cards[1]);
            panel.Width = 310;
            CaptureCard(cards[13], $"{theme}-boss");
            CheckFacing(cards[13], boss: true);
            var canvas = Assert.Single(Descendants<Canvas>(cards[13]));
            SaveOptional(Render(canvas, panel.Background, useLayoutBounds: true),
                Path.Combine(folder, $"{(night ? "night" : "day")}-{theme}-boss-native.png"));
            panel.Width = 376;
        }
        view.DetailTabs.SelectedIndex = 0;
        Pump(panel);
        Assert.True(view.LocalOverview.IsVisible);
        CheckFacing(view.LocalOverview);
        Capture("local-formation");
        Assert.False(view.TimelinePanel.IsVisible);
        Click(view.BackButton);
        var official = fixture.Cache.Read("fixture").Single(r => r.Id == "solo");
        // Match the linked record's smaller squad while the local run retains all four directions.
        run.Rounds[^1].Units = [sample.Units[0], sample.Units[^1]];
        store.Save(run with { Id = Guid.NewGuid(), Start = official.StartTime!.Value, End = official.EndTime!.Value,
            Mode = "规程等级3", Boss = "“萨米的意志”", Diy = [] });
        view.RefreshLocalRuns();
        Pump(panel);
        Assert.Equal(3, view.Cards.Items.Count);
        Click(MatchCards(view).Skip(1).First());
        Capture("overview");
        Assert.True(view.DetailTabs.IsVisible);
        Assert.Equal(0, view.DetailTabs.SelectedIndex);
        Assert.True(view.OverviewPanel.IsVisible);
        Assert.False(view.TimelinePanel.IsVisible);
        view.DetailTabs.SelectedIndex = 1;
        Capture("linked");
        Assert.True(view.TimelinePanel.IsVisible);
        Assert.False(view.OverviewPanel.IsVisible);
        Assert.DoesNotContain(Descendants<TextBlock>(view.TimelinePanel), l => l.Text.Contains("自选 0 人"));
        var final = view.TimelinePanel.Children.OfType<Expander>().Last();
        final.IsExpanded = true;
        Pump(panel);
        var settlement = Descendants<TextBlock>(final).Single(x => x.Text.Contains("森空岛结算 30 层"));
        CheckChange(settlement, "（战斗 +8）", "SuccessTextBrush");
        settlement.BringIntoView();
        Capture("merged");
        AssertWithin(root, settlement);
        Click(view.BackButton);
        Click(MatchCards(view).Last());
        Pump(panel);
        Assert.False(view.DetailTabs.IsVisible);
        Assert.True(view.OverviewPanel.IsVisible);
        Assert.False(view.TimelinePanel.IsVisible);
        Click(view.BackButton);

        var types = new EnemyTypeDataService();
        Complete(Task.Run(() => types.LoadAsync(source)));
        var deploy = panel.TrackingView.DeployPage;
        var ops = Task.Run(() => new JsonDataStore(source).LoadOperatorsAsync()).GetAwaiter().GetResult();
        deploy.Initialize(ops.ToDictionary(o => o.Name), [], board, panel.TrackingVm,
            new SettingsManager(fixture.DirectoryPath), new DeployPoolState { ManualMap = "desert_cactus" }, false, routes);
        var snap = new PassiveMatchSnapshot
        {
            Round = FieldGroup<RoundState>.Complete(new(9, 3), 1),
            Waves = [.. new byte[] { 6, 4, 7, 1, 1, 1, 1, 7, 4, 6, 7, 6, 4, 1, 1 }
                .Select((type, i) => new WaveForecast((byte)(i + 1), type))],
            Bonds = [new(1, true, 109, 5), new(14, true, 9, 2)], Effects = [new(0, 10), new(255, 20)]
        };
        var roster = new RoundEnemyInfo(9, ["源石虫", "普通囚犯"]);
        snap = snap with { KnownRounds = snap.KnownRounds.Add(9, roster) };
        var hud = new ShopEconomy(9, 5, 3, false, "险境模拟", true);
        deploy.SetRoundRouteContext(hud, roster);
        panel.MainTabs.SelectedItem = panel.RunInfoTab;
        var model = panel.EnemyVm;
        model.ConfigureForecast(routes, types);
        model.CurrentMode = hud.Mode;
        var bosses = new BossDataService();
        Complete(Task.Run(() => bosses.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data"))));
        model.Update(new("假想敌：茧", ["特训敌人·元素"], []) { HiddenBossName = "假想敌：管" },
            bosses.Lookup("假想敌：茧"), [types.LookupByTypeName("元素")], bosses.Lookup("假想敌：管"));
        model.UpdateForecast(snap, new(new Dictionary<string, RunEffect> { [CaptureContract.EffectKeys[0]] = sample.Effects[0] }));
        Pump(panel);
        Assert.False(panel.EnemyView.HiddenBossExpander.IsExpanded);
        var list = panel.EnemyView.ForecastList;
        Assert.Equal(15, list.Items.Count);
        var forecast = panel.EnemyView.ForecastExpander;
        void HoverRow(Button action)
        {
            var hover = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            var surface = Assert.IsType<Border>(((Grid)action.Parent).Parent);
            surface.SetValue(hover, true);
            Pump(panel);
            Assert.True(action.IsVisible);
        }
        Assert.True(forecast.IsExpanded);
        var header = Descendants<ToggleButton>(forecast).First();
        Assert.Contains(Descendants<TextBlock>(header), label => label.Text == "共 15 回合");
        var fold = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(header);
        fold.Toggle();
        Pump(panel);
        panel.CurrentRunInfo.ScrollToVerticalOffset(panel.CurrentRunInfo.VerticalOffset +
            header.TranslatePoint(new Point(), panel.CurrentRunInfo).Y - 80);
        Capture("forecast-collapsed");
        Assert.False(list.IsVisible);
        Assert.InRange(forecast.ActualHeight, 16, 34);
        fold.Toggle();
        Pump(panel);
        Assert.True(list.IsVisible);
        var button = Descendants<Button>(list).Single(b => b.DataContext is ForecastRow { Round: 10 });
        HoverRow(button);
        button.BringIntoView();
        Capture("forecast");
        panel.CurrentRunInfo.ScrollToEnd();
        Capture("effects");
        Assert.Contains(Descendants<TextBlock>(panel.EnemyView), t => t.Text == "未知局内增益");
        button.Command.Execute(button.CommandParameter);
        WaitForMap();
        deploy.BoardCard.BringIntoView();
        Capture("routes");
        Assert.Equal("R10 预览", deploy.RouteRoundLabel.Text);
        Assert.Contains("隐匿", deploy.RoundRouteStatus.Text);
        Assert.True(deploy.ReturnRound.IsVisible);
        Assert.NotEmpty(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<Border>());
        Assert.False(deploy.BoardStatusText.IsVisible);
        Assert.StartsWith("路线 ", deploy.RoutePhaseNumber.Text);
        Assert.True(deploy.RoutePhaseNumber.TranslatePoint(new Point(0, deploy.RoutePhaseNumber.ActualHeight), deploy.BoardCard).Y
            <= deploy.ReturnRound.TranslatePoint(new Point(), deploy.BoardCard).Y);
        var gates = deploy.RoundEnemyPanel.RouteDetails.Children.OfType<DockPanel>().ToArray();
        Assert.Equal(2, gates.Length);
        Assert.All(gates, g => Assert.InRange(g.ActualHeight, 20, 26));
        var upper = Assert.Single(gates, g => g.Tag is "upper");
        var lower = Assert.Single(gates, g => g.Tag is "lower");
        var expandUpper = Assert.Single(upper.Children.OfType<Button>());
        Assert.Equal("展开 ▾", expandUpper.Content);
        Assert.All(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<Border>(), row => Assert.False(row.IsVisible));
        var boardTop = deploy.BoardBox.TranslatePoint(new Point(), deploy.BoardCard).Y;
        Click(expandUpper);
        Capture("routes-upper");
        Assert.Equal("收起 ▴", expandUpper.Content);
        Assert.Equal(boardTop, deploy.BoardBox.TranslatePoint(new Point(), deploy.BoardCard).Y, 1);
        Assert.All(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<Border>(), row =>
            Assert.Equal(((GarrisonRoundRoute)row.Tag).Path.Lane == "upper", row.IsVisible));
        Assert.Equal("展开 ▾", Assert.Single(lower.Children.OfType<Button>()).Content);
        Click(expandUpper);
        Pump(panel);
        Assert.All(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<Border>(), row => Assert.False(row.IsVisible));
        Click(deploy.PreviousRound);
        Assert.Equal("R9 当前", deploy.RouteRoundLabel.Text);
        Assert.False(deploy.ReturnRound.IsVisible);
        Assert.Equal(Visibility.Visible, deploy.BoardStatusText.Visibility);
        Click(deploy.NextRound);
        Click(deploy.ReturnRound);
        Assert.Equal("R9 当前", deploy.RouteRoundLabel.Text);
        deploy.PreviewRound(14);
        Assert.Contains("", model.Forecast[13].Keys!);
        Assert.Contains("候选", deploy.RoundRouteStatus.Text);
        Capture("boss-route");
        var stage = Assert.Single(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<DockPanel>());
        Assert.Equal("stage", stage.Tag);
        Click(Assert.Single(stage.Children.OfType<Button>()));
        Capture("boss-route-expanded");
        Assert.Contains(Descendants<TextBlock>(deploy.RoundEnemyPanel.RouteDetails), t => t.IsVisible && t.Text.Contains("假想敌：茧"));
        deploy.SetRoundRouteContext(hud with { Round = 10 }, null);
        Assert.Equal("R10 当前", deploy.RouteRoundLabel.Text);
        Capture("current");
        panel.MainTabs.SelectedItem = panel.RunInfoTab;
        model.Clear();
        model.CurrentMode = "规程等级16";
        var first = new RoundEnemyInfo(1, ["源石虫", "妖怪"]);
        deploy.SetRoundRouteContext(hud with { Round = 1, Mode = model.CurrentMode }, first);
        model.UpdateRound(1, first);
        model.Update(new("盐风主教昆图斯", ["特训敌人·飞行", "特训敌人·元素"], []) { HiddenBossName = "假想敌：械" },
            bosses.Lookup("盐风主教昆图斯"), [types.LookupByTypeName("飞行"), types.LookupByTypeName("元素")], bosses.Lookup("假想敌：械"));
        WaitFor(() => list.IsVisible && ((FrameworkElement)panel.RunInfoTab.Content).Opacity > 0.99);
        Pump(panel);
        var solo = Descendants<Button>(list).Single(b => b.DataContext is ForecastRow { Round: 3 });
        HoverRow(solo);
        solo.BringIntoView();
        Capture("solo-forecast");
        solo.Command.Execute(solo.CommandParameter);
        WaitForMap();
        deploy.BoardCard.BringIntoView();
        Capture("solo-routes");
        Assert.Equal("R3 预览", deploy.RouteRoundLabel.Text);
        Assert.Contains("候选", deploy.RoundRouteStatus.Text);
        var soloGate = Assert.Single(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<DockPanel>());
        var summary = Assert.Single(Descendants<TextBlock>(soloGate), t => t.Text.Contains("下口"));
        Assert.Contains("8 种候选", summary.Text);
        Assert.Same(deploy.FindResource("AccentBrush"), summary.Foreground);
        var toggle = Assert.Single(soloGate.Children.OfType<Button>());
        Assert.Equal("展开 ▾", toggle.Content);
        Click(toggle);
        Capture("solo-routes-expanded");
        var chips = Descendants<Border>(deploy.RoundEnemyPanel.RouteDetails).Where(b => b.Style == deploy.FindResource("RouteEnemyChip")).ToArray();
        Assert.Equal(8, chips.Length);
        Assert.All(chips, chip =>
        {
            Assert.True(chip.IsVisible);
            AssertWithin(root, chip);
            Assert.Equal(new Thickness(1), chip.BorderThickness);
            Assert.True(chip.CornerRadius.TopLeft > 0 && chip.Padding.Left > 0);
        });
        Assert.Contains(Descendants<TextBlock>(deploy.RoundEnemyPanel.RouteDetails), t => t.IsVisible && t.Text.Contains("妖怪MKII"));
        var active = Assert.Single(deploy.RoundEnemyPanel.RouteDetails.Children.OfType<Border>(), r => r.Background != null);
        Assert.True(active.IsVisible);
        Assert.Same(deploy.FindResource("AccentSoftBrush"), active.Background);
        Click(toggle);
        Pump(panel);
        Assert.All(chips, chip => Assert.False(chip.IsVisible));
        Assert.DoesNotContain(Descendants<TextBlock>(deploy.RoundEnemyPanel.RouteDetails), t => t.Text.Contains("隐形弩手"));
        Assert.Contains(deploy.BoardCanvas.Children.OfType<System.Windows.Shapes.Polyline>(), p => p.StrokeDashArray?.Count > 0);
        var soloForecast = model.Forecast;
        deploy.PreviewRound(8);
        panel.Width = 280;
        Pump(panel);
        deploy.BoardCard.BringIntoView();
        Pump(panel);
        var narrow = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        narrow.Render(root);
        SaveOptional(narrow, Path.Combine(folder, $"{(night ? "night" : "day")}-routes-narrow.png"));
        var narrowGates = deploy.RoundEnemyPanel.RouteDetails.Children.OfType<DockPanel>().ToArray();
        Assert.Equal(2, narrowGates.Length);
        foreach (var gate in narrowGates)
        {
            var caption = Assert.Single(Descendants<TextBlock>(gate), t => t.Text.Contains("种候选"));
            Assert.Contains("21 种候选", caption.Text);
            var expand = Assert.Single(gate.Children.OfType<Button>());
            AssertWithin(root, expand);
            Assert.True(caption.TranslatePoint(new Point(caption.ActualWidth, 0), gate).X <= expand.TranslatePoint(new Point(), gate).X + .5);
        }
        panel.Width = 376;
        model.CurrentMode = "极速模拟";
        Click(deploy.MapChoices.Children.OfType<Button>().Single(b => b.Tag is "desert_crates"));
        deploy.SetRoundRouteContext(hud with { Round = 1, Mode = model.CurrentMode }, first);
        deploy.PreviewRound(9);
        Assert.Equal("R9 预览", deploy.RouteRoundLabel.Text);
        Assert.False(deploy.NextRound.IsEnabled);
        Assert.Contains("候选", deploy.RoundRouteStatus.Text);
        deploy.PreviewRound(10);
        Assert.Equal("R9 预览", deploy.RouteRoundLabel.Text);
        Click(deploy.ReturnRound);
        Assert.Equal("R1 当前", deploy.RouteRoundLabel.Text);

        deploy.ModeList.SelectedIndex = 0;
        Click(deploy.MapChoices.Children.OfType<Button>().Single(b => b.Tag is "desert_cactus"));
        var matched = new RoundEnemyInfo(1, ["源石虫", "普通囚犯"]);
        deploy.SetRoundRouteContext(hud with { Round = 1, Mode = "规程等级16" }, matched);
        deploy.SetForecast(soloForecast);
        model.RoundEnemies = matched;
        deploy.ShowLiveRoster(new("desert_cactus", 1, [
            new LiveUnit(new(new(3, 1), 2, default, [], null), 1, "角峰", null, true, false)
                { Passive = true, Equipment = [352, 321], IsElite = true },
            new LiveUnit(new(new(7, -1), 2, default, [], null), 2, "角峰", null, true, false)
                { Passive = true, Equipment = [313] }
        ]) { Equips = [new(313, 0), new(402, -1)] });
        Pump(panel);
        deploy.Scroller.ScrollToTop();
        Pump(panel);
        var origin = deploy.BoardCanvas.TranslatePoint(new Point(), root);
        var boardSize = deploy.BoardCanvas.RenderSize;
        var enemyCard = deploy.RoundEnemyPanel;
        Assert.Equal("本回合敌人 · 第 1 回合", enemyCard.TitleText.Text);
        Assert.True(enemyCard.ReadButton.IsVisible && enemyCard.ClearButton.IsVisible);
        Assert.False(enemyCard.RangeHint.IsVisible);
        Assert.Null(deploy.FindName("EquipmentRack"));
        Assert.Equal(10, deploy.BenchRow.Children.Count);
        Assert.Single(Descendants<Avatar>(deploy.BoardCanvas));
        Assert.Single(Descendants<Avatar>(deploy.BenchRow));
        CheckIcons(deploy.BoardCard, 0);
        CheckMap("map-current");
        deploy.PreviewRound(7);
        CheckMap("map-r7-folded");
        Assert.StartsWith("第 7 回合预览敌人", enemyCard.TitleText.Text);
        Assert.Contains("候选", enemyCard.TitleText.Text);
        Assert.False(enemyCard.ReadButton.IsVisible || enemyCard.ClearButton.IsVisible);
        Assert.True(enemyCard.RangeHint.IsVisible);
        var lowerGate = Assert.Single(enemyCard.RouteDetails.Children.OfType<DockPanel>(), g => g.Tag is "lower");
        var expandGate = Assert.Single(lowerGate.Children.OfType<Button>());
        Assert.Equal("展开 ▾", expandGate.Content);
        Click(expandGate);
        Pump(panel);
        Assert.Equal("收起 ▴", expandGate.Content);
        var chosen = enemyCard.RouteDetails.Children.OfType<Border>().First(b => b.IsVisible && b.Background == null
            && ((GarrisonRoundRoute)b.Tag).Path.Lane == "lower");
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.MouseUpEvent };
        var chip = Descendants<Border>(chosen).First(b => b.Style == deploy.FindResource("RouteEnemyChip"));
        Assert.Single(Descendants<Avatar>(chip)).RaiseEvent(click);
        Assert.True(click.Handled);
        Assert.Same(deploy.FindResource("AccentSoftBrush"), chosen.Background);
        Assert.Contains(deploy.BoardCanvas.Children.OfType<System.Windows.Shapes.Polyline>(),
            line => ReferenceEquals(line.Tag, chosen.Tag) && line.Opacity == 1);
        CheckMap("map-r7-expanded");
        Click(deploy.NextRound);
        CheckMap("map-r8-preview");
        Assert.StartsWith("第 8 回合预览敌人", enemyCard.TitleText.Text);
        Click(deploy.ReturnRound);
        Pump(panel);
        Assert.Equal(origin, deploy.BoardCanvas.TranslatePoint(new Point(), root));
        Assert.True(enemyCard.ReadButton.IsVisible);
        deploy.ShowLiveRoster(new("desert_cactus", 1, []));
        Pump(panel);
        CheckIcons(deploy.BoardCanvas, 0);
        CheckIcons(deploy.BenchRow, 0);

        model.CurrentMode = "规程等级16";
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        var start = new PassiveMatchSnapshot
        {
            Mode = model.CurrentMode, Round = FieldGroup<RoundState>.Complete(new(1, 3), 1),
            Waves = [new(3, 2), new(4, 2), new(5, 5)]
        };
        model.UpdateForecast(start, catalog);
        deploy.PreviewRound(3);
        Assert.Contains("候选", deploy.RoundRouteStatus.Text);
        model.UpdateForecast(start with { PlannedRounds = start.PlannedRounds
            .Add(3, new(3, ["“萨科塔之翼”", "妖怪MKII"]) { Counts = new Dictionary<string, int> { ["“萨科塔之翼”"] = 5, ["妖怪MKII"] = 4 } })
            .Add(4, new(4, ["“萨科塔之翼”", "妖怪MKII", "法术大师A1"]))
            .Add(5, new(5, ["尖端萨卡兹枯朽战车"]) { Counts = new Dictionary<string, int> { ["尖端萨卡兹枯朽战车"] = 12 } })
        }, catalog);
        Pump(panel);
        Assert.Equal("R3 预览", deploy.RouteRoundLabel.Text);
        Assert.DoesNotContain("候选", deploy.RoundRouteStatus.Text);
        Assert.Contains("飞行路线", deploy.RoundRouteStatus.Text);
        Click(deploy.ReturnRound);
        panel.Width = 280;
        panel.MainTabs.SelectedItem = panel.RunInfoTab;
        Pump(panel);
        var runPage = (FrameworkElement)panel.RunInfoTab.Content;
        WaitFor(() => list.IsVisible && runPage.Opacity == 1 && runPage.RenderTransform.Value.OffsetY == 0);
        list.BringIntoView();
        Capture("solo-planned");
        var detail = Assert.Single(Descendants<TextBlock>(list), t => t.Text == "尖端萨卡兹枯朽战车");
        AssertWithin(root, detail);
        AssertWithin(root, Assert.Single(Descendants<TextBlock>(list), t => t.Text == "×12"));
        Assert.DoesNotContain(Descendants<TextBlock>(list), t => t.Text.Contains("开局计划"));
        var hint = Assert.Single(Descendants<TextBlock>(header), t => t.Text == "· 含开局计划" && t.IsVisible);
        Assert.Same(hint.FindResource("TextSecondaryBrush"), hint.Foreground);
        Assert.Equal("未来回合为开局计划，悬赏等追加敌人以本回合实录为准", Assert.IsType<string>(hint.ToolTip));
        var preview = Descendants<Button>(list).Single(b => b.DataContext is ForecastRow { Round: 3 });
        HoverRow(preview);
        AssertWithin(root, preview);
        preview.Command.Execute(preview.CommandParameter);
        WaitForMap();
        Assert.Equal("R3 预览", deploy.RouteRoundLabel.Text);
        Click(deploy.NextRound);
        Assert.Equal("R4 预览", deploy.RouteRoundLabel.Text);
        Assert.Contains(Descendants<TextBlock>(enemyCard.RouteDetails), t => t.Text.Contains("法术大师A1"));
        Click(deploy.ReturnRound);
        Assert.Equal("R1 当前", deploy.RouteRoundLabel.Text);
        Assert.True(enemyCard.ReadButton.IsVisible);
        var bossScene = new RoundEnemyInfo(15, ["联合政府军犬pro", "“裂管之音”/“断弦之音”", "假想敌：再生"]);
        model.Clear();
        deploy.SetRoundRouteContext(hud with { Round = 15, Mode = model.CurrentMode }, bossScene);
        model.UpdateForecast(start with
        {
            OpeningEnemies = new("假想敌：械", [], []) { HiddenBossName = "假想敌：管" },
            Round = FieldGroup<RoundState>.Complete(new(15, 3), 2),
            KnownRounds = start.KnownRounds.Add(15, bossScene),
            PlannedRounds = start.PlannedRounds.Add(15, bossScene)
        }, catalog);
        Assert.Equal("R15 当前", deploy.RouteRoundLabel.Text);
        Assert.Contains("关卡", deploy.RoundRouteStatus.Text);

        void CheckMap(string name)
        {
            Pump(panel);
            Assert.Equal(origin, deploy.BoardCanvas.TranslatePoint(new Point(), root));
            Assert.Equal(boardSize, deploy.BoardCanvas.RenderSize);
            Assert.Equal(deploy.MapContent.Children.IndexOf(deploy.BoardCard) + 1, deploy.MapContent.Children.IndexOf(enemyCard));
            Assert.True(enemyCard.RouteDetails.IsVisible);
            Assert.NotEmpty(enemyCard.RouteDetails.Children.OfType<Border>());
            Assert.False(enemyCard.SummaryText.IsVisible || enemyCard.PreviewFallback.IsVisible);
            Assert.False(deploy.BoardCard.IsAncestorOf(enemyCard.RouteDetails));
            Assert.True(enemyCard.IsAncestorOf(enemyCard.RouteDetails));
            CheckIcons(deploy.BoardCard, 0);
            SaveOptional(Render(deploy.MapContent, panel.Background, useLayoutBounds: true),
                Path.Combine(folder, $"{(night ? "night" : "day")}-{name}.png"));
        }

        void CheckFacing(FrameworkElement parent, bool boss = false)
        {
            var positions = new List<(string, int, int)> { ("角峰 · 精锐 · 朝下", 17, 33), ("蓝毒 · 精锐 · 朝右", 33, 17),
                ("黍 · 精锐 · 朝左", 1, 17), ("黑键 · 精锐 · 朝上", 17, 1) };
            if (boss) positions.Add(("蓝毒 · 朝右", 33, 17));
            foreach (var (tip, x, y) in positions)
            {
                var tile = Assert.Single(Descendants<Border>(parent), b => Equals(b.ToolTip, tip));
                var arrow = Assert.Single(Descendants<System.Windows.Shapes.Polygon>(tile));
                Assert.Equal(new Point(x, y), arrow.TransformToAncestor(tile).Transform(arrow.Points[0]));
                var stripe = Assert.Single(Descendants<System.Windows.Shapes.Line>(tile));
                Assert.Same(view.FindResource("SuccessBrush"), stripe.Stroke);
                Assert.Same(view.FindResource("SuccessBrush"), arrow.Fill);
                Assert.Same(view.FindResource("CardBackgroundBrush"), arrow.Stroke);
                Assert.True(DependencyPropertyHelper.GetValueSource(stripe, System.Windows.Shapes.Shape.StrokeProperty).IsExpression);
                Assert.True(DependencyPropertyHelper.GetValueSource(arrow, System.Windows.Shapes.Shape.FillProperty).IsExpression);
                Assert.True(DependencyPropertyHelper.GetValueSource(arrow, System.Windows.Shapes.Shape.StrokeProperty).IsExpression);
                Assert.Equal(1.5, arrow.StrokeThickness);
                Assert.InRange(stripe.StrokeThickness, 2.5, 3);
                Assert.False(stripe.IsHitTestVisible);
                Assert.False(arrow.IsHitTestVisible);
                var bounds = arrow.TransformToAncestor(tile).TransformBounds(arrow.RenderedGeometry.Bounds);
                bounds.Inflate(arrow.StrokeThickness / 2, arrow.StrokeThickness / 2);
                var stroke = stripe.RenderedGeometry.GetRenderBounds(new Pen(stripe.Stroke, stripe.StrokeThickness));
                Assert.True(new Rect(stripe.RenderSize).Contains(stroke), $"{tip} 边条被裁剪 {stroke}");
                var edge = stripe.TransformToAncestor(tile).TransformBounds(stroke);
                bool vertical = x != 17;
                Assert.InRange(vertical ? edge.Height : edge.Width, 16, 18);
                Assert.Equal(17, vertical ? edge.Y + edge.Height / 2 : edge.X + edge.Width / 2, 3);
                Assert.True(edge.Contains(new Point(x, y)), $"{tip} 边条偏离箭头 {edge}");
                var cell = new Rect(-1, -1, tile.ActualWidth + 2, tile.ActualHeight + 2);
                Assert.True(cell.Contains(bounds) && cell.Contains(edge), $"{tip} 越界 {bounds} / {edge}");
                var badges = Descendants<Viewbox>(tile).Cast<FrameworkElement>().ToList();
                if (boss)
                {
                    var strip = Assert.IsType<StackPanel>(Assert.IsType<Viewbox>(Assert.Single(badges)).Child);
                    Assert.Equal(3, strip.Children.Count);
                    Assert.Equal(y == 33 ? Orientation.Vertical : Orientation.Horizontal, strip.Orientation);
                }
                if (tip.Contains("精锐")) CheckEliteFrame(tile);
                else Assert.Equal(new Thickness(1), tile.BorderThickness);
                foreach (var badge in badges)
                {
                    var badgeBounds = badge.TransformToAncestor(tile).TransformBounds(new Rect(badge.RenderSize));
                    foreach (var marker in new[] { bounds, edge })
                    {
                        var overlap = Rect.Intersect(marker, badgeBounds);
                        Assert.True(overlap.IsEmpty || overlap.Width <= 0.01 || overlap.Height <= 0.01, $"{tip} 角标重叠 {overlap}");
                    }
                }
            }
        }

        void CheckBonds()
        {
            var labels = Descendants<TextBlock>(Assert.IsType<StackPanel>(cards[1].Content)).ToArray();
            var statuses = labels.Where(t => t.Text is "新激活" or "取消激活" or "激活" or "未激活").ToArray();
            Assert.Equal(["新激活", "取消激活", "激活", "未激活"], statuses.Select(t => t.Text));
            foreach (var (i, foreground, background) in new[] { (0, "SuccessTextBrush", "SuccessTintBrush"),
                (1, "DangerBrush", "DangerTintBrush"), (2, "AccentBrush", "AccentTintBrush") })
            {
                var pill = Assert.IsType<Border>(statuses[i].Parent);
                Assert.Same(view.FindResource("HistoryPill"), pill.Style);
                Assert.Same(view.FindResource(foreground), statuses[i].Foreground);
                Assert.Same(view.FindResource(background), pill.Background);
            }
            Assert.Same(view.FindResource("TextSecondaryBrush"), statuses[3].Foreground);
            Assert.Null(Assert.IsType<Border>(statuses[3].Parent).Background);
            Assert.DoesNotContain(labels, l => l.Text.Contains("（0）") || l.Text.Contains("(0)"));
            foreach (string name in new[] { "坚守", "迅捷", "乌萨斯", "炎" })
            {
                var title = Assert.Single(labels, l => l.Text == name);
                Assert.Equal(name == "炎" ? FontWeights.Normal : FontWeights.SemiBold, title.FontWeight);
                Assert.Same(view.FindResource(name == "炎" ? "TextSecondaryBrush" : "TextPrimaryBrush"), title.Foreground);
                if (name == "坚守") CheckChange(title, "（+33）", "SuccessTextBrush");
                if (name == "迅捷") CheckChange(title, "（-2）", "DangerBrush");
            }
        }

        void CheckChange(TextBlock details, string text, string brush)
        {
            var change = Assert.Single(Descendants<TextBlock>(details.Parent), r => r.Text == text);
            Assert.Equal(FontWeights.SemiBold, change.FontWeight);
            Assert.Same(view.FindResource(brush), change.Foreground);
        }

        void CheckIcons(FrameworkElement parent, int count)
        {
            var icons = Descendants<StackPanel>(parent).Where(p => p.Tag is ushort).ToArray();
            Assert.Equal(count, icons.Length);
            foreach (var icon in icons)
            {
                var border = Assert.IsType<Border>(icon.Children[0]);
                Assert.NotNull(Assert.IsType<Image>(border.Child).Source);
                var text = Assert.IsType<TextBlock>(icon.ToolTip).Text;
                Assert.Contains("阶\n", text);
                if ((ushort)icon.Tag != 352) continue;
                Assert.Same(parent.FindResource("EliteBrush"), border.BorderBrush);
                Assert.Contains("精锐", text);
                Assert.Contains("攻击力+25%", text);
            }
        }

        void WaitForMap()
        {
            Pump(panel);
            WaitFor(() => deploy.BoardCard.IsVisible && panel.TrackingView.Opacity > 0.99 && deploy.Opacity > 0.99);
        }
    }, $"{nameof(RunTimelinePages)}-{night}");

    [Theory]
    [InlineData(false, 280)]
    [InlineData(true, 280)]
    [InlineData(false, 400)]
    [InlineData(true, 400)]
    public Task NavigationPages(bool night, int width) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var panel = fixture.Panel;
        panel.Width = width;
        panel.Height = Math.Min(680, SystemParameters.WorkArea.Height);
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var folder = Path.Combine(TestOutput.Directory, "navigation-pages");
        void Capture(string page)
        {
            Complete(Task.Delay(300));
            Pump(panel);
            var root = (FrameworkElement)panel.Content;
            Assert.InRange(root.ActualWidth, width - 2, width + 2);
            SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"{(night ? "night" : "day")}-{width}-{page}.png"));
        }
        Button Move(CheckBox toggle, string arrow) =>
            ((DockPanel)toggle.Parent).Children.OfType<Button>().Single(b => Equals(b.Content, arrow));
        void Saved() { WaitFor(() => panel.NavigationOptions.IsEnabled); Pump(panel); }
        var tabs = panel.MainTabs;
        var original = new[] { panel.CodexTab, panel.TrackingTab, panel.LineupsTab, panel.RunInfoTab, panel.HistoryTab };
        Assert.Equal(original, tabs.Items.Cast<TabItem>());
        Assert.Equal(["图鉴", "追踪", "阵容", "对局", "战绩"], original.Select(t => (string)t.Header));
        Assert.Equal("卫戍战绩", panel.HistoryTab.ToolTip);
        Assert.Equal("对局信息", panel.RunInfoTab.ToolTip);
        Assert.Null(panel.FindName("RunInfoSegment"));
        tabs.SelectedItem = panel.RunInfoTab;
        var data = GarrisonRoundRoutesTests.DataDirectory;
        var bosses = new BossDataService();
        var types = new EnemyTypeDataService();
        Complete(Task.Run(() => Task.WhenAll(bosses.LoadAsync(data), types.LoadAsync(data))));
        panel.EnemyVm.ConfigureForecast(Task.Run(() => GarrisonRoundRouteStore.LoadAsync(data)).GetAwaiter().GetResult(), types);
        panel.EnemyVm.CurrentMode = "险境模拟";
        panel.EnemyVm.Update(new("假想敌：茧", ["特训敌人·元素"], []) { HiddenBossName = "假想敌：管" },
            bosses.Lookup("假想敌：茧"), [types.LookupByTypeName("元素")], bosses.Lookup("假想敌：管"));
        panel.EnemyVm.UpdateForecast(new PassiveMatchSnapshot
        {
            Mode = "险境模拟", MapId = "desert_cactus",
            Round = FieldGroup<RoundState>.Complete(new(4, 3), 1),
            Waves = [.. new byte[] { 6, 4, 7, 1, 1, 1, 1, 7, 4, 6, 7, 6, 4, 1, 1 }
                .Select((type, i) => new WaveForecast((byte)(i + 1), type))]
        }, new(new Dictionary<string, RunEffect>()));
        Capture("run");
        Assert.True(panel.RunBanView.IsVisible && panel.EnemyView.IsVisible);
        Assert.False(panel.HistoryView.IsVisible);
        fixture.OpenHistory();
        Capture("history");
        Assert.True(panel.HistoryView.IsVisible);
        Assert.Same(panel.HistoryView, panel.HistoryTab.Content);
        Assert.False(panel.CurrentRunInfo.IsVisible);
        panel.SettingsPanel.Visibility = Visibility.Visible;
        panel.SettingsCategoryList.SelectedIndex = 1;
        Pump(panel);
        panel.NavigationOptions.BringIntoView();
        Capture("settings");
        Assert.False(Move(panel.CodexNavigationToggle, "↑").IsEnabled);
        Assert.False(Move(panel.HistoryNavigationToggle, "↓").IsEnabled);
        Assert.All(panel.NavigationRows.Children.Cast<DockPanel>(), row =>
        {
            Assert.True(row.IsVisible);
            Assert.True(row.ActualWidth >= row.DesiredSize.Width);
        });
        for (int i = 0; i < 4; i++)
        {
            Click(Move(panel.HistoryNavigationToggle, "↑"));
            Saved();
            Assert.Same(panel.HistoryTab, tabs.SelectedItem);
        }
        Click(Move(panel.CodexNavigationToggle, "↓"));
        Saved();
        Assert.Equal([panel.HistoryTab, panel.TrackingTab, panel.CodexTab, panel.LineupsTab, panel.RunInfoTab], tabs.Items.Cast<TabItem>());
        panel.SettingsPanel.Visibility = Visibility.Collapsed;
        Capture("reordered");
        Assert.Equal(UiScaleTarget.History, panel.ActiveScaleTarget);
        Assert.True(panel.HistoryTab.TranslatePoint(new Point(), tabs).X < panel.TrackingTab.TranslatePoint(new Point(), tabs).X);
        panel.HistoryNavigationToggle.IsChecked = false;
        panel.HistoryNavigationToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Saved();
        Assert.Same(panel.TrackingTab, tabs.SelectedItem);
        var settings = new SettingsManager(fixture.DirectoryPath);
        var stored = settings.LoadNavigationVisibilityAsync();
        Complete(stored);
        Assert.False(stored.Result.History);
        Assert.NotNull(stored.Result.Order);
        Assert.Equal(["History", "Tracking", "Codex", "Lineups", "RunInfo"], stored.Result.Order);
        panel.InitNavigation(new());
        panel.InitNavigation(stored.Result);
        Assert.Same(panel.HistoryTab, tabs.Items[0]);
        Assert.Equal(Visibility.Collapsed, panel.HistoryTab.Visibility);
        Click(panel.ResetNavigation);
        Saved();
        Assert.Equal(original, tabs.Items.Cast<TabItem>());
        Assert.All(original, tab => Assert.Equal(Visibility.Visible, tab.Visibility));
        Assert.Same(panel.TrackingTab, tabs.SelectedItem);
        var restored = settings.LoadNavigationVisibilityAsync();
        Complete(restored);
        Assert.True(restored.Result.History);
        Assert.Equal(NavigationVisibility.DefaultOrder, restored.Result.Order);
    }, $"NavigationPages-{night}-{width}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RecognitionAndNavigationSettings(bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var panel = fixture.Panel;
        panel.Width = 376;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        panel.UiThemeSelector.SelectedIndex = (int)GameShopTheme.Closure;
        panel.DayNightSelector.SelectedIndex = night ? 1 : 0;
        ThemeManager.Apply(GameShopTheme.Closure, night);
        panel.InitNavigation(new());
        panel.InitAutoRecognition(true);
        panel.InitAutomaticPurchaseTracking(true);
        panel.InitAutomaticRoundEnemies(false);
        panel.InitStartupInformation(true);
        panel.InitBoardOverlay(true, false, new());
        var folder = Path.Combine(TestOutput.Directory, "recognition-navigation");
        var root = (FrameworkElement)panel.Content;
        void Capture(string name)
        {
            Complete(Task.Delay(250));
            Pump(panel);
            SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"{(night ? "night" : "day")}-{name}.png"));
        }
        void HideTab(CheckBox toggle, int remaining)
        {
            Assert.True(toggle.IsEnabled);
            toggle.IsChecked = false;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitFor(() => panel.NavigationOptions.IsEnabled);
            Pump(panel);
            Assert.Equal(5, panel.MainTabs.Items.Count);
            var visible = panel.MainTabs.Items.Cast<TabItem>().Where(tab => tab.Visibility == Visibility.Visible).ToArray();
            Assert.Equal(remaining, visible.Length);
            var strip = (UniformGrid)panel.MainTabs.Template.FindName("HeaderPanel", panel.MainTabs);
            Assert.True(strip.ActualWidth > 0);
            for (int i = 0; i < remaining; i++)
            {
                double width = strip.ActualWidth / remaining;
                Assert.InRange(visible[i].ActualWidth, width - 1, width + 1);
                Assert.InRange(visible[i].TranslatePoint(new Point(), strip).X, i * width - 1, i * width + 1);
            }
        }

        panel.MainTabs.SelectedItem = panel.TrackingTab;
        panel.SettingsPanel.Visibility = Visibility.Visible;
        Pump(panel);
        var offset = panel.AutoRecognitionToggle.TranslatePoint(new Point(), panel.GameSettingsPage).Y;
        panel.SettingsScroll.ScrollToVerticalOffset(offset - 52);
        CheckBox[] children = [panel.AutomaticPurchaseTrackingToggle, panel.AutomaticRoundEnemiesToggle,
            panel.StartupInformationToggle, panel.PlacementOverlayToggle, panel.BoardOverlayToggle, panel.EnemyRouteOverlayToggle];
        var saved = children.Select(toggle => toggle.IsChecked).ToArray();
        var enabled = children.Select(toggle => toggle.IsEnabled).ToArray();
        Capture("auto-on");
        panel.AutoRecognitionToggle.IsChecked = false;
        WaitFor(() => panel.AutoRecognitionToggle.IsEnabled);
        Capture("auto-off");
        Assert.All(children, toggle => Assert.False(toggle.IsEnabled));
        Assert.Equal(saved, children.Select(toggle => toggle.IsChecked));
        panel.AutoRecognitionToggle.IsChecked = true;
        WaitFor(() => panel.AutoRecognitionToggle.IsEnabled);
        Pump(panel);
        Assert.Equal(enabled, children.Select(toggle => toggle.IsEnabled));
        Assert.Equal(saved, children.Select(toggle => toggle.IsChecked));

        panel.SettingsCategoryList.SelectedIndex = 1;
        HideTab(panel.TrackingNavigationToggle, 4);
        Assert.Same(panel.CodexTab, panel.MainTabs.SelectedItem);
        HideTab(panel.HistoryNavigationToggle, 3);
        Capture("navigation");
        panel.SettingsPanel.Visibility = Visibility.Collapsed;
        Capture("three-tabs");
        panel.MainTabs.SelectedItem = panel.TrackingTab;
        Assert.Same(panel.CodexTab, panel.MainTabs.SelectedItem);
        HideTab(panel.LineupsNavigationToggle, 2);
        panel.ShowLineupsSegment(false);
        panel.NavigateAfterGameStart();
        Assert.Same(panel.CodexTab, panel.MainTabs.SelectedItem);
        HideTab(panel.CodexNavigationToggle, 1);
        Assert.Same(panel.RunInfoTab, panel.MainTabs.SelectedItem);
        Assert.False(panel.RunInfoNavigationToggle.IsEnabled);
        Assert.Equal("至少保留一个导航栏位", panel.RunInfoNavigationToggle.ToolTip);
    }, $"RecognitionAndNavigationSettings-{night}");

    [Theory]
    [InlineData(false, 16)]
    [InlineData(true, 16)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public Task SklandReportRendersSeasonActivityAndExportsOnlyStatistics(bool night, int badgeCount) => ui.RunAsync(() =>
    {
        var catalogue = Task.Run(() => new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"))
            .LoadStrategiesAsync()).GetAwaiter().GetResult();
        var strategies = catalogue.OrderBy(s => s.Id switch { "band_amiya" => 0, "band_bonus" => 1, _ => 2 }).Take(16).ToArray();
        strategies[0].Id = "core";
        using var fixture = new SidebarFixture(extraMatches: 1, strategies: strategies);
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var panel = fixture.Panel;
        panel.Width = 376;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        var view = panel.HistoryView;
        var folder = Path.Combine(TestOutput.Directory, "skland-report");
        var theme = (night ? "night" : "day") + (badgeCount switch { 0 => "-empty", 1 => "-master", 16 => "-mixed", _ => "" });
        var season = SklandSeasonStatistics.SequenceOne;
        const string avatarUrl = "https://zonai.skland.com/example.png";
        if (!night) fixture.CacheAvatar(avatarUrl);
        var career = SklandHistoryService.ParseGarrison(JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.BattleInfo),
            JsonSerializer.Deserialize<JsonElement>(SklandDirectClientTests.NestedResource), season).Career with
        {
            ActivityId = season, Seasons = [new(season, "规程·序列I")], NormalTitles = 58, SpecialTitles = 21,
            SpecialStrategyIds = badgeCount == 1 ? null : strategies.Take(badgeCount).Select(s => s.Id).ToArray(),
            MasterStrategyIds = badgeCount == 16 ? strategies.Where((_, i) => i % 4 == 0).Select(s => s.Id).ToArray()
                : badgeCount == 1 ? ["core"] : [], AvatarUrl = avatarUrl,
            TitleTypeCounts = new() { ["COIN"] = 2, ["KILL"] = 1, ["DAMAGE"] = 2, ["BOND"] = 20, ["CHAR"] = 22, ["EQUIP"] = 11 },
            NormalTitleItems = [new("1", "坚实盟约", 12), new("2", "不朽盟约", 8), new("3", "可靠后盾", 0),
                new("4", "力挽狂澜", 1), new("5", "有备无患", 6), new("6", "万事俱备", 5), new("7", "一掷百金", 2),
                new("8", "挥金如土", 0), new("9", "汇聚人才", 21), new("10", "精英云集", 1), new("11", "中流砥柱", 0), new("12", "绝对核心", 2)],
            SpecialTitleItems = [new("13", "百花齐放", 1), new("14", "救火队长", 6), new("15", "精挑细选", 0),
                new("16", "富贵浮云", 12), new("17", "孤胆先锋", 1), new("18", "幕后领袖", 1)]
        };
        var squad = new[] { "角峰", "蓝毒", "黍", "黑键", "艾雅法拉", "烛煌", "纯烬艾雅法拉", "引星棘刺" }
            .Select((name, index) => new SklandHistoryOperator(name, index >= 4, "", "")).ToArray();
        var rows = Enumerable.Range(0, 36).SelectMany(i => Enumerable.Range(0, i % 6 + 1).Select(j =>
        {
            var end = new DateTimeOffset(DateTime.Today.AddDays(-(i * 31 % 89)).AddHours(12));
            return SklandHistoryServiceTests.Row($"match-{i}-{j}", "SINGLE") with
            {
                SeasonId = season, StartTime = end.AddHours(-1), EndTime = end, Success = j % 2 == 0,
                StrategyId = i % 4 == 0 ? "band_bonus" : "core", ModeLabel = "规程等级 15", PassRound = 15,
                Operators = squad.Take(8 - i % 7).ToArray(), CoinSpent = 161, Kills = 250, SyncCnt = 9,
                Bosses = i == 0 ? [new("boss_1", true, true), new("boss_2", true), new("boss_3", false)]
                    : i % 6 == 0 ? [new("boss_1", true)] : [],
                Covenants = i == 0 ? [new("lethania", 366)] : i % 5 == 0 ? [new("精准", 246)] : [new("ursus", 35)]
            };
        })).ToArray();
        var profile = new SklandHistoryAccount("测试博士", avatarUrl, DateTimeOffset.Now);
        var previous = career with { ActivityId = "act1", SpecialStrategyIds = [], MasterStrategyIds = [] };
        fixture.Cache.SaveGarrison("role:987654321", new(previous, [rows[0] with { Id = "other", SeasonId = "act1" }]), profile);
        fixture.Cache.SaveGarrison("role:987654321", new(career, rows), profile);
        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity >= 0.999);
        view.SectionTabs.SelectedIndex = 0;
        Pump(panel);
        Assert.Equal("近 14 周 · 126 局", view.ActivityPeriod.Text);
        Assert.Equal(night, view.DoctorAvatar.Source == null);
        if (night) Assert.Equal("测", Assert.Single(Descendants<TextBlock>(view.DoctorAvatar)).Text);
        var wall = view.CareerBadgePanel;
        var button = view.CareerBadgeButton;
        Border[] CheckBadgeRows(int count, int rowCount)
        {
            Assert.True(view.CareerBadges.IsVisible);
            Assert.Equal(count, view.CareerBadges.Items.Count);
            var tiles = Descendants<Border>(view.CareerBadges).Where(b => b.Name == "Tile").ToArray();
            Assert.Equal(count, tiles.Length);
            Assert.Equal(rowCount, tiles.Select(b => b.TranslatePoint(default, wall).Y).Distinct().Count());
            for (int i = 0; i < tiles.Length; i++)
            {
                AssertWithin(wall, tiles[i]);
                AssertIcon(tiles[i], strategies[i].IconPath);
            }
            return tiles;
        }
        Assert.Equal(badgeCount == 16 ? Visibility.Visible : Visibility.Collapsed, button.Visibility);
        Assert.Equal(badgeCount == 0 ? Visibility.Collapsed : Visibility.Visible, view.CareerBadgePanel.Visibility);
        if (badgeCount == 0)
        {
            Assert.Empty(view.CareerBadges.Items);
            Assert.Equal(0, wall.ActualHeight);
        }
        var root = (FrameworkElement)panel.Content;
        var collapsedHeight = wall.ActualHeight;
        if (badgeCount == 16)
        {
            Assert.Equal(" · 含 4 镀层", view.CareerMasterCount.Text);
            Assert.Equal("展开 ▾", button.Content);
            Assert.Equal(wall.ActualWidth, button.TranslatePoint(new Point(button.ActualWidth, 0), wall).X, 1);
            CheckBadgeRows(8, 1);
            SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"sidebar-{theme}-collapsed.png"));
            Click(button);
            Pump(panel);
            Assert.Equal("收起 ▴", button.Content);
            Assert.True(wall.ActualHeight > collapsedHeight);
        }
        const string normalHint = "普通策略标识（完成 3 次模拟作战）";
        const string masterHint = "镀层策略标识（完成 6 次模拟作战）";
        static void CheckTower(Control mark, bool master)
        {
            Assert.Equal(new Size(15, 15), mark.RenderSize);
            Assert.Equal(master ? masterHint : normalHint, mark.ToolTip);
            Assert.Equal(master, Descendants<Canvas>(mark).Single(c => c.Name == "Plating").IsVisible);
            var frame = Descendants<System.Windows.Shapes.Path>(mark).Single(p => p.Name == "Frame");
            Assert.Equal(master, frame.Stroke is LinearGradientBrush);
        }
        if (badgeCount > 0)
        {
            Assert.Equal($"特殊策略标识 · {badgeCount}", view.CareerBadgeTitle.Text);
            var tiles = CheckBadgeRows(badgeCount, badgeCount == 16 ? 2 : 1);
            Assert.Empty(Descendants<TextBlock>(view.CareerBadges));
            for (int i = 0; i < tiles.Length; i++)
            {
                var tile = tiles[i];
                Assert.Equal(new Size(34, 34), tile.RenderSize);
                Assert.Equal(new CornerRadius(3), tile.CornerRadius);
                var master = career.IsMaster(strategies[i].Id);
                CheckTower(Descendants<Control>(tile).Single(c => c.Name == "Mark"), master);
                if (badgeCount != 16 || i >= 2) continue;
                var tip = Assert.IsType<ToolTip>(tile.ToolTip);
                tip.PlacementTarget = tile;
                tip.IsOpen = true;
                try
                {
                    Pump(tip);
                    WaitFor(() => tip.HasAnimatedProperties && tip.Opacity >= 0.999);
                    Assert.Equal([strategies[i].Name, strategies[i].Description, master ? masterHint : normalHint],
                        Descendants<TextBlock>(tip).Select(t => t.Text));
                    SaveOptional(Render(tip, panel.Background), Path.Combine(folder, $"tip-{theme}-{i}.png"));
                }
                finally { tip.IsOpen = false; }
            }
        }
        void CheckRankingBadges()
        {
            var badges = Descendants<Control>(view.Strategies).Where(b => b.Name == "StrategyBadge" && b.IsVisible).ToArray();
            Assert.Equal(Math.Min(badgeCount, 2), badges.Length);
            Assert.Equal(badgeCount is 1 or 16 ? 1 : 0, badges.Count(b => Equals(b.ToolTip, masterHint)));
            foreach (var badge in badges)
            {
                var row = (DockPanel)badge.Parent;
                CheckTower(badge, career.IsMaster("core") && Descendants<TextBlock>(row).Any(t => t.Text == "众志合一"));
                AssertWithin(view.Strategies, badge);
            }
        }
        CheckRankingBadges();
        view.StrategyOrder.SelectedIndex = 1;
        Pump(panel);
        CheckRankingBadges();
        view.StrategyOrder.SelectedIndex = 0;
        Pump(panel);
        Assert.Equal(98, view.ActivityGrid.Children.Count);
        Assert.Equal(14, view.ActivityGrid.Columns);
        Assert.Contains(view.ActivityGrid.Children.OfType<Border>(), cell => cell.ToolTip is string text
            && text.Contains("通关") && text.Contains("最高叠层 35"));
        AssertWithin(root, view.ReportButton);
        AssertWithin(root, view.ActivityCard);
        var size = root.RenderSize;
        var full = new Size(size.Width, size.Height + view.SeasonScroll.ScrollableHeight);
        root.Measure(full);
        root.Arrange(new Rect(full));
        SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"sidebar-{theme}.png"));
        root.Measure(size);
        root.Arrange(new Rect(size));
        if (badgeCount == 16)
        {
            var expanded = wall.ActualHeight;
            Click(button);
            Pump(panel);
            Assert.Equal("展开 ▾", button.Content);
            Assert.Equal(collapsedHeight, wall.ActualHeight);
            CheckBadgeRows(8, 1);
            panel.Width = 334;
            Pump(panel);
            CheckBadgeRows(7, 1);
            panel.Width = 376;
            Pump(panel);
            CheckBadgeRows(8, 1);
            Click(button);
            Pump(panel);
            Assert.Equal("收起 ▴", button.Content);
            Assert.Equal(expanded, wall.ActualHeight);
            CheckBadgeRows(16, 2);
        }
        var check = panel.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Assert.Single(panel.OwnedWindows.OfType<SklandReportWindow>());
            try
            {
                Assert.Equal("测试博士 · 规程·序列I · 本地归档 126 局", dialog.Subtitle.Text);
                Assert.Equal("测试博士", dialog.DoctorName.Text);
                Assert.Same(view.DoctorAvatar.Source, dialog.DoctorAvatar.Source);
                Assert.Equal(4, dialog.Metrics.Columns);
                Assert.Equal(badgeCount != 0, dialog.MasterBadge.IsVisible);
                Assert.Equal(badgeCount switch { 0 => "", 1 or 16 => "镀层标识", _ => "策略标识" }, dialog.StrategyBadgeText.Text);
                if (badgeCount > 0)
                {
                    CheckTower(dialog.ReportTower, career.IsMaster("core"));
                    Assert.Equal(career.IsMaster("core"), dialog.MasterBadge.Background is LinearGradientBrush);
                    AssertWithin(dialog.Playstyle, dialog.MasterBadge);
                }
                Assert.Equal("众志合一", dialog.StrategyName.Text);
                Assert.Equal("莱塔尼亚", dialog.BondName.Text);
                Assert.Equal(5, dialog.TopOperators.Items.Count);
                Assert.Equal(8, dialog.MatchSquad.Items.Count);
                Assert.Equal("三连次数 9", dialog.MatchSync.Text);
                Assert.Equal("规程等级 15", dialog.MatchDifficulty.Text);
                Assert.Equal(["假想敌：铳", "假想敌：胄"], dialog.MatchBosses.Items.Cast<ReportBoss>().Select(b => b.Name));
                CheckBossMarkers(dialog.MatchBosses, (false, true), (true, true));
                var eliteFrames = Descendants<Border>(dialog.MatchSquad).Where(b => b.Name == "Elite" && b.IsVisible).ToArray();
                Assert.Equal(4, eliteFrames.Length);
                Assert.All(eliteFrames, CheckEliteFrame);
                Assert.DoesNotContain(Descendants<TextBlock>(dialog.MatchSquad), t => t.Text is "精" or "★");
                Assert.All(Descendants<Avatar>(dialog.ReportBody), icon => Assert.Equal(new CornerRadius(0), icon.CornerRadius));
                Assert.Equal(112, dialog.ActivityGrid.Children.Count);
                Assert.Equal(12, dialog.NormalTitles.Items.Count);
                Assert.Equal(6, dialog.SpecialTitles.Items.Count);
                var labels = Descendants<TextBlock>(dialog.Radar).ToArray();
                Assert.Equal(6, labels.Count(t => t.FontSize == 17 && t.FontWeight == FontWeights.ExtraBold));
                Assert.Equal(6, labels.Count(t => t.FontSize == 13 && t.FontWeight == FontWeights.Bold));
                foreach (var label in labels) AssertWithin(dialog.Radar, label);
                var content = (FrameworkElement)dialog.Content;
                var scroll = dialog.ReportScroll;
                var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
                Assert.Equal(SizeToContent.Manual, dialog.SizeToContent);
                Assert.Equal(ResizeMode.CanResize, dialog.ResizeMode);
                Assert.Equal(680, dialog.MinWidth);
                Assert.Equal(460, dialog.MinHeight);
                Assert.Equal(new Thickness(5), System.Windows.Shell.WindowChrome.GetWindowChrome(dialog).ResizeBorderThickness);
                var handle = new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
                var windowRect = Core.Interop.User32.ReadWindowRect(handle);
                var work = Core.Interop.User32.GetMonitorGeometry(windowRect.Left + windowRect.Width / 2,
                    windowRect.Top + windowRect.Height / 2).WorkArea;
                var dpi = Core.Interop.User32.GetWindowDpiScale(handle);
                Assert.Equal(work.Width / dpi, dialog.MaxWidth, 1);
                Assert.Equal(work.Height / dpi, dialog.MaxHeight, 1);
                var initial = Math.Clamp(work.Height / dpi * 0.88, 460, 760);
                Assert.InRange(Math.Abs(dialog.ActualHeight - initial), 0, 1);
                Rect Bounds(FrameworkElement element) =>
                    element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
                void CheckViewport()
                {
                    Assert.True(scroll.ScrollableHeight > 0);
                    Assert.True(bar.IsVisible);
                    Assert.Equal(Bounds(dialog.ReportTitleBar).Bottom, Bounds(bar).Top, 1);
                    Assert.Equal(Bounds(dialog.ReportFooter).Top, Bounds(bar).Bottom, 1);
                    Assert.Equal(content.ActualHeight - 1, Bounds(dialog.ReportFooter).Bottom, 1);
                    var actions = Descendants<Button>(dialog.ReportFooter).ToArray();
                    Assert.Equal(2, actions.Length);
                    foreach (var button in actions)
                    {
                        AssertWithin(content, button);
                        Assert.True(Bounds(dialog.ReportFooter).Contains(Bounds(button)));
                    }
                }
                CheckViewport();
                SaveOptional(Render(content, dialog.Background), Path.Combine(folder, $"report-{theme}.png"));
                var initialViewport = scroll.ViewportHeight;
                dialog.DoctorName.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                    { RoutedEvent = Mouse.MouseWheelEvent });
                Pump(dialog);
                Assert.True(scroll.VerticalOffset > 0);
                dialog.ReportBody.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120)
                    { RoutedEvent = Mouse.MouseWheelEvent });
                Pump(dialog);
                Assert.Equal(0, scroll.VerticalOffset);
                var rendering = dialog.ReportBody.ReadLocalValue(TextOptions.TextRenderingModeProperty);
                var formatting = dialog.ReportBody.ReadLocalValue(TextOptions.TextFormattingModeProperty);
                var image = dialog.RenderShareImage();
                string Layout() => $"ReportBody.ActualWidth={dialog.ReportBody.ActualWidth}, " +
                    $"ReportBody.ActualHeight={dialog.ReportBody.ActualHeight}, dialog.ActualHeight={dialog.ActualHeight}";
                var initialLayout = Layout();
                Assert.Equal(rendering, dialog.ReportBody.ReadLocalValue(TextOptions.TextRenderingModeProperty));
                Assert.Equal(formatting, dialog.ReportBody.ReadLocalValue(TextOptions.TextFormattingModeProperty));
                Assert.True(image.PixelWidth >= dialog.ReportBody.ActualWidth * 2);
                Assert.Equal(1440, image.PixelWidth);
                Assert.True(image.PixelHeight >= dialog.ReportBody.ActualHeight * 2);
                var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
                image.CopyPixels(pixels, image.PixelWidth * 4, 0);
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] != 255) Assert.Fail($"Transparent pixel at {i / 4 % image.PixelWidth}, {i / 4 / image.PixelWidth}");
                var background = ((SolidColorBrush)dialog.FindResource("PanelBackgroundBrush")).Color;
                Assert.Equal(background, Color.FromArgb(pixels[3], pixels[2], pixels[1], pixels[0]));
                using var stream = new MemoryStream();
                SklandReportWindow.WritePng(image, stream);
                Assert.True(stream.Length > 10000);
                stream.Position = 0;
                var png = BitmapFrame.Create(stream);
                Assert.Equal(image.PixelHeight, png.PixelHeight);
                Assert.Equal(image.PixelWidth, png.PixelWidth);
                Assert.Equal(192, png.DpiX, 1);
                if (badgeCount > 0)
                {
                    var origin = dialog.ReportTower.TranslatePoint(default, dialog.ReportBody);
                    origin.X += (image.Width - dialog.ReportBody.ActualWidth) / 2;
                    var tower = new CroppedBitmap(png, new Int32Rect((int)(origin.X * 2), (int)(origin.Y * 2), 30, 30));
                    var colors = new byte[30 * 30 * 4];
                    new FormatConvertedBitmap(tower, PixelFormats.Bgra32, null, 0).CopyPixels(colors, 120, 0);
                    var samples = Enumerable.Range(0, 900).Select(i => Color.FromRgb(colors[4 * i + 2], colors[4 * i + 1], colors[4 * i]));
                    if (career.IsMaster("core"))
                    {
                        Assert.Contains(samples, c => c.R < 150 && c.G > 190 && c.B > 160);
                        Assert.Contains(samples, c => c.R == 255 && c.G == 255 && c.B == 255);
                    }
                    else Assert.Contains(samples, c => c.R > 190 && c.G > 90 && c.B < 40);
                }
                SaveOptional(image, Path.Combine(folder, $"share-{theme}.png"));
                if (badgeCount == 16)
                {
                    foreach (var palette in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus })
                    {
                        ThemeManager.Apply(palette, night);
                        Pump(dialog);
                        Assert.All(eliteFrames, CheckEliteFrame);
                        CheckBossMarkers(dialog.MatchBosses, (false, true), (true, true));
                        SaveOptional(dialog.RenderShareImage(), Path.Combine(folder, $"share-{theme}-{palette}.png"));
                    }
                    ThemeManager.Apply(GameShopTheme.Closure, night);
                    Pump(dialog);
                }
                dialog.Height = dialog.MinHeight;
                Pump(dialog);
                CheckViewport();
                Assert.InRange(Math.Abs(dialog.ActualHeight - dialog.MinHeight), 0, 1);
                if (initial > dialog.MinHeight + 1) Assert.True(scroll.ViewportHeight < initialViewport);
                void CheckExport()
                {
                    var offset = scroll.VerticalOffset;
                    using var after = new MemoryStream();
                    SklandReportWindow.WritePng(dialog.RenderShareImage(), after);
                    Assert.Equal(offset, scroll.VerticalOffset);
                    after.Position = 0;
                    var current = BitmapFrame.Create(after);
                    // DirectWrite can slightly vary a few antialiased glyph edges between renders.
                    AssertImagesEquivalent(png, current, maxDiffPixels: 64, maxRgbDiff: 16,
                        label: $"skland-report-{theme}",
                        context: $"Export at offset {offset}. Before: {initialLayout}. After: {Layout()}.",
                        hitTest: (x, y) => DescribeExportHit(current, dialog.ReportBody, x, y));
                }
                scroll.ScrollToVerticalOffset(100.375);
                Pump(dialog);
                Assert.InRange(scroll.VerticalOffset, 1, scroll.ScrollableHeight - 1);
                CheckExport();
                dialog.ReportScroll.ScrollToBottom();
                Pump(dialog);
                Assert.True(dialog.ReportScroll.VerticalOffset > 0);
                Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset, 1);
                Assert.Equal(dialog.ReportBody.Padding.Bottom, Bounds(dialog.ReportFooter).Top - Bounds(dialog.ActivityCard).Bottom, 1);
                SaveOptional(Render(content, dialog.Background), Path.Combine(folder, $"report-bottom-{theme}.png"));
                var subtitle = dialog.Subtitle.Text;
                dialog.Subtitle.Text = "UID 987654321";
                Pump(dialog);
                Assert.DoesNotContain(Descendants<TextBlock>(dialog.ReportBody), t => t.Text.Contains("987654321"));
                CheckExport();
                dialog.Subtitle.Text = subtitle;
                dialog.Height = initial;
                dialog.Width = dialog.MinWidth;
                scroll.ScrollToTop();
                Pump(dialog);
                CheckViewport();
                Assert.InRange(Math.Abs(scroll.ViewportHeight - initialViewport), 0, 1);
                AssertWithin(content, dialog.Radar);
                SaveOptional(Render(content, dialog.Background), Path.Combine(folder, $"report-narrow-{theme}.png"));
                Assert.Equal(1, Grid.GetRow(dialog.TitleColumn));
                Assert.Equal(2, Grid.GetRow(dialog.Playstyle.Children[2]));
                Assert.True(dialog.TitleColumn.TranslatePoint(default, dialog.RadarCard).Y >= dialog.RadarCard.ActualHeight);
                if (badgeCount == 1)
                {
                    ThemeManager.Apply(GameShopTheme.Ursus, !night);
                    Pump(dialog);
                    var palette = night ? "Day" : "Night";
                    Assert.Same(dialog.Resources[palette + "Banner"], dialog.Banner.Background);
                    Assert.Same(dialog.Resources[palette + "MasterBadge"], dialog.MasterBadge.Background);
                    Assert.Same(dialog.FindResource("MasterBadgeTextBrush"), dialog.StrategyBadgeText.Foreground);
                    SaveOptional(Render(content, dialog.Background), Path.Combine(folder, $"report-switched-{theme}.png"));
                    var switched = dialog.RenderShareImage();
                    Assert.True(switched.IsFrozen);
                    Assert.Equal(rendering, dialog.ReportBody.ReadLocalValue(TextOptions.TextRenderingModeProperty));
                    Assert.Equal(formatting, dialog.ReportBody.ReadLocalValue(TextOptions.TextFormattingModeProperty));
                    SaveOptional(switched, Path.Combine(folder, $"export-switched-{theme}.png"));
                    ThemeManager.Apply(GameShopTheme.Closure, night);
                    dialog.Width = 720;
                    Pump(dialog);
                    Assert.Same(dialog.Resources[night ? "NightBanner" : "DayBanner"], dialog.Banner.Background);
                    Assert.Same(dialog.Resources[night ? "NightMasterBadge" : "DayMasterBadge"], dialog.MasterBadge.Background);
                    if (dialog.ReportBody.ActualWidth >= 680)
                    {
                        Assert.Equal(0, Grid.GetRow(dialog.TitleColumn));
                        Assert.Equal(2, Grid.GetColumn(dialog.Playstyle.Children[2]));
                        Assert.Equal(1, Grid.GetColumnSpan(dialog.RadarCard));
                    }
                }
            }
            finally { dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Click(night ? view.ActivityReportButton : view.ReportButton);
        check.Task.GetAwaiter().GetResult();
        view.SeasonFilter.SelectedValue = previous.ActivityId;
        Pump(panel);
        Assert.True(view.CareerPanel.IsVisible);
        Assert.Equal(Visibility.Collapsed, view.CareerBadgePanel.Visibility);
        Assert.Empty(view.CareerBadges.Items);
        Assert.DoesNotContain(Descendants<Control>(view.Strategies), b => b.Name == "StrategyBadge" && b.IsVisible);
        if (badgeCount == 16)
        {
            view.SeasonFilter.SelectedValue = season;
            Pump(panel);
            Assert.Equal("展开 ▾", button.Content);
            CheckBadgeRows(8, 1);
        }
    }, $"Skland-report-{night}-{badgeCount}");

    private static string DescribeExportHit(BitmapSource image, Border body, int x, int y)
    {
        // Map the pixel center back through the 2x export and its horizontal centering.
        var point = new Point((x + 0.5) / 2 - (image.Width - body.ActualWidth) / 2, (y + 0.5) / 2);
        var control = Hit(point);
        // Antialiased edges can color pixels whose centers fall just outside the visual.
        var neighbors = new[] { new Vector(0, 0.5), new Vector(0.5, 0), new Vector(0, -0.5), new Vector(-0.5, 0) }
            .Select(delta => Hit(point + delta)).Where(name => name != control).Distinct().ToArray();
        return neighbors.Length == 0 ? control : $"{control}, adjacent={string.Join(", ", neighbors)}";

        string Hit(Point point)
        {
            var hit = VisualTreeHelper.HitTest(body, point)?.VisualHit;
            var path = new List<string>();
            for (var node = hit; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is not FrameworkElement element) continue;
                path.Add($"{element.GetType().Name}({(element.Name.Length == 0 ? "unnamed" : element.Name)})");
                if (element.Name.Length > 0) break;
            }
            return path.Count == 0 ? "outside ReportBody" : string.Join(" in ", path);
        }
    }

    [Trait("Layer", "ThemeMatrix")]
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
            var image = Render(root, panel.Background, useLayoutBounds: true);
            SaveOptional(image, Path.Combine(folder.FullName, $"{theme}-{night}-{page}.png"));
            return image;
        }

        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity >= 0.999);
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
        SaveOptional(Render(root, panel.Background), Path.Combine(folder.FullName, $"{theme}-{night}-overview.png"));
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
        Assert.Equal(new Size(24, 24), strategy.RenderSize);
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
        Assert.Equal(center + AvatarSizes.Md / 2 + 7, Left(pick), 0.1);
        Assert.Contains(Descendants<TextBlock>(view.Operators), t => t.Text == "12 场");
        Assert.Contains(Descendants<TextBlock>(view.Bonds), t => t.Text == "最高 999");
        foreach (var (section, name) in new[] { (view.Strategies, "幻画为真"), (view.Bonds, "乌萨斯"), (view.Operators, "角峰") })
        {
            var label = Descendants<TextBlock>(section).Single(t => t.IsVisible && t.Text == name);
            Assert.Equal(center + AvatarSizes.Md / 2 + 7, label.TranslatePoint(new Point(), root).X, 0.1);
        }
        Assert.All(faces, face =>
        {
            Assert.NotNull(face.Source);
            Assert.Equal(30, face.ActualWidth, 0.1);
            Assert.Equal(30, face.ActualHeight, 0.1);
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
        CheckCompactFrames(slots);
        AvatarStripAssertions.Check(slots, 8);
        foreach (var (width, columns) in new[] { (280, 6), (310, 7) })
        {
            panel.Width = width;
            Capture($"records-{width}");
            Assert.Equal(width, root.ActualWidth, 1);
            AvatarStripAssertions.Check(slots, columns);
            AssertWithin(root, match);
        }
        panel.Width = 376;
        Pump(panel);
        Assert.All(slots, slot => Assert.Equal(new CornerRadius(0), slot.CornerRadius));
        CheckCompactFrames(slots);
        Assert.Contains(Descendants<CovenantIcon>(match), icon => icon.Covenant == "乌萨斯");
        Click(Descendants<Button>(match).Single(b => Equals(b.Content, "☆")));
        Pump(panel);
        match = MatchCards(view).First();
        Assert.Contains(Descendants<Button>(match), b => Equals(b.Content, "★"));
        Click(match);
        var details = Capture("details");
        var badges = Descendants<Border>(view.DetailsCard).Where(b => b.Name == "Tier" && b.IsVisible).ToArray();
        var frames = Descendants<Border>(view.DetailsCard).Where(b => b.Name == "Slot" || view.EquipmentIcons.IsAncestorOf(b) && b.Width == AvatarSizes.Lg).ToArray();
        Assert.Contains(frames, b => b.Name == "Slot");
        Assert.Contains(frames, b => view.EquipmentIcons.IsAncestorOf(b) && b.RenderSize == new Size(34, 34));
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
    public Task FavoriteUnionIncludesOfficialAndLocalStarsRemainIndependent() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var row = fixture.Cache.Read("fixture").First();
        fixture.Cache.MergeAndSave("fixture", [row with { Id = "local", IsFavorite = true },
            row with { Id = "official", IsOfficialFavorite = true },
            row with { Id = "both", IsOfficialFavorite = true, IsFavorite = true }]);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        Assert.Equal(["全部结果", "模拟完成", "模拟中断", "已收藏", "官方收藏"],
            view.ResultFilter.Items.Cast<ComboBoxItem>().Select(i => i.Content.ToString()));
        view.ResultFilter.SelectedIndex = 3;
        Assert.Equal(3, view.Cards.Items.Count);
        view.ResultFilter.SelectedIndex = 4;
        Assert.Equal(2, view.Cards.Items.Count);
        Pump(fixture.Panel);
        Click(Descendants<Button>(view.Cards).Single(b => Equals(b.Content, "★")));
        Assert.Equal(2, view.Cards.Items.Count);
        var saved = fixture.Cache.Read("fixture").Single(r => r.Id == "both");
        Assert.False(saved.IsFavorite);
        Assert.True(saved.IsOfficialFavorite);
        view.ResultFilter.SelectedIndex = 3;
        Assert.Equal(3, view.Cards.Items.Count);
    }, nameof(FavoriteUnionIncludesOfficialAndLocalStarsRemainIndependent));

    [Theory]
    [InlineData(14, 0)]
    [InlineData(16, 1)]
    public Task ArchiveAgeControlsAutomaticOnly(int minutes, int expected) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask);
        fixture.Cache.MergeAndSave(fixture.Saved()!.ArchiveKey, [], new("博士", null, DateTimeOffset.Now.AddMinutes(-minutes)));
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.StartsWith("更新于 ", view.Updated.Text);
        fixture.Panel.MainTabs.SelectedItem = fixture.Panel.RunInfoTab;
        fixture.OpenHistory();
        Assert.Equal(expected, fixture.HistoryRequests);
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Equal(expected + 1, fixture.HistoryRequests);
    }, $"ArchiveAge-{minutes}");

    [Fact]
    public Task AutoSyncRefreshesOpenDetailsWhenUpdatedMatchLeavesFilter() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var cached = fixture.Cache.Read("fixture").Single(r => r.Id == "solo");
        fixture.Cache.MergeAndSave("fixture", [cached with { Id = "synced", Success = false, Kills = 1 }]);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = fixture.SetDirect(pending.Task);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        WaitFor(() => !view.AccountAction.IsEnabled);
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
        pending.SetResult();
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DirectCareerAndLoginRenderInClosure(bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture(includeCustom: true);
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var old = fixture.Cache.Read("fixture").First();
        fixture.Cache.MergeAndSave("fixture", [old with
        {
            Operators = [new("char_1044_hsgma2", true, "", ""), new("char_1050_chen3", false, "", "")],
            Bosses = [new("boss_7", false, true)], TrophyBefore = 30, TrophyAfter = 30
        }]);
        var panel = fixture.Panel;
        panel.Width = 376;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        var view = panel.HistoryView;
        var folder = Path.Combine(TestOutput.Directory, "direct-skland");
        using var http = fixture.SetDirect(Task.CompletedTask);
        fixture.OpenHistory();
        WaitFor(() => view.AccountAction.IsEnabled && view.Status.Text.Contains("同步完成"));
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity >= 0.999);
        view.SectionTabs.SelectedIndex = 0;
        Pump(panel);
        var root = (FrameworkElement)panel.Content;
        Assert.True(view.CareerPanel.IsVisible);
        Assert.Equal("奖杯 350", view.CareerTrophy.Text);
        Assert.Equal("15", view.CareerSingleWins.Text);
        Assert.Equal("8", view.CareerMultiWins.Text);
        Assert.Equal("7", view.CareerTitles.Text);
        Assert.Equal(75, view.MedalProgress.Value);
        Assert.Equal(40, view.BpProgress.Value);
        Assert.Equal(2, view.SeasonFilter.Items.Count);
        Assert.Equal("序列 I", view.CareerSeason.Text);
        Assert.False(view.SeasonFilter.IsVisible);
        AssertWithin(root, view.RoleAction);
        SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"career-flat-{night}.png"));
        view.SectionTabs.SelectedIndex = 1;
        Pump(panel);
        var match = MatchCards(view).First();
        var difficulty = Descendants<TextBlock>(match).Single(label => label.Text == "规程等级 12");
        var trophy = Descendants<Border>(match).Single(b => b.Name == "Trophy");
        var version = Descendants<TextBlock>(match).Single(t => t.Name == "MatchVersion");
        Assert.True(trophy.IsVisible);
        Assert.Same(difficulty.Parent, trophy.Parent);
        Assert.Equal(1, Grid.GetColumn((UIElement)trophy.Parent));
        Assert.Equal(2, Grid.GetColumn(version));
        Assert.InRange(trophy.TranslatePoint(new(), difficulty).X - difficulty.ActualWidth, 4, 6);
        Assert.True(version.TranslatePoint(new(), trophy).X > trophy.ActualWidth);
        Assert.Same(view.FindResource("EliteTintBrush"), trophy.Background);
        Assert.Equal("奖杯 +12", Assert.IsType<TextBlock>(trophy.Child).Text);
        CheckBossMarkers(match, (true, true));
        var extras = Descendants<StackPanel>(match).Single(s => s.Name == "MatchExtras");
        Assert.True(extras.IsVisible);
        var labels = Descendants<TextBlock>(extras).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
        Assert.Contains("单局称号：一往无前", labels);
        Assert.Contains("奖杯变动：30 → 42 (+12)", labels);
        Assert.Contains("隐秘 Boss：“萨米的意志”（已击杀）", labels);
        Assert.Contains("森空岛官方收藏", labels);
        AssertIcon(match, "icons/operators/斩业星熊.png");
        AssertIcon(match, "icons/operators/赤刃明霄陈.png");
        Assert.Contains(Descendants<TextBlock>(match), label => label.IsVisible && label.Text == "岛★");
        var previous = MatchCards(view).Skip(1).First();
        AssertIcon(previous, "icons/operators/斩业星熊.png");
        AssertIcon(previous, "icons/operators/赤刃明霄陈.png");
        var previousExtras = Descendants<StackPanel>(previous).Single(s => s.Name == "MatchExtras");
        Assert.Equal("隐秘 Boss：“萨米的意志”（未击杀）", Assert.Single(Descendants<TextBlock>(previousExtras), t => t.IsVisible).Text);
        CheckBossMarkers(previous, (true, false));
        SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"records-{night}.png"));
        Click(match);
        Pump(panel);
        Assert.Equal(["奖杯 30 → 42 (+12)", "单局称号：一往无前", "森空岛已收藏", "三连次数 3"],
            Descendants<TextBlock>(view.OfficialDetails).Where(t => t.IsVisible).Select(t => t.Text));
        Assert.DoesNotContain(Descendants<TextBlock>(view.DetailsCard),
            t => t.Text.Contains("场景") || t.Text.Contains("队伍完成") || t.Text.Contains("协作通关"));
        AssertIcon(view.DetailsCard, "icons/operators/斩业星熊.png");
        AssertIcon(view.DetailsCard, "icons/operators/赤刃明霄陈.png");
        SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"details-{night}.png"));
        Click(view.BackButton);
        var login = new SklandDirectLoginWindow(panel.SklandAccount.Client, null)
            { Opacity = 0, ShowActivated = false, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual };
        login.Show();
        WaitFor(() => login.Qr.Source != null);
        Pump(login);
        var content = (FrameworkElement)login.Content;
        AssertWithin(content, login.Qr);
        SaveOptional(Render(content, login.Background), Path.Combine(folder, $"scan-{night}.png"));
        Assert.Equal(SizeToContent.Manual, login.SizeToContent);
        Assert.Equal(ResizeMode.CanResize, login.ResizeMode);
        login.Height = 400;
        login.Width = 400;
        login.Hint.Text = string.Concat(Enumerable.Repeat("获取角色失败，请检查网络后重新尝试。", 30));
        Pump(login);
        Assert.Equal(new Size(225, 225), login.Qr.RenderSize);
        Assert.True(login.BodyScroll.ScrollableHeight > 0);
        void CheckVisible(FrameworkElement viewport, FrameworkElement control)
        {
            AssertWithin(viewport, control);
            var bounds = control.TransformToAncestor(viewport).TransformBounds(new Rect(control.RenderSize));
            Assert.InRange(bounds.Top, -0.5, viewport.ActualHeight);
            Assert.InRange(bounds.Bottom, 0, viewport.ActualHeight + 0.5);
        }
        CheckVisible(login.BodyScroll, login.Qr);
        // An existing account also keeps the logout action visible during a retry.
        login.Actions.Visibility = Visibility.Visible;
        login.Height = login.MinHeight;
        login.Qr.BringIntoView();
        Pump(login);
        CheckVisible(login.BodyScroll, login.Qr);
        CheckVisible(content, login.Logout);
        SaveOptional(Render(content, login.Background), Path.Combine(folder, $"scan-short-{night}.png"));
        var refresh = Descendants<Button>(login).Single(b => Equals(b.Content, "刷新二维码"));
        refresh.BringIntoView();
        Pump(login);
        CheckVisible(login.BodyScroll, refresh);
        SaveOptional(Render(content, login.Background), Path.Combine(folder, $"scan-error-{night}.png"));
        login.BodyScroll.ScrollToBottom();
        Pump(login);
        Assert.InRange(login.Hint.TranslatePoint(new Point(0, login.Hint.ActualHeight), login.BodyScroll).Y,
            1, login.BodyScroll.ActualHeight);
        CheckVisible(content, login.Logout);
        SaveOptional(Render(content, login.Background), Path.Combine(folder, $"scan-error-bottom-{night}.png"));
        login.BodyScroll.ScrollToTop();
        login.Methods.SelectedIndex = 1;
        Pump(login);
        Assert.Null(login.Qr.Source);
        SaveOptional(Render(content, login.Background), Path.Combine(folder, $"paste-{night}.png"));
        login.Input.Password = "fixture";
        Click(Descendants<Button>(login).Single(b => Equals(b.Content, "读取绑定角色")));
        WaitFor(() => login.Finish.IsEnabled);
        Pump(login);
        Assert.Single(login.Roles.Items);
        CheckVisible(content, login.Finish);
        CheckVisible(content, login.Logout);
        Assert.True(login.BodyScroll.TranslatePoint(new Point(0, login.BodyScroll.ActualHeight), login.Actions).Y <= 0);
        SaveOptional(Render(content, login.Background), Path.Combine(folder, $"roles-{night}.png"));
        login.Close();
        fixture.MalformedHistory = true;
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("已保留本地战绩", view.Status.Text);
        Assert.Equal(4, view.Cards.Items.Count);
    }, $"direct-career-{night}");

    [Theory]
    [InlineData("SINGLE", 107, 1, false)]
    [InlineData("MULTI", 106, 1, true)]
    [InlineData("MULTI", 107, 0, false)]
    public Task MatchExtrasOmitUnchangedTrophiesAndRawMetadata(string mode, int after, int team, bool cooperative) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var row = fixture.Cache.Read("fixture").First() with
        {
            ModeType = mode, TrophyBefore = 107, TrophyAfter = after, TeamComplete = team, SyncCnt = 0, SceneId = "j334idkk3fbkbg"
        };
        fixture.Cache.MergeAndSave("fixture", [row]);
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        var match = MatchCards(view).First();
        Assert.Equal(Visibility.Collapsed, Descendants<Border>(match).Single(b => b.Name == "Trophy").Visibility);
        Assert.Equal(Visibility.Collapsed, Descendants<StackPanel>(match).Single(s => s.Name == "MatchExtras").Visibility);
        Click(match);
        Pump(view.DetailsCard);
        Assert.DoesNotContain(Descendants<TextBlock>(view.DetailsCard), t => t.Text.Contains(row.SceneId)
            || t.Text.Contains("场景") || t.Text.Contains("队伍完成") || t.Text.Contains("奖杯") || t.Text.Contains("三连次数"));
        var badges = view.OfficialDetails.Children.OfType<Border>().Where(b => b.IsVisible);
        if (cooperative) Assert.Equal("协作通关", Assert.IsType<TextBlock>(Assert.Single(badges).Child).Text);
        else Assert.Empty(badges);
    }, $"match-extras-{mode}-{after}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OfficialCareerUsesFourMetricsAndTwoProgressCards(bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture(nestedResources: true);
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var panel = fixture.Panel;
        panel.Width = 376;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        var view = panel.HistoryView;
        var folder = Path.Combine(TestOutput.Directory, "direct-skland");
        using var http = fixture.SetDirect(Task.CompletedTask);
        fixture.OpenHistory();
        WaitFor(() => view.AccountAction.IsEnabled && view.SyncBadge.Visibility == Visibility.Visible);
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity >= 0.999);
        view.SectionTabs.SelectedIndex = 0;
        Pump(panel);
        var root = (FrameworkElement)panel.Content;
        void Capture(string page)
        {
            Pump(panel);
            SaveOptional(Render(root, panel.Background), Path.Combine(folder, $"{page}-{night}.png"));
        }
        Capture("career");
        Assert.Equal("已同步 · 读取 100 局", view.SyncNotice.Text);
        Assert.Equal("Lv.120 · 官服", view.CareerProfile.Text);
        Assert.Equal("奖杯 107", view.CareerTrophy.Text);
        Assert.Equal(4, view.CareerMetrics.Columns);
        Assert.Equal(4, view.CareerMetrics.Children.Count);
        Assert.Equal(["42", "19", "64", "12"], new[] { view.CareerSingleWins.Text, view.CareerMultiWins.Text,
            view.CareerLikes.Text, view.CareerTitles.Text });
        Assert.Equal(["高难 18", "高难 9", "Lv.120", "特殊 3"], new[] { view.CareerSingleHard.Text,
            view.CareerMultiHard.Text, view.CareerLevel.Text, view.CareerSpecial.Text });
        Assert.Equal(2, view.CareerProgressRow.Columns);
        Assert.Equal(2, view.CareerProgressRow.Children.Count);
        Assert.Equal("4 / 10", view.MedalText.Text);
        Assert.Equal(40, view.MedalProgress.Value);
        Assert.Equal("7890 / 6000", view.BpText.Text);
        Assert.Equal(100, view.BpProgress.Value);
        Assert.Equal("100%", view.BpProgress.ToolTip);
        Assert.Equal(4, view.BpProgress.ActualHeight);
        Assert.Equal(4, view.MedalProgress.ActualHeight);
        foreach (var element in new[] { view.CareerMetrics, view.CareerProgressRow })
        foreach (Border cell in element.Children)
        {
            Assert.Equal(new CornerRadius(6), cell.CornerRadius);
            AssertWithin(root, cell);
            foreach (var label in Descendants<TextBlock>(cell))
            {
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(label.DesiredSize.Width <= cell.ActualWidth - cell.Padding.Left - cell.Padding.Right + 1, label.Text);
            }
        }
        view.Operators.BringIntoView();
        Capture("rankings");
        foreach (var name in new[] { "薇薇安娜", "艾雅法拉" })
            Assert.Contains(Descendants<TextBlock>(view.Operators), text => text.Text == name);
        foreach (var name in new[] { "协防干员", "精准", "突袭", "迅捷" })
        {
            var icon = Assert.Single(Descendants<CovenantIcon>(view.Bonds), i => i.Covenant == name);
            Assert.Contains(Descendants<Border>(icon), b => b.OpacityMask is ImageBrush);
        }
        view.SectionTabs.SelectedIndex = 1;
        Capture("nested-records");
        Assert.Contains(Descendants<CovenantIcon>(MatchCards(view).First()), i => i.Covenant == "协防干员");
    }, $"official-career-{night}");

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
            WaitFor(() => ((FrameworkElement)panel.RunInfoTab.Content).Opacity >= 0.999);
            Pump(panel);
            Assert.True(panel.RunBanView.IsVisible);
            Assert.True(panel.EnemyView.IsVisible);
            SaveOptional(Render(root, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-current.png"));

            panel.MainTabs.SelectedItem = panel.HistoryTab;
            WaitFor(() => view.Cards.Items.Count == 12 && ((FrameworkElement)panel.HistoryTab.Content).Opacity >= 0.999);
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
            SaveOptional(seasonImage, Path.Combine(output, $"{theme}-{night}-{width}-season.png"));
            EnsureVisibleForContrast(view.Games, view.SeasonScroll);
            var totalsImage = Render(root, panel.Background);
            VerifyContrast(contrasts, $"{width}-season-total", totalsImage, view.Games, root, view.Games.Foreground, new Point(-1, 2));
            SaveOptional(totalsImage, Path.Combine(output, $"{theme}-{night}-{width}-totals.png"));
            Click(view.DistributionButton);
            Assert.Equal(9, view.Distribution.Items.Count);
            view.DistributionPanel.BringIntoView();
            Pump(panel);
            SaveOptional(Render(root, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-distribution.png"));
            Click(view.DistributionButton);
            Assert.Equal("绝境模拟 ▾", view.ChartFilter.Content);
            Assert.False(view.ResetChart.IsEnabled);
            view.ChartFilter.BringIntoView();
            Click(view.ChartFilter);
            Pump(panel);
            Assert.True(view.LayerPopup.IsOpen);
            SaveOptional(Render(view.LayerPanel, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-layer-filter.png"));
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
            SaveOptional(chartImage, Path.Combine(output, $"{theme}-{night}-{width}-chart.png"));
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
            SaveOptional(hoverImage, Path.Combine(output, $"{theme}-{night}-{width}-chart-hover.png"));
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
            CheckCompactFrames(Descendants<Border>(portraits).Where(border => border.Name == "Slot").ToArray());
            Assert.DoesNotContain(Descendants<TextBlock>(portraits), text => text.Text == "II" && text.IsVisible);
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
            SaveOptional(history, Path.Combine(output, $"{theme}-{night}-{width}-history.png"));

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
                CheckEliteFrame(slot);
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
            SaveOptional(Render(detail, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-collapsed.png"));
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
                EnsureVisibleForContrast(text, view.DetailsScroll);
                var detailImage = Render(detail, panel.Background);
                VerifyContrast(contrasts, $"{width}-detail-{text.Text}", detailImage, text, detail, text.Foreground, new Point(1, 1));
            }
            SaveOptional(Render(detail, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-details.png"));
            view.DetailsScroll.ClearValue(FrameworkElement.MaxHeightProperty);
            view.DetailsScroll.ScrollToBottom();
            Pump(detail);
            var footer = Descendants<Button>(detail).Where(b => b.Content is "导入到我的阵容" or "发布到森空岛" or "收藏").ToArray();
            Assert.Equal(3, footer.Length);
            Assert.All(footer, b => Assert.False(view.DetailsScroll.IsAncestorOf(b)));
            var scrolled = Render(detail, panel.Background);
            var covenant = Descendants<TextBlock>(detail).Single(text => text.Text == "乌萨斯");
            VerifyContrast(contrasts, $"{width}-covenant", scrolled, covenant, detail, covenant.Foreground, new Point(-1, 1));
            SaveOptional(scrolled, Path.Combine(output, $"{theme}-{night}-{width}-details-scrolled.png"));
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
            SaveOptional(Render(detail, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-squad.png"));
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
            SaveOptional(Render(root, panel.Background), Path.Combine(output, $"{theme}-{night}-{width}-scrollbar.png"));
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
            panel.MainTabs.SelectedItem = panel.RunInfoTab;
            Assert.False(view.DetailsCard.IsVisible);
            panel.MainTabs.SelectedItem = panel.HistoryTab;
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

    [Fact]
    public Task RejectedDirectSyncPreservesLocalHistory() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture { RejectDirect = true };
        using var direct = fixture.SetDirect(Task.CompletedTask);
        var archive = fixture.Saved()!.ArchiveKey;
        fixture.OpenHistory();
        var view = fixture.Panel.HistoryView;
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("已保留本地战绩", view.Status.Text);
        Assert.Equal(1, fixture.HistoryRequests);
        Assert.Equal(2, view.Cards.Items.Count);
        Assert.Equal(2, fixture.Cache.Read(archive).Length);
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("业务码 403", view.Status.Text);
        Assert.DoesNotContain("绑定", view.Status.Text);
        Assert.Equal(2, fixture.Cache.Read(archive).Length);
    }, nameof(RejectedDirectSyncPreservesLocalHistory));

    [Fact]
    public Task LoginSyncsOnceAndLogoutKeepsLocalArchive() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask, saved: false);
        fixture.OpenHistory();
        LoginAndSync(fixture);
        Assert.Equal("账号", fixture.Panel.SklandView.Account.Content);
        Assert.Contains("测试博士", fixture.Panel.SklandView.Account.ToolTip.ToString());
        Assert.Empty(fixture.Panel.SklandView.Cards.Items);
        var view = fixture.Panel.HistoryView;
        fixture.Panel.MainTabs.SelectedItem = fixture.Panel.RunInfoTab;
        fixture.OpenHistory();
        Assert.Equal(1, fixture.HistoryRequests);
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Equal(2, fixture.HistoryRequests);
        view.SectionTabs.SelectedIndex = 0;
        view.CareerSeason.SelectedItem = view.CareerSeason.Items.Cast<HistoryChoice>().Single(c => c.Id == "second");
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Equal("second", view.SeasonFilter.SelectedValue);
        Assert.Equal("second", fixture.Saved()?.ActivityId);
        Assert.Equal("0", view.Games.Text);
        view.CareerSeason.SelectedItem = view.CareerSeason.Items.Cast<HistoryChoice>().Single(c => c.Id == "act3autochess");
        WaitFor(() => view.AccountAction.IsEnabled);
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = fixture.Panel.OwnedWindows.OfType<SklandDirectLoginWindow>().Single();
            Click(dialog.Logout);
        }));
        Click(view.RoleAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Null(fixture.Saved());
        Assert.Equal("登录", fixture.Panel.SklandView.Account.Content);
        Assert.Contains("已退出", view.Status.Text);
        Assert.Contains(fixture.Cache.Read(null), row => row.Id == "synced");
    }, nameof(LoginSyncsOnceAndLogoutKeepsLocalArchive));

    private static void ScheduleLogin(SidebarFixture fixture)
    {
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = fixture.Panel.OwnedWindows.OfType<SklandDirectLoginWindow>().Single();
            dialog.Methods.SelectedIndex = 1;
            Pump(dialog);
            dialog.Input.Password = "fixture";
            Click(Descendants<Button>(dialog).Single(b => Equals(b.Content, "读取绑定角色")));
            WaitFor(() => dialog.Finish.IsEnabled);
            Click(dialog.Finish);
        }));
    }

    private static void LoginAndSync(SidebarFixture fixture)
    {
        var view = fixture.Panel.HistoryView;
        ScheduleLogin(fixture);
        Click(view.AccountAction);
        WaitFor(() => view.AccountAction.IsEnabled);
        Assert.Contains("同步完成", view.Status.Text);
        Assert.Equal(1, fixture.HistoryRequests);
        Assert.Contains(fixture.Cache.Read(null), row => row.Id == "synced");
        Assert.Equal("测试博士", fixture.Cache.Snapshot(null).Profile?.Nickname);
        Assert.StartsWith("更新于 ", view.Updated.Text);
    }

    [Fact]
    public Task ReenteringSelectedGuideTabLoadsOnlyAfterAccountChange() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask);
        var panel = fixture.Panel;
        var browse = panel.SklandView;
        var history = panel.HistoryView;
        panel.ShowLineupsSegment(false);
        panel.LineupsSegment.SelectedIndex = 2;
        WaitFor(() => browse.Cards.Items.Count == 2);
        Assert.Equal(1, fixture.GuideRequests);
        void ConfirmRole(Button button)
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = panel.OwnedWindows.OfType<SklandDirectLoginWindow>().Single();
                WaitFor(() => dialog.Finish.IsEnabled);
                Click(dialog.Finish);
            }));
            Click(button);
        }
        ConfirmRole(browse.Account);
        WaitFor(() => browse.Account.IsEnabled && browse.Cards.Items.Count == 2);
        Assert.Equal((2, 0), (fixture.GuideRequests, fixture.HistoryRequests));
        fixture.OpenHistory();
        WaitFor(() => history.AccountAction.IsEnabled);
        ConfirmRole(history.RoleAction);
        WaitFor(() => history.AccountAction.IsEnabled);
        Assert.Equal((2, 2), (fixture.GuideRequests, fixture.HistoryRequests));
        Assert.Empty(browse.Cards.Items);
        panel.MainTabs.SelectedItem = panel.LineupsTab;
        WaitFor(() => browse.Cards.Items.Count == 2);
        Assert.Equal((3, 2), (fixture.GuideRequests, fixture.HistoryRequests));
    }, nameof(ReenteringSelectedGuideTabLoadsOnlyAfterAccountChange));

    [Fact]
    public Task DuplicateGuideOperatorsAreBlockedBeforeLoginOrPost() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask, saved: false);
        var panel = fixture.Panel;
        var source = fixture.Cache.Read("fixture").Single(r => r.Id == "solo");
        fixture.Cache.MergeAndSave("fixture", [source with { Operators = [source.Operators[0], source.Operators[0] with { IsElite = false }] }]);
        fixture.OpenHistory();
        Click(CardAction(panel.HistoryView, "发布到森空岛"));
        Assert.Contains("「成型阵容」包含重复干员（角峰）", panel.ToastText.Text);
        Assert.Empty(panel.OwnedWindows.OfType<SklandDirectLoginWindow>());
        Assert.Empty(panel.OwnedWindows.OfType<SklandPublishWindow>());
        Assert.Equal(0, fixture.Submissions);
        Assert.False(Directory.Exists(Path.Combine(panel.SklandAccount.DataDirectory, "SklandSubmissions")));
    }, nameof(DuplicateGuideOperatorsAreBlockedBeforeLoginOrPost));

    [Theory]
    [InlineData("400")]
    [InlineData("422")]
    [InlineData("timeout")]
    [InlineData("network")]
    [InlineData("500")]
    [InlineData("replaced")]
    public Task GuideReceiptTracksOnlyUncertainSubmissions(string outcome) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask);
        var session = fixture.Panel.SklandAccount;
        Complete(session.LoadAsync());
        var lineup = new Lineup { Name = "阵容", Id = "test", Slots = [new() { OperatorName = "角峰" }] };
        string directory = Path.Combine(session.DataDirectory, "SklandSubmissions");
        const string submitted = """{"state":"submitted","guideId":"older"}""";
        fixture.OnSubmit = () =>
        {
            var path = Assert.Single(Directory.GetFiles(directory, "*.json"));
            Assert.Contains("pending", File.ReadAllText(path));
            if (outcome == "replaced") File.WriteAllText(path, submitted);
            return outcome switch
            {
                "timeout" => throw new TimeoutException(),
                "network" => throw new HttpRequestException(),
                "500" => new(HttpStatusCode.InternalServerError),
                "422" => new(HttpStatusCode.UnprocessableEntity),
                _ => new(HttpStatusCode.BadRequest)
            };
        };
        var preview = new SklandPublishWindow(lineup, [], session, fixture.Panel.LineupVm.Calculator)
            { Owner = fixture.Panel, Height = 600, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        preview.Show();
        WaitFor(() => preview.Submit.IsEnabled);
        preview.Original.IsChecked = true;
        Click(preview.Submit);
        WaitFor(() => preview.Status.Text.Contains("HTTP") || preview.Status.Text.Contains("待核对"));
        Assert.Equal(1, fixture.Submissions);
        if (outcome is "400" or "422" or "replaced")
        {
            Assert.DoesNotContain("待核对", preview.Status.Text);
            Assert.Contains(outcome == "422" ? "HTTP 422" : "HTTP 400", preview.Status.Text);
            if (outcome == "replaced") Assert.Equal(submitted, File.ReadAllText(Assert.Single(Directory.GetFiles(directory))));
            else Assert.Empty(Directory.GetFiles(directory));
        }
        else
        {
            Assert.Contains("待核对", preview.Status.Text);
            Assert.Contains("pending", File.ReadAllText(Assert.Single(Directory.GetFiles(directory))));
        }
        preview.Close();
    }, $"{nameof(GuideReceiptTracksOnlyUncertainSubmissions)}-{outcome}");

    [Fact]
    public Task SubmittedGuideReceiptPreventsDuplicatePost() => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask);
        var session = fixture.Panel.SklandAccount;
        Complete(session.LoadAsync());
        var lineup = new Lineup { Name = "阵容", Id = "test", Slots = [new() { OperatorName = "角峰" }] };
        SklandPublishWindow Open()
        {
            var preview = new SklandPublishWindow(lineup, [], session, fixture.Panel.LineupVm.Calculator)
                { Owner = fixture.Panel, Height = 600, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            preview.Show();
            Pump(preview);
            return preview;
        }
        var first = Open();
        Assert.Contains(Descendants<TextBlock>(first.StageList), text => text.Text == "达成盟约 · 乌萨斯");
        Assert.True(first.Submit.IsEnabled);
        first.Original.IsChecked = true;
        Click(first.Submit);
        Click(first.Submit);
        WaitFor(() => first.CopyGuide.IsVisible);
        Assert.Equal(1, fixture.Submissions);
        first.Close();
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(session.Current!.ArchiveKey + "/" + lineup.Id)));
        var receipt = Path.Combine(session.DataDirectory, "SklandSubmissions", key + ".json");
        Assert.Equal("new", JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(receipt)).GetProperty("guideId").GetString());
        var second = Open();
        WaitFor(() => second.CopyGuide.IsVisible);
        Assert.False(second.Submit.IsEnabled);
        Assert.Equal(1, fixture.Submissions);
        second.Close();
    }, nameof(SubmittedGuideReceiptPreventsDuplicatePost));

    [Fact]
    public Task PublishViaSharedLoginDoesNotSyncHistory() =>
        ui.RunAsync(VerifyPublishLogin, nameof(PublishViaSharedLoginDoesNotSyncHistory));

    internal static void VerifyPublishLogin()
    {
        using var fixture = new SidebarFixture();
        using var direct = fixture.SetDirect(Task.CompletedTask, saved: false);
        fixture.OpenHistory();
        var panel = fixture.Panel;
        Assert.Null(panel.SklandAccount.Current);
        var action = CardAction(panel.HistoryView, "发布到森空岛");
        ScheduleLogin(fixture);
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
            Click(action);
            WaitFor(() => title != null);
        }
        finally { timer.Stop(); }
        Assert.True(prepared);
        Assert.StartsWith("卫戍战绩", title);
        Assert.NotNull(panel.SklandAccount.Current);
        Assert.Equal("账号", panel.SklandView.Account.Content);
        WaitFor(() => Equals(panel.HistoryView.AccountAction.Content, "同步战绩") && panel.HistoryView.AccountAction.IsEnabled);
        Assert.Empty(panel.LineupVm.Lineups);
        Assert.Equal(0, fixture.HistoryRequests);
        Assert.Equal(0, fixture.Submissions);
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
                Assert.Equal(name, Assert.Single(Descendants<TextBlock>(tip), t => t.Name == "BossTitle").Text);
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
            SaveOptional(Render(tip, SystemColors.DesktopBrush), Path.Combine(output, $"{theme}-tip-{template}-{(root == firstCard ? "card" : "detail")}.png"));
            if (template == "HistoryOperatorDetails" && root == view.DetailsCard)
            {
                var card = Assert.Single(Descendants<OperatorDetailCard>(tip));
                card.ModuleText.Text = string.Concat(Enumerable.Repeat(card.ModuleText.Text, 25));
                Pump(tip);
                Assert.True(card.BodyScroll.ScrollableHeight > 0);
                SaveOptional(Render(tip, SystemColors.DesktopBrush), Path.Combine(output, $"{theme}-long-hover.png"));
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
        public string DirectoryPath => folder.FullName;
        public int HistoryRequests { get; private set; }
        public int Submissions { get; private set; }
        public Func<HttpResponseMessage>? OnSubmit { get; set; }
        public int GuideRequests { get; private set; }
        public bool RejectDirect { get; set; }
        public bool MalformedHistory { get; set; }

        private readonly bool nestedResources;

        public SidebarFixture(string soloDifficulty = "FUNNY", int extraMatches = 0, bool nestedResources = false,
            bool includeCustom = false, Strategy[]? strategies = null, bool timelineGear = false)
        {
            this.nestedResources = nestedResources;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var directory = Path.Combine(AppContext.BaseDirectory, "data");
            var all = Task.Run(() => new JsonDataStore(directory).LoadOperatorsAsync()).GetAwaiter().GetResult();
            var yak = all.Single(o => o.Name == "角峰");
            Operator[] operators = [new() { Name = yak.Name, Tier = 2, IconPath = yak.IconPath, CoreCovenants = ["乌萨斯"],
                Normal = yak.Normal, Elite = yak.Elite, Profile = yak.Profile }];
            if (includeCustom)
            {
                var custom = Task.Run(() => new JsonDataStore(directory).LoadCustomOperatorsAsync()).GetAwaiter().GetResult();
                operators = [.. operators, .. custom.Where(o => o.Name is "斩业星熊" or "赤刃明霄陈")];
            }
            if (nestedResources)
                operators = [.. operators, .. all.Where(o => o.Name is "薇薇安娜" or "艾雅法拉")];
            if (timelineGear)
                operators = [.. operators, .. all.Where(o => o.Name is "蓝毒" or "黍" or "黑键")];
            if (extraMatches > 0)
                operators = [.. operators, .. all.Where(o => o.Name is "烛煌" or "引星棘刺" or "纯烬艾雅法拉" or "黍" or "黑键" or "艾雅法拉" or "蓝毒")];
            var calculator = new CovenantCalculator(operators,
                [new() { Name = "乌萨斯", BondType = "SEASON", ActivateCount = 1 }], new Dictionary<string, string>());
            var lineups = new LineupViewModel(new LineupStore(Path.Combine(folder.FullName, "lineups"), calculator.EquipmentRules), calculator);
            var operatorVm = new OperatorBrowseViewModel();
            operatorVm.LoadOperators(operators.ToList());
            Panel = new SidePanelWindow(operatorVm, new EquipmentBrowseViewModel(), new TrackingViewModel(), new GameStateViewModel(),
                new BanViewModel(), new EnemyViewModel(), lineups, new LineupShareService(calculator.EquipmentRules, Path.Combine(folder.FullName, "share")),
                operators, timelineGear ? Task.Run(() => new JsonDataStore(directory).LoadEquipmentAsync()).GetAwaiter().GetResult().Equipment
                    : [new() { Name = "人事部文档", Tier = 4, IconPath = "icons/equipment/人事部文档.png" }],
                strategies ?? [new() { Id = "core", Name = "众志合一", IconPath = "icons/strategies/band_amiya.png" },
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

        public SklandCredential? Saved()
        {
            var task = new SklandCredentialStore(Path.Combine(folder.FullName, "settings")).LoadAsync();
            Complete(task);
            return task.Result;
        }

        public void CacheAvatar(string url)
        {
            using var client = new HttpClient(new SklandDirectClientTests.Handler(request =>
            {
                Assert.False(request.Headers.Contains("cred"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "icons", "operators", "角峰.png")))
                });
            }));
            Complete(new SklandAvatarCache(Path.Combine(folder.FullName, "data"), client).DownloadChangedAsync(null, url));
        }

        public HttpClient SetDirect(Task ready, bool saved = true)
        {
            var value = new SklandCredential("fixture", new("example", "测试博士", "官服", true), "act3autochess");
            if (saved)
            {
                var store = new SklandCredentialStore(Path.Combine(folder.FullName, "settings"));
                Complete(store.SaveAsync(value));
                if (!nestedResources) Cache.MergeAndSave(value.ArchiveKey, Cache.Read("fixture"));
            }
            var http = new HttpClient(new SklandDirectClientTests.Handler(async request =>
            {
                switch (request.RequestUri!.AbsolutePath)
                {
                    case "/general/v1/gen_scan/login":
                        return SklandDirectClientTests.Json("""{"status":0,"data":{"scanId":"00000000000000000000000000000000"}}""");
                    case "/general/v1/scan_status":
                        return SklandDirectClientTests.Json("""{"status":100}""");
                    case "/api/v1/auth/refresh":
                        return SklandDirectClientTests.Json("""{"code":0,"data":{"token":"test"}}""");
                    case "/api/v1/game/player/binding":
                        return SklandDirectClientTests.Json("""
                            {"code":0,"data":{"list":[{"appCode":"arknights","bindingList":[
                                {"uid":"example","nickName":"测试博士","channelName":"官服","isDefault":true}]}]}}
                            """);
                    case "/web/v1/game/garrison/guide/index":
                        GuideRequests++;
                        return SklandDirectClientTests.Json(SklandGuideQueryTests.BrowsePage().ToJsonString());
                    case "/web/v1/game/garrison/guide/can-create":
                        return SklandDirectClientTests.Json("""{"code":0,"data":{"canCreate":true}}""");
                    case "/web/v1/game/garrison/guide/resource":
                        return SklandDirectClientTests.Json("""
                            {"code":0,"data":{"versionInfo":{"seasonId":"act3autochess"},"bonds":[],
                              "chars":[{"name":"角峰","charId":"op"}],"items":[{"name":"人事部文档","itemId":"gear"}],
                              "strategies":[{"strategyId":"core","name":"众志合一","initiatorName":"阿米娅"}]}}
                            """);
                    case "/web/v1/game/garrison/guide/create":
                        Submissions++;
                        if (OnSubmit != null) return OnSubmit();
                        return SklandDirectClientTests.Json("""{"code":0,"data":{"guideId":"new"}}""");
                    case "/api/ms/game/arknights/garrison/info":
                        HistoryRequests++;
                        await ready;
                        if (MalformedHistory) return SklandDirectClientTests.Json("""{"code":0,"data":{}}""");
                        if (RejectDirect) return SklandDirectClientTests.Json("""{"code":403}""");
                        if (request.RequestUri.Query.EndsWith("activityId=second", StringComparison.Ordinal))
                            return SklandDirectClientTests.Json("""{"code":0,"data":{"activityId":"second","career":{},"history":{"records":[]}}}""");
                        if (nestedResources)
                        {
                            var info = System.Text.Json.Nodes.JsonNode.Parse(SklandDirectClientTests.BattleInfo)!;
                            var rows = info["history"]!["records"]!.AsArray();
                            for (int i = 1; i < 100; i++)
                            {
                                var row = rows[0]!.DeepClone();
                                row["id"] = $"older-{i}";
                                row["gameEndTs"] = 1796253600 - 3600 * i;
                                row["completeState"] = i < 61 ? 1 : 0;
                                rows.Add(row);
                            }
                            return SklandDirectClientTests.Json("""{"code":0,"data":""" + info.ToJsonString() + "}");
                        }
                        return SklandDirectClientTests.Json("""{"code":0,"data":""" + SklandDirectClientTests.Info + "}");
                    case "/api/ms/game/arknights/garrison/resource":
                        var resource = nestedResources ? SklandDirectClientTests.NestedResource : SklandDirectClientTests.Resource;
                        return SklandDirectClientTests.Json("""{"code":0,"data":""" + resource + "}");
                    default: throw new InvalidOperationException();
                }
            }));
            Panel.SklandAccount.Client = new SklandDirectClient(http);
            return http;
        }

        public void OpenHistory()
        {
            Panel.MainTabs.SelectedItem = Panel.HistoryTab;
            Panel.HistoryView.SectionTabs.SelectedIndex = 1;
            WaitFor(() => Panel.HistoryView.Cards.Items.Count > 0);
            Pump(Panel);
        }

        public void Dispose()
        {
            Panel.Close();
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

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }

    private static RenderTargetBitmap Render(FrameworkElement root, Brush? background, BitmapSource? popup = null,
        Point origin = default, bool useLayoutBounds = false)
    {
        var drawing = new DrawingVisual();
        var bounds = new Rect(root.RenderSize);
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(background, null, bounds);
            // Preserve the map's layout coordinates when expanding a gate changes the content height.
            var brush = new VisualBrush(root);
            if (useLayoutBounds)
            {
                brush.ViewboxUnits = BrushMappingMode.Absolute;
                brush.Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(root), root.RenderSize);
            }
            context.DrawRectangle(brush, null, bounds);
            if (popup != null) context.DrawImage(popup, new Rect(origin, new Size(popup.Width, popup.Height)));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        return bitmap;
    }
}
