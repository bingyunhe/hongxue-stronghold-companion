using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HongxueCompanion.Core.Services;

public sealed record SklandHistoryAccount(string Nickname, string? AvatarUrl, DateTimeOffset UpdatedAt);
public sealed record SklandHistorySnapshot(string? Account, SklandHistoryAccount? Profile, SklandHistoryRecord[] Records);

public sealed class SklandHistoryCache(string path)
{
    private readonly string filePath = Path.GetFullPath(path);
    private readonly string mutexName = @"Local\HongxueCompanion.SklandHistory."
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    private sealed record Archive(string? LastAccount, Dictionary<string, SklandHistoryRecord[]> Accounts,
        Dictionary<string, SklandHistoryAccount>? Profiles = null);

    public SklandHistoryRecord[] Read(string? account) => Snapshot(account).Records;

    public SklandHistorySnapshot Snapshot(string? account)
    {
        return Snapshot(ReadArchive(), account);
    }

    private static SklandHistorySnapshot Snapshot(Archive archive, string? account)
    {
        var selected = account ?? archive.LastAccount;
        return new(selected, selected == null ? null : archive.Profiles?.GetValueOrDefault(selected),
            selected != null && archive.Accounts.TryGetValue(selected, out var records) ? records : []);
    }

    public SklandHistoryRecord[] SelectAccount(string account) => SelectAccountSnapshot(account).Records;

    public SklandHistorySnapshot SelectAccountSnapshot(string account) => Update(archive =>
    {
        if (archive.LastAccount != account) Save(archive with { LastAccount = account });
        return Snapshot(archive, account);
    });

    public SklandHistoryRecord[] MergeAndSave(string account, IEnumerable<SklandHistoryRecord> fetched,
        SklandHistoryAccount? profile = null) => Update(archive =>
    {
        var merged = SklandHistoryService.Merge(archive.Accounts.GetValueOrDefault(account, []), fetched);
        archive.Accounts[account] = merged;
        if (profile != null)
        {
            archive = archive with { Profiles = archive.Profiles ?? [] };
            archive.Profiles[account] = profile;
        }
        Save(archive with { LastAccount = account });
        return merged;
    });

    public SklandHistoryRecord[] ToggleFavorite(string account, string id) => Update(archive =>
    {
        var rows = archive.Accounts[account];
        int index = Array.FindIndex(rows, row => row.Id == id);
        if (index < 0) throw new InvalidDataException("该局已从本地存档移除。");
        rows[index] = rows[index] with { IsFavorite = !rows[index].IsFavorite };
        Save(archive);
        return rows;
    });

    private T Update<T>(Func<Archive, T> change)
    {
        using var mutex = new Mutex(false, mutexName);
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* The previous writer may have left a temporary file. */ }
        try { return change(ReadArchive()); }
        finally { mutex.ReleaseMutex(); }
    }

    private Archive ReadArchive()
    {
        try
        {
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Validate(JsonSerializer.Deserialize<Archive>(file));
        }
        catch (FileNotFoundException) { return new(null, []); }
        catch (DirectoryNotFoundException) { return new(null, []); }
        catch (JsonException ex) { throw new InvalidDataException("本地森空岛历史战绩存档无法读取。", ex); }
    }

    internal static void ValidateArchive(byte[] bytes) => Validate(JsonSerializer.Deserialize<Archive>(bytes));

    private static Archive Validate(Archive? archive)
    {
        if (archive?.Accounts == null || archive.Accounts.Values.Any(records => records == null
            || records.Any(record => record == null || string.IsNullOrWhiteSpace(record.Id) || record.Operators == null
                || record.EquipmentIds == null || record.Covenants == null || record.Bosses == null)))
            throw new InvalidDataException("本地森空岛历史战绩存档结构无效。");
        return archive;
    }

    private void Save(Archive archive)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temporary))
            {
                JsonSerializer.Serialize(file, archive);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, filePath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
