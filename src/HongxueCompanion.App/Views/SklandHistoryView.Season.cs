using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView
{
    private sealed record Preference(IconEntry Icon, string Games, string Metric, SklandHistoryRecord Best, bool IsCovenant,
        int? Rate = null, bool HasSpecialBadge = false, bool IsMaster = false)
    {
        public bool HighRate => Rate >= 50;
    }
    private sealed record BondChoice(string Id, string Label, string Glyph);
    private sealed record CareerBadge(string Name, string? IconPath, string? Description, bool IsMaster);

    private CareerBadge[] careerBadges = [];
    private (string? Account, string? Season) badgeScope;
    private bool badgesExpanded;
    private int badgesPerRow = 8;

    private void RefreshCareer()
    {
        var scope = (archiveAccount, SeasonFilter.SelectedValue as string);
        if (scope != badgeScope)
        {
            badgeScope = scope;
            badgesExpanded = false;
        }
        var name = profile?.Nickname ?? credential?.Role.Nickname;
        Nickname.Text = !string.IsNullOrWhiteSpace(name) ? name : archiveAccount != null ? "本地战绩账号" : "森空岛账号";
        if (SeasonFilter.SelectedValue is not string id || !careers.TryGetValue(id, out var career))
        {
            CareerProfile.Text = "";
            CareerPanel.Visibility = Visibility.Collapsed;
            return;
        }

        static string Count(int? value) => value?.ToString() ?? "—";
        static void Progress(TextBlock text, ProgressBar bar, SklandProgress value)
        {
            text.Text = $"{Count(value.Current)} / {Count(value.Count)}";
            bar.Value = value.Percent ?? 0;
            bar.ToolTip = value.Percent is { } percent ? $"{percent:0.#}%" : null;
        }

        CareerPanel.Visibility = Visibility.Visible;
        var server = career.Server.Length == 0 ? credential?.Role.Server : career.Server;
        var level = career.Level == null ? "" : $"Lv.{career.Level}";
        CareerProfile.Text = string.Join(" · ", new[] { level, server }.Where(s => !string.IsNullOrWhiteSpace(s)));
        CareerTrophy.Text = $"奖杯 {Count(career.TotalTrophyCnt)}";
        CareerSingleWins.Text = Count(career.SingleWins);
        CareerSingleWins.ToolTip = $"单人共 {Count(career.SingleGames)} 局";
        CareerSingleHard.Text = $"高难 {Count(career.SingleHardWins)}";
        CareerMultiWins.Text = Count(career.MultiWins);
        CareerMultiWins.ToolTip = $"多人共 {Count(career.MultiGames)} 局";
        CareerMultiHard.Text = $"高难 {Count(career.MultiHardWins)}";
        CareerLikes.Text = Count(career.TotalBeLikeCnt);
        CareerLevel.Text = level.Length == 0 ? "—" : level;
        CareerTitles.Text = Count(career.NormalTitles + career.SpecialTitles);
        CareerSpecial.Text = $"特殊 {Count(career.SpecialTitles)}";
        Progress(MedalText, MedalProgress, career.Medals);
        Progress(BpText, BpProgress, career.Bp);
        careerBadges = (career.SpecialStrategyIds ?? []).Union(career.MasterStrategyIds ?? []).Select(strategyId =>
        {
            var strategy = service!.FindStrategy(strategyId);
            return new CareerBadge(strategy?.Name ?? strategyId, strategy?.IconPath, strategy?.Description, career.IsMaster(strategyId));
        }).ToArray();
        CareerBadgeTitle.Text = $"特殊策略标识 · {careerBadges.Length}";
        var masters = careerBadges.Count(b => b.IsMaster);
        CareerMasterCount.Text = masters > 0 ? $" · 含 {masters} 镀层" : "";
        CareerBadgePanel.Visibility = careerBadges.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCareerBadges();
    }

    private IEnumerable<SklandHistoryRecord> SeasonRecords() =>
        records.Where(row => SklandSeasonStatistics.Season(row) == (string)SeasonFilter.SelectedValue);

    private void OnReport(object sender, RoutedEventArgs e)
    {
        if (SeasonFilter.SelectedItem is not HistoryChoice season) return;
        var seasonRows = SeasonRecords().ToArray();
        var career = careers.GetValueOrDefault(season.Id);
        var report = SklandReport.Create(seasonRows, career, service!, bosses());
        var window = new SklandReportWindow(Nickname.Text, DoctorAvatar.Source, CareerProfile.Text, season.Label,
            career, report, seasonRows) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void RefreshSeason()
    {
        RefreshCareer();
        var activity = SklandActivityHeatmap.Create(SeasonRecords(), 14, DateTime.Today);
        ActivityPeriod.Text = $"近 14 周 · {activity.TotalGames} 局";
        ActivitySummary.Text = $"最长连续 {activity.LongestStreak} 天 · 活跃 {activity.ActiveDays} 天";
        ActivityGrid.SetData(activity);
        var totals = SklandSeasonStatistics.Totals(scoped);
        Games.Text = totals.Games.ToString();
        HiddenKills.Text = $"隐秘 {totals.Hidden}";
        BossKills.Text = (totals.Hidden + totals.Ordinary).ToString();
        Completion.Text = $"{totals.Rate}%";
        Hours.Text = totals.Duration.TotalHours >= 1 ? ((long)totals.Duration.TotalHours).ToString() : "";
        HoursUnit.Text = Hours.Text.Length == 0 ? "" : " 时 ";
        Minutes.Text = totals.Duration.Minutes.ToString();
        var difficulties = scoped.ToLookup(SklandSeasonStatistics.Difficulty);
        Distribution.ItemsSource = SklandSeasonStatistics.Multi.Concat(SklandSeasonStatistics.Solo).Select(label =>
        {
            var t = SklandSeasonStatistics.Totals(difficulties[label]);
            return new { Label = label, Group = label == SklandSeasonStatistics.Multi[0] ? "联合模拟" :
                label == SklandSeasonStatistics.Solo[0] ? "个人模拟" : "", t.Rate,
                HighRate = t.Rate >= 50, Summary = $"{t.Games}场 · 普{t.Ordinary} 隐{t.Hidden}" };
        }).ToArray();
        RefreshStrategies();
        RefreshBonds();
        RefreshOperators();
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

    private void RefreshStrategies()
    {
        var career = SeasonFilter.SelectedValue is string id ? careers.GetValueOrDefault(id) : null;
        Strategies.ItemsSource = SklandSeasonStatistics.Strategies(scoped, StrategyOrder.SelectedIndex == 1).Select(p =>
        {
            var strategy = service!.FindStrategy(p.Id);
            var rate = (int)Math.Round(100d * p.Completed / p.Games, MidpointRounding.AwayFromZero);
            return new Preference(new(strategy?.Name ?? p.Best.Names?.Strategies.GetValueOrDefault(p.Id) ?? p.Id, strategy?.IconPath, strategy), $"{p.Games} 场",
                $"胜率 {rate}%", p.Best, false, rate, career?.HasSpecialBadge(p.Id) == true, career?.IsMaster(p.Id) == true);
        }).ToArray();
        StrategyHint.Text = Strategies.HasItems ? "" : "暂无策略记录";
    }

    private void RefreshBonds()
    {
        Bonds.ItemsSource = SklandSeasonStatistics.Covenants(scoped, BondOrder.SelectedIndex == 1).Select(p =>
        {
            var name = service!.CovenantName(p.Best, p.Id);
            return new Preference(new(name, null),
                $"{p.Games} 场", $"最高 {p.Layer}", p.Best, true);
        }).ToArray();
        BondHint.Text = Bonds.HasItems ? "" : "暂无盟约记录";
    }

    private void RefreshOperators()
    {
        Operators.ItemsSource = SklandSeasonStatistics.Operators(scoped, OperatorOrder.SelectedIndex == 1).Select(p =>
        {
            var op = service!.FindOperator(p.Record, p.Id);
            return new { Icon = new IconEntry(op?.Name ?? p.Name, op?.IconPath), Games = $"{p.Games} 场",
                Pick = $"出场 {p.PickRate}%", Win = $"胜率 {p.WinRate}%", HighRate = p.WinRate >= 50 };
        }).ToArray();
        OperatorHint.Text = Operators.HasItems ? "" : "暂无干员记录";
    }

    private void OnCareerBadgeLayout(object sender, RoutedEventArgs e)
    {
        const double tile = Controls.AvatarSizes.Lg;
        var gap = -CareerBadges.Margin.Right;
        var width = CareerBadgePanel.ActualWidth;
        var perRow = width > 0 ? Math.Max(1, (int)Math.Floor((width + gap) / (tile + gap))) : 8;
        if (badgesPerRow == perRow) return;
        badgesPerRow = perRow;
        UpdateCareerBadges();
    }

    private void OnCareerBadges(object sender, RoutedEventArgs e)
    {
        badgesExpanded = !badgesExpanded;
        UpdateCareerBadges();
    }

    private void UpdateCareerBadges()
    {
        var overflow = careerBadges.Length > badgesPerRow;
        CareerBadgeButton.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        CareerBadgeButton.Content = badgesExpanded ? "收起 ▴" : "展开 ▾";
        CareerBadges.ItemsSource = overflow && !badgesExpanded ? careerBadges[..badgesPerRow] : careerBadges;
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
