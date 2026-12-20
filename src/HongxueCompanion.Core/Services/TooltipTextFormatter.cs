using System.Text.RegularExpressions;

namespace HongxueCompanion.Core.Services;

public enum TooltipHighlight { None, Accent, Danger, Note, Condition, Formula }

public readonly record struct TooltipSegment(string Text, TooltipHighlight Highlight)
{
    public bool IsTerm => Text.StartsWith('<') && Text.EndsWith('>');
    public bool IsTrigger => IsTerm && (Text.EndsWith("时>", StringComparison.Ordinal) || Text == "<战斗中>");
}

public sealed record StrategyEffect(string? Heading, string? Cost, string Text, string? Limit)
{
    public string? CostLabel => Cost == null ? null : $"消耗 {Cost}";
}

public sealed record StrategyBlocks(string? RunUnlock, IReadOnlyList<StrategyEffect> Effects,
    string? UpgradeCondition, string? UpgradeBody);

public sealed record BossAbility(string? SkillName, string Body, bool IsHidden);

public static partial class TooltipTextFormatter
{
    [GeneratedRegex(@"<[@$][^>]+>([^<>]+)</>")]
    private static partial Regex GameTerm();

    public static (List<BossAbility> Normal, List<BossAbility> Hidden) SplitBossAbilities(IEnumerable<string> lines)
    {
        var normal = new List<BossAbility>();
        var hidden = new List<BossAbility>();
        var section = normal;
        foreach (string line in lines)
        {
            if (line == "隐秘核心")
            {
                section = hidden;
                continue;
            }
            string text = GameTerm().Replace(line, "<$1>");
            int end = text.StartsWith('【') ? text.IndexOf('】') : -1;
            section.Add(new(end > 0 ? text[..(end + 1)] : null, text[(end + 1)..], section == hidden));
        }
        return (normal, hidden);
    }

    [GeneratedRegex(@"【[^【】\r\n]+】|<[^<>\r\n]+>|装备时销毁|（[^（）\r\n]+）|(?<formula>[+-]?\([+-]?\d+(?:\.\d+)?[+-]\d+(?:\.\d+)?×层数\)%?)|(?<![A-Za-z0-9])[+-]?\d+(?:\.\d+)?(?:%|资金|倍|只|名|件|场|秒)?|击倒|完美作战|每场|下场|接下来两场")]
    private static partial Regex Highlights();

    public static string[] SplitClauses(string text) =>
        text.Split('；', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static IEnumerable<TooltipSegment> Split(string text, bool bounty = false)
    {
        int start = 0;
        foreach (Match match in Highlights().Matches(text))
        {
            var kind = match.Value switch
            {
                "装备时销毁" or "<装备时销毁>" => TooltipHighlight.Danger,
                "击倒" or "完美作战" or "每场" or "下场" or "接下来两场" =>
                    bounty ? TooltipHighlight.Condition : TooltipHighlight.None,
                _ when match.Value[0] == '（' => TooltipHighlight.Note,
                _ when match.Groups["formula"].Success => TooltipHighlight.Formula,
                _ => bounty ? TooltipHighlight.Condition : TooltipHighlight.Accent
            };
            if (kind == TooltipHighlight.None) continue;
            if (match.Index > start) yield return new(text[start..match.Index], TooltipHighlight.None);
            yield return new(match.Value, kind);
            start = match.Index + match.Length;
        }
        if (start < text.Length) yield return new(text[start..], TooltipHighlight.None);
    }

    [GeneratedRegex(@"[，；。]?\s*若与“([^“”\r\n]+)”同时持有[，,]?则组合为“([^“”\r\n]+)”[。.]?\s*\z")]
    private static partial Regex Recipe();

    public static (string BodyText, string? PartnerName, string? ResultName) ExtractRecipe(string text)
    {
        var match = Recipe().Match(text);
        return match.Success ? (text[..match.Index], match.Groups[1].Value, match.Groups[2].Value) : (text, null, null);
    }

    // A line such as <信标>：... explains an item, not an upgrade.
    [GeneratedRegex(@"\r?\n[ \t]*<([^<>\r\n]+)>[ \t]*(?=[^\s：:])")]
    private static partial Regex Upgrade();

    [GeneratedRegex(@"\A([^：\r\n]+解锁)[ \t]*(?:\r?\n)?(?=被动效果：|(?:点击|拖拽)使用（消耗\d+）：)")]
    private static partial Regex RunUnlock();

    [GeneratedRegex(@"(?:\A|\r?\n)(?:(被动效果)|(点击使用|拖拽使用)（消耗(\d+)）)：(?=[^\r\n])")]
    private static partial Regex EffectHeading();

    [GeneratedRegex(@"（(每(?:场模拟|回合)限\d+次)）(?=\r?\n|\z)")]
    private static partial Regex UsageLimit();

    public static StrategyBlocks SplitStrategy(string text)
    {
        var unlock = RunUnlock().Match(text);
        var body = text[unlock.Length..];
        var upgrade = Upgrade().Match(body);
        string? condition = null, upgradeBody = null;
        if (upgrade.Success)
        {
            condition = upgrade.Groups[1].Value;
            upgradeBody = body[(upgrade.Index + upgrade.Length)..];
            body = body[..upgrade.Index];
        }

        var headings = EffectHeading().Matches(body);
        if (headings.Count == 0 || headings[0].Index != 0)
            return new(null, [new(null, null, unlock.Value + body, null)], condition, upgradeBody);

        var effects = new List<StrategyEffect>();
        for (int i = 0; i < headings.Count; i++)
        {
            var header = headings[i];
            int end = i + 1 < headings.Count ? headings[i + 1].Index : body.Length;
            string description = body[(header.Index + header.Length)..end];
            var limit = UsageLimit().Match(description);
            if (limit.Success) description = description.Remove(limit.Index, limit.Length);
            effects.Add(new(header.Groups[1].Success ? header.Groups[1].Value : header.Groups[2].Value,
                header.Groups[3].Success ? header.Groups[3].Value : null, description,
                limit.Success ? limit.Groups[1].Value : null));
        }
        return new(unlock.Success ? unlock.Groups[1].Value : null, effects, condition, upgradeBody);
    }

    [GeneratedRegex(@"获得(\d+)资金")]
    private static partial Regex Reward();

    public static int? BountyReward(int amount, string text)
    {
        if (amount > 0) return amount;
        var match = Reward().Match(text);
        return match.Success && int.TryParse(match.Groups[1].Value, out int reward) && reward > 0 ? reward : null;
    }
}
