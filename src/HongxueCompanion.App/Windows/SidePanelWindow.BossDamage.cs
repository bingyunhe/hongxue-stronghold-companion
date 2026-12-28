using System.Windows;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    private BossDamageReport? liveReport;
    private bool liveCombat, bannerExpanded;
    private long bossGeneration;

    internal void UpdateBossDamage(PassiveMatchSnapshot snapshot)
    {
        var stage = snapshot.Round.Value;
        BossDamageReport? report = null;
        if (snapshot.Round.Freshness == DataFreshness.Complete && stage != null)
        {
            report = snapshot.BossDamage.GetValueOrDefault(stage.Round);
            if (report == null && stage.Phase is 3 or 102)
                report = snapshot.BossDamage.GetValueOrDefault(stage.Round - 1);
        }
        if (report == null)
        {
            if (liveReport != null) LiveBossDamage.Reset();
            liveReport = null;
            BossBanner.Visibility = Visibility.Collapsed;
            return;
        }
        bool active = stage!.Round == report.Round && stage.Phase is 4 or 6 or 104 or 7 or 8;
        bool changed = bossGeneration != snapshot.MatchGeneration || liveReport?.Round != report.Round || liveCombat != active;
        if (!changed && ReferenceEquals(report, liveReport)) return;
        if (changed)
        {
            if (bossGeneration != snapshot.MatchGeneration) LiveBossDamage.Reset();
            bossGeneration = snapshot.MatchGeneration;
            liveCombat = active;
            bannerExpanded = active;
            BossScroll.ScrollToTop();
        }
        liveReport = report;
        BossBanner.Visibility = Visibility.Visible;
        RenderBossBanner();
    }

    private void OnToggleBossBanner(object sender, RoutedEventArgs e)
    {
        bannerExpanded = !bannerExpanded;
        RenderBossBanner();
    }

    private void RenderBossBanner()
    {
        if (liveReport is not { } report) return;
        ToggleBossBanner.Content = bannerExpanded ? "收起" : "展开";
        BossScroll.Visibility = bannerExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (bannerExpanded)
        {
            BossHeadline.Text = $"R{report.Round} {report.BossName} · {report.Remaining}";
            LiveBossDamage.Show(report);
            return;
        }
        var best = report.Units.FirstOrDefault(u => !u.IsEnvironment && u.Damage > 0);
        string high = best == null ? "" : $" · 最高 {best.Name} {BossDamageReport.Share(best.Damage, report.MaxHp)}";
        BossHeadline.Text = $"R{report.Round} {report.Remaining} · 我方 {report.OwnShare}{high}";
    }
}
