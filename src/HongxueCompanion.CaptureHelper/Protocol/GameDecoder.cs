using System.Collections.Immutable;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.CaptureHelper;

// Sequential big-endian layout checked against the authorized MIT wire.py and
// the local ETW probe. Only predefined game identifiers are compared as bytes.
internal sealed partial class GameDecoder
{
    private static readonly byte[][] EffectKeys = CaptureContract.EffectKeys.Select(Encoding.ASCII.GetBytes).ToArray();
    private static readonly byte[][] Bonds = CaptureContract.Bonds.Select(Encoding.ASCII.GetBytes).ToArray();
    private static readonly byte[][] CustomKeys = DiyOperators.Entries.Select(e => Encoding.ASCII.GetBytes(e.CharId)).ToArray();
    private static readonly byte[][] Modes = CaptureContract.Modes.Select(e => Encoding.ASCII.GetBytes(e.Key)).ToArray();
    private static readonly byte[][] Stages = CaptureContract.Stages.Select(e => Encoding.ASCII.GetBytes(e.Key)).ToArray();
    private static readonly byte[][] Bosses = CaptureContract.Bosses.Select(e => Encoding.ASCII.GetBytes(e.Key)).ToArray();
    private static readonly byte[][] Training = CaptureContract.Training.Select(e => Encoding.ASCII.GetBytes(e.Key)).ToArray();
    private static readonly byte[][] Enemies = CaptureContract.Enemies.Select(e => Encoding.ASCII.GetBytes(e.Key)).ToArray();

    private static int Lookup(ReadOnlySpan<byte> key, byte[][] table)
    {
        for (int i = 0; i < table.Length; i++)
            if (key.SequenceEqual(table[i])) return i;
        return -1;
    }

    private byte _seat;
    private bool _solo;
    private ViewOwnership _view;
    private int _request;
    private long _when;
    private Dictionary<int, ushort> _pieces = [];
    private Dictionary<int, ushort> _equips = [];
    private Dictionary<int, ImmutableArray<ushort>> _attached = [];
    private bool _hasDeployment;
    private readonly record struct Placement(int Position, byte Direction);
    private Dictionary<int, Placement> _positions = [];
    private byte? _round;

    internal void Reset()
    {
        _seat = 0;
        _solo = false;
        _view = ViewOwnership.Unknown;
        _request = 0;
        _round = null;
        _combat = null;
        _teamDiy.Clear();
        _betweenBosses = false;
        ClearDeployment();
    }

    private void ClearDeployment()
    {
        _hasDeployment = false;
        _pieces.Clear();
        _positions.Clear();
        _equips.Clear();
        _attached.Clear();
    }

    internal CaptureEvent? Request(int id, long now)
    {
        if (id is not (317 or 327 or 355)) return null;
        _request = id;
        _when = now;
        if (id != 355) return null;
        _view = ViewOwnership.Unknown;
        // A move on returning to our board cannot prove that the former roster
        // still exists. Require a fresh preparation to map instance IDs again.
        ClearDeployment();
        return new(EventKind.View, Seat: _seat);
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _data = bytes;
        internal ReadOnlySpan<byte> Take(int length)
        {
            if ((uint)length > _data.Length) throw new InvalidDataException();
            var part = _data[..length];
            _data = _data[length..];
            return part;
        }
        internal byte Byte() => Take(1)[0];
        internal ushort Short() => ReadUInt16BigEndian(Take(2));
        internal int Int() => ReadInt32BigEndian(Take(4));
        internal int Count(int max = 4096)
        {
            int n = Short();
            if (n > max || n > _data.Length) throw new InvalidDataException();
            return n;
        }
        internal byte Seat() => Byte() is >= 1 and <= 4 and var seat ? seat : throw new InvalidDataException();
        internal byte Round() => Byte() is <= 15 and var round ? round : throw new InvalidDataException();
        internal ReadOnlySpan<byte> Text() => Take(Short());
        internal void Skip(int n = 1) { for (; n > 0; n--) Text(); }
        internal void Rows(int width) => Take(Short() * width);
        internal void Finish() { if (!_data.IsEmpty) throw new InvalidDataException(); }
    }

