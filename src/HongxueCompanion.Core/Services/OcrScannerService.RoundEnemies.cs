using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services.PassiveCapture;
using System.Diagnostics;
using System.Drawing;

namespace HongxueCompanion.Core.Services;

public sealed record RoundEnemyInfo(int Round, IReadOnlyList<string> Names)
{
    public IReadOnlyDictionary<string, int> Counts { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<string> Bounties { get; init; } = [];
    public IReadOnlyDictionary<string, int> BountyCounts { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, string> BountyLanes { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<string> Leaders { get; init; } = [];
    public IReadOnlyList<string> RouteNames => Leaders.Count == 0 ? Names :
        [.. Names, .. Leaders.Where(name => !Names.Contains(name))];
    public int VisibleRows { get; init; }
    public int NamedVisibleRows { get; init; }
    public int ClippedRows { get; init; }
    public bool IsPartial { get; init; }
    public bool IsReading { get; init; }
    public string? Hint { get; init; }
    internal bool FromPreview { get; init; }
    internal bool HasCompleteList => !IsPartial && (FromPreview || Names.Count > 0 || Leaders.Count > 0);

    internal RoundEnemyInfo WithBounties(Dictionary<string, int> bounties)
    {
        if (bounties.Count == 0) return this;
        // Counts remains a name lookup for unambiguous enemies. Route enemies win collisions.
        var counts = new Dictionary<string, int>(Counts);
        foreach (var (name, count) in bounties)
            if (!Names.Contains(name) && !Leaders.Contains(name)) counts[name] = count;
        return this with { Bounties = [.. bounties.Keys], BountyCounts = bounties, Counts = counts };
    }

    public IEnumerable<(string Name, int Count, bool Bounty)> EnumerateEnemies()
    {
        foreach (var name in RouteNames) yield return (name, Counts.GetValueOrDefault(name), false);
        foreach (var name in Bounties)
        {
            if (!BountyCounts.TryGetValue(name, out int count) && !Names.Contains(name) && !Leaders.Contains(name))
                count = Counts.GetValueOrDefault(name);
            yield return (name, count, true);
        }
    }
}

public partial class OcrScannerService
{
    private readonly RoundEnemyState _roundEnemyState = new();
    private readonly System.Timers.Timer _panelProbeTimer = new(300);
    private bool _probeBusy;
    private sealed record BufferedPanel(byte[] Bytes, long FrameTick, int Round, int Run, GameConnectionService Connection, long Capture);
    private BufferedPanel? _bufferedPanel;
    public Func<byte[]?>? CaptureEnemyPanelFrame { get; init; }

    internal void ProbeBusyRound()
    {
        GameConnectionService connection;
        int run, round;
        long capture;
        lock (_runLock)
        {
            if (_disposed || !AutoRecognitionEnabled || _runEnded || _scanning == 0 || _probeBusy || _pauseBanScreenDetection || _banScreenActive ||
                EffectiveEconomy is not { IsPreparation: true, Round: int current } ||
                EconomyReader is null || RoundEnemyReader is null || CaptureEnemyPanelFrame is null ||
                _getConnection?.Invoke() is not { IsAdb: false } pc) return;
            round = current;
            run = _runRevision;
            connection = pc;
            capture = pc.CaptureRevision;
            if (_bufferedPanel is { } saved && saved.Run == run && saved.Round == round &&
                saved.Connection == connection && saved.Capture == capture) return;
            if (!NeedsEnemyPanel || !_roundEnemyState.NeedsPanelFrame(round)) return;
            _probeBusy = true;
        }
        try
        {
            var frameTick = Environment.TickCount64;
            var bytes = CaptureEnemyPanelFrame();
            if (bytes is null) return;
            lock (_runLock)
            {
                if (_disposed || _pauseBanScreenDetection || _banScreenActive || _runRevision != run ||
                    !IsCurrentCapture(connection, capture) || EffectiveEconomy is not { IsPreparation: true } hud ||
                    hud.Round != round || !NeedsEnemyPanel || !_roundEnemyState.NeedsPanelFrame(round) ||
                    _roundEnemyState.Info?.IsReading == true && frameTick < _roundEnemyState.ManualStartTick) return;
                _roundEnemyState.ManualOpen = null;
                _bufferedPanel = new(bytes, frameTick, round, run, connection, capture);
            }
            AppLogger.Info("RoundEnemy", $"round={round} probe-frame=saved");
        }
        finally { lock (_runLock) _probeBusy = false; }
    }

    private async Task ReadBufferedEnemyPanelAsync(BufferedPanel saved, byte[] live, int width, int height,
        GameConnectionService? connection, int revision, long captureRevision)
    {
        try
        {
            lock (_runLock)
            {
                if (!NeedsEnemyPanel || !ReferenceEquals(_bufferedPanel, saved) || saved.Run != revision || saved.Connection != connection ||
                    saved.Capture != captureRevision || EffectiveEconomy is not { IsPreparation: true } hud || hud.Round != saved.Round ||
                    !_roundEnemyState.NeedsPanelFrame(saved.Round)) return;
            }
            using var stream = new MemoryStream(saved.Bytes);
            using var frame = new Bitmap(stream);
            var layout = RoundEnemyReader.Inspect(frame, locateButton: false);
            if (layout.Title.IsEmpty) return;
            var savedHud = await EconomyReader!.ReadPreparationAsync(saved.Bytes, frame.Width, frame.Height);
            if (!savedHud.IsPreparation || savedHud.Round != saved.Round) return;
            var liveHud = await EconomyReader.ReadPreparationAsync(live, width, height);
            if (!liveHud.IsPreparation || liveHud.Round != saved.Round) return;
            await ObserveRoundEnemiesAsync(saved.Bytes, savedHud, false, connection, revision, captureRevision,
                saved.FrameTick, (frame, layout), buffered: true);
        }
        finally
        {
            lock (_runLock)
                if (ReferenceEquals(_bufferedPanel, saved)) _bufferedPanel = null;
        }
    }

    private DateTime _nextRoundEnemyProbe;
    // Read under _runLock. A manual recheck can follow dismissal of a complete preview.
    private bool NeedsEnemyPanel => Arbitration.Enemies.Needs(FrameEvidence.EnemyPanel);
    private volatile bool _automaticRoundEnemies;
    public bool AutomaticRoundEnemies
    {
        get => _automaticRoundEnemies;
        set { lock (_runLock) _automaticRoundEnemies = value; }
    }
    private RoundEnemyReader? _roundEnemyReader;
    public RoundEnemyReader? RoundEnemyReader { get => _roundEnemyReader; init => _roundEnemyReader = value; }
    internal Action<Guid, RecognitionSample> SaveRoundEnemySample { get; init; } = FieldFeedback.Save;
    internal Func<GameConnectionService, Point, Size, long, ClickResult> SendCapturedClick { get; init; } =
        static (connection, point, size, revision) => connection.ClickCapturedPoint(point, size.Width, size.Height, revision);
    internal Func<GameConnectionService, Point, Size, IntPtr> EnemyInputWindow { get; init; } = static (connection, point, size) =>
    {
        var game = connection.FindGameWindow();
        return game != IntPtr.Zero && User32.GetForegroundWindow() == game && !User32.IsIconic(game) &&
            connection.CanRetryCapturedPoint(point, size.Width, size.Height) ? game : IntPtr.Zero;
    };
    internal Func<GameConnectionService, Point, Size, long, int, bool> RoundEnemyScroll { get; init; } =
        static (connection, point, size, revision, pulses) => connection.ScrollEnemyPanel(point, size, revision, pulses);

    // The thumb travels one thumb height per viewport of content. Keep overlap between OCR reads.
    internal static int InitialWheelPulses(bool isAdb, int thumbHeight, int trackHeight) =>
        !isAdb && thumbHeight > 0 && thumbHeight * 1.6 >= trackHeight ? 2 : 1;

    internal static int NextWheelPulses(int pulses, int thumbHeight, int travel) =>
        travel <= 0 || thumbHeight <= 0 ? 1 : Math.Clamp((int)Math.Round(pulses * .45 * thumbHeight / travel), 1, 8);
    public event Action? RoundEnemiesChanged;
    private RoundEnemyInfo? _dismissedPreview;
    public RoundEnemyInfo? CurrentRoundEnemies
    {
        get { lock (_runLock) return CurrentRoundEnemiesLocked(Fusion); }
    }

    private RoundEnemyInfo? CurrentRoundEnemiesLocked(DualSourceFusion fusion)
    {
        var preview = fusion.Preview ?? RestoredRoundEnemiesLocked(fusion);
        if (preview != null && preview != _dismissedPreview) return preview;
        return fusion.Round != null && _roundEnemyState.Info?.Round != fusion.Round.Round ? null : _roundEnemyState.Info;
    }

    // Drafts are display-only. A manual panel read can still supply missing bounties.
    private RoundEnemyInfo? RestoredRoundEnemiesLocked(DualSourceFusion fusion)
    {
        if (_passiveSnapshot == null || fusion.View != ViewOwnership.Own || fusion.Round != null ||
            _economy.Current?.Round is not int round) return null;
        // Observe creates an empty placeholder before the first panel read.
        if (_roundEnemyState.Info is { } info && info.Round == round &&
            (info.IsReading || info.HasCompleteList || info.IsPartial || info.Hint != null)) return null;
        return _passiveSnapshot.KnownRounds.GetValueOrDefault(round) ??
            _passiveSnapshot.PlannedRounds.GetValueOrDefault(round);
    }

    private volatile bool _placementOverlayPaused;
    public bool PlacementOverlayPaused => ShowPlacementOverlay && _placementOverlayPaused;
    public event Action? PlacementOverlayPauseChanged;

    private void ResumePlacementOverlay(long version)
    {
        lock (_runLock)
        {
            if (!_placementOverlayPaused || version != _roundEnemyState.ManualVersion) return;
            _placementOverlayPaused = false;
        }
        if (ShowPlacementOverlay) PlacementOverlayPauseChanged?.Invoke();
    }

    private const string RoundPreparationHint = "请回到游戏整备阶段，等助手确认回合后再识别小怪。";

    public void ClearRoundEnemies(int round)
    {
        bool resume;
        lock (_runLock)
        {
            var fusion = Fusion;
            var preview = fusion.Preview ?? RestoredRoundEnemiesLocked(fusion);
            if (preview?.Round != round &&
                (_roundEnemyState.Info is not { IsReading: false } info || info.Round != round)) return;
            _dismissedPreview = preview;
            _roundEnemyState.ClearCurrent(round);
            LogSource("enemies", ref _lastEnemies, Arbitration.Enemies);
            UpdateScanInterval();
            _bufferedPanel = null;
            resume = PlacementOverlayPaused;
            _placementOverlayPaused = false;
        }
        RoundEnemiesChanged?.Invoke();
        if (resume) PlacementOverlayPauseChanged?.Invoke();
    }

    public async Task<string?> RequestRoundEnemyReadAsync()
    {
        WakeFromIdle();
        var connection = _getConnection?.Invoke();
        var game = connection?.FindGameWindow() ?? IntPtr.Zero;
        string? hint = connection is not null && !connection.IsAdb && game != IntPtr.Zero
            ? await RequestDesktopRoundEnemyReadAsync(connection, game, User32.GetForegroundWindow, User32.SetForegroundWindow)
            : await ConfirmRoundEnemyRequestAsync(connection, () => true);
        if (hint is null) _ = ScanNowAsync();
        return hint;
    }

    internal async Task<string?> RequestDesktopRoundEnemyReadAsync(GameConnectionService connection, IntPtr game,
        Func<IntPtr> foreground, Func<IntPtr, bool> activate)
    {
        using var markers = HideBoardMarkers();
        if (foreground() != game && (!activate(game) || !await WaitForGameForegroundAsync(game, foreground, CancellationToken.None)))
            return "未能切到游戏前台，请激活游戏后再识别小怪。";
        return await ConfirmRoundEnemyRequestAsync(connection, () => foreground() == game);
    }

    private async Task<string?> ConfirmRoundEnemyRequestAsync(GameConnectionService? connection, Func<bool> currentScene)
    {
        using var markers = HideBoardMarkers();
        bool refresh;
        int revision;
        long capture;
        lock (_runLock)
        {
            if (_runEnded && AutoRecognitionEnabled) return RunEndedMessage;
            if (_disposed || _pauseBanScreenDetection || _banScreenActive) return RoundPreparationHint;
            refresh = !AutoRecognitionEnabled || EffectiveEconomy is not { Round: not null, IsPreparation: true } ||
                _roundEnemyState.Info?.HasCompleteList == true;
            revision = _runRevision;
            capture = connection?.CaptureRevision ?? 0;
        }
        if (refresh)
        {
            if (EconomyReader is not { } economy || await Task.Run(_captureScreen) is not { } frame) return RoundPreparationHint;
            var (width, height) = ImageBytes.GetDimensions(frame);
            var hud = await economy.ReadPreparationAsync(frame, width, height);
            if (hud is not { Round: not null, IsPreparation: true } || !currentScene() ||
                PublishEconomyReading(hud, connection, revision, capture, fullHud: false, confirmRound: true) is null)
                return RoundPreparationHint;
        }
        return StartRoundEnemyRequest((connection, capture, revision));
    }

    public string? RequestRoundEnemyRead() => StartRoundEnemyRequest(null);

    private string? StartRoundEnemyRequest((GameConnectionService? Connection, long Capture, int Run)? confirmed)
    {
        WakeFromIdle();
        lock (_runLock)
        {
            var connection = _getConnection?.Invoke();
            var capture = connection?.CaptureRevision ?? 0;
            if (confirmed is { } context)
            {
                if (context != (connection, capture, _runRevision)) return RoundPreparationHint;
                if (!AutoRecognitionEnabled)
                {
                    _runEnded = false;
                    if (_roundEnemyState.Info?.Round > EffectiveEconomy?.Round) _roundEnemyState.Reset();
                }
            }
            if (_runEnded) return RunEndedMessage;
            if (_disposed || _pauseBanScreenDetection || _banScreenActive ||
                EffectiveEconomy is not { Round: int round, IsPreparation: true })
                return RoundPreparationHint;
            _roundEnemyState.Observe(round);
            if (_roundEnemyState.Info?.Round != round) return "正在确认当前回合，请稍后重试。";
            if (Fusion.Preview?.Round == round && Fusion.Preview != _dismissedPreview) return $"第 {round} 回合的名单已识别。";
            if (_roundEnemyState.ReturnWatch is { } watch && CaptureTick() <= watch.Until) return null;
            if (_roundEnemyState.Info.HasCompleteList && (_roundEnemyState.PendingReturn is not { } pending ||
                pending.Context.Run != _runRevision || !IsCurrentCapture(pending.Context.Connection, pending.Context.Capture)))
                return $"第 {round} 回合的名单已识别。";
            if (!_roundEnemyState.RequestManual()) return null;
            _nextRoundEnemyProbe = default;
            _manualEnemyContext = (connection, capture, _runRevision, _roundEnemyState.ManualVersion);
            LogSource("enemies", ref _lastEnemies, Arbitration.Enemies);
            UpdateScanInterval();
            _placementOverlayPaused = true;
            _bufferedPanel = null;
        }
        WaitForMarkerBoard();
        if (PlacementOverlayPaused) PlacementOverlayPauseChanged?.Invoke();
        RoundEnemiesChanged?.Invoke();
        return null;
    }

    private (GameConnectionService? Connection, long Capture, int Run, long Version) _manualEnemyContext;

    // With background recognition off, only verify the current preparation badge and drive this request.
    private async Task ScanManualEnemiesAsync()
    {
        GameConnectionService? connection;
        long capture;
        long? version = null;
        int run;
        string? failure = null;
        try
        {
            lock (_runLock)
            {
                (connection, capture, run, version) = _manualEnemyContext;
                if (_disposed || version != _roundEnemyState.ManualVersion || !_roundEnemyState.ManualPending) return;
                if (Fusion.Battle) failure = "已进入战斗，已结束小怪识别。";
                else if (_runEnded || run != _runRevision || !IsCurrentCapture(connection, capture))
                    failure = "游戏连接或对局已变化，请重新识别。";
                var now = CaptureTick();
                if (failure == null && (now - _roundEnemyState.ManualStartTick >= 15000 ||
                    _roundEnemyState.ReturnWatch is { } watch && now > watch.Until))
                    failure = "识别或返回确认超时，请检查游戏画面后重试。";
                if (failure != null || _pauseBanScreenDetection || _banScreenActive ||
                    connection is { IsAdb: false } && (DesktopDialogEpoch & 1) != 0) return;
            }
            var image = _captureScreen();
            var tick = CaptureTick();
            if (image == null || EconomyReader == null || RoundEnemyReader == null)
            {
                failure = "未取得游戏画面，恢复连接后可重新识别。";
                return;
            }
            if (await ObservePendingReturnAsync(image, connection, run, capture, tick, queued: false)) return;
            var (width, height) = ImageBytes.GetDimensions(image);
            var hud = await EconomyReader.ReadPreparationAsync(image, width, height);
            lock (_runLock)
            {
                if (_disposed || version != _roundEnemyState.ManualVersion || !_roundEnemyState.ManualPending ||
                    _runEnded || Fusion.Battle || _pauseBanScreenDetection || _banScreenActive) return;
                if (run != _runRevision || !IsCurrentCapture(connection, capture))
                    failure = "游戏连接或对局已变化，请重新识别。";
                else if (hud.Round is int round && round != _roundEnemyState.Info?.Round)
                    failure = "回合已变化，请重新识别。";
                if (failure != null) return;
            }
            if (hud is not { IsPreparation: true, Round: not null }) return;
            await ObserveRoundEnemiesAsync(image, hud, true, connection, run, capture, tick);
        }
        catch (Exception ex)
        {
            failure = "识别小怪失败，请重试。";
            AppLogger.RecognitionFailure("RoundEnemy", "manual", ex.ToString());
        }
        finally
        {
            bool resume, stopped;
            lock (_runLock)
            {
                stopped = version == _roundEnemyState.ManualVersion && failure != null;
                if (stopped) _roundEnemyState.StopReading(failure!);
                resume = !_roundEnemyState.ManualPending && _placementOverlayPaused;
                if (resume) _placementOverlayPaused = false;
                Interlocked.Exchange(ref _scanning, 0);
                UpdateScanInterval();
            }
            if (stopped) RoundEnemiesChanged?.Invoke();
            if (resume) PlacementOverlayPauseChanged?.Invoke();
        }
    }

    // A player can open the enemy panel before the shop or the player's board has been recognised.
    private bool ProbeRoundEnemyPanel(byte[] screenshot)
    {
        var now = DateTime.UtcNow;
        lock (_runLock)
        {
            if (!NeedsEnemyPanel || now < _nextRoundEnemyProbe) return false;
            _nextRoundEnemyProbe = now.AddSeconds(1);
        }
        using var stream = new MemoryStream(screenshot);
        using var frame = new Bitmap(stream);
        return !RoundEnemyReader.Inspect(frame, locateButton: false).Title.IsEmpty;
    }

    // Consume the frame already acquired by the normal scan. A buffered panel read
    // can finish a return attempt after that same scan acquired its main screenshot.
    private async Task<bool> ObservePendingReturnAsync(byte[] image, GameConnectionService? connection,
        int run, long capture, long tick, bool queued)
    {
        RoundEnemyReturnWatch watch;
        (byte[] Image, RoundEnemyReader.Layout Layout) page;
        int round;
        lock (_runLock)
        {
            if (_roundEnemyState.ReturnWatch is not { } pending) return false;
            watch = pending;
            if (_roundEnemyState.PendingReturn is not { } target || target.Context != (connection, capture, run) ||
                !IsCurrentCapture(connection, capture) || _roundEnemyState.ManualVersion != watch.Version ||
                _runRevision != run || _pauseBanScreenDetection || _banScreenActive || _runEnded ||
                _roundEnemyState.Info is not { HasCompleteList: true } info ||
                EffectiveEconomy is not { IsPreparation: true } hud || hud.Round != info.Round ||
                !watch.Sent && !watch.Manual && !AutomaticRoundEnemies)
            {
                _roundEnemyState.ReturnWatch = null;
                return true;
            }
            if (queued || tick <= watch.After)
            {
                AppLogger.Info("RoundEnemy", $"round={info.Round} return-watch=stale-frame tick={tick} after={watch.After}");
                return true;
            }
            page = target.Page;
            round = info.Round;
        }
        using var stream = new MemoryStream(image);
        using var frame = new Bitmap(stream);
        var layout = RoundEnemyReader.Inspect(frame, locateButton: true);
        var seen = await EconomyReader!.ReadPreparationEvidenceAsync(image, frame.Width, frame.Height);
        bool changed = seen.Hud.Round.HasValue && seen.Hud.Round != round ||
            !seen.Hud.IsPreparation && !seen.PhaseBox.IsEmpty && await EconomyReader.HasBattleCounterAsync(image, seen.PhaseBox);
        bool board = layout.Title.IsEmpty && layout.Button.HasValue &&
            !PanelInkVisible(ReadPanelPixels(page.Image), page.Layout, image, frame);
        lock (_runLock)
        {
            if (_roundEnemyState.ReturnWatch != watch || _roundEnemyState.ManualVersion != watch.Version ||
                !IsCurrentCapture(connection, capture) || _runRevision != run || _disposed) return true;
            if (changed)
            {
                _roundEnemyState.PendingReturn = null;
                _roundEnemyState.SetReturnHint("回合或阶段已变化，已结束返回确认。");
            }
            else
            {
                if (seen.Hud.Round != round || !seen.Hud.IsPreparation ||
                    layout.Title.IsEmpty && !board || watch.Sent && !board) return true;
                if (board)
                {
                    _roundEnemyState.PendingReturn = null;
                    _roundEnemyState.SetReturnHint(watch.Sent ? "已返回棋盘。" : "已在棋盘，未发送返回点击。");
                }
            }
            _roundEnemyState.ReturnWatch = null;
        }
        if (changed)
        {
            AppLogger.Info("RoundEnemy", $"round={round} return-watch=round-or-phase-changed seenRound={seen.Hud.Round} preparation={seen.Hud.IsPreparation}");
            ResumePlacementOverlay(watch.Version);
            RoundEnemiesChanged?.Invoke();
            return true;
        }
        if (board)
        {
            AppLogger.Info("RoundEnemy", $"round={round} return-watch=board-confirmed sent={watch.Sent} tick={tick}");
            ResumePlacementOverlay(watch.Version);
            RoundEnemiesChanged?.Invoke();
        }
        else
        {
            AppLogger.Info("RoundEnemy", $"round={round} return-watch=rechecking-unsent tick={tick}");
            await ObserveRoundEnemiesAsync(image, seen.Hud, false, connection, run, capture, tick, (frame, layout),
                buffered: false, resumed: watch);
        }
        return true;
    }

    internal Task ObserveRoundEnemiesAsync(byte[] screenshot, ShopEconomy? hud, bool sceneRecognized,
        GameConnectionService? connection, int revision, long captureRevision, long frameTick,
        (Bitmap Frame, RoundEnemyReader.Layout Layout)? preview = null, bool buffered = false) =>
        ObserveRoundEnemiesAsync(screenshot, hud, sceneRecognized, connection, revision, captureRevision, frameTick, preview, buffered, null);

    private async Task ObserveRoundEnemiesAsync(byte[] screenshot, ShopEconomy? hud, bool sceneRecognized,
        GameConnectionService? connection, int revision, long captureRevision, long frameTick,
        (Bitmap Frame, RoundEnemyReader.Layout Layout)? preview, bool buffered, RoundEnemyReturnWatch? resumed)
    {
        var dialogEpoch = DesktopDialogEpoch;
        if (connection is { IsAdb: false } && (dialogEpoch & 1) != 0) return;
        bool? resumeUnsent = resumed?.Manual;
        if (EconomyReader is not { } economyReader || RoundEnemyReader is not { } reader) return;
        bool newRound, manual, mayOpen, autoRequested, retryPending, confirming;
        int round;
        long version;
        bool manualRequest, retryReturn;

        (byte[] Image, RoundEnemyReader.Layout Layout) lastPage;
        Guid game;
        lock (_runLock)
        {
            if (_disposed || _runEnded || revision != _runRevision || _pauseBanScreenDetection || _banScreenActive || !IsCurrentCapture(connection, captureRevision)
                || (!AutoRecognitionEnabled && !_roundEnemyState.ManualPending && resumed?.Manual != true)
                || EffectiveEconomy is not { Round: int confirmedRound, IsPreparation: true }) return;
            if (_roundEnemyState.OpenedPanel != (connection, captureRevision)) _roundEnemyState.OpenedPanel = null;
            if (_roundEnemyState.PanelContext is { } owner && owner != (connection, captureRevision, revision))
            {
                _roundEnemyState.EndConfirmation();
                _roundEnemyState.Wheel = null;
            }
            game = _fieldGame;
            round = confirmedRound;
            if (!NeedsEnemyPanel && resumed?.Manual != true) return;
            newRound = _roundEnemyState.Observe(round);
            if (_roundEnemyState.Info?.Round != round || _roundEnemyState.Cleared) return;
            if (resumed != null && (resumed.Version != _roundEnemyState.ManualVersion ||
                !resumed.Manual && !AutomaticRoundEnemies || CaptureTick() > resumed.Until)) return;
            retryReturn = _roundEnemyState.Info.HasCompleteList;
            if (retryReturn && (buffered || !_roundEnemyState.Info.IsReading && !resumeUnsent.HasValue ||
                _roundEnemyState.PendingReturn?.Context != (connection, captureRevision, revision))) return;
            lastPage = retryReturn ? _roundEnemyState.PendingReturn!.Value.Page : default;
            manual = resumeUnsent ?? _roundEnemyState.Info.IsReading;
            manualRequest = manual || _roundEnemyState.ManualContinuation;
            version = _roundEnemyState.ManualVersion;
            if (manual && frameTick < _roundEnemyState.ManualStartTick) return;
            if (_roundEnemyState.EmptyReadTick is long emptyTick)
            {
                if (!manual && !AutomaticRoundEnemies)
                {
                    _roundEnemyState.EndConfirmation();
                    return;
                }
                if (buffered || frameTick <= emptyTick) return;
            }
            confirming = _roundEnemyState.AwaitingPanel;
            retryPending = !manual && _roundEnemyState.HasUnsentRetry;
            autoRequested = AutoRecognitionEnabled && AutomaticRoundEnemies && !_roundEnemyState.AutoAttempted;
            bool verifiedHud = hud is { IsPreparation: true } && hud.Round == round;
            // The hidden boss has no normal board template. It still needs both the panel control
            // and a freshly verified cyan round badge before a click is sent.
            mayOpen = !retryReturn && connection is not null && (manual || !_roundEnemyState.Info.IsPartial) &&
                _roundEnemyState.CanOpen(AutoRecognitionEnabled && AutomaticRoundEnemies, sceneRecognized || round == 15 || !manual && verifiedHud, DateTime.UtcNow);
        }
        bool RequestCurrent() => (Arbitration with { ManualEnemies = manualRequest }).Enemies.Needs(FrameEvidence.EnemyPanel) &&
            (connection is not { IsAdb: false } || DesktopDialogEpoch == dialogEpoch) && !_disposed &&
            version == _roundEnemyState.ManualVersion && EffectiveEconomy is { IsPreparation: true } current && current.Round == round;
        string? At(Point point, Size size) => connection is { IsAdb: false } ?
            CoverAt(connection, point, size, captureRevision) : null;
        void Notify(string stage, Point point, Size size, string message) => ReportEnemyCover(connection!, captureRevision, revision,
            round, version, manualRequest, stage, point, size, message);
        if (newRound) RoundEnemiesChanged?.Invoke();

        using var stream = preview is null ? new MemoryStream(screenshot) : null;
        using var decoded = stream is null ? null : new Bitmap(stream);
        var frame = preview?.Frame ?? decoded!;
        var layout = preview?.Layout ?? RoundEnemyReader.Inspect(frame, retryReturn || mayOpen || confirming);
        if (!retryReturn) lastPage = (screenshot, layout);
        if (retryReturn && layout.Title.IsEmpty)
        {
            bool fading = layout.Button.HasValue && PanelInkVisible(ReadPanelPixels(lastPage.Image), lastPage.Layout, screenshot, frame);
            lock (_runLock)
            {
                if (!RequestCurrent() || (!resumeUnsent.HasValue && _roundEnemyState.Info?.IsReading != true) ||
                    _roundEnemyState.PendingReturn?.Context != (connection, captureRevision, revision)) return;
                if (!fading && layout.Button.HasValue) _roundEnemyState.PendingReturn = null;
                else
                {
                    long after = CaptureTick();
                    _roundEnemyState.ReturnWatch = new(manualRequest, false, after, after + 5000, version);
                }
                _roundEnemyState.SetReturnHint(fading ? "敌人面板仍可见，尚未确认回到棋盘。" : layout.Button.HasValue ? "已在棋盘，未发送返回点击。" : "画面过渡中，尚未确认回到棋盘。");
            }
            RoundEnemiesChanged?.Invoke();
            ResumePlacementOverlay(version);
            return;
        }
        if (layout.Title.IsEmpty)
        {
            bool cancelledRead;
            lock (_runLock)
            {
                if (!RequestCurrent()) return;
                _roundEnemyState.PanelClosed();
                cancelledRead = _roundEnemyState.EmptyReadTick.HasValue;
                if (cancelledRead)
                {
                    _roundEnemyState.EndConfirmation();
                    if (manual) _roundEnemyState.Fail("面板已关闭，可点击「识别小怪」重试。");
                    AppLogger.Info("RoundEnemy", $"round={round} empty-read-retry=cancelled-panel-closed");
                }
                else if (confirming)
                {
                    if ((!sceneRecognized && round != 15) || layout.Button is null ||
                        hud?.Round is int seen && (seen != round || !hud.IsPreparation))
                    {
                        _roundEnemyState.PauseConfirmationClock();
                        return;
                    }
                    if (!_roundEnemyState.ClosedLongEnough(frameTick)) return;
                }
            }
            if (cancelledRead)
            {
                if (manual) RoundEnemiesChanged?.Invoke();
                return;
            }
            if ((!mayOpen && !confirming) || layout.Button is not { } button || connection is null)
            {
                if (mayOpen && layout.Button == null && !buffered && connection is { IsAdb: false })
                {
                    var area = RoundEnemyReader.EnemyButtonArea(frame.Size);
                    var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
                    var owner = At(center,frame.Size);
                    if (owner != null) Notify("open", center, frame.Size, $"黄色放大镜区域被{owner}遮挡，未能打开名单。请移开{owner}后再识别。");
                    else if (manual && !confirming)
                    {
                        lock (_runLock)
                            if (!RequestCurrent() || !_roundEnemyState.SetSearchHint("未找到黄色放大镜，请确认敌人入口可见后重试。")) return;
                        RoundEnemiesChanged?.Invoke();
                    }
                }
                if (!manual && autoRequested)
                    LogRoundEnemyAutoSkip(round, mayOpen ? "button-not-found" : "scene-not-confirmed");
                return;
            }
            if (retryPending && !connection.CanRetryCapturedPoint(button, frame.Width, frame.Height)) return;
            // Only a HUD reading from this exact frame can authorize a click.
            if (hud?.Round is null) hud = await economyReader.ReadPreparationAsync(screenshot, frame.Width, frame.Height);
            if (!hud.IsPreparation || hud.Round != round)
            {
                lock (_runLock) { if (!RequestCurrent()) return; _roundEnemyState.PauseConfirmationClock(); }
                if (!manual) LogRoundEnemyAutoSkip(round, "round-not-confirmed-on-frame");
                return;
            }
            if (manual && confirming)
            {
                bool Current() => RequestCurrent() && !_runEnded && !_pauseBanScreenDetection && !_banScreenActive &&
                    revision == _runRevision && IsCurrentCapture(connection, captureRevision) &&
                    _roundEnemyState.Info is { IsReading: true } info && info.Round == round &&
                    _roundEnemyState.AwaitingPanel && _bufferedPanel == null;
                ManualEnemyOpen? first;
                lock (_runLock)
                {
                    if (!Current()) return;
                    first = _roundEnemyState.ManualOpen;
                }
                bool verified = first != null && !buffered && first.DialogEpoch == dialogEpoch &&
                    first.Button == button && first.Size == frame.Size && EnemyInputWindow(connection, button, frame.Size) == first.Window &&
                    await ConfirmUnopenedPanelAsync(first, economyReader, round);
                lock (_runLock)
                {
                    if (!Current()) return;
                    bool retry = verified && !_probeBusy && ReferenceEquals(first, _roundEnemyState.ManualOpen) &&
                        _roundEnemyState.OpenedPanel == (connection, captureRevision) &&
                        EnemyInputWindow(connection, button, frame.Size) == first!.Window && Current();
                    _roundEnemyState.EndConfirmation();
                    if (retry)
                    {
                        var sent = SendCapturedClick(connection, button, frame.Size, captureRevision);
                        AppLogger.Info("RoundEnemy", $"round={round} manual-retry-input={sent}");
                        if (!RequestCurrent() || revision != _runRevision || _roundEnemyState.Info?.Round != round) return;
                        if (sent == ClickResult.Sent)
                        {
                            _roundEnemyState.BeginConfirmation();
                            _roundEnemyState.PanelContext = (connection, captureRevision, revision);
                            return;
                        }
                    }
                    _roundEnemyState.Fail("尚未看到敌人面板，打开后会继续识别，也可点击重试。");
                    _roundEnemyState.ContinuePartial(true);
                }
                AppLogger.Info("RoundEnemy", $"round={round} panel-not-confirmed manual=True");
                RoundEnemiesChanged?.Invoke();
                return;
            }
            bool stillClosed = false;
            bool OpenCurrent() => RequestCurrent() && revision == _runRevision && !_pauseBanScreenDetection &&
                IsCurrentCapture(connection, captureRevision) && _roundEnemyState.Info?.Round == round;
            lock (_runLock)
            {
                if (!OpenCurrent() || _roundEnemyState.Info?.IsReading != manual
                    || _bufferedPanel is { } saved && saved.Round == round && saved.Run == revision &&
                        saved.Connection == connection && saved.Capture == captureRevision) return;
                if (confirming)
                {
                    if (!_roundEnemyState.AwaitingPanel) return;
                    _roundEnemyState.EndConfirmation();
                    if (!AutomaticRoundEnemies) return;
                    if (!_roundEnemyState.TryRepeatSentClick())
                    {
                        _roundEnemyState.Fail("未确认敌人面板已打开，可点击「识别小怪」重试。");
                        stillClosed = true;
                    }
                }
                if (manual && !stillClosed && !_roundEnemyState.TryManualOpen()) return;
                if (!manual && !confirming && (!AutomaticRoundEnemies || _roundEnemyState.AutoAttempted)) return;
            }
            if (stillClosed)
            {
                AppLogger.Info("RoundEnemy", $"round={round} panel-not-confirmed manual={manual}");
                RoundEnemiesChanged?.Invoke();
                return;
            }
            WaitForMarkerBoard();
            var window = AutoRecognitionEnabled && manual && sceneRecognized && !buffered && BoardRecognizer != null
                ? EnemyInputWindow(connection, button, frame.Size) : IntPtr.Zero;
            var timer = Stopwatch.StartNew();
            ClickResult result;
            bool reportFailure = false;
            lock (_runLock)
            {
                // Hiding the markers can cancel this request. Only consume the attempt at send time.
                if (!OpenCurrent() || !manual && !AutomaticRoundEnemies) return;
                if (!manual && !confirming && !_roundEnemyState.TryAutoOpen()) return;
                result = SendCapturedClick(connection, button, frame.Size, captureRevision);
                if (!RequestCurrent() || revision != _runRevision || _roundEnemyState.Info?.Round != round) return;
                if (result == ClickResult.Sent)
                {
                    if (manual)
                    {
                        _roundEnemyState.OpenedPanel = (connection, captureRevision);
                        if (window != IntPtr.Zero)
                            _roundEnemyState.ManualOpen = new(window, dialogEpoch, button, frame.Size, screenshot);
                    }
                    _roundEnemyState.BeginConfirmation();
                    _roundEnemyState.PanelContext = (connection, captureRevision, revision);
                }
                if (result != ClickResult.Sent)
                {
                    bool retry = !manual && !confirming && result is not (ClickResult.ReleaseUnconfirmed or ClickResult.AdbUnconfirmed)
                        && _roundEnemyState.RetryUnsent(DateTime.UtcNow);
                    _roundEnemyState.Fail(retry ? "等待游戏窗口可点击后重试。" : "未能打开面板。请在游戏里打开敌人面板后重试。");
                    reportFailure = true;
                }
            }
            if (result == ClickResult.Covered && connection is { IsAdb:false })
            {
                var owner = At(button,frame.Size) ?? "遮挡窗口";
                Notify("open", button, frame.Size, $"黄色放大镜被遮挡，请移开{owner}后再识别。");
            }
            if (reportFailure)
            {
                var failed = RecognitionDiagnostics.Samples.Begin("小怪面板打开失败", round);
                RecognitionDiagnostics.Samples.Step(failed, $"点击 {button} · {result}", screenshot);
                RoundEnemiesChanged?.Invoke();
            }
            AppLogger.Info("RoundEnemy", $"round={round} {(manual ? "manual" : confirming ? "auto-retry" : "auto")}-input={result} point={button.X},{button.Y} elapsed={timer.ElapsedMilliseconds}ms");
            return;
        }

        WaitForMarkerBoard();
        RoundEnemyReadResult? previousPage;
        PendingEnemyWheel? pendingWheel;
        if (!buffered) ObserveBoard(null, connection, captureRevision, revision);
        var stamp = RoundEnemyReader.PageStamp(frame, layout);
        lock (_runLock)
        {
            if (!RequestCurrent()) return;
            _roundEnemyState.ManualOpen = null;
            pendingWheel = _roundEnemyState.Wheel;
            if (pendingWheel != null && pendingWheel.Context != (connection, captureRevision, revision, version))
            {
                _roundEnemyState.Wheel = null;
                _roundEnemyState.EndConfirmation();
                return;
            }
            if (pendingWheel != null && (buffered || frameTick <= _roundEnemyState.LastReadTick)) return;
            if (pendingWheel is { Settlement: null, Retries: > 2 })
            {
                if (pendingWheel.Layout.ThumbTop == layout.ThumbTop && pendingWheel.Layout.ThumbBottom == layout.ThumbBottom &&
                    (layout.ThumbBottom > 0 || SameWheelPage(pendingWheel.Image, pendingWheel.Layout, screenshot, frame, layout))) return;
                _roundEnemyState.Wheel = pendingWheel = null;
            }
            if (pendingWheel?.Settlement != null &&
                !pendingWheel.ObservePosition(screenshot, frame, layout, stamp, frameTick)) return;
            if (!retryReturn && pendingWheel == null && _roundEnemyState.PanelRead && !_roundEnemyState.EmptyReadTick.HasValue &&
                (buffered || frameTick <= _roundEnemyState.LastReadTick || _roundEnemyState.LastStamp == stamp)) return;
            previousPage = _roundEnemyState.CoveredPage;
            if (retryReturn) stamp = _roundEnemyState.LastStamp;
        }
        if (hud?.Round is null)
            hud = await economyReader.ReadPreparationAsync(screenshot, frame.Width, frame.Height);
        if (!hud.IsPreparation || hud.Round != round)
        {
            if (retryReturn)
            {
                lock (_runLock)
                    if (RequestCurrent() && _roundEnemyState.Info?.Round == round)
                        _roundEnemyState.SetReturnHint("名单已完整，未发送返回点击。");
                RoundEnemiesChanged?.Invoke();
            }
            return;
        }
        bool retrying;
        lock (_runLock)
        {
            if (revision != _runRevision || _pauseBanScreenDetection || !IsCurrentCapture(connection, captureRevision)) return;
            if (!RequestCurrent()) return;
            retrying = _roundEnemyState.EmptyReadTick.HasValue;
            if (retrying) _roundEnemyState.EndConfirmation();
            _roundEnemyState.PanelRead = true;
            _roundEnemyState.LastStamp = stamp;
            _roundEnemyState.LastReadTick = frameTick;
        }
        var samples = RecognitionDiagnostics.Samples;
        var sampleId = samples.Begin("小怪名单", round, includeRecent: true);
        samples.Step(sampleId, "敌人面板", screenshot);
        var readTimer = Stopwatch.StartNew();
        var mode = hud.Mode ?? CurrentEconomy?.Mode;
        bool StillRequested() { lock (_runLock) return RequestCurrent(); }
        string? coveredHint = null;
        string coveredStage = "";
        (Point Point, Size Size) coveredTarget = default;
        bool requestedReturn = manualRequest, verifiedReturn = false, keepReturnPending = false, resumeOnNextScan = false, observeDelivery = false, timedOutOpen = false;
        try
        {
            bool reuseRead = retryReturn || pendingWheel is { Settlement: null };
            var read = reuseRead ? pendingWheel?.Page ?? previousPage :
                pendingWheel?.AtBottom == true ? pendingWheel.Page! with { EndsAtBottom = true } :
                await reader.ReadAsync(screenshot, frame, pendingWheel?.ReadLayout(layout) ?? layout, previousPage, mode, round, manualRequest ? StillRequested : null);
            if (pendingWheel != null)
            {
                if (pendingWheel.Settlement != null && !pendingWheel.AtBottom && !pendingWheel.Moved(layout, read)) return;
                if (pendingWheel.Settlement == null && !SameWheelPage(pendingWheel.Image, pendingWheel.Layout, screenshot, frame, layout) &&
                    !await SameReadPageAsync(screenshot, frame, layout))
                {
                    lock (_runLock) if (RequestCurrent())
                    {
                        _roundEnemyState.Wheel = null;
                        _roundEnemyState.PanelRead = false;
                    }
                    return;
                }
                lock (_runLock)
                {
                    if (!RequestCurrent() || _roundEnemyState.Wheel != pendingWheel) return;
                    _roundEnemyState.Wheel = null;
                }
                if (pendingWheel.Settlement != null)
                    AppLogger.Info("RoundEnemy", $"round={round} direction={pendingWheel.Direction} moved={!pendingWheel.AtBottom} observed=late");
            }
            var lastLayout = layout;
            int scrolls = 0, captures = 0, pageReads = reuseRead ? 0 : 1, lineRetries = reuseRead ? 0 : read?.Retries ?? 0;
            // A large thumb guarantees overlap even if two pulses reach the bottom.
            int wheelPulses = InitialWheelPulses(connection?.IsAdb != false, layout.ThumbBottom - layout.ThumbTop,
                layout.Names.Bottom - layout.Title.Top);
            bool complete, returnToBoard, ownedReturn, rewind;
            lock (_runLock)
            {
                if (revision != _runRevision || _pauseBanScreenDetection || !IsCurrentCapture(connection, captureRevision)
                    || _roundEnemyState.Info?.Round != round) return;
                if (!RequestCurrent()) { samples.Step(sampleId, "请求已结束，忽略迟到的名单"); return; }
                manual = resumeUnsent ?? (retryReturn || _roundEnemyState.Info.IsReading || _roundEnemyState.ManualContinuation);
                returnToBoard = retryReturn || manual || retrying || _roundEnemyState.CanClosePanel;
                rewind = returnToBoard && layout.Scrolled && !_roundEnemyState.HasConnectedPage;
                if (!rewind && read is not { HasProgress: true } && !retrying && (manual || AutomaticRoundEnemies && _roundEnemyState.CanClosePanel))
                {
                    // Retain ownership until a subsequent main scan sees the panel or the player leaves it.
                    samples.Step(sampleId, "未读到名单，等待下一帧");
                    _roundEnemyState.EmptyReadTick = Environment.TickCount64;
                    AppLogger.Info("RoundEnemy", $"round={round} empty-read-retry=scheduled elapsed={readTimer.ElapsedMilliseconds}ms");
                    return;
                }
                if (!reuseRead && read is { HasProgress: true }) _roundEnemyState.ApplyRead(read, reader, mode);
                else if (!reuseRead) _roundEnemyState.Fail("未读到小怪，可以点击「识别小怪」重试。");
                rewind = returnToBoard && layout.Scrolled && (rewind || !_roundEnemyState.LastPageConnected);
                complete = _roundEnemyState.Info.HasCompleteList;
                ownedReturn = complete && !buffered && _roundEnemyState.OpenedPanel == (connection, captureRevision);
                returnToBoard |= ownedReturn;
                requestedReturn = returnToBoard;
                if (complete && returnToBoard && !retryReturn) _roundEnemyState.SetReturnHint("名单已完整，正在确认返回位置。");
                _roundEnemyState.EndConfirmation();
                if (returnToBoard && (rewind || read is { HasProgress: true }) && !complete)
                {
                    _roundEnemyState.ContinuePartial(manual);
                    _roundEnemyState.PanelContext = (connection, captureRevision, revision);
                }
            }
            RoundEnemiesChanged?.Invoke();
            string direction = "none";
            string wheelReason = "none", returnReason = "none";
            SampleFrame? actionReference = null, actionDecision = null;
            int closeRechecks = 0;
            async ValueTask<byte[]?> CaptureReturnAsync()
            {
                while (CurrentPanelRead())
                {
                    if (_captureScreen() is { } bytes)
                    {
                        actionDecision = new(DateTimeOffset.Now, "返回判定", bytes);
                        return bytes;
                    }
                    if (closeRechecks == 2) break;
                    closeRechecks++;
                    AppLogger.Info("RoundEnemy", $"round={round} return-unsent=capture-unavailable recheck={closeRechecks}/2");
                    await Task.Delay(60);
                }
                return null;
            }
            int reconfirmations = pendingWheel?.Settlement == null ? pendingWheel?.Retries ?? 0 : 0;
            if (!complete && returnToBoard && connection is not null && (rewind || read is { HasProgress: true }))
            {
                int furthestThumbTop = layout.ThumbTop;
                bool advancingOnDesktop = false;
                int downwardPages = 0;
                for (int page = 0; page < 16 && (rewind || downwardPages < 5 || advancingOnDesktop) && (rewind || read is { EndsAtBottom: false }); page++)
                {
                    direction = rewind ? "up" : "down";
                    var wheel = new PendingEnemyWheel((connection, captureRevision, revision, version), lastPage.Image, lastLayout, read, rewind, reconfirmations);
                    if (!CurrentPanelRead()) { wheelReason = "request-or-connection-changed"; break; }
                    if (_captureScreen() is not { } before) { DeferUnsent(wheel, "capture-unavailable"); break; }
                    actionReference = actionDecision = new(DateTimeOffset.Now, "滚动复核依据", before);
                    captures++;
                    using var beforeStream = new MemoryStream(before);
                    using var beforeFrame = new Bitmap(beforeStream);
                    var beforeLayout = RoundEnemyReader.Inspect(beforeFrame, false);
                    if (beforeLayout.Title.IsEmpty ||
                        !SameWheelPage(lastPage.Image, lastLayout, before, beforeFrame, beforeLayout) &&
                        !await SameReadPageAsync(before, beforeFrame, beforeLayout))
                    {
                        wheelReason = beforeLayout.Title.IsEmpty ? "panel-closed" : "page-changed";
                        samples.StepAt(sampleId, $"滚动 {direction} 未发 · {wheelReason}", before, actionDecision.Time);
                        break;
                    }
                    var target = new Point(beforeLayout.Names.Left + beforeLayout.Names.Width / 2,
                        beforeLayout.Names.Top + beforeLayout.Names.Height * 2 / 3);
                    if (At(target,beforeFrame.Size) is { } wheelOwner)
                    {
                        coveredStage = "scroll";
                        coveredTarget = (target, beforeFrame.Size);
                        coveredHint = $"名单滚动位置被{wheelOwner}遮挡，已保留读到的条目。请移开{wheelOwner}后再识别。";
                        break;
                    }
                    if (!await SendOnConfirmedFrameAsync(before, beforeFrame, beforeLayout, closing: false,
                        _ =>
                        {
                            bool sent = RoundEnemyScroll(connection, target, beforeFrame.Size, captureRevision, rewind ? -wheelPulses : wheelPulses);
                            wheelReason = sent ? "awaiting-motion" : "driver-rejected";
                            if (!sent && At(target,beforeFrame.Size) is { } blocker)
                            {
                                coveredStage = "scroll";
                                coveredTarget = (target, beforeFrame.Size);
                                coveredHint = $"名单滚动位置被{blocker}遮挡，已保留读到的条目。请移开{blocker}后再识别。";
                            }
                            if (sent)
                            {
                                wheel.Settlement = new(stamp, lastLayout.ThumbTop, lastLayout.ThumbBottom);
                                _roundEnemyState.Wheel = wheel;
                            }
                            return sent;
                        }))
                    {
                        if (wheelReason is "round-not-localized" or "phase-not-localized" or "capture-unavailable" or "roster-ink-changed")
                            DeferUnsent(wheel, wheelReason);
                        break;
                    }
                    reconfirmations = 0;
                    AppLogger.Info("RoundEnemy", $"round={round} page={pageReads} direction={direction} input=sent moved=False");
                    scrolls++;
                    if (!rewind) downwardPages++;
                    var settle = wheel.Settlement!;
                    var settleClock = Stopwatch.StartNew();
                    RoundEnemyReadResult? next = null;
                    while (settleClock.ElapsedMilliseconds < 850)
                    {
                        await Task.Delay(120);
                        if (settleClock.ElapsedMilliseconds >= 850) break;
                        if (!CurrentPanelRead() || _captureScreen() is not { } fresh) break;
                        captures++;
                        if (settleClock.ElapsedMilliseconds >= 850) break;
                        using var freshStream = new MemoryStream(fresh);
                        using var freshFrame = new Bitmap(freshStream);
                        var freshLayout = RoundEnemyReader.Inspect(freshFrame, false);
                        if (freshLayout.Title.IsEmpty)
                        {
                            if (!settle.TolerateMissingTitle()) break;
                            continue;
                        }
                        var freshStamp = RoundEnemyReader.PageStamp(freshFrame, freshLayout);
                        if (!wheel.ObservePosition(fresh, freshFrame, freshLayout, freshStamp, Environment.TickCount64)) continue;
                        var freshHud = await economyReader.ReadPreparationAsync(fresh, freshFrame.Width, freshFrame.Height);
                        if (!freshHud.IsPreparation || freshHud.Round != round || !CurrentPanelRead()) break;
                        next = wheel.AtBottom ? read! with { EndsAtBottom = true } :
                            await reader.ReadAsync(fresh, freshFrame, wheel.ReadLayout(freshLayout), rewind ? null : read, mode, round, manualRequest ? StillRequested : null);
                        if (!wheel.AtBottom && !wheel.Moved(freshLayout, next)) { next = null; continue; }
                        lock (_runLock)
                        {
                            if (!CurrentPanelRead() || _roundEnemyState.Wheel != wheel) return;
                            _roundEnemyState.Wheel = null;
                        }
                        if (wheel.AtBottom)
                        {
                            wheelReason = "stationary-bottom";
                            samples.Step(sampleId, "向下滚动后名单稳定未移动，已到底", fresh);
                            break;
                        }
                        wheelReason = "observed-motion";
                        AppLogger.Info("RoundEnemy", $"round={round} direction={direction} moved=True thumb={beforeLayout.ThumbTop}->{freshLayout.ThumbTop}");
                        samples.Step(sampleId, $"滚动后第 {pageReads+1} 页 · {direction} · 已观测位移", fresh);
                        pageReads++;
                        lineRetries += next?.Retries ?? 0;
                        stamp = freshStamp;
                        advancingOnDesktop = !connection.IsAdb && freshLayout.ThumbTop > furthestThumbTop;
                        furthestThumbTop = Math.Max(furthestThumbTop, freshLayout.ThumbTop);
                        if (!connection.IsAdb && beforeLayout.ThumbBottom > 0 && freshLayout.ThumbBottom > 0)
                            wheelPulses = NextWheelPulses(wheelPulses, beforeLayout.ThumbBottom - beforeLayout.ThumbTop,
                                (rewind ? -1 : 1) * (freshLayout.ThumbTop - beforeLayout.ThumbTop));
                        lastLayout = freshLayout;
                        lastPage = (fresh, freshLayout);
                        break;
                    }
                    if (wheelReason == "awaiting-motion")
                    {
                        wheelReason = "motion-not-confirmed";
                        lock (_runLock)
                        {
                            if (!CurrentPanelRead()) return;
                            _roundEnemyState.SetReturnHint("名单待补全，已发送滚动，尚未确认页面移动。");
                        }
                        RoundEnemiesChanged?.Invoke();
                        break;
                    }
                    if (rewind)
                    {
                        // A long leader description may occupy an entire intermediate viewport.
                        if (next?.StartsAtTop != true)
                        {
                            if (lastLayout.Scrolled && lastLayout.ThumbBottom > 0 &&
                                (beforeLayout.ThumbBottom == 0 || lastLayout.ThumbTop < beforeLayout.ThumbTop))
                            {
                                read = next;
                                continue;
                            }
                            break;
                        }
                        rewind = false;
                        wheelPulses = InitialWheelPulses(connection.IsAdb, lastLayout.ThumbBottom - lastLayout.ThumbTop,
                            lastLayout.Names.Bottom - lastLayout.Title.Top);
                    }
                    if (next is not { HasProgress: true }) break;
                    lock (_runLock)
                    {
                        if (!CurrentPanelRead()) return;
                        _roundEnemyState.LastStamp = stamp;
                        _roundEnemyState.LastReadTick = Environment.TickCount64;
                        _roundEnemyState.ApplyRead(next, reader, mode);
                        complete = _roundEnemyState.Info!.HasCompleteList;
                        if (complete)
                        {
                            ownedReturn = _roundEnemyState.OpenedPanel == (connection, captureRevision);
                            _roundEnemyState.EndConfirmation();
                            _roundEnemyState.SetReturnHint("名单已完整，正在确认返回位置。");
                        }
                    }
                    RoundEnemiesChanged?.Invoke();
                    read = next;
                    if (complete) break;
                }
            }
            async Task<bool> SameReadPageAsync(byte[] image, Bitmap currentFrame, RoundEnemyReader.Layout currentLayout)
            {
                if (read is { Rows.Length: > 0 } && currentLayout.EndsAtBottom == lastPage.Layout.EndsAtBottom &&
                    Math.Abs(read.ScrollTop - currentLayout.ThumbTop / (double)currentFrame.Height) < .002 &&
                    Math.Abs(read.ScrollBottom - currentLayout.ThumbBottom / (double)currentFrame.Height) < .002)
                {
                    if (currentLayout.ThumbBottom == 0 && !read.StartsAtTop) currentLayout = currentLayout with { Scrolled = true };
                    var current = await reader.ReadAsync(image, currentFrame, currentLayout, read, mode, round, StillRequested);
                    return current != null && current.StartsAtTop == read.StartsAtTop &&
                        current.Rows.Length == read.Rows.Length &&
                        current.Rows.Zip(read.Rows).All(pair => pair.First.Kind == pair.Second.Kind &&
                            pair.First.Name == pair.Second.Name && pair.First.Clipped == pair.Second.Clipped &&
                            Math.Abs(pair.First.Position - pair.Second.Position) < .01);
                }
                return false;
            }
            async Task<bool> SameReturnPageAsync(byte[] image, Bitmap currentFrame, RoundEnemyReader.Layout currentLayout)
            {
                if (read is not { Rows.Length: > 0 })
                    return RoundEnemyReader.PageStamp(currentFrame, currentLayout) == stamp;
                var reference = ReadPanelPixels(lastPage.Image);
                if (reference.Width == currentFrame.Width && reference.Height == currentFrame.Height)
                {
                    if (!SameReturnLayout(lastPage.Layout, currentLayout, currentFrame.Size)) return false;
                    var pixels = BmpPixels.TryRead(image) ?? BmpPixels.TryRead(ImageBytes.Encode(currentFrame))!;
                    if (SameRosterInk(reference, pixels, currentLayout)) return true;
                    if (lastPage.Layout.Names != currentLayout.Names) return false;
                }
                return await SameReadPageAsync(image, currentFrame, currentLayout);
            }
            void DeferUnsent(PendingEnemyWheel wheel, string reason)
            {
                wheelReason = reason;
                lock (_runLock)
                {
                    if (!CurrentPanelRead()) return;
                    _roundEnemyState.Wheel = wheel with { Retries = wheel.Retries + 1 };
                    AppLogger.Info("RoundEnemy", $"round={round} direction={direction} input=unsent reason={reason} reconfirm={wheel.Retries}/2");
                }
            }
            async Task<bool> SendOnConfirmedFrameAsync(byte[] bytes, Bitmap observed, RoundEnemyReader.Layout observedLayout,
                bool closing, Func<Point?, bool> send)
            {
                int wheelRechecks = 0;
                var (hudEvidence, roundBox, phaseBox) = await economyReader.ReadPreparationEvidenceAsync(bytes, observed.Width, observed.Height);
                bool Reject(string reason)
                {
                    if (closing)
                    {
                        returnReason = reason;
                        resumeOnNextScan = reason is "capture-unavailable" or "panel-transition" or "round-digit-not-found" or "round-not-localized" or "phase-not-localized" or "roster-ink-changed";
                    }
                    else wheelReason = reason;
                    if (closing && (reason is "round-digit-not-found" or "round-not-localized"))
                    {
                        var point = roundBox.IsEmpty ? new Point((int)(observed.Width*.4),(int)(observed.Height*.04)) :
                            new Point(roundBox.Left+roundBox.Width/2,roundBox.Top+roundBox.Height/2);
                        if (At(point,observed.Size) is { } blocker)
                        {
                            coveredStage = "return";
                            coveredTarget = (point, observed.Size);
                            coveredHint = $"小怪名单已读全。回合数字区域被{blocker}遮挡，移开后点回合数字即可返回棋盘。";
                            resumeOnNextScan = false;
                        }
                    }
                    string operation = closing ? "返回" : $"滚动 {direction}";
                    string actionName = closing ? "return" : "scroll";
                    AppLogger.Info("RoundEnemy", $"round={round} {actionName}-unsent={reason} direction={direction} reference={actionReference?.Time:HH:mm:ss.fff} decision={(reason == "capture-unavailable" ? "missing" : actionDecision?.Time.ToString("HH:mm:ss.fff"))}");
                    if (actionReference is { } reference)
                        samples.StepAt(sampleId, $"{operation}复核依据 · {reason}", reference.Image, reference.Time);
                    if (reason != "capture-unavailable" && actionDecision is { } decision && decision != actionReference)
                        samples.StepAt(sampleId, $"{operation}拒绝判定 · {reason}", decision.Image, decision.Time);
                    AppLogger.Info("RoundEnemy", $"round={round} {actionName}-skipped={reason}");
                    return false;
                }
                if (hudEvidence.Round is int otherRound && otherRound != round)
                    return Reject("round-not-confirmed");
                if (!hudEvidence.IsPreparation && !phaseBox.IsEmpty && await economyReader.HasBattleCounterAsync(bytes, phaseBox))
                    return Reject("phase-not-confirmed");
                var original = BmpPixels.TryRead(bytes) ?? BmpPixels.TryRead(ImageBytes.Encode(observed))!;
                var observedStamp = RoundEnemyReader.PageStamp(observed, observedLayout);
                int? readBottom = closing && ImageBytes.GetDimensions(lastPage.Image) == (observed.Width, observed.Height)
                    ? lastPage.Layout.Names.Bottom : null;
                string captureFailure = "request-or-connection-changed";
                async ValueTask<(byte[] Bytes, BmpPixels Pixels)?> CaptureSamePageAsync()
                {
                    if (!CurrentPanelRead()) return null;
                    var fresh = closing ? await CaptureReturnAsync() : _captureScreen();
                    if (fresh == null) { captureFailure = CurrentPanelRead() ? "capture-unavailable" : "request-or-connection-changed"; return null; }
                    if (!closing)
                    {
                        captures++;
                        actionDecision = new(DateTimeOffset.Now, "滚动判定", fresh);
                    }
                    using var stream = new MemoryStream(fresh);
                    using var bitmap = new Bitmap(stream);
                    if (bitmap.Size != observed.Size) { captureFailure = "capture-size-changed"; return null; }
                    var layoutNow = RoundEnemyReader.Inspect(bitmap, locateButton: closing);
                    if (closing && layoutNow.Title.IsEmpty)
                    {
                        captureFailure = !layoutNow.Button.HasValue || PanelInkVisible(original, observedLayout, fresh, bitmap)
                            ? "panel-transition" : "panel-closed";
                        return null;
                    }
                    if (closing && complete
                        ? !SameReturnLayout(observedLayout, layoutNow, bitmap.Size, readBottom)
                        : layoutNow != observedLayout)
                    {
                        captureFailure = layoutNow.Title.IsEmpty ? "panel-closed" : "roster-position-changed";
                        return null;
                    }
                    var pixels = BmpPixels.TryRead(fresh) ?? BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
                    if (read is { Rows.Length: > 0 } || !closing)
                    {
                        // Compare the recognized glyphs in place, including the spaces between rows.
                        // A sampled antialiased edge can cross the page hash threshold without changing a glyph.
                        if (!SameRosterInk(original, pixels, layoutNow)) { captureFailure = "roster-ink-changed"; return null; }
                    }
                    else if (RoundEnemyReader.PageStamp(bitmap, layoutNow) != observedStamp) { captureFailure = "page-changed"; return null; }
                    return (fresh, pixels);
                }
                actionReference = actionDecision;
                bool Dispatch(BmpPixels pixels)
                {
                    Point? point = null;
                    if (closing && complete)
                    {
                        var badge = RoundDigitBadge(pixels, roundBox);
                        if (badge.IsEmpty) return Reject("round-digit-not-found");
                        point = new(badge.Left + badge.Width / 2, badge.Top + badge.Height / 2);
                    }
                    lock (_runLock)
                    {
                        if (!CurrentPanelRead() || closing && ownedReturn && _roundEnemyState.OpenedPanel != (connection, captureRevision))
                            return Reject("request-or-connection-changed");
                        return send(point);
                    }
                }
                // Verify the roster before reading these local labels. The final exposure
                // is acquired after preflight OCR and must provide its own two readings.
                bool preflight = true;
                while (true)
                {
                    if (await CaptureSamePageAsync() is not { } latest) return Reject(captureFailure);
                    if (roundBox.IsEmpty || phaseBox.IsEmpty)
                    {
                        (_, roundBox, phaseBox) = await economyReader.ReadPreparationEvidenceAsync(latest.Bytes, observed.Width, observed.Height);
                    }
                    var bounds = new Rectangle(Point.Empty, observed.Size);
                    int? value = !roundBox.IsEmpty && bounds.Contains(roundBox)
                        ? await economyReader.ReadActionRoundAsync(latest.Bytes, roundBox) : null;
                    if (!CurrentPanelRead()) return Reject("request-or-connection-changed");
                    if (value.HasValue && value != round) return Reject("round-not-confirmed");
                    bool? preparation = value == round && !phaseBox.IsEmpty && bounds.Contains(phaseBox)
                        ? await economyReader.ReadActionPhaseAsync(latest.Bytes, ActionPhaseTextBox(latest.Pixels, phaseBox)) : null;
                    if (!CurrentPanelRead()) return Reject("request-or-connection-changed");
                    if (preparation == false) return Reject("phase-not-confirmed");
                    string action = closing ? "close" : direction;
                    AppLogger.Info("RoundEnemy", $"round={round} action={action} check={(preflight ? "preflight" : "final")} frame={actionDecision?.Time:HH:mm:ss.fff} seenRound={value} preparation={preparation}");
                    if (value == round && preparation == true)
                    {
                        if (!preflight) return Dispatch(latest.Pixels);
                        preflight = false;
                    }
                    else
                    {
                        string reason = value == null ? "round-not-localized" : "phase-not-localized";
                        if ((closing ? closeRechecks : wheelRechecks) == 2) return Reject(reason);
                        int recheck = closing ? ++closeRechecks : ++wheelRechecks;
                        AppLogger.Info("RoundEnemy", $"round={round} action={action} unsent={reason} recheck={recheck}/2");
                        if (value == null) roundBox = Rectangle.Empty;
                        else phaseBox = Rectangle.Empty;
                    }
                    actionReference = actionDecision;
                }
            }
            bool CurrentPanelRead()
            {
                lock (_runLock) return RequestCurrent() && !_disposed && !_runEnded && revision == _runRevision && !_pauseBanScreenDetection && !_banScreenActive
                    && IsCurrentCapture(connection, captureRevision) && _roundEnemyState.Info?.Round == round
                    && (manual || AutomaticRoundEnemies || ownedReturn && _roundEnemyState.OpenedPanel == (connection, captureRevision));
            }
            var info = CurrentRoundEnemies;
            var routeNames = string.Join("、", info?.RouteNames ?? []);
            var bountyNames = string.Join("、", info?.Bounties ?? []);
            AppLogger.Info("RoundEnemy", $"round={round} source={(buffered ? "buffered-panel" : manual ? "manual" : ownedReturn ? "owned-panel-complete" : returnToBoard ? "automatic" : "visible-panel")} names={info?.Names.Count ?? 0} bounties={info?.Bounties.Count ?? 0} complete={complete} empty-read-retry={retrying} pages={pageReads} scrolls={scrolls} scrollCaptures={captures} retries={lineRetries} direction={direction} wheel={wheelReason} visible={read?.Rows.Length} named={read?.Rows.Count(row => row.Name != null)} clipped={read?.Rows.Count(row => row.Clipped)} elapsed={readTimer.ElapsedMilliseconds}ms RouteNames=[{routeNames}] Bounties=[{bountyNames}]");
            string summary = $"本屏 {info?.NamedVisibleRows}/{info?.VisibleRows} 个名称，截断 {info?.ClippedRows} 条 · 名单{(complete ? "完整" : "待补全")} · {routeNames} · 悬赏 {bountyNames}";
            samples.Step(sampleId, summary);
            bool digitReturn = complete && returnToBoard;
            if (resumeUnsent.HasValue && !await SameReturnPageAsync(screenshot, frame, layout))
            {
                lock (_runLock)
                    if (RequestCurrent() && _roundEnemyState.Info?.Round == round)
                        _roundEnemyState.SetReturnHint("末页已变化，未发送返回点击。");
                RoundEnemiesChanged?.Invoke();
                samples.StepAt(sampleId, "未发送返回 · 续验时末页已变化", screenshot, DateTimeOffset.Now);
                AppLogger.Info("RoundEnemy", $"round={round} return-skipped=resumed-page-changed");
                return;
            }
            if (digitReturn && connection != null)
            {
                lock (_runLock)
                {
                    if (!CurrentPanelRead()) return;
                    _roundEnemyState.PendingReturn = null;
                    keepReturnPending = true;
                    _roundEnemyState.SetReturnHint("名单已完整，正在确认返回位置。");
                }
                RoundEnemiesChanged?.Invoke();
            }
            if (!complete)
            {
                samples.Step(sampleId, summary + $" · 保留面板，等待补全 · {direction} {wheelReason} 已处理{pageReads}页/已投递{scrolls}次");
                return;
            }
            if (!returnToBoard || !CurrentPanelRead()) return;
            var returnTimer = Stopwatch.StartNew();
            if (connection is null || !IsCurrentCapture(connection, captureRevision) || await CaptureReturnAsync() is not { } latest)
            {
                resumeOnNextScan = CurrentPanelRead();
                samples.Step(sampleId, summary + " · 返回前未取得画面");
                AppLogger.Info("RoundEnemy", $"round={round} return-skipped=capture-unavailable");
                return;
            }
            actionReference = actionDecision;
            using var closeStream = new MemoryStream(latest);
            using var closeFrame = new Bitmap(closeStream);
            var closeLayout = RoundEnemyReader.Inspect(closeFrame, locateButton: true);
            if (closeLayout.Title.IsEmpty)
            {
                resumeOnNextScan = true;
                if (digitReturn && closeLayout.Button.HasValue &&
                    !PanelInkVisible(ReadPanelPixels(lastPage.Image), lastPage.Layout, latest, closeFrame))
                {
                    lock (_runLock)
                    {
                        if (!CurrentPanelRead()) return;
                        _roundEnemyState.PendingReturn = null;
                        keepReturnPending = resumeOnNextScan = false;
                        _roundEnemyState.SetReturnHint("已在棋盘，未发送返回点击。");
                    }
                    ResumePlacementOverlay(version);
                    RoundEnemiesChanged?.Invoke();
                }
                samples.StepAt(sampleId, summary + " · 返回前面板发生变化", latest, actionDecision!.Time);
                AppLogger.Info("RoundEnemy", $"round={round} return-skipped=panel-no-longer-visible");
                return;
            }
            if (!await SameReturnPageAsync(latest, closeFrame, closeLayout))
            {
                samples.StepAt(sampleId, summary + " · 敌人面板仍打开，等待识别变化后的页面", latest, actionDecision!.Time);
                AppLogger.Info("RoundEnemy", $"round={round} return-deferred=page-changed");
                return;
            }
            ClickResult? closed = null;
            Point targetPoint = default;
            await SendOnConfirmedFrameAsync(latest, closeFrame, closeLayout, closing: true,
                point =>
                {
                    targetPoint = point!.Value;
                    coveredTarget = (targetPoint, closeFrame.Size);
                    closed = SendCapturedClick(connection, targetPoint, closeFrame.Size, captureRevision);
                    return closed == ClickResult.Sent;
                });
            if (closed == ClickResult.Covered && connection is { IsAdb:false })
            {
                var blocker = At(targetPoint,closeFrame.Size) ?? "遮挡窗口";
                coveredStage = "return";
                coveredHint = $"小怪名单已读全。回合数字被遮挡，请移开{blocker}后点回合数字返回棋盘。";
            }
            if (closed is null)
            {
                samples.Step(sampleId, summary + $" · 未发送返回 · {returnReason}");
                return;
            }
            const string targetName = "round-digit";
            AppLogger.Info("RoundEnemy", $"round={round} auto-close-input={closed} target={targetName} point={targetPoint.X},{targetPoint.Y} elapsed={returnTimer.ElapsedMilliseconds}ms");
            samples.StepAt(sampleId, $"{summary} · 返回输入 {targetName} {targetPoint} · {closed}", actionDecision!.Image, actionDecision.Time);
            bool uncertainDelivery = closed is ClickResult.ReleaseUnconfirmed or ClickResult.AdbUnconfirmed;
            if (closed != ClickResult.Sent && !uncertainDelivery) return;
            lock (_runLock)
            {
                if (!CurrentPanelRead()) return;
                _roundEnemyState.OpenedPanel = null;
                _roundEnemyState.SetReturnHint(uncertainDelivery
                    ? "返回输入已尝试，投递结果待确认。" : "已发送返回点击，尚未确认回到棋盘。");
            }
            RoundEnemiesChanged?.Invoke();
            bool boardVisible = false;
            observeDelivery = true;
            timedOutOpen = !uncertainDelivery;
            BmpPixels? panelPixels = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(150);
                lock (_runLock)
                    if (!RequestCurrent() || revision != _runRevision || _runEnded || _pauseBanScreenDetection || _banScreenActive ||
                        !IsCurrentCapture(connection, captureRevision) || _roundEnemyState.Info?.Round != round) return;
                if (_captureScreen() is not { } after) { timedOutOpen = false; continue; }
                using var afterStream = new MemoryStream(after);
                using var afterFrame = new Bitmap(afterStream);
                var returned = RoundEnemyReader.Inspect(afterFrame, locateButton: true);
                timedOutOpen &= !returned.Title.IsEmpty;
                if (!returned.Title.IsEmpty || !returned.Button.HasValue) continue;
                panelPixels ??= BmpPixels.TryRead(latest) ?? BmpPixels.TryRead(ImageBytes.Encode(closeFrame))!;
                if (PanelInkVisible(panelPixels, closeLayout, after, afterFrame)) continue;
                boardVisible = true;
                lock (_runLock)
                {
                    if (!RequestCurrent() || !IsCurrentCapture(connection, captureRevision) || revision != _runRevision ||
                        _roundEnemyState.Info?.Round != round) return;
                    _roundEnemyState.PendingReturn = null;
                    _roundEnemyState.SetReturnHint("已返回棋盘。");
                }
                samples.Step(sampleId, summary + " · 已返回棋盘", after);
                RoundEnemiesChanged?.Invoke();
                break;
            }
            AppLogger.Info("RoundEnemy", $"round={round} returned-to-board={boardVisible}");
            if (!boardVisible) samples.Step(sampleId, summary + " · " + (uncertainDelivery ? "返回输入投递待确认" : "已发送返回点击，尚未确认回到棋盘"));
            verifiedReturn = boardVisible;
            if (boardVisible) ResumePlacementOverlay(version);

        }
        finally
        {
            if (keepReturnPending && !verifiedReturn)
            {
                lock (_runLock)
                    if (RequestCurrent() && revision == _runRevision && IsCurrentCapture(connection, captureRevision) &&
                        _roundEnemyState.Info?.Round == round)
                    {
                        _roundEnemyState.PendingReturn = ((connection, captureRevision, revision), lastPage);
                        if (!observeDelivery)
                            _roundEnemyState.SetReturnHint(resumeOnNextScan && !resumeUnsent.HasValue
                                ? "名单已完整，等待新帧确认返回位置。" : "名单已完整，未发送返回点击。");
                        if (observeDelivery && !timedOutOpen || resumeOnNextScan && !resumeUnsent.HasValue && (manualRequest || AutomaticRoundEnemies))
                        {
                            long after = CaptureTick();
                            _roundEnemyState.ReturnWatch = new(manualRequest, observeDelivery, after, after + 5000, version);
                            AppLogger.Info("RoundEnemy", $"round={round} return-watch={(observeDelivery ? "sent-observe" : "unsent-recheck")} after={after}");
                        }
                    }
            }
            if (keepReturnPending && !verifiedReturn && !observeDelivery)
            {
                lock (_runLock)
                    if (RequestCurrent() && revision == _runRevision && _roundEnemyState.Info?.Round == round &&
                        !IsCurrentCapture(connection, captureRevision))
                        _roundEnemyState.SetReturnHint("连接已变化，未发送返回点击。");
                RoundEnemiesChanged?.Invoke();
            }
            if (coveredHint != null) Notify(coveredStage, coveredTarget.Point, coveredTarget.Size, coveredHint);
            if (requestedReturn && StillRequested() && (!verifiedReturn || CurrentRoundEnemies?.IsPartial == true) &&
                samples.Event(sampleId) is { } failed)
            {
                try { SaveRoundEnemySample(game, failed); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { AppLogger.Warn("Feedback", "小怪名单留样失败：" + ex.GetType().Name); }
            }
        }
    }

    // OCR may return "回合 2" in a single box. Locate the badge inside that reading.
    internal static Rectangle RoundDigitBadge(BmpPixels pixels, Rectangle label)
    {
        var search = label;
        search.Inflate(label.Height, label.Height / 2);
        search.Intersect(new(0, 0, pixels.Width, pixels.Height));
        if (search.IsEmpty) return Rectangle.Empty;
        var cyan = FindRoundBadge(pixels, label, search, pale: false);
        return cyan.IsEmpty ? FindRoundBadge(pixels, label, search, pale: true) : cyan;
    }

    private static Rectangle FindRoundBadge(BmpPixels pixels, Rectangle label, Rectangle search, bool pale)
    {
        var mask = new bool[search.Width * search.Height];
        for (int y = 0; y < search.Height; y++)
        for (int x = 0; x < search.Width; x++)
        {
            int color = pixels.Color(search.X + x, search.Y + y);
            int gb = Math.Min(color >> 8 & 255, color & 255);
            int r = color >> 16;
            mask[y * search.Width + x] = pale ? IsPale(color) : gb > 110 && gb - r > 65;
        }
        var queue = new Queue<int>();
        int largest = 0;
        var best = Rectangle.Empty;
        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i]) continue;
            mask[i] = false;
            queue.Enqueue(i);
            int left = search.Width, right = 0, top = search.Height, bottom = 0, count = 0;
            while (queue.TryDequeue(out int index))
            {
                int x = index % search.Width, y = index / search.Width;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                count++;
                if (x > 0) Visit(index - 1);
                if (x + 1 < search.Width) Visit(index + 1);
                if (y > 0) Visit(index - search.Width);
                if (y + 1 < search.Height) Visit(index + search.Width);
            }
            var box = Rectangle.FromLTRB(search.X + left, search.Y + top, search.X + right + 1, search.Y + bottom + 1);
            if (count > largest && box.IntersectsWith(label) && box.Height >= label.Height / 2 &&
                box.Width >= box.Height && box.Width <= 4 * box.Height && count >= box.Width * box.Height / 2)
            {
                if (pale)
                {
                    // A white HUD label or an empty grey tile is not a digit badge.
                    if (box.Width * 2 < 3 * box.Height) continue;
                    // The middle of a closed digit (e.g. 0) is disconnected from the outer fill.
                    // Count only islands inside an intact inset rim, retaining the same fill threshold.
                    if (count < box.Width * box.Height * .72)
                    {
                        int enclosed = EnclosedFill(left, right, top, bottom);
                        if (count + enclosed < box.Width * box.Height * .72) continue;
                    }
                    int inkRows = 0;
                    for (int y = box.Top + 2; y < box.Bottom - 2; y++)
                    for (int x = box.Left + box.Width / 3; x < box.Right - box.Width / 3; x++)
                    {
                        int rgb = pixels.Color(x, y);
                        if ((rgb >> 16) >= 100 || (rgb >> 8 & 255) >= 100 || (rgb & 255) >= 100) continue;
                        inkRows++;
                        break;
                    }
                    if (inkRows < box.Height / 3) continue;
                }
                best = box;
                largest = count;
            }
        }
        return best;

        static bool IsPale(int color)
        {
            int r = color >> 16, g = color >> 8 & 255, b = color & 255;
            int low = Math.Min(r, Math.Min(g, b));
            return low >= 115 && Math.Max(r, Math.Max(g, b)) - low <= 65;
        }

        int EnclosedFill(int left, int right, int top, int bottom)
        {
            int fill = 0;
            for (int y = top + 1; y < bottom; y++)
            for (int x = left + 1; x < right; x++)
            {
                bool unvisited = mask[y * search.Width + x];
                if (x == left + 1 || x == right - 1 || y == top + 1 || y == bottom - 1)
                {
                    if (unvisited || !IsPale(pixels.Color(search.X + x, search.Y + y))) return 0;
                }
                else if (unvisited) fill++;
            }
            return fill;
        }

        void Visit(int index)
        {
            if (!mask[index]) return;
            mask[index] = false;
            queue.Enqueue(index);
        }
    }

