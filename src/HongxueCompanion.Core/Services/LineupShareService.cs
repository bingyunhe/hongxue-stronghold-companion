// Modified for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

/// <summary>
/// 阵容分享/导入：通过 dpaste.com 匿名 API 把阵容 JSON 上传成短链接。
/// 文档：https://dpaste.com/api/v2/
/// </summary>
public class LineupShareService
{
    private const string DpasteEndpoint = "https://dpaste.com/api/v2/";
    private const int ExpiryDays = 365; // dpaste 上限

    private static readonly Regex DpasteUrlRegex =
        new(@"https?://dpaste\.com/[A-Za-z0-9]+", RegexOptions.IgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HttpClient SharedHttp =
        SystemProxyHttpClient.Create(TimeSpan.FromSeconds(15), "HongxueCompanion-LineupShare/1.0");

    private readonly HttpClient _http;
    private volatile LineupEquipmentService _equipmentRules;
    public void UpdateEquipmentRules(LineupEquipmentService rules) => _equipmentRules = rules;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _exportGate = new(1, 1);

    public LineupShareService(LineupEquipmentService equipmentRules, string cacheDirectory, HttpClient? httpClient = null)
    {
        _equipmentRules = equipmentRules;
        _cacheDirectory = cacheDirectory;
        _http = httpClient ?? SharedHttp;
        if (httpClient is not null && !httpClient.DefaultRequestHeaders.UserAgent.Any())
        {
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("HongxueCompanion-LineupShare/1.0");
        }
    }

    public static string ContentFingerprint(Lineup lineup) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        lineup.Name, lineup.Slots, lineup.EarlySlots, lineup.MidSlots, lineup.SupportSlots, lineup.Strategies, lineup.SourceUrl,
        SklandGuide = lineup.SklandGuide,
        EditorStages = lineup.EditorStages,
        AutoRoute = lineup.AutoRoute,
        TargetCovenants = lineup.TargetCovenants.Count > 0 ? lineup.TargetCovenants : null,
        UpgradeReminders = lineup.UpgradeReminders.Count > 0 ? lineup.UpgradeReminders : null,
        UpgradeNotificationsEnabled = lineup.UpgradeNotificationsEnabled ? (bool?)true : null
    }, JsonOptions)));

    /// <summary>森空岛导入后未修改的阵容返回原攻略链接；其他阵容生成短链接，同内容30天内复用。</summary>
    public async Task<string> ExportAsync(Lineup lineup, CancellationToken ct = default)
    {
        var fingerprint = ContentFingerprint(lineup);
        if (lineup.SourceUrl is { } source && SklandGuideImporter.IsOfficialGuideUrl(source)
            && lineup.SourceContentHash == fingerprint) return source.Trim();
        var json = JsonSerializer.Serialize(lineup, JsonOptions);

        await _exportGate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var path = Path.Combine(_cacheDirectory, fingerprint + ".json");
            CachedLink? cached;
            try
            {
                cached = JsonSerializer.Deserialize<CachedLink>(await File.ReadAllTextAsync(path, ct), JsonOptions)
                    ?? throw new InvalidDataException("分享链接缓存为空");
            }
            catch (FileNotFoundException)
            {
                cached = null;
            }
            if (cached is not null)
            {
                if (string.IsNullOrEmpty(cached.Url) || DpasteUrlRegex.Match(cached.Url).Value != cached.Url
                    || cached.CreatedAt == default)
                    throw new InvalidDataException("分享链接缓存内容无效");
                if (DateTimeOffset.UtcNow - cached.CreatedAt < TimeSpan.FromDays(30))
                    return cached.Url;
            }

            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("content", json),
                new KeyValuePair<string, string>("syntax", "json"),
                new KeyValuePair<string, string>("expiry_days", ExpiryDays.ToString()),
            });

            using var response = await _http.PostAsync(DpasteEndpoint, content, ct);
            response.EnsureSuccessStatusCode();

            var body = (await response.Content.ReadAsStringAsync(ct)).Trim();
            var match = DpasteUrlRegex.Match(body);
            if (!match.Success)
                throw new InvalidOperationException($"dpaste 响应不含可识别的 URL：{body}");
            var temporary = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new CachedLink
                {
                    Url = match.Value, CreatedAt = DateTimeOffset.UtcNow
                }, JsonOptions), ct);
                File.Move(temporary, path, true);
            }
            finally { File.Delete(temporary); }
            return match.Value;
        }
        finally { _exportGate.Release(); }
    }

    private sealed class CachedLink
    {
        public required string Url { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
    }

    /// <summary>
    /// 从 dpaste 短链接拉取并反序列化阵容；URL 不合法或非 dpaste 链接时抛出。
    /// 也支持直接传入 JSON 字符串，方便用户手动粘贴。
    /// </summary>
    public async Task<Lineup> ImportAsync(string urlOrJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(urlOrJson))
            throw new ArgumentException("导入内容为空", nameof(urlOrJson));

        urlOrJson = urlOrJson.Trim();

        string json;
        if (urlOrJson.StartsWith("{"))
        {
            json = urlOrJson;
        }
        else
        {
            var match = DpasteUrlRegex.Match(Regex.Replace(urlOrJson, @"^<[^\r\n]*>\s*", ""));
            if (!match.Success)
                throw new ArgumentException("导入内容必须是 dpaste.com 短链接或阵容 JSON 字符串");
            // 取 raw 文本视图
            var rawUrl = match.Value.TrimEnd('/') + ".txt";
            json = await _http.GetStringAsync(rawUrl, ct);
        }

        Lineup lineup;
        try
        {
            lineup = JsonSerializer.Deserialize<Lineup>(json, JsonOptions) ?? throw new InvalidDataException("无法解析阵容 JSON");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"阵容数据无效：{ex.Message}", ex);
        }
        lineup.ValidateMembersAndStages();
        if (TerminalUpgradeReminder.ValidationError(lineup.UpgradeReminders) is { Length: > 0 } error)
            throw new InvalidDataException(error);
        if (string.IsNullOrEmpty(lineup.Id))
            lineup.Id = Guid.NewGuid().ToString("N");
        _equipmentRules.Upgrade(lineup);
        return lineup;
    }

    public SklandGuideCatalogue CreateGuideCatalogue() => new(_http);

    public Task<SklandGuideImportResult> ImportOfficialGuideAsync(string input,
        IReadOnlyList<Operator> operators, IReadOnlyList<Strategy> strategies, CancellationToken ct = default)
        => new SklandGuideImporter(_http, operators, strategies).ImportAsync(input, ct);
}