    internal CaptureEvent? Decode(int id, ReadOnlySpan<byte> body, long now)
    {
        var r = new Reader(body);
        if (id is 310 or 344 or 348 or 366) return CombatUpdate(id, ref r, now);
        if (id == 802) return Room(ref r);
        if (id is 300 or 302) return Scene(ref r, id == 300);
        if (now - _when > 2000 || now < _when) _request = 0;
        if (id == 328)
        {
            byte seat = r.Seat();
            var updates = Positions(ref r, out var bonds);
            r.Finish();
            bool changed = ObserveSeat(seat, id);
            if (_seat != seat || _view != ViewOwnership.Own)
                return changed ? new(EventKind.View, View: _view, Seat: _seat) : null;
            foreach (var (instance, position) in updates)
                if (_pieces.ContainsKey(instance) || _equips.ContainsKey(instance)) _positions[instance] = position;
            return new(EventKind.Movement, View: _view, Seat: _seat,
                Pieces: _hasDeployment ? VisiblePieces() : default, MatchBonds: bonds,
                Equips: _hasDeployment ? StoredItems() : default);
        }
        if (id == 354)
        {
            r.Take(4);
            if (!r.Take(3).SequenceEqual("\0\0\x01"u8)) return null;
        }
        else if (id != 306) return null;
        var player = Preparation(ref r);
        r.Finish();
        bool switched = ObserveSeat(player.Seat, id);
        if (_seat != player.Seat || _view != ViewOwnership.Own)
            return switched ? new(EventKind.View, View: _view, Seat: _seat) : null;
        return Mine((EventKind)id, new(player.Round, null), player);
    }

    private bool ObserveSeat(byte seat, int id)
    {
        if (_request == 355 && id is 306 or 328)
        {
            _request = 0;
            _view = _seat == 0 ? ViewOwnership.Unknown :
                seat == _seat ? ViewOwnership.Own : ViewOwnership.Spectating;
            return true;
        }
        if (!(_request == 317 && id == 354 || _request == 327 && id == 328)) return false;
        _request = 0;
        if (_view == ViewOwnership.Spectating) return false;
        if (_seat == 0) _seat = seat;
        _view = _seat == seat ? ViewOwnership.Own : ViewOwnership.Unknown;
        if (_view == ViewOwnership.Unknown) ClearDeployment();
        return true;
    }

    private ImmutableArray<Piece> VisiblePieces()
    {
        var result = ImmutableArray.CreateBuilder<Piece>(_pieces.Count);
        foreach (var (instance, chess) in _pieces)
        {
            if (!_positions.TryGetValue(instance, out var placement)) return default;
            result.Add(new(chess, placement.Position, _attached.GetValueOrDefault(instance), placement.Direction));
        }
        return result.MoveToImmutable();
    }

    private ImmutableArray<StoredEquipment> StoredItems()
    {
        if (_equips.Count == 0) return [];
        var result = ImmutableArray.CreateBuilder<StoredEquipment>();
        foreach (var (instance, id) in _equips)
            if (_positions.TryGetValue(instance, out var item) && item.Position is <= 0 and >= -127)
                result.Add(new(id, item.Position));
        result.Sort((a, b) => b.Position.CompareTo(a.Position));
        return result.ToImmutable();
    }

    private CaptureEvent Mine(EventKind kind, RoundState round, Player player)
    {
        if (_round != round.Round) _combat = null;
        _round = round.Round;
        _pieces = player.Pieces;
        _positions = player.Positions;
        _hasDeployment = true;
        _equips = player.Gear!.Stored;
        _attached = player.Gear.Attached;
        return new(kind, View: _view, Seat: _seat, Round: round, Economy: player.Economy,
            Pieces: VisiblePieces(), Pools: player.Pools, MatchBonds: player.Bonds, Effects: player.Effects,
            Equips: StoredItems(), Hp: player.Hp);
    }

    private static byte Bond(ReadOnlySpan<byte> key)
    {
        for (byte i = 0; i < Bonds.Length; i++)
            if (key.SequenceEqual(Bonds[i])) return i;
        throw new InvalidDataException();
    }

    private static byte Index(ReadOnlySpan<byte> key, byte[][] table) =>
        Lookup(key, table) is >= 0 and var index ? (byte)index : byte.MaxValue;

