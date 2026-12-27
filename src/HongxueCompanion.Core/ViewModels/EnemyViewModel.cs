// Modified for ASP Assistant Regulation on 2026-11-13; see NOTICE.
using System.Collections.ObjectModel;
using System.Linq;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HongxueCompanion.Core.ViewModels;

public sealed record ForecastEnemy(string Name, int? Count, bool Leader, bool Bounty);

public sealed record ForecastRow(int Round, string Category, string Detail, bool Current)
{
    public IReadOnlyList<ForecastEnemy> Enemies { get; init; } = [];
    public RoundEnemyInfo? Recorded { get; init; }
    public RoundEnemyInfo? Planned { get; init; }
    public bool IsPlanned => Planned != null;
    public IReadOnlySet<string>? Keys { get; init; }
    public string? Boss { get; init; }
    public string? Groups { get; init; }
    public string Label => $"R{Round}";
    public string Action => Current ? "路线" : "预看";
}

public partial class EnemyViewModel : BossHealthViewModel
{
    public EnemyViewModel()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(CurrentMode)) return;
            if (HiddenBoss != null) HiddenBoss.CurrentMode = CurrentMode;
            UpdateWaves();
        };
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenBoss))]
    private BossHealthViewModel? _hiddenBoss;

    public bool HasHiddenBoss => HiddenBoss != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForecast))]
    [NotifyPropertyChangedFor(nameof(ForecastSourceHint))]
    [NotifyPropertyChangedFor(nameof(HasPlannedWaves))]
    private ForecastRow[] _forecast = [];
    public bool HasForecast => Forecast.Length > 0;
    public int ForecastRevision { get; private set; }
    public int PlannedRoundCount => _displayedForecast?.PlannedRounds.Count ?? 0;
    public bool HasPlannedWaves => Forecast.Any(row => row.IsPlanned);
    public string ForecastSourceHint => HasForecast && _displayedForecast?.Waves.IsEmpty != false &&
        _displayedForecast?.PlannedRounds.IsEmpty != false ? "· 中途接入，未来回合按候选显示" :
        HasPlannedWaves ? "· 含开局计划" : "";

    [ObservableProperty]
    private string _activeBonds = "暂无激活盟约";
    [ObservableProperty]
    private RunEffect[] _runEffects = [];
    public event Action<int>? RouteRequested;

    [RelayCommand]
    private void ShowRoute(int round) => RouteRequested?.Invoke(round);

    private PassiveMatchSnapshot? _displayedForecast;
    private EnemyResult? _opening;
    private GarrisonRoundRouteStore? _routes;
    private EnemyTypeDataService? _types;
    private int? _currentRound;
    private readonly Dictionary<int, RoundEnemyInfo> _visualRounds = [];

    public void ReloadCatalog(GameDataSnapshot data)
    {
        ConfigureForecast(data.RoundRoutes, data.EnemyTypes);
        if (_opening is { } opening)
            Update(opening, data.Bosses.Lookup(opening.BossName),
                opening.EnemyTypes.Select(name => data.EnemyTypes.LookupByTypeName(name.Split('·').Last()))
                    .ToList(), data.Bosses.Lookup(opening.HiddenBossName));
        if (_displayedForecast is { } snapshot)
        {
            _displayedForecast = null;
            UpdateForecast(snapshot, data.EffectCatalog);
        }
    }

    public void ConfigureForecast(GarrisonRoundRouteStore? routes, EnemyTypeDataService types)
    {
        _routes = routes;
        _types = types;
    }

    public void UpdateRound(int? round, RoundEnemyInfo? enemies)
    {
        if (_currentRound == round && ReferenceEquals(RoundEnemies, enemies)) return;
        _currentRound = round;
        RoundEnemies = enemies;
        if (round is int number)
        {
            if (enemies is { FromPreview: false, HasCompleteList: true } && enemies.Round == number)
                _visualRounds[number] = enemies;
            else if (enemies is null) _visualRounds.Remove(number);
        }
        UpdateWaves();
    }

    public void UpdateForecast(PassiveMatchSnapshot snapshot, RunEffectCatalog catalog)
    {
        var previous = _displayedForecast;
        _displayedForecast = snapshot;
        bool newMatch = previous != null && (previous.MatchGeneration != snapshot.MatchGeneration || previous.RunRevision != snapshot.RunRevision);
        if (newMatch) ForecastRevision++;
        if (previous == null || newMatch || previous.Waves != snapshot.Waves || previous.Round.Value?.Round != snapshot.Round.Value?.Round ||
            previous.KnownRounds != snapshot.KnownRounds || previous.PlannedRounds != snapshot.PlannedRounds ||
            previous.Mode != snapshot.Mode ||
            previous.OpeningEnemies != snapshot.OpeningEnemies || snapshot.Round.Value?.Phase is 7 or 8)
            UpdateWaves();
        if (previous != null && snapshot.Bonds.SequenceEqual(previous.Bonds) && snapshot.Effects.SequenceEqual(previous.Effects)) return;
        var active = snapshot.Bonds.Where(b => b.Active).Select(b => $"{b.Name}  {b.Count} 人 · {b.Layers} 层");
        ActiveBonds = string.Join("    ", active.DefaultIfEmpty("暂无激活盟约"));
        var effects = snapshot.Effects.OrderBy(e => e.Index).Select(catalog.Resolve).ToArray();
        if (!RunEffects.SequenceEqual(effects)) RunEffects = effects;
    }

    private void UpdateWaves()
    {
        var snapshot = _displayedForecast;
        var waves = snapshot?.Waves ?? [];
        var current = snapshot?.Round.Freshness == DataFreshness.Complete ? snapshot.Round.Value?.Round : _currentRound;
        var opening = _opening ?? snapshot?.OpeningEnemies;
        var mode = snapshot?.Mode ?? CurrentMode;
        var plans = snapshot?.PlannedRounds;
        var modeLast = _routes?.LastRound(mode, opening?.HiddenBossName.Length > 0 || current == 15) ?? 0;
        var last = waves.IsEmpty ? modeLast : waves.Max(w => (int)w.Round);
        if (plans is { Count: > 0 }) last = Math.Max(last, plans.Keys.Max());
        if (snapshot?.Round.Value?.Phase is 7 or 8 || last == 0 ||
            waves.IsEmpty && plans is not { Count: > 0 } && opening is not { BossName.Length: > 0, EnemyTypes.Count: > 0 })
        {
            if (HasForecast) Forecast = [];
            return;
        }

        var pool = (opening?.EnemyTypes ?? []).Select(t => _types?.LookupByTypeName(t.Split('·').Last()))
            .OfType<EnemyTypeEntry>().Distinct().ToArray();
        var poolKeys = Keys(pool);
        poolKeys.Add("");
        var categories = string.Join("、", pool.Select(t => t.TypeName));
        var rows = new ForecastRow[last];
        for (int round = 1; round <= last; round++)
        {
            var wave = waves.FirstOrDefault(w => w.Round == round);
            var recorded = snapshot?.KnownRounds.GetValueOrDefault(round) ?? _visualRounds.GetValueOrDefault(round);
            var planned = plans?.GetValueOrDefault(round);
            var boss = _routes?.PlacementWaveRound(mode, round) switch
            {
                14 => opening?.BossName,
                15 => opening?.HiddenBossName,
                _ => null
            };
            if ((recorded ?? planned) is { } enemies)
            {
                // Both 303 and 302 can omit the fixed boss. Keep the opening name out of the run log.
                var fixedBoss = planned != null && enemies.Leaders.Count == 0 ? boss : null;
                if (!string.IsNullOrEmpty(fixedBoss)) enemies = enemies with { Leaders = [fixedBoss] };
                var chips = enemies.EnumerateEnemies().Select(e => new ForecastEnemy(e.Name,
                    e.Count > 0 ? e.Count : null, !e.Bounty && enemies.Leaders.Contains(e.Name), e.Bounty)).ToArray();
                var names = chips.Select(chip => chip.Count is int n ? $"{chip.Name} ×{n}" : chip.Name);
                var label = wave.Round != 0 ? wave.Category : recorded == null ? "计划" : round == current ? "当前" : "实录";
                rows[round - 1] = new(round, label, string.Join("、", names), round == current)
                    { Recorded = recorded != null ? enemies : null, Planned = recorded == null ? enemies : null, Boss = fixedBoss, Enemies = chips };
                continue;
            }
            if (wave.Round != 0)
            {
                var keys = _types?.LookupByTypeName(wave.Category) is { } type ? Keys([type]) : [];
                if (wave.Type == 1 || keys.Count == 0) keys.Add("");
                rows[round - 1] = new(round, wave.Category, boss ?? "", round == current) { Keys = keys, Boss = boss };
                continue;
            }
            if (round < current || mode == null || _routes == null || round > modeLast)
            {
                rows[round - 1] = new(round, "未录", "暂无实录", false);
                continue;
            }
            var groups = _routes.ForecastGroups(mode, round, poolKeys, boss);
            var summary = string.IsNullOrEmpty(boss) ? categories : boss + " · " + categories;
            rows[round - 1] = new(round, "候选", groups.Length == 0 ? "暂无匹配怪组" : $"{summary} · {groups.Length} 组", round == current)
                { Keys = poolKeys, Boss = boss, Groups = string.Join("\n", groups) };
        }
        if (!HasForecast) ForecastRevision++;
        Forecast = rows;

        static HashSet<string> Keys(IEnumerable<EnemyTypeEntry> types) => types
            .SelectMany(t => t.FirstHalfVariants.Concat(t.SecondHalfVariants)).Select(v => v.SpecialEnemyId).ToHashSet();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoundEnemySummary))]
    [NotifyCanExecuteChangedFor(nameof(RequestRoundEnemyReadCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearRoundEnemiesCommand))]
    private RoundEnemyInfo? _roundEnemies;

    public string RoundEnemySummary
    {
        get
        {
            if (RoundEnemies is not { } current) return "进入整备阶段后可识别。";
            var summary = $"第 {current.Round} 回合";
            if (current.Names.Count > 0) summary += $" · {string.Join("、", current.Names)}";
            if (current.Leaders.Count > 0) summary += $"\n领袖 · {string.Join("、", current.Leaders)}";
            if (current.Bounties.Count > 0) summary += $"\n悬赏 · {string.Join("、", current.Bounties)}";
            if (current.IsPartial)
            {
                var count = current.VisibleRows > 0 ? $"本屏已认名 {current.NamedVisibleRows}/{current.VisibleRows} 条 · " : "";
                var clipped = current.ClippedRows > 0 ? $"截断 {current.ClippedRows} 条 · " : "";
                return summary + $"\n部分识别 · {count}{clipped}{current.Hint}";
            }
            if (current.HasCompleteList) return current.Hint is { } hint ? summary + $"\n{hint}" : summary;
            return summary + $" · {current.Hint ?? "待确认，可点击「识别小怪」"}";
        }
    }

    public event Func<Task>? RoundEnemyReadRequested;
    public event Action<int>? RoundEnemyClearRequested;

    private bool CanClearRoundEnemies() => RoundEnemies is { IsReading: false };

    [RelayCommand(CanExecute = nameof(CanClearRoundEnemies))]
    private void ClearRoundEnemies()
    {
        if (RoundEnemies is { IsReading: false } info) RoundEnemyClearRequested?.Invoke(info.Round);
    }

    private bool CanRequestRoundEnemyRead() => RoundEnemies?.IsReading != true;

    [RelayCommand(CanExecute = nameof(CanRequestRoundEnemyRead))]
    private Task RequestRoundEnemyReadAsync() => RoundEnemyReadRequested?.Invoke() ?? Task.CompletedTask;

    [ObservableProperty]
    private bool _isRecognizing;

    [ObservableProperty]
    private string _recognitionStatus = "等待录入本局敌人信息。";

    public bool HasRecordedResult { get; private set; }

    [ObservableProperty]
    private ObservableCollection<string> _unmatchedEntries = [];

    [ObservableProperty]
    private ObservableCollection<string> _rawTexts = [];

    // ── OCR fields ────────────────────────────────────────────────────────────

    [ObservableProperty]
    private string _bossName = "";

    [ObservableProperty]
    private ObservableCollection<string> _enemyTypes = [];

    // ── Enemy type detail cards (populated from EnemyTypeDataService) ──────────

    /// <summary>
    /// Enriched data for each OCR-detected special-enemy type.
    /// Bound to the type-card list in the view.
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<EnemyTypeEntry> _enemyTypeDetails = [];

    // ── Public methods ────────────────────────────────────────────────────────

    /// <summary>Clears all enemy info before a new recognition run.</summary>
    public void Clear()
    {
        _displayedForecast = null;
        _visualRounds.Clear();
        _opening = null;
        Forecast = [];
        ActiveBonds = "暂无激活盟约";
        RunEffects = [];
        ClearEnemies();
    }

    private void ClearEnemies()
    {
        HasRecordedResult = false;
        BossName           = "";
        EnemyTypes.Clear();
        SetBoss(null);
        HiddenBoss = null;
        EnemyTypeDetails.Clear();
        UnmatchedEntries.Clear();
        RawTexts.Clear();
    }

    public void BeginRecognition()
    {
        IsRecognizing = true;
        RecognitionStatus = HasRecordedResult
            ? "正在重新识别，当前显示上次录入结果…"
            : "正在识别本局首领和特训敌人…";
    }

    public void RecognitionFailed(string message)
    {
        IsRecognizing = false;
        RecognitionStatus = HasRecordedResult ? $"{message} 当前保留上次录入结果。" : message;
    }

    /// <summary>
    /// Populates the view model from a completed recognition result.
    /// Null entries mean that the recognized enemy is absent from the local catalogue.
    /// </summary>
    public void Update(
        EnemyResult result,
        BossInfo? bossInfo,
        IReadOnlyList<EnemyTypeEntry?> typeEntries,
        BossInfo? hiddenBossInfo = null)
    {
        if (result.BossName.Length == 0 && result.HiddenBossName.Length == 0 && result.EnemyTypes.Count == 0
            || HasRecordedResult && (result.BossName.Length == 0 || result.EnemyTypes.Count == 0))
        {
            RecognitionFailed("本次敌人信息未完整读出，请保持本局信息页可见后重试。");
            return;
        }
        ClearEnemies();
        _opening = result;
        BossName = result.BossName;
        RawTexts = new ObservableCollection<string>(result.RawTexts);

        foreach (var t in result.EnemyTypes)
            EnemyTypes.Add(t);

        if (result.RegulationLevel is { } detectedLevel) RegulationLevel = detectedLevel;
        SetBoss(bossInfo ?? new BossInfo { Name = BossName.Length > 0 ? BossName : "等待识别首领…" });
        if (result.HiddenBossName.Length > 0)
        {
            HiddenBoss = new BossHealthViewModel { CurrentMode = CurrentMode };
            HiddenBoss.SetBoss(hiddenBossInfo ?? new BossInfo { Name = result.HiddenBossName });
        }

        // Enemy type cards
        for (int i = 0; i < typeEntries.Count; i++)
        {
            if (typeEntries[i] is { } entry)
                EnemyTypeDetails.Add(entry);
            else
                UnmatchedEntries.Add($"{result.EnemyTypes[i]}：资料未收录");
        }
        if (BossName.Length > 0 && bossInfo is null)
            UnmatchedEntries.Insert(0, $"首领“{BossName}”：资料未收录或名称待核对");

        var missing = new List<string>();
        if (BossName.Length == 0) missing.Add("首领未读出");
        if (EnemyTypes.Count == 0) missing.Add("特训敌人未读出");
        if (UnmatchedEntries.Count > 0) missing.Add("部分资料未收录");
        RecognitionStatus = BossName.Length == 0 && EnemyTypes.Count == 0
            ? "未识别到敌人信息，请确认本局信息页面完整可见后重试。"
            : missing.Count > 0 ? $"部分识别：{string.Join("；", missing)}。"
            : $"识别完成：{BossName}，{EnemyTypes.Count} 类特训敌人。";
        IsRecognizing = false;
        HasRecordedResult = true;
        UpdateWaves();
    }

    public static string FormatDamageTypes(IReadOnlyList<string>? types)
    {
        if (types is null || types.Count == 0)
            return "";

        static string Map(string code) => code.ToUpperInvariant() switch
        {
            "MAGIC"   => "法术",
            "PHYSIC"  => "物理",
            "TRUE"    => "真实",
            _         => code
        };

        return string.Join(" · ", types.Distinct(StringComparer.OrdinalIgnoreCase).Select(Map));
    }
}

/// <summary>One cell of the boss HP table.</summary>
public sealed record BossHpCell(string Label, string Name, string Hp, string? HiddenHp, bool IsCurrent = false)
{
    public string HiddenRoundHp => HiddenHp ?? Hp;

    public static BossHpCell From(BossHpLevel level) => new(ShortLabel(level.Name), level.Name,
        FormatHp(level.Hp), level.HiddenHp is { } hidden ? FormatHp(hidden) : null);

    /// <summary>规程等级12 → 12；极速模拟 → 极速；绝境模拟 → 绝境.</summary>
    public static string ShortLabel(string name) => name.StartsWith("规程等级") ? name["规程等级".Length..]
        : name.EndsWith("模拟") ? name[..^2] : name;

    /// <summary>283680 → 28.4 万；1182000 → 118 万.</summary>
    public static string FormatHp(long hp) => hp < 10_000 ? hp.ToString()
        : hp < 1_000_000 ? $"{hp / 10_000.0:0.#} 万" : $"{hp / 10_000.0:0} 万";
}
