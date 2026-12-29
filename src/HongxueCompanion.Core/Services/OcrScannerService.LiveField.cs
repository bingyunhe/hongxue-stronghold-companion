using System.Diagnostics;
using System.Drawing;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    public Func<IntPtr, byte[]?>? CaptureRosterWindow { private get; init; }
    public Func<GameConnectionService, byte[]?>? CaptureBoardWindow { private get; init; }
    public Func<(byte[]? Image, bool Uncovered)>? CaptureScanFrame { private get; init; }
    internal Func<IntPtr, (uint ForegroundPid, bool Visible, bool Minimized)> BoardWindowState { get; init; } = game =>
    {
        User32.GetWindowThreadProcessId(User32.GetForegroundWindow(), out var pid);
        return (pid, User32.IsWindowVisible(game) && User32.GetClientRectScreen(game) is { Width: > 0, Height: > 0 },
            User32.IsIconic(game));
    };
    private long _nextWindowBoardRead;
    private int _windowBoardRetryMs;
    private string? _windowBoardStatus;

    private bool KeepBoardWhileAssistantFocused(GameConnectionService? connection)
    {
        if (connection?.ActiveSource != GameCaptureSource.Pc || _pauseBanScreenDetection || _banScreenActive ||
            PlacementOverlayPaused || EconomyReader == null || CaptureBoardWindow == null || CurrentBoard == null)
            return false;

        var game = connection.FindGameWindow();
        if (game == IntPtr.Zero) return false;
        var state = BoardWindowState(game);
        return state.Visible && !state.Minimized && state.ForegroundPid == Environment.ProcessId;
    }

    private async Task<(BoardMatch? Board, byte[]? Image, bool Spectating)> ReadWindowBoardAsync(
        GameConnectionService? connection, long revision, int run)
    {
        if (connection is null || connection.IsAdb || BoardRecognizer == null || EconomyReader == null ||
            CaptureBoardWindow == null || CurrentBoard != null) return default;
        bool Current() => !_disposed && !_runEnded && !_pauseBanScreenDetection &&
            RunRevision == run && IsCurrentCapture(connection, revision);
        lock (_runLock)
            if (!Current() || CaptureTick() < _nextWindowBoardRead) return default;
        var image = CaptureBoardWindow(connection);
        if (!Current()) return default;
        BoardMatch? match = null;
        bool spectating = false;
        var status = "未取得游戏窗口帧";
        if (image != null)
        {
            var pixels = BmpPixels.TryRead(image)!; // CaptureBoardWindow returns a client-area BMP.
            match = RecognizeBoard(pixels);
            spectating = match?.Side != null && BoardRecognizer.BoardControls(pixels).Spectating;
            status = "窗口帧未匹配棋盘";
            if (match != null)
            {
                var hud = await EconomyReader.ReadPreparationAsync(image, pixels.Width, pixels.Height);
                if (!Current()) return default;
                if (hud.IsPreparation) status = $"休整棋盘候选 {match.Map.Id}";
                else { match = null; status = "窗口帧未确认休整阶段"; }
            }
        }
        lock (_runLock)
        {
            if (!Current()) return default;
            _windowBoardRetryMs = match == null ? Math.Clamp(_windowBoardRetryMs * 2, 1500, 6000) : 0;
            _nextWindowBoardRead = CaptureTick() + _windowBoardRetryMs;
            if (_windowBoardStatus != status)
            {
                _windowBoardStatus = status;
                AppLogger.Info("Board", status);
            }
        }
        return (match, image, spectating);
    }
    private LiveFieldReader? _liveReader;
    public LiveFieldReader? LiveReader { get => _liveReader; init => _liveReader = value; }
    private IReadOnlyDictionary<string, int> _fieldTiers = new Dictionary<string,int>();
    public IReadOnlyDictionary<string, int> FieldTiers { get => _fieldTiers; init => _fieldTiers = value; }
    private LiveFieldState? _liveState;
    private (BmpPixels Frame, BoardMatch Board, LiveRoster Roster, IReadOnlyList<FieldMark> Marks)? _reviewBoard, _observedBoard;
    private int _manualField;
    private bool _automaticLiveField;
    public bool AutomaticLiveField
    {
        get { lock (_runLock) return _automaticLiveField; }
        set { lock (_runLock) _automaticLiveField = value; }
    }
    private int _fieldOpeningRevision = -1;

    // On the first opening animation, the funds badge is drawn before the card names.
    // Reacquire just this transition before paying for OCR on an unreadable first frame.
    private static bool OpeningWithoutCards(BmpPixels p)
    {
        int gold = 0, light = 0;
        for (int row = 0; row < 16; row++)
            for (int col = 0; col < 48; col++)
            {
                int color = p.Color((int)(p.Width*(.87+col*.0022)),(int)(p.Height*(.73+row*.004)));
                int r=color>>16, g=(color>>8)&255, b=color&255;
                if (r>145 && g>85 && r>g+27 && g>b*1.5) gold++;
            }
        if (gold < 25) return false;
        for (int row=0;row<8;row++)
            for (int col=0;col<40;col++)
            {
                int color=p.Color((int)(p.Width*(.42+col*.01)),(int)(p.Height*(.91+row*.008)));
                if ((color>>16)>140 && ((color>>8)&255)>140 && (color&255)>140) light++;
            }
        return light < 10 && ShopReader.DetectSlots(p, p.Width).Lefts.Count == 0;
    }
    public event Action? LiveFieldChanged;
    public event Action<FieldOwnership>? FieldOwnershipChanged;

    private long _ownershipSequence;
    private FieldOwnership? _lastPersonalEvidence;
    private int _boardRevision;
    private bool _personalRoster;
    private LiveFieldState? _otherViewState;
    public (Guid Game, int? Round) OwnershipContext { get { lock (_runLock) return (_fieldGame, EffectiveEconomy?.Round ?? _liveState?.Roster.Round); } }

    public bool IsCurrentOwnership(FieldObservation frame)
    {
        lock (_runLock) return !PassiveSpectating && frame.Game == _fieldGame && frame.RunRevision == _runRevision &&
            IsCurrentCapture(frame.Connection, frame.CaptureRevision) &&
            (frame.Passive ? ReferenceEquals(frame, PassiveRoster?.Observations.LastOrDefault()) :
                PassiveRoster == null && frame.BoardRevision == _boardRevision);
    }

    // Called while holding _runLock so the action and the observed units refer to the same board.
    private FieldOwnership? Ownership(long? track = null, string? previous = null, string? sold = null)
    {
        if (PassiveRoster != null || PassiveSpectating || _fieldObservations.LastOrDefault() is not { PersonalBoard: true } frame || _liveState == null) return null;
        _lastPersonalEvidence = new(frame, _liveState.Roster.Units) { Sequence = ++_ownershipSequence, Excluded = _reviewExcluded };
        return _lastPersonalEvidence with { ConfirmedTrack = track, PreviousName = previous, Sold = sold,
            ActionAt = track != null || sold != null ? DateTimeOffset.UtcNow : null };
    }

    private void PublishField(FieldOwnership? ownership)
    {
        if (ownership != null) FieldOwnershipChanged?.Invoke(ownership);
        LiveFieldChanged?.Invoke();
    }
    internal Action<Guid, RecognitionSample> SaveFieldReview { get; init; } = FieldFeedback.Save;
    public async Task SavePlayerCorrectionAsync(FieldObservation observation, FieldSlot slot, string entry, string[] candidates, string chosen)
    {
        if (observation.Spectating || PassiveSpectating) return;
        var frame = observation.Frame;
        var correction = new RecognitionSample.PlayerCorrection(observation.Map, slot.ToString(), entry, candidates, chosen);
        var sample = new RecognitionSample(observation.Round, $"棋盘纠错 · {slot}", $"{slot} · 玩家选择{chosen}",
            DateTimeOffset.Now, frame.Image.Length > 0 ? [frame] : [])
        {
            Game = observation.Game, Correction = correction, InputFrame = frame.Image.Length > 0 ? 1 : null,
            Actions = [$"{observation.Map} · {slot} · {entry}", $"当时显示的候选（按顺序）：{string.Join("、", candidates)}",
                $"玩家选择：{chosen}"]
        };
        try { await Task.Run(() => SaveFieldReview(observation.Game, sample)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AppLogger.Warn("Feedback", "玩家纠错留样失败：" + ex.GetType().Name); }
    }

    private Guid _fieldGame = Guid.NewGuid();
    private FieldObservation[] _fieldObservations = [];
    private (FieldObservation Scan,LiveRoster Roster,long Track,string[] Names)? _reviewNames;
    public LiveRoster LiveRoster
    {
        get
        {
            lock (_runLock)
            {
                if (PassiveRoster is { } passive) return passive;
                if (_liveState == null) return new(null, null, []);
                // Immediately disable review on the old display without changing our saved roster.
                if (PassiveSpectating && _fieldObservations.LastOrDefault() is { Spectating: false } prior)
                    return _liveState.Roster with { Observations = [prior with
                        { PersonalBoard = false, Spectating = true, Frame = prior.Frame with { Image = [] } }] };
                return _liveState.Roster with { Observations = _fieldObservations };
            }
        }
    }

    private IReadOnlySet<string>? _rotatedOutFieldOperators;
    public IReadOnlySet<string>? RotatedOutFieldOperators { init => SetRotatedOut(value); }
    private void SetRotatedOut(IReadOnlySet<string>? value) =>
        _reviewExcluded = _globalReviewExcluded = _rotatedOutFieldOperators = value is { Count: > 0 } ? value : null;

    private IReadOnlySet<string>? _reviewExcluded;
    private IReadOnlySet<string>? _globalReviewExcluded;

    public void SetReviewExclusions(IReadOnlySet<string>? excluded, IReadOnlySet<string>? globalBanned = null)
    {
        FieldOwnership? ownership;
        lock (_runLock)
        {
            var global = new HashSet<string>(StringComparer.Ordinal);
            if (_rotatedOutFieldOperators != null) global.UnionWith(_rotatedOutFieldOperators);
            if (globalBanned != null) global.UnionWith(globalBanned);
            var all = new HashSet<string>(global, StringComparer.Ordinal);
            if (excluded != null) all.UnionWith(excluded);
            if (SameSet(all, _reviewExcluded) && SameSet(global, _globalReviewExcluded)) return;
            _reviewExcluded = all.Count > 0 ? all : null;
            _globalReviewExcluded = global.Count > 0 ? global : null;
            _reviewNames = null;
            ownership = null;
            if (_fieldObservations.LastOrDefault() is { } frame && _liveState != null)
            {
                _liveState.SetExclusions(ReviewExclusions(frame.PersonalRoster));
                _otherViewState?.SetExclusions(ReviewExclusions(!frame.PersonalRoster));
                _fieldObservations = [.. _fieldObservations[..^1], frame with { Units = _liveState.Roster.Units }];
                if (frame.PersonalBoard) ownership = Ownership();
            }
            if (ownership == null && _reviewExcluded != null && _lastPersonalEvidence is { } personal && IsCurrentOwnership(personal.Frame))
            {
                // Only withdraw earlier personal guesses while another board is on screen.
                ownership = personal with { Units = personal.Units.Where(u => u.Final).ToArray(),
                    Sequence = ++_ownershipSequence, Excluded = _reviewExcluded };
            }
        }
        PublishField(ownership);

        static bool SameSet(IReadOnlySet<string>? a, IReadOnlySet<string>? b) =>
            b == null ? a is null or { Count: 0 } : a?.SetEquals(b) == true;
    }

    internal IReadOnlySet<string>? ReviewExclusions(bool personal) => personal ? _reviewExcluded : _globalReviewExcluded;

    public string[] GetLiveReviewCandidates(LiveUnit target) => GetLiveReviewCandidates(target, out _);

    public string[] GetLiveReviewCandidates(LiveUnit target, out FieldObservation? observation)
    {
        observation = null;
        BmpPixels? frame;
        BoardMatch? board;
        byte[] original;
        string[] shapeNames;
        FieldObservation scan;
        LiveRoster roster;
        FieldMark mark;
        HashSet<string> known;
        IReadOnlySet<string>? excluded;
        lock (_runLock)
        {
            if (PassiveSpectating || _reviewBoard is not { } snapshot || _fieldObservations.Length == 0 ||
                _liveState?.Roster.Units.FirstOrDefault(u => u.Id == target.Id && u.Mark.Slot == target.Mark.Slot)
                    is not {} current || !ReferenceEquals(current.Mark,target.Mark)) return [];
            observation = scan = _fieldObservations[^1];
            if (current.Name != null) return [];
            roster=_liveState.Roster;
            if (_reviewNames is {} cached && cached.Track==target.Id && ReferenceEquals(cached.Scan,scan) &&
                ReferenceEquals(cached.Roster,roster)) return cached.Names;
            mark=current.Mark;
            known=_liveState.KnownReviewNames();
            excluded = ReviewExclusions(scan.PersonalRoster);
            shapeNames=_liveState.ReviewShapeCandidates(mark, excluded);
            // A detail retry may have moved the camera since the roster was read.
            frame = snapshot.Marks.Any(m => ReferenceEquals(m, current.Mark)) ? snapshot.Frame : null;
            board = snapshot.Board;
            original = scan.Frame.Image;
        }
        if (frame is null)
        {
            if (original.Length>0)
            {
                frame = BmpPixels.TryRead(ImageBytes.ToBmp(original));
                board = frame==null ? null : _mapSearch!.Recognize(frame, out _, review: true);
            }
        }
        var heads=frame==null || board==null ? [] : LiveReader!.RankReviewCandidates(frame,board,mark.Slot,excluded);
        var parts=frame==null || board?.Map.Id!=scan.Map ? [] : LiveReader!.ReviewVisibleParts(frame,mark,known);
        if (excluded is { Count: > 0 }) parts = parts.Where(n => !excluded.Contains(n)).ToArray();
        string? visible = null;
        if (heads.Length < 3 && frame != null && board?.Map.Id == scan.Map)
        {
            scan.Readings.TryGetValue(mark.Slot, out var reading);
            visible = LiveReader!.ReviewVisibleBody(frame, mark, reading.BadgeTier, scan.Units.Select(u => u.Mark.Slot), excluded, known);
        }
        // Reserve room for the original whole-body runner even when the two parts disagree.
        var names=heads.Concat(visible == null || excluded?.Contains(visible) == true ? [] : new[]{visible}).Concat(parts.Take(1)).Concat(shapeNames.Take(1)).Concat(parts.Skip(1))
            .Concat(shapeNames).Distinct().Take(3).ToArray();
        lock (_runLock)
        {
            if (!ReferenceEquals(excluded, ReviewExclusions(scan.PersonalRoster)) || !ReferenceEquals(scan,_fieldObservations.LastOrDefault()) || !ReferenceEquals(roster,_liveState?.Roster))
            {
                observation = null;
                return [];
            }
            _reviewNames=(scan,roster,target.Id,names);
            return names;
        }
    }

    private void ResolveLiveSlot(FieldSlot slot)
    {
        var latest = _fieldObservations[^1];
        _fieldObservations = [.. _fieldObservations[..^1], latest with
        {
            Units = _liveState!.Roster.Units,
            UncertainSlots = latest.UncertainSlots.Where(s => s != slot).ToArray()
        }];
    }

    public bool ConfirmLiveReviewName(LiveUnit target,string name)
    {
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (PassiveSpectating || _reviewNames is not {} candidates || candidates.Scan.Spectating || candidates.Track!=target.Id ||
                !ReferenceEquals(_fieldObservations.LastOrDefault(),candidates.Scan) || !ReferenceEquals(_liveState?.Roster,candidates.Roster) ||
                !candidates.Roster.Units.Any(u=>u.Id==target.Id && ReferenceEquals(u.Mark,target.Mark)) ||
                !candidates.Names.Contains(name) || !_liveState!.ConfirmReviewName(target.Id,target.Mark.Slot,name)) return false;
            ResolveLiveSlot(target.Mark.Slot);
            ownership = Ownership(target.Id, target.Name);
        }
        PublishField(ownership);
        return true;
    }

    public bool SyncDisplayedField(FieldObservation? displayed)
    {
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (displayed == null || _liveState == null || !ReferenceEquals(displayed, _fieldObservations.LastOrDefault()) ||
                !IsCurrentOwnership(displayed) || displayed.PersonalBoard || displayed.Spectating ||
                EffectiveEconomy is { Round: var round } && round != displayed.Round) return false;
            _liveState.SetExclusions(_reviewExcluded);
            _fieldObservations = [.. _fieldObservations[..^1], displayed with { PersonalBoard = true, Units = _liveState.Roster.Units }];
            ownership = Ownership()! with { SyncReviewedNames = true };
        }
        PublishField(ownership);
        return true;
    }

    public bool MarkLiveSlotEmpty(FieldObservation? displayed, LiveUnit unit, bool ignore = false)
    {
        if (displayed?.Passive == true) return EditPassiveSlot(displayed, unit.Mark.Slot, unit, null);
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (displayed == null || displayed.Spectating || !ReferenceEquals(displayed, _fieldObservations.LastOrDefault()) ||
                !IsCurrentOwnership(displayed) || EffectiveEconomy is { Round: var round } && round != displayed.Round ||
                _observedBoard is not { } board || _liveState?.MarkEmpty(unit,
                    LiveReader!.SampleManualSlot(board.Frame, board.Board, unit.Mark.Slot, 0)) != true) return false;
            ResolveLiveSlot(unit.Mark.Slot);
            var evidence = Ownership(unit.Id, unit.Name);
            ownership = !ignore && evidence != null ? evidence with { ClearedSlot = true } : null;
        }
        PublishField(ownership);
        return true;
    }

    private bool SameCorrectionBoard(LiveRoster displayed)
    {
        if (displayed.Observations.LastOrDefault() is not { PersonalBoard: true } shown ||
            _fieldObservations.LastOrDefault() is not { PersonalBoard: true } latest || _liveState == null ||
            !IsCurrentOwnership(shown) || shown.Map != latest.Map || shown.Round != latest.Round) return false;
        if (ReferenceEquals(shown, latest) && ReferenceEquals(displayed.Units, _liveState.Roster.Units)) return true;
        // Automatic reads can refresh the image while the player is choosing. Only accept an unchanged roster.
        var now = _liveState.Roster.Units;
        return displayed.Units.Count == now.Count && displayed.Units.All(old =>
            now.Any(u => u.Id == old.Id && u.Mark.Slot == old.Mark.Slot && u.Name == old.Name));
    }

    public (int Added, int Removed, int Pending)? ReconcileDisplayedField(LiveRoster displayed, DeployOwnership ownership)
    {
        lock (_runLock)
        {
            if (displayed.Observations.LastOrDefault() is { Passive: true } frame && IsCurrentOwnership(frame))
                return ownership.ReconcileFromField(new(frame, displayed.Units) { ActionAt = DateTimeOffset.UtcNow });
            if (!SameCorrectionBoard(displayed) || EffectiveEconomy is { Round: var round } && round != displayed.Round)
                return null;
            var result = ownership.ReconcileFromField(new(_fieldObservations[^1], _liveState!.Roster.Units)
                { ActionAt = DateTimeOffset.UtcNow });
            if (result is { Pending: 0 } && ownership.HasFieldDifference(_liveState.Roster.Units))
                return result is { Added: 0, Removed: 0 } ? null : result;
            if (result is { Pending: 0 })
                foreach (var member in _liveState.Roster.Unlocated)
                    _liveState.Forget(member.Id);
            return result;
        }
    }

    public bool ConfirmMapUnit(LiveRoster displayed, LiveUnit target, string name)
    {
        if (target.Passive) return EditPassiveSlot(displayed.Observations.LastOrDefault(), target.Mark.Slot, target, name);
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (!SameCorrectionBoard(displayed)) return false;
            var slot = target.Mark.Slot;
            var current = _liveState!.Roster.Units.FirstOrDefault(u => u.Id == target.Id && u.Mark.Slot == slot && u.Name == target.Name);
            if (current == null) return false;
            bool accepted = current.Suggestion is { } hint && hint.Name == name ? _liveState.AcceptSuggestion(current.Id, slot, hint.Id)
                : current.Name == null ? _liveState.ConfirmReviewName(current.Id, slot, name) : _liveState.Confirm(current.Id, slot, name, true);
            if (!accepted) return false;
            ResolveLiveSlot(slot);
            ownership = Ownership(current.Id, current.Name);
        }
        PublishField(ownership);
        return true;
    }

    public bool PlaceMissedUnit(LiveRoster displayed, FieldSlot slot, string name)
    {
        if (displayed.Observations.LastOrDefault() is { Passive: true } frame)
            return EditPassiveSlot(frame, slot, null, name);
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (!SameCorrectionBoard(displayed) || displayed.Units.Any(u => u.Mark.Slot == slot) ||
                _reviewBoard is not { } board || !FieldTiers.TryGetValue(name, out int tier) ||
                !_fieldObservations[^1].Readings.ContainsKey(slot)) return false;
            var mark = LiveReader!.SampleManualSlot(board.Frame, board.Board, slot, tier);
            if (!_liveState!.PlaceMissedUnit(mark, name)) return false;
            ResolveLiveSlot(slot);
            ownership = Ownership(_liveState.Roster.Units.Single(u => u.Mark.Slot == slot).Id);
        }
        PublishField(ownership);
        return true;
    }

    public bool SetLiveIdentity(LiveUnit target, string name)
    {
        if (target.Passive) return EditPassiveSlot(null, target.Mark.Slot, target, name);
        FieldOwnership? ownership;
        lock (_runLock)
        {
            var current = _liveState?.Roster.Units.FirstOrDefault(u => u.Id == target.Id && ReferenceEquals(u.Mark, target.Mark));
            if (current == null || PassiveSpectating || _fieldObservations.LastOrDefault()?.Spectating == true ||
                !_liveState!.Confirm(current.Id, current.Mark.Slot, name, true)) return false;
            ResolveLiveSlot(current.Mark.Slot);
            ownership = Ownership(current.Id, current.Name);
        }
        PublishField(ownership);
        return true;
    }

    public bool ConfirmLiveSuggestion(LiveUnit target)
    {
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (PassiveSpectating || _fieldObservations.LastOrDefault()?.Spectating == true || target.Suggestion is not {} hint ||
                _liveState?.Roster.Units.Any(u => u.Id == target.Id &&
                ReferenceEquals(u.Mark, target.Mark)) != true || !_liveState.AcceptSuggestion(target.Id,target.Mark.Slot,hint.Id)) return false;
            ResolveLiveSlot(target.Mark.Slot);
            ownership = Ownership(target.Id, target.Name);
        }
        PublishField(ownership);
        return true;
    }

    public bool SellLiveUnit(LiveRoster displayed, LiveUnit target)
    {
        if (target.Passive) return EditPassiveSlot(displayed.Observations.LastOrDefault(), target.Mark.Slot, target, null, sold: true);
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (target.Name is not { Length: > 0 } name || !SameCorrectionBoard(displayed) ||
                EffectiveEconomy is { Round: var round } && round != displayed.Round) return false;
            var current = _liveState!.Roster.Units.FirstOrDefault(unit => unit.Id == target.Id &&
                unit.Mark.Slot == target.Mark.Slot && unit.Name == name && unit.MemberId == target.MemberId);
            if (current is null || _observedBoard is not { } board || !_liveState.MarkEmpty(current,
                LiveReader!.SampleManualSlot(board.Frame, board.Board, current.Mark.Slot, 0), sold: true)) return false;
            ResolveLiveSlot(current.Mark.Slot);
            ownership = Ownership(track: current.Id, sold: name);
        }
        PublishField(ownership);
        return true;
    }

    public bool ForgetLiveMember(long memberId, LiveRoster displayed)
    {
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if (_liveState == null || displayed.Observations.LastOrDefault() is not { } displayedFrame ||
                !IsCurrentOwnership(displayedFrame) || displayedFrame.PersonalRoster != _personalRoster ||
                !displayedFrame.PersonalBoard) return false;
            var roster = _liveState.Roster;
            var unit = roster.Units.FirstOrDefault(u => u.MemberId == memberId);
            var name = unit?.Name ??
                roster.Unlocated.FirstOrDefault(m => m.Id == memberId)?.Name;
            if (name == null || !_liveState.Forget(memberId)) return false;
            if (unit != null) ResolveLiveSlot(unit.Mark.Slot);
            ownership = Ownership(track: unit?.Id, sold: name);
        }
        PublishField(ownership);
        return true;
    }

    public void LimitLiveMembers(string name,int count)
    {
        bool removed;
        lock (_runLock) removed = _liveState?.LimitMembers(name,count) == true;
        if (removed) LiveFieldChanged?.Invoke();
    }

    private bool ObserveField(byte[] image, BmpPixels pixels, BoardMatch match, int round, IReadOnlyList<ShopItem> cards,
        ShopEconomy? economy, bool open, long tick, int run, GameConnectionService? connection, long revision, bool manual, string? mode, bool freshMode, bool declaredOwn,
        CancellationToken cancellation = default, BoardRecognizer? confirmedView = null)
    {
        var clock = Stopwatch.StartNew();
        if (FieldDetailFocus.Visible(pixels)) return false;
        var readings = new Dictionary<FieldSlot, SlotReading>();
        bool solo = mode == "入门协议" || mode?.StartsWith("规程等级", StringComparison.Ordinal) == true;
        var (shop, visualSpectating) = BoardRecognizer.BoardControls(pixels);
        bool visualPersonal = declaredOwn || solo && freshMode || shop && mode?.EndsWith("模拟", StringComparison.Ordinal) == true;
        bool personal, spectating;
        IReadOnlySet<string>? excluded;
        IReadOnlySet<string>? known;
        FieldObservation? started;
        LiveRoster? startingRoster;
        bool sameView;
        lock (_runLock)
        {
            (personal, spectating) = Fusion.Board(visualPersonal, visualSpectating);
            started = _fieldObservations.LastOrDefault();
            startingRoster = _liveState?.Roster;
            bool sameConnection = started != null && started.RunRevision == run && started.CaptureRevision == revision &&
                ReferenceEquals(started.Connection, connection);
            sameView = sameConnection && _personalRoster == personal && started!.Spectating == spectating;
            excluded = ReviewExclusions(personal);
            known = !sameConnection || spectating || !personal && started!.Spectating
                ? null : (sameView ? _liveState : _otherViewState)?.KnownReviewNames();
        }
        var marks = LiveReader!.ReadWithTrace(pixels, match, true, manual || !sameView, cancellation, readings, excluded, known,
            android: connection?.IsAdb == true);
        bool changed;
        FieldOwnership? ownership;
        lock (_runLock)
        {
            if ((!manual && !_automaticLiveField) || cancellation.IsCancellationRequested ||
                run != _runRevision || !IsCurrentCapture(connection, revision) ||
                (confirmedView != null && !ReferenceEquals(confirmedView, BoardRecognizer)) ||
                (ReferenceEquals(connection, _lastConnection) && revision == _lastCaptureRevision &&
                    BoardRecognizer?.KnownMap is { } selected && selected.Id != match.Map.Id) ||
                !ReferenceEquals(started, _fieldObservations.LastOrDefault()) || !ReferenceEquals(startingRoster, _liveState?.Roster) ||
                (personal, spectating) != Fusion.Board(visualPersonal, visualSpectating) ||
                !ReferenceEquals(excluded, ReviewExclusions(personal))) return false;
            if (started is { } prior)
            {
                if (!ReferenceEquals(prior.Connection, connection) || prior.CaptureRevision != revision)
                {
                    _boardRevision++;
                    _liveState = _otherViewState = null;
                    _lastPersonalEvidence = null;
                }
                else if (_personalRoster != personal)
                    (_liveState, _otherViewState) = (_otherViewState, _liveState);
                if (prior.Spectating && personal) _otherViewState = null;
                if (!personal && prior.Spectating != spectating) _liveState = null;
            }
            _personalRoster = personal;
            _liveState ??= new(FieldTiers);
            _liveState.SetExclusions(excluded);
            var before = _liveState.Roster;
            // A changed shortlist can hide an occupied slot. Unchanged pixels retain its occupancy or explicit confirmation.
            if (sameView && excluded is { Count: > 0 } && _observedBoard is { } lastBoard &&
                lastBoard.Board.Map.Id == match.Map.Id && lastBoard.Board.Camera == match.Camera &&
                lastBoard.Frame.Width == pixels.Width && lastBoard.Frame.Height == pixels.Height)
                foreach (var unit in before.Units)
                {
                    var m = unit.Mark;
                    bool reviewed = unit.Final && unit.Name != null && excluded.Contains(unit.Name);
                    if (!reviewed && (m.StandaloneName == null || !excluded.Contains(m.StandaloneName) ||
                        marks.Any(hit => hit.Slot == m.Slot))) continue;
                    if (!pixels.SameRegion(lastBoard.Frame, (int)(m.Foot.X - .5*m.Tile), (int)(m.Foot.Y - m.Tile),
                        (int)Math.Ceiling(m.Foot.X + .5*m.Tile), m.Foot.Y)) continue;
                    if (reviewed) marks.RemoveAll(hit => hit.Slot == m.Slot);
                    marks.Add(m);
                }
            if (!manual && !spectating) _liveState.Shop(pixels, cards, economy, open, tick);
            _liveState.Observe(match.Map.Id, round, marks, tick, (mark, name) => LiveReader.SamplePurchasePose(pixels, mark, name),
                slot => LiveReader.SampleManualSlot(pixels, match, slot, 0));
            var after = _liveState.Roster;
            if (personal && !spectating && Fusion.Round?.Round == round) RememberBoardSide(match);
            _reviewBoard = _observedBoard = (pixels, match, after, marks);
            changed = !before.Bought.SequenceEqual(after.Bought) || before.Map != after.Map || before.Round != round || before.Units.Count != after.Units.Count ||
                !before.Unlocated.SequenceEqual(after.Unlocated) || after.Units.Any(u => !before.Units.Any(p =>
                    p.Id == u.Id && p.Mark.Slot == u.Mark.Slot && p.Name == u.Name && p.IdentitySource == u.IdentitySource && p.Suggestion == u.Suggestion));
            var frame = new SampleFrame(CapturedAt(tick), $"识别原帧 {pixels.Width}×{pixels.Height} · {match.Camera}",
                !spectating && image.Length <= RecognitionDiagnostics.MaximumFrameBytes ? image : []);
            bool minuteChanged = _fieldObservations.Length == 0 ||
                _fieldObservations[^1].Frame.Time.ToUnixTimeSeconds() / 60 != frame.Time.ToUnixTimeSeconds() / 60;
            var observed = new FieldObservation(_fieldGame, frame, match.Map.Id, round, after.Units, after.Bought) {
                Side = match.Side, ManualPreparation = manual ? economy : null,
                PersonalBoard = personal, Spectating = spectating, PersonalRoster = personal, RunRevision = run, CaptureRevision = revision, Connection = connection, BoardRevision = _boardRevision,
                Readings = readings, UncertainSlots = readings.Where(p => p.Value.Decision == SlotReading.Uncertain && !_liveState.IsMarkedEmpty(p.Key)).Select(p => p.Key).ToArray()
            };
            changed |= _fieldObservations.Length > 0 && (!_fieldObservations[^1].UncertainSlots.SequenceEqual(observed.UncertainSlots) ||
                observed.PersonalBoard != _fieldObservations[^1].PersonalBoard || observed.Spectating != _fieldObservations[^1].Spectating);
            // An unrecognised arrival may leave the roster unchanged. Keep that scan as the
            // latest evidence without displacing previous purchase/movement transitions.
            if (started?.Spectating != spectating) _fieldObservations = [observed];
            else _fieldObservations = changed
                ? [.._fieldObservations.TakeLast(2), observed] : [.._fieldObservations[..^1], observed];
            changed |= minuteChanged;
            ownership = changed || manual ? Ownership() : null;
        }
        if (changed || manual)
        {
            AppLogger.Info("LiveField",$"round={round} cells={marks.Count} manual={manual} recognition={clock.ElapsedMilliseconds}ms capture-to-notify={Environment.TickCount64-tick}ms");
            if (HasPassiveRoster) RefreshPassiveMap();
            else PublishField(ownership);
        }
        return true;
    }

    private async Task<bool> ObserveAutomaticFieldAsync(byte[] image, BmpPixels pixels, BoardMatch board, int round,
        IReadOnlyList<ShopItem> cards, ShopEconomy? wallet, bool shopOpen, long tick, int run,
        GameConnectionService? connection, long revision, string? mode, bool freshMode, bool uncovered, bool observedPhase)
    {
        if (EconomyReader == null) return false;
        if (uncovered && !observedPhase)
        {
            // Funds-only and throttled HUD reads may carry the previous round.
            var hud = await EconomyReader.ReadPreparationAsync(image, pixels.Width, pixels.Height);
            if (!hud.IsPreparation || hud.Round != round) return false;
        }
        if (!uncovered && connection is { IsAdb: false } && CaptureRosterWindow is { } capture)
        {
            var hwnd = connection.FindGameWindow();
            tick = CaptureTick();
            if (!AutoRecognitionEnabled || run != RunRevision || capture(hwnd) is not { } clean || !IsCurrentCapture(connection, revision)) return false;
            var fresh = BmpPixels.TryRead(clean)!;
            if (RecognizeBoard(fresh) is not { } match || match.Map.Id != board.Map.Id ||
                match.Camera != board.Camera || LiveFieldReader.IsDragging(fresh)) return false;
            var hud = await EconomyReader.ReadPreparationAsync(clean, fresh.Width, fresh.Height);
            if (!hud.IsPreparation || hud.Round != round || connection.FindGameWindow() != hwnd) return false;
            (image, pixels, board) = (clean, fresh, match);
        }
        if (HasPassiveRoster) return true;
        var previous = LiveRoster;
        if (ObserveField(image, pixels, board, round, cards, wallet, shopOpen, tick, run, connection,
            revision, false, mode, freshMode, false) && LiveRoster.Observations.LastOrDefault()?.Spectating != true)
            RecordFieldPurchases(previous, LiveRoster, image, wallet?.Money);
        return true;
    }

    public async Task<string> ReadLiveFieldAsync(LiveUnit? target = null, bool ownBoard = false)
    {
        WakeFromIdle();
        if (_runEnded) return RunEndedMessage;
        if (Interlocked.CompareExchange(ref _manualField, 1, 0) != 0) return "正在识别阵容";
        using var deadline = new CancellationTokenSource();
        if (target is null) deadline.CancelAfter(ManualRecognitionLimit);
        var token = deadline.Token;
        Guid game;
        int run;
        lock (_runLock) (game, run) = (_fieldGame, _runRevision);
        var attempt = target == null ? new ManualFieldAttempt() : null;
        try
        {
            string result;
            try
            {
                result = await Task.Run(() => ReadLiveFieldCoreAsync(target, ownBoard, run, attempt, token), token).WaitAsync(token);
                if (attempt == null || attempt.Completed) return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                result = "识别阵容已超时（8 秒），可重新识别。";
            }

            if (PassiveSpectating) return result;
            var frame = attempt!.Frame;
            int round = attempt.Round;
            var retained = frame is { Image.Length: <= RecognitionDiagnostics.MaximumFrameBytes };
            var sample = new RecognitionSample(round > 0 ? round : null, "手动阵容识别失败", result, attempt.Started,
                retained ? [frame!] : [])
            {
                Game = game, InputFrame = retained ? 1 : null,
                Actions = [frame == null ? "本次未取得有效输入帧" : retained ? "保存本次识别的输入原帧" : "输入原帧超过留样上限"]
            };
            try { await Task.Run(() => SaveFieldReview(game, sample)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppLogger.Warn("Feedback", "阵容失败留样未写入：" + ex.GetType().Name); }
            return result;
        }
        finally
        {
            lock (_runLock)
            {
                Interlocked.Exchange(ref _manualField, 0);
                if (!_disposed && _shopFrames.Count > 0) _ = ScanNowAsync();
            }
        }
    }

    internal static readonly TimeSpan ManualRecognitionLimit = TimeSpan.FromSeconds(8);

    public static Task<bool> WaitForGameForegroundAsync(IntPtr game, Func<IntPtr> foreground, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        return WaitForGameForegroundAsync(game, foreground, token, () => timer.ElapsedMilliseconds, Task.Delay);
    }

    internal static async Task<bool> WaitForGameForegroundAsync(IntPtr game, Func<IntPtr> foreground, CancellationToken token,
        Func<long> elapsedMilliseconds, Func<int, CancellationToken, Task> delay)
    {
        // SetForegroundWindow may succeed before the desktop has finished handing off focus.
        while (foreground() != game)
        {
            if (elapsedMilliseconds() >= 600) return false;
            await delay(20, token);
        }
        return true;
    }

    private sealed class ManualFieldAttempt
    {
        public readonly DateTimeOffset Started = DateTimeOffset.Now;
        public volatile SampleFrame? Frame;
        public volatile int Round;
        public bool Completed;
    }

    private async Task<string> ReadLiveFieldCoreAsync(LiveUnit? target, bool ownBoard, int run, ManualFieldAttempt? manual, CancellationToken token)
    {
        bool acquired = false;
        try
        {
            var connection = _getConnection?.Invoke();
            if (connection is null || LiveReader is null || EconomyReader is null || _mapSearch is null) return "请先连接游戏";
            var revision = connection.CaptureRevision;
            var dialogEpoch = DesktopDialogEpoch;
            bool Current() => (connection.IsAdb || (dialogEpoch & 1) == 0 && dialogEpoch == DesktopDialogEpoch) && !token.IsCancellationRequested && !_disposed && !_pauseBanScreenDetection && !_banScreenActive &&
                run == RunRevision && IsCurrentCapture(connection, revision) && (target == null || !PassiveSpectating);
            ClickResult SendFieldClick(Point point, Size frame, string action)
            {
                var result = SendCapturedClick(connection, point, frame, revision);
                if (result == ClickResult.Covered && !connection.IsAdb)
                {
                    var owner = CoverAt(connection, point, frame, revision) ?? "窗口";
                    FieldObstructed?.Invoke($"{action}的位置被{owner}遮挡，请移开窗口后重试。");
                }
                return result;
            }
            var activatedGame = IntPtr.Zero;
            var rosterWindow = IntPtr.Zero;
            byte[]? CaptureField()
            {
                if (!Current()) return null;
                if (rosterWindow == IntPtr.Zero || CaptureRosterWindow is not { } capture) return _captureScreen();
                return connection.FindGameWindow() == rosterWindow ? capture(rosterWindow) : null;
            }
            if (!connection.IsAdb)
            {
                var game = connection.FindGameWindow();
                rosterWindow = game;
                if (game == IntPtr.Zero || User32.IsIconic(game)) return "未取得当前游戏画面，本次未更新阵容";
                var foreground = User32.GetForegroundWindow();
                User32.GetWindowThreadProcessId(foreground, out var pid);
                if (foreground != game && (pid != Environment.ProcessId || !User32.SetForegroundWindow(game)))
                    return "未能切到游戏前台，请激活游戏后重新识别阵容。";
                if (foreground != game) activatedGame = game;
            }
            var timer = Stopwatch.StartNew();
            while (!(acquired = Interlocked.CompareExchange(ref _scanning, 1, 0) == 0))
            {
                token.ThrowIfCancellationRequested();
                if (!Current() || target is not null && timer.ElapsedMilliseconds > 6000) return "当前识别仍在进行，请稍后重试";
                await Task.Delay(35, token);
            }
            if (activatedGame != IntPtr.Zero && !await WaitForGameForegroundAsync(activatedGame, User32.GetForegroundWindow, token))
                return "游戏窗口未切到前台，请回到游戏的休整画面";
            long captureTick = CaptureTick();
            var queueMs = timer.Elapsed.TotalMilliseconds;
            if (CaptureField() is not { } image || !Current()) return "未取得当前游戏画面，本次未更新阵容";
            var capturedMs = timer.Elapsed.TotalMilliseconds;
            token.ThrowIfCancellationRequested();
            var size = ImageBytes.GetDimensions(image);
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
            if (PassiveSpectating || BoardRecognizer.BoardControls(pixels).Spectating)
            {
                if (target != null) return "正在观战，请返回自己的棋盘后复核";
            }
            else if (manual != null) manual.Frame = new(DateTimeOffset.Now, "手动阵容识别输入", image);
            bool detailOpen = FieldDetailFocus.Visible(pixels);
            ShopEconomy? hud = null;
            if (target == null && !detailOpen)
            {
                lock (_runLock)
                {
                    // Include the right/bottom overhang of the separate round-number OCR crop.
                    double scale = Math.Min(size.Width/1920d, size.Height/1080d);
                    if (_fieldObservations.LastOrDefault() is { ManualPreparation: { IsPreparation: true, Round: not null } previous } prior &&
                        _reviewBoard is {} previousBoard &&
                        prior.RunRevision == run && prior.CaptureRevision == revision && ReferenceEquals(prior.Connection, connection) &&
                        pixels.SameRegion(previousBoard.Frame, 0, 0, (int)Math.Ceiling(size.Width*.6+66*scale),
                            (int)Math.Ceiling(size.Height*.09+6*scale)))
                        hud = previous;
                }
            }
            bool hudReused = hud != null;
            hud ??= await EconomyReader.ReadPreparationAsync(image, size.Width, size.Height);
            token.ThrowIfCancellationRequested();
            if (manual != null && hud.Round is int observedRound) manual.Round = observedRound;
            if (target != null && (!hud.IsPreparation || hud.Round == null || !Current())) return "请在休整阶段识别阵容";
            if (!Current()) return "对局或画面来源已切换，请重新识别";
            if (!hud.IsPreparation) return "未识别到休整阶段，请在休整阶段识别阵容";
            if (hud.Round is not int round) return "已识别到休整阶段，但未读出回合数";
            if (target == null)
            {
                if (detailOpen) return "请先收起干员详情，再识别全场";
                bool sameSource = ReferenceEquals(connection, _lastConnection) && revision == _lastCaptureRevision;
                if (!sameSource && ConfirmedMap != null) return "对局或画面来源已切换，请重新识别";
                var reader = sameSource ? BoardRecognizer! : _mapSearch;
                var board = reader.Recognize(pixels, out var bossSide, review: reader.KnownMap != null && ReviewBossBoard(hud));
                if (board == null) return bossSide.HasValue ? "已检测到 Boss 血条，但未能确定棋盘地图" : "未能确定棋盘地图，请回到可见完整棋盘的休整画面";
                if (LiveFieldReader.IsDragging(pixels)) return "棋盘正在拖动干员，请松开后识别阵容";
                var preparedMs = timer.Elapsed.TotalMilliseconds;
                if (!ObserveField(image, pixels, board, round, [], hud, false, captureTick, run, connection, revision,
                    true, hud.Mode, true, ownBoard, token, reader.KnownMap != null ? reader : null))
                    return "棋盘或本局名单已变化，请重新识别";
                token.ThrowIfCancellationRequested();
                var roster = LiveRoster;
                if (!Current() || roster.Map != board.Map.Id || roster.Round != round) return "对局已切换，请重新识别";
                var units = roster.Units;
                int bench = units.Count(u => u.Mark.Slot.Bench);
                var pending = units.Where(u => u.Name == null).Select(u => u.Mark.Slot.ToString()).ToArray();
                var summary = $"上场 {units.Count-bench} 人 · 整备区 {bench} 人 · 已认出 {units.Count-pending.Length} 人";
                if (pending.Length > 0) summary += $" · {pending.Length} 人待复核（{string.Join("、",pending)}）";
                AppLogger.Info("LiveField",$"round={round} 阵容识别：{summary}");
                AppLogger.Info("LiveField",$"manual timing queue={queueMs:F1}ms capture={capturedMs-queueMs:F1}ms prepare={preparedMs-capturedMs:F1}ms field={timer.Elapsed.TotalMilliseconds-preparedMs:F1}ms hudReused={hudReused}");
                manual!.Completed = true;
                return summary;
            }
            (BmpPixels Frame, BoardMatch Board, LiveRoster Roster, IReadOnlyList<FieldMark> Marks)? reference;
            lock (_runLock) reference = _reviewBoard;
            if (reference is not { } normal || normal.Roster.Round != round ||
                normal.Frame.Width != size.Width || normal.Frame.Height != size.Height || !Current()) return "请先返回当前棋盘再复核";
            var unit = normal.Roster.Units.FirstOrDefault(u=>u.Id==target.Id && ReferenceEquals(u.Mark,target.Mark));
            if (unit == null) return "该干员已移动，请重新选择";
            FieldDetailFocus focus;
            FieldMark? beforeClick=normal.Marks.FirstOrDefault(m=>m.Slot==unit.Mark.Slot);
            // Pick a click point only from a fresh frame in the camera that is actually visible.
            if (CaptureField() is not { } before || ImageBytes.GetDimensions(before) != size || !Current())
                return "游戏画面已切换，请重新选择";
            var freshPixels=BmpPixels.TryRead(ImageBytes.ToBmp(before))!;
            if (PassiveSpectating || BoardRecognizer.BoardControls(freshPixels).Spectating || LiveRoster.Observations.LastOrDefault()?.Spectating == true)
                return "正在观战，请返回自己的棋盘后复核";
            var samples = RecognitionDiagnostics.Samples;
            var review = samples.Begin($"干员复核 · {unit.Mark.Slot}", round);
            var reviewGame = LiveRoster.Observations.LastOrDefault()?.Game;
            samples.Step(review, "点击前", before);
            Point? click=null;
            BoardMatch? clickedBoard = null;
            if (FieldDetailFocus.Visible(freshPixels))
            {
                focus=new FieldDetailFocus(normal.Frame,normal.Board.Camera,normal.Marks);
                var selected=focus.Locate(freshPixels);
                if(selected==null) return Unresolved("未能确认详情对应的格子，请收起详情重试，或右键手动更换", "focus=unknown");
                if(selected.Value.Mark.Slot!=unit.Mark.Slot)
                {
                    var other=selected.Value.Mark.Foot;
                    var destination=normal.Marks.FirstOrDefault(m=>m.Slot==unit.Mark.Slot && m.Tier==unit.Mark.Tier);
                    if(destination==null) return Unresolved($"{unit.Mark.Slot} · 未检测到对应的占用角标");
                    double zoom=selected.Value.Zoom;
                    int x=(int)(size.Width*.5+(destination.Foot.X-other.X)*zoom);
                    int y=(int)(size.Height*selected.Value.CenterY+(destination.Foot.Y-other.Y)*zoom-size.Width*.021);
                    // In the open detail camera only use the unobstructed band below the action buttons.
                    if (x<size.Width*.40 || x>size.Width*.81 || y<size.Height*.61 || y>size.Height*.75)
                        return "目标被详情控件遮挡，请先收起详情再复核";
                    click=new(x,y);
                }
            }
            else
            {
                var same=_mapSearch.Recognize(freshPixels, out _, review: true);
                if (same?.Map.Id != normal.Board.Map.Id ||
                    LiveFieldReader.IsDragging(freshPixels)) return "画面已切换，请重新选择";
                var marks=LiveReader.Read(freshPixels,same,false);
                var current=marks.FirstOrDefault(m=>m.Slot==unit.Mark.Slot && m.Tier==unit.Mark.Tier);
                if(current==null) return Unresolved($"{unit.Mark.Slot} · 未检测到对应的占用角标");
                focus=new FieldDetailFocus(freshPixels,same.Camera,marks);
                lock (_runLock)
                {
                    if (!Current()) return "对局已切换";
                    _reviewBoard=(freshPixels,same,normal.Roster,marks);
                }
                beforeClick=current;
                clickedBoard=same;
                // Aim inside the torso. An adjacent melee sprite or a summon can cover the lower edge.
                click=current.Slot.Bench ? new(current.Foot.X,current.Foot.Y-(int)Math.Round(current.Tile*.15))
                    : new(current.Foot.X+(int)Math.Round(current.Tile*.06),current.Foot.Y-(int)Math.Round(current.Tile*.30));
                // A unit immediately behind the target can intercept the torso tap before its name is known.
                if (!current.Slot.Bench && marks.Any(m => !m.Slot.Bench && m.Slot.Col == current.Slot.Col && m.Slot.Row == current.Slot.Row - 1))
                    click = LiveReader.CellCenter(current.Slot, same, freshPixels);
            }
            if (click is Point point && (!Current() || SendFieldClick(point, new Size(size.Width,size.Height), "复核干员") != ClickResult.Sent))
            {
                samples.Step(review, $"游戏未接收点击 {click}");
                return "游戏未接收复核点击";
            }
            samples.Step(review, $"目标 {unit.Mark.Slot} · 点击 {click} · 画面 {size.Width}×{size.Height}");
            AppLogger.Info("LiveField",$"review slot={unit.Mark.Slot} click={click.HasValue} point={click} frame={size.Width}x{size.Height} detailWasOpen={detailOpen}");
            string? last = null;
            string reason = "capture-changed";
            bool mayRetry = clickedBoard != null && !unit.Mark.Slot.Bench;
            for (int attempt = 0; attempt < 4 && Current(); attempt++)
            {
                await Task.Delay(120);
                if (CaptureField() is not { } fresh || ImageBytes.GetDimensions(fresh) != size) break;
                var freshFrame=BmpPixels.TryRead(ImageBytes.ToBmp(fresh))!;
                if (BoardRecognizer.BoardControls(freshFrame).Spectating) return "已切换到观战，停止复核";
                bool visible = FieldDetailFocus.Visible(freshFrame);
                if (visible) mayRetry = false;
                var selectedSlot = visible ? focus.Locate(freshFrame)?.Mark.Slot : null;
                if (selectedSlot != unit.Mark.Slot)
                {
                    reason = !visible ? "panel-hidden" : $"focus={selectedSlot?.ToString() ?? "unknown"}";
                    samples.Step(review, $"目标 {unit.Mark.Slot} · {reason}", fresh);
                    last=null;
                    if (mayRetry && attempt == 2)
                    {
                        mayRetry = false;
                        var retryHud = await EconomyReader.ReadPreparationAsync(fresh,size.Width,size.Height);
                        if (!Current() || !retryHud.IsPreparation || retryHud.Round != round ||
                            CaptureField() is not { } retryFrame || ImageBytes.GetDimensions(retryFrame) != size) break;
                        freshFrame = BmpPixels.TryRead(ImageBytes.ToBmp(retryFrame))!;
                        if (BoardRecognizer.BoardControls(freshFrame).Spectating) return "已切换到观战，停止复核";
                        if (FieldDetailFocus.Visible(freshFrame))
                        {
                            attempt = -1;
                            continue;
                        }
                        var board = _mapSearch.Recognize(freshFrame, out _, review: true);
                        if (board?.Map.Id != clickedBoard!.Map.Id || board.Camera != clickedBoard.Camera ||
                            LiveFieldReader.IsDragging(freshFrame)) break;
                        var marks = LiveReader.Read(freshFrame,board,false);
                        var current = marks.FirstOrDefault(m => m.Slot == unit.Mark.Slot && m.Tier == beforeClick!.Tier);
                        if (current == null || LiveFieldState.Difference(beforeClick!.Appearance,current.Appearance) >= 24) break;
                        var alternate = LiveReader.CellCenter(current.Slot,board,freshFrame);
                        if (alternate == click)
                            alternate = new(current.Foot.X,current.Foot.Y-(int)Math.Round(current.Tile*.16));
                        if (!Current()) break;
                        var sent = SendFieldClick(alternate, new Size(size.Width,size.Height), "复核干员");
                        samples.Step(review,$"目标 {current.Slot} · 补点 {alternate} · {sent}",retryFrame);
                        AppLogger.Info("LiveField",$"review slot={current.Slot} retry={sent} point={alternate}");
                        if (sent != ClickResult.Sent) break;
                        focus = new FieldDetailFocus(freshFrame,board.Camera,marks);
                        beforeClick = current;
                        attempt = -1;
                    }
                    continue;
                }
                var name = await DetailName(fresh);
                reason = name == null ? "name-unreadable" : "name-awaiting-agreement";
                samples.Step(review, $"选中 {selectedSlot} · 姓名 {name ?? "未读出"}", fresh);
                if (name != null && name == last)
                {
                    var checkedHud = await EconomyReader.ReadPreparationAsync(fresh,size.Width,size.Height);
                    if (!checkedHud.IsPreparation || checkedHud.Round != round) return "回合或阶段已变化，请重新选择";
                    string result;
                    FieldOwnership? ownership;
                    lock (_runLock)
                    {
                        if (!Current()) return "对局已切换";
                        var saved = _liveState?.Roster.Units.FirstOrDefault(u=>u.Id==unit.Id && u.Mark.Slot==unit.Mark.Slot);
                        if (saved == null) return "该干员已移动";
                        if (saved.Manual && saved.Name != name) return $"详情为{name} · 已保留手动记录{saved.Name}";
                        result = saved.Manual ? $"详情与手动记录一致 · {name}" : $"{unit.Mark.Slot} · 已核实为{name}";
                        if (!_liveState!.Confirm(unit.Id,unit.Mark.Slot,name,saved.Manual,beforeClick))
                            return "该干员已移动，请重新选择";
                        ResolveLiveSlot(unit.Mark.Slot);
                        ownership = Ownership(unit.Id, saved.Name);
                    }
                    PublishField(ownership);
                    AppLogger.Info("LiveField",$"review slot={unit.Mark.Slot} detail={name}");
                    result += await ReturnToBoard();
                    samples.Step(review, result);
                    return result;
                }
                last = name;
            }
            AppLogger.Info("LiveField",$"review slot={unit.Mark.Slot} reason={reason}");
            return Unresolved(reason == "panel-hidden" ? "未打开角色详情，请重新复核。若为召唤物/装备，可右键忽略" :
                "详情未能核实，可右键选择「更换干员并记住」", reason);

            async Task<string> ReturnToBoard()
            {
                if (!Current() || CaptureField() is not { } latest || ImageBytes.GetDimensions(latest) != size) return "";
                var panel = BmpPixels.TryRead(ImageBytes.ToBmp(latest))!;
                if (!FieldDetailFocus.Visible(panel) || focus.Locate(panel)?.Mark.Slot != unit.Mark.Slot) return "";
                var closingHud = await EconomyReader.ReadPreparationAsync(latest,size.Width,size.Height);
                if (!closingHud.IsPreparation || closingHud.Round != round || !Current()) return "";
                // Unoccupied background between the round HUD and the ready button, above the detail actions.
                var background = new Point((int)(size.Width*.76),(int)(size.Height*.12));
                if (SendFieldClick(background, new Size(size.Width,size.Height), "收起干员详情") != ClickResult.Sent)
                    return " · 请手动收起详情";
                for (int i=0; i<2; i++)
                {
                    await Task.Delay(150);
                    if (!Current() || CaptureField() is not { } after || ImageBytes.GetDimensions(after) != size) return "";
                    var screen = BmpPixels.TryRead(ImageBytes.ToBmp(after))!;
                    if (BoardRecognizer.BoardControls(screen).Spectating) return "";
                    samples.Step(review, "收起详情后", after);
                    if (!FieldDetailFocus.Visible(screen))
                        return _mapSearch.Recognize(screen, out _, review: true)?.Map.Id == normal.Board.Map.Id ? " · 已返回棋盘" : "";
                }
                return " · 请手动收起详情";
            }

            string Unresolved(string message, string? failure = null)
            {
                lock (_runLock)
                {
                    if (!Current()) return "对局已切换，请重新识别";
                    _liveState?.ReviewFailed(unit.Id,unit.Mark.Slot);
                }
                samples.Step(review, message);
                if (failure != null && reviewGame.HasValue && samples.Event(review) is { } failed)
                {
                    try { SaveFieldReview(reviewGame.Value, failed with { Result = $"{target.Mark.Slot} · {failure} · {message}" }); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { AppLogger.Warn("Feedback", "复核留样失败：" + ex.GetType().Name); }
                }
                AppLogger.Info("LiveField",$"review slot={unit.Mark.Slot} unresolved={message}");
                LiveFieldChanged?.Invoke();
                return message;
            }
        }
        finally
        {
            if (acquired) Interlocked.Exchange(ref _scanning, 0);
        }
    }

    private async Task<string?> DetailName(byte[] frame)
    {
        var (w,h) = ImageBytes.GetDimensions(frame);
        // The name is the single row between the class icon and the level and stats.
        var lines = await _ocrEngine.RecognizeRegionAsync(frame, (int)(w*.005), (int)(h*.247), (int)(w*.22), (int)(h*.054));
        foreach (var line in lines)
        {
            var text = line.Text.Trim().Replace(" ", "").Replace('傑', '杰');
            if (FieldTiers.ContainsKey(text)) return text;
            var quoted = "“" + text.Trim('“','”','"') + "”";
            if (FieldTiers.ContainsKey(quoted)) return quoted;
        }
        return null;
    }
}
