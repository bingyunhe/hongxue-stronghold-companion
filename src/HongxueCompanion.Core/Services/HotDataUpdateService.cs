using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services;

public enum HotDataStatus { UpToDate, BadVersion, RequiresAppUpdate, Staged }

public sealed partial class HotDataUpdateService
{
    public const string FeedOverrideVariable = "ASPA_HOTDATA_FEED";
    internal const string Cdn = "https://cdn.jsdelivr.net/gh/bingyunhe/hongxue-stronghold-companion@data-channel/";
    internal const string Raw = "https://raw.githubusercontent.com/bingyunhe/hongxue-stronghold-companion/data-channel/";
    private const string BundlePath = "bundles/data-json.zip";
    private const int MiB = 1024 * 1024;
    private const int FileLimit = 16 * MiB;
    private sealed record Summary(string DataVersion, DataAsset? Bundle);

    // Dedicated anonymous client. Neither program update credentials nor signed URLs are used here.
    private static readonly HttpClient Shared = SystemProxyHttpClient.Create(
        TimeSpan.FromSeconds(15), "HongxueStrongholdCompanion-Data/1.0", () => UpdateService.CustomProxy);
    private readonly HttpClient _http;
    private readonly HotDataStore _store;
    private readonly string _appVersion;

    public HotDataUpdateService(HotDataStore store, string appVersion, Func<Task<string?>>? loadMirrorChyanCdk = null)
        : this(store, appVersion, Shared, loadMirrorChyanCdk, DirectMirror) { }

    internal HotDataUpdateService(HotDataStore store, string appVersion, HttpClient http,
        Func<Task<string?>>? loadMirrorChyanCdk = null, HttpClient? mirrorHttp = null)
    {
        _store = store;
        _appVersion = appVersion;
        _http = http;
        _loadMirrorChyanCdk = loadMirrorChyanCdk;
        _mirrorHttp = mirrorHttp ?? http;
    }

