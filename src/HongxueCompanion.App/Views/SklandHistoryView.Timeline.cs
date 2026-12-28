using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView
{
    internal LocalRunTimelineStore? TimelineStore { get; set; }
    internal PassiveCaptureCoordinator? TimelineCapture { get; set; }
    private Dictionary<string, RunTimeline> timelines = [];

    private static bool IsLocal(SklandHistoryRecord record) => record.Id.StartsWith("local-", StringComparison.Ordinal);

    private void ReadTimelines()
    {
        if (TimelineStore == null || service == null) return;
        try
        {
            if (TimelineCapture != null) TimelineCapture.ReconcileHistory(records, service);
            else TimelineStore.PromoteMatchingDraft(records, service);
            timelines = LocalRunTimelineStore.Associate(TimelineStore.Read(), records, service);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            timelines = [];
            AppLogger.Warn("Timeline", $"读取本地复盘失败：{ex.Message}");
            SetStatus("无法读取本地复盘数据。");
        }
    }

    internal void RefreshLocalRuns()
    {
        if (service == null || SeasonFilter.SelectedValue == null) return;
        ReadTimelines();
        ApplyRecordFilters(true);
    }

    private void OnDetailTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != DetailTabs) return;
        bool replay = DetailTabs.SelectedIndex == 1;
        TimelinePanel.Visibility = replay ? Visibility.Visible : Visibility.Collapsed;
        OverviewPanel.Visibility = replay ? Visibility.Collapsed : Visibility.Visible;
        DetailsScroll.ScrollToTop();
    }

    private void RenderTimeline(SklandHistoryRecord record, bool opening = false)
    {
        TimelinePanel.Children.Clear();
        LocalOverview.Children.Clear();
        OfficialBossOverview.Children.Clear();
        bool local = IsLocal(record);
        if (!timelines.TryGetValue(record.Id, out var run))
        {
            DetailTabs.SelectedIndex = 0;
            DetailTabs.Visibility = Visibility.Collapsed;
            return;
        }
        ReplayTab.Content = $"逐回合复盘 ({run.Rounds.Length})";
        DetailTabs.Visibility = Visibility.Visible;
        if (opening) DetailTabs.SelectedIndex = local ? 1 : 0;
        var reports = run.Rounds.Select(r => r.BossDamage).OfType<BossDamageReport>().OrderBy(r => r.Round).ToArray();
        if (!local && reports.Length > 0) OfficialBossOverview.Children.Add(BossOverview(reports));
        if (local)
        {
            var last = run.Rounds.Last(r => r.Locked);
            var summary = new StackPanel();
            summary.Children.Add(Label($"{run.Start.LocalDateTime:yyyy-MM-dd HH:mm} · {run.Mode}", bold: true));
            summary.Children.Add(Label(string.Join(" · ", new[] { run.Boss, run.HiddenBoss }.Where(s => s.Length > 0)), "TextSecondaryBrush"));
            if (reports.Length > 0)
            {
                LocalOverview.Children.Add(new Border { Style = (Style)FindResource("HistoryCard"), Child = summary });
                LocalOverview.Children.Add(BossOverview(reports));
                summary = new StackPanel();
            }
            AddFormation(summary, run, last, record, $"R{last.Round} 开战站位与路线");
            LocalOverview.Children.Add(new Border { Style = (Style)FindResource("HistoryCard"), Child = summary });
        }
        TimelinePanel.Children.Add(RunSummary(run));
        TimelinePanel.Children.Add(MarkedTitle("逐回合复盘"));
        foreach (var round in run.Rounds)
        {
            var card = new Expander { Style = (Style)FindResource("MemberFold"),
                Header = RoundHeader(round), Margin = new Thickness(0, 0, 0, 5) };
            card.Expanded += (_, _) => card.Content ??= RoundDetails(run, round, record);
            TimelinePanel.Children.Add(card);
        }
    }

    private Border BossOverview(BossDamageReport[] reports)
    {
        var title = MarkedTitle("首领伤害统计");
        var damage = new BossDamagePanel();
        damage.Show(reports[^1]);
        if (reports.Length == 2)
        {
            var tabs = BossDamagePanel.Selector($"R{reports[0].Round} 常规",
                reports[1].Round == 15 ? "R15 隐藏" : $"R{reports[1].Round} 常规");
            tabs.SelectedIndex = 1;
            tabs.SelectionChanged += (_, _) =>
            {
                if (tabs.SelectedIndex >= 0) damage.Show(reports[tabs.SelectedIndex]);
            };
            DockPanel.SetDock(tabs, Dock.Right);
            title.Children.Insert(0, tabs);
        }
        return new Border { Style = (Style)FindResource("HistoryCard"),
            Child = new StackPanel { Children = { title, damage } } };
    }

    private Border RunSummary(RunTimeline run)
    {
        var metrics = new UniformGrid { Columns = 3, Rows = 2 };
        Metric("最终生命", run.FinalHp?.ToString() ?? "—", run.FinalHp.HasValue ? $"总掉血 {run.TotalDamage}" : "");
        Metric("终本等级", run.FinalLevel is int level ? $"Lv.{level}" : "—", run.PeakRound is int peak ? $"R{peak} 达最高本" : "");
        Metric("休整 APM", $"{run.Apm:0.#}", $"有效 {run.Rounds.Sum(r => r.ActiveMs) / 1000d:0.#} 秒");
        Metric("总获取", $"+{run.Gain}");
        Metric("总消费", $"-{run.Spend}");
        Metric("总操作", $"{run.Operations}");
        var summary = new StackPanel { Children = { metrics } };
        if (run.Bans != null || run.Diy != null)
        {
            var bans = run.Bans ?? [];
            var diy = run.Diy ?? [];
            string first = string.Join("、", bans.Take(2)) + (bans.Length > 2 ? "…" : "");
            string selected = diy.Length == 0 ? "" : $" · 自选 {diy.Length} 人";
            var environment = Label($"开局环境   禁用 {bans.Length} 项 {first}{selected}", "TextSecondaryBrush", 11);
            environment.TextWrapping = TextWrapping.NoWrap;
            environment.TextTrimming = TextTrimming.CharacterEllipsis;
            environment.ToolTip = new TextBlock { MaxWidth = 260, TextWrapping = TextWrapping.Wrap,
                Text = "禁用盟约　" + (bans.Length == 0 ? "无" : string.Join("、", bans)) +
                    (diy.Length == 0 ? "" : "\n自选干员　" + string.Join("、", diy)) };
            var strip = new Border { Child = environment, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(3, 4, 3, 0) };
            strip.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            summary.Children.Add(strip);
        }
        return new Border { Style = (Style)FindResource("HistoryCard"), Child = summary, Padding = new Thickness(7, 5, 7, 6),
            Margin = new Thickness(0), ToolTip = "按休整期连续操作估算。按每段首末操作间隔计时，每段至少 1 秒，间隔超过 10 秒重新计时。获取和消费均达 20 金币标记倒转。" };

        void Metric(string title, string value, string caption = "")
        {
            var cell = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(Label(title, "TextSecondaryBrush", 11));
            cell.Children.Add(Label(value, "AccentBrush", 15, true));
            if (caption.Length > 0) cell.Children.Add(Label(caption, "TextSecondaryBrush", 10));
            TextBlock.SetTextAlignment(cell, TextAlignment.Center);
            metrics.Children.Add(cell);
        }
    }

    private StackPanel RoundHeader(RunRound round)
    {
        var main = new StackPanel { Orientation = Orientation.Horizontal };
        main.Children.Add(Pill($"R{round.Round}"));
        if (round.Level is int level)
            main.Children.Add(round.Upgraded ? Pill($"升本 Lv.{level}") : Pill($"Lv.{level}", "TextSecondaryBrush", "CardBackgroundBrush"));
        if (round.Hp.HasValue || round.HpCost.HasValue)
        {
            string health = round.Hp.HasValue ? $"生命 {round.Hp}" : $"扣血 {round.HpCost}";
            if (round.Hp.HasValue && round.HpDelta is int delta && delta != 0 && (round.Round != 1 || delta < 0))
                health += $"（{delta:+0;-0}）";
            if (round.Hp.HasValue && round.Damage > 0 && round.HpDelta != -round.Damage)
                health += $" · 扣 {round.Damage}";
            main.Children.Add(round.Damage > 0 ? Pill(health, "DangerBrush", "DangerTintBrush")
                : Pill(health, "TextPrimaryBrush", "CardBackgroundBrush"));
        }
        if (round.BossDamage is { } damage)
            main.Children.Add(Pill(damage.Solo ? damage.Remaining : $"我方 {damage.OwnShare}",
                damage.Defeated ? "SuccessTextBrush" : "WarningTextBrush",
                damage.Defeated ? "SuccessTintBrush" : "WarningTintBrush"));
        else if (round.Boss) main.Children.Add(Pill("首领", "EliteTextBrush", "EliteTintBrush"));
        if (round.Turnover) main.Children.Add(Pill("倒转", "EliteTextBrush", "EliteTintBrush"));
        if (round.Bonds.Any(b => b.Active && !b.WasActive)) main.Children.Add(Pill("新激活"));
        if (round.Effects.Count > 0) main.Children.Add(Pill("增益"));
        string flow = $"+{round.Gain}/-{round.Spend}";
        if (round.Balance.HasValue) flow += $" · 余 {round.Balance} 金";
        if (round.FreeRefreshes is int free && round.PaidRefreshes is int paid) flow += $" · 刷店 {free + paid} 次";
        var headline = new Viewbox { Child = main, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left };
        return new StackPanel { Children = { headline, Label($"{flow} · {round.Apm:0.#} APM", "TextSecondaryBrush", 11) } };
    }

    private Border Pill(string text, string foreground = "AccentBrush", string background = "AccentTintBrush")
    {
        var pill = new Border { Style = (Style)FindResource("HistoryPill"), Padding = new Thickness(4, 1, 4, 2),
            Child = Label(text, foreground, 10.5, true), Margin = new Thickness(0, 0, 3, 3) };
        pill.SetResourceReference(BackgroundProperty, background);
        return pill;
    }

    private DockPanel MarkedTitle(string text) => new()
    {
        Margin = new Thickness(0, 6, 0, 4),
        Children = { new Border { Style = (Style)FindResource("SectionMark") }, Label(text, "TextPrimaryBrush", 12, true) }
    };

    internal static IEnumerable<(RunAction Action, int Count)> MergeActions(IReadOnlyList<RunAction> actions)
    {
        for (int i = 0; i < actions.Count;)
        {
            var first = actions[i++];
            int count = 1, total = first.Money;
            while (i < actions.Count && actions[i].Kind == first.Kind && actions[i].Name == first.Name)
            {
                total += actions[i++].Money;
                count++;
            }
            yield return (first with { Money = total }, count);
        }
    }

    private static TextBlock Label(string text, string brush = "TextPrimaryBrush", double size = 11.5, bool bold = false)
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 1) };
        label.SetResourceReference(ForegroundProperty, brush);
        return label;
    }

    private void AddBondChanges(StackPanel panel, RunTimeline run, RunRound round, SklandHistoryRecord record)
    {
        int before = panel.Children.Count;
        foreach (var bond in round.Bonds.OrderByDescending(b => b.Active != b.WasActive).ThenByDescending(b => b.Active))
        {
            int? final = LocalRunTimelineStore.FinalLayer(run, round, bond, record);
            if (!bond.Active && !bond.WasActive && bond.Layers == 0 && bond.Count == 0 && bond.Delta == 0 && !(final > 0))
                continue;

            FrameworkElement status = (bond.Active, bond.WasActive) switch
            {
                (true, false) => Pill("新激活", "SuccessTextBrush", "SuccessTintBrush"),
                (false, true) => Pill("取消激活", "DangerBrush", "DangerTintBrush"),
                (true, true) => Pill("激活"),
                _ => Label("未激活", "TextSecondaryBrush", 10.5)
            };
            status.HorizontalAlignment = HorizontalAlignment.Left;
            status.VerticalAlignment = VerticalAlignment.Top;
            bool prominent = bond.Active || bond.WasActive;
            var name = Label(bond.Name, prominent ? "TextPrimaryBrush" : "TextSecondaryBrush", bold: prominent);
            name.Margin = new Thickness(0, 2, 8, 1);
            var details = new WrapPanel { Children = { name, Label($"{bond.Count} 人 · {bond.Layers} 层", "TextSecondaryBrush") } };
            if (bond.Delta != 0) details.Children.Add(Change(bond.Delta, $"（{bond.Delta:+0;-0}）"));
            panel.Children.Add(new DockPanel { Children = { new Border { Width = 60, Child = status }, details } });
            if (final is int layers)
            {
                var settlement = new WrapPanel { Margin = new Thickness(60, 0, 0, 2),
                    Children = { Label($"→ 森空岛结算 {layers} 层", "TextSecondaryBrush") } };
                int gain = layers - bond.Layers;
                if (gain != 0) settlement.Children.Add(Change(gain, $"（战斗 {gain:+0;-0}）"));
                panel.Children.Add(settlement);
            }
        }
        if (panel.Children.Count == before)
            panel.Children.Add(Label(round.Locked ? "暂无盟约变化" : "未收到开战记录", "TextSecondaryBrush"));

        static TextBlock Change(int value, string text) =>
            Label(text, value > 0 ? "SuccessTextBrush" : "DangerBrush", bold: true);
    }

    private StackPanel RoundDetails(RunTimeline run, RunRound round, SklandHistoryRecord record)
    {
        var panel = new StackPanel();
        void Section(string text) => panel.Children.Add(MarkedTitle(text));
        Section(round.Category.Length == 0 ? "本回合出怪" : $"本回合出怪 · {round.Category}");
        if (round.Enemies.Length == 0) panel.Children.Add(Label("未收到本回合出怪名单", "TextSecondaryBrush"));
        foreach (var group in round.Enemies.GroupBy(e => e.Kind))
            panel.Children.Add(Label($"{group.Key}    " + string.Join("、", group.Select(e => $"{e.Name} ×{e.Count}"))));
        if (round.Escaped.Length > 0)
            panel.Children.Add(Label("漏怪    " + string.Join("、", round.Escaped.Select(e => $"{e.Name} ×{e.Count}")), "DangerBrush", 11, true));
        if (round.Effects.Count > 0)
        {
            Section("新增增益与悬赏");
            foreach (var effect in round.Effects)
            {
                panel.Children.Add(Label((effect.Bounty ? "悬赏 · " : "") + effect.Name, bold: true));
                panel.Children.Add(Label(effect.Description, "TextSecondaryBrush"));
            }
        }
        if (round.BossDamage is { } report)
        {
            Section("首领伤害统计");
            var damage = new BossDamagePanel();
            damage.Show(report);
            panel.Children.Add(damage);
        }
        Section("盟约变化");
        AddBondChanges(panel, run, round, record);
        Section($"操作与流水 · {round.Operations} 次 · 有效休整 {round.ActiveMs / 1000d:0.#} 秒");
        if (round.FreeRefreshes is int free && round.PaidRefreshes is int paid && free + paid > 0)
            panel.Children.Add(Label($"刷店 {free + paid} 次 · 付费 {paid} 次 · 免费 {free} 次", "TextSecondaryBrush"));
        if (round.Actions.Count == 0) panel.Children.Add(Label("本回合未记录到操作", "TextSecondaryBrush"));
        var actions = new WrapPanel();
        foreach (var (action, count) in MergeActions(round.Actions))
        {
            string text = action.Name.Length > 0 ? $"{action.Kind} {action.Name}" : action.Kind;
            if (count > 1) text += $" ×{count}";
            if (action.Money != 0) text += $" ({action.Money:+0;-0})";
            actions.Children.Add(action.Money switch
            {
                > 0 => Pill(text, "SuccessTextBrush", "SuccessTintBrush"),
                < 0 => Pill(text, "DangerBrush", "DangerTintBrush"),
                _ => Pill(text, "TextSecondaryBrush", "SectionBackgroundBrush")
            });
        }
        panel.Children.Add(actions);
        if (round.GearChanges.Count > 0)
        {
            Section("装备变化");
            var changes = new WrapPanel();
            foreach (var change in round.GearChanges)
            {
                var (name, elite) = PassiveEquipmentCatalog.Resolve(change.EquipId);
                string item = (elite ? "★" : "") + name;
                string text = change.Kind switch
                {
                    "获得" => "+ " + item,
                    "合成精锐" => item + " 合成精锐",
                    "穿戴" => $"{item} → {change.Operator}",
                    "拆下" => $"{change.Operator} 拆下{item}",
                    _ => change.Kind + " " + item
                };
                var action = Label(text, elite ? "EliteTextBrush" : "TextPrimaryBrush", 11);
                action.Margin = new Thickness(0, 1, 10, 2);
                changes.Children.Add(action);
            }
            panel.Children.Add(changes);
        }
        AddFormation(panel, run, round, record, "开战站位与路线");
        return panel;
    }
}
