using System.ComponentModel;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services.PassiveCapture;

public sealed record PassiveStatus(CaptureState State, long Events, byte? Round, byte? Phase, ViewOwnership View)
{
    public bool DataTimedOut { get; init; }
    internal bool HasTarget => State is CaptureState.Pc or CaptureState.Emulator or CaptureState.LoopbackPc or CaptureState.LoopbackEmulator;
    public bool Receiving => HasTarget && Events > 0;
    public bool Waiting => State is CaptureState.Starting or CaptureState.Waiting || HasTarget && !Receiving && !DataTimedOut;

    public string Summary => State switch
    {
        CaptureState.Off => "未开启",
        CaptureState.Starting => "正在启动监听",
        CaptureState.Waiting => "等待游戏直连或本地回环 · 未检测到 TCP 时可试用进程代理或虚拟网卡模式",
        _ when HasTarget && !Receiving => DataTimedOut
            ? "沿用视觉识别 · 已检测到连接但未收到明文数据（若开启加速器，请切换为路由/虚拟网卡模式，如雷神模式 3）"
            : "已检测到连接 · 等待明文数据包",
        _ when Receiving =>
            $"已连接 {(State is CaptureState.Pc or CaptureState.LoopbackPc ? "PC" : "模拟器")} · " +
            $"{(State is CaptureState.LoopbackPc or CaptureState.LoopbackEmulator ? "本地回环" : "ETW")} · {Events} 条" +
            (Round.HasValue ? $" · 回合 {Round} {CaptureContract.PhaseName(Phase ?? 0)}" : "") +
            (View switch { ViewOwnership.Own => " · 本人", ViewOwnership.Spectating => " · 观战", _ => " · 视角待确认" }),
        CaptureState.Proxy => "沿用视觉识别 · 本地回环受限或未识别到明文游戏流，可尝试加速器的进程代理或虚拟网卡模式",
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
    private readonly LocalRunTimelineStore? _store;
    private RunTimelineDraft? _pending;
    private readonly Func<(int Run, long Capture)> _revisions;
    private readonly Func<Action<Envelope>, CancellationToken, Task<CaptureState>> _run;
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private volatile PassiveMatchSnapshot _current = new();
    private readonly TimeProvider _clock;
    private readonly object _statusGate = new();
    private ITimer? _firstEventTimer;
    private PassiveStatus _status = new(CaptureState.Off, 0, null, null, ViewOwnership.Unknown);
    public PassiveMatchSnapshot Current => _current;
    public PassiveRunTimelineRecorder? Timeline { get; init; }
    public event Action<RunTimeline>? RunCompleted;
    public event Action? RunSaveFailed;
    public event Action<PassiveMatchSnapshot>? SnapshotChanged;
    public event Action<PassiveStatus>? StatusChanged;

    public PassiveCaptureCoordinator(Func<(int Run, long Capture)> revisions, GarrisonRoundRouteStore? routes = null,
        LocalRunTimelineStore? store = null)
        : this(revisions, CaptureHost.RunAsync, store) => _routes = routes;
    internal PassiveCaptureCoordinator(Func<(int Run, long Capture)> revisions,
        Func<Action<Envelope>, CancellationToken, Task<CaptureState>> run, LocalRunTimelineStore? store = null,
        TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _revisions = revisions;
        _run = run;
        _store = store;
        AccessDraft(s => _pending = s.ReadDraft());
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
        if (_store != null && Timeline?.Draft(DateTimeOffset.Now) is { } draft)
        {
            AccessDraft(s => s.SaveDraft(draft));
            _pending = draft;
            Timeline.Detach();
        }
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
        if (frame.Event.Kind == EventKind.Status)
        {
            if (_status.State is CaptureState.LoopbackPc or CaptureState.LoopbackEmulator &&
                frame.Event.Status is CaptureState.Proxy or CaptureState.Conflict)
                snapshot = snapshot.Invalidate(true).Invalidate(false);
            Publish(snapshot, frame.Event.Status);
        }
        else
        {
            var next = snapshot.Apply(frame, _routes);
            if (frame.Event.Kind == EventKind.Opening && next.Events != snapshot.Events)
                AppLogger.Info("PassiveCapture", OpeningSummary(frame.Event));
            if (next.Events != snapshot.Events && !frame.Event.Room && Timeline != null)
                next = Record(frame, next, Timeline, DateTimeOffset.Now);
            Publish(next, _status.State, next.Events != snapshot.Events);
        }
    }

    private PassiveMatchSnapshot Record(Envelope frame, PassiveMatchSnapshot next,
        PassiveRunTimelineRecorder recorder, DateTimeOffset now)
    {
        var e = frame.Event;
        bool ended = e.Round?.Phase is 7 or 8;
        if (e.Kind == EventKind.Opening)
        {
            _pending = null;
            if (e.View != ViewOwnership.Own) AccessDraft(s => s.ClearDraft());
        }
        else if (_pending is { } draft && e.Kind is (EventKind.Scene or EventKind.Preparation or EventKind.Purchase or EventKind.Movement) &&
            next.Round is { Freshness: DataFreshness.Complete, Value: { Round: > 0 } stage })
        {
            if (draft.Expired(now) || stage.Round < (draft.Rounds.LastOrDefault(r => r.Locked)?.Round ?? 1))
            {
                _pending = null;
                AccessDraft(s => s.ClearDraft());
            }
            else if (next.ViewOwnership == ViewOwnership.Own)
            {
                _pending = null;
                recorder.Restore(draft, next.MatchGeneration);
                if (!ended) next = next.RestoreOpening(draft, frame, _routes);
            }
        }

        var run = recorder.Observe(frame, next, now);
        if (ended)
        {
            _pending = null;
            recorder.Detach();
            if (run != null)
            {
                try { _store?.Save(run); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    AppLogger.Warn("Timeline", $"保存本地复盘失败：{ex.Message}");
                    RunSaveFailed?.Invoke();
                    return next;
                }
            }
            AccessDraft(s => s.ClearDraft());
            if (run != null) RunCompleted?.Invoke(run);
        }
        else if (recorder.Checkpoint && _store != null && recorder.Draft(now) is { } checkpoint)
            AccessDraft(s => s.SaveDraft(checkpoint));
        return next;
    }

    private void AccessDraft(Action<LocalRunTimelineStore> action)
    {
        if (_store == null) return;
        try { action(_store); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Timeline", $"访问本地复盘草稿失败：{ex.Message}");
        }
    }

    internal static string OpeningSummary(CaptureEvent e) =>
        $"Opening mode={PassiveEnemyCatalog.Mode(e) ?? "-"} map={PassiveEnemyCatalog.MapId(e) ?? "-"} " +
        $"boss={(e.Boss == byte.MaxValue ? "-" : CaptureContract.Bosses[e.Boss].Name)} " +
        $"hiddenBoss={(e.HiddenBoss == byte.MaxValue ? "-" : CaptureContract.Bosses[e.HiddenBoss].Name)} " +
        $"trainingCount={e.Training.AsSpan().Length} bansCount={e.Bans.AsSpan().Length} previewCount={e.Preview.AsSpan().Length}";

    private void Publish(PassiveMatchSnapshot snapshot, CaptureState state, bool accepted = false)
    {
        bool changed = !ReferenceEquals(_current, snapshot);
        bool newState = state != _status.State;
        if (!changed && !newState) return;
        if (newState)
        {
            string backend = state is CaptureState.LoopbackPc or CaptureState.LoopbackEmulator or CaptureState.Proxy
                ? "Loopback" : "ETW";
            AppLogger.Info("PassiveCapture", $"backend={backend} state={state}");
        }
        _current = snapshot;
        if (changed) SnapshotChanged?.Invoke(snapshot);
        // Snapshot counters outlive a connection. Loss notices and sequence gaps
        // neither prove that data arrived nor restart the first-event deadline.
        if (!newState && !accepted && !_status.Receiving) return;
        long events = newState ? 0 : _status.Events + (accepted ? 1 : 0);
        var stage = snapshot.Round.Freshness == DataFreshness.Complete ? snapshot.Round.Value : null;
        lock (_statusGate)
        {
            _firstEventTimer?.Dispose();
            _firstEventTimer = null;
            _status = new(state, events, stage?.Round, stage?.Phase, snapshot.ViewOwnership);
            if (_status.HasTarget && !_status.Receiving)
                _firstEventTimer = _clock.CreateTimer(OnFirstEventTimeout, _status, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
            StatusChanged?.Invoke(_status);
        }
    }

    private void OnFirstEventTimeout(object? pending)
    {
        lock (_statusGate)
        {
            // A disposed timer may already have queued its callback.
            if (!ReferenceEquals(pending, _status)) return;
            StatusChanged?.Invoke(_status with { DataTimedOut = true });
        }
    }
}
