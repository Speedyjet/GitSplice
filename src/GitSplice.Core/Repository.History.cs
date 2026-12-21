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
    public LogSearchMode SearchMode { get; init; } = LogSearchMode.Message;
}

public enum LogSearchMode
{
    /// <summary>Commit message contains the text.</summary>
    Message,
    /// <summary>Author name or e-mail contains the text.</summary>
    Author,
    /// <summary>The commit adds or removes the text in a file (git log -S, "pickaxe").</summary>
    ChangedText,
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
            // Plain text, not patterns: --fixed-strings covers --grep and --author, -S is literal by default.
            args.Add("--regexp-ignore-case");
            args.Add("--fixed-strings");
            args.Add(options.SearchMode switch
            {
                LogSearchMode.Author => "--author=" + options.Search,
                LogSearchMode.ChangedText => "-S" + options.Search,
                _ => "--grep=" + options.Search,
            });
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

        var result = await Runner.RunAsync(WorkTree, args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        if (!result.Success)
        {
            // Empty repository: no commits yet.
            if (result.StdErr.Contains("does not have any commits") || result.StdErr.Contains("bad default revision") ||
                result.StdErr.Contains("unknown revision"))
                return new List<CommitInfo>();
            throw new GitException(result);
        }
        return LogParser.Parse(result.StdOut);
    }

    public async Task<CommitDetails> GetCommitDetailsAsync(string sha)
    {
        const string format = "%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%cn%x1f%ce%x1f%ct%x1f%B";
        var result = await QueryAsync("show", "-s", "--format=" + format, sha).ConfigureAwait(false);
        var fields = result.StdOut.Split('\x1f');
        if (fields.Length < 9) throw new InvalidOperationException("Unexpected git show output");
        var parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var files = await GetCommitFilesAsync(sha, parents).ConfigureAwait(false);
        return new CommitDetails
        {
            Sha = fields[0],
            Parents = parents,
            AuthorName = fields[2], AuthorEmail = fields[3], AuthorDate = LogParser.FromUnix(fields[4]),
            CommitterName = fields[5], CommitterEmail = fields[6], CommitDate = LogParser.FromUnix(fields[7]),
            Message = fields[8].TrimEnd('\n'),
            Files = files,
        };
    }

    public async Task<string> GetCommitMessageAsync(string revision)
    {
        var result = await QueryAsync("log", "-1", "--format=%B", revision).ConfigureAwait(false);
        return result.StdOut.TrimEnd('\n', '\r');
    }

    private async Task<List<ChangedFile>> GetCommitFilesAsync(string sha, IReadOnlyList<string> parents)
    {
        GitResult result;
        if (parents.Count == 0)
            result = await QueryAsync("diff-tree", "--no-commit-id", "-r", "-z", "-M", "--name-status", "--root", sha).ConfigureAwait(false);
        else
            result = await QueryAsync("diff", "--name-status", "-z", "-M", parents[0], sha).ConfigureAwait(false);
        return NameStatusParser.Parse(result.StdOut);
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
        var result = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return DiffParser.Parse(result.StdOut).FirstOrDefault();
    }

    /// <summary>Full-text diff between two revisions (for "compare" views).</summary>
    public async Task<List<FileDiff>> DiffRevisionsAsync(string from, string to, string? path = null)
    {
        var args = new List<string> { "diff", "--no-ext-diff", "-M", from, to, "--" };
        if (path != null) args.Add(path);
        var result = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return DiffParser.Parse(result.StdOut);
    }

    public async Task<string> GetFileContentAsync(string revision, string path)
    {
        var result = await QueryAsync("show", $"{revision}:{path}").ConfigureAwait(false);
        return result.StdOut;
    }

    // ---- refs -------------------------------------------------------------------------

    public async Task<List<GitRef>> GetRefsAsync()
    {
        var result = await TryQueryAsync("for-each-ref", "--format=" + RefParser.Format,
            "refs/heads", "refs/remotes", "refs/tags", "refs/stash").ConfigureAwait(false);
        if (!result.Success)
        {
            // %(worktreepath) needs git 2.23+; fall back without it.
            var format = RefParser.Format.Replace("%(worktreepath)", "");
            result = await QueryAsync("for-each-ref", "--format=" + format, "refs/heads", "refs/remotes", "refs/tags", "refs/stash").ConfigureAwait(false);
        }
        return RefParser.Parse(result.StdOut, WorkTree);
    }

    public async Task<List<RemoteInfo>> GetRemotesAsync()
    {
        var result = await QueryAsync("remote", "-v").ConfigureAwait(false);
        var map = new Dictionary<string, (string fetch, string push)>();
        foreach (var line in result.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t', 2);
            if (parts.Length < 2) continue;
            var name = parts[0];
            var rest = parts[1];
            var isPush = rest.EndsWith("(push)");
            var url = rest.Replace("(push)", "").Replace("(fetch)", "").Trim();
            map.TryGetValue(name, out var existing);
            map[name] = isPush ? (existing.fetch ?? url, url) : (url, existing.push ?? url);
        }
        return map.Select(entry => new RemoteInfo(entry.Key, entry.Value.fetch, entry.Value.push)).ToList();
    }

    public async Task<List<StashEntry>> GetStashesAsync()
    {
        var result = await TryQueryAsync("stash", "list", "--format=%gd%x1f%H%x1f%gs%x1f%ct%x1e").ConfigureAwait(false);
        var list = new List<StashEntry>();
        if (!result.Success) return list;
        foreach (var raw in result.StdOut.Split('\x1e'))
        {
            var record = raw.Trim('\n', '\r');
            if (record.Length == 0) continue;
            var fields = record.Split('\x1f');
            if (fields.Length < 4) continue;
            var stashIndex = (int)(TextParsing.NumberInSelector(fields[0]) ?? 0);
            list.Add(new StashEntry(stashIndex, fields[0], fields[1], fields[2], LogParser.FromUnix(fields[3])));
        }
        return list;
    }
}
