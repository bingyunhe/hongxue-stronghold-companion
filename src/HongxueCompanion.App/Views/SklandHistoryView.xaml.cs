using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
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
    private string chartDifficulty = "";
    private string chartBond = "";
    private bool working;
    private int accountRevision;
    private bool syncedThisSession;
    private Window? popupOwner;
    private Button? detailAnchor;
    private bool pinned;

    public SklandHistoryView()
    {
        InitializeComponent();
        DetailsCard.SetValue(PanelToolTip.SideAnchorProperty, DetailsCard);
        DetailsPopup.CustomPopupPlacementCallback = (size, target, _) =>
        {
            var gap = 8 * VisualTreeHelper.GetDpi(this).DpiScaleX;
            return PanelToolTip.Sides(-size.Width - gap, target.Width + gap);
        };
        Chart.MatchSelected += OpenMatch;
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
        syncedThisSession = false;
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
            Status.Text = account is null && records.Length > 0 ? "正在查看上次账号的本地存档" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            archiveAccount = null;
            profile = null;
            records = [];
            Status.Text = "无法读取本地战绩存档。" + ex.Message;
        }
        CloseDetails();
        RefreshScope();
    }

    private void UpdateAccountButton()
    {
        var session = browse.SignedSession;
        AccountAction.Content = browse.IsRestoringAccount ? "正在连接…" : "同步战绩";
        AccountAction.ToolTip = session == null ? "使用森空岛官网登录" : $"当前账号：{session.Nickname}";
        AccountAction.IsEnabled = service != null && !working && !browse.IsRestoringAccount;
    }

    private Task TryAutoSyncAsync() => IsVisible && service != null && !working && !browse.IsRestoringAccount
        && !syncedThisSession && browse.SignedSession != null ? SyncAsync(interactive: false) : Task.CompletedTask;

    private async void OnAccountAction(object sender, RoutedEventArgs e)
    {
        if (AccountAction.IsEnabled) await SyncAsync(interactive: true);
    }

    private async Task SyncAsync(bool interactive)
    {
        working = true;
        UpdateAccountButton();
        try
        {
            if (browse.SignedSession == null && interactive)
            {
                Status.Text = "正在连接森空岛…";
                if (!await browse.ConnectAsync())
                {
                    Status.Text = "未完成登录。" + browse.Status.Text;
                    return;
                }
            }
            if (browse.SignedSession is not { AccountId: { } owner } session) return;
            var revision = accountRevision;
            syncedThisSession = true;
            if (interactive) Status.Text = "正在读取森空岛战绩…";
            var fetched = await session.LoadHistoryAsync(owner);
            if (accountRevision != revision || browse.SignedSession?.AccountId != owner) return;
            var updated = new SklandHistoryAccount(session.Nickname ?? "", session.AvatarUrl, DateTimeOffset.Now);
            records = cache.MergeAndSave(owner, fetched, updated);
            profile = updated;
            archiveAccount = owner;
            RefreshScope();
            Status.Text = $"同步完成 · 读取 {fetched.Length} 局";
        }
        catch (TimeoutException) { Status.Text = interactive ? "同步战绩超时，请重试。" : "自动同步超时，可稍后手动同步。"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or COMException)
        { Status.Text = (interactive ? "同步失败。" : "自动同步暂未完成，可稍后手动同步。") + ex.Message; }
        finally
        {
            working = false;
            UpdateAccountButton();
        }
        await TryAutoSyncAsync();
    }

    private void RefreshScope()
    {
        updatingScope = true;
        var selected = SeasonFilter.SelectedValue as string;
        var seasons = records.Select(SklandSeasonStatistics.Season).Distinct().OrderDescending().ToList();
        if (seasons.Count == 0) seasons.Add(SklandSeasonStatistics.SequenceOne);
        SeasonFilter.ItemsSource = seasons.Select(id => new HistoryChoice(id, id == SklandSeasonStatistics.SequenceOne ? "规程·序列I" : id)).ToArray();
        SeasonFilter.SelectedValue = selected != null && seasons.Contains(selected) ? selected : seasons[0];
        updatingScope = false;
        RefreshPhases();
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

    private void RefreshPhases()
    {
        updatingScope = true;
        var phase = PhaseFilter.SelectedValue as string;
        var phases = SklandSeasonStatistics.Phases((string)SeasonFilter.SelectedValue, records);
        PhaseFilter.ItemsSource = phases;
        PhaseFilter.SelectedValue = phases.Any(p => p.Id == phase) ? phase : "";
        updatingScope = false;
        RefreshPage();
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

    private void RefreshPage()
    {
        scoped = records.Where(row => SklandSeasonStatistics.InPhase(row, (string)SeasonFilter.SelectedValue,
            (string)PhaseFilter.SelectedValue)).ToArray();
        CloseDetails();
        ApplyRecordFilters();
        RefreshSeason();
    }

    private HistoryCard Card(SklandHistoryRecord row) => new(row, service!, loadout, bosses(), covenants());

    private void ApplyRecordFilters()
    {
        var filtered = scoped.Where(row => ModeFilter.SelectedIndex switch
        {
            1 => row.Mode == SklandHistoryMode.Cooperative,
            2 => row.Mode == SklandHistoryMode.Solo,
            3 => row.Mode == SklandHistoryMode.Solo && row.Difficulty.Equals("FAST", StringComparison.OrdinalIgnoreCase),
            _ => true
        }).Where(row => ResultFilter.SelectedIndex switch
        {
            1 => row.Success, 2 => !row.Success, 3 => row.IsFavorite, _ => true
        }).Select(Card).ToArray();
        if (RecordPanel.IsVisible && DetailsCard.DataContext is HistoryCard current)
        {
            var active = filtered.FirstOrDefault(card => card.Record.Id == current.Record.Id);
            if (active != null && pinned) DetailsCard.DataContext = active;
            else CloseDetails();
        }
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
                DetailsCard.DataContext = Card(scoped.First(r => r.Id == card.Record.Id));
            ApplyRecordFilters();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { Status.Text = "收藏保存失败。" + ex.Message; }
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
        Status.Text = draft.Notice;
        await publish(draft.Lineup);
    }

    private void OnCardEnter(object sender, MouseEventArgs e)
    {
        if (!pinned && PanelToolTip.Enabled) ShowDetails((Button)sender);
    }

    private void OnCardLeave(object sender, MouseEventArgs e)
    {
        if (!pinned && ReferenceEquals(sender, detailAnchor)) CloseDetails();
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (!PanelToolTip.Enabled) return;
        var button = (Button)sender;
        pinned = !pinned || !ReferenceEquals(button, detailAnchor);
        if (pinned || button.IsMouseOver) ShowDetails(button);
        else CloseDetails();
    }

    private void OpenMatch(Button button, SklandHistoryRecord record)
    {
        pinned = true;
        ShowDetails(button, Card(scoped.First(row => row.Id == record.Id)));
    }

    private void ShowDetails(Button button)
    {
        var card = button.DataContext is Preference preference
            ? Card(scoped.First(row => row.Id == preference.Best.Id)) : (HistoryCard)button.DataContext;
        ShowDetails(button, card);
    }

    private void ShowDetails(Button button, HistoryCard card)
    {
        detailAnchor = button;
        if (popupOwner is null)
        {
            popupOwner = Window.GetWindow(this);
            DetailsPopup.PlacementTarget = popupOwner;
            popupOwner.LocationChanged += OnOwnerMoved;
            popupOwner.StateChanged += OnOwnerStateChanged;
        }
        if (!ReferenceEquals(card, DetailsCard.DataContext))
        {
            DetailTip.IsOpen = false;
            DetailsCard.DataContext = card;
            DetailsScroll.ScrollToTop();
        }
        PinnedLabel.Text = pinned ? "已固定" : "单击固定";
        var y = button.TransformToAncestor(popupOwner).Transform(new Point()).Y;
        DetailsPopup.PlacementRectangle = new Rect(0, y, popupOwner.ActualWidth, 0);
        // Use the owner's monitor work area, including per-monitor DPI, to leave space for the shell.
        var center = popupOwner.PointToScreen(new Point(popupOwner.ActualWidth / 2, popupOwner.ActualHeight / 2));
        var work = User32.GetMonitorGeometry((int)center.X, (int)center.Y).WorkArea;
        DetailsCard.MaxHeight = Math.Min(640, work.Height / VisualTreeHelper.GetDpi(popupOwner).DpiScaleY - 16);
        DetailsPopup.IsOpen = true;
    }

    private void OnOwnerMoved(object? sender, EventArgs e)
    {
        DetailTip.IsOpen = false;
        // WPF only recalculates placement after a popup placement property changes.
        DetailsPopup.HorizontalOffset += 1;
        DetailsPopup.HorizontalOffset -= 1;
    }

    private void OnOwnerStateChanged(object? sender, EventArgs e)
    {
        if (popupOwner?.WindowState == WindowState.Minimized) CloseDetails();
    }

    internal void CloseDetails()
    {
        LayerPopup.IsOpen = false;
        DetailTip.IsOpen = DetailsPopup.IsOpen = false;
        DetailsCard.DataContext = null;
        detailAnchor = null;
        pinned = false;
        if (popupOwner == null) return;
        popupOwner.LocationChanged -= OnOwnerMoved;
        popupOwner.StateChanged -= OnOwnerStateChanged;
        DetailsPopup.PlacementTarget = popupOwner = null;
    }

    private ToolTip DetailTip => (ToolTip)FindResource("HistoryDetailTip");

    private void OnDetailsOpening(object sender, ToolTipEventArgs e)
    {
        var element = (FrameworkElement)sender;
        var entry = (IconEntry)((ContentControl)element).Content;
        if (entry.Name.Length == 0) { e.Handled = true; return; }
        var tip = DetailTip;
        var origin = element.PointToScreen(new Point());
        var area = User32.GetMonitorGeometry((int)origin.X, (int)origin.Y).WorkArea;
        var dpi = VisualTreeHelper.GetDpi(element);
        tip.MaxWidth = area.Width / dpi.DpiScaleX;
        tip.MaxHeight = Math.Min(700, area.Height / dpi.DpiScaleY);
        tip.Content = tip.DataContext = entry.Details ?? entry.Name;
        tip.ContentTemplate = (DataTemplate)FindResource(entry.Details switch
        {
            Operator => "HistoryOperatorDetails",
            Strategy => "HistoryStrategyDetails",
            Equipment => "HistoryEquipmentDetails",
            PlannerCovenantItem => "ScrollableCovenantDetails",
            BossDetails => "HistoryBossDetails",
            _ => "CovenantNameOnly"
        });
    }

    private void OnDetailTipClosed(object sender, RoutedEventArgs e)
    {
        var tip = (ToolTip)sender;
        tip.Content = tip.DataContext = null;
    }

    private sealed record IconEntry(string Name, string? IconPath, object? Details = null, string Badge = "");
    private sealed record Member(IconEntry Portrait, bool IsElite, IconEntry[] Equipment, IconEntry Skill, IconEntry Module);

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
                return new Member(new(name, op?.IconPath, op, TierBadge(op?.Tier)), member.IsElite,
                    member.EquipmentIds.Select(Gear).ToArray(),
                    new(record.Names?.Skills.GetValueOrDefault(member.SkillId) ?? skill?.Name ?? member.SkillId, skill?.IconPath),
                    new(record.Names?.Modules.GetValueOrDefault(member.ModuleId) ?? module?.Name ?? member.ModuleId, module?.IconPath));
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
            SklandHistoryMode.Cooperative => "联机",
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
        public string Star => Record.IsFavorite ? "★" : "☆";
        public string FavoriteLabel => Record.IsFavorite ? "已收藏" : "收藏";
        public string Stats => $"花费金币 {Record.CoinSpent?.ToString() ?? "—"}  ·  击杀 {Record.Kills?.ToString() ?? "—"}";
        public string SquadTitle => Record.Success ? "通关干员" : "最终阵容";

        private static readonly string[] TierBadges = ["I", "II", "III", "IV", "V", "VI"];
        private static string TierBadge(int? tier) => tier is >= 1 and <= 6 ? TierBadges[tier.Value - 1] : "";
    }
}
