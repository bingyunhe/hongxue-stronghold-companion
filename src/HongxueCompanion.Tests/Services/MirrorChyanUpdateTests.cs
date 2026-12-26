using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

[Collection("Update environment")]
public class MirrorChyanUpdateTests
{
    private const string Asset = "hongxue-stronghold-companion-v99.1.0-win-x64.zip";
    private const string DeltaAsset = "delta-v1.9.4-to-v99.1.0.zip";
    private const string Cdk = "example+/=&only";
    private const string Cdn = "https://cdn.test/update?expires=example";

    [Theory]
    [InlineData("v99.1.0", true)]
    [InlineData("v1.9.4", false)]
    [InlineData(null, false)]
    public async Task ChecksMirrorVersionBeforeDownloadingAndAllowsGitHubToBeAhead(string? tag, bool fromMirror)
    {
        var handler = new Feed(address => address.Host == "mirrorchyan.com"
            ? tag is null ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Mirror(tag)
            : GitHub());
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 9, 4)) { DownloadCacheDirectory = Path.Combine(Path.GetTempPath(), "test-download-cache") };
        var info = await service.CheckForUpdateAsync();
        info.Should().NotBeNull();
        info!.TagName.Should().Be("v99.1.0");
        info.FromMirrorChyan.Should().Be(fromMirror);
        var local = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"));
        info.PreviousReleases.Select(r => r.TagName).Should().Equal(local.Take(2).Select(r => r.Version));
        handler.Requests[0].Query.Should().Contain("os=win&arch=x64").And.NotContain("cdk=").And.Contain("current_version=v1.9.4");
        handler.Requests.Select(x => x.Host).Should()
            .Equal(fromMirror ? ["mirrorchyan.com"] : ["mirrorchyan.com", "api.github.com"]);
    }

    [Theory]
    [InlineData(1360000L, true, "v99.1.0", 240000L, "预计下载 1.36 MB（增量包）", 1)]
    [InlineData(null, true, "v99.1.0", null, "GitHub 完整包参考大小 211.69 MB", 2)]
    [InlineData(1360000L, false, "v99.1.0", 240000L, "预计下载 0.24 MB（增量包）", 2)]
    [InlineData(null, true, "v99.1.0", 240000L, "预计下载 0.24 MB（增量包）", 2)]
    [InlineData(null, true, "v99.2.0", 240000L, "下载开始后确认大小", 2)]
    public async Task ShowsKnownSizeOrSameVersionReferenceWithoutRequestingCdk(
        long? mirrorSize, bool hasCdk, string githubTag, long? deltaSize, string expected, int requests)
    {
        var handler = new Feed(address => address.Host == "mirrorchyan.com"
            ? Mirror("v99.1.0", type: "incremental", size: mirrorSize)
            : GitHub(githubTag, deltaSize: deltaSize));
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 9, 4));
        var info = await service.CheckForUpdateAsync(hasMirrorCdk: hasCdk);
        info!.DownloadSizeText.Should().Be(expected);
        var hasSameVersionReference = requests == 2 && githubTag == "v99.1.0";
        info.FullSize.Should().Be(hasSameVersionReference ? 211691279 : 0);
        info.Delta.Should().Be(hasSameVersionReference && deltaSize is long size
            ? new UpdateDelta(DeltaAsset, "https://github.test/delta", size) : null);
        handler.Requests.Should().HaveCount(requests);
        handler.Requests[0].Query.Should().NotContain("cdk=");
        if (requests == 2) handler.Requests[1].AbsolutePath.Should().EndWith("/tags/v99.1.0");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullRetryAfterBadGitHubDeltaNeverSelectsItAgain(bool cached)
    {
        var root = Directory.CreateTempSubdirectory("update-retry-");
        var full = Archive(new() { ["ASPAssistant.App.exe"] = "full package" });
        var hash = Convert.ToHexString(SHA256.HashData(full));
        var handler = new Feed(uri => uri.Host switch
        {
            "mirrorchyan.com" when !uri.Query.Contains("cdk=") => Mirror("v99.1.0"),
            "mirrorchyan.com" => new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { code = 7002 }) },
            "api.github.com" => GitHub(size: full.Length, deltaSize: 3, namedPaths: true),
            "github.test" when uri.AbsolutePath == "/checksum" =>
                new() { Content = new StringContent($"{hash}  {Asset}\n{new string('0', 64)}  {DeltaAsset}") },
            "github.test" when uri.AbsolutePath == "/" + DeltaAsset => new() { Content = new ByteArrayContent("bad"u8.ToArray()) },
            "github.test" when uri.AbsolutePath == "/" + Asset => new() { Content = new ByteArrayContent(full) },
            _ => throw new InvalidOperationException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 9, 4))
        {
            MainDirectory = root.CreateSubdirectory("installed").FullName,
            DownloadCacheDirectory = root.CreateSubdirectory("cache").FullName
        };
        try
        {
            var info = (await service.CheckForUpdateAsync(hasMirrorCdk: !cached, githubToken: Guid.NewGuid().ToString("N")))!;
            info.FromMirrorChyan.Should().BeTrue();
            (info.Delta is not null).Should().Be(cached);
            Func<Task> download = () => service.DownloadAndApplyUpdateAsync(info, mirrorCdk: Cdk);
            var failure = await download.Should().ThrowAsync<UpdateIntegrityException>();
            failure.Which.IsDelta.Should().BeTrue();
            service.PendingScriptPath.Should().BeNull();
            IEnumerable<string> Assets() => handler.Requests.Where(u => u.AbsolutePath.EndsWith(".zip"))
                .Select(u => Path.GetFileName(u.AbsolutePath));
            Assets().Should().Equal(DeltaAsset);
            await service.DownloadAndApplyUpdateAsync(info with { Delta = null, ForceFullPackage = true }, mirrorCdk: Cdk);
            Assets().Should().Equal(DeltaAsset, Asset);
            File.Exists(service.PendingScriptPath).Should().BeTrue();
            handler.Requests.Last(u => u.Host == "mirrorchyan.com").Query.Should().NotContain("current_version");
            handler.Requests.Count(u => u.Host == "api.github.com").Should().Be(cached ? 1 : 2);
            handler.AuthorizedRequests.Count.Should().Be(cached ? 1 : 0);
            Assert.All(handler.AuthorizedRequests, uri => Assert.Equal("api.github.com", uri.Host));
        }
        finally
        {
            if (service.PendingScriptPath is { } script) Directory.Delete(Path.GetDirectoryName(script)!, true);
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(403, "匿名访问达到速率限制")]
    [InlineData(429, "匿名访问达到速率限制")]
    [InlineData(0, "无法连接更新源")]
    [InlineData(404, "暂无相同版本的下载包")]
    [InlineData(200, "暂无相同版本的下载包")]
    public async Task UncachedFallbackReportsTheActualGitHubFailure(int status, string expected)
    {
        var handler = new Feed(uri => uri.Host switch
        {
            "mirrorchyan.com" => Mirror("v99.1.0"),
            "api.github.com" when status == 0 => throw new HttpRequestException("offline"),
            "api.github.com" when status == 200 => GitHub("v99.2.0"),
            "api.github.com" when status == 403 => new(HttpStatusCode.Forbidden) { Content = new StringContent("API rate limit exceeded") },
            "api.github.com" => new((HttpStatusCode)status),
            _ => throw new InvalidOperationException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 9, 4));
        var info = (await service.CheckForUpdateAsync(githubToken: Guid.NewGuid().ToString("N")))!;
        handler.Requests.Should().ContainSingle();
        Func<Task> download = () => service.DownloadAndApplyUpdateAsync(info);
        var error = await download.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{expected}*");
        if (status is 403 or 429 or 0) error.Which.Message.Should().NotContain("暂无相同版本");
        handler.Requests.Select(uri => uri.Host).Should().Equal("mirrorchyan.com", "api.github.com");
        handler.AuthorizedRequests.Should().BeEmpty();
        service.PendingScriptPath.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Cdk)]
    public async Task UncachedFallbackAuthenticatesOnlyTheGitHubTagRequest(string? mirrorCdk)
    {
        var token = Guid.NewGuid().ToString("N");
        var tagUrl = new Uri("https://api.github.com/repos/bingyunhe/hongxue-stronghold-companion/releases/tags/v99.1.0");
        var full = Archive(new() { ["ASPAssistant.App.exe"] = "full package" });
        var hash = Convert.ToHexString(SHA256.HashData(full));
        var handler = new Feed((uri, auth) => uri.Host switch
        {
            "mirrorchyan.com" when uri.Query.Contains("cdk=") =>
                new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { code = 7002 }) },
            "mirrorchyan.com" => Mirror("v99.1.0"),
            "api.github.com" when uri == tagUrl && auth is null =>
                new(HttpStatusCode.Forbidden) { Content = new StringContent("API rate limit exceeded") },
            "api.github.com" when uri == tagUrl && auth?.Scheme == "Bearer" && auth.Parameter == token =>
                GitHub(size: full.Length),
            "github.test" when uri.AbsolutePath == "/checksum" => new() { Content = new StringContent($"{hash}  {Asset}") },
            "github.test" when uri.AbsolutePath == "/package" => new() { Content = new ByteArrayContent(full) },
            _ => throw new InvalidOperationException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var root = Directory.CreateTempSubdirectory("update-fallback-");
        var service = new UpdateService(http, new Version(1, 9, 4))
        {
            MainDirectory = root.CreateSubdirectory("installed").FullName,
            DownloadCacheDirectory = root.CreateSubdirectory("cache").FullName
        };
        try
        {
            var info = (await service.CheckForUpdateAsync(hasMirrorCdk: mirrorCdk is not null))!;
            info.FromMirrorChyan.Should().BeTrue();
            info.GitHubFallback.Should().BeNull();
            if (mirrorCdk is null) service.LastError.Should().Contain("匿名访问达到速率限制");

            await service.DownloadAndApplyUpdateAsync(info, mirrorCdk: mirrorCdk, githubToken: token);

            File.Exists(service.PendingScriptPath).Should().BeTrue();
            handler.AuthorizedRequests.Should().Equal(tagUrl);
            handler.Requests.Where(uri => uri.Host == "github.test").Select(uri => uri.AbsolutePath)
                .Should().Equal("/checksum", "/package");
            service.LastError.Should().BeNull();
        }
        finally
        {
            if (service.PendingScriptPath is { } script) Directory.Delete(Path.GetDirectoryName(script)!, true);
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(401, false, "GitHub Token 无效或已过期")]
    [InlineData(403, true, "认证访问达到速率限制")]
    [InlineData(403, false, "认证访问达到速率限制")]
    [InlineData(429, false, "认证访问达到速率限制")]
    public async Task UncachedFallbackReportsAuthenticatedGitHubErrors(int status, bool limitHeader, string expected)
    {
        var token = Guid.NewGuid().ToString("N");
        var handler = new Feed((uri, auth) =>
        {
            if (uri.Host == "mirrorchyan.com") return Mirror("v99.1.0");
            Assert.Equal("api.github.com", uri.Host);
            Assert.EndsWith("/releases/tags/v99.1.0", uri.AbsolutePath);
            Assert.Equal("Bearer", auth?.Scheme);
            Assert.True(auth?.Parameter == token);
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (limitHeader) response.Headers.Add("X-RateLimit-Remaining", "0");
            else if (status == 403) response.Content = new StringContent("API rate limit exceeded");
            return response;
        });
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 9, 4));
        var info = (await service.CheckForUpdateAsync())!;
        info.GitHubFallback.Should().BeNull();
        Func<Task> download = () => service.DownloadAndApplyUpdateAsync(info, githubToken: token);
        var error = await download.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{expected}*");
        error.Which.Message.Should().NotContain("暂无相同版本的下载包");
        service.GitHubAccessNotice.Should().Contain(expected);
        handler.AuthorizedRequests.Should().ContainSingle().Which.Host.Should().Be("api.github.com");
        service.PendingScriptPath.Should().BeNull();
    }

    [Theory]
    [InlineData("missing-cdk", "valid")]
    [InlineData("invalid-cdk", "valid")]
    [InlineData("github", "valid")]
    [InlineData("missing-cdk", "modified")]
    [InlineData("github", "missing")]
    [InlineData("github", "broken-full")]
    [InlineData("github", "interrupted-full")]
    public async Task GitHubDeltaPreparesUpdateOrFallsBackToFullPackage(string route, string scenario)
    {
        var root = Directory.CreateTempSubdirectory("github-delta-");
        var installed = root.CreateSubdirectory("installed").FullName;
        const string executable = "ASPAssistant.App.exe";
        const string fallbackStatus = "增量包无法还原，正在重新下载完整包";
        var baseFile = Path.Combine(installed, executable);
        string? pending = null;
        try
        {
            var baseContents = scenario == "valid" ? "base program" : scenario == "modified" ? "edited program" : null;
            if (baseContents is not null) File.WriteAllText(baseFile, baseContents);
            string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
            const string targetContents = "target program";
            var delta = Archive(new()
            {
                ["plan.json"] = JsonSerializer.Serialize(new
                {
                    Format = 1, Base = "1.9.4", Target = "99.1.0",
                    Old = new Dictionary<string, string> { [executable] = Digest(Encoding.UTF8.GetBytes("base program")) },
                    Files = new Dictionary<string, object>
                    {
                        [executable] = new { Mode = "file", Hash = Digest(Encoding.UTF8.GetBytes(targetContents)) }
                    }
                }),
                ["payload/" + executable] = targetContents
            });
            var full = Archive(new()
            {
                [scenario == "broken-full" ? "unexpected.exe" : executable] = targetContents,
                ["data/full-package.txt"] = new string('x', 1024)
            }, CompressionLevel.NoCompression);
            var fullInterrupted = false;
            var handler = new Feed(address => address.Host switch
            {
                "mirrorchyan.com" when route == "github" => new(HttpStatusCode.BadGateway),
                "mirrorchyan.com" when address.Query.Contains("cdk=") =>
                    new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { code = 7002 }) },
                "mirrorchyan.com" => Mirror("v99.1.0"),
                "api.github.com" => GitHub(size: full.Length, deltaSize: delta.Length),
                "github.test" when address.AbsolutePath == "/checksum" =>
                    new() { Content = new StringContent($"{Digest(full)}  {Asset}\n{Digest(delta)}  {DeltaAsset}") },
                "github.test" when address.AbsolutePath == "/delta" => new() { Content = new ByteArrayContent(delta) },
                "github.test" when address.AbsolutePath == "/package" => FullPackage(),
                _ => throw new InvalidOperationException("Unexpected test endpoint")
            });
            HttpResponseMessage FullPackage()
            {
                if (scenario != "interrupted-full" || fullInterrupted) return new() { Content = new ByteArrayContent(full) };
                fullInterrupted = true;
                return new(HttpStatusCode.ServiceUnavailable);
            }
            using var http = new HttpClient(handler);
            var service = new UpdateService(http, new Version(1, 9, 4))
            {
                MainDirectory = installed, DownloadCacheDirectory = root.CreateSubdirectory("cache").FullName
            };
            var info = (await service.CheckForUpdateAsync(hasMirrorCdk: route == "invalid-cdk",
                githubToken: Guid.NewGuid().ToString("N")))!;
            var authenticatedChecks = handler.AuthorizedRequests.Count;
            Assert.Equal(route == "invalid-cdk" ? 0 : 1, authenticatedChecks);
            Assert.All(handler.AuthorizedRequests, uri => Assert.Equal("api.github.com", uri.Host));
            info.FromMirrorChyan.Should().Be(route != "github");
            var statuses = new List<string>();
            service.TransferStatusChanged += statuses.Add;
            Func<Task> download = () => service.DownloadAndApplyUpdateAsync(info, mirrorCdk: route == "invalid-cdk" ? Cdk : null);
            if (scenario == "broken-full")
            {
                await download.Should().ThrowAsync<InvalidDataException>().WithMessage($"*{executable}");
                service.PendingScriptPath.Should().BeNull();
            }
            else
            {
                await download();
                pending = Path.GetDirectoryName(service.PendingScriptPath!)!;
                File.ReadAllText(Path.Combine(pending, "extracted", executable)).Should().Be(targetContents);
                File.Exists(Path.Combine(pending, "extracted", "data", "full-package.txt")).Should().Be(scenario != "valid");
            }
            File.Exists(baseFile).Should().Be(baseContents is not null);
            if (baseContents is not null) File.ReadAllText(baseFile).Should().Be(baseContents);
            handler.Requests.Where(u => u.AbsolutePath == "/delta").Should().ContainSingle();
            Assert.Equal(authenticatedChecks, handler.AuthorizedRequests.Count);
            handler.Requests.Count(u => u.AbsolutePath == "/package").Should()
                .Be(scenario switch { "valid" => 0, "interrupted-full" => 2, _ => 1 });
            statuses.Count(s => s == fallbackStatus).Should().Be(scenario == "valid" ? 0 : 1);
        }
        finally
        {
            if (pending is not null) Directory.Delete(pending, true);
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("mirror")]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("expired-link")]
    [InlineData("changed-version")]
    [InlineData("bad-hash")]
    public async Task DownloadsOnlyTheSelectedVersionAndChecksTheChosenSourcesHash(string scenario)
    {
        using var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var program = new StreamWriter(zip.CreateEntry("ASPAssistant.App.exe").Open());
            program.Write("update fixture, never executed");
        }
        var bytes = zipStream.ToArray();
        var validHash = Convert.ToHexString(SHA256.HashData(bytes));
        var handler = new Feed(address => address.Host switch
        {
            "mirrorchyan.com" when address.Query.Contains("cdk=") => scenario switch
            {
                "invalid" => new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { code = 7002, msg = Cdk }) },
                "changed-version" => Mirror("v99.2.0", Cdn, validHash),
                "bad-hash" => Mirror("v99.1.0", Cdn, new string('0', 64)),
                _ => Mirror("v99.1.0", Cdn, validHash),
            },
            "mirrorchyan.com" => Mirror("v99.1.0"),
            "cdn.test" when scenario == "expired-link" => new(HttpStatusCode.Forbidden),
            "cdn.test" => new() { Content = new ByteArrayContent(bytes) },
            "api.github.com" when address.AbsolutePath.EndsWith("/tags/v99.1.0", StringComparison.Ordinal) => GitHub(size: bytes.Length),
            "github.test" when address.AbsolutePath == "/checksum" => new() { Content = new StringContent($"{validHash}  {Asset}") },
            "github.test" => new() { Content = new ByteArrayContent(bytes) },
            _ => throw new InvalidOperationException("Unexpected test endpoint"),
        });
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 9, 4)) { DownloadCacheDirectory = Path.Combine(Path.GetTempPath(), "test-download-cache") };
        var details = (await service.CheckForUpdateAsync())!;
        handler.Requests.Should().ContainSingle("displaying the update must not ask for a signed URL");
        var before = Directory.GetDirectories(Path.GetTempPath(), "ASPAssistant-Update-*").ToHashSet();
        try
        {
            if (scenario == "bad-hash")
            {
                Func<Task> download = () => service.DownloadAndApplyUpdateAsync(details, mirrorCdk: Cdk);
                await download.Should().ThrowAsync<UpdateIntegrityException>();
                service.PendingScriptPath.Should().BeNull();
                handler.Requests.Select(x => x.Host).Should().Equal("mirrorchyan.com", "mirrorchyan.com", "cdn.test");
                return;
            }

            await service.DownloadAndApplyUpdateAsync(details, mirrorCdk: scenario == "missing" ? null : Cdk);
            service.PendingScriptPath.Should().NotBeNull();
            Directory.Exists(service.PendingStagingDir).Should().BeFalse();
            var hosts = handler.Requests.Select(x => x.Host);
            if (scenario == "mirror")
            {
                hosts.Should().Equal("mirrorchyan.com", "mirrorchyan.com", "cdn.test");
                service.DownloadNotice.Should().BeNull();
            }
            else
            {
                hosts.Where(h => h is "api.github.com" or "github.test").Should()
                    .Equal("api.github.com", "github.test", "github.test");
                service.DownloadNotice.Should().NotContain(Cdk).And.NotContain(Cdn);
                if (scenario == "invalid") service.DownloadNotice.Should().Contain("无效");
                if (scenario == "expired-link") service.DownloadNotice.Should().Contain("链接已过期");
            }
            if (scenario != "missing")
                handler.Requests[1].Query.Should().Contain("cdk=" + Uri.EscapeDataString(Cdk)).And.Contain("current_version=v1.9.4");
            else
                handler.Requests.Should().NotContain(x => x.Query.Contains("cdk="));
        }
        finally
        {
            foreach (var directory in Directory.GetDirectories(Path.GetTempPath(), "ASPAssistant-Update-*").Except(before))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("changed-base")]
    [InlineData("missing-base")]
    [InlineData("bad-hash")]
    [InlineData("missing-payload")]
    [InlineData("wrong-version")]
    [InlineData("unsafe-deletion")]
    [InlineData("missing-cdn")]
    [InlineData("github-full")]
    public async Task MirrorIncrementalPreparesExactTargetOrFetchesSameTagFullPackage(string scenario)
    {
        var root = Directory.CreateTempSubdirectory("mirror-incremental-");
        var installed = root.CreateSubdirectory("installed").FullName;
        string? pending = null;
        try
        {
            File.WriteAllText(Path.Combine(installed, "obsolete"), "old");
            Directory.CreateDirectory(Path.Combine(installed, "old-dir"));
            File.WriteAllText(Path.Combine(installed, "old-dir", "old.txt"), "old");
            if (scenario != "missing-base")
                File.WriteAllText(Path.Combine(installed, "same"), scenario == "changed-base" ? "edited" : "unchanged");
            var personal = Path.Combine(root.FullName, "lineups.json");
            File.WriteAllText(personal, "my lineups");
            var files = new Dictionary<string, string>
            {
                ["ASPAssistant.App.exe"] = "target program", ["same"] = "unchanged", ["new-dir/add"] = "added"
            };
            string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
            string inventory = JsonSerializer.Serialize(new
            {
                Version = scenario is "wrong-version" or "github-full" ? "v99.2.0" : "v99.1.0",
                Files = files.ToDictionary(e => e.Key, e => Digest(Encoding.UTF8.GetBytes(e.Value))),
                Directories = Array.Empty<string>()
            });
            var patchFiles = new Dictionary<string, string>(files);
            patchFiles.Remove("same");
            if (scenario == "missing-payload") patchFiles.Remove("new-dir/add");
            patchFiles["mirror-files.json"] = inventory;
            patchFiles["changes.json"] = JsonSerializer.Serialize(new
            {
                added = new[] { "new-dir/add" }, modified = new[] { "ASPAssistant.App.exe", "mirror-files.json" },
                deleted = new[] { scenario == "unsafe-deletion" ? "../lineups.json" : "obsolete", "old-dir/old.txt" },
                added_dir = new[] { "new-dir" }, deleted_dir = new[] { "old-dir" }
            });
            var patch = Archive(patchFiles);
            var full = Archive(files);
            var handler = new Feed(address => address.Host switch
            {
                "mirrorchyan.com" when !address.Query.Contains("cdk=") => Mirror("v99.1.0"),
                "mirrorchyan.com" when address.Query.Contains("current_version=v1.9.4") =>
                    Mirror("v99.1.0", "https://cdn.test/patch", scenario == "bad-hash" ? new string('0', 64) : Digest(patch), "incremental"),
                "mirrorchyan.com" when scenario == "github-full" => Mirror("v99.1.0"),
                "mirrorchyan.com" when !address.Query.Contains("current_version") =>
                    Mirror("v99.1.0", "https://cdn.test/full", Digest(full)),
                "cdn.test" when address.AbsolutePath == "/patch" && scenario == "missing-cdn" => new(HttpStatusCode.NotFound),
                "cdn.test" => new() { Content = new ByteArrayContent(address.AbsolutePath == "/patch" ? patch : full) },
                "api.github.com" when address.AbsolutePath.EndsWith("/tags/v99.1.0", StringComparison.Ordinal) =>
                    GitHub(size: full.Length, deltaSize: full.Length - 1),
                "github.test" when address.AbsolutePath == "/checksum" => new() { Content = new StringContent($"{Digest(full)}  {Asset}") },
                "github.test" when address.AbsolutePath == "/package" => new() { Content = new ByteArrayContent(full) },
                _ => throw new InvalidOperationException("Unexpected endpoint")
            });
            using var http = new HttpClient(handler);
            var service = new UpdateService(http, new Version(1, 9, 4, 0))
            {
                MainDirectory = installed, DownloadCacheDirectory = root.CreateSubdirectory("cache").FullName
            };
            var info = (await service.CheckForUpdateAsync())!;
            await service.DownloadAndApplyUpdateAsync(info, mirrorCdk: Cdk);
            pending = Path.GetDirectoryName(service.PendingScriptPath!)!;
            var output = Path.Combine(pending, "extracted");
            foreach (var (name, data) in files)
                File.ReadAllText(Path.Combine(output, name)).Should().Be(data);
            File.Exists(Path.Combine(output, "obsolete")).Should().BeFalse();
            Directory.Exists(Path.Combine(output, "old-dir")).Should().BeFalse();
            handler.Requests.Where(u => u.AbsolutePath is "/full" or "/package").Select(u => u.AbsolutePath)
                .Should().Equal(scenario switch { "valid" => [], "github-full" => ["/package"], _ => ["/full"] });
            File.ReadAllText(Path.Combine(installed, "obsolete")).Should().Be("old");
            File.ReadAllText(personal).Should().Be("my lineups");
        }
        finally
        {
            if (pending is not null) Directory.Delete(pending, true);
            root.Delete(true);
        }
    }

    [Fact]
    public async Task CdkIsEncryptedAndExcludedFromTheConfigurationArchive()
    {
        var directory = Directory.CreateTempSubdirectory("mirror-settings-").FullName;
        try
        {
            var settings = new SettingsManager(directory);
            var store = new MirrorChyanCdkStore(settings.PreferencesDirectory);
            (await store.LoadAsync()).Should().BeNull();
            await store.SaveAsync($" {Cdk} ");
            (await new MirrorChyanCdkStore(settings.PreferencesDirectory).LoadAsync()).Should().Be(Cdk);
            Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(directory, "settings", "mirrorchyan.cdk"))).Should().NotContain(Cdk);
            var archive = Path.Combine(directory, "settings.zip");
            ConfigurationArchive.Export(directory, archive, ConfigurationScope.Full);
            using var zip = ZipFile.OpenRead(archive);
            zip.Entries.Should().NotContain(x => x.FullName.Contains("mirrorchyan.cdk", StringComparison.OrdinalIgnoreCase));
            await store.SaveAsync("");
            store.HasSavedCdk.Should().BeFalse();
            (await store.LoadAsync()).Should().BeNull();
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GitHubListUsesOneRequestAndFillsOnlyMissingStableHistory(bool fullHistory)
    {
        object[] list =
        [
            new { tag_name = "v1.15.0", draft = true },
            new { tag_name = "v1.14.0", prerelease = true },
            new { tag_name = "v1.13.1", body = "最新", assets = new[] { new { name = "test-win-x64.zip", browser_download_url = "https://example.test/package" } } },
            new { tag_name = "v1.13.0", body = "线上说明", published_at = "2026-12-25T06:00:00Z" },
            new { tag_name = "v1.12.9", body = fullHistory ? "前两版" : "" }
        ];
        var handler = new Feed(uri => uri.Host == "mirrorchyan.com" ? new(HttpStatusCode.BadGateway)
            : new() { Content = JsonContent.Create(list) });
        using var http = new HttpClient(handler);
        var info = (await new UpdateService(http, new Version(1, 9, 4)).CheckForUpdateAsync())!;
        Assert.EndsWith("/releases?per_page=5", Assert.Single(handler.Requests, r => r.Host == "api.github.com").PathAndQuery);
        Assert.Equal("v1.13.1", info.TagName);
        Assert.Equal(2, info.PreviousReleases.Count);
        Assert.Equal(new PreviousRelease("v1.13.0", DateOnly.FromDateTime(DateTimeOffset.Parse("2026-12-25T06:00:00Z").LocalDateTime), "线上说明"),
            info.PreviousReleases[0]);
        var older = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"))
            .First(r => UpdateService.TryParseVersion(r.Version) < new Version(1, 13, 0));
        Assert.Equal(fullHistory ? "前两版" : older.Content, info.PreviousReleases[1].ReleaseNotes);
    }

    private static HttpResponseMessage Mirror(string tag, string? address = null, string? hash = null, string type = "full",
        long? size = 211691279) =>
        new() { Content = JsonContent.Create(new { code = 0, data = new { version_name = tag, update_type = type, release_note = "测试", url = address, sha256 = hash, filesize = address is null ? size : null } }) };

    private static byte[] Archive(Dictionary<string, string> contents, CompressionLevel compression = CompressionLevel.Optimal)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            foreach (var (name, data) in contents)
            {
                using var entry = zip.CreateEntry(name, compression).Open();
                entry.Write(Encoding.UTF8.GetBytes(data));
            }
        return buffer.ToArray();
    }

    private static HttpResponseMessage GitHub(string tag = "v99.1.0", long size = 211691279, long? deltaSize = null, bool namedPaths = false)
    {
        var assets = new[]
        {
            new { name = Asset, browser_download_url = "https://github.test/" + (namedPaths ? Asset : "package"), size },
            new { name = "SHA256SUMS.txt", browser_download_url = "https://github.test/checksum", size = 500L },
        }.ToList();
        if (deltaSize is long patchSize)
            assets.Add(new { name = DeltaAsset, browser_download_url = "https://github.test/" + (namedPaths ? DeltaAsset : "delta"), size = patchSize });
        return new() { Content = JsonContent.Create(new { tag_name = tag, body = "GitHub", assets }) };
    }

    private sealed class Feed(Func<Uri, AuthenticationHeaderValue?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Feed(Func<Uri, HttpResponseMessage> respond) : this((uri, _) => respond(uri)) { }

        public List<Uri> Requests { get; } = [];
        public List<Uri> AuthorizedRequests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (request.Headers.Authorization is not null) AuthorizedRequests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!, request.Headers.Authorization));
        }
    }
}
