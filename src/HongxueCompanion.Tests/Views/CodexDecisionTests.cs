using System.Windows;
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
                var actual = ReferenceCatalogueView.AidMembers(covenant, level, [.. defaults, .. extras], name => name == banned.Name);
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
    [InlineData(GameShopTheme.Terminal, true, 340)]
    public Task FiltersAndDetails(GameShopTheme theme, bool night, int width) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var output = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "codex-decisions")).FullName;
        void Capture(FrameworkElement element, string state)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * 1.5),
                (int)Math.Ceiling(element.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, $"{theme}-{night}-{state}.png"));
            encoder.Save(file);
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
        Capture(view.DetailsCard, "aid5");
        FirstRow().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("已固定", view.PinnedLabel.Text);
        bans.SetBans([chosen.Name]);
        Pump();
        Assert.DoesNotContain(chosen, view.AidOperators.Items.Cast<Operator>());
        tracking.IsTerminalLevelRestored = true;
        Pump();
        Assert.Equal("全部可选 · 10 人", view.AidHeading.Text);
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
}
