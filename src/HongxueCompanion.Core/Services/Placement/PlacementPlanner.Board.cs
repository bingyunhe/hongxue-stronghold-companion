using System.Collections.Immutable;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed class BoardInfo
    {
        public BoardInfo(GarrisonMap map)
        {
            Map = map;
            Routes = map.Routes.Select(r => r.ToArray()).ToArray();
            RouteIndex = Routes.Select(r =>
            {
                var d = new Dictionary<BoardCell, int>();
                for (int j = 0; j < r.Length; j++) d.TryAdd(r[j], j);
                return d;
            }).ToArray();
            Deployable = map.AllCells().Where(c => c.Type is BoardCellType.Ground or BoardCellType.Special or BoardCellType.High)
                .Select(c => c.Cell).ToArray();
            // Boss approaches can extend beyond the visible grid. Keep each such cell distinct.
            var routeCells = Routes.SelectMany(route => route).ToArray();
            _first = Math.Min(map.FirstColumn, routeCells.Select(c => c.Col).DefaultIfEmpty(map.FirstColumn).Min());
            _top = Math.Min(0, routeCells.Select(c => c.Row).DefaultIfEmpty().Min());
            _columns = Math.Max(map.FirstColumn + map.ColumnCount, routeCells.Select(c => c.Col + 1).DefaultIfEmpty().Max()) - _first;
            _rows = Math.Max(map.RowCount, routeCells.Select(c => c.Row + 1).DefaultIfEmpty().Max()) - _top;
            Nearest = new (int Distance, int Index)[Routes.Length, Size];
            for (int k = 0; k < Routes.Length; k++)
                foreach (var (cell, _) in map.AllCells())
                {
                    int distance = int.MaxValue, nearest = 0;
                    for (int j = 0; j < Routes[k].Length; j++)
                    {
                        int d = Math.Max(Math.Abs(cell.Col - Routes[k][j].Col), Math.Abs(cell.Row - Routes[k][j].Row));
                        if (d < distance) { distance = d; nearest = j; }
                    }
                    Nearest[k, Slot(cell)] = (distance, nearest);
                }
            _main = new bool[Size];
            _extra = new bool[Size];
            foreach (var route in Routes)
                foreach (var cell in route) _main[Slot(cell)] = true;
            Special = map.AllCells().Where(c => c.Type == BoardCellType.Special).Select(c => c.Cell).ToHashSet();
            Tile = Tiles.GetValueOrDefault(map.Id);
            if (map.Id == "palace")
                foreach (var r in Routes)
                {
                    int k = Array.IndexOf(r, PalaceTeleport.To);
                    if (k >= 0) { Extra = [r[k..]]; break; }
                }
            foreach (var route in Extra)
                foreach (var cell in route) _extra[Slot(cell)] = true;
        }

        public GarrisonMap Map { get; }
        public BoardCell[][] Routes { get; }
        public (int Distance, int Index)[,] Nearest { get; }
        public Dictionary<BoardCell, int>[] RouteIndex { get; }
        public BoardCell[][] Extra { get; } = [];
        public BoardCell[] Deployable { get; }
        public HashSet<BoardCell> Special { get; }
        public TileEffect? Tile { get; }

        public bool Legal(OpInfo op, BoardCell cell) => GarrisonMap.CanDeploy(Map.At(cell), op.Melee);
        private readonly int _columns, _rows, _first, _top;
        private readonly bool[] _main, _extra;
        // The last slot is the empty sentinel for offsets beyond the board.
        public int Size => _rows * _columns + 1;
        public int Slot(BoardCell c) => (uint)(c.Col - _first) < _columns && (uint)(c.Row - _top) < _rows
            ? (c.Row - _top) * _columns + c.Col - _first : Size - 1;
        public bool OnMainRoute(BoardCell c) => _main[Slot(c)];
        public bool OnExtraRoute(BoardCell c) => _extra[Slot(c)];
    }

    private sealed partial class Job
    {
        private readonly PlacementPlanner _owner;
        private readonly PlacementOptions _options;
        private readonly List<string> _pool;
        private readonly List<string> _unplaceable;
        private readonly bool _singleHealer;
        private readonly Dictionary<ulong, CovenantContext> _covCache = [];
        private readonly Breakdown _scratch;
        private readonly double[] _dwell;
        private readonly string?[] _occupants;
        private readonly bool[] _blockers, _idle;
        private readonly int[] _healed;
        private readonly bool _hasHealer;
        private readonly ImmutableArray<byte> _wave;
        private readonly PlacementBossSample? _boss;

        public Job(PlacementPlanner owner, GarrisonMap map, IReadOnlyList<PlacementCandidate> pool, PlacementOptions options)
        {
            _owner = owner;
            _options = options;
            Board = new BoardInfo(map);
            if (options.WaveRound >= 14 && options.BossName is { } name)
                _boss = owner._samples.GetBoss(map.Id, name, options.WaveRound == 15);
            if (_boss is not null) _wave = _boss.Heat;
            else if ((options.Mode != PlacementMode.Balanced || options.WaveRound >= 14) &&
                     owner._samples.GetWave(map.Id, options.WaveRound is >= 1 and <= 15 ? options.WaveRound : 0) is { } wave)
            {
                _wave = wave;
                // A detached boss diagram has its own coordinates. Ordinary confirmed paths use board coordinates.
                if (options.WaveRound < 14 && options.RoundRoutes is { Status: GarrisonRouteStatus.Confirmed, Grid: null } match)
                {
                    var visits = new int[_wave.Length];
                    foreach (var route in match.Routes)
                    {
                        int count = route.Enemies.Values.Sum(n => n.Min);
                        foreach (var cell in route.Path.Segments.SelectMany(s => s).Distinct())
                            if (PlacementSampleProvider.WaveIndex(cell.Col, cell.Row) is int j) visits[j] += count;
                    }
                    int peak = visits.Max();
                    if (peak > 0) _wave = visits.Select((n, j) => (byte)((_wave[j] + 255 * n / peak) / 2)).ToImmutableArray();
                }
            }
            Info = [];
            _unplaceable = [];
            foreach (var c in pool.DistinctBy(c => c.Key))
            {
                var info = owner.BuildInfo(c, options.Mode);
                if (info is null) { if (!_unplaceable.Contains(c.Name)) _unplaceable.Add(c.Name); }
                else
                {
                    if (info.Role == PlacementRole.Damage && _boss is { IsStationary: true })
                        info.BossHits = BossHits(info, _boss.BodyMask);
                    info.Index = Info.Count;
                    info.LegalCells = Board.Deployable.Where(cell => Board.Legal(info, cell)).ToArray();
                    Info[c.Key] = info;
                }
            }
            _pool = [.. Info.Keys];
            _scratch = new(Board);
            _dwell = new double[Board.Size];
            _occupants = new string?[Board.Size];
            _blockers = new bool[Board.Size];
            _idle = new bool[Info.Count];
            _healed = new int[Info.Count];
            _hasHealer = Info.Values.Any(info => info.Healer);
            _singleHealer = Info.Values.Count(info => info.Healer) == 1;
        }

        public BoardInfo Board { get; }
        public Dictionary<string, OpInfo> Info { get; }

        // Compute reachability once, using the actual boss board. The target can be outside it.
        private Dictionary<(BoardCell, Facing), BossHit> BossHits(OpInfo unit, IReadOnlySet<BoardCell> body)
        {
            var hits = new Dictionary<(BoardCell, Facing), BossHit>();
            foreach (var facing in Faces)
            {
                var skill = unit.SkillRange?.Offsets(facing).ToArray();
                foreach (var cell in Board.Deployable)
                {
                    if (!Board.Legal(unit, cell)) continue;
                    bool Hits((int Col, int Row) d) => body.Contains(new(cell.Col + d.Col, cell.Row + d.Row));
                    if (unit.Offsets[(int)facing].Any(Hits)) hits[(cell, facing)] = BossHit.Normal;
                    else if (skill?.Any(Hits) == true) hits[(cell, facing)] = BossHit.Skill;
                }
            }
            return hits;
        }

        private int FieldCount => Math.Min(Math.Max(1, _options.FieldCount), _pool.Count);

        public Dictionary<string, (BoardCell Cell, Facing Facing)> Normalise(
            IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)> placement) =>
            placement.Where(kv => Info.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }
}
