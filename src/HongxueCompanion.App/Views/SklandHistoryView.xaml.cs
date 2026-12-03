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
    private bool applyingDates;
    private bool working;
    private int accountRevision;
    private bool syncedThisSession;
    private Window? popupOwner;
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
            records = account is null ? cache.Read(null) : cache.SelectAccount(account);
            Status.Text = account is null && records.Length > 0 ? "正在查看上次账号的本地存档" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            records = [];
            Status.Text = "无法读取本地战绩存档。" + ex.Message;
        }
        ApplyFilters();
    }

    private void UpdateAccountButton()
    {
        var session = browse.SignedSession;
        AccountAction.Content = browse.IsRestoringAccount ? "正在连接…" : session == null ? "登录" : "同步战绩";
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
            records = cache.MergeAndSave(owner, fetched);
            ApplyFilters();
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

    private void OnModeChanged(object sender, SelectionChangedEventArgs e) => ApplyFilters();

    private void OnDatePresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StartDate == null || EndDate == null || applyingDates || DatePreset.SelectedIndex is < 0 or > 3) return;
        var (start, end) = SklandHistoryService.DateRange((SklandHistoryDates)DatePreset.SelectedIndex, DateOnly.FromDateTime(DateTime.Today));
        applyingDates = true;
        StartDate.SelectedDate = start?.ToDateTime(TimeOnly.MinValue);
        EndDate.SelectedDate = end?.ToDateTime(TimeOnly.MinValue);
        applyingDates = false;
        ApplyFilters();
    }

    private void OnDateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingDates) return;
        DatePreset.SelectedIndex = 4;
        ApplyFilters();
    }

    private void OnDateValidationError(object? sender, DatePickerDateValidationErrorEventArgs e) =>
        FilterHint.Text = "请输入有效日期，例如 2026/12/3。";

    private void ApplyFilters()
    {
        if (service == null) return;
        DateOnly? start = StartDate.SelectedDate is { } first ? DateOnly.FromDateTime(first) : null;
        DateOnly? end = EndDate.SelectedDate is { } last ? DateOnly.FromDateTime(last) : null;
        bool invalid = start > end;
        var activeId = (DetailsCard.DataContext as HistoryCard)?.Record.Id;
        var bossData = bosses();
        var covenantData = covenants();
        var filtered = invalid ? [] : SklandHistoryService.Filter(records, (SklandHistoryMode)ModeFilter.SelectedIndex, start, end)
            .Select(record => new HistoryCard(record, service, loadout, bossData, covenantData)).ToArray();
        if (pinned && filtered.FirstOrDefault(card => card.Record.Id == activeId) is { } active)
            DetailsCard.DataContext = active;
        else
            CloseDetails();
        Cards.ItemsSource = filtered;
        CountText.Text = $"显示 {filtered.Length} / {records.Length} 局";
        FilterHint.Text = invalid ? "开始日期须早于或等于结束日期。" : filtered.Length > 0 ? "" : records.Length > 0
            ? "没有符合筛选条件的对局。" : "暂无历史对局。";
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
        if (!pinned && ReferenceEquals(((Button)sender).DataContext, DetailsCard.DataContext)) CloseDetails();
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (!PanelToolTip.Enabled) return;
        var button = (Button)sender;
        pinned = !pinned || !ReferenceEquals(button.DataContext, DetailsCard.DataContext);
        if (pinned || button.IsMouseOver) ShowDetails(button);
        else CloseDetails();
    }

    private void ShowDetails(Button button)
    {
        if (popupOwner is null)
        {
            popupOwner = Window.GetWindow(this);
            DetailsPopup.PlacementTarget = popupOwner;
            popupOwner.LocationChanged += OnOwnerMoved;
            popupOwner.StateChanged += OnOwnerStateChanged;
        }
        if (!ReferenceEquals(button.DataContext, DetailsCard.DataContext))
        {
            DetailTip.IsOpen = false;
            DetailsCard.DataContext = button.DataContext;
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
        DetailTip.IsOpen = DetailsPopup.IsOpen = false;
        DetailsCard.DataContext = null;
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
            Covenants = record.Covenants.Select(bond =>
            {
                var name = catalogue.CovenantName(record, bond.Id);
                return new IconEntry(name, null, covenants.FirstOrDefault(c => c.Name == name), $"{bond.Layer} 层");
            }).ToArray();
            Bosses = record.Bosses.Select(boss =>
            {
                var model = SklandHistoryService.FindBoss(boss.Id, bosses);
                return new IconEntry(model?.Name ?? boss.Id, model?.IconPath, model == null ? null : new BossDetails(model),
                    boss.IsKilled ? "已击杀" : "未击杀");
            }).ToArray();
        }

        public SklandHistoryRecord Record { get; }
        public IconEntry Strategy { get; }
        public Member[] Members { get; }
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
        public string Date => Record.PlayedAt?.LocalDateTime.ToString("yyyy-MM-dd") ?? "日期未知";
        public string Time => Record.PlayedAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "时间未知";
        public string Difficulty => Record.Difficulty.ToUpperInvariant() switch
        {
            "" => "难度未记录",
            "FUNNY" => Record.Mode == SklandHistoryMode.Solo ? "极速模拟" : "标准模拟",
            "NORMAL" => "险境模拟",
            "HARD" => "绝境模拟",
            "ABYSS" => "终极模拟",
            _ => int.TryParse(Record.Difficulty, out int level) ? $"规程等级 {level}" : Record.Difficulty
        };
        public string Stats => $"花费金币 {Record.CoinSpent?.ToString() ?? "—"}  ·  击杀 {Record.Kills?.ToString() ?? "—"}";
        public string SquadTitle => Record.Success ? "通关干员" : "最终阵容";

        private static readonly string[] TierBadges = ["I", "II", "III", "IV", "V", "VI"];
        private static string TierBadge(int? tier) => tier is >= 1 and <= 6 ? TierBadges[tier.Value - 1] : "";
    }
}
