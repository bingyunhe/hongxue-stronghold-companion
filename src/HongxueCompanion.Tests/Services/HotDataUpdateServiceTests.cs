using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

internal sealed class DataChannelHandler(Func<string, byte[]?> respond) : HttpMessageHandler
{
    public ConcurrentQueue<string> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Null(request.Headers.Authorization);
        Assert.Null(request.Headers.ProxyAuthorization);
        Assert.All(request.Headers, h => Assert.Equal("User-Agent", h.Key));
        var uri = request.RequestUri!;
        Assert.Empty(uri.Query);
        Assert.Empty(uri.UserInfo);
        Requests.Enqueue(uri.AbsoluteUri);
        var bytes = respond(uri.AbsoluteUri);
        return Task.FromResult(bytes == null ? new HttpResponseMessage(HttpStatusCode.NotFound) :
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}

[Collection("Application logging")]
public sealed class HotDataUpdateServiceTests : IDisposable
{
    private const string Version = "1.13.3";
    private const string Icon = "icons/operators/折光.png";
    private const string EncodedIcon = "files/icons/operators/%E6%8A%98%E5%85%89.png";
    private const string Manifest = "data-manifest.json";
    private const string Mirror = "http://127.0.0.1:12345/channel/";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("hxc-update-");
    private readonly Uri? _proxy = UpdateService.CustomProxy;
    private readonly string? _feed = Environment.GetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable);
    private readonly HotDataStore _store;
    private DataAssetResolver _current;
    private readonly DataManifest _next;
    private readonly byte[] _icon = [1, 2, 3];
    private int _activated;

