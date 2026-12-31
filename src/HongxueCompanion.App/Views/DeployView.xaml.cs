// Added for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using UniformGrid = System.Windows.Controls.Primitives.UniformGrid;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

/// <summary>
/// 追踪 · 站位: picks which owned operators go on the field and where, for the recognised (or chosen) map.
/// The player can drag an operator on the mini board, fix it there, and let the rest be re-planned around it.
/// </summary>
public partial class DeployView : UserControl
{
    private const double S = 23, L = 12, T = 12;
    private static readonly Brush TankBrush = Frozen(Color.FromRgb(0x4C, 0x8D, 0xFF));
    private static readonly Brush StackerBrush = Frozen(Color.FromRgb(0xB0, 0x7C, 0xFF));
    private static readonly Brush HighBrush = Frozen(Color.FromArgb(0x38, 0x4C, 0x8D, 0xFF));
    private static readonly Brush DefenseBrush = Frozen(Color.FromRgb(0x39, 0xD0, 0xFF));
    private static readonly Brush BossDefenseBrush = Frozen(Color.FromRgb(0x00, 0x7E, 0xAC));
    private static readonly Brush PinBrush = Frozen(Color.FromRgb(0xE8, 0xC0, 0x60));

    private IReadOnlyDictionary<string, Operator> _operators = new Dictionary<string, Operator>();
    private IPlacementPlanService? _planner;
    private GarrisonBoardData? _board;
    private GarrisonRoundRouteStore? _roundRouteStore;
    private int? _routeRound;
    private int? _previewRound;
    private BossView? _previewBossView;
    private ForecastRow[] _forecasts = [];
    private string? _routeMode, _routeMap;
    private RoundEnemyInfo? _routeEnemies;
    private GarrisonRoundRouteMatch? _routeMatch;
    private TrackingViewModel? _tracking;
    private SettingsManager? _settings;
    private DeployPoolState _state = new();
    private DeployOwnership _ownership = null!;
    private List<PlacementCandidate>? _frozenCandidates;
    private bool _applyingField;

    private BoardMatch? _recognized;
    private PlacementPlan? _recommended;   // last planner output
    private IReadOnlyList<PlacementCandidate> _recommendedPool = [];
    private PlacementPlan? _plan;          // what is shown (recommended, or after the player moved someone)
    private Dictionary<string, (BoardCell Cell, Facing Facing)> _working = [];
    private readonly Dictionary<string, PlacementPin> _pins = [];
    private string? _pinsMap;
    private string? _selected;
    private bool _dirty;                   // the shown arrangement differs from the planner's
    private CancellationTokenSource? _planCts;
    private readonly DispatcherTimer _replanTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private int? _activeTier;   // 扩展池: the tier shown (tiles switch between tiers)
    private readonly MissingCovenantFilters _poolCovenants;
    private string _poolQuery = "";
    private string? _locatedSearch;
    private bool _ownedOnly;
    private bool _extensionExpanded = true;
    private bool _poolControlsUpdating;
    private bool _ready;

    // drag state
    private string? _dragName;
    private Point _dragStart;
    private FrameworkElement? _dragElement;
    private bool _dragMoved;

