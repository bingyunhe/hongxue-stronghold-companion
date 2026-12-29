using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Models;

public sealed record VersionCovenant(string Text, bool Core);

public sealed record VersionChange(string Category, string Key, string Name, string IconPath, string Kind,
    string Change, IReadOnlyDictionary<string, string> Before, IReadOnlyDictionary<string, string> After,
    IReadOnlyDictionary<string, double>? Percent = null, double? Multiplier = null, double? AbyssMultiplier = null,
    EnemyProfile? Profile = null)
{
    public const string Standard = "mode_single_20";
    public const string Abyss = "mode_multi_abyss";
    public int Tier => int.TryParse(After.GetValueOrDefault("阶位") ?? Before.GetValueOrDefault("阶位"), out int tier) ? tier : 0;
    public bool IsTierPending => false;
    public string Subtitle => Category switch
    {
        "干员" => Loadout,
        _ when Kind == "敌方强化" => "敌方强化 · 后台按回合生效",
        "首领" => "首领 · 生命值",
        _ => Kind
    };

    public IEnumerable<VersionCovenant> Covenants
    {
        get
        {
            if (Category != "干员") yield break;
            var fields = After.Count == 0 ? Before : After;
            foreach (string key in new[] { "核心盟约", "附加盟约" })
            {
                if (Change == "调整" && Before.GetValueOrDefault(key) != After.GetValueOrDefault(key)) continue;
                if (fields.GetValueOrDefault(key) is not { } value || value == "无") continue;
                foreach (string name in value.Split('、')) yield return new(name, key == "核心盟约");
            }
        }
    }

    private string Loadout
    {
        get
        {
            if (Change == "调整") return "";
            var fields = After.Count == 0 ? Before : After;
            return string.Join(" · ", new[] { fields.GetValueOrDefault("默认技能"), fields.GetValueOrDefault("默认模组") }
                .Where(v => v is not (null or "无")));
        }
    }

    internal void Validate(DataAssetResolver resolver)
    {
        bool validKind = Category switch
        {
            "干员" or "装备" or "策略" => Kind == Category,
            "盟约" => Kind is "核心盟约" or "附加盟约",
            "首领" => Kind is "首领" or "隐秘核心",
            "敌人" => Kind is "特殊敌人" or "敌人池",
            "机变" => Kind is "战术" or "悬赏",
            "其他" => Kind is "敌方强化" or "地图",
            _ => false
        };
        if (!validKind || string.IsNullOrWhiteSpace(Key) || !GameVersion.ValidText(Name) ||
            Before == null || After == null || (Before.Count, After.Count) switch
            {
                (0, 0) => true,
                (0, _) => Change != "新增",
                (_, 0) => Change != "移除",
                _ => Change != "调整" || Before.Count == After.Count && Before.All(p => After.GetValueOrDefault(p.Key) == p.Value)
            })
            throw new InvalidDataException($"版本变动无效：{Name}");
        DataManifest.CheckPath(IconPath);
        if (!IconPath.StartsWith("icons/", StringComparison.Ordinal) || !IconPath.EndsWith(".png", StringComparison.Ordinal)
            || !resolver.Exists(IconPath))
            throw new InvalidDataException($"版本图标无效：{IconPath}");
        foreach (var (field, value) in Before.Concat(After))
        {
            if (!GameVersion.ValidText(field) || !GameVersion.ValidText(value) ||
                Category == "首领" && (!Regex.IsMatch(field, @"^mode_(single|multi)_[a-z0-9_]+$") ||
                    !int.TryParse(value, out int hp) || hp <= 0))
                throw new InvalidDataException($"版本字段无效：{Name} {field}");
        }
        if (Profile != null && (Category != "敌人" || Profile.IconPath != IconPath || Profile.Name != Name ||
            Profile.Abilities == null || Profile.Abilities.Any(s => !GameVersion.ValidText(s))))
            throw new InvalidDataException($"历史敌人资料无效：{Name}");
        if (Category == "首领")
        {
            foreach (var key in Before.Keys.Intersect(After.Keys))
            {
                double expected = 100 * ((double)int.Parse(After[key]) / int.Parse(Before[key]) - 1);
                if (Percent == null || !Percent.TryGetValue(key, out double percent) || Math.Abs(expected - percent) > .001)
                    throw new InvalidDataException($"首领血量变化比例无效：{Name}");
            }
            foreach (var (key, value) in new[] { (Standard, Multiplier), (Abyss, AbyssMultiplier) })
            {
                double? expected = Before.ContainsKey(key) && After.ContainsKey(key)
                    ? Math.Round((double)int.Parse(After[key]) / int.Parse(Before[key]), 3) : null;
                if (value != expected)
                    throw new InvalidDataException($"首领血量倍率无效：{Name}");
            }
        }
    }
}

