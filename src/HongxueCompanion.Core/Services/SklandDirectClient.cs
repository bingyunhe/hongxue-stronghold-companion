using System.Globalization;
using System.Net;
using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HongxueCompanion.Core.Services;

public sealed record SklandRole(string Uid, string Nickname, string Server, bool IsDefault, string ChannelMasterId = "")
{
    [JsonIgnore]
    public string EffectiveChannelMasterId => !string.IsNullOrEmpty(ChannelMasterId) ? ChannelMasterId
        : Server.Contains("B服", StringComparison.OrdinalIgnoreCase) || Server.Contains("bilibili", StringComparison.OrdinalIgnoreCase) ? "2" : "1";
    [JsonIgnore]
    public string SkGameRole => $"1_{Uid}_{EffectiveChannelMasterId}";
    public string Label => $"{Nickname} · {Server}" + (IsDefault ? "（默认）" : "");
    public override string ToString() => Label;
}

public enum SklandScanState { Waiting, Scanned, Expired, Authorized }

public sealed class SklandGuideRejectedException(HttpStatusCode status)
    : Exception($"森空岛拒绝了攻略参数（HTTP {(int)status}），请检查阵容和攻略内容后再提交。");

public sealed class SklandDirectClient
{
    private const string Account = "https://as.hypergryph.com";
    private const string Skland = "https://zonai.skland.com";
    private const string AppCode = "4ca99fa6b56cc2ba";
    private const string Garrison = "/api/ms/game/arknights/garrison/";
    private const string Platform = "3", Device = "", Version = "1.0.0";
    private const string InvalidLogin = "森空岛登录已失效，请在角色管理中重新登录。";
    private const string InvalidData = "无法识别森空岛返回的数据，请稍后再试。";
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15) };
    private const string Guide = Skland + "/web/v1/game/garrison/guide/";
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };
    private readonly ConcurrentDictionary<string, (SigningSession Session, DateTimeOffset CachedAt)> signingCache = new();
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private int cacheRevision;
    private readonly HttpClient http;

    public SklandDirectClient() : this(Shared) { }
    internal SklandDirectClient(HttpClient client) => http = client;

    public static string CleanCred(string input)
    {
        var value = input.Split(',', 2)[0].Trim().Trim('"', '\'').Trim();
        if (value.Length == 0 || value.Any(c => c is < '!' or > '~' or '"' or '\''))
            throw new InvalidDataException("请粘贴有效的森空岛 Cred。");
        return value;
    }

    public async Task<string> BeginScanAsync(CancellationToken ct)
    {
        var response = await SendAsync(Account + "/general/v1/gen_scan/login", ct, new { appCode = AppCode });
        return Required(response.Data, "scanId");
    }

    public async Task<(SklandScanState State, string? Cred)> PollAsync(string scanId, CancellationToken ct)
    {
        var scan = await SendAsync(Account + "/general/v1/scan_status?scanId=" + Uri.EscapeDataString(scanId), ct, poll: true);
        switch (scan.Code)
        {
            case 100: return (SklandScanState.Waiting, null);
            case 101: return (SklandScanState.Scanned, null);
            case 102: return (SklandScanState.Expired, null);
        }
        var login = await SendAsync(Account + "/user/auth/v1/token_by_scan_code", ct,
            new { scanCode = Required(scan.Data, "scanCode") });
        var grant = await SendAsync(Account + "/user/oauth2/v2/grant", ct,
            new { appCode = AppCode, type = 0, token = Required(login.Data, "token") });
        var result = await SendAsync(Skland + "/api/v1/user/auth/generate_cred_by_code", ct,
            new { code = Required(grant.Data, "code"), kind = 1 });
        return (SklandScanState.Authorized, CleanCred(Required(result.Data, "cred")));
    }

    public async Task<SklandRole[]> RolesAsync(string cred, CancellationToken ct)
    {
        var result = await SignedAsync(cred, Skland + "/api/v1/game/player/binding", ct);
        return Parse(result.Endpoint, () =>
        {
            List<SklandRole> roles = [];
            foreach (var game in result.Data.GetProperty("list").EnumerateArray())
            {
                if (Value(game, "appCode") != "arknights") continue;
                foreach (var role in game.GetProperty("bindingList").EnumerateArray())
                {
                    var server = Value(role, "channelName");
                    if (server == "") server = Value(role, "channelMasterId") switch
                    {
                        "1" => "官服", "2" => "B服", _ => "未知区服"
                    };
                    roles.Add(new(Required(role, "uid"), Value(role, "nickName"), server,
                        Value(role, "isDefault") is "True" or "1", Value(role, "channelMasterId")));
                }
            }
            if (roles.Count == 0) throw new InvalidDataException("未找到已绑定的明日方舟角色，请先在森空岛绑定。");
            return roles.ToArray();
        });
    }

    public async Task<SklandGarrison> LoadAsync(string cred, string uid, string activityId, CancellationToken ct = default)
    {
        var season = activityId.Length == 0 ? "" : "activityId=" + Uri.EscapeDataString(activityId);
        var info = await SignedAsync(cred, Skland + Garrison + "info?uid=" + Uri.EscapeDataString(uid)
            + (season.Length == 0 ? "" : "&" + season), ct).ConfigureAwait(false);
        if (season.Length == 0 && Value(info.Data, "activityId") is { Length: > 0 } current)
            season = "activityId=" + Uri.EscapeDataString(current);
        var resource = await SignedAsync(cred, Skland + Garrison + "resource" + (season.Length == 0 ? "" : "?" + season),
            ct).ConfigureAwait(false);
        return Parse(info.Endpoint, () => SklandHistoryService.ParseGarrison(info.Data, resource.Data, activityId));
    }

    public async Task<SklandBrowsePage> LoadGuidePageAsync(string cred, SklandRole role, string section,
        string? cursor, SklandGuideQuery query, string seasonId, CancellationToken ct)
    {
        var path = await SklandGuideCatalogue.PagePathAsync(section, cursor, query, seasonId, ct);
        var result = await SignedAsync(cred, Guide + path, ct, role);
        return Parse(result.Endpoint, () => SklandGuideCatalogue.ReadPage(result.Data, cursor));
    }

    public async Task SetGuideReactionAsync(string cred, SklandRole role, string guideId, string kind, bool active, CancellationToken ct)
    {
        var action = kind switch
        {
            "collected" => active ? "collect" : "cancel-collect",
            "liked" => active ? "like" : "cancel-like",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        await SignedAsync(cred, Guide + action, ct, role, new { guideId });
    }

    public async Task<(bool CanCreate, string Reason)> CanCreateGuideAsync(string cred, SklandRole role, CancellationToken ct)
    {
        var result = await SignedAsync(cred, Guide + "can-create", ct, role);
        return (Parse(result.Endpoint, () => result.Data.GetProperty("canCreate").GetBoolean()), Value(result.Data, "reason"));
    }

    public async Task<JsonElement> LoadGuideResourceAsync(string cred, SklandRole role, CancellationToken ct) =>
        (await SignedAsync(cred, Guide + "resource", ct, role)).Data;

    public async Task<string> CreateGuideAsync(string cred, SklandRole role, SklandPublishDraft draft,
        JsonElement resource, CancellationToken ct)
    {
        var result = await SignedAsync(cred, Guide + "create", ct, role, draft.CreateBody(resource));
        return Required(result.Data, "guideId");
    }

    public void ClearSigningCache(string? cred = null)
    {
        lock (signingCache)
        {
            cacheRevision++;
            if (cred == null) signingCache.Clear();
            else signingCache.TryRemove(CleanCred(cred), out _);
        }
    }

    private async Task<(SigningSession Session, bool Cached)> GetSessionAsync(string cred, CancellationToken ct)
    {
        await refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (signingCache.TryGetValue(cred, out var entry) && DateTimeOffset.UtcNow - entry.CachedAt < TimeSpan.FromMinutes(30))
                return (entry.Session, true);
            int revision = Volatile.Read(ref cacheRevision);
            var session = await RefreshAsync(cred, ct).ConfigureAwait(false);
            lock (signingCache)
            {
                if (revision == cacheRevision) signingCache[cred] = (session, DateTimeOffset.UtcNow);
            }
            return (session, false);
        }
        finally { refreshGate.Release(); }
    }

    private sealed class SigningRejectedException(string message) : Exception(message);

    private async Task<Response> SignedAsync(string cred, string url, CancellationToken ct, SklandRole? role = null, object? body = null)
    {
        cred = CleanCred(cred);
        for (int attempt = 0; ; attempt++)
        {
            var (session, cached) = await GetSessionAsync(cred, ct).ConfigureAwait(false);
            try { return await SendAsync(url, ct, body, cred, session, role: role, retry: attempt > 0).ConfigureAwait(false); }
            catch (SigningRejectedException ex)
            {
                lock (signingCache)
                {
                    if (signingCache.TryGetValue(cred, out var entry) && entry.Session == session)
                        signingCache.TryRemove(cred, out _);
                }
                if (!cached || attempt != 0) throw new InvalidDataException(ex.Message);
            }
        }
    }

    private sealed class SigningSession(string key, long offset)
    {
        public void Sign(HttpRequestMessage request, string payload)
        {
            var uri = request.RequestUri!;
            var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offset).ToString(CultureInfo.InvariantCulture);
            request.Headers.Add("platform", Platform);
            request.Headers.Add("timestamp", timestamp);
            request.Headers.Add("dId", Device);
            request.Headers.Add("vName", Version);
            request.Headers.Add("sign", Signature(key, uri.AbsolutePath, payload, timestamp));
        }
    }

    internal static string Signature(string key, string path, string payload, string timestamp)
    {
        var header = JsonSerializer.Serialize(new { platform = Platform, timestamp, dId = Device, vName = Version });
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(path + payload + timestamp + header));
        var hex = Convert.ToHexString(digest).ToLowerInvariant();
        return Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(hex))).ToLowerInvariant();
    }

    private async Task<SigningSession> RefreshAsync(string cred, CancellationToken ct)
    {
        var result = await SendAsync(Skland + "/api/v1/auth/refresh", ct, cred: cred);
        var server = result.Timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (server > 100_000_000_000) server /= 1000;
        return new(Required(result.Data, "token"), server - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    private readonly record struct Response(string Endpoint, int Code, JsonElement Data, long? Timestamp);

    private static string SafeEndpoint(HttpRequestMessage request) =>
        $"{request.Method} {request.RequestUri!.AbsolutePath}";

    private async Task<Response> SendAsync(string url, CancellationToken ct, object? body = null,
        string? cred = null, SigningSession? auth = null, bool poll = false, SklandRole? role = null, bool retry = false)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
        var endpoint = SafeEndpoint(request);
        var payload = body == null ? request.RequestUri!.Query.TrimStart('?') : JsonSerializer.Serialize(body, Compact);
        if (body != null) request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        if (role != null)
        {
            request.Headers.Add("Origin", "https://game.skland.com");
            request.Headers.Referrer = new Uri("https://game.skland.com/");
            request.Headers.Add("sk-game-role", role.SkGameRole);
        }
        if (cred != null) request.Headers.Add("cred", CleanCred(cred));
        auth?.Sign(request, payload);
        Exception Rejected(string message) => auth == null ? new InvalidDataException(message) : new SigningRejectedException(message);
        try
        {
            if (retry) AppLogger.Info("Skland", $"Signing token refreshed and retrying {endpoint}");
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                AppLogger.Warn("Skland", $"{endpoint} failed: HTTP {(int)response.StatusCode}");
            if (url == Guide + "create" && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
                throw new SklandGuideRejectedException(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw Rejected(InvalidLogin);
            if (response.StatusCode == HttpStatusCode.NotFound && url == Skland + "/api/v1/auth/refresh")
                return await SendAsync(Skland + "/web/v1/auth/refresh", ct, cred: cred).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Forbidden)
                throw new InvalidDataException($"森空岛请求失败（HTTP {(int)response.StatusCode}），请稍后再试。");
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return Parse(endpoint, () =>
            {
                var root = JsonSerializer.Deserialize<JsonElement>(bytes);
                var code = int.Parse(Value(root, url.StartsWith(Account, StringComparison.Ordinal) ? "status" : "code"),
                    CultureInfo.InvariantCulture);
                if (poll && code is 100 or 101 or 102) return new Response(endpoint, code, default, null);
                if (code != 0) AppLogger.Warn("Skland", $"{endpoint} rejected: code={code}");
                if (code != 0 || !response.IsSuccessStatusCode)
                {
                    var reason = Value(root, "message") + Value(root, "msg");
                    if (reason.Contains("签名") || reason.Contains("时间") || reason.Contains("sign", StringComparison.OrdinalIgnoreCase))
                        throw Rejected("签名验证失败，请校准系统时间后重新同步。");
                    if (code is 10000 or 401) throw Rejected(InvalidLogin);
                    if (code == 10001 || reason.Contains("登录") || reason.Contains("凭证")
                        || reason.Contains("cred", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(InvalidLogin);
                    throw new InvalidDataException($"森空岛请求未成功（业务码 {code}），请稍后重试。");
                }
                var data = root.TryGetProperty("data", out var value) ? value : default;
                if (response.Headers.TryGetValues("x-transformed", out var values)
                    && values.Contains("base64", StringComparer.OrdinalIgnoreCase) && Value(data, "content") is { Length: > 0 } content)
                    data = JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(content));
                var time = Value(root, "timestamp");
                if (time == "") time = Value(data, "timestamp");
                return new Response(endpoint, code, data, long.TryParse(time, out var ts) ? ts : response.Headers.Date?.ToUnixTimeSeconds());
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            AppLogger.Warn("Skland", $"{endpoint} transport error: {ex.GetType().Name}");
            throw new InvalidDataException(ex is OperationCanceledException or TimeoutException
                ? "连接森空岛超时，请稍后重试。" : "无法连接森空岛，请检查网络后重试。");
        }
    }

    private static T Parse<T>(string endpoint, Func<T> parse)
    {
        try { return parse(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException or OverflowException)
        {
            AppLogger.Warn("Skland", $"{endpoint} parse failed: {ex.GetType().Name}");
            throw new InvalidDataException(InvalidData);
        }
    }

    private static string Value(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var field) ? field.ToString() : "";

    private static string Required(JsonElement row, string key) =>
        Value(row, key) is { Length: > 0 } value ? value : throw new InvalidDataException(InvalidData);
}
