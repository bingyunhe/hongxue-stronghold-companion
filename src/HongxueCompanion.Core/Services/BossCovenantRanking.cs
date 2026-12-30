using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

internal static class BossCovenantRanking
{
    internal sealed record Entry(AutoPlanCandidate Candidate, string Note = "", int? Preference = null);

    private static readonly Dictionary<(string, bool), (int Clears, int Runs)> Totals = BossCovenantSamples.Counts
        .GroupBy(kv => (kv.Key.Boss, kv.Key.High))
        .ToDictionary(g => g.Key, g => (g.Sum(kv => kv.Value.Clears), g.Sum(kv => kv.Value.Runs)));

    private static readonly string[] YanCoreCustom = ["赤刃明霄陈", "斩业星熊"];

    internal static IReadOnlyList<string> CoreCustomOperators(string covenant) =>
        covenant == "炎" ? YanCoreCustom : [];

    internal static bool HasCoreCustomSample(string covenant, IEnumerable<string> operatorNames) =>
        CoreCustomOperators(covenant).Any(operatorNames.Contains);

    internal static (string Note, int? Preference) Match(string covenant, string boss, int? level, bool includeCoreCustom = false)
    {
        if (level is not (4 or 8 or 11 or 14 or 16 or 18 or 20)) return ("", null);
        bool high = level >= 16;
        if (!Totals.TryGetValue((boss, high), out var total)) return ("", null);
        var key = (boss, high, covenant);
        if (!BossCovenantSamples.Counts.TryGetValue(key, out var publicSelf))
            return ($"{boss} · 此本家暂无 V3.1.1 模拟样本，保留常规排名", null);
        var sample = publicSelf;
        string version = "SP8 (V3.1.1)";
        if (includeCoreCustom && BossCovenantSamples.CustomCounts.TryGetValue(key, out var customSample))
        {
            sample = customSample;
            version = "SP8 (V3.1.1 · 含核心自选)";
        }
        int preference = CompareWithOtherCovenants(total, publicSelf, sample);
        string levels = high ? "16/20" : "11/14";
        string standing = preference switch { 1 => "同档优先", -1 => "同档靠后", _ => "同档常规" };
        return ($"{boss} · {version} 规程 {levels} 模拟：{sample.Runs} 局中 {sample.Clears} 局通关（{standing}）", preference);
    }

    // Both pools use the same nine other covenants. Replace the public sample before pooling for the z test.
    internal static int CompareWithOtherCovenants((int Clears, int Runs) total,
        (int Clears, int Runs) publicSelf, (int Clears, int Runs) sample)
    {
        int otherRuns = total.Runs - publicSelf.Runs;
        int otherClears = total.Clears - publicSelf.Clears;
        double gap = (double)sample.Clears / sample.Runs - (double)otherClears / otherRuns;
        double pooled = (double)(otherClears + sample.Clears) / (otherRuns + sample.Runs);
        double margin = 1.96 * Math.Sqrt(pooled * (1 - pooled) * (1.0 / sample.Runs + 1.0 / otherRuns));
        return Math.Abs(gap) > margin ? Math.Sign(gap) : 0;
    }

    internal static Entry[] Rank(IReadOnlyList<AutoPlanCandidate> candidates, string boss, int? level)
    {
        var entries = candidates.Select(c => new Entry(c)).ToArray();
        for (int i = 0; i < entries.Length; i++)
        {
            var candidate = candidates[i];
            if (!candidate.HasCoreSample)
            {
                entries[i] = new(candidate, "按羁绊、叠层、转职和奶位综合评估，暂无对应胜率样本");
                continue;
            }
            if (candidate.Final.Strategy != PlannerStrategy.Other) continue;
            bool includeCoreCustom = HasCoreCustomSample(candidate.MainCovenant, candidate.Final.Operators.Select(o => o.Name));
            var (note, preference) = Match(candidate.MainCovenant, boss, level, includeCoreCustom);
            entries[i] = new(candidate, note, preference);
        }

        // Only comparable, measured candidates exchange slots. Unknown covenants retain their planner rank.
        var groups = entries.Select((entry, index) => (entry, index)).Where(v => v.entry.Preference.HasValue)
            .GroupBy(v => (v.entry.Candidate.MainGoal.Level, v.entry.Candidate.Final.FreeSlots,
                v.entry.Candidate.Final.MissingHealer, v.entry.Candidate.Final.Transforms));
        foreach (var group in groups)
        {
            var ranked = group.OrderByDescending(v => v.entry.Preference).Select(v => v.entry);
            foreach (var (slot, entry) in group.Select(v => v.index).Zip(ranked)) entries[slot] = entry;
        }
        return entries;
    }
}
