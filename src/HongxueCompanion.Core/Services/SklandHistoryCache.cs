using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HongxueCompanion.Core.Services;

public sealed class SklandHistoryCache(string path)
{
    private readonly string filePath = Path.GetFullPath(path);
    private readonly string mutexName = @"Local\HongxueCompanion.SklandHistory."
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    private sealed record Archive(string? LastAccount, Dictionary<string, SklandHistoryRecord[]> Accounts);

    public SklandHistoryRecord[] Read(string? account)
    {
        var archive = ReadArchive();
        var selected = account ?? archive.LastAccount;
        return selected != null && archive.Accounts.TryGetValue(selected, out var records) ? records : [];
    }

    public SklandHistoryRecord[] SelectAccount(string account) => Update(archive =>
    {
        if (archive.LastAccount != account) Save(archive with { LastAccount = account });
        return archive.Accounts.TryGetValue(account, out var records) ? records : [];
    });

    public SklandHistoryRecord[] MergeAndSave(string account, IEnumerable<SklandHistoryRecord> fetched) => Update(archive =>
    {
        var merged = SklandHistoryService.Merge(archive.Accounts.GetValueOrDefault(account, []), fetched);
        archive.Accounts[account] = merged;
        Save(archive with { LastAccount = account });
        return merged;
    });

    private SklandHistoryRecord[] Update(Func<Archive, SklandHistoryRecord[]> change)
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
            var archive = JsonSerializer.Deserialize<Archive>(file);
            if (archive?.Accounts == null || archive.Accounts.Values.Any(records => records == null
                || records.Any(record => record == null || string.IsNullOrWhiteSpace(record.Id) || record.Operators == null
                    || record.EquipmentIds == null || record.Covenants == null || record.Bosses == null)))
                throw new InvalidDataException("本地森空岛历史战绩存档结构无效。");
            return archive;
        }
        catch (FileNotFoundException) { return new(null, []); }
        catch (DirectoryNotFoundException) { return new(null, []); }
        catch (JsonException ex) { throw new InvalidDataException("本地森空岛历史战绩存档无法读取。", ex); }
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
