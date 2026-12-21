using System.Net.Http;

namespace HongxueCompanion.Core.Services;

internal static class SystemProxyHttpClient
{
    internal static HttpClient Create(TimeSpan timeout, string userAgent, Func<Uri?>? readCustomProxy = null)
    {
        var client = new HttpClient(CreateHandler(
            new DynamicSystemProxy(DynamicSystemProxy.ReadWindowsSettings, Environment.GetEnvironmentVariable, readCustomProxy)))
        {
            Timeout = timeout
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }

    internal static SocketsHttpHandler CreateHandler(DynamicSystemProxy proxy) => new()
    {
        // The handler chooses a pool by route on every request. Retire idle pools for old proxy endpoints promptly.
        Proxy = proxy,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30)
    };
}
