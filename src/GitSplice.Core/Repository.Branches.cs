namespace GitSplice.Core;

public sealed partial class Repository
{
    // ---- branches & tags ---------------------------------------------------------------

    public Task CheckoutAsync(string branchOrRev) => RunAsync("switch", "--no-guess", branchOrRev);

    public Task CheckoutDetachedAsync(string revision) => RunAsync("switch", "--detach", revision);

    /// <summary>Creates a local tracking branch for a remote branch and switches to it.</summary>
    public Task CheckoutRemoteBranchAsync(string remoteBranch, string localName)
        => RunAsync("switch", "-c", localName, "--track", remoteBranch);

    public async Task CreateBranchAsync(string name, string startPoint, bool checkout, bool track = false)
    {
        if (checkout)
        {
            var args = new List<string> { "switch", "-c", name };
            if (track) args.Add("--track");
            args.Add(startPoint);
            await RunAsync(args.ToArray()).ConfigureAwait(false);
        }
        else
        {
            var args = new List<string> { "branch" };
            if (track) args.Add("--track");
            args.Add(name);
            args.Add(startPoint);
            await RunAsync(args.ToArray()).ConfigureAwait(false);
        }
    }

    public Task DeleteBranchAsync(string name, bool force) => RunAsync("branch", force ? "-D" : "-d", name);

    public Task RenameBranchAsync(string oldName, string newName) => RunAsync("branch", "-m", oldName, newName);

    public Task SetUpstreamAsync(string branch, string upstream) => RunAsync("branch", "--set-upstream-to=" + upstream, branch);

    public Task UnsetUpstreamAsync(string branch) => RunAsync("branch", "--unset-upstream", branch);

    /// <summary>Moves a branch that is not checked out to another commit.</summary>
    public Task ForceBranchAsync(string name, string target) => RunAsync("branch", "-f", name, target);

    public async Task CreateTagAsync(string name, string target, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            await RunAsync("tag", name, target).ConfigureAwait(false);
        else
            await RunAsync(new[] { "tag", "-a", name, "-F", "-", target }, new GitCallOptions { StdIn = message }).ConfigureAwait(false);
    }

    public Task DeleteTagAsync(string name) => RunAsync("tag", "-d", name);

    // ---- remotes ----------------------------------------------------------------------

    public Task<GitResult> FetchAsync(string? remote = null, bool prune = true, CancellationToken ct = default)
    {
        var args = new List<string> { "fetch", "--progress" };
        if (prune) args.Add("--prune");
        if (remote == null) args.Add("--all"); else args.Add(remote);
        args.Add("--tags");
        return RunAsync(args, new GitCallOptions(), ct);
    }

    public Task<GitResult> PullAsync(bool rebase, CancellationToken ct = default)
    {
        var args = new List<string> { "pull", "--progress", rebase ? "--rebase" : "--no-rebase" };
        if (rebase) args.Add("--autostash");
        return RunAsync(args, new GitCallOptions(), ct);
    }

    public Task<GitResult> PushAsync(string remote, string localBranch, string? remoteBranch = null, bool setUpstream = false,
        bool forceWithLease = false, bool tags = false, CancellationToken ct = default)
    {
        var args = new List<string> { "push", "--progress" };
        if (setUpstream) args.Add("--set-upstream");
        if (forceWithLease) { args.Add("--force-with-lease"); args.Add("--force-if-includes"); }
        if (tags) args.Add("--follow-tags");
        args.Add(remote);
        args.Add($"refs/heads/{localBranch}:refs/heads/{remoteBranch ?? localBranch}");
        return RunAsync(args, new GitCallOptions(), ct);
    }

    public Task PushTagAsync(string remote, string tag) => RunAsync("push", remote, "refs/tags/" + tag);

    public Task DeleteRemoteBranchAsync(string remote, string branch) => RunAsync("push", remote, "--delete", branch);

    public Task AddRemoteAsync(string name, string url) => RunAsync("remote", "add", name, url);

    public Task RemoveRemoteAsync(string name) => RunAsync("remote", "remove", name);

    public Task SetRemoteUrlAsync(string name, string url) => RunAsync("remote", "set-url", name, url);

    // ---- merge / cherry-pick / revert / reset -------------------------------------------

    public enum MergeMode { Default, NoFastForward, FastForwardOnly, Squash }

    /// <summary>Merges a ref into the current branch. Returns false when stopped by conflicts.</summary>
    public async Task<bool> MergeAsync(string revision, MergeMode mode = MergeMode.Default, string? message = null)
    {
        var args = new List<string> { "merge" };
        switch (mode)
        {
            case MergeMode.NoFastForward: args.Add("--no-ff"); break;
            case MergeMode.FastForwardOnly: args.Add("--ff-only"); break;
            case MergeMode.Squash: args.Add("--squash"); break;
        }
        if (message != null) { args.Add("-m"); args.Add(message); }
        else args.Add("--no-edit");
        args.Add(revision);
        return await RunExpectingConflictsAsync(args).ConfigureAwait(false);
    }

    public async Task<bool> CherryPickAsync(IEnumerable<string> shas, bool noCommit = false, bool appendOrigin = false)
    {
        var args = new List<string> { "cherry-pick" };
        if (noCommit) args.Add("--no-commit");
        if (appendOrigin) args.Add("-x");
        args.AddRange(shas);
        return await RunExpectingConflictsAsync(args).ConfigureAwait(false);
    }

