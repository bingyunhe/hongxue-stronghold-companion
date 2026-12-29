using System.Text.RegularExpressions;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed class CovenantContext
    {
        public required HashSet<string> Active;
        public required Dictionary<string, double> LayerValue;
        public required Dictionary<string, int> Counts;
        public double Lv(IEnumerable<string> covs) => covs.Sum(c => LayerValue.GetValueOrDefault(c));
    }

    private sealed partial class Job
    {
        private CovenantContext Covenants(IEnumerable<string> field)
        {
            var names = field.OrderBy(n => n, StringComparer.Ordinal).ToList();
            string key = string.Join("|", names);
            if (_covCache.TryGetValue(key, out var cached)) return cached;
            // Covenants count different operators: a second copy of the same operator adds nothing.
            var byCovenant = new Dictionary<string, HashSet<string>>();
            void Add(string c, string op) { if (!byCovenant.TryGetValue(c, out var set)) byCovenant[c] = set = []; set.Add(op); }
            var fieldSet = names.ToHashSet();
            foreach (var n in names)
                foreach (var c in Info[n].Covenants) Add(c, Info[n].Name);
            foreach (var n in _pool.Where(n => !fieldSet.Contains(n)))
                foreach (var c in Info[n].Covenants.Where(BenchCountedCovenants.Contains)) Add(c, Info[n].Name);
            var counts = byCovenant.ToDictionary(kv => kv.Key, kv => kv.Value.Count);
            var active = counts.Where(kv => kv.Value >= (_owner._covenants.TryGetValue(kv.Key, out var ci) ? ci.ActivateCount ?? 99 : 99))
                .Select(kv => kv.Key).ToHashSet();
            var lv = new Dictionary<string, double>();
            foreach (var c in active)
            {
                var stat = CovenantStat.GetValueOrDefault(c, Stat.Atk);
                var members = GlobalCovenants.Contains(c) ? names : names.Where(n => Info[n].Covenants.Contains(c));
                double v = members.Sum(n => Affinity(stat, Info[n].Role) * (stat is Stat.Atk or Stat.Aspd ? Info[n].Power : 1));
                lv[c] = 0.25 * v;
            }
            var ctx = new CovenantContext { Active = active, LayerValue = lv, Counts = counts };
            _covCache[key] = ctx;
            return ctx;
        }

        /// <summary>
        /// Layers one round-end trait of <paramref name="source"/> adds, as if held by <paramref name="holder"/>
        /// standing at <paramref name="cell"/> (塞雷娅 copies the trait of the operator in front of her).
        /// </summary>
        private double RoundEndValue(OpInfo source, string holder, BoardCell cell, Facing facing,
            Dictionary<string, (BoardCell Cell, Facing Facing)> pl, Dictionary<BoardCell, string> at, CovenantContext cov)
        {
            IEnumerable<string> ActOf(string n) => Info[n].Covenants.Where(cov.Active.Contains);
            var t = source.Trait;
            double amount = source.StackAmount > 0 ? source.StackAmount : Number(AmountPattern, t, 1);
            if (source.Name == "涤火杰西卡" || t.Contains("携带装备的干员"))
                return 2 * pl.Count * cov.Lv(new[] { "维多利亚", "坚守" }.Where(cov.Active.Contains)); // full: everyone equipped
            if (t.Contains("不同阶的【维多利亚】"))
            {
                int tiers = pl.Keys.Where(n => Info[n].Covenants.Contains("维多利亚")).Select(n => Info[n].Tier).Distinct().Count();
                return amount * tiers * cov.Lv(source.StackCovenants.Where(cov.Active.Contains));
            }
            if (t.Contains("同一行"))
                return amount * pl.Count(kv => kv.Value.Cell.Row == cell.Row) * cov.Lv(source.StackCovenants.Where(cov.Active.Contains));
            if (t.Contains("层数最多的盟约"))
                return amount * cov.LayerValue.Values.DefaultIfEmpty(0).Max();
            if (Regex.IsMatch(t, @"自身(以|及)?及?身前一格"))
            {
                var (fx, fy) = PlacementCells.Vector(facing);
                at.TryGetValue(new BoardCell(cell.Col + fx, cell.Row + fy), out var front);
                return amount * (cov.Lv(ActOf(holder)) + (front is null ? 0 : cov.Lv(ActOf(front))));
            }
            if (source.StackKind == "self" || t.Contains("自身已激活"))
                return (source.StackPerRound > 0 ? source.StackPerRound : amount) * cov.Lv(ActOf(holder));
            var named = source.StackCovenants.Length > 0 ? source.StackCovenants.Where(cov.Active.Contains)
                : Regex.Matches(t, "【(.+?)】").Select(m => m.Groups[1].Value).Where(cov.Active.Contains);
            return (source.StackPerRound > 0 ? source.StackPerRound : amount) * cov.Lv(named);
        }
    }
}
