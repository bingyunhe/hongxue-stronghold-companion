using System.Drawing;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    private PassiveMatchSnapshot? _passiveSnapshot;
    private volatile ShopLayout? _passiveShop;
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

    public void ApplyPassiveSnapshot(PassiveMatchSnapshot? snapshot)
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
            var before = _passiveSnapshot == null ? default : DualSourceFusion.Read(_passiveSnapshot,
                _passiveSnapshot.RunRevision, _passiveSnapshot.CaptureRevision);
            var next = DualSourceFusion.Read(snapshot, _runRevision, CaptureRevision);
            if (snapshot != null && snapshot.ViewOwnership != ViewOwnership.Unknown &&
                (snapshot.RunRevision < _runRevision || snapshot.CaptureRevision < CaptureRevision)) return;
            if (snapshot is { Events: 0, MatchGeneration: 0, ViewOwnership: ViewOwnership.Unknown }) _endedGeneration = null;
            if (next.View == ViewOwnership.Own &&
                (next.MatchGeneration <= _endedGeneration || next.MatchGeneration < before.MatchGeneration)) return;
            _passiveSnapshot = next.View == ViewOwnership.Unknown ? null : snapshot;
            if (before == next) return;
            var previous = ArbitrationFor(before);
            regulationChanged = before.MergeRegulation(_regulationLevel) != next.MergeRegulation(_regulationLevel);
            if (next.Diy.IsDefault) _passiveCustomOpening = null;
            else if (before.MatchGeneration != next.MatchGeneration || before.Diy.IsDefault ||
                !before.Diy.AsSpan().SequenceEqual(next.Diy.AsSpan()))
                custom = _passiveCustomOpening = next.CustomOpening();
            shopChanged = UpdatePassiveShop(before, next);
            if (_passiveShop == null && ArbitrationFor(next).Shop.TriggerMode == TriggerMode.EventWake &&
                (before.MatchGeneration != next.MatchGeneration || before.Round != next.Round ||
                 before.ShopSize != next.ShopSize || before.ShopFailure() != null ||
                 !before.Economy!.Slots.AsSpan().SequenceEqual(next.Economy!.Slots.AsSpan())))
            {
                _shopWakePending = true;
                TryWakeShop();
            }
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
            previewChanged = before.Preview != next.Preview;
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
        if (!_disposed) _shopCloseTimer.Enabled = layout != null && CanWatchShop;
        _stabilizer.Reset();
        if (items.Count == _gameState.ShopItems.Count && items.Zip(_gameState.ShopItems).All(p =>
            p.First.Id == p.Second.Id && p.First.Price == p.Second.Price && p.First.OcrRegion == p.Second.OcrRegion)) return false;
        _gameState.ShopItems = items;
        return true;
    }

    // Called under _runLock. Only an active scanner with a fresh, own preparation shelf may capture.
    private bool CanWatchShop => !_disposed && _scanTimer.Enabled && !_pauseBanScreenDetection && !_banScreenActive &&
        Arbitration.Shop.TriggerMode == TriggerMode.EventWake;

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
            if (!CanWatchShop || _passiveShop == null || _capturingShop || _scanning != 0 || _manualField != 0 ||
                _shopReader.OpenButton is not { } anchor || anchor.Layout != _passiveShop) return;
            button = anchor;
            connection = _getConnection?.Invoke();
            revision = CaptureRevision;
            run = _runRevision;
            _capturingShop = true;
        }
        try
        {
            if (connection == null)
            {
                // An injected BMP source has no desktop viewport. Read only the confirmed rectangle.
                if (_captureScreen() is not { } bytes || BmpPixels.TryRead(bytes) is not { } frame || button.Matches(frame)) return;
            }
            else if (VisibleShopButton(connection, button) != false) return;
            lock (_runLock)
            {
                if (!CanWatchShop || _runRevision != run || !IsCurrentCapture(connection, revision) ||
                    _scanning != 0 || _manualField != 0 || !ReferenceEquals(button, _shopReader.OpenButton) ||
                    _passiveShop != button.Layout || !SetPassiveShop(null, [])) return;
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

    private bool UpdatePassiveShop(DualSourceFusion before, DualSourceFusion next)
    {
        if (next.View == ViewOwnership.Spectating || next.Round?.Phase is not (null or 3 or 102) ||
            before.Round?.Phase is 3 or 102 && next.Round?.Phase is not (3 or 102))
            return SetPassiveShop(null, []);
        if (_passiveShop is not { } layout) return false;
        if (_pauseBanScreenDetection || _banScreenActive || !ArbitrationFor(next).ShopFor(layout).Needs(FrameEvidence.LocateAnchor) ||
            before.MatchGeneration != next.MatchGeneration || before.Round?.Round != next.Round?.Round ||
            layout.Theme != _shopReader.Theme)
            return SetPassiveShop(null, []);
        if (before.Diy == next.Diy && before.Economy!.Slots.AsSpan().SequenceEqual(next.Economy!.Slots.AsSpan())) return false;
        return next.ShopItems(layout) is { } items ? SetPassiveShop(layout, items) : SetPassiveShop(null, []);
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

    private enum PassiveShopStatus { Fallback, Handled, Discard }
    private readonly record struct PassiveShopResult(PassiveShopStatus Status, List<ShopItem>? Items = null);

    private async Task<PassiveShopResult> ReadPassiveShopAsync(BmpPixels pixels, GameConnectionService? connection,
        int run, long capture, DualSourceFusion observed)
    {
        var theme = _shopReader.Theme;
        var layout = await _shopReader.LocateAsync(pixels, observed.ShopSize);
        bool changed;
        List<ShopItem>? items;
        lock (_runLock)
        {
            var view = Arbitration;
            var current = view.Source;
            if (_disposed || _runEnded || !AutoRecognitionEnabled || _pauseBanScreenDetection || _banScreenActive ||
                _runRevision != run || !IsCurrentCapture(connection, capture)) return new(PassiveShopStatus.Discard);
            if (_shopReader.Theme != theme || _passiveShop != null && _passiveShop.Theme != theme)
                LogSource("shop", ref _lastShop, new(DisplaySource.None, FrameEvidence.LocateAnchor, TriggerMode.EventWake, "theme-changed"));
            if (_shopReader.Theme != theme)
            {
                if (CanWatchShop) _shopWakePending = true;
                return new(PassiveShopStatus.Discard);
            }
            if (current.View == ViewOwnership.Unknown) return new(PassiveShopStatus.Fallback);
            if (current.View != ViewOwnership.Own || current.MatchGeneration != observed.MatchGeneration ||
                current.Round?.Phase is not (3 or 102) || current.Round.Round != observed.Round!.Round)
                return new(PassiveShopStatus.Discard);
            var shop = view.ShopFor(layout);
            LogSource("shop", ref _lastShop, shop);
            // A closed shelf is authoritative. Missing edges on an open shelf use the button estimate.
            items = !shop.Needs(FrameEvidence.LocateAnchor) ? null : layout != null ? current.ShopItems(layout) : [];
            changed = items != null ? SetPassiveShop(layout, items) :
                _passiveShop != null && SetPassiveShop(null, []);
        }
        if (items != null && layout != null)
            LogShopLayout(layout.Estimated ? "passive-anchor" : _shopReader.HasLockedLayout ? "passive-locked" : "passive-measured");
        if (changed) GameStateUpdated?.Invoke(_gameState);
        return items == null ? new(PassiveShopStatus.Fallback) : new(PassiveShopStatus.Handled, items);
    }

    public void RefreshPassiveContext()
    {
        lock (_runLock)
        {
            if (_passiveSnapshot == null || _passiveSnapshot.RunRevision == _runRevision &&
                _passiveSnapshot.CaptureRevision == CaptureRevision) return;
        }
        ApplyPassiveSnapshot(null);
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
