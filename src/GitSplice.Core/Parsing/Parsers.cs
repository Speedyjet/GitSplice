using System.Globalization;

namespace GitSplice.Core.Parsing;

internal static class LogParser
{
    // Fields separated by \x1f, records by \x1e.
    public const string Format = "%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%cn%x1f%ct%x1f%s%x1e";

    public static List<CommitInfo> Parse(string output)
    {
        var list = new List<CommitInfo>();
        foreach (var raw in output.Split('\x1e'))
        {
            var record = raw.Trim('\n', '\r');
            if (record.Length == 0) continue;
            var fields = record.Split('\x1f');
            if (fields.Length < 8) continue;
            list.Add(new CommitInfo
            {
                Sha = fields[0],
                Parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                AuthorName = fields[2],
                AuthorEmail = fields[3],
                AuthorDate = FromUnix(fields[4]),
                CommitterName = fields[5],
                CommitDate = FromUnix(fields[6]),
                Subject = fields[7],
            });
        }
        return list;
    }

    public static DateTimeOffset FromUnix(string unixSeconds)
        => long.TryParse(unixSeconds.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime()
            : default;
}

internal static class StatusParser
{
    /// <summary>Parses `git status --porcelain=v2 -z --branch`.</summary>
    public static RepositoryStatus Parse(string output)
    {
        var tokens = output.Split('\0');
        var files = new List<FileStatusEntry>();
        string? head = null, headOid = null, upstream = null;
        int ahead = 0, behind = 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Length == 0) continue;
            switch (token[0])
            {
                case '#':
                    if (token.StartsWith("# branch.oid ")) headOid = token[13..];
                    else if (token.StartsWith("# branch.head ")) head = token[14..];
                    else if (token.StartsWith("# branch.upstream ")) upstream = token[18..];
                    else if (token.StartsWith("# branch.ab "))
                    {
                        var parts = token[12..].Split(' ');
                        if (parts.Length == 2)
                        {
                            int.TryParse(parts[0].TrimStart('+'), out ahead);
                            int.TryParse(parts[1].TrimStart('-'), out behind);
                        }
                    }
                    break;
                case '1':
                {
                    var fields = token.Split(' ', 9);
                    if (fields.Length < 9) break;
                    files.Add(new FileStatusEntry
                    {
                        Index = fields[1][0], WorkTree = fields[1][1],
                        IsSubmodule = fields[2].StartsWith('S'),
                        Path = fields[8],
                    });
                    break;
                }
                case '2':
                {
                    var fields = token.Split(' ', 10);
                    if (fields.Length < 10) break;
                    var orig = i + 1 < tokens.Length ? tokens[++i] : null;
                    files.Add(new FileStatusEntry
                    {
                        Index = fields[1][0], WorkTree = fields[1][1],
                        IsSubmodule = fields[2].StartsWith('S'),
                        Path = fields[9], OrigPath = orig,
                    });
                    break;
                }
                case 'u':
                {
                    var fields = token.Split(' ', 11);
                    if (fields.Length < 11) break;
                    files.Add(new FileStatusEntry
                    {
                        Index = fields[1][0], WorkTree = fields[1][1],
                        IsConflict = true, ConflictCode = fields[1],
                        IsSubmodule = fields[2].StartsWith('S'),
                        Path = fields[10],
                    });
                    break;
                }
                case '?':
                    files.Add(new FileStatusEntry { Path = token[2..], IsUntracked = true, Index = '?', WorkTree = '?' });
                    break;
                case '!':
                    files.Add(new FileStatusEntry { Path = token[2..], IsIgnored = true, Index = '!', WorkTree = '!' });
                    break;
            }
        }

        return new RepositoryStatus
        {
            BranchHead = head, HeadSha = headOid, Upstream = upstream,
            Ahead = ahead, Behind = behind,
            Files = files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }
}

internal static class RefParser
{
    public const string Format =
        "%(refname)%1f%(objectname)%1f%(*objectname)%1f%(upstream:short)%1f%(upstream:track,nobracket)%1f%(HEAD)%1f%(worktreepath)%1f%(committerdate:unix)%1f%(contents:subject)%1e";

