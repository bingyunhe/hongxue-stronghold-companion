using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

[Collection("Update environment")]
public sealed class GitHubTokenTests
{
    [Fact]
    public async Task EncryptsForCurrentUserAndCleansUpAfterReplacementFailureAndClear()
    {
        var root = Directory.CreateTempSubdirectory("github-setting-");
        try
        {
            var directory = new SettingsManager(root.FullName).PreferencesDirectory;
            var path = Path.Combine(root.FullName, "settings", "github.token");
            var store = new GitHubTokenStore(directory);
            Assert.Null(await store.LoadAsync());
            var value = Guid.NewGuid().ToString("N");
            await store.SaveAsync($" {value} ");
            Assert.True(store.HasSavedToken);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.DoesNotContain(value, Encoding.Latin1.GetString(bytes));
            var decoded = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            try { Assert.True(Encoding.UTF8.GetString(decoded) == value); }
            finally { CryptographicOperations.ZeroMemory(decoded); }
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = await Record.ExceptionAsync(() => store.SaveAsync(Guid.NewGuid().ToString("N")));
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
            Assert.True(await new GitHubTokenStore(directory).LoadAsync() == value);
            var replacement = Guid.NewGuid().ToString("N");
            await store.SaveAsync(replacement);
            Assert.True(await store.LoadAsync() == replacement);
            await store.SaveAsync("  ");
            Assert.False(store.HasSavedToken);
            Assert.Null(await store.LoadAsync());
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("https://API.GITHUB.COM/latest", true)]
    [InlineData("https://api.github.com.example.org/latest", false)]
    [InlineData("https://api.github.com@third.test/latest", false)]
    [InlineData("https://github.com/latest", false)]
    [InlineData("http://api.github.com/latest", false)]
    [InlineData("http://127.0.0.1/latest", false)]
    public async Task OnlyHttpsGitHubApiReceivesTheCredential(string feed, bool expected)
    {
        var previous = Environment.GetEnvironmentVariable(UpdateService.FeedOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(UpdateService.FeedOverrideVariable, feed);
            var value = Guid.NewGuid().ToString("N");
            var calls = 0;
            using var http = new HttpClient(new Handler(request =>
            {
                var auth = request.Headers.Authorization;
                if (expected && calls == 0)
                {
                    Assert.Equal("Bearer", auth?.Scheme);
                    Assert.True(auth?.Parameter == value);
                }
                else Assert.Null(auth);
                calls++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { tag_name = "v1.0.0" }) };
            }));
            var service = new UpdateService(http, new Version(1, 0, 0));
            await service.CheckForUpdateAsync(githubToken: value);
            await service.CheckForUpdateAsync();
            Assert.Equal(2, calls);
            Assert.Null(http.DefaultRequestHeaders.Authorization);
        }
        finally { Environment.SetEnvironmentVariable(UpdateService.FeedOverrideVariable, previous); }
    }

    [Fact]
    public async Task InvalidHeaderInputNeverReachesGitHubAndNextCheckCanRecover()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            if (request.RequestUri!.Host == "mirrorchyan.com") return new(HttpStatusCode.BadGateway);
            calls++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { tag_name = "v1.0.0" }) };
        }));
        var service = new UpdateService(http, new Version(1, 0, 0));
        await service.CheckForUpdateAsync(githubToken: "input\r\ninvalid");
        Assert.Equal(0, calls);
        Assert.Contains("无效", service.GitHubAccessNotice);
        await service.CheckForUpdateAsync();
        Assert.Equal(1, calls);
        Assert.Null(service.LastError);
    }

    [Theory]
    [InlineData(true, false, "无效或已过期")]
    [InlineData(false, true, "匿名访问达到速率限制")]
    [InlineData(false, false, "匿名访问达到速率限制")]
    public async Task MirrorCurrentVersionDoesNotMaskGitHubAccessErrors(bool useToken, bool limitHeader, string hint)
    {
        var value = Guid.NewGuid().ToString("N");
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "mirrorchyan.com")
            {
                Assert.Null(request.Headers.Authorization);
                return new() { Content = JsonContent.Create(new { code = 0, data = new { version_name = "v1.0.0" } }) };
            }
            Assert.Equal("api.github.com", request.RequestUri.Host);
            Assert.Equal(useToken, request.Headers.Authorization != null);
            var response = new HttpResponseMessage(useToken ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden)
            {
                Content = new StringContent(useToken ? value : limitHeader ? "" : "API rate limit exceeded")
            };
            if (limitHeader) response.Headers.Add("X-RateLimit-Remaining", "0");
            return response;
        }));
        var service = new UpdateService(http, new Version(1, 0, 0));
        Assert.Null(await service.CheckForUpdateAsync(githubToken: useToken ? value : null));
        Assert.False(service.LastError?.Contains(value));
        Assert.Contains(hint, service.LastError);
        Assert.Contains("设置 → 关于", service.LastError);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }
}
