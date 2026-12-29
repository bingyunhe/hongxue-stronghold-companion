using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace HongxueCompanion.Core.Services;

public sealed record UpdateManifest(string Name, string Url, long Size);

public partial class UpdateService
{
    private const int RangeLimit = 8 * 1024 * 1024;
    private sealed record FileIndex(int Format, string PackageName, long PackageSize, string PackageSha256,
        string RootPrefix, FileEntry[] Files);
    private sealed record FileEntry(string Path, long Size, string Sha256, long DataOffset, long CompressedSize, int Method)
    {
        public long End => DataOffset + CompressedSize; // exclusive
    }

    private sealed class FileGroup(FileEntry first)
    {
        public List<FileEntry> Entries { get; } = [first];
        public long Start => first.DataOffset;
        public long End => Entries[^1].End;
        public long Length => End - Start;
    }

    private async Task<string?> TryRestoreRangesAsync(UpdateInfo info, UpdateManifest asset, string checksums,
        string installed, string output, IProgress<double>? progress, CancellationToken ct)
    {
        try
        {
            SetTransferStatus("正在校验按文件增量清单");
            var manifestHash = ParseChecksum(checksums, asset.Name);
            var packageHash = ParseChecksum(checksums, info.AssetName);
            if (manifestHash is null || packageHash is null || asset.Size is <= 0 or > 16 * 1024 * 1024 ||
                !Uri.TryCreate(asset.Url, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http"))
                throw new InvalidDataException("文件清单或校验信息无效");

            var bytes = new byte[asset.Size];
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                await input.ReadExactlyAsync(bytes, timeout.Token);
                if (await input.ReadAsync(new byte[1], timeout.Token) != 0 ||
                    !ChecksumMatches(manifestHash, Convert.ToHexString(SHA256.HashData(bytes))))
                    throw new InvalidDataException("文件清单校验失败");
            }

            SetTransferStatus("正在检查可复用的本地文件");
            return await Task.Run(async () =>
            {
                var index = JsonSerializer.Deserialize<FileIndex>(bytes);
                if (index is not { Format: 1, Files.Length: > 0 } || index.PackageName != info.AssetName ||
                    index.RootPrefix != Path.GetFileNameWithoutExtension(info.AssetName) + "/" ||
                    index.PackageSize != info.FullSize || !ChecksumMatches(packageHash, index.PackageSha256))
                    throw new InvalidDataException("文件清单与完整包不匹配");
                return await RestoreFilesAsync(index, info.DownloadUrl, installed, output, progress, ct);
            }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is InvalidDataException or IOException or
            UnauthorizedAccessException or JsonException or HttpRequestException or OperationCanceledException or FormatException)
        {
            AppLogger.Warn("Update", $"按文件增量失败：{DescribeError(ex)}");
            SetTransferStatus(info.Delta is null ? "按文件增量不可用，正在下载完整包" : "按文件增量不可用，正在下载版本增量包");
            if (Directory.Exists(output)) Directory.Delete(output, true);
            return null;
        }
        finally { TransferProgress = null; }
    }

    private async Task<string?> RestoreFilesAsync(FileIndex index, string url, string installed, string output,
        IProgress<double>? progress, CancellationToken ct)
    {
        if (File.GetAttributes(installed).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("安装目录是链接");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reused = new List<FileEntry>();
        var groups = new List<FileGroup>();
        long previousEnd = 0;
        foreach (var file in index.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (file is null || string.IsNullOrEmpty(file.Path) || !paths.Add(file.Path) ||
                file.Sha256 is not { Length: 64 } || !file.Sha256.All(Uri.IsHexDigit) ||
                file.Method is not (0 or 8) || file.Size < 0 || file.CompressedSize < 0 ||
                file.Method == 0 && file.CompressedSize != file.Size ||
                file.DataOffset < previousEnd || file.DataOffset > index.PackageSize - file.CompressedSize)
                throw new InvalidDataException("文件清单条目无效");
            previousEnd = file.End;
            var local = new FileInfo(DeltaInstaller.Resolve(installed, file.Path));
            if (local.Exists && local.Length == file.Size && ChecksumMatches(file.Sha256, await ComputeSha256Async(local.FullName, ct)))
            {
                reused.Add(file);
                continue;
            }

            if (groups.Count > 0 && file.DataOffset - groups[^1].End <= 64 * 1024 && file.End - groups[^1].Start <= RangeLimit)
                groups[^1].Entries.Add(file);
            else
                groups.Add(new(file));
        }

        // Avoid spending hundreds of round trips on a fragmented update.
        if (groups.Sum(group => (long)Math.Ceiling((double)group.Length / RangeLimit)) > 256)
            throw new InvalidDataException("按文件增量请求过多");
        var total = groups.Sum(group => group.Length);
        if (reused.Count == 0 || total >= index.PackageSize * 0.75)
        {
            SetTransferStatus("可复用内容较少，正在使用常规下载");
            return null;
        }

        SetTransferStatus($"按文件增量：复用 {reused.Count} 个本地文件，仅需下载 {total / 1_000_000d:0.00} MB（{index.Files.Length - reused.Count} 个文件）");
        foreach (var file in reused)
        {
            ct.ThrowIfCancellationRequested();
            using var source = File.OpenRead(DeltaInstaller.Resolve(installed, file.Path));
            await WriteVerifiedAsync(file, source, output, ct);
        }

        long received = 0;
        var watch = Stopwatch.StartNew();
        long lastReport = -250;
        void Report(long count)
        {
            if (count != total && watch.ElapsedMilliseconds - lastReport < 250) return;
            lastReport = watch.ElapsedMilliseconds;
            ReportTransfer(count, total, watch.ElapsedMilliseconds >= 1000 ? count / watch.Elapsed.TotalSeconds : null);
            if (total > 0) progress?.Report(0.85 * count / total);
        }

        var buffer = new byte[(int)Math.Min(total, RangeLimit)];
        foreach (var group in groups)
        {
            // A single large Deflate stream can span requests. Keep it continuous on disk.
            if (group.Length > RangeLimit)
            {
                using var scratch = new FileStream(output + ".part", FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 65536, FileOptions.DeleteOnClose);
                for (long start = group.Start; start < group.End;)
                {
                    int length = (int)Math.Min(RangeLimit, group.End - start);
                    await ReadRangeAsync(url, index.PackageSize, start, buffer.AsMemory(0, length), n => Report(received + n), ct);
                    await scratch.WriteAsync(buffer.AsMemory(0, length), ct);
                    received += length;
                    start += length;
                }
                scratch.Position = 0;
                await ExtractEntryAsync(group.Entries[0], scratch, output, ct);
                continue;
            }

            if (group.Length > 0)
                await ReadRangeAsync(url, index.PackageSize, group.Start, buffer.AsMemory(0, (int)group.Length), n => Report(received + n), ct);
            received += group.Length;
            foreach (var file in group.Entries)
            {
                using var slice = new MemoryStream(buffer, (int)(file.DataOffset - group.Start), (int)file.CompressedSize, false);
                await ExtractEntryAsync(file, slice, output, ct);
            }
        }
        ct.ThrowIfCancellationRequested();
        return ResolvePackageExecutable(output);
    }

    private static async Task ExtractEntryAsync(FileEntry file, Stream input, string output, CancellationToken ct)
    {
        using var inflater = file.Method == 8 ? new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true) : null;
        await WriteVerifiedAsync(file, inflater ?? input, output, ct);
    }

    private static async Task WriteVerifiedAsync(FileEntry file, Stream source, string output, CancellationToken ct)
    {
        var path = DeltaInstaller.Resolve(output, file.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var owner = MemoryPool<byte>.Shared.Rent(65536);
        var buffer = owner.Memory;
        long size = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, ct)) != 0)
        {
            size += count;
            if (size > file.Size) throw new InvalidDataException($"还原文件过长：{file.Path}");
            hash.AppendData(buffer.Span[..count]);
            await dest.WriteAsync(buffer[..count], ct);
        }
        if (size != file.Size || !ChecksumMatches(file.Sha256, Convert.ToHexString(hash.GetHashAndReset())))
            throw new InvalidDataException($"还原校验失败：{file.Path}");
    }

