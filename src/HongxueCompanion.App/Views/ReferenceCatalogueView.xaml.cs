using System.ComponentModel;
using System.IO;
using System.Text.Json;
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

public sealed record CodexBounty(string Id, string Title, string Subtitle, string Text, string Tag,
    int Amount, int Rounds, string Condition, string Icon, string Mechanism)
{
    public string? RewardText => TooltipTextFormatter.BountyReward(Amount, Text) is int reward ? $"+{reward} 资金" : null;

    public (List<string> Tags, List<string> Descriptions) SplitMechanisms()
    {
        var tags = new List<string>();
        var descriptions = new List<string>();
        foreach (var line in Mechanism.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length <= 10 && line.IndexOfAny(['，', '。', '：']) < 0) tags.Add(line);
            else descriptions.Add(line);
        }
        return (tags, descriptions);
    }

    public string DurationLabel => Rounds switch { 1 => "下场", 2 => "两场", _ => "每场" };
    public string RewardLabel => Condition switch { "击杀" => "击倒得", "完美" => "完美得", _ => "无奖励" };

    private static readonly Lazy<CodexBounty[]> Entries = new(ReadEntries);
    public static CodexBounty[] Load() => Entries.Value;

    private static CodexBounty[] ReadEntries()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "data", "bounties.json"));
        using var json = JsonDocument.Parse(file);
        return json.RootElement.GetProperty("entries").Deserialize<CodexBounty[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }
}

internal sealed class BossDetails(BossInfo boss)
{
    public BossInfo Boss { get; } = boss;
    public BossHealthViewModel Health { get; } = CreateHealth(boss);

    private static BossHealthViewModel CreateHealth(BossInfo boss)
    {
        var health = new BossHealthViewModel();
        health.SetBoss(boss);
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
    private Func<string, (int Level, Operator[] Members)>? _aidPool;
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
        Entries.GroupStyle.Add((GroupStyle)FindResource("StrategyGroups"));
        Entries.Items.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Entry.Category)));
        var portraits = await Task.Run(() => _rows.Select(row => LocalPathToImageConverter.LoadCached(row.Icon)).ToArray()).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() =>
        {
            for (int i = 0; i < portraits.Length; i++) _rows[i].SetPortrait(portraits[i]);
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

    private void ShowDetails(Button portrait, bool pin = false)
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
        Entries.Tag = DetailsCard.DataContext = portrait.DataContext;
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
            return (level, AidMembers(covenant, level, operators, unavailable));
        };
        _tacticRows = tactics.Select(t => new Entry(t.Name, t.Category, t.Effect, t.IconPath, "",
            t.IsTeamShared ? "全队共享" : "") { Tactic = t }).ToArray();
        EnemySegment.Content = $"敌人轮选 {bounties.Count}";
        TacticSegment.Content = $"联合增益 {tactics.Count}";
        DecisionSegment.Visibility = Visibility.Visible;
        PinBadge.CornerRadius = new CornerRadius(10);
        SetBounties(bounties);
        DecisionSegment.SelectionChanged += OnDecisionChanged;
    }

    internal static Operator[] AidMembers(string covenant, int level, IReadOnlyList<Operator> operators,
        Func<string, bool> unavailable) => operators
        .Where(op => op.CoreCovenants.Contains(covenant) && op.IsAvailableForPlanning && !op.IsTierPending
            && (level == 0 || op.Tier <= level) && !unavailable(op.Name))
        .OrderBy(op => op.Tier).ThenBy(op => op.Name, StringComparer.Ordinal).ToArray();

    internal void RefreshAidPool()
    {
        if (Entries.Tag is not Entry { Tactic.AidCovenant: { Length: > 0 } covenant })
        {
            AidSection.Visibility = Visibility.Collapsed;
            return;
        }
        var (level, members) = _aidPool!(covenant);
        AidHeading.Text = level == 0 ? $"全部可选 · {members.Length} 人" : $"当前 {level} 本可随机 · {members.Length} 人";
        AidOperators.ItemsSource = members;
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
        ShowDecisionPage(false);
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

    internal void SetBosses(IReadOnlyList<BossInfo> bosses, EnemyViewModel runEnemy)
    {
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
            string hp = string.Join("\n", b.Hp.Select(h => $"{h.Name}　{h.Hp:N0}" +
                (h.HiddenHp is long hidden ? $"　隐秘 {hidden:N0}" : "")));
            var panel = details.Health.Panel!;
            string abilities = string.Join("\n", panel.NormalAbilities.Concat(panel.HiddenAbilities)
                .Select(a => a.SkillName + a.Body.Replace("<", "").Replace(">", "")));
            if (panel.HiddenAbilities.Count > 0) abilities += "\n隐秘核心";
            return new Entry(b.Name, string.Join(" · ", panel.Tags), b.Description ?? "", b.IconPath, "能力", abilities)
                { BossDetails = details, HealthSearchText = hp };
        }));
    }

    private void OnRunModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (BossDetailsHost.Content is BossDetails details) details.Health.CurrentMode = _runEnemy!.CurrentMode;
    }

    private void SetEntries(string hint, IEnumerable<Entry> rows)
    {
        SearchHint.Text = hint;
        _rows = rows as Entry[] ?? rows.ToArray();
        Entries.ItemsSource = _rows;
    }

    private sealed record FilterGroup(string Label, FilterChip[] Options, Func<Entry, string, bool> Matches);

    private FilterGroup[] _filters = [];
    private bool _resetting;

    private FilterGroup Group(string label, Func<Entry, string, bool> matches, params (string Label, string Value)[] options)
        => new(label, options.Select(o => new FilterChip(FilterChipKind.Category, o.Value, o.Label,
            _ => { if (!_resetting) ApplyFilters(); })).ToArray(), matches);

    private void SetFilters(params FilterGroup[][] rows)
    {
        _filters = rows.SelectMany(row => row).ToArray();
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
