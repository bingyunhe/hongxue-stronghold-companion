// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Collections.Frozen;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using System.Runtime.CompilerServices;
using System.Text;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

/// <summary>
/// Search by name or pinyin initials (冻河 ← "dh", 集结指示 ← "jjzs"). The initials come from data/search_keys.json,
/// built by data/build_search_keys.py. Player-written lineup names use the bundled character initials.
/// </summary>
public static class SearchMatch
{
    public sealed class Index(IReadOnlyDictionary<string, string> initials, string hanInitials)
    {
        internal readonly FrozenDictionary<string, string> Initials = initials.ToFrozenDictionary(StringComparer.Ordinal);
        internal readonly string Han = hanInitials;
        internal readonly ConditionalWeakTable<string, string> LineupKeys = new();
    }

    private static Index _current = new(FrozenDictionary<string, string>.Empty, "");
    public static Index Current => Volatile.Read(ref _current);
    public static void Apply(Index index) => Volatile.Write(ref _current, index);
    public static void Load(IReadOnlyDictionary<string, string> initials) => Apply(new(initials, Current.Han));

    public static Index Read(DataAssetResolver resolver) => Read(resolver.RequirePath("search_keys.json"));
    public static void LoadFile(DataAssetResolver resolver) => Apply(Read(resolver));

    private static Index Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = doc.RootElement.GetProperty("initials");
        return new(map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal),
            doc.RootElement.TryGetProperty("hanInitials", out var han) ? han.GetString() ?? "" : "");
    }

    public static void LoadFile(string path)
    {
        try { Apply(Read(path)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException)
        {
            AppLogger.Warn("SearchMatch", $"Failed to load {path}: {ex.Message}");
        }
    }

    public static string InitialsOf(string text) => Current.Initials.GetValueOrDefault(text, "");

    public static Operator? ExactOrOnlyOperator(IEnumerable<Operator> visible, string query)
    {
        query = query.Trim();
        Operator? single = null;
        int count = 0;
        foreach (var op in visible)
        {
            if (string.Equals(query, op.Name, StringComparison.OrdinalIgnoreCase)) return op;
            single = op;
            count++;
        }
        return count == 1 ? single : null;
    }

    public static bool MatchesLineupName(string query, string name)
    {
        var index = Current;
        if (Matches(index, query, [name])) return true;
        var prefix = query.Replace(" ", "").Trim();
        if (prefix.Length == 0 || !prefix.All(char.IsAsciiLetterOrDigit)) return false;
        var key = index.LineupKeys.GetValue(name, value =>
        {
            var initials = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (char.IsAsciiLetterOrDigit(c)) initials.Append(c);
                else if ((uint)(c - 0x3400) < index.Han.Length && index.Han[c - 0x3400] != '.')
                    initials.Append(index.Han[c - 0x3400]);
            }
            return initials.ToString();
        });
        return key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <paramref name="query"/> is empty, part of any text, or the start of any text's initials.</summary>
    public static bool Matches(string query, params string?[] texts) => Matches(Current, query, texts);

    private static bool Matches(Index index, string query, string?[] texts)
    {
        query = query.Trim();
        if (query.Length == 0) return true;
        var compactQuery = query.Replace("·", "");
        var prefix = query.Replace(" ", "");
        var latin = prefix.Length > 0 && prefix.All(char.IsAsciiLetterOrDigit);
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
            if (text.Contains('·') && text.Replace("·", "").Contains(compactQuery, StringComparison.OrdinalIgnoreCase)) return true;
            if (latin && index.Initials.GetValueOrDefault(text, "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
