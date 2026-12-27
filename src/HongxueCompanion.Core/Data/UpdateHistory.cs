using System.Collections.Frozen;
using System.Text.Json;

namespace HongxueCompanion.Core.Data;

public sealed record UpdateHistoryEntry(string Version, DateOnly PublishedDate, string Title, string Content,
    UpdateHighlight[]? Highlights = null);

public sealed record UpdateHighlight(string Id, string Title, string Summary, string? TargetKey = null, string? PathHint = null);

public static class UpdateHighlightTargets
{
    public static IReadOnlySet<string> All { get; } = new[]
    {
        "tab:codex", "tab:tracking", "tab:lineups", "tab:runinfo", "tab:history",
        "tracking:checklist", "tracking:map", "history:matches",
        "settings:game", "settings:game:auto-recognition", "settings:game:passive", "settings:game:shop-markers",
        "settings:interface", "settings:interface:navigation", "settings:keys", "settings:about",
        "settings:about:update", "settings:about:hotdata", "settings:about:network"
    }.ToFrozenSet(StringComparer.Ordinal);
}

public static class UpdateHistory
{
    public static UpdateHistoryEntry? FindCurrent(IReadOnlyList<UpdateHistoryEntry> entries, Version version)
    {
        var current = version.ToString(version.Build < 0 ? 2 : 3);
        return entries.FirstOrDefault(entry => entry.Version.TrimStart('v') == current);
    }

    public static IReadOnlyList<UpdateHistoryEntry> Load(string path)
    {
        var entries = JsonSerializer.Deserialize<List<UpdateHistoryEntry>>(File.ReadAllText(path));
        if (entries is null || entries.Count == 0) throw new InvalidDataException("更新日志为空。");
        return entries.Select(entry =>
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Version) || !System.Version.TryParse(entry.Version.TrimStart('v'), out var version)
                || string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Content))
                throw new InvalidDataException("更新日志包含无效的版本或内容。");
            if (entry.Highlights is { } highlights)
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in highlights)
                {
                    if (item is null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Title)
                        || string.IsNullOrWhiteSpace(item.Summary))
                        throw new InvalidDataException($"{entry.Version} 的亮点缺少标识、标题或摘要。");
                    if (!ids.Add(item.Id.Trim()))
                        throw new InvalidDataException($"{entry.Version} 的亮点标识重复：{item.Id}");
                    if (!string.IsNullOrEmpty(item.TargetKey) && !UpdateHighlightTargets.All.Contains(item.TargetKey))
                        throw new InvalidDataException($"{entry.Version} 的亮点目标不受支持：{item.TargetKey}");
                }
            }
            return (Entry: entry, Version: version);
        }).OrderByDescending(item => item.Version).Select(item => item.Entry).ToArray();
    }
}