public sealed record GameVersion(string Id, long StartTime, bool Baseline, IReadOnlyDictionary<string, int> Counts,
    ImmutableArray<VersionChange> Changes, string Summary, ImmutableArray<string> Notes)
{
    private sealed record Timeline(string Season, ImmutableArray<GameVersion> Versions);
    public static readonly ImmutableArray<string> Categories = ["干员", "装备", "盟约", "策略", "首领", "敌人", "机变", "其他"];
    public string Date => DateTimeOffset.FromUnixTimeSeconds(StartTime).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy.MM.dd");
    public string DisplayName
    {
        get
        {
            int at = Id.IndexOf('@');
            string name = Services.SklandSeasonStatistics.VersionName(at < 0 ? Id : Id[..at]).Replace('_', '.');
            if (at < 0) return name;
            int suffix = Id.IndexOf('#');
            return $"{name}（{Date[5..].Replace('.', '-')} 热修{(suffix < 0 ? "" : Id[suffix..])}）";
        }
    }

    internal static bool ValidText(string text) => !string.IsNullOrWhiteSpace(text) && !text.Contains("enemy_");

    internal static async Task<ImmutableArray<GameVersion>> LoadAsync(DataAssetResolver resolver)
    {
        const string file = "version_changes.json";
        Timeline? data;
        try
        {
            using var stream = resolver.OpenRead(file);
            data = await JsonSerializer.DeserializeAsync<Timeline>(stream, DataManifest.Json);
        }
        catch (Exception e) when (e is JsonException or FileNotFoundException)
        {
            throw new InvalidDataException("版本记录无法读取", e);
        }
        if (data == null || data.Season != "act3autochess" || data.Versions.IsDefaultOrEmpty)
            throw new InvalidDataException("版本列表无效");
        var ids = new HashSet<string>();
        string? bucket = null;
        long last = 0;
        foreach (var version in data.Versions)
        {
            if (version?.Id == null || !Regex.IsMatch(version.Id, @"^V[0-9]+(_[0-9]+)+(@[0-9]{4}-[0-9]{2}-[0-9]{2}(#[1-9][0-9]*)?)?$") ||
                !ids.Add(version.Id) || version.StartTime <= last || version.StartTime > 253402271999 ||
                version.Baseline != (last == 0) || version.Changes.IsDefault || version.Baseline && !version.Changes.IsEmpty ||
                version.Counts == null || version.Counts.Count != Categories.Length ||
                Categories.Any(c => version.Counts.GetValueOrDefault(c, -1) < 0) ||
                !ValidText(version.Summary) || version.Notes.IsDefault || version.Notes.Any(n => !ValidText(n)))
                throw new InvalidDataException("版本时间线、摘要或规模无效");
            if (!version.Id.Contains('@')) bucket = version.Id;
            else if (bucket == null || version.Id.Split('#')[0] != $"{bucket}@{version.Date.Replace('.', '-')}")
                throw new InvalidDataException("热修版本或日期无效");
            var keys = new HashSet<(string, string)>();
            foreach (var row in version.Changes)
            {
                if (row == null || !keys.Add((row.Category, row.Key)))
                    throw new InvalidDataException($"重复或空版本条目：{version.Id}");
                row.Validate(resolver);
            }
            last = version.StartTime;
        }
        return data.Versions;
    }

    public static IEnumerable<VersionComparison> Compare(IReadOnlyList<GameVersion> versions, int index)
    {
        var later = new Dictionary<(string, string), VersionChange>();
        for (int i = index + 1; i < versions.Count; i++)
            foreach (var row in versions[i].Changes)
                later[(row.Category, row.Key)] = row;
        string previous = index == 0 ? "" : versions[index - 1].DisplayName;
        string selected = versions[index].DisplayName;
        string current = versions[^1].DisplayName;
        foreach (var row in versions[index].Changes)
        {
            var next = later.GetValueOrDefault((row.Category, row.Key));
            string status = index == versions.Count - 1 ? "" :
                next == null ? "沿用至今" : next.Change == "移除" ? "后续移出" : "后续再改";
            yield return new(row, status, (next ?? row).After, previous, selected, current);
        }
    }
}

