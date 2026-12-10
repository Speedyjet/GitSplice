using System.Globalization;
using System.Text.RegularExpressions;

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
            var rec = raw.Trim('\n', '\r');
            if (rec.Length == 0) continue;
            var f = rec.Split('\x1f');
            if (f.Length < 8) continue;
            list.Add(new CommitInfo
            {
                Sha = f[0],
                Parents = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                AuthorName = f[2],
                AuthorEmail = f[3],
                AuthorDate = FromUnix(f[4]),
                CommitterName = f[5],
                CommitDate = FromUnix(f[6]),
                Subject = f[7],
            });
        }
        return list;
    }

    public static DateTimeOffset FromUnix(string s)
        => long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
            ? DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime()
            : default;
}

internal static class StatusParser
{
    /// <summary>Parses `git status --porcelain=v2 -z --branch`.</summary>
    public static RepositoryStatus Parse(string output)
    {
        var tokens = output.Split('\0');
        var files = new List<FileStatusEntry>();
        string? head = null, oid = null, upstream = null;
        int ahead = 0, behind = 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            var t = tokens[i];
            if (t.Length == 0) continue;
            switch (t[0])
            {
                case '#':
                    if (t.StartsWith("# branch.oid ")) oid = t[13..];
                    else if (t.StartsWith("# branch.head ")) head = t[14..];
                    else if (t.StartsWith("# branch.upstream ")) upstream = t[18..];
                    else if (t.StartsWith("# branch.ab "))
                    {
                        var parts = t[12..].Split(' ');
                        if (parts.Length == 2)
                        {
                            int.TryParse(parts[0].TrimStart('+'), out ahead);
                            int.TryParse(parts[1].TrimStart('-'), out behind);
                        }
                    }
                    break;
                case '1':
                {
                    var f = t.Split(' ', 9);
                    if (f.Length < 9) break;
                    files.Add(new FileStatusEntry
                    {
                        Index = f[1][0], WorkTree = f[1][1],
                        IsSubmodule = f[2].StartsWith('S'),
                        Path = f[8],
                    });
                    break;
                }
                case '2':
                {
                    var f = t.Split(' ', 10);
                    if (f.Length < 10) break;
                    var orig = i + 1 < tokens.Length ? tokens[++i] : null;
                    files.Add(new FileStatusEntry
                    {
                        Index = f[1][0], WorkTree = f[1][1],
                        IsSubmodule = f[2].StartsWith('S'),
                        Path = f[9], OrigPath = orig,
                    });
                    break;
                }
                case 'u':
                {
                    var f = t.Split(' ', 11);
                    if (f.Length < 11) break;
                    files.Add(new FileStatusEntry
                    {
                        Index = f[1][0], WorkTree = f[1][1],
                        IsConflict = true, ConflictCode = f[1],
                        IsSubmodule = f[2].StartsWith('S'),
                        Path = f[10],
                    });
                    break;
                }
                case '?':
                    files.Add(new FileStatusEntry { Path = t[2..], IsUntracked = true, Index = '?', WorkTree = '?' });
                    break;
                case '!':
                    files.Add(new FileStatusEntry { Path = t[2..], IsIgnored = true, Index = '!', WorkTree = '!' });
                    break;
            }
        }

