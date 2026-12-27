using System.ComponentModel;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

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
    private GarrisonRoundRouteStore? _routes;
    private readonly LocalRunTimelineStore? _store;
    private RunTimelineDraft? _pending;
    private readonly Func<(int Run, long Capture)> _revisions;
    private readonly Func<GameCaptureSource?>? _activeSource;
    private CaptureState _helperState;
    private CaptureState _timelineTarget;
    private readonly Func<Action<Envelope>, CancellationToken, Task<CaptureState>> _run;
    private CancellationTokenSource? _stop;
    private Task? _worker;
    private volatile PassiveMatchSnapshot _current = new();
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private ITimer? _firstEventTimer;
    private PassiveStatus _status = new(CaptureState.Off, 0, null, null, ViewOwnership.Unknown);
    public PassiveMatchSnapshot Current => _current;
    public PassiveRunTimelineRecorder? Timeline { get; init; }
    public Func<int, bool>? CanContinueRun { get; init; }
    public event Action<RunTimeline>? RunCompleted;
    public event Action? RunSaveFailed;
    public event Action<PassiveMatchSnapshot>? SnapshotChanged;
    public event Action<PassiveStatus>? StatusChanged;

    public PassiveCaptureCoordinator(Func<(int Run, long Capture)> revisions, GarrisonRoundRouteStore? routes = null,
        LocalRunTimelineStore? store = null, Func<GameCaptureSource?>? activeSource = null)
        : this(revisions, CaptureHost.RunAsync, store, activeSource: activeSource) => _routes = routes;
    internal PassiveCaptureCoordinator(Func<(int Run, long Capture)> revisions,
        Func<Action<Envelope>, CancellationToken, Task<CaptureState>> run, LocalRunTimelineStore? store = null,
        TimeProvider? clock = null, Func<GameCaptureSource?>? activeSource = null)
    {
        _clock = clock ?? TimeProvider.System;
        _revisions = revisions;
        _activeSource = activeSource;
        _run = run;
        _store = store;
    }

    public bool TryReloadGameData(GameDataSnapshot data, OcrScannerService scanner, LiveFieldReader reader)
    {
        if (!Monitor.TryEnter(_gate)) return false;
        LiveFieldReader? retired;
        try
        {
            var current = SnapshotForCurrentRun();
            if (Timeline?.IsAttached == true ||
                current.Round is { Freshness: DataFreshness.Complete, Value: { Round: > 0, Phase: not (7 or 8) } } ||
                current.Round.Value == null && (current.OpeningEnemies != null ||
                    current.MatchBans && current.Bans.Freshness == DataFreshness.Complete) ||
                !scanner.TryReloadGameData(data, reader, out retired)) return false;
            _routes = data.RoundRoutes;
            if (Timeline != null) Timeline.Catalog = data.EffectCatalog;
        }
        finally { Monitor.Exit(_gate); }
        retired?.Dispose();
        return true;
    }

    public void ReconcileHistory(IReadOnlyList<SklandHistoryRecord> records, SklandHistoryService catalogue)
    {
        lock (_gate)
        {
            // Checkpoints of a live recorder are resumable, even if an old result looks similar.
            if (Timeline?.IsAttached == true) return;
            if (_store?.PromoteMatchingDraft(records, catalogue) is not { } run) return;
            if (_pending?.Start == run.Start && _pending.Mode == run.Mode) _pending = null;
            RunCompleted?.Invoke(run);
        }
    }

    // Start and Stop are called by the UI owner. The worker never invokes the
    // dispatcher synchronously. Cancelling must finish before an update can replace the host.
    public void Start()
    {
        if (_stop != null) return;
        lock (_gate)
            AccessDraft(s => _pending = s.ReadDraft(RunCompleted));
        _stop = new();
        var cancellation = _stop.Token;
        _worker = Task.Run(() => ListenAsync(cancellation));
    }

    public void Stop()
    {
        if (_stop == null) return;
        _stop.Cancel();
        _worker!.GetAwaiter().GetResult();
        lock (_gate)
        {
            SuspendTimeline();
            _stop.Dispose();
            _stop = null;
            _worker = null;
            Publish(new(), CaptureState.Off);
        }
    }

    public void Dispose() => Stop();

    private void SuspendTimeline()
    {
        // Repeated loss notifications must not refresh an already pending draft.
        if (_pending != null)
        {
            Timeline?.Detach();
            return;
        }
        if (Timeline?.Draft(DateTimeOffset.Now) is not { } draft) return;
        AccessDraft(s => s.SaveDraft(draft));
        _pending = draft;
        Timeline.Detach();
    }

    private async Task ListenAsync(CancellationToken cancellation)
    {
        for (int attempt = 0; attempt < 3 && !cancellation.IsCancellationRequested; attempt++)
        {
            lock (_gate)
            {
                var (run, capture) = _revisions();
                _helperState = CaptureState.Starting;
                Publish(new() { RunRevision = run, CaptureRevision = capture,
                    MatchGeneration = Current.MatchGeneration + (Current.BattleStreamGeneration == 0 ? 0 : 1) }, CaptureState.Starting);
            }
            CaptureState result;
            try { result = await _run(Receive, cancellation).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception
                or UnauthorizedAccessException or InvalidOperationException)
            {
                result = CaptureState.Unavailable;
            }
            if (cancellation.IsCancellationRequested) return;
            lock (_gate)
            {
                SuspendTimeline();
                Publish(Current.Invalidate(true).Invalidate(false), result);
            }
            if (result != CaptureState.Interrupted || attempt == 2) return;
            try { await Task.Delay(500 << attempt, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        }
    }

    public bool TryRestoreFromVisual(EnemyResult? opening, IReadOnlySet<string> bannedCovenants, int? currentRound = null)
    {
        if (opening is not { BossName.Length: > 0, EnemyTypes.Count: > 0 }) return false;
        lock (_gate)
        {
            var snapshot = SnapshotForCurrentRun();
            if (_status.State == CaptureState.Off || _pending is not { } draft || draft.Expired(DateTimeOffset.Now) ||
                SourceConflict(_helperState) || SourceConflict(_timelineTarget) ||
                !snapshot.Waves.IsEmpty || !snapshot.PlannedRounds.IsEmpty || snapshot.Round.Value?.Phase is 7 or 8 ||
                snapshot.ViewOwnership == ViewOwnership.Spectating) return false;
            if (opening.BossName != draft.Boss || !opening.EnemyTypes.SequenceEqual(draft.Training) ||
                bannedCovenants.Count > 0 && !bannedCovenants.SetEquals(draft.Bans.Select(id => PassiveBanSync.Names[id])) ||
                currentRound < (draft.Rounds.LastOrDefault(r => r.Locked)?.Round ?? 1))
            {
                // A later roundless movement must not attach a different match to this recorder.
                _pending = null;
                return false;
            }
            // Only a real battle frame can bind the recorder to a stream generation.
            Publish(snapshot.RestoreOpening(draft, null, _routes), _status.State);
            return true;
        }
    }

    private void Receive(Envelope frame)
    {
        lock (_gate) ApplyFrame(frame);
    }

    private PassiveMatchSnapshot SnapshotForCurrentRun()
    {
        var (run, capture) = _revisions();
        var snapshot = Current;
        if (snapshot.CaptureRevision == capture)
        {
            if (snapshot.RunRevision == run) return snapshot;
            if (CanContinueRun?.Invoke(snapshot.RunRevision) == true) return snapshot with { RunRevision = run };
        }
        return new() { RunRevision = run, CaptureRevision = capture, MatchGeneration = snapshot.MatchGeneration + 1 };
    }

    private bool SourceConflict(CaptureState target) => _activeSource?.Invoke() switch
    {
        GameCaptureSource.Adb => target is CaptureState.Pc or CaptureState.LoopbackPc,
        GameCaptureSource.Pc => target is CaptureState.Emulator or CaptureState.LoopbackEmulator,
        _ => false
    };

    private void ApplyFrame(Envelope frame)
    {
        var snapshot = SnapshotForCurrentRun();
        // The helper only reports changes. Keep its actual target even while publishing Conflict.
        if (frame.Event.Kind == EventKind.Status) _helperState = frame.Event.Status;
        if (SourceConflict(_helperState))
        {
            SuspendTimeline();
            Publish(snapshot.Invalidate(true).Invalidate(false), CaptureState.Conflict);
            return;
        }
        if (frame.Event.Kind == EventKind.Status)
        {
            if (_status.State is CaptureState.LoopbackPc or CaptureState.LoopbackEmulator &&
                frame.Event.Status is CaptureState.Proxy or CaptureState.Conflict)
            {
                SuspendTimeline();
                snapshot = snapshot.Invalidate(true).Invalidate(false);
            }
            Publish(snapshot, frame.Event.Status);
        }
        else
        {
            var next = snapshot.Apply(frame, _routes, Timeline?.Catalog);
            bool accepted = next.Events != snapshot.Events;
            // BattleLost and sequence gaps invalidate without counting an event. A replacement
            // stream may instead start directly with the scene that can resume this draft.
            if (!frame.Event.Room && !ReferenceEquals(next, snapshot) &&
                (!accepted || next.BattleStreamGeneration != snapshot.BattleStreamGeneration && frame.Event.Kind != EventKind.Opening))
                SuspendTimeline();
            if (frame.Event.Kind == EventKind.Opening && accepted)
                AppLogger.Info("PassiveCapture", OpeningSummary(frame.Event));
            if (accepted && Timeline != null)
                next = Record(frame, snapshot, next, Timeline, DateTimeOffset.Now);
            Publish(next, _helperState, accepted);
        }
    }

    private bool DiscardDraft(PassiveRunTimelineRecorder recorder)
    {
        var run = _pending is { Solo: true } draft ? draft.Complete(null) : null;
        recorder.Detach();
        _pending = null;
        return FinishTimeline(run);
    }

    private bool FinishTimeline(RunTimeline? run)
    {
        try
        {
            if (run != null && _store != null) run = _store.Save(run);
            _store?.ClearDraft();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Timeline", $"保存本地复盘失败：{ex.Message}");
            RunSaveFailed?.Invoke();
            return false;
        }
        if (run != null) RunCompleted?.Invoke(run);
        return true;
    }

    private PassiveMatchSnapshot Record(Envelope frame, PassiveMatchSnapshot previous, PassiveMatchSnapshot next,
        PassiveRunTimelineRecorder recorder, DateTimeOffset now)
    {
        var e = frame.Event;
        // A visual mismatch prevents provisional resume but does not prove the solo run ended.
        // Recheck its saved draft before a confirmed room/opening can replace it.
        if (_pending == null && !recorder.IsAttached && e.Kind is EventKind.Bans or EventKind.Opening &&
            !AccessDraft(s => { if (s.ReadDraft(RunCompleted) is { Solo: true } saved) _pending = saved; }))
            return next;
        // Check 802 while the draft is pending, before a visual restore or a roundless 328
        // can replace the new room's evidence with the old opening.
        if (e.Room)
        {
            if (_pending is { } pending && next.Bans.Freshness == DataFreshness.Complete &&
                (!pending.Bans.ToHashSet().SetEquals(next.Bans.Value) ||
                 pending.BanMode != byte.MaxValue && next.BanMode != byte.MaxValue && pending.BanMode != next.BanMode))
            {
                if (previous.MatchBans) next = next.Invalidate(false);
                DiscardDraft(recorder);
            }
            return next;
        }
        bool ended = e.Round?.Phase is 7 or 8;
        var stage = next.Round.Freshness == DataFreshness.Complete ? next.Round.Value : null;
        if (e.Kind == EventKind.Opening && _pending == null && recorder.Draft(now) is { Solo: true } active)
        {
            _pending = active;
            recorder.Detach();
        }
        if (_pending is { Solo: true } && (next.ViewOwnership != ViewOwnership.Own || SourceConflict(_timelineTarget)))
        {
            recorder.Detach();
            return next;
        }
        if (e.Kind == EventKind.Opening && (next.ViewOwnership != ViewOwnership.Own || ended || stage?.Round is not > 0))
        {
            if (_pending is { Solo: true } solo)
            {
                if (ended) recorder.Restore(solo, next.MatchGeneration);
                else if (next.MatchesOpening(solo) || !DiscardDraft(recorder)) return next;
            }
            _pending = null;
            if (next.ViewOwnership != ViewOwnership.Own) AccessDraft(s => s.ClearDraft());
        }
        else if (_pending is { } draft &&
            e.Kind is (EventKind.Opening or EventKind.Scene or EventKind.Preparation or EventKind.Purchase or EventKind.Movement) &&
            (stage?.Round > 0 || e.Kind == EventKind.Movement && next.ViewOwnership == ViewOwnership.Own))
        {
            if (SourceConflict(_timelineTarget) || draft.Expired(now) ||
                stage?.Round < (draft.Rounds.LastOrDefault(r => r.Locked)?.Round ?? 1) ||
                e.Kind == EventKind.Opening && !next.MatchesOpening(draft))
            {
                // Remove any provisional visual/328 fields, retaining this frame's live data.
                if (e.Kind != EventKind.Opening && previous.MatchBans)
                    next = previous.Invalidate(false).Apply(frame, _routes, recorder.Catalog);
                if (!DiscardDraft(recorder)) return next;
            }
            else if (next.ViewOwnership == ViewOwnership.Own && (stage != null || !recorder.IsAttached))
            {
                // A movement can resume the stream before the first round can confirm continuity.
                if (stage != null) _pending = null;
                recorder.Restore(draft, next.MatchGeneration);
                if (!ended) next = next.RestoreOpening(draft, frame, _routes, recorder.Catalog);
            }
        }

        if (ended && !recorder.IsAttached && _pending == null && e.Kind != EventKind.Opening) return next;
        var run = recorder.Observe(frame, next, now);
        if (recorder.IsAttached && _helperState is CaptureState.Pc or CaptureState.LoopbackPc or CaptureState.Emulator or CaptureState.LoopbackEmulator)
            _timelineTarget = _helperState;
        if (ended)
        {
            _pending = null;
            recorder.Detach();
            FinishTimeline(run);
        }
        else if (recorder.Checkpoint && _store != null && recorder.Draft(now) is { } checkpoint)
            AccessDraft(s => s.SaveDraft(checkpoint));
        return next;
    }

    private bool AccessDraft(Action<LocalRunTimelineStore> action)
    {
        if (_store == null) return true;
        try
        {
            action(_store);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Timeline", $"访问本地复盘草稿失败：{ex.Message}");
            return false;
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
        // Loss notices and sequence gaps do not restart the first-event deadline.
        if (!newState && !accepted && !_status.Receiving) return;
        var stage = snapshot.Round.Freshness == DataFreshness.Complete ? snapshot.Round.Value : null;
        var status = new PassiveStatus(state, _status.Events + (accepted ? 1 : 0),
            stage?.Round, stage?.Phase, snapshot.ViewOwnership);
        if (newState && status.Events > 0)
        {
            // A transient conflict can leave the match intact. Waiting marks a new
            // connection even when the snapshot still counts the previous stream.
            bool sameMatch = (_status.HasTarget || _status.State == CaptureState.Conflict) &&
                (status.HasTarget || state == CaptureState.Conflict) && snapshot.Events > 0 &&
                (stage != null || snapshot.ViewOwnership != ViewOwnership.Unknown);
            if (!sameMatch) status = status with { Events = 0 };
        }
        _firstEventTimer?.Dispose();
        _firstEventTimer = null;
        _status = status;
        if (_status.HasTarget && !_status.Receiving)
            _firstEventTimer = _clock.CreateTimer(OnFirstEventTimeout, _status, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
        StatusChanged?.Invoke(_status);
    }

    private void OnFirstEventTimeout(object? pending)
    {
        lock (_gate)
        {
            // A disposed timer may already have queued its callback.
            if (!ReferenceEquals(pending, _status)) return;
            StatusChanged?.Invoke(_status with { DataTimedOut = true });
        }
    }
}