    private static Rectangle ActionPhaseTextBox(BmpPixels pixels, Rectangle observed)
    {
        var text = ClosePhaseBox(pixels, observed);
        // The detector sometimes groups the animated skull with the phrase. Use the
        // existing compact HUD text ROI only when it overlaps the wide detection;
        // the selected intersection has to pass local OCR on this exposure.
        double scale = Math.Min(pixels.Width / 1920d, pixels.Height / 1080d);
        var phrase = ShopEconomyReader.PreparationPhraseBox(pixels.Width, scale);
        if (text.Left >= phrase.Left || text.Width <= phrase.Width) return text;
        var cropped = Rectangle.Intersect(text, phrase);
        return cropped.Width >= phrase.Width / 2 && cropped.Height >= phrase.Height / 2 ? cropped : text;
    }

    private static Rectangle ClosePhaseBox(BmpPixels pixels, Rectangle box)
    {
        var trimmed = PreparationTextBox(pixels, box);
        if (trimmed != box) return trimmed;
        // A whole animated skull can be part of the detected phrase. Split at the
        // blank between it and the text. The retained phrase must pass local OCR.
        int gap = 0, split = box.Left, widest = Math.Max(2, box.Height / 6);
        bool seenInk = false;
        for (int x = box.Left; x < box.Right; x++)
        {
            bool ink = false;
            for (int y = box.Top; y < box.Bottom && !ink; y++) ink = pixels.Gray(x, y) >= 175;
            if (!ink) { if (seenInk) gap++; continue; }
            if (gap > widest && box.Right - x >= box.Height * 1.6)
            { widest = gap; split = x - 1; }
            seenInk = true;
            gap = 0;
        }
        return Rectangle.FromLTRB(split, box.Top, box.Right, box.Bottom);
    }

