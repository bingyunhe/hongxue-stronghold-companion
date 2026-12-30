using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed partial class Job
    {
        public List<string> NotesFor(Dictionary<string, (BoardCell Cell, Facing Facing)> pl, string name)
        {
            var notes = pl.Keys.ToDictionary(k => k, _ => new List<string>());
            Layout(pl, notes);
            return notes[name].Distinct().ToList();
        }

        public PlacementPlan Explain(Dictionary<string, (BoardCell Cell, Facing Facing)> pl)
        {
            var notes = pl.Keys.ToDictionary(k => k, _ => new List<string>());
            _ledger = [];
            var bd = Layout(pl, notes);
            var placed = pl.OrderBy(kv => Order(kv.Key, kv.Value.Cell))
                .Select(kv => new PlacedOperator(Info[kv.Key].Name, kv.Value.Cell, kv.Value.Facing, Info[kv.Key].Role,
                    _options.Pins.ContainsKey(kv.Key), notes[kv.Key].Distinct().ToList(), kv.Key))
                .ToList();
            var bench = new List<BenchedOperator>();
            foreach (var n in _pool.Where(n => !pl.ContainsKey(n)))
            {
                var I = Info[n];
                var counted = I.Covenants.Where(BenchCountedCovenants.Contains).ToList();
                bench.Add(new BenchedOperator(n, I.BenchOk ? "在整备区也生效"
                    : counted.Count > 0 ? "整备区也算盟约人数（" + string.Join("、", counted) + "）" : ""));
            }
            bench.AddRange(_unplaceable.Select(n => new BenchedOperator(n, "缺少干员数据，没参与站位")));

            var checks = new List<PlacementCheck>();
            if (bd.DamageCount > 0)
                checks.Add(new PlacementCheck($"首领覆盖 {bd.Covered}/{bd.DamageCount} 名输出", bd.Covered == bd.DamageCount, IsHint: true));
            if (!_wave.IsDefault)
            {
                string wave = _options.WaveRound switch { 14 => "首领", 15 => "隐秘核心", > 0 => $"第 {_options.WaveRound} 回合", _ => "普通波" };
                checks.Add(new PlacementCheck($"{wave} · 规程模拟样本 · 预计火力覆盖 {bd.WaveCoverage:0.0}", true, IsHint: true));
            }
            foreach (var c in bd.Cov.Active.Where(c => _owner._covenants.TryGetValue(c, out var ci) && ci.BondType == "SEASON")
                         .OrderByDescending(c => bd.Cov.Counts.GetValueOrDefault(c)))
                checks.Add(new PlacementCheck($"{c} {bd.Cov.Counts.GetValueOrDefault(c)}", true));
            for (int k = 0; k < Board.Routes.Length; k++)
                checks.Add(bd.BlockAt[k] is null
                    ? new PlacementCheck($"{RouteLabel(k)}没人拦", false)
                    : new PlacementCheck($"{RouteLabel(k)}阻挡 {bd.BlockTotal[k]:0.#}/{BlockNeed:0}", bd.BlockTotal[k] >= BlockNeed));
            if (Board.Tile is { Kind: TileKind.EnemyBuff } t)
            {
                int on = pl.Count(kv => Board.Special.Contains(kv.Value.Cell));
                string text = (on > 0 ? $"{on} 人站{t.Name} · " : "") + (bd.TilePenalty ? $"敌人会先走过{t.Name}" : $"防线在{t.Name}前");
                checks.Add(new PlacementCheck(text, !bd.TilePenalty, t.HintOnly));
            }
            if (Board.Tile is { Kind: TileKind.Slow } s)
                checks.Add(new PlacementCheck(bd.OnSlowTile ? $"有人站在{s.Name}上" : $"没人站在{s.Name}上", !bd.OnSlowTile));
            if (bd.Healers.Count == 0)
                checks.Add(new PlacementCheck(_pool.Any(n => Info[n].Healer) ? "场上没有奶" : "干员池里没有奶", false));
            else
                checks.Add(new PlacementCheck(bd.HealerCoversLine ? "奶 " + string.Join("、", bd.Healers) : "奶够不到拦截点", bd.HealerCoversLine));

            return new PlacementPlan
            {
                Layers = _ledger.Select(pair => new CovenantLayers(pair.Key, pair.Value.Sum(x => x.Layers), pair.Value))
                    .OrderByDescending(x => x.Layers).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray(),
                UnassignedLayers = _unassigned,
                Moves = DescribeMoves(pl),
                CompoundGain = _compoundGain,
                EvaluationCount = _evaluations,
                Map = Board.Map,
                Placed = placed,
                Bench = bench,
                ActiveCovenants = [.. bd.Cov.Active.OrderBy(c => c, StringComparer.Ordinal)],
                Checks = checks,
                Combat = Math.Round(bd.Combat, 1),
                Stacking = Math.Round(bd.Stack, 1),
                Total = Math.Round(bd.Total, 1),
            };
        }

        private PlacementMoves? DescribeMoves(Dictionary<string, (BoardCell Cell, Facing Facing)> pl)
        {
            if (_options.Live.Count == 0) return null;
            List<PlacementChange> moved = [], turned = [];
            int unknown = 0;
            foreach (var (key, live) in _options.Live)
            {
                if (!pl.TryGetValue(key, out var pos)) moved.Add(new(key, live.Cell, null, null));
                else if (pos.Cell != live.Cell) moved.Add(new(key, live.Cell, pos.Cell, pos.Facing));
                else if (live.Facing is null) unknown++;
                else if (pos.Facing != live.Facing) turned.Add(new(key, live.Cell, pos.Cell, pos.Facing));
            }
            return new(moved, turned, unknown);
        }

        /// <summary>List order: lower route front to back, then upper route, then everyone else.</summary>
        private (int, int, int) Order(string n, BoardCell cell)
        {
            for (int k = Board.Routes.Length - 1; k >= 0; k--)
                if (Board.RouteIndex[k].TryGetValue(cell, out int j))
                    return (Board.Routes.Length - 1 - k, -j, 0);
            return (Board.Routes.Length, Info[n].Melee ? 0 : 1, -cell.Col);
        }
    }
}
