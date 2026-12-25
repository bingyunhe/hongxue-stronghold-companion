using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class RunInfoViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ForecastRowsFollowRoundAndRememberManualToggles(bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var model = new EnemyViewModel();
        var view = new EnemyView { DataContext = model };
        var window = new Window { Width = 380, Height = 760, Content = view, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        var catalog = new RunEffectCatalog(new Dictionary<string, RunEffect>());
        var snapshot = new PassiveMatchSnapshot
        {
            MatchGeneration = 1, Round = FieldGroup<RoundState>.Complete(new(2, 3), 1),
            Waves = [.. Enumerable.Range(1, 15).Select(r => new WaveForecast((byte)r, (byte)(r % 5 + 1)))]
        };
        RoundEnemyInfo Wave(int round) => new(round, round % 3 == 0 ? ["尖端萨卡兹枯朽战车", "妖怪MKII"] : ["猎狗pro", "源石虫"])
        {
            Counts = new Dictionary<string, int>
            {
                ["尖端萨卡兹枯朽战车"] = 12, ["妖怪MKII"] = 4, ["猎狗pro"] = 6, ["源石虫"] = 10
            }
        };
        snapshot = snapshot with
        {
            KnownRounds = snapshot.KnownRounds.Add(1, Wave(1) with { Bounties = ["遮天面包机"] }).Add(2, Wave(2)),
            PlannedRounds = snapshot.PlannedRounds.AddRange(Enumerable.Range(3, 13).ToDictionary(i => i, Wave))
                .SetItem(15, Wave(15) with { Leaders = ["阿利斯泰尔，帝国余晖"] })
        };
        var list = view.ForecastList;
        FrameworkElement Row(int round) => (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(round - 1);
        Button Route(int round) => Assert.Single(Descendants<Button>(Row(round)));
        Border Surface(int round) => Assert.Single(Descendants<Border>(Row(round)), b => b.Name == "RowSurface");
        System.Windows.Shapes.Path Arrow(int round) =>
            Assert.Single(Descendants<System.Windows.Shapes.Path>(Row(round)), p => p.Name == "ForecastArrow");
        var mouseOver = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        void Hover(int round, bool value)
        {
            Surface(round).SetValue(mouseOver, value);
            Pump();
        }
        bool Expanded(int round) => Descendants<Avatar>(Row(round)).Any();
        Border[] Labels(int round) => Descendants<Border>(Row(round)).Where(b => b.Style == view.FindResource("ForecastEnemyLabel")).ToArray();
        static void Click(UIElement target)
        {
            foreach (var ev in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev });
            Pump();
        }
        void Refresh(PassiveMatchSnapshot next)
        {
            model.UpdateForecast(next, catalog);
            Pump();
        }
        try
        {
            window.Show();
            // Restored plans can be displayed before a scene supplies the current round.
            Refresh(snapshot with { Round = default });
            Assert.DoesNotContain(Enumerable.Range(1, 15), Expanded);
            Click(Labels(2)[0]);
            Click(Descendants<Avatar>(Row(2)).First());
            Assert.False(Expanded(2));
            Refresh(snapshot);
            var hint = Assert.Single(Descendants<TextBlock>(view.ForecastExpander), t => t.Text.Contains("开局计划"));
            Assert.Equal("· 含开局计划", hint.Text);
            Assert.Equal("未来回合为开局计划，悬赏等追加敌人以本回合实录为准", hint.ToolTip);
            Assert.DoesNotContain(Descendants<TextBlock>(list), t => t.Text.Contains("开局计划"));
            Assert.Equal(15, list.Items.Count);
            Assert.Equal([2], Enumerable.Range(1, 15).Where(Expanded));
            Assert.True(Route(2).IsVisible);
            Assert.Equal(90, Assert.IsType<RotateTransform>(Arrow(2).RenderTransform).Angle);
            Surface(2).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Mouse.MouseUpEvent });
            Assert.True(Expanded(2));
            window.Content = null;
            Pump();
            window.Content = view;
            Pump();
            Assert.True(Expanded(2));
            Assert.Same(view.FindResource("WarningTintBrush"), Labels(1)[^1].Background);
            Assert.Same(view.FindResource("AccentSoftBrush"), Labels(15)[^1].Background);
            Assert.Contains(Descendants<TextBlock>(Labels(15)[^1]), t => t.FontWeight == FontWeights.Bold);
            foreach (int r in Enumerable.Range(1, 15).Where(r => r != 2))
            {
                Assert.InRange(Row(r).ActualHeight, 22, 29);
                Assert.Equal(Visibility.Collapsed, Route(r).Visibility);
                Assert.True(Arrow(r).IsVisible && Arrow(r).RenderTransform.Value.IsIdentity);
                Assert.Equal(Cursors.Hand, Surface(r).Cursor);
                var labels = Labels(r);
                Assert.Equal(model.Forecast[r - 1].Enemies.Count, labels.Length);
                double right = 0;
                foreach (var label in labels)
                {
                    var rect = Bounds(label, list);
                    Assert.True(rect.Width > 0 && rect.Left >= right && rect.Right <= Bounds(Arrow(r), list).Left);
                    right = rect.Right;
                }
            }
            Save(view, $"forecast-380-{night}");
            Hover(2, true);
            Assert.Same(view.FindResource("AccentHoverBrush"), Surface(2).Background);
            Hover(2, false);
            var width = Bounds((Grid)Labels(3)[0].Parent, list).Width;
            Hover(3, true);
            Assert.True(Route(3).IsVisible);
            Assert.Same(view.FindResource("NeutralTintBrush"), Surface(3).Background);
            Assert.True(Bounds((Grid)Labels(3)[0].Parent, list).Width < width);
            Assert.True(Bounds(Labels(3)[^1], list).Right <= Bounds(Route(3), list).Left);
            Save(view, $"forecast-hover-380-{night}");
            var routes = new List<int>();
            model.RouteRequested += routes.Add;
            foreach (int r in new[] { 2, 3 })
            {
                var button = Route(r);
                Click(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)).Invoke();
                Pump();
                Assert.Equal(r == 2, Expanded(r));
            }
            Assert.Equal([2, 3], routes);
            Hover(3, false);
            Assert.Equal(Visibility.Collapsed, Route(3).Visibility);
            Click(Labels(3)[0]);
            Assert.True(Expanded(3));
            Assert.True(Route(3).IsVisible);
            Assert.Equal(90, Assert.IsType<RotateTransform>(Arrow(3).RenderTransform).Angle);
            Click(Descendants<Avatar>(Row(2)).First());
            Assert.False(Expanded(2));
            Assert.True(Route(2).IsVisible && Arrow(2).RenderTransform.Value.IsIdentity);
            snapshot = snapshot with { KnownRounds = snapshot.KnownRounds.SetItem(2, Wave(2) with { Bounties = ["鸭爵"] }) };
            Refresh(snapshot);
            Assert.False(Expanded(2));
            Assert.True(Expanded(3));
            Click(Descendants<TextBlock>(Row(3)).First(t => t.Text == "R3"));
            Assert.False(Expanded(3));
            Assert.Equal(Visibility.Collapsed, Route(3).Visibility);
            Click(Labels(4)[0]);
            snapshot = snapshot with { Round = FieldGroup<RoundState>.Complete(new(3, 3), 2) };
            Refresh(snapshot);
            Assert.True(Expanded(3));
            Assert.True(Route(3).IsVisible);
            Assert.Equal(90, Assert.IsType<RotateTransform>(Arrow(3).RenderTransform).Angle);
            Assert.True(Expanded(4));
            Refresh(snapshot with { MatchGeneration = 2 });
            Assert.False(Expanded(4));
            Click(Labels(4)[0]);
            Assert.True(Expanded(4));
            model.Clear();
            Refresh(snapshot with { MatchGeneration = 2 });
            Assert.False(Expanded(4));
            Assert.True(Expanded(3));
            Assert.Equal([2, 3], routes);
        }
        finally { window.Close(); }
    }, $"ForecastRows-{night}");

    [Theory]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task RunInfo_BansAndEnemyRemainUsable(GameShopTheme theme, bool night)
        => ui.RunAsync(() => Verify(theme, night), $"{nameof(RunInfo_BansAndEnemyRemainUsable)}-{theme}-{night}");

    internal static void Verify(GameShopTheme theme, bool night)
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult().Where(o => o.RequiredStrategyId.Length == 0).ToList();
        var (covenants, map) = data.LoadCovenantsAsync().GetAwaiter().GetResult();
        var calculator = new CovenantCalculator(operators, covenants, map);
        var operatorsVm = new OperatorBrowseViewModel();
        operatorsVm.LoadOperators(operators);
        var bans = new BanViewModel();
        operatorsVm.SetBanChecker(bans.IsBanned);
        var enemy = new EnemyViewModel();
        var bosses = new BossDataService();
        bosses.LoadAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation")).GetAwaiter().GetResult();
        var boss = bosses.Lookup("假想敌：胄")!;
        enemy.Update(new(boss.Name, ["特训敌人·元素"], []), boss, [new() { TypeName = "元素" }]);
        enemy.RegulationLevel = 7;
        var folder = Path.Combine(Path.GetTempPath(), "run-info-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var lineups = new LineupViewModel(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator);
        var panel = new SidePanelWindow(operatorsVm, new EquipmentBrowseViewModel(), new TrackingViewModel(),
            new GameStateViewModel(), bans, enemy, lineups, new LineupShareService(calculator.EquipmentRules, Path.Combine(folder, "share")),
            operators, [], [], new SettingsManager(folder), theme, new SidePanelPositionSettings { FreeMovement = true }, covenants: covenants)
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, Height = Math.Min(600, SystemParameters.WorkArea.Height) };
        var run = (RunBanView)panel.FindName("RunBanView");
        try
        {
            panel.Show();
            ThemeManager.Apply(theme, night);
            var tab = (TabItem)panel.FindName("RunInfoTab");
            ((TabControl)panel.FindName("MainTabs")).SelectedItem = tab;
            var enemyView = (EnemyView)panel.FindName("EnemyView");
            var health = (BossHealthView)enemyView.FindName("HealthView");
            var scan = (Button)run.FindName("ManualScanButton");
            var pills = (ItemsControl)run.FindName("BanCovenantPills");
            var portraits = (ItemsControl)run.FindName("BannedOperators");
            var meta = (TextBlock)run.FindName("BanBannerMeta");
            var detailsToggle = (ToggleButton)run.FindName("BanDetailsToggle");
            var details = (StackPanel)run.FindName("BanDetailsPanel");
            ((OperatorBrowseView)panel.FindName("OperatorView")).FindName("ManualScanButton").Should().BeNull();
            panel.Width = 360;
            enemy.Clear();
            Pump();
            Descendants<TextBlock>(run).Should().Contain(t => t.Text == "本局概览");
            enemyView.FindName("RecognizeEnemyButton").Should().BeNull();
            enemyView.FindName("RecognitionStatusText").Should().BeNull();
            Descendants<TextBlock>(enemyView).Should().Contain(t => t.Text.Contains("开局时没有自动获取对局信息"));
            meta.Text.Should().Be("未录入本局信息");
            Assert.False(run.DifficultyPill.IsVisible);
            detailsToggle.IsChecked.Should().BeFalse();
            detailsToggle.IsVisible.Should().BeFalse();
            var available = run.AvailableCorePills;
            available.Items.Count.Should().Be(0);
            var surface = (FrameworkElement)panel.Content;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (((FrameworkElement)tab.Content).Opacity < .999 && timer.Elapsed < TimeSpan.FromSeconds(5)) Pump();
            Save(surface, $"{theme}-{night}-empty");

            panel.Width = 376;
            Pump();
            var scroll = panel.CurrentRunInfo;
            var presenter = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            Assert.Equal(Visibility.Collapsed, scroll.ComputedVerticalScrollBarVisibility);
            Assert.False(bar.IsVisible);
            var card = Descendants<Border>(run).First();
            var widths = (presenter.ActualWidth, card.ActualWidth);
            Assert.True(card.ActualWidth > 0);
            var types = new EnemyTypeDataService();
            types.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")).GetAwaiter().GetResult();
            var dot = types.LookupByTypeName("持续")!;
            var fly = types.LookupByTypeName("飞行")!;
            void RefreshTypes() => enemy.Update(new(boss.Name, ["特训敌人·持续", "特训敌人·飞行"], ["核对原文"]), boss, [dot, fly]);
            RefreshTypes();
            enemy.RegulationLevel = 10;
            string[] affected = ["炎", "萨尔贡", "卡西米尔", "伊比利亚", "莱塔尼亚", "灵巧", "坚守", "奇迹", "不屈", "奥术"];
            string[] complete = ["乌萨斯", "叙拉古", "维多利亚", "谢拉格", "阿戈尔"];
            bans.SetCovenantBans(affected[..9], new HashSet<string> { affected[9] });
            var excluded = operators.Where(o => CovenantBanRules.IsExcluded(o, bans.BannedCovenants)).ToList();
            bans.SetBans(excluded.Concat(operators.Except(excluded).Where(o => o.CoreCovenants.Count == 0))
                .Take(75).Select(o => o.Name));
            available.Items.Cast<string>().Should().BeEquivalentTo(complete);
            operatorsVm.SetAvailableCovenants(complete.Append("精准"));
            Pump();
            surface.ActualWidth.Should().BeInRange(375, 377);
            available.Items.Cast<string>().Should().BeEquivalentTo(complete);
            Descendants<CovenantIcon>(available).Should().BeEmpty();
            Descendants<TextBlock>(available).Select(t => t.Text).Should().BeEquivalentTo(complete);
            run.UnavailableCount.Text.Should().Be("75");
            run.AffectedCount.Text.Should().Be("10");
            portraits.Items.Count.Should().Be(75);
            details.IsVisible.Should().BeFalse();
            detailsToggle.IsVisible.Should().BeTrue();
            Descendants<RoundEnemyCard>(enemyView).Should().BeEmpty();
            enemy.RawTexts.Should().Contain("核对原文");
            Descendants<Expander>(enemyView).Select(e => e.Header).OfType<string>().Should().NotContain(h => h.Contains("识别文字"));
            Descendants<TextBlock>(enemyView).Should().NotContain(e => e.Text == "核对原文");
            Assert.True(bar.IsVisible);
            Assert.Equal(Visibility.Visible, scroll.ComputedVerticalScrollBarVisibility);
            Assert.Equal(widths, (presenter.ActualWidth, card.ActualWidth));
            Assert.Equal(scroll.ScrollableHeight, bar.Maximum);
            Assert.Equal(scroll.ViewportHeight, bar.ViewportSize);
            Assert.True(run.DifficultyPill.IsVisible);
            Assert.Equal("规程等级10", run.DifficultyText.Text);
            var difficulty = Bounds(run.DifficultyPill, run);
            Assert.True(difficulty.Right <= Bounds(scan, run).Left);
            Assert.True(difficulty.Bottom <= Bounds(scan, run).Bottom);
            Assert.True(enemyView.BossHeaderHp.IsVisible);
            Assert.Equal(enemy.CurrentBossHp!.Hp, enemyView.BossHpText.Text);
            Assert.Equal($"({enemy.CurrentBossHp.HiddenHp})", enemyView.HiddenBossHpText.Text);
            Assert.True(enemyView.HiddenBossHpText.IsVisible);
            Assert.False(health.CurrentBossHpCard.IsVisible);
            Bounds(enemyView.BossExpander, scroll).Top.Should().BeInRange(0, scroll.ViewportHeight / 2);
            Save(surface, $"{theme}-{night}-376-collapsed");
            var bossSection = enemyView.BossExpander;
            Assert.True(bossSection.IsExpanded);
            ClickHeader(bossSection); Pump();
            Assert.False(health.IsVisible);
            Assert.True(enemyView.BossHpText.IsVisible && enemyView.HiddenBossHpText.IsVisible);
            Assert.Equal(enemy.CurrentBossHp.Hp, enemyView.BossHpText.Text);
            var header = Descendants<ToggleButton>(bossSection).First();
            Assert.Contains(Descendants<Image>(header), image => image.IsVisible && image.Source != null);
            var labels = Descendants<TextBlock>(header).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
            Assert.Contains(boss.Name, labels);
            Assert.All(enemy.Panel!.Tags, tag => Assert.Contains(tag, labels));
            Save(surface, $"{theme}-{night}-376-boss-collapsed");
            ClickHeader(bossSection); Pump();
            Assert.True(health.IsVisible);
            Assert.True(enemyView.BossHeaderHp.IsVisible);
            Assert.False(health.CurrentBossHpCard.IsVisible);
            var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(detailsToggle);
            var fold = (System.Windows.Automation.Provider.IToggleProvider)peer;
            fold.Toggle(); Pump();
            details.IsVisible.Should().BeTrue();
            Descendants<Avatar>(portraits).Should().HaveCount(75);
            pills.Items.Cast<string>().Should().BeEquivalentTo(affected);
            Save(surface, $"{theme}-{night}-376-expanded");
            scroll.ScrollToEnd(); Pump();
            Assert.Equal(scroll.VerticalOffset, bar.Value);
            Bounds(run, scroll).Bottom.Should().BeLessThan(0);
            var training = Descendants<TextBlock>(enemyView).Single(t => t.Text == "特训敌人");
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Bounds(training, scroll).Top - 8); Pump();
            Save(surface, $"{theme}-{night}-376-special");
            scroll.ScrollToTop(); Pump();
            fold.Toggle(); Pump();
            var manual = operators.First(o => o.CoreCovenants is ["乌萨斯"]);
            bans.ToggleBan(manual.Name);
            available.Items.Cast<string>().Should().BeEquivalentTo(complete.Skip(1));
            bans.ClearBans();
            operatorsVm.SetAvailableCovenants(["乌萨斯", "精准"]);
            available.Items.Cast<string>().Should().Equal("乌萨斯");
            operatorsVm.ClearCovenantHighlights();
            available.Items.Count.Should().Be(0);
            enemy.RegulationLevel = 7;
            var names = new[] { "卡西米尔", "维多利亚", "乌萨斯", "阿戈尔" };
            foreach (var width in new[] { 280, 360, 400 })
            foreach (var count in new[] { 0, 1, 40 })
            {
                panel.Width = width;
                bans.SetBans(operators.Take(count).Select(o => o.Name));
                bans.SetCovenantBans(count == 0 ? [] : names);
                detailsToggle.IsChecked = count > 0;
                Pump();
                run.IsVisible.Should().BeTrue();
                enemyView.IsVisible.Should().BeTrue();
                scan.IsEnabled.Should().BeTrue();
                scan.Content.Should().Be(count == 0 ? "截屏录入" : "↻ 重录");
                portraits.Items.Cast<Operator>().Select(op => op.Name).Should().BeEquivalentTo(panel.LineupVm.RunBannedNames);
                pills.Items.Count.Should().Be(count == 0 ? 0 : 4);
                Bounds(scan, run).Right.Should().BeLessThanOrEqualTo(run.ActualWidth + 1);
                Bounds(meta, run).Right.Should().BeLessThanOrEqualTo(run.ActualWidth + 1, "summary text must fit the narrow sidebar");
                if (count > 0)
                {
                    portraits.ActualWidth.Should().BeGreaterThanOrEqualTo(run.ActualWidth - 24, "portraits must use the full summary width");
                    foreach (var avatar in Descendants<Avatar>(portraits))
                        Bounds(avatar, run).Right.Should().BeLessThanOrEqualTo(run.ActualWidth + 1);
                }
                enemyView.BossHpText.Text.Should().Be(BossHpCell.From(boss.Hp.Single(hp => hp.Mode == "mode_single_7")).Hp);
                ((Expander)health.FindName("OtherBossHpExpander")).IsExpanded.Should().BeFalse();
                Save((FrameworkElement)tab.Content, $"{theme}-{night}-{width}-{count}");
                detailsToggle.IsChecked = false; Pump();
                details.Visibility.Should().Be(Visibility.Collapsed);
                run.ActualHeight.Should().BeLessThan(200, "collapsed bans must leave space for the boss information");
                Bounds(enemyView.BossExpander, scroll).Top.Should().BeInRange(0, scroll.ViewportHeight / 2);
                scan.IsVisible.Should().BeTrue();
                ((Button)run.FindName("ClearHighlightsButton")).IsVisible.Should().BeTrue();
                ((Button)run.FindName("ClearBansButton")).IsVisible.Should().BeTrue();
                bans.SetCovenantBans(count == 0 ? [] : names); Pump();
                detailsToggle.IsChecked.Should().BeFalse("publishing updated bans must preserve the collapsed state");
                Save(run, $"{theme}-{night}-{width}-collapsed");
            }

            RefreshTypes(); Pump();
            Expander TypeSection(string name) => Descendants<Expander>(enemyView)
                .Single(e => e.DataContext is EnemyTypeEntry t && t.TypeName == name);
            var dotSection = TypeSection("持续");
            var flySection = TypeSection("飞行");
            Assert.True(bossSection.IsExpanded && dotSection.IsExpanded && flySection.IsExpanded);
            void ClickHeader(Expander section)
            {
                var toggle = Descendants<ToggleButton>(section).First();
                Assert.True(toggle.ActualWidth >= section.ActualWidth - 4);
                var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
                ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
            }
            ClickHeader(dotSection); ClickHeader(bossSection); Pump();
            Assert.False(health.IsVisible);
            Assert.False(((FrameworkElement)dotSection.Content).IsVisible);
            Assert.True(((FrameworkElement)flySection.Content).IsVisible);
            RefreshTypes(); Pump();
            Assert.False(TypeSection("持续").IsExpanded);
            Assert.True(TypeSection("飞行").IsExpanded);
            TypeSection("飞行").IsExpanded = false;
            TypeSection("持续").IsExpanded = true; Pump();
            Save(enemyView, $"{theme}-{night}-folds");
            bossSection.IsExpanded = true; Pump();
            var hpExpander = (Expander)health.FindName("OtherBossHpExpander");
            var singleHp = (StackPanel)health.FindName("SingleBossHpSection");
            var multiHp = (ItemsControl)health.FindName("MultiBossHpItems");
            panel.Width = 360;
            foreach (var mode in new[] { "标准模拟", "险境模拟", "绝境模拟", "终极模拟" })
            {
                enemy.CurrentMode = mode;
                Pump();
                hpExpander.IsExpanded.Should().BeFalse();
                enemy.CurrentBossHp!.Name.Should().Be(mode);
                Assert.True(run.DifficultyPill.IsVisible);
                Assert.Equal(mode, run.DifficultyText.Text);
                Assert.Equal(enemy.CurrentBossHp.Hp, enemyView.BossHpText.Text);
                hpExpander.Header.Should().Be("其他难度血量");
                hpExpander.IsExpanded = true;
                Pump();
                singleHp.IsVisible.Should().BeTrue();
                multiHp.IsVisible.Should().BeTrue();
                multiHp.Items.Cast<BossHpCell>().Should().HaveCount(3).And.NotContain(item => item.Name == mode);
            }
            var viewTransform = enemyView.LayoutTransform;
            foreach (var scale in new[] { 1d, 1.25 })
            {
                enemyView.LayoutTransform = new ScaleTransform(scale, scale);
                hpExpander.BringIntoView();
                Pump();
                singleHp.ActualHeight.Should().BeGreaterThan(0);
                multiHp.Items.Count.Should().Be(3);
                var hiddenHp = Descendants<TextBlock>(multiHp).Where(text => text.IsVisible && text.Text.StartsWith("隐藏 ")).ToArray();
                hiddenHp.Should().HaveCount(3);
                foreach (var text in hiddenHp)
                {
                    text.Measure(new Size(text.ActualWidth, double.PositiveInfinity));
                    text.DesiredSize.Height.Should().BeLessThanOrEqualTo(text.ActualHeight + 1);
                }
                Save((FrameworkElement)tab.Content, $"{theme}-{night}-multiplayer-{scale}");
            }
            enemyView.LayoutTransform = viewTransform;
            enemy.CurrentMode = null;
            Pump();
            Assert.False(run.DifficultyPill.IsVisible);
            Assert.False(enemyView.BossHeaderHp.IsVisible);
            singleHp.IsVisible.Should().BeTrue();
            hpExpander.Header.Should().Be("全部难度血量");
            enemy.RegulationLevel = 7;
            Pump();
            hpExpander.IsExpanded.Should().BeFalse();
            hpExpander.IsExpanded = true;
            Pump();
            singleHp.IsVisible.Should().BeTrue();

            var manualScans = 0;
            panel.ManualScanRequested += () => manualScans++;
            scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            manualScans.Should().Be(1);
            panel.UpdateManualScanStatus(2);
            scan.IsEnabled.Should().BeFalse();
            ((TextBlock)run.FindName("ManualScanStatusText")).Text.Should().Contain("2");
            panel.UpdateManualScanStatus(0);
            scan.IsEnabled.Should().BeTrue();
            ((TextBlock)run.FindName("ManualScanStatusText")).Visibility.Should().Be(Visibility.Collapsed);
            enemyView.FindName("RecognizeEnemyButton").Should().BeNull();
            enemyView.FindName("RecognitionStatusText").Should().BeNull();

            bans.SetBans([operators[0].Name]);
            bans.ToggleBan(operators[1].Name);
            operatorsVm.SetAvailableCovenants(["乌萨斯", "奥术"]);
            run.FindName("RunMenuButton").Should().BeNull();
            var onlyCurrent = (CheckBox)((OperatorBrowseView)panel.FindName("OperatorView")).FindName("OnlyCurrentRunToggle");
            panel.ApplyAutomaticCurrentRunFilters(); Pump();
            onlyCurrent.IsChecked.Should().BeFalse();
            panel.PlannerVm.OnlyCurrentRun.Should().BeFalse();
            panel.InitAutomaticCurrentRunFilters(true);
            panel.ApplyAutomaticCurrentRunFilters(); Pump();
            onlyCurrent.IsChecked.Should().BeTrue();
            panel.PlannerVm.OnlyCurrentRun.Should().BeTrue();
            onlyCurrent.IsChecked = false;
            operatorsVm.OnlyCurrentRun.Should().BeFalse();
            panel.PlannerVm.OnlyCurrentRun.Should().BeTrue("the two controls remain independent when changed manually");
            panel.ApplyAutomaticCurrentRunFilters(); Pump();
            operatorsVm.OnlyCurrentRun.Should().BeTrue();
            ((Button)run.FindName("ClearHighlightsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(run.DifficultyPill.IsVisible);
            bans.BannedNames.Should().BeEquivalentTo([operators[1].Name]);
            bans.BannedCovenants.Should().BeEmpty();
            operatorsVm.HasRunInfo.Should().BeFalse();
            portraits.Items.Cast<Operator>().Select(o => o.Name).Should().Equal(operators[1].Name);
            onlyCurrent.IsChecked.Should().BeFalse();
            panel.PlannerVm.OnlyCurrentRun.Should().BeFalse();
            ((Button)run.FindName("ClearBansButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            bans.BannedNames.Should().BeEmpty();
            portraits.Items.Cast<Operator>().Should().BeEmpty();
            enemy.BossName.Should().Be(boss.Name, "clearing bans must preserve enemy information");
        }
        finally
        {
            User32.UnregisterHotKey(new System.Windows.Interop.WindowInteropHelper(panel).Handle, 0x4153);
            panel.Close();
            Directory.Delete(folder, true);
        }
    }

    private static Rect Bounds(FrameworkElement child, Visual root)
        => child.TransformToAncestor(root).TransformBounds(new Rect(0, 0, child.ActualWidth, child.ActualHeight));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T value) yield return value;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Save(FrameworkElement element, string name)
    {
        var folder = Path.Combine(TestOutput.Directory, "run-info");
        Directory.CreateDirectory(folder);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }
}
