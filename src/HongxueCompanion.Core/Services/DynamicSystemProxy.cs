using System.IO.Enumeration;
using System.Net;
using Microsoft.Win32;

namespace HongxueCompanion.Core.Services;

internal readonly record struct WindowsProxySettings(string? Server, string? Bypass);

internal sealed class DynamicSystemProxy(
    Func<WindowsProxySettings> readWindows,
    Func<string, string?> readEnvironment,
    Func<Uri?>? readCustomProxy = null) : IWebProxy
{
    private readonly Uri? _httpProxy = ParseProxy(readEnvironment("HTTP_PROXY"));
    private readonly Uri? _httpsProxy = ParseProxy(readEnvironment("HTTPS_PROXY"));
    private readonly Uri? _allProxy = ParseProxy(readEnvironment("ALL_PROXY"));
    private readonly string[] _noProxy = SplitList(readEnvironment("NO_PROXY"), ',');

    public ICredentials? Credentials { get; set; } = new ProxyCredentials();

    public bool IsBypassed(Uri destination) => GetProxy(destination) is null;

    public Uri? GetProxy(Uri destination)
    {
        var custom = readCustomProxy?.Invoke();
        if (custom is not null) return custom;

        var host = destination.IdnHost;
        foreach (var entry in _noProxy)
        {
            var domain = entry.TrimStart('.');
            if (entry == "*" ||
                host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                (entry.StartsWith('.') && host.EndsWith(entry, StringComparison.OrdinalIgnoreCase)))
                return null;
        }

        var explicitProxy = (destination.Scheme == Uri.UriSchemeHttps ? _httpsProxy : _httpProxy) ?? _allProxy;
        if (explicitProxy is not null) return explicitProxy;

        var settings = readWindows();
        if (string.IsNullOrWhiteSpace(settings.Server)) return null;

        foreach (var entry in SplitList(settings.Bypass, ';'))
        {
            if (entry.Equals("<local>", StringComparison.OrdinalIgnoreCase)
                ? destination.HostNameType == UriHostNameType.Dns && !host.Contains('.')
                : FileSystemName.MatchesSimpleExpression(entry, host))
                return null;
        }

        if (!settings.Server.Contains('=')) return ParseProxy(settings.Server);

        foreach (var entry in SplitList(settings.Server, ';'))
        {
            var separator = entry.IndexOf('=');
            if (separator >= 0 && entry[..separator].Trim().Equals(destination.Scheme, StringComparison.OrdinalIgnoreCase))
                return ParseProxy(entry[(separator + 1)..]);
        }
        return null;
    }

    internal static WindowsProxySettings ReadWindowsSettings()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        return key?.GetValue("ProxyEnable") is 1
            ? new(key.GetValue("ProxyServer") as string, key.GetValue("ProxyOverride") as string)
            : default;
    }

    private static string[] SplitList(string? value, char separator)
        => value?.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    internal static bool TryParseProxy(string? value, out Uri? proxy)
    {
        proxy = ParseProxy(value);
        return proxy is not null;
    }

    private static Uri? ParseProxy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (!value.Contains("://", StringComparison.Ordinal)) value = "http://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var proxy) && proxy.Host.Length > 0 &&
               proxy.Scheme is "http" or "https" or "socks4" or "socks4a" or "socks5" ? proxy : null;
    }

    private sealed class ProxyCredentials : ICredentials
    {
        public NetworkCredential? GetCredential(Uri uri, string authType)
        {
            if (uri.UserInfo.Length == 0) return null;
            var parts = uri.UserInfo.Split(':', 2);
            return new NetworkCredential(Uri.UnescapeDataString(parts[0]),
                parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "");
        }
    }
}