    private async Task ReadRangeAsync(string url, long packageSize, long start, Memory<byte> buffer,
        Action<int> report, CancellationToken ct)
    {
        long end = start + buffer.Length - 1;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var address = new Uri(url);
                for (int redirects = 0; ; redirects++)
                {
                    // GitHub credentials belong only to the release API, never to asset requests.
                    using var request = new HttpRequestMessage(HttpMethod.Get, address);
                    request.Headers.Range = new RangeHeaderValue(start, end);
                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.StatusCode == HttpStatusCode.Found && redirects < 5 &&
                        response.Headers.Location is { } location && Uri.TryCreate(address, location, out var next) &&
                        next.Scheme == "https" && next.UserInfo.Length == 0)
                    {
                        address = next;
                        continue;
                    }

                    response.EnsureSuccessStatusCode();
                    var range = response.Content.Headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                        range.From != start || range.To != end || range.Length != packageSize ||
                        response.Content.Headers.ContentLength is long length && length != buffer.Length)
                        throw new InvalidDataException("下载源返回的文件范围无效");

                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                    int offset = 0;
                    while (offset < buffer.Length)
                    {
                        int read = await input.ReadAsync(buffer[offset..], timeout.Token);
                        if (read == 0) throw new HttpIOException(HttpRequestError.ResponseEnded, "分段下载中断");
                        offset += read;
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        report(offset);
                    }
                    if (await input.ReadAsync(new byte[1], timeout.Token) != 0)
                        throw new InvalidDataException("下载源返回了多余的分段数据");
                    return;
                }
            }
            catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested && TransientDownloadError(ex))
            {
                await Task.Delay(250 * (attempt + 1), ct);
            }
        }
    }
}
