using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services;

public sealed partial class HotDataUpdateService
{
    public const string MirrorFeedOverrideVariable = "ASPA_HOTDATA_MIRROR_FEED";
    private const string MirrorFeed = "https://mirrorchyan.com/api/resources/hongxue-stronghold-companion-data/latest";
    private const string MirrorParameters = "channel=stable&user_agent=hongxue_stronghold_companion_desktop";
    private static readonly JsonSerializerOptions MirrorJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private sealed record Reply(int? Code, Release? Data);
    private sealed record Release(string? VersionName, string? Url, string? Sha256, string? UpdateType);

    // Query secrets must never follow a redirect or become cookies on a subsequent ZIP request.
    private static readonly HttpClient DirectMirror = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    });
    private readonly HttpClient _mirrorHttp;
    private readonly Func<Task<string?>>? _loadMirrorChyanCdk;

    private static bool MirrorFailure(Exception ex) => SourceFailure(ex) || ex is CryptographicException
        or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    private async Task<Release> QueryMirrorAsync(string? current, string cdk, CancellationToken ct)
    {
        var feed = Environment.GetEnvironmentVariable(MirrorFeedOverrideVariable);
        if (string.IsNullOrWhiteSpace(feed)) feed = MirrorFeed;
        else if (!Uri.TryCreate(feed, UriKind.Absolute, out var uri) || !uri.IsLoopback
            || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new UriFormatException("测试接口须使用本机地址");
        var query = feed + (feed.Contains('?') ? "&" : "?") + MirrorParameters;
        if (current != null) query += "&current_version=v" + current;
        using var body = await DownloadAsync(query + "&cdk=" + Uri.EscapeDataString(cdk), 2 * MiB, ct, _mirrorHttp);
        var reply = JsonSerializer.Deserialize<Reply>(body, MirrorJson);
        if (reply is not { Code: 0, Data.VersionName: { Length: > 0 } })
            throw new InvalidDataException("Mirror酱未提供有效版本");
        return reply.Data;
    }

    private async Task<(HotDataStatus, DirectoryInfo?, DataManifest)> FetchMirrorAsync(
        DataAssetResolver current, Version version, string cdk, CancellationToken ct)
    {
        var local = current.ActiveManifest!;
        bool fullOnly = false, refreshed = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var release = await QueryMirrorAsync(fullOnly ? null : local.DataVersion, cdk, ct);
            var name = release.VersionName!;
            if (name[0] is 'v' or 'V') name = name[1..];
            if (DataManifest.ParseVersion(name) <= version) return (HotDataStatus.UpToDate, null, local);
            if (_store.IsBadVersion(name)) return (HotDataStatus.BadVersion, null, local);
            if (release.UpdateType is not ("incremental" or "full") || fullOnly && release.UpdateType != "full"
                || release.Sha256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit)
                || !Uri.TryCreate(release.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https"
                || uri.UserInfo.Length != 0 || Uri.UnescapeDataString(release.Url).Contains(cdk, StringComparison.Ordinal))
                throw new InvalidDataException("Mirror酱下载信息无效");

            bool incremental = release.UpdateType == "incremental";
            try
            {
                using var package = await DownloadAsync(uri.AbsoluteUri, 128 * MiB, ct, _mirrorHttp);
                if (!Convert.ToHexString(SHA256.HashData(package)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateIntegrityException("Mirror酱数据包校验失败");
                package.Position = 0;
                using var zip = new ZipArchive(package, ZipArchiveMode.Read);
                var entries = IndexArchive(zip);
                if (!entries.Remove(DataManifest.Filename, out var manifest) || manifest.Length > 2 * MiB)
                    throw new InvalidDataException("缺少有效数据清单");
                var bytes = ReadEntry(manifest);
                using var input = new MemoryStream(bytes);
                var remote = DataManifest.Read(input);
                if (remote.DataVersion != name) throw new InvalidDataException("数据包版本不符");
                if (!remote.Supports(_appVersion)) return (HotDataStatus.RequiresAppUpdate, null, remote);
                remote.Validate(_appVersion);
                CheckSize(remote);
                var stage = Directory.CreateTempSubdirectory("hxc-mirror-");
                try
                {
                    DataManifest.RejectLinkedRoot(stage.FullName);
                    using (var file = File.Open(DataManifest.SafePath(stage.FullName, DataManifest.Filename), FileMode.CreateNew))
                        file.Write(bytes);
                    PrepareMirror(stage.FullName, current, remote, entries, incremental, ct);
                    return (HotDataStatus.Staged, stage, remote);
                }
                catch
                {
                    Cleanup(stage);
                    throw;
                }
            }
            catch (HttpRequestException ex) when (!refreshed && ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                refreshed = true;
            }
            catch (Exception ex) when (incremental && !ct.IsCancellationRequested &&
                ex is IOException or InvalidDataException or JsonException or UpdateIntegrityException or ArgumentException)
            {
                AppLogger.Warn("HotData", "Mirror酱增量包校验失败，重新请求完整包");
                fullOnly = true;
            }
        }
    }

    private static Dictionary<string, ZipArchiveEntry> IndexArchive(ZipArchive zip)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long remaining = 256 * MiB;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 0 || entry.Length > remaining || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
                || (entry.ExternalAttributes >> 16 & 0xf000) is not (0 or 0x8000)
                || !entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("压缩包条目无效或超限");
            remaining -= entry.Length;
        }
        entries.Remove("changes.json");
        entries.Remove("mirror-files.json");
        return entries;
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        var bytes = new byte[(int)entry.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("解压内容超限");
        return bytes;
    }

    private void PrepareMirror(string stage, DataAssetResolver current, DataManifest remote,
        Dictionary<string, ZipArchiveEntry> entries, bool incremental, CancellationToken ct)
    {
        // Never extract by ZIP name. Only paths validated by the manifest reach disk.
        foreach (var asset in remote.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (Path.GetFileName(asset.Path).ToLowerInvariant() is "changes.json" or "mirror-files.json")
                throw new InvalidDataException("数据清单包含保留名称");
            var target = DataManifest.SafePath(stage, asset.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (entries.Remove(asset.Path, out var entry))
            {
                if (entry.Length != asset.Size) throw new InvalidDataException("文件大小与清单不符");
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                output.Write(ReadEntry(entry));
            }
            else if (incremental && current.GetEffectiveFileHash(asset.Path) == asset.Sha256)
                File.Copy(current.RequirePath(asset.Path), target);
            else throw new InvalidDataException("压缩包缺少必需文件");
        }
        if (entries.Count != 0) throw new InvalidDataException("压缩包含清单外文件");
        remote.VerifyFiles(stage, _appVersion);
    }
}
