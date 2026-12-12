using GitSplice.Core.GitHub;

namespace GitSplice.Core;

public sealed partial class Repository
{
    /// <summary>GitHub repositories among the remotes ("origin" and "upstream" first).</summary>
    public async Task<List<GitHubRepoRef>> GetGitHubRemotesAsync()
    {
        var remotes = await GetRemotesAsync().ConfigureAwait(false);
        return remotes
            .Select(r => GitHubRepoRef.TryParse(r.FetchUrl, r.Name))
            .Where(r => r != null)
            .Select(r => r!)
            .OrderBy(r => r.RemoteName == "upstream" ? 0 : r.RemoteName == "origin" ? 1 : 2)
            .ToList();
    }

    /// <summary>Fetches a pull request's head commit (works for PRs from forks too).</summary>
    public async Task<string> FetchPullRequestAsync(string remote, int number)
    {
        await RunAsync("fetch", remote, $"refs/pull/{number}/head").ConfigureAwait(false);
        return (await QueryAsync("rev-parse", "FETCH_HEAD").ConfigureAwait(false)).StdOut.Trim();
    }

    /// <summary>Checks out a pull request as local branch pr/&lt;number&gt; (reset to the PR head).</summary>
    public async Task CheckoutPullRequestAsync(string remote, int number)
    {
        var sha = await FetchPullRequestAsync(remote, number).ConfigureAwait(false);
        await RunAsync("switch", "-C", $"pr/{number}", sha).ConfigureAwait(false);
    }

    /// <summary>Opens a pull request in a new worktree on branch pr/&lt;number&gt;.</summary>
    public async Task<string> CheckoutPullRequestInWorktreeAsync(string remote, int number, string path)
    {
        var sha = await FetchPullRequestAsync(remote, number).ConfigureAwait(false);
        await AddWorktreeAsync(new WorktreeAddOptions { Path = path, NewBranch = $"pr/{number}", ResetNewBranch = true, CommitIsh = sha }).ConfigureAwait(false);
        return path;
    }
}
