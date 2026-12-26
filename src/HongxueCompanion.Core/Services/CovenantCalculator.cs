using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

/// <summary>
/// 阵容盟约激活计算器：根据干员/装备/特殊规则计算每个盟约的层数与激活状态。
///
/// 特殊规则（来自策划文档）：
///   1. 「变形同构体」装备：若一个 slot 同时装备了「变形同构体」与某个转职装备，
///      则该转职装备对应的核心盟约视为该 slot 额外获得（追加进核心盟约列表）。
///   2. 「调和」盟约：拥有「调和」的干员可视为属于任意核心盟约。
///      实现：把每个「调和」干员 对当前阵容内出现过的每个核心盟约都+1（不影响附加盟约）。
/// </summary>
public class CovenantCalculator
{
    /// <summary>「调和」盟约名（数据中实际为「调和」）。</summary>
    public const string HarmonyCovenant = "调和";

    /// <summary>「变形同构体」装备名。</summary>
    public const string ShapeshifterEquipment = "变形同构体";

    public const string StuntName = "绝技";

    public static string StuntGrade(int eliteOperators) => eliteOperators switch
    {
        >= 5 => "II",
        >= 2 => "I",
        _ => ""
    };

    public static int EliteCount(Lineup lineup) =>
        lineup.Slots.Where(s => s.IsElite && !string.IsNullOrWhiteSpace(s.OperatorName)).Select(s => s.OperatorName).Distinct().Count();

    private readonly Dictionary<string, Operator> _operatorByName;
    private readonly Dictionary<string, CovenantInfo> _covenantByName;
    public LineupEquipmentService EquipmentRules { get; }
    private readonly HashSet<string> _coreCovenantSet;

    public IReadOnlyList<CovenantInfo> AllCovenants { get; }

    public CovenantCalculator(
        IEnumerable<Operator> operators,
        IEnumerable<CovenantInfo> covenants,
        IDictionary<string, string> jobChangeEquipmentToCovenant)
    {
        _operatorByName = operators
            .GroupBy(o => o.Name)
            .ToDictionary(g => g.Key, g => g.First());

        AllCovenants = [.. covenants];
        _covenantByName = AllCovenants
            .GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => g.First());

        EquipmentRules = new LineupEquipmentService(jobChangeEquipmentToCovenant);

        _coreCovenantSet = AllCovenants
            .Where(c => c.BondType == "SEASON")
            .Select(c => c.Name)
            .ToHashSet();
    }

    public IReadOnlyList<CovenantStat> Compute(Lineup lineup)
    {
        var counts = new Dictionary<string, int>();

        var presentCoreCovenants = new HashSet<string>();
        int harmony = 0;

        // 同名干员只计一人。先逐槽判断转职，避免把不同槽位上的装备拼成一次转职。
        foreach (var group in lineup.Slots.Where(s => !string.IsNullOrWhiteSpace(s.OperatorName)).GroupBy(s => s.OperatorName))
        {
            if (!_operatorByName.TryGetValue(group.Key, out var op)) continue;
            var core = op.CoreCovenants.ToHashSet();
            var additional = op.AdditionalCovenants.ToHashSet();
            foreach (var slot in group)
            foreach (var transformation in EquipmentRules.Transformations(slot))
            {
                if (_coreCovenantSet.Contains(transformation.Covenant)) core.Add(transformation.Covenant);
                else additional.Add(transformation.Covenant);
            }

            if (additional.Remove(HarmonyCovenant)) core.Add(HarmonyCovenant);
            foreach (var name in additional)
                if (!core.Contains(name)) Add(counts, name, 1);
            foreach (var name in core)
            {
                if (name == HarmonyCovenant) { harmony++; continue; }
                Add(counts, name, 1);
                if (_coreCovenantSet.Contains(name)) presentCoreCovenants.Add(name);
            }
        }

        if (harmony > 0)
        {
            Add(counts, HarmonyCovenant, harmony);
            foreach (var name in presentCoreCovenants) Add(counts, name, harmony);
        }

        // 投影为 CovenantStat 列表（保留 AllCovenants 排序，缺失阈值时未激活）
        var result = new List<CovenantStat>(AllCovenants.Count);
        foreach (var def in AllCovenants)
        {
            if (def.Name == StuntName)
            {
                var elites = EliteCount(lineup);
                result.Add(new(def.Name, def.BondType, elites, 2, StuntGrade(elites).Length > 0));
                continue;
            }
            counts.TryGetValue(def.Name, out var count);
            bool activated = def.ActivateCount.HasValue
                && count >= def.ActivateCount.Value
                && count > 0;
            result.Add(new CovenantStat(def.Name, def.BondType, count, def.ActivateCount, activated));
        }

        // 把统计中出现、但不在 AllCovenants 中的盟约也加进来（例如特殊数据缺失场景）
        foreach (var (name, count) in counts)
        {
            if (_covenantByName.ContainsKey(name)) continue;
            result.Add(new CovenantStat(name, "REGULAR", count, null, false));
        }

        return result;
    }

    public int CountActivated(Lineup lineup) => Compute(lineup).Count(s => s.Activated);

    private static void Add(Dictionary<string, int> counts, string key, int delta)
    {
        if (string.IsNullOrEmpty(key)) return;
        counts.TryGetValue(key, out var existing);
        counts[key] = existing + delta;
    }
}
