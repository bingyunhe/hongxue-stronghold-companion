using System.Drawing;
using HongxueCompanion.Core.Interop;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    // Coordinates are relative to the captured client, never to the outer window.
    internal Func<GameConnectionService, Point, Size, long, string?> CoverAt { get; init; } = DesktopCoverAt;
    public event Action<int, int, long, string>? EnemyObstructed;
    private int _desktopDialogEpoch;
    public int DesktopDialogEpoch => Volatile.Read(ref _desktopDialogEpoch);
    public void SetDesktopDialogVisible(bool visible)
    {
        if (((DesktopDialogEpoch & 1) != 0) != visible)
            Interlocked.Increment(ref _desktopDialogEpoch);
    }
    public event Action<string>? FieldObstructed;
    public event Action<string>? InformationCaptureStatus;
    public event Action<string>? PassiveCaptureStatus;

    public static string? DesktopCoverAt(GameConnectionService connection, Point point, Size frame, long revision)
    {
        var hit = DesktopWindowAt(connection, point, frame, revision);
        return string.IsNullOrEmpty(hit) ? null : hit;
    }

    // Empty means the game was hit. Null means this observation cannot establish ownership.
    internal static string? DesktopWindowAt(GameConnectionService connection, Point point, Size frame, long revision)
    {
        if (connection.IsAdb || connection.CaptureRevision != revision) return null;
        var game = connection.FindGameWindow();
        if (game == IntPtr.Zero || User32.IsIconic(game) || User32.GetClientRectScreen(game) is not { } rect ||
            frame.Width <= 0 || frame.Height <= 0 || Math.Abs(rect.Width * (double)frame.Height / frame.Width - rect.Height) > 2 ||
            point.X < 0 || point.Y < 0 || point.X >= frame.Width || point.Y >= frame.Height) return null;
        var foreground = User32.GetForegroundWindow();
        User32.GetWindowThreadProcessId(foreground, out var foregroundPid);
        if (foreground != game && foregroundPid != Environment.ProcessId) return null;
        var hit = User32.GetAncestor(User32.WindowFromPoint(new User32.POINT {
            X = rect.Left + point.X * rect.Width / frame.Width,
            Y = rect.Top + point.Y * rect.Height / frame.Height }), 2);
        if (hit == IntPtr.Zero ||
            (User32.GetWindowLong(hit, User32.GWL_EXSTYLE) & User32.WS_EX_TRANSPARENT) != 0) return null;
        if (User32.GetWindowThreadProcessId(hit, out var owner) == 0 || owner == 0 ||
            connection.FindGameWindow() != game || connection.CaptureRevision != revision) return null;
        if (hit == game) return "";
        return owner == Environment.ProcessId ? "助手" : "其他窗口";
    }

    private readonly Dictionary<string, (Point Point, Size Size)> _autoCoverStages = [];
    private (int Run, long Capture, int Round) _coverContext;
    private long _manualCoverVersion = -1;

    private void ReportEnemyCover(GameConnectionService connection, long revision, int run, int round, long version,
        bool manual, string stage, Point point, Size size, string message)
    {
        lock (_runLock)
        {
            if (!IsCurrentCapture(connection, revision) || RunRevision != run ||
                _roundEnemyState.ManualVersion != version || _roundEnemyState.Info?.Round != round) return;
            if (_coverContext != (run,revision,round)) { _autoCoverStages.Clear(); _coverContext = (run,revision,round); }
            if (manual)
            {
                if (_manualCoverVersion == version) return;
                _manualCoverVersion = version;
            }
            else if (!_autoCoverStages.TryAdd(stage, (point, size))) return;
            _roundEnemyState.Fail(message);
        }
        RoundEnemiesChanged?.Invoke();
        EnemyObstructed?.Invoke(run, round, version, message);
    }

    public bool IsEnemyNoticeCurrent(int run,int round,long version)
    {
        lock (_runLock) return !_disposed && !_runEnded && RunRevision == run &&
            CurrentRoundEnemies?.Round == round && _roundEnemyState.ManualVersion == version &&
            IsCurrentCapture(_getConnection?.Invoke(), _coverContext.Capture);
    }

    private readonly Dictionary<string, (long Since, bool Shown)> _passiveCovers = [];
    private (int Run, long Revision) _passiveContext;

    internal void ObservePassiveRegion(string region, string? hit, string? failure, long tick, List<string> notices)
    {
        if (hit == null || failure == null)
        {
            if (_passiveCovers.TryGetValue(region, out var pending) && !pending.Shown) _passiveCovers.Remove(region);
            if (hit == null) return;
        }
        if (hit.Length == 0) { _passiveCovers.Remove(region); return; }
        if (failure == null) return;
        if (!_passiveCovers.TryGetValue(region, out var state))
            _passiveCovers[region] = (tick, false);
        else if (!state.Shown && tick - state.Since >= 2000)
        {
            _passiveCovers[region] = (state.Since, true);
            notices.Add($"{region}被{hit}遮挡，{failure}。");
        }
    }

    internal void ObservePassiveCover(Func<GameConnectionService, Point, Size, long, string?> windowAt, GameConnectionService? connection, long revision, Size size, long tick,
        bool boardMissing, bool fieldMissing)
    {
        if (connection is not { IsAdb: false } || !IsCurrentCapture(connection, revision) ||
            (DesktopDialogEpoch & 1) != 0) return;
        if (_passiveContext != (RunRevision, revision))
        {
            _passiveCovers.Clear();
            _passiveContext = (RunRevision, revision);
        }
        lock (_runLock)
        {
            foreach (var (stage, target) in _autoCoverStages.ToArray())
                if (windowAt(connection, target.Point, target.Size, revision) == "")
                    _autoCoverStages.Remove(stage);
        }
        if (PassiveCaptureStatus == null) return;
        var notices = new List<string>();
        void Check(string region, string? failure, double y, params double[] xs)
        {
            if (failure == null && !_passiveCovers.ContainsKey(region)) return;
            string? hit = "";
            foreach (var x in xs)
            {
                var observed = windowAt(connection, new((int)(x * size.Width), (int)(y * size.Height)), size, revision);
                if (observed == null) hit = null;
                else if (observed.Length > 0) { hit = observed; break; }
            }
            ObservePassiveRegion(region, hit, failure, tick, notices);
        }
        Check("棋盘区域", (boardMissing, fieldMissing) switch
        {
            (true, true) => "地图和阵容暂未更新",
            (true, false) => "地图暂未更新",
            (false, true) => "阵容暂未更新",
            _ => null
        }, .45, .43, .57);
        if (notices.Count > 0) PassiveCaptureStatus.Invoke(string.Join(Environment.NewLine, notices));
    }
}
