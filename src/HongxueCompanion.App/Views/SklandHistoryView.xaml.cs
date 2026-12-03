using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView : UserControl
{
    private SklandBrowseView browse = null!;
    private SklandHistoryCache cache = null!;
    private Func<IReadOnlyDictionary<string, string>, SklandHistoryService> createService = null!;
    private Func<IReadOnlyList<BossInfo>> bosses = null!;
    private Func<Lineup, string, Task> import = null!;
    private Func<Lineup, Task> publish = null!;
    private SklandHistoryService? service;
    private SklandHistoryRecord[] records = [];
    private Task? initialization;
    private bool applyingDates;
    private bool working;

    public SklandHistoryView() => InitializeComponent();

    internal void Configure(SklandBrowseView sharedAccount, SklandHistoryCache historyCache,
        Func<IReadOnlyDictionary<string, string>, SklandHistoryService> catalogue, Func<IReadOnlyList<BossInfo>> bossData,
        Func<Lineup, string, Task> openEditor, Func<Lineup, Task> openPublish)
    {
        browse = sharedAccount;
        cache = historyCache;
        createService = catalogue;
        bosses = bossData;
        import = openEditor;
        publish = openPublish;
        browse.AccountChanged += OnAccountChanged;
        IsVisibleChanged += async (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                await (initialization ??= LoadLocalAsync());
                await browse.EnsureAccountRestoredAsync();
            }
        };
    }

    private async Task LoadLocalAsync()
    {
        Dictionary<string, string> avatarNames;
        try
        {
            var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
            avatarNames = await data.LoadSkinAvatarMapAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { avatarNames = []; }
        service = createService(avatarNames);
        OnAccountChanged(browse.SignedSession?.AccountId);
    }

    private void OnAccountChanged(string? account)
    {
        if (service == null) return;
        UpdateAccountButton();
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
        AccountAction.Content = session == null ? "登录" : "同步战绩";
        AccountAction.ToolTip = session == null ? "使用森空岛官网登录" : $"当前账号：{session.Nickname}";
        AccountAction.IsEnabled = !working;
    }

    private async void OnAccountAction(object sender, RoutedEventArgs e)
    {
        working = true;
        UpdateAccountButton();
        try
        {
            if (browse.SignedSession is not { AccountId: { } owner } session)
            {
                Status.Text = "正在连接森空岛…";
                if (await browse.ConnectAsync()) Status.Text = "已登录，可同步战绩。";
                else Status.Text = "未完成登录。" + browse.Status.Text;
                return;
            }
            Status.Text = "正在读取森空岛战绩…";
            var fetched = await session.LoadHistoryAsync(owner);
            if (browse.SignedSession?.AccountId != owner) return;
            records = cache.MergeAndSave(owner, fetched);
            ApplyFilters();
            Status.Text = $"同步完成 · 读取 {fetched.Length} 局";
        }
        catch (TimeoutException) { Status.Text = "同步战绩超时，请重试。"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or COMException)
        { Status.Text = "同步失败。" + ex.Message; }
        finally
        {
            working = false;
            UpdateAccountButton();
        }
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
        var filtered = invalid ? [] : SklandHistoryService.Filter(records, (SklandHistoryMode)ModeFilter.SelectedIndex, start, end)
            .Select(record => new HistoryCard(record, service, bosses())).ToArray();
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

    private sealed record Member(string Name, string IconPath, bool IsElite, string Loadout);

    private sealed class HistoryCard(SklandHistoryRecord record, SklandHistoryService catalogue, IReadOnlyList<BossInfo> bosses)
    {
        public SklandHistoryRecord Record => record;
        public bool IsExpanded { get; set; }
        public string Result => record.Success ? "通关" : "未通关";
        public string ModeAndRound => (record.Mode switch
        {
            SklandHistoryMode.Solo => "单人",
            SklandHistoryMode.Cooperative => "联机",
            _ => "模式未知"
        }) + (record.PassRound is { } round ? $" · 通过 {round} 回合" : "");
        public string Time => record.PlayedAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "时间未知";
        public string Strategy => record.StrategyId.Length == 0 ? "策略未记录" : catalogue.StrategyName(record.StrategyId);
        public string Difficulty => record.Difficulty.ToUpperInvariant() switch
        {
            "" => "难度未记录",
            "FUNNY" => record.Mode == SklandHistoryMode.Solo ? "极速模拟" : "标准模拟",
            "NORMAL" when record.Mode == SklandHistoryMode.Cooperative => "险境模拟",
            "HARD" when record.Mode == SklandHistoryMode.Cooperative => "绝境模拟",
            "ABYSS" when record.Mode == SklandHistoryMode.Cooperative => "终极模拟",
            _ => int.TryParse(record.Difficulty, out int level) ? $"规程等级 {level}" : record.Difficulty
        };
        public string Covenants => record.Covenants.Length == 0 ? "盟约  —" : "盟约  " + string.Join(" · ", record.Covenants
            .Select(bond => $"{catalogue.CovenantName(record, bond.Id)} {bond.Layer} 层"));
        public string Bosses => record.Bosses.Length == 0 ? "首领  —" : "首领  " + string.Join(" · ", record.Bosses
            .Select(boss => $"{SklandHistoryService.BossName(boss.Id, bosses)}（{(boss.IsKilled ? "已击杀" : "未击杀")}）"));
        public string Stats => $"花费金币 {record.CoinSpent?.ToString() ?? "—"}  ·  击杀 {record.Kills?.ToString() ?? "—"}";
        public string Equipment => record.EquipmentIds.Length == 0 ? "装备  —" : "装备  " + string.Join("、", record.EquipmentIds
            .Select(id => catalogue.EquipmentName(record, id)));
        public Member[] Members { get; } = record.Operators.Select(member =>
        {
            var op = catalogue.FindOperator(record, member.CharId);
            var name = op?.Name ?? record.Names?.Operators.GetValueOrDefault(member.CharId) ?? member.CharId;
            var skill = record.Names?.Skills.GetValueOrDefault(member.SkillId) ?? member.SkillId;
            var module = record.Names?.Modules.GetValueOrDefault(member.ModuleId) ?? member.ModuleId;
            return new Member(name, op?.IconPath ?? "", member.IsElite,
                $"{name}  ·  技能 {(skill.Length == 0 ? "—" : skill)}  ·  模组 {(module.Length == 0 ? "—" : module)}");
        }).ToArray();
    }
}
