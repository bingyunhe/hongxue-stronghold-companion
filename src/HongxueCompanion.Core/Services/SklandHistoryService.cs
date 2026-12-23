using System.Globalization;
using System.Text.Json;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record SklandHistoryOperator(string CharId, bool IsElite, string SkillId, string ModuleId)
{
    public string[] EquipmentIds { get; init; } = [];
}
public sealed record SklandHistoryCovenant(string Id, int Layer, int Activate = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsStunt => SklandHistoryService.NormalizeBondId(Id) == "sunt";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsStacking => Layer > 0 && !IsStunt;
}
public sealed record SklandHistoryBoss(string Id, bool IsKilled, bool IsHidden = false);
public sealed record SklandHistoryNames(Dictionary<string, string> Operators, Dictionary<string, string> Equipment,
    Dictionary<string, string> Covenants, Dictionary<string, string> Skills, Dictionary<string, string> Modules)
{
    public Dictionary<string, string> Strategies { get; init; } = [];
    public Dictionary<string, string> Bosses { get; init; } = [];
    internal bool IsEmpty => Operators.Count + Equipment.Count + Covenants.Count + Skills.Count + Modules.Count
        + Strategies.Count + Bosses.Count == 0;
}

public sealed record SklandHistoryRecord(string Id, string StrategyId, SklandHistoryOperator[] Operators,
    string[] EquipmentIds, bool Success, DateTimeOffset? StartTime, DateTimeOffset? EndTime, int? CoinSpent, int? Kills,
    SklandHistoryCovenant[] Covenants, SklandHistoryBoss[] Bosses, string ModeType, string Difficulty, int? PassRound,
    string VersionId, string SeasonId = "", SklandHistoryNames? Names = null)
{
    public string ModeLabel { get; init; } = "";
    public int? TrophyBefore { get; init; }
    public int? TrophyAfter { get; init; }
    public string Title { get; init; } = "";
    public bool IsOfficialFavorite { get; init; }
    public string SceneId { get; init; } = "";
    public int? TeamComplete { get; init; }
    public int? SyncCnt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string DifficultyLabel => string.IsNullOrWhiteSpace(ModeLabel) ? SklandSeasonStatistics.Difficulty(this) : ModeLabel;
    [System.Text.Json.Serialization.JsonIgnore]
    public string TrophyBadge => TrophyAfter - TrophyBefore is > 0 and var gain ? $"+{gain}" : "";
    public bool IsFavorite { get; init; }
    public DateTimeOffset? PlayedAt => EndTime ?? StartTime;
    public SklandHistoryMode Mode => ModeType.ToUpperInvariant() switch
    {
        "SINGLE" or "SOLO" or "LOCAL" or "TUTORIAL" => SklandHistoryMode.Solo,
        "" => SklandHistoryMode.All,
        _ => SklandHistoryMode.Cooperative
    };
}

public enum SklandHistoryMode { All, Solo, Cooperative }
public enum SklandHistoryDates { All, Today, Last7Days, Last30Days }