    private static string[] Sources()
    {
        var feed = Environment.GetEnvironmentVariable(FeedOverrideVariable);
        if (string.IsNullOrWhiteSpace(feed))
            return UpdateService.CustomProxy == null ? [Cdn, Raw] : [Raw, Cdn];
        if (!Uri.TryCreate(feed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new UriFormatException("游戏数据地址无效");
        return [uri.AbsoluteUri.TrimEnd('/') + "/"];
    }

    // Keep I/O off the dispatcher, but invoke the existing reload coordinator on the caller's context.
    public async Task<HotDataStatus> CheckAsync(DataAssetResolver current,
        Func<string, DataManifest, Task> activate, CancellationToken ct = default)
    {
        var (status, stage, manifest) = await Task.Run(() => FetchAsync(current, ct), ct);
        if (stage == null) return status;
        try
        {
            ct.ThrowIfCancellationRequested();
            await activate(stage.FullName, manifest);
            return status;
        }
        finally { await Task.Run(() => Cleanup(stage)); }
    }

    private async Task<(HotDataStatus Status, DirectoryInfo? Stage, DataManifest Manifest)> FetchAsync(
        DataAssetResolver current, CancellationToken ct)
    {
        var version = DataManifest.ParseVersion(current.ActiveManifest!.DataVersion);
        if (_loadMirrorChyanCdk != null)
        {
            try
            {
                var cdk = await _loadMirrorChyanCdk();
                if (!string.IsNullOrWhiteSpace(cdk))
                    return await FetchMirrorAsync(current, version, cdk, ct);
            }
            catch (Exception ex) when (MirrorFailure(ex))
            {
                // Never propagate HTTP exception messages, signed URLs or remote error text.
                ct.ThrowIfCancellationRequested();
                AppLogger.Warn("HotData", $"Mirror酱不可用，切换匿名数据源（{ex.GetType().Name}）");
            }
        }
        ct.ThrowIfCancellationRequested();
        var sources = Sources();
        for (int i = 0; ; i++)
        {
            var source = sources[i];
            try
            {
                using var input = await DownloadAsync(source + DataManifest.Filename, 2 * MiB, ct);
                var remote = DataManifest.Read(input);
                var remoteVersion = DataManifest.ParseVersion(remote.DataVersion);
                bool compatible = remote.Supports(_appVersion);
                if (compatible) remote.Validate(_appVersion);
                if (remoteVersion <= version)
                    return (HotDataStatus.UpToDate, null, remote);
                if (_store.IsBadVersion(remote.DataVersion))
                    return (HotDataStatus.BadVersion, null, remote);
                if (!compatible)
                    return (HotDataStatus.RequiresAppUpdate, null, remote);
                CheckSize(remote);
                var stage = Directory.CreateTempSubdirectory("hxc-hotdata-");
                try
                {
                    DataManifest.RejectLinkedRoot(stage.FullName);
                    await PrepareAsync(source, stage.FullName, current, remote, ct);
                    return (HotDataStatus.Staged, stage, remote);
                }
                catch
                {
                    Cleanup(stage);
                    throw;
                }
            }
            catch (Exception ex) when (i + 1 < sources.Length && !ct.IsCancellationRequested && SourceFailure(ex))
            {
                AppLogger.Warn("HotData", $"数据源不可用，切换备用源（{ex.GetType().Name}）");
            }
        }
    }

    private static void Cleanup(DirectoryInfo stage)
    {
        try { stage.Delete(recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AppLogger.Warn("HotData", $"暂存清理失败（{ex.GetType().Name}）"); }
    }

    private static bool SourceFailure(Exception ex) => ex is HttpRequestException or OperationCanceledException
        or IOException or JsonException or InvalidDataException or UpdateIntegrityException or UriFormatException;

    private static void CheckSize(DataManifest remote)
    {
        if (remote.Files.IsEmpty || remote.Files.Any(f => f.Size > FileLimit)
            || remote.Files.Sum(f => f.Size) > 256 * MiB)
            throw new InvalidDataException("数据包大小无效");
    }

    private async Task<MemoryStream> DownloadAsync(string address, int limit, CancellationToken ct, HttpClient? direct = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(limit > FileLimit ? 120 : 15));
        using var response = await (direct ?? _http).GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("下载内容超限");
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var result = new MemoryStream();
        var buffer = new byte[Math.Min(81920, limit + 1)];
        int count;
        while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (result.Length + count > limit) throw new InvalidDataException("下载内容超限");
            result.Write(buffer, 0, count);
        }
        result.Position = 0;
        return result;
    }

    private static bool Matches(DataAsset asset, ReadOnlySpan<byte> bytes) =>
        bytes.Length == asset.Size && Convert.ToHexString(SHA256.HashData(bytes)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);

    private async Task PrepareAsync(string source, string stage, DataAssetResolver current, DataManifest remote, CancellationToken ct)
    {
        var changed = remote.Files.Where(f => current.GetEffectiveFileHash(f.Path) != f.Sha256).ToHashSet();
        static bool IsJson(DataAsset f) => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var bundled = changed.Any(IsJson) && await TryBundleAsync(source, stage, remote, ct);
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        await Parallel.ForEachAsync(remote.Files, options, async (asset, token) =>
        {
            if (bundled && IsJson(asset)) return;
            var path = DataManifest.SafePath(stage, asset.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!changed.Contains(asset) && current.TryResolvePath(asset.Path) is { } local)
            {
                using var file = File.OpenRead(local);
                if (file.Length == asset.Size && Convert.ToHexString(SHA256.HashData(file)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(local, path);
                    return;
                }
            }
            var encoded = string.Join("/", asset.Path.Split('/').Select(Uri.EscapeDataString));
            using var content = await DownloadAsync(source + "files/" + encoded, (int)asset.Size, token);
            if (!Matches(asset, content.GetBuffer().AsSpan(0, (int)content.Length)))
                throw new UpdateIntegrityException("数据文件与清单不符");
            using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            content.WriteTo(target);
        });
    }

    private async Task<bool> TryBundleAsync(string source, string stage, DataManifest remote, CancellationToken ct)
    {
        var verified = new List<(string Path, byte[] Bytes)>();
        try
        {
            using var summary = await DownloadAsync(source + "sync-summary.json", 2 * MiB, ct);
            var info = JsonSerializer.Deserialize<Summary>(summary, DataManifest.Json);
            if (info?.DataVersion != remote.DataVersion ||
                info.Bundle is not { Path: BundlePath, Size: > 0 and <= FileLimit } bundle)
                throw new InvalidDataException("数据摘要无效");
            using var content = await DownloadAsync(source + BundlePath, (int)bundle.Size, ct);
            if (!Matches(bundle, content.GetBuffer().AsSpan(0, (int)content.Length)))
                throw new InvalidDataException("压缩包校验失败");

            using var zip = new ZipArchive(content, ZipArchiveMode.Read);
            var expected = remote.Files.Where(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(f => f.Path, StringComparer.Ordinal);
            if (zip.Entries.Count != expected.Count) throw new InvalidDataException("压缩包条目数不符");
            // Only validated manifest names reach the filesystem. Commit nothing from a partial archive.
            if (expected.Values.Sum(f => f.Size) > 64 * MiB) throw new InvalidDataException("解压内容超限");
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (!expected.Remove(entry.FullName, out var asset) || entry.Length != asset.Size)
                    throw new InvalidDataException("压缩包条目无效");
                using var input = entry.Open();
                var bytes = new byte[(int)asset.Size];
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new InvalidDataException("解压内容超限");
                if (!Matches(asset, bytes)) throw new UpdateIntegrityException("压缩包内数据与清单不符");
                verified.Add((asset.Path, bytes));
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not UpdateIntegrityException && SourceFailure(ex))
        {
            AppLogger.Warn("HotData", $"压缩包不可用，改为逐项下载（{ex.GetType().Name}）");
            return false;
        }
        foreach (var (relative, bytes) in verified)
        {
            var path = DataManifest.SafePath(stage, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        return true;
    }
}
