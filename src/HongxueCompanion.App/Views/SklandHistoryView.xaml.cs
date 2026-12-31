using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView : UserControl
{
    private SklandAccountSession accountSession = null!;
    private SklandCredential? credential => accountSession?.Current;
    private CancellationTokenSource? currentSync;
    private Dictionary<string, SklandCareerSummary> careers = [];
    private SklandHistoryCache cache = null!;
    private SklandAvatarCache avatars = null!;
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
        ShowSection();
        Chart.MatchSelected += OpenMatch;
        StrategyOrder.SelectionChanged += (_, _) => RefreshStrategies();
        BondOrder.SelectionChanged += (_, _) => RefreshBonds();
        OperatorOrder.SelectionChanged += (_, _) => RefreshOperators();
        Unloaded += (_, _) => CloseDetails();
    }

    internal void Configure(SklandAccountSession session, SklandHistoryCache historyCache,
        SklandAvatarCache avatarCache,
        Func<IReadOnlyDictionary<string, string>, SklandHistoryService> catalogue, Func<IReadOnlyList<BossInfo>> bossData,
        Func<IReadOnlyList<PlannerCovenantItem>> covenantDetails,
        Func<Lineup, string, Task> openEditor, Func<Lineup, Task> openPublish)
    {
        accountSession = session;
        session.Changed += source =>
        {
            if (source == this) return;
            currentSync?.Cancel();
            syncAttemptedThisSession = false;
            if (service != null) LoadArchive(credential?.ArchiveKey);
            UpdateAccountButton();
        };
        cache = historyCache;
        avatars = avatarCache;
        createService = catalogue;
        bosses = bossData;
        covenants = covenantDetails;
        import = openEditor;
        publish = openPublish;
        IsVisibleChanged += async (_, e) =>
        {
            if (!(bool)e.NewValue)
            {
                CloseDetails();
                return;
            }
            UpdateAccountButton();
            if (initialization?.IsCompletedSuccessfully == true) RefreshLocalRuns();
            else await (initialization ??= LoadLocalAsync());
            if (IsVisible && !syncAttemptedThisSession && credential != null && !working
                && (profile == null || DateTimeOffset.Now - profile.UpdatedAt >= TimeSpan.FromMinutes(15)))
                await SyncAsync(credential.ActivityId);
        };
    }

    private GameDataSnapshot? _gameData;

    internal void ReloadGameData(GameDataSnapshot data)
    {
        _gameData = data;
        loadout = data.LoadoutIcons;
        Boards = data.BoardData;
        Routes = data.RoundRoutes;
        if (service == null) return;
        service = createService(data.SkinAvatarMap);
        if (initialization?.IsCompletedSuccessfully == true) RefreshPage(preserveDetails: true);
    }

    private async Task LoadLocalAsync()
    {
        if (_gameData == null)
        {
            var resolver = DataAssetResolver.Builtin;
            var names = await new JsonDataStore(resolver).LoadSkinAvatarMapAsync();
            var icons = await LoadoutIconIndex.LoadAsync(resolver);
            loadout = _gameData?.LoadoutIcons ?? icons;
            service = createService(_gameData?.SkinAvatarMap ?? names);
        }
        else service = createService(_gameData.SkinAvatarMap);
        await accountSession.LoadAsync();
        LoadArchive(credential?.ArchiveKey);
        if (accountSession.LoadError != null)
        {
            AppLogger.Warn("Skland", "读取本机登录凭据失败。");
            SetStatus(accountSession.LoadError);
        }
        UpdateAccountButton();
    }

    private void LoadArchive(string? account)
    {
        try
        {
            ShowArchive(cache.Snapshot(account));
            SetStatus(account == null && records.Length > 0 ? "正在查看上次账号的本地存档" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLogger.Warn("Skland", $"读取本地战绩存档失败: {ex.GetType().Name}");
            ShowArchive(new(null, null, [], []));
            SetStatus("无法读取本地战绩存档。");
        }
    }

    private void ShowArchive(SklandHistorySnapshot snapshot, bool preserveDetails = false)
    {
        archiveAccount = snapshot.Account;
        records = snapshot.Records;
        ReadTimelines();
        profile = snapshot.Profile;
        careers = snapshot.Careers;
        RefreshScope(preserveDetails);
        DoctorAvatar.Show(Nickname.Text, avatars.Read(profile?.AvatarUrl));
    }

    private void SetStatus(string message, bool synced = false)
    {
        Status.Text = message;
        SyncBadge.Visibility = synced ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAccountButton()
    {
        AccountAction.ToolTip = credential == null ? "登录森空岛并同步" : credential.Role.Label;
        AccountAction.IsEnabled = RoleAction.IsEnabled = service != null && !working;
        SeasonFilter.IsEnabled = !working;
    }

    private async void OnAccountAction(object sender, RoutedEventArgs e)
    {
        if (working) return;
        if (credential != null && sender == AccountAction)
        {
            await SyncAsync(SeasonFilter.SelectedValue is string season && credential.ActivityId != "" ? season : credential.ActivityId);
            return;
        }

        working = true;
        UpdateAccountButton();
        try
        {
            if (!await accountSession.ManageAsync(Window.GetWindow(this), this)) return;
            if (credential == null)
            {
                SetStatus("已退出登录，保留本地战绩。");
                return;
            }
            if (archiveAccount != credential.ArchiveKey) LoadArchive(credential.ArchiveKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            AppLogger.Warn("Skland", $"更新本机登录凭据失败: {ex.GetType().Name}");
            SetStatus("无法更新本机凭据，请检查配置目录权限。");
            return;
        }
        finally
        {
            working = false;
            UpdateAccountButton();
        }
        await SyncAsync(credential.ActivityId);
    }

    private async Task SyncAsync(string activity)
    {
        if (credential == null || working) return;
        using var cancel = new CancellationTokenSource();
        currentSync = cancel;
        working = syncAttemptedThisSession = true;
        UpdateAccountButton();
        SetStatus("正在读取森空岛战绩…");
        var previousAvatar = profile?.AvatarUrl;
        string? nextAvatar = null;
        var operation = "同步战绩";
        try
        {
            var selected = credential;
            var result = await accountSession.Client.LoadAsync(selected.Cred, selected.Role.Uid, activity, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            var summary = result.Career;
            var name = summary.Nickname.Length > 0 ? summary.Nickname : selected.Role.Nickname;
            operation = "保存本地战绩存档";
            var snapshot = cache.SaveGarrison(selected.ArchiveKey, result, new(name, summary.AvatarUrl, DateTimeOffset.Now));
            operation = "保存本机赛季凭据";
            await accountSession.SaveSeasonAsync(selected, summary.ActivityId);
            cancel.Token.ThrowIfCancellationRequested();
            operation = "显示本地战绩存档";
            ShowArchive(snapshot, preserveDetails: true);
            var count = $"读取 {result.Records.Length} 局";
            SyncNotice.Text = $"已同步 · {count}";
            SetStatus($"同步完成 · {count}", synced: true);
            if (DoctorAvatar.Source == null) nextAvatar = summary.AvatarUrl;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
        catch (InvalidDataException ex)
        {
            AppLogger.Warn("Skland", $"{operation}失败: {ex.GetType().Name}");
            SetStatus((records.Length == 0 ? "同步失败。" : "同步失败，已保留本地战绩。") + ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            AppLogger.Warn("Skland", $"{operation}失败: {ex.GetType().Name}");
            SetStatus("无法保存本机战绩或登录信息，请检查配置目录权限。");
        }
        finally
        {
            currentSync = null;
            working = false;
            UpdateAccountButton();
        }
        if (nextAvatar == null) return;
        var photo = await avatars.DownloadChangedAsync(previousAvatar, nextAvatar);
        if (photo != null && profile?.AvatarUrl == nextAvatar) DoctorAvatar.Show(Nickname.Text, photo);
    }

    private void RefreshScope(bool preserveDetails = false)
    {
        updatingScope = true;
        var selected = credential?.ActivityId;
        var official = careers.Values.SelectMany(c => c.Seasons).DistinctBy(s => s.Id).ToDictionary(s => s.Id, s => s.Label);
        var seasons = records.Select(SklandSeasonStatistics.Season).Concat(careers.Keys).Concat(official.Keys)
            .Distinct().OrderDescending().ToList();
        if (timelines.Count > 0 && !seasons.Contains(SklandSeasonStatistics.SequenceOne))
            seasons.Add(SklandSeasonStatistics.SequenceOne);
        if (seasons.Count == 0) seasons.Add(SklandSeasonStatistics.SequenceOne);
        SeasonFilter.ItemsSource = seasons.Select(id => new HistoryChoice(id, official.GetValueOrDefault(id)
            ?? (id == SklandSeasonStatistics.SequenceOne ? "规程·序列I" : id))).ToArray();
        SeasonFilter.SelectedValue = selected != null && seasons.Contains(selected) ? selected : seasons[0];
        updatingScope = false;
        RefreshPhases(preserveDetails);
        Updated.Text = profile == null ? "" : $"更新于 {profile.UpdatedAt.LocalDateTime:MM-dd HH:mm}";
    }

    private async void OnSeasonChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingScope || service == null || SeasonFilter.SelectedValue is not string season) return;
        RefreshPhases();
        if (credential != null) await SyncAsync(season);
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
        if (RecordPanel != null && e.Source == SectionTabs) ShowSection();
    }

    private void ShowSection()
    {
        var season = SectionTabs.SelectedIndex == 0;
        SeasonColumn.Width = season ? new GridLength(0) : new GridLength(0.85, GridUnitType.Star);
        SeasonFilter.Visibility = season ? Visibility.Collapsed : Visibility.Visible;
        SeasonScroll.Visibility = season ? Visibility.Visible : Visibility.Collapsed;
        RecordPanel.Visibility = season ? Visibility.Collapsed : Visibility.Visible;
        if (DetailsCard.IsVisible) CloseDetails();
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
        if (preserveDetails && DetailsCard.IsVisible && DetailsCard.DataContext is HistoryCard active)
        {
            var id = active.Record.Id;
            if (IsLocal(active.Record))
                id = timelines.FirstOrDefault(pair => LocalRunTimelineStore.LocalId(pair.Value) == id).Key ?? id;
            if (records.FirstOrDefault(r => r.Id == id) is { } updated)
            {
                DetailsCard.DataContext = Card(updated);
                RenderTimeline(updated);
            }
            else if (!timelines.ContainsKey(id)) CloseDetails();
        }
        else CloseDetails();

        var selected = StrategyFilter.SelectedValue as string;
        List<HistoryChoice> strategies = [new("", "全部策略")];
        strategies.AddRange(scoped.Where(r => r.StrategyId.Length > 0).GroupBy(r => r.StrategyId)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new HistoryChoice(g.Key, $"{g.First().Names?.Strategies.GetValueOrDefault(g.Key) ?? service!.StrategyName(g.Key)}（{g.Count()} 场）")));
        updatingScope = true;
        StrategyFilter.ItemsSource = strategies;
        StrategyFilter.SelectedValue = strategies.Any(s => s.Id == selected) ? selected : "";
        updatingScope = false;
        ApplyRecordFilters(preserveDetails);
        RefreshSeason();
    }

    private HistoryCard Card(SklandHistoryRecord row) => new(row, service!, loadout, bosses(), covenants())
    {
        BossHighlight = BossDamageReport.HighlightFor(timelines.GetValueOrDefault(row.Id))
    };

    private void ApplyRecordFilters(bool preserveDetails = false)
    {
        var strategy = StrategyFilter.SelectedValue as string;
        var local = timelines.Where(pair => pair.Key == LocalRunTimelineStore.LocalId(pair.Value))
            .Select(pair => LocalRunTimelineStore.LocalRecord(pair.Value))
            .Where(row => SklandSeasonStatistics.InPhase(row, (string)SeasonFilter.SelectedValue, (string)PhaseFilter.SelectedValue));
        var listed = scoped.Concat(local).OrderByDescending(r => r.PlayedAt).ToArray();
        var filtered = listed.Where(row => ModeFilter.SelectedIndex switch
        {
            1 => row.Mode == SklandHistoryMode.Cooperative,
            2 => row.Mode == SklandHistoryMode.Solo,
            3 => row.Mode == SklandHistoryMode.Solo && (row.Difficulty.Equals("FAST", StringComparison.OrdinalIgnoreCase) || row.Difficulty == "极速模拟"),
            _ => true
        }).Where(row => ResultFilter.SelectedIndex switch
        {
            1 => row.Success, 2 => !row.Success && !IsLocal(row), 3 => row.IsFavorite || row.IsOfficialFavorite,
            4 => row.IsOfficialFavorite, _ => true
        }).Where(row => string.IsNullOrEmpty(strategy) || row.StrategyId == strategy).Select(Card).ToArray();
        if (!preserveDetails && SectionTabs.SelectedIndex == 1 && DetailsCard.DataContext is HistoryCard current
            && !filtered.Any(card => card.Record.Id == current.Record.Id)) CloseDetails();
        Cards.ItemsSource = filtered;
        CountText.Text = $"显示 {filtered.Length} / {listed.Length} 局";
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
        {
            AppLogger.Warn("Skland", $"保存本地战绩收藏失败: {ex.GetType().Name}");
            SetStatus("收藏保存失败。" + ex.Message);
        }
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
        RenderTimeline(card.Record, opening: true);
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
        TimelinePanel.Children.Clear();
        LocalOverview.Children.Clear();
        OfficialBossOverview.Children.Clear();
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

    private sealed record IconEntry(string Name, string? IconPath, object? Details = null, string Badge = "", bool IsHidden = false);
    private sealed record Member(IconEntry Portrait, bool IsElite, IconEntry?[] EquipmentSlots, IconEntry Skill, IconEntry Module);

    private sealed class HistoryCard
    {
        public HistoryCard(SklandHistoryRecord record, SklandHistoryService catalogue, LoadoutIconIndex loadout,
            IReadOnlyList<BossInfo> bosses, IReadOnlyList<PlannerCovenantItem> covenants)
        {
            Record = record;
            var strategy = catalogue.FindStrategy(record.StrategyId);
            Strategy = new(!IsOfficial ? "本地复盘" : strategy?.Name ?? record.Names?.Strategies.GetValueOrDefault(record.StrategyId) ?? (record.StrategyId.Length == 0 ? "策略未记录" : record.StrategyId), strategy?.IconPath, strategy);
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
                var moduleName = OperatorHoverContext.ModuleDisplayName(member.ModuleId,
                    record.Names?.Modules.GetValueOrDefault(member.ModuleId), module?.Name);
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
            var detailBonds = record.Covenants.Where(b => !b.IsStunt).Select(b =>
            {
                var layer = b.Layer > 0 ? $"{b.Layer} 层" : "";
                var activation = b.Activate > 0 ? $"激活 {b.Activate}" : "";
                return Bond(catalogue.CovenantName(record, b.Id), (layer + " " + activation).Trim());
            }).ToList();
            var stunt = CovenantCalculator.StuntGrade(Members.Count(m => m.IsElite));
            if (stunt.Length > 0) detailBonds.Add(Bond(CovenantCalculator.StuntName, stunt));
            Covenants = detailBonds.ToArray();
            CompactSlots = Slots.Take(8).ToArray();
            CompactCovenants = record.Covenants.Where(b => b.IsStacking).OrderByDescending(b => b.Layer)
                .Select((b, i) => Bond(catalogue.CovenantName(record, b.Id), i == 0 ? b.Layer.ToString() : "")).ToArray();
            List<string> hidden = [];
            Bosses = record.Bosses.Select(boss =>
            {
                var model = SklandHistoryService.FindBoss(boss.Id, bosses);
                var name = model?.Name ?? record.Names?.Bosses.GetValueOrDefault(boss.Id) ?? "未知首领";
                var state = boss.IsKilled ? "已击杀" : "未击杀";
                var isHidden = SklandSeasonStatistics.IsHiddenBoss(boss);
                if (isHidden) hidden.Add($"{name}（{state}）");
                var displayName = isHidden ? "隐秘 · " + name : name;
                var details = model == null ? null : new BossDetails(model, displayName);
                details?.Health.SelectHistoryDifficulty(SklandSeasonStatistics.Difficulty(record));
                return new IconEntry(displayName, model?.IconPath, details, state, isHidden);
            }).OrderBy(b => b.IsHidden).ToArray();
            HiddenBossText = hidden.Count == 0 ? "" : "隐秘 Boss：" + string.Join("、", hidden);
            if (record.TrophyBadge.Length > 0)
                TrophyChange = $"{record.TrophyBefore} → {record.TrophyAfter} ({record.TrophyBadge})";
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
        public bool IsOfficial => !IsLocal(Record);
        public string Result => !IsOfficial ? "本地记录" : Record.Success ? "模拟完成" : "模拟中断";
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
        public string Difficulty => Record.DifficultyLabel;
        public string HiddenBossText { get; }
        public string TitleText => string.IsNullOrWhiteSpace(Record.Title) ? "" : $"单局称号：{Record.Title}";
        private string TrophyChange { get; } = "";
        public string TrophySummary => TrophyChange.Length == 0 ? "" : $"奖杯变动：{TrophyChange}";
        public string TrophyDetail => TrophyChange.Length == 0 ? "" : $"奖杯 {TrophyChange}";
        public string? BossHighlight { get; init; }
        public bool HasBossHighlight => BossHighlight != null;
        public bool HasMatchExtras => HasBossHighlight || TitleText.Length > 0 || TrophyChange.Length > 0 || HiddenBossText.Length > 0 || Record.IsOfficialFavorite;
        public string OfficialFavorite => Record.IsOfficialFavorite ? "森空岛已收藏" : "";
        public string Cooperation => Record.Mode == SklandHistoryMode.Cooperative && Record.TeamComplete > 0 ? "协作通关" : "";
        public string SyncCount => Record.SyncCnt > 0 ? $"三连次数 {Record.SyncCnt}" : "";
        public string Version => IsOfficial ? SklandSeasonStatistics.RecordVersionName(Record) : "逐回合复盘";
        public string Star => Record.IsFavorite ? "★" : "☆";
        public string FavoriteLabel => Record.IsFavorite ? "已收藏" : "收藏";
        public string Coins => Record.CoinSpent?.ToString() ?? "—";
        public string Kills => Record.Kills?.ToString() ?? "—";
        public string SquadTitle => Record.Success ? "通关干员" : "最终阵容";

        private static readonly string[] TierBadges = ["I", "II", "III", "IV", "V", "VI"];
        private static string TierBadge(int? tier) => tier is >= 1 and <= 6 ? TierBadges[tier.Value - 1] : "";
    }
}
