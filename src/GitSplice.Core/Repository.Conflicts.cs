using System.Text;

namespace GitSplice.Core;

public sealed class ConflictVersions
{
    public string? Base { get; init; }
    public string? Ours { get; init; }
    public string? Theirs { get; init; }
    public string? WorkingCopy { get; init; }
    public string OursLabel { get; init; } = "Ours";
    public string TheirsLabel { get; init; } = "Theirs";
}

public sealed partial class Repository
{
    /// <summary>
    /// Plain-language labels for the two sides of a conflict. During a rebase git's "ours" is the branch
    /// being rebased ONTO and "theirs" is YOUR commit being replayed — the opposite of what most people
    /// expect — so the labels name the actual branch and commit.
    /// </summary>
    public async Task<(string Ours, string Theirs)> GetConflictSideLabelsAsync()
    {
        var state = GetOperationState();
        async Task<string> Subject(string? sha)
        {
            if (string.IsNullOrEmpty(sha)) return "";
            var result = await TryQueryAsync("log", "-1", "--format=%s", sha).ConfigureAwait(false);
            return result.Success ? result.StdOut.Trim() : "";
        }
        async Task<string?> BranchAt(string? sha)
        {
            if (string.IsNullOrEmpty(sha)) return null;
            var result = await TryQueryAsync("for-each-ref", "--points-at", sha, "--format=%(refname:short)", "refs/heads", "refs/remotes").ConfigureAwait(false);
            return result.Success ? result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;
        }
        static string Short(string? sha) => sha is { Length: > 8 } ? sha[..8] : sha ?? "";
        static string Clip(string text) => text.Length > 50 ? text[..47] + "…" : text;

        switch (state.Operation)
        {
            case RepositoryOperation.Rebasing:
            {
                var ontoName = RebaseUpstreamName() ?? await BranchAt(state.Onto).ConfigureAwait(false) ?? Short(state.Onto);
                var subject = await Subject(state.StoppedSha).ConfigureAwait(false);
                return ($"{ontoName} — the branch you rebase onto",
                        $"your commit \"{Clip(subject)}\" ({Short(state.StoppedSha)})");
            }
            case RepositoryOperation.Merging:
            {
                var current = await GetCurrentBranchAsync().ConfigureAwait(false) ?? "HEAD";
                var other = await BranchAt(state.OtherHead).ConfigureAwait(false) ?? Short(state.OtherHead);
                return ($"{current} — your current branch", $"{other} — the branch being merged in");
            }
            case RepositoryOperation.CherryPicking:
            {
                var current = await GetCurrentBranchAsync().ConfigureAwait(false) ?? "HEAD";
                return ($"{current} — your current branch", $"cherry-picked \"{Clip(await Subject(state.OtherHead).ConfigureAwait(false))}\"");
            }
            case RepositoryOperation.Reverting:
                return ("your current branch", "the reverted change");
            default:
                return ("Ours (HEAD)", "Theirs");
        }
    }

    /// <summary>The name the rebase was started with ("rebase (start): checkout main" in the reflog).</summary>
    private string? RebaseUpstreamName()
    {
        try
        {
            var log = Path.Combine(GitDir, "logs", "HEAD");
            if (!File.Exists(log)) return null;
            foreach (var line in File.ReadLines(log).Reverse().Take(500))
            {
                var logMessage = line.Split('\t', 2).ElementAtOrDefault(1) ?? "";
                if (!logMessage.Contains("(start)") || !logMessage.Contains("rebase")) continue;
                var checkoutIndex = logMessage.IndexOf("checkout ", StringComparison.Ordinal);
                if (checkoutIndex < 0) return null;
                var name = logMessage[(checkoutIndex + 9)..].Trim();
                return name.Length >= 40 && name.All(Uri.IsHexDigit) ? null : name;
            }
        }
        catch { }
        return null;
    }

    /// <summary>True when keeping only "ours" for every conflict would throw away the replayed commit's change.</summary>
    public bool OursDiscardsYourCommit => GetOperationState().Operation is RepositoryOperation.Rebasing or RepositoryOperation.CherryPicking;

    public async Task<ConflictVersions> GetConflictVersionsAsync(string path)
    {
        async Task<string?> Stage(int stage)
        {
            var result = await TryQueryAsync("show", $":{stage}:{path}").ConfigureAwait(false);
            return result.Success ? result.StdOut : null;
        }
        var full = Path.Combine(WorkTree, path);
        string? working = null;
        try { if (File.Exists(full)) working = await File.ReadAllTextAsync(full).ConfigureAwait(false); } catch { }
        var (oursLabel, theirsLabel) = await GetConflictSideLabelsAsync().ConfigureAwait(false);
        return new ConflictVersions
        {
            Base = await Stage(1).ConfigureAwait(false),
            Ours = await Stage(2).ConfigureAwait(false),
            Theirs = await Stage(3).ConfigureAwait(false),
            WorkingCopy = working,
            OursLabel = oursLabel,
            TheirsLabel = theirsLabel,
        };
    }

    /// <summary>Resolves a conflict by taking one side completely (handles delete/modify conflicts).</summary>
    public async Task ResolveWithSideAsync(FileStatusEntry file, bool ours)
    {
        var stage = ours ? 2 : 3;
        var exists = (await TryQueryAsync("cat-file", "-e", $":{stage}:{file.Path}").ConfigureAwait(false)).Success;
        if (!exists)
        {
            await RunAsync("rm", "-q", "--ignore-unmatch", "--", file.Path).ConfigureAwait(false);
            return;
        }
        await RunAsync("checkout", ours ? "--ours" : "--theirs", "--", file.Path).ConfigureAwait(false);
        await RunAsync("add", "--", file.Path).ConfigureAwait(false);
    }

    /// <summary>Writes the merged content and marks the file resolved.</summary>
    public async Task SaveResolutionAsync(string path, string content)
    {
        var full = Path.Combine(WorkTree, path);
        await File.WriteAllTextAsync(full, content, new UTF8Encoding(false)).ConfigureAwait(false);
        await RunAsync("add", "--", path).ConfigureAwait(false);
    }

    /// <summary>Marks files as resolved (stages them, or removes them if deleted on disk).</summary>
    public async Task MarkResolvedAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(Path.Combine(WorkTree, path)) || Directory.Exists(Path.Combine(WorkTree, path)))
                await RunAsync("add", "--", path).ConfigureAwait(false);
            else
                await RunAsync("rm", "-q", "--ignore-unmatch", "--", path).ConfigureAwait(false);
        }
    }

    /// <summary>Opens the configured external merge tool for one file (blocks until it is closed).</summary>
    public Task<GitResult> RunMergeToolAsync(string path)
        => Runner.RunAsync(WorkTree, new[] { "mergetool", "--no-prompt", "--", path });
}
