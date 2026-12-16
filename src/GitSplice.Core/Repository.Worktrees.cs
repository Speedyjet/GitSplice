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
        var result = await TryQueryAsync("worktree", "list", "--porcelain", "-z").ConfigureAwait(false);
        List<WorktreeInfo> list;
        if (result.Success) list = WorktreeParser.Parse(result.StdOut, nulSeparated: true);
        else
        {
            var fallbackResult = await QueryAsync("worktree", "list", "--porcelain").ConfigureAwait(false);
            list = WorktreeParser.Parse(fallbackResult.StdOut, nulSeparated: false);
        }
        foreach (var worktree in list) worktree.IsCurrent = PathUtil.Same(worktree.Path, WorkTree);
        return list;
    }

    public async Task<WorktreeStatus> GetWorktreeStatusAsync(WorktreeInfo worktree)
    {
        if (worktree.IsBare) return new WorktreeStatus();
        if (!Directory.Exists(worktree.Path)) return new WorktreeStatus { Missing = true };

        var result = await Runner.RunAsync(worktree.Path,
            new[] { "status", "--porcelain=v2", "-z", "--branch", "--untracked-files=normal" },
            new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        if (!result.Success) return new WorktreeStatus { Missing = true };
        var status = StatusParser.Parse(result.StdOut);

        var gitDirResult = await Runner.RunAsync(worktree.Path, new[] { "rev-parse", "--path-format=absolute", "--git-dir" },
            new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        var operation = gitDirResult.Success ? ReadOperationState(PathUtil.Normalize(gitDirResult.StdOut.Trim())) : OperationState.None;

        return new WorktreeStatus
        {
            Staged = status.Files.Count(file => file.HasStaged),
            Unstaged = status.Files.Count(file => !file.IsUntracked && file.HasUnstaged),
            Untracked = status.Files.Count(file => file.IsUntracked),
            Conflicts = status.Files.Count(file => file.IsConflict),
            Ahead = status.Ahead,
            Behind = status.Behind,
            Upstream = status.Upstream,
            Operation = operation.Operation,
            OperationProgress = operation.Operation == RepositoryOperation.None ? null : operation.Describe(),
        };
    }

    public async Task<GitResult> AddWorktreeAsync(WorktreeAddOptions options)
    {
        var args = new List<string> { "worktree", "add" };
        if (options.Force) args.Add("--force");
        if (options.Lock)
        {
            args.Add("--lock");
            if (!string.IsNullOrWhiteSpace(options.LockReason)) { args.Add("--reason"); args.Add(options.LockReason!); }
        }
        if (options.NoCheckout) args.Add("--no-checkout");
        if (options.Detach) args.Add("--detach");
        if (options.Track) args.Add("--track");
        if (!string.IsNullOrWhiteSpace(options.NewBranch))
        {
            args.Add(options.ResetNewBranch ? "-B" : "-b");
            args.Add(options.NewBranch!);
        }
        args.Add(options.Path);
        if (!string.IsNullOrWhiteSpace(options.CommitIsh)) args.Add(options.CommitIsh!);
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
        var result = dryRun
            ? await RunAsync("worktree", "prune", "--dry-run", "--verbose").ConfigureAwait(false)
            : await RunAsync("worktree", "prune", "--verbose").ConfigureAwait(false);
        return (result.StdOut + result.StdErr).Trim();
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
        var safe = string.Concat(branchOrName.Select(character => Path.GetInvalidFileNameChars().Contains(character) || character == '/' ? '-' : character));
        return Path.Combine(parent, repoName + ".worktrees", safe);
    }

    // ---- in-progress operation detection --------------------------------------------------

    public OperationState GetOperationState() => ReadOperationState(GitDir);

    internal static OperationState ReadOperationState(string gitDir)
    {
        string? Read(string relativePath)
        {
            var path = Path.Combine(gitDir, relativePath);
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; } catch { return null; }
        }
        IReadOnlyList<string> ReadLines(string relativePath)
        {
            var path = Path.Combine(gitDir, relativePath);
            try
            {
                return File.Exists(path)
                    ? File.ReadAllLines(path).Where(line => line.Length > 0 && !line.StartsWith('#')).ToList()
                    : Array.Empty<string>();
            }
            catch { return Array.Empty<string>(); }
        }
        static int ToInt(string? text) => int.TryParse(text, out var number) ? number : 0;
        static string? ShortHead(string? headName) => headName != null && headName.StartsWith("refs/heads/") ? headName[11..] : headName;

        var rebaseMergeDir = Path.Combine(gitDir, "rebase-merge");
        if (Directory.Exists(rebaseMergeDir))
        {
            return new OperationState
            {
                Operation = RepositoryOperation.Rebasing,
                IsInteractiveRebase = File.Exists(Path.Combine(rebaseMergeDir, "interactive")),
                HeadName = ShortHead(Read("rebase-merge/head-name")),
                Onto = Read("rebase-merge/onto"),
                Current = ToInt(Read("rebase-merge/msgnum")),
                Total = ToInt(Read("rebase-merge/end")),
                StoppedSha = Read("rebase-merge/stopped-sha"),
                StoppedForEdit = File.Exists(Path.Combine(rebaseMergeDir, "amend")),
                DoneLines = ReadLines("rebase-merge/done"),
                TodoLines = ReadLines("rebase-merge/git-rebase-todo"),
            };
        }
        var rebaseApplyDir = Path.Combine(gitDir, "rebase-apply");
        if (Directory.Exists(rebaseApplyDir))
        {
            var isAm = File.Exists(Path.Combine(rebaseApplyDir, "applying"));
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
            var operation = todo.FirstOrDefault()?.StartsWith("revert") == true ? RepositoryOperation.Reverting : RepositoryOperation.CherryPicking;
            return new OperationState { Operation = operation, TodoLines = todo };
        }
        return OperationState.None;
    }
}
