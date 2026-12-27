using System.Text.Json;

namespace HongxueCompanion.Core.Data;

public sealed record LoadoutIcon(string Name, string? IconPath);

public sealed record LoadoutIconIndex(Dictionary<string, LoadoutIcon> Skills, Dictionary<string, LoadoutIcon> Modules)
{
    public static Task<LoadoutIconIndex> LoadAsync(string dataDirectory) => LoadAsync(new DataAssetResolver(dataDirectory));

    public static async Task<LoadoutIconIndex> LoadAsync(DataAssetResolver resolver)
    {
        await using var file = resolver.OpenRead("loadout_icons.json");
        return await JsonSerializer.DeserializeAsync<LoadoutIconIndex>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("技能与模组图标索引为空。");
    }
}
