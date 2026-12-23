using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

internal sealed record SklandCredential(string Cred, SklandRole Role, string ActivityId)
{
    private string RoleHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Role.Uid)));
    [JsonIgnore]
    public string ArchiveKey => "role:" + RoleHash;
    public string FavoritesPath(string dataDirectory) =>
        Path.Combine(dataDirectory, "SklandFavorites", RoleHash, "skland-guide-favorites-v1.json");
    public override string ToString() => "森空岛本机登录";
}

internal sealed class SklandCredentialStore(string directory)
{
    internal const string FileName = "skland.dpapi";
    private sealed class Storage(string directory) : ProtectedSettingStore(Path.GetFullPath(directory), FileName);
    private readonly Storage storage = new(directory);

    public async Task<SklandCredential?> LoadAsync()
    {
        var text = await storage.LoadAsync();
        if (text == null) return null;
        var result = JsonSerializer.Deserialize<SklandCredential>(text);
        if (result is not { Cred.Length: > 0, Role.Uid.Length: > 0, ActivityId: not null })
            throw new InvalidDataException("本机登录信息不完整，请重新登录。");
        return result with { Cred = SklandDirectClient.CleanCred(result.Cred) };
    }

    public Task SaveAsync(SklandCredential value) => storage.SaveAsync(JsonSerializer.Serialize(value));
    public Task ClearAsync() => storage.SaveAsync("");
}

internal sealed class SklandAccountSession(SklandCredentialStore store, string dataDirectory)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool loaded;
    public string DataDirectory { get; } = dataDirectory;
    public SklandDirectClient Client { get; internal set; } = new();
    public SklandCredential? Current { get; private set; }
    public string? LoadError { get; private set; }
    public event Action<object?>? Changed;

    public async Task LoadAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (loaded) return;
            Current = await store.LoadAsync();
            loaded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException)
        {
            LoadError = "本机登录信息无法读取，请重新登录。";
            loaded = true;
        }
        finally { gate.Release(); }
    }

    public Task SaveAsync(SklandCredential value, object? source) => UpdateAsync(value, source);
    public Task ClearAsync(object? source) => UpdateAsync(null, source);

    public async Task<bool> ManageAsync(Window owner, object source)
    {
        await LoadAsync();
        var login = new SklandDirectLoginWindow(Client, Current) { Owner = owner };
        if (login.ShowDialog() != true) return false;
        if (login.Selection == null) await ClearAsync(source);
        else await SaveAsync(login.Selection, source);
        return true;
    }

    public async Task SaveSeasonAsync(SklandCredential original, string activity)
    {
        await gate.WaitAsync();
        try
        {
            if (Current != original || original.ActivityId == activity) return;
            var selection = original with { ActivityId = activity };
            await store.SaveAsync(selection);
            Current = selection;
        }
        finally { gate.Release(); }
    }

    private async Task UpdateAsync(SklandCredential? value, object? source)
    {
        await gate.WaitAsync();
        try
        {
            if (value == null) await store.ClearAsync();
            else await store.SaveAsync(value);
            if (Current != null && (Current.Cred != value?.Cred || Current.Role != value.Role))
                Client.ClearSigningCache(Current.Cred);
            Current = value;
            loaded = true;
            LoadError = null;
        }
        finally { gate.Release(); }
        Changed?.Invoke(source);
    }
}
