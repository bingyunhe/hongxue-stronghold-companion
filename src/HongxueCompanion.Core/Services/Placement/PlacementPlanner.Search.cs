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

            for (int restart = 0; restart < Math.Max(1, _options.Restarts); restart++)
            {
                var pl = new Dictionary<string, (BoardCell Cell, Facing Facing)>();
                foreach (var (n, p) in pins) pl[n] = (p.Cell, p.Facing);
                var used = pl.Values.Select(v => v.Cell).ToHashSet();
                var order = free.OrderBy(_ => rnd.Next()).ToList()
                    .OrderBy(n => Info[n].Role != PlacementRole.Tank).ThenBy(n => !Info[n].Melee).ToList();
                if (_options.PreferredMembers is { } members) order = order.OrderByDescending(members.Contains).ToList();
                foreach (var n in order)
                {
                    if (pl.Count >= field) break;
                    var opts = Board.Deployable.Where(c => !used.Contains(c) && Board.Legal(Info[n], c)).ToList();
                    if (opts.Count == 0) continue;
                    var c = opts[rnd.Next(opts.Count)];
                    pl[n] = (c, Faces[rnd.Next(4)]);
                    used.Add(c);
                }
                double cur = Score(pl);
                if (cur > bestScore) { bestScore = cur; best = new(pl); }
                int iters = Math.Max(100, _options.Iterations);
                for (int it = 0; it < iters; it++)
                {
                    if ((it & 255) == 0 && cancel.IsCancellationRequested) break;
                    double T = Math.Max(0.05, 8.0 * (1 - (double)it / iters));
                    var movable = pl.Keys.Where(k => !pins.ContainsKey(k)).ToList();
                    if (movable.Count == 0) break;
                    var cand = new Dictionary<string, (BoardCell Cell, Facing Facing)>(pl);
                    string n = movable[rnd.Next(movable.Count)];
                    double mv = rnd.NextDouble();
                    var bench = free.Where(m => !cand.ContainsKey(m)).ToList();
                    if (mv < 0.2 && bench.Count > 0)
                    {
                        string m = bench[rnd.Next(bench.Count)];
                        if (_options.PreferredMembers is { } preferred && preferred.Contains(n) && !preferred.Contains(m)) continue;
                        var (cell, f) = cand[n];
                        cand.Remove(n);
                        if (!Board.Legal(Info[m], cell))
                        {
                            var occ = cand.Values.Select(v => v.Cell).ToHashSet();
                            var opts = Board.Deployable.Where(c => !occ.Contains(c) && Board.Legal(Info[m], c)).ToList();
                            if (opts.Count == 0) continue;
                            cell = opts[rnd.Next(opts.Count)];
                        }
                        cand[m] = (cell, f);
                    }
                    else if (mv < 0.5)
                    {
                        var occ = cand.Where(kv => kv.Key != n).Select(kv => kv.Value.Cell).ToHashSet();
                        var opts = Board.Deployable.Where(c => !occ.Contains(c) && Board.Legal(Info[n], c)).ToList();
                        if (opts.Count == 0) continue;
                        cand[n] = (opts[rnd.Next(opts.Count)], cand[n].Facing);
                    }
                    else if (mv < 0.75) cand[n] = (cand[n].Cell, Faces[rnd.Next(4)]);
                    else
                    {
                        string m = movable[rnd.Next(movable.Count)];
                        if (m == n || !Board.Legal(Info[n], cand[m].Cell) || !Board.Legal(Info[m], cand[n].Cell)) continue;
                        (cand[n], cand[m]) = ((cand[m].Cell, cand[n].Facing), (cand[n].Cell, cand[m].Facing));
                    }
                    double sc = Score(cand);
                    if (sc >= cur || rnd.NextDouble() < Math.Exp((sc - cur) / T)) { pl = cand; cur = sc; }
                    if (cur > bestScore) { bestScore = cur; best = new(pl); }
                }
            }
            var layout = best!;
            if (_boss is { IsStationary: true } && !cancel.IsCancellationRequested) CompleteCoverage(layout);
            // Only the mixed Hidden Core trace lacks a reliable combat target.
            if (_wave.IsDefault || _boss is null && _options.WaveRound == 15 && _options.Mode == PlacementMode.Combat) return layout;
            // The lineup and pins have been decided. Compare one operator's legal positions at a time.
            var reference = Layout(layout, null);
            double score = reference.Total;
            foreach (var key in layout.Keys.Where(k => !pins.ContainsKey(k)).ToArray())
            {
                if (cancel.IsCancellationRequested) break;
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
    }
}