    private static CaptureEvent Room(ref Reader r)
    {
        r.Take(11);
        // Only compare room metadata before the player list, never player fields.
        byte mode = Index(r.Text(), Modes);
        byte other = Index(r.Text(), Modes);
        if (mode == byte.MaxValue) mode = other;
        int count = r.Count();
        for (int i = 0; i < count; i++)
        {
            byte candidate = Index(r.Text(), Modes);
            if (count == 1 && mode == byte.MaxValue) mode = candidate;
        }
        byte selectedMode = Index(r.Text(), Modes);
        if (selectedMode != byte.MaxValue) mode = selectedMode;
        var bans = new HashSet<byte>();
        for (int n = r.Count(8); n > 0; n--)
        {
            r.Skip(7); r.Byte(); r.Skip(); r.Byte();
            r.Skip(r.Count()); r.Skip();
            byte selected = r.Take(16)[15];
            for (int j = r.Count(); j > 0; j--)
            {
                byte option = r.Byte();
                for (int k = r.Count(); k > 0; k--)
                {
                    var key = r.Text();
                    if (option == selected) bans.Add(Bond(key));
                    r.Rows(2);
                }
            }
            r.Rows(2);
        }
        // Room status can have a trailing extension. It is never forwarded.
        return new(EventKind.Bans, Bans: [.. bans.Order()], Mode: mode);
    }

    private static DiySlot? ReadDiy(ReadOnlySpan<byte> chess, ReadOnlySpan<byte> character)
    {
        if (chess.Length != 19 || !chess.StartsWith("chess_char_"u8) || chess[11] is not ((byte)'5' or (byte)'6') ||
            !chess[12..16].SequenceEqual("_diy"u8) || chess[16] is < (byte)'1' or > (byte)'6' ||
            !chess[17..].SequenceEqual("_a"u8)) return null;
        for (byte i = 0; i < CustomKeys.Length; i++)
            if (character.SequenceEqual(CustomKeys[i]))
                return new((byte)((chess[11] - '5') * 6 + chess[16] - '1'), i);
        return null;
    }

    private static (byte Seat, ImmutableArray<byte> Bans, ImmutableArray<DiySlot> Diy) Opening(
        ref Reader r, Dictionary<(byte, byte), byte> teamDiy, out byte mode, out byte stage, out byte boss, out byte hiddenBoss)
    {
        mode = Index(r.Text(), Modes);
        stage = Index(r.Text(), Stages);
        boss = Index(r.Text(), Bosses);
        hiddenBoss = Index(r.Text(), Bosses);
        r.Take(4);
        byte receiver = r.Seat();
        var bans = ImmutableArray.CreateBuilder<byte>(r.Count(Bonds.Length));
        while (bans.Count < bans.Capacity) bans.Add(Bond(r.Text()));
        var seats = new HashSet<byte>();
        var diy = ImmutableArray.CreateBuilder<DiySlot>();
        for (int n = r.Count(4); n > 0; n--)
        {
            r.Skip();
            byte seat = r.Seat();
            if (!seats.Add(seat)) throw new InvalidDataException();
            for (int j = r.Count(); j > 0; j--)
            {
                var chess = r.Text();
                var character = r.Text();
                if (seat != receiver && ReadDiy(chess, character) is { } other)
                    teamDiy[(seat, other.Slot)] = other.Operator;
                if (seat == receiver && ReadDiy(chess, character) is { } entry)
                {
                    if (diy.Any(d => d.Slot == entry.Slot)) throw new InvalidDataException();
                    diy.Add(entry);
                }
                r.Skip(4); r.Take(3);
                r.Skip(r.Count()); r.Byte();
            }
            r.Skip(7); r.Take(5); r.Skip(); r.Byte(); r.Skip();
            for (int j = r.Count(); j > 0; j--) { r.Skip(); r.Rows(2); }
        }
        if (!seats.Contains(receiver)) throw new InvalidDataException();
        return (receiver, bans.MoveToImmutable(), diy.ToImmutable());
    }

    private static (ushort Count, ushort Options) Decisions(ref Reader r, bool shared)
    {
        int n = r.Count(), options = 0;
        for (int i = 0; i < n; i++)
        {
            int size = r.Count();
            options += size;
            if (options > ushort.MaxValue) throw new InvalidDataException();
            for (int j = 0; j < size; j++) { r.Skip(); r.Take(2); }
            if (shared) r.Rows(2);
            r.Skip();
            if (shared) r.Take(10);
        }
        return ((ushort)n, (ushort)options);
    }

    private static void Effects(ref Reader r)
    {
        for (int n = r.Count(); n > 0; n--) { r.Skip(); r.Take(4); }
    }

