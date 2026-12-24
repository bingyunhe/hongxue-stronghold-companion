namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    private const string RunEndedMessage = "本局已结束，等待新对局。";
    private volatile bool _runEnded;
    public bool RunEnded => _runEnded;

    private void EndRun()
    {
        lock (_runLock)
        {
            _runEnded = true;
            _runRevision++;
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
