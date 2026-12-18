using System.Text.RegularExpressions;

namespace HongxueCompanion.Core.Services;

public readonly record struct InlineDiffPart(string Text, bool IsElite = false);

public static partial class InlineDiffFormatter
{
    [GeneratedRegex(@"([+-]?[0-9]+(?:\.[0-9]+)?%?)")]
    private static partial Regex Number();

    private static bool IsChineseNumber(char value) => "一两二三四五六七八九十".Contains(value);

    /// <summary>Null means the two descriptions need separate lines.</summary>
    public static IReadOnlyList<InlineDiffPart>? Format(string normal, string elite)
    {
        if (normal == elite) return [new(normal)];
        if (normal.Length == elite.Length)
        {
            int i = normal.AsSpan().CommonPrefixLength(elite);
            if (IsChineseNumber(normal[i]) && IsChineseNumber(elite[i]))
            {
                // Only one isolated numeral may differ. Do not split 十一 or 二十.
                if (i > 0 && IsChineseNumber(normal[i - 1]) ||
                    i + 1 < normal.Length && IsChineseNumber(normal[i + 1]) ||
                    !normal.AsSpan(i + 1).SequenceEqual(elite.AsSpan(i + 1))) return null;
                return [new(normal[..(i + 1)]), new($"({elite[i]})", true), new(normal[(i + 1)..])];
            }
        }
        var left = Number().Split(normal);
        var right = Number().Split(elite);
        if (left.Length != right.Length) return null;

        var parts = new List<InlineDiffPart>();
        for (int i = 0; i < left.Length; i++)
        {
            if (left[i].Length > 0) parts.Add(new(left[i]));
            if (left[i] == right[i]) continue;
            if (i % 2 == 0 || left[i].EndsWith('%') != right[i].EndsWith('%')) return null;
            parts.Add(new($"({right[i]})", true));
        }
        return parts;
    }
}