    public HotDataUpdateServiceTests()
    {
        Environment.SetEnvironmentVariable(HotDataUpdateService.MirrorFeedOverrideVariable, null);
        Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, Mirror.TrimEnd('/'));
        UpdateService.SetCustomProxy(null);
        var builtin = DataAssetResolver.Builtin.BuiltinDirectory;
        _store = new(builtin, _root.FullName);
        var baseline = DataManifest.Read(builtin);
        _current = new(builtin, baseline, null, null);
        _next = new(1, "2099.12.27.1", Version, [Asset(Icon, _icon)], []);
    }

    private static DataAsset Asset(string path, byte[] data) =>
        new(path, data.Length, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());

    internal static byte[] Json(object obj) => JsonSerializer.SerializeToUtf8Bytes(obj, DataManifest.Json);

    private async Task<HotDataStatus> Check(DataChannelHandler handler, bool activate = false, CancellationToken ct = default)
    {
        using var http = new HttpClient(handler);
        var service = new HotDataUpdateService(_store, Version, http);
        string? stage = null;
        var result = await service.CheckAsync(_current, async (directory, manifest) =>
        {
            _activated++;
            stage = directory;
            manifest.VerifyFiles(directory, Version);
            if (activate)
            {
                var snapshot = await _store.StageAndActivate(directory, manifest, Version, r => GameDataSnapshot.LoadAsync(r));
                Assert.True(snapshot.IsHotDataActive);
                Assert.Equal(_next.DataVersion, snapshot.DataVersion);
            }
        }, ct);
        Assert.False(Directory.Exists(stage));
        return result;
    }

    [Theory]
    [InlineData("same", HotDataStatus.UpToDate)]
    [InlineData("older", HotDataStatus.UpToDate)]
    [InlineData("min", HotDataStatus.RequiresAppUpdate)]
    [InlineData("max", HotDataStatus.RequiresAppUpdate)]
    [InlineData("schema", HotDataStatus.RequiresAppUpdate)]
    [InlineData("bad", HotDataStatus.BadVersion)]
    public async Task ManifestOnly(string gate, HotDataStatus status)
    {
        var manifest = gate switch
        {
            "same" => _current.ActiveManifest!,
            "older" => _next with { DataVersion = "1.0" },
            "min" => _next with { MinAppVersion = "2.0" },
            "max" => _next with { MinAppVersion = "1.0", MaxAppVersion = "1.13.2" },
            "schema" => _next with { SchemaVersion = 2 },
            _ => _next
        };
        if (gate == "bad")
            File.WriteAllBytes(Path.Combine(_root.CreateSubdirectory("cache/hotdata").FullName, "bad-versions.json"),
                Json(new[] { _next.DataVersion }));
        var handler = new DataChannelHandler(_ => Json(manifest));
        Assert.Equal(status, await Check(handler));
        Assert.Equal(Mirror + Manifest, Assert.Single(handler.Requests));
        Assert.Equal(0, _activated);
        if (gate != "bad") Assert.Empty(_root.GetFileSystemInfos());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AnonymousFallbackRestartsManifestAndEscapesPaths(bool proxy, bool mixed)
    {
        Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, null);
        if (proxy) UpdateService.SetCustomProxy(new Uri("http://127.0.0.1:7890"));
        var first = proxy ? HotDataUpdateService.Raw : HotDataUpdateService.Cdn;
        var second = proxy ? HotDataUpdateService.Cdn : HotDataUpdateService.Raw;
        var handler = new DataChannelHandler(url =>
        {
            if (!mixed && url == first + Manifest) return null;
            if (url.EndsWith(Manifest)) return Json(_next);
            return url == second + EncodedIcon ? _icon : [3, 2, 1];
        });
        Assert.Equal(HotDataStatus.Staged, await Check(handler));
        Assert.Equal(1, _activated);
        List<string> expected = [first + Manifest];
        if (mixed) expected.Add(first + EncodedIcon);
        expected.AddRange([second + Manifest, second + EncodedIcon]);
        Assert.Equal(expected, handler.Requests);
    }

    [Fact]
    public async Task BothSourcesMixedLeaveActivePackageUntouched()
    {
        Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, null);
        var stage = _root.CreateSubdirectory("stage");
        File.WriteAllBytes(Path.Combine(stage.FullName, "old.png"), _icon);
        var old = _next with { DataVersion = "2098.1", Files = [Asset("old.png", _icon)] };
        _current = await _store.StageAndActivate(stage.FullName, old, Version, Task.FromResult);
        var handler = new DataChannelHandler(url => url.EndsWith(Manifest) ? Json(_next) : [3, 2, 1]);
        await Assert.ThrowsAsync<UpdateIntegrityException>(() => Check(handler));
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal(0, _activated);
        Assert.False(_store.IsBadVersion(_next.DataVersion));
        Assert.Equal(old.DataVersion, (await _store.LoadAtStartupAsync(Version, Task.FromResult)).ActiveManifest!.DataVersion);
    }

    [Fact]
    public async Task ProductionClientUsesLiveProxyAndOnlySendsPublicHeaders()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var service = new HotDataUpdateService(_store, Version);
        UpdateService.SetCustomProxy(new Uri($"http://{server.LocalEndpoint}"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var task = service.CheckAsync(_current, (path, manifest) =>
        {
            manifest.VerifyFiles(path, Version);
            return Task.CompletedTask;
        }, timeout.Token);
        foreach (var (file, data) in new[] { (Manifest, Json(_next)), (EncodedIcon, _icon) })
        {
            using var socket = await server.AcceptTcpClientAsync(timeout.Token);
            using var stream = socket.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.Equal($"GET {Mirror}{file} HTTP/1.1", await reader.ReadLineAsync(timeout.Token));
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } header)
                Assert.True(header.StartsWith("Host: ") || header.StartsWith("User-Agent: "));
            var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response, timeout.Token);
            await stream.WriteAsync(data, timeout.Token);
        }
        Assert.Equal(HotDataStatus.Staged, await task);
    }

    [Fact]
    public async Task CancellationStopsBeforeActivationAndFallback()
    {
        Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, null);
        using var cancellation = new CancellationTokenSource();
        var handler = new DataChannelHandler(url =>
        {
            if (url.EndsWith(Manifest)) return Json(_next);
            cancellation.Cancel();
            return _icon;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(handler, ct: cancellation.Token));
        Assert.Equal(0, _activated);
        Assert.Equal(2, handler.Requests.Count);
    }

    internal static byte[] Archive(Dictionary<string, byte[]> files, bool link = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (path, data) in files)
            {
                var entry = zip.CreateEntry(path);
                if (link) entry.ExternalAttributes = (int)FileAttributes.ReparsePoint;
                using var output = entry.Open();
                output.Write(data);
            }
        return stream.ToArray();
    }

    [Fact]
    public async Task FullChannelReusesOver1600IconsAndLoadsSnapshot()
    {
        var baseline = _current.ActiveManifest!;
        var json = baseline.Files.Where(f => f.Path.EndsWith(".json"))
            .ToDictionary(f => f.Path, f => File.ReadAllBytes(_current.RequirePath(f.Path)));
        json["operators.json"] = [.. json["operators.json"], 32];
        var zip = Archive(json);
        var icon = File.ReadAllBytes(_current.RequirePath("icons/operators/角峰.png"));
        var manifest = _next with
        {
            Files = [.. baseline.Files.Select(f => f.Path switch
            {
                Icon => Asset(Icon, icon),
                "operators.json" => Asset(f.Path, json[f.Path]),
                _ => f
            })]
        };
        Assert.True(manifest.Files.Count(f => f.Path.StartsWith("icons/") && f.Path != Icon) >= 1600);
        var handler = new DataChannelHandler(url => url switch
        {
            Mirror + Manifest => Json(manifest),
            Mirror + "sync-summary.json" => Json(new { manifest.DataVersion, bundle = Asset("bundles/data-json.zip", zip) }),
            Mirror + "bundles/data-json.zip" => zip,
            Mirror + EncodedIcon => icon,
            _ => null
        });
        Assert.Equal(HotDataStatus.Staged, await Check(handler, activate: true));
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal(1, _activated);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("hash")]
    [InlineData("corrupt")]
    [InlineData("slip")]
    [InlineData("oversized")]
    [InlineData("mixed")]
    public async Task BundleFallbackOrRejectMixedEntry(string damage)
    {
        byte[] good = "{}"u8.ToArray();
        var manifest = _next with { Files = [Asset("new.json", good), _current.ActiveManifest!.Files.Single(f => f.Path == "bosses.json")] };
        byte[] zip = damage == "corrupt" ? [0] : Archive(new()
        {
            [damage == "slip" ? "../new.json" : "new.json"] = damage switch
            {
                "oversized" => new byte[100000],
                "mixed" => "[]"u8.ToArray(),
                _ => good
            },
            ["bosses.json"] = File.ReadAllBytes(_current.RequirePath("bosses.json"))
        });
        var bundle = Asset("bundles/data-json.zip", zip);
        if (damage == "hash") zip[0] ^= 1;
        var handler = new DataChannelHandler(url => url switch
        {
            Mirror + Manifest => Json(manifest),
            Mirror + "sync-summary.json" when damage != "missing" => Json(new { manifest.DataVersion, bundle }),
            Mirror + "bundles/data-json.zip" => zip,
            Mirror + "files/new.json" => good,
            _ => null
        });
        if (damage == "mixed")
        {
            await Assert.ThrowsAsync<UpdateIntegrityException>(() => Check(handler));
            Assert.Equal(0, _activated);
            Assert.Equal(3, handler.Requests.Count);
            return;
        }
        Assert.Equal(HotDataStatus.Staged, await Check(handler));
        Assert.Equal(Mirror + "files/new.json", handler.Requests.Last());
        Assert.DoesNotContain(Mirror + "files/bosses.json", handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnforcesManifestAndTransferLimits(bool declared)
    {
        var manifest = declared ? _next with { Files = [_next.Files[0] with { Size = 64 * 1024 * 1024 }] } : _next;
        var handler = new DataChannelHandler(url => url.EndsWith(Manifest) ? Json(manifest) : new byte[100]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(handler));
        Assert.Equal(declared ? 1 : 2, handler.Requests.Count);
        Assert.Equal(0, _activated);
    }

    internal sealed class MirrorHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Empty(request.Headers);
            Count++;
            return Task.FromResult(respond(request.RequestUri!));
        }
    }

    internal static HttpResponseMessage Ok(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
    internal const string Package = "https://download.example/data.zip?signature=public-test";
    internal static HttpResponseMessage Offer(string version, byte[] zip, string type = "full", string url = Package) =>
        Ok(Json(new { code = 0, data = new { version_name = "v" + version, update_type = type,
            url, sha256 = Convert.ToHexString(SHA256.HashData(zip)) } }));

    private readonly string _sample = Guid.NewGuid().ToString("N") + "& +";
    private readonly string? _oldMirror = Environment.GetEnvironmentVariable(HotDataUpdateService.MirrorFeedOverrideVariable);

    private async Task<HotDataStatus> CheckMirror(MirrorHandler mirror, DataChannelHandler? anonymous = null,
        bool activate = false, bool saved = true)
    {
        using var direct = new HttpClient(mirror);
        using var http = new HttpClient(anonymous ?? new DataChannelHandler(_ => throw new InvalidOperationException()));
        var service = new HotDataUpdateService(_store, Version, http,
            () => Task.FromResult<string?>(saved ? _sample : null), direct);
        return await service.CheckAsync(_current, async (stage, manifest) =>
        {
            _activated++;
            Assert.False(File.Exists(Path.Combine(stage, "changes.json")));
            Assert.False(File.Exists(Path.Combine(stage, "mirror-files.json")));
            if (anonymous == null) Assert.Equal(manifest.DataVersion, DataManifest.Read(stage).DataVersion);
            manifest.VerifyFiles(stage, Version);
            if (!activate) return;
            var snapshot = await _store.StageAndActivate(stage, manifest, Version, r => GameDataSnapshot.LoadAsync(r));
            Assert.True(snapshot.IsHotDataActive);
            Assert.Equal(_next.DataVersion, snapshot.DataVersion);
        });
    }

    [Fact]
    public async Task MirrorIncrementalUsesSavedCdkAndActivatesOver1600ReusedFiles()
    {
        var baseline = _current.ActiveManifest!;
        byte[] changed = [.. File.ReadAllBytes(_current.RequirePath("operators.json")), 32];
        var next = _next with { Files = [.. baseline.Files.Select(f =>
            f.Path == "operators.json" ? Asset(f.Path, changed) : f)] };
        Assert.True(next.Files.Length > 1600);
        var zip = Archive(new() { [Manifest] = Json(next), ["operators.json"] = changed,
            ["changes.json"] = [1], ["mirror-files.json"] = [2] });
        var handler = new MirrorHandler(uri =>
        {
            if (uri.AbsoluteUri == Package) return Ok(zip);
            Assert.True(uri.AbsoluteUri == "https://mirrorchyan.com/api/resources/hongxue-stronghold-companion-data/latest" +
                "?channel=stable&user_agent=hongxue_stronghold_companion_desktop&current_version=v" +
                baseline.DataVersion + "&cdk=" + Uri.EscapeDataString(_sample));
            return Offer(next.DataVersion, zip, "incremental");
        });
        Assert.Equal(HotDataStatus.Staged, await CheckMirror(handler, activate: true));
        Assert.Equal(2, handler.Count);
        Assert.Equal(1, _activated);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("hash")]
    [InlineData("wrong-file")]
    public async Task BrokenMirrorIncrementRequestsFullWithoutCurrentVersion(string error)
    {
        var full = Archive(new() { [Manifest] = Json(_next), [Icon] = _icon });
        byte[] delta = error switch
        {
            "missing" => Archive(new() { [Manifest] = Json(_next) }),
            "wrong-file" => Archive(new() { [Manifest] = Json(_next), [Icon] = [0, 0, 0] }),
            _ => [0]
        };
        var step = 0;
        var handler = new MirrorHandler(uri => ++step switch
        {
            1 when uri.Query.Contains("current_version=") => Offer(_next.DataVersion, error == "hash" ? full : delta, "incremental"),
            2 when uri.AbsoluteUri == Package => Ok(delta),
            3 when !uri.Query.Contains("current_version=") && uri.Query.Contains("&cdk=") => Offer(_next.DataVersion, full),
            4 when uri.AbsoluteUri == Package => Ok(full),
            _ => throw new InvalidOperationException()
        });
        Assert.Equal(HotDataStatus.Staged, await CheckMirror(handler));
        Assert.Equal(4, handler.Count);
        Assert.Equal(1, _activated);
    }

    [Theory]
    [InlineData(false, HotDataStatus.UpToDate)]
    [InlineData(true, HotDataStatus.BadVersion)]
    public async Task MirrorVersionGateSkipsDownload(bool bad, HotDataStatus expected)
    {
        var version = bad ? _next.DataVersion : _current.ActiveManifest!.DataVersion;
        if (bad)
            File.WriteAllBytes(Path.Combine(_root.CreateSubdirectory("cache/hotdata").FullName, "bad-versions.json"),
                Json(new[] { version }));
        Environment.SetEnvironmentVariable(HotDataUpdateService.MirrorFeedOverrideVariable, Mirror + "latest");
        var handler = new MirrorHandler(uri =>
        {
            Assert.True(uri.IsLoopback);
            return Ok(Json(new { code = 0, data = new { version_name = (bad ? "V" : "v") + version } }));
        });
        Assert.Equal(expected, await CheckMirror(handler));
        Assert.Equal(1, handler.Count);
        Assert.Equal(0, _activated);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task MirrorRefreshesExpiredLinkOnce(int status)
    {
        var zip = Archive(new() { [Manifest] = Json(_next), [Icon] = _icon });
        var count = 0;
        var handler = new MirrorHandler(uri => uri.Host == "mirrorchyan.com" ? Offer(_next.DataVersion, zip)
            : ++count == 1 ? new HttpResponseMessage((HttpStatusCode)status) : Ok(zip));
        Assert.Equal(HotDataStatus.Staged, await CheckMirror(handler));
        Assert.Equal(4, handler.Count);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("slip")]
    [InlineData("absolute")]
    [InlineData("link")]
    [InlineData("oversized")]
    [InlineData("expanded")]
    [InlineData("min")]
    [InlineData("max")]
    [InlineData("schema")]
    [InlineData("extension")]
    [InlineData("userinfo")]
    [InlineData("echo")]
    public async Task MirrorRejectsUnsafeOrIncompatiblePackages(string damage)
    {
        var next = damage switch
        {
            "min" => _next with { MinAppVersion = "99.0" },
            "max" => _next with { MinAppVersion = "1.0", MaxAppVersion = "1.13.2" },
            "schema" => _next with { SchemaVersion = 2 },
            "extension" => _next with { Files = [Asset("virus.exe", _icon)] },
            _ => _next
        };
        var files = new Dictionary<string, byte[]> { [Manifest] = Json(next), [next.Files[0].Path] = _icon };
        if (damage == "slip") files["../escape.json"] = [0];
        if (damage == "absolute") files["C:/escape.json"] = [0];
        var zip = Archive(files, damage == "link");
        if (damage == "expanded")
        {
            int central = zip.AsSpan().IndexOf("PK\x01\x02"u8);
            BitConverter.GetBytes(256 * 1024 * 1024 + 1).CopyTo(zip, central + 24);
        }
        var address = damage switch
        {
            "userinfo" => "https://test@download.example/data.zip",
            "echo" => Package + "&cdk=" + Uri.EscapeDataString(_sample),
            _ => Package
        };
        var handler = new MirrorHandler(uri =>
        {
            if (uri.Host == "mirrorchyan.com") return Offer(next.DataVersion, zip, url: address);
            Assert.True(uri.AbsoluteUri == Package);
            if (damage == "hash") zip[0] ^= 1;
            var result = Ok(zip);
            if (damage == "oversized") result.Content.Headers.ContentLength = 128 * 1024 * 1024 + 1;
            return result;
        });
        var fallback = new DataChannelHandler(_ => Json(_current.ActiveManifest!));
        bool incompatible = damage is "min" or "max" or "schema";
        Assert.Equal(incompatible ? HotDataStatus.RequiresAppUpdate : HotDataStatus.UpToDate,
            await CheckMirror(handler, fallback));
        Assert.Equal(incompatible ? 0 : 1, fallback.Requests.Count);
        Assert.Equal(damage is "userinfo" or "echo" ? 1 : 2, handler.Count);
        Assert.Equal(0, _activated);
    }

    [Theory]
    [InlineData(7001)]
    [InlineData(7002)]
    [InlineData(7003)]
    [InlineData(7004)]
    [InlineData(7005)]
    [InlineData(8009)]
    [InlineData(-1)]
    [InlineData(-2)]
    [InlineData(0)]
    public async Task MirrorFailureOrMissingCdkKeepsBothAnonymousSourcesClean(int code)
    {
        Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, null);
        if (code == -2)
            Environment.SetEnvironmentVariable(HotDataUpdateService.MirrorFeedOverrideVariable, HotDataUpdateService.Raw);
        var previous = AppLogger.LogFilePath;
        AppLogger.Initialize(_root.FullName);
        try
        {
            var handler = new MirrorHandler(uri => code == -1 ? throw new HttpRequestException(uri.AbsoluteUri)
                : Ok(Json(new { code, message = _sample })));
            var anonymous = new DataChannelHandler(url => url == HotDataUpdateService.Cdn + Manifest ? null :
                url.EndsWith(Manifest) ? Json(_next) : _icon);
            Assert.Equal(HotDataStatus.Staged, await CheckMirror(handler, anonymous, saved: code != 0));
            Assert.Equal(code is 0 or -2 ? 0 : 1, handler.Count);
            Assert.Equal([HotDataUpdateService.Cdn + Manifest, HotDataUpdateService.Raw + Manifest,
                HotDataUpdateService.Raw + EncodedIcon], anonymous.Requests.ToArray());
            var log = File.ReadAllText(AppLogger.LogFilePath!);
            Assert.False(log.Contains(_sample) || log.Contains(Uri.EscapeDataString(_sample)));
            if (code != 0) Assert.Contains("[HotData]", log);
        }
        finally
        {
            typeof(AppLogger).GetField("_logFilePath", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(null, previous);
        }
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(HotDataUpdateService.MirrorFeedOverrideVariable, _oldMirror);
        UpdateService.SetCustomProxy(_proxy);
        Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, _feed);
        _root.Delete(true);
    }
}
