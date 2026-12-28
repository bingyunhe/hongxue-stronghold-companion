using System.Drawing;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    private PassiveMatchSnapshot? _passiveSnapshot;
    private (int Run, long Capture, long Match, long Sequence)? _activeBattle;
    private volatile ShopLayout? _passiveShop;
    private readonly PassiveShopPolicy.CloseProbe _closeProbe = new();
    private string? _shopLayoutSource;

    private bool _shopWakePending;
    private long? _endedGeneration;
    private CustomRosterReading? _passiveCustomOpening;
    public CustomRosterReading? PassiveCustomOpening { get { lock (_runLock) return Fusion.Diy.IsDefault ? null : _passiveCustomOpening; } }
    private long CaptureRevision => _getConnection?.Invoke().CaptureRevision ?? 0;

    // Read under _runLock. Recheck the capture even between ordinary scan ticks.
    private DualSourceFusion Fusion => _passiveSnapshot == null ? default :
        DualSourceFusion.Read(_passiveSnapshot, _runRevision, CaptureRevision);
    private bool PassiveSpectating { get { lock (_runLock) return Arbitration.Spectating; } }

    // Read under _runLock. A visual veto applies to this frame only, never to the next packet.
    private RecognitionArbitration Arbitration => ArbitrationFor(Fusion);

    private RecognitionArbitration ArbitrationFor(DualSourceFusion source) =>
        new(source, AutoRecognitionEnabled, _runEnded, _roundEnemyState.ManualPending,
            source.Preview != null && source.Preview == _dismissedPreview,
            PassiveMapLocked: _manualBoardView == null && _passiveBoardView != null,
            KnownMap: BoardRecognizer?.KnownMap != null);

    private RecognitionArbitration FrameArbitration(bool visualSpectating = false)
    {
        lock (_runLock) return Arbitration with { VisualSpectating = visualSpectating };
    }

    private RecognitionDecision _lastShop, _lastEconomy, _lastBoard, _lastEnemies, _lastOpening;

    private static void LogSource(string capability, ref RecognitionDecision last, RecognitionDecision next,
        RecognitionDecision? previous = null)
    {
        if (last.Reason != null && previous == next) return;
        if (last.DisplaySource == next.DisplaySource && last.TriggerMode == next.TriggerMode && last.Reason == next.Reason) return;
        AppLogger.Info("RecognitionSource", $"capability={capability} from={last.DisplaySource} to={next.DisplaySource} trigger={next.TriggerMode} reason={next.Reason}");
        last = next;
    }

    // A money-only update must not undo the last frame's visual veto. Wait for the
    // measured shop layout before reporting a pending anchor as a successful switch.
    private void LogSources(in RecognitionArbitration view, RecognitionArbitration? previous = null, bool locating = false)
    {
        if (!locating) LogSource("shop", ref _lastShop, view.Shop, previous?.Shop);
        LogSource("economy", ref _lastEconomy, view.Economy, previous?.Economy);
        LogSource("board", ref _lastBoard, view.Board, previous?.Board);
        LogSource("enemies", ref _lastEnemies, view.Enemies, previous?.Enemies);
        LogSource("opening", ref _lastOpening, view.Opening, previous?.Opening);
    }

    public EnemyResult? PassiveOpeningEnemies { get { lock (_runLock) return Fusion.OpeningEnemies; } }
    public event Action<EnemyResult>? OpeningEnemiesDetected;

    // Keep the last independent HUD reading for fallback.
    public ShopEconomy? VisualEconomy { get { lock (_runLock) return _economy.Current; } }
    public event Action? VisualEconomyChanged;
    public bool TerminalLevelRestored { get { lock (_runLock) return Fusion.Level == null && _terminalTracker.IsRestored; } }

    public void ApplyPassiveSnapshot(PassiveMatchSnapshot? snapshot) => ApplyPassiveSnapshot(snapshot, refresh: false);

    public void RefreshPassiveContext() => ApplyPassiveSnapshot(null, refresh: true);

    private void ApplyPassiveSnapshot(PassiveMatchSnapshot? snapshot, bool refresh)
    {
        if (snapshot is { ViewOwnership: ViewOwnership.Own, Round.Value.Phase: 7 or 8,
            Round.Freshness: DataFreshness.Complete })
        {
            EndRun(snapshot.RunRevision, snapshot);
            return;
        }
        if (_runEnded && snapshot != null) ResetEconomy(snapshot);
        ShopEconomy? current;
        bool changed, fieldChanged, levelChanged, previewChanged, mapChanged;
        bool regulationChanged, shopChanged, resumeOverlay = false, stoppedReading = false;
        CustomRosterReading? custom = null;
        EnemyResult? opening;
        FieldOwnership? ownership;
        int level;
        lock (_runLock)
        {
            if (_disposed) return;
            if (_idleNoMatchScans != 0 && !IsCurrentCapture(_lastConnection, _lastCaptureRevision)) WakeFromIdle();
            if (refresh && (_passiveSnapshot == null || _passiveSnapshot.RunRevision == _runRevision &&
                _passiveSnapshot.CaptureRevision == CaptureRevision)) return;
            var before = _passiveSnapshot == null ? default : DualSourceFusion.Read(_passiveSnapshot,
                _passiveSnapshot.RunRevision, _passiveSnapshot.CaptureRevision);
            var next = DualSourceFusion.Read(snapshot, _runRevision, CaptureRevision);
            if (snapshot != null && snapshot.ViewOwnership != ViewOwnership.Unknown &&
                (snapshot.RunRevision < _runRevision || snapshot.CaptureRevision < CaptureRevision)) return;
            if (snapshot is { Events: 0, MatchGeneration: 0, ViewOwnership: ViewOwnership.Unknown }) _endedGeneration = null;
            if (next.View == ViewOwnership.Own &&
                (next.MatchGeneration <= _endedGeneration || next.MatchGeneration < before.MatchGeneration)) return;
            var previousEnemies = CurrentRoundEnemiesLocked(before);
            _passiveSnapshot = next.View == ViewOwnership.Unknown ? null : snapshot;
            if (_passiveSnapshot != null) WakeFromIdle();
            previewChanged = previousEnemies != CurrentRoundEnemiesLocked(next);
            // A real loss also clears the identity needed to verify a settlement.
            if (!refresh)
                _activeBattle = next.Round?.Phase == null ? null :
                    (snapshot!.RunRevision, snapshot.CaptureRevision, next.MatchGeneration, snapshot.BattleSequence);
            if (before == next && !previewChanged) return;
            var previous = ArbitrationFor(before);
            regulationChanged = before.MergeRegulation(_regulationLevel) != next.MergeRegulation(_regulationLevel);
            if (next.Diy.IsDefault) _passiveCustomOpening = null;
            else if (before.MatchGeneration != next.MatchGeneration || before.Diy.IsDefault ||
                !before.Diy.AsSpan().SequenceEqual(next.Diy.AsSpan()))
                custom = _passiveCustomOpening = next.CustomOpening();
            var shop = ArbitrationFor(next).Shop;
            if (before.MatchGeneration != next.MatchGeneration || before.Round?.Round != next.Round?.Round ||
                before.ShopSize != next.ShopSize || !shop.Needs(FrameEvidence.LocateAnchor))
                _closeProbe.Reset();
            shopChanged = UpdatePassiveShop(PassiveShopPolicy.OnPassiveSnapshot(before, next, _passiveShop,
                _pauseBanScreenDetection || _banScreenActive, _shopReader.Theme, shop));
            mapChanged = before.MapId != next.MapId;
            if (mapChanged)
            {
                _passiveBoardView = next.MapId == null ? null : _mapSearch?.ForMapId(next.MapId);
                if (_passiveBoardView != null && _boardView?.KnownMap?.Id != next.MapId) _boardView = null;
                _mapRetry = null;
                _checkedFrame = null;
                // A stage ID identifies terrain, never a camera, side or projection.
                if (ManualMap == null && _board.Current?.Map.Id != ConfirmedMap?.Id) _board.Reset();
            }
            if (before.Preview != null && next.Preview == null)
            {
                _checkedFrame = null;
                _nextRoundEnemyProbe = default;
            }
            opening = before.OpeningEnemies != next.OpeningEnemies ? next.OpeningEnemies : null;
            current = next.Merge(_economy.Current);
            changed = before.Merge(_economy.Current) != current ||
                (before.Round == null) != (next.Round == null) || (before.Economy == null) != (next.Economy == null);
            level = next.Level ?? _terminalTracker.Level ?? 0;
            levelChanged = before.Level != next.Level && (_gameState.TerminalLevel != level || _terminalTracker.IsRestored);
            if (levelChanged) _gameState.TerminalLevel = level;
            ownership = UpdatePassiveRoster(before, next);
            bool battleChanged = before.Battle != next.Battle;
            if (mapChanged || battleChanged || before.MatchGeneration != next.MatchGeneration || next.ShopSize == 0)
                _staticBoard = null;
            if (battleChanged || before.HasCompleteEconomy && !next.HasCompleteEconomy)
            {
                _checkedFrame = null;
                _nextEconomyRead = DateTime.MinValue;
            }
            if (battleChanged)
            {
                _mapRetry = null;
                _windowBoardRetryMs = 0;
                _nextWindowBoardRead = 0;
                _purchaseShopOpen = false;
                _bufferedPanel = null;
                if (next.Battle && (_roundEnemyState.ManualPending || _roundEnemyState.AwaitingPanel ||
                    _roundEnemyState.ReturnWatch != null || _placementOverlayPaused))
                {
                    _roundEnemyState.StopReading("已进入战斗，已结束小怪识别。");
                    stoppedReading = true;
                    resumeOverlay = _placementOverlayPaused;
                    _placementOverlayPaused = false;
                }
            }
            bool sourceChanged = before.Roster.IsDefault != next.Roster.IsDefault || battleChanged;
            if (sourceChanged)
            {
                _purchases.Reset("roster-source-changed");
                _purchaseEconomy = null;
                _namedShelf = null;
                _sampleChangingShelf = false;
                _liveState?.CancelShelfConfirmation();
            }
            var view = ArbitrationFor(next);
            if (sourceChanged || previous.Enemies.TriggerMode != view.Enemies.TriggerMode) UpdateScanInterval();
            LogSources(view, previous);
            fieldChanged = ownership != null || !before.Roster.IsDefault && next.Roster.IsDefault ||
                before.View != next.View && _fieldObservations.Length > 0;
            if (next.View == ViewOwnership.Spectating && before.View != next.View)
            {
                _reviewNames = null;
                RecognitionDiagnostics.Samples.ClearRecent();
            }
        }
        if (shopChanged) GameStateUpdated?.Invoke(_gameState);
        if (regulationChanged) RegulationLevelChanged?.Invoke();
        if (custom != null) CustomOpeningRead?.Invoke(custom, snapshot!.CaptureRevision, snapshot.RunRevision);
        if (mapChanged) BoardChanged?.Invoke(CurrentBoard);
        if (changed) EconomyChanged?.Invoke(current);
        if (opening != null) OpeningEnemiesDetected?.Invoke(opening);
        if (previewChanged || stoppedReading) RoundEnemiesChanged?.Invoke();
        if (resumeOverlay) PlacementOverlayPauseChanged?.Invoke();
        if (levelChanged) TerminalLevelChanged?.Invoke(level);
        if (fieldChanged) PublishField(ownership);
    }

    // Authoritative removals must not pass through the OCR missed-frame grace period.
    private bool SetPassiveShop(ShopLayout? layout, List<ShopItem> items)
    {
        _passiveShop = layout;
        if (!_disposed) _shopCloseTimer.Enabled = CanProbeShopClose;
        _stabilizer.Reset();
        if (items.Count == _gameState.ShopItems.Count && items.Zip(_gameState.ShopItems).All(p =>
            p.First.Id == p.Second.Id && p.First.Price == p.Second.Price && p.First.OcrRegion == p.Second.OcrRegion)) return false;
        _gameState.ShopItems = items;
        return true;
    }

    // Called under _runLock. Only an active scanner with a fresh, own preparation shelf may capture.
    private bool CanWatchShop => !_disposed && _scanTimer.Enabled && !_pauseBanScreenDetection && !_banScreenActive &&
        Arbitration.Shop.TriggerMode == TriggerMode.EventWake;

    private bool CanProbeShopClose => _passiveShop != null && !_closeProbe.Suspended && CanWatchShop;

    private void TryWakeShop()
    {
        if (!_shopWakePending) return;
        if (!CanWatchShop || _passiveShop != null || _manualField != 0)
        {
            _shopWakePending = false;
            return;
        }
        // A running scan may locate this shelf itself. Coalesce intervening changes until it exits.
        if (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0) return;
        _shopWakePending = false;
        _ = Task.Run(LocateNewShelfAsync);
    }

    private async Task LocateNewShelfAsync()
    {
        try
        {
            GameConnectionService? connection;
            DualSourceFusion observed;
            int run;
            long revision;
            var dialog = DesktopDialogEpoch;
            lock (_runLock)
            {
                if (!CanWatchShop || _passiveShop != null || _manualField != 0) return;
                connection = _getConnection?.Invoke();
                if (connection is { IsAdb: false } && (dialog & 1) != 0) return;
                run = _runRevision;
                revision = CaptureRevision;
                observed = Fusion;
            }
            var (bytes, _) = CaptureForScan();
            if (bytes == null || !IsCurrentCapture(connection, revision) ||
                connection is { IsAdb: false } && dialog != DesktopDialogEpoch) return;
            if (BmpPixels.TryRead(ImageBytes.ToBmp(bytes)) is { } pixels && !BoardRecognizer.BoardControls(pixels).Spectating)
                await ReadPassiveShopAsync(pixels, connection, run, revision, observed);
        }
        catch (Exception ex)
        {
            AppLogger.RecognitionFailure("OcrScanner", "locate-shop", ex.ToString());
        }
        finally
        {
            lock (_runLock)
            {
                Interlocked.Exchange(ref _scanning, 0);
                TryWakeShop();
            }
        }
    }

    private void ProbeShopClose()
    {
        ShopReader.ShopButton button;
        GameConnectionService? connection;
        long revision;
        int run;
        lock (_runLock)
        {
            var anchor = _shopReader.OpenButton;
            if (!PassiveShopPolicy.CanProbeClose(CanProbeShopClose, _capturingShop, _scanning != 0, _manualField != 0,
                _passiveShop, anchor?.Layout)) return;
            button = anchor!;
            connection = _getConnection?.Invoke();
            revision = CaptureRevision;
            run = _runRevision;
            _capturingShop = true;
        }
        try
        {
            bool? visible = connection != null ? VisibleShopButton(connection, button) :
                _captureScreen() is { } bytes && BmpPixels.TryRead(bytes) is { } frame ? button.Matches(frame) : null;
            lock (_runLock)
            {
                var action = _closeProbe.Observe(CanProbeShopClose, _scanning != 0, _manualField != 0,
                    _passiveShop, button, _runRevision == run && IsCurrentCapture(connection, revision),
                    ReferenceEquals(button, _shopReader.OpenButton), visible, CaptureTick());
                if (action == CloseProbeAction.Keep || !SetPassiveShop(null, [])) return;
            }
            GameStateUpdated?.Invoke(_gameState);
        }
        catch (Exception ex)
        {
            AppLogger.RecognitionFailure("OcrScanner", "shop-button", ex.ToString());
        }
        finally { lock (_runLock) _capturingShop = false; }
    }

    // Both PC and emulator overlays use this viewport. Never request an ADB screencap on the fast timer.
    private static bool? VisibleShopButton(GameConnectionService connection, ShopReader.ShopButton button)
    {
        var game = connection.FindGameWindow();
        if (game == IntPtr.Zero || User32.GetForegroundWindow() != game ||
            connection.GetViewport(game) is not { Width: > 0, Height: > 0 } view) return null;
        var box = button.Box;
        double sx = (double)view.Width / button.Layout.Width, sy = (double)view.Height / button.Layout.Height;
        var area = Rectangle.FromLTRB(view.Left + (int)Math.Round(box.Left * sx), view.Top + (int)Math.Round(box.Top * sy),
            view.Left + (int)Math.Round(box.Right * sx), view.Top + (int)Math.Round(box.Bottom * sy));
        if (area.Width < 1 || area.Height < 1 || User32.GetAncestor(User32.WindowFromPoint(new()
            { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 }), 2) != game) return null;
        using var crop = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        try
        {
            using var g = Graphics.FromImage(crop);
            g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        if (User32.GetForegroundWindow() != game || !view.Equals(connection.GetViewport(game))) return null;
        return button.Matches(BmpPixels.TryRead(ImageBytes.Encode(crop))!, cropped: true);
    }

    private bool UpdatePassiveShop(in PassiveShopPolicy.SnapshotResult result)
    {
        bool changed = result.Action != SnapshotAction.Keep && SetPassiveShop(result.Layout, result.Items ?? []);
        if (result.ShouldWake)
        {
            _shopWakePending = true;
            TryWakeShop();
        }
        return changed;
    }

    private void InvalidateShopLayout()
    {
        lock (_runLock)
        {
            if (_passiveShop == null || !SetPassiveShop(null, [])) return;
        }
        GameStateUpdated?.Invoke(_gameState);
    }

    private void LogShopLayout(string source)
    {
        if (_shopLayoutSource == source) return;
        _shopLayoutSource = source;
        AppLogger.Info("ShopLayout", $"source={source}");
    }

    private async Task<PassiveShopPolicy.LocateResult> ReadPassiveShopAsync(BmpPixels pixels, GameConnectionService? connection,
        int run, long capture, DualSourceFusion observed)
    {
        var theme = _shopReader.Theme;
        var layout = await _shopReader.LocateAsync(pixels, observed.ShopSize);
        bool changed, enteredBackoff = false;
        PassiveShopPolicy.LocateResult result;
        lock (_runLock)
        {
            bool valid = !_disposed && !_pauseBanScreenDetection && !_banScreenActive &&
                _runRevision == run && IsCurrentCapture(connection, capture);
            result = PassiveShopPolicy.OnLocateCompleted(observed, Arbitration, layout, _passiveShop,
                theme, _shopReader.Theme, valid, CanWatchShop);
            if (result.ThemeChanged) LogSource("shop", ref _lastShop, PassiveShopPolicy.ThemeChange);
            if (result.ShopDecision is { } shop) LogSource("shop", ref _lastShop, shop);
            if (result.Action is LocateAction.Takeover or LocateAction.Close)
                enteredBackoff = _closeProbe.OnLocated(result.Layout, CaptureTick());
            else if (result.ClearExisting || result.ThemeChanged)
                _closeProbe.Reset();
            changed = result.Items != null ? SetPassiveShop(result.Layout, result.Items) :
                result.ClearExisting && SetPassiveShop(null, []);
            if (result.Rewake) _shopWakePending = true;
        }
        if (enteredBackoff)
            AppLogger.Info("ShopCloseProbe", $"round={observed.Round?.Round} same layout reopened within 2s, using regular scans");
        if (result.Layout is { } accepted)
            LogShopLayout(accepted.Estimated ? "passive-anchor" : _shopReader.HasLockedLayout ? "passive-locked" : "passive-measured");
        if (changed) GameStateUpdated?.Invoke(_gameState);
        return result;
    }

    internal void ObserveTerminalLevel(int? level)
    {
        int confirmed;
        lock (_runLock)
        {
            if (!TryConfirmTerminalLevel(level, out confirmed)) return;
        }
        PublishTerminalLevel(confirmed);
    }

    private bool TryConfirmTerminalLevel(int? level, out int confirmed)
    {
        confirmed = 0;
        if (!_terminalTracker.Observe(level) || Fusion.Level != null) return false;
        confirmed = _terminalTracker.Level!.Value;
        _gameState.TerminalLevel = confirmed;
        return true;
    }

    private void PublishTerminalLevel(int confirmed)
    {
        AppLogger.Info("Terminal", $"Terminal level {confirmed}");
        TerminalLevelChanged?.Invoke(confirmed);
    }
}
