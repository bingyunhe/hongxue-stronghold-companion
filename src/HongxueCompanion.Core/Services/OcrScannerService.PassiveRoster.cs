using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    // Keep visual tracking alive underneath. Never pass synthetic marks to the image matcher.
    private LiveRoster? _passiveRoster;
    private readonly Dictionary<FieldSlot, LiveUnit?> _passiveEdits = [];
    private LiveRoster? PassiveRoster => Fusion.Roster.IsDefault ? null : _passiveRoster;
    public bool HasPassiveRoster { get { lock (_runLock) return PassiveRoster != null; } }

    private string? PassiveMap
    {
        get
        {
            if ((ManualMap ?? ConfirmedMap ?? _board.Current?.Map) is { } map) return map.Id;
            // A manual visual read may be the only available map when automatic scans are off.
            return _fieldObservations.LastOrDefault() is { PersonalBoard: true } visual &&
                visual.RunRevision == _runRevision && IsCurrentCapture(visual.Connection, visual.CaptureRevision)
                ? visual.Map : null;
        }
    }

    private FieldOwnership? UpdatePassiveRoster(DualSourceFusion before, DualSourceFusion next)
    {
        bool first = before.Roster.IsDefault || before.MatchGeneration != next.MatchGeneration;
        if (first || next.Roster.IsDefault) _passiveEdits.Clear();
        if (next.Roster.IsDefault)
        {
            _passiveRoster = null;
            return null;
        }

        int round = next.Round?.Round ?? _economy.Current?.Round ?? 0;
        if (!first && next.Diy == before.Diy && round == _passiveRoster?.Round && PassiveMap == _passiveRoster.Map &&
            next.Roster.AsSpan().SequenceEqual(before.Roster.AsSpan()) &&
            next.Equips.AsSpan().SequenceEqual(before.Equips.AsSpan())) return null;

        // A correction belongs to the observed occupant (or gap) until the slot changes.
        foreach (var slot in _passiveEdits.Keys.ToArray())
        {
            if (before.Roster.Where(p => PassiveChessCatalog.Slot(p) == slot).Select(p => p.ChessId)
                .SequenceEqual(next.Roster.Where(p => PassiveChessCatalog.Slot(p) == slot).Select(p => p.ChessId))) continue;
            _passiveEdits.Remove(slot);
        }

        var units = new List<LiveUnit>();
        var occupied = new HashSet<FieldSlot>();
        var uncertain = new HashSet<FieldSlot>();
        foreach (var piece in next.Roster)
        {
            if (PassiveChessCatalog.Slot(piece) is not { } slot || _passiveEdits.ContainsKey(slot)) continue;
            if (!occupied.Add(slot))
            {
                units.RemoveAll(u => u.Mark.Slot == slot);
                uncertain.Add(slot);
                continue;
            }
            if (PassiveChessCatalog.Resolve(piece.ChessId, next.Diy) is not { } op)
            {
                uncertain.Add(slot);
                continue;
            }
            units.Add(PassiveUnit(slot, op.OperatorName, op.IsElite, false) with
            {
                Equipment = piece.Equipment.AsSpan().ToArray(),
                Facing = slot.Bench ? null : PassiveChessCatalog.FacingOf(piece)
            });
        }
        foreach (var edit in _passiveEdits.Values)
        {
            if (edit == null) continue;
            var piece = next.Roster.FirstOrDefault(p => PassiveChessCatalog.Slot(p) == edit.Mark.Slot);
            units.Add(edit with
            {
                Equipment = piece.Equipment.AsSpan().ToArray(),
                Facing = edit.Mark.Slot.Bench || piece == default ? null : PassiveChessCatalog.FacingOf(piece)
            });
        }
        return SetPassiveRoster(units, round, [.. uncertain]) with { FirstPassive = first };
    }

    private LiveUnit PassiveUnit(FieldSlot slot, string name, bool elite, bool manual)
    {
        var mark = new FieldMark(slot, FieldTiers.GetValueOrDefault(name), default, [], null);
        long id = -1 - slot.Col - (slot.Row + 1) * 10;
        return new(mark, id, name, null, true, manual) { Passive = true, IsElite = elite };
    }

    private FieldOwnership SetPassiveRoster(IReadOnlyList<LiveUnit> units, int round, FieldSlot[] uncertain)
    {
        var map = PassiveMap;
        var frame = new FieldObservation(_fieldGame, new(DateTimeOffset.UtcNow, "旁路阵容", []), map ?? "", round, units, [])
        {
            Passive = true, PersonalBoard = true, PersonalRoster = true, UncertainSlots = uncertain,
            RunRevision = _runRevision, Connection = _getConnection?.Invoke(), CaptureRevision = CaptureRevision
        };
        _passiveRoster = new(map, round, units) { Observations = [frame], Equips = Fusion.Equips.AsSpan().ToArray() };
        return new(frame, units) { Sequence = ++_ownershipSequence };
    }

    private void RefreshPassiveMap()
    {
        lock (_runLock)
        {
            if (PassiveRoster is not { } roster) return;
            var map = PassiveMap;
            if (roster.Map == map) return;
            var frame = roster.Observations[0] with { Map = map ?? "" };
            _passiveRoster = roster with { Map = map, Observations = [frame] };
        }
        LiveFieldChanged?.Invoke();
    }

    private bool EditPassiveSlot(FieldObservation? displayed, FieldSlot slot, LiveUnit? target, string? name, bool sold = false)
    {
        FieldOwnership ownership;
        lock (_runLock)
        {
            if (PassiveRoster is not { } roster || name != null && !FieldTiers.ContainsKey(name)) return false;
            if (slot.Bench ? slot.Col is < 0 or > 9 : slot.Row is < 0 or > 3 || slot.Col is < 0 or > 6) return false;
            var frame = roster.Observations[0];
            if (displayed != null && !ReferenceEquals(frame, displayed) ||
                !ReferenceEquals(roster.Units.FirstOrDefault(u => u.Mark.Slot == slot), target)) return false;
            var units = roster.Units.Where(u => u.Mark.Slot != slot).ToList();
            var edit = name == null ? null : PassiveUnit(slot, name, target?.Name == name && target.IsElite, true)
                with { Equipment = target?.Equipment ?? [], Facing = target?.Facing };
            _passiveEdits[slot] = edit;
            if (edit != null) units.Add(edit);
            ownership = SetPassiveRoster(units, frame.Round, [.. frame.UncertainSlots.Where(s => s != slot)])
                with { Sold = sold ? target?.Name : null };
        }
        PublishField(ownership);
        return true;
    }
}
