namespace GitSplice.Core;

public sealed class CommitInfo
{
    public required string Sha { get; init; }
    public required IReadOnlyList<string> Parents { get; init; }
    public string AuthorName { get; init; } = "";
    public string AuthorEmail { get; init; } = "";
    public DateTimeOffset AuthorDate { get; init; }
    public string CommitterName { get; init; } = "";
    public DateTimeOffset CommitDate { get; init; }
    public string Subject { get; init; } = "";

    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
    public bool IsMerge => Parents.Count > 1;
    public bool IsRoot => Parents.Count == 0;
    public override string ToString() => $"{ShortSha} {Subject}";
}

public sealed class CommitDetails
{
    public required string Sha { get; init; }
    public required IReadOnlyList<string> Parents { get; init; }
    public string AuthorName { get; init; } = "";
    public string AuthorEmail { get; init; } = "";
    public DateTimeOffset AuthorDate { get; init; }
    public string CommitterName { get; init; } = "";
    public string CommitterEmail { get; init; } = "";
    public DateTimeOffset CommitDate { get; init; }
    public string Message { get; init; } = "";
    public IReadOnlyList<ChangedFile> Files { get; init; } = Array.Empty<ChangedFile>();
}

public enum ChangeKind { Added, Modified, Deleted, Renamed, Copied, TypeChanged, Unmerged, Unknown }

/// <summary>A file changed by a commit (name-status).</summary>
public sealed record ChangedFile(ChangeKind Kind, string Path, string? OldPath, int Similarity = 0)
{
    public string KindLetter => Kind switch
    {
        ChangeKind.Added => "A",
        ChangeKind.Modified => "M",
        ChangeKind.Deleted => "D",
        ChangeKind.Renamed => "R",
        ChangeKind.Copied => "C",
        ChangeKind.TypeChanged => "T",
        ChangeKind.Unmerged => "U",
        _ => "?",
    };
}

public enum RefKind { LocalBranch, RemoteBranch, Tag, Stash, Other }

public sealed class GitRef
{
    public required string FullName { get; init; }
    public required string Name { get; init; }
    public required RefKind Kind { get; init; }
    /// <summary>The commit this ref points to (annotated tags are peeled).</summary>
    public required string Sha { get; init; }
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool UpstreamGone { get; init; }
    /// <summary>True for the branch checked out in the current worktree.</summary>
    public bool IsHead { get; init; }
    /// <summary>Worktree where this branch is checked out (current one included), if any.</summary>
    public string? WorktreePath { get; init; }
    public DateTimeOffset CommitDate { get; init; }
    public string Subject { get; init; } = "";

    public string? RemoteName => Kind == RefKind.RemoteBranch ? Name.Split('/', 2)[0] : null;
    /// <summary>Branch name without the remote prefix (for remote branches).</summary>
    public string BranchNameOnRemote => Kind == RefKind.RemoteBranch && Name.Contains('/') ? Name.Split('/', 2)[1] : Name;
    public bool IsCheckedOutElsewhere => WorktreePath != null && !IsHead;
    public override string ToString() => Name;
}

public sealed record RemoteInfo(string Name, string FetchUrl, string PushUrl);

public sealed record StashEntry(int Index, string Name, string Sha, string Message, DateTimeOffset Date);

public sealed class WorktreeInfo
{
    public required string Path { get; init; }
    public string? HeadSha { get; init; }
    /// <summary>Short branch name, null if detached or bare.</summary>
    public string? Branch { get; init; }
    public bool IsDetached { get; init; }
    public bool IsBare { get; init; }
    public bool IsLocked { get; init; }
    public string? LockReason { get; init; }
    public bool IsPrunable { get; init; }
    public string? PrunableReason { get; init; }
    public bool IsMain { get; init; }
    public bool IsCurrent { get; set; }

    public string DisplayName => System.IO.Path.GetFileName(Path.TrimEnd('/', '\\')) is { Length: > 0 } folderName ? folderName : Path;
    public string HeadDisplay => IsBare ? "(bare)" : Branch ?? (HeadSha is { Length: > 8 } sha ? $"detached @ {sha[..8]}" : "detached");
}

