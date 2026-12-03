using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView
{
    private sealed record Preference(IconEntry Icon, string Games, string Metric, SklandHistoryRecord Best, bool IsCovenant);
    private sealed record BondChoice(string Id, string Label, string Glyph);

    private void RefreshSeason()
    {
        var totals = SklandSeasonStatistics.Totals(scoped);
        Games.Text = totals.Games.ToString();
        HiddenKills.Text = $"隐秘 {totals.Hidden}";
        BossKills.Text = (totals.Hidden + totals.Ordinary).ToString();
        Completion.Text = $"{totals.Rate}%";
        GameTime.Text = SklandSeasonStatistics.FormatDuration(totals.Duration);
        var difficulties = scoped.ToLookup(SklandSeasonStatistics.Difficulty);
        Distribution.ItemsSource = SklandSeasonStatistics.Multi.Concat(SklandSeasonStatistics.Solo).Select(label =>
        {
            var t = SklandSeasonStatistics.Totals(difficulties[label]);
            return new { Label = label, Group = label == SklandSeasonStatistics.Multi[0] ? "联合模拟" :
                label == SklandSeasonStatistics.Solo[0] ? "个人模拟" : "", t.Rate,
                Summary = $"隐秘 {t.Hidden} · 普通 {t.Ordinary} · {t.Games} 场 · {t.Rate}%" };
        }).ToArray();
        Strategies.ItemsSource = SklandSeasonStatistics.Strategies(scoped).Select(p =>
        {
            var strategy = service!.FindStrategy(p.Id);
            return new Preference(new(strategy?.Name ?? p.Id, strategy?.IconPath, strategy), $"{p.Games} 场",
                $"胜率 {Math.Round(100d * p.Completed / p.Games, MidpointRounding.AwayFromZero)}%", p.Best, false);
        }).ToArray();
        Bonds.ItemsSource = SklandSeasonStatistics.Covenants(scoped).Select(p =>
        {
            var name = service!.CovenantName(p.Best, p.Id);
            return new Preference(new(name, null, covenants().FirstOrDefault(c => c.Name == name)),
                $"{p.Games} 场", $"最高 {p.Layer} ›", p.Best, true);
        }).ToArray();
        StrategyHint.Text = Strategies.HasItems ? "" : "暂无策略记录";
        BondHint.Text = Bonds.HasItems ? "" : "暂无盟约记录";
        var choices = difficulties.OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new HistoryChoice(g.Key, $"{g.Key}（{g.Count()} 场）")).ToArray();
        if (!choices.Any(d => d.Id == chartDifficulty))
            chartDifficulty = choices.FirstOrDefault(d => difficulties[d.Id].Any(r => r.PlayedAt.HasValue && r.Covenants.Length > 0))?.Id
                ?? choices.FirstOrDefault()?.Id ?? "";
        ChartDifficulty.ItemsSource = choices;
        ChartDifficulty.SelectedValue = chartDifficulty;
        RefreshChartBonds();
        if (!ChartBond.Items.Cast<BondChoice>().Any(b => b.Id == chartBond)) chartBond = "";
        LayerPopup.IsOpen = false;
        DrawChart();
    }

    private void OnDistribution(object sender, RoutedEventArgs e) =>
        DistributionPanel.Visibility = DistributionPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;

    private void OnBestMatch(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        OpenMatch(button, ((Preference)button.DataContext).Best);
    }

    private void OnChartFilter(object sender, RoutedEventArgs e)
    {
        ChartDifficulty.SelectedValue = chartDifficulty;
        ChartBond.SelectedValue = chartBond;
        LayerPopup.IsOpen = true;
    }

    private void OnChartDifficulty(object sender, SelectionChangedEventArgs e) => RefreshChartBonds();

    private void RefreshChartBonds()
    {
        var difficulty = ChartDifficulty.SelectedValue as string;
        List<BondChoice> choices = [new("", "全部", "")];
        choices.AddRange(scoped.Where(r => SklandSeasonStatistics.Difficulty(r) == difficulty)
            .SelectMany(r => r.Covenants.Select(c => (c.Id, Name: service!.CovenantName(r, c.Id))))
            .DistinctBy(b => b.Id).OrderBy(b => b.Name).Select(b => new BondChoice(b.Id, b.Name, b.Name)));
        ChartBond.ItemsSource = choices;
        ChartBond.SelectedIndex = 0;
    }

    private void OnApplyChart(object sender, RoutedEventArgs e)
    {
        chartDifficulty = (string)ChartDifficulty.SelectedValue;
        chartBond = (string)ChartBond.SelectedValue;
        LayerPopup.IsOpen = false;
        DrawChart();
        ChartFilter.BringIntoView();
    }

    private void DrawChart()
    {
        var points = SklandSeasonStatistics.Layers(scoped, chartDifficulty, chartBond);
        var bond = ChartBond.Items.Cast<BondChoice>().FirstOrDefault(c => c.Id == chartBond);
        ChartFilter.Content = chartDifficulty.Length == 0 ? "叠层筛选" : chartDifficulty + (chartBond == "" ? "" : " · " + bond?.Label);
        ChartFilter.IsEnabled = ChartDifficulty.HasItems;
        Chart.Visibility = points.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Chart.SetPoints(points, p => service!.CovenantName(p.Record, p.Covenant.Id));
        ChartHint.Text = points.Length == 0 ? "当前条件下暂无可绘制的叠层记录。" : "";
    }
}
