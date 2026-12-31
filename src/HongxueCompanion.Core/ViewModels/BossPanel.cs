using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.ViewModels;

public sealed record BossStatCell(string Label, string Value, string? Comparison);

public sealed class BossPanel
{
    public BossInfo Boss { get; }
    public string DisplayName { get; }
    public string[] Tags { get; }
    public IReadOnlyList<BossAbility> NormalAbilities { get; }
    public IReadOnlyList<BossAbility> HiddenAbilities { get; }
    public IReadOnlyList<BossStatCell> Cells { get; }
    public bool HasComparison => Cells.Any(cell => cell.Comparison != null);

    public BossPanel(BossInfo boss, string? displayName = null)
    {
        Boss = boss;
        DisplayName = displayName ?? boss.Name;
        Tags = new[] { boss.EnemyIndex, boss.AttackType == "无" ? "攻击方式：无" : boss.AttackType ?? "",
            EnemyViewModel.FormatDamageTypes(boss.DamageTypes) }.Where(tag => tag.Length > 0).ToArray();
        (NormalAbilities, HiddenAbilities) = TooltipTextFormatter.SplitBossAbilities(boss.AbilityList);
        Cells = boss.Stats == null ? [] : BuildCells(boss.Stats, boss.HiddenStats);
    }

    private static List<BossStatCell> BuildCells(BossStats normal, BossStats? hidden)
    {
        var cells = new List<BossStatCell>();
        void Add(string label, Func<BossStats, string> format)
        {
            string value = format(normal);
            string? other = hidden == null ? null : format(hidden);
            cells.Add(new(label, value, other == null || other == value ? null : $" ({other})"));
        }
        Add("攻击力", s => $"{s.Atk}");
        Add("防御力", s => $"{s.Def}");
        Add("法术抗性", s => $"{s.MagicResistance}");
        Add("攻击间隔", s => $"{s.BaseAttackTime} 秒");
        Add("移动速度", s => $"{s.MoveSpeed}");
        Add("射程 / 重量", s => $"{s.RangeRadius} / {s.MassLevel}");
        if (normal.ElementalResistance != 0 || hidden?.ElementalResistance is not (null or 0))
            Add("损伤抵抗", s => $"{s.ElementalResistance}");
        if (normal.ElementalDamageResistance != 0 || hidden?.ElementalDamageResistance is not (null or 0))
            Add("元素抗性", s => $"{s.ElementalDamageResistance}");
        if (normal.HpRecoveryPerSec != 0 || hidden?.HpRecoveryPerSec is not (null or 0))
            Add("生命回复", s => $"{s.HpRecoveryPerSec}/秒");
        return cells;
    }
}
