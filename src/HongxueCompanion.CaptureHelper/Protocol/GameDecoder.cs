using System.Collections.Immutable;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.CaptureHelper;

// Sequential big-endian layout checked against the authorized MIT wire.py and
// the local ETW probe. Only predefined game identifiers are compared as bytes.
internal sealed class GameDecoder
{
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
    private ViewOwnership _view;
    private int _request;
    private long _when;
    private Dictionary<int, ushort> _pieces = [];
    private Dictionary<int, int> _positions = [];
    private byte? _round;

    internal void Reset()
    {
        _seat = 0;
        _view = ViewOwnership.Unknown;
        _request = 0;
        _round = null;
        _pieces.Clear();
        _positions.Clear();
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
        _pieces.Clear();
        _positions.Clear();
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
        if (id == 802) return Room(ref r);
        if (id is 300 or 302) return Scene(ref r, id == 300);
        if (now - _when > 2000 || now < _when) _request = 0;
        if (id == 328)
        {
            byte seat = r.Seat();
            var updates = Positions(ref r);
            r.Finish();
            bool changed = ObserveSeat(seat, id);
            if (_seat != seat || _view != ViewOwnership.Own)
                return changed ? new(EventKind.View, View: _view, Seat: _seat) : null;
            foreach (var (instance, position) in updates)
                if (_pieces.ContainsKey(instance)) _positions[instance] = position;
            return new(EventKind.Movement, View: _view, Seat: _seat,
                Pieces: _pieces.Count == 0 ? default : VisiblePieces());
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
        return true;
    }

    private ImmutableArray<Piece> VisiblePieces()
    {
        var result = ImmutableArray.CreateBuilder<Piece>(_pieces.Count);
        foreach (var (instance, chess) in _pieces)
        {
            if (!_positions.TryGetValue(instance, out int position)) return default;
            result.Add(new(chess, position));
        }
        return result.MoveToImmutable();
    }

    private CaptureEvent Mine(EventKind kind, RoundState round, Player player)
    {
        _round = round.Round;
        _pieces = player.Pieces;
        _positions = player.Positions;
        return new(kind, View: _view, Seat: _seat, Round: round, Economy: player.Economy,
            Pieces: VisiblePieces(), Pools: player.Pools);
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
        ref Reader r, out byte mode, out byte stage, out byte boss)
    {
        mode = Index(r.Text(), Modes);
        stage = Index(r.Text(), Stages);
        boss = Index(r.Text(), Bosses);
        r.Skip(); // hidden_boss_id is not the opening boss.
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

    private static Dictionary<int, int> Positions(ref Reader r)
    {
        var positions = new Dictionary<int, int>();
        for (int n = r.Count(512); n > 0; n--)
        {
            int instance = r.Int(), position = r.Int();
            r.Take(2);
            positions[instance] = position;
        }
        r.Rows(7);
        return positions;
    }

    private static Dictionary<int, ushort> Deployment(ref Reader r, out Dictionary<int, int> positions)
    {
        var pieces = new Dictionary<int, ushort>();
        for (int n = r.Count(128); n > 0; n--)
        {
            int instance = r.Int();
            r.Rows(4);
            if (!pieces.TryAdd(instance, r.Short())) throw new InvalidDataException();
            r.Take(3);
        }
        r.Rows(6); r.Rows(6);
        positions = Positions(ref r);
        return pieces;
    }

    private sealed record Player(byte Seat, byte Round, EconomyState Economy, Dictionary<int, ushort> Pieces,
        Dictionary<int, int> Positions, Pools Pools);

    private static Player Preparation(ref Reader r)
    {
        byte seat = r.Seat();
        r.Take(2);
        byte round = r.Round();
        var shop = r.Take(7);
        var goods = ImmutableArray.CreateBuilder<ShopSlot>(r.Count(32));
        while (goods.Count < goods.Capacity)
            goods.Add(new(r.Byte(), r.Byte(), r.Short(), r.Byte() != 0));
        r.Byte();
        var pieces = Deployment(ref r, out var positions);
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
        Effects(ref r);
        r.Skip(); r.Take(13);
        return new(seat, round, new(shop[1], shop[0], shop[5], goods.MoveToImmutable()),
            pieces, positions, new((ushort)enemies, decisions.Count, decisions.Options));
    }

    private CaptureEvent Scene(ref Reader r, bool opening)
    {
        byte mode = byte.MaxValue, stageId = byte.MaxValue, boss = byte.MaxValue;
        var (seat, bans, diy) = opening ? Opening(ref r, out mode, out stageId, out boss) : (_seat, default(ImmutableArray<byte>), default(ImmutableArray<DiySlot>));
        r.Byte();
        byte phase = r.Byte(), round = r.Round();
        if (CaptureContract.PhaseName(phase) == null) throw new InvalidDataException();
        r.Take(8);
        int players = r.Count(4);
        var seats = new HashSet<byte>();
        for (int i = 0; i < players; i++)
        {
            if (!seats.Add(r.Seat())) throw new InvalidDataException();
            r.Take(13);
        }
        int previews = r.Count();
        var preview = ImmutableArray.CreateBuilder<SpawnPreview>(Math.Min(previews, byte.MaxValue));
        bool unknown = false;
        for (int n = previews; n > 0; n--)
        {
            byte type = r.Byte();
            int enemy = Lookup(r.Text(), Enemies);
            byte action = r.Byte(), count = r.Byte(), number = r.Byte();
            if (enemy < 0 || preview.Count == byte.MaxValue) unknown = true;
            else preview.Add(new(type, (ushort)enemy, action, count, number));
        }
        var shared = Decisions(ref r, true);
        var states = new Dictionary<byte, Player>();
        for (int n = r.Count(4); n > 0; n--)
        {
            var player = Preparation(ref r);
            if (!states.TryAdd(player.Seat, player)) throw new InvalidDataException();
        }
        SceneTail(ref r);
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
        if (opening) Reset();
        if (seat == 0 && players == 1 && states.Count == 1 && states.ContainsKey(seats.Single()))
            seat = seats.Single();
        if (opening || _seat == 0 && seat > 0) _view = ViewOwnership.Own;
        _seat = seat;
        if (_round != round) { _pieces.Clear(); _positions.Clear(); }
        _round = round;
        var kind = opening ? EventKind.Opening : EventKind.Scene;
        var stage = new RoundState(round, phase);
        CaptureEvent result = _view == ViewOwnership.Own && states.TryGetValue(seat, out var mine) && mine.Round == round
            ? Mine(kind, stage, mine)
            : new(kind, View: _view, Seat: seat, Round: stage);
        if (shared.Count > 0 || previews > 0 && result.Pools == null)
            result = result with { Pools = new(result.Pools?.Enemies ?? (ushort)previews, shared.Count, shared.Options) };
        if (phase is 7 or 8) Reset();
        return result with { Bans = bans, Diy = diy, Mode = mode, Stage = stageId, Boss = boss, Training = training,
            Preview = preview.ToImmutable(), UnknownEnemy = unknown };
    }

    private static void Spawn(ref Reader r) { r.Skip(); r.Take(5); r.Rows(4); }

    private static void SceneTail(ref Reader r)
    {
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
            for (int j = r.Count(); j > 0; j--) { r.Byte(); r.Skip(); r.Take(6); }
            for (int j = r.Count(); j > 0; j--) { r.Byte(); Deployment(ref r, out _); r.Rows(7); }
        }
        for (int n = r.Count(); n > 0; n--)
        {
            r.Take(7);
            for (int j = r.Count(); j > 0; j--) { r.Byte(); Spawn(ref r); }
            for (int j = r.Count(); j > 0; j--) { r.Byte(); Deployment(ref r, out _); }
        }
        r.Rows(3);
        for (int n = r.Count(); n > 0; n--)
        {
            r.Byte();
            for (int j = r.Count(); j > 0; j--) { r.Rows(1); r.Take(2); }
        }
        Effects(ref r);
    }
}
