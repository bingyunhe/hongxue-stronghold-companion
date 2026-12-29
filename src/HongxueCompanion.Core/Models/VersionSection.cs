using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.Models;

public enum VersionSectionKind { Property, Rank, Base, Stack, Party, Effect, Upgrade }

public sealed record VersionValue(string Heading, string Body);

public sealed record VersionSection(VersionSectionKind Kind, string Label,
    VersionValue? Before, VersionValue? Selected, VersionValue? Current)
{
    public bool Changed => Before != Selected;
    public bool ChangedLater => Selected != Current;
    public bool IsRewrite => Kind != VersionSectionKind.Property && Before != null && Selected != null &&
        (Kind == VersionSectionKind.Rank && Before.Heading != Selected.Heading ||
         VersionComparison.IsRewrite(Before.Body, Selected.Body));

    public static IEnumerable<VersionSection> Compare(VersionComparison comparison)
    {
        var entry = comparison.Entry;
        var old = Split(entry.Category, entry.Before);
        var selected = Split(entry.Category, entry.After);
        var current = comparison.Status is "后续再改" or "后续移出"
            ? Split(entry.Category, comparison.Current) : selected;
        foreach (var key in old.Keys.Union(selected.Keys).Union(current.Keys))
        {
            // Prefer the structured condition when the description repeats the same unlock change.
            if (key.Label == "局内解锁" &&
                (entry.Before.GetValueOrDefault("技能解锁") != entry.After.GetValueOrDefault("技能解锁") ||
                 entry.After.GetValueOrDefault("技能解锁") != comparison.Current.GetValueOrDefault("技能解锁"))) continue;
            yield return new(key.Kind, key.Label, old.GetValueOrDefault(key),
                selected.GetValueOrDefault(key), current.GetValueOrDefault(key));
        }
    }

    private static Dictionary<(VersionSectionKind Kind, string Label), VersionValue> Split(
        string category, IReadOnlyDictionary<string, string> fields)
    {
        var result = new Dictionary<(VersionSectionKind, string), VersionValue>();
        foreach (var (key, text) in fields)
        {
            if (key is "普通特质" or "精锐特质" or "普通效果" or "精锐效果")
            {
                int separator = text.IndexOf(" · ", StringComparison.Ordinal);
                result.Add((VersionSectionKind.Rank, key[..2]), separator < 0
                    ? new("", text) : new(text[..separator], text[(separator + 3)..]));
            }
            else if (key == "效果" && category == "盟约")
            {
                foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    int end = line.StartsWith('<') ? line.IndexOf('>') : -1;
                    string heading = end < 0 ? "" : line[1..end];
                    var (kind, label) = heading switch
                    {
                        _ when heading.StartsWith("在场", StringComparison.Ordinal) => (VersionSectionKind.Party, "Ⅱ 阶效果"),
                        _ when heading.StartsWith("每叠加", StringComparison.Ordinal) => (VersionSectionKind.Stack, "叠层奖励"),
                        _ when !result.ContainsKey((VersionSectionKind.Base, "Ⅰ 阶基础效果"))
                            => (VersionSectionKind.Base, "Ⅰ 阶基础效果"),
                        _ => (VersionSectionKind.Effect, "附加效果")
                    };
                    AddEffect(kind, label, heading, line[(end + 1)..].TrimStart());
                }
            }
            else if (key == "效果" && category == "策略")
            {
                var strategy = TooltipTextFormatter.SplitStrategy(text);
                if (strategy.RunUnlock != null)
                    result.Add((VersionSectionKind.Property, "局内解锁"), new("", strategy.RunUnlock));
                foreach (var effect in strategy.Effects)
                {
                    string label = effect.Heading ?? "效果";
                    string heading = string.Join(" · ", new[] { label, effect.CostLabel, effect.Limit }.OfType<string>());
                    AddEffect(VersionSectionKind.Effect, label, heading, effect.Text);
                }
                if (strategy.UpgradeBody != null)
                    AddEffect(VersionSectionKind.Upgrade, "进阶", $"进阶 · {strategy.UpgradeCondition}", strategy.UpgradeBody);
            }
            else
            {
                var kind = key is "效果" or "说明" ? VersionSectionKind.Effect : VersionSectionKind.Property;
                result.Add((kind, key), new("", text));
            }
        }
        return result;

        void AddEffect(VersionSectionKind kind, string label, string heading, string body)
        {
            string name = label;
            for (int n = 2; result.ContainsKey((kind, name)); n++) name = $"{label} {n}";
            result.Add((kind, name), new(heading, body));
        }
    }
}
