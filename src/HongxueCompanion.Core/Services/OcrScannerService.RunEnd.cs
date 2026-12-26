using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    private const string RunEndedMessage = "本局已结束，等待新对局。";
    private volatile bool _runEnded;
    public bool RunEnded => _runEnded;

    private void EndRun(int run, PassiveMatchSnapshot? ending = null)
    {
        lock (_runLock)
        {
            if (_disposed || _runEnded || run != _runRevision) return;
            if (ending != null)
            {
                if (_activeBattle is not { } battle || battle.Run < _lastRunReset ||
                    ending.CaptureRevision != CaptureRevision || battle.Capture != ending.CaptureRevision ||
                    battle.Match != ending.MatchGeneration || ending.MatchGeneration <= _endedGeneration ||
                    ending.BattleSequence < battle.Sequence) return;
                _endedGeneration = ending.MatchGeneration;
            }
            _runEnded = true;
            _lastRunReset = ++_runRevision;
            _purchases.Reset("run-ended");
            _purchaseEconomy = null;
            _purchaseShopOpen = false;
            _namedShelf = null;
            _bufferedPanel = null;
            _roundEnemyState.EndConfirmation();
            _roundEnemyState.OpenedPanel = null;
            if (_roundEnemyState.Info?.IsReading == true) _roundEnemyState.Fail(RunEndedMessage);
            _placementOverlayPaused = false;
            _informationState = new();
            _manualBoardView = null;
            _boardView = null;
            _board.Reset();
            _stabilizer.Reset();
            _gameState.ShopItems = [];
            UpdateScanInterval();
        }
        RefreshPassiveContext();
        BoardChanged?.Invoke(null);
        GameStateUpdated?.Invoke(_gameState);
        RoundEnemiesChanged?.Invoke();
        AppLogger.Info("Run", RunEndedMessage);
    }
}
