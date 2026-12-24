using System.ComponentModel;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services.PassiveCapture;

public sealed record PassiveStatus(CaptureState State, long Events, byte? Round, byte? Phase, ViewOwnership View)
{
    public string Summary => State switch
    {
        CaptureState.Off => "未开启",
        CaptureState.Starting => "正在启动监听",
        CaptureState.Waiting => "等待游戏直连 · ETW",
        CaptureState.Pc or CaptureState.Emulator =>
            $"已连接 {(State == CaptureState.Pc ? "PC" : "模拟器")} · ETW · {Events} 条" +
            (Round.HasValue ? $" · 回合 {Round} {CaptureContract.PhaseName(Phase ?? 0)}" : "") +
            (View switch { ViewOwnership.Own => " · 本人", ViewOwnership.Spectating => " · 观战", _ => " · 视角待确认" }),
        CaptureState.Proxy => "沿用视觉识别 · 仅检测到本地回环，暂不支持代理",
        CaptureState.Conflict => "沿用视觉识别 · 多个活跃连接，无法确认归属",
        CaptureState.Permission => "沿用视觉识别 · 监听需要管理员权限",
        CaptureState.JobFailed => "沿用视觉识别 · 无法托管监听进程",
        CaptureState.IdentityFailed => "沿用视觉识别 · 监听进程身份校验失败",
        CaptureState.Busy => "沿用视觉识别 · 已有监听会话",
        CaptureState.CleanupFailed => "沿用视觉识别 · 监听会话未正常关闭",
        CaptureState.Interrupted => "沿用视觉识别 · 监听连接中断",
        _ => "沿用视觉识别 · 监听组件或 ETW 不可用"
    };
}

public sealed class PassiveCaptureCoordinator : IDisposable
{
    private readonly GarrisonRoundRouteStore? _routes;
    private readonly Func<(int Run, long Capture)> _revisions;
    private readonly Func<Action<Envelope>, CancellationToken, Task<CaptureState>> _run;
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private volatile PassiveMatchSnapshot _current = new();
    private CaptureState _state;
    public PassiveMatchSnapshot Current => _current;
    public event Action<PassiveMatchSnapshot>? SnapshotChanged;
    public event Action<PassiveStatus>? StatusChanged;

    public PassiveCaptureCoordinator(Func<(int Run, long Capture)> revisions, GarrisonRoundRouteStore? routes = null)
        : this(revisions, CaptureHost.RunAsync) => _routes = routes;
    internal PassiveCaptureCoordinator(Func<(int Run, long Capture)> revisions,
        Func<Action<Envelope>, CancellationToken, Task<CaptureState>> run)
    {
        _revisions = revisions;
        _run = run;
    }

    // Start and Stop are called by the UI owner. The worker never invokes the
    // dispatcher synchronously. Cancelling must finish before an update can replace the host.
    public void Start()
    {
        if (_stop != null) return;
        _stop = new();
        var cancellation = _stop.Token;
        _worker = Task.Run(() => ListenAsync(cancellation));
    }

    public void Stop()
    {
        if (_stop == null) return;
        _stop.Cancel();
        _worker!.GetAwaiter().GetResult();
        _stop.Dispose();
        _stop = null;
        _worker = null;
        Publish(new(), CaptureState.Off);
    }

    public void Dispose() => Stop();

    private async Task ListenAsync(CancellationToken cancellation)
    {
        for (int attempt = 0; attempt < 3 && !cancellation.IsCancellationRequested; attempt++)
        {
            var (run, capture) = _revisions();
            Publish(new() { RunRevision = run, CaptureRevision = capture,
                MatchGeneration = Current.MatchGeneration + (Current.BattleStreamGeneration == 0 ? 0 : 1) }, CaptureState.Starting);
            CaptureState result;
            try { result = await _run(Receive, cancellation).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception
                or UnauthorizedAccessException or InvalidOperationException)
            {
                result = CaptureState.Unavailable;
            }
            if (cancellation.IsCancellationRequested) return;
            Publish(Current.Invalidate(true).Invalidate(false), result);
            if (result != CaptureState.Interrupted || attempt == 2) return;
            try { await Task.Delay(500 << attempt, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        }
    }

    private void Receive(Envelope frame)
    {
        var (run, capture) = _revisions();
        var snapshot = Current;
        if (snapshot.RunRevision != run || snapshot.CaptureRevision != capture)
            snapshot = new() { RunRevision = run, CaptureRevision = capture, MatchGeneration = snapshot.MatchGeneration + 1 };
        if (frame.Event.Kind == EventKind.Status) Publish(snapshot, frame.Event.Status);
        else
        {
            var next = snapshot.Apply(frame, _routes);
            if (frame.Event.Kind == EventKind.Opening && next.Events != snapshot.Events)
                AppLogger.Info("PassiveCapture", OpeningSummary(frame.Event));
            Publish(next, _state);
        }
    }

    internal static string OpeningSummary(CaptureEvent e) =>
        $"Opening mode={PassiveEnemyCatalog.Mode(e) ?? "-"} map={PassiveEnemyCatalog.MapId(e) ?? "-"} " +
        $"boss={(e.Boss == byte.MaxValue ? "-" : CaptureContract.Bosses[e.Boss].Name)} " +
        $"trainingCount={e.Training.AsSpan().Length} bansCount={e.Bans.AsSpan().Length} previewCount={e.Preview.AsSpan().Length}";

    private void Publish(PassiveMatchSnapshot snapshot, CaptureState state)
    {
        bool changed = !ReferenceEquals(_current, snapshot);
        if (!changed && state == _state) return;
        if (state != _state)
            AppLogger.Info("PassiveCapture", $"backend=ETW state={state}");
        _state = state;
        _current = snapshot;
        if (changed) SnapshotChanged?.Invoke(snapshot);
        var stage = snapshot.Round.Freshness == DataFreshness.Complete ? snapshot.Round.Value : null;
        StatusChanged?.Invoke(new(state, snapshot.Events, stage?.Round, stage?.Phase, snapshot.ViewOwnership));
    }
}
