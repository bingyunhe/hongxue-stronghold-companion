// Modified for ASP Assistant Regulation on 2026-11-13; see NOTICE.
using System.Threading.Channels;
using System.Diagnostics;
using System.Drawing;
using System.Buffers.Binary;
using System.Runtime;
using System.Timers;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services.PassiveCapture;
using Timer = System.Timers.Timer;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService : IDisposable
{
    private readonly Func<byte[]?> _captureScreen;
    private readonly Func<GameConnectionService>? _getConnection;
    private readonly OcrRegionDefinition _banTitle;
    private ShopReader _shopReader;
    private ShopReader _shopCheckReader;
    private readonly IOcrEngine _ocrEngine;
    private readonly RegulationLevelReader _regulationReader;
    private readonly object _runLock = new();
    private int? _regulationLevel;
    private int _runRevision;
    private int _lastRunReset;
    private DateTime _nextRegulationRead = DateTime.MinValue;
    private readonly GameState.GameState _gameState;
    private IReadOnlyList<string> _shopNames;
    private readonly Timer _scanTimer;
    private readonly int _normalScanIntervalMs;
    private bool _purchaseShopOpen;
    private readonly Timer _shopFrameTimer = new(200);
    private readonly Timer _shopCloseTimer = new(120);
    internal sealed record ShopFrame(byte[] Bytes, long Tick, long Revision, int Run, byte[] Money, bool DuringManual = false, object? MarkerBoard = null);
    private readonly List<ShopFrame> _shopFrames = [];
    private bool _capturingShop;
    private bool _sampleChangingShelf;
    private long _lastShopTick;
    private byte[] _lastShopMoney = [];
    private byte[] _lastObservedBalance = [];
    private long _fastPurchaseUntil;
    private long _nextSteadyShopScan;
    private long? _lastFieldDrag;
    private const int InteractiveShopFrameAgeMs = 350;
    private const int ShopFrameTtlMs = 6500;
    private const int MaxShopFrames = 8;
    private const int MaxShopFrameBytes = 48 * 1024 * 1024;
    private const int MoneyChangeThreshold = 7;
    private const int IdleCleanupMs = 60_000;
    private int _idleNoMatchScans;
    private long _idleNoMatchSince;
    private bool _lastValidShopOpen;
    private long? _lastValidFrameTick;
    private long? _lastHeapCollectionTick;
    private long _lastFullScanTick;
    private (ulong Hash, int Width, int Height, GameConnectionService? Connection, long Capture, int Run, int Dialog, bool Uncovered, BoardRecognizer? ManualView, bool BossRound)? _checkedFrame;
    private int _shopReadRun = -1;
    internal Func<long> CaptureTick { get; init; } = () => Environment.TickCount64;
    internal Func<DateTime> EconomyUtcNow { get; init; } = () => DateTime.UtcNow;
    internal RecognitionSampleHistory ScanSamples { get; init; } = RecognitionDiagnostics.Samples;
    private DateTimeOffset? _captureEpoch;
    private DateTimeOffset CapturedAt(long tick) =>
        (_captureEpoch ??= DateTimeOffset.UtcNow.AddMilliseconds(-CaptureTick())).AddMilliseconds(tick);
    private (BmpPixels Pixels, IReadOnlyList<ShopItem> Cards, long Tick, long Connection, int Run, GameShopTheme Theme)? _namedShelf;
    private bool _disposed;
    private readonly ShopStateStabilizer _stabilizer = new();
    private readonly ShopPurchaseDetector _purchases = new();
    private ShopEconomy? _purchaseEconomy;
    private int _purchaseEconomyRun;
    public (DateTimeOffset OfferedAt, int? Round, IReadOnlyList<ShopPurchase> Cards) LastPurchase { get; private set; }
    private Func<IReadOnlySet<string>>? _purchaseTargets;
    public Func<IReadOnlySet<string>>? PurchaseTargets { get => _purchaseTargets; init => _purchaseTargets = value; }
    public CustomRosterReader? CustomRosterReader { get; set; }
    public event Action<CustomRosterReading, long, int>? CustomOpeningRead;
    private (long Capture, int Run, int Key)? _lastCustomFrame;
    public event Action<IReadOnlyList<string>, long, int>? PurchasesDetected;
    public int RunRevision { get { lock (_runLock) return _runRevision; } }

    public GameShopTheme ShopTheme
    {
        get => _shopReader.Theme;
        set => _shopReader.Theme = value;
    }

    // Called with the passive gate held (same ordering as publishing a passive frame).
    // Never wait for a scan: it may itself be awaiting the dispatcher.
    internal bool TryReloadGameData(GameDataSnapshot data, LiveFieldReader reader, out LiveFieldReader? retired)
    {
        retired = null;
        lock (_runLock)
        {
            if (_disposed || _capturingShop || _probeBusy || _manualField != 0 || _banScreenActive || (DesktopDialogEpoch & 1) != 0 ||
                _pauseBanScreenDetection || _roundEnemyState.ManualPending ||
                !_runEnded && (_informationState.IsConsumed || _board.Current != null || _boardView != null ||
                    _purchaseShopOpen || _gameState.ShopItems.Count > 0 || EffectiveEconomy?.Round > 0 ||
                    _liveState?.Roster.Round > 0 || Fusion is { Round: not null, Ended: false }) ||
                Interlocked.CompareExchange(ref _scanning, 1, 0) != 0) return false;
            try
            {
                _shopNames = data.ShopNames;
                _shopReader = new(_ocrEngine, _shopNames) { Theme = _shopReader.Theme };
                _shopCheckReader = new(_ocrEngine, _shopNames);
                var targets = _shopNames.ToHashSet(StringComparer.Ordinal);
                _purchaseTargets = () => targets;
                _roundEnemyReader = new(_ocrEngine, data.RoundRoutes, data.Bounties.Select(b => b.Title).ToHashSet(StringComparer.Ordinal));
                CustomRosterReader = new(_ocrEngine, data.Operators.Where(o => o.IsCustom).ToList());
                _themeDetector = data.ThemeDetector;
                _manualBoardView = _boardView = _passiveBoardView = null;
                _mapSearch = new(data.BoardData);
                _staticBoard = null;
                _checkedFrame = null;
                _namedShelf = null;
                _shopFrames.Clear();
                _shopReadRun = -1;
                _lastCustomFrame = null;
                retired = LiveReader;
                _liveReader = reader;
                _fieldTiers = data.Operators.Where(o => !o.IsRotatedOut).GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First().Tier);
                SetRotatedOut(data.Operators.Where(o => o.IsRotatedOut).Select(o => o.Name).ToHashSet(StringComparer.Ordinal));
                _runRevision++;
                return true;
            }
            finally { Interlocked.Exchange(ref _scanning, 0); }
        }
    }

    public bool CanContinuePassiveRun(int previousRevision)
    {
        lock (_runLock) return previousRevision >= _lastRunReset;
    }

    private bool _automaticPurchaseTracking;
    public bool AutomaticPurchaseTracking
    {
        get { lock (_runLock) return _automaticPurchaseTracking; }
        set
        {
            lock (_runLock)
            {
                if (_automaticPurchaseTracking == value) return;
                _automaticPurchaseTracking = value;
                _runRevision++;
                AppLogger.Info("ShopPurchase", $"Automatic marking enabled={value}, revision={_runRevision}");
                _purchases.Reset("automatic-marking-changed");
                _purchaseEconomy = null;
                // Invalidate pending visual work without dropping the current passive stream.
                var capture = CaptureRevision;
                if (_passiveSnapshot is { } snapshot && snapshot.CaptureRevision == capture &&
                    CanContinuePassiveRun(snapshot.RunRevision))
                {
                    _passiveSnapshot = snapshot with { RunRevision = _runRevision };
                    if (_activeBattle is { } battle && battle.Capture == capture && CanContinuePassiveRun(battle.Run))
                        _activeBattle = battle with { Run = _runRevision };
                }
                UpdateScanInterval();
            }
            RefreshPassiveContext();
        }
    }
    private int _scanning; // re-entry guard (0=idle, 1=busy)

    // Accumulated ban set for manual screenshot scans.

    // Manual screenshot scan queue — button-triggered scans execute sequentially.

    // Ban screen detection state machine.
    private bool _banScreenActive;
    private InformationScreenState _informationState = new();
    private GameConnectionService? _lastConnection;
    private long _lastCaptureRevision;
    private readonly InformationScreenDetector _informationDetector;
    private int _banScreenAbsentTicks;
    private volatile bool _pauseBanScreenDetection;
    private const int BanLostThreshold   = 3;
    private sealed record OpeningMiss(int Width, int Height, int Run, long Tick, int[] Colors)
    {
        public bool RearmMiss { get; set; }
        public bool Fresh(int width, int height, int run, long tick) =>
            Width == width && Height == height && Run == run && tick >= Tick && tick - Tick < 4000;
    }
    private volatile OpeningMiss? _openingMiss;

    public event Action<GameState.GameState>? GameStateUpdated;

    public event Action? RegulationLevelChanged;
    public int? RegulationLevel { get { lock (_runLock) return Fusion.MergeRegulation(_regulationLevel); } }

    public void ResetRegulationLevel()
    {
        lock (_runLock)
        {
            _lastRunReset = ++_runRevision;
            _regulationLevel = null;
            _nextRegulationRead = DateTime.MinValue;
        }
        RefreshPassiveContext();
        RegulationLevelChanged?.Invoke();
    }

    /// <summary>Raised when the (confirmed) terminal level read from the shop's upgrade card changes.</summary>
    public event Action<int>? TerminalLevelChanged;

    /// <summary>Optional: reads the terminal level every <see cref="TerminalReadInterval"/> while the shop is visible.</summary>
    public TerminalLevelReader? TerminalReader { get; init; }

    /// <summary>Round, funds, upgrade price and mode from the shop HUD; null leaves them unread.</summary>
    public ShopEconomyReader? EconomyReader { get; init; }

    /// <summary>Raised on the scan thread when the confirmed shop HUD values change (null after a reset).</summary>
    public event Action<ShopEconomy?>? EconomyChanged;
    public ShopEconomy? CurrentEconomy { get { lock (_runLock) return EffectiveEconomy; } }

    // Read under _runLock. Only frame-local OCR can authorize clicks and panel reads.
    private ShopEconomy? EffectiveEconomy => Fusion.Merge(_economy.Current);

    private readonly ShopEconomyTracker _economy = new();
    private DateTime _nextEconomyRead;
    private static readonly TimeSpan EconomyReadInterval = TimeSpan.FromSeconds(2);

    /// <summary>Recognises the preparation board (map + camera) for the deployment overlay; optional.</summary>
    // Automatic probes and full roster reads validate fresh frames against the confirmed map.
    private BoardRecognizer? _mapSearch;
    private volatile BoardRecognizer? _boardView;
    private volatile BoardRecognizer? _manualBoardView;
    private volatile BoardRecognizer? _passiveBoardView;
    private sealed record StaticBoard(int Run, BoardRecognizer Reader, bool Review, BmpPixels Pixels, BoardMatch Match);
    private StaticBoard? _staticBoard;
    private (int Run, int Width, int Height, int Misses, long Next, byte[] Scene)? _mapRetry;
    public BoardRecognizer? BoardRecognizer { get => _manualBoardView ?? _passiveBoardView ?? _boardView ?? _mapSearch; init => _mapSearch = value; }
    public GarrisonMap? ConfirmedMap => (_passiveBoardView ?? _boardView)?.KnownMap;
    public GarrisonMap? ManualMap => _manualBoardView?.KnownMap;

    public void SetManualMap(GarrisonMap? map)
    {
        if (_mapSearch == null) return;
        lock (_runLock)
        {
            if (ManualMap?.Id == map?.Id) return;
            _manualBoardView = map == null ? null : _mapSearch.ForMap(map);
            _staticBoard = null;
            _mapRetry = null;
            _checkedFrame = null;
            // Keep the automatic identity for Follow, never the previous camera or pending frame.
            _board.Reset();
        }
        BoardChanged?.Invoke(null);
        RefreshPassiveMap();
    }

    private readonly BoardMatchStabilizer _board = new() { MissesBeforeClear = 1 };

    /// <summary>The recognised board changed (null: no board on screen).</summary>
    public event Action<BoardMatch?>? BoardChanged;
    private volatile bool _showPlacementOverlay;
    public bool ShowPlacementOverlay { get => _showPlacementOverlay; set => _showPlacementOverlay = value; }
    public BoardMatch? CurrentBoard { get { lock (_runLock) return _board.Current; } }

    // Display only. Requests can overlap, and panel actions can outlive their initiating task.
    private int _boardMarkerHolds;
    private object? _pendingMarkerBoard;
    private object? _lastScannedMarker;
    public bool BoardMarkersHidden { get { lock (_runLock) return _boardMarkerHolds > 0 || _pendingMarkerBoard != null; } }
    public event Action? BoardMarkerVisibilityChanged;

    public IDisposable HideBoardMarkers()
    {
        bool hide;
        lock (_runLock) hide = ++_boardMarkerHolds == 1 && _pendingMarkerBoard == null;
        if (hide) BoardMarkerVisibilityChanged?.Invoke();
        return new BoardMarkerHold(this);
    }

    private sealed class BoardMarkerHold(OcrScannerService owner) : IDisposable
    {
        private OcrScannerService? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is not { } scanner) return;
            bool show;
            lock (scanner._runLock)
            {
                if (--scanner._boardMarkerHolds != 0) return;
                show = scanner._pendingMarkerBoard == null;
                if (!show) scanner._pendingMarkerBoard = new object();
            }
            if (show) scanner.BoardMarkerVisibilityChanged?.Invoke();
        }
    }

    private void WaitForMarkerBoard()
    {
        bool hide;
        lock (_runLock)
        {
            hide = _boardMarkerHolds == 0 && _pendingMarkerBoard == null;
            _pendingMarkerBoard = new object();
        }
        if (hide) BoardMarkerVisibilityChanged?.Invoke();
    }

    // Only a live frame acquired after the last action can restore the layer. The same
    // map and camera need not raise BoardChanged again, even after a panel closes.
    private object? PendingMarkerBoard()
    {
        lock (_runLock) return _boardMarkerHolds == 0 ? _pendingMarkerBoard : null;
    }

    private void RestoreBoardMarkers(object? pending, byte[] image, GameConnectionService? connection,
        long capture, int run, (Bitmap Frame, RoundEnemyReader.Layout Layout)? preview = null)
    {
        if (pending == null) return;
        bool Current() => pending == _pendingMarkerBoard && _boardMarkerHolds == 0 && !_disposed && !_runEnded &&
            !_pauseBanScreenDetection && !_banScreenActive && run == _runRevision && IsCurrentCapture(connection, capture) &&
            !_roundEnemyState.AwaitingPanel && _roundEnemyState.Info?.IsReading != true && _roundEnemyState.ReturnWatch == null;
        (byte[] Image, RoundEnemyReader.Layout Layout)? lastPage;
        lock (_runLock)
        {
            if (!Current()) return;
            lastPage = _roundEnemyState.PendingReturn?.Page;
        }
        if (IsBoardPanel(image, preview, lastPage)) return;
        lock (_runLock)
        {
            if (!Current()) return;
            _pendingMarkerBoard = null;
        }
        BoardMarkerVisibilityChanged?.Invoke();
    }

    public Func<GameShopTheme>? ThemeProvider { get; init; }
    private GameShopThemeDetector? _themeDetector;
    public GameShopThemeDetector? ThemeDetector { get => _themeDetector; init => _themeDetector = value; }
    public event Action<GameShopTheme>? GameThemeDetected;
    private volatile bool _automaticGameTheme;
    public bool AutomaticGameTheme { get => _automaticGameTheme; set => _automaticGameTheme = value; }
    private GameShopTheme? _themeCandidate;
    private int _themeConfirmations;
    private (int Run, long Generation) _themeContext;
    private long _nextThemeRead;
    public TimeSpan TerminalReadInterval { get; init; } = TimeSpan.FromSeconds(4);
    private readonly TerminalLevelTracker _terminalTracker = new();
    private int _terminalEpoch;
    private DateTime _nextTerminalRead = DateTime.MinValue;

    /// <summary>New run: forget the previous run's terminal level.</summary>
    public void ResetTerminalLevel()
    {
        lock (_runLock)
        {
            _terminalEpoch++;
            _terminalTracker.Reset();
            _gameState.TerminalLevel = 0;
            _nextTerminalRead = DateTime.MinValue;
        }
    }

    /// <summary>Starts from the level the last session saved; the shop's upgrade card confirms or replaces it.</summary>
    public void RestoreTerminalLevel(int level)
    {
        lock (_runLock)
        {
            _terminalEpoch++;
            _terminalTracker.Restore(level);
            _gameState.TerminalLevel = _terminalTracker.Level ?? 0;
        }
    }

    /// <summary>
    /// Raised when the periodic scan first detects that the game is on the ban selection screen.
    /// Fires once per entry; resets after the screen is left.
    /// </summary>
    public event Action? BanScreenDetected;

    /// <summary>
    /// Raised when the ban selection screen is no longer detected.
    /// </summary>
    public event Action? BanScreenLost;

    public OcrScannerService(
        Func<byte[]?> captureScreen,
        IOcrStrategy ocrStrategy,
        ShopReader shopReader,
        IOcrEngine ocrEngine,
        GameState.GameState gameState,
        IReadOnlyList<string> shopNames,
        int intervalMs = 3000,
        Func<GameConnectionService>? getConnection = null)
    {
        _captureScreen = captureScreen;
        _getConnection = getConnection;
        _lastConnection = getConnection?.Invoke();
        _lastCaptureRevision = _lastConnection?.CaptureRevision ?? 0;
        _banTitle = ocrStrategy.GetScanRegions().Single(r => r.Name == "BanConfirmText");
        _shopReader = shopReader;
        _shopCheckReader = new(ocrEngine, shopNames);
        _ocrEngine = ocrEngine;
        _regulationReader = new RegulationLevelReader(ocrEngine);
        _informationDetector = new InformationScreenDetector(ocrEngine, ocrStrategy);
        _gameState = gameState;
        _shopNames = shopNames;
        _normalScanIntervalMs = intervalMs;
        _scanTimer = new Timer(intervalMs);
        _scanTimer.Elapsed += OnScanTick;
        _panelProbeTimer.Elapsed += (_, _) => ProbeBusyRound();
        _shopFrameTimer.Elapsed += (_, _) => SampleOpenShop();
        _shopCloseTimer.Elapsed += (_, _) => ProbeShopClose();
    }

    private volatile bool _autoRecognitionEnabled = true;
    public bool AutoRecognitionEnabled
    {
        get => _autoRecognitionEnabled;
        set
        {
            lock (_runLock)
            {
                if (_disposed || value == _autoRecognitionEnabled) return;
                _autoRecognitionEnabled = value;
                if (value)
                {
                    Start();
                    LogSources(Arbitration);
                    return;
                }

                // Invalidate any frame or input decision still awaiting OCR.
                _runRevision++;
                _purchaseShopOpen = _sampleChangingShelf = false;
                _shopFrames.Clear();
                _namedShelf = null;
                _purchases.Reset("recognition-off");
                _purchaseEconomy = null;
                _bufferedPanel = null;
                _roundEnemyState.StopReading("已停止识别，可手动重试。");
                _placementOverlayPaused = false;
                _banScreenActive = false;
                _openingMiss = null;
                _checkedFrame = null;
                _board.Reset();
                _boardView = null;
                _stabilizer.Reset();
                _gameState.ShopItems = [];
                UpdateScanInterval();
            }
            RefreshPassiveContext();
            BoardChanged?.Invoke(null);
            RoundEnemiesChanged?.Invoke();
            GameStateUpdated?.Invoke(_gameState);
        }
    }

    public void Start()
    {
        lock (_runLock)
        {
            if (_disposed || !AutoRecognitionEnabled) return;
            _scanTimer.Start();
            UpdateScanInterval();
        }
    }

    private void WakeFromIdle()
    {
        lock (_runLock)
        {
            if (_idleNoMatchScans == 0) return;
            _idleNoMatchScans = 0;
            UpdateScanInterval();
        }
    }

    // Called under _runLock; changing an unchanged interval would restart the timer.
    private void UpdateScanInterval()
    {
        if (_disposed) return;
        var view = Arbitration;
        _shopCloseTimer.Enabled = CanProbeShopClose;
        if (!AutoRecognitionEnabled || _runEnded)
        {
            _idleNoMatchScans = 0;
            _staticBoard = null;
            LogSources(view);
        }
        if (!AutoRecognitionEnabled)
        {
            _panelProbeTimer.Stop();
            _shopFrameTimer.Stop();
            _scanTimer.Enabled = _roundEnemyState.ManualPending;
            return;
        }
        var connection = _getConnection?.Invoke();
        var interval = _normalScanIntervalMs;
        bool samplePurchases = _automaticPurchaseTracking && _purchaseShopOpen && view.Board.Needs(FrameEvidence.VisualRoster);
        if (_runEnded) interval = Math.Max(interval, 2000);
        else if (samplePurchases &&
            (connection?.IsAdb != true || connection.IsUsingEnhancedCapture))
        {
            long now = CaptureTick();
            bool fast = _purchases.NeedsFastScan(now) || now < _fastPurchaseUntil;
            // MuMu's producer continues sampling the wallet between OCR passes.
            bool bufferedIdle = connection?.IsUsingMuMuEnhancedCapture == true &&
                _purchases.HasStableOffer && !_purchases.HasPendingPurchase;
            interval = Math.Min(interval, fast ? 200 : bufferedIdle ? 500 : 300);
        }
        else if (_idleNoMatchScans >= 4)
            interval = Math.Max(interval, _idleNoMatchScans >= 8 ? 2000 : 1500);
        if (!samplePurchases)
        {
            _lastObservedBalance = [];
            _fastPurchaseUntil = 0;
            _nextSteadyShopScan = 0;
        }
        if (_scanTimer.Interval != interval) _scanTimer.Interval = interval;
        _panelProbeTimer.Enabled = _scanTimer.Enabled && CaptureEnemyPanelFrame is not null &&
            view.Enemies.Needs(FrameEvidence.EnemyPanel);
        _shopFrameTimer.Enabled = _scanTimer.Enabled && !_runEnded && samplePurchases
            && connection?.IsUsingMuMuEnhancedCapture == true;
        if (!samplePurchases || _runEnded)
        {
            _shopFrames.Clear();
            _lastShopMoney = [];
        }
    }

    private (byte[]? Image, bool Uncovered) CaptureForScan() => CaptureScanFrame?.Invoke() ?? (_captureScreen(), false);

    internal void SampleOpenShop()
    {
        GameConnectionService? connection;
        bool manual;
        long revision;
        int run;
        lock (_runLock)
        {
            if (_disposed || !AutoRecognitionEnabled || PassiveRoster != null || _capturingShop || !_purchaseShopOpen || !_automaticPurchaseTracking ||
                _pauseBanScreenDetection || _banScreenActive) return;
            connection = _getConnection?.Invoke();
            manual = _manualField != 0;
            if (connection == null || !manual && !_sampleChangingShelf && !connection.IsUsingMuMuEnhancedCapture ||
                !connection.IsAdb && (DesktopDialogEpoch & 1) != 0) return;
            _sampleChangingShelf = false;
            _capturingShop = true;
            revision = connection.CaptureRevision;
            run = _runRevision;
        }
        try
        {
            var markerBoard = PendingMarkerBoard();
            var bytes = _captureScreen();
            if (bytes == null) return;
            long tick = CaptureTick();
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(bytes));
            lock (_runLock)
            {
                if (_disposed || PassiveRoster != null || !_purchaseShopOpen || _pauseBanScreenDetection || _banScreenActive ||
                    !_automaticPurchaseTracking || tick <= _lastShopTick || run != _runRevision || !IsCurrentCapture(connection, revision)) return;
                var money = pixels is null || !Arbitration.Economy.Needs(FrameEvidence.VisualHud) ? null : EconomyReader?.SampleMoneyPixels(pixels);
                // Reuse the decoded pixels for queue comparisons and the live scanner.
                var frame = new ShopFrame(pixels?.EncodedFrame ?? bytes, tick, revision, run, money ?? [], manual || _manualField != 0, markerBoard);
                EnqueueShopFrame(frame);
                if (_manualField != 0 || _scanning != 0) return;
                if (NeedsShopCatchUp())
                    _ = Task.Run(() => ScanAsync(periodic: true));
            }
        }
        finally { lock (_runLock) _capturingShop = false; }
    }

    // Under _runLock. Age or a failed shelf cache lookup alone never warrants another OCR pass.
    private bool NeedsShopCatchUp()
    {
        if (_shopFrames.Count == 0) return false;
        if (_shopFrames[0].DuringManual || _purchases.NeedsConfirmation || _purchases.HasPendingPurchase) return true;
        // A steady frame can precede the debit while a slow read is in flight.
        // Wake for the edge, but still consume the evidence in capture order.
        var previous = _lastObservedBalance.Length > 0 ? _lastObservedBalance : _lastShopMoney;
        foreach (var frame in _shopFrames)
        {
            if (frame.Money.Length == 0) continue;
            if (frame.Money.Length == previous.Length && !SameMoney(frame.Money, previous)) return true;
            if (previous.Length == 0) previous = frame.Money;
        }
        return false;
    }

    // The capture producer holds _runLock. Keep the edges of each balance run and
    // an independent follow-up if the newest capture repeats the first frame.
    internal void EnqueueShopFrame(ShopFrame frame)
    {
        if (HasPassiveRoster) return;
        _shopFrames.RemoveAll(f => f.Tick <= _lastShopTick || frame.Tick - f.Tick > ShopFrameTtlMs ||
            f.Revision != frame.Revision || f.Run != frame.Run);
        if (_shopFrames.Count >= 2 && CanFoldShopFrame(_shopFrames[^2], _shopFrames[^1], frame))
            _shopFrames.RemoveAt(_shopFrames.Count - 1);
        _shopFrames.Add(frame);
        while (_shopFrames.Count > 1 && (_shopFrames.Count > MaxShopFrames ||
            _shopFrames.Sum(f => (long)f.Bytes.Length) > MaxShopFrameBytes))
        {
            int discard = 0;
            for (int i = 1; i < _shopFrames.Count - 1; i++)
            {
                if (!CanFoldShopFrame(_shopFrames[i - 1], _shopFrames[i], _shopFrames[i + 1])) continue;
                discard = i;
                break;
            }
            _shopFrames.RemoveAt(discard);
        }
    }

    private static bool SameMoney(byte[] first, byte[] second) => first.Length == second.Length &&
        (first.Length == 0 || LiveFieldState.Difference(first, second) < MoneyChangeThreshold);

    private static bool CanFoldShopFrame(ShopFrame first, ShopFrame middle, ShopFrame last) =>
        (!middle.DuringManual || first.DuringManual && last.DuringManual) && middle.MarkerBoard == null &&
        SameMoney(first.Money, middle.Money) && SameMoney(middle.Money, last.Money) && SameMoney(first.Money, last.Money)
        && (!Independent(first, middle) || Independent(first, last));

    private static bool Independent(ShopFrame first, ShopFrame second) =>
        second.Tick - first.Tick >= PurchaseFrameEvidence.MinimumSpanMs &&
        !first.Bytes.AsSpan().SequenceEqual(second.Bytes);

    private ShopFrame? PeekShopConfirmation(long revision, int run, long after)
    {
        lock (_runLock)
        {
            long now = CaptureTick();
            // A peek keeps the capture cursor intact, including while a sample is in flight.
            return _shopFrames.FirstOrDefault(frame => frame.Tick > _lastShopTick && frame.Tick > after &&
                now - frame.Tick <= ShopFrameTtlMs && _purchaseShopOpen && _automaticPurchaseTracking &&
                frame.Revision == revision && frame.Run == run);
        }
    }

    internal ShopFrame? TakeShopFrame(long revision, int run)
    {
        lock (_runLock)
        {
            long now = CaptureTick();
            while (_shopFrames.Count > 0)
            {
                var frame = _shopFrames[0];
                if (frame.Tick > _lastShopTick && now - frame.Tick <= ShopFrameTtlMs &&
                    _purchaseShopOpen && _automaticPurchaseTracking && frame.Revision == revision && frame.Run == run)
                {
                    _shopFrames.RemoveAt(0);
                    _lastShopTick = frame.Tick;
                    if (_shopFrames.Count > 0 && IsIdleShopFrame(frame))
                        continue;
                    _lastShopMoney = frame.Money;
                    return frame;
                }
                _shopFrames.RemoveAt(0);
            }
            _lastShopTick = now;
            return null;
        }
    }

    // The producer and consumer share the queue lock. Never decode a PNG or discard
    // an unverified change just because two adjacent wallet samples look alike.
    private bool IsIdleShopFrame(ShopFrame frame) =>
        !frame.DuringManual && frame.MarkerBoard == null && frame.Run == _shopReadRun &&
        _purchases.HasStableOffer && !_purchases.HasPendingPurchase && frame.Tick >= _fastPurchaseUntil &&
        SameMoney(frame.Money, _lastShopMoney) && BmpPixels.TryRead(frame.Bytes) is { } pixels &&
        _shopReader.TryReuse(pixels, frame.Tick, _shopNames) is { Count: > 0 } &&
        (!Arbitration.Economy.Needs(FrameEvidence.VisualHud) || EconomyReader?.WalletPixelsChanged(pixels) != true);

    /// <summary>
    /// Temporarily pauses ban-screen state-machine OCR checks. This is used while
    /// app-controlled fullscreen overlays are shown, so those overlays do not
    /// accidentally trigger BanScreenLost/BanScreenDetected flapping.
    /// </summary>
    public void SetBanScreenDetectionPaused(bool paused)
    {
        _pauseBanScreenDetection = paused;
        if (paused)
        {
            // Freeze state transitions while overlays cover the game window.
            // Keep _banScreenActive as-is, but clear accumulated edge counters
            // to avoid immediate false lost/detected transitions after resume.
            _informationState.Suspend();
            _openingMiss = null;
            _banScreenAbsentTicks = 0;
            InvalidateShopLayout();
            lock (_runLock) { _purchaseShopOpen = false; _checkedFrame = null; UpdateScanInterval(); }
            ObserveBoard(null, _lastConnection, _lastCaptureRevision, RunRevision);
        }
        AppLogger.Info("BanScreen", $"Ban screen detection paused={paused}");
    }

    private async void OnScanTick(object? sender, ElapsedEventArgs e) => await ScanAsync(periodic: true);

    public Task ScanNowAsync()
    {
        WakeFromIdle();
        return Task.Run(() => ScanAsync(periodic: false));
    }

    internal static ulong? FrameFingerprint(byte[] frame)
    {
        ulong hash = 14695981039346656037UL;
        if (BmpPixels.TryRead(frame) is { } pixels)
        {
            for (int row = 0; row < 36; row++)
                for (int col = 0; col < 64; col++)
                    hash = (hash ^ (uint)(pixels.Color((2 * col + 1) * pixels.Width / 128,
                        (2 * row + 1) * pixels.Height / 72) & 0xfcfcfc)) * 1099511628211UL;
            return hash;
        }
        // On ADB PNG captures the encoder has already checksummed the image data.
        // Compare those checksums without inflating a full bitmap just to discover it is unchanged.
        if (!frame.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return null;
        for (int i = 8; i <= frame.Length - 12;)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(i));
            if (size > frame.Length - i - 12) return null;
            int crc = i + 8 + (int)size;
            hash = (hash ^ BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(crc))) * 1099511628211UL;
            i = crc + 4;
        }
        return hash;
    }

    // Called with the queue lock held, only for a fresh, matching shelf and title.
    private bool CanSkipOpenShop(BmpPixels pixels, IReadOnlyList<ShopItem> cards, long tick, ref byte[]? balance)
    {
        // A disappearance needs a second observation to clear its marker.
        if (cards.Count != _gameState.ShopItems.Count) return false;
        if (EconomyReader != null && Arbitration.Economy.Needs(FrameEvidence.VisualHud))
        {
            if (EconomyUtcNow() >= _nextEconomyRead || EconomyReader.WalletPixelsChanged(pixels)) return false;
            if (_automaticPurchaseTracking && _lastObservedBalance.Length > 0)
            {
                balance ??= EconomyReader.SampleMoneyPixels(pixels);
                if (!SameMoney(balance, _lastObservedBalance)) return false;
            }
        }
        if (LiveReader != null && _liveState != null)
            foreach (var card in cards)
                if (ShopPurchaseDetector.HasPurchaseButton(pixels, card)) return false;
        var board = BoardRecognizer;
        if (board is null) return true;
        if (board.KnownMap == null)
            return _mapRetry is { } retry && tick < retry.Next &&
                LiveFieldState.Difference(BoardScene(pixels), retry.Scene) < 12;
        return _board.Current != null && tick - _lastFullScanTick < (_automaticLiveField ? 1000 : 1500) &&
            !LiveFieldReader.IsDragging(pixels) && (_lastFieldDrag == null || _lastFieldDrag <= _lastFullScanTick - 180);
    }

    internal async Task ScanAsync(bool periodic)
    {
        // Reuse a normal scan tick for capture only. Enhanced MuMu already has its own producer.
        if (AutoRecognitionEnabled && periodic && (Volatile.Read(ref _manualField) != 0 || Volatile.Read(ref _sampleChangingShelf)))
        {
            if (!_shopFrameTimer.Enabled) SampleOpenShop();
            return;
        }
        // Skip if a previous scan is still running.
        bool manualOnly, passiveShelf;
        lock (_runLock)
        {
            // Keep the timer alive so losing the passive source wakes the first tick.
            var source = Fusion;
            manualOnly = !AutoRecognitionEnabled || source.Battle;
            passiveShelf = source.ShopSize > 0;
            if (periodic && _nextSteadyShopScan != 0 && _nextSteadyShopScan > CaptureTick() && !_roundEnemyState.ManualPending &&
                !_purchases.NeedsConfirmation && !_purchases.HasPendingPurchase && !NeedsShopCatchUp() &&
                IsCurrentCapture(_lastConnection, _lastCaptureRevision)) return;
            if (_disposed || (manualOnly && !_roundEnemyState.ManualPending) || _manualField != 0 ||
                Interlocked.CompareExchange(ref _scanning, 1, 0) != 0) return;
        }
        if (manualOnly)
        {
            await ScanManualEnemiesAsync();
            return;
        }

        GameConnectionService? connection = null;
        long captureRevision = 0;
        byte[]? diagnosticFrame = null;
        var capturedAt = DateTimeOffset.Now;
        bool observedEnemyFrame = false;
        var diagnosticStatus = "读取中";
        string? diagnosticError = null;
        string? rawText = null;
        object? diagnosticItems = null;
        var shopOpenThisScan = false;
        bool validFrame = false;
        bool noMatch = false;
        long shopOcrMs = 0;
        int runRevision = -1;
        bool catchingUp = false;
        var elapsed = Stopwatch.StartNew();
        var previousFrame = _checkedFrame;
        _checkedFrame = null;
        try
        {
            connection = _getConnection?.Invoke();
            var dialogEpoch = DesktopDialogEpoch;
            if (connection is { IsAdb: false } && (dialogEpoch & 1) != 0) return;
            captureRevision = connection?.CaptureRevision ?? 0;
            if (!AutoRecognitionEnabled) return;
            if (!ReferenceEquals(connection, _lastConnection) || captureRevision != _lastCaptureRevision)
            {
                lock (_runLock)
                {
                    _lastConnection = connection;
                    _lastCaptureRevision = captureRevision;
                    WakeFromIdle();
                    _stabilizer.Reset();
                }
                ResetTerminalLevel();
                _themeCandidate = null;
                _themeConfirmations = 0;
                _informationState = new InformationScreenState();
                _openingMiss = null;
                _banScreenActive = false;
                _banScreenAbsentTicks = 0;
                ResetRegulationLevel();
                ResetEconomy();
                BoardChanged?.Invoke(null);
                _gameState.ShopItems = [];
                GameStateUpdated?.Invoke(_gameState);
            }
            BufferedPanel? pending;
            bool awaitingEnemyPanel, returnTimedOut;
            lock (_runLock)
            {
                if (!AutoRecognitionEnabled) return;
                runRevision = _runRevision;
                returnTimedOut = false;
                if (_roundEnemyState.ReturnWatch is { } watch && CaptureTick() > watch.Until)
                {
                    _roundEnemyState.ReturnWatch = null;
                    _roundEnemyState.SetReturnHint(watch.Sent ? "返回已尝试，观察超时，尚未确认棋盘。" : "名单已完整，等待新画面超时，未发送返回点击。");
                    AppLogger.Info("RoundEnemy", $"round={_roundEnemyState.Info?.Round} return-watch=timed-out sent={watch.Sent}");
                    returnTimedOut = true;
                }
                pending = _bufferedPanel;
                awaitingEnemyPanel = _roundEnemyState.AwaitingPanel;
                if (pending != null || awaitingEnemyPanel || _roundEnemyState.ReturnWatch != null || _roundEnemyState.Info?.IsReading == true || PlacementOverlayPaused)
                {
                    _shopFrames.Clear();
                    _lastShopTick = CaptureTick();
                }
            }
            if (returnTimedOut) RoundEnemiesChanged?.Invoke();
            var stageStart = elapsed.ElapsedMilliseconds;
            var bufferedShop = TakeShopFrame(captureRevision, runRevision);
            // Bind recovery to capture time. A queued image may predate a more recent panel action.
            var markerBoard = bufferedShop == null ? PendingMarkerBoard() : bufferedShop.MarkerBoard;
            if (!AutoRecognitionEnabled) return;
            var (screenshot, uncovered) = bufferedShop != null ? (bufferedShop.Bytes, false) :
                CaptureForScan();
            var frameTick = bufferedShop?.Tick ?? CaptureTick();
            long queuedMs = bufferedShop == null ? 0 : CaptureTick() - frameTick;
            // Older observations are only evidence for purchases. Never drive a game click,
            // board overlay or live shelf from a queued picture of a previous shelf.
            catchingUp = bufferedShop != null && (bufferedShop.DuringManual || queuedMs > InteractiveShopFrameAgeMs);
            if (bufferedShop != null) capturedAt = DateTimeOffset.Now.AddMilliseconds(frameTick - CaptureTick());
            var captureMs = elapsed.ElapsedMilliseconds - stageStart;
            if (!AutoRecognitionEnabled || !IsCurrentCapture(connection, captureRevision)) return;
            if (screenshot == null)
            {
                if (_runEnded) return;
                bool cancelledEnemyRead;
                lock (_runLock)
                {
                    _purchases.Reset("capture-unavailable");
                    cancelledEnemyRead = frameTick >= _roundEnemyState.ManualStartTick && _roundEnemyState.CancelManualOnCaptureLoss();
                }
                if (cancelledEnemyRead) RoundEnemiesChanged?.Invoke();
                _informationState.Suspend();
                _openingMiss = null;
                // With the assistant in front, the existing board deliberately skips the window read.
                if (awaitingEnemyPanel || pending != null || !KeepBoardWhileAssistantFocused(connection))
                {
                    var window = awaitingEnemyPanel ? default : await ReadWindowBoardAsync(connection, captureRevision, runRevision);
                    ObserveBoard(window.Board, connection, captureRevision, runRevision,
                        spectating: window.Spectating);
                    if (window.Board != null)
                        RestoreBoardMarkers(markerBoard, window.Image!, connection, captureRevision, runRevision);
                }
                if (connection is { IsAdb: false } && CurrentEconomy?.IsPreparation == true &&
                    Interop.User32.GetClientRectScreen(connection.FindGameWindow()) is { Width: > 0, Height: > 0 } visible)
                    ObservePassiveCover(DesktopWindowAt, connection,captureRevision,new(visible.Width,visible.Height),frameTick,
                        CurrentBoard == null, AutomaticLiveField);
                if (connection?.IsAdb == true)
                    PublishShopItems([]);
                else
                    // 切换到辅助窗口时暂时无法截图，保留最后一次识别供追踪切换使用。
                    lock (_runLock) _stabilizer.Reset();
                return;
            }

            diagnosticFrame = screenshot;
            // Derive dimensions from the actual PNG bytes so that every downstream
            // coordinate (ROI, card boxes, normalization) lives in the same pixel
            // space as the image MAA will process. Using GetClientRect here was
            // wrong when ScreenCaptureService downscales the capture to MaxCaptureWidth.
            var (imgWidth, imgHeight) = GetPngDimensions(screenshot);
            if (imgWidth <= 0 || imgHeight <= 0)
            {
                if (!catchingUp) ObserveBoard(null, connection, captureRevision, runRevision);
                diagnosticStatus = "截图尺寸无效";
                return;
            }
            validFrame = true;
            if (_passiveShop is { } layout && (layout.Width != imgWidth || layout.Height != imgHeight))
                InvalidateShopLayout();
            _lastValidFrameTick = frameTick;
            // Never skip historical purchase evidence. Live buffered frames also need
            // an unchanged wallet and a stable baseline before the idle shortcut.
            BmpPixels? scenePixels = null;
            BmpPixels? Pixels() => scenePixels ??= BmpPixels.TryRead(ImageBytes.ToBmp(screenshot));
            // The visual idle shortcut cannot consume a passive frame. On source loss
            // the first fresh frame must run the visual readers anyway.
            var hash = catchingUp || passiveShelf ? null : _purchaseShopOpen ? 0UL : FrameFingerprint(screenshot);
            var idlePixels = !hash.HasValue ? null : periodic && _purchaseShopOpen ? Pixels() : BmpPixels.TryRead(screenshot);
            byte[]? balance = bufferedShop?.Money;
            var sampledFrame = screenshot;
            var frameKey = (Hash: hash.GetValueOrDefault(), imgWidth, imgHeight, connection, captureRevision, runRevision, dialogEpoch, uncovered, _manualBoardView,
                ReviewBossBoard(CurrentEconomy));
            lock (_runLock)
            {
                if (periodic && Fusion.ShopSize == 0 && markerBoard == null && pending == null && hash.HasValue && previousFrame == frameKey &&
                    (bufferedShop == null || _purchases.HasStableOffer && SameMoney(bufferedShop.Money, _lastObservedBalance)) &&
                    !_banScreenActive && !_pauseBanScreenDetection && _manualField == 0 && !PlacementOverlayPaused &&
                    !_purchases.NeedsConfirmation && !_purchases.HasPendingPurchase && _fastPurchaseUntil <= frameTick &&
                    (!_purchaseShopOpen || !_automaticPurchaseTracking || _purchases.HasStableOffer) &&
                    (_purchaseShopOpen || _gameState.ShopItems.Count == 0) &&
                    _bufferedPanel == null && !_roundEnemyState.AwaitingPanel && _roundEnemyState.OpenedPanel == null &&
                    _roundEnemyState.ReturnWatch == null && _roundEnemyState.Info?.IsReading != true &&
                    !_roundEnemyState.ManualContinuation && !_roundEnemyState.HasUnsentRetry && !returnTimedOut &&
                    _runRevision == runRevision && IsCurrentCapture(connection, captureRevision) &&
                    !_informationState.IsConsumed && _openingMiss is { } miss && miss.Fresh(imgWidth, imgHeight, runRevision, frameTick) &&
                    _shopReadRun == runRevision && _shopReader.HasFreshRead(frameTick, _shopNames) &&
                    (idlePixels == null ? !_purchaseShopOpen :
                        SampleBanTitle(idlePixels, miss.Colors) != null &&
                        _shopReader.TryReuse(idlePixels, frameTick, _shopNames) is { } cached &&
                        (!_purchaseShopOpen || CanSkipOpenShop(idlePixels, cached, frameTick, ref balance))))
                {
                    _checkedFrame = previousFrame;
                    shopOpenThisScan = _purchaseShopOpen;
                    noMatch = !shopOpenThisScan;
                    diagnosticFrame = null;
                    return;
                }
            }

            async Task<bool> ReadOpeningAsync(BmpPixels pixels)
            {
                if (periodic && !_banScreenActive && !_runEnded)
                {
                    lock (_runLock)
                        if (!Arbitration.Opening.Needs(FrameEvidence.OpeningLens) && (_board.Current != null || _purchaseShopOpen)) return false;
                }
                if (periodic && !_banScreenActive && _openingMiss is { } miss &&
                    miss.Fresh(imgWidth, imgHeight, runRevision, frameTick) && SampleBanTitle(pixels, miss.Colors) != null)
                    return false;

                bool opening = await _informationDetector.IsOpeningScreenAsync(screenshot, imgWidth, imgHeight);
                if (!_pauseBanScreenDetection && runRevision == RunRevision && IsCurrentCapture(connection, captureRevision))
                    _openingMiss = opening ? null : new(imgWidth, imgHeight, runRevision, frameTick, SampleBanTitle(pixels)!);
                return opening;
            }
            bool? openingEvidence = null;
            if (!catchingUp && !_pauseBanScreenDetection && Pixels() is { } resultPixels)
            {
                bool resultButton = RunEndScreenDetector.HasHomeButton(resultPixels);
                if (_runEnded)
                {
                    diagnosticFrame = null;
                    if (resultButton && await RunEndScreenDetector.ReadHomeButtonAsync(
                        _ocrEngine, resultPixels.EncodedFrame, imgWidth, imgHeight)) return;
                    openingEvidence = await ReadOpeningAsync(resultPixels);
                    if (openingEvidence != true)
                    {
                        if (BoardRecognizer?.Recognize(resultPixels) is null || EconomyReader is null ||
                            await EconomyReader.ReadPreparationAsync(screenshot, imgWidth, imgHeight)
                                is not { IsPreparation: true, Round: not null }) return;
                        if (!IsCurrentCapture(connection, captureRevision) || RunRevision != runRevision) return;
                        ResetEconomy();
                        runRevision = RunRevision;
                    }
                    else
                    {
                        if (!IsCurrentCapture(connection, captureRevision) || RunRevision != runRevision) return;
                        _runEnded = false;
                    }
                    BoardChanged?.Invoke(null);
                    diagnosticFrame = screenshot;
                }
                else if (resultButton && BoardRecognizer?.Recognize(resultPixels) is null &&
                    await RunEndScreenDetector.ConfirmAsync(_ocrEngine, resultPixels.EncodedFrame, imgWidth, imgHeight))
                {
                    if (!IsCurrentCapture(connection, captureRevision) || RunRevision != runRevision) return;
                    EndRun(runRevision);
                    diagnosticStatus = RunEndedMessage;
                    return;
                }
            }
            if (_runEnded) { diagnosticFrame = null; return; }

            var samples = ScanSamples;
            var frame = FrameArbitration(Pixels() is { } currentPixels && BoardRecognizer.BoardControls(currentPixels).Spectating);
            bool spectating = frame.Spectating;
            if (spectating) InvalidateShopLayout();
            if (spectating) diagnosticFrame = null;
            else samples.Observe(screenshot, VisualEconomy?.Round, capturedAt);
            if (bufferedShop == null && LiveReader != null && frame.Board.Needs(FrameEvidence.VisualRoster) && !_pauseBanScreenDetection && _fieldOpeningRevision != runRevision && LiveRoster.Map == null &&
                Pixels() is { } opening && OpeningWithoutCards(opening))
            {
                _fieldOpeningRevision = runRevision;
                await Task.Delay(220);
                if (!IsCurrentCapture(connection,captureRevision) || RunRevision != runRevision) return;
                var (fresh, freshUncovered) = CaptureForScan();
                uncovered = freshUncovered;
                frameTick = CaptureTick();
                if (fresh == null || ImageBytes.GetDimensions(fresh) != (imgWidth,imgHeight) || !IsCurrentCapture(connection,captureRevision)) return;
                screenshot = fresh;
                scenePixels = null;
                frame = FrameArbitration(Pixels() is { } nextPixels && BoardRecognizer.BoardControls(nextPixels).Spectating);
                spectating = frame.Spectating;
                if (spectating) InvalidateShopLayout();
                diagnosticFrame = spectating ? null : fresh;
            }

            // Capture the end of a selected, previously named card's purchase animation.
            // Keep the original observation unless the card actually clears in the same viewport.
            ShopItem? selectedCard = null;
            if (!spectating && !catchingUp && LiveReader != null && frame.Board.Needs(FrameEvidence.VisualRoster) && !_pauseBanScreenDetection && _liveState != null &&
                Pixels() is { } buying)
                lock (_runLock) selectedCard = _liveState?.ObservePurchaseButton(buying);
            if (selectedCard != null && bufferedShop == null)
            {
                var purchaseSample = samples.Begin("购买 · " + selectedCard.Name, VisualEconomy?.Round, includeRecent: true);
                samples.Step(purchaseSample, $"点选 {selectedCard.Name}", screenshot);
                await Task.Delay(180);
                if (!IsCurrentCapture(connection,captureRevision) || RunRevision != runRevision) return;
                var (newer, newerUncovered) = CaptureForScan();
                var sampledAt = CaptureTick();
                var after = newer == null ? null : BmpPixels.TryRead(ImageBytes.ToBmp(newer));
                if (PassiveSpectating || after != null && BoardRecognizer.BoardControls(after).Spectating) return;
                samples.Step(purchaseSample, newer is null ? "未取得购买后画面" : "购买动画后", newer);
                if (newer != null && after != null && (after.Width, after.Height) == (imgWidth,imgHeight) &&
                    ShopPurchaseDetector.IsEmpty(after,selectedCard) &&
                    BoardRecognizer?.Recognize(after)?.Camera == BoardCamera.Expanded)
                {
                    screenshot = diagnosticFrame = newer;
                    frameTick = sampledAt;
                    scenePixels = after;
                    uncovered = newerUncovered;
                }
            }

            bool checkRearm = false;
            if (!catchingUp && !_pauseBanScreenDetection)
            {
                if (!ReferenceEquals(screenshot, sampledFrame)) openingEvidence = null;
                bool isOpening = openingEvidence ?? await ReadOpeningAsync(Pixels()!);
                if (!IsCurrentCapture(connection, captureRevision) || runRevision != RunRevision) return;
                if (!_pauseBanScreenDetection) checkRearm = ObserveBanScreen(isOpening);
            }

            if (!AutoRecognitionEnabled || !IsCurrentCapture(connection, captureRevision)) return;

            frame = FrameArbitration(spectating);
            if (!catchingUp && !_pauseBanScreenDetection && !_banScreenActive && frame.Opening.Needs(FrameEvidence.CustomRoster) && CustomRosterReader is { } customReader
                && CurrentEconomy?.Round is null or <= 1 && Pixels() is { } customPixels && CustomRosterReader.MayBeOpening(customPixels))
            {
                var key = (captureRevision, runRevision, CustomRosterReader.OpeningKey(customPixels));
                if (_lastCustomFrame != key)
                {
                    var reading = await customReader.ReadAsync(screenshot, customPixels, true);
                    if (!IsCurrentCapture(connection, captureRevision) || RunRevision != runRevision) return;
                    _lastCustomFrame = key;
                    if (reading != null && FrameArbitration(spectating).Opening.Needs(FrameEvidence.CustomRoster))
                        CustomOpeningRead?.Invoke(reading, captureRevision, runRevision);
                }
            }

            if (!catchingUp && pending is not null && !_pauseBanScreenDetection && !_banScreenActive)
                await ReadBufferedEnemyPanelAsync(pending, screenshot, imgWidth, imgHeight, connection, runRevision, captureRevision);
            observedEnemyFrame = !catchingUp && await ObservePendingReturnAsync(screenshot, connection, runRevision, captureRevision, frameTick, bufferedShop != null);
            long manualVersion;
            bool confirmingEnemyPanel;
            lock (_runLock)
            {
                manualVersion = _roundEnemyState.ManualVersion;
                confirmingEnemyPanel = NeedsEnemyPanel && !_pauseBanScreenDetection && !_banScreenActive &&
                    (_roundEnemyState.AwaitingPanel || _roundEnemyState.Info?.IsReading == true);
            }
            using var enemyStream = !catchingUp && !observedEnemyFrame && (confirmingEnemyPanel || PlacementOverlayPaused) ? new MemoryStream(screenshot) : null;
            using var enemyFrame = enemyStream is null ? null : new Bitmap(enemyStream);
            (Bitmap Frame, RoundEnemyReader.Layout Layout)? preview = null;
            if (enemyFrame is not null)
            {
                preview = (enemyFrame, RoundEnemyReader.Inspect(enemyFrame, locateButton: true));
                if (!preview.Value.Layout.Title.IsEmpty)
                {
                    var panelHud = await EconomyReader!.ReadPreparationAsync(screenshot, imgWidth, imgHeight);
                    if (panelHud.IsPreparation && panelHud.Round.HasValue)
                    {
                        PublishEconomyReading(panelHud, connection, runRevision, captureRevision, fullHud: true);
                        await ObserveRoundEnemiesAsync(screenshot, panelHud, false, connection, runRevision, captureRevision, frameTick, preview);
                    }
                    else
                    {
                        lock (_runLock) _roundEnemyState.PauseConfirmationClock();
                    }
                    observedEnemyFrame = true;
                }
            }
            if (!AutoRecognitionEnabled || !IsCurrentCapture(connection, captureRevision)) return;

            if (!catchingUp && !_pauseBanScreenDetection)
                await ReadRegulationLevelAsync(screenshot, imgWidth, imgHeight, connection, runRevision, captureRevision);
            if (!AutoRecognitionEnabled || !IsCurrentCapture(connection, captureRevision)) return;

            if (_pauseBanScreenDetection || _banScreenActive)
            {
                // During the lost-screen grace period we still need consecutive real lobby observations.
                if (checkRearm && !_pauseBanScreenDetection)
                    await CheckRearmAsync(screenshot, imgWidth, imgHeight, connection, captureRevision, runRevision, false);
                diagnosticStatus = _pauseBanScreenDetection ? "识别已暂停" : "本局信息页，暂停商店读取";
                lock (_runLock) _purchases.Reset(_pauseBanScreenDetection ? "recognition-paused" : "information-screen");
                if (!catchingUp)
                {
                    PublishShopItems([]);
                    ObserveBoard(null, connection, captureRevision, runRevision);
                }
                return;
            }

            // MuMu / ADB frames are PNG; the board reader samples raw BMP pixels.
            frame = FrameArbitration(spectating);
            var automaticPurchases = AutomaticPurchaseTracking && !frame.Spectating && frame.Board.Needs(FrameEvidence.VisualRoster);
            bool reuseShelf = automaticPurchases && (connection?.IsAdb != true || connection.IsUsingEnhancedCapture ||
                connection.Settings.Emulator == EmulatorKind.MuMu);
            var pixels = BoardRecognizer != null || reuseShelf ? Pixels() : null;
            if (observedEnemyFrame) ObserveBoard(null, connection, captureRevision, runRevision);
            // A marker request stays pending until the map is found. Only its first
            // live frame is a new action; later misses must still be able to back off.
            bool afterAction = markerBoard != null && markerBoard != _lastScannedMarker;
            if (!catchingUp && !observedEnemyFrame) _lastScannedMarker = markerBoard;
            bool deferred = false;
            var boardMatch = catchingUp || observedEnemyFrame || pixels == null ? null :
                ScanBoard(pixels, runRevision, frameTick, periodic && !afterAction && selectedCard == null, out deferred);
            if (!observedEnemyFrame && boardMatch is not null && RunRevision == runRevision &&
                IsCurrentCapture(connection, captureRevision))
            {
                lock (_runLock)
                {
                    _windowBoardRetryMs = 0;
                    _nextWindowBoardRead = 0;
                }
                ObserveBoard(boardMatch, connection, captureRevision, runRevision, spectating: spectating);
            }
            bool checkStartup = !catchingUp && StartupInformationEnabled && frame.Opening.Needs(FrameEvidence.OpeningLens) && !_startupOpportunityConsumed && !_startupCancelled &&
                !confirmingEnemyPanel && !observedEnemyFrame;
            if (checkStartup && boardMatch != null &&
                await TryStartupInformationAsync(screenshot, connection, runRevision, captureRevision)) return;
            if (!AutoRecognitionEnabled) return;
            if (!catchingUp && !spectating) ReadGameTheme(screenshot, periodic, frameTick, runRevision);
            stageStart = elapsed.ElapsedMilliseconds;
            if (!ReferenceEquals(screenshot, sampledFrame)) balance = null;
            var shopPixels = Pixels()!;
            var shopFrame = shopPixels.EncodedFrame;
            bool pendingPurchase, balanceChanged, walletChanged, passiveFunds;
            RecognitionDecision shop;
            lock (_runLock)
            {
                frame = Arbitration with { VisualSpectating = spectating };
                shop = frame.Shop;
                if (!catchingUp) LogSources(frame, locating: shop.Needs(FrameEvidence.LocateAnchor));
                passiveFunds = !frame.Economy.Needs(FrameEvidence.VisualHud);
                pendingPurchase = _purchases.NeedsConfirmation || _purchases.HasPendingPurchase;
                if (!passiveFunds && automaticPurchases && PurchaseTargets != null && _purchaseShopOpen &&
                    (connection?.IsAdb != true || connection.IsUsingEnhancedCapture))
                    balance ??= EconomyReader?.SampleMoneyPixels(shopPixels);
                balanceChanged = balance is { Length: > 0 } && balance.Length == _lastObservedBalance.Length &&
                    !SameMoney(balance, _lastObservedBalance);
                walletChanged = !passiveFunds && (balanceChanged || _purchaseShopOpen &&
                    EconomyReader?.WalletPixelsChanged(shopPixels) == true);
            }
            if (shop.TriggerMode == TriggerMode.Sleep) return;
            var passive = catchingUp || !shop.Needs(FrameEvidence.LocateAnchor) ? new PassiveShopPolicy.LocateResult(LocateAction.Fallback) :
                await ReadPassiveShopAsync(shopPixels, connection, runRevision, captureRevision, frame.Source);
            if (passive.Action == LocateAction.Discard) return;
            if (passive.Action is LocateAction.Takeover or LocateAction.Close)
            {
                automaticPurchases = false;
                _namedShelf = null;
            }
            bool sameRead = _shopReadRun == runRevision && _shopReader.HasFreshRead(frameTick, _shopNames);
            var trackedShelf = passive.Action == LocateAction.Fallback && periodic && sameRead && !pendingPurchase && !walletChanged &&
                bufferedShop?.DuringManual != true && selectedCard == null && !afterAction
                ? _shopReader.TryReuse(shopPixels, frameTick, _shopNames) : null;
            // Historical purchase evidence can lose a card while the remaining names
            // are still verifiable against the original shelf. Never publish it live.
            if (trackedShelf == null && catchingUp && bufferedShop?.DuringManual != true && sameRead && !walletChanged &&
                reuseShelf && pixels != null && _namedShelf is { } last &&
                last.Connection == captureRevision && last.Run == runRevision && last.Theme == _shopReader.Theme &&
                frameTick >= last.Tick && frameTick - last.Tick < ShopReader.RefreshIntervalMs)
            {
                trackedShelf = _shopReader.CompareOpenShelf(last.Pixels, pixels, last.Cards);
                // A similar portrait can survive a refresh to a differently named card.
                if (trackedShelf != null &&
                    !await _shopReader.VerifyNamedShelfAsync(last.Pixels, pixels, trackedShelf))
                    trackedShelf = null;
            }
            var shelfCheckMs = elapsed.ElapsedMilliseconds - stageStart;
            stageStart = elapsed.ElapsedMilliseconds;
            // A full OCR pass over a changed shelf can outlast the entire offer.
            // Keep one intervening capture without starting another recognition pass.
            if (automaticPurchases && !catchingUp && trackedShelf == null && _namedShelf != null)
                lock (_runLock) _sampleChangingShelf = true;
            if (!AutoRecognitionEnabled) return;
            long? ocrStart = automaticPurchases && passive.Items == null && trackedShelf == null ? CaptureTick() : null;
            var rawItems = passive.Items ?? trackedShelf ?? await _shopReader.ReadFreshAsync(shopPixels, _shopNames, frameTick);
            if (ocrStart.HasValue) shopOcrMs = CaptureTick() - ocrStart.Value;
            lock (_runLock) _sampleChangingShelf = false;
            if (!AutoRecognitionEnabled || RunRevision != runRevision || !IsCurrentCapture(connection, captureRevision)) return;
            var shopMs = trackedShelf is null ? elapsed.ElapsedMilliseconds - stageStart : 0;
            if (passive.Action == LocateAction.Fallback && trackedShelf == null)
            {
                if (!catchingUp && !spectating && _shopReader.IsShopOpen) LogShopLayout("visual-ocr");
                _shopReadRun = runRevision;
                if (pixels != null && reuseShelf &&
                    _shopReader.CompareOpenShelf(pixels, pixels, rawItems) != null)
                    _namedShelf = (pixels, rawItems, frameTick, captureRevision, runRevision, _shopReader.Theme);
                else if (!_shopReader.IsShopOpen || _namedShelf is not { } previousShelf || previousShelf.Run != runRevision ||
                    previousShelf.Connection != captureRevision || previousShelf.Theme != _shopReader.Theme ||
                    rawItems.Any(card => !previousShelf.Cards.Any(prior => ShopPurchaseDetector.SameNamedSlot(prior, card))))
                    _namedShelf = null;
            }
            shopOpenThisScan = _shopReader.IsShopOpen;
            if (shopOpenThisScan) WakeFromIdle();
            if (!catchingUp && !observedEnemyFrame && shopOpenThisScan != _purchaseShopOpen)
            {
                if (deferred)
                {
                    boardMatch = ScanBoard(shopPixels, runRevision, frameTick, false, out deferred);
                    if (boardMatch != null) ObserveBoard(boardMatch, connection, captureRevision, runRevision, spectating: spectating);
                }
                else
                {
                    lock (_runLock)
                        if (_mapRetry is { } retry && retry.Run == runRevision)
                            _mapRetry = retry with { Misses = 1, Next = frameTick };
                }
            }
            if (checkStartup && boardMatch == null && shopOpenThisScan &&
                await TryStartupInformationAsync(screenshot, connection, runRevision, captureRevision)) return;
            if (!AutoRecognitionEnabled) return;
            rawText = _shopReader.DiagnosticText;
            diagnosticItems = rawItems.Select(item => new { item.Name, item.Price,
                Region = new { item.OcrRegion.X, item.OcrRegion.Y, item.OcrRegion.Width, item.OcrRegion.Height } }).ToArray();
            diagnosticStatus = _shopReader.IsShopOpen ? "商店读取完成；请对照画面检查漏识别或错字" : "未检测到展开的商店";
            if (!catchingUp && passive.Action == LocateAction.Fallback) PublishShopItems(rawItems, runRevision);
            var forceFundsRead = shopOpenThisScan && walletChanged;
            if (!passiveFunds && automaticPurchases && PurchaseTargets is not null)
            {
                var balancePixels = !catchingUp && shopOpenThisScan && (connection?.IsAdb != true || connection.IsUsingEnhancedCapture)
                    ? Pixels() : null;
                lock (_runLock)
                {
                    if (balancePixels != null) balance ??= EconomyReader?.SampleMoneyPixels(balancePixels);
                    if (balance is { Length: > 0 }) _lastObservedBalance = balance;
                    bool changed = shopOpenThisScan && walletChanged;
                    if (changed) _fastPurchaseUntil = CaptureTick() + 800;
                    forceFundsRead = _purchases.NeedsFundsRead(rawItems, shopOpenThisScan, frameTick) ||
                        changed && (!_purchases.HasPendingPurchase || balanceChanged && !_purchases.NeedsConfirmation);
                }
            }
            ShopEconomy? economy = null;
            string? observedMode = null;
            bool observedPhase = false;
            stageStart = elapsed.ElapsedMilliseconds;
            if (!passiveFunds && (rawItems.Count > 0 || _shopReader.IsShopOpen))
                (economy, observedMode, observedPhase) = await ReadEconomyAsync(shopFrame, imgWidth, imgHeight, connection, runRevision, captureRevision, forceFundsRead, rawItems, purchaseOnly: catchingUp, idleShelf: trackedShelf != null);
            if (forceFundsRead)
                AppLogger.Info("ShopPurchase", $"Funds read: queue={queuedMs} ms, capture={captureMs} ms, shopOcr={shopMs} ms, hud={elapsed.ElapsedMilliseconds - stageStart} ms, shelfCheck={shelfCheckMs} ms");
            // Opening and closing the enemy panel hides the shop for several capture ticks.
            // Keep the last comparable offers and balance until the next gameplay frame.
            bool shopOccluded = observedEnemyFrame || awaitingEnemyPanel && !shopOpenThisScan;
            if (shopOccluded || spectating)
            {
                lock (_runLock)
                {
                    if (runRevision != _runRevision || _pauseBanScreenDetection || !IsCurrentCapture(connection, captureRevision)) return;
                    _purchases.PauseForEnemyPanel();
                }
            }
            else if (automaticPurchases && !HasPassiveRoster && PurchaseTargets is { } targets)
            {
                var names = targets();
                if (economy is { Money: null } && shopOpenThisScan && EconomyReader != null)
                {
                    bool refresh;
                    lock (_runLock) refresh = _purchases.IsRefresh(rawItems, economy, imgWidth, imgHeight);
                    if (refresh && Pixels() is { } wallet && await EconomyReader.ReadRefreshMoneyAsync(wallet) is int money)
                        economy = economy with { Money = money };
                }
                (byte[] Frame, ShopItem Card, double Pitch)? priceProbe;
                lock (_runLock) priceProbe = PassiveRoster == null && _shopReader.IsShopOpen ? _purchases.PriceToVerify(rawItems, economy) : null;
                int price = priceProbe is { } offer ? await _shopReader.ReadOfferPriceAsync(offer.Frame, offer.Card, offer.Pitch) : 0;
                IReadOnlyList<string> purchased;
                bool confirm;
                ShopEconomy? purchaseEconomy;
                lock (_runLock)
                {
                    if (runRevision != _runRevision || _pauseBanScreenDetection || !IsCurrentCapture(connection, captureRevision)) return;
                    if (PassiveRoster != null) return;
                    if (priceProbe is { } checkedOffer) checkedOffer.Card.Price = price;
                    if (economy is not null && (economy.Mode != null || _purchaseEconomy?.Mode == null || economy.Round != _purchaseEconomy.Round))
                    {
                        _purchaseEconomy = economy;
                        _purchaseEconomyRun = runRevision;
                    }
                    purchased = _purchases.Observe(screenshot, rawItems, _shopReader.IsShopOpen, economy ?? _purchaseEconomy, names,
                        frameTick, freshFunds: economy is not null, capturedAt: CapturedAt(frameTick),
                        attemptedFunds: forceFundsRead);
                    confirm = economy is not null && _purchases.NeedsConfirmation && rawItems.Count > 0 && EconomyReader is not null;
                    purchaseEconomy = _purchaseEconomy;
                }
                var bufferedCheck = confirm ? PeekShopConfirmation(captureRevision, runRevision, frameTick) : null;
                var historical = catchingUp || bufferedShop != null && CaptureTick() - frameTick > InteractiveShopFrameAgeMs;
                if (historical && bufferedCheck == null) confirm = false;
                long? purchaseCheck = null;
                if (confirm || purchased.Count > 0)
                {
                    purchaseCheck = samples.Begin("商店购买核对", purchaseEconomy?.Round, includeRecent: true);
                    samples.Step(purchaseCheck.Value, $"槽位变化 · 余额 {purchaseEconomy?.Money}", screenshot);
                }
                if (confirm)
                {
                    var confirmationTime = Stopwatch.StartNew();
                    if (bufferedCheck == null)
                    {
                        long wait = frameTick + PurchaseFrameEvidence.MinimumSpanMs - CaptureTick();
                        if (wait > 0) await Task.Delay((int)wait);
                        if (!IsCurrentCapture(connection, captureRevision) || RunRevision != runRevision || _pauseBanScreenDetection) return;
                        bufferedCheck = PeekShopConfirmation(captureRevision, runRevision, frameTick);
                        if (bufferedCheck == null && bufferedShop != null && CaptureTick() - frameTick > InteractiveShopFrameAgeMs)
                            return;
                    }
                    if (HasPassiveRoster) return;
                    var confirmation = bufferedCheck?.Bytes ?? _captureScreen();
                    long checkTick = bufferedCheck?.Tick ?? CaptureTick();
                    if (PassiveSpectating || confirmation != null && BmpPixels.TryRead(ImageBytes.ToBmp(confirmation)) is { } check &&
                        BoardRecognizer.BoardControls(check).Spectating) return;
                    var recheckCaptureMs = confirmationTime.ElapsedMilliseconds;
                    long? recheckHudMs = null;
                    bool sameShop = false;
                    if (confirmation != null && checkTick - frameTick >= PurchaseFrameEvidence.MinimumSpanMs &&
                        !screenshot.AsSpan().SequenceEqual(confirmation) &&
                        ImageBytes.GetDimensions(confirmation) == (imgWidth, imgHeight)
                        && IsCurrentCapture(connection, captureRevision))
                    {
                        if (bufferedCheck == null)
                            sameShop = await _shopReader.IsSameOpenShopAsync(screenshot, confirmation, rawItems);
                        else
                        {
                            var bmp = ImageBytes.ToBmp(confirmation);
                            var named = trackedShelf == null ? pixels : _namedShelf?.Pixels;
                            if (named != null && BmpPixels.TryRead(bmp) is { } checkPixels)
                            {
                                if (!historical || _shopReader.CompareOpenShelf(named, checkPixels, rawItems)?.Count == rawItems.Count)
                                    sameShop = await _shopReader.VerifyNamedShelfAsync(named, checkPixels, rawItems);
                            }
                            if (!sameShop)
                            {
                                _shopCheckReader.Theme = _shopReader.Theme;
                                var verified = await _shopCheckReader.ReadFreshAsync(BmpPixels.TryRead(bmp)!, _shopNames, checkTick);
                                sameShop = _shopCheckReader.IsShopOpen && verified.Count == rawItems.Count &&
                                    verified.Zip(rawItems).All(pair => ShopPurchaseDetector.SameNamedSlot(pair.First, pair.Second));
                            }
                        }
                    }
                    bool fundsDue;
                    lock (_runLock) fundsDue = _purchases.CanRecheckFunds(frameTick, checkTick) ||
                        _purchases.NeedsFundsRead(rawItems, true, checkTick);
                    if (sameShop && fundsDue && confirmation != null)
                    {
                        var hudStart = confirmationTime.ElapsedMilliseconds;
                        var freshEconomy = await EconomyReader!.ReadPurchaseAsync(ImageBytes.ToBmp(confirmation), imgWidth, imgHeight, purchaseEconomy!);
                        recheckHudMs = confirmationTime.ElapsedMilliseconds - hudStart;
                        lock (_runLock)
                        {
                            if (runRevision != _runRevision || _pauseBanScreenDetection || !IsCurrentCapture(connection, captureRevision)) return;
                            if (bufferedCheck == null || freshEconomy.IsPreparation && freshEconomy.Round == purchaseEconomy!.Round &&
                                freshEconomy.Mode == purchaseEconomy.Mode && freshEconomy.Money == purchaseEconomy.Money)
                            {
                                _purchaseEconomy = freshEconomy;
                                _purchaseEconomyRun = runRevision;
                                purchased = _purchases.Observe(confirmation, rawItems, true, freshEconomy, names, checkTick,
                                    capturedAt: CapturedAt(checkTick));
                                if (bufferedCheck != null && purchased.Count > 0)
                                {
                                    _lastShopTick = bufferedCheck.Tick;
                                    _lastShopMoney = bufferedCheck.Money;
                                    _shopFrames.RemoveAll(f => f.Tick <= _lastShopTick);
                                }
                            }
                        }
                    }
                    samples.Step(purchaseCheck!.Value, $"二次核对 · {(purchased.Count == 0 ? "未确认购买" : string.Join("、", purchased))}", confirmation);
                    AppLogger.Info("ShopPurchase", $"Lightweight recheck: confirmed={purchased.Count > 0}, elapsed={confirmationTime.ElapsedMilliseconds} ms, capture={recheckCaptureMs} ms, hud={recheckHudMs} ms, source={(bufferedCheck == null ? "live" : "buffer")}");
                }
                if (purchased.Count > 0)
                {
                    lock (_runLock)
                    {
                        if (runRevision!=_runRevision || !IsCurrentCapture(connection,captureRevision)) return;
                        purchased = RecordVisualPurchases(purchased, _purchases.Confirmed, purchaseEconomy?.Round);
                    }
                    if (purchased.Count > 0)
                    {
                        samples.Step(purchaseCheck!.Value, "已确认购买 " + string.Join("、", purchased));
                        PurchasesDetected?.Invoke(purchased, captureRevision, runRevision);
                    }
                }
            }
            if (!AutoRecognitionEnabled || !IsCurrentCapture(connection, captureRevision)) return;
            if (catchingUp) return;
            bool boardRecoveredForStatus = false;
            if (!deferred && !observedEnemyFrame && boardMatch is null && RunRevision == runRevision)
            {
                BoardMatch? recovered = null;
                byte[]? windowFrame = null;
                bool windowSpectating = false;
                if (!uncovered)
                    (recovered, windowFrame, windowSpectating) = await ReadWindowBoardAsync(connection, captureRevision, runRevision);
                if (!IsCurrentCapture(connection, captureRevision) || RunRevision != runRevision) return;
                bool allowMiss = recovered == null && CurrentBoard is { Side: null, OverlayProjection: null } && !shopOccluded &&
                    !ReviewBossBoard(CurrentEconomy) && !IsBoardPanel(screenshot, preview);
                ObserveBoard(recovered, connection, captureRevision, runRevision, allowMiss,
                    spectating || windowSpectating);
                if (windowFrame != null && recovered != null)
                    RestoreBoardMarkers(markerBoard, windowFrame, connection, captureRevision, runRevision);
                boardRecoveredForStatus = recovered != null;
            }
            if (PlacementOverlayPaused && !confirmingEnemyPanel && !observedEnemyFrame &&
                (boardMatch is not null || shopOpenThisScan) && preview is { } main && main.Layout.Title.IsEmpty && main.Layout.Button.HasValue)
                ResumePlacementOverlay(manualVersion);
            bool readClosedHud = !observedEnemyFrame && RoundEnemyReader != null && boardMatch != null &&
                !shopOpenThisScan && rawItems.Count == 0;
            if (!passiveFunds && readClosedHud)
                (economy, observedMode, observedPhase) = await ReadEconomyAsync(screenshot, imgWidth, imgHeight, connection, runRevision, captureRevision, false, rawItems, hudOnly: true);
            if (checkRearm)
                await CheckRearmAsync(screenshot, imgWidth, imgHeight, connection, captureRevision, runRevision,
                    CurrentBoard != null || shopOpenThisScan || CurrentEconomy?.IsPreparation == true);
            bool fieldSettled;
            var boardEvidence = FrameArbitration(spectating).Board;
            bool visualRoster = boardEvidence.Needs(FrameEvidence.VisualRoster);
            bool fieldReadForStatus = boardEvidence.Needs(FrameEvidence.PassiveRoster);
            lock (_runLock)
            {
                if (boardMatch is not null && LiveFieldReader.IsDragging(pixels!))
                {
                    _lastFieldDrag = frameTick;
                    _liveState?.CancelShelfConfirmation();
                }
                fieldSettled = _lastFieldDrag is not long drag || frameTick - drag >= 180;
            }
            if (!AutoRecognitionEnabled) return;
            var liveHud = CurrentEconomy;
            var fieldWallet = passiveFunds ? liveHud : economy;
            if (visualRoster && AutomaticLiveField && fieldSettled && !shopOccluded && LiveReader is not null && boardMatch is not null && IsCurrentCapture(connection, captureRevision) &&
                liveHud is { Round: int fieldRound, IsPreparation: true } fieldHud)
            {
                bool needsBalance;
                lock (_runLock) needsBalance = _liveState?.NeedsBalance(rawItems) ?? true;
                if (!passiveFunds && fieldWallet == null && needsBalance && shopOpenThisScan && EconomyReader != null)
                    fieldWallet = fieldHud with { Money = await EconomyReader.ReadMoneyAsync(screenshot,imgWidth,imgHeight) };
                fieldReadForStatus = await ObserveAutomaticFieldAsync(screenshot, pixels!, boardMatch, fieldRound, rawItems, fieldWallet,
                    shopOpenThisScan, frameTick, runRevision, connection, captureRevision, fieldHud.Mode, observedMode != null, uncovered, observedPhase);
            }
            else if (visualRoster && !spectating && fieldSettled && !shopOccluded && LiveReader != null && pixels != null &&
                shopOpenThisScan && fieldWallet != null && liveHud is { IsPreparation: true, Round: int shopRound })
            {
                bool updated = false;
                var previousRoster = LiveRoster;
                lock (_runLock)
                {
                    if (runRevision == _runRevision && IsCurrentCapture(connection,captureRevision))
                    {
                        _liveState ??= new(FieldTiers);
                        _liveState.Shop(pixels,rawItems,fieldWallet,true,frameTick);
                        updated = _automaticLiveField && _liveState.PublishPurchases(shopRound);
                    }
                }
                if (updated)
                {
                    RecordFieldPurchases(previousRoster, LiveRoster, screenshot, fieldWallet.Money);
                    LiveFieldChanged?.Invoke();
                }
            }
            else if (!spectating && !shopOccluded && !shopOpenThisScan)
                lock (_runLock) _liveState?.HideShop(frameTick);
            var prepForStatus = !observedEnemyFrame && !shopOccluded && liveHud?.IsPreparation == true;
            ObservePassiveCover(DesktopWindowAt, connection,captureRevision,new(imgWidth,imgHeight),frameTick,
                prepForStatus && boardMatch == null && !boardRecoveredForStatus,
                prepForStatus && AutomaticLiveField && !fieldReadForStatus);
            if (!AutoRecognitionEnabled) return;
            if (shopOpenThisScan || _shopReader.Upgrade != null)
                await ReadTerminalLevelAsync(screenshot, imgWidth, imgHeight, connection, runRevision, captureRevision);
            if (connection is { IsAdb: false } && DesktopDialogEpoch != dialogEpoch) return;
            if (!AutoRecognitionEnabled) return;
            bool checkPanel;
            lock (_runLock) checkPanel = !observedEnemyFrame && RoundEnemyReader is not null && NeedsEnemyPanel;
            if (checkPanel && (boardMatch is not null || CurrentEconomy?.IsPreparation == true
                || shopOpenThisScan || ProbeRoundEnemyPanel(screenshot)))
            {
                // Funds-only reads can still carry a previous frame's round and phase.
                var roundHud = forceFundsRead ? null : economy;
                if (!passiveFunds && !readClosedHud && !shopOpenThisScan && rawItems.Count == 0)
                    (roundHud, _, _) = await ReadEconomyAsync(screenshot, imgWidth, imgHeight, connection, runRevision, captureRevision, false, rawItems, hudOnly: true);
                await ObserveRoundEnemiesAsync(screenshot, roundHud, boardMatch is not null || shopOpenThisScan, connection, runRevision, captureRevision, frameTick, preview);
                observedEnemyFrame = true;
            }
            if (boardMatch != null)
                RestoreBoardMarkers(markerBoard, screenshot, connection, captureRevision, runRevision, preview);
            noMatch = periodic && !spectating && !observedEnemyFrame && boardMatch == null && !boardRecoveredForStatus && !shopOpenThisScan;
            // A candidate board/theme and the startup information flow need another normal observation.
            if (hash.HasValue && ReferenceEquals(screenshot, sampledFrame) &&
                boardMatch?.Map.Id == CurrentBoard?.Map.Id && boardMatch?.Camera == CurrentBoard?.Camera &&
                (_themeCandidate == null || _themeConfirmations >= 2) &&
                !(checkStartup && (boardMatch != null || shopOpenThisScan)))
            {
                if (shopOpenThisScan) frameKey.Hash = 0;
                _checkedFrame = frameKey;
                _lastFullScanTick = frameTick;
            }
        }
        catch (Exception ex)
        {
            // Swallow unexpected errors (e.g. capture failure during window state change)
            // so the timer-driven async void method never propagates an unhandled exception.
            diagnosticStatus = "识别发生异常";
            diagnosticError = ex.ToString();
            AppLogger.RecognitionFailure("OcrScanner", "scan", diagnosticError);
        }
        finally
        {
            bool collect = false;
            lock (_runLock)
            {
                _sampleChangingShelf = false;
                if (!observedEnemyFrame && (_roundEnemyState.AwaitingPanel || _roundEnemyState.OpenedPanel.HasValue))
                    _roundEnemyState.PauseConfirmationClock(captureLost: diagnosticFrame is null || _pauseBanScreenDetection || _banScreenActive);
                _purchaseShopOpen = AutoRecognitionEnabled && !_runEnded && !Fusion.Battle && shopOpenThisScan && !_pauseBanScreenDetection && IsCurrentCapture(connection, captureRevision);
                long now = CaptureTick();
                if (noMatch && runRevision == _runRevision && IsCurrentCapture(connection, captureRevision) &&
                    AutoRecognitionEnabled && !_runEnded && !_pauseBanScreenDetection && !_banScreenActive &&
                    Fusion.View == ViewOwnership.Unknown && _board.Current == null && !_purchaseShopOpen &&
                    _manualField == 0 && !_roundEnemyState.ManualPending && !_roundEnemyState.AwaitingPanel &&
                    !_roundEnemyState.OpenedPanel.HasValue && _roundEnemyState.ReturnWatch == null)
                {
                    if (_idleNoMatchScans == 0) _idleNoMatchSince = now;
                    _idleNoMatchScans = Math.Min(8, _idleNoMatchScans + 1);
                }
                else _idleNoMatchScans = 0;
                bool idle = !validFrame && _lastValidFrameTick is long last && now - last >= IdleCleanupMs;
                bool idleHeap = _idleNoMatchScans >= 4 && now - _idleNoMatchSince >= IdleCleanupMs &&
                    GC.GetTotalMemory(false) > 256L * 1024 * 1024;
                if (idle || idleHeap || (validFrame && _lastValidShopOpen && !_purchaseShopOpen))
                {
                    _shopFrames.Clear();
                    _namedShelf = null;
                    if (idle) _lastValidFrameTick = null;
                    if (_lastHeapCollectionTick is not long previous || now - previous >= IdleCleanupMs)
                    {
                        _lastHeapCollectionTick = now;
                        collect = true;
                    }
                }
                if (validFrame || idle) _lastValidShopOpen = _purchaseShopOpen;
                UpdateScanInterval();
                // Leave the capture timer running. After an overrun, give ordinary OCR a
                // quiet interval instead of consuming the next tick immediately.
                _nextSteadyShopScan = !_disposed && _purchaseShopOpen && runRevision == _runRevision && shopOcrMs > _scanTimer.Interval
                    ? now + Math.Min(500, shopOcrMs / 2) : 0;
            }
            if (!_purchaseShopOpen) InvalidateShopLayout();
            if (collect)
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            }
            if (diagnosticFrame is not null && !PassiveSpectating && IsCurrentCapture(connection, captureRevision))
                RecognitionDiagnostics.Record(capturedAt, connection?.IsAdb == true ? "ADB 商店识别" : "桌面商店识别", diagnosticFrame,
                    new { Status = diagnosticStatus, CaptureRevision = captureRevision, ElapsedMs = elapsed.Elapsed.TotalMilliseconds,
                        Theme = _shopReader.Theme.ToString(), Items = diagnosticItems, RawText = rawText,
                        Economy = VisualEconomy, TerminalLevel = _terminalTracker.Level, Error = diagnosticError });
            lock (_runLock)
            {
                Interlocked.Exchange(ref _scanning, 0);
                TryWakeShop();
                if (!_disposed && _manualField == 0 && NeedsShopCatchUp() &&
                    (_shopFrames[0].DuringManual || _scanTimer.Enabled))
                    _ = Task.Run(() => ScanAsync(periodic: true));
            }
        }
    }

    // Called under _runLock. Equipment has no representation in the passive roster.
    internal IReadOnlyList<string> RecordVisualPurchases(IReadOnlyList<string> names, IReadOnlyList<ShopPurchase> cards, int? round)
    {
        if (PassiveRoster != null)
        {
            var equipment = names.Zip(cards).Where(pair => !FieldTiers.ContainsKey(pair.First)).ToArray();
            if (equipment.Length == 0) return [];
            names = equipment.Select(pair => pair.First).ToArray();
            cards = equipment.Select(pair => pair.Second).ToArray();
        }
        LastPurchase = (cards[0].OfferedAt, round, cards);
        (_liveState ??= new(FieldTiers)).RecordConfirmedPurchases(names);
        return names;
    }

    private static void RecordFieldPurchases(LiveRoster before, LiveRoster after, byte[] screenshot, int? money)
    {
        int previousCount = before.Round == after.Round ? before.Bought.Count : 0;
        if (after.Bought.Count <= previousCount) return;
        var names = string.Join("、", after.Bought.Skip(previousCount));
        var history = RecognitionDiagnostics.Samples;
        var id = history.Begin("实况购入 · " + names, after.Round, includeRecent: true, game: after.Observations.LastOrDefault()?.Game);
        history.Step(id, $"购入 {names} · 余额 {money}", screenshot);
    }

    private bool IsCurrentCapture(GameConnectionService? connection, long captureRevision)
        => ReferenceEquals(connection, _getConnection?.Invoke()) && (connection?.CaptureRevision ?? 0) == captureRevision;

    private async Task ReadRegulationLevelAsync(byte[] screenshot, int width, int height,
        GameConnectionService? connection, int revision, long captureRevision)
    {
        bool confirmed;
        lock (_runLock)
        {
            if (revision != _runRevision || !Arbitration.Economy.Needs(FrameEvidence.RegulationLevel) || DateTime.UtcNow < _nextRegulationRead) return;
            confirmed = _regulationLevel.HasValue;
            if (confirmed) _nextRegulationRead = DateTime.UtcNow.AddSeconds(3);
        }
        if (confirmed)
        {
            // A manual enemy read can temporarily replace the displayed difficulty.
            RegulationLevelChanged?.Invoke();
            return;
        }
        var level = await _regulationReader.ReadAsync(screenshot, width, height);
        lock (_runLock)
        {
            if (revision != _runRevision || !Arbitration.Economy.Needs(FrameEvidence.RegulationLevel) || _pauseBanScreenDetection
                || !IsCurrentCapture(connection, captureRevision)) return;
            _nextRegulationRead = DateTime.UtcNow.AddSeconds(3);
            if (level is null) return;
            _regulationLevel = level;
        }
        RegulationLevelChanged?.Invoke();
    }

    private void ReadGameTheme(byte[] screenshot, bool periodic, long tick, int run)
    {
        if (!AutomaticGameTheme || ThemeDetector is null)
        {
            _themeCandidate = null;
            _themeConfirmations = 0;
            return;
        }
        DualSourceFusion fusion;
        lock (_runLock) fusion = Fusion;
        var context = (run, fusion.MatchGeneration);
        if (_themeContext != context || _themeConfirmations >= 2 && _themeCandidate != _shopReader.Theme)
        {
            _themeContext = context;
            _themeCandidate = null;
            _themeConfirmations = 0;
        }
        if (periodic && fusion.ShopSize > 0 && _themeConfirmations >= 2 && tick < _nextThemeRead) return;
        var detected = ThemeDetector.Detect(screenshot);
        if (detected != _themeCandidate)
        {
            _themeCandidate = detected;
            _themeConfirmations = 1;
        }
        else if (_themeConfirmations < 2) _themeConfirmations++;
        if (!AutomaticGameTheme || detected is not { } theme || _themeConfirmations < 2) return;
        _nextThemeRead = tick + 5000;
        if (theme == _shopReader.Theme) return;
        _shopReader.Theme = theme;
        lock (_runLock) _nextTerminalRead = DateTime.MinValue;
        AppLogger.Info("Theme", $"Detected game theme {theme}");
        GameThemeDetected?.Invoke(theme);
    }

    private async Task ReadTerminalLevelAsync(byte[] screenshot, int width, int height,
        GameConnectionService? connection, int runRevision, long captureRevision)
    {
        if (TerminalReader is null) return;
        int terminalEpoch;
        bool Current() => !_disposed && !_runEnded && AutoRecognitionEnabled && !_pauseBanScreenDetection &&
            !_banScreenActive && runRevision == _runRevision && terminalEpoch == _terminalEpoch &&
            IsCurrentCapture(connection, captureRevision) && Arbitration.Economy.Needs(FrameEvidence.TerminalLevel);
        lock (_runLock)
        {
            terminalEpoch = _terminalEpoch;
            if (DateTime.UtcNow < _nextTerminalRead || !Current()) return;
        }
        var level = await TerminalReader.ReadAsync(screenshot, width, height, ThemeProvider?.Invoke() ?? _shopReader.Theme, _shopReader.Upgrade);
        int confirmed;
        lock (_runLock)
        {
            if (!Current()) return;
            // Not visible (battle, menus): look again a little later. Confirming a change reads again soon.
            _nextTerminalRead = DateTime.UtcNow + (level is null ? TerminalReadInterval * 2 : TerminalReadInterval);
            if (level is not null && (level != _terminalTracker.Level || _terminalTracker.IsRestored))
                _nextTerminalRead = DateTime.UtcNow + TimeSpan.FromSeconds(1);
            if (!TryConfirmTerminalLevel(level, out confirmed)) return;
        }
        PublishTerminalLevel(confirmed);
    }

    private async Task<(ShopEconomy? Value, string? ObservedMode, bool ObservedPhase)> ReadEconomyAsync(byte[] screenshot, int width, int height, GameConnectionService? connection, int revision, long captureRevision, bool forceFundsRead, IReadOnlyList<ShopItem> cards, bool hudOnly = false, bool purchaseOnly = false, bool idleShelf = false)
    {
        if (EconomyReader is null) return default;
        bool reuseIdleFunds, verifyScene;
        ShopEconomy? previous;
        lock (_runLock)
        {
            bool calibrationDue = EconomyUtcNow() >= _nextEconomyRead;
            if (revision != _runRevision || !forceFundsRead && (!calibrationDue || purchaseOnly)) return default;
            bool sameRun = _purchaseEconomyRun == revision;
            var known = sameRun ? _purchaseEconomy : null;
            bool anchored = known is { IsPreparation: true, Round: not null, Mode: { } mode } &&
                EconomyReader.HasPurchaseHeader(width, height, mode);
            bool sameShelf = _purchases.CanReuseHudLayout(cards, width, height);
            previous = forceFundsRead && (anchored || (!calibrationDue || purchaseOnly) && sameShelf) ? known : null;
            verifyScene = anchored || purchaseOnly && _purchases.NeedsConfirmation;
            if (purchaseOnly && previous is null && known is { IsPreparation: true, Round: not null, Mode: not null })
            {
                previous = known;
                verifyScene = true;
            }
            reuseIdleFunds = idleShelf && !forceFundsRead && !_purchases.HasPendingPurchase && !_purchases.NeedsConfirmation &&
                (!_automaticPurchaseTracking || sameRun && _purchases.HasStableOffer && sameShelf);
        }
        // Always prove the round, phase and mode from the candidate frame before reading its balance.
        var read = previous is not null && verifyScene
            ? await EconomyReader.ReadPurchaseAsync(screenshot, width, height, previous)
            : previous is not null ? previous with { Money = await EconomyReader.ReadWalletAsync(screenshot, width, height, previous.Round, previous.Mode, false) }
            : hudOnly ? await EconomyReader.ReadPreparationAsync(screenshot, width, height)
            : await EconomyReader.ReadAsync(screenshot, width, height, reuseIdleFunds, _shopReader.Upgrade);
        bool fullHud = previous is null;
        if (!purchaseOnly && previous is not null && read.IsPreparation && read.Round is not null && read.Mode is not null &&
            (read.Round != previous.Round || read.Mode != previous.Mode))
        {
            read = await EconomyReader.ReadAsync(screenshot, width, height, false, _shopReader.Upgrade);
            fullHud = true;
        }
        // A closed shop has no prices. Do not treat a false OCR round outside preparation as a new round.
        if (hudOnly && !read.IsPreparation) read = read with { Round = null, Mode = null };
        if (purchaseOnly) return (read, null, fullHud || verifyScene);
        var result = PublishEconomyReading(read, connection, revision, captureRevision, fullHud, idleShelf: reuseIdleFunds);
        return (result, fullHud ? result?.Mode : null, result != null && (fullHud || verifyScene));
    }

    internal ShopEconomy? PublishEconomyReading(ShopEconomy read, GameConnectionService? connection,
        int revision, long captureRevision, bool fullHud, bool confirmRound = false, bool idleShelf = false)
    {
        ShopEconomy? current;
        bool changed;
        lock (_runLock)
        {
            if (_disposed || revision != _runRevision || _pauseBanScreenDetection
                || !IsCurrentCapture(connection, captureRevision)) return null;
            if (fullHud)
            {
                var interval = EconomyReadInterval;
                if (idleShelf && read is { IsPreparation: true, Money: not null, Round: not null, Mode: not null } &&
                    _economy.Current is { IsPreparation: true } last && read.Round == last.Round &&
                    read.Mode == last.Mode && read.Money == last.Money && EconomyReader!.WalletRemainingMs is > 0 and var remaining)
                    interval = TimeSpan.FromMilliseconds(Math.Min(6000, remaining));
                _nextEconomyRead = EconomyUtcNow() + interval;
            }
            var fusion = Fusion;
            var previous = _economy.Current;
            if (!_economy.Observe(read, confirmRound)) return read;
            current = fusion.Merge(_economy.Current);
            changed = fusion.Round == null || current != fusion.Merge(previous);
        }
        VisualEconomyChanged?.Invoke();
        if (changed)
        {
            AppLogger.Info("Economy", $"{current}");
            EconomyChanged?.Invoke(current);
        }
        return read;
    }

    /// <summary>New game (opening information recorded): forget the last game's HUD values.</summary>
    public void ResetEconomy() => ResetEconomy(null);

    private void ResetEconomy(PassiveMatchSnapshot? opening)
    {
        bool hadBoard, hadLevel;
        lock (_runLock)
        {
            if (opening != null)
            {
                // EndRun already advanced the revision. Preserve the new opening and its following deltas.
                var next = DualSourceFusion.Read(opening, _runRevision, CaptureRevision);
                if (!_runEnded || next.Round?.Phase == null || next.Ended || next.MatchGeneration <= _endedGeneration) return;
            }
            else _lastRunReset = ++_runRevision;
            _closeProbe.Reset();
            _runEnded = false;
            WakeFromIdle();
            hadLevel = _regulationLevel.HasValue;
            _regulationLevel = null;
            _nextRegulationRead = DateTime.MinValue;
            _mapRetry = null;
            _staticBoard = null;
            hadBoard = _board.Current != null || _boardView != null || _manualBoardView != null;
            _manualBoardView = null;
            _boardView = null;
            _board.Reset();
            _nextWindowBoardRead = 0;
            _windowBoardRetryMs = 0;
            _windowBoardStatus = null;
            _shopFrames.Clear();
            _lastShopMoney = [];
            _lastObservedBalance = [];
            _nextSteadyShopScan = 0;
            _fastPurchaseUntil = 0;
            _lastFieldDrag = null;
            ScanSamples.ClearRecent();
            _economy.Reset();
            _liveState?.Clear();
            _otherViewState = null;
            _reviewBoard = _observedBoard = null;
            _lastPersonalEvidence = null;
            _reviewNames = null;
            _fieldGame = Guid.NewGuid();
            _fieldObservations = [];
            _roundEnemyState.Reset();
            if (!AutoRecognitionEnabled || opening != null) UpdateScanInterval();
            _bufferedPanel = null;
            _purchases.Reset("economy-reset");
            _purchaseEconomy = null;
            _namedShelf = null;
            EconomyReader?.ResetPurchaseCache();
            _nextEconomyRead = DateTime.MinValue;
        }
        RefreshPassiveContext();
        if (hadLevel) RegulationLevelChanged?.Invoke();
        if (hadBoard) BoardChanged?.Invoke(null);
        LiveFieldChanged?.Invoke();
        VisualEconomyChanged?.Invoke();
        EconomyChanged?.Invoke(null);
        RoundEnemiesChanged?.Invoke();
    }

    // The information-page return already rechecks the run and capture after recognition.
    private void ObserveBoard(BoardMatch match) => ObserveBoard(match, _lastConnection, _lastCaptureRevision, RunRevision);

    private static byte[] BoardScene(BmpPixels pixels)
    {
        // Compare the board itself, excluding the HUD, bench and shop. Idle motion
        // should not reset discovery on every frame the way a full-screen hash does.
        var scene = new byte[32 * 14];
        for (int y = 0; y < 14; y++)
            for (int x = 0; x < 32; x++)
                scene[y * 32 + x] = (byte)pixels.Gray((2 * x + 1) * pixels.Width / 64, (y + 3) * pixels.Height / 24);
        return scene;
    }

    private BoardMatch? ScanBoard(BmpPixels pixels, int run, long tick, bool periodic, out bool deferred)
    {
        deferred = false;
        BoardRecognizer? reader;
        RecognitionDecision board;
        lock (_runLock)
        {
            reader = BoardRecognizer;
            board = Arbitration.Board;
        }
        if (reader == null || !board.Needs(FrameEvidence.ProjectBoard)) return null;
        if (!board.Needs(FrameEvidence.SearchMap))
        {
            StaticBoard? previous;
            bool review;
            long generation;
            lock (_runLock)
            {
                review = ReviewBossBoard(EffectiveEconomy);
                var fusion = Fusion;
                generation = periodic && fusion.ShopSize > 0 ? fusion.MatchGeneration : 0;
                previous = _board.Current != null ? _staticBoard : null;
            }
            // The sparse BoardScene used for map discovery can miss a small camera movement.
            bool cache = generation > 0 && !LiveFieldReader.IsDragging(pixels);
            if (cache && previous != null && previous.Run == run && previous.Reader == reader &&
                previous.Review == review && pixels.SameRegion(previous.Pixels, 0, 0, pixels.Width, pixels.Height))
                return previous.Match;
            var known = reader.Recognize(pixels, out _, review);
            lock (_runLock)
            {
                _staticBoard = cache && known != null && run == _runRevision && reader == BoardRecognizer &&
                    Fusion.MatchGeneration == generation && Fusion.ShopSize > 0
                    ? new(run, reader, review, pixels, known) : null;
            }
            return known;
        }

        var scene = BoardScene(pixels);
        int misses = 0;
        lock (_runLock)
        {
            if (periodic && _mapRetry is { } last && last.Run == run && last.Width == pixels.Width &&
                last.Height == pixels.Height && LiveFieldState.Difference(scene, last.Scene) < 12)
            {
                if (tick < last.Next)
                {
                    deferred = true;
                    return null;
                }
                misses = last.Misses;
            }
        }
        var match = RecognizeBoard(pixels);
        lock (_runLock)
        {
            if (run == _runRevision && reader == BoardRecognizer)
                _mapRetry = match == null
                    ? (run, pixels.Width, pixels.Height, misses + 1,
                        tick + (misses switch { < 2 => 0, 2 => 1500, 3 => 3000, _ => 5000 }), scene)
                    : null;
        }
        return match;
    }

    private bool ReviewBossBoard(ShopEconomy? hud)
    {
        lock (_runLock)
            return Fusion.Round?.Phase is 6 or 101 or 104 || hud?.Round is int number &&
                (RoundEnemyReader?.IsBossRound(hud.Mode, number) == true || hud.Mode == null && number >= 14);
    }

    // Combat sleeps the board scanner. Keep the last confirmed personal side from
    // preparation, scoped to the same source, match, map and round.
    private (int Run, long Capture, long Match, string Map, int Round, BoardSide Side)? _personalSide;

    private void RememberBoardSide(BoardMatch match)
    {
        if (match.Side is { } side && Fusion is { Round: { } stage, View: ViewOwnership.Own } source &&
            source.MapId == match.Map.Id)
            _personalSide = (_runRevision, CaptureRevision, source.MatchGeneration, match.Map.Id, stage.Round, side);
    }

    public BoardSide? ReadBossSide(PassiveMatchSnapshot snapshot)
    {
        lock (_runLock)
            return _personalSide is { } seen && seen.Run == _runRevision && seen.Capture == CaptureRevision &&
                snapshot.RunRevision == seen.Run && snapshot.CaptureRevision == seen.Capture &&
                snapshot.ViewOwnership == ViewOwnership.Own && snapshot.MatchGeneration == seen.Match &&
                snapshot.MapId == seen.Map && snapshot.Round.Value?.Round == seen.Round ? seen.Side : null;
    }

    private BoardMatch? RecognizeBoard(BmpPixels pixels)
    {
        var reader = BoardRecognizer;
        return reader?.Recognize(pixels, out _, review: reader.KnownMap != null && ReviewBossBoard(CurrentEconomy));
    }

    private static bool IsBoardPanel(byte[] image, (Bitmap Frame, RoundEnemyReader.Layout Layout)? preview,
        (byte[] Image, RoundEnemyReader.Layout Layout)? lastPage = null)
    {
        using var stream = preview == null ? new MemoryStream(image) : null;
        using var decoded = stream == null ? null : new Bitmap(stream);
        var frame = preview?.Frame ?? decoded!;
        var layout = preview?.Layout ?? RoundEnemyReader.Inspect(frame, locateButton: false);
        return !layout.Title.IsEmpty || InformationControl(frame, true) != null ||
            lastPage is { } page && PanelInkVisible(ReadPanelPixels(page.Image), page.Layout, image, frame);
    }

    private void ObserveBoard(BoardMatch? match, GameConnectionService? connection, long capture, int run, bool allowMiss = false, bool spectating = false)
    {
        if (_mapSearch is null) return;
        BoardMatch? current;
        lock (_runLock)
        {
            if (_runEnded || _disposed || run != _runRevision || !IsCurrentCapture(connection, capture)) return;
            if (match != null && (_pauseBanScreenDetection || _banScreenActive)) return;
            if (match != null)
            {
                WakeFromIdle();
                _mapRetry = null;
            }
            var view = _manualBoardView ?? _passiveBoardView ?? _boardView;
            if (view == null)
            {
                // A manual view finishing after Follow has no discovery margin.
                if (match is { Margin: 0 } || !_board.Observe(match)) return;
                // A panned overlay alone cannot establish a map for roster reads or actions.
                if (_board.Current is { } confirmed && (confirmed.OverlayProjection == null || confirmed.FieldProjection != null))
                    _boardView = _mapSearch.ForMap(confirmed.Map);
            }
            else
            {
                if (match != null && match.Map.Id != view.KnownMap!.Id) return;
                if (match == null && !allowMiss)
                {
                    if (_board.Current == null) return;
                    _board.Reset();
                }
                else
                {
                    if (!spectating && match != null) RememberBoardSide(match);
                    if (!_board.ObserveView(match)) return;
                }
            }
            current = _board.Current;
        }
        AppLogger.Info("Board", current is null ? "Board lost"
            : $"Board {current.Map.Id} ({current.Camera}) score={current.Score:F1} margin={current.Margin:F1}");
        BoardChanged?.Invoke(current);
        RefreshPassiveMap();
    }

    private void PublishShopItems(IReadOnlyList<ShopItem> items, int? run = null)
    {
        lock (_runLock)
        {
            var action = PassiveShopPolicy.OnVisualPublish(Arbitration, run, _runRevision, _passiveShop);
            if (action == VisualPublishAction.Discard) return;
            if (action == VisualPublishAction.ClearPassiveAndPublish)
            {
                if (!SetPassiveShop(null, items.ToList())) return;
            }
            else
            {
                if (!_stabilizer.TryUpdate(items, out var stableItems)) return;
                _gameState.ShopItems = stableItems.ToList();
            }
        }
        GameStateUpdated?.Invoke(_gameState);
    }

    /// <summary>Width and height of a captured frame (BMP or PNG).</summary>
    private static (int Width, int Height) GetPngDimensions(byte[] image) => ImageBytes.GetDimensions(image);

    /// <summary>Successful manual recording also consumes this opening screen.</summary>
    public void MarkInformationRecorded()
    {
        _startupOpportunityConsumed = true;
        _informationState.MarkRecorded();
    }

    public bool TryStartNewRun(bool bansChanged) => _informationState.TryStartNewRun(bansChanged);

    // Sample the same fixed title as the OCR detector, independent of board animation.
    internal int[]? SampleBanTitle(BmpPixels pixels, int[]? previous = null)
    {
        int left = (int)(pixels.Width * _banTitle.XPercent), top = (int)(pixels.Height * _banTitle.YPercent);
        int width = (int)(pixels.Width * _banTitle.WidthPercent), height = (int)(pixels.Height * _banTitle.HeightPercent);
        int step = Math.Max(1, pixels.Height / 150);
        var colors = previous ?? new int[((width + step - 1) / step) * ((height + step - 1) / step)];
        int i = 0, difference = 0, changed = 0;
        for (int y = top; y < top + height; y += step)
            for (int x = left; x < left + width; x += step)
            {
                int color = pixels.Color(x, y);
                if (previous == null)
                {
                    colors[i++] = color;
                    continue;
                }
                int old = previous[i++];
                if (color == old) continue;
                int delta = Math.Abs((color >> 16) - (old >> 16)) +
                    Math.Abs((color >> 8 & 255) - (old >> 8 & 255)) + Math.Abs((color & 255) - (old & 255));
                if (delta >= 72 && ++changed >= 3) return null;
                difference += delta;
            }
        return difference <= colors.Length * 9 ? colors : null;
    }

    private bool ObserveBanScreen(bool opening)
    {
        if (opening)
        {
            WakeFromIdle();
            _startupOpportunityConsumed = true;
            _banScreenActive = true;
            _banScreenAbsentTicks = 0;
        }
        else if (_banScreenActive && ++_banScreenAbsentTicks >= BanLostThreshold)
        {
            _banScreenActive = false;
            BanScreenLost?.Invoke();
        }
        // Wait for this frame's board, shop and HUD before spending OCR on rearming.
        if (!opening && _informationState.IsConsumed) return true;
        if (_informationState.Observe(opening, false))
        {
            AppLogger.Info("BanScreen", "Validated opening info screen detected");
            WaitForMarkerBoard();
            BanScreenDetected?.Invoke();
        }
        return false;
    }

    private async Task CheckRearmAsync(byte[] screenshot, int width, int height, GameConnectionService? connection,
        long captureRevision, int run, bool gameplay)
    {
        var miss = _openingMiss;
        bool canRearm = gameplay || miss?.RearmMiss != true &&
            (await _informationDetector.IsGameplayAsync(screenshot, width, height) ||
             await _informationDetector.IsRunLobbyAsync(screenshot, width, height));
        if (_pauseBanScreenDetection || run != RunRevision || !IsCurrentCapture(connection, captureRevision)) return;
        if (miss != null) miss.RearmMiss = !canRearm;
        _informationState.Observe(false, canRearm);
        if (canRearm && !_informationState.IsConsumed)
            AppLogger.Info("BanScreen", "Confirmed gameplay or run lobby; next automatic opening armed");
    }

    public void Dispose()
    {
        lock (_runLock)
        {
            _disposed = true;
            _runRevision++;
            _scanTimer.Stop();
            _scanTimer.Dispose();
            _panelProbeTimer.Dispose();
            _shopFrameTimer.Dispose();
            _shopCloseTimer.Dispose();
            _shopFrames.Clear();
            _bufferedPanel = null;
        }
        LiveReader?.Dispose();
    }
}