public sealed partial class SklandHistoryService(IEnumerable<Operator> operators, IEnumerable<Equipment> equipment,
    IEnumerable<Strategy> strategies, CovenantCalculator calculator, IReadOnlyDictionary<string, string> avatarNames)
{
    private readonly Dictionary<string, Operator> operatorsByName =
        operators.GroupBy(op => op.Name).ToDictionary(group => group.Key, group => group.First());
    private readonly Dictionary<string, Operator> operatorsBySourceId =
        operators.Where(op => op.SourceCharId.Length > 0).ToDictionary(op => op.SourceCharId);
    private readonly Dictionary<string, Equipment> equipmentByName =
        equipment.GroupBy(item => item.Name).ToDictionary(group => group.Key, group => group.First());
    private readonly Dictionary<string, Strategy> strategiesById =
        strategies.GroupBy(strategy => strategy.Id).ToDictionary(group => group.Key, group => group.First());
    private readonly HashSet<string> covenantNames = calculator.AllCovenants.Select(covenant => covenant.Name).ToHashSet();

    private static readonly Dictionary<string, string> CoreCovenants = new(StringComparer.OrdinalIgnoreCase)
    {
        ["egir"] = "阿戈尔", ["iberia"] = "伊比利亚", ["kazimierz"] = "卡西米尔", ["kjerag"] = "谢拉格",
        ["lethania"] = "莱塔尼亚", ["lungmen"] = "龙门", ["rhodes"] = "罗德岛", ["sargon"] = "萨尔贡",
        ["siracusa"] = "叙拉古", ["ursus"] = "乌萨斯", ["victoria"] = "维多利亚", ["yan"] = "炎"
    };

    public static SklandHistoryRecord[] Parse(JsonElement root)
    {
        try
        {
            var code = root.GetProperty("code").GetInt32();
            if (code != 0)
                throw new InvalidDataException($"森空岛暂未提供历史战绩（业务码 {code}），请检查登录状态和绑定角色。");
            return root.GetProperty("data").GetProperty("records").EnumerateArray().Select(ReadRecord).ToArray();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException
            or ArgumentOutOfRangeException)
        {
            throw new InvalidDataException("无法识别森空岛历史战绩的数据格式。", ex);
        }
    }

    private static SklandHistoryRecord ReadRecord(JsonElement row)
    {
        var id = Text(row, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("森空岛历史战绩缺少对局 ID。");

        var squad = Items(row, "chessSquad").Select(op => new SklandHistoryOperator(Text(op, "charId"),
            Flag(Field(op, "mergeLevel", "isElite")), Text(op, "skillId"), Text(op, "moduleId"))
            { EquipmentIds = ReadEquipmentIds(op).ToArray() }).ToArray();
        return new(id, Text(row, "bandId", "strategyId"),
            squad.Where(op => op.CharId.Length > 0).ToArray(),
            ReadEquipmentIds(row).Concat(squad.SelectMany(op => op.EquipmentIds)).ToArray(),
            Flag(Field(row, "completeState", "success")), Timestamp(Field(row, "gameStartTs", "startTime")),
            Timestamp(Field(row, "gameEndTs", "endTime")), Number(Field(row, "coinCost", "coinSpent", "costCoin", "costGold")),
            Number(Field(row, "killCnt", "kills", "killCount", "enemyKilled")), Items(row, "bondInfo")
                .Select(bond => new SklandHistoryCovenant(NormalizeBondId(Text(bond, "bondId")), Number(Field(bond, "layer")) ?? 0,
                    Number(Field(bond, "activate")) ?? 0))
                .Where(bond => bond.Id.Length > 0).ToArray(),
            Items(row, "acBossInfo").Select(boss => new SklandHistoryBoss(Text(boss, "bossId"), Flag(Field(boss, "isKilled")),
                Flag(Field(boss, "isHidden"))))
                .Where(boss => boss.Id.Length > 0).ToArray(),
            Text(row, "modeType"), Text(row, "modeDifficulty", "difficulty"), Number(Field(row, "passRound")),
            Text(row, "versionId"), Text(row, "activityId", "seasonId"))
        {
            ModeLabel = PlainText(Text(row, "mode")),
            TrophyBefore = Number(Field(row, "trophyBefore")),
            TrophyAfter = Number(Field(row, "trophyAfter")),
            Title = PlainText(Text(row, "titleId", "title")),
            SceneId = Text(row, "sceneId"),
            TeamComplete = Number(Field(row, "teamComplete")),
            SyncCnt = Number(Field(row, "syncCnt"))
        };
    }

    private static IEnumerable<string> ReadEquipmentIds(JsonElement owner) => Items(owner, "equips")
        .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()! : Text(item, "equipId"))
        .Where(id => id.Length > 0);

    private static JsonElement Field(JsonElement row, params string[] keys)
    {
        if (row.ValueKind == JsonValueKind.Undefined) return default;
        foreach (var key in keys)
            if (row.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null) return value;
        return default;
    }

    private static IEnumerable<JsonElement> Items(JsonElement row, string key) =>
        Field(row, key) is { ValueKind: not JsonValueKind.Undefined } value ? value.EnumerateArray() : [];

    private static string Text(JsonElement row, params string[] keys) => Field(row, keys) switch
    {
        { ValueKind: JsonValueKind.Undefined } => "",
        { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
        var value => value.GetString()!
    };

    private static int? Number(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined => null,
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        JsonValueKind.Number => value.GetInt32(),
        _ => int.Parse(value.GetString()!, CultureInfo.InvariantCulture)
    };

    private static bool Flag(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False or JsonValueKind.Undefined => false,
        JsonValueKind.String when bool.TryParse(value.GetString(), out bool flag) => flag,
        _ => Number(value) > 0
    };

    private static DateTimeOffset? Timestamp(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined || value.ValueKind == JsonValueKind.String && value.GetString() == "") return null;
        if (long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long unix))
        {
            if (unix == 0) return null;
            return unix >= 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(unix) : DateTimeOffset.FromUnixTimeSeconds(unix);
        }
        return DateTimeOffset.Parse(value.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }

    public static string NormalizeBondId(string id) => id.EndsWith("Ship", StringComparison.OrdinalIgnoreCase) ? id[..^4] : id;

    public static (DateOnly? Start, DateOnly? End) DateRange(SklandHistoryDates preset, DateOnly today) => preset switch
    {
        SklandHistoryDates.Today => (today, today),
        SklandHistoryDates.Last7Days => (today.AddDays(-6), today),
        SklandHistoryDates.Last30Days => (today.AddDays(-29), today),
        _ => (null, null)
    };

    public static IEnumerable<SklandHistoryRecord> Filter(IEnumerable<SklandHistoryRecord> records, SklandHistoryMode mode,
        DateOnly? start, DateOnly? end) =>
        records.Where(record =>
        {
            if (mode != SklandHistoryMode.All && record.Mode != mode) return false;
            if (start == null && end == null) return true;
            if (record.PlayedAt is not { } time) return false;
            var date = DateOnly.FromDateTime(time.LocalDateTime);
            return (start == null || date >= start) && (end == null || date <= end);
        });

    public static SklandHistoryRecord[] Merge(IEnumerable<SklandHistoryRecord> local, IEnumerable<SklandHistoryRecord> fetched)
    {
        var byId = new Dictionary<string, SklandHistoryRecord>(StringComparer.Ordinal);
        foreach (var record in local.Concat(fetched))
        {
            byId.TryGetValue(record.Id, out var previous);
            var names = record.Names;
            if (names is null or { IsEmpty: true } && previous?.VersionId == record.VersionId && previous.SeasonId == record.SeasonId)
                names = previous.Names;
            byId[record.Id] = record with { Names = names, IsFavorite = previous?.IsFavorite ?? record.IsFavorite };
        }
        return byId.Values.OrderByDescending(record => record.PlayedAt).ThenBy(record => record.Id, StringComparer.Ordinal).ToArray();
    }

    public Operator? FindOperator(SklandHistoryRecord record, string id)
    {
        var name = record.Names?.Operators.GetValueOrDefault(id) ?? id;
        return operatorsByName.GetValueOrDefault(name) ?? operatorsBySourceId.GetValueOrDefault(id)
            ?? (avatarNames.TryGetValue(id + ".png", out var localName)
            ? operatorsByName.GetValueOrDefault(localName) : null);
    }

    public IEnumerable<(SklandHistoryOperator Member, Operator? Operator)> SortOperators(SklandHistoryRecord record) =>
        record.Operators.Select(member => (Member: member, Operator: FindOperator(record, member.CharId)))
            .OrderByDescending(pair => pair.Operator?.Tier ?? 0);

    public string EquipmentName(SklandHistoryRecord record, string id) => record.Names?.Equipment.GetValueOrDefault(id) ?? id;

    public Equipment? FindEquipment(SklandHistoryRecord record, string id) => equipmentByName.GetValueOrDefault(EquipmentName(record, id));

    public string CovenantName(SklandHistoryRecord record, string id) =>
        record.Names?.Covenants.GetValueOrDefault(id) ?? CoreCovenants.GetValueOrDefault(id) ?? id;

    public Strategy? FindStrategy(string id) => strategiesById.GetValueOrDefault(id);
    public string StrategyName(string id) => FindStrategy(id)?.Name ?? id;

    public static BossInfo? FindBoss(string id, IReadOnlyList<BossInfo> bosses)
    {
        var enemyId = id switch
        {
            "boss_1" or "boss_8" => "enemy_9013_acstmk",
            "boss_2" or "boss_9" => "enemy_9017_achunt",
            "boss_3" or "boss_10" => "enemy_9021_acduml",
            "boss_4" => "enemy_1521_dslily",
            "boss_6" => "enemy_9032_aclionk",
            "boss_7" => "enemy_9033_acdeer",
            "boss_11" or "boss_14" => "enemy_9029_acfnc",
            "boss_12" or "boss_15" => "enemy_9035_acspider",
            "boss_13" or "boss_16" => "enemy_9037_aceel",
            "boss_17" => "enemy_2124_dyjsfg",
            _ => id
        };
        return bosses.FirstOrDefault(boss => boss.EnemyId == enemyId || boss.EnemyIndex == id);
    }

    public static string BossName(string id, IReadOnlyList<BossInfo> bosses) =>
        FindBoss(id, bosses)?.Name ?? id;

    public SklandGuideImportResult ToLineupDraft(SklandHistoryRecord record)
    {
        var lineup = new Lineup
        {
            SeasonId = record.SeasonId, VersionId = record.VersionId,
            Name = record.PlayedAt is { } time ? $"卫戍战绩 {time.LocalDateTime:MM-dd HH:mm}" : "卫戍战绩",
        };
        var unknown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in record.Operators)
        {
            var op = FindOperator(record, member.CharId);
            if (op == null || op.IsRotatedOut)
            {
                unknown.Add(op?.Name ?? record.Names?.Operators.GetValueOrDefault(member.CharId) ?? member.CharId);
                continue;
            }
            lineup.Slots.Add(new LineupSlot
            {
                OperatorName = op.Name,
                IsElite = member.IsElite,
                GuideLoadout = new()
                {
                    CharId = member.CharId, SkillId = member.SkillId, ModuleId = member.ModuleId,
                    Skills = member.SkillId.Length == 0 ? [] : [new(member.SkillId, record.Names?.Skills.GetValueOrDefault(member.SkillId) ?? member.SkillId)],
                    Modules = member.ModuleId.Length == 0 ? [] : [new(member.ModuleId, record.Names?.Modules.GetValueOrDefault(member.ModuleId) ?? member.ModuleId)]
                }
            });
        }
        if (strategiesById.ContainsKey(record.StrategyId))
            lineup.Strategies.Add(new() { StrategyId = record.StrategyId, Tags = [StrategyTag.阵容核心] });
        else if (record.StrategyId.Length > 0) unknown.Add(record.StrategyId);

        var gear = new HashSet<string>(StringComparer.Ordinal);
        var consumables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in record.EquipmentIds)
        {
            var name = EquipmentName(record, id);
            if (!equipmentByName.TryGetValue(name, out var item)) { unknown.Add(name); continue; }
            if (!SklandGuideImporter.KeepEquipmentOnImport(name, item.Normal.EffectDescription)
                || !SklandGuideImporter.KeepEquipmentOnImport(name, item.Elite.EffectDescription))
                consumables.Add(name);
            else gear.Add(name);
        }
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bond in record.Covenants)
        {
            if (bond.IsStunt) continue;
            var name = CovenantName(record, bond.Id);
            if (covenantNames.Contains(name)) active.Add(name);
            else unknown.Add(name);
        }
        lineup.TargetCovenants = LineupTargets.Derive(lineup, calculator).Where(target => active.Contains(target.Name)).ToList();
        lineup.CreatedAt = lineup.UpdatedAt = DateTimeOffset.UtcNow;
        lineup.EditorStages = [new() { Id = "final", Name = "成型阵容", IsFinal = true, Slots = lineup.Slots,
            RecommendedEquipments = [.. gear], ActiveCovenants = [.. active] }];

        var notice = $"已读取成型阵容 {lineup.Slots.Count} 人、推荐装备 {gear.Count} 件。";
        if (consumables.Count > 0) notice += $"已跳过消耗装备：{string.Join("、", consumables)}。";
        if (unknown.Count > 0) notice += $"已跳过本地未收录或已轮替的内容：{string.Join("、", unknown)}。";
        return new(lineup, notice + "检查后保存到我的阵容。");
    }
}
