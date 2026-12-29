using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

[Collection("Update environment")]
public sealed class RangeUpdateInstallerTests : IDisposable
{
    private const string Package = "test-v1.30.0-win-x64.zip";
    private const string Prefix = "test-v1.30.0-win-x64/";
    private const string Manifest = "file-manifest.json";
    private const string Delta = "delta-v1.0.0-to-v1.30.0.zip";
    private const string Exe = "ASPAssistant.App.exe";
    private const int MiB = 1024 * 1024;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly Dictionary<string, byte[]> _files = new()
    {
        ["shared.bin"] = new byte[256 * 1024],
        [Exe] = "new"u8.ToArray(),
        ["app/missing.txt"] = Encoding.UTF8.GetBytes(new string('x', 3000)),
        ["unchanged.txt"] = "same"u8.ToArray(),
        ["empty"] = []
    };
    private readonly List<Entry> _entries = [];
    private readonly List<string> _requests = [];
    private readonly List<(long Start, long End)> _ranges = [];
    private readonly List<string> _statuses = [];
    private readonly List<UpdateTransferProgress> _progress = [];
    private readonly HttpClient _http;
    private readonly UpdateService _service;
    private byte[] _zip = [];
    private byte[] _manifest = [];
    private byte[] _delta = [];
    private string _scenario = "";
    private readonly CancellationTokenSource _cancel = new();

    private record Entry(string Path, long Size, string Sha256, long DataOffset, long CompressedSize, int Method)
    {
        public long Last => DataOffset + CompressedSize - 1;
    }

    public RangeUpdateInstallerTests()
    {
        _http = new HttpClient(new Handler(Respond));
        _service = new UpdateService(_http, new Version(1, 0, 0))
        {
            MainDirectory = _root.CreateSubdirectory("installed").FullName,
            DownloadCacheDirectory = Path.Combine(_root.FullName, "cache")
        };
        _service.TransferStatusChanged += _statuses.Add;
        _service.TransferProgressChanged += _progress.Add;
    }

