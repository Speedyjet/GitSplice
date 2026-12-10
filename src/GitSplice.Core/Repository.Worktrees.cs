using GitSplice.Core.Parsing;

namespace GitSplice.Core;

public sealed class WorktreeAddOptions
{
    public required string Path { get; init; }
    /// <summary>Branch, tag or commit to check out. For a new branch: its start point.</summary>
    public string? CommitIsh { get; init; }
    /// <summary>Create this new branch in the worktree.</summary>
    public string? NewBranch { get; init; }
    /// <summary>Reset NewBranch if it already exists (-B).</summary>
    public bool ResetNewBranch { get; init; }
    public bool Detach { get; init; }
    /// <summary>Allow checking out a branch that is already checked out elsewhere, or reuse a registered path.</summary>
    public bool Force { get; init; }
    public bool Lock { get; init; }
    public string? LockReason { get; init; }
    public bool NoCheckout { get; init; }
    /// <summary>Set up tracking when the start point is a remote branch.</summary>
    public bool Track { get; init; }
}

public sealed partial class Repository
{
    public async Task<List<WorktreeInfo>> GetWorktreesAsync()
    {
        var r = await TryQueryAsync("worktree", "list", "--porcelain", "-z").ConfigureAwait(false);
        List<WorktreeInfo> list;
        if (r.Success) list = WorktreeParser.Parse(r.StdOut, nulSeparated: true);
        else
        {
            var r2 = await QueryAsync("worktree", "list", "--porcelain").ConfigureAwait(false);
            list = WorktreeParser.Parse(r2.StdOut, nulSeparated: false);
        }
        foreach (var w in list) w.IsCurrent = PathUtil.Same(w.Path, WorkTree);
        return list;
    }

