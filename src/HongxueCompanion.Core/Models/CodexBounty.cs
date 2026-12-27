using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

// Retain the public type name for existing consumers. This model has no WPF dependency.
namespace HongxueCompanion.App.Views;

public sealed record CodexBounty(string Id, string Title, string Subtitle, string Text, string Tag,
    int Amount, int Rounds, string Condition, string Icon, string Mechanism)
{
    public string? RewardText => TooltipTextFormatter.BountyReward(Amount, Text) is int reward ? $"+{reward} 资金" : null;

    public (List<string> Tags, List<string> Descriptions) SplitMechanisms()
    {
        var tags = new List<string>();
        var descriptions = new List<string>();
        foreach (var line in Mechanism.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length <= 10 && line.IndexOfAny(['，', '。', '：']) < 0) tags.Add(line);
            else descriptions.Add(line);
        }
        return (tags, descriptions);
    }

    public string DurationLabel => Rounds switch { 1 => "下场", 2 => "两场", _ => "每场" };
    public string RewardLabel => Condition switch { "击杀" => "击倒得", "完美" => "完美得", _ => "无奖励" };

    private static CodexBounty[]? _entries;
    public static CodexBounty[] Load() => Volatile.Read(ref _entries)
        ?? LazyInitializer.EnsureInitialized(ref _entries, () => Load(DataAssetResolver.Builtin));
    public static void Apply(IReadOnlyList<CodexBounty>? entries) =>
        Volatile.Write(ref _entries, entries?.ToArray());

    public static CodexBounty[] Load(DataAssetResolver resolver)
    {
        using var file = resolver.OpenRead("bounties.json");
        using var json = JsonDocument.Parse(file);
        var entries = json.RootElement.GetProperty("entries").Deserialize<CodexBounty[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (entries is not { Length: > 0 } || entries.Any(b => string.IsNullOrWhiteSpace(b.Id) ||
            string.IsNullOrWhiteSpace(b.Title) || string.IsNullOrWhiteSpace(b.Text) || b.Mechanism is null))
            throw new InvalidDataException("悬赏数据为空或条目无效");
        return entries;
    }
}
