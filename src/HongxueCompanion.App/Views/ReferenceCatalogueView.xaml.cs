using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

internal sealed class BossDetails(BossInfo boss, string? displayName = null)
{
    public BossInfo Boss { get; } = boss;
    public BossHealthViewModel Health { get; } = CreateHealth(boss, displayName);

    private static BossHealthViewModel CreateHealth(BossInfo boss, string? displayName)
    {
        var health = new BossHealthViewModel();
        health.SetBoss(boss, displayName);
        return health;
    }
}

public partial class ReferenceCatalogueView : UserControl
{
    private sealed class Entry(string title, string subtitle, string text, string icon, string detailLabel, string details) : INotifyPropertyChanged
    {
        public string Title { get; } = title;
        public string Subtitle { get; } = subtitle;
        public string Text { get; } = text;
        public string Icon { get; } = icon;
        public string DetailLabel { get; } = detailLabel;
        public string Details { get; } = details;
        public Strategy? Strategy { get; init; }
        public string Category { get; init; } = "";
        public BossDetails? BossDetails { get; init; }
        public CodexTactic? Tactic { get; init; }
        public CodexBounty? Bounty { get; init; }
        public string HealthSearchText { get; init; } = "";
        public string HealthMode { get; private set; } = "";
        public string HealthReference { get; private set; } = "";

        public void UpdateHealthReference(string? mode)
        {
            var levels = BossDetails!.Boss.Hp;
            var level = levels.FirstOrDefault(h => h.Name == mode)
                ?? levels.FirstOrDefault(h => h.Mode == VersionChange.Standard || h.Name == "规程等级20")
                ?? levels.FirstOrDefault(h => h.Mode == VersionChange.Abyss || h.Name == "终极模拟");
            HealthReference = level?.Hp.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            HealthMode = level == null ? "" : CompactMode(level.Name);
            PropertyChanged?.Invoke(this, new(nameof(HealthMode)));
            PropertyChanged?.Invoke(this, new(nameof(HealthReference)));
        }

        public BitmapImage? Portrait { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetPortrait(BitmapImage? portrait)
        {
            Portrait = portrait;
            PropertyChanged?.Invoke(this, new(nameof(Portrait)));
        }
    }

    private Entry[] _rows = [];
    public ReferenceCatalogueView()
    {
        InitializeComponent();
        CatalogueBody.Children.Remove(DetailsBody);
        _hover.Closed += (_, _) => ResetDetails();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseDetails(); };
        Unloaded += (_, _) => CloseDetails();
    }

    private ILookup<string, CodexBounty>? _bountiesByName;
    private Entry[] _bountyRows = [], _tacticRows = [];
    private Func<string, (int Level, Operator[] Members, Operator[] Banned)>? _aidPool;
    private bool _pinned;
    private EnemyViewModel? _runEnemy;
    private readonly HoverDetails _hover = new();
    private PinnedDetails? _fixedWindow;
    internal bool DetailsOpen => _hover.IsOpen || _fixedWindow?.IsVisible == true;