    private static Rectangle PreparationTextBox(BmpPixels pixels, Rectangle box)
    {
        // A HUD text detection can clip the skull at its upper left. Only cut a
        // detached tip: a blank column before half a glyph, with no ink below
        // the midline. The remaining rectangle must itself pass line OCR.
        for (int x = box.Left; x < Math.Min(box.Right, box.Left + box.Height / 2); x++)
        {
            bool ink = false;
            for (int y = box.Top; y < box.Bottom; y++)
            {
                if (pixels.Gray(x, y) < 175) continue;
                if (y >= box.Top + box.Height / 2) return box;
                ink = true;
            }
            if (!ink) return Rectangle.FromLTRB(x, box.Top, box.Right, box.Bottom);
        }
        return box;
    }

    private async Task<bool> ConfirmUnopenedPanelAsync(ManualEnemyOpen first, ShopEconomyReader economy, int round)
    {
        // The yellow button can remain on the open panel. Require a recognized board and
        // the original background in the panel heading, including after the HUD read.
        if (BoardRecognizer is not { } boards) return false;
        var original = ReadPanelPixels(first.Image);
        var probe = RoundEnemyReader.ProbeArea(first.Size);
        BmpPixels? MainScreen(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            using var frame = new Bitmap(stream);
            if (frame.Size != first.Size || RoundEnemyReader.Inspect(frame, true) is not { Title.IsEmpty: true } layout ||
                layout.Button != first.Button || InformationControl(frame, true) != null) return null;
            var pixels = BmpPixels.TryRead(bytes) ?? BmpPixels.TryRead(ImageBytes.Encode(frame))!;
            return SameConfirmedLabel(original, pixels, probe) && boards.Recognize(pixels) != null ? pixels : null;
        }
        if (_captureScreen() is not { } fresh || MainScreen(fresh) is not { } before) return false;
        var (hud, badge, phase) = await economy.ReadPreparationEvidenceAsync(fresh, first.Size.Width, first.Size.Height);
        var bounds = new Rectangle(Point.Empty, first.Size);
        if (hud.Round != round || !hud.IsPreparation || badge.IsEmpty || phase.IsEmpty ||
            !bounds.Contains(badge) || !bounds.Contains(phase)) return false;
        return _captureScreen() is { } final && MainScreen(final) is { } after &&
            SameConfirmedLabel(before, after, badge) && SameConfirmedLabel(before, after, phase);
    }