    private static Dictionary<int, Placement> Positions(ref Reader r, out ImmutableArray<MatchBond> bonds)
    {
        var positions = new Dictionary<int, Placement>();
        for (int n = r.Count(512); n > 0; n--)
        {
            int instance = r.Int(), position = r.Int();
            byte direction = (byte)(r.Short() >> 8);
            positions[instance] = new(position, position > 0 && direction <= 3 ? direction : byte.MaxValue);
        }
        var rows = ImmutableArray.CreateBuilder<MatchBond>();
        int seen = 0;
        for (int n = r.Count(); n > 0; n--)
        {
            var row = r.Take(7);
            byte id = row[5];
            if (id == 0 || id > Bonds.Length || row[0] > 1 || (seen & (1 << id)) != 0) continue;
            seen |= 1 << id;
            rows.Add(new(id, row[0] == 1, ReadUInt16BigEndian(row[1..]), row[6]));
        }
        bonds = rows.ToImmutable();
        return positions;
    }

    private sealed class EquipmentSet
    {
        internal readonly Dictionary<int, ushort> Stored = [];
        internal readonly Dictionary<int, ImmutableArray<ushort>> Attached = [];
    }

    private static Dictionary<int, ushort> Deployment(ref Reader r, out Dictionary<int, Placement> positions,
        out ImmutableArray<MatchBond> bonds, EquipmentSet? gear = null)
    {
        var pieces = new Dictionary<int, ushort>();
        Dictionary<int, int>? owners = gear == null ? null : [];
        for (int n = r.Count(128); n > 0; n--)
        {
            int instance = r.Int();
            if (owners == null) r.Rows(4);
            else for (int j = r.Count(128); j > 0; j--)
                if (!owners.TryAdd(r.Int(), instance)) throw new InvalidDataException();
            if (!pieces.TryAdd(instance, r.Short())) throw new InvalidDataException();
            r.Take(3);
        }
        if (gear == null) r.Rows(6);
        else for (int n = r.Count(128); n > 0; n--)
        {
            int instance = r.Int();
            ushort id = r.Short();
            if (!CaptureContract.IsEquipment(id)) continue;
            if (owners!.TryGetValue(instance, out int owner))
                gear.Attached[owner] = gear.Attached.TryGetValue(owner, out var ids) ? ids.Add(id) : [id];
            else if (!gear.Stored.TryAdd(instance, id)) throw new InvalidDataException();
        }
        r.Rows(6);
        positions = Positions(ref r, out bonds);
        return pieces;
    }

    private sealed record Player(byte Seat, byte Round, EconomyState Economy, Dictionary<int, ushort> Pieces,
        Dictionary<int, Placement> Positions, Pools Pools, ImmutableArray<MatchBond> Bonds, ImmutableArray<MatchEffect> Effects,
        short Hp, EquipmentSet? Gear);

    private static Player Preparation(ref Reader r, byte? ownSeat = null)
    {
        byte seat = r.Seat();
        short hp = ReadInt16BigEndian(r.Take(2));
        byte round = r.Round();
        var shop = r.Take(7);
        var goods = ImmutableArray.CreateBuilder<ShopSlot>(r.Count(32));
        while (goods.Count < goods.Capacity)
            goods.Add(new(r.Byte(), r.Byte(), r.Short(), r.Byte() != 0));
        r.Byte();
        // Foreign preparations only contribute preset counts. Skip their equipment records in place.
        var gear = ownSeat == null || seat == ownSeat ? new EquipmentSet() : null;
        var pieces = Deployment(ref r, out var positions, out var bonds, gear);
        var decisions = Decisions(ref r, false);
        r.Byte();
        int enemies = 0;
        for (int n = r.Count(); n > 0; n--)
        {
            r.Take(4); r.Skip();
            enemies += r.Byte();
            r.Take(5);
            if (enemies > ushort.MaxValue) throw new InvalidDataException();
        }
        r.Rows(3); r.Byte();
        for (int n = r.Count(); n > 0; n--) { r.Take(5); r.Skip(); r.Rows(4); }
        var effects = ImmutableArray.CreateBuilder<MatchEffect>();
        for (int n = r.Count(); n > 0; n--)
        {
            var key = r.Text();
            int value = r.Int();
            if (effects.Count < 128) effects.Add(new(Index(key, EffectKeys), value));
        }
        r.Skip(); r.Take(13);
        return new(seat, round, new(shop[1], shop[0], shop[5], shop[2], goods.MoveToImmutable()),
            pieces, positions, new((ushort)enemies, decisions.Count, decisions.Options), bonds, effects.ToImmutable(), hp, gear);
    }