/// <summary>Live status of a worktree (dirty files, ahead/behind, in-progress operation).</summary>
public sealed class WorktreeStatus
{
    public int Staged { get; init; }
    public int Unstaged { get; init; }
    public int Untracked { get; init; }
    public int Conflicts { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public string? Upstream { get; init; }
    public RepositoryOperation Operation { get; init; }
    public string? OperationProgress { get; init; }
    public bool IsClean => Staged == 0 && Unstaged == 0 && Untracked == 0 && Conflicts == 0;
    public bool Missing { get; init; }
}

public enum RepositoryOperation { None, Rebasing, Merging, CherryPicking, Reverting, Bisecting, ApplyingMailbox }

public enum ResetMode { Soft, Mixed, Hard, Keep }

public sealed class FileStatusEntry
{
    public required string Path { get; init; }
    public string? OrigPath { get; init; }
    /// <summary>Index (staged) status letter, '.' when unchanged.</summary>
    public char Index { get; init; } = '.';
    /// <summary>Work tree status letter, '.' when unchanged.</summary>
    public char WorkTree { get; init; } = '.';
    public bool IsUntracked { get; init; }
    public bool IsIgnored { get; init; }
    public bool IsConflict { get; init; }
    public bool IsSubmodule { get; init; }
    /// <summary>Two-letter conflict code (UU, AA, DU, UD, AU, UA, DD) for unmerged entries.</summary>
    public string? ConflictCode { get; init; }

    public bool HasStaged => !IsUntracked && !IsConflict && !IsIgnored && Index != '.';
    public bool HasUnstaged => IsUntracked || (!IsConflict && WorkTree != '.');

    public string ConflictDescription => ConflictCode switch
    {
        "UU" => "both modified",
        "AA" => "both added",
        "DD" => "both deleted",
        "AU" => "added by us",
        "UA" => "added by them",
        "DU" => "deleted by us",
        "UD" => "deleted by them",
        _ => "conflict",
    };
}

public sealed class RepositoryStatus
{
    public string? BranchHead { get; init; }
    public string? HeadSha { get; init; }
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool IsDetached => BranchHead == "(detached)";
    public bool IsInitial => HeadSha == "(initial)";
    public IReadOnlyList<FileStatusEntry> Files { get; init; } = Array.Empty<FileStatusEntry>();

    public IEnumerable<FileStatusEntry> Staged => Files.Where(file => file.HasStaged);
    public IEnumerable<FileStatusEntry> Unstaged => Files.Where(file => file.HasUnstaged);
    public IEnumerable<FileStatusEntry> Conflicts => Files.Where(file => file.IsConflict);
}

public sealed class OperationState
{
    public RepositoryOperation Operation { get; init; }
    public bool IsInteractiveRebase { get; init; }
    public string? HeadName { get; init; }
    public string? Onto { get; init; }
    public int Current { get; init; }
    public int Total { get; init; }
    public string? StoppedSha { get; init; }
    /// <summary>True when an interactive rebase stopped at an "edit" (amend) point.</summary>
    public bool StoppedForEdit { get; init; }
    public IReadOnlyList<string> DoneLines { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> TodoLines { get; init; } = Array.Empty<string>();
    public string? OtherHead { get; init; }

    public static readonly OperationState None = new() { Operation = RepositoryOperation.None };

    public string Describe()
    {
        return Operation switch
        {
            RepositoryOperation.None => "",
            RepositoryOperation.Rebasing => Total > 0
                ? $"Rebase{(HeadName != null ? " of " + HeadName : "")} in progress — step {Current}/{Total}"
                : "Rebase in progress",
            RepositoryOperation.Merging => "Merge in progress",
            RepositoryOperation.CherryPicking => "Cherry-pick in progress",
            RepositoryOperation.Reverting => "Revert in progress",
            RepositoryOperation.Bisecting => "Bisect in progress",
            RepositoryOperation.ApplyingMailbox => "git am in progress",
            _ => Operation.ToString(),
        };
    }
}