    private static BmpPixels ReadPanelPixels(byte[] image)
    {
        if (BmpPixels.TryRead(image) is { } pixels) return pixels;
        using var stream = new MemoryStream(image);
        using var bitmap = new Bitmap(stream);
        return BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
    }

    private static bool PanelInkVisible(BmpPixels panel, RoundEnemyReader.Layout layout, byte[] image, Bitmap frame)
    {
        using var scaled = frame.Width == panel.Width && frame.Height == panel.Height
            ? null : new Bitmap(frame, panel.Width, panel.Height);
        var after = scaled != null ? BmpPixels.TryRead(ImageBytes.Encode(scaled))!
            : BmpPixels.TryRead(image) ?? BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        return RetainsPanelInk(panel, after, layout.Title) || RetainsPanelInk(panel, after, layout.Names);
    }

    internal static bool SameWheelPage(byte[] image, RoundEnemyReader.Layout prior, byte[] fresh, Bitmap bitmap, RoundEnemyReader.Layout current)
    {
        // The retained preview may locate the button or carry an inferred lower edge.
        var names = current.Names;
        if (prior.Title != current.Title || prior.Names.Location != names.Location || prior.Names.Width != names.Width ||
            Math.Abs(prior.Names.Bottom - names.Bottom) > PanelBottomTolerance(bitmap.Size) ||
            prior.ThumbTop != current.ThumbTop || prior.ThumbBottom != current.ThumbBottom) return false;
        var reference = ReadPanelPixels(image);
        if (reference.Width != bitmap.Width || reference.Height != bitmap.Height) return false;
        var latest = BmpPixels.TryRead(fresh) ?? BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
        names.Height = Math.Min(prior.Names.Height, names.Height);
        if (!SameRosterInk(reference, latest, current with { Names = names })) return false;
        if (current.ThumbBottom > 0) return true;
        // A clipped portrait can enter the viewport before its name does.
        var portraits = Rectangle.FromLTRB(current.Title.Left, names.Top, names.Left, names.Bottom);
        return SameConfirmedLabel(reference, latest, portraits);
    }

