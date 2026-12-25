using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    private PassiveMatchSnapshot? _passiveSnapshot;
    private volatile ShopLayout? _passiveShop;
    private long? _endedGeneration;
    private CustomRosterReading? _passiveCustomOpening;
    public CustomRosterReading? PassiveCustomOpening { get { lock (_runLock) return Fusion.Diy.IsDefault ? null : _passiveCustomOpening; } }
    private bool HasPassiveOpening { get { lock (_runLock) return Fusion.HasOpening; } }
    private long CaptureRevision => _getConnection?.Invoke().CaptureRevision ?? 0;

    // Read under _runLock. Recheck the capture even between ordinary scan ticks.
    private DualSourceFusion Fusion => _passiveSnapshot == null ? default :
        DualSourceFusion.Read(_passiveSnapshot, _runRevision, CaptureRevision);
    private bool PassiveSpectating { get { lock (_runLock) return Fusion.View == ViewOwnership.Spectating; } }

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
        bool regulationChanged, shopChanged;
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
            regulationChanged = before.MergeRegulation(_regulationLevel) != next.MergeRegulation(_regulationLevel);
            if (next.Diy.IsDefault) _passiveCustomOpening = null;
            else if (before.MatchGeneration != next.MatchGeneration || before.Diy.IsDefault ||
                !before.Diy.AsSpan().SequenceEqual(next.Diy.AsSpan()))
                custom = _passiveCustomOpening = next.CustomOpening();
            shopChanged = UpdatePassiveShop(before, next);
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
            opening = before.OpeningEnemies != next.OpeningEnemies ? next.OpeningEnemies : null;
            current = next.Merge(_economy.Current);
            changed = before.Merge(_economy.Current) != current ||
                (before.Round == null) != (next.Round == null) || (before.Economy == null) != (next.Economy == null);
            level = next.Level ?? _terminalTracker.Level ?? 0;
            levelChanged = before.Level != next.Level && (_gameState.TerminalLevel != level || _terminalTracker.IsRestored);
            if (levelChanged) _gameState.TerminalLevel = level;
            ownership = UpdatePassiveRoster(before, next);
            bool battleChanged = before.Battle != next.Battle;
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
            }
            if (before.Roster.IsDefault != next.Roster.IsDefault || battleChanged)
            {
                _purchases.Reset("roster-source-changed");
                _purchaseEconomy = null;
                _namedShelf = null;
                _sampleChangingShelf = false;
                _liveState?.CancelShelfConfirmation();
                UpdateScanInterval();
            }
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
        if (previewChanged) RoundEnemiesChanged?.Invoke();
        if (levelChanged) TerminalLevelChanged?.Invoke(level);
        if (fieldChanged) PublishField(ownership);
    }

    // Authoritative removals must not pass through the OCR missed-frame grace period.
    private bool SetPassiveShop(ShopLayout? layout, List<ShopItem> items)
    {
        _passiveShop = layout;
        _stabilizer.Reset();
        if (items.Count == _gameState.ShopItems.Count && items.Zip(_gameState.ShopItems).All(p =>
            p.First.Id == p.Second.Id && p.First.Price == p.Second.Price && p.First.OcrRegion == p.Second.OcrRegion)) return false;
        _gameState.ShopItems = items;
        return true;
    }

    private bool UpdatePassiveShop(DualSourceFusion before, DualSourceFusion next)
    {
        if (next.View == ViewOwnership.Spectating || next.Round?.Phase is not (null or 3 or 102) ||
            before.Round?.Phase is 3 or 102 && next.Round?.Phase is not (3 or 102))
            return SetPassiveShop(null, []);
        if (_passiveShop is not { } layout) return false;
        if (!AutoRecognitionEnabled || _pauseBanScreenDetection || _banScreenActive ||
            before.MatchGeneration != next.MatchGeneration || before.Round?.Round != next.Round?.Round ||
            layout.Theme != _shopReader.Theme || !layout.Fits(next.ShopSize))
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

    private async Task<List<ShopItem>?> ReadPassiveShopAsync(BmpPixels pixels, int run, long capture)
    {
        DualSourceFusion observed;
        lock (_runLock) observed = Fusion;
        if (observed.ShopSize == 0) return null;
        var layout = await _shopReader.LocateAsync(pixels, observed.ShopSize);
        bool changed;
        List<ShopItem>? items;
        lock (_runLock)
        {
            var current = Fusion;
            if (_disposed || !AutoRecognitionEnabled || _pauseBanScreenDetection || _banScreenActive ||
                _runRevision != run || capture != CaptureRevision || current.MatchGeneration != observed.MatchGeneration ||
                current.Round?.Round != observed.Round?.Round || current.ShopSize == 0) return null;
            items = layout != null ? current.ShopItems(layout) : _shopReader.IsShopOpen ? null : [];
            changed = items != null ? SetPassiveShop(layout, items) :
                _passiveShop != null && SetPassiveShop(null, []);
        }
        if (changed) GameStateUpdated?.Invoke(_gameState);
        return items;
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
            if (!_terminalTracker.Observe(level) || Fusion.Level != null) return;
            confirmed = _terminalTracker.Level!.Value;
            _gameState.TerminalLevel = confirmed;
        }
        AppLogger.Info("Terminal", $"Terminal level {confirmed}");
        TerminalLevelChanged?.Invoke(confirmed);
    }
}
