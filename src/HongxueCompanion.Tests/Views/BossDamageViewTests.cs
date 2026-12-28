using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Tests.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using static HongxueCompanion.Tests.Views.UiVisualAssertions;

namespace HongxueCompanion.Tests.Views;

public sealed partial class SklandHistoryViewTests
{
    private static BossDamageReport ExampleBoss(int round) => new(round,
        round == 14 ? "盐风主教昆图斯" : "阿利斯泰尔，帝国余晖", false, 1, 2000000,
        round == 14 ? 0 : 360000, round == 14,
        [new(1, 820000, 20), new(2, 360000, 0), new(3, 340000, 0), new(4, 120000, 0)],
        [new(1, "赤刃明霄陈", true, true, false, 468000, 1),
         new(2, "赤刃明霄陈", false, true, false, 340000, 2),
         new(3, "斩业星熊", false, false, false, 250000, 3),
         new(1, "黍", true, false, false, 205000, null),
         new(1, "角峰", true, false, false, 105000, null),
         new(1, "场地/策略", true, false, true, 42000, null),
         new(1, "蓝毒", true, false, false, 0, null)]);

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, BoardSide.Left)]
    [InlineData(false, BoardSide.Right)]
    public Task BossReplayHalfBoard(bool solo, BoardSide? recorded) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture(timelineGear: true);
        var panel = fixture.Panel;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        panel.Width = 310;
        var view = panel.HistoryView;
        string source = GarrisonRoundRoutesTests.DataDirectory;
        view.Boards = Task.Run(() => GarrisonBoardStore.LoadAsync(source)).GetAwaiter().GetResult();
        view.Routes = Task.Run(() => GarrisonRoundRouteStore.LoadAsync(source)).GetAwaiter().GetResult();
        var store = view.TimelineStore = new LocalRunTimelineStore(fixture.DirectoryPath);
        var now = DateTimeOffset.Now;
        byte number = solo ? (byte)8 : (byte)14;
        var report = ExampleBoss(number);
        if (solo)
        {
            report = report with { Solo = true, Seats = [report.Own], BossName = "矩兽",
                Units = [.. report.Units.Where(u => u.IsSelf)] };
            var state = new PassiveMatchSnapshot { Round = FieldGroup<RoundState>.Complete(new(number, 6), 1),
                BossDamage = new PassiveMatchSnapshot().BossDamage.Add(number, report) };
            panel.UpdateBossDamage(state);
            Pump(panel);
            Assert.True(panel.BossScroll.IsVisible);
            Assert.StartsWith("R8 矩兽", panel.BossHeadline.Text);
            Click(panel.ToggleBossBanner);
            panel.UpdateBossDamage(state with { Round = FieldGroup<RoundState>.Complete(new(number, 7), 2) });
            Pump(panel);
            Assert.True(panel.BossBanner.IsVisible);
            Assert.False(panel.BossScroll.IsVisible);
            panel.UpdateBossDamage(state with { Round = FieldGroup<RoundState>.Complete(new(9, 3), 3) });
            Pump(panel);
            Assert.True(panel.BossBanner.IsVisible);
            Assert.False(panel.BossScroll.IsVisible);
            panel.UpdateBossDamage(state with { Round = FieldGroup<RoundState>.Complete(new(9, 4), 4) });
            Assert.False(panel.BossBanner.IsVisible);
            panel.UpdateBossDamage(state with { Round = FieldGroup<RoundState>.Complete(new(number, 7), 5) });
            Pump(panel);
            Assert.True(panel.BossScroll.IsVisible);
            Assert.True(panel.BossBanner.IsVisible);
            panel.UpdateBossDamage(new());
        }
        var row = new RunRound { Round = number, Boss = true, Locked = true, BossSide = recorded,
            MapId = "desert_crates", BossDamage = report,
            Enemies = solo ? [new("深池侦察队长", "常规", 22), new("矩兽", "领袖", 1)] : [new("假想敌：铳", "领袖", 1)],
            Units = [new("角峰", true, 1, 1) { Facing = Facing.Right, Equipment = [352, 321, 313] },
                new("蓝毒", false, 2, 0) { Facing = Facing.Down }, new("黍", true, 4, 1) { Facing = Facing.Left },
                new("黑键", false, 5, 2) { Facing = Facing.Up }] };
        store.Save(new(Guid.NewGuid(), now.AddMinutes(-10), now, solo ? "极速模拟" : "险境模拟", report.BossName, "", [row]));
        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity > 0.99);
        var card = MatchCards(view).First();
        Assert.Contains(Descendants<TextBlock>(card), l => l.Text == report.Highlight());
        Click(card);
        var fold = Assert.Single(view.TimelinePanel.Children.OfType<Expander>());
        fold.IsExpanded = true;
        Pump(panel);
        Assert.Equal(number, Assert.Single(Descendants<BossDamagePanel>(fold)).Report!.Round);
        var toggle = Descendants<Button>(fold).SingleOrDefault(b => Equals(b.ToolTip, "切换复盘战区"));
        Assert.Equal(!solo, toggle?.IsVisible == true);
        bool right = recorded == BoardSide.Right;
        void CheckBoard()
        {
            Pump(panel);
            var canvas = Assert.Single(Descendants<Canvas>(fold));
            Assert.Equal(9 * 36, canvas.Width);
            Assert.Equal(6 * 36, canvas.Height);
            Assert.Equal(4, Descendants<Avatar>(canvas).Count());
            var tile = Assert.Single(canvas.Children.OfType<Border>(), b => Equals(b.ToolTip,
                right ? "角峰 · 精锐 · 朝左" : "角峰 · 精锐 · 朝右"));
            Assert.Equal((right ? 6 : 2) * 36 + 1, Canvas.GetLeft(tile));
            Assert.Equal(2 * 36 + 1, Canvas.GetTop(tile));
            var gate = Assert.Single(canvas.Children.OfType<System.Windows.Shapes.Rectangle>(), r => r.Tag is BoardCellType.Defense);
            Assert.Equal((right ? 8 : 0) * 36 + 1, Canvas.GetLeft(gate));
            var paths = canvas.Children.OfType<System.Windows.Shapes.Polyline>().ToArray();
            Assert.NotEmpty(paths);
            Assert.All(paths.SelectMany(p => p.Points), p => Assert.InRange(p.X, 18, 306));
            Assert.Contains(paths, p => p.Points[0].X == (right ? 18 : 306));
            if (toggle != null) Assert.Equal(right ? "右侧 ⇄" : "左侧 ⇄", toggle.Content);
        }
        foreach (bool night in new[] { false, true })
        {
            ThemeManager.Apply(GameShopTheme.Closure, night);
            foreach (int width in new[] { 280, 400, 310 })
            {
                panel.Width = width;
                CheckBoard();
            }
            if (solo || right)
                SaveOptional(Render(fold, panel.Background, useLayoutBounds: true), Path.Combine(TestOutput.Directory,
                    "boss-replay", $"{(solo ? "solo" : "right")}-{(night ? "night" : "day")}.png"));
        }
        if (toggle != null)
        {
            Click(toggle);
            right = !right;
            CheckBoard();
            Assert.Equal(recorded, Assert.Single(store.Read()).Rounds[0].BossSide);
        }
        view.DetailTabs.SelectedIndex = 0;
        Pump(panel);
        Assert.Equal(number, Assert.Single(Descendants<BossDamagePanel>(view.LocalOverview)).Report!.Round);
        Assert.Equal(9 * 36, Assert.Single(Descendants<Canvas>(view.LocalOverview)).Width);
    }, nameof(BossReplayHalfBoard));

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BossDamageLiveAndReplay(bool night) => ui.RunAsync(() =>
    {
        using var fixture = new SidebarFixture();
        var panel = fixture.Panel;
        panel.Width = 310;
        panel.Height = Math.Min(600, SystemParameters.WorkArea.Height);
        var root = (FrameworkElement)panel.Content;
        var folder = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "boss-damage"));
        string PathFor(string key) => Path.Combine(folder.FullName, $"{(night ? "night" : "day")}-{key}.png");
        void Capture(string key)
        {
            Pump(panel);
            SaveOptional(Render(root, panel.Background), PathFor(key));
        }

        var first = ExampleBoss(14);
        var last = ExampleBoss(15);
        var state = new PassiveMatchSnapshot { Round = FieldGroup<RoundState>.Complete(new(13, 4), 1) };
        panel.UpdateBossDamage(state);
        Assert.Equal(Visibility.Collapsed, panel.BossBanner.Visibility);
        state = state with { Round = FieldGroup<RoundState>.Complete(new(14, 6), 2), BossDamage = state.BossDamage.Add(14, first) };
        panel.UpdateBossDamage(state);
        Pump(panel);
        Assert.True(panel.BossScroll.IsVisible);
        state = state with { Round = FieldGroup<RoundState>.Complete(new(15, 3), 3) };
        panel.UpdateBossDamage(state);
        Pump(panel);
        Assert.False(panel.BossScroll.IsVisible);
        Assert.InRange(panel.BossBanner.ActualHeight, 28, 33);
        Assert.Contains("最高 赤刃明霄陈 23%", panel.BossHeadline.Text);
        Click(panel.ToggleBossBanner);
        Pump(panel);
        Assert.True(panel.BossScroll.IsVisible);
        Click(panel.ToggleBossBanner);
        state = state with { Round = FieldGroup<RoundState>.Complete(new(15, 104), 4), BossDamage = state.BossDamage.Add(15, last) };
        panel.UpdateBossDamage(state);
        var live = panel.LiveBossDamage;
        var ratios = new Dictionary<string, double>();
        foreach (var theme in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus, GameShopTheme.Closure })
        {
            ThemeManager.Apply(theme, night);
            foreach (int width in new[] { 280, 400, 310 })
            {
                panel.Width = width;
                Pump(panel);
                var image = Render(root, panel.Background);
                SaveOptional(image, PathFor($"{theme}-{width}"));
                var text = Descendants<TextBlock>(live).Where(l => l.IsVisible).ToArray();
                Assert.All(text, l => AssertWithin(root, l));
                Assert.Equal(2, text.Count(l => l.Text.Contains("赤刃明霄陈")));
                Assert.Contains(text, l => l.Text == "2席");
                Assert.Contains(text, l => l.Text == "23%");
                Assert.DoesNotContain(text, l => l.Text == "未命中");
                foreach (var label in text.Where(l => l.Text is "我" or "2席" or "23%" or "★ 赤刃明霄陈" or "含队友 Top3"))
                    VerifyContrast(ratios, $"{theme}-{width}-{label.Text}", image, label, root, label.Foreground, new Point(-1, 1));
            }
        }
        File.WriteAllText(Path.Combine(folder.FullName, $"contrast-{night}.json"), System.Text.Json.JsonSerializer.Serialize(ratios));
        var more = Descendants<Button>(live).Single(b => b.Content is string text && text.StartsWith("展开全部"));
        Click(more);
        Pump(panel);
        Assert.Contains(Descendants<TextBlock>(live), l => l.Text == "未命中");
        var filter = Descendants<ListBox>(live).Single();
        filter.SelectedIndex = 1;
        Capture("mine");
        Assert.Contains(Descendants<TextBlock>(live), l => l.Text == "57%");
        Assert.DoesNotContain(Descendants<TextBlock>(live), l => l.Text == "2席");
        panel.UpdateBossDamage(state with { Round = FieldGroup<RoundState>.Complete(new(15, 7), 5) });
        Capture("settlement");
        Assert.True(panel.BossScroll.IsVisible);
        panel.UpdateBossDamage(state with { Round = FieldGroup<RoundState>.Complete(new(15, 8), 6) });
        Pump(panel);
        Assert.True(panel.BossScroll.IsVisible);
        panel.UpdateBossDamage(new());
        Assert.Equal(Visibility.Collapsed, panel.BossBanner.Visibility);

        var view = panel.HistoryView;
        var store = view.TimelineStore = new LocalRunTimelineStore(fixture.DirectoryPath);
        var end = DateTimeOffset.Now;
        var run = new RunTimeline(Guid.NewGuid(), end.AddMinutes(-20), end, "标准模拟", first.BossName, last.BossName,
            [new() { Round = 14, Boss = true, Locked = true, BossDamage = first },
             new() { Round = 15, Boss = true, Locked = true, BossDamage = last }]);
        store.Save(run);
        fixture.OpenHistory();
        WaitFor(() => ((FrameworkElement)panel.HistoryTab.Content).Opacity > 0.99);
        Capture("list");
        var card = MatchCards(view).First();
        Assert.Contains(Descendants<TextBlock>(card), l => l.Text == last.Highlight());
        Click(card);
        var fold = view.TimelinePanel.Children.OfType<Expander>().Last();
        fold.IsExpanded = true;
        Pump(panel);
        fold.BringIntoView();
        Capture("flat");
        SaveOptional(Render(fold, panel.Background, useLayoutBounds: true), PathFor("flat-full"));
        var details = Assert.IsType<StackPanel>(fold.Content);
        var stats = Assert.Single(details.Children.OfType<BossDamagePanel>());
        Assert.Equal(15, stats.Report!.Round);
        Assert.Contains(Descendants<TextBlock>(fold), l => l.Text == "我方 41%");
        view.DetailTabs.SelectedIndex = 0;
        Capture("overview");
        var overview = Assert.Single(Descendants<BossDamagePanel>(view.LocalOverview));
        Assert.Equal(15, overview.Report!.Round);
        var selector = Descendants<ListBox>(view.LocalOverview).Single(l => l.Items.Contains("R14 常规"));
        selector.SelectedIndex = 0;
        Capture("regular");
        Assert.Equal(14, overview.Report!.Round);
        Click(view.BackButton);
        Click(MatchCards(view).Skip(1).First());
        Assert.Empty(view.OfficialBossOverview.Children);
        Click(view.BackButton);
        var official = fixture.Cache.Read("fixture").Single(r => r.Id == "solo");
        var solo = last with { Solo = true, Seats = [new(1, 1640000, 80)],
            Units = [.. last.Units.Where(u => u.IsSelf)] };
        store.Save(run with { Id = Guid.NewGuid(), Start = official.StartTime!.Value, End = official.EndTime!.Value,
            Mode = "规程等级3", Boss = "“萨米的意志”", HiddenBoss = "",
            Rounds = [new() { Round = 15, Locked = true, Boss = true, BossDamage = solo,
                Units = [new("角峰", true, 1, 1)] }] });
        view.RefreshLocalRuns();
        Pump(panel);
        var linked = MatchCards(view).Skip(1).First();
        Assert.Contains(Descendants<TextBlock>(linked), l => l.Text == solo.Highlight());
        Click(linked);
        Capture("official");
        Assert.True(Assert.Single(Descendants<BossDamagePanel>(view.OfficialBossOverview)).Report!.Solo);
        Assert.Empty(view.LocalOverview.Children);
    }, nameof(BossDamageLiveAndReplay));
}
