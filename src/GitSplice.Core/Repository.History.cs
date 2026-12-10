using GitSplice.Core.Parsing;

namespace GitSplice.Core;

public sealed class LogOptions
{
    public int MaxCount { get; init; } = 2000;
    /// <summary>Show all branches, remotes, tags and the HEADs of every worktree.</summary>
    public bool AllRefs { get; init; } = true;
    /// <summary>Explicit revisions when AllRefs is false (default HEAD).</summary>
    public IReadOnlyList<string>? Revisions { get; init; }
    public bool IncludeStashes { get; init; }
    public string? Path { get; init; }
    public bool FirstParent { get; init; }
    public string? Search { get; init; }
}

public sealed partial class Repository
{
    public async Task<List<CommitInfo>> GetLogAsync(LogOptions? options = null)
    {
        options ??= new LogOptions();
        var args = new List<string> { "log", "--topo-order", "--format=" + LogParser.Format, "-n", options.MaxCount.ToString() };
        if (options.FirstParent) args.Add("--first-parent");
        if (!string.IsNullOrWhiteSpace(options.Search))
        {
            args.Add("--regexp-ignore-case");
            args.Add("--fixed-strings");
            args.Add("--grep=" + options.Search);
        }
        if (options.AllRefs)
        {
            if (!options.IncludeStashes) args.Add("--exclude=refs/stash");
            args.Add("--all");
        }
        else
        {
            args.AddRange(options.Revisions ?? new[] { "HEAD" });
        }
        if (options.Path != null) { args.Add("--follow"); args.Add("--"); args.Add(options.Path); }
        else args.Add("--");

        var r = await Runner.RunAsync(WorkTree, args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        if (!r.Success)
        {
            // Empty repository: no commits yet.
            if (r.StdErr.Contains("does not have any commits") || r.StdErr.Contains("bad default revision") ||
                r.StdErr.Contains("unknown revision"))
                return new List<CommitInfo>();
            throw new GitException(r);
        }
        return LogParser.Parse(r.StdOut);
    }

    public async Task<CommitDetails> GetCommitDetailsAsync(string sha)
    {
        const string fmt = "%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%cn%x1f%ce%x1f%ct%x1f%B";
        var r = await QueryAsync("show", "-s", "--format=" + fmt, sha).ConfigureAwait(false);
        var f = r.StdOut.Split('\x1f');
        if (f.Length < 9) throw new InvalidOperationException("Unexpected git show output");
        var parents = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var files = await GetCommitFilesAsync(sha, parents).ConfigureAwait(false);
        return new CommitDetails
        {
            Sha = f[0],
            Parents = parents,
            AuthorName = f[2], AuthorEmail = f[3], AuthorDate = LogParser.FromUnix(f[4]),
            CommitterName = f[5], CommitterEmail = f[6], CommitDate = LogParser.FromUnix(f[7]),
            Message = f[8].TrimEnd('\n'),
            Files = files,
        };
    }

    public async Task<string> GetCommitMessageAsync(string rev)
    {
        var r = await QueryAsync("log", "-1", "--format=%B", rev).ConfigureAwait(false);
        return r.StdOut.TrimEnd('\n', '\r');
    }

    private async Task<List<ChangedFile>> GetCommitFilesAsync(string sha, IReadOnlyList<string> parents)
    {
        GitResult r;
        if (parents.Count == 0)
            r = await QueryAsync("diff-tree", "--no-commit-id", "-r", "-z", "-M", "--name-status", "--root", sha).ConfigureAwait(false);
        else
            r = await QueryAsync("diff", "--name-status", "-z", "-M", parents[0], sha).ConfigureAwait(false);
        return NameStatusParser.Parse(r.StdOut);
    }

    /// <summary>Diff of a single file in a commit (against its first parent).</summary>
    public async Task<FileDiff?> GetCommitFileDiffAsync(string sha, ChangedFile file, IReadOnlyList<string> parents, int context = 3)
    {
        var paths = new List<string> { file.Path };
        if (file.OldPath != null) paths.Add(file.OldPath);
        var args = new List<string>();
        if (parents.Count == 0)
            args.AddRange(new[] { "show", "--format=", "--no-ext-diff", "-M", $"-U{context}", sha, "--" });
        else
            args.AddRange(new[] { "diff", "--no-ext-diff", "-M", $"-U{context}", parents[0], sha, "--" });
        args.AddRange(paths);
        var r = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return DiffParser.Parse(r.StdOut).FirstOrDefault();
    }

    /// <summary>Full-text diff between two revisions (for "compare" views).</summary>
    public async Task<List<FileDiff>> DiffRevisionsAsync(string from, string to, string? path = null)
    {
        var args = new List<string> { "diff", "--no-ext-diff", "-M", from, to, "--" };
        if (path != null) args.Add(path);
        var r = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return DiffParser.Parse(r.StdOut);
    }

    public async Task<string> GetFileContentAsync(string rev, string path)
    {
        var r = await QueryAsync("show", $"{rev}:{path}").ConfigureAwait(false);
        return r.StdOut;
    }

    // ---- refs -------------------------------------------------------------------------

    public async Task<List<GitRef>> GetRefsAsync()
    {
        var r = await TryQueryAsync("for-each-ref", "--format=" + RefParser.Format,
            "refs/heads", "refs/remotes", "refs/tags", "refs/stash").ConfigureAwait(false);
        if (!r.Success)
        {
            // %(worktreepath) needs git 2.23+; fall back without it.
            var fmt = RefParser.Format.Replace("%(worktreepath)", "");
            r = await QueryAsync("for-each-ref", "--format=" + fmt, "refs/heads", "refs/remotes", "refs/tags", "refs/stash").ConfigureAwait(false);
        }
        return RefParser.Parse(r.StdOut, WorkTree);
    }

    public async Task<List<RemoteInfo>> GetRemotesAsync()
    {
        var r = await QueryAsync("remote", "-v").ConfigureAwait(false);
        var map = new Dictionary<string, (string fetch, string push)>();
        foreach (var line in r.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t', 2);
            if (parts.Length < 2) continue;
            var name = parts[0];
            var rest = parts[1];
            var isPush = rest.EndsWith("(push)");
            var url = rest.Replace("(push)", "").Replace("(fetch)", "").Trim();
            map.TryGetValue(name, out var cur);
            map[name] = isPush ? (cur.fetch ?? url, url) : (url, cur.push ?? url);
        }
        return map.Select(kv => new RemoteInfo(kv.Key, kv.Value.fetch, kv.Value.push)).ToList();
    }

    public async Task<List<StashEntry>> GetStashesAsync()
    {
        var r = await TryQueryAsync("stash", "list", "--format=%gd%x1f%H%x1f%gs%x1f%ct%x1e").ConfigureAwait(false);
        var list = new List<StashEntry>();
        if (!r.Success) return list;
        foreach (var raw in r.StdOut.Split('\x1e'))
        {
            var rec = raw.Trim('\n', '\r');
            if (rec.Length == 0) continue;
            var f = rec.Split('\x1f');
            if (f.Length < 4) continue;
            var idx = 0;
            var m = System.Text.RegularExpressions.Regex.Match(f[0], @"\{(\d+)\}");
            if (m.Success) idx = int.Parse(m.Groups[1].Value);
            list.Add(new StashEntry(idx, f[0], f[1], f[2], LogParser.FromUnix(f[3])));
        }
        return list;
    }
}