public sealed record VersionComparison(VersionChange Entry, string Status, IReadOnlyDictionary<string, string> Current,
    string PreviousName, string SelectedName, string CurrentName)
{
    public string StatusText => Status is "" or "沿用至今" ? Status : $"{Status} · {CurrentName}";

    public IEnumerable<string> Fields(string? mode)
    {
        var keys = Entry.Before.Keys.Union(Entry.After.Keys).Union(Current.Keys);
        if (Entry.Category != "首领")
            return keys.Where(k => Entry.Before.GetValueOrDefault(k) != Entry.After.GetValueOrDefault(k) ||
                                   Entry.After.GetValueOrDefault(k) != Current.GetValueOrDefault(k));
        var modes = new[] { VersionChange.Standard, VersionChange.Abyss, mode }.OfType<string>().Intersect(keys).ToList();
        if (!modes.Any(m => Entry.Before.GetValueOrDefault(m) != Entry.After.GetValueOrDefault(m)))
            modes.AddRange(keys.Where(m => Entry.Before.GetValueOrDefault(m) != Entry.After.GetValueOrDefault(m)).Take(1));
        return modes;
    }

    // Compare the main sentence independently of trailing glossary lines.
    public static bool IsRewrite(string before, string after)
    {
        string Main(string value) => value.Split('\n', 2)[0];
        string a = Main(before), b = Main(after);
        if (a == b || a.Length == 0 || b.Length == 0) return false;
        var parts = Diff(a, b);
        int retained = parts.Where(p => p.Kind == DiffKind.Equal).Sum(p => Tokens.Count(p.Text));
        int left = Tokens.Count(a), right = Tokens.Count(b);
        // A short effect may be extended with a new clause while retaining the original.
        return retained < .8 * Math.Min(left, right) && 2 * retained < .60 * (left + right);
    }

    private static readonly Regex Tokens = new(
        @"<[^<>\r\n]+>|【[^【】\r\n]+】|[+-]?\([+-]?\d+(?:\.\d+)?[+-]\d+(?:\.\d+)?×层数\)%?|\d+[个名](?=[<【])|" +
        @"[+-]?\d+(?:[,.]\d+)*%?\([+-]?\d+(?:[,.]\d+)*%?\)|[一两二三四五六七八九十]\([一两二三四五六七八九十]\)|" +
        @"[+-]?\d+(?:[,.]\d+)*%?(?![A-Za-z0-9])|[A-Za-z0-9]+|.",
        RegexOptions.Singleline);

    public static IReadOnlyList<DiffPart> Diff(string before, string after)
    {
        if (before == after) return [new(DiffKind.Equal, before)];
        var parts = new List<DiffPart>();
        int oldStart = 0, newStart = 0;

        void Replace(int oldEnd, int newEnd)
        {
            if (oldStart < oldEnd) parts.Add(new(DiffKind.Delete, before[oldStart..oldEnd]));
            if (newStart < newEnd) parts.Add(new(DiffKind.Insert, after[newStart..newEnd]));
        }

        if (before.Length == 0 || after.Length == 0 || (long)before.Length * after.Length > 1_000_000)
        {
            Replace(before.Length, after.Length);
            return parts;
        }
        var left = Tokens.Matches(before);
        var right = Tokens.Matches(after);
        bool Same(int i, int j) => left[i].ValueSpan.SequenceEqual(right[j].ValueSpan);
        var length = new int[left.Count + 1, right.Count + 1];
        for (int i = left.Count - 1; i >= 0; i--)
            for (int j = right.Count - 1; j >= 0; j--)
                length[i, j] = Same(i, j) ? 1 + length[i + 1, j + 1] :
                    Math.Max(length[i + 1, j], length[i, j + 1]);

        // Each common run closes a gap on both sides. Emit that gap in deletion/insertion order.
        for (int i = 0, j = 0; i < left.Count && j < right.Count;)
        {
            if (!Same(i, j))
            {
                if (length[i, j + 1] > length[i + 1, j]) j++;
                else i++;
                continue;
            }
            int start = left[i].Index, other = right[j].Index;
            do { i++; j++; } while (i < left.Count && j < right.Count && Same(i, j));
            int end = left[i - 1].Index + left[i - 1].Length;
            // Ignore isolated particles inside long replacements, keeping the two sides paired.
            if (end - start == 1 && !char.IsAsciiLetterOrDigit(before[start]) &&
                start - oldStart >= 2 && other - newStart >= 2 && i + 1 < left.Count && j + 1 < right.Count &&
                !Same(i, j + 1) && !Same(i + 1, j) && !Same(i + 1, j + 1)) continue;
            Replace(start, other);
            parts.Add(new(DiffKind.Equal, before[start..end]));
            oldStart = end;
            newStart = right[j - 1].Index + right[j - 1].Length;
        }
        Replace(before.Length, after.Length);
        MergeSplitChanges(parts);
        return parts;
    }

    private static void MergeSplitChanges(List<DiffPart> parts)
    {
        // Slide a repeated common phrase to the edge of a single insertion or deletion.
        // Only move whole tokens, so e.g. a shared "1" cannot come from the end of "11".
        for (int i = 0; i + 1 < parts.Count; i++)
        {
            var first = parts[i];
            var shared = parts[i + 1];
            if (first.Kind == shared.Kind)
            {
                parts[i] = new(first.Kind, first.Text + shared.Text);
                parts.RemoveAt(i + 1);
            }
            else
            {
                if (shared.Kind != DiffKind.Equal || i + 2 >= parts.Count || parts[i + 2].Kind != first.Kind)
                    continue;
                string last = parts[i + 2].Text;
                int boundary = last.Length - shared.Text.Length;
                if (last.EndsWith(shared.Text, StringComparison.Ordinal) &&
                    Tokens.Matches(last).Any(t => t.Index == boundary))
                    parts[i] = new(first.Kind, first.Text + shared.Text + last[..boundary]);
                else if (first.Text.StartsWith(shared.Text, StringComparison.Ordinal) &&
                         Tokens.Matches(first.Text).Any(t => t.Index + t.Length == shared.Text.Length))
                {
                    parts[i] = shared;
                    parts[i + 1] = new(first.Kind, first.Text[shared.Text.Length..] + shared.Text + last);
                }
                else continue;
                parts.RemoveAt(i + 2);
            }
            // Recheck both triples that could now overlap the merged part.
            i = Math.Max(0, i - 2) - 1;
        }
    }
}

public enum DiffKind { Equal, Delete, Insert }
public readonly record struct DiffPart(DiffKind Kind, string Text);