    public DeployView()
    {
        _poolCovenants = new(_ => RefreshPool());
        InitializeComponent();
        PoolCovenantFilters.ItemsSource = _poolCovenants.Chips;
        BoardCard.IsVisibleChanged += (_, _) => UpdateRoutePlayback();
        _replanTimer.Tick += (_, _) => { _replanTimer.Stop(); _ = ReplanAsync(); };
        ModeList.SelectedIndex = 2;
        FieldCountList.SelectedIndex = 0;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { _frozenCandidates = null; CloseMapActions(); return; }
            if (!_ready) return;
            if (!ShowingLive && _roster.Units.Count > 0) _recommendationRoster ??= _roster;
            if (_plan is null || !ShowingLive && !_recommendedPool.SequenceEqual(Candidates())) ScheduleReplan();
        };
    }

    /// <summary>The plan to show in game (null when there is none, or the in-game display is off).</summary>
    public event Action<PlacementPlan?>? PlanChanged;
    public event Action<bool>? ShowInGameChanged;

    public bool ShowInGame => InGameToggle.IsChecked == true;
    public PlacementPlan? CurrentPlan => _plan;

    public async Task StartNewRunAsync()
    {
        SetRunCovenants(null, []);
        CloseMapActions();
        Notice("");
        _replanTimer.Stop();
        _planCts?.Cancel();
        _pins.Clear();
        _recognized = null;
        _routeEnemies = null;
        _routeRound = null;
        _previewRound = null;
        _forecasts = [];
        _routeMode = null;
        _automaticMap = null;
        _recognizedBossSide = null;
        _state.MapLineupId = null;
        _state.ManualMap = null;
        _liveScanner?.SetManualMap(null);
        _pickingMap = false;
        _lastSeen = null;
        _roster = new(null, null, []);
        _recommendationRoster = null;
        _frozenCandidates = null;
        MinimizeMoves.IsChecked = false;
        _tracking!.StartNewRun();
        SetStatus(null);
        OnMapChanged();
        PublishPlan();
        await _settings!.SaveDeployPoolAsync(_state);
    }

    public void Initialize(IReadOnlyDictionary<string, Operator> operators, IEnumerable<CovenantInfo> covenants,
        GarrisonBoardData? board, TrackingViewModel tracking, SettingsManager settings, DeployPoolState state, bool showInGame,
        GarrisonRoundRouteStore? roundRoutes = null, IPlacementSampleProvider? samples = null,
        IPlacementPlanService? planning = null)
    {
        _operators = operators;
        _planner = planning ?? (samples == null ? new PlacementPlanner(operators, covenants) : new PlacementPlanner(operators, covenants, samples));
        _board = board;
        _roundRouteStore = roundRoutes;
        _tracking = tracking;
        _settings = settings;
        _state = state;
        _ownership = new(state);
        tracking.SetDeployPool(state);
        InGameToggle.IsChecked = showInGame;
        _suppressSelection = true;
        ModeList.SelectedIndex = 1 + (int)state.Mode;
        FieldCountList.SelectedIndex = state.FieldCount >= 9 ? 1 : 0;
        _suppressSelection = false;
        tracking.PropertyChanged += OnTrackingPropertyChanged;
        HookTracking();
        DrawLegend();
        BuildMapChoices();
        _ready = true;
        RefreshAll();
        ScheduleReplan();
    }

    internal void ReloadGameData(GameDataSnapshot data)
    {
        _operators = data.Operators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First());
        _planner = new PlacementPlanner(_operators, data.Covenants, data.PlacementSamples);
        _planCts?.Cancel();
        _plan = _recommended = null;
        _working = [];
        _recommendedPool = [];
        _frozenCandidates = null;
        _dirty = false;
        _board = data.BoardData;
        _lastSeen = (_recognized?.Map ?? _lastSeen) is { } previous ? _board.Find(previous.Id) : null;
        _recognized = null;
        _routeMap = null;
        _automaticMap = _automaticMap == null ? null : _board.Find(_automaticMap.Id);
        _roundRouteStore = data.RoundRoutes;
        PublishPlan();
        if (!_ready) return;
        _liveScanner?.SetReviewExclusions(PersonalScannerExclusions(), _runExcluded);
        BuildMapChoices();
        RefreshAll();
        ScheduleReplan();
    }

    /// <summary>Recognition result from the shop / board reader.</summary>
    /// <remarks>
    /// The board is not visible all the time (shop menus, battle effects, operators standing on cells), so the
    /// last recognised map is kept: losing sight of the board must not throw away the plan or the fixed operators.
    /// Only a different map replaces it.
    /// </remarks>
    public void SetRecognizedBoard(BoardMatch? match)
    {
        string? before = CurrentMap?.Id;
        string? previousMatch = _recognized?.Map.Id;
        var sideBefore = RecognizedBossSideFor(DisplayMap);
        if (_state.ManualMap != null && _liveScanner is { BoardRecognizer: not null, ManualMap: null })
        {
            // The scanner reset the run or switched capture source.
            _state.ManualMap = null;
            _lastSeen = null;
            _recognizedBossSide = null;
            SaveState();
        }
        var confirmed = _liveScanner?.ConfirmedMap;
        if (_automaticMap != null && confirmed == null)
        {
            _lastSeen = null;
            _recognizedBossSide = null;
        }
        _automaticMap = confirmed;
        _recognized = match;
        if (match?.Side is { } side)
        {
            _recognizedBossSide = side;
            _recognizedBossMap = match.Map.Id;
        }
        UpdateInGameHint();
        if (match is not null && _state.ManualMap == null) _lastSeen = match.Map;
        if (match != null && previousMatch != match.Map.Id)
            HongxueCompanion.Core.AppLogger.Info("Board", $"地图模拟收到 {match.Map.Id}，显示 {DisplayMap?.Id}，手选 {_state.ManualMap ?? "无"}");
        if (CurrentMap?.Id != before) OnMapChanged();
        else
        {
            RefreshHeader();
            if (_bossColumns > 0 && _shownPage == Page.Main && !SoloBoss &&
                _bossViewOverride is null or BossView.Full && sideBefore != RecognizedBossSideFor(DisplayMap))
            {
                _routeMap = null;
                _lastPos.Clear();
                DrawBoard();
            }
        }
    }

    private int LastRouteRound => _forecasts.Length > 0 ? _forecasts.Length :
        _roundRouteStore?.LastRound(_routeMode) is > 0 and var last ? last : 15;

    internal void SetForecast(ForecastRow[] rows)
    {
        bool previewing = _previewRound.HasValue;
        var boss = CurrentOpeningBoss;
        var target = PlacementBoss;
        _forecasts = rows;
        bool bossChanged = boss != CurrentOpeningBoss;
        if (bossChanged) _routeMap = null;
        if (rows.Length == 0 || _previewRound > LastRouteRound) _previewRound = null;
        if (previewing && !_previewRound.HasValue) _expandedGates.Clear();
        if (_ready && _shownPage == Page.Main && (previewing || bossChanged)) DrawBoard();
        else NextRound.IsEnabled = _routeRound < LastRouteRound;
        if (_ready && !ShowingLive && target != PlacementBoss) UpdateWavePlan();
    }

    internal void PreviewRound(int number)
    {
        if (number < 1 || number > LastRouteRound || _routeRound == null) return;
        if (number != (_previewRound ?? _routeRound)) _expandedGates.Clear();
        _previewBossView = null;
        _previewRound = number == _routeRound ? null : number;
        if (_ready) DrawBoard();
    }

    private void OnRoundStep(object sender, RoutedEventArgs e)
    {
        if (_routeRound is not int current) return;
        PreviewRound(sender == ReturnRound ? current : (_previewRound ?? current) + (sender == NextRound ? 1 : -1));
    }

    public void SetRoundRouteContext(ShopEconomy? economy, RoundEnemyInfo? enemies)
    {
        var round = economy?.Round;
        var mode = economy?.Mode;
        if (enemies?.Round != round) enemies = null;
        if (_routeRound == round && _routeMode == mode &&
            (ReferenceEquals(_routeEnemies, enemies) || (_routeEnemies is not null && enemies is not null &&
             _routeEnemies.IsPartial == enemies.IsPartial && _routeEnemies.Names.SequenceEqual(enemies.Names) && _routeEnemies.Leaders.SequenceEqual(enemies.Leaders)
             && _routeEnemies.Bounties.SequenceEqual(enemies.Bounties) && _routeEnemies.BountyLanes.SequenceEqual(enemies.BountyLanes)
             && _routeEnemies.Counts.SequenceEqual(enemies.Counts) && _routeEnemies.BountyCounts.SequenceEqual(enemies.BountyCounts)))) return;
        var previousMap = CurrentMap;
        var previousWave = PlacementWave;
        var previousBoss = PlacementBoss;
        if (_routeRound != round || _routeMode != mode)
        {
            _expandedGates.Clear();
            _previewRound = null;
            _bossViewOverride = null;
            bool bossRound = IsBossRound(mode, round);
            if (!bossRound) _recognizedBossSide = null;
            if (bossRound || IsBossRound(_routeMode, _routeRound)) _lastPos.Clear();
        }
        bool liveRoundChanged = _routeRound != round && DisplayRoster.Units.Count > 0;
        _routeRound = round;
        _routeMode = mode;
        _routeEnemies = enemies;
        _routeMap = null;
        if (!_ready) return;
        if (!ReferenceEquals(previousMap, CurrentMap) && !ShowingLive)
        {
            _planCts?.Cancel();
            _plan = _recommended = null;
            _selected = null;
            _working = [];
            _dirty = false;
            RefreshAll();
            PublishPlan();
            ScheduleReplan();
            return;
        }
        if (_shownPage == Page.Main) DrawBoard();
        else RefreshBoardRoutes();
        if (ShowingLive) return;
        if (!liveRoundChanged && _state.Mode == PlacementMode.Balanced &&
            (previousWave < 14 && PlacementWave < 14 || previousWave == PlacementWave && previousBoss == PlacementBoss)) return;
        UpdateWavePlan();
    }

    private void UpdateWavePlan()
    {
        _planCts?.Cancel();
        if (_dirty)
        {
            _replanTimer.Stop();
            Reevaluate();
        }
        else ScheduleReplan();
    }

    private GarrisonMap? _lastSeen, _automaticMap;

    private GarrisonMap? BaseMap =>
        _state.ManualMap is { } id && _board?.Find(id) is { } manual ? manual : _recognized?.Map ?? _automaticMap ?? (DisplayRoster.Map is { } liveMap ? _board?.Find(liveMap) : null) ?? _lastSeen;

    private GarrisonMap? CurrentMap => BaseMap is { } map ? BossMapFor(map) : null;

    private GarrisonMap BossMapFor(GarrisonMap map) => _roundRouteStore?.BossMapFor(map, _routeMode, _routeRound) ?? map;

    private void OnMapChanged()
    {
        _expandedGates.Clear();
        _planCts?.Cancel();
        _bossViewOverride = null;
        _routeMap = null;
        _selected = null;
        _dirty = false;
        if (_pinsMap != CurrentMap?.Id) { _pins.Clear(); _pinsMap = CurrentMap?.Id; }
        _plan = _recommended = null;
        _working = [];
        RefreshAll();
        PublishPlan();
        ScheduleReplan();
    }

    // ── Tracking / pool ────────────────────────────────────────────────────

    private void OnTrackingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrackingViewModel.ShowAllStages))
        {
            if (_ready && _page == Page.Pool) RefreshPool();
            return;
        }
        if (e.PropertyName is nameof(TrackingViewModel.StageChoices) or nameof(TrackingViewModel.AutomaticStageSwitch))
        {
            if (_ready) RefreshPoolStageControls();
            return;
        }
        if (e.PropertyName == nameof(TrackingViewModel.TrackedOperators)) HookTracking();
        if (e.PropertyName is nameof(TrackingViewModel.TrackedOperators) or nameof(TrackingViewModel.TerminalLevel) or nameof(TrackingViewModel.SelectedStageChoice))
            InvalidateTracking();
    }

    private void InvalidateTracking()
    {
        if (Dispatcher.CheckAccess()) _planCts?.Cancel();
        Dispatcher.BeginInvoke(() => { RefreshAll(); ScheduleReplan(); });
    }

    private NotifyCollectionChangedEventHandler? _trackingHandler;
    private System.Collections.ObjectModel.ObservableCollection<TrackingEntry>? _hooked;

    private void HookTracking()
    {
        if (_hooked is not null && _trackingHandler is not null) _hooked.CollectionChanged -= _trackingHandler;
        _hooked = _tracking?.TrackedOperators;
        _trackingHandler = (_, _) => { if (!_applyingField && _tracking?.StageTargetsUpdating != true) InvalidateTracking(); };
        if (_hooked is not null) _hooked.CollectionChanged += _trackingHandler;
    }

    private IReadOnlySet<string>? _poolBans;

    internal void SetPoolBans(IReadOnlySet<string> bannedNames)
    {
        if (_poolBans?.SetEquals(bannedNames) == true) return;
        _poolBans = bannedNames;
        if (_ready && _page == Page.Pool) RefreshPool();
    }

    private IReadOnlyList<DeployPoolGroup> Groups() =>
        DeployPoolBuilder.Build(_tracking?.DisplayOperators ?? [], _operators, _state, _poolBans ?? _runExcluded);

    /// <summary>Owned operators; a duplicated operator gives one candidate per copy (keys 冻河, 冻河#2…).</summary>
    private List<PlacementCandidate> Candidates() =>
        _frozenCandidates ?? PlacementPlanRequest.Candidates(_state, _operators, PlanningRoster, CurrentMap?.Id, _routeRound);

    private bool IsEliteCopy(string key) =>
        _recommendedPool.FirstOrDefault(c => c.Key == key)?.IsElite ?? _state.IsElite(NameOf(key));

    private static string NameOf(string key) => PlacementKeys.NameOf(key);
    /// <summary>Display name of a key: 冻河#2 → 冻河②.</summary>
    private static string Display(string key)
    {
        string name = NameOf(key);
        return key.Length > name.Length && int.TryParse(key[(name.Length + 1)..], out int k) && k is >= 2 and <= 9
            ? name + (char)('①' + k - 1) : name;
    }

    private void SaveState()
    {
        if (_settings is { } s) _ = s.SaveDeployPoolAsync(_state);
    }

    // ── Planning ───────────────────────────────────────────────────────────

    private void ScheduleReplan()
    {
        if (!_ready) return;
        _planCts?.Cancel();
        _replanTimer.Stop();
        _replanTimer.Start();
    }

    private int PlacementWave => _routeRound is int round ? _roundRouteStore?.PlacementWaveRound(_routeMode, round) ?? 0 : 0;

    private string? PlacementBoss
    {
        get
        {
            if (PlacementWave < 14 || _routeRound is not int round) return null;
            var row = _forecasts.ElementAtOrDefault(round - 1);
            return _routeEnemies?.Leaders.FirstOrDefault() ?? CurrentOpeningBoss ??
                row?.Recorded?.Leaders.FirstOrDefault() ?? row?.Planned?.Leaders.FirstOrDefault() ?? row?.Boss;
        }
    }

    private LiveRoster PlanningRoster =>
        DisplayRoster.Observations.LastOrDefault() is { } frame && _liveScanner?.IsCurrentOwnership(frame) == false
            ? new(null, null, []) : DisplayRoster;

    private PlacementPlanRequest Request(GarrisonMap map) => PlacementPlanRequest.Create(map, Candidates(),
        _state, _pins, _tracking?.CurrentMapLineup, _tracking?.TrackedOperators ?? [], PlanningRoster,
        MinimizeMoves.IsChecked == true, _routeRound, PlacementWave, PlacementBoss,
        _state.Mode != PlacementMode.Balanced && _routeEnemies?.IsPartial == false ? RoundRoutesFor(map) : null);

    private void OnMinimizeMovesChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready || ShowingLive) return;
        ScheduleReplan();
    }

    internal async Task ReplanAsync()
    {
        _replanTimer.Stop();
        _planCts?.Cancel();
        var map = CurrentMap;
        var request = map is null ? null : Request(map);
        if (_planner is not { } planner || request is null || request.Pool.Count == 0)
        {
            _plan = _recommended = null;
            _recommendedPool = [];
            _working = [];
            RefreshAll();
            PublishPlan();
            return;
        }
        foreach (var key in _pins.Keys.Except(request.Options.Pins.Keys).ToArray()) _pins.Remove(key);
        var cts = _planCts = new CancellationTokenSource();
        SetStatus("正在计算站位…");
        SetComputing(true);
        RecomputeButton.IsEnabled = false;
        try
        {
            var plan = await Task.Run(() => planner.Plan(request, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _planCts != cts || planner != _planner) return;
            if (!ReferenceEquals(CurrentMap, request.Map) || !request.Pool.SequenceEqual(Candidates()) ||
                request.Options.Live.Count > 0 && PlanningRoster.Units.Count == 0)
            {
                ScheduleReplan();
                return;
            }
            _recommended = _plan = plan;
            _recommendedPool = request.Pool;
            _working = plan.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
            _dirty = false;
            if (_selected is not null && plan.Find(_selected) is null) _selected = null;
            SetStatus(null);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || _planCts != cts) return;
            Core.AppLogger.Warn("Deploy", $"Placement planning failed: {ex.Message}");
            SetStatus("站位计算出错：" + ex.Message);
        }
        finally
        {
            if (_planCts == cts)
            {
                _planCts = null;
                if (cts.IsCancellationRequested) SetStatus(null);
                RecomputeButton.IsEnabled = true;
                SetComputing(false);
            }
            cts.Dispose();
        }
        RefreshAll();
        PublishPlan();
    }

    private void Reevaluate()
    {
        if (_planner is null || CurrentMap is not { } map) return;
        _planCts?.Cancel();
        var request = Request(map);
        _plan = _planner.Evaluate(map, request.Pool, _working, request.Options);
        if (!_dirty) _recommended = _plan;
        RefreshAll();
        PublishPlan();
    }

    private void PublishPlan()
    {
        UpdateInGameHint();
        PlanChanged?.Invoke(ShowInGame ? _plan : null);
    }

    internal void UpdateInGameHint()
    {
        var visible = _liveScanner == null ? _recognized : _liveScanner.CurrentBoard;
        InGameHint.Text = !ShowInGame ? "格子 · 名字 · 朝向" : visible is null ? "等待己方棋盘"
            : _plan is null || _plan.Placed.Count == 0 ? "等待推荐站位"
            : _plan.Map.Id != visible.Map.Id ? "等待方案对应的地图" : "格子 · 名字 · 朝向";
    }

    private void SetStatus(string? text)
    {
        StatusText.Text = text ?? "";
        StatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── Rendering ──────────────────────────────────────────────────────────

    private enum Page { Main, Pool, NoMap }
    private Page? _shownPage;
    private PlacementPlan? _listedPlan;   // plan the operator cards were last animated for
    private string? _shownDetail;
    private string? _bouncePool;          // pool card to bounce after a toggle
    private int? _justOpenedTier;
    private Page _page = Page.Main;
    private bool _pickingMap;

    public void RefreshCustomRoster(bool confirmed = false)
    {
        _customRosterConfirmed = confirmed;
        _liveScanner?.SetReviewExclusions(PersonalScannerExclusions(), _runExcluded);
        if (!_ready) return;
        RefreshAll();
        ScheduleReplan();
    }

    private void RefreshAll()
    {
        if (!_ready) return;
        FollowRecognitionButton.Visibility = _state.ManualMap is not null ? Visibility.Visible : Visibility.Collapsed;
        var page = _page == Page.Pool ? Page.Pool : DisplayMap is null || _pickingMap ? Page.NoMap : Page.Main;
        if (page != _shownPage)
        {
            // Pool / map picker come in from the right, the main view from the left.
            FrameworkElement panel = page switch { Page.Pool => PoolPanel, Page.NoMap => NoMapPanel, _ => MainPanel };
            if (_shownPage is not null) PageTransition.SlideIn(panel, fromX: page == Page.Main ? -14 : 14);
            _shownPage = page;
        }
        MapFooter.Visibility = _page == Page.Pool || PivotPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        MapActions.Visibility = page == Page.Main ? Visibility.Visible : Visibility.Collapsed;
        MainPanel.Visibility = page == Page.Main ? Visibility.Visible : Visibility.Collapsed;
        PoolPanel.Visibility = page == Page.Pool ? Visibility.Visible : Visibility.Collapsed;
        NoMapPanel.Visibility = page == Page.NoMap ? Visibility.Visible : Visibility.Collapsed;
        if (page != Page.Main) RefreshBoardRoutes();
        if (page == Page.Pool) { RefreshPool(); return; }
        if (page == Page.NoMap) { RefreshNoMap(); return; }
        RefreshHeader();
        DrawBoard();
        RefreshPlacementSummary();
        if (ShowingLive) { RefreshLiveRows(); return; }
        BenchRow.Columns = 2;
        RefreshBench();
        RefreshPlanList();
        RefreshDetail();
    }

    private void RefreshPlacementSummary()
    {
        var plan = ShowingLive ? null : _plan;
        bool hasLive = !ShowingLive && CurrentMap is { } map && Request(map).Options.Live.Count > 0;
        MoveCard.Visibility = hasLive ? Visibility.Visible : Visibility.Collapsed;
        if (hasLive)
        {
            var moves = plan?.Moves;
            MoveSummary.Text = moves is null ? "正在匹配实况站位…" :
                $"换格或下场 {moves.Relocations.Count} 人 · 仅转向 {moves.Turns.Count} 人";
            var details = new List<string>();
            if (moves != null)
            {
                foreach (var move in moves.Relocations)
                    details.Add(Display(move.Key) + "→" + (move.To is { } cell ? PlacementCells.Code(cell) : "整备区"));
                foreach (var turn in moves.Turns)
                    details.Add(Display(turn.Key) + PlacementCells.FacingText(DisplayFacing(turn.Facing!.Value)));
                if (moves.UnknownFacings > 0) details.Add($"{moves.UnknownFacings} 人朝向未知，未计转向");
            }
            MoveDetails.Text = details.Count > 0 ? string.Join("、", details) : "开启后，收益接近时优先保留实况站位";
        }
        bool unassigned = plan?.UnassignedLayers.Count > 0;
        LayerCard.Visibility = plan?.Layers.Count > 0 || unassigned ? Visibility.Visible : Visibility.Collapsed;
        ConditionalLayers.Visibility = unassigned ? Visibility.Visible : Visibility.Collapsed;
        ConditionalLayers.Text = unassigned ? "待定 · " + string.Join("、", plan!.UnassignedLayers.Select(c =>
            $"{Display(c.Source)} +{c.Layers:0.##}（{c.Condition}）")) : "";
        LayerRows.ItemsSource = plan?.Layers.Select(row => new
        {
            row.Name, Amount = $"+{row.Layers:0.##}",
            Sources = string.Join("、", row.Contributions.GroupBy(c => (c.Source, c.Condition))
                .Select(g => $"{Display(g.Key.Source)} +{g.Sum(c => c.Layers):0.##}（{g.Key.Condition}）"))
        }).ToArray();
    }

    private void RefreshHeader()
    {
        var source = _tracking?.CurrentMapLineup;
        MapTeamName.Text = source?.Name ?? (_tracking?.TrackedOperators.Count > 0 ? "自选追踪" : "尚未选择阵容");
        MapTeamStage.Text = source?.Stages.FirstOrDefault(s => s.Id == source.SelectedStageId) is { } stage ? $"当前追踪阵容 · {stage.Name}" : "当前追踪阵容";
        MapSwitchButton.IsEnabled = _mapPlanner != null;
        var map = DisplayMap;
        MapName.Text = map?.Name ?? "未识别地图";
        bool manual = _state.ManualMap is not null;
        bool stale = !manual && _recognized is null && _automaticMap is null && DisplayRoster.Map is null && _lastSeen is not null;
        MapSourceText.Text = manual ? "手动" : stale ? "上次识别" : "自动识别地图";
        MapSourceDot.Fill = (Brush)FindResource(manual ? "TextSecondaryBrush" : stale ? "WarningBrush" : "SuccessBrush");
        MapThumb.Source = map is null ? null : Thumbnail(map.Id);
        var finals = _tracking?.TrackedOperators.Where(e => e.IsStageActive && !e.IsPlaceholderAlternative
            && e.Type == TrackingType.Operator && (!e.IsTransition || _tracking.StageChoices.Count > 0)).ToList() ?? [];
        var covs = finals.Select(e => _operators.GetValueOrDefault(e.Name)).Where(o => o is not null)
            .SelectMany(o => o!.CoreCovenants.Concat(o.AdditionalCovenants))
            .GroupBy(c => c).OrderByDescending(g => g.Count()).Take(2).Select(g => $"{g.Key} {g.Count()}");
        string level = _tracking is { TerminalLevel: > 0 } t ? $"终端 {t.TerminalLevel} 级" : "终端未识别";
        string camera = _recognized?.Camera == BoardCamera.Expanded ? " · 商店展开"
            : _recognized is not null ? " · 商店收起"
            : stale ? " · 暂时没看到棋盘" : "";
        MapSubline.Text = $"{level}{camera}" + (finals.Count > 0 ? " · " + string.Join(" + ", covs) : " · 还没有追踪阵容");
        RefreshOperatorSync();
        if (ShowingLive) { SetLiveSummary(); return; }
        LastFieldRead.Visibility = Visibility.Collapsed;
        SyncReadFieldButton.Visibility = Visibility.Collapsed;
        PoolMeta.ToolTip = null;
        int owned = Candidates().Count;
        PoolSummary.Text = _plan is null ? "整备区" : $"整备区 · {_plan.Bench.Count} 人";
        PoolMeta.Text = _plan is null ? (owned == 0 ? "先在干员状态标记已获取" : $"已获取 {owned} 名") : $"上场 {_plan.Placed.Count} · 参与推荐 {_plan.Placed.Count + _plan.Bench.Count}";
    }

    private static readonly Dictionary<string, BitmapImage?> Thumbs = [];

    private static BitmapImage? Thumbnail(string mapId)
    {
        if (Converters.LocalPathToImageConverter.LoadCached($"icons/maps/{mapId}.jpg") is { } updated) return updated;
        if (Thumbs.TryGetValue(mapId, out var cached)) return cached;
        BitmapImage? img = null;
        try { img = new BitmapImage(new Uri($"pack://application:,,,/HongxueCompanion;component/Resources/MapThumbs/{mapId}.jpg")); }
        catch (System.IO.IOException) { /* Maps without artwork still show their name. */ }
        Thumbs[mapId] = img;
        return img;
    }

    private Brush RoleBrush(PlacementRole role) => role switch
    {
        PlacementRole.Damage => (Brush)FindResource("DangerBrush"),
        PlacementRole.Tank => TankBrush,
        PlacementRole.Support => (Brush)FindResource("FinalBrush"),
        _ => StackerBrush,
    };

    private void DrawLegend() { }

    private GarrisonRoundRouteMatch? RoundRoutesFor(GarrisonMap map) =>
        _routeMap == map.Id ? _routeMatch : FindRoutes(map);

    private string? CurrentOpeningBoss
    {
        get
        {
            if (_routeRound is not int round || !IsBossRound(_routeMode, round) || _routeMode?.StartsWith("规程等级", StringComparison.Ordinal) != true ||
                _routeEnemies is not { IsPartial: false, Leaders.Count: 0 }) return null;
            var row = _forecasts.ElementAtOrDefault(round - 1);
            return row is { Keys: null, Boss.Length: > 0 } ? row.Boss : null;
        }
    }

    private GarrisonRoundRouteMatch? FindRoutes(GarrisonMap map)
    {
        if (_routeRound is not int round) return null;
        IReadOnlyList<string> names = _routeEnemies?.RouteNames ?? [];
        if (CurrentOpeningBoss is { } boss) names = [.. names, boss];
        return _roundRouteStore?.Find(map.Id, _routeMode, round, names, _routeEnemies?.IsPartial != true,
            IsBossRound(_routeMode, round) ? BossSideFor(map, BossViewFor(map)) : null);
    }

    private void RefreshBoardRoutes()
    {
        var map = DisplayMap;
        if (map != null && _routeMap == map.Id) return;
        _routeClock.Stop(ShowRoutePhase);
        _routeClock = new();
        _routeMap = map?.Id;
        _routeMatch = map == null ? null : FindRoutes(map);
        _bountyRoutes = _routeMatch != null && map != null && _routeRound is int round
            ? (_routeEnemies?.Bounties ?? []).ToDictionary(name => name,
                name => _roundRouteStore!.FindBountyPaths(map.Id, _routeMode, round, name,
                    _routeEnemies!.BountyLanes.GetValueOrDefault(name)))
            : [];

        // Stage grids have their own origins, exits and side clipping. A matching map ID
        // alone does not make those coordinates valid for the recognised camera.
        BoardRoutes? next = null;
        if (map != null && _routeMatch is { Grid: null, Status: GarrisonRouteStatus.Confirmed or GarrisonRouteStatus.Candidates })
        {
            var routes = _routeMatch.Routes.Select(r => new BoardRoute(r.Path, r.Candidate, false))
                .Concat(_bountyRoutes.Values.SelectMany(paths => paths).Select(r => new BoardRoute(r.Path, true, true)))
                .ToArray();
            if (routes.Length > 0) next = new(map.Id, routes, _routeClock);
        }
        if (CurrentBoardRoutes == null && next == null) return;
        CurrentBoardRoutes = next;
        BoardRoutesChanged?.Invoke();
    }

    private void DrawBoard()
    {
        _routeArrowTransform.BeginAnimation(MatrixTransform.MatrixProperty, null);
        _routeRows.Clear();
        RoundEnemyPanel.RouteDetails.Children.Clear();
        RoundEnemyPanel.UnroutedEnemies.Children.Clear();
        BoardCanvas.Children.Clear();
        StageRoutesCanvas.Children.Clear();
        StageRoutesBox.Visibility = Visibility.Collapsed;
        BossSideButton.Visibility = Visibility.Collapsed;
        _bossColumns = _bossColOffset = 0;
        RoundRouteStatus.ToolTip = null;
        RefreshBoardRoutes();
        if (DisplayMap is not { } map)
        {
            UpdateRoutePlayback();
            return;
        }
        var displayRound = _previewRound ?? _routeRound;
        RoundSteps.Visibility = displayRound.HasValue ? Visibility.Visible : Visibility.Collapsed;
        RouteRoundLabel.Text = $"R{displayRound} {(_previewRound.HasValue ? "预览" : "当前")}";
        ReturnRound.Visibility = _previewRound.HasValue ? Visibility.Visible : Visibility.Collapsed;
        PreviousRound.IsEnabled = displayRound > 1;
        NextRound.IsEnabled = displayRound < LastRouteRound;
        var wave = _previewRound is int number ? _forecasts.ElementAtOrDefault(number - 1) : null;
        var displayEnemies = _previewRound.HasValue ? wave?.Recorded ?? wave?.Planned : _routeEnemies;
        var displayMatch = _routeMatch;
        var displayBounties = _bountyRoutes;
        var category = wave is { Category: not "候选" } ? wave.Category : "";
        if (_previewRound is int previewNumber && _roundRouteStore != null)
        {
            map = _roundRouteStore.BossMapFor(_board?.Find(map.Id) ?? map, _routeMode, previewNumber);
            displayMatch = _roundRouteStore.Find(map.Id, _routeMode, previewNumber, displayEnemies?.RouteNames ?? [],
                displayEnemies != null, IsBossRound(_routeMode, previewNumber) ? BossSideFor(map, BossViewFor(map)) : null,
                wave?.Keys, wave?.Boss);
            displayBounties = (displayEnemies?.Bounties ?? []).ToDictionary(name => name,
                name => _roundRouteStore.FindBountyPaths(map.Id, _routeMode, previewNumber, name,
                    displayEnemies!.BountyLanes.GetValueOrDefault(name)));
        }
        BoardCanvas.IsHitTestVisible = !_previewRound.HasValue;
        BoardStatusText.Visibility = _previewRound.HasValue ? Visibility.Collapsed : Visibility.Visible;
        BoardTitleText.Text = _previewRound.HasValue ? "路线预览" : ShowingLive ? "实况棋盘" : "推荐站位";
        BoardHelpText.Text = ShowingLive
            ? "左键棋盘或整备区格子，可复核/更换干员，或补录漏识干员。\n右键干员可复核、更换、标为空格、出售，或忽略（召唤物/非干员）。"
            : "左键点击干员可查看攻击范围与详情，拖动可调整站位。\n右键模拟地图或整备区的干员，可以出售干员；右键模拟地图也可标记推荐站位有误。";
        if (ShowingLive)
        {
            var visible = VisibleUnits;
            int pending = visible.Count(u => u.Name == null);
            if (_roster.Map == map.Id && _roster.Observations.LastOrDefault() is { } last)
                pending += last.UncertainSlots.Count(s => visible.All(u => u.Mark.Slot != s));
            BoardStatusText.Text = _editSlot is { } selected ? $"已选 {selected}" : pending > 0 ? $"{pending} 格待复核" : "";
        }
        else BoardStatusText.Text = _plan == null ? "" : $"{_plan.Placed.Count} 人上场";
        int allCols = map.ColumnCount, rows = map.RowCount;
        // Rows / columns with nothing on them (every map's row E, columns 1, 11 and 12) are left out.
        while (rows > 1 && Enumerable.Range(0, allCols).All(c => map.Cells[rows - 1, c] == BoardCellType.Blocked)) rows--;
        bool EmptyCol(int c) => Enumerable.Range(0, rows).All(r => map.Cells[r, c] == BoardCellType.Blocked);
        int c0 = 0, c1 = allCols - 1;
        while (c0 < c1 && EmptyCol(c0)) c0++;
        while (c1 > c0 && EmptyCol(c1)) c1--;
        _firstCol = map.FirstColumn + c0;
        _lastCol = map.FirstColumn + c1;
        _rows = rows;
        var text3 = (Brush)FindResource("TextSecondaryBrush");
        var raised = (Brush)FindResource("SectionBackgroundBrush");
        var line = (Brush)FindResource("LineBrush");
        var bossView = BossViewFor(map);
        var bossGrid = IsBossRound(_routeMode, displayRound) ? displayMatch?.Grid : null;
        BoardCanvas.ClipToBounds = bossGrid is not null;
        BoardBox.StretchDirection = bossGrid is null ? StretchDirection.Both : StretchDirection.DownOnly;
        if (bossGrid is not null)
        {
            _drawnBossSide = BossSideFor(map, bossView);
            _bossColumns = bossGrid[0].Length;
            (_bossColOffset, _bossColEnd) = StageColumns(_bossColumns, bossView == BossView.Full ? null : _drawnBossSide);
            // Both origins map local A1 to the first deployment row of the stage.
            _bossPlanOrigin = StageOrigin(_routeMode);
            BoardCanvas.Width = (_bossColEnd - _bossColOffset) * S;
            BoardCanvas.Height = bossGrid.Length * S;
            BossSideButton.Visibility = SoloBoss ? Visibility.Collapsed : Visibility.Visible;
            BossSideButton.Content = bossView switch
            {
                BossView.Left => "左侧战区 ⇄",
                BossView.Right => "右侧战区 ⇄",
                _ => "全场战区 ⇄"
            };
            DrawStageGrid(BoardCanvas, bossGrid, raised, line, _bossColOffset, _bossColEnd, S);
        }
        else
        {
            int cols = c1 - c0 + 1;
            BoardCanvas.Width = L + cols * S + 2;
            BoardCanvas.Height = T + rows * S + 2;
            for (int i = 0; i < cols; i++)
                Place(Text((c0 + i + 1).ToString(), 8, "TextSecondaryBrush", center: true, width: S), L + i * S, 0);
            for (int r = 0; r < rows; r++)
                Place(Text(((char)('A' + r)).ToString(), 8, "TextSecondaryBrush", center: true, width: 12), 0, T + r * S + 4);
        }
        var accentSoft = (Brush)FindResource("AccentSoftBrush");
        var accentBorder = (Brush)FindResource("AccentBorderBrush");
        foreach (var (cell, type) in map.AllCells())
        {
            if (!Visible(cell)) continue;
            if (_bossColumns > 0 && !GarrisonMap.CanDeploy(type, false) && type != BoardCellType.Defense) continue;
            var rect = TerrainTile(this, type, S, _bossColumns > 0);
            if (ShowingLive && GarrisonMap.CanDeploy(type, false))
            {
                var slot = new FieldSlot(cell.Col, cell.Row);
                rect.Tag = slot;
                rect.Cursor = Cursors.Hand;
                rect.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenSlot(slot); };
            }
            double x = CellX(cell.Col) + 1;
            double y = CellY(cell.Row) + 1;
            Place(rect, x, y);
            if (_bossColumns > 0 && type == BoardCellType.Defense && bossView == BossView.Full)
            {
                var otherGate = new Rectangle { Width = S - 2, Height = S - 2, RadiusX = 3, RadiusY = 3,
                    Stroke = BossDefenseBrush, StrokeThickness = 1, IsHitTestVisible = false };
                Place(otherGate, BoardCanvas.Width - x - S + 2, y);
            }
            else if (bossGrid is { Length: 6 } && bossView == BossView.Full)
            {
                var otherTile = new Rectangle { Width = S - 2, Height = S - 2, RadiusX = 3, RadiusY = 3,
                    Fill = rect.Fill, Stroke = rect.Stroke, StrokeDashArray = rect.StrokeDashArray, IsHitTestVisible = false };
                Place(otherTile, BoardCanvas.Width - x - S + 2, y);
            }
        }

        HashSet<BoardCell>? bossGates = _bossColumns > 0 ? [] : null;
        if (displayRound is int roundNumber)
        {
            var detail = displayMatch?.Status switch
            {
                GarrisonRouteStatus.Confirmed => string.Join("、", displayMatch.Routes.Select(route =>
                    (route.Path.Lane switch { "lower" => "下路", "upper" => "上路", _ => "关卡" }) + (route.Path.Flying ? "飞行" : "地面")).Distinct()) + "路线",
                GarrisonRouteStatus.Candidates => "实线为确定路线，虚线为候选路线",
                GarrisonRouteStatus.WaitingForEnemies => "基础路线（虚线）· 等待敌人名单",
                GarrisonRouteStatus.Unmatched => "基础路线（虚线）· 名单未匹配",
                _ when string.IsNullOrWhiteSpace(_routeMode) => "等待识别难度",
                GarrisonRouteStatus.Uncovered => "该地图、难度或回合缺少路线数据",
                _ => "本回合路线数据不足",
            };
            if (displayEnemies?.IsPartial == true && displayMatch is { Status: GarrisonRouteStatus.Confirmed })
                detail += "（按怪组推算，名单待补全）";
            RoundRouteStatus.Text = _previewRound.HasValue
                ? $"{(category.Length == 0 ? "" : category + " · ")}{(displayEnemies == null && displayMatch?.Status == GarrisonRouteStatus.Candidates ? "候选出怪与路线" : detail)}"
                : $"第 {roundNumber} 回合 · {detail}";
            RoundRouteStatus.ToolTip = RoundRouteStatus.Text;
            if (displayMatch is not null)
            {
                if (_bossColumns == 0 && displayMatch.Grid is { } grid)
                {
                    StageRoutesBox.Visibility = Visibility.Visible;
                    StageRoutesCanvas.Width = grid[0].Length * S;
                    StageRoutesCanvas.Height = grid.Length * S;
                    DrawStageGrid(StageRoutesCanvas, grid, raised, line, 0, grid[0].Length, S);
                }
                foreach (var route in displayMatch.Routes.OrderByDescending(r => r.Candidate))
                    foreach (var segment in route.Path.Segments)
                        DrawRoute(segment, (Brush)FindResource(route.Path.Flying ? "AccentBrush" : "DangerBrush"), 2.6,
                            route.Candidate ? [3, 2] : null, route);
                foreach (var route in displayBounties.Values.SelectMany(routes => routes))
                    foreach (var segment in route.Path.Segments)
                        DrawRoute(segment, (Brush)FindResource("AccentBrush"), 2.6, [3, 2], route);
                BuildRouteDetails(displayMatch, displayBounties, displayEnemies?.BountyCounts);
                if (!_previewRound.HasValue && displayMatch.Routes.Any(r => r.Sources.Count > 0))
                    RoundRouteStatus.ToolTip = detail + "\n" + string.Join("\n", displayMatch.Routes.SelectMany(r => r.Sources).Distinct()
                        .GroupBy(s => (s.Enemy, s.Level, s.Candidate)).Select(g =>
                            $"{(g.Key.Candidate ? "候选 · " : "")}{g.Key.Enemy} · {g.Key.Level.Replace("level_act3autochess_", "")} · {string.Join("、", g.Select(s => s.Route))}"));
            }
        }
        else
        {
            RoundRouteStatus.Text = "地图参考路线";
            for (int k = 0; k < map.Routes.Count; k++)
                DrawRoute(map.Routes[k], (Brush)FindResource("DangerBrush"), k == map.Routes.Count - 1 ? 2.6 : 1.4, [3, 2], null);
        }
        RoundEnemyPanel.ShowRound(displayRound, _previewRound.HasValue, category, displayMatch, displayEnemies);
        if (displayMatch != null && RoundEnemyPanel.RouteDetails.Visibility == Visibility.Collapsed &&
            displayEnemies is { IsPartial: false, IsReading: false, Hint: null } roster)
        {
            var names = roster.RouteNames;
            if (roster.Bounties.Count > 0 || names.Any(n => EnemyCatalog.Default.Find(n) != null || EnemyCatalog.Default.FindBoss(n) != null))
            {
                RoundEnemyPanel.SummaryText.Visibility = RoundEnemyPanel.PreviewFallback.Visibility = Visibility.Collapsed;
                foreach (var (name, count, bounty) in roster.EnumerateEnemies())
                {
                    RoundEnemyPanel.UnroutedEnemies.Children.Add(RouteEnemyChip(name,
                        count > 0 ? new SpawnCount(count, count) : null, bounty));
                }
            }
        }
        UpdateRoutePlayback();

        void DrawRoute(IReadOnlyList<BoardCell> route, Brush brush, double thickness, DoubleCollection? dash, GarrisonRoundRoute? match)
        {
            if (route.Count == 0) return;
            bool stage = match is not null && displayMatch?.Grid is not null;
            var canvas = stage && _bossColumns == 0 ? StageRoutesCanvas : BoardCanvas;
            bool stationary = route.All(c => c == route[0]);
            if (bossGrid is { Length: 6 } && !stationary && ReferenceEquals(route, match?.Path.Segments[^1]))
                route = ConnectStageExit(route, map, _bossPlanOrigin, _bossColumns);
            IEnumerable<Point[]> segments = _bossColumns > 0 ? BossRouteSegments(route, _bossColOffset, _bossColEnd, S) :
                [route.Select(c => new Point((stage ? c.Col * S : CellX(c.Col)) + S / 2,
                    (stage ? c.Row * S : CellY(c.Row)) + S / 2)).ToArray()];
            foreach (var points in segments)
            {
                if (stationary)
                {
                    var marker = new Ellipse { Width = 7, Height = 7, Stroke = brush, StrokeThickness = 2,
                        StrokeDashArray = dash, IsHitTestVisible = false };
                    Canvas.SetLeft(marker, points[0].X - 3.5);
                    Canvas.SetTop(marker, points[0].Y - 3.5);
                    canvas.Children.Add(marker);
                    continue;
                }
                if (route[0].Col == _bossColumns / 2 && bossGates?.Add(route[0]) == true)
                    Place(new Rectangle { Width = S - 2, Height = S - 2, RadiusX = 2, RadiusY = 2,
                        Stroke = (Brush)FindResource("DangerBrush"), StrokeThickness = 1.5, IsHitTestVisible = false },
                        StageX(route[0].Col) + 1, route[0].Row * S + 1);
                canvas.Children.Add(new Polyline
                {
                    Points = new PointCollection(points), Stroke = brush, StrokeThickness = thickness, StrokeDashArray = dash,
                    Opacity = match is null ? 0.75 : 1, IsHitTestVisible = false, Tag = match
                });
            }
        }

        if (_previewRound.HasValue) return;

        // Selected operator: where it can go, its range, and where the planner had it.
        if (_selected is { } sel && _working.TryGetValue(sel, out var sv) && _planner is not null)
        {
            var occupied = _working.Where(kv => kv.Key != sel).Select(kv => kv.Value.Cell).ToHashSet();
            bool melee = _planner.IsMelee(NameOf(sel));
            foreach (var (cell, type) in map.AllCells())
            {
                if (!Visible(cell)) continue;
                if (cell == sv.Cell || occupied.Contains(cell) || !GarrisonMap.CanDeploy(type, melee)) continue;
                Place(new Rectangle { Width = S - 8, Height = S - 8, Stroke = accentBorder, StrokeDashArray = [2, 2], RadiusX = 2, RadiusY = 2, IsHitTestVisible = false },
                    CellX(cell.Col) + 4, CellY(cell.Row) + 4);
            }
            if (_operators.GetValueOrDefault(NameOf(sel))?.Profile?.RangeFor(IsEliteCopy(sel)) is { } range)
                foreach (var (dx, dy) in range.Offsets(sv.Facing))
                {
                    var c = new BoardCell(sv.Cell.Col + dx, sv.Cell.Row + dy);
                    if (!Visible(c)) continue;
                    Place(new Rectangle { Width = S, Height = S, Fill = accentSoft, Stroke = (Brush)FindResource("AccentBrush"), StrokeThickness = 1.2, RadiusX = 3, RadiusY = 3, IsHitTestVisible = false },
                        CellX(c.Col), CellY(c.Row));
                }
            if (_dirty && _recommended?.Find(sel) is { } rec && rec.Cell != sv.Cell)
            {
                Place(new Rectangle { Width = S - 2, Height = S - 2, Stroke = text3, StrokeThickness = 1.4, StrokeDashArray = [2, 2], RadiusX = 4, RadiusY = 4, IsHitTestVisible = false },
                    CellX(rec.Cell.Col) + 1, CellY(rec.Cell.Row) + 1);
                var a = new Point(CellX(rec.Cell.Col) + S / 2, CellY(rec.Cell.Row) + S / 2 + 6);
                var b = new Point(CellX(sv.Cell.Col) + S / 2, CellY(sv.Cell.Row) + S / 2 + 6);
                var mid = new Point((a.X + b.X) / 2, Math.Max(a.Y, b.Y) + 10);
                var fig = new PathFigure { StartPoint = a, Segments = { new QuadraticBezierSegment(mid, b, true) } };
                BoardCanvas.Children.Add(new Path { Data = new PathGeometry([fig]), Stroke = (Brush)FindResource("AccentBrush"), StrokeThickness = 1.3, StrokeDashArray = [2, 2], IsHitTestVisible = false });
            }
        }

        if (ShowingLive)
        {
            if (_roster.Observations.LastOrDefault() is { } observation && observation.Map == map.Id)
                foreach (var slot in observation.UncertainSlots.Where(slot => !slot.Bench && !VisibleUnits.Any(u => u.Mark.Slot == slot)))
                {
                    var uncertain = LiveTile(null);
                    uncertain.Child = Text("…",13,"TextPrimaryBrush",bold:true,center:true);
                    uncertain.SetResourceReference(Border.BackgroundProperty,"WarningTintBrush");
                    uncertain.ToolTip = $"{slot} · 占用待确认";
                    Place(uncertain, CellX(slot.Col)+1,CellY(slot.Row)+1);
                }
            foreach (var unit in VisibleUnits.Where(u => !u.Mark.Slot.Bench))
                Place(LiveTile(unit), CellX(unit.Mark.Slot.Col) + 1, CellY(unit.Mark.Slot.Row) + 1);
            if (_editSlot is { Bench: false } edited)
            {
                var indicator = new Border { Width = S - 2, Height = S - 2, CornerRadius = new(3), BorderThickness = new(2),
                    BorderBrush = (Brush)FindResource("AccentBrush"), IsHitTestVisible = false };
                if (_editUnit == null) indicator.Child = Text("＋", 12, "AccentBrush", true, true);
                Place(indicator, CellX(edited.Col) + 1, CellY(edited.Row) + 1);
            }
            return;
        }
        if (_plan is null) return;
        int animIndex = 0;
        foreach (var p in _plan.Placed)
        {
            if (!_working.TryGetValue(p.Key, out var v)) continue;
            var brush = RoleBrush(p.Role);
            bool selected = p.Key == _selected;
            // Operator: its avatar framed in the role colour; facing = a short bar just outside that edge.
            var cellBox = new Grid { Width = S - 2, Height = S - 2, Cursor = Cursors.SizeAll, Tag = p.Key, Background = Brushes.Transparent };
            cellBox.Children.Add(new Border
            {
                Background = brush,
                BorderBrush = selected ? (Brush)FindResource("AccentBrush") : brush,
                BorderThickness = new Thickness(selected ? 2.5 : 2),
                Child = new Avatar { Text = p.Name, Source = _operators.GetValueOrDefault(p.Name)?.IconPath, Small = true },
            });
            cellBox.Children.Add(FacingBar(DisplayFacing(v.Facing), brush));
            if (_pins.ContainsKey(p.Key))
                cellBox.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = PinBrush, Stroke = (Brush)FindResource("CardBackgroundBrush"), StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -3, 0) });
            if (_selected is not null && !selected && !_pins.ContainsKey(p.Key)) cellBox.Opacity = 0.4;
            cellBox.ToolTip = $"{Display(p.Key)} · {PlacementRoleText.Of(p.Role)} · {p.CellCode} · {PlacementCells.FacingText(DisplayFacing(v.Facing))}";
            cellBox.MouseLeftButtonDown += OnOperatorMouseDown;
            var target = new Point(CellX(v.Cell.Col) + 1, CellY(v.Cell.Row) + 1);
            Place(cellBox, target.X, target.Y);
            AnimateOperator(cellBox, p.Key, target, animIndex++);
        }
        _lastPos.Clear();
        foreach (var p in _plan.Placed)
            if (_working.TryGetValue(p.Key, out var v)) _lastPos[p.Key] = new Point(CellX(v.Cell.Col) + 1, CellY(v.Cell.Row) + 1);
        _lastBoardMap = map.Id;
    }

    // ── Motion ─────────────────────────────────────────────────────────────

    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction Pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
    private readonly Dictionary<string, Point> _lastPos = [];
    private string? _lastBoardMap;

    /// <summary>
    /// Operators glide from where they were to their new cell when the plan changes (or from the drop point after a
    /// drag); operators new to the board pop in one after another.
    /// </summary>
    private void AnimateOperator(FrameworkElement e, string key, Point target, int index)
    {
        if (!IsVisible) return;
        if (_lastBoardMap == CurrentMap?.Id && _lastPos.TryGetValue(key, out var from))
        {
            if ((from - target).Length < 0.5) return;
            e.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(from.X, target.X, TimeSpan.FromMilliseconds(260)) { EasingFunction = Ease });
            e.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(from.Y, target.Y, TimeSpan.FromMilliseconds(260)) { EasingFunction = Ease });
            return;
        }
        var scale = new ScaleTransform(0.4, 0.4);
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        e.RenderTransform = scale;
        var delay = TimeSpan.FromMilliseconds(35 * index);
        double opacity = e.Opacity;
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, opacity, TimeSpan.FromMilliseconds(180)) { BeginTime = delay, EasingFunction = Ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = delay, EasingFunction = Pop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = delay, EasingFunction = Pop });
    }

    /// <summary>Cards fade and rise in, staggered (only when their content is new, not on every redraw).</summary>
    private static void RiseIn(FrameworkElement e, int index, double dy = 6)
    {
        var move = new TranslateTransform(0, dy);
        e.RenderTransform = move;
        var delay = TimeSpan.FromMilliseconds(Math.Min(index, 12) * 22);
        e.Opacity = 0;
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { BeginTime = delay, EasingFunction = Ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, TimeSpan.FromMilliseconds(220)) { BeginTime = delay, EasingFunction = Ease });
    }

    /// <summary>A short press-and-release on a card the player just toggled.</summary>
    private static void Bounce(FrameworkElement e)
    {
        var scale = new ScaleTransform(1, 1);
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        e.RenderTransform = scale;
        var a = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = Pop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>Dims the board while a new plan is being computed.</summary>
    private void SetComputing(bool computing) =>
        BoardCanvas.BeginAnimation(OpacityProperty, new DoubleAnimation(computing ? 0.55 : 1, TimeSpan.FromMilliseconds(computing ? 250 : 180)) { EasingFunction = Ease });

    private static UIElement FacingBar(Facing f, Brush brush) => f switch
    {
        Facing.Right => new Rectangle { Width = 3, Height = 9, Fill = brush, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, -5, 0), RadiusX = 1, RadiusY = 1, IsHitTestVisible = false },
        Facing.Left => new Rectangle { Width = 3, Height = 9, Fill = brush, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-5, 0, 0, 0), RadiusX = 1, RadiusY = 1, IsHitTestVisible = false },
        Facing.Down => new Rectangle { Width = 9, Height = 3, Fill = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -5), RadiusX = 1, RadiusY = 1, IsHitTestVisible = false },
        _ => new Rectangle { Width = 9, Height = 3, Fill = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -5, 0, 0), RadiusX = 1, RadiusY = 1, IsHitTestVisible = false },
    };

    private static UIElement FacingArrow(Facing f, Brush brush)
    {
        // A small triangle on the edge the operator faces.
        var tri = new Polygon { Fill = brush, Points = [new Point(0, 0), new Point(5, 3.5), new Point(0, 7)], IsHitTestVisible = false };
        var (h, vAlign, angle, margin) = f switch
        {
            Facing.Right => (HorizontalAlignment.Right, VerticalAlignment.Center, 0.0, new Thickness(0, 0, -4, 0)),
            Facing.Down => (HorizontalAlignment.Center, VerticalAlignment.Bottom, 90.0, new Thickness(0, 0, 0, -4)),
            Facing.Left => (HorizontalAlignment.Left, VerticalAlignment.Center, 180.0, new Thickness(-4, 0, 0, 0)),
            _ => (HorizontalAlignment.Center, VerticalAlignment.Top, 270.0, new Thickness(0, -4, 0, 0)),
        };
        tri.HorizontalAlignment = h;
        tri.VerticalAlignment = vAlign;
        tri.Margin = margin;
        tri.RenderTransformOrigin = new Point(0.5, 0.5);
        tri.RenderTransform = new RotateTransform(angle);
        tri.Width = 5;
        tri.Height = 7;
        return tri;
    }

    private int _firstCol, _lastCol, _rows;
    private bool Visible(BoardCell c) => c.Col >= _firstCol && c.Col <= _lastCol && c.Row >= 0 && c.Row < _rows;
    private int MirrorBossColumn(int col) => StageColumn(col, _bossColumns, _drawnBossSide);
    private double CellX(int col) => _bossColumns == 0 ? L + (col - _firstCol) * S :
        StageX(MirrorBossColumn(col + _bossPlanOrigin.Col));

    private double CellY(int row) => (_bossColumns == 0 ? T : _bossPlanOrigin.Row * S) + row * S;

    private BoardCell BoardCellAt(Point point)
    {
        int col = (int)Math.Floor((point.X - (_bossColumns == 0 ? L : 0)) / S);
        int row = (int)Math.Floor((point.Y - CellY(0)) / S);
        if (_bossColumns == 0) return new(col + _firstCol, row);
        return new(MirrorBossColumn(col + _bossColOffset) - _bossPlanOrigin.Col, row);
    }

    private Facing DisplayFacing(Facing facing) => _bossColumns > 0 ? StageFacing(facing, _drawnBossSide) : facing;

    private void Place(UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        BoardCanvas.Children.Add(e);
    }

    private TextBlock Text(string text, double size, string brush, bool bold = false, bool center = false, double width = double.NaN,
        Thickness margin = default) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Foreground = (Brush)FindResource(brush),
        TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
        Width = width,
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    internal Border RouteEnemyChip(string name, SpawnCount? count, bool bounty = false) =>
        EnemyDetails.RouteEnemyChip(this, name, count, bounty, currentMode: _routeMode);

    private void RefreshBench()
    {
        BenchRow.Children.Clear();
        var bench = _plan?.Bench ?? [];
        BenchRow.Visibility = bench.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var b in bench)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 6, 2), Background = Brushes.Transparent,
                ContextMenu = new ContextMenu() };
            AddPlanSaleItem(row.ContextMenu, b.Name);
            row.Children.Add(new Avatar { Width = AvatarSizes.Xs, Height = AvatarSizes.Xs, Text = b.Name, Source = _operators.GetValueOrDefault(NameOf(b.Name))?.IconPath, Small = true, Opacity = 0.9 });
            row.Children.Add(Text(Display(b.Name), 11, "TextPrimaryBrush", margin: new Thickness(6, 0, 4, 0)));
            if (b.Note.Length > 0)
                row.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                    Background = (Brush)FindResource("EliteTintBrush"), ToolTip = b.Note,
                    Child = new TextBlock { Text = ShortNote(b.Note), FontSize = 9, Foreground = (Brush)FindResource("EliteBrush"), TextTrimming = TextTrimming.CharacterEllipsis },
                });
            BenchRow.Children.Add(row);
        }
    }

    private static string ShortNote(string note) =>
        note.StartsWith("在整备区也生效") ? "整备区生效" : note.StartsWith("整备区也算") ? "凑盟约" : note.Length > 6 ? note[..6] : note;

    private Brush Tint(Brush brush, double opacity)
    {
        var source = brush as SolidColorBrush ?? (SolidColorBrush)FindResource("TextSecondaryBrush");
        var tint = source.Clone();
        tint.Opacity = opacity;
        return tint;
    }

    private void RefreshPlanList()
    {
        ChecksRow.Children.Clear();
        OperatorGrid.Children.Clear();
        bool show = _plan is not null && _selected is null;
        PlanPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ChecksBorder.Visibility = _plan is null ? Visibility.Collapsed : Visibility.Visible;
        if (_plan is null)
        {
            if (StatusText.Visibility != Visibility.Visible)
                SetStatus(Candidates().Count == 0 ? "干员池里还没有已拥有的干员：点下方“干员池 ›”，把手上的干员点亮。" : null);
            return;
        }
        foreach (var c in _plan.Checks)
        {
            // Hard requirements: ✓ / ✗. Hints (e.g. 蓝箭头): neutral, never red.
            (string sign, string fg, string? bg, string? border) = c.IsHint ? ("i", "TextSecondaryBrush", (string?)null, (string?)"BorderBrush")
                : c.Ok ? ("✓", "SuccessTextBrush", "SectionBackgroundBrush", null) : ("✗", "DangerBrush", "DangerTintBrush", null);
            var tb = new TextBlock { FontSize = 10, Foreground = (Brush)FindResource(c.Ok || c.IsHint ? "TextSecondaryBrush" : "DangerBrush") };
            tb.Inlines.Add(new System.Windows.Documents.Run(sign + " ") { FontWeight = FontWeights.Black, Foreground = (Brush)FindResource(fg) });
            tb.Inlines.Add(new System.Windows.Documents.Run(c.Text));
            ChecksRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 4, 3),
                Background = bg is null ? Brushes.Transparent : (Brush)FindResource(bg),
                BorderBrush = border is null ? Brushes.Transparent : (Brush)FindResource(border), BorderThickness = new Thickness(border is null ? 0 : 1),
                Child = tb,
                ToolTip = c.IsHint ? "提示，不是硬要求" : null,
            });
        }
        if (!show) return;
        bool animateCards = IsVisible && !ReferenceEquals(_listedPlan, _plan);
        foreach (var p in _plan.Placed)
        {
            var brush = RoleBrush(p.Role);
            var card = new Border
            {
                Background = (Brush)FindResource("CardBackgroundBrush"),
                BorderBrush = (Brush)FindResource("LineBrush"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 4, 4),
                Height = 40,
                Cursor = Cursors.Hand,
                ClipToBounds = true,
                ToolTip = string.Join("\n", p.Notes.DefaultIfEmpty("点开看站位理由")),
            };
            card.SetResourceReference(Border.CornerRadiusProperty, "RowCornerRadius");
            var grid = new Grid();
            grid.Children.Add(new Rectangle { Width = 3, Fill = brush, HorizontalAlignment = HorizontalAlignment.Left });
            var dock = new DockPanel { Margin = new Thickness(9, 0, 6, 0) };
            var opData = _operators.GetValueOrDefault(p.Name);
            dock.Children.Add(new Avatar { Width = AvatarSizes.Sm, Height = AvatarSizes.Sm, Text = p.Name, Source = opData?.IconPath, Small = true, VerticalAlignment = VerticalAlignment.Center });
            var tag = new Border
            {
                Background = Tint(brush, 0.14), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = PlacementRoleText.Of(p.Role), FontSize = 9, Foreground = brush },
            };
            DockPanel.SetDock(tag, Dock.Right);
            dock.Children.Add(tag);
            if (_pins.ContainsKey(p.Key))
            {
                var pin = new Ellipse { Width = 6, Height = 6, Fill = PinBrush, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "已固定" };
                DockPanel.SetDock(pin, Dock.Right);
                dock.Children.Add(pin);
            }
            var body = new StackPanel { ClipToBounds = true, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(Text(Display(p.Key) + (IsEliteCopy(p.Key) ? " · 精" : ""), 11, "TextPrimaryBrush", bold: true));
            if (opData is not null)
            {
                var covenants = Text("", 9.5, "TextSecondaryBrush");
                Controls.PanelToolTip.AppendNames(covenants, opData.CoreCovenants.Concat(opData.AdditionalCovenants), " · ");
                body.Children.Add(covenants);
            }
            dock.Children.Add(body);
            grid.Children.Add(dock);
            card.Child = grid;
            string key = p.Key;
            card.MouseLeftButtonUp += (_, _) => Select(key);
            OperatorGrid.Children.Add(card);
            if (animateCards) RiseIn(card, OperatorGrid.Children.Count);
        }
        _listedPlan = _plan;
    }

    private void Select(string? name)
    {
        _selected = name;
        RefreshAll();
    }

    private void RefreshDetail()
    {
        DetailBody.Children.Clear();
        if (_selected is not { } sel || _plan?.Find(sel) is not { } p || !_working.TryGetValue(sel, out var v))
        {
            _shownDetail = null;
            DetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        DetailCard.Visibility = Visibility.Visible;
        if (_shownDetail != sel && IsVisible) PageTransition.SlideIn(DetailCard, fromY: 8);
        _shownDetail = sel;
        var op = _operators.GetValueOrDefault(NameOf(sel));
        var rec = _recommended?.Find(sel);
        bool moved = _dirty && rec is not null && (rec.Cell != v.Cell || rec.Facing != v.Facing);

        var head = new DockPanel();
        head.Children.Add(new Avatar { Width = AvatarSizes.Lg, Height = AvatarSizes.Lg, Text = p.Name, Source = op?.IconPath, Ring = RoleBrush(p.Role) });
        if (_dirty && _recommended is not null && _plan is not null)
        {
            double delta = Math.Round(_plan.Total - _recommended.Total, 1);
            var d = Text(delta >= 0 ? $"+{delta:0.#}" : $"{delta:0.#}", 13, delta >= 0 ? "SuccessTextBrush" : "DangerBrush", bold: true);
            d.ToolTip = "和推荐方案的总分差";
            DockPanel.SetDock(d, Dock.Right);
            head.Children.Add(d);
        }
        var titles = new StackPanel { Margin = new Thickness(9, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        var line1 = new StackPanel { Orientation = Orientation.Horizontal };
        line1.Children.Add(Text(Display(sel), 13, "TextPrimaryBrush", bold: true));
        line1.Children.Add(new Border
        {
            BorderBrush = RoleBrush(p.Role), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = PlacementRoleText.Of(p.Role), FontSize = 9, Foreground = RoleBrush(p.Role) },
        });
        if (op?.Profile is { } prof)
            line1.Children.Add(Text($"{prof.Profession} · {op.Tier} 阶" + (IsEliteCopy(sel) ? " · 精锐" : ""), 10, "TextSecondaryBrush", margin: new Thickness(6, 0, 0, 0)));
        titles.Children.Add(line1);
        string where = $"{PlacementCells.Code(v.Cell)} · {PlacementCells.FacingText(DisplayFacing(v.Facing))}";
        titles.Children.Add(Text(moved ? $"拖到 {where} · 推荐位置是 {rec!.CellCode}" : where + (_pins.ContainsKey(sel) ? " · 已固定" : ""),
            11, "TextSecondaryBrush", margin: new Thickness(0, 3, 0, 0)));
        head.Children.Add(titles);
        DetailBody.Children.Add(head);

        var hint = new Border
        {
            Background = (Brush)FindResource("SectionBackgroundBrush"),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 8, 0, 0),
            Child = new TextBlock
            {
                Text = "在小地图上拖动干员换位置。点「固定在这里」后，其余没固定的干员会以此为前提重新排。",
                FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextSecondaryBrush"),
            },
        };
        hint.SetResourceReference(Border.CornerRadiusProperty, "RowCornerRadius");
        DetailBody.Children.Add(hint);

        DetailBody.Children.Add(Text(moved ? $"放在 {PlacementCells.Code(v.Cell)} 会怎样" : "为什么站这里", 11, "TextPrimaryBrush", bold: true, margin: new Thickness(0, 10, 0, 3)));
        foreach (var note in p.Notes.DefaultIfEmpty("这个位置没有特别的加成或问题"))
            DetailBody.Children.Add(new TextBlock
            {
                Text = "· " + note, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1),
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
            });

        if (_planner is not null && CurrentMap is { } map)
        {
            var request = Request(map);
            var alts = _planner.Alternatives(map, request.Pool, _working, sel, request.Options);
            if (alts.Count > 0)
            {
                DetailBody.Children.Add(Text("其他位置", 11, "TextPrimaryBrush", bold: true, margin: new Thickness(0, 10, 0, 2)));
                foreach (var a in alts)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "移到这里" };
                    var code = new Border
                    {
                        Background = (Brush)FindResource("SectionBackgroundBrush"), CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 7, 0),
                        Child = Text(a.CellCode, 11, "TextPrimaryBrush", bold: true),
                    };
                    row.Children.Add(code);
                    var delta = Text(a.Delta >= 0 ? $"+{a.Delta:0.#}" : $"{a.Delta:0.#}", 11, a.Delta >= 0 ? "SuccessTextBrush" : "DangerBrush", bold: true);
                    DockPanel.SetDock(delta, Dock.Right);
                    row.Children.Add(delta);
                    row.Children.Add(Text($"{PlacementCells.FacingText(a.Facing)} · {a.Text}", 11, "TextPrimaryBrush"));
                    var target = a;
                    row.MouseLeftButtonUp += (_, _) => MoveSelected(target.Cell, target.Facing);
                    DetailBody.Children.Add(row);
                }
            }
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        Button B(string text, RoutedEventHandler click, bool accent = false)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4), Style = (Style)FindResource("SmallActionButton") };
            if (accent) b.Tag = "accent";
            b.Click += click;
            buttons.Children.Add(b);
            return b;
        }
        if (_pins.ContainsKey(sel) && !moved) B("取消固定", (_, _) => { _pins.Remove(sel); _ = ReplanAsync(); });
        else B("固定在这里", (_, _) => PinSelected(), accent: true);
        B("换朝向", (_, _) => RotateSelected());
        if (_dirty) B("撤销", (_, _) => Undo());
        B("返回", (_, _) => Select(null));
        DetailBody.Children.Add(buttons);

        if (_pins.Count > 0)
        {
            var pinned = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var clear = new Button { Content = "全部取消", Style = (Style)FindResource("LinkButton") };
            clear.Click += (_, _) => { _pins.Clear(); _ = ReplanAsync(); };
            DockPanel.SetDock(clear, Dock.Right);
            pinned.Children.Add(clear);
            pinned.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = PinBrush, Margin = new Thickness(0, 0, 6, 0) });
            pinned.Children.Add(Text($"已固定 {_pins.Count} 人：" + string.Join("、", _pins.Select(kv => $"{Display(kv.Key)} {PlacementCells.Code(kv.Value.Cell)}")), 11, "TextSecondaryBrush"));
            DetailBody.Children.Add(new Border { BorderBrush = (Brush)FindResource("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 4, 0, 0), Child = pinned });
        }
    }

    // ── Detail actions ─────────────────────────────────────────────────────

    private void MoveSelected(BoardCell cell, Facing facing)
    {
        if (_selected is not { } sel || !_working.ContainsKey(sel)) return;
        MoveOperator(sel, cell, facing);
    }

    private void MoveOperator(string name, BoardCell cell, Facing? facing = null)
    {
        if (CurrentMap is not { } map || _planner is null || !_working.TryGetValue(name, out var cur)) return;
        if (!GarrisonMap.CanDeploy(map.At(cell), _planner.IsMelee(NameOf(name)))) return;
        var other = _working.FirstOrDefault(kv => kv.Key != name && kv.Value.Cell == cell).Key;
        if (other is not null)
        {
            if (_pins.ContainsKey(other) || !GarrisonMap.CanDeploy(map.At(cur.Cell), _planner.IsMelee(NameOf(other)))) return;
            _working[other] = (cur.Cell, _working[other].Facing);
        }
        _working[name] = (cell, facing ?? cur.Facing);
        _selected = name;
        _dirty = true;
        Reevaluate();
    }

    private void RotateSelected()
    {
        if (_selected is not { } sel || !_working.TryGetValue(sel, out var v)) return;
        _working[sel] = (v.Cell, (Facing)(((int)v.Facing + 1) % 4));
        _dirty = true;
        if (_pins.ContainsKey(sel)) _pins[sel] = new PlacementPin(v.Cell, _working[sel].Facing);
        Reevaluate();
    }

    private void PinSelected()
    {
        if (_selected is not { } sel || !_working.TryGetValue(sel, out var v)) return;
        _pins[sel] = new PlacementPin(v.Cell, v.Facing);
        _pinsMap = CurrentMap?.Id;
        _ = ReplanAsync();
    }

    private void Undo()
    {
        if (_recommended is null) return;
        if (_state.Mode != PlacementMode.Balanced || PlacementWave >= 14)
        {
            _ = ReplanAsync();
            return;
        }
        _working = _recommended.Placed.ToDictionary(p => p.Key, p => (p.Cell, p.Facing));
        _dirty = false;
        Reevaluate();
    }

    // ── Dragging on the mini board ─────────────────────────────────────────

    private void OnOperatorMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string name) return;
        _dragName = name;
        _dragElement = fe;
        _dragStart = e.GetPosition(BoardCanvas);
        _dragMoved = false;
        BoardCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void OnBoardMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragName != null && e.LeftButton == MouseButtonState.Pressed) MoveBoardPointer(e.GetPosition(BoardCanvas));
    }

    internal void MoveBoardPointer(Point p)
    {
        if (_dragElement is null) return;
        if (!_dragMoved && (p - _dragStart).Length < 3) return;
        if (!_dragMoved)
        {
            _dragElement.BeginAnimation(Canvas.LeftProperty, null);
            _dragElement.BeginAnimation(Canvas.TopProperty, null);
            var lift = new ScaleTransform(1, 1);
            _dragElement.RenderTransformOrigin = new Point(0.5, 0.5);
            _dragElement.RenderTransform = lift;
            var up = new DoubleAnimation(1.18, TimeSpan.FromMilliseconds(120)) { EasingFunction = Ease };
            lift.BeginAnimation(ScaleTransform.ScaleXProperty, up);
            lift.BeginAnimation(ScaleTransform.ScaleYProperty, up);
        }
        _dragMoved = true;
        Canvas.SetLeft(_dragElement, p.X - (S - 2) / 2);
        Canvas.SetTop(_dragElement, p.Y - (S - 2) / 2);
        Panel.SetZIndex(_dragElement, 10);
        _dragElement.Opacity = 0.85;
    }

    private void OnBoardMouseUp(object sender, MouseButtonEventArgs e) => ReleaseBoardPointer(e.GetPosition(BoardCanvas));

    internal void ReleaseBoardPointer(Point p)
    {
        if (ShowingLive && DisplayMap is { } mapNow)
        {
            var cellNow = BoardCellAt(p);
            if (Visible(cellNow) && GarrisonMap.CanDeploy(mapNow.At(cellNow), false))
                OpenSlot(new(cellNow.Col, cellNow.Row));
            return;
        }
        if (_dragName is not { } name) return;
        BoardCanvas.ReleaseMouseCapture();
        bool moved = _dragMoved;
        _dragName = null;
        _dragElement = null;
        if (!moved) { Select(_selected == name ? null : name); return; }
        if (CurrentMap is not { } map) return;
        var cell = BoardCellAt(p);
        _lastPos[name] = new Point(p.X - (S - 2) / 2, p.Y - (S - 2) / 2);   // animate from the drop point
        var old = _working.GetValueOrDefault(name);
        bool wasPinned = _pins.Remove(name);
        MoveOperator(name, cell);
        if (_working.GetValueOrDefault(name) == old)
        {
            // Illegal drop (blocked cell, high ground for melee, a fixed operator): snap back.
            if (wasPinned) _pins[name] = new PlacementPin(old.Cell, old.Facing);
            _selected = name;
            RefreshAll();
        }
    }

    // ── Header controls ────────────────────────────────────────────────────

    private bool _suppressSelection;

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || !_ready || ModeList.SelectedIndex < 0) return;
        HideCorrection();
        if (!ShowingLive) _returnMode = null;
        if (ShowingLive) { _frozenCandidates = null; _replanTimer.Stop(); }
        _recommendationRoster = ShowingLive ? null : _recommendationRoster ?? _roster;
        _planCts?.Cancel();
        FieldCountList.IsEnabled = !ShowingLive;
        FieldCountList.Opacity = ShowingLive ? .48 : 1;
        _reviewSlot = false;
        _selected = null;
        LiveMessage.Visibility = ShowingLive ? Visibility.Visible : Visibility.Collapsed;
        RefreshAll();
        if (ShowingLive) return;
        _state.Mode = (PlacementMode)(ModeList.SelectedIndex - 1);
        SaveState();
        ScheduleReplan();
    }

    private void OnFieldCountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || !_ready || FieldCountList.SelectedIndex < 0) return;
        _state.FieldCount = FieldCountList.SelectedIndex == 1 ? 9 : 8;
        SaveState();
        ScheduleReplan();
    }

    private void OnRecompute(object sender, RoutedEventArgs e)
    {
        _frozenCandidates = null;
        _recommendationRoster = ShowingLive ? null : _roster;
        _dirty = false;
        _ = ReplanAsync();
    }

    private void OnInGameToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ShowInGameChanged?.Invoke(ShowInGame);
        PublishPlan();
    }

    private void OnBackToMain(object sender, RoutedEventArgs e)
        => ShowPage(showPool: false);

    public void ShowPage(bool showPool)
    {
        if (!showPool && _page == Page.Pool && !ShowingLive)
        {
            _recommendationRoster = _roster;
            _frozenCandidates = null;
            ScheduleReplan();
        }
        _page = showPool ? Page.Pool : Page.Main;
        _pickingMap = false;
        RefreshAll();
        Scroller.ScrollToTop();
    }

    public void FocusOperator(string name)
    {
        _poolCovenants.Clear();
        _locatedSearch = name;
        PoolSearch.Text = name;
        PoolFilterList.SelectedIndex = 0;
        ShowPage(showPool: true);
    }

    private void OnPickMap(object sender, RoutedEventArgs e)
    {
        _pickingMap = true;
        RefreshAll();
    }

    private void OnFollowRecognition(object sender, RoutedEventArgs e) => SelectMap(null);

    private void SelectMap(GarrisonMap? map)
    {
        if (_liveScanner?.BoardRecognizer != null && _state.ManualMap != map?.Id)
        {
            _recognized = null;
            _recognizedBossSide = null;
        }
        _state.ManualMap = map?.Id;
        _liveScanner?.SetManualMap(map);
        _pickingMap = false;
        SaveState();
        OnMapChanged();
    }

    // ── No-map page ────────────────────────────────────────────────────────

    private static readonly string[] MapOrder =
        ["desert_crates", "desert_camo", "desert_steel", "desert_laser", "desert_cactus", "palace", "palace_arrows", "snow", "snow_ice", "city"];

    private void BuildMapChoices()
    {
        MapChoices.Children.Clear();
        if (_board is null) return;
        foreach (var map in MapOrder.Select(id => _board.Find(id)).Where(m => m is not null).Concat(_board.Maps.Where(m => !MapOrder.Contains(m.Id))).Distinct())
        {
            var m = map!;
            var stack = new StackPanel();
            var img = new Image { Stretch = Stretch.UniformToFill, Height = 64, Source = Thumbnail(m.Id) };
            stack.Children.Add(new Border { CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = img, Background = (Brush)FindResource("SectionBackgroundBrush") });
            stack.Children.Add(Text(m.Name, 11, "TextPrimaryBrush", margin: new Thickness(0, 4, 0, 0)));
            var button = new Button
            {
                Content = stack,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(5),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = (Style)FindResource("SmallActionButton"),
                Height = double.NaN,
                Tag = m.Id,
                ToolTip = m.Name,
            };
            button.Click += (_, _) => SelectMap(m);
            MapChoices.Children.Add(button);
        }
    }

    private void RefreshNoMap()
    {
        bool hasMap = CurrentMap is not null;
        NoMapTitle.Text = hasMap ? "换一张地图" : "还没认出当前地图";
        NoMapHint.Text = hasMap ? "选一张地图手动规划；识别到的地图会被手动选择覆盖，直到改回自动识别。"
            : "进入休整期、能看到完整棋盘时会自动识别。也可以先手动选：";
        NoMapBack.Visibility = hasMap ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── Pool page ──────────────────────────────────────────────────────────

    private void RefreshPool()
    {
        PoolGroups.Children.Clear();
        PoolTrackedBody.Children.Clear();
        RefreshPoolStageControls();
        var groups = Groups();
        PoolHeaderMeta.Text = $"已获取 { _state.Owned.Distinct().Count()} 名 · 点击未获取干员添加，用 − / + 调整数量";
        PoolSearchHint.Visibility = _poolQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var extItems = groups.Where(g => g.Kind == DeployPoolGroupKind.Extension).SelectMany(g => g.Items).ToList();
        if (_activeTier is null || !extItems.Any(i => i.Tier == _activeTier))
            // Start on a tier that already holds an owned operator, else the lowest tier with anyone in it.
            _activeTier = extItems.Where(i => i.Owned).Select(i => (int?)i.Tier).Min() ?? extItems.Select(i => (int?)i.Tier).Min();
        bool MatchesPoolScope(DeployPoolItem item) => (!_ownedOnly || item.Owned) && item.MatchesSearch(_poolQuery);
        _poolCovenants.UpdateCounts(groups.SelectMany(g => g.Items).Where(MatchesPoolScope).Select(i => i.Operator).OfType<Operator>().DistinctBy(o => o.Name));
        if (groups.Count == 0)
        {
            PoolTrackedCount.Text = "0/0";
            PoolStageRow.Visibility = _tracking!.StageChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PoolGroups.Children.Add(new TextBlock
            {
                Text = "还没有追踪的干员。先在阵容或规划页点“追踪”，也可以直接用“＋ 添加”。",
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 5, 8),
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
            });
            return;
        }
        bool searching = _poolQuery.Length > 0 || _poolCovenants.Active;
        bool Match(DeployPoolItem item) => MatchesPoolScope(item) && _poolCovenants.Matches(item.Operator);
        bool combineTracked = _tracking!.StageChoices.Count > 0 || _tracking.ShowAllStages;
        var tracked = groups.Where(g => g.Kind == DeployPoolGroupKind.Final || combineTracked && g.Kind == DeployPoolGroupKind.Transition)
            .SelectMany(g => g.Items).ToList();
        PoolTrackedCount.Text = $"{tracked.Count(i => i.Owned)}/{tracked.Count}";
        PoolStageRow.Visibility = _tracking.StageChoices.Count > 0 || tracked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var trackedShown = tracked.Where(Match).ToList();
        AddCards(trackedShown, PoolTrackedBody);
        int shown = trackedShown.Count;
        foreach (var g in groups)
        {
            if (g.Kind == DeployPoolGroupKind.Final || combineTracked && g.Kind == DeployPoolGroupKind.Transition) continue;
            var items = g.Items.Where(Match).ToList();
            if (items.Count == 0) continue;
            shown += items.Count;
            var header = new DockPanel { Margin = new Thickness(2, PoolGroups.Children.Count == 0 ? 2 : 10, 2, 5) };
            var count = Text($"{g.Items.Count(i => i.Owned)}/{g.Items.Count}", 11, "AccentBrush", bold: true);
            count.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFontFamily");
            DockPanel.SetDock(count, Dock.Right);
            header.Children.Add(count);
            header.Children.Add(Text(g.Title, 11.5, "TextPrimaryBrush", bold: true));
            var description = Text(g.Sub, 10, "TextSecondaryBrush", margin: new Thickness(6, 0, 4, 0));
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(description);
            if (g.Kind == DeployPoolGroupKind.Extension)
            {
                var toggle = new Button { Content = (_extensionExpanded || searching ? "▾ " : "▸ ") + "扩展池", Style = (Style)FindResource("SmallActionButton"), Margin = new Thickness(0, 0, 6, 0) };
                toggle.Click += (_, _) => { _extensionExpanded = !_extensionExpanded; RefreshPool(); };
                header.Children.RemoveAt(1);
                header.Children.Insert(1, toggle);
            }
            PoolGroups.Children.Add(header);
            if (g.Kind == DeployPoolGroupKind.Extension && !_extensionExpanded && !searching && !_ownedOnly) continue;
            if (g.Kind != DeployPoolGroupKind.Extension)
            {
                AddCards(items, PoolGroups);
                continue;
            }
            // 扩展池: a rail of tier tiles (people per tier, a dot when one is owned); each tile unfolds its tier.
            if (!searching && !_ownedOnly)
            {
                var rail = new UniformGrid { Columns = 6, Margin = new Thickness(0, 0, 0, 4) };
                for (int tier = 1; tier <= 6; tier++)
                {
                    var inTier = g.Items.Where(i => i.Tier == tier).ToList();
                    rail.Children.Add(TierTile(tier, inTier.Count, inTier.Any(i => i.Owned)));
                }
                PoolGroups.Children.Add(rail);
            }
            foreach (var band in items.GroupBy(i => i.Tier).OrderBy(b => b.Key))
            {
                if (!searching && !_ownedOnly && band.Key != _activeTier) continue;
                var bandHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4, 2, 4) };
                bandHead.Children.Add(TierBadge(band.Key));
                bandHead.Children.Add(Text($"{band.Count()} 人" + (searching ? "" : " · 共享盟约多的在前"), 10, "TextSecondaryBrush", margin: new Thickness(6, 0, 0, 0)));
                PoolGroups.Children.Add(bandHead);
                AddCards([.. band], PoolGroups, animate: band.Key == _justOpenedTier);
            }
        }
        if (shown == 0)
            PoolGroups.Children.Add(Text(_poolCovenants.Active ? "没有符合当前条件的干员" : searching ? $"没有找到“{_poolQuery}”，可以用“＋ 添加”加入其他干员" : "还没有已拥有的干员", 11, "TextSecondaryBrush", margin: new Thickness(2, 6, 0, 0)));
    }

    private void AddCards(IReadOnlyList<DeployPoolItem> items, Panel target, bool animate = false)
    {
        // Size each pair independently so an owned card only expands its own row.
        int index = 0;
        foreach (var pair in items.Chunk(2))
        {
            var row = new UniformGrid { Columns = 2 };
            row.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged) row.Columns = e.NewSize.Width < 320 ? 1 : 2;
            };
            foreach (var item in pair)
            {
                var card = PoolCard(item);
                row.Children.Add(card);
                if (animate) RiseIn(card, ++index, dy: 4);
            }
            target.Children.Add(row);
        }
    }

    private Border TierBadge(int tier)
    {
        string fg = tier is >= 1 and <= 6 ? $"Tier{tier}Brush" : "TextSecondaryBrush";
        string bg = tier is >= 1 and <= 6 ? $"Tier{tier}TintBrush" : "SectionBackgroundBrush";
        var t = Text($"{tier} 阶", 11, fg, bold: true);
        t.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFontFamily");
        return new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 1), Background = (Brush)FindResource(bg), Child = t };
    }

    private static readonly string[] Roman = ["", "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ"];

    private UIElement TierTile(int tier, int count, bool hasOwned)
    {
        var chip = new FilterChip(FilterChipKind.Tier, tier.ToString(), Roman[tier], _ => { })
            { Count = count, HasOwned = hasOwned, IsSelected = tier == _activeTier };
        var tile = new ToggleButton { Style = (Style)FindResource("TierCellToggle"), DataContext = chip,
            ToolTip = count == 0 ? "这一阶没有" : $"看 {tier} 阶" };
        tile.Click += (_, _) =>
        {
            if (_activeTier == tier) { chip.IsSelected = true; return; }
            _activeTier = _justOpenedTier = tier;
            RefreshPool();
            _justOpenedTier = null;
        };
        return tile;
    }

    private Grid PoolCard(DeployPoolItem item)
    {
        var root = new Grid { Margin = new Thickness(0, 0, 4, 4), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top };
        var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(4, 5, 4, 5) };
        frame.SetResourceReference(Border.CornerRadiusProperty, "RowCornerRadius");
        frame.SetResourceReference(Border.BorderBrushProperty, item.Owned ? "AccentBorderBrush" : "LineBrush");
        frame.SetResourceReference(Border.BackgroundProperty, item.Owned ? "AccentSoftBrush" : "CardBackgroundBrush");
        root.Children.Add(frame);
        var dock = new DockPanel();
        frame.Child = dock;
        dock.Children.Add(new Avatar
        {
            Width = AvatarSizes.Md, Height = AvatarSizes.Md, Text = item.Name, Source = item.Operator?.IconPath,
            PhotoOpacity = item.Owned ? 1 : 0.55
        });
        if (item.Removable)
        {
            var remove = new Button { Width = 18, Height = 18, Padding = new Thickness(0), Margin = new Thickness(0, 0, 3, 0), Tag = FindResource("IconClose"), Style = (Style)FindResource("TitleBarButton"), ToolTip = "从干员池删除", VerticalAlignment = VerticalAlignment.Center };
            remove.Click += (_, e) =>
            {
                e.Handled = true;
                _state.Extra.Remove(item.Name);
                SetManualCount(item.Name, 0);
                _liveScanner?.LimitLiveMembers(item.Name, 0);
                _tracking?.SyncDeployPool();
                SaveState();
                RefreshPool();
                ScheduleReplan();
            };
            DockPanel.SetDock(remove, Dock.Right);
            dock.Children.Add(remove);
        }
        bool selectable = CanChooseOperator(item.Name) && _poolBans?.Contains(item.Name) != true;
        if (item.Owned)
        {
            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(controls, Dock.Right);
            dock.Children.Add(controls);
            var label = new TextBlock { Text = "精", FontSize = 10, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, item.Elite ? "EliteBrush" : "TextSecondaryBrush");
            var elite = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(5, 0, 5, 0), Height = 19, Margin = new Thickness(0, 0, 3, 0),
                BorderThickness = new Thickness(1), Child = label,
                ToolTip = item.Elite ? "精锐 · 点一下改回普通" : "普通 · 点一下改成精锐",
            };
            elite.SetResourceReference(Border.BackgroundProperty, item.Elite ? "EliteTintBrush" : "SectionBackgroundBrush");
            elite.SetResourceReference(Border.BorderBrushProperty, item.Elite ? "EliteBrush" : "BorderBrush");
            elite.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _frozenCandidates = null;
                _state.SetElite(item.Name, !item.Elite);
                _tracking?.SyncDeployPool();
                SaveState();
                RefreshPool();
                ScheduleReplan();
            };
            controls.Children.Add(elite);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(StepButton("−", () => ChangeCount(item.Name, -1)));
            var quantity = new TextBlock { Text = item.Count.ToString(), Width = 15, FontSize = 12, FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            quantity.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFontFamily");
            quantity.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            buttons.Children.Add(quantity);
            if (selectable) buttons.Children.Add(StepButton("+", () => ChangeCount(item.Name, 1)));
            var step = new Border { CornerRadius = new CornerRadius(10), Height = 20, Child = buttons, ToolTip = "同名干员可以上场多个" };
            step.SetResourceReference(Border.BackgroundProperty, "AccentSolidBrush");
            controls.Children.Add(step);
        }
        var body = new StackPanel { Margin = new Thickness(5, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Name = "OperatorName", Text = item.Name, FontSize = 11.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, item.Owned ? "TextPrimaryBrush" : "TextSecondaryBrush");
        var tier = new TextBlock { DataContext = item.Operator, FontSize = 9.5, Style = (Style)FindResource("OperatorNameTier") };
        DockPanel.SetDock(tier, Dock.Right);
        body.Children.Add(new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { tier, name } });
        if (item.Sub.Length > 0)
        {
            var subtitle = new TextBlock { Text = item.Sub, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis };
            subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            body.Children.Add(subtitle);
        }
        dock.Children.Add(body);
        root.ToolTip = item.Name + (item.Owned ? " · 用 − / + 调整数量" : " · 点击标记已获取");
        if (_bouncePool == item.Name) { Bounce(root); _bouncePool = null; }
        if (!selectable)
        {
            root.ToolTip = item.Owned ? "本局不可选 · 可减少或清除原有记录" : "本局不可选";
            if (!item.Owned) { root.Opacity = .55; root.Cursor = Cursors.Arrow; }
        }
        else if (!item.Owned) root.MouseLeftButtonUp += (_, _) => ChangeCount(item.Name, 1);
        return root;
    }

    private UIElement StepButton(string text, Action click)
    {
        var t = new TextBlock
        {
            Text = text, Width = 17, TextAlignment = TextAlignment.Center, FontSize = 13, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
        t.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return t;
    }

    private void SetManualCount(string name, int count)
    {
        _frozenCandidates = null;
        var context = _liveScanner?.OwnershipContext ?? default;
        _ownership.SetManualCount(name, count, context.Round, context.Game);
    }

    private void ChangeCount(string name, int delta)
    {
        if (delta > 0 && !CanChooseOperator(name)) return;
        _bouncePool = name;
        SetManualCount(name, _state.CountOf(name) + delta);
        if (delta < 0) _liveScanner?.LimitLiveMembers(name, _state.CountOf(name));
        ClearLocatedSearchAfterAcquisition(name);
        _tracking?.SyncDeployPool();
        SaveState();
        RefreshPool();
        ScheduleReplan();
    }

    private void ClearLocatedSearchAfterAcquisition(string name)
    {
        if (_locatedSearch != name || !_state.IsOwned(name)) return;
        _locatedSearch = null;
        PoolSearch.Clear();
    }

    private void OnPoolSearchChanged(object sender, TextChangedEventArgs e)
    {
        _poolQuery = PoolSearch.Text.Trim();
        if (_poolQuery != _locatedSearch) _locatedSearch = null;
        if (_ready) RefreshPool();
    }

    private void RefreshPoolStageControls()
    {
        _poolControlsUpdating = true;
        bool stages = _tracking!.StageChoices.Count > 0;
        PoolStageSelector.Visibility = stages ? Visibility.Visible : Visibility.Collapsed;
        PoolStageTitle.Visibility = stages ? Visibility.Collapsed : Visibility.Visible;
        PoolStageTitle.Text = _tracking.ShowAllStages ? "全程干员" : "成型阵容干员";
        PoolAutomaticPanel.Visibility = stages ? Visibility.Visible : Visibility.Collapsed;
        PoolStageSelector.ItemsSource = _tracking.StageChoices;
        PoolStageSelector.SelectedItem = _tracking.SelectedStageChoice;
        PoolAutomaticToggle.IsChecked = _tracking.AutomaticStageSwitch;
        PoolAllStagesToggle.IsChecked = _tracking.ShowAllStages;
        _poolControlsUpdating = false;
    }

    private void OnPoolStageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_poolControlsUpdating && PoolStageSelector.SelectedItem is TrackingStageChoice choice) _tracking!.SelectStage(choice);
    }

    private void OnPoolAutomaticChanged(object sender, RoutedEventArgs e)
    {
        if (_ready && !_poolControlsUpdating) _tracking!.SetAutomaticStageSwitch(PoolAutomaticToggle.IsChecked == true);
    }

    private void OnPoolAllStagesChanged(object sender, RoutedEventArgs e)
    {
        if (_ready && !_poolControlsUpdating) _tracking!.ShowAllStages = PoolAllStagesToggle.IsChecked == true;
    }

    private void OnTogglePoolTracked(object sender, RoutedEventArgs e)
    {
        bool open = PoolTrackedBody.Visibility != Visibility.Visible;
        PoolTrackedBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PoolFoldIcon.Data = Geometry.Parse(open ? "M3,6 L8,11 L13,6" : "M6,3 L11,8 L6,13");
        PoolFoldIcon.Width = open ? 11 : 7; PoolFoldIcon.Height = open ? 7 : 11;
        PoolTrackedToggle.ToolTip = open ? "收起干员列表" : "展开干员列表";
    }

    private void OnPoolFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        _ownedOnly = PoolFilterList.SelectedIndex == 1;
        if (_ready) RefreshPool();
    }

    private void OnOwnCurrentStage(object sender, RoutedEventArgs e)
    {
        int level = _tracking?.TerminalLevel ?? 0;
        foreach (var entry in _tracking?.TrackedOperators.Where(t => t.IsStageActive && !t.IsPlaceholderAlternative && t.Type == TrackingType.Operator) ?? [])
            if (!entry.ExpiredAt(level) && !_state.IsOwned(entry.Name) && CanChooseOperator(entry.Name)) SetManualCount(entry.Name, 1);
        if (_locatedSearch is { } name) ClearLocatedSearchAfterAcquisition(name);
        _tracking?.SyncDeployPool();
        SaveState();
        RefreshPool();
        ScheduleReplan();
    }

    private async void OnClearOwned(object sender, RoutedEventArgs e)
    {
        _ownership.Clear(DateTimeOffset.UtcNow);
        _frozenCandidates = null;
        RefreshOwnership(null);
        try
        {
            await _settings!.SaveDeployPoolAsync(_state);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Core.AppLogger.Error("Deploy", "清空干员池后保存失败", ex);
            (Window.GetWindow(this) as SidePanelWindow)?.ShowToast("本局干员已清空，但保存失败，请检查配置目录权限或磁盘空间。");
        }
    }

    private void OnAddOther(object sender, RoutedEventArgs e)
    {
        var existing = Groups().Where(g => g.Kind != DeployPoolGroupKind.Other).SelectMany(g => g.Items)
            .Select(i => i.Name).Concat(_tracking!.TrackedOperators.Select(e => e.Name));
        if (PickRunOperator(_operators.Values.ExceptBy(existing, o => o.Name), "") is not { Length: > 0 } name) return;
        bool tracked = _tracking?.TrackedOperators.Any(t => t.Name == name) == true;
        bool extension = Groups().Any(g => g.Kind == DeployPoolGroupKind.Extension && g.Items.Any(i => i.Name == name));
        if (!tracked && !extension && !_state.Extra.Contains(name)) _state.Extra.Add(name);
        SetManualCount(name, Math.Max(1, _state.CountOf(name)));
        _poolCovenants.Clear();
        _locatedSearch = null;
        PoolSearch.Clear();
        PoolFilterList.SelectedIndex = 0;
        if (extension) { _extensionExpanded = true; _activeTier = _operators[name].Tier; }
        _tracking?.SyncDeployPool();
        SaveState();
        RefreshPool();
        ScheduleReplan();
    }

    public void ApplyRecognizedPurchases(IReadOnlyList<string> names, DateTimeOffset? lastOffer = null, int? round = null,
        IReadOnlyList<ShopPurchase>? cards = null)
    {
        bool changed = false, acquired = false;
        bool freeze = !ShowingLive && IsVisible && _shownPage == Page.Main && _plan != null;
        var previous = freeze ? Candidates() : null;
        for (int i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (!_operators.ContainsKey(name)) { _tracking!.RecordEquipmentPurchase(name); continue; }
            if (_liveScanner?.HasPassiveRoster == true) continue;
            int before = _state.CountOf(name);
            changed |= _ownership.Purchase(name, lastOffer ?? DateTimeOffset.UtcNow, round,
                _liveScanner?.OwnershipContext.Game ?? default, cards?[i]);
            acquired |= before != _state.CountOf(name);
        }
        if (!changed) return;
        SaveState();
        if (!acquired) return;
        RefreshOwnership(previous);
    }

    private void SyncTrackingPool()
    {
        _applyingField = true;
        try { _tracking!.SyncDeployPool(); }
        finally { _applyingField = false; }
    }

    private void RefreshOwnership(List<PlacementCandidate>? frozenCandidates)
    {
        if (frozenCandidates != null) _frozenCandidates = frozenCandidates;
        SyncTrackingPool();
        if (_shownPage == Page.Pool) RefreshPool();
        else if (_shownPage == Page.Main)
        {
            RefreshOperatorSync();
            if (ShowingLive) SetLiveSummary();
        }
        if (frozenCandidates == null) ScheduleReplan();
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
