using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HongxueCompanion.Core.Services;

public sealed record SklandProgress(int? Current, int? Count, double? Percent)
{
    // Apply the same cap when deserializing a previously cached, over-level BP.
    public double? Percent { get; } = Count > 0 && Current >= Count ? 100
        : Percent is { } value ? Math.Clamp(value, 0, 100) : null;
}
public sealed record SklandCareerTitleItem(string Id, string Name, int Count, string Type = "");

public sealed record SklandCareerSummary(
    string ActivityId, string Nickname, int? Level, string Server,
    int? TotalTrophyCnt, int? SingleGames, int? SingleWins, int? SingleHardWins,
    int? MultiGames, int? MultiWins, int? MultiHardWins, int? TotalBeLikeCnt,
    int? NormalTitles, int? SpecialTitles, SklandProgress Medals, SklandProgress Bp, HistoryChoice[] Seasons,
    Dictionary<string, int>? TitleTypeCounts = null, SklandCareerTitleItem[]? NormalTitleItems = null,
    SklandCareerTitleItem[]? SpecialTitleItems = null, string[]? MasterStrategyIds = null, string? AvatarUrl = null,
    string[]? SpecialStrategyIds = null)
{
    public bool IsMaster(string strategyId) => MasterStrategyIds?.Contains(strategyId) == true;
    public bool HasSpecialBadge(string strategyId) => SpecialStrategyIds?.Contains(strategyId) == true || IsMaster(strategyId);

    public static IReadOnlyList<(string Key, string Name)> Dimensions { get; } =
    [
        ("COIN", "资金管理"), ("KILL", "补救能力"), ("DAMAGE", "领袖挑战"),
        ("BOND", "盟约理解"), ("CHAR", "人力调度"), ("EQUIP", "装备活用")
    ];
}

public sealed record SklandGarrison(SklandCareerSummary Career, SklandHistoryRecord[] Records);

public sealed partial class SklandHistoryService
{
    private static string PlainText(string value) =>
        Regex.Replace(System.Net.WebUtility.HtmlDecode(value), @"<[^>]*>|\{[@#$][^}]*\}|\{/\}", "").Trim();

    internal static SklandGarrison ParseGarrison(JsonElement info, JsonElement resource, string requestedSeason)
    {
        var history = info.GetProperty("history");
        var career = info.GetProperty("career");
        var user = Field(info, "gameUserInfo");
        var rows = history.GetProperty("records").EnumerateArray().Select(ReadRecord).ToArray();
        var favorites = Items(history, "favourRecords").Select(ReadRecord).DistinctBy(r => r.Id).ToDictionary(r => r.Id);
        var activity = Text(info, "activityId");
        if (activity == "") activity = requestedSeason;
        if (activity == "") activity = Text(resource, "activityId", "currentActivityId");
        if (activity == "") activity = rows.FirstOrDefault()?.SeasonId ?? "";
        if (activity == "") activity = SklandSeasonStatistics.SequenceOne;

        Dictionary<string, string> seasons = [];
        AddNames(seasons, Field(resource, "versionList", "activityList", "versionInfo", "versions"), "activityId");
        var byVersion = new Dictionary<string, GarrisonNames>();
        var all = new GarrisonNames();
        var resources = Items(resource, "resources").ToArray();
        if (resources.Length == 0) all.Read(resource);
        foreach (var entry in resources)
        {
            var version = Field(entry, "versionInfo");
            AddNames(seasons, version, "activityId");
            var versionId = Text(version, "versionId", "id");
            if (versionId.Length == 0)
            {
                all.Read(entry);
                continue;
            }
            if (!byVersion.TryGetValue(versionId, out var names)) byVersion[versionId] = names = new();
            names.Read(entry);
        }

        foreach (var names in byVersion.Values) all.Include(names);

        int? Counter(string mode, params string[] suffixes)
        {
            var nested = Field(career, mode, mode + "Info");
            foreach (var suffix in suffixes)
            {
                var key = mode + suffix;
                var value = Field(career, key, "total" + char.ToUpperInvariant(key[0]) + key[1..]);
                if (value.ValueKind == JsonValueKind.Undefined)
                    value = Field(nested, char.ToLowerInvariant(suffix[0]) + suffix[1..]);
                if (value.ValueKind != JsonValueKind.Undefined) return Number(value);
            }
            return null;
        }

        if (resources.Length > 0) AddNames(all.Titles, Field(resource, "titleInfo"), "titleId");
        var normal = ReadTitles(career, "normalTitles", all.Titles);
        var special = ReadTitles(career, "specialTitles", all.Titles);
        var badges = Items(career, "bandBadges").Where(b => b.ValueKind == JsonValueKind.Object)
            .Select(b => (Id: Text(b, "id"), Master: Field(b, "masterVictor").ValueKind == JsonValueKind.True))
            .Where(b => !string.IsNullOrWhiteSpace(b.Id)).ToArray();
        var masters = badges.Where(b => b.Master).Select(b => b.Id).Distinct().ToArray();
        var specialStrategies = badges.Select(b => b.Id).Union(Items(career, "specialBandIds")
            .Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!)
            .Where(id => !string.IsNullOrWhiteSpace(id))).ToArray();
        var avatar = Field(user, "avatar");
        var avatarUrl = avatar.ValueKind switch
        {
            JsonValueKind.String => avatar.GetString(),
            JsonValueKind.Object => Text(avatar, "url"),
            _ => null
        };
        var summary = new SklandCareerSummary(activity, Text(user, "nickName", "nickname", "name"),
            Number(Field(user, "level")), Text(user, "channelName", "serverName", "server"),
            Number(Field(career, "totalTrophyCnt")),
            Counter("single", "BattleCnt", "GameCnt", "Cnt", "TotalCnt"), Counter("single", "BattleWinCnt", "WinCnt", "CompleteCnt"),
            Counter("single", "BattleHardWinCnt", "HardWinCnt", "HighDifficultyWinCnt", "HardCompleteCnt"),
            Counter("multi", "BattleCnt", "GameCnt", "Cnt", "TotalCnt"), Counter("multi", "BattleWinCnt", "WinCnt", "CompleteCnt"),
            Counter("multi", "BattleHardWinCnt", "HardWinCnt", "HighDifficultyWinCnt", "HardCompleteCnt"),
            Number(Field(career, "totalBeLikeCnt")),
            normal?.Sum(t => t.Count) ?? TitleCount(career, "normal"),
            special?.Sum(t => t.Count) ?? TitleCount(career, "special"),
            Progress(Field(career, "medal", "medalInfo", "medalProgress")),
            Progress(Field(career, "bp", "bpInfo", "bpProgress")),
            seasons.Select(p => new HistoryChoice(p.Key, p.Value)).ToArray(),
            ReadDimensions(career, normal), normal, special, masters,
            string.IsNullOrWhiteSpace(avatarUrl) ? null : avatarUrl.Trim(), specialStrategies);