    internal static CaptureEvent DecodePlan(ReadOnlySpan<byte> body)
    {
        var r = new Reader(body);
        int size = r.Count(CaptureContract.PlanLimit);
        if (size == 0) throw new InvalidDataException();
        var rows = ImmutableArray.CreateBuilder<SpawnPreview>(size);
        ushort incomplete = 0;
        for (int i = 0; i < size; i++)
        {
            byte type = r.Byte();
            int enemy = Lookup(r.Text(), Enemies);
            byte action = r.Byte(), count = r.Byte(), round = r.Round();
            if (round == 0 || count == 0) throw new InvalidDataException();
            if (enemy < 0) incomplete |= (ushort)(1 << round);
            else rows.Add(new(type, (ushort)enemy, action, count, round));
        }
        r.Finish();
        return new(EventKind.Plan, Preview: rows.ToImmutable(), IncompleteRounds: incomplete);
    }

    private CaptureEvent Scene(ref Reader r, bool opening)
    {
        byte mode = byte.MaxValue, stageId = byte.MaxValue, boss = byte.MaxValue, hiddenBoss = byte.MaxValue;
        var teamDiy = opening ? new Dictionary<(byte, byte), byte>() : _teamDiy;
        var (seat, bans, diy) = opening ? Opening(ref r, teamDiy, out mode, out stageId, out boss, out hiddenBoss) : (_seat, default(ImmutableArray<byte>), default(ImmutableArray<DiySlot>));
        r.Byte();
        byte phase = r.Byte(), round = r.Round();
        if (CaptureContract.PhaseName(phase) == null) throw new InvalidDataException();
        r.Take(8);
        var runtime = Runtime(ref r);
        int players = runtime.Count;
        byte sole = players == 1 ? runtime.Keys.Single() : (byte)0;
        short? runtimeHp = runtime.TryGetValue(seat == 0 ? sole : seat, out var status) ? status.Hp : null;
        int previews = r.Count();
        var preview = ImmutableArray.CreateBuilder<SpawnPreview>(Math.Min(previews, byte.MaxValue));
        var waves = ImmutableArray.CreateBuilder<WaveForecast>();
        bool unknown = false;
        for (int n = previews; n > 0; n--)
        {
            byte type = r.Byte();
            var key = r.Text();
            int enemy = Lookup(key, Enemies);
            byte action = r.Byte(), count = r.Byte(), number = r.Byte();
            if (opening && key.IsEmpty && count == 0)
            {
                if (number is >= 1 and <= 15 && type > 0 && type <= Training.Length && !waves.Any(w => w.Round == number))
                    waves.Add(new(number, type));
                continue;
            }
            if (enemy < 0 || preview.Count == byte.MaxValue) unknown = true;
            else preview.Add(new(type, (ushort)enemy, action, count, number));
        }
        var shared = Decisions(ref r, true);
        var states = new Dictionary<byte, Player>();
        byte ownSeat = seat == 0 && players == 1 ? sole : seat;
        for (int n = r.Count(4); n > 0; n--)
        {
            var player = Preparation(ref r, ownSeat);
            if (!states.TryAdd(player.Seat, player)) throw new InvalidDataException();
        }
        if (seat == 0 && players == 1 && states.Count == 1 && states.ContainsKey(sole))
            seat = sole;
        var (hpCost, escaped) = SceneTail(ref r, seat, out int? bossHp, out byte mask);
        ImmutableArray<byte> training = default;
        if (opening)
        {
            int size = r.Count();
            if (size is > 0 and <= 3)
            {
                var types = new List<byte>(3);
                for (int i = 0; i < size; i++)
                    if (Lookup(r.Text(), Training) is >= 0 and var index && !types.Contains((byte)index))
                        types.Add((byte)index);
                training = [.. types];
            }
            else r.Skip(size);
        }
        r.Finish();
        if (opening)
        {
            Reset();
            _teamDiy = teamDiy;
            _solo = mode != byte.MaxValue && !CaptureContract.Modes[mode].Key.StartsWith("mode_multi_", StringComparison.Ordinal);
        }
        if (opening || _seat == 0 && seat > 0) _view = ViewOwnership.Own;
        _seat = seat;
        var combat = SceneCombat(round, phase, bossHp, mask, runtime);
        if (_round != round) ClearDeployment();
        _round = round;
        var kind = opening ? EventKind.Opening : EventKind.Scene;
        var stage = new RoundState(round, phase);
        CaptureEvent result = _view == ViewOwnership.Own && states.TryGetValue(seat, out var mine) && mine.Round == round
            ? Mine(kind, stage, mine)
            : new(kind, View: _view, Seat: seat, Round: stage);
        if (_view == ViewOwnership.Own && seat != 0)
            result = result with { Hp = result.Hp ?? runtimeHp, HpCost = hpCost, Escaped = escaped };
        if (shared.Count > 0 || previews > 0 && result.Pools == null)
            result = result with { Pools = new(result.Pools?.Enemies ?? (ushort)previews, shared.Count, shared.Options) };
        var teammates = !_solo && players > 1 && result.View == ViewOwnership.Own && seat != 0
            ? CountTeammatePresets(states.Values, seat) : ImmutableArray<PresetCount>.Empty;
        if (phase is 7 or 8)
        {
            Reset();
            result = result with { Pieces = default, Equips = default };
        }
        return result with { Combat = combat, DefeatedMask = mask, Bans = bans, Diy = diy, TeammatePresets = teammates, Mode = mode, Stage = stageId, Boss = boss, HiddenBoss = hiddenBoss, Training = training,
            Preview = preview.ToImmutable(), UnknownEnemy = unknown, Waves = [.. waves.OrderBy(w => w.Round)] };
    }

