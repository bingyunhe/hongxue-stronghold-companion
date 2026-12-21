using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

[Collection("Update environment")]
public sealed class DynamicSystemProxyTests
{
    [Theory]
    [InlineData(" 127.0.0.1:7890 ", "http://127.0.0.1:7890/")]
    [InlineData("http://localhost:7890", "http://localhost:7890/")]
    [InlineData("socks5://127.0.0.1:7891", "socks5://127.0.0.1:7891/")]
    public void OverrideIsLiveAndIsolatedFromDefaultClients(string input, string expected)
    {
        var target = new Uri("https://public.example");
        WindowsProxySettings Windows() => new("127.0.0.1:8000", null);
        string? EnvironmentProxy(string name) => name == "HTTPS_PROXY" ? "127.0.0.1:8001" : null;
        var windows = new DynamicSystemProxy(Windows, _ => null, () => UpdateService.CustomProxy);
        var environment = new DynamicSystemProxy(Windows, EnvironmentProxy, () => UpdateService.CustomProxy);
        var bypass = new DynamicSystemProxy(Windows, key => key == "NO_PROXY" ? "*" : null, () => UpdateService.CustomProxy);
        var sharing = new DynamicSystemProxy(Windows, EnvironmentProxy);
        var original = UpdateService.CustomProxy;
        try
        {
            Assert.True(DynamicSystemProxy.TryParseProxy(input, out var proxy));
            UpdateService.SetCustomProxy(proxy);
            Assert.Equal(expected, windows.GetProxy(target)?.AbsoluteUri);
            Assert.Equal(expected, environment.GetProxy(target)?.AbsoluteUri);
            Assert.False(bypass.IsBypassed(target));
            Assert.Equal("http://127.0.0.1:8001/", sharing.GetProxy(target)?.AbsoluteUri);

            UpdateService.SetCustomProxy(null);
            Assert.Equal("http://127.0.0.1:8000/", windows.GetProxy(target)?.AbsoluteUri);
            Assert.Equal("http://127.0.0.1:8001/", environment.GetProxy(target)?.AbsoluteUri);
            Assert.True(bypass.IsBypassed(target));
        }
        finally { UpdateService.SetCustomProxy(original); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("http://")]
    [InlineData("not a host")]
    [InlineData("ftp://127.0.0.1:1080")]
    [InlineData("socks5://127.0.0.1:65536")]
    public void RejectsInvalidProxyAddresses(string? input)
    {
        Assert.False(DynamicSystemProxy.TryParseProxy(input, out var proxy));
        Assert.Null(proxy);
    }

    [Theory]
    [InlineData("http://public.example", "http://127.0.0.1:7897/")]
    [InlineData("https://public.example", "http://127.0.0.1:7898/")]
    [InlineData("http://intranet", null)]
    [InlineData("https://one.internal.example", null)]
    [InlineData("http://192.168.1.20", null)]
    [InlineData("https://notinternal.example", "http://127.0.0.1:7898/")]
    public void SelectsWindowsProxyBySchemeAndBypassList(string address, string? expected)
    {
        var proxy = new DynamicSystemProxy(
            () => new(" HTTP = 127.0.0.1:7897 ; https=127.0.0.1:7898 ", "<LOCAL>;*.internal.example;192.168.*"),
            _ => null);
        var target = new Uri(address);

        Assert.Equal(expected, proxy.GetProxy(target)?.AbsoluteUri);
        Assert.Equal(expected is null, proxy.IsBypassed(target));
    }

    [Fact]
    public void DoesNotApplyAnHttpOnlyWindowsProxyToHttps()
    {
        var proxy = new DynamicSystemProxy(() => new("http=127.0.0.1:7897", null), _ => null);

        Assert.True(proxy.IsBypassed(new Uri("https://public.example")));
    }

    [Theory]
    [InlineData("http://windows-bypass.example", "http://127.0.0.1:8123/")]
    [InlineData("https://windows-bypass.example", "http://127.0.0.1:8124/")]
    [InlineData("https://fallback.example", "http://127.0.0.1:8125/")]
    [InlineData("http://direct.example", null)]
    [InlineData("https://one.local.example", null)]
    [InlineData("https://local.example", null)]
    [InlineData("http://notlocal.example", "http://127.0.0.1:8123/")]
    public void EnvironmentProxyAndBypassTakePrecedence(string address, string? expected)
    {
        var proxy = new DynamicSystemProxy(
            () => throw new InvalidOperationException("An explicit environment rule already applies."),
            name => name switch
            {
                "HTTP_PROXY" => "127.0.0.1:8123",
                "HTTPS_PROXY" when !address.Contains("fallback") => "http://127.0.0.1:8124",
                "ALL_PROXY" => "127.0.0.1:8125",
                "NO_PROXY" => " direct.example, .local.example ",
                _ => null
            });
        var target = new Uri(address);

        Assert.Equal(expected, proxy.GetProxy(target)?.AbsoluteUri);
        Assert.Equal(expected is null, proxy.IsBypassed(target));
    }

    [Theory]
    [InlineData("one.local.example", ".local.example")]
    [InlineData("public.example", "*")]
    public void EnvironmentBypassAlsoOverridesWindowsFallback(string host, string noProxy)
    {
        var proxy = new DynamicSystemProxy(() => new("127.0.0.1:7897", null),
            name => name == "NO_PROXY" ? noProxy : null);

        Assert.True(proxy.IsBypassed(new Uri($"https://{host}")));
    }

    [Fact]
    public async Task SharedHandlerSwitchesFromLiveProxyConnectionToDirectAndAnotherPort()
    {
        using var origin = StartEndpoint();
        using var firstProxy = StartEndpoint();
        using var nextProxy = StartEndpoint();
        var settings = new WindowsProxySettings(firstProxy.LocalEndpoint.ToString(), null);
        using var client = new HttpClient(SystemProxyHttpClient.CreateHandler(new DynamicSystemProxy(() => settings, _ => null)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var target = new Uri($"http://{origin.LocalEndpoint}/check");

        using var firstConnection = await FetchAsync(firstProxy, "first-proxy", target.ToString());
        firstProxy.Stop();
        settings = default;
        using var directConnection = await FetchAsync(origin, "direct", target.PathAndQuery);
        settings = new WindowsProxySettings(nextProxy.LocalEndpoint.ToString(), null);
        using var nextConnection = await FetchAsync(nextProxy, "next-proxy", target.ToString());

        async Task<TcpClient> FetchAsync(TcpListener endpoint, string body, string requestPath)
        {
            var pending = client.GetStringAsync(target, token);
            var connection = await endpoint.AcceptTcpClientAsync(token);
            var stream = connection.GetStream();
            using var request = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.Equal($"GET {requestPath} HTTP/1.1", await request.ReadLineAsync(token));
            while (await request.ReadLineAsync(token) is { Length: > 0 }) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n\r\n{body}"), token);
            Assert.Equal(body, await pending);
            return connection;
        }
    }

    private static TcpListener StartEndpoint()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }
}