    // The translucent bottom rim can move by one sampled pixel at 1600x900.
    private static int PanelBottomTolerance(Size size) =>
        Math.Max(1, (int)Math.Round(Math.Min(size.Width / 1600d, size.Height / 900d)));

    // The title, text origin and width, scroll thumb and all page flags must still agree.
    internal static bool SameReturnLayout(RoundEnemyReader.Layout prior, RoundEnemyReader.Layout current, Size size,
        int? readBottom = null)
    {
        int tolerance = PanelBottomTolerance(size);
        var names = current.Names;
        // Successive checks cannot accumulate several pixels of drift from the page read.
        if (Math.Abs(names.Bottom - prior.Names.Bottom) > tolerance ||
            readBottom.HasValue && Math.Abs(names.Bottom - readBottom.Value) > tolerance) return false;
        names.Height = prior.Names.Height;
        return current with { Button = prior.Button, Names = names } == prior;
    }

    private static bool SameRosterInk(BmpPixels reference, BmpPixels latest, RoundEnemyReader.Layout layout)
    {
        var names = Rectangle.FromLTRB(layout.Names.Left, layout.Title.Top, layout.Names.Right, layout.Names.Bottom);
        return SameConfirmedLabel(reference, latest, layout.Title) && SameConfirmedLabel(reference, latest, names);
    }

