using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        Versions.ItemsSource = versions.Select((v, i) => new
        {
            Version = v,
            Badge = i == versions.Count - 1 ? "当前" : v.Baseline ? "初始基线" : "",
            Counts = GameVersion.Categories.Where(c => v.Baseline ? v.Counts[c] > 0 : v.Changes.Any(r => r.Category == c))
                .Select(c => new
                {
                    Category = c,
                    Total = v.Baseline ? v.Counts[c].ToString() : "",
                    Added = Count(v, c, "新增", "+"),
                    Removed = Count(v, c, "移除", "-"),
                    Changed = Count(v, c, "调整", "~")
                }),
            Baseline = v.Baseline ? "赛季起点" : $"对比基线  {versions[i - 1].DisplayName}",
            Action = v.Baseline ? "查看开季规模  ›" : "查看明细  ›"
        }).Reverse().ToArray();
        var selected = versions.FirstOrDefault(v => v.Id == _selected?.Id);
        if (selected == null) ShowTimeline();
        else SelectVersion(selected);

        static string Count(GameVersion v, string category, string type, string sign)
        {
            int count = v.Changes.Count(r => r.Category == category && r.Change == type);
            return count > 0 ? sign + count : "";
        }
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
            Chain.Text = $"{version.DisplayName}  ·  初始基线";
            Summary.Text = version.Summary + "\n\n" + string.Join("\n", GameVersion.Categories.Select(c => $"{c}    {version.Counts[c]}"));
            return;
        }
        Chain.Text = $"{_versions[index - 1].DisplayName} → {version.DisplayName}" +
                     (index < _versions.Count - 1 ? $" → {_versions[^1].DisplayName}" : "");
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

    internal void RefreshMode()
    {
        if (_selected is { Baseline: false } && _category is "全部" or "首领")
            Rows.Items.Refresh();
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        if (Prompt == null) return;
        Prompt.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        if (entry.Category == "首领")
        {
            RenderHealth(panel, comparison);
            return;
        }
        bool historical = comparison.Status != "";
        string previousTitle = Title("上一版本", comparison.PreviousName);
        string currentTitle = Title("当前版本", comparison.CurrentName);
        string selectedTitle = historical ? Title("选中版本", comparison.SelectedName) : currentTitle;
        foreach (string key in comparison.Fields(null))
        {
            string? old = entry.Before.GetValueOrDefault(key);
            string? selected = entry.After.GetValueOrDefault(key);
            string? current = comparison.Current.GetValueOrDefault(key);
            FrameworkElement heading = key is "普通特质" or "精锐特质"
                ? Badge(key[..2], key[..2])
                : Label(key, "TextSecondaryBrush");
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.Margin = new Thickness(0, 7, 0, 0);
            panel.Children.Add(heading);
            if (old != null) AddLine(previousTitle, old, selected, "DangerBrush", "DangerBrush", true);
            if (selected != null)
            {
                if (entry.Change == "新增")
                    AddLine(selectedTitle, selected, old, "SuccessBrush", "SuccessTextBrush");
                else if (historical)
                    AddLine(selectedTitle, selected, old, "WarningBrush", "WarningTextBrush");
                else
                    AddLine(selectedTitle, selected, old, "AccentBrush", "AccentBrush");
            }
            if (current != selected && comparison.Status == "后续再改")
                AddLine(currentTitle, current ?? "已移出", selected, "AccentBrush", "AccentBrush", current == null);
        }

        static string Title(string role, string name) => name.Contains('（') ? $"{role} · {name}" : $"{role}（{name}）";

        void AddLine(string title, string value, string? other, string rail, string ink, bool removed = false)
        {
            var block = new StackPanel();
            block.Children.Add(Label(title, ink));
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
            foreach (var (text, changed) in VersionComparison.Diff(value, other ?? ""))
            {
                var run = new Run(text);
                if (changed)
                {
                    run.FontWeight = FontWeights.SemiBold;
                    run.SetResourceReference(TextElement.ForegroundProperty, removed ? "DangerBrush" : "SuccessTextBrush");
                }
                line.Inlines.Add(run);
            }
            block.Children.Add(line);
            var frame = new Border
            {
                CornerRadius = new CornerRadius(0, 5, 5, 0), BorderThickness = new Thickness(3, 0, 0, 0),
                Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(8, 4, 7, 4), Child = block
            };
            frame.SetResourceReference(Border.BackgroundProperty, "SectionBackgroundBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, rail);
            panel.Children.Add(frame);
        }
    }

    private static TextBlock Label(string text, string ink)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11, FontWeight = FontWeights.SemiBold };
        label.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return label;
    }

    private Border Badge(string text, string tone) => new()
    {
        Style = (Style)FindResource("ToneBadge"), Tag = tone,
        Child = new TextBlock { Text = text }
    };

    private void RenderHealth(StackPanel panel, VersionComparison comparison)
    {
        var entry = comparison.Entry;
        var badges = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        AddMultiplier(entry.Multiplier, "");
        AddMultiplier(entry.AbyssMultiplier, "终极模拟 ");
        if (badges.Children.Count > 0) panel.Children.Add(badges);
        var levels = _data.Bosses.Bosses.FirstOrDefault(b => b.Name == entry.Name)?.Hp;
        var mode = levels?.FirstOrDefault(l => l.Name == _panel.EnemyVm.CurrentMode)?.Mode;
        var cells = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -5, 0) };
        panel.Children.Add(cells);
        foreach (string key in comparison.Fields(mode))
        {
            var level = levels?.FirstOrDefault(l => l.Mode == key);
            string title = key switch
            {
                VersionChange.Standard => "规程等级 20",
                VersionChange.Abyss => "终极模拟",
                _ => (level?.Group == "multi" ? "联机 · " : "") + (level?.Name ?? "其他模式")
            };
            var content = new StackPanel();
            content.Children.Add(Label(title, "TextSecondaryBrush"));
            var before = entry.Before.GetValueOrDefault(key);
            var selected = entry.After.GetValueOrDefault(key);
            var current = comparison.Current.GetValueOrDefault(key);
            AddHealth(before, selected, "");
            if (current != selected) AddHealth(selected, current, "当前 ");
            var cell = new Border
            {
                CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 4, 6, 5),
                Margin = new Thickness(0, 5, 5, 0), Child = content
            };
            cell.SetResourceReference(Border.BackgroundProperty, "SectionBackgroundBrush");
            cells.Children.Add(cell);

            void AddHealth(string? from, string? to, string prefix)
            {
                int a = from == null ? 0 : int.Parse(from);
                int b = to == null ? 0 : int.Parse(to);
                var line = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold };
                line.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFontFamily");
                string Format(int hp) => hp == 0 ? "—" : hp.ToString("N0", CultureInfo.InvariantCulture);
                line.Inlines.Add(new Run(prefix + Format(a)));
                line.Inlines.Add(new Run(" → "));
                var value = new Run(Format(b));
                value.SetResourceReference(TextElement.ForegroundProperty,
                    b > a ? "DangerBrush" : b < a ? "SuccessTextBrush" : "TextPrimaryBrush");
                line.Inlines.Add(value);
                content.Children.Add(new Viewbox
                {
                    StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
                    Child = line
                });
            }
        }

        void AddMultiplier(double? ratio, string prefix)
        {
            if (ratio == null) return;
            var badge = Badge(FormattableString.Invariant($"{prefix}×{ratio:0.###}"),
                ratio > 1 ? "移除" : ratio < 1 ? "新增" : "");
            badge.Margin = new Thickness(0, 0, 5, 0);
            badge.Padding = new Thickness(7, 2, 7, 2);
            badge.Child.SetValue(TextElement.FontSizeProperty, 13d);
            badges.Children.Add(badge);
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
            case "机变" when row.Kind == "悬赏":
                var bounty = _data.Bounties.FirstOrDefault(b => b.Id == row.Key);
                return bounty == null ? null : new EnemyDetails { Content = new EnemyBounties(
                    _data.Bounties.Where(b => b.Title == bounty.Title).ToArray()) };
            case "敌人" when (_data.EnemyCatalog.Find("enemy_" + row.Key.Split(':')[^1]) ?? row.Profile) is { } enemy:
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
