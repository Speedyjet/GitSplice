using CommunityToolkit.Mvvm.ComponentModel;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public enum WorktreeMode { NewBranch, ExistingBranch, Detached }

public sealed partial class WorktreeAddViewModel : ObservableObject
{
    private readonly Repository _repo;
    private readonly List<GitRef> _local;
    private readonly List<GitRef> _remote;
    private bool _pathEdited;
    private bool _settingPath;

    public WorktreeAddViewModel(Repository repo, List<GitRef> local, List<GitRef> remote, GitRef? sourceRef, string? sourceCommit)
    {
        _repo = repo;
        _local = local;
        _remote = remote;
        StartPoints = local.Select(gitRef => gitRef.Name).Concat(remote.Select(gitRef => gitRef.Name)).ToList();
        AvailableBranches = local.Where(gitRef => gitRef.WorktreePath == null).Select(gitRef => gitRef.Name).ToList();

        if (sourceCommit != null)
        {
            _mode = WorktreeMode.NewBranch;
            _startPoint = sourceCommit;
            StartPoints.Insert(0, sourceCommit);
        }
        else if (sourceRef is { Kind: RefKind.LocalBranch, WorktreePath: null })
        {
            _mode = WorktreeMode.ExistingBranch;
            _existingBranch = sourceRef.Name;
        }
        else if (sourceRef is { Kind: RefKind.RemoteBranch })
        {
            _mode = WorktreeMode.NewBranch;
            _startPoint = sourceRef.Name;
            _newBranch = sourceRef.BranchNameOnRemote;
            _track = true;
        }
        else
        {
            _mode = WorktreeMode.NewBranch;
            _startPoint = sourceRef?.Name ?? local.FirstOrDefault(gitRef => gitRef.IsHead)?.Name ?? "HEAD";
        }
        _existingBranch ??= AvailableBranches.FirstOrDefault();
        UpdateSuggestedPath();
        Validate();
    }

    public List<string> StartPoints { get; }
    public List<string> AvailableBranches { get; }
    public bool HasAvailableBranches => AvailableBranches.Count > 0;

    [ObservableProperty] private WorktreeMode _mode;
    [ObservableProperty] private string? _newBranch;
    [ObservableProperty] private string? _startPoint;
    [ObservableProperty] private string? _existingBranch;
    [ObservableProperty] private string _path = "";
    [ObservableProperty] private bool _track;
    [ObservableProperty] private bool _lock;
    [ObservableProperty] private string? _lockReason;
    [ObservableProperty] private bool _openAfterCreate = true;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private bool _isValid;

    public bool IsNewBranch
    {
        get => Mode == WorktreeMode.NewBranch;
        set { if (value) Mode = WorktreeMode.NewBranch; }
    }
    public bool IsExistingBranch
    {
        get => Mode == WorktreeMode.ExistingBranch;
        set { if (value) Mode = WorktreeMode.ExistingBranch; }
    }
    public bool IsDetached
    {
        get => Mode == WorktreeMode.Detached;
        set { if (value) Mode = WorktreeMode.Detached; }
    }
    public bool ShowStartPoint => Mode != WorktreeMode.ExistingBranch;

    partial void OnModeChanged(WorktreeMode value)
    {
        OnPropertyChanged(nameof(IsNewBranch));
        OnPropertyChanged(nameof(IsExistingBranch));
        OnPropertyChanged(nameof(IsDetached));
        OnPropertyChanged(nameof(ShowStartPoint));
        UpdateSuggestedPath();
        Validate();
    }

    partial void OnNewBranchChanged(string? value) { UpdateSuggestedPath(); Validate(); }
    partial void OnExistingBranchChanged(string? value) { UpdateSuggestedPath(); Validate(); }
    partial void OnStartPointChanged(string? value)
    {
        if (_remote.Any(gitRef => gitRef.Name == value)) Track = true;
        UpdateSuggestedPath();
        Validate();
    }

    partial void OnPathChanged(string value)
    {
        if (!_settingPath) _pathEdited = true;
        Validate();
    }

    private void UpdateSuggestedPath()
    {
        if (_pathEdited) return;
        var name = Mode switch
        {
            WorktreeMode.NewBranch => string.IsNullOrWhiteSpace(NewBranch) ? "new-worktree" : NewBranch!,
            WorktreeMode.ExistingBranch => ExistingBranch ?? "worktree",
            _ => "detached-" + (StartPoint ?? "HEAD").Replace('/', '-'),
        };
        _settingPath = true;
        Path = _repo.SuggestWorktreePath(name);
        _settingPath = false;
    }

    private void Validate()
    {
        string problem = "";
        if (string.IsNullOrWhiteSpace(Path)) problem = "Choose a folder for the worktree.";
        else if (Directory.Exists(Path) && Directory.EnumerateFileSystemEntries(Path).Any()) problem = "The folder exists and is not empty.";
        else if (Mode == WorktreeMode.NewBranch && string.IsNullOrWhiteSpace(NewBranch)) problem = "Enter a name for the new branch.";
        else if (Mode == WorktreeMode.NewBranch && _local.Any(gitRef => gitRef.Name == NewBranch?.Trim())) problem = $"Branch '{NewBranch}' already exists — choose 'Existing branch'.";
        else if (Mode == WorktreeMode.NewBranch && NewBranch!.Any(char.IsWhiteSpace)) problem = "Branch names cannot contain spaces.";
        else if (Mode == WorktreeMode.ExistingBranch && string.IsNullOrWhiteSpace(ExistingBranch)) problem = "All local branches are already checked out in a worktree.";
        else if (Mode != WorktreeMode.ExistingBranch && string.IsNullOrWhiteSpace(StartPoint)) problem = "Choose a start point.";
        Error = problem;
        IsValid = problem.Length == 0;
    }

    public void SetPathFromBrowse(string folder)
    {
        var name = System.IO.Path.GetFileName(Path);
        Path = Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()
            ? System.IO.Path.Combine(folder, name)
            : folder;
    }

    public WorktreeAddOptions BuildOptions() => Mode switch
    {
        WorktreeMode.NewBranch => new WorktreeAddOptions
        {
            Path = Path.Trim(),
            NewBranch = NewBranch!.Trim(),
            CommitIsh = StartPoint,
            Track = Track && _remote.Any(gitRef => gitRef.Name == StartPoint),
            Lock = Lock,
            LockReason = LockReason,
        },
        WorktreeMode.ExistingBranch => new WorktreeAddOptions
        {
            Path = Path.Trim(),
            CommitIsh = ExistingBranch,
            Lock = Lock,
            LockReason = LockReason,
        },
        _ => new WorktreeAddOptions
        {
            Path = Path.Trim(),
            CommitIsh = StartPoint,
            Detach = true,
            Lock = Lock,
            LockReason = LockReason,
        },
    };
}