    public void Dispose()
    {
        _cancel.Dispose();
        _http.Dispose();
        if (_service.PendingScriptPath is { } script) Directory.Delete(Path.GetDirectoryName(script)!, true);
        _root.Delete(true);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private void BuildPackage()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var (name, bytes) in _files)
            {
                var method = name == "app/missing.txt" ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                var offset = buffer.Position + 30 + Encoding.UTF8.GetByteCount(Prefix + name);
                using (var stream = archive.CreateEntry(Prefix + name, method).Open()) stream.Write(bytes);
                _entries.Add(new(name, bytes.Length, Hash(bytes), offset, buffer.Position - offset,
                    method == CompressionLevel.Optimal ? 8 : 0));
                if (name is "app/missing.txt" or "more.bin" || name == "shared.bin" && _scenario is "expensive" or "none") continue;
                File.WriteAllBytes(Path.Combine(_service.MainDirectory, name),
                    name == Exe && _scenario != "local" ? "old"u8.ToArray() : bytes);
            }
        }
        _zip = buffer.ToArray();
        var files = _entries.ToArray();
        files[1] = _scenario switch
        {
            "entry" => files[1] with { Sha256 = Hash([]) },
            "path" => files[1] with { Path = "../escaped" },
            "method" => files[1] with { Method = 12 },
            "overlap" => files[1] with { DataOffset = files[0].DataOffset },
            _ => files[1]
        };
        _manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = 1, PackageName = _scenario == "name" ? "other.zip" : Package,
            PackageSha256 = _scenario == "hash" ? Hash([]) : Hash(_zip),
            PackageSize = _zip.Length, RootPrefix = Prefix, Files = files
        });
    }

    private byte[] BuildDelta()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var plan = archive.CreateEntry("plan.json").Open())
                JsonSerializer.Serialize(plan, new
                {
                    Format = 1, Base = "1.0.0", Target = "1.30.0", Old = new { },
                    Files = _files.ToDictionary(f => f.Key, f => new { Mode = "file", Hash = Hash(f.Value) })
                });
            foreach (var (name, data) in _files)
            {
                using var payload = archive.CreateEntry("payload/" + name).Open();
                payload.Write(data);
            }
        }
        return buffer.ToArray();
    }

    private async Task PrepareAsync(string scenario, bool delta = false)
    {
        _scenario = scenario;
        BuildPackage();
        if (delta) _delta = BuildDelta();
        var token = Guid.NewGuid().ToString("N");
        var info = await _service.CheckForUpdateAsync(githubToken: token);
        Assert.NotNull(info);
        Assert.NotNull(info.Manifest);
        Assert.Equal(delta, info.Delta is not null);
        Assert.Equal(["mirrorchyan.com", "api.github.com"], _requests);
        await _service.DownloadAndApplyUpdateAsync(info with { ForceFullPackage = scenario == "forced" },
            ct: _cancel.Token, githubToken: token);
        Assert.True(File.Exists(_service.PendingScriptPath));
        Assert.Equal(scenario == "local" ? "new" : "old", File.ReadAllText(Path.Combine(_service.MainDirectory, Exe)));
        var job = Path.GetDirectoryName(_service.PendingScriptPath)!;
        var output = Path.Combine(job, "extracted");
        var full = _requests.Contains("full");
        if (full) output = Path.Combine(output, Prefix);
        Assert.Equal(_files.Count, Directory.GetFiles(Path.Combine(job, "extracted"), "*", SearchOption.AllDirectories).Length);
        foreach (var (name, bytes) in _files)
            Assert.Equal(Hash(bytes), Hash(File.ReadAllBytes(Path.Combine(output, name))));
        Assert.False(File.Exists(Path.Combine(job, "escaped")));
        var script = File.ReadAllText(_service.PendingScriptPath!);
        Assert.Contains("$sourceDir = '" + output.TrimEnd('/').Replace("'", "''") + "'", script);
        Assert.Equal(!full, script.Contains("[IO.Directory]::Move($sourceDir, $stagingDir)"));
    }

    [Theory]
    [InlineData("redirect")]
    [InlineData("retry")]
    [InlineData("mirror-fallback")]
    public async Task ReusesMatchingFilesAndRepairsCorruptionAndMissingFile(string scenario)
    {
        await PrepareAsync(scenario, delta: true);
        Assert.DoesNotContain("full", _requests);
        Assert.DoesNotContain("delta", _requests);
        var expected = (_entries[1].DataOffset, _entries[2].Last);
        Assert.Equal(scenario == "retry" ? 2 : 1, _ranges.Count);
        Assert.All(_ranges, range => Assert.Equal(expected, range));
        Assert.Equal(scenario == "redirect", _requests.Contains("cdn"));
        Assert.Contains(_statuses, text => text.Contains("复用 3 个") && text.Contains("2 个文件"));
        Assert.Equal(expected.Last - expected.DataOffset + 1, _progress[^1].TotalBytes);
        Assert.Equal(_progress[^1].TotalBytes, _progress[^1].ReceivedBytes);
        Assert.Null(_service.TransferProgress);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task LimitsAdjacentAndOversizedEntriesAndSkipsLargeGap(int extra)
    {
        _files["shared.bin"] = new byte[12 * MiB];
        _files[Exe] = new byte[8 * MiB + extra];
        _files["unchanged.txt"] = new byte[65536];
        _files["more.bin"] = "ok"u8.ToArray();
        await PrepareAsync("large");
        Assert.DoesNotContain("full", _requests);
        var start = _entries[1].DataOffset;
        var expected = new List<(long, long)> { (start, start + 8 * MiB - 1) };
        if (extra != 0) expected.Add((start + 8 * MiB, _entries[1].Last));
        expected.Add((_entries[2].DataOffset, _entries[2].Last));
        expected.Add((_entries[^1].DataOffset, _entries[^1].Last));
        Assert.Equal(expected, _ranges);
    }

    [Theory]
    [InlineData("ignored", true)]
    [InlineData("ignored", false)]
    [InlineData("wrong-range", true)]
    [InlineData("wrong-total", false)]
    [InlineData("416", false)]
    [InlineData("short", false)]
    [InlineData("long", false)]
    [InlineData("entry", false)]
    [InlineData("corrupt", false)]
    public async Task InvalidRangeOrFileFallsBackWithoutMixingOutputs(string scenario, bool delta)
    {
        await PrepareAsync(scenario, delta);
        Assert.Equal(scenario == "short" ? 3 : 1, _ranges.Count);
        Assert.All(_ranges, range => Assert.Equal((_entries[1].DataOffset, _entries[2].Last), range));
        Assert.Equal(delta ? "delta" : "full", _requests[^1]);
        Assert.Contains(_statuses, text => text.Contains("按文件增量不可用"));
    }

    [Theory]
    [InlineData("forced")]
    [InlineData("expensive")]
    [InlineData("none")]
    [InlineData("manifest")]
    [InlineData("hash")]
    [InlineData("name")]
    [InlineData("path")]
    [InlineData("method")]
    [InlineData("overlap")]
    public async Task RejectsUnsafeOrUneconomicalPlanBeforeRequestingRanges(string scenario)
    {
        if (scenario == "none")
        {
            _files.Remove("unchanged.txt");
            _files.Remove("empty");
        }
        await PrepareAsync(scenario, delta: scenario == "forced");
        Assert.Equal(scenario != "forced", _requests.Contains("manifest"));
        Assert.Empty(_ranges);
        Assert.Equal("full", _requests[^1]);
    }

    [Fact]
    public async Task EntirelyLocalTreeRequiresNoZipRequest()
    {
        _files.Remove("app/missing.txt");
        await PrepareAsync("local", delta: true);
        Assert.Empty(_ranges);
        Assert.Equal("manifest", _requests[^1]);
        Assert.Contains(_statuses, text => text.Contains("复用 4 个") && text.Contains("0 个文件"));
    }

    [Fact]
    public async Task CancellationDoesNotFallBack()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PrepareAsync("cancel", true));
        Assert.Single(_ranges);
        Assert.DoesNotContain("full", _requests);
        Assert.DoesNotContain("delta", _requests);
        Assert.Null(_service.PendingScriptPath);
    }

    [Theory]
    [InlineData("range")]
    [InlineData("delta")]
    public async Task RestoredTreeMustPassSignatureCheckBeforePreparingScript(string route)
    {
        const string launcher = "HongxueCompanion.exe";
        _files[launcher] = "reused launcher"u8.ToArray();
        BuildPackage();
        _delta = BuildDelta();
        var installed = Path.Combine(_service.MainDirectory, launcher);
        string? staged = null;
        var service = new UpdateService(_http, _service.CurrentVersion)
        {
            MainDirectory = _service.MainDirectory,
            DownloadCacheDirectory = _service.DownloadCacheDirectory,
            SignatureVerifier = new(path =>
            {
                if (path == installed) return new(0, "Publisher", "CA");
                staged = path;
                Assert.Equal(_files[launcher], File.ReadAllBytes(path));
                return new(PortableSignatureVerifier.NoSignature, "", "");
            })
        };
        var info = await service.CheckForUpdateAsync(githubToken: Guid.NewGuid().ToString("N"));
        Assert.NotNull(info?.Delta);
        if (route == "delta") info = info with { Manifest = null };

        var error = await Assert.ThrowsAsync<UpdateIntegrityException>(() => service.DownloadAndApplyUpdateAsync(info));
        Assert.True(error.IsDelta);
        Assert.Contains(launcher, error.Message);
        Assert.NotNull(staged);
        Assert.False(Directory.Exists(Path.GetDirectoryName(staged)));
        Assert.True(File.Exists(installed));
        Assert.Null(service.PendingScriptPath);
        Assert.Null(service.PendingStagingDir);
        Assert.Equal(route == "range", _ranges.Count > 0);
        Assert.Equal(route == "delta", _requests.Contains("delta"));
        Assert.DoesNotContain("full", _requests);
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        Assert.Equal(uri.Host == "api.github.com", request.Headers.Authorization is not null);
        if (uri.Host == "mirrorchyan.com")
        {
            _requests.Add(uri.Host);
            if (_scenario == "mirror-fallback")
                return new() { Content = JsonContent.Create(new { code = 0, data = new { version_name = "v1.30.0" } }) };
            return new(HttpStatusCode.BadGateway);
        }
        if (uri.Host == "api.github.com")
        {
            _requests.Add(uri.Host);
            var assets = new[] { (Package, "package", _zip.Length), (Manifest, "manifest", _manifest.Length),
                ("SHA256SUMS.txt", "sums", 256), (Delta, "delta", _delta.Length) }
                .Select(a => new { name = a.Item1, browser_download_url = "https://github.test/" + a.Item2, size = a.Item3 });
            return new() { Content = JsonContent.Create(new { tag_name = "v1.30.0", assets }) };
        }
        var name = uri.AbsolutePath[1..];
        if (name != "package") _requests.Add(name);
        if (name == "sums")
        {
            var digest = _scenario == "manifest" ? Hash([]) : Hash(_manifest);
            return new() { Content = new StringContent($"{Hash(_zip)}  {Package}\n{digest}  {Manifest}\n{Hash(_delta)}  {Delta}") };
        }
        if (name == "manifest") return new() { Content = new ByteArrayContent(_manifest) };
        if (name == "delta") return new() { Content = new ByteArrayContent(_delta) };
        if (request.Headers.Range is null)
        {
            _requests.Add("full");
            return new() { Content = new ByteArrayContent(_zip) };
        }
        if (_scenario == "redirect" && uri.Host == "github.test")
            return new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://cdn.test/cdn") } };
        var range = Assert.Single(request.Headers.Range.Ranges);
        var start = range.From!.Value;
        var end = range.To!.Value;
        _ranges.Add((start, end));
        if (_scenario == "cancel")
        {
            _cancel.Cancel();
            _cancel.Token.ThrowIfCancellationRequested();
        }
        if (_scenario == "ignored") return new() { Content = new ByteArrayContent(_zip) };
        if (_scenario == "416") return new(HttpStatusCode.RequestedRangeNotSatisfiable);
        if (_scenario == "retry" && _ranges.Count == 1) return new(HttpStatusCode.BadGateway);

        var bytes = _zip[(int)start..((int)end + 1)];
        if (_scenario == "corrupt") bytes[0] ^= 1;
        if (_scenario == "short") bytes = bytes[..^1];
        if (_scenario == "long") bytes = [.. bytes, 0];
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentLength = null;
        content.Headers.ContentRange = new ContentRangeHeaderValue(
            _scenario == "wrong-range" ? start - 1 : start, end, _zip.Length + (_scenario == "wrong-total" ? 1 : 0));
        return new(HttpStatusCode.PartialContent) { Content = content };
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
}
