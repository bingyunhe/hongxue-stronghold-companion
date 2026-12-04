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
            return new Preference(new(name, null),
                $"{p.Games} 场", $"最高 {p.Layer} ›", p.Best, true);
        }).ToArray();
        StrategyHint.Text = Strategies.HasItems ? "" : "暂无策略记录";
        BondHint.Text = Bonds.HasItems ? "" : "暂无盟约记录";
        var choices = difficulties.OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new HistoryChoice(g.Key, $"{g.Key}（{g.Count()} 场）")).ToArray();
        defaultChartDifficulty = choices.FirstOrDefault(d => difficulties[d.Id].Any(r => r.PlayedAt.HasValue && r.Covenants.Any(c => c.IsStacking)))?.Id
            ?? choices.FirstOrDefault()?.Id ?? "";
        var selectedDifficulty = ChartDifficulty.SelectedValue as string;
        var selectedBond = ChartBond.SelectedValue as string ?? "";
        ChartDifficulty.ItemsSource = choices;
        LayerPopup.IsOpen = false;
        SetChartFilters(choices.Any(d => d.Id == selectedDifficulty) ? selectedDifficulty! : defaultChartDifficulty, selectedBond);
    }

    private void OnDistribution(object sender, RoutedEventArgs e) =>
        DistributionPanel.Visibility = DistributionPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;

    private void OnChartFilter(object sender, RoutedEventArgs e) => LayerPopup.IsOpen = true;

    private void OnChartDifficulty(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingChartFilters && ChartDifficulty.SelectedValue is string difficulty)
            SetChartFilters(difficulty, "");
    }

    private void OnChartBond(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingChartFilters && ChartBond.SelectedValue is string) DrawChart();
    }

    private void OnResetChart(object sender, RoutedEventArgs e) => SetChartFilters(defaultChartDifficulty, "");

    private void SetChartFilters(string difficulty, string bond)
    {
        List<BondChoice> choices = [new("", "全部", "")];
        choices.AddRange(scoped.Where(r => SklandSeasonStatistics.Difficulty(r) == difficulty)
            .SelectMany(r => r.Covenants.Where(c => c.IsStacking).Select(c => (c.Id, Name: service!.CovenantName(r, c.Id))))
            .DistinctBy(b => b.Id).OrderBy(b => b.Name).Select(b => new BondChoice(b.Id, b.Name, b.Name)));
        updatingChartFilters = true;
        ChartDifficulty.SelectedValue = difficulty;
        ChartBond.ItemsSource = choices;
        ChartBond.SelectedValue = choices.Any(c => c.Id == bond) ? bond : "";
        updatingChartFilters = false;
        DrawChart();
    }

    private void DrawChart()
    {
        var chartDifficulty = ChartDifficulty.SelectedValue as string ?? "";
        var chartBond = (BondChoice)ChartBond.SelectedItem;
        var points = SklandSeasonStatistics.Layers(scoped, chartDifficulty, chartBond.Id);
        var label = chartDifficulty.Length == 0 ? "叠层筛选" : chartDifficulty;
        ChartFilter.Content = (chartBond.Id == "" ? label : $"{label} · {chartBond.Label}") + " ▾";
        ChartFilter.IsEnabled = ChartDifficulty.HasItems;
        ResetChart.IsEnabled = chartDifficulty != defaultChartDifficulty || chartBond.Id != "";
        Chart.Visibility = points.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Chart.SetPoints(points, p => service!.CovenantName(p.Record, p.Covenant.Id));
        ChartHint.Text = points.Length == 0 ? "当前条件下暂无可绘制的叠层记录。" : "";
    }
}
