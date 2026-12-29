using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

public partial class VersionChangesView : UserControl
{
    private SidePanelWindow _panel = null!;
    private GameDataSnapshot _data = null!;
    private IReadOnlyList<GameVersion> _versions = [];
    private VersionComparison[] _changes = [];
    private GameVersion? _selected;
    internal sealed record ChangeLink(GameVersion Version, VersionChange Entry);
    private readonly Dictionary<(string Category, string Name), ChangeLink> _latest = [];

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

    internal ChangeLink? LatestChange(string category, string name) => _latest.GetValueOrDefault((category, name));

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
        _latest.Clear();
        foreach (var version in versions)
        {
            if (version.Baseline) continue;
            foreach (var change in version.Changes)
                _latest[(change.Category, change.Name)] = new(version, change);
        }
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
            Action = v.Baseline ? "查看开季规模  ›" : $"查看 {v.Changes.Length} 条明细  ›"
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

    private void OnDetailSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Leave room for wrapped filters and the card list, scrolling notes in whole lines.
        double lineHeight = Notes.LineHeight;
        NotesScroll.MaxHeight = lineHeight * Math.Clamp(Math.Floor((e.NewSize.Height - 240) / lineHeight), 2, 8);
    }

    internal void ShowChange(string versionId, string category, string name)
    {
        var version = _versions.FirstOrDefault(v => v.Id == versionId);
        if (version == null || !version.Changes.Any(c => c.Category == category && c.Name == name)) return;
        SelectVersion(version, category, name);
        var target = Rows.Items.Cast<VersionComparison>().First(r => r.Entry.Name == name);
        Rows.SelectedItem = target;
        Rows.ScrollIntoView(target);
    }

    private void SelectVersion(GameVersion version, string? category = null, string name = "")
    {
        CloseDetails();
        int index = _versions.TakeWhile(v => v != version).Count();
        bool reset = category != null || _selected?.Id != version.Id;
        _selected = version;
        Timeline.Visibility = Visibility.Collapsed;
        Detail.Visibility = Visibility.Visible;
        Notes.Text = string.Join("\n", version.Notes);
        NotesScroll.ScrollToHome();
        NotesCard.Visibility = version.Notes.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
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
            _category = category ?? "全部";
            _type = "全部";
            Search.Text = name;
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
        }) { IsSelected = label == (kind == FilterChipKind.Category ? _category : _type) }).ToArray();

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
        // Historical enemies and kind labels can be absent from the current catalogue's search keys.
        bool MatchesEntry(VersionChange entry) =>
            SearchMatch.Matches(query, entry.Name, entry.Kind)
            || SearchMatch.MatchesLineupName(query, entry.Name)
            || SearchMatch.MatchesLineupName(query, entry.Kind)
            || entry.Category == "首领" && _data.Bosses.Lookup(entry.Name)?.Aliases.Any(a => SearchMatch.MatchesLineupName(query, a)) == true;
        var rows = _changes.Where(r => (_category == "全部" || _category == r.Entry.Category)
            && (_type == "全部" || _type == r.Entry.Change)
            && (MatchesEntry(r.Entry) ||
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
        RenderSections(panel, comparison);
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
