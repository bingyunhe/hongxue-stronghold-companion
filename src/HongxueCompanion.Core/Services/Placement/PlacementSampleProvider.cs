using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record PlacementBossSample(ImmutableArray<byte> Heat, bool IsStationary, IReadOnlySet<BoardCell> BodyMask);

/// <summary>One consistent set of samples per planner. Returned heat maps are shared and read-only.</summary>
public interface IPlacementSampleProvider
{
    (int Normal, int Elite)? GetDamage(string name);
    ImmutableArray<byte>? GetWave(string mapId, int round);
    PlacementBossSample? GetBoss(string mapId, string name, bool hidden);
}

internal sealed class PlacementSampleProvider : IPlacementSampleProvider
{
    private const string DamageFile = "placement_damage_samples.json";
    private const string WaveFile = "placement_wave_samples.json";
    private static readonly Lazy<PlacementSampleProvider> Baseline = new(() => Load(DataAssetResolver.Builtin));
    internal static PlacementSampleProvider Builtin => Baseline.Value;

    private sealed record DamageRow(string Name, [property: JsonRequired] int Normal, [property: JsonRequired] int Elite);
    private sealed record MapRow(string Map, string[] Waves, BossRow[] Bosses);
    private sealed record BossRow(string Name, [property: JsonRequired] bool Hidden, string Heat,
        [property: JsonRequired] bool IsStationary, int[][] BodyMask);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly FrozenDictionary<string, (int Normal, int Elite)> _damage;
    internal FrozenDictionary<string, ImmutableArray<ImmutableArray<byte>>> ByMap { get; }
    internal FrozenDictionary<(string Map, string Boss, bool Hidden), PlacementBossSample> ByMapBoss { get; }

    public (int Normal, int Elite)? GetDamage(string name) =>
        _damage.TryGetValue(name, out var damage) ? damage : null;

    public ImmutableArray<byte>? GetWave(string mapId, int round) =>
        ByMap.TryGetValue(mapId, out var waves) ? waves[round] : null;

    public PlacementBossSample? GetBoss(string mapId, string name, bool hidden) =>
        ByMapBoss.GetValueOrDefault((mapId, name, hidden));

    internal static PlacementSampleProvider Load(DataAssetResolver resolver) =>
        new(Read<DamageRow>(resolver, DamageFile), Read<MapRow>(resolver, WaveFile));

    private static T[] Read<T>(DataAssetResolver resolver, string path)
    {
        using var stream = resolver.OpenRead(path);
        try
        {
            return JsonSerializer.Deserialize<T[]>(stream, Json) is { Length: > 0 } rows
                ? rows : throw new InvalidDataException($"站位样本为空：{path}");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"站位样本格式无效：{path} {ex.Path}", ex);
        }
    }

    private PlacementSampleProvider(DamageRow[] operators, MapRow[] maps)
    {
        var damage = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        foreach (var row in operators)
        {
            if (row == null || string.IsNullOrWhiteSpace(row.Name) || row.Normal < 0 || row.Elite < 0 ||
                !damage.TryAdd(row.Name, (row.Normal, row.Elite)))
                throw new InvalidDataException($"均伤样本无效或重复：{row?.Name}");
        }
        _damage = damage.ToFrozenDictionary();

        var waves = new Dictionary<string, ImmutableArray<ImmutableArray<byte>>>(StringComparer.Ordinal);
        var bosses = new Dictionary<(string, string, bool), PlacementBossSample>();
        foreach (var map in maps)
        {
            if (map == null || string.IsNullOrWhiteSpace(map.Map) || map.Waves is not { Length: 16 } ||
                map.Bosses is not { Length: > 0 } || waves.ContainsKey(map.Map))
                throw new InvalidDataException($"波次样本无效或重复：{map?.Map}");
            waves.Add(map.Map, [.. map.Waves.Select((heat, round) => Decode(heat, $"{map.Map}/{round}"))]);
            foreach (var boss in map.Bosses)
            {
                var label = $"{map.Map}/{boss?.Name}";
                if (boss == null || string.IsNullOrWhiteSpace(boss.Name) || boss.BodyMask == null ||
                    boss.IsStationary != (boss.BodyMask.Length > 0))
                    throw new InvalidDataException($"首领样本无效：{label}");
                var mask = new HashSet<BoardCell>();
                foreach (var cell in boss.BodyMask)
                {
                    if (cell is not [var col, var row] || WaveIndex(col, row) == null || !mask.Add(new(col, row)))
                        throw new InvalidDataException($"首领占格无效或重复：{label}");
                }
                var sample = new PlacementBossSample(Decode(boss.Heat, label), boss.IsStationary, mask.ToFrozenSet());
                if (!bosses.TryAdd((map.Map, boss.Name, boss.Hidden), sample))
                    throw new InvalidDataException($"首领样本重复：{label}");
            }
        }
        ByMap = waves.ToFrozenDictionary();
        ByMapBoss = bosses.ToFrozenDictionary();
    }

    // The simulator includes cells beyond the left deployment board.
    internal static int? WaveIndex(int col, int row) =>
        col is >= -3 and < 18 && row is >= -2 and < 7 ? (row + 2) * 21 + col + 3 : null;

    private static ImmutableArray<byte> Decode(string text, string label)
    {
        Span<byte> heat = stackalloc byte[21 * 9];
        if (text is not { Length: 252 } || !Convert.TryFromBase64String(text, heat, out int length) ||
            length != heat.Length || !heat.ContainsAnyExcept((byte)0))
            throw new InvalidDataException($"热力样本无效：{label}");
        return [.. heat];
    }
}
