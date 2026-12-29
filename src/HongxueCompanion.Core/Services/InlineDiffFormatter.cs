using System.Text.RegularExpressions;

namespace HongxueCompanion.Core.Services;

public readonly record struct InlineDiffPart(string Text, bool IsElite = false);
public sealed record InlineComparison(IReadOnlyList<InlineDiffPart> Body, string? Addition = null, bool IsUnlock = false);

public static partial class InlineDiffFormatter
{
    // Each named group represents one family of interchangeable terms.
    [GeneratedRegex(@"(?<number>[+-]?[0-9]+(?:\.[0-9]+)?%?)" +
        @"|(?<basis>价格|等级)(?<twice>2倍|两倍)?(?=的(?:【[^【】\r\n]+】)*层数)" +
        @"|(?<tag>【[^【】\r\n]+】)+" +
        @"|(?<speed>(?:略微|小幅度|一定程度|较大幅度|大幅度)?缩短)" +
        @"|(?<force>小力|中等力度|较大力|大力)|(?<range>(?:大幅度)?扩大)" +
        @"|(?<jump>(?:以短暂间隔)?跳跃)|(?<effect>则?附带)")]
    private static partial Regex Tokens();

    private static bool IsChineseNumber(char value) => "一两二三四五六七八九十".Contains(value);

    public static InlineComparison? FormatRich(string normal, string elite)
    {
        if (Format(normal, elite) is { } body) return new(body);
        if (string.IsNullOrWhiteSpace(normal) || string.IsNullOrWhiteSpace(elite)) return null;
        if (normal == "未解锁") return new([], elite, IsUnlock: true);

        for (int i = 0; i < elite.Length; i++)
        {
            if (elite[i] is not ('；' or '，' or '。' or '\n')) continue;
            var before = elite[..i].Trim();
            var after = elite[(i + 1)..].Trim();
            if (before.Length == 0 || after.Length == 0) continue;
            if (elite[i] == '。' && normal.EndsWith('。')) before += '。';
            if (before == normal) return new([new(normal)], after);
            if (Format(normal, after) is { } suffix) return new(suffix, before);
            if (Format(normal, before) is { } prefix) return new(prefix, after);
        }
        return null;
    }

    /// <summary>Null means the two descriptions need separate lines.</summary>
    public static IReadOnlyList<InlineDiffPart>? Format(string normal, string elite)
    {
        var parts = FormatBody(normal, elite);
        if (parts != null || !elite.EndsWith('）')) return parts;

        // Strip at most one complete elite-only note. The rest must match on its own.
        int start = elite.LastIndexOf('（');
        if (start <= 0 || normal.AsSpan().EndsWith(elite.AsSpan(start))) return null;
        var note = elite.AsSpan(start + 1, elite.Length - start - 2);
        if (note.IsWhiteSpace() || note.Contains('）')) return null;
        var body = FormatBody(normal, elite[..start]);
        return body == null ? null : [.. body, new($"({note})", IsElite: true)];
    }

    private static IReadOnlyList<InlineDiffPart>? FormatBody(string normal, string elite)
    {
        if (normal == elite) return [new(normal)];
        if (normal.Length == elite.Length)
        {
            int i = normal.AsSpan().CommonPrefixLength(elite);
            if (IsChineseNumber(normal[i]) && IsChineseNumber(elite[i]))
            {
                // Only one isolated numeral may differ. Do not split 十一 or 二十.
                if (normal.LastIndexOf('【', i) > normal.LastIndexOf('】', i) ||
                    i > 0 && IsChineseNumber(normal[i - 1]) ||
                    i + 1 < normal.Length && IsChineseNumber(normal[i + 1]) ||
                    !normal.AsSpan(i + 1).SequenceEqual(elite.AsSpan(i + 1))) return null;
                return [new(normal[..(i + 1)]), new($"({elite[i]})", true), new(normal[(i + 1)..])];
            }
        }
        var left = Tokens().Matches(normal);
        var right = Tokens().Matches(elite);
        if (left.Count != right.Count) return null;

        var parts = new List<InlineDiffPart>();
        int start = 0, otherStart = 0;
        for (int i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!normal.AsSpan(start, a.Index - start).SequenceEqual(elite.AsSpan(otherStart, b.Index - otherStart))) return null;
            if (a.Index > start) parts.Add(new(normal[start..a.Index]));
            start = a.Index + a.Length;
            otherStart = b.Index + b.Length;
            parts.Add(new(a.Value));
            if (a.Value == b.Value) continue;
            var category = a.Groups.Values.Skip(1).First(group => group.Success).Name;
            if (!b.Groups[category].Success || a.Value.EndsWith('%') != b.Value.EndsWith('%')) return null;
            if (category == "tag")
            {
                if (!Tags(a).SequenceEqual(Tags(b))) return null;
                continue;
            }
            if (category == "basis")
            {
                if (a.Value != b.Groups["basis"].Value || !b.Groups["twice"].Success) return null;
                parts.Add(new($"({b.Groups["twice"].Value})", true));
                continue;
            }
            parts.Add(new($"({b.Value})", true));
        }
        if (!normal.AsSpan(start).SequenceEqual(elite.AsSpan(otherStart))) return null;
        if (start < normal.Length) parts.Add(new(normal[start..]));
        return parts;

        static IEnumerable<string> Tags(Match match) =>
            match.Groups["tag"].Captures.Select(c => c.Value).Order(StringComparer.Ordinal);
    }
}