        return new RepositoryStatus
        {
            BranchHead = head, HeadSha = oid, Upstream = upstream,
            Ahead = ahead, Behind = behind,
            Files = files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList(),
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
            var rec = raw.Trim('\n', '\r');
            if (rec.Length == 0) continue;
            var f = rec.Split('\x1f');
            if (f.Length < 9) continue;
            var full = f[0];
            RefKind kind; string name;
            if (full.StartsWith("refs/heads/")) { kind = RefKind.LocalBranch; name = full[11..]; }
            else if (full.StartsWith("refs/remotes/")) { kind = RefKind.RemoteBranch; name = full[13..]; }
            else if (full.StartsWith("refs/tags/")) { kind = RefKind.Tag; name = full[10..]; }
            else if (full == "refs/stash") { kind = RefKind.Stash; name = "stash"; }
            else { kind = RefKind.Other; name = full; }

            if (kind == RefKind.RemoteBranch && name.EndsWith("/HEAD")) continue; // symbolic origin/HEAD

            int ahead = 0, behind = 0; bool gone = false;
            var track = f[4];
            if (track == "gone") gone = true;
            else
            {
                var ma = Regex.Match(track, @"ahead (\d+)");
                var mb = Regex.Match(track, @"behind (\d+)");
                if (ma.Success) ahead = int.Parse(ma.Groups[1].Value);
                if (mb.Success) behind = int.Parse(mb.Groups[1].Value);
            }

            var wt = string.IsNullOrEmpty(f[6]) ? null : PathUtil.Normalize(f[6]);
            list.Add(new GitRef
            {
                FullName = full,
                Name = name,
                Kind = kind,
                Sha = string.IsNullOrEmpty(f[2]) ? f[1] : f[2],
                Upstream = string.IsNullOrEmpty(f[3]) ? null : f[3],
                Ahead = ahead, Behind = behind, UpstreamGone = gone,
                IsHead = f[5] == "*",
                WorktreePath = wt,
                CommitDate = LogParser.FromUnix(f[7]),
                Subject = f[8],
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
        Dictionary<string, string?>? cur = null;

        void Flush()
        {
            if (cur == null || !cur.ContainsKey("worktree")) { cur = null; return; }
            var branch = cur.GetValueOrDefault("branch");
            if (branch != null && branch.StartsWith("refs/heads/")) branch = branch[11..];
            result.Add(new WorktreeInfo
            {
                Path = PathUtil.Normalize(cur["worktree"]!),
                HeadSha = cur.GetValueOrDefault("HEAD"),
                Branch = branch,
                IsDetached = cur.ContainsKey("detached"),
                IsBare = cur.ContainsKey("bare"),
                IsLocked = cur.ContainsKey("locked"),
                LockReason = cur.GetValueOrDefault("locked"),
                IsPrunable = cur.ContainsKey("prunable"),
                PrunableReason = cur.GetValueOrDefault("prunable"),
                IsMain = result.Count == 0,
            });
            cur = null;
        }

        foreach (var line in lines)
        {
            if (line.Length == 0) { Flush(); continue; }
            cur ??= new Dictionary<string, string?>();
            var sp = line.IndexOf(' ');
            var key = sp < 0 ? line : line[..sp];
            var value = sp < 0 ? null : line[(sp + 1)..];
            if (key == "worktree" && cur.ContainsKey("worktree")) { Flush(); cur = new(); }
            cur[key] = value;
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
        var t = output.Split('\0');
        var list = new List<ChangedFile>();
        for (int i = 0; i < t.Length; i++)
        {
            var status = t[i].Trim('\n');
            if (status.Length == 0) continue;
            // diff-tree may print the commit sha first when --no-commit-id is missing; skip 40-hex tokens.
            if (status.Length >= 40 && status.All(Uri.IsHexDigit)) continue;
            var kindChar = status[0];
            int.TryParse(status.Length > 1 ? status[1..] : "0", out var score);
            if (kindChar is 'R' or 'C')
            {
                if (i + 2 >= t.Length) break;
                var oldPath = t[++i];
                var newPath = t[++i];
                list.Add(new ChangedFile(kindChar == 'R' ? ChangeKind.Renamed : ChangeKind.Copied, newPath, oldPath, score));
            }
            else
            {
                if (i + 1 >= t.Length) break;
                var path = t[++i];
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
        var p = path.Replace('/', Path.DirectorySeparatorChar);
        try { p = Path.GetFullPath(p); } catch { }
        if (p.Length > 3) p = p.TrimEnd(Path.DirectorySeparatorChar);
        return p;
    }

    public static bool Same(string? a, string? b)
    {
        if (a == null || b == null) return false;
        var cmp = GitRunner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Normalize(a), Normalize(b), cmp);
    }

    /// <summary>Quote a path for use inside a POSIX shell command run by git (works with Git for Windows sh).</summary>
    public static string ShellQuote(string path)
    {
        var p = path.Replace('\\', '/');
        return "'" + p.Replace("'", "'\\''") + "'";
    }
}
