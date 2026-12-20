using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record EquipmentProvider(string OperatorName, string IconPath, bool IsEliteOnly);

public sealed class EquipmentProviderIndex
{
    private readonly Dictionary<string, List<EquipmentProvider>> providers = new(StringComparer.Ordinal);

    public EquipmentProviderIndex(IReadOnlyList<Operator> operators, IReadOnlyList<Equipment> equipment)
    {
        foreach (var item in equipment)
        {
            var name = item.Name;
            if (name.Length == 0) continue;
            string[] quotes = name.Length < 3 ? [$"“{name}”", $"<{name}>", $"「{name}」", $"【{name}】"] : [];
            Predicate<TraitEntry> mentions = trait => name.Length >= 3
                ? trait.TraitDescription.Contains(name, StringComparison.Ordinal)
                : quotes.Any(trait.TraitDescription.Contains);

            foreach (var op in operators)
            {
                bool normal = op.Normal.Traits.Exists(mentions);
                if (!normal && !op.Elite.Traits.Exists(mentions)) continue;
                if (!providers.TryGetValue(name, out var list)) providers[name] = list = [];
                list.Add(new(op.Name, op.IconPath, !normal));
            }
        }
    }

    public IReadOnlyList<EquipmentProvider> this[string name] =>
        providers.TryGetValue(name, out var list) ? list : [];
}