        var records = rows.Concat(favorites.Values).DistinctBy(row => row.Id).Select(row =>
        {
            var names = byVersion.GetValueOrDefault(row.VersionId, all);
            return row with
            {
                IsOfficialFavorite = favorites.ContainsKey(row.Id),
                SeasonId = row.SeasonId.Length == 0 ? activity : row.SeasonId,
                Title = names.Titles.GetValueOrDefault(row.Title, row.Title),
                Names = names.ForRecord(row, all)
            };
        }).ToArray();
        return new(summary, records);
    }

    private static SklandCareerTitleItem[]? ReadTitles(JsonElement career, string key, Dictionary<string, string> names)
    {
        var titles = Field(career, key);
        if (titles.ValueKind != JsonValueKind.Array) return null;
        return titles.EnumerateArray().Select(item =>
        {
            // Older responses list individual title IDs instead of grouped counts.
            var grouped = item.ValueKind == JsonValueKind.Object;
            var id = grouped ? Text(item, "id", "titleId") : item.ToString();
            var name = grouped ? PlainText(Text(item, "name")) : "";
            if (name.Length == 0) name = names.GetValueOrDefault(id, "未命名称号");
            return new SklandCareerTitleItem(id, name, grouped ? Number(Field(item, "count")) ?? 1 : 1,
                grouped ? Text(item, "type") : "");
        }).ToArray();
    }

    private static Dictionary<string, int> ReadDimensions(JsonElement career, SklandCareerTitleItem[]? normal)
    {
        var counts = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var table = career.EnumerateObject().FirstOrDefault(p =>
            p.Name.Equals("titleTypeCnt", StringComparison.OrdinalIgnoreCase));
        if (table.Value.ValueKind == JsonValueKind.Object)
            foreach (var entry in table.Value.EnumerateObject())
                if (entry.Value.ValueKind != JsonValueKind.Null) counts[entry.Name] = entry.Value;
        return SklandCareerSummary.Dimensions.ToDictionary(d => d.Key,
            d => Number(counts.GetValueOrDefault(d.Key))
                ?? normal?.Where(t => d.Key.Equals(t.Type, StringComparison.OrdinalIgnoreCase)).Sum(t => t.Count) ?? 0);
    }

    private static int? TitleCount(JsonElement career, string kind)
    {
        var counts = Field(career, "titleTypeCnt");
        var summary = Field(career, "titleInfo", "title", "titles");
        return Number(Field(career, kind + "TitleCnt"))
            ?? Number(Field(counts, kind, kind.ToUpperInvariant(), kind + "Cnt", kind + "TitleCnt"))
            ?? Number(Field(summary, kind + "Cnt", kind + "TitleCnt", kind));
    }

    private sealed class GarrisonNames
    {
        private readonly SklandHistoryNames names = new([], [], [], [], []);
        public Dictionary<string, string> Titles { get; } = [];

        public void Read(JsonElement resource)
        {
            AddNames(names.Operators, Field(resource, "charInfo", "operatorInfo", "operatorMap", "charMap"), "charId");
            AddNames(names.Operators, Field(resource, "chessInfo"), "charId");
            AddNames(names.Equipment, Field(resource, "equipInfo", "equipMap"), "equipId");
            AddNames(names.Covenants, Field(resource, "bondInfo", "factionMap"), "bondId");
            AddNames(names.Strategies, Field(resource, "bandInfo", "bandMap", "strategyInfo", "strategyMap"), "bandId");
            AddNames(names.Bosses, Field(resource, "bossInfo", "acBossInfo", "bossMap"), "bossId");
            AddNames(names.Skills, Field(resource, "skillInfo"), "skillId");
            AddNames(names.Modules, Field(resource, "moduleInfo"), "moduleId");
            AddNames(Titles, Field(resource, "titleInfo"), "titleId");
        }

        public void Include(GarrisonNames other)
        {
            static void Add(Dictionary<string, string> target, Dictionary<string, string> source)
            {
                foreach (var (id, name) in source) target.TryAdd(id, name);
            }
            Add(names.Operators, other.names.Operators);
            Add(names.Equipment, other.names.Equipment);
            Add(names.Covenants, other.names.Covenants);
            Add(names.Strategies, other.names.Strategies);
            Add(names.Bosses, other.names.Bosses);
            Add(names.Skills, other.names.Skills);
            Add(names.Modules, other.names.Modules);
            Add(Titles, other.Titles);
        }

        // Persist only the names referenced by this match.
        public SklandHistoryNames ForRecord(SklandHistoryRecord row, GarrisonNames all)
        {
            static Dictionary<string, string> Pick(Dictionary<string, string> table, IEnumerable<string> ids) =>
                ids.Distinct().Where(table.ContainsKey).ToDictionary(id => id, id => table[id]);
            // A version can omit operators that rotated out of its roster.
            Dictionary<string, string> operators = [];
            foreach (var op in row.Operators)
                if (names.Operators.TryGetValue(op.CharId, out var name) || all.names.Operators.TryGetValue(op.CharId, out name))
                    operators[op.CharId] = name;
            return new(operators,
                Pick(names.Equipment, row.EquipmentIds), Pick(names.Covenants, row.Covenants.Select(b => b.Id)),
                Pick(names.Skills, row.Operators.Select(op => op.SkillId)),
                Pick(names.Modules, row.Operators.Select(op => op.ModuleId)))
            {
                Strategies = Pick(names.Strategies, [row.StrategyId]),
                Bosses = Pick(names.Bosses, row.Bosses.Select(b => b.Id))
            };
        }
    }

    private static SklandProgress Progress(JsonElement value)
    {
        int? current = Number(Field(value, "current")), count = Number(Field(value, "count"));
        var raw = Text(value, "percent");
        double? percent = raw.Length > 0 ? double.Parse(raw.TrimEnd('%'), CultureInfo.InvariantCulture)
            : count > 0 ? current * 100d / count : null;
        return new(current, count, percent);
    }

    private static void AddNames(Dictionary<string, string> names, JsonElement table, string key)
    {
        void Add(string id, JsonElement value)
        {
            string name;
            if (value.ValueKind == JsonValueKind.String)
            {
                name = value.GetString()!;
                if (id.Length == 0) id = name;
            }
            else
            {
                if (value.ValueKind != JsonValueKind.Object) return;
                var explicitId = Text(value, key);
                if (explicitId.Length > 0) id = explicitId;
                else if (id.Length == 0) id = Text(value, "id");
                name = Text(value, "charName", "seasonName", "name", "activityName", "versionName", "titleName", "title");
            }
            if (id.Length > 0 && (name.Length > 0 || key == "activityId"))
                names[key == "bondId" ? NormalizeBondId(id) : id] = name.Length == 0 ? id : PlainText(name);
        }
        if (key == "activityId" && table.ValueKind == JsonValueKind.Object && table.TryGetProperty("activityId", out _))
            Add("", table);
        else if (table.ValueKind == JsonValueKind.Object)
            foreach (var entry in table.EnumerateObject()) Add(entry.Name, entry.Value);
        if (table.ValueKind == JsonValueKind.Array)
            foreach (var entry in table.EnumerateArray()) Add("", entry);
    }
}