    public static List<GitRef> Parse(string output, string? currentWorktree)
    {
        var list = new List<GitRef>();
        foreach (var raw in output.Split('\x1e'))
        {
            var record = raw.Trim('\n', '\r');
            if (record.Length == 0) continue;
            var fields = record.Split('\x1f');
            if (fields.Length < 9) continue;
            var full = fields[0];
            RefKind kind; string name;
            if (full.StartsWith("refs/heads/")) { kind = RefKind.LocalBranch; name = full[11..]; }
            else if (full.StartsWith("refs/remotes/")) { kind = RefKind.RemoteBranch; name = full[13..]; }
            else if (full.StartsWith("refs/tags/")) { kind = RefKind.Tag; name = full[10..]; }
            else if (full == "refs/stash") { kind = RefKind.Stash; name = "stash"; }
            else { kind = RefKind.Other; name = full; }

            if (kind == RefKind.RemoteBranch && name.EndsWith("/HEAD")) continue; // symbolic origin/HEAD

            int ahead = 0, behind = 0; bool gone = false;
            var track = fields[4];
            if (track == "gone") gone = true;
            else
            {
                // "ahead 2", "behind 1" or "ahead 2, behind 1"
                ahead = TextParsing.NumberAfter(track, "ahead") ?? 0;
                behind = TextParsing.NumberAfter(track, "behind") ?? 0;
            }

            var worktree = string.IsNullOrEmpty(fields[6]) ? null : PathUtil.Normalize(fields[6]);
            list.Add(new GitRef
            {
                FullName = full,
                Name = name,
                Kind = kind,
                Sha = string.IsNullOrEmpty(fields[2]) ? fields[1] : fields[2],
                Upstream = string.IsNullOrEmpty(fields[3]) ? null : fields[3],
                Ahead = ahead, Behind = behind, UpstreamGone = gone,
                IsHead = fields[5] == "*",
                WorktreePath = worktree,
                CommitDate = LogParser.FromUnix(fields[7]),
                Subject = fields[8],
            });
        }
        return list;
    }
}

internal static class WorktreeParser
{
    /// <summary>Parses `git worktree list --porcelain` (newline mode) or with -z (NUL mode).</summary>
    public static List<WorktreeInfo> Parse(string output, bool nulSeparated)
    {
        var lines = nulSeparated ? output.Split('\0') : output.Replace("\r\n", "\n").Split('\n');
        var result = new List<WorktreeInfo>();
        Dictionary<string, string?>? current = null;

        void Flush()
        {
            if (current == null || !current.ContainsKey("worktree")) { current = null; return; }
            var branch = current.GetValueOrDefault("branch");
            if (branch != null && branch.StartsWith("refs/heads/")) branch = branch[11..];
            result.Add(new WorktreeInfo
            {
                Path = PathUtil.Normalize(current["worktree"]!),
                HeadSha = current.GetValueOrDefault("HEAD"),
                Branch = branch,
                IsDetached = current.ContainsKey("detached"),
                IsBare = current.ContainsKey("bare"),
                IsLocked = current.ContainsKey("locked"),
                LockReason = current.GetValueOrDefault("locked"),
                IsPrunable = current.ContainsKey("prunable"),
                PrunableReason = current.GetValueOrDefault("prunable"),
                IsMain = result.Count == 0,
            });
            current = null;
        }

        foreach (var line in lines)
        {
            if (line.Length == 0) { Flush(); continue; }
            current ??= new Dictionary<string, string?>();
            var spaceIndex = line.IndexOf(' ');
            var key = spaceIndex < 0 ? line : line[..spaceIndex];
            var value = spaceIndex < 0 ? null : line[(spaceIndex + 1)..];
            if (key == "worktree" && current.ContainsKey("worktree")) { Flush(); current = new(); }
            current[key] = value;
        }
        Flush();
        return result;
    }
}

internal static class NameStatusParser
{
    /// <summary>Parses `--name-status -z` output.</summary>
    public static List<ChangedFile> Parse(string output)
    {
        var fields = output.Split('\0');
        var list = new List<ChangedFile>();
        for (int i = 0; i < fields.Length; i++)
        {
            var status = fields[i].Trim('\n');
            if (status.Length == 0) continue;
            // diff-tree may print the commit sha first when --no-commit-id is missing; skip 40-hex tokens.
            if (status.Length >= 40 && status.All(Uri.IsHexDigit)) continue;
            var kindChar = status[0];
            int.TryParse(status.Length > 1 ? status[1..] : "0", out var score);
            if (kindChar is 'R' or 'C')
            {
                if (i + 2 >= fields.Length) break;
                var oldPath = fields[++i];
                var newPath = fields[++i];
                list.Add(new ChangedFile(kindChar == 'R' ? ChangeKind.Renamed : ChangeKind.Copied, newPath, oldPath, score));
            }
            else
            {
                if (i + 1 >= fields.Length) break;
                var path = fields[++i];
                var kind = kindChar switch
                {
                    'A' => ChangeKind.Added,
                    'M' => ChangeKind.Modified,
                    'D' => ChangeKind.Deleted,
                    'T' => ChangeKind.TypeChanged,
                    'U' => ChangeKind.Unmerged,
                    _ => ChangeKind.Unknown,
                };
                list.Add(new ChangedFile(kind, path, null));
            }
        }
        return list;
    }
}

public static class PathUtil
{
    public static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        var normalized = path.Replace('/', Path.DirectorySeparatorChar);
        try { normalized = Path.GetFullPath(normalized); } catch { }
        if (normalized.Length > 3) normalized = normalized.TrimEnd(Path.DirectorySeparatorChar);
        return normalized;
    }

    public static bool Same(string? first, string? second)
    {
        if (first == null || second == null) return false;
        var comparison = GitRunner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Normalize(first), Normalize(second), comparison);
    }

    /// <summary>Quote a path for use inside a POSIX shell command run by git (works with Git for Windows sh).</summary>
    public static string ShellQuote(string path)
    {
        var posixPath = path.Replace('\\', '/');
        return "'" + posixPath.Replace("'", "'\\''") + "'";
    }
}