    internal async Task SetStrategiesAsync(IReadOnlyList<Strategy> strategies)
    {
        SetFilters(
            [Group("方式", (row, value) => row.Text.Contains(value), ("被动", "被动效果"), ("拖拽", "拖拽使用"), ("点击", "点击使用"))],
            [Group("限制", (row, value) => row.Text.Contains(value), ("回合解锁", "回合解锁"), ("回合限制", "每回合限"), ("每场限制", "每场模拟限"))]);
        Entries.ItemsPanel = (ItemsPanelTemplate)FindResource("PortraitGrid");
        Entries.ItemTemplate = (DataTemplate)FindResource("PortraitTile");
        ScrollViewer.SetCanContentScroll(Entries, false);
        ScrollViewer.SetVerticalScrollBarVisibility(Entries, ScrollBarVisibility.Visible);
        SetEntries("搜索策略、发起人或效果", strategies.Select(s => new Entry(s.Name,
            s.Initiator, s.Description, s.IconPath, "解锁条件", s.UnlockRequirement)
        {
            Strategy = s,
            Category = s.BandType switch { "GENERAL" => "泛用型策略", "BONDRELEVANT" => "盟约型策略", _ => "未分类策略" }
        }));
        if (Entries.GroupStyle.Count == 0) Entries.GroupStyle.Add((GroupStyle)FindResource("StrategyGroups"));
        Entries.Items.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Entry.Category)));
        var rows = _rows;
        var portraits = await Task.Run(() => rows.Select(row => LocalPathToImageConverter.LoadCached(row.Icon)).ToArray()).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() =>
        {
            if (rows != _rows) return;
            for (int i = 0; i < portraits.Length; i++) rows[i].SetPortrait(portraits[i]);
        });
    }

    private void OnPortraitEnter(object sender, MouseEventArgs e)
    {
        if (PanelToolTip.Enabled && !_pinned) ShowDetails((Button)sender);
    }

    private void OnPortraitClick(object sender, RoutedEventArgs e)
    {
        if (!PanelToolTip.Enabled) return;
        var portrait = (Button)sender;
        if (_pinned && ReferenceEquals(portrait.DataContext, Entries.Tag))
        {
            CloseDetails();
            return;
        }
        ShowDetails(portrait, true);
    }

    internal void ShowTactic(Button portrait, string id, bool pin)
    {
        if (_tacticRows.FirstOrDefault(row => row.Tactic?.Id == id) is not { } entry) return;
        TacticDetails.Visibility = Visibility.Visible;
        BountyDetails.Visibility = Visibility.Collapsed;
        ShowDetails(portrait, pin, entry);
    }

    private void ShowDetails(Button portrait, bool pin = false, Entry? tactic = null)
    {
        if (!pin && _hover.PlacementTarget == portrait) return;
        CloseDetails();
        _pinned = pin;
        DetailsBody.ScrollToTop();
        DetailsScroll.ScrollToTop();
        if (portrait.DataContext is Entry { Bounty: { } bounty })
        {
            BountyVariants.Tag = bounty;
            BountyVariants.ItemsSource = _bountiesByName![bounty.Title];
            var (tags, descriptions) = bounty.SplitMechanisms();
            MechanismTags.ItemsSource = tags;
            MechanismDescriptions.ItemsSource = descriptions;
            MechanismSection.Visibility = tags.Count + descriptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BountyCount.Text = $"共 {BountyVariants.Items.Count} 条悬赏变体";
        }
        if (portrait.DataContext is Entry { BossDetails: { } boss })
        {
            // Both hosts limit their content to the monitor work area after DPI and UI scaling.
            DetailsBody.SetBinding(MaxWidthProperty, new Binding(nameof(MaxWidth))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, pin ? typeof(Decorator) : typeof(HoverDetails), 1)
            });
            if (VisualTreeHelper.GetChildrenCount(BossDetailsHost) > 0)
                ((ScrollViewer)BossDetailsHost.ContentTemplate.FindName("BossDetailsScroll", BossDetailsHost)).ScrollToTop();
            boss.Health.CurrentMode = _runEnemy!.CurrentMode;
            boss.Health.OtherBossHpExpanded = !boss.Health.HasCurrentBossHp;
            BossDetailsHost.Content = boss;
        }
        Entries.Tag = DetailsCard.DataContext = tactic ?? portrait.DataContext;
        RefreshAidPool();
        PinBadge.Tag = pin ? "Pinned" : null;
        PinnedLabel.Text = _pinned ? "已固定" : "单击固定";
        PinnedLabel.Visibility = Visibility.Visible;
        if (pin)
        {
            _fixedWindow = PinnedDetails.Open(portrait, DetailsBody);
            if (_fixedWindow != null) _fixedWindow.Closed += (_, _) => ResetDetails();
            else ResetDetails();
        }
        else _hover.Open(portrait, DetailsBody);

        if (StrategyMetadata.Content is Strategy && VisualTreeHelper.GetChildrenCount(StrategyMetadata) > 0)
            ((ScrollViewer)StrategyMetadata.ContentTemplate.FindName("StrategyScroll", StrategyMetadata)).ScrollToTop();
    }

    internal void CloseDetails()
    {
        _hover.Close();
        _fixedWindow?.Close();
    }

    private void ResetDetails()
    {
        _fixedWindow = null;
        _pinned = false;
        DetailsCard.DataContext = Entries.Tag = null;
        BossDetailsHost.Content = null;
        PinnedLabel.Visibility = Visibility.Collapsed;
    }

    internal void SetDecisions(IReadOnlyList<CodexBounty> bounties, IReadOnlyList<CodexTactic> tactics,
        TrackingViewModel tracking, IReadOnlyList<Operator> operators, Func<string, bool> unavailable)
    {
        _aidPool = covenant =>
        {
            int level = tracking.IsTerminalLevelRestored && tracking.ManualTerminalLevel is null ? 0 : tracking.TerminalLevel;
            var (members, banned) = AidMembers(covenant, level, operators, unavailable);
            return (level, members, banned);
        };
        _tacticRows = tactics.Select(t => new Entry(t.Name, t.Category, t.Effect, t.IconPath, "",
            t.IsTeamShared ? "全队共享" : "") { Tactic = t }).ToArray();
        EnemySegment.Content = $"敌人轮选 {bounties.Count}";
        TacticSegment.Content = $"联合增益 {tactics.Count}";
        DecisionSegment.Visibility = Visibility.Visible;
        PinBadge.CornerRadius = new CornerRadius(10);
        SetBounties(bounties);
        DecisionSegment.SelectionChanged -= OnDecisionChanged;
        DecisionSegment.SelectionChanged += OnDecisionChanged;
    }

    internal static (Operator[] Members, Operator[] Banned) AidMembers(string covenant, int level,
        IReadOnlyList<Operator> operators, Func<string, bool> unavailable)
    {
        var groups = operators
            .Where(op => op.CoreCovenants.Contains(covenant) && op.IsAvailableForPlanning && !op.IsTierPending
                && (level == 0 || op.Tier <= level))
            .OrderBy(op => op.Tier).ThenBy(op => op.Name, StringComparer.Ordinal)
            .ToLookup(op => unavailable(op.Name));
        return (groups[false].ToArray(), groups[true].ToArray());
    }

    internal void RefreshAidPool()
    {
        if (Entries.Tag is not Entry { Tactic.AidCovenant: { Length: > 0 } covenant })
        {
            AidSection.Visibility = Visibility.Collapsed;
            return;
        }
        var (level, members, banned) = _aidPool!(covenant);
        AidHeading.Text = level == 0 ? $"全部可选 · {members.Length} 人" : $"当前 {level} 本可随机 · {members.Length} 人";
        AidOperators.ItemsSource = members;
        BannedAidOperators.ItemsSource = banned;
        AidSection.Visibility = Visibility.Visible;
    }

    internal void SetBounties(IReadOnlyList<CodexBounty> bounties)
    {
        _bountiesByName = bounties.OrderByDescending(b => b.Tag == "普通悬赏")
            .ThenByDescending(b => b.Condition == "击杀")
            .ThenBy(b => b.Id, StringComparer.Ordinal)
            .ToLookup(b => b.Title);
        _bountyRows = bounties.Select(b =>
            new Entry(b.Title, b.Subtitle, b.Text, b.Icon, "敌人机制", b.Mechanism) { Bounty = b }).ToArray();
        StrategyMetadata.Visibility = Visibility.Collapsed;
        ShowDecisionPage(DecisionSegment.SelectedIndex == 1);
    }

    private void OnDecisionChanged(object sender, SelectionChangedEventArgs e)
    {
        CloseDetails();
        SearchBox.Clear();
        ShowDecisionPage(DecisionSegment.SelectedIndex == 1);
    }

    private void ShowDecisionPage(bool tactics)
    {
        Entries.ItemTemplate = (DataTemplate)FindResource(tactics ? "TacticTile" : "BountyTile");
        BountyDetails.Visibility = tactics ? Visibility.Collapsed : Visibility.Visible;
        TacticDetails.Visibility = tactics ? Visibility.Visible : Visibility.Collapsed;
        if (tactics)
        {
            SetFilters([Group("分类", (row, value) => row.Tactic!.Category == value,
                    ("盟誓", "盟誓"), ("驰援", "驰援"), ("战斗", "战斗"), ("补给", "补给")),
                Group("", (row, _) => row.Tactic!.IsTeamShared, ("全队共享", "全队共享"))]);
            SetEntries("搜索联合增益、盟约或效果", _tacticRows);
            return;
        }

        SetFilters([Group("金额", (row, value) => row.Bounty!.Amount.ToString() == value,
                ("1", "1"), ("2", "2"), ("3", "3"), ("4", "4"), ("5", "5"))],
            [Group("场次", (row, value) => row.Bounty!.Rounds.ToString() == value,
                ("1场", "1"), ("2场", "2"), ("每场", "-1")),
             Group("条件", (row, value) => row.Bounty!.Condition == value, ("击杀", "击杀"), ("完美", "完美"))]);
        SetEntries("搜索目标、悬赏或奖励", _bountyRows);
    }

    private static string CompactMode(string name) => name.Replace("规程等级", "规程");

    internal void SetBosses(IReadOnlyList<BossInfo> bosses, EnemyViewModel runEnemy)
    {
        if (_runEnemy != null) PropertyChangedEventManager.RemoveHandler(_runEnemy, OnRunModeChanged, nameof(EnemyViewModel.CurrentMode));
        _runEnemy = runEnemy;
        PropertyChangedEventManager.AddHandler(runEnemy, OnRunModeChanged, nameof(EnemyViewModel.CurrentMode));
        DetailsCard.Style = (Style)FindResource("ReferenceDetailsFrame");
        DetailsCard.Width = double.NaN;
        DetailsBody.Width = 340;
        Entries.ItemTemplate = (DataTemplate)FindResource("BossTile");
        StrategyMetadata.Visibility = Visibility.Collapsed;
        BossDetailsHost.Visibility = Visibility.Visible;
        PinBadge.CornerRadius = new CornerRadius(10);
        SetEntries("搜索首领、能力或难度", bosses.Select(b =>
        {
            var details = new BossDetails(b);
            string hp = string.Join("\n", b.Hp.Select(h => $"{h.Name}　{h.Hp:N0}　{CompactMode(h.Name)}" +
                (h.HiddenHp is long hidden ? $"　隐秘 {hidden:N0}" : "")));
            var panel = details.Health.Panel!;
            string abilities = string.Join("\n", panel.NormalAbilities.Concat(panel.HiddenAbilities)
                .Select(a => a.SkillName + a.Body.Replace("<", "").Replace(">", "")));
            if (panel.HiddenAbilities.Count > 0) abilities += "\n隐秘核心";
            return new Entry(b.Name, string.Join(" · ", panel.Tags), b.Description ?? "", b.IconPath, "能力", abilities)
                { BossDetails = details, HealthSearchText = hp };
        }));
        foreach (var row in _rows) row.UpdateHealthReference(runEnemy.CurrentMode);
    }

    private void OnRunModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var row in _rows) row.UpdateHealthReference(_runEnemy!.CurrentMode);
        if (BossDetailsHost.Content is BossDetails details) details.Health.CurrentMode = _runEnemy!.CurrentMode;
    }

    private void SetEntries(string hint, IEnumerable<Entry> rows)
    {
        SearchHint.Text = hint;
        _rows = rows as Entry[] ?? rows.ToArray();
        if (SearchBox.Text.Length == 0 && !_filters.Any(g => g.Options.Any(chip => chip.IsSelected)))
            Entries.ItemsSource = _rows;
        else ApplyFilters();
    }

    private sealed record FilterGroup(string Label, FilterChip[] Options, Func<Entry, string, bool> Matches);

    private FilterGroup[] _filters = [];
    private bool _resetting;

    private FilterGroup Group(string label, Func<Entry, string, bool> matches, params (string Label, string Value)[] options)
        => new(label, options.Select(o => new FilterChip(FilterChipKind.Category, o.Value, o.Label,
            _ => { if (!_resetting) ApplyFilters(); })).ToArray(), matches);

    private void SetFilters(params FilterGroup[][] rows)
    {
        var selected = _filters.SelectMany(g => g.Options).Where(c => c.IsSelected).Select(c => c.Value).ToHashSet();
        _filters = rows.SelectMany(row => row).ToArray();
        _resetting = true;
        foreach (var chip in _filters.SelectMany(g => g.Options)) chip.IsSelected = selected.Contains(chip.Value);
        _resetting = false;
        FilterRows.ItemsSource = rows;
        FilterBar.Visibility = Visibility.Visible;
        ResetFilters.Visibility = Visibility.Collapsed;
    }

    private void OnResetFilters(object sender, RoutedEventArgs e)
    {
        _resetting = true;
        foreach (var group in _filters)
            foreach (var chip in group.Options) chip.IsSelected = false;
        _resetting = false;
        ApplyFilters();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        string query = SearchBox.Text.Trim();
        var selected = _filters.Select(group => (group.Matches, Values: group.Options
            .Where(chip => chip.IsSelected).Select(chip => chip.Value).ToArray()))
            .Where(group => group.Values.Length > 0).ToArray();
        ResetFilters.Visibility = selected.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Entries.ItemsSource = _rows.Where(row =>
            selected.All(group => group.Values.Any(value => group.Matches(row, value))) &&
            (SearchMatch.Matches(query, row.Title, row.Strategy?.Initiator)
            || row.BossDetails?.Boss.Aliases.Any(alias => SearchMatch.Matches(query, alias)) == true
            || row.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Details.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.HealthSearchText.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Bounty?.RewardLabel.Contains(query, StringComparison.OrdinalIgnoreCase) == true
            || row.Bounty?.Tag.Contains(query, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
    }
}
