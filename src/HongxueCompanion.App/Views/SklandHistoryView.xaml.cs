using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView : UserControl
{
    private SklandBrowseView browse = null!;
    private SklandHistoryCache cache = null!;
    private Func<IReadOnlyDictionary<string, string>, SklandHistoryService> createService = null!;
    private Func<IReadOnlyList<BossInfo>> bosses = null!;
    private Func<IReadOnlyList<PlannerCovenantItem>> covenants = null!;
    private Func<Lineup, string, Task> import = null!;
    private Func<Lineup, Task> publish = null!;
    private SklandHistoryService? service;
    private LoadoutIconIndex loadout = new([], []);
    private SklandHistoryRecord[] records = [];
    private Task? initialization;
    private bool updatingScope;
    private string? archiveAccount;
    private SklandHistoryAccount? profile;
    private SklandHistoryRecord[] scoped = [];
    private string defaultChartDifficulty = "";
    private bool updatingChartFilters;
    private bool working;
    private int accountRevision;
    private bool syncAttemptedThisSession;
    private Button? detailAnchor;
    private ScrollViewer? originScroll;
    private double originOffset;

    public SklandHistoryView()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !DetailsCard.IsVisible) return;
            CloseDetails();
            e.Handled = true;
        };
        Chart.MatchSelected += OpenMatch;
        StrategyOrder.SelectionChanged += (_, _) => RefreshStrategies();
        BondOrder.SelectionChanged += (_, _) => RefreshBonds();
        OperatorOrder.SelectionChanged += (_, _) => RefreshOperators();
        Unloaded += (_, _) => CloseDetails();
    }

    internal void Configure(SklandBrowseView sharedAccount, SklandHistoryCache historyCache,
        Func<IReadOnlyDictionary<string, string>, SklandHistoryService> catalogue, Func<IReadOnlyList<BossInfo>> bossData,
        Func<IReadOnlyList<PlannerCovenantItem>> covenantDetails,
        Func<Lineup, string, Task> openEditor, Func<Lineup, Task> openPublish)
    {
        browse = sharedAccount;
        cache = historyCache;
        createService = catalogue;
        bosses = bossData;
        covenants = covenantDetails;
        import = openEditor;
        publish = openPublish;
        browse.AccountChanged += OnAccountChanged;
        browse.AccountRestoreChanged += OnAccountRestoreChanged;
        IsVisibleChanged += async (_, e) =>
        {
            if (!(bool)e.NewValue)
            {
                CloseDetails();
                return;
            }
            UpdateAccountButton();
            await (initialization ??= LoadLocalAsync());
            if (!IsVisible) return;
            await browse.EnsureAccountRestoredAsync();
            await TryAutoSyncAsync();
        };
    }

    private async Task LoadLocalAsync()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "data");
        Dictionary<string, string> avatarNames;
        try
        {
            var data = new JsonDataStore(directory);
            avatarNames = await data.LoadSkinAvatarMapAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { avatarNames = []; }
        try { loadout = await LoadoutIconIndex.LoadAsync(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { System.Diagnostics.Trace.TraceWarning("无法加载技能与模组图标索引。" + ex.Message); }
        service = createService(avatarNames);
        LoadArchive(browse.SignedSession?.AccountId);
        UpdateAccountButton();
    }

    private async void OnAccountChanged(string? account)
    {
        accountRevision++;
        syncAttemptedThisSession = false;
        UpdateAccountButton();
        if (service == null) return;
        LoadArchive(account);
        await TryAutoSyncAsync();
    }

    private async void OnAccountRestoreChanged()
    {
        UpdateAccountButton();
        await TryAutoSyncAsync();
    }

    private void LoadArchive(string? account)
    {
        try
        {
            var snapshot = account == null ? cache.Snapshot(null) : cache.SelectAccountSnapshot(account);
            archiveAccount = snapshot.Account;
            profile = snapshot.Profile;
            records = snapshot.Records;
            SetStatus(account is null && records.Length > 0 ? "正在查看上次账号的本地存档" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            archiveAccount = null;
            profile = null;
            records = [];
            SetStatus("无法读取本地战绩存档。" + ex.Message);
        }
        CloseDetails();
        RefreshScope();
    }

    private void SetStatus(string message, bool synced = false)
    {
        Status.Text = message;
        SyncBadge.Visibility = synced ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAccountButton()
    {
        var session = browse.SignedSession;
        AccountAction.Content = browse.IsRestoringAccount ? "正在连接…" : "同步战绩";
        AccountAction.ToolTip = session == null ? "使用森空岛官网登录" : $"当前账号：{session.Nickname}";
        AccountAction.IsEnabled = service != null && !working && !browse.IsRestoringAccount;
    }

    private Task TryAutoSyncAsync() => IsVisible && service != null && !working && !browse.IsRestoringAccount
        && !syncAttemptedThisSession && browse.SignedSession != null ? SyncAsync(interactive: false) : Task.CompletedTask;

    private async void OnAccountAction(object sender, RoutedEventArgs e)
    {
        if (AccountAction.IsEnabled) await SyncAsync(interactive: true);
    }

    private async Task SyncAsync(bool interactive)
    {
        var revision = accountRevision;
        working = true;
        UpdateAccountButton();
        try
        {
            if (browse.SignedSession == null && interactive)
            {
                SetStatus("正在连接森空岛…");
                if (!await browse.ConnectAsync())
                {
                    SetStatus("未完成登录。" + browse.Status.Text);
                    return;
                }
            }
            if (browse.SignedSession is not { AccountId: { } owner } session) return;
            revision = accountRevision;
            syncAttemptedThisSession = true;
            if (interactive) SetStatus("正在读取森空岛战绩…");
            var fetched = await session.LoadHistoryAsync(owner);
            if (accountRevision != revision || browse.SignedSession?.AccountId != owner) return;
            var updated = new SklandHistoryAccount(session.Nickname ?? "", session.AvatarUrl, DateTimeOffset.Now);
            records = cache.MergeAndSave(owner, fetched, updated);
            profile = updated;
            archiveAccount = owner;
            RefreshScope(preserveDetails: true);
            SetStatus($"同步完成 · 读取 {fetched.Length} 局", synced: true);
        }
        catch (TimeoutException)
        {
            if (revision == accountRevision) SetStatus(records.Length == 0 ? "同步战绩超时，请重试。" : "本次同步超时，已保留本地战绩。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or COMException)
        {
            if (revision == accountRevision) SetStatus((records.Length == 0 ? "同步失败。" : "同步失败，已保留本地战绩。") + ex.Message);
        }
        finally
        {
            working = false;
            UpdateAccountButton();
        }
        await TryAutoSyncAsync();
    }

    private void RefreshScope(bool preserveDetails = false)
    {
        updatingScope = true;
        var selected = SeasonFilter.SelectedValue as string;
        var seasons = records.Select(SklandSeasonStatistics.Season).Distinct().OrderDescending().ToList();
        if (seasons.Count == 0) seasons.Add(SklandSeasonStatistics.SequenceOne);
        SeasonFilter.ItemsSource = seasons.Select(id => new HistoryChoice(id, id == SklandSeasonStatistics.SequenceOne ? "规程·序列I" : id)).ToArray();
        SeasonFilter.SelectedValue = selected != null && seasons.Contains(selected) ? selected : seasons[0];
        updatingScope = false;
        RefreshPhases(preserveDetails);
        var nickname = browse.SignedSession?.Nickname ?? profile?.Nickname;
        Nickname.Text = !string.IsNullOrWhiteSpace(nickname) ? nickname : archiveAccount != null ? "本地战绩账号" : "森空岛账号";
        AvatarInitial.Text = System.Globalization.StringInfo.GetNextTextElement(Nickname.Text);
        var avatar = browse.SignedSession?.AvatarUrl ?? profile?.AvatarUrl;
        Avatar.ImageSource = Uri.TryCreate(avatar, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? new System.Windows.Media.Imaging.BitmapImage(url) : null;
        Updated.Text = profile == null ? "" : $"更新于 {profile.UpdatedAt.LocalDateTime:MM-dd HH:mm}";
    }

    private void OnSeasonChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingScope && service != null) RefreshPhases();
    }

    private void RefreshPhases(bool preserveDetails = false)
    {
        updatingScope = true;
        var phase = PhaseFilter.SelectedValue as string;
        var phases = SklandSeasonStatistics.Phases((string)SeasonFilter.SelectedValue, records);
        PhaseFilter.ItemsSource = phases;
        PhaseFilter.SelectedValue = phases.Any(p => p.Id == phase) ? phase : "";
        updatingScope = false;
        RefreshPage(preserveDetails);
    }

    private void OnSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecordPanel == null) return;
        var season = SectionTabs.SelectedIndex == 0;
        SeasonScroll.Visibility = season ? Visibility.Visible : Visibility.Collapsed;
        RecordPanel.Visibility = season ? Visibility.Collapsed : Visibility.Visible;
        CloseDetails();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingScope || service == null) return;
        if (sender == PhaseFilter) RefreshPage();
        else ApplyRecordFilters();
    }

    private void RefreshPage(bool preserveDetails = false)
    {
        scoped = records.Where(row => SklandSeasonStatistics.InPhase(row, (string)SeasonFilter.SelectedValue,
            (string)PhaseFilter.SelectedValue)).ToArray();
        if (preserveDetails && DetailsCard.IsVisible && DetailsCard.DataContext is HistoryCard active
            && records.FirstOrDefault(r => r.Id == active.Record.Id) is { } updated)
            DetailsCard.DataContext = Card(updated);
        else
            CloseDetails();

        var selected = StrategyFilter.SelectedValue as string;
        List<HistoryChoice> strategies = [new("", "全部策略")];
        strategies.AddRange(scoped.Where(r => r.StrategyId.Length > 0).GroupBy(r => r.StrategyId)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new HistoryChoice(g.Key, $"{service!.StrategyName(g.Key)}（{g.Count()} 场）")));
        updatingScope = true;
        StrategyFilter.ItemsSource = strategies;
        StrategyFilter.SelectedValue = strategies.Any(s => s.Id == selected) ? selected : "";
        updatingScope = false;
        ApplyRecordFilters(preserveDetails);
        RefreshSeason();
    }

    private HistoryCard Card(SklandHistoryRecord row) => new(row, service!, loadout, bosses(), covenants());

    private void ApplyRecordFilters(bool preserveDetails = false)
    {
        var strategy = StrategyFilter.SelectedValue as string;
        var filtered = scoped.Where(row => ModeFilter.SelectedIndex switch
        {
            1 => row.Mode == SklandHistoryMode.Cooperative,
            2 => row.Mode == SklandHistoryMode.Solo,
            3 => row.Mode == SklandHistoryMode.Solo && row.Difficulty.Equals("FAST", StringComparison.OrdinalIgnoreCase),
            _ => true
        }).Where(row => ResultFilter.SelectedIndex switch
        {
            1 => row.Success, 2 => !row.Success, 3 => row.IsFavorite, _ => true
        }).Where(row => string.IsNullOrEmpty(strategy) || row.StrategyId == strategy).Select(Card).ToArray();
        if (!preserveDetails && SectionTabs.SelectedIndex == 1 && DetailsCard.DataContext is HistoryCard current
            && !filtered.Any(card => card.Record.Id == current.Record.Id)) CloseDetails();
        Cards.ItemsSource = filtered;
        CountText.Text = $"显示 {filtered.Length} / {scoped.Length} 局";
        FilterHint.Text = filtered.Length > 0 ? "" : records.Length > 0 ? "没有符合筛选条件的对局。" : "暂无卫戍战绩。";
    }

    private void OnFavorite(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var card = (HistoryCard)((Button)sender).DataContext;
        try
        {
            records = cache.ToggleFavorite(archiveAccount!, card.Record.Id);
            scoped = scoped.Select(row => row.Id == card.Record.Id ? records.First(r => r.Id == row.Id) : row).ToArray();
            if (DetailsCard.DataContext is HistoryCard active && active.Record.Id == card.Record.Id)
                DetailsCard.DataContext = Card(records.First(r => r.Id == card.Record.Id));
            ApplyRecordFilters();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { SetStatus("收藏保存失败。" + ex.Message); }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var card = (HistoryCard)((FrameworkElement)sender).DataContext;
        var draft = service!.ToLineupDraft(card.Record);
        await import(draft.Lineup, draft.Notice);
    }

    private async void OnPublish(object sender, RoutedEventArgs e)
    {
        var card = (HistoryCard)((FrameworkElement)sender).DataContext;
        var draft = service!.ToLineupDraft(card.Record);
        draft.Lineup.Id = "skland-history-" + card.Record.Id;
        SetStatus(draft.Notice);
        await publish(draft.Lineup);
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (button.DataContext is Preference preference) OpenMatch(button, preference.Best);
        else ShowDetails(button, (HistoryCard)button.DataContext);
    }

    private void OpenMatch(Button button, SklandHistoryRecord record) => ShowDetails(button, Card(record));

    private void ShowDetails(Button button, HistoryCard card)
    {
        detailAnchor = button;
        originScroll = SectionTabs.SelectedIndex == 0 ? SeasonScroll
            : (ScrollViewer)Cards.Template.FindName("PART_ScrollViewer", Cards);
        originOffset = originScroll.VerticalOffset;
        DetailTip.Close();
        MemberDetails.IsExpanded = false;
        LayerPopup.IsOpen = false;
        DetailsCard.DataContext = card;
        Overview.Visibility = Visibility.Hidden;
        DetailsCard.Visibility = Visibility.Visible;
        DetailsScroll.ScrollToTop();
        BackButton.Focus();
    }

    private void OnBack(object sender, RoutedEventArgs e) => CloseDetails();

    internal void CloseDetails()
    {
        LayerPopup.IsOpen = false;
        DetailTip.Close();
        MemberDetails.IsExpanded = false;
        DetailsCard.Visibility = Visibility.Collapsed;
        Overview.Visibility = Visibility.Visible;
        DetailsCard.DataContext = null;
        if (detailAnchor?.IsVisible == true) detailAnchor.Focus();
        originScroll?.ScrollToVerticalOffset(originOffset);
        detailAnchor = null;
        originScroll = null;
    }

    private HoverDetails DetailTip => (HoverDetails)FindResource("HistoryDetailTip");

    private void OnDetailsOpening(object sender, ToolTipEventArgs e)
    {
        e.Handled = true;
        var element = (ContentControl)sender;
        if (element.Content is not IconEntry entry || entry.Name.Length == 0) return;
        DetailTip.Open(element, entry.Details ?? entry.Name, (DataTemplate)FindResource(entry.Details switch
        {
            OperatorHoverContext => "HistoryOperatorDetails",
            Strategy => "HistoryStrategyDetails",
            Equipment => "HistoryEquipmentDetails",
            PlannerCovenantItem => "ScrollableCovenantDetails",
            BossDetails => "HistoryBossDetails",
            _ => "CovenantNameOnly"
        }));
    }

    private sealed record IconEntry(string Name, string? IconPath, object? Details = null, string Badge = "");
    private sealed record Member(IconEntry Portrait, bool IsElite, IconEntry?[] EquipmentSlots, IconEntry Skill, IconEntry Module);

    private sealed class HistoryCard
    {
        public HistoryCard(SklandHistoryRecord record, SklandHistoryService catalogue, LoadoutIconIndex loadout,
            IReadOnlyList<BossInfo> bosses, IReadOnlyList<PlannerCovenantItem> covenants)
        {
            Record = record;
            var strategy = catalogue.FindStrategy(record.StrategyId);
            Strategy = new(strategy?.Name ?? (record.StrategyId.Length == 0 ? "策略未记录" : record.StrategyId), strategy?.IconPath, strategy);
            IconEntry Gear(string id)
            {
                var item = catalogue.FindEquipment(record, id);
                return new(catalogue.EquipmentName(record, id), item?.IconPath, item, TierBadge(item?.Tier));
            }
            Members = catalogue.SortOperators(record).Select(pair =>
            {
                var (member, op) = pair;
                var name = op?.Name ?? record.Names?.Operators.GetValueOrDefault(member.CharId) ?? member.CharId;
                var skill = loadout.Skills.GetValueOrDefault(member.SkillId);
                var module = loadout.Modules.GetValueOrDefault(member.ModuleId);
                var equipment = new IconEntry?[Math.Max(2, member.EquipmentIds.Length)];
                for (int i = 0; i < member.EquipmentIds.Length; i++) equipment[i] = Gear(member.EquipmentIds[i]);
                var moduleName = record.Names?.Modules.GetValueOrDefault(member.ModuleId) ?? module?.Name;
                var context = op == null ? null : new OperatorHoverContext(op, member.SkillId, member.ModuleId,
                    moduleName, [], IsGuide: false);
                return new Member(new(name, op?.IconPath, context, TierBadge(op?.Tier)), member.IsElite, equipment,
                    new(record.Names?.Skills.GetValueOrDefault(member.SkillId) ?? skill?.Name ?? member.SkillId, skill?.IconPath),
                    new(moduleName ?? member.ModuleId, module?.IconPath));
            }).ToArray();
            Slots = new Member?[10];
            Array.Copy(Members, Slots, Math.Min(Members.Length, Slots.Length));
            Equipment = record.EquipmentIds.Select(Gear).ToArray();
            IconEntry Bond(string name, string badge) =>
                new(name, null, covenants.FirstOrDefault(c => c.Name == name), badge);
            var detailBonds = record.Covenants.Where(b => !b.IsStunt)
                .Select(b => Bond(catalogue.CovenantName(record, b.Id), b.Layer > 0 ? $"{b.Layer} 层" : "")).ToList();
            var stunt = CovenantCalculator.StuntGrade(Members.Count(m => m.IsElite));
            if (stunt.Length > 0) detailBonds.Add(Bond(CovenantCalculator.StuntName, stunt));
            Covenants = detailBonds.ToArray();
            CompactSlots = Slots.Take(8).ToArray();
            CompactCovenants = record.Covenants.Where(b => b.IsStacking).OrderByDescending(b => b.Layer)
                .Select((b, i) => Bond(catalogue.CovenantName(record, b.Id), i == 0 ? b.Layer.ToString() : "")).ToArray();
            Bosses = record.Bosses.Select(boss =>
            {
                var model = SklandHistoryService.FindBoss(boss.Id, bosses);
                var details = model == null ? null : new BossDetails(model);
                details?.Health.SelectHistoryDifficulty(Difficulty);
                return new IconEntry(model?.Name ?? boss.Id, model?.IconPath, details,
                    boss.IsKilled ? "已击杀" : "未击杀");
            }).ToArray();
        }

        public SklandHistoryRecord Record { get; }
        public IconEntry Strategy { get; }
        public Member[] Members { get; }
        public string MemberTitle => $"技能与模组明细（{Members.Length} 人）";
        public IconEntry[] CompactCovenants { get; }
        public Member?[] CompactSlots { get; }
        public Member?[] Slots { get; }
        public IconEntry[] Equipment { get; }
        public IconEntry[] Covenants { get; }
        public IconEntry[] Bosses { get; }
        public string Result => Record.Success ? "模拟完成" : "模拟中断";
        public string Mode => Record.Mode switch
        {
            SklandHistoryMode.Solo => "单人",
            SklandHistoryMode.Cooperative => "多人",
            _ => "模式未知"
        };
        public string Round => Record.PassRound?.ToString() ?? "—";
        private string Timestamp(string format)
        {
            var date = Record.PlayedAt?.LocalDateTime.ToString(format) ?? "时间未知";
            return Record.EndTime > Record.StartTime ? date + " · " + SklandSeasonStatistics.FormatDuration(SklandSeasonStatistics.Duration(Record)) : date;
        }
        public string ShortTime => Timestamp("MM-dd HH:mm");
        public string Time => Timestamp("yyyy-MM-dd HH:mm");
        public string Difficulty => SklandSeasonStatistics.Difficulty(Record);
        public string Version => SklandSeasonStatistics.RecordVersionName(Record);
        public string Star => Record.IsFavorite ? "★" : "☆";
        public string FavoriteLabel => Record.IsFavorite ? "已收藏" : "收藏";
        public string Coins => Record.CoinSpent?.ToString() ?? "—";
        public string Kills => Record.Kills?.ToString() ?? "—";
        public string SquadTitle => Record.Success ? "通关干员" : "最终阵容";

        private static readonly string[] TierBadges = ["I", "II", "III", "IV", "V", "VI"];
        private static string TierBadge(int? tier) => tier is >= 1 and <= 6 ? TierBadges[tier.Value - 1] : "";
    }
}
