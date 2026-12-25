// Modified for ASP Assistant Regulation on 2026-11-09; see NOTICE.
namespace HongxueCompanion.Core.Models;

/// <summary>
/// Result of a single "识别本场敌人" pass.
/// Empty or unknown names are retained so the page can report partial recognition.
/// </summary>
public record EnemyResult(string BossName, IReadOnlyList<string> EnemyTypes, IReadOnlyList<string> RawTexts)
{
    public int? RegulationLevel { get; init; }
    public string HiddenBossName { get; init; } = "";

    public EnemyResult FillMissing(EnemyResult fallback) => this with
    {
        BossName = BossName.Length > 0 ? BossName : fallback.BossName,
        HiddenBossName = HiddenBossName.Length > 0 ? HiddenBossName : fallback.HiddenBossName,
        EnemyTypes = EnemyTypes.Concat(fallback.EnemyTypes).Distinct().Take(3).ToArray()
    };
}