    private static ImmutableArray<PresetCount> CountTeammatePresets(IEnumerable<Player> players, byte own)
    {
        // Collapse all other boards into a single ordered histogram before crossing the pipe.
        var counts = new int[CaptureContract.PresetCountLimit];
        foreach (var player in players)
        {
            if (player.Seat == own) continue;
            foreach (ushort id in player.Pieces.Values)
                if (id < counts.Length * 2) counts[id / 2] += (id & 1) == 0 ? 1 : 3;
        }
        var result = ImmutableArray.CreateBuilder<PresetCount>();
        for (ushort i = 0; i < counts.Length; i++)
        {
            if (counts[i] > byte.MaxValue) throw new InvalidDataException();
            if (counts[i] > 0) result.Add(new(i, (byte)counts[i]));
        }
        return result.ToImmutable();
    }

    private static void Spawn(ref Reader r) { r.Skip(); r.Take(5); r.Rows(4); }

    private static (ushort? Cost, ImmutableArray<EscapedEnemy> Escaped) SceneTail(ref Reader r, byte seat,
        out int? bossHp, out byte mask)
    {
        bossHp = null;
        mask = 0;
        Dictionary<ushort, ushort>? escaped = null;
        for (int n = r.Count(); n > 0; n--)
        {
            r.Byte(); r.Skip(); r.Take(2);
            for (int j = r.Count(); j > 0; j--) { r.Byte(); r.Rows(1); }
        }
        for (int n = r.Count(); n > 0; n--)
        {
            r.Byte();
            for (int j = r.Count(); j > 0; j--) Spawn(ref r);
        }
        for (int n = r.Count(); n > 0; n--)
        {
            for (int j = r.Count(); j > 0; j--)
            {
                byte owner = r.Byte();
                var key = r.Text();
                r.Take(6);
                if (seat == 0 || owner != seat || Lookup(key, Enemies) is not (>= 0 and var index)) continue;
                ushort id = (ushort)index;
                escaped ??= [];
                if (escaped.GetValueOrDefault(id) == ushort.MaxValue) throw new InvalidDataException();
                escaped[id] = (ushort)(escaped.GetValueOrDefault(id) + 1);
            }
            for (int j = r.Count(); j > 0; j--) { r.Byte(); Deployment(ref r, out _, out _); r.Rows(7); }
        }
        for (int n = r.Count(); n > 0; n--)
        {
            int hp = ReadInt32BigEndian(r.Take(7)[1..]);
            if (hp > 0) bossHp ??= hp;
            for (int j = r.Count(); j > 0; j--) { r.Byte(); Spawn(ref r); }
            for (int j = r.Count(); j > 0; j--) { r.Byte(); Deployment(ref r, out _, out _); }
        }
        ushort? cost = null;
        for (int n = r.Count(); n > 0; n--)
        {
            byte owner = r.Byte();
            ushort value = r.Short();
            if (seat != 0 && owner == seat) cost = value;
        }
        for (int n = r.Count(); n > 0; n--)
        {
            r.Byte();
            for (int j = r.Count(); j > 0; j--)
            {
                r.Rows(1);
                bool defeated = r.Byte() != 0, hidden = r.Byte() != 0;
                if (defeated) mask |= (byte)(hidden ? 2 : 1);
            }
        }
        Effects(ref r);
        return (cost, escaped == null ? [] : [.. escaped.OrderBy(p => p.Key).Select(p => new EscapedEnemy(p.Key, p.Value))]);
    }
}
