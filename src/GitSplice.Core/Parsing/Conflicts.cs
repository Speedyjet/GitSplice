using System.Text;

namespace GitSplice.Core.Parsing;

public enum ConflictChoice { Unresolved, Ours, Theirs, OursThenTheirs, TheirsThenOurs, Base, Custom }

public abstract class ConflictSegment { }

public sealed class CommonSegment : ConflictSegment
{
    public string Text { get; init; } = "";
}

public sealed class ConflictBlock : ConflictSegment
{
    public int Index { get; init; }
    public string Ours { get; init; } = "";
    public string? Base { get; init; }
    public string Theirs { get; init; } = "";
    public string OursLabel { get; init; } = "";
    public string TheirsLabel { get; init; } = "";
    public ConflictChoice Choice { get; set; } = ConflictChoice.Unresolved;
    public string? CustomText { get; set; }

    public string Resolved => Choice switch
    {
        ConflictChoice.Ours => Ours,
        ConflictChoice.Theirs => Theirs,
        ConflictChoice.OursThenTheirs => Ours + Theirs,
        ConflictChoice.TheirsThenOurs => Theirs + Ours,
        ConflictChoice.Base => Base ?? "",
        ConflictChoice.Custom => CustomText ?? "",
        _ => throw new InvalidOperationException("Conflict is not resolved"),
    };
}

/// <summary>Parses files containing conflict markers (merge or diff3/zdiff3 style).</summary>
public static class ConflictParser
{
    public static List<ConflictSegment> Parse(string content)
    {
        var segments = new List<ConflictSegment>();
        var common = new StringBuilder();
        StringBuilder? ours = null, @base = null, theirs = null;
        string oursLabel = "", theirsLabel = "";
        int state = 0; // 0 common, 1 ours, 2 base, 3 theirs
        int index = 0;

        foreach (var line in SplitKeepEndings(content))
        {
            var bare = line.TrimEnd('\r', '\n');
            if (state == 0 && IsMarker(bare, '<'))
            {
                if (common.Length > 0) { segments.Add(new CommonSegment { Text = common.ToString() }); common.Clear(); }
                ours = new StringBuilder(); @base = null; theirs = new StringBuilder();
                oursLabel = bare.Length > 8 ? bare[8..] : "";
                state = 1;
                continue;
            }
            if (state == 1 && IsMarker(bare, '|')) { @base = new StringBuilder(); state = 2; continue; }
            if ((state == 1 || state == 2) && IsMarker(bare, '=') && bare.Length == 7) { state = 3; continue; }
            if (state == 3 && IsMarker(bare, '>'))
            {
                theirsLabel = bare.Length > 8 ? bare[8..] : "";
                segments.Add(new ConflictBlock
                {
                    Index = index++,
                    Ours = ours!.ToString(),
                    Base = @base?.ToString(),
                    Theirs = theirs!.ToString(),
                    OursLabel = oursLabel,
                    TheirsLabel = theirsLabel,
                });
                state = 0;
                continue;
            }

            switch (state)
            {
                case 0: common.Append(line); break;
                case 1: ours!.Append(line); break;
                case 2: @base!.Append(line); break;
                case 3: theirs!.Append(line); break;
            }
        }

        if (state != 0)
        {
            // Unterminated conflict: treat the rest as plain text so nothing is lost.
            common.Append("<<<<<<< ").Append(oursLabel).Append('\n').Append(ours);
            if (@base != null) common.Append("|||||||\n").Append(@base);
            if (state == 3) common.Append("=======\n").Append(theirs);
        }
        if (common.Length > 0) segments.Add(new CommonSegment { Text = common.ToString() });
        return segments;
    }

    public static bool HasConflictMarkers(string content)
        => SplitKeepEndings(content).Any(line => IsMarker(line.TrimEnd('\r', '\n'), '<'));

    public static string Compose(IEnumerable<ConflictSegment> segments)
    {
        var sb = new StringBuilder();
        foreach (var segment in segments)
        {
            if (segment is CommonSegment common) sb.Append(common.Text);
            else if (segment is ConflictBlock block) sb.Append(block.Resolved);
        }
        return sb.ToString();
    }

    private static bool IsMarker(string line, char character)
    {
        if (line.Length < 7) return false;
        for (int i = 0; i < 7; i++) if (line[i] != character) return false;
        return line.Length == 7 || line[7] == ' ';
    }

    internal static IEnumerable<string> SplitKeepEndings(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                yield return text.Substring(start, i - start + 1);
                start = i + 1;
            }
        }
        if (start < text.Length) yield return text[start..];
    }
}