    // During fade-out the title detector can lose its threshold while the original
    // lettering is still legible. Check whether its strong edges remain in place.
    private static bool RetainsPanelInk(BmpPixels panel, BmpPixels after, Rectangle area)
    {
        int edges = 0, retained = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        for (int x = area.Left + 1; x < area.Right; x++)
        {
            int edge = panel.Gray(x, y) - panel.Gray(x - 1, y);
            if (Math.Abs(edge) < 64) continue;
            edges++;
            int contrast = after.Gray(x, y) - after.Gray(x - 1, y);
            if (Math.Sign(edge) * contrast >= 12) retained++;
        }
        return edges >= 12 && retained * 4 >= edges * 3;
    }

    // Only after local OCR. Across the two exposures, every high-contrast stroke and
    // background pixel must stay on the same side of the label's contrast midpoint.
    private static bool SameConfirmedLabel(BmpPixels reference, BmpPixels latest, Rectangle box)
    {
        if (latest.SameRegion(reference, box.Left, box.Top, box.Right, box.Bottom)) return true;
        int low = 255, high = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        for (int x = box.Left; x < box.Right; x++)
        {
            int value = reference.Gray(x, y);
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }
        if (high - low < 64) return false;
        int middle = (low + high) / 2, margin = (high - low) / 4;
        int dark = 0, light = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        for (int x = box.Left; x < box.Right; x++)
        {
            int before = reference.Gray(x, y), after = latest.Gray(x, y);
            if ((before < middle) != (after < middle) &&
                Math.Max(Math.Abs(before - middle), Math.Abs(after - middle)) >= margin) return false;
            if (before <= middle - margin && after <= middle - margin) dark++;
            if (before >= middle + margin && after >= middle + margin) light++;
        }
        return dark >= 12 && light >= 12;
    }

