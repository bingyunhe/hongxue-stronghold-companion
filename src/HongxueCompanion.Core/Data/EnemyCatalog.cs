using System.Text.Json;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Data;

public sealed record EnemyProfile(string EnemyId, string Name, string IconPath, string Motion, string AttackType,
    string? Training, int MaxHp, int Atk, int Def, double MagicResistance, double AttackSpeed, double BaseAttackTime,
    double MoveSpeed, int MassLevel, int LifePointReduce, string[] Abilities)
{
    public string Tags => $"{Motion} · {AttackType}" + (Training is null ? "" : $" · 特训·{Training}");
    public KeyValuePair<string, string>[] Stats =>
    [
        new("生命", MaxHp.ToString()), new("攻击", Atk.ToString()), new("防御", Def.ToString()),
        new("法抗", $"{MagicResistance:0.##}"), new("攻速", $"{AttackSpeed:0.##}"),
        new("移速", $"{MoveSpeed:0.##}"), new("重量", MassLevel.ToString()), new("目标值", LifePointReduce.ToString())
    ];
}

public sealed class EnemyCatalog
{
    private static readonly Lazy<EnemyCatalog> Local = new(() => new(Path.Combine(AppContext.BaseDirectory, "data")));
    private static EnemyCatalog? _active;
    public static EnemyCatalog Default => Volatile.Read(ref _active) ?? Local.Value;
    public static void SetDefault(EnemyCatalog? catalog) => Volatile.Write(ref _active, catalog);

    private readonly Dictionary<string, EnemyProfile> _profiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BossInfo> _bosses = new(StringComparer.Ordinal);

    public EnemyCatalog(string directory) : this(new DataAssetResolver(directory)) { }

    public EnemyCatalog(DataAssetResolver resolver)
    {
        foreach (var profile in Read<EnemyProfile>("enemies"))
        {
            _profiles.Add(profile.EnemyId, profile);
            // Routes contain names only. Prefer the first variant in protocol order.
            _profiles.TryAdd(profile.Name, profile);
        }
        foreach (var boss in Read<BossInfo>("bosses"))
        {
            _bosses.Add(boss.EnemyId, boss);
            _bosses.TryAdd(boss.Name, boss);
        }

        T[] Read<T>(string key)
        {
            using var file = resolver.OpenRead(key + ".json");
            using var json = JsonDocument.Parse(file);
            return json.RootElement.GetProperty(key).Deserialize<T[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
    }

    public EnemyProfile? Find(string nameOrId) => _profiles.GetValueOrDefault(nameOrId);
    public BossInfo? FindBoss(string nameOrId) => _bosses.GetValueOrDefault(nameOrId);
}
