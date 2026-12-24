using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    private PassiveMatchSnapshot? _passiveSnapshot;
    private long CaptureRevision => _getConnection?.Invoke().CaptureRevision ?? 0;

    // Read under _runLock. Recheck the capture even between ordinary scan ticks.
    private DualSourceFusion Fusion => _passiveSnapshot == null ? default :
        DualSourceFusion.Read(_passiveSnapshot, _runRevision, CaptureRevision);
    private bool PassiveSpectating { get { lock (_runLock) return Fusion.View == ViewOwnership.Spectating; } }

    public EnemyResult? PassiveOpeningEnemies { get { lock (_runLock) return Fusion.OpeningEnemies; } }
    public event Action<EnemyResult>? OpeningEnemiesDetected;

    // The purchase detector and board recognition keep reading the visual HUD.
    public ShopEconomy? VisualEconomy { get { lock (_runLock) return _economy.Current; } }
    public event Action? VisualEconomyChanged;
    public bool TerminalLevelRestored { get { lock (_runLock) return Fusion.Level == null && _terminalTracker.IsRestored; } }

    public void ApplyPassiveSnapshot(PassiveMatchSnapshot? snapshot)
    {
        ShopEconomy? current;
        bool changed, fieldChanged, levelChanged, previewChanged, mapChanged;
        EnemyResult? opening;
        FieldOwnership? ownership;
        int level;
        lock (_runLock)
        {
            if (_disposed) return;
            var before = _passiveSnapshot == null ? default : DualSourceFusion.Read(_passiveSnapshot,
                _passiveSnapshot.RunRevision, _passiveSnapshot.CaptureRevision);
            var next = DualSourceFusion.Read(snapshot, _runRevision, CaptureRevision);
            _passiveSnapshot = next.View == ViewOwnership.Unknown ? null : snapshot;
            if (before == next) return;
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
            fieldChanged = ownership != null || !before.Roster.IsDefault && next.Roster.IsDefault ||
                before.View != next.View && _fieldObservations.Length > 0;
            if (next.View == ViewOwnership.Spectating && before.View != next.View)
            {
                _reviewNames = null;
                RecognitionDiagnostics.Samples.ClearRecent();
            }
        }
        if (mapChanged) BoardChanged?.Invoke(CurrentBoard);
        if (changed) EconomyChanged?.Invoke(current);
        if (opening != null) OpeningEnemiesDetected?.Invoke(opening);
        if (previewChanged) RoundEnemiesChanged?.Invoke();
        if (levelChanged) TerminalLevelChanged?.Invoke(level);
        if (fieldChanged) PublishField(ownership);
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
