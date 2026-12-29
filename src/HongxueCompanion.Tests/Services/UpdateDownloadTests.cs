// Modified for ASP Assistant Arknights on 2026-11-10; see NOTICE.
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

[Collection("Update environment")]
public class UpdateDownloadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstallationDirectory_UsesManifestRootOnlyForDeclaredMainDirectory(bool organized)
    {
        var root = Directory.CreateTempSubdirectory("Hongxue-Layout-").FullName;
        try
        {
            var app = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            File.WriteAllText(Path.Combine(app, "HongxueCompanion.exe"), "test main");
            if (organized)
                File.WriteAllText(Path.Combine(root, "update-layout.json"),
                    """{"formatVersion":1,"executable":"app/HongxueCompanion.exe"}""");
            UpdateService.ResolveInstallationDirectory(app + Path.DirectorySeparatorChar)
                .Should().Be(organized ? root : app);
            var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            UpdateService.ResolveInstallationDirectory(other).Should().Be(other);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("", false, "ASPAssistant.App.exe")]
    [InlineData("win-x64", false, "ASPAssistant.App.exe")]
    [InlineData("hongxue-stronghold-companion-v99.0.0-win-x64", false, "ASPAssistant.App.exe")]
    [InlineData("", true, "ASPAssistant.App.exe")]
    [InlineData("hongxue-stronghold-companion-v99.0.0-win-x64", true, "ASPAssistant.App.exe")]
    [InlineData("", false, "app/HongxueCompanion.exe")]
    [InlineData("hongxue-stronghold-companion-v99.0.0-win-x64", false, "app/HongxueCompanion.exe")]
    [InlineData("", false, "HongxueCompanion.exe")]
    [InlineData("", false, "HongxueCompanion.exe", true)]
    public async Task LocalFeed_ChecksDownloadsVerifiesAndPreparesWithoutLaunching(string folder, bool wrongHash, string executable, bool useProxy = false)
    {
        using var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var prefix = folder.Length > 0 ? folder + "/" : "";
            foreach (var name in new[] { executable, Path.GetDirectoryName(executable) + "/data/test.json", Path.GetDirectoryName(executable) + "/runtimes/test.txt" })
            {
                await using var writer = zip.CreateEntry(prefix + name.TrimStart('/')).Open();
                if (name == executable)
                {
                    await using var program = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "HongxueCompanion.exe"));
                    await program.CopyToAsync(writer);
                }
                else await writer.WriteAsync(Encoding.UTF8.GetBytes("isolated download fixture; never executed"));
            }
            if (executable != "ASPAssistant.App.exe")
            {
                await using var writer = new StreamWriter(zip.CreateEntry(prefix + "update-layout.json").Open());
                await writer.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new { formatVersion = 1, executable }));
            }
        }
        var zipBytes = zipStream.ToArray();
        const string asset = "hongxue-stronghold-companion-v99.0.0-win-x64.zip";
        var hash = wrongHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var endpoint = $"http://{server.LocalEndpoint}/";
        var url = useProxy ? "http://127.0.0.1:1/" : endpoint;
        var release = Encoding.UTF8.GetBytes($$"""
            {"tag_name":"v99.0.0","body":"isolated test","assets":[
              {"name":"{{asset}}","browser_download_url":"{{url}}package"},
              {"name":"SHA256SUMS.txt","browser_download_url":"{{url}}checksums"}]}
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var serving = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                using var client = await server.AcceptTcpClientAsync(timeout.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var request = (await reader.ReadLineAsync(timeout.Token))!.Split(' ')[1];
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } header)
                    Assert.False(header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
                if (useProxy)
                {
                    request.Should().StartWith(url, "update checks, checksums and packages must all use the proxy");
                    request = new Uri(request).AbsolutePath;
                }
                var body = request switch
                {
                    "/" => release,
                    "/package" => zipBytes,
                    "/checksums" => Encoding.ASCII.GetBytes($"{hash}  {asset}\n"),
                    _ => throw new InvalidOperationException(request),
                };
                var contentType = request == "/" ? "application/json" : "application/octet-stream";
                // 不发送包的 Content-Length，同时覆盖未知下载长度的进度路径。
                var length = request == "/package" ? "" : $"Content-Length: {body.Length}\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\n{length}Connection: close\r\n\r\n"), timeout.Token);
                await stream.WriteAsync(body, timeout.Token);
            }
        });
        var previousProxy = UpdateService.CustomProxy;
        var previousFeed = Environment.GetEnvironmentVariable(UpdateService.FeedOverrideVariable);
        string? job = null;
        var beforeJobs = Directory.GetDirectories(Path.GetTempPath(), "ASPAssistant-Update-*").ToHashSet();
        try
        {
            Environment.SetEnvironmentVariable(UpdateService.FeedOverrideVariable, url);
            var service = new UpdateService { DownloadCacheDirectory = Path.Combine(Path.GetTempPath(), "test-download-cache") };
            if (useProxy) UpdateService.SetCustomProxy(new Uri(endpoint));
            var info = await service.CheckForUpdateAsync(timeout.Token, githubToken: Guid.NewGuid().ToString("N"));
            info.Should().NotBeNull();
            info!.DownloadSizeText.Should().Be("下载开始后确认大小");
            var transfer = new List<UpdateTransferProgress>();
            service.TransferProgressChanged += transfer.Add;
            if (wrongHash)
            {
                Func<Task> download = () => service.DownloadAndApplyUpdateAsync(info!, ct: timeout.Token);
                await download.Should().ThrowAsync<UpdateIntegrityException>();
                service.PendingScriptPath.Should().BeNull();
                service.LastError.Should().Contain("校验不通过");
            }
            else
            {
                await service.DownloadAndApplyUpdateAsync(info!, ct: timeout.Token);
                job = Path.GetDirectoryName(service.PendingScriptPath)!;
                File.Exists(service.PendingScriptPath).Should().BeTrue();
                Directory.Exists(service.PendingStagingDir).Should().BeFalse("preparation must not replace the running installation");
                var script = await File.ReadAllTextAsync(service.PendingScriptPath!);
                script.Should().Contain("$startupTimeout = 60").And.Contain("ASPA_UPDATE_STARTUP_RESULT");
                var source = Path.Combine(job, "extracted", folder);
                script.Should().Contain("$sourceDir = '" + source.Replace("'", "''") + "'");
                File.Exists(Path.Combine(source, executable)).Should().BeTrue();
                script.Should().Contain("$newExecutable = '" + executable + "'");
                File.ReadAllBytes(service.PendingScriptPath!).Take(3).Should().Equal(new byte[] { 0xef, 0xbb, 0xbf });
            }
            transfer.Should().NotBeEmpty();
            transfer.Should().OnlyContain(sample => sample.TotalBytes == 0);
            service.TransferProgress.Should().BeNull();
            await serving;
        }
        finally
        {
            UpdateService.SetCustomProxy(previousProxy);
            Environment.SetEnvironmentVariable(UpdateService.FeedOverrideVariable, previousFeed);
            timeout.Cancel();
            server.Stop();
            foreach (var directory in Directory.GetDirectories(Path.GetTempPath(), "ASPAssistant-Update-*").Except(beforeJobs))
            {
                Path.GetDirectoryName(Path.GetFullPath(directory))!.TrimEnd('\\')
                    .Should().Be(Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'));
                Directory.Delete(directory, true);
            }
        }
    }
}