    public async Task<bool> RevertAsync(string sha, int? mainline = null)
    {
        var args = new List<string> { "revert", "--no-edit" };
        if (mainline != null) { args.Add("-m"); args.Add(mainline.Value.ToString()); }
        args.Add(sha);
        return await RunExpectingConflictsAsync(args).ConfigureAwait(false);
    }

    public Task ResetAsync(string revision, ResetMode mode)
    {
        var flag = mode switch
        {
            ResetMode.Soft => "--soft",
            ResetMode.Hard => "--hard",
            ResetMode.Keep => "--keep",
            _ => "--mixed",
        };
        return RunAsync("reset", "-q", flag, revision);
    }

    /// <summary>
    /// Runs a command that may stop because of conflicts. Returns true on success, false when the
    /// repository is left in a conflicted (in-progress) state. Throws on any other failure.
    /// </summary>
    private async Task<bool> RunExpectingConflictsAsync(IEnumerable<string> args, GitCallOptions? options = null)
    {
        var result = await Runner.RunAsync(WorkTree, args, options ?? new GitCallOptions()).ConfigureAwait(false);
        if (result.Success) return true;
        var state = GetOperationState();
        if (state.Operation != RepositoryOperation.None) return false;
        var status = await GetStatusAsync().ConfigureAwait(false);
        if (status.Conflicts.Any()) return false;
        throw new GitException(result);
    }

    // ---- continue / abort for merge, cherry-pick, revert -----------------------------------

    public async Task<bool> ContinueOperationAsync()
    {
        var state = GetOperationState();
        return state.Operation switch
        {
            RepositoryOperation.Rebasing => await RebaseContinueAsync().ConfigureAwait(false),
            RepositoryOperation.Merging => await RunExpectingConflictsAsync(new[] { "commit", "--no-edit", "--cleanup=strip" }).ConfigureAwait(false),
            RepositoryOperation.CherryPicking => await RunExpectingConflictsAsync(new[] { "cherry-pick", "--continue" }).ConfigureAwait(false),
            RepositoryOperation.Reverting => await RunExpectingConflictsAsync(new[] { "revert", "--continue" }).ConfigureAwait(false),
            RepositoryOperation.ApplyingMailbox => await RunExpectingConflictsAsync(new[] { "am", "--continue" }).ConfigureAwait(false),
            _ => true,
        };
    }

    public async Task AbortOperationAsync()
    {
        var state = GetOperationState();
        switch (state.Operation)
        {
            case RepositoryOperation.Rebasing: await RebaseAbortAsync().ConfigureAwait(false); break;
            case RepositoryOperation.Merging: await RunAsync("merge", "--abort").ConfigureAwait(false); break;
            case RepositoryOperation.CherryPicking: await RunAsync("cherry-pick", "--abort").ConfigureAwait(false); break;
            case RepositoryOperation.Reverting: await RunAsync("revert", "--abort").ConfigureAwait(false); break;
            case RepositoryOperation.ApplyingMailbox: await RunAsync("am", "--abort").ConfigureAwait(false); break;
            case RepositoryOperation.Bisecting: await RunAsync("bisect", "reset").ConfigureAwait(false); break;
        }
    }

    public async Task<bool> SkipOperationAsync()
    {
        var state = GetOperationState();
        return state.Operation switch
        {
            RepositoryOperation.Rebasing => await RebaseSkipAsync().ConfigureAwait(false),
            RepositoryOperation.CherryPicking => await RunExpectingConflictsAsync(new[] { "cherry-pick", "--skip" }).ConfigureAwait(false),
            RepositoryOperation.Reverting => await RunExpectingConflictsAsync(new[] { "revert", "--skip" }).ConfigureAwait(false),
            RepositoryOperation.ApplyingMailbox => await RunExpectingConflictsAsync(new[] { "am", "--skip" }).ConfigureAwait(false),
            _ => true,
        };
    }

    // ---- stash ------------------------------------------------------------------------

    public Task StashPushAsync(string? message, bool includeUntracked, bool keepIndex, IReadOnlyCollection<string>? paths = null)
    {
        var args = new List<string> { "stash", "push" };
        if (includeUntracked) args.Add("--include-untracked");
        if (keepIndex) args.Add("--keep-index");
        if (!string.IsNullOrWhiteSpace(message)) { args.Add("-m"); args.Add(message!); }
        if (paths is { Count: > 0 }) { args.Add("--"); args.AddRange(paths); }
        return RunAsync(args.ToArray());
    }

    public async Task<bool> StashApplyAsync(string stashName, bool pop, bool restoreIndex = true)
    {
        var args = new List<string> { "stash", pop ? "pop" : "apply" };
        if (restoreIndex) args.Add("--index");
        args.Add(stashName);
        var result = await Runner.RunAsync(WorkTree, args).ConfigureAwait(false);
        if (result.Success) return true;
        if (restoreIndex && result.StdErr.Contains("index"))
        {
            // Retry without --index (common when the index cannot be restored cleanly).
            return await StashApplyAsync(stashName, pop, false).ConfigureAwait(false);
        }
        var status = await GetStatusAsync().ConfigureAwait(false);
        if (status.Conflicts.Any()) return false;
        throw new GitException(result);
    }

    public Task StashDropAsync(string stashName) => RunAsync("stash", "drop", stashName);

    public Task StashBranchAsync(string branch, string stashName) => RunAsync("stash", "branch", branch, stashName);
}
