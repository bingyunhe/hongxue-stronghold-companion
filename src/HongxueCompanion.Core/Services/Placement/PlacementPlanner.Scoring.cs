using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed partial class Job
    {
        private int _evaluations;

        // Search reuses one buffer. Wave refinement retains a separate reference for its constraints.
        private sealed class Breakdown(BoardInfo board)
        {
            public double Combat, Stack, Total;
            public double WaveCoverage;
            public int DamageCount, Covered;
            public readonly double[] Contact = new double[board.Size];
            public bool HasContact;
            public readonly double[] BlockTotal = new double[board.Routes.Length];
            public readonly int?[] BlockAt = new int?[board.Routes.Length];
            public bool TilePenalty;
            public bool OnSlowTile;
            public List<string> Healers = [];
            public bool HealerCoversLine;
            public CovenantContext Cov = null!;
        }

        private Breakdown Evaluate(Dictionary<string, (BoardCell Cell, Facing Facing)> pl,
            Dictionary<string, List<string>>? notes, Breakdown? retained = null)
        {
            _evaluations++;
            var cov = Covenants(pl.Keys);
            var bd = retained ?? _scratch;
            bd.Cov = cov;
            bd.HasContact = bd.TilePenalty = bd.OnSlowTile = bd.HealerCoversLine = false;
            bd.DamageCount = bd.Covered = 0;
            bd.Healers.Clear();
            var kz = bd.Contact;
            var dwell = _dwell;
            var at = _occupants;
            Array.Clear(kz);
            Array.Clear(dwell);
            Array.Clear(at);
            Array.Clear(_blockers);
            Array.Clear(_idle);
            Array.Clear(_healed);
            Array.Clear(bd.BlockTotal);
            foreach (var (n, v) in pl) at[Board.Slot(v.Cell)] = n;
            double comb = 0;
            int routes = Board.Routes.Length;
            var blockIdx = bd.BlockAt;

            int? LayRoute(BoardCell[] rt, double rw, int route)
            {
                int b = 0;
                while (b < rt.Length && at[Board.Slot(rt[b])] is null) b++;
                if (b == rt.Length)
                {
                    comb -= 40 * rw;
                    foreach (var c in rt) dwell[Board.Slot(c)] += 0.15 * rw;
                    return null;
                }
                string first = at[Board.Slot(rt[b])]!;
                _blockers[Board.Slot(rt[b])] = true;
                bd.HasContact = true;
                for (int j = 0; j < rt.Length; j++)
                {
                    int c = Board.Slot(rt[j]);
                    double w = j <= b ? 0.15 + (b - j) switch { 0 => 1.9, 1 => 1.2, 2 => 0.6, _ => 0 } : 0.12;
                    dwell[c] += w * rw;
                    if (j <= b && b - j <= 2) kz[c] += (b - j) switch { 0 => 2.0, 1 => 1.2, _ => 0.5 } * rw;
                }
                var I = Info[first];
                var t = I.Melee || I.Role == PlacementRole.Support ? I.Role : PlacementRole.Support;
                double frontBonus = t switch { PlacementRole.Tank => 25, PlacementRole.Damage => 6, PlacementRole.Stacker => 3, _ => -15 };
                comb += rw * (frontBonus + Math.Min(I.Block, 3) * 1.5 + 1.2 * Math.Min(rt.Length - 1 - b, 5));
                for (int j = b + 1; j < rt.Length; j++)
                    if (at[Board.Slot(rt[j])] is { } m && Array.IndexOf(rt, rt[j]) == j)
                        comb += 0.35 * Info[m].Block * rw;
                if (notes is not null)
                {
                    string label = route < 0 ? "D6 传送" : RouteLabel(route);
                    notes[first].Add($"{label}拦截点（离保护点 {rt.Length - 1 - b} 格）");
                }
                return b;
            }

            for (int k = 0; k < routes; k++)
                blockIdx[k] = LayRoute(Board.Routes[k], RW(k), k);
            for (int e = 0; e < Board.Extra.Length; e++)
            {
                LayRoute(Board.Extra[e], 0.6, -1);
                foreach (var (n, v) in pl)
                    if (Math.Max(Math.Abs(v.Cell.Col - 3), Math.Abs(v.Cell.Row - 3)) <= 1)
                    {
                        comb -= Info[n].Role == PlacementRole.Tank ? 2 : 4;
                        notes?[n].Add("在 D6 传送点周围，会周期性受伤");
                    }
            }

            // Tiles that affect enemies: they are buffed whenever they walk over, so the line should be in front.
            if (Board.Tile is { } tile)
                for (int k = 0; k < routes; k++)
                {
                    var rt = Board.Routes[k];
                    int? b = blockIdx[k];
                    for (int j = 0; j < rt.Length; j++)
                    {
                        if (!Board.Special.Contains(rt[j]) || b is not null && j > b) continue;
                        if (tile.Kind == TileKind.EnemyBuff) { comb -= tile.EnemyPenalty * RW(k); bd.TilePenalty = true; }
                        if (tile.Kind == TileKind.Slow) dwell[Board.Slot(rt[j])] *= 1.4;
                    }
                }

            // Once every approach has a blocker, other melee units can fight from the flank.
            bool held = _boss == null && routes > 0;
            for (int k = 0; k < routes && held; k++)
                held = blockIdx[k] is int b && Info[at[Board.Slot(Board.Routes[k][b])]!] is { Melee: true, Block: >= 2 };

            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                if (!held && I.Role == PlacementRole.Tank && !Board.OnMainRoute(v.Cell) && !Board.OnExtraRoute(v.Cell))
                    comb -= 12;
                // Depth: tanks in front, melee next, ranged at the back.
                (int Dist, int Route, int J)? best = null;
                for (int k = 0; k < routes; k++)
                {
                    if (blockIdx[k] is null) continue;
                    var (dist, jj) = Board.Nearest[k, Board.Slot(v.Cell)];
                    if (dist <= 2 && (best is null || dist < best.Value.Dist)) best = (dist, k, jj);
                }
                if (best is { } bb)
                {
                    int ahead = blockIdx[bb.Route]!.Value - bb.J;
                    double rw = RW(bb.Route);
                    if (_boss is { IsStationary: true } && I.Role == PlacementRole.Damage && ahead > 0) rw *= 0.1;
                    if (!I.Melee && ahead > 0) comb -= 6 * ahead * rw;
                    else if (I.Role == PlacementRole.Damage && ahead > 0 && !_blockers[Board.Slot(v.Cell)]) comb -= 3 * ahead * rw;
                    if (!I.Melee && ahead <= -1) comb += 1.5 * rw;
                }
                if (Board.Tile is { Kind: TileKind.Slow } && Board.Special.Contains(v.Cell)) bd.OnSlowTile = true;
            }

            // Damage: time enemies spend in range × damage power × tile buff.
            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                double c = 0, contact = 0;
                bool ranged = !I.Melee && !I.Healer && bd.HasContact;
                bool melee = held && I.Melee;
                foreach (var (dx, dy) in I.Offsets[(int)v.Facing])
                {
                    var cell = new BoardCell(v.Cell.Col + dx, v.Cell.Row + dy);
                    int slot = Board.Slot(cell);
                    c += dwell[slot];
                    if (ranged || melee) contact += kz[slot];
                    // In combat and stacking modes keep ranged fire on the blocker
                    // before any later wave-based tie-break. Heat must not change roster selection.
                    if (held && ranged && _options.Mode != PlacementMode.Balanced &&
                        _blockers[slot]) contact += 1;
                }
                // Once the line holds, enemies rarely reach the route behind it.
                if (ranged) c = contact > 0 ? c + 1.5 * contact : c * 0.2;
                if (melee && contact > 0 && !I.Healer)
                {
                    // Facing the approach is useful only when the unit can engage.
                    var (fx, fy) = PlacementCells.Vector(v.Facing);
                    comb += kz[Board.Slot(new(v.Cell.Col + fx, v.Cell.Row + fy))];
                    comb += Math.Min(contact, 2) * (1 + I.DamagePower);
                }
                else if (melee && contact == 0 && !_blockers[Board.Slot(v.Cell)])
                {
                    // A shared tile can be second contact on one route and a fallback on another.
                    int? behind = null;
                    for (int k = 0; k < routes; k++)
                        if (Board.RouteIndex[k].TryGetValue(v.Cell, out int j))
                            behind = Math.Min(behind ?? int.MaxValue, j - blockIdx[k]!.Value);
                    if (behind > 2) comb -= 3;
                    else if (behind is null && !Board.OnExtraRoute(v.Cell))
                        _idle[I.Index] = true;
                }
                var (mult, txt) = TileMultiplier(I, v.Cell, v.Facing);
                if (txt is not null) notes?[n].Add(txt);
                if (txt is not null && Board.Tile is { Drain: true } && _blockers[Board.Slot(v.Cell)]) comb -= 4;
                comb += 2.2 * I.DamagePower * c * mult;
                if (c > 0 && I.Role == PlacementRole.Damage) notes?[n].Add($"输出区覆盖 {c * mult:0.0}");
            }

            // Healers: cover whoever holds the line; a second healer on the same person adds less.
            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                if (!I.Healer) continue;
                bd.Healers.Add(n);
                List<string>? names = notes is null ? null : [];
                foreach (var (dx, dy) in I.Offsets[(int)v.Facing])
                {
                    var cell = new BoardCell(v.Cell.Col + dx, v.Cell.Row + dy);
                    int slot = Board.Slot(cell);
                    if (at[slot] is not { } m || !Board.OnMainRoute(cell)) continue;
                    _idle[I.Index] = false;
                    _healed[Info[m].Index]++;
                    names?.Add(m);
                }
                if (names is { Count: > 0 }) notes![n].Add("奶到 " + string.Join("、", pl.Keys.Where(names.Contains)));
                if (!_idle[I.Index]) continue;
                foreach (var (dx, dy) in I.SkillOffsets[(int)v.Facing])
                    if (at[Board.Slot(new(v.Cell.Col + dx, v.Cell.Row + dy))] is { } ally && ally != n)
                    {
                        _idle[I.Index] = false;
                        break;
                    }
            }
            foreach (var (m, pos) in pl)
            {
                int count = _healed[Info[m].Index];
                if (count == 0) continue;
                bool blocking = _blockers[Board.Slot(pos.Cell)];
                bd.HealerCoversLine |= blocking;
                comb += (blocking ? 9 : 3) * (1 + 0.25 * (count - 1));
            }
            if (bd.Healers.Count == 0 && _hasHealer) comb -= 45;
            else if (bd.Healers.Count > 0 && !bd.HealerCoversLine) comb -= _singleHealer ? 30 : 12;

            // Block count at each block point and the two cells behind it.
            for (int k = 0; k < routes; k++)
            {
                if (blockIdx[k] is not int b) continue;
                var rt = Board.Routes[k];
                double total = 0;
                List<string>? who = notes is null ? null : [];
                for (int j = b; j < Math.Min(b + 3, rt.Length); j++)
                {
                    if (at[Board.Slot(rt[j])] is not { } m) continue;
                    double bl = Info[m].Block * (Info[m].Melee ? 1 : 0.5);
                    total += bl;
                    who?.Add($"{m}{bl:0.#}");
                }
                bd.BlockTotal[k] = total;
                if (total < BlockNeed) comb -= 10 * (BlockNeed - total) * RW(k);
                if (who is not null && at[Board.Slot(rt[b])] is { } firstName)
                    notes?[firstName].Add($"{RouteLabel(k)}阻挡 {total:0.#}/{BlockNeed:0}（{string.Join("、", who)}）");
            }

            // Second contact: 1–2 cells behind a block point is where enemies go next when it breaks.
            for (int k = 0; k < routes; k++)
            {
                if (blockIdx[k] is not int b) continue;
                var rt = Board.Routes[k];
                for (int j = b + 1; j <= b + 2; j++)
                {
                    if (j >= rt.Length || at[Board.Slot(rt[j])] is not { } m) continue;
                    var I = Info[m];
                    double w = RW(k) * (j == b + 1 ? 1.0 : 0.6);
                    if (I.SkillBlock) { comb += 3 * w; notes?[m].Add("第二接敌位（技能可阻挡，能顶前排）"); }
                    else if (I.Role == PlacementRole.Support || !I.Melee && I.Role != PlacementRole.Tank)
                    { comb -= 8 * w; notes?[m].Add("站在第二接敌位，前排被突破就会先挨打"); }
                    else if (I.Melee && I.Role is PlacementRole.Damage or PlacementRole.Tank)
                    { comb += 5 * w * (I.Role == PlacementRole.Damage ? I.Power : 0.6); notes?[m].Add("第二接敌位（补位 + 输出）"); }
                }
            }

            double stk = ScoreTraits(pl, cov, kz, notes, ref comb);
            bd.Combat = comb;
            bd.Stack = stk;
            bd.Total = comb + cov.Activation + _options.StackWeight * stk;
            if (_options.MinimizeMoves)
                foreach (var (key, live) in _options.Live)
                {
                    if (!pl.TryGetValue(key, out var pos) || pos.Cell != live.Cell) bd.Total -= 4;
                    else if (live.Facing is { } facing && facing != pos.Facing) bd.Total -= 0.6;
                }
            return bd;
        }

        private (double Mult, string? Text) TileMultiplier(OpInfo I, BoardCell cell, Facing f)
        {
            if (Board.Tile is not { } tile || !Board.Special.Contains(cell)) return (1, null);
            double aff = Affinity(tile.Stat, I.Role);
            if (tile.Kind == TileKind.Facing)
            {
                int d = f == Facing.Down ? 1 : f == Facing.Up ? -1 : 0;
                return (1 + d * tile.Ally * aff, d switch
                {
                    1 => "橙色通道朝下：攻击提升",
                    -1 => "橙色通道朝上：攻击下降",
                    _ => "橙色通道：左右朝向无效果",
                });
            }
            string txt = tile.Kind == TileKind.Slow ? "站在沼泽上，攻速下降"
                : "地块加成：" + (tile.Drain ? "攻击 / 攻速提升，持续掉血" : "攻速提升");
            return (1 + tile.Ally * aff, txt);
        }

        private double RW(int k) => k < RouteWeight.Length ? RouteWeight[k] : 1;
        private string RouteLabel(int k) => Board.Routes.Length == 2 ? (k == 1 ? "下路" : "上路") : $"路线 {k + 1} ";
        private static int Manhattan(BoardCell a, BoardCell b) => Math.Abs(a.Col - b.Col) + Math.Abs(a.Row - b.Row);
        private static int Chebyshev(BoardCell a, BoardCell b) => Math.Max(Math.Abs(a.Col - b.Col), Math.Abs(a.Row - b.Row));
    }
}
