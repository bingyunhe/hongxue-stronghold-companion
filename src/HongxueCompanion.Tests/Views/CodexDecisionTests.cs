using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class CodexDecisionTests(WpfTestHost ui)
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");

    [Fact]
    public Task HoverCardsUseOverlayScrollbars() => ui.RunAsync(() =>
    {
        var style = Application.Current.FindResource("SidePanelScrollViewer");
        DependencyObject Load(string key) => ((DataTemplate)Application.Current.FindResource(key)).LoadContent();
        var viewers = new[]
        {
            Assert.IsType<ScrollViewer>(new EquipmentCard().Frame.Child),
            new OperatorDetailCard().BodyScroll,
            Assert.IsType<ScrollViewer>(Load("ScrollableCovenantDetails")),
            Descendants<ScrollViewer>(Load("BossDetailsTemplate")).Single(s => s.Name == "BossDetailsScroll"),
            Descendants<ScrollViewer>(Load("StrategyDetailsBody")).Single(s => s.Name == "StrategyScroll")
        };
        Assert.All(viewers, scroll =>
        {
            Assert.Same(style, scroll.Style);
            Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
        });
        Assert.Equal(580, viewers[3].MaxHeight);
        Assert.Equal(285, viewers[4].MaxHeight);
    }, nameof(HoverCardsUseOverlayScrollbars));

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    public Task CatalogueAt376(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        var store = new JsonDataStore(Data);
        var operators = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var (bonds, jobs) = store.LoadCovenantsAsync().GetAwaiter().GetResult();
        var (equipment, manual) = store.LoadEquipmentAsync().GetAwaiter().GetResult();
        var strategies = store.LoadStrategiesAsync().GetAwaiter().GetResult();
        var bosses = new BossDataService();
        bosses.LoadAsync(Data).GetAwaiter().GetResult();
        var calc = new CovenantCalculator(operators, bonds, jobs);
        var browse = new OperatorBrowseViewModel();
        browse.LoadOperators(operators);
        var gear = new EquipmentBrowseViewModel();
        gear.LoadEquipment(equipment, bonds.Select(b => b.Name), manual, jobs);
        var dir = Directory.CreateTempSubdirectory("catalogue-").FullName;
        var panel = new SidePanelWindow(browse, gear, new(), new(), new(), new(),
            new(new LineupStore(dir, calc.EquipmentRules), calc), new(calc.EquipmentRules, dir),
            operators, equipment, strategies, new SettingsManager(dir), theme, new() { FreeMovement = true }, covenants: bonds)
        { Width = 376, Height = 600, Opacity = 0, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        var output = Path.Combine(TestOutput.Directory, "catalogue-376");
        void Capture(string page, FrameworkElement content)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Pump();
                if (content.Opacity == 1 && content.RenderTransform.Value.IsIdentity) break;
                Thread.Sleep(12);
            } while (elapsed.ElapsedMilliseconds < 2000);
            Assert.True(content.IsVisible && content.Opacity == 1 && content.RenderTransform.Value.IsIdentity);
            Assert.Equal(376, panel.SidebarRoot.ActualWidth, 1);
            Save(panel, Path.Combine(output, $"{theme}-{night}-376-{page}.png"));
        }
        void CheckEdges(IEnumerable<FrameworkElement> cards)
        {
            var bounds = cards.Select(card => card.TransformToAncestor(panel.PanelContent)
                .TransformBounds(new Rect(card.RenderSize))).ToList();
            Assert.NotEmpty(bounds);
            Assert.Equal(10, bounds.Min(b => b.Left), 2);
            Assert.Equal(10, panel.PanelContent.ActualWidth - bounds.Max(b => b.Right), 2);
        }
        try
        {
            panel.SetCodexBosses(bosses.Bosses);
            panel.SetCodexTactics(store.LoadTacticsAsync().GetAwaiter().GetResult());
            panel.Show();
            ThemeManager.Apply(theme, night);
            panel.MainTabs.SelectedItem = panel.CodexTab;
            Capture("operators", panel.OperatorView);
            Assert.Single(panel.CodexSegment.Items.Cast<ListBoxItem>().Select(i => i.TranslatePoint(new Point(), panel).Y).Distinct());
            void CheckOperators()
            {
                var cards = Descendants<OperatorCard>(panel.OperatorView.OperatorListControl).ToList();
                CheckEdges(cards.Select(c => c.CardBorder));
                foreach (var card in cards)
                {
                    Assert.Equal(53, card.CardBorder.ActualHeight);
                    Assert.Empty(Descendants<CovenantIcon>(card.CovenantChips));
                    var labels = Descendants<TextBlock>(card.CovenantChips).Where(t => t.Name == "chipText").ToArray();
                    Assert.NotEmpty(labels);
                    Assert.Equal(card.CovenantChips.Items.Cast<CovenantChipItem>().Select(c => c.Name), labels.Select(t => t.Text));
                    Assert.All(labels, text =>
                    {
                        Assert.True(double.IsNaN(text.LineHeight));
                        Assert.Equal(VerticalAlignment.Center, text.VerticalAlignment);
                        Assert.Equal(text.Text, PanelToolTip.GetCovenant((Border)text.Parent));
                    });
                    var row = card.CovenantChips.TransformToAncestor(card.CardBorder).TransformBounds(new Rect(card.CovenantChips.RenderSize));
                    Assert.True(new Rect(card.CardBorder.RenderSize).Contains(row), ((Operator)card.DataContext).Name);
                }
            }
            CheckOperators();
            panel.OperatorView.LayoutButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Capture("operators-double", panel.OperatorView);
            CheckOperators();
            panel.CodexSegment.SelectedIndex = 1;
            Capture("equipment", panel.EquipmentView);
            CheckEdges(Descendants<EquipmentCell>(panel.EquipmentView.EquipmentListControl).Select(c => c.CardBorder));
            panel.CodexSegment.SelectedIndex = 2;
            Capture("strategy", panel.ReferenceHost);
            var strategy = Assert.IsType<ReferenceCatalogueView>(panel.ReferenceHost.Content);
            Assert.Equal(5, Descendants<UniformGrid>(strategy.Entries).First().Columns);
            var portraits = Descendants<Button>(strategy.Entries).Where(b => strategy.Entries.Items.Contains(b.DataContext)).ToArray();
            CheckEdges(portraits);
            var portrait = portraits[0];
            var tile = Assert.IsType<Border>(portrait.Template.FindName("Tile", portrait));
            Assert.Same(panel.FindResource("SectionBackgroundBrush"), tile.Background);
            strategy.Entries.Tag = portrait.DataContext;
            Pump();
            Assert.Same(panel.FindResource("AccentBrush"), tile.BorderBrush);
            var ring = Assert.IsType<System.Windows.Shapes.Rectangle>(portrait.Template.FindName("FocusRing", portrait));
            Assert.NotEmpty(ring.StrokeDashArray);
            Assert.True(portrait.Focus());
            Pump();
            Assert.True(ring.IsVisible);
            Assert.Same(panel.FindResource("AccentBrush"), tile.BorderBrush);
            Capture("strategy-focus", panel.ReferenceHost);
            strategy.Entries.Tag = null;
            Button[] CheckRows(ReferenceCatalogueView view, bool arrow)
            {
                var rows = Descendants<Button>(view.Entries).Where(b => view.Entries.Items.Contains(b.DataContext)).ToArray();
                CheckEdges(rows);
                foreach (var row in rows)
                {
                    var chevron = Descendants<System.Windows.Shapes.Path>(row).SingleOrDefault(p => p.Name == "Chevron");
                    Assert.Equal(arrow, chevron != null);
                    if (chevron == null) continue;
                    Assert.Same(row.FindResource("TextSecondaryBrush"), chevron.Stroke);
                    UiVisualAssertions.AssertCenteredChevron(chevron, (Border)row.Template.FindName("Tile", row));
                }
                return rows;
            }
            panel.CodexSegment.SelectedIndex = 3;
            Capture("boss", panel.ReferenceHost);
            var bossRows = CheckRows(Assert.IsType<ReferenceCatalogueView>(panel.ReferenceHost.Content), true);
            foreach (var row in bossRows)
            {
                var boss = Assert.IsType<BossInfo>(bosses.Lookup(AutomationProperties.GetName(row)));
                var tags = Assert.Single(Descendants<WrapPanel>(row));
                var pills = Descendants<Border>(tags).ToList();
                Assert.Equal(new BossPanel(boss).Tags, pills.Select(pill => Assert.IsType<TextBlock>(pill.Child).Text));
                foreach (var pill in pills)
                {
                    Assert.Equal(new CornerRadius(6), pill.CornerRadius);
                    var bounds = pill.TransformToAncestor(row).TransformBounds(new Rect(pill.RenderSize));
                    Assert.True(new Rect(row.RenderSize).Contains(bounds), boss.Name);
                }
            }
            panel.CodexSegment.SelectedIndex = 4;
            Capture("bounty", panel.ReferenceHost);
            var decision = Assert.IsType<ReferenceCatalogueView>(panel.ReferenceHost.Content);
            CheckRows(decision, false);
            decision.DecisionSegment.SelectedIndex = 1;
            Capture("tactic", panel.ReferenceHost);
            CheckRows(decision, true);
        }
        finally
        {
            panel.Close();
            Directory.Delete(dir, true);
        }
    }, $"catalogue-376-{theme}-{night}");

    [Fact]
    public async Task AllTacticsAndAidLevels()
    {
        var store = new JsonDataStore(Data);
        Assert.Equal(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation", "tactics.json")),
            File.ReadAllBytes(Path.Combine(Data, "tactics.json")));
        var tactics = await store.LoadTacticsAsync();
        Assert.Equal(31, tactics.Count);
        Assert.Equal(19, tactics.Count(t => t.IsTeamShared));
        Assert.Equal([11, 10, 5, 5], new[] { "盟誓", "驰援", "战斗", "补给" }.Select(c => tactics.Count(t => t.Category == c)));
        Assert.Equal(["谢拉格", "卡西米尔", "莱塔尼亚"], tactics.Single(t => t.Name == "锏的盟誓").Covenants);
        foreach (var tactic in tactics)
        {
            Assert.Equal(tactic.Desc.Contains("若存在其他队友则他们也获得"), tactic.IsTeamShared);
            Assert.DoesNotContain("若存在其他队友", tactic.Summary);
            Assert.Equal(tactic.Category == "驰援", tactic.AidCovenant.Length > 0);
            if (tactic.Category is "盟誓" or "驰援") Assert.True(File.Exists(Path.Combine(Data, tactic.IconPath)), tactic.Name);
            else Assert.Empty(tactic.IconPath);
        }

        var defaults = await store.LoadOperatorsAsync();
        var aids = tactics.Where(t => t.Category == "驰援").Select(t => t.AidCovenant).ToArray();
        Assert.Equal(["炎", "谢拉格", "萨尔贡", "叙拉古", "卡西米尔", "乌萨斯", "维多利亚", "阿戈尔", "伊比利亚", "莱塔尼亚"], aids);
        foreach (string covenant in aids)
        {
            var native = defaults.Where(o => !o.IsRotatedOut && o.CoreCovenants.Contains(covenant)).ToArray();
            var banned = native.MinBy(o => o.Tier)!;
            var extras = Enumerable.Range(1, 4).Select(i => new Operator
                { Name = $"自选{i}", IsCustom = true, CoreCovenants = [covenant] }).ToArray();
            extras[0].SetRosterEntry(new(extras[0].Name, 5));
            extras[1].SetRunEntry(true, new(extras[1].Name, 6));
            extras[2].SetRosterEntry(new(extras[2].Name, 5));
            extras[2].SetRunEntry(false);
            for (int level = 0; level <= 6; level++)
            {
                var (actual, excluded) = ReferenceCatalogueView.AidMembers(covenant, level, [.. defaults, .. extras], name => name == banned.Name);
                Assert.Equal(level == 0 || level >= banned.Tier ? new[] { banned } : [], excluded);
                var expected = native.Except([banned]).Where(o => level == 0 || o.Tier <= level).ToList();
                if (level is 0 or >= 5) expected.Add(extras[0]);
                if (level is 0 or 6) expected.Add(extras[1]);
                Assert.Equal(expected.Select(o => o.Name).Order(), actual.Select(o => o.Name).Order());
            }
        }
    }

    [Theory]
    [InlineData(GameShopTheme.Closure, false, 340)]
    [InlineData(GameShopTheme.Closure, true, 280)]
    [InlineData(GameShopTheme.Ursus, false, 350)]
    [InlineData(GameShopTheme.Ursus, true, 310)]
    [InlineData(GameShopTheme.Terminal, false, 340)]
    [InlineData(GameShopTheme.Terminal, true, 340)]
    public Task FiltersAndDetails(GameShopTheme theme, bool night, int width) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var output = Path.Combine(TestOutput.Directory, "codex-decisions");
        void Capture(FrameworkElement element, string state)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * 1.5),
                (int)Math.Ceiling(element.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(element);
            UiVisualAssertions.SaveOptional(bitmap, Path.Combine(output, $"{theme}-{night}-{state}.png"));
        }

        var store = new JsonDataStore(Data);
        var operators = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var chosen = store.LoadCustomOperatorsAsync().GetAwaiter().GetResult().Single(o => o.Name == "令");
        chosen.SetRunEntry(true, new(chosen.Name, 5));
        operators.Add(chosen);
        var (bonds, jobs) = store.LoadCovenantsAsync().GetAwaiter().GetResult();
        var calc = new CovenantCalculator(operators, bonds, jobs);
        var strategies = store.LoadStrategiesAsync().GetAwaiter().GetResult();
        var (equipment, _) = store.LoadEquipmentAsync().GetAwaiter().GetResult();
        var bosses = new BossDataService();
        bosses.LoadAsync(Data).GetAwaiter().GetResult();
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        var browse = new OperatorBrowseViewModel();
        browse.LoadOperators(operators);
        var tracking = new TrackingViewModel();
        var bans = new BanViewModel();
        var panel = new SidePanelWindow(browse, new(), tracking, new(), bans, new(),
            new LineupViewModel(new LineupStore(dir, calc.EquipmentRules), calc), new(calc.EquipmentRules, dir),
            operators, equipment, strategies, new SettingsManager(dir), theme, new(), covenants: bonds)
        {
            Width = width, Height = 560, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
            FontWeight = FontWeights.Bold
        };
        panel.SetCodexBosses(bosses.Bosses);
        var tactics = store.LoadTacticsAsync().GetAwaiter().GetResult();
        panel.SetCodexTactics(tactics);
        panel.Show();
        panel.MainTabs.SelectedItem = panel.CodexTab;
        panel.CodexSegment.SelectedIndex = 2;
        Pump();
        var view = Assert.IsType<ReferenceCatalogueView>(panel.ReferenceHost.Content);
        void Toggle(params string[] labels)
        {
            foreach (var label in labels)
            {
                var chip = Descendants<ToggleButton>(view.FilterRows).Single(b => b.DataContext is FilterChip c && c.Label == label);
                Assert.Null(chip.FocusVisualStyle);
                chip.SetCurrentValue(ToggleButton.IsCheckedProperty, chip.IsChecked != true);
                Pump();
            }
            Assert.True(view.ResetFilters.IsVisible);
        }
        void Reset(int total)
        {
            view.ResetFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Equal(total, view.Entries.Items.Count);
            Assert.False(view.ResetFilters.IsVisible);
            Assert.All(Descendants<ToggleButton>(view.FilterRows), b => Assert.False(b.IsChecked));
        }
        Button FirstRow() => Descendants<Button>(view.Entries).First(b => b.DataContext == view.Entries.Items[0]);
        void Hover()
        {
            FirstRow().RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump();
            Assert.Equal("单击固定", view.PinnedLabel.Text);
            Assert.Equal(288, view.DetailsCard.ActualWidth, 1);
            foreach (var scroll in Descendants<ScrollViewer>(view.DetailsCard).Where(s => s.IsVisible).Prepend(view.DetailsBody))
            {
                var original = scroll.VerticalScrollBarVisibility;
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                Pump();
                var width = scroll.ViewportWidth;
                Assert.True(width > 0);
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
                Pump();
                Assert.Equal(width, scroll.ViewportWidth);
                scroll.VerticalScrollBarVisibility = original;
                Pump();
            }
        }
        Toggle("拖拽", "点击", "回合限制", "每场限制");
        Assert.Equal(strategies.Count(s => (s.Description.Contains("拖拽使用") || s.Description.Contains("点击使用"))
            && (s.Description.Contains("每回合限") || s.Description.Contains("每场模拟限"))), view.Entries.Items.Count);
        Capture(view, "strategy");
        Hover();
        view.CloseDetails();
        Reset(strategies.Count);
        var last = (ListBoxItem)panel.CodexSegment.Items[4];
        Assert.Equal("机变", last.Content);
        Assert.Equal(166, last.Tag);
        Assert.All(panel.CodexSegment.Items.Cast<ListBoxItem>(), item => Assert.Null(item.FocusVisualStyle));
        panel.CodexSegment.SelectedIndex = 4;
        Pump();
        view = Assert.IsType<ReferenceCatalogueView>(panel.ReferenceHost.Content);
        Assert.Equal("敌人轮选 135", view.EnemySegment.Content);
        Assert.Equal("联合增益 31", view.TacticSegment.Content);
        Assert.Equal(0, view.DecisionSegment.SelectedIndex);
        Assert.Equal(135, view.Entries.Items.Count);
        Assert.True(view.DecisionSegment.ActualWidth < view.SearchBox.ActualWidth);
        Capture((Border)panel.CodexSegment.Parent, "tabs");
        Toggle("1", "2", "1场", "每场", "完美");
        Assert.Equal(14, view.Entries.Items.Count);
        Capture(view, "enemy");
        AssertFilterLine("1场", "完美");
        Toggle("击杀");
        Assert.Equal(49, view.Entries.Items.Count);
        Reset(135);
        Hover();
        view.DecisionSegment.SelectedIndex = 1;
        Pump();
        Assert.False(view.DetailsOpen);
        Assert.Contains("联合增益", view.SearchHint.Text);
        Assert.Equal(31, view.Entries.Items.Count);
        Assert.All(Descendants<ListBoxItem>(view.Entries), item => Assert.Null(item.FocusVisualStyle));
        Assert.Null(FirstRow().FocusVisualStyle);
        var summary = Descendants<TextBlock>(FirstRow()).Single(b => b.Text == tactics[0].Summary);
        Assert.Equal(FontWeights.Normal, summary.FontWeight);
        var probe = new TextBlock { FontFamily = summary.FontFamily, FontSize = summary.FontSize };
        foreach (var tactic in tactics)
        {
            probe.Text = tactic.Summary;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(probe.DesiredSize.Width <= summary.ActualWidth, tactic.Summary);
        }
        Capture(view, "tactics");
        Hover();
        Assert.False(view.AidSection.IsVisible);
        var description = Descendants<TextBlock>(view.TacticDetails).Single(b => TooltipText.GetText(b) != null);
        Assert.Equal(FontWeights.Normal, description.FontWeight);
        Assert.Contains(description.Inlines.OfType<Run>(), r => r.Text == "【阿戈尔】" && r.FontWeight == FontWeights.Bold);
        Assert.Contains(description.Inlines.OfType<Run>(), r => r.Text == "+15" && r.FontWeight == FontWeights.Bold);
        Capture(view.DetailsCard, "oath");
        view.CloseDetails();
        Toggle("补给", "战斗", "全队共享");
        Assert.Equal(8, view.Entries.Items.Count);
        Capture(view, "shared");
        AssertFilterLine("盟誓", "全队共享");
        Reset(31);
        Toggle("驰援");
        Assert.Equal(10, view.Entries.Items.Count);
        Capture(view, "aid-list");
        view.SearchBox.Text = "炎";
        Pump();
        Assert.Single(view.Entries.Items);
        tracking.DetectedTerminalLevel = 3;
        Hover();
        Assert.Equal("炎", Assert.Single(Descendants<CovenantIcon>(view.TacticDetails), icon => icon.IsVisible).Covenant);
        Assert.Equal("当前 3 本可随机 · 4 人", view.AidHeading.Text);
        Capture(view.DetailsCard, "aid3");
        tracking.DetectedTerminalLevel = 5;
        Pump();
        Assert.Contains(chosen, view.AidOperators.Items.Cast<Operator>());
        Assert.Equal("当前 5 本可随机 · 9 人", view.AidHeading.Text);
        var portraits = Descendants<Avatar>(view.AidOperators).ToArray();
        Assert.Equal(9, portraits.Length);
        Assert.All(portraits, a => Assert.Equal(new CornerRadius(0), a.CornerRadius));
        Capture(view.DetailsCard, "aid5");
        FirstRow().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("已固定", view.PinnedLabel.Text);
        bans.SetBans([chosen.Name]);
        Pump();
        Assert.DoesNotContain(chosen, view.AidOperators.Items.Cast<Operator>());
        Assert.Same(chosen, Assert.Single(view.BannedAidOperators.Items.Cast<Operator>()));
        tracking.IsTerminalLevelRestored = true;
        Pump();
        Assert.Equal("全部可选 · 10 人", view.AidHeading.Text);
        CheckAidTiles(view, theme, night);
        Capture(view.DetailsCard, "aid-banned");
        tracking.ManualTerminalLevel = 1;
        Pump();
        Assert.Equal("当前 1 本可随机 · 1 人", view.AidHeading.Text);
        view.DecisionSegment.SelectedIndex = 0;
        Pump();
        Assert.False(view.DetailsOpen);
        Assert.Equal(135, view.Entries.Items.Count);
        Assert.False(view.ResetFilters.IsVisible);
        panel.Close();

        void AssertFilterLine(string start, string end)
        {
            var chips = Descendants<ToggleButton>(view.FilterRows).ToDictionary(b => (string)b.Content);
            double Top(string label) => chips[label].TranslatePoint(new Point(), view.FilterBar).Y;
            if (width >= 340) Assert.Equal(Top(start), Top(end), 1);
            else Assert.True(Top(start) < Top(end));
        }
    }, $"codex-decisions-{theme}-{night}");

    private static void CheckAidTiles(ReferenceCatalogueView view, GameShopTheme theme, bool night)
    {
        var root = view.DetailsCard;
        UiVisualAssertions.EnsureVisibleForContrast(view.AidSection, view.DetailsBody);
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var ratios = new Dictionary<string, double>();
        foreach (var items in new[] { view.AidOperators, view.BannedAidOperators })
        {
            bool banned = items == view.BannedAidOperators;
            var panel = Assert.Single(Descendants<WrapPanel>(items));
            Assert.Equal(260, panel.ActualWidth);
            var portraits = Descendants<Avatar>(items).ToArray();
            Assert.Equal(items.Items.Count, portraits.Length);
            for (int i = 0; i < portraits.Length; i++)
            {
                var face = portraits[i];
                var op = Assert.IsType<Operator>(face.DataContext);
                var slot = Assert.IsType<Grid>(face.Parent);
                Assert.Equal(new Size(34, 34), slot.RenderSize);
                Assert.Equal(slot.RenderSize, face.RenderSize);
                Assert.Equal(banned ? 0.45 : 1, face.Opacity);
                Assert.Equal(9 + i % 5 * 52, face.TranslatePoint(default, panel).X, 0.1);
                var tier = Assert.Single(slot.Children.OfType<Border>(), b => b.Name != "BanMark");
                Assert.Equal(new Vector(), VisualTreeHelper.GetOffset(face));
                Assert.Equal(new Vector(), VisualTreeHelper.GetOffset(tier));
                Assert.Equal(13, tier.ActualHeight);
                Assert.InRange(tier.ActualWidth, 14, face.ActualWidth);
                Assert.False(tier.IsHitTestVisible);
                Assert.Equal(new CornerRadius(0), tier.CornerRadius);
                Assert.Same(view.FindResource("TierAvatarBackgroundBrush"), tier.Background);
                var label = Assert.IsType<TextBlock>(tier.Child);
                Assert.Equal("ⅠⅡⅢⅣⅤⅥ"[op.Tier - 1].ToString(), label.Text);
                Assert.Same(view.FindResource("TierAvatarText"), label.Style);
                Assert.Same(view.FindResource($"TierAvatar{op.Tier}Brush"), label.Foreground);
                UiVisualAssertions.VerifyContrast(ratios, $"tier-{op.Tier}", image, tier, root, label.Foreground, new(1, 1));
                var mark = Assert.Single(slot.Children.OfType<Border>(), b => b.Name == "BanMark");
                Assert.Equal(banned, mark.IsVisible);
                if (!banned) continue;
                var offset = VisualTreeHelper.GetOffset(mark);
                Assert.Equal(0, offset.X);
                Assert.Equal(face.ActualHeight, offset.Y + mark.ActualHeight, 6);
                Assert.True(offset.Y >= tier.ActualHeight);
                var text = Assert.IsType<TextBlock>(mark.Child);
                Assert.Equal("已禁", text.Text);
                UiVisualAssertions.VerifyContrast(ratios, "ban", image, mark, root, text.Foreground, new(1, 5));
            }
        }
        UiVisualAssertions.VerifyContrast(ratios, "heading", image, view.AidHeading, root, view.AidHeading.Foreground, new(-2, 2));
        File.WriteAllText(Path.Combine(TestOutput.Directory, $"contrast-aid-{theme}-{night}.json"),
            System.Text.Json.JsonSerializer.Serialize(ratios));
    }
}
