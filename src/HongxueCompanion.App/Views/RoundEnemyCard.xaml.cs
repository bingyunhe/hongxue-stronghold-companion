using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class RoundEnemyCard : UserControl
{
    public RoundEnemyCard() => InitializeComponent();

    internal void ShowRound(int? round, bool preview, string category, GarrisonRoundRouteMatch? match, RoundEnemyInfo? enemies)
    {
        bool routes = match?.Routes.Any(r => r.Enemies.Count > 0) == true;
        bool ranges = routes && (match!.GateTotals.Values.Any(c => c.Min != c.Max) ||
            match.Routes.Any(r => r.Enemies.Values.Any(c => c.Min != c.Max)));
        RouteDetails.Visibility = routes ? Visibility.Visible : Visibility.Collapsed;
        RangeHint.Visibility = ranges ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Visibility = !preview && !routes ? Visibility.Visible : Visibility.Collapsed;
        PreviewFallback.Visibility = preview && !routes ? Visibility.Visible : Visibility.Collapsed;
        ReadButton.Visibility = ClearButton.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        if (!preview)
        {
            TitleText.Text = round.HasValue ? $"本回合敌人 · 第 {round} 回合" : "本回合敌人";
            return;
        }

        if (ranges || match?.Status == GarrisonRouteStatus.Candidates)
            category = category.Length > 0 ? category + " · 候选" : "候选";
        TitleText.Text = $"第 {round} 回合预览敌人" + (category.Length > 0 ? $"（{category}）" : "");
        if (!routes)
        {
            var names = enemies == null ? "" : string.Join("、", enemies.RouteNames.Concat(enemies.Bounties));
            PreviewFallback.Text = names.Length > 0 ? names : "暂无该回合的敌人名单";
        }
    }
}
