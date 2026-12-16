using System.Globalization;

namespace GitSplice.Core.Parsing;

/// <summary>Small, explicit parsers for the fixed text formats git prints (instead of regular expressions).</summary>
public static class TextParsing
{
    /// <summary>A line range from a hunk header, e.g. "-12,3" or "+7" (count defaults to 1).</summary>
    public readonly record struct LineRange(int Start, int Count);

    /// <summary>
    /// Parses a unified diff hunk header: "@@ -oldStart[,oldCount] +newStart[,newCount] @@ optional context".
    /// </summary>
    public static bool TryParseHunkHeader(string line, out LineRange oldRange, out LineRange newRange)
    {
        oldRange = default;
        newRange = default;
        const string marker = "@@";
        if (!line.StartsWith(marker + " ", StringComparison.Ordinal)) return false;

        var closingMarker = line.IndexOf(" " + marker, marker.Length, StringComparison.Ordinal);
        if (closingMarker < 0) return false;

        var ranges = line[(marker.Length + 1)..closingMarker].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return ranges.Length == 2
               && TryParseRange(ranges[0], '-', out oldRange)
               && TryParseRange(ranges[1], '+', out newRange);
    }

    private static bool TryParseRange(string text, char sign, out LineRange range)
    {
        range = default;
        if (text.Length < 2 || text[0] != sign) return false;
        var parts = text[1..].Split(',');
        if (parts.Length > 2 || !TryParseCount(parts[0], out var start)) return false;
        var count = 1;
        if (parts.Length == 2 && !TryParseCount(parts[1], out count)) return false;
        range = new LineRange(start, count);
        return true;
    }

    private static bool TryParseCount(string text, out int value)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Splits a "diff --git a/old/path b/new/path" header into its two paths.
    /// The last " b/" is used as the separator, so paths that contain " b/" in the middle stay intact
    /// when both sides are the same file.
    /// </summary>
    public static bool TryParseDiffGitHeader(string line, out string oldPath, out string newPath)
    {
        oldPath = newPath = "";
        const string prefix = "diff --git a/";
        const string separator = " b/";
        var text = line.TrimEnd('\r');
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var rest = text[prefix.Length..];

        // Same path on both sides (the common case): "X b/X" has the separator exactly in the middle.
        if ((rest.Length - separator.Length) % 2 == 0)
        {
            var half = (rest.Length - separator.Length) / 2;
            if (rest.Substring(half, separator.Length) == separator && rest[..half] == rest[(half + separator.Length)..])
            {
                oldPath = newPath = rest[..half];
                return true;
            }
        }

        var separatorIndex = rest.LastIndexOf(separator, StringComparison.Ordinal);
        if (separatorIndex < 0) return false;
        oldPath = rest[..separatorIndex];
        newPath = rest[(separatorIndex + separator.Length)..];
        return true;
    }

    /// <summary>The number following a word, e.g. NumberAfter("ahead 2, behind 1", "behind") == 1.</summary>
    public static int? NumberAfter(string text, string word)
    {
        var wordIndex = text.IndexOf(word + " ", StringComparison.Ordinal);
        if (wordIndex < 0) return null;
        var digitsStart = wordIndex + word.Length + 1;
        var digitsEnd = digitsStart;
        while (digitsEnd < text.Length && char.IsAsciiDigit(text[digitsEnd])) digitsEnd++;
        return digitsEnd > digitsStart && int.TryParse(text[digitsStart..digitsEnd], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    /// <summary>The number inside "@{...}" of a reflog selector, e.g. "stash@{3}" or "HEAD@{1733961234}".</summary>
    public static long? NumberInSelector(string selector)
    {
        var open = selector.IndexOf("@{", StringComparison.Ordinal);
        if (open < 0) return null;
        var digitsStart = open + 2;
        var close = selector.IndexOf('}', digitsStart);
        if (close <= digitsStart) return null;
        return long.TryParse(selector[digitsStart..close], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    /// <summary>The part of a reflog selector before "@{": "HEAD@{2}" → "HEAD".</summary>
    public static string SelectorRefName(string selector)
    {
        var open = selector.IndexOf("@{", StringComparison.Ordinal);
        return open < 0 ? selector : selector[..open];
    }

    /// <summary>Parses "git version 2.45.1.windows.1" (any text whose first word with digits is the version).</summary>
    public static Version ParseGitVersion(string text)
    {
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (word.Length == 0 || !char.IsAsciiDigit(word[0])) continue;
            var numbers = new List<int>();
            foreach (var part in word.Split('.'))
            {
                if (numbers.Count == 3 || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) break;
                numbers.Add(number);
            }
            if (numbers.Count >= 2) return new Version(numbers[0], numbers[1], numbers.Count > 2 ? numbers[2] : 0);
        }
        return new Version(0, 0);
    }
}
