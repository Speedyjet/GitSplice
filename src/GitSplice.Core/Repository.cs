using GitSplice.Core.Parsing;

namespace GitSplice.Core;

/// <summary>
/// A git working tree (main checkout or linked worktree). All operations shell out to the git CLI,
/// so behaviour matches command-line git exactly (hooks, config, credential helpers, LFS...).
/// </summary>
public sealed partial class Repository
{
    public string WorkTree { get; }
    /// <summary>Git directory of this worktree (.git, or .git/worktrees/&lt;name&gt; for linked worktrees).</summary>
    public string GitDir { get; }
    /// <summary>Shared git directory (same for all worktrees).</summary>
    public string CommonDir { get; }
    public GitRunner Runner { get; }

    public bool IsLinkedWorktree => !PathUtil.Same(GitDir, CommonDir);

    private Repository(string workTree, string gitDir, string commonDir, GitRunner runner)
    {
        WorkTree = workTree;
        GitDir = gitDir;
        CommonDir = commonDir;
        Runner = runner;
    }

    public static async Task<Repository> OpenAsync(string path, GitRunner? runner = null)
    {
        runner ??= new GitRunner();
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"Folder not found: {path}");
        var result = await runner.RunAsync(path,
            new[] { "rev-parse", "--path-format=absolute", "--show-toplevel", "--git-dir", "--git-common-dir" },
            new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        if (!result.Success) throw new GitException(result);
        var lines = result.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 3) throw new InvalidOperationException($"'{path}' is not inside a git working tree.");
        return new Repository(PathUtil.Normalize(lines[0]), PathUtil.Normalize(lines[1]), PathUtil.Normalize(lines[2]), runner);
    }

    public static async Task<Repository> InitAsync(string path, string? initialBranch = null, GitRunner? runner = null)
    {
        runner ??= new GitRunner();
        Directory.CreateDirectory(path);
        var args = new List<string> { "init" };
        if (!string.IsNullOrWhiteSpace(initialBranch)) { args.Add("-b"); args.Add(initialBranch!); }
        args.Add(path);
        var result = await runner.RunAsync(path, args).ConfigureAwait(false);
        if (!result.Success) throw new GitException(result);
        return await OpenAsync(path, runner).ConfigureAwait(false);
    }

    public static async Task<Repository> CloneAsync(string url, string path, GitRunner? runner = null, CancellationToken ct = default)
    {
        runner ??= new GitRunner();
        var parent = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        Directory.CreateDirectory(parent);
        var result = await runner.RunAsync(parent, new[] { "clone", "--progress", url, path }, ct).ConfigureAwait(false);
        if (!result.Success) throw new GitException(result);
        return await OpenAsync(path, runner).ConfigureAwait(false);
    }

    /// <summary>Opens another worktree of the same repository.</summary>
    public Task<Repository> OpenWorktreeAsync(string path) => OpenAsync(path, Runner);

    // ---- low-level helpers -------------------------------------------------------------

    internal async Task<GitResult> RunAsync(params string[] args)
    {
        var result = await Runner.RunAsync(WorkTree, args).ConfigureAwait(false);
        if (!result.Success) throw new GitException(result);
        return result;
    }

    internal async Task<GitResult> RunAsync(IEnumerable<string> args, GitCallOptions options, CancellationToken ct = default)
    {
        var result = await Runner.RunAsync(WorkTree, args, options, ct).ConfigureAwait(false);
        if (!result.Success) throw new GitException(result);
        return result;
    }

    internal Task<GitResult> TryRunAsync(params string[] args)
        => Runner.RunAsync(WorkTree, args);

    internal Task<GitResult> QueryAsync(params string[] args)
        => RunAsync(args, new GitCallOptions { Quiet = true });

    internal Task<GitResult> TryQueryAsync(params string[] args)
        => Runner.RunAsync(WorkTree, args, new GitCallOptions { Quiet = true });

    /// <summary>Runs an arbitrary git command (used by the UI's command box).</summary>
    public Task<GitResult> RunRawAsync(IEnumerable<string> args, CancellationToken ct = default)
        => Runner.RunAsync(WorkTree, args, ct);

    public async Task<string?> GetConfigAsync(string key)
    {
        var result = await TryQueryAsync("config", "--get", key).ConfigureAwait(false);
        return result.Success ? result.StdOut.Trim() : null;
    }

    public Task SetConfigAsync(string key, string value) => RunAsync("config", key, value);

    /// <summary>Author identity: the effective values and whether this repository overrides the global ones.</summary>
    public async Task<(string? Name, string? Email, bool RepoOverride)> GetIdentityAsync()
    {
        var name = await GetConfigAsync("user.name").ConfigureAwait(false);
        var email = await GetConfigAsync("user.email").ConfigureAwait(false);
        var local = await TryQueryAsync("config", "--local", "--get", "user.name").ConfigureAwait(false);
        var localMail = await TryQueryAsync("config", "--local", "--get", "user.email").ConfigureAwait(false);
        return (name, email, local.Success || localMail.Success);
    }

    /// <summary>Sets user.name/user.email globally (all repositories) or only for this repository.</summary>
    public async Task SetIdentityAsync(string name, string email, bool thisRepositoryOnly)
    {
        var scope = thisRepositoryOnly ? "--local" : "--global";
        await RunAsync("config", scope, "user.name", name).ConfigureAwait(false);
        await RunAsync("config", scope, "user.email", email).ConfigureAwait(false);
        if (!thisRepositoryOnly)
        {
            // A repository-level identity would silently win over the new global one.
            await TryRunAsync("config", "--local", "--unset", "user.name").ConfigureAwait(false);
            await TryRunAsync("config", "--local", "--unset", "user.email").ConfigureAwait(false);
        }
    }

    public async Task<string?> ResolveAsync(string revision)
    {
        var result = await TryQueryAsync("rev-parse", "--verify", "--quiet", revision + "^{commit}").ConfigureAwait(false);
        return result.Success ? result.StdOut.Trim() : null;
    }

    public async Task<string?> GetCurrentBranchAsync()
    {
        var result = await TryQueryAsync("symbolic-ref", "--quiet", "--short", "HEAD").ConfigureAwait(false);
        return result.Success ? result.StdOut.Trim() : null;
    }

    public async Task<bool> IsAncestorAsync(string ancestor, string descendant)
    {
        var result = await TryQueryAsync("merge-base", "--is-ancestor", ancestor, descendant).ConfigureAwait(false);
        return result.ExitCode == 0;
    }

    /// <summary>Local branches whose history contains the commit.</summary>
    public async Task<List<string>> GetBranchesContainingAsync(string sha)
    {
        var result = await TryQueryAsync("branch", "--contains", sha, "--format=%(refname:short)").ConfigureAwait(false);
        return result.Success ? result.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
    }

    public async Task<string?> MergeBaseAsync(string first, string second)
    {
        var result = await TryQueryAsync("merge-base", first, second).ConfigureAwait(false);
        return result.Success ? result.StdOut.Trim() : null;
    }

    /// <summary>Cheap fingerprint of repository state used to detect external changes.</summary>
    public string GetStateFingerprint()
    {
        long Stamp(string path)
        {
            try
            {
                if (File.Exists(path)) return File.GetLastWriteTimeUtc(path).Ticks ^ new FileInfo(path).Length;
                if (Directory.Exists(path)) return Directory.GetLastWriteTimeUtc(path).Ticks;
            }
            catch { }
            return 0;
        }
        return string.Join(':',
            Stamp(Path.Combine(GitDir, "HEAD")),
            Stamp(Path.Combine(GitDir, "index")),
            Stamp(Path.Combine(CommonDir, "packed-refs")),
            Stamp(Path.Combine(CommonDir, "refs", "heads")),
            Stamp(Path.Combine(CommonDir, "refs", "remotes")),
            Stamp(Path.Combine(CommonDir, "refs", "tags")),
            Stamp(Path.Combine(CommonDir, "worktrees")),
            Stamp(Path.Combine(GitDir, "rebase-merge")),
            Stamp(Path.Combine(GitDir, "rebase-merge", "done")),
            Stamp(Path.Combine(GitDir, "MERGE_HEAD")));
    }
}
