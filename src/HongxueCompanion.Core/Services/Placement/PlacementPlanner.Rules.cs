using System.Text.RegularExpressions;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private static readonly Facing[] Faces = [Facing.Right, Facing.Down, Facing.Left, Facing.Up];
    private static readonly Dictionary<int, double> TierPower = new() { [1] = 0.6, [2] = 0.75, [3] = 0.9, [4] = 1.1, [5] = 1.35, [6] = 1.6 };
    private static readonly Dictionary<string, double> ProfessionDps = new()
    {
        ["近卫"] = 1.0, ["狙击"] = 1.0, ["术师"] = 1.0, ["特种"] = 0.85, ["先锋"] = 0.7, ["辅助"] = 0.5, ["医疗"] = 0.15, ["重装"] = 0.35,
    };

    private enum Stat { Atk, Aspd, Hp, Heal, None }

    /// <summary>How much each role gains from a kind of buff (0–1).</summary>
    private static double Affinity(Stat stat, PlacementRole role) => stat switch
    {
        Stat.Atk or Stat.Aspd => role switch { PlacementRole.Damage => 1.0, PlacementRole.Tank => 0.3, PlacementRole.Support => stat == Stat.Aspd ? 0.5 : 0.45, _ => 0.45 },
        Stat.Hp => role switch { PlacementRole.Tank => 1.0, PlacementRole.Damage => 0.35, _ => 0.3 },
        Stat.Heal => role switch { PlacementRole.Support => 1.0, PlacementRole.Tank => 0.2, _ => 0.1 },
        _ => 0,
    };

    /// <summary>What a covenant's layers mainly add (covenant_effects.json).</summary>
    private static readonly Dictionary<string, Stat> CovenantStat = new()
    {
        ["炎"] = Stat.Atk, ["萨尔贡"] = Stat.Aspd, ["维多利亚"] = Stat.Atk, ["谢拉格"] = Stat.Atk, ["阿戈尔"] = Stat.Hp,
        ["叙拉古"] = Stat.Aspd, ["卡西米尔"] = Stat.Atk, ["乌萨斯"] = Stat.Atk, ["伊比利亚"] = Stat.Atk, ["莱塔尼亚"] = Stat.Atk,
        ["精准"] = Stat.Atk, ["迅捷"] = Stat.Aspd, ["灵巧"] = Stat.Aspd, ["坚守"] = Stat.Hp, ["助力"] = Stat.Hp, ["突袭"] = Stat.Atk,
        ["奥术"] = Stat.Atk, ["聚合"] = Stat.Heal, ["协防干员"] = Stat.Hp, ["独行"] = Stat.Atk, ["远见"] = Stat.None,
        ["奇迹"] = Stat.None, ["投资人"] = Stat.None, ["不屈"] = Stat.Hp, ["调和"] = Stat.None, ["绝技"] = Stat.Atk,
    };

    /// <summary>Covenants whose buff applies to every operator on the field.</summary>
    private static readonly HashSet<string> GlobalCovenants = ["坚守", "助力"];
    /// <summary>Covenants that count operators on the bench too.</summary>
    private static readonly HashSet<string> BenchCountedCovenants = ["远见", "奇迹", "投资人"];
    private static readonly HashSet<string> PositionalStackers = ["凛御银灰", "Mon3tr", "阿米娅", "华法琳", "铃兰", "塞雷娅", "罗比菈塔", "浊心斯卡蒂"];
    private static readonly HashSet<string> RowOfThree = ["机械师", "歌蕾蒂娅"];
    private static readonly double[] RouteWeight = [1.0, 2.0];
    private const double BlockNeed = 5;

    private enum TileKind { Slow, EnemyBuff, Facing }

    /// <summary><paramref name="EnemyPenalty"/>: per route, when enemies walk the tile before reaching the line.</summary>
    private sealed record TileEffect(TileKind Kind, Stat Stat, double Ally, bool Drain, string Name, double EnemyPenalty = 0, bool HintOnly = false);

    private static readonly Dictionary<string, TileEffect> Tiles = new()
    {
        ["desert_camo"] = new(TileKind.Slow, Stat.Aspd, -0.45, false, "沼泽"),
        ["desert_laser"] = new(TileKind.EnemyBuff, Stat.Atk, 0.3, true, "红地板", EnemyPenalty: 8),
        // Arrows only make enemies faster, so standing on them / keeping the line in front is a preference, not a must.
        ["palace_arrows"] = new(TileKind.EnemyBuff, Stat.Aspd, 0.25, false, "蓝箭头", EnemyPenalty: 3, HintOnly: true),
        ["city"] = new(TileKind.Facing, Stat.Atk, 0.3, false, "橙色通道"),
    };

    private static readonly (BoardCell From, BoardCell To) PalaceTeleport = (new(3, 0), new(3, 3));

    private static readonly Regex CapPattern = new(@"至多叠加(\d+)层");
    private static readonly Regex AmountPattern = new(@"层数\+(\d+)");
    private static readonly Regex OncePattern = new(@"<获得时>.*?层数\+(\d+)");
    private static readonly Regex SelfFrontPattern = new(@"自身(以|及)?及?身前一格干员已激活的盟约层数\+");
    private static readonly Regex SelfFrontAmount = new(@"身前一格干员已激活的盟约层数\+(\d+)");
    private static readonly Regex SkillBlockPattern = new(@"(?<!身前一格[^。；]*)阻挡数\+");
    private static readonly Dictionary<string, double> SelfFrontOverrides = new() { ["旅骨"] = 3 };
    private static readonly Dictionary<string, double> SelfBack = new() { ["青枳"] = 3, ["佩佩"] = 3 };

    private static double Number(Regex pattern, string text, double fallback = 0)
    {
        var m = pattern.Match(text);
        return m.Success && double.TryParse(m.Groups[1].Value, out var v) ? v : fallback;
    }

    // ── Per-operator facts ─────────────────────────────────────────────────

    private enum BossHit { None, Skill, Normal }

    private sealed class OpInfo
    {
        public required string Name;
        public required PlacementRole Role;
        public required double Power;
        public double WavePower;
        public double DamagePower;
        public required bool Melee;
        public required int Block;
        public required (int Col, int Row)[][] Offsets; // by Facing
        public AttackRange? SkillRange;
        public Dictionary<(BoardCell Cell, Facing Facing), BossHit>? BossHits;
        public required string[] Covenants;
        public required int Tier;
        public required bool Healer;
        public required string Trait;
        public required double Cap;
        public required bool StacksLayers;
        public required double OnceAmount;
        public required double TriggersPerRound;
        public required int SkillCasts;
        public required double SelfFront;
        public required double SelfBack;
        public required bool KillRange;
        public required bool Around4;
        public required bool BenchOk;
        public required bool SkillBlock;
        /// <summary>Own stacking from the profile: covenant (named covenants) / self (own covenants) / other.</summary>
        public required string StackKind;
        public required string[] StackCovenants;
        public required double StackPerRound;
        public required double StackAmount;
    }

    private OpInfo? BuildInfo(PlacementCandidate c, PlacementMode mode)
    {
        if (!_operators.TryGetValue(c.Name, out var op) || op.Profile is not { } p) return null;
        var range = p.RangeFor(c.IsElite);
        if (range is null) return null;
        var variant = c.IsElite && op.Elite.Traits.Count > 0 ? op.Elite : op.Normal;
        string trait = string.Join(" ", variant.Traits.Select(t => t.TraitDescription));
        double cap = Number(CapPattern, trait);
        double amount = Number(AmountPattern, trait, 1);
        if (amount <= 0) amount = 1;
        bool once = trait.Contains("<获得时>");
        var skill = c.IsElite ? p.EliteSkill ?? p.NormalSkill : p.NormalSkill;
        int casts = skill is null || skill.SpType == "被动" || skill.SpCost == 0 ? 0
            : skill.SpCost <= 8 ? 7 : skill.SpCost <= 20 ? 4 : skill.SpCost <= 40 ? 2 : 1;
        double selfFront = SelfFrontOverrides.TryGetValue(c.Name, out var sf) ? sf
            : SelfFrontPattern.IsMatch(trait) ? Number(SelfFrontAmount, trait) : 0;
        var offsets = Faces.Select(f => range.Offsets(f).ToArray()).ToArray();
        var info = new OpInfo
        {
            Name = c.Name,
            Role = PlacementRole.Damage,
            Power = TierPower.GetValueOrDefault(op.Tier, 1) * ProfessionDps.GetValueOrDefault(p.Profession, 0.6) * (c.IsElite ? 1.15 : 1),
            Melee = p.IsMelee,
            Block = p.BlockCount,
            Offsets = offsets,
            SkillRange = p.RangeFor(c.IsElite, duringSkill: true),
            Covenants = [.. op.CoreCovenants, .. op.AdditionalCovenants],
            Tier = op.Tier,
            Healer = p.IsHealer || p.Profession == "医疗",
            Trait = trait,
            Cap = cap,
            StacksLayers = !once && Regex.IsMatch(trait, @"层数\+\d|叠加"),
            OnceAmount = once ? Number(OncePattern, trait) : 0,
            TriggersPerRound = cap > 0 ? cap / amount : trait.Contains("<战斗中>") ? 4 : 1,
            SkillCasts = casts,
            SelfFront = selfFront,
            SelfBack = SelfBack.GetValueOrDefault(c.Name),
            KillRange = trait.Contains("攻击范围内每有一名敌人") && trait.Contains("层数"),
            Around4 = trait.Contains("周围四格"),
            BenchOk = trait.Contains("整备区也生效"),
            SkillBlock = c.Name != "帕拉斯" && skill is not null && SkillBlockPattern.IsMatch(skill.Description),
            StackKind = p.Stack?.Kind ?? "",
            StackCovenants = [.. p.Stack?.Covenants ?? []],
            StackPerRound = p.Stack?.PerRound ?? 0,
            StackAmount = p.Stack?.Amount ?? 0,
        };
        info.WavePower = info.DamagePower = info.Power;
        if (_samples.GetDamage(c.Name) is { } sampled)
        {
            // Four solo waves; 20,000 damage is approximately the median for a normal operator.
            info.WavePower = Math.Sqrt((c.IsElite ? sampled.Elite : sampled.Normal) / 20_000.0);
            if (mode == PlacementMode.Balanced) info.DamagePower = 0.4 * info.Power + 0.6 * info.WavePower;
        }
        info.Role = RoleOf(info, p, op.Tier);
        return info;
    }

    private static PlacementRole RoleOf(OpInfo i, OperatorProfile p, int tier)
    {
        if (p.Profession == "重装") return PlacementRole.Tank;
        if (p.Profession == "医疗" || p.IsHealer) return PlacementRole.Support;
        bool positional = i.SelfFront > 0 || i.SelfBack > 0 || PositionalStackers.Contains(i.Name);
        bool stacker = positional || p.Stack is { } s && s.Kind != "once" && !string.IsNullOrEmpty(s.Kind) && s.PerRound >= 3;
        if (stacker && (tier <= 3 || p.Profession is "辅助" or "先锋") && i.Name != "凛御银灰") return PlacementRole.Stacker;
        if (p.Profession == "辅助") return PlacementRole.Support;
        return PlacementRole.Damage;
    }
}