    private void LogRoundEnemyAutoSkip(int round, string reason)
    {
        lock (_runLock)
        {
            if (_roundEnemyState.Info?.Round != round || _roundEnemyState.AutoSkipLogged) return;
            _roundEnemyState.AutoSkipLogged = true;
        }
        AppLogger.Info("RoundEnemy", $"round={round} auto-open-deferred reason={reason}");
    }
}

internal sealed record RoundEnemyReturnWatch(bool Manual, bool Sent, long After, long Until, long Version);

internal sealed record PendingEnemyWheel(
    (GameConnectionService? Connection, long Capture, int Run, long Request) Context,
    byte[] Image, RoundEnemyReader.Layout Layout, RoundEnemyReadResult? Page, bool Up, int Retries)
{
    internal string Direction => Up ? "up" : "down";
    internal RoundEnemyScrollStability? Settlement { get; set; }

    private (byte[] Image, RoundEnemyReader.Layout Layout, ulong Stamp)? _anchor;
    internal bool AtBottom { get; private set; }

    // After an observed downward move, even a hidden thumb must not restart the roster.
    internal RoundEnemyReader.Layout ReadLayout(RoundEnemyReader.Layout layout) =>
        !Up && layout.ThumbBottom == 0 ? layout with { Scrolled = true, BottomUnknown = true } : layout;

    internal bool ObservePosition(byte[] image, Bitmap frame, RoundEnemyReader.Layout layout, ulong stamp, long tick)
    {
        AtBottom = false;
        bool visibleThumb = Layout.ThumbBottom > 0 && layout.ThumbBottom > 0;
        bool atFoot = visibleThumb && layout.Scrolled && layout.EndsAtBottom &&
            layout.ThumbTop == Layout.ThumbTop && layout.ThumbBottom == Layout.ThumbBottom;
        if (visibleThumb && !atFoot)
        {
            if (Up ? layout.ThumbTop >= Layout.ThumbTop : layout.ThumbTop <= Layout.ThumbTop)
            {
                _anchor = null;
                Settlement!.ResetAnchor();
                return false;
            }
        }
        else if (OcrScannerService.SameWheelPage(Image, Layout, image, frame, layout))
        {
            _anchor = null;
            AtBottom = !Up && Page is { HasUnreadRows: false, Rows.Length: > 0 } &&
                Page.Rows.All(row => row.Name != null && row.Kind != null &&
                    (!row.Clipped || atFoot && !Page.StartsAtTop && ReferenceEquals(row, Page.Rows[0]))) &&
                Settlement!.ObserveStationary(tick);
            return AtBottom;
        }
        if (_anchor is { } anchor && anchor.Stamp != stamp &&
            OcrScannerService.SameWheelPage(anchor.Image, anchor.Layout, image, frame, layout))
            stamp = anchor.Stamp;
        _anchor = (image, layout, stamp);
        return Settlement!.Observe(stamp, layout.ThumbTop, layout.ThumbBottom, tick);
    }

    internal bool Moved(RoundEnemyReader.Layout next, RoundEnemyReadResult? read)
    {
        int sign = Up ? -1 : 1;
        if (Layout.ThumbBottom > 0 && next.ThumbBottom > 0)
            return sign * (next.ThumbTop - Layout.ThumbTop) > 0;
        if (read == null || Page == null) return false;
        var earlier = Up ? read : Page;
        var later = Up ? Page : read;
        int overlap = later.OverlapStart(earlier);
        return overlap >= 0 && earlier.Rows[overlap].Position - later.Rows[0].Position > .005;
    }
}

internal sealed record ManualEnemyOpen(IntPtr Window, int DialogEpoch, Point Button, Size Size, byte[] Image);

