using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed partial class Job
    {
        // With scarce front cells a legal solution may need several simultaneous moves.
        // Find an augmenting path without dislodging pins or losing an existing damage dealer's reach.
        private void CompleteCoverage(Dictionary<string, (BoardCell Cell, Facing Facing)> layout)
        {
            var occupants = layout.ToDictionary(p => p.Value.Cell, p => p.Key);
            var visited = new HashSet<BoardCell>();
            bool Move(string key)
            {
                if (_options.Pins.ContainsKey(key)) return false;
                var unit = Info[key];
                var here = layout[key];
                var positions = unit.BossHits is { Count: > 0 } hits
                    ? hits.OrderByDescending(h => h.Value).Select(h => h.Key)
                    : Board.Deployable.Where(c => Board.Legal(unit, c)).Select(c => (Cell: c, here.Facing));
                foreach (var pos in positions.OrderBy(p => occupants.ContainsKey(p.Cell)))
                {
                    if (!visited.Add(pos.Cell)) continue;
                    if (occupants.TryGetValue(pos.Cell, out var other) && !Move(other)) continue;
                    occupants[pos.Cell] = key;
                    layout[key] = pos;
                    return true;
                }
                return false;
            }
            foreach (var key in layout.Keys.ToArray())
            {
                var here = layout[key];
                if (Info[key].BossHits is not { Count: > 0 } hits || hits.ContainsKey(here)) continue;
                visited.Clear();
                occupants.Remove(here.Cell);
                if (!Move(key)) occupants[here.Cell] = key;
            }
        }

        public Dictionary<string, (BoardCell Cell, Facing Facing)> Solve(CancellationToken cancel)
        {
            var rnd = new Random(_options.Seed);
            var pins = _options.Pins.Where(kv => Info.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            var free = _pool.Where(n => !pins.ContainsKey(n)).ToList();
            int field = Math.Max(FieldCount, Math.Min(pins.Count, _pool.Count));
            Dictionary<string, (BoardCell Cell, Facing Facing)>? best = null;
            double bestScore = double.MinValue;
            if (_pool.Count == 0) return [];

            var choices = new BoardCell[Board.Deployable.Length];
            var occupiedCells = new bool[Board.Size];
            var bench = new List<string>(free.Count);
            for (int restart = 0; restart < Math.Max(1, _options.Restarts); restart++)
            {
                cancel.ThrowIfCancellationRequested();
                var pl = new Dictionary<string, (BoardCell Cell, Facing Facing)>();
                foreach (var (n, p) in pins) pl[n] = (p.Cell, p.Facing);
                var used = pl.Values.Select(v => v.Cell).ToHashSet();
                var order = free.OrderBy(_ => rnd.Next()).ToList()
                    .OrderBy(n => Info[n].Role != PlacementRole.Tank).ThenBy(n => !Info[n].Melee).ToList();
                if (_options.PreferredMembers is { } members) order = order.OrderByDescending(members.Contains).ToList();
                if (restart == 0 && _options.MinimizeMoves && _options.Live.Count > 0)
                {
                    foreach (var key in order.Take(field - pins.Count))
                    {
                        if (pl.Count == field) break;
                        if (!_options.Live.TryGetValue(key, out var live) || !Board.Legal(Info[key], live.Cell) ||
                            !used.Add(live.Cell)) continue;
                        pl[key] = (live.Cell, live.Facing ?? Facing.Right);
                    }
                }
                foreach (var n in order)
                {
                    if (pl.Count >= field) break;
                    if (pl.ContainsKey(n)) continue;
                    var opts = Board.Deployable.Where(c => !used.Contains(c) && Board.Legal(Info[n], c)).ToList();
                    if (opts.Count == 0) continue;
                    var c = opts[rnd.Next(opts.Count)];
                    pl[n] = (c, Faces[rnd.Next(4)]);
                    used.Add(c);
                }
                double cur = Score(pl);
                if (cur > bestScore) { bestScore = cur; best = new(pl); }
                int iters = Math.Max(100, _options.Iterations);
                var movable = pl.Keys.Where(k => !pins.ContainsKey(k)).ToArray();
                if (movable.Length == 0) continue;
                Array.Clear(occupiedCells);
                foreach (var pos in pl.Values) occupiedCells[Board.Slot(pos.Cell)] = true;
                for (int it = 0; it < iters; it++)
                {
                    if ((it & 127) == 0) cancel.ThrowIfCancellationRequested();
                    double temperature = Math.Max(0.05, 8.0 * (1 - (double)it / iters));
                    int index = rnd.Next(movable.Length);
                    string n = movable[index];
                    var old = pl[n];
                    double mv = rnd.NextDouble();
                    string? swapped = null;
                    string key = n;
                    var target = old;
                    if (mv < 0.2 && free.Count > movable.Length)
                    {
                        bench.Clear();
                        foreach (var m in free) if (!pl.ContainsKey(m)) bench.Add(m);
                        key = bench[rnd.Next(bench.Count)];
                        if (_options.PreferredMembers is { } preferred && preferred.Contains(n) && !preferred.Contains(key)) continue;
                    }
                    if (mv < 0.5 && (key == n || !Board.Legal(Info[key], old.Cell)))
                    {
                        int size = 0;
                        foreach (var cell in Info[key].LegalCells)
                            if (!occupiedCells[Board.Slot(cell)] || cell == old.Cell) choices[size++] = cell;
                        if (size == 0) continue;
                        target.Cell = choices[rnd.Next(size)];
                    }
                    else if (mv >= 0.75)
                    {
                        swapped = movable[rnd.Next(movable.Length)];
                        if (swapped == n || !Board.Legal(Info[n], pl[swapped].Cell) || !Board.Legal(Info[swapped], old.Cell)) continue;
                        target.Cell = pl[swapped].Cell;
                        pl[swapped] = (old.Cell, pl[swapped].Facing);
                    }
                    else if (mv >= 0.5) target.Facing = Faces[rnd.Next(4)];
                    if (key != n) pl.Remove(n);
                    pl[key] = target;
                    double candidateScore = Score(pl);
                    if (candidateScore < cur && rnd.NextDouble() >= Math.Exp((candidateScore - cur) / temperature))
                    {
                        if (key != n) pl.Remove(key);
                        if (swapped != null) pl[swapped] = (target.Cell, pl[swapped].Facing);
                        pl[n] = old;
                        continue;
                    }
                    movable[index] = key;
                    if (swapped == null)
                    {
                        occupiedCells[Board.Slot(old.Cell)] = false;
                        occupiedCells[Board.Slot(target.Cell)] = true;
                    }
                    cur = candidateScore;
                    if (cur > bestScore) { bestScore = cur; best = new(pl); }
                }
            }
            cancel.ThrowIfCancellationRequested();
            _compoundGain = ImproveMoves(best!, bestScore, cancel) - bestScore;
            var layout = best!;
            if (_boss is { IsStationary: true } && !cancel.IsCancellationRequested) CompleteCoverage(layout);
            // Only the mixed Hidden Core trace lacks a reliable combat target.
            if (_wave.IsDefault || _boss is null && _options.WaveRound == 15 && _options.Mode == PlacementMode.Combat) return layout;
            // The lineup and pins have been decided. Compare one operator's legal positions at a time.
            var reference = Layout(layout, null, new(Board));
            double score = reference.Total;
            foreach (var key in layout.Keys.Where(k => !pins.ContainsKey(k)).ToArray())
            {
                cancel.ThrowIfCancellationRequested();
                var chosen = layout[key];
                var occupied = layout.Where(kv => kv.Key != key).Select(kv => kv.Value.Cell).ToHashSet();
                foreach (var cell in Board.Deployable)
                {
                    if (occupied.Contains(cell) || !Board.Legal(Info[key], cell)) continue;
                    foreach (var facing in Faces)
                    {
                        layout[key] = (cell, facing);
                        var trial = Layout(layout, null);
                        if (trial.Total <= score) continue;
                        if (_options.WaveRound < 14 && (trial.Combat < reference.Combat ||
                            reference.HealerCoversLine && !trial.HealerCoversLine ||
                            trial.BlockTotal.Where((n, i) => n < Math.Min(BlockNeed, reference.BlockTotal[i])).Any() ||
                            _options.Mode == PlacementMode.Stacking && trial.Stack <= reference.Stack)) continue;
                        score = trial.Total;
                        chosen = (cell, facing);
                    }
                }
                layout[key] = chosen;
            }
            return layout;
        }

        private double _compoundGain;

        // Polish the best roster with moves that cannot cross a score valley one turn at a time.
        private double ImproveMoves(Dictionary<string, (BoardCell Cell, Facing Facing)> layout, double score,
            CancellationToken cancel)
        {
            var keys = layout.Keys.Where(k => !_options.Pins.ContainsKey(k)).ToArray();
            var occupied = layout.Values.Select(p => p.Cell).ToHashSet();
            for (int i = 0; i < keys.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string key = keys[i];
                var start = layout[key];
                var chosen = start;
                occupied.Remove(start.Cell);
                foreach (var cell in Info[key].LegalCells)
                {
                    if (occupied.Contains(cell)) continue;
                    foreach (var face in Faces)
                    {
                        layout[key] = (cell, face);
                        double trial = Score(layout);
                        if (trial <= score) continue;
                        chosen = layout[key];
                        score = trial;
                    }
                }
                layout[key] = chosen;
                occupied.Add(chosen.Cell);
                for (int j = i + 1; j < keys.Length; j++)
                {
                    string other = keys[j];
                    var a = layout[key];
                    var b = layout[other];
                    if (!Board.Legal(Info[key], b.Cell) || !Board.Legal(Info[other], a.Cell)) continue;
                    var bestA = a;
                    var bestB = b;
                    foreach (var first in Faces)
                        foreach (var second in Faces)
                        {
                            layout[key] = (b.Cell, first);
                            layout[other] = (a.Cell, second);
                            double trial = Score(layout);
                            if (trial <= score) continue;
                            bestA = layout[key];
                            bestB = layout[other];
                            score = trial;
                        }
                    layout[key] = bestA;
                    layout[other] = bestB;
                }
            }
            return score;
        }
    }
}
