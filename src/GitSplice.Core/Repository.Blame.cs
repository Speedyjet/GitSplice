using GitSplice.Core.Parsing;

namespace GitSplice.Core;

public sealed class BlameLine
{
    public int LineNumber { get; init; }
    public string Sha { get; init; } = "";
    public string Author { get; init; } = "";
    public DateTimeOffset AuthorTime { get; init; }
    public string Summary { get; init; } = "";
    public string Text { get; init; } = "";
    /// <summary>Commit and path before this change (for "blame previous revision").</summary>
    public string? PreviousSha { get; init; }
    public string? PreviousPath { get; init; }
    public bool IsUncommitted => Sha.All(character => character == '0');
    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
}

public sealed class ReflogEntry
{
    public int Index { get; init; }
    public string Selector { get; init; } = "";
    public string Sha { get; init; } = "";
    public DateTimeOffset Date { get; init; }
    /// <summary>What happened, e.g. "rebase (finish): returning to refs/heads/main".</summary>
    public string Action { get; init; } = "";
    public string Subject { get; init; } = "";
    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
    /// <summary>First word of the action: commit, checkout, rebase, reset, merge, pull...</summary>
    public string Kind => Action.Split(new[] { ' ', ':', '(' }, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}

public sealed partial class Repository
{
    /// <summary>Blame for a file at a revision (null = working copy, including uncommitted lines).</summary>
    public async Task<List<BlameLine>> BlameAsync(string path, string? revision = null)
    {
        var args = new List<string> { "blame", "--line-porcelain", "-w" };
        if (revision != null) args.Add(revision);
        args.Add("--");
        args.Add(path);
        var result = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return BlameParser.Parse(result.StdOut);
    }

    /// <summary>Commits that touched a file (follows renames).</summary>
    public Task<List<CommitInfo>> GetFileHistoryAsync(string path, int maxCount = 1000)
        => GetLogAsync(new LogOptions { AllRefs = false, Revisions = new[] { "HEAD" }, Path = path, MaxCount = maxCount });

    /// <summary>The path a file had in a given commit (handles renames while following history).</summary>
    public async Task<string> GetPathAtCommitAsync(string currentPath, string sha)
    {
        var result = await TryQueryAsync("log", "--follow", "--name-only", "--format=%H", "HEAD", "--", currentPath).ConfigureAwait(false);
        if (!result.Success) return currentPath;
        string? lastSha = null;
        foreach (var raw in result.StdOut.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length == 40 && line.All(Uri.IsHexDigit)) { lastSha = line; continue; }
            if (lastSha == sha) return line;
        }
        return currentPath;
    }

    public async Task<List<ReflogEntry>> GetReflogAsync(string refName = "HEAD", int maxCount = 500)
    {
        var result = await TryQueryAsync("log", "-g", "--date=unix", "-n", maxCount.ToString(),
            "--format=%H%x1f%gd%x1f%gs%x1f%s%x1e", refName, "--").ConfigureAwait(false);
        return result.Success ? ReflogParser.Parse(result.StdOut) : new List<ReflogEntry>();
    }
}

internal static class BlameParser
{
    public static List<BlameLine> Parse(string output)
    {
        var result = new List<BlameLine>();
        string sha = "", author = "", summary = "";
        string? prevSha = null, prevPath = null;
        long time = 0;
        int finalLine = 0;
        bool expectHeader = true;

        foreach (var raw in output.Split('\n'))
        {
            if (raw.Length == 0) continue;
            if (raw[0] == '\t')
            {
                result.Add(new BlameLine
                {
                    LineNumber = finalLine,
                    Sha = sha,
                    Author = author,
                    AuthorTime = time == 0 ? default : DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime(),
                    Summary = summary,
                    Text = raw[1..].TrimEnd('\r'),
                    PreviousSha = prevSha,
                    PreviousPath = prevPath,
                });
                expectHeader = true;
                prevSha = null; prevPath = null;
                continue;
            }
            if (expectHeader)
            {
                var parts = raw.Split(' ');
                if (parts.Length >= 3 && parts[0].Length >= 40)
                {
                    sha = parts[0];
                    int.TryParse(parts[2], out finalLine);
                    expectHeader = false;
                    continue;
                }
            }
            var spaceIndex = raw.IndexOf(' ');
            var key = spaceIndex < 0 ? raw : raw[..spaceIndex];
            var value = spaceIndex < 0 ? "" : raw[(spaceIndex + 1)..];
            switch (key)
            {
                case "author": author = value; break;
                case "author-time": long.TryParse(value, out time); break;
                case "summary": summary = value; break;
                case "previous":
                    var previousParts = value.Split(' ', 2);
                    prevSha = previousParts[0];
                    prevPath = previousParts.Length > 1 ? previousParts[1] : null;
                    break;
            }
        }
        return result;
    }
}

internal static class ReflogParser
{
    public static List<ReflogEntry> Parse(string output)
    {
        var list = new List<ReflogEntry>();
        int index = 0;
        foreach (var raw in output.Split('\x1e'))
        {
            var record = raw.Trim('\n', '\r');
            if (record.Length == 0) continue;
            var fields = record.Split('\x1f');
            if (fields.Length < 4) continue;
            // %gd with --date=unix looks like HEAD@{1733961234}
            var unixTime = TextParsing.NumberInSelector(fields[1]);
            var date = unixTime.HasValue ? DateTimeOffset.FromUnixTimeSeconds(unixTime.Value).ToLocalTime() : default;
            var name = TextParsing.SelectorRefName(fields[1]);
            list.Add(new ReflogEntry
            {
                Index = index,
                Selector = $"{name}@{{{index}}}",
                Sha = fields[0],
                Date = date,
                Action = fields[2],
                Subject = fields[3],
            });
            index++;
        }
        return list;
    }
}