    public async Task<WorktreeStatus> GetWorktreeStatusAsync(WorktreeInfo wt)
    {
        if (wt.IsBare) return new WorktreeStatus();
        if (!Directory.Exists(wt.Path)) return new WorktreeStatus { Missing = true };

        var r = await Runner.RunAsync(wt.Path,
            new[] { "status", "--porcelain=v2", "-z", "--branch", "--untracked-files=normal" },
            new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        if (!r.Success) return new WorktreeStatus { Missing = true };
        var st = StatusParser.Parse(r.StdOut);

        var gd = await Runner.RunAsync(wt.Path, new[] { "rev-parse", "--path-format=absolute", "--git-dir" },
            new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        var op = gd.Success ? ReadOperationState(PathUtil.Normalize(gd.StdOut.Trim())) : OperationState.None;

        return new WorktreeStatus
        {
            Staged = st.Files.Count(f => f.HasStaged),
            Unstaged = st.Files.Count(f => !f.IsUntracked && f.HasUnstaged),
            Untracked = st.Files.Count(f => f.IsUntracked),
            Conflicts = st.Files.Count(f => f.IsConflict),
            Ahead = st.Ahead,
            Behind = st.Behind,
            Upstream = st.Upstream,
            Operation = op.Operation,
            OperationProgress = op.Operation == RepositoryOperation.None ? null : op.Describe(),
        };
    }

    public async Task<GitResult> AddWorktreeAsync(WorktreeAddOptions o)
    {
        var args = new List<string> { "worktree", "add" };
        if (o.Force) args.Add("--force");
        if (o.Lock)
        {
            args.Add("--lock");
            if (!string.IsNullOrWhiteSpace(o.LockReason)) { args.Add("--reason"); args.Add(o.LockReason!); }
        }
        if (o.NoCheckout) args.Add("--no-checkout");
        if (o.Detach) args.Add("--detach");
        if (o.Track) args.Add("--track");
        if (!string.IsNullOrWhiteSpace(o.NewBranch))
        {
            args.Add(o.ResetNewBranch ? "-B" : "-b");
            args.Add(o.NewBranch!);
        }
        args.Add(o.Path);
        if (!string.IsNullOrWhiteSpace(o.CommitIsh)) args.Add(o.CommitIsh!);
        return await RunAsync(args.ToArray()).ConfigureAwait(false);
    }

    public Task RemoveWorktreeAsync(string path, bool force, bool forceLocked = false)
    {
        var args = new List<string> { "worktree", "remove" };
        if (force) args.Add("--force");
        if (forceLocked) args.Add("--force");
        args.Add(path);
        return RunAsync(args.ToArray());
    }

    public Task MoveWorktreeAsync(string path, string newPath, bool force = false)
        => force ? RunAsync("worktree", "move", "--force", path, newPath) : RunAsync("worktree", "move", path, newPath);

    public Task LockWorktreeAsync(string path, string? reason)
        => string.IsNullOrWhiteSpace(reason)
            ? RunAsync("worktree", "lock", path)
            : RunAsync("worktree", "lock", "--reason", reason!, path);

    public Task UnlockWorktreeAsync(string path) => RunAsync("worktree", "unlock", path);

    /// <summary>Returns git's description of what prune would remove (dry run) or removes it.</summary>
    public async Task<string> PruneWorktreesAsync(bool dryRun)
    {
        var r = dryRun
            ? await RunAsync("worktree", "prune", "--dry-run", "--verbose").ConfigureAwait(false)
            : await RunAsync("worktree", "prune", "--verbose").ConfigureAwait(false);
        return (r.StdOut + r.StdErr).Trim();
    }

    public Task RepairWorktreesAsync() => RunAsync("worktree", "repair");

    /// <summary>Suggests a sibling folder for a new worktree: ../&lt;repo&gt;.worktrees/&lt;branch&gt;.</summary>
    public string SuggestWorktreePath(string branchOrName)
    {
        var mainRoot = IsLinkedWorktree
            ? Path.GetDirectoryName(CommonDir.TrimEnd(Path.DirectorySeparatorChar)) ?? WorkTree
            : WorkTree;
        var repoName = Path.GetFileName(mainRoot.TrimEnd(Path.DirectorySeparatorChar));
        var parent = Path.GetDirectoryName(mainRoot.TrimEnd(Path.DirectorySeparatorChar)) ?? mainRoot;
        var safe = string.Concat(branchOrName.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '-' : c));
        return Path.Combine(parent, repoName + ".worktrees", safe);
    }

    // ---- in-progress operation detection --------------------------------------------------

    public OperationState GetOperationState() => ReadOperationState(GitDir);

    internal static OperationState ReadOperationState(string gitDir)
    {
        string? Read(string rel)
        {
            var p = Path.Combine(gitDir, rel);
            try { return File.Exists(p) ? File.ReadAllText(p).Trim() : null; } catch { return null; }
        }
        IReadOnlyList<string> ReadLines(string rel)
        {
            var p = Path.Combine(gitDir, rel);
            try
            {
                return File.Exists(p)
                    ? File.ReadAllLines(p).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList()
                    : Array.Empty<string>();
            }
            catch { return Array.Empty<string>(); }
        }
        static int ToInt(string? s) => int.TryParse(s, out var v) ? v : 0;
        static string? ShortHead(string? h) => h != null && h.StartsWith("refs/heads/") ? h[11..] : h;

        var rm = Path.Combine(gitDir, "rebase-merge");
        if (Directory.Exists(rm))
        {
            return new OperationState
            {
                Operation = RepositoryOperation.Rebasing,
                IsInteractiveRebase = File.Exists(Path.Combine(rm, "interactive")),
                HeadName = ShortHead(Read("rebase-merge/head-name")),
                Onto = Read("rebase-merge/onto"),
                Current = ToInt(Read("rebase-merge/msgnum")),
                Total = ToInt(Read("rebase-merge/end")),
                StoppedSha = Read("rebase-merge/stopped-sha"),
                StoppedForEdit = File.Exists(Path.Combine(rm, "amend")),
                DoneLines = ReadLines("rebase-merge/done"),
                TodoLines = ReadLines("rebase-merge/git-rebase-todo"),
            };
        }
        var ra = Path.Combine(gitDir, "rebase-apply");
        if (Directory.Exists(ra))
        {
            var isAm = File.Exists(Path.Combine(ra, "applying"));
            return new OperationState
            {
                Operation = isAm ? RepositoryOperation.ApplyingMailbox : RepositoryOperation.Rebasing,
                HeadName = ShortHead(Read("rebase-apply/head-name")),
                Onto = Read("rebase-apply/onto"),
                Current = ToInt(Read("rebase-apply/next")),
                Total = ToInt(Read("rebase-apply/last")),
            };
        }
        if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD")))
            return new OperationState { Operation = RepositoryOperation.Merging, OtherHead = Read("MERGE_HEAD")?.Split('\n')[0] };
        if (File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD")))
            return new OperationState { Operation = RepositoryOperation.CherryPicking, OtherHead = Read("CHERRY_PICK_HEAD") };
        if (File.Exists(Path.Combine(gitDir, "REVERT_HEAD")))
            return new OperationState { Operation = RepositoryOperation.Reverting, OtherHead = Read("REVERT_HEAD") };
        if (File.Exists(Path.Combine(gitDir, "BISECT_LOG")))
            return new OperationState { Operation = RepositoryOperation.Bisecting };
        // Multi-commit cherry-pick/revert sequence paused without conflicts.
        if (Directory.Exists(Path.Combine(gitDir, "sequencer")) && File.Exists(Path.Combine(gitDir, "sequencer", "todo")))
        {
            var todo = ReadLines("sequencer/todo");
            var op = todo.FirstOrDefault()?.StartsWith("revert") == true ? RepositoryOperation.Reverting : RepositoryOperation.CherryPicking;
            return new OperationState { Operation = op, TodoLines = todo };
        }
        return OperationState.None;
    }
}
