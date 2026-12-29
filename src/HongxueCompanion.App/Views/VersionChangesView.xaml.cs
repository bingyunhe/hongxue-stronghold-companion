using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

public partial class VersionChangesView : UserControl
{
    private SidePanelWindow _panel = null!;
    private GameDataSnapshot _data = null!;
    private IReadOnlyList<GameVersion> _versions = [];
    private VersionComparison[] _changes = [];
    private GameVersion? _selected;
    private readonly HoverDetails _hover = new();
    private PinnedDetails? _pin;
    private ReferenceCatalogueView? _tactics;
    private string _category = "全部", _type = "全部";

    public VersionChangesView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseDetails(); };
        Unloaded += (_, _) => CloseDetails();
    }

    internal void Reload(SidePanelWindow panel, GameDataSnapshot data)
    {
        _panel = panel;
        _data = data;
        SetTimeline(data.VersionChanges);
    }

    internal void SetTimeline(IReadOnlyList<GameVersion> versions)
    {
        CloseDetails();
        _tactics = null;
        _versions = versions;
        Versions.ItemsSource = versions.Reverse().Select(v => new
        {
            Version = v,
            Badges = new[] { v == versions[^1] ? "当前" : "", v.Baseline ? "初始基线" : "" }.Where(s => s.Length > 0),
            Counts = GameVersion.Categories.Select(c => new KeyValuePair<string, int>(c,
                v.Baseline ? v.Counts[c] : v.Changes.Count(row => row.Category == c))).Where(pair => pair.Value > 0),
            Action = v.Baseline ? "查看开季规模  ›" : $"查看 {v.Changes.Length} 条变动  ›"
        }).ToArray();
        var selected = versions.FirstOrDefault(v => v.Id == _selected?.Id);
        if (selected == null) ShowTimeline();
        else SelectVersion(selected);
    }

    private void ShowTimeline()
    {
        CloseDetails();
        _selected = null;
        _changes = [];
        Rows.ItemsSource = null;
        Detail.Visibility = Visibility.Collapsed;
        Timeline.Visibility = Visibility.Visible;
    }

    private void OnBack(object sender, RoutedEventArgs e) => ShowTimeline();

    private void OnVersionClick(object sender, RoutedEventArgs e) => SelectVersion((GameVersion)((Button)sender).Tag);

    private void SelectVersion(GameVersion version)
    {
        CloseDetails();
        int index = _versions.TakeWhile(v => v != version).Count();
        bool reset = _selected?.Id != version.Id;
        _selected = version;
        Timeline.Visibility = Visibility.Collapsed;
        Detail.Visibility = Visibility.Visible;
        Notes.Text = string.Join("\n", version.Notes);
        Notes.Visibility = version.Notes.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        Overview.Visibility = version.Baseline ? Visibility.Visible : Visibility.Collapsed;
        Rows.Visibility = Filters.Visibility = version.Baseline ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = Visibility.Collapsed;
        if (version.Baseline)
        {
            Chain.Text = $"{version.Id}  ·  初始基线";
            Summary.Text = version.Summary + "\n\n" + string.Join("\n", GameVersion.Categories.Select(c => $"{c}    {version.Counts[c]}"));
            return;
        }
        Chain.Text = $"{_versions[index - 1].Id} → {version.Id}" + (index < _versions.Count - 1 ? $" → {_versions[^1].Id}" : "");
        _changes = GameVersion.Compare(_versions, index).ToArray();
        if (reset)
        {
            _category = _type = "全部";
            Search.Clear();
            Categories.ItemsSource = Chips(FilterChipKind.Category, ["全部", .. GameVersion.Categories]);
            Types.ItemsSource = Chips(FilterChipKind.TraitType, ["全部", "新增", "移除", "调整"]);
        }
        Filter(reset);
    }

    private FilterChip[] Chips(FilterChipKind kind, string[] labels) =>
        labels.Select(label => new FilterChip(kind, label, label, chip =>
        {
            if (!chip.IsSelected) return;
            if (kind == FilterChipKind.Category) _category = chip.Value;
            else _type = chip.Value;
            Filter(true);
        }) { IsSelected = label == "全部" }).ToArray();

    private void OnClear(object sender, RoutedEventArgs e) => Search.Clear();

    internal void RefreshMode()
    {
        if (_selected is { Baseline: false } && _category is "全部" or "首领")
            Rows.Items.Refresh();
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        if (Prompt == null) return;
        Prompt.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Filter(true);
    }

    private void Filter(bool scroll)
    {
        CloseDetails();
        string query = Search.Text.Trim();
        bool Match(string s) => s.Contains(query, StringComparison.OrdinalIgnoreCase);
        var rows = _changes.Where(r => (_category == "全部" || _category == r.Entry.Category)
            && (_type == "全部" || _type == r.Entry.Change)
            && (query.Length == 0 || Match(r.Entry.Name) || Match(r.Entry.Kind) ||
                r.Entry.Before.Values.Concat(r.Entry.After.Values).Concat(r.Current.Values).Any(Match))).ToArray();
        Rows.ItemsSource = rows;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (scroll && rows.Length > 0) Rows.ScrollIntoView(rows[0]);
    }

    private void OnFieldsLoaded(object sender, RoutedEventArgs e) => RenderFields((StackPanel)sender);

    private void OnFieldsChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is StackPanel { IsLoaded: true } panel) RenderFields(panel);
    }

    private void RenderFields(StackPanel panel)
    {
        panel.Children.Clear();
        if (panel.DataContext is not VersionComparison comparison) return;
        var entry = comparison.Entry;
        var levels = _data.Bosses.Bosses.FirstOrDefault(b => b.Name == entry.Name)?.Hp;
        var mode = levels?.FirstOrDefault(l => l.Name == _panel.EnemyVm.CurrentMode)?.Mode;
        foreach (string key in comparison.Fields(mode))
        {
            string? old = entry.Before.GetValueOrDefault(key);
            string? selected = entry.After.GetValueOrDefault(key);
            string? current = comparison.Current.GetValueOrDefault(key);
            bool hp = entry.Category == "首领";
            var level = hp ? levels?.FirstOrDefault(l => l.Mode == key) : null;
            string title = hp ? level?.Name ?? "其他模式" : key;
            if (level?.Group == "multi") title = "联机 · " + title;
            if (entry.Percent?.TryGetValue(key, out double percent) == true)
                title += $"   {percent:+0.##;-0.##;0}%";
            var heading = new TextBlock { Text = title, FontSize = 11, Margin = new Thickness(0, 7, 0, 2) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            panel.Children.Add(heading);
            string Value(string? s) => hp && s != null ? int.Parse(s).ToString("N0") : s ?? "—";
            if (old != null) AddLine("前版", Value(old), Value(selected), true);
            if (selected != null) AddLine(comparison.Status == "" ? "本版" : "选中", Value(selected), Value(old), false);
            if (comparison.Status != "") AddLine("当前", current == null ? "已移出" : Value(current), Value(selected), current == null);
        }

        void AddLine(string label, string value, string other, bool removed)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
            var prefix = new Run(label + "  ") { FontSize = 11 };
            prefix.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
            line.Inlines.Add(prefix);
            foreach (var (text, changed) in VersionComparison.Diff(value, other))
            {
                var run = new Run(text);
                if (changed)
                {
                    run.FontWeight = FontWeights.SemiBold;
                    run.SetResourceReference(TextElement.ForegroundProperty, removed ? "DangerBrush" : "SuccessTextBrush");
                }
                line.Inlines.Add(run);
            }
            panel.Children.Add(line);
        }
    }

    private void OnPreview(object sender, ToolTipEventArgs e)
    {
        e.Handled = true;
        ShowDetails((Button)sender, false);
    }

    private void OnPin(object sender, RoutedEventArgs e) => ShowDetails((Button)sender, true);

    internal void CloseDetails()
    {
        _hover.Close();
        _pin?.Close();
        _tactics?.CloseDetails();
    }

    internal void ShowDetails(Button target, bool pin)
    {
        if (!PanelToolTip.Enabled || !pin && PinnedDetails.Current != null ||
            target.DataContext is not VersionComparison comparison) return;
        bool toggle = PinnedDetails.Current?.Target == target;
        CloseDetails();
        if (toggle) return;
        var row = comparison.Entry;
        if (row.Kind == "战术")
        {
            if (_tactics == null)
            {
                _tactics = new();
                _tactics.SetDecisions(_data.Bounties, _data.Tactics, _panel.TrackingVm, _data.Operators, _panel.IsOperatorUnavailable);
            }
            _tactics.ShowTactic(target, row.Key, pin);
            return;
        }
        var card = CreateCard(row, pin);
        if (card == null) return;
        if (!pin)
        {
            if (card is OperatorDetailCard preview) preview.FitToTarget(target, WindowUiScale.SourceScale(target));
            _hover.Open(target, card);
            return;
        }
        if (PinnedDetails.Open(target, card) is not { } window) return;
        _pin = window;
        window.Closed += (_, _) => _pin = null;
        if (card is OperatorDetailCard op) op.CloseButton.Click += (_, _) => window.Close();
    }

    private FrameworkElement? CreateCard(VersionChange row, bool pin)
    {
        var tracking = _panel.TrackingVm;
        switch (row.Category)
        {
            case "干员" when _data.Operators.FirstOrDefault(o => o.Name == row.Name && !o.IsCustom) is { } op:
                var card = new OperatorDetailCard(op, pin, _data.LoadoutIcons, _panel.DefaultOperatorSkill(op.Name),
                    (id, button) => _panel.SetDefaultOperatorSkillAsync(op.Name, id, button)) { ShowPinHint = !pin };
                if (!op.IsRotatedOut)
                {
                    var track = new Button { Style = (Style)FindResource("TrackingButton") };
                    void Refresh()
                    {
                        bool tracked = tracking.IsTracked(op.Name);
                        track.Content = tracked ? "★ 追踪中" : "☆ 追踪";
                        track.Tag = tracked ? "tracked" : "";
                    }
                    Refresh();
                    track.Click += (_, _) =>
                    {
                        if (tracking.IsTracked(op.Name)) tracking.RemoveTracking(op.Name);
                        else tracking.AddTracking(op.Name, TrackingType.Operator);
                        Refresh();
                    };
                    var footer = new DockPanel();
                    DockPanel.SetDock(track, Dock.Right);
                    card.HintRow.Child = footer;
                    footer.Children.Add(track);
                    footer.Children.Add(card.Hint);
                }
                return card;
            case "装备" when _data.Equipment.FirstOrDefault(eq => eq.Name == row.Name) is { } item:
                var gear = new EquipmentCard { IsTrackedCheck = tracking.IsTracked, DataContext = item, ShowTrackingButton = true };
                gear.TrackingToggled += (_, _) =>
                {
                    if (gear.IsTracked) tracking.AddTracking(item.Name, TrackingType.Equipment);
                    else tracking.RemoveTracking(item.Name);
                    gear.RefreshTrackedState(tracking.IsTracked(item.Name));
                };
                return gear;
            case "首领" when _data.EnemyCatalog.FindBoss(row.Name) is { } boss:
                var details = new BossDetails(boss);
                details.Health.CurrentMode = _panel.EnemyVm.CurrentMode;
                details.Health.OtherBossHpExpanded = !details.Health.HasCurrentBossHp;
                return new EnemyDetails { Content = details };
            case "敌人" when row.Kind == "悬赏":
                var bounty = _data.Bounties.FirstOrDefault(b => b.Id == row.Key);
                return bounty == null ? null : new EnemyDetails { Content = new EnemyBounties(
                    _data.Bounties.Where(b => b.Title == bounty.Title).ToArray()) };
            case "敌人" when _data.EnemyCatalog.Find("enemy_" + row.Key) is { } enemy:
                return new EnemyDetails { Content = enemy };
            case "策略" when _data.Strategies.FirstOrDefault(s => s.Id == row.Key) is { } strategy:
                return new Border { Style = (Style)FindResource("StrategyDetailsFrame"),
                    Child = new ContentPresenter { Content = strategy, ContentTemplate = (DataTemplate)FindResource("StrategyDetailsBody") } };
            case "盟约" when _panel.PlannerVm.CovenantDetails.FirstOrDefault(c => c.Name == row.Name) is { } covenant:
                return new ContentControl { Content = covenant, ContentTemplate = (DataTemplate)FindResource("ScrollableCovenantDetails") };
            default:
                return null;
        }
    }
}
