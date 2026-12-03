using System.Text.Json;

namespace HongxueCompanion.Core.Data;

public sealed record LoadoutIcon(string Name, string? IconPath);

public sealed record LoadoutIconIndex(Dictionary<string, LoadoutIcon> Skills, Dictionary<string, LoadoutIcon> Modules)
{
    public static async Task<LoadoutIconIndex> LoadAsync(string dataDirectory)
    {
        await using var file = File.OpenRead(Path.Combine(dataDirectory, "loadout_icons.json"));
        return await JsonSerializer.DeserializeAsync<LoadoutIconIndex>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("技能与模组图标索引为空。");
    }
}
