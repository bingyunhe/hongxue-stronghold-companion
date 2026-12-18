using System.Globalization;
using System.Windows.Data;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Converters;

internal sealed record CovenantClause(string Text, bool HasDivider);
internal sealed record CovenantEffectBlock(string? Tier, string Heading, bool IsElite, CovenantClause[] Clauses);

public sealed class CovenantEffectBlocksConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not PlannerCovenantItem item) return Array.Empty<CovenantEffectBlock>();
        var blocks = new List<CovenantEffectBlock>();
        var effects = item.Effects;
        int second = -1;
        if (item.UsesNativeMembers && item.HasSecond)
        {
            if (effects.Count == 2) second = 1;
            // Extra stack bonuses can precede the actual party-size requirement.
            else if (effects.Count > 2 && !item.SecondManual)
                second = item.Info.Effects.FindIndex(1, e => e.Condition.StartsWith("在场", StringComparison.Ordinal));
        }

        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            bool first = i == 0 && item.UsesNativeMembers;
            string? tier = first ? "Ⅰ" : i == second ? "Ⅱ" : null;
            string heading = first ? item.FirstRequirement : i == second ? item.SecondRequirement : "";
            if (effect.HasCondition)
                heading = heading.Length == 0 ? effect.Condition : $"{heading} · {effect.Condition}";
            else if (first) heading += "触发";
            var clauses = TooltipTextFormatter.SplitClauses(effect.Text)
                .Select((text, index) => new CovenantClause(text, index > 0)).ToArray();
            blocks.Add(new(tier, heading, i == second || !first && effect.HasCondition, clauses));
        }

        if (item.UsesNativeMembers)
        {
            if (effects.Count == 0) blocks.Add(new("Ⅰ", item.FirstRequirement, false, []));
            if (second < 0) blocks.Add(new("Ⅱ", item.SecondRequirement, item.HasSecond, []));
        }
        return blocks;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
