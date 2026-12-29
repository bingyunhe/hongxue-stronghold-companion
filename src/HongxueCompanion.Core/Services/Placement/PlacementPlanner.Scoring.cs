using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed partial class Job
    {
        private sealed class Breakdown
        {
            public double Combat, Stack, Activation, Total;
            public double WaveCoverage;
            public int DamageCount, Covered;
            public required Dictionary<BoardCell, double> Contact;
            public double[] BlockTotal = [];
            public int?[] BlockAt = [];
            public bool TilePenalty;
            public bool OnSlowTile;
            public List<string> Healers = [];
            public bool HealerCoversLine;
            public CovenantContext Cov = null!;
        }

        private Breakdown Evaluate(Dictionary<string, (BoardCell Cell, Facing Facing)> pl,
            Dictionary<string, List<string>>? notes)
        {
            void Note(string n, string text) { if (notes is not null) notes[n].Add(text); }
            var cov = Covenants(pl.Keys);
            var at = new Dictionary<BoardCell, string>();
            foreach (var (n, v) in pl) at[v.Cell] = n;
            double comb = 0, stk = 0;
            var dwell = new Dictionary<BoardCell, double>();
            var kz = new Dictionary<BoardCell, double>();
            var blockNames = new HashSet<string>();
            int routes = Board.Routes.Length;
            var blockIdx = new int?[routes];
            var bd = new Breakdown { Contact = kz, Cov = cov, BlockTotal = new double[routes], BlockAt = blockIdx };

            int? LayRoute(BoardCell[] rt, Dictionary<BoardCell, int> index, double rw, string label)
            {
                var idx = pl.Where(kv => index.ContainsKey(kv.Value.Cell))
                    .Select(kv => (J: index[kv.Value.Cell], N: kv.Key)).OrderBy(x => x.J).ThenBy(x => x.N, StringComparer.Ordinal).ToList();
                if (idx.Count == 0)
                {
                    comb -= 40 * rw;
                    foreach (var c in rt) dwell[c] = dwell.GetValueOrDefault(c) + 0.15 * rw;
                    return null;
                }
                var (b, first) = idx[0];
                blockNames.Add(first);
                for (int j = 0; j < rt.Length; j++)
                {
                    var c = rt[j];
                    double w = j <= b ? 0.15 + (b - j) switch { 0 => 1.9, 1 => 1.2, 2 => 0.6, _ => 0 } : 0.12;
                    dwell[c] = dwell.GetValueOrDefault(c) + w * rw;
                    if (j <= b && b - j <= 2) kz[c] = kz.GetValueOrDefault(c) + (b - j) switch { 0 => 2.0, 1 => 1.2, _ => 0.5 } * rw;
                }
                var I = Info[first];
                var t = I.Melee || I.Role == PlacementRole.Support ? I.Role : PlacementRole.Support;
                double frontBonus = t switch { PlacementRole.Tank => 25, PlacementRole.Damage => 6, PlacementRole.Stacker => 3, _ => -15 };
                comb += rw * (frontBonus + Math.Min(I.Block, 3) * 1.5 + 1.2 * Math.Min(rt.Length - 1 - b, 5));
                foreach (var (_, m) in idx.Skip(1)) comb += 0.35 * Info[m].Block * rw;
                Note(first, $"{label}拦截点（离保护点 {rt.Length - 1 - b} 格）");
                return b;
            }

            for (int k = 0; k < routes; k++)
                blockIdx[k] = LayRoute(Board.Routes[k], Board.RouteIndex[k], RW(k), RouteLabel(k));
            for (int e = 0; e < Board.Extra.Length; e++)
            {
                LayRoute(Board.Extra[e], Board.ExtraIndex[e], 0.6, "D6 传送");
                foreach (var (n, v) in pl)
                    if (Math.Max(Math.Abs(v.Cell.Col - 3), Math.Abs(v.Cell.Row - 3)) <= 1)
                    {
                        comb -= Info[n].Role == PlacementRole.Tank ? 2 : 4;
                        Note(n, "在 D6 传送点周围，会周期性受伤");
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
                        if (tile.Kind == TileKind.Slow) dwell[rt[j]] = dwell.GetValueOrDefault(rt[j]) * 1.4;
                    }
                }

            // Once every approach has a blocker, other melee units can fight from the flank.
            bool held = _boss == null && routes > 0;
            for (int k = 0; k < routes && held; k++)
                held = blockIdx[k] is int b && Info[at[Board.Routes[k][b]]] is { Melee: true, Block: >= 2 };

            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                if (!held && I.Role == PlacementRole.Tank && !Board.OnMainRoute(v.Cell) && !Board.ExtraIndex.Any(d => d.ContainsKey(v.Cell)))
                    comb -= 12;
                // Depth: tanks in front, melee next, ranged at the back.
                (int Dist, int Route, int J)? best = null;
                for (int k = 0; k < routes; k++)
                {
                    if (blockIdx[k] is null) continue;
                    var rt = Board.Routes[k];
                    int dist = int.MaxValue, jj = 0;
                    for (int j = 0; j < rt.Length; j++)
                    {
                        int d = Math.Max(Math.Abs(v.Cell.Col - rt[j].Col), Math.Abs(v.Cell.Row - rt[j].Row));
                        if (d < dist) { dist = d; jj = j; }
                    }
                    if (dist <= 2 && (best is null || dist < best.Value.Dist)) best = (dist, k, jj);
                }
                if (best is { } bb)
                {
                    int ahead = blockIdx[bb.Route]!.Value - bb.J;
                    double rw = RW(bb.Route);
                    if (_boss is { IsStationary: true } && I.Role == PlacementRole.Damage && ahead > 0) rw *= 0.1;
                    if (!I.Melee && ahead > 0) comb -= 6 * ahead * rw;
                    else if (I.Role == PlacementRole.Damage && ahead > 0 && !blockNames.Contains(n)) comb -= 3 * ahead * rw;
                    if (!I.Melee && ahead <= -1) comb += 1.5 * rw;
                }
                if (Board.Tile is { Kind: TileKind.Slow } && Board.Special.Contains(v.Cell)) bd.OnSlowTile = true;
            }

            // Damage: time enemies spend in range × damage power × tile buff.
            List<string>? idleFlanks = null;
            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                double c = 0, contact = 0;
                bool ranged = !I.Melee && !I.Healer && kz.Count > 0;
                bool melee = held && I.Melee;
                foreach (var (dx, dy) in I.Offsets[(int)v.Facing])
                {
                    var cell = new BoardCell(v.Cell.Col + dx, v.Cell.Row + dy);
                    c += dwell.GetValueOrDefault(cell);
                    if (ranged || melee) contact += kz.GetValueOrDefault(cell);
                    // In combat and stacking modes keep ranged fire on the blocker
                    // before any later wave-based tie-break. Heat must not change roster selection.
                    if (held && ranged && _options.Mode != PlacementMode.Balanced &&
                        at.TryGetValue(cell, out var target) && blockNames.Contains(target)) contact += 1;
                }
                // Once the line holds, enemies rarely reach the route behind it.
                if (ranged) c = contact > 0 ? c + 1.5 * contact : c * 0.2;
                if (melee && contact > 0 && !I.Healer)
                {
                    // Facing the approach is useful only when the unit can engage.
                    var (fx, fy) = PlacementCells.Vector(v.Facing);
                    comb += kz.GetValueOrDefault(new(v.Cell.Col + fx, v.Cell.Row + fy));
                    comb += Math.Min(contact, 2) * (1 + I.DamagePower);
                }
                else if (melee && contact == 0 && !blockNames.Contains(n))
                {
                    // A shared tile can be second contact on one route and a fallback on another.
                    int? behind = null;
                    for (int k = 0; k < routes; k++)
                        if (Board.RouteIndex[k].TryGetValue(v.Cell, out int j))
                            behind = Math.Min(behind ?? int.MaxValue, j - blockIdx[k]!.Value);
                    if (behind > 2) comb -= 3;
                    else if (behind is null && !Board.ExtraIndex.Any(d => d.ContainsKey(v.Cell)))
                        (idleFlanks ??= []).Add(n);
                }
                var (mult, txt) = TileMultiplier(I, v.Cell, v.Facing);
                if (txt is not null) Note(n, txt);
                if (txt is not null && Board.Tile is { Drain: true } && blockNames.Contains(n)) comb -= 4;
                comb += 2.2 * I.DamagePower * c * mult;
                if (c > 0 && I.Role == PlacementRole.Damage) Note(n, $"输出区覆盖 {c * mult:0.0}");
            }

            // Healers: cover whoever holds the line; a second healer on the same person adds less.
            var healed = new Dictionary<string, List<string>>();
            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                if (!I.Healer) continue;
                var cells = I.Offsets[(int)v.Facing].Select(o => new BoardCell(v.Cell.Col + o.Col, v.Cell.Row + o.Row)).ToHashSet();
                var hit = pl.Where(kv => cells.Contains(kv.Value.Cell) && Board.OnMainRoute(kv.Value.Cell)).Select(kv => kv.Key).ToList();
                foreach (var m in hit)
                {
                    if (!healed.TryGetValue(m, out var list)) healed[m] = list = [];
                    list.Add(n);
                }
                if (hit.Count > 0) Note(n, "奶到 " + string.Join("、", hit));
                // A healing defender may reach allies only while its skill is active.
                if (idleFlanks?.Contains(n) == true && (hit.Count > 0 ||
                    I.SkillRange?.Offsets(v.Facing).Any(d =>
                        at.TryGetValue(new(v.Cell.Col + d.Col, v.Cell.Row + d.Row), out var ally) && ally != n) == true))
                    idleFlanks.Remove(n);
            }
            foreach (var (m, hs) in healed)
                comb += (blockNames.Contains(m) ? 9 : 3) * (1 + 0.25 * (hs.Count - 1));
            // Composition: keep at least one healer on the field when the pool has one, and make it reach
            // whoever holds a line (a healer that heals nobody blocking is close to no healer).
            bd.Healers = pl.Keys.Where(n => Info[n].Healer).ToList();
            bd.HealerCoversLine = healed.Keys.Any(blockNames.Contains);
            if (bd.Healers.Count == 0 && _pool.Any(n => Info[n].Healer)) comb -= 45;
            else if (bd.Healers.Count > 0 && !bd.HealerCoversLine) comb -= _singleHealer ? 30 : 12;

            // Block count at each block point and the two cells behind it.
            for (int k = 0; k < routes; k++)
            {
                if (blockIdx[k] is not int b) continue;
                var rt = Board.Routes[k];
                double total = 0;
                var who = new List<string>();
                for (int j = b; j < Math.Min(b + 3, rt.Length); j++)
                {
                    if (!at.TryGetValue(rt[j], out var m)) continue;
                    double bl = Info[m].Block * (Info[m].Melee ? 1 : 0.5);
                    total += bl;
                    who.Add($"{m}{bl:0.#}");
                }
                bd.BlockTotal[k] = total;
                if (total < BlockNeed) comb -= 10 * (BlockNeed - total) * RW(k);
                if (at.TryGetValue(rt[b], out var firstName))
                    Note(firstName, $"{RouteLabel(k)}阻挡 {total:0.#}/{BlockNeed:0}（{string.Join("、", who)}）");
            }

            // Second contact: 1–2 cells behind a block point is where enemies go next when it breaks.
            for (int k = 0; k < routes; k++)
            {
                if (blockIdx[k] is not int b) continue;
                var rt = Board.Routes[k];
                foreach (int j in new[] { b + 1, b + 2 })
                {
                    if (j >= rt.Length || !at.TryGetValue(rt[j], out var m)) continue;
                    var I = Info[m];
                    double w = RW(k) * (j == b + 1 ? 1.0 : 0.6);
                    if (I.SkillBlock) { comb += 3 * w; Note(m, "第二接敌位（技能可阻挡，能顶前排）"); }
                    else if (I.Role == PlacementRole.Support || !I.Melee && I.Role != PlacementRole.Tank)
                    { comb -= 8 * w; Note(m, "站在第二接敌位，前排被突破就会先挨打"); }
                    else if (I.Melee && I.Role is PlacementRole.Damage or PlacementRole.Tank)
                    { comb += 5 * w * (I.Role == PlacementRole.Damage ? I.Power : 0.6); Note(m, "第二接敌位（补位 + 输出）"); }
                }
            }

            // Positional traits.
            bool agile = cov.Active.Contains("灵巧");
            IEnumerable<string> Act(string n) => Info[n].Covenants.Where(cov.Active.Contains);
            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                double combatBefore = comb, stackBefore = stk;
                if (agile && I.Covenants.Contains("灵巧"))
                {
                    var nb = pl.Where(kv => kv.Key != n && Manhattan(kv.Value.Cell, v.Cell) == 1).Select(kv => kv.Key).ToList();
                    comb += nb.Sum(m => 3 * Affinity(Stat.Aspd, Info[m].Role) * Info[m].Power);
                    if (nb.Count > 0) Note(n, "灵巧光环（周围四格攻速）：" + string.Join("、", nb));
                }
                string nm = I.Name;
                var (fx, fy) = PlacementCells.Vector(v.Facing);
                at.TryGetValue(new BoardCell(v.Cell.Col + fx, v.Cell.Row + fy), out var front);
                at.TryGetValue(new BoardCell(v.Cell.Col - fx, v.Cell.Row - fy), out var back);
                if (I.SelfFront > 0 && front is not null)
                {
                    var tg = Act(front).ToList();
                    stk += I.SelfFront * cov.Lv(tg);
                    Note(n, $"身前 {front}：{(tg.Count > 0 ? string.Join("、", tg) : "无已激活盟约")} 各 +{I.SelfFront:0.#} 层/回合");
                }
                if (I.SelfBack > 0 && back is not null)
                {
                    var tg = Act(back).ToList();
                    stk += I.SelfBack * cov.Lv(tg);
                    Note(n, $"身后 {back}：{(tg.Count > 0 ? string.Join("、", tg) : "无已激活盟约")} 各 +{I.SelfBack:0.#} 层");
                }
                if (nm == "帕拉斯" && front is not null && Info[front].Melee)
                {
                    comb += 6 + (blockNames.Contains(front) ? 4 : 0);
                    Note(n, $"技能：身前 {front} 阻挡 +1、攻击 / 防御提升");
                }
                if (nm == "凛御银灰")
                {
                    if (front is not null && Info[front].Covenants.Any(c => c is "谢拉格" or "灵巧") && Info[front].Cap > 0)
                    {
                        stk += Info[front].Cap * 0.75 * 0.8 * cov.Lv(Act(front));
                        Note(n, $"身前 {front} 叠层上限 {Info[front].Cap:0.#}→{Info[front].Cap * 1.75:0.#}");
                    }
                    else Note(n, "身前没有带上限的谢拉格 / 灵巧叠层干员，特质没用上");
                }
                if (nm == "Mon3tr")
                {
                    var tg = pl.Where(kv => kv.Key != n && Chebyshev(kv.Value.Cell, v.Cell) == 1 && Info[kv.Key].Cap > 0).Select(kv => kv.Key).ToList();
                    stk += tg.Sum(m => Info[m].Cap * 0.3 * 0.8 * cov.Lv(Act(m)));
                    if (tg.Count > 0) Note(n, "周围八格 " + string.Join("、", tg) + " 叠层上限 +30%");
                }
                if (nm == "阿米娅" && front is not null && Info[front].StacksLayers)
                {
                    stk += Info[front].TriggersPerRound * cov.Lv(Act(front)) * 0.8;
                    Note(n, $"身前 {front} 每次叠层额外 +1");
                }
                if (nm == "华法琳" && front is not null)
                {
                    int k = Math.Min(7, Info[front].SkillCasts);
                    stk += k * cov.Lv(Act(front));
                    Note(n, $"身前 {front} 开技能叠层（约 {k} 次/回合）");
                }
                if (nm == "铃兰" && front is not null && Info[front].OnceAmount > 0)
                {
                    stk += Info[front].OnceAmount * cov.Lv(Act(front));
                    Note(n, $"身前 {front} 每回合重复触发“获得时”");
                }
                if (nm == "塞雷娅" && front is not null && Info[front].Trait.Contains("休整期结束时"))
                {
                    // The copy behaves as if 塞雷娅 had the trait: "自身" / "身前一格" / "同一行" are hers.
                    double copied = RoundEndValue(Info[front], n, v.Cell, v.Facing, pl, at, cov);
                    stk += copied;
                    Note(n, $"复制身前 {front} 的休整期结束时特质（叠层价值约 {copied:0.#}）");
                }
                if (nm == "浊心斯卡蒂")
                {
                    var cells = I.Offsets[(int)v.Facing].Select(o => new BoardCell(v.Cell.Col + o.Col, v.Cell.Row + o.Row)).ToHashSet();
                    int k = pl.Count(kv => kv.Key != n && cells.Contains(kv.Value.Cell));
                    stk += 2 * Math.Min(k, 10) * cov.Lv(["阿戈尔"]);
                    Note(n, $"范围内 {k} 名友方（每人 +2 阿戈尔）");
                }
                if (I.Around4)
                {
                    var nb = pl.Where(kv => kv.Key != n && Manhattan(kv.Value.Cell, v.Cell) == 1 && Info[kv.Key].Role == PlacementRole.Damage)
                        .Select(kv => kv.Key).ToList();
                    comb += nb.Sum(m => 3 * Info[m].Power);
                    if (nb.Count > 0) Note(n, "周围四格增益 " + string.Join("、", nb));
                }
                if (RowOfThree.Contains(nm) || nm == "罗比菈塔")
                {
                    int rowCount = pl.Count(kv => kv.Value.Cell.Row == v.Cell.Row);
                    if (nm == "罗比菈塔")
                    {
                        stk += 2 * rowCount * cov.Lv(new[] { "坚守", "助力" }.Where(cov.Active.Contains));
                        if (rowCount == 1) stackBefore = stk; // Her own layer does not require a flank.
                        Note(n, $"同一行 {rowCount} 人");
                    }
                    else if (rowCount >= 3) { stk += 12; Note(n, $"同一行 {rowCount} 人，触发"); }
                    else Note(n, $"同一行只有 {rowCount} 人，未触发");
                }
                // Only a realised positional benefit can justify leaving the route without contact.
                if (idleFlanks?.Contains(n) == true && comb == combatBefore && stk == stackBefore)
                    comb -= 12;
                if (I.KillRange)
                {
                    double c = 0;
                    foreach (var (dx, dy) in I.Offsets[(int)v.Facing]) c += kz.GetValueOrDefault(new BoardCell(v.Cell.Col + dx, v.Cell.Row + dy));
                    stk += 1.8 * c;
                    Note(n, $"范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（{c:0.0}）");
                }
            }

            // Operators' own stacking (not tied to where they stand); matters for choosing who goes on the field.
            foreach (var (n, v) in pl)
            {
                var I = Info[n];
                if (I.KillRange || I.SelfFront > 0 || I.SelfBack > 0 || I.Name == "罗比菈塔" || I.StackKind is not ("covenant" or "self")) continue;
                double own = I.Trait.Contains("休整期结束时") ? RoundEndValue(I, n, v.Cell, v.Facing, pl, at, cov)
                    : I.StackPerRound * cov.Lv(I.StackKind == "self" ? Act(n) : I.StackCovenants.Where(cov.Active.Contains));
                stk += own;
                if (own > 0 && I.Name == "涤火杰西卡") Note(n, $"按满层估算：场上 {pl.Count} 人都带装备，维多利亚 / 坚守各 +{2 * pl.Count} 层");
            }

            // Activating covenants is worth something in itself; bench-effective operators still stack.
            double activation = 0;
            foreach (var c in cov.Active)
            {
                bool core = _owner._covenants.TryGetValue(c, out var ci) && ci.BondType == "SEASON";
                activation += core ? 14 : 7;
                if (core && cov.Counts.GetValueOrDefault(c) >= 6) activation += 30;
            }
            double maxLv = cov.LayerValue.Values.DefaultIfEmpty(0).Max();
            foreach (var n in _pool.Where(n => !pl.ContainsKey(n)))
                if (Info[n].BenchOk) stk += 6 * maxLv;

            bd.Combat = comb;
            bd.Stack = stk;
            bd.Activation = activation;
            bd.Total = comb + activation + _options.StackWeight * stk;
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