internal sealed class RoundEnemyState
{
    internal RoundEnemyInfo? Info { get; private set; }
    internal bool AutoAttempted { get; private set; }
    internal bool Cleared { get; private set; }
    internal bool AutoSkipLogged { get; set; }
    private bool _manualOpenAttempted;
    internal (GameConnectionService Connection, long Capture)? OpenedPanel { get; set; }
    internal ManualEnemyOpen? ManualOpen { get; set; }
    internal bool PanelRead { get; set; }
    internal RoundEnemyReadResult? CoveredPage => _coveredPage;
    internal bool HasConnectedPage => _connectedPage != null;
    internal bool LastPageConnected => _coveredPage != null && ReferenceEquals(_coveredPage, _connectedPage);
    internal PendingEnemyWheel? Wheel { get; set; }
    internal ulong LastStamp { get; set; }
    internal long LastReadTick { get; set; }
    internal bool AwaitingPanel { get; private set; }
    internal long? EmptyReadTick { get; set; }
    internal (GameConnectionService? Connection, long Capture, int Run)? PanelContext { get; set; }
    internal bool CanClosePanel { get; private set; }
    internal bool ManualContinuation { get; private set; }
    private bool _repeatedSentClick;
    private long? _lastClosedTick;
    private long _closedMilliseconds;
    internal long ManualStartTick { get; private set; }
    internal long ManualVersion { get; private set; }
    private RoundEnemyReadResult? _connectedPage;
    private RoundEnemyReadResult? _coveredPage;
    private readonly List<RoundEnemyRow> _entries = [];
    private int _pageStart;

    internal ((GameConnectionService? Connection, long Capture, int Run) Context,
        (byte[] Image, RoundEnemyReader.Layout Layout) Page)? PendingReturn { get; set; }
    internal RoundEnemyReturnWatch? ReturnWatch { get; set; }
    internal void SetReturnHint(string hint) => Info = Info! with { IsReading = false, Hint = hint };

    internal bool NeedsPanelFrame(int round) => Info is not { } info || info.Round != round ||
        (!Cleared && !info.HasCompleteList && (!info.IsPartial || info.IsReading) && !PanelRead);

    internal void ClearCurrent(int round)
    {
        Reset();
        Info = new(round, []);
        Cleared = AutoAttempted = true;
    }

    internal bool Observe(int round)
    {
        if (Info is { } previous && previous.Round >= round) return false;
        Reset();
        Info = new(round, []);
        return true;
    }

    internal bool TryAutoOpen()
    {
        if (AutoAttempted) return false;
        AutoAttempted = true;
        return true;
    }

    private int _autoRetries;
    internal bool HasUnsentRetry => _autoRetries > 0 && !AutoAttempted;
    private DateTime _retryAfter;
    internal bool RetryUnsent(DateTime now)
    {
        if (_autoRetries >= 2) return false;
        _retryAfter = now.AddSeconds(++_autoRetries * 2);
        AutoAttempted = false;
        return true;
    }

    internal bool CanOpen(bool automatic, bool sceneRecognized, DateTime now) => !AwaitingPanel && sceneRecognized &&
        (Info?.IsReading == true ? !_manualOpenAttempted : automatic && !AutoAttempted && now >= _retryAfter);

    internal bool ManualPending => Info?.IsReading == true || ManualContinuation || ReturnWatch is { Manual: true };

    internal void StopReading(string hint)
    {
        if (ManualPending) Fail(hint);
        ManualVersion++;
        OpenedPanel = null;
        ReturnWatch = null;
        Wheel = null;
        EndConfirmation();
    }

    internal bool RequestManual()
    {
        if (Info is not { IsReading: false } info || info.HasCompleteList && PendingReturn is null) return false;
        if (EmptyReadTick.HasValue) EndConfirmation();
        Cleared = PanelRead = _manualOpenAttempted = false;
        ManualOpen = null;
        Wheel = null;
        ReturnWatch = null;
        ManualStartTick = Environment.TickCount64;
        ManualVersion++;
        Info = info with { IsReading = true, Hint = info.HasCompleteList ? "名单已完整，正在确认返回位置。" : "正在识别小怪，请保持游戏窗口可见。" };
        return true;
    }

    internal bool TryManualOpen()
    {
        if (Info?.IsReading != true || _manualOpenAttempted) return false;
        _manualOpenAttempted = AutoAttempted = true;
        return true;
    }

    internal bool CancelManualOnCaptureLoss()
    {
        if (Info?.IsReading != true && !ManualContinuation) return false;
        bool waitingForLatePanel = ManualContinuation && Info is { IsReading: false, IsPartial: false };
        ManualVersion++;
        OpenedPanel = null;
        AutoAttempted = true;
        EndConfirmation();
        if (!waitingForLatePanel) Fail("未取得游戏画面，恢复连接后可重新识别。");
        return true;
    }

    internal void BeginConfirmation()
    {
        AwaitingPanel = CanClosePanel = true;
        _lastClosedTick = null;
        _closedMilliseconds = 0;
    }

    internal void PauseConfirmationClock(bool captureLost = false)
    {
        ManualOpen = null;
        // The player may have opened the panel while capture was unavailable.
        if (captureLost)
        {
            OpenedPanel = null;
            CanClosePanel = ManualContinuation = false;
            if (EmptyReadTick.HasValue) EndConfirmation();
        }
        _lastClosedTick = null;
    }

    internal bool ClosedLongEnough(long frameTick)
    {
        var previous = _lastClosedTick;
        _lastClosedTick = frameTick;
        if (previous is null) return false;
        _closedMilliseconds += frameTick - previous.Value;
        return _closedMilliseconds >= 4000;
    }

    internal void EndConfirmation()
    {
        ManualOpen = null;
        EmptyReadTick = null;
        PanelContext = null;
        AwaitingPanel = CanClosePanel = ManualContinuation = false;
    }

    internal void ContinuePartial(bool manual)
    {
        CanClosePanel = true;
        ManualContinuation = manual;
    }

    internal bool TryRepeatSentClick()
    {
        if (_repeatedSentClick) return false;
        _repeatedSentClick = true;
        return true;
    }

    internal bool SetSearchHint(string hint)
    {
        if (Info == null || Info.Hint == hint) return false;
        Info = Info with { Hint = hint };
        return true;
    }

    internal void Fail(string hint) => Info = Info! with { IsReading = false, Hint = hint };
    internal void PanelClosed()
    {
        Wheel = null;
        if (PanelRead) OpenedPanel = null;
        PanelRead = false;
        if (!AwaitingPanel && !OpenedPanel.HasValue) CanClosePanel = ManualContinuation = false;
    }
    internal void ApplyRead(RoundEnemyReadResult read, RoundEnemyReader? reader = null, string? mode = null)
    {
        var previous = Info!;
        _coveredPage = read;
        bool covered, complete;
        string[] names, bounties, leaders;
        if (read.Rows.Length > 0)
        {
            int offset = -1;
            if (!read.StartsAtTop && _connectedPage is { Rows.Length: > 0 } last)
            {
                int shared = read.OverlapStart(last);
                if (shared >= 0) offset = _pageStart + shared;
                else if (read.FollowsLeader(last)) offset = _entries.Count;
            }
            if (read.StartsAtTop) { _entries.Clear(); offset = 0; }
            else if (offset < 0 && read.LeaderContinuation &&
                RoundEnemyReadResult.OverlapsLeader(_connectedPage, read.ScrollTop, read.ScrollBottom))
                offset = _entries.Count;

            covered = offset >= 0;
            var entries = read.Rows.AsEnumerable();
            if (covered)
            {
                _pageStart = offset;
                for (int j = 0; j < read.Rows.Length; j++)
                {
                    var row = read.Rows[j];
                    int index = offset + j;
                    if (index == _entries.Count) _entries.Add(row);
                    else
                    {
                        var prior = _entries[index];
                        bool keepKind = !row.HasHeading && (prior.HasHeading ||
                            row.Kind == "敌人" && prior.Kind is "悬赏" or "领袖");
                        _entries[index] = row with { Name = row.Name ?? prior.Name, Kind = keepKind ? prior.Kind : row.Kind ?? prior.Kind,
                            HasHeading = row.HasHeading || prior.HasHeading,
                            Clipped = row.Clipped && prior.Clipped };
                    }
                }
                entries = _entries;
            }
            complete = covered && read.EndsAtBottom && !read.HasUnreadRows &&
                _entries.All(row => row.Name != null && row.Kind != null && !row.Clipped);
            names = entries.Where(row => row.Kind == "敌人" && row.Name != null).Select(row => row.Name!).ToArray();
            bounties = entries.Where(row => row.Kind == "悬赏" && row.Name != null).Select(row => row.Name!).ToArray();
            leaders = entries.Where(row => row.Kind == "领袖" && row.Name != null).Select(row => row.Name!).ToArray();
            if (!complete)
            {
                // Rewinding proves a new prefix. Keep names already seen on the disconnected
                // tail for display until the row sequence itself proves the whole roster.
                names = KeepObservedNames(names, previous.Names);
                bounties = KeepObservedNames(bounties, previous.Bounties);
                leaders = KeepObservedNames(leaders, previous.Leaders);
            }
        }
        else
        {
            bool overlaps = _connectedPage is { } page && (page.ScrollBottom == 0 || read.ScrollBottom == 0 ||
                read.ScrollTop < page.ScrollBottom && page.ScrollTop < read.ScrollBottom) && (read.Names.Intersect(page.Names, StringComparer.Ordinal).Any() ||
                read.Bounties.Intersect(page.Bounties, StringComparer.Ordinal).Any() || read.Leaders.Intersect(page.Leaders).Any());
            // A partly clipped final row is resolved when the next page includes its preceding name.
            bool connected = read.StartsAtTop || read.LeaderContinuation &&
                RoundEnemyReadResult.OverlapsLeader(_connectedPage, read.ScrollTop, read.ScrollBottom) || overlaps &&
                (_connectedPage?.UnreadTailAnchor is not { } anchor ||
                    Array.IndexOf(read.Names, anchor) is var at && at >= 0 && at + 1 < read.Names.Length);
            covered = connected && (!read.HasUnreadRows || read.UnreadTailAnchor is not null);

            complete = covered && !read.HasUnreadRows && read.EndsAtBottom &&
                (read.Names.Length > 0 || read.Leaders.Length > 0 || !read.StartsAtTop && (previous.Names.Count > 0 || previous.Leaders.Count > 0));
            bool replace = complete && read.StartsAtTop;
            names = replace ? read.Names : previous.Names.Union(read.Names, StringComparer.Ordinal).ToArray();
            bounties = previous.Bounties.Union(read.Bounties, StringComparer.Ordinal).ToArray();
            leaders = replace ? read.Leaders : previous.Leaders.Union(read.Leaders, StringComparer.Ordinal).ToArray();
        }
        if (leaders.Length > 0 && bounties.Length > 0)
            bounties = bounties.Where(name => !leaders.Contains(name)).ToArray();
        if (complete && !read.StartsAtTop && leaders.Length == 0 &&
            reader?.FindMergedBounty(mode, previous.Round, names) is { } bounty && !previous.Leaders.Contains(bounty))
        {
            names = names.Where(name => name != bounty).ToArray();
            bounties = [.. bounties, bounty];
        }
        if (covered) _connectedPage = read;
        Info = new(previous.Round, Array.AsReadOnly(names))
        {
            Bounties = Array.AsReadOnly(bounties),
            BountyLanes = read.BountyLanes.Count == 0 ? previous.BountyLanes :
                previous.BountyLanes.Concat(read.BountyLanes).GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.Last().Value),
            Leaders = leaders,
            VisibleRows = read.Rows.Length,
            NamedVisibleRows = read.Rows.Count(row => row.Name != null),
            ClippedRows = read.Rows.Count(row => row.Clipped),
            IsPartial = !complete,
            Hint = complete ? null : read.HasUnreadRows ? "有名称待确认，可点击「识别小怪」重试。"
                : !read.EndsAtBottom ? "尚未确认到底，向下滚动可继续补录。"
                : names.Count() == 0 && read.Leaders.Length == 0 && bounties.Count() > 0 ? "已读到悬赏，普通敌人名单待确认。"
                : "从面板顶部开始识别，滚动时保留上一屏的一项。"
        };
    }

    private static string[] KeepObservedNames(string[] current, IReadOnlyList<string> previous)
    {
        var remaining = current.GroupBy(name => name).ToDictionary(group => group.Key, group => group.Count());
        var result = current.ToList();
        foreach (var name in previous)
        {
            if (remaining.TryGetValue(name, out int count) && count > 0) remaining[name] = count - 1;
            else result.Add(name);
        }
        return result.ToArray();
    }

    internal void Reset()
    {
        OpenedPanel = null;
        Info = null;
        Cleared = AutoAttempted = AutoSkipLogged = _manualOpenAttempted = PanelRead = false;
        PendingReturn = null;
        ReturnWatch = null;
        Wheel = null;
        _entries.Clear();
        _connectedPage = null;
        _coveredPage = null;
        _autoRetries = 0;
        EndConfirmation();
        _repeatedSentClick = false;
        ManualVersion++;
        _retryAfter = default;
    }
}
