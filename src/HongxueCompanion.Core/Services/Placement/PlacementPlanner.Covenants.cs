using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed class CovenantContext
    {
        public required HashSet<string> Active;
        public required Dictionary<string, double> LayerValue;
        public required Dictionary<string, int> Counts;
        public required double Activation;
        public required double BestValue;
        public required string[] Core;
        public required string[] Extra;
        public required int VictoriaTiers;
    }

    private sealed partial class Job
    {
        private CovenantContext Covenants(Dictionary<string, (BoardCell Cell, Facing Facing)>.KeyCollection field)
        {
            // Each copy owns a bit. Avoid collisions in unusually large custom pools.
            ulong key = 0;
            if (_pool.Count <= 64)
            {
                foreach (var n in field) key |= 1UL << Info[n].Index;
                if (_covCache.TryGetValue(key, out var cached)) return cached;
            }
            var names = field.OrderBy(n => n, StringComparer.Ordinal).ToList();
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
            var core = active.Where(c => _owner._covenants[c].BondType == "SEASON").ToArray();
            var ctx = new CovenantContext
            {
                Active = active, LayerValue = lv, Counts = counts,
                Activation = 7 * active.Count + 7 * core.Length + 30 * core.Count(c => counts[c] >= 6),
                BestValue = lv.Values.DefaultIfEmpty(0).Max(),
                Core = core, Extra = active.Except(core).ToArray(),
                VictoriaTiers = names.Where(n => Info[n].Covenants.Contains("维多利亚")).Select(n => Info[n].Tier).Distinct().Count(),
            };
            if (_pool.Count <= 64) _covCache[key] = ctx;
            return ctx;
        }

        // Collected only on the explained layout. Weights, temporary effects and cap bonuses are not layer income.
        private Dictionary<string, List<LayerContribution>>? _ledger;
        private readonly List<LayerContribution> _unassigned = [];

        private double Add(CovenantContext cov, string source, string target, double layers, string condition,
            bool record = true)
        {
            if (layers <= 0 || !cov.LayerValue.TryGetValue(target, out double value)) return 0;
            if (record && _ledger is not null)
            {
                if (!_ledger.TryGetValue(target, out var entries)) _ledger[target] = entries = [];
                entries.Add(new(source, layers, condition));
            }
            return layers * value;
        }

        private double Add(CovenantContext cov, string source, string[] targets, double layers, string condition,
            bool record = true)
        {
            double value = 0;
            foreach (var target in targets) value += Add(cov, source, target, layers, condition, record);
            return value;
        }

        private double RoundEndValue(OpInfo source, string holder, BoardCell cell, string? front,
            Dictionary<string, (BoardCell Cell, Facing Facing)> pl, CovenantContext cov)
        {
            string reason = _ledger is not null && source != Info[holder] ? $"复制{source.Name} · " : "";
            double amount = source.StackAmount;
            if (source.SelfFront > 0)
            {
                string condition = reason + (source.Name == "旅骨" ? "自身及身前 · 售价按3估算" : "自身及身前");
                return Add(cov, holder, Info[holder].Covenants, source.SelfFront, condition)
                    + (front is null ? 0 : Add(cov, holder, Info[front].Covenants, source.SelfFront, condition));
            }
            switch (source.Name)
            {
                case "涤火杰西卡":
                    int equipped = 0;
                    bool estimated = false;
                    foreach (var n in pl.Keys)
                    {
                        if (!_options.Live.TryGetValue(n, out var live) || live.Equipped is null) estimated = true;
                        else if (!live.Equipped.Value) continue;
                        equipped++;
                    }
                    return Add(cov, holder, source.StackCovenants, amount * equipped,
                        reason + (estimated ? "未知装备按已装备估算" : "携带装备"));
                case "维娜·维多利亚":
                    return Add(cov, holder, source.StackCovenants, amount * cov.VictoriaTiers, reason + "维多利亚不同等阶");
                case "罗比菈塔":
                    int count = 0;
                    foreach (var pos in pl.Values) if (pos.Cell.Row == cell.Row) count++;
                    return Add(cov, holder, source.StackCovenants, amount * count, reason + "同排含自身");
                case "镜匠":
                    return Add(cov, holder, cov.Extra, amount, reason + "附加盟约");
                case "魔王":
                    return Add(cov, holder, cov.Core, amount, reason + "核心盟约");
                case "淬羽赫默":
                    double value = 0;
                    foreach (var n in _pool)
                        if (!pl.ContainsKey(n)) value += Add(cov, holder, Info[n].Covenants, amount, reason + "整备区干员");
                    return value;
                case "夏栎" or "星源":
                    // With multiple active covenants the roster alone does not identify the leader.
                    if (_ledger != null && cov.Active.Count > 0)
                    {
                        string condition = reason + "层数最高的已激活盟约";
                        if (cov.Active.Count == 1) Add(cov, holder, cov.Active.Single(), amount, condition);
                        else _unassigned.Add(new(holder, amount, condition));
                    }
                    return amount * cov.BestValue;
            }
            if (source.StacksSelf)
                return Add(cov, holder, Info[holder].Covenants, amount, reason + "休整期结束");
            if (source.Rates.Length == 0)
                return Add(cov, holder, source.StackCovenants, source.StackPerRound, reason + "按上限75%估算");
            double total = 0;
            foreach (var rate in source.Rates)
            {
                int multiplier = source.Name == "焰尾" ? _pool.Count - pl.Count : 1;
                total += Add(cov, holder, rate.Name, rate.PerRound * multiplier, reason +
                    (source.Name == "焰尾" ? "整备区人数" : rate.Cap > 0 ? "按上限75%估算" : "休整期结束"));
            }
            return total;
        }
    }
}
