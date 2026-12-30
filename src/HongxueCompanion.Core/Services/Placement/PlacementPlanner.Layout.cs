using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed partial class Job
    {
        // Mixed traces are only a tie-breaker after the roster is chosen. A known leader guides every swap.
        public double Score(Dictionary<string, (BoardCell Cell, Facing Facing)> pl) =>
            _boss is null ? Evaluate(pl, null).Total : LayoutScore(pl);

        public double LayoutScore(Dictionary<string, (BoardCell Cell, Facing Facing)> pl) => Layout(pl, null).Total;

        private Breakdown Layout(Dictionary<string, (BoardCell Cell, Facing Facing)> pl, Dictionary<string, List<string>>? notes, Breakdown? retained = null)
        {
            var result = Evaluate(pl, notes, retained);
            if (_wave.IsDefault) return result;
            double exposure = 0;
            foreach (var (key, pos) in pl)
            {
                var unit = Info[key];
                if (_boss is { IsStationary: true })
                {
                    if (unit.BossHits is not { } hits) continue;
                    var hit = hits.GetValueOrDefault(pos);
                    result.DamageCount++;
                    if (hit != BossHit.None) result.Covered++;
                    else if (hits.Count > 0) result.Total -= 1000;
                    // A single leader is one target, even when several cells of its body overlap the range.
                    double uptime = hit switch { BossHit.Normal => 1, BossHit.Skill => 0.5, _ => 0 };
                    exposure += unit.WavePower * uptime * TileMultiplier(unit, pos.Cell, pos.Facing).Mult;
                    if (hit == BossHit.Normal) result.Total += 25;
                    notes?[key].Insert(0, hit switch
                    {
                        BossHit.Normal => "常态可命中首领",
                        BossHit.Skill => "仅技能可命中首领",
                        _ when hits.Count == 0 => "本图无可命中首领的合法位置",
                        _ => "当前位置未覆盖首领",
                    });
                    continue;
                }
                double visits = 0;
                bool checkContact = _options.WaveRound < 14 && !unit.Melee && !unit.Healer && result.HasContact;
                foreach (var (dx, dy) in unit.Offsets[(int)pos.Facing])
                {
                    var cell = new BoardCell(pos.Cell.Col + dx, pos.Cell.Row + dy);
                    if (PlacementSampleProvider.WaveIndex(cell.Col, cell.Row) is int j)
                        visits += _wave[j] / 255.0 * (checkContact && result.Contact[Board.Slot(cell)] == 0 ? 0.2 : 1);
                }
                exposure += unit.WavePower * visits * TileMultiplier(unit, pos.Cell, pos.Facing).Mult;
                if (_boss is not null && unit.Role == PlacementRole.Damage)
                    notes?[key].Insert(0, visits > 0 ? "覆盖首领移动路线" : "未覆盖首领移动路线");
            }
            // Ordinary waves reward covering the approach as well as the original block points.
            // The final assault instead weights time inside the leader's moving hit area.
            result.Total += 12 * exposure;
            if (_options.Mode == PlacementMode.Stacking && _options.WaveRound < 14 &&
                result.BlockTotal.Length > 0 && result.BlockTotal.All(n => n >= 2) && exposure >= pl.Count)
                result.Total += 5 * result.Stack;
            result.WaveCoverage = exposure;
            return result;
        }
    }
}
