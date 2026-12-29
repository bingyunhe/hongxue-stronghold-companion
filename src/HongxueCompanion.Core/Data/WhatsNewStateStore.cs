using System.Text.Json;
using System.Text.Json.Serialization;

namespace HongxueCompanion.Core.Data;

public sealed class WhatsNewStateStore
{
    internal const string FileName = "whats-new.json";
    private sealed record Progress(string Version, [property: JsonRequired] bool AllRead, string[] ReadIds);

    private readonly SettingsManager _settings;
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);
    private bool _allRead;

    public UpdateHistoryEntry Entry { get; }
    public bool HasUnread => !_allRead && Entry.Highlights?.Any(item => !IsRead(item.Id)) == true;
    public bool IsRead(string id) => _allRead || _read.Contains(id);

    private WhatsNewStateStore(SettingsManager settings, UpdateHistoryEntry entry)
    {
        _settings = settings;
        Entry = entry;
    }

    public static bool HasExistingProfile(SettingsManager settings)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var folder in new[] { "settings", "data", "lineups" })
            {
                foreach (var path in Directory.EnumerateFiles(Path.Combine(settings.DirectoryPath, folder), "*", options))
                {
                    if (!path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path) != FileName
                        && !Path.GetFileName(path).Equals(CrashReportStore.FileName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Settings", $"无法判断是否已有配置，跳过新版提示：{ex.Message}");
        }
        return false;
    }

    public static async Task<WhatsNewStateStore> LoadAsync(SettingsManager settings, UpdateHistoryEntry entry, bool hadExistingProfile)
    {
        var store = new WhatsNewStateStore(settings, entry);
        Progress? progress = null;
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(settings.PreferencesDirectory, FileName));
            progress = JsonSerializer.Deserialize<Progress>(json);
            if (progress is null || string.IsNullOrWhiteSpace(progress.Version)
                || !Version.TryParse(progress.Version.TrimStart('v'), out _) || progress.ReadIds is null
                || progress.ReadIds.Any(string.IsNullOrWhiteSpace))
                throw new JsonException("亮点阅读进度无效。");
        }
        catch (FileNotFoundException) { /* 首次使用亮点功能。 */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.Warn("Settings", $"无法读取亮点阅读进度，跳过新版提示：{ex.Message}");
            store._allRead = true;
            return store;
        }

        if (progress?.Version == entry.Version)
        {
            store._allRead = progress.AllRead;
            store._read.UnionWith(progress.ReadIds);
        }
        if (!store.HasUnread || progress is null && !hadExistingProfile)
            await store.MarkAllReadAsync();
        return store;
    }

    public Task MarkReadAsync(string id)
    {
        if (_allRead || !_read.Add(id)) return Task.CompletedTask;
        return HasUnread ? SaveAsync() : MarkAllReadAsync();
    }

    public Task MarkAllReadAsync()
    {
        if (_allRead) return Task.CompletedTask;
        _allRead = true;
        return SaveAsync();
    }

    private async Task SaveAsync()
    {
        var json = JsonSerializer.Serialize(new Progress(Entry.Version, _allRead, _read.ToArray()));
        try
        {
            await _settings.SaveWhatsNewProgressAsync(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Settings", $"亮点阅读进度保存失败：{ex.Message}");
        }
    }
}
