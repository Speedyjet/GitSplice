using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Controls;
using GitSplice.App.Services;
using GitSplice.Core;
using GitSplice.Core.Parsing;

namespace GitSplice.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private GitRunner _runner;
    private string? _fingerprint;
    private readonly DispatcherTimer _pollTimer;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _watchDebounce;
    private bool _refreshing;

    public Window? Owner { get; set; }
    public AppSettings Settings => _settings;

    [ObservableProperty] private Repository? _repo;
    [ObservableProperty] private string _title = "GitSplice";
    [ObservableProperty] private string _statusText = "Open a repository: File → Open (Ctrl+O)";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasRepo;
    [ObservableProperty] private string _headText = "";

    // In-progress operation banner
    [ObservableProperty] private bool _isOperationInProgress;
    [ObservableProperty] private string _operationText = "";
    [ObservableProperty] private bool _canEditTodo;
    [ObservableProperty] private bool _canSkip;

    // History
    public ObservableCollection<CommitRowViewModel> Commits { get; } = new();
    [ObservableProperty] private CommitRowViewModel? _selectedCommit;
    public List<CommitRowViewModel> SelectedCommits { get; set; } = new();
    [ObservableProperty] private double _graphColumnWidth = 40;
    [ObservableProperty] private string _searchText = "";

    // Sidebar
    public ObservableCollection<BranchItemViewModel> LocalBranches { get; } = new();
    public ObservableCollection<BranchItemViewModel> RemoteBranches { get; } = new();
    public ObservableCollection<BranchItemViewModel> Tags { get; } = new();
    public ObservableCollection<StashItemViewModel> Stashes { get; } = new();
    public ObservableCollection<WorktreeItemViewModel> Worktrees { get; } = new();
    public ObservableCollection<string> RecentRepositories { get; } = new();

    // Working tree
    public ObservableCollection<FileItemViewModel> UnstagedFiles { get; } = new();
    public ObservableCollection<FileItemViewModel> StagedFiles { get; } = new();
    public ObservableCollection<FileItemViewModel> ConflictFiles { get; } = new();
    public List<FileItemViewModel> SelectedUnstaged { get; set; } = new();
    public List<FileItemViewModel> SelectedStaged { get; set; } = new();
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private string _changesHeader = "Changes";
    [ObservableProperty] private string _commitMessage = "";
    [ObservableProperty] private bool _amend;

    // Commit details
    public ObservableCollection<FileItemViewModel> CommitFiles { get; } = new();
    [ObservableProperty] private CommitDetails? _details;
    [ObservableProperty] private string _detailsText = "";
    [ObservableProperty] private FileItemViewModel? _selectedCommitFile;

    // Diff
    [ObservableProperty] private DiffViewModel? _diff;
    public List<DiffLineViewModel> SelectedDiffLines { get; set; } = new();
    [ObservableProperty] private int _bottomTabIndex;

    // Output
    public ObservableCollection<string> OutputLines { get; } = new();
    [ObservableProperty] private string _commandText = "";

    public MainViewModel(AppSettings settings)
    {
        _settings = settings;
        _runner = new GitRunner(settings.GitPath);
        foreach (var recentPath in settings.RecentRepositories) RecentRepositories.Add(recentPath);

        GitRunner.CommandExecuted += OnCommandExecuted;

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _pollTimer.Start();

        DiffSettings.Instance.SideBySide = settings.DiffSideBySide;
        DiffSettings.Instance.WholeFile = settings.DiffWholeFile;
        DiffSettings.Instance.PropertyChanged += async (_, e) =>
        {
            _settings.DiffSideBySide = DiffSettings.Instance.SideBySide;
            _settings.DiffWholeFile = DiffSettings.Instance.WholeFile;
            _settings.Save();
            if (e.PropertyName == nameof(DiffSettings.WholeFile)) await ReloadDiffAsync();
        };

        _watchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _watchDebounce.Tick += async (_, _) =>
        {
            _watchDebounce.Stop();
            if (!IsBusy) await RefreshStatusAsync();
        };
    }

    private void OnCommandExecuted(GitResult result)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {result.CommandLine}  ({(result.Success ? "ok" : "exit " + result.ExitCode)}, {result.Duration.TotalMilliseconds:0} ms)";
            OutputLines.Add(line);
            if (!result.Success && !string.IsNullOrWhiteSpace(result.Message))
                foreach (var messageLine in result.Message.Split('\n').Take(12)) OutputLines.Add("    " + messageLine.TrimEnd('\r'));
            while (OutputLines.Count > 3000) OutputLines.RemoveAt(0);
        });
    }

    // ---- opening ------------------------------------------------------------------------

    public async Task OpenRepositoryAsync(string path)
    {
        try
        {
            IsBusy = true;
            var repo = await Repository.OpenAsync(path, _runner);
            Repo = repo;
            HasRepo = true;
            Title = $"GitSplice — {Path.GetFileName(repo.WorkTree)}{(repo.IsLinkedWorktree ? " (worktree)" : "")} — {repo.WorkTree}";
            _settings.AddRecent(repo.WorkTree);
            RecentRepositories.Clear();
            foreach (var recentPath in _settings.RecentRepositories) RecentRepositories.Add(recentPath);
            CommitMessage = "";
            Amend = false;
            Diff = null;
            SetupWatcher(repo.WorkTree);
            _fingerprint = null;
            IsBusy = false;
            await RefreshAllAsync();
            StatusText = $"Opened {repo.WorkTree}";
            _ = RefreshPullRequestsAsync();
        }
        catch (Exception ex)
        {
            IsBusy = false;
            await ShowErrorAsync("Open repository", ex);
        }
    }

    private void SetupWatcher(string dir)
    {
        _watcher?.Dispose();
        try
        {
            _watcher = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler onFileChanged = (_, e) =>
            {
                var relativePath = e.FullPath.Length > dir.Length ? e.FullPath[dir.Length..].TrimStart('/', '\\') : "";
                if (relativePath.StartsWith(".git", StringComparison.OrdinalIgnoreCase)) return; // handled by fingerprint polling
                Dispatcher.UIThread.Post(() => { _watchDebounce.Stop(); _watchDebounce.Start(); });
            };
            _watcher.Changed += onFileChanged;
            _watcher.Created += onFileChanged;
            _watcher.Deleted += onFileChanged;
            _watcher.Renamed += (sender, e) => onFileChanged(sender, e);
        }
        catch
        {
            _watcher = null;
        }
    }

    private async Task PollAsync()
    {
        if (Repo == null || IsBusy || _refreshing) return;
        string fingerprint;
        try { fingerprint = Repo.GetStateFingerprint(); } catch { return; }
        if (fingerprint != _fingerprint)
        {
            _fingerprint = fingerprint;
            await RefreshAllAsync();
        }
    }

    public async Task OnWindowActivatedAsync()
    {
        if (Repo != null && !IsBusy) await RefreshAllAsync();
    }

    // ---- refreshing ---------------------------------------------------------------------

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        if (Repo == null || _refreshing) return;
        _refreshing = true;
        try
        {
            _fingerprint = Repo.GetStateFingerprint();
            await RefreshHistoryAsync();
            await RefreshStatusAsync();
            await RefreshWorktreesAsync();
            UpdateOperationState();
        }
        catch (Exception ex)
        {
            StatusText = "Refresh failed: " + ex.Message;
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RefreshHistoryAsync()
    {
        if (Repo == null) return;
        var repo = Repo;
        var refs = await repo.GetRefsAsync();
        var worktrees = await repo.GetWorktreesAsync();
        var log = await repo.GetLogAsync(new LogOptions
        {
            MaxCount = _settings.LogLimit,
            Search = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
            SearchMode = CurrentSearchMode,
        });
        var graph = GraphLayout.Compute(log);
        var headSha = await repo.ResolveAsync("HEAD");
        var bisect = await repo.GetBisectStateAsync();
        ApplyBisectState(bisect);

        // Badges by commit
        var badges = new Dictionary<string, List<RefBadge>>();
        void Add(string sha, RefBadge badge)
        {
            if (!badges.TryGetValue(sha, out var list)) badges[sha] = list = new List<RefBadge>();
            list.Add(badge);
        }
        foreach (var gitRef in refs.OrderBy(gitRef => gitRef.Kind).ThenByDescending(gitRef => gitRef.IsHead))
        {
            switch (gitRef.Kind)
            {
                case RefKind.LocalBranch:
                    Add(gitRef.Sha, new RefBadge
                    {
                        Text = gitRef.IsHead ? "HEAD → " + gitRef.Name : gitRef.Name,
                        Background = gitRef.IsHead ? Palette.HeadBranch : Palette.LocalBranch,
                        Weight = gitRef.IsHead ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal,
                        ToolTip = gitRef.Upstream != null ? $"tracks {gitRef.Upstream}" : null,
                    });
                    break;
                case RefKind.RemoteBranch:
                    Add(gitRef.Sha, new RefBadge { Text = gitRef.Name, Background = Palette.RemoteBranch });
                    break;
                case RefKind.Tag:
                    Add(gitRef.Sha, new RefBadge { Text = "◆ " + gitRef.Name, Background = Palette.Tag });
                    break;
            }
        }
        foreach (var worktreeInfo in worktrees.Where(worktree => worktree.HeadSha != null && !worktree.IsBare))
        {
            if (worktreeInfo.IsCurrent && worktreeInfo.Branch != null) continue; // shown as HEAD → branch
            Add(worktreeInfo.HeadSha!, new RefBadge
            {
                Text = "⎇ " + worktreeInfo.DisplayName + (worktreeInfo.Branch == null ? " (detached)" : ""),
                Background = Palette.Worktree,
                ToolTip = worktreeInfo.Path,
            });
        }
        foreach (var (sha, badge) in BisectBadges(bisect)) Add(sha, badge);
        if (headSha != null && refs.All(gitRef => !gitRef.IsHead))
            Add(headSha, new RefBadge { Text = "HEAD (detached)", Background = Palette.HeadBranch, Weight = Avalonia.Media.FontWeight.Bold });

        int maxLanes = graph.Count == 0 ? 1 : Math.Min(graph.Max(graphRow => graphRow.LaneCount), 24);
        GraphColumnWidth = maxLanes * GraphCell.LaneWidth + 6;

        var selectedSha = SelectedCommit?.Commit.Sha;
        Commits.Clear();
        for (int i = 0; i < log.Count; i++)
        {
            Commits.Add(new CommitRowViewModel
            {
                Commit = log[i],
                Graph = graph[i],
                Owner = this,
                Badges = badges.TryGetValue(log[i].Sha, out var commitBadges) ? commitBadges : new List<RefBadge>(),
                IsHead = log[i].Sha == headSha,
                GraphWidth = GraphColumnWidth,
            });
        }
        if (selectedSha != null)
            SelectedCommit = Commits.FirstOrDefault(row => row.Commit.Sha == selectedSha);

        LocalBranches.Clear();
        RemoteBranches.Clear();
        Tags.Clear();
        foreach (var gitRef in refs.Where(gitRef => gitRef.Kind == RefKind.LocalBranch).OrderBy(gitRef => gitRef.Name, StringComparer.OrdinalIgnoreCase))
            LocalBranches.Add(new BranchItemViewModel { Ref = gitRef, Owner = this });
        foreach (var gitRef in refs.Where(gitRef => gitRef.Kind == RefKind.RemoteBranch).OrderBy(gitRef => gitRef.Name, StringComparer.OrdinalIgnoreCase))
            RemoteBranches.Add(new BranchItemViewModel { Ref = gitRef, Owner = this });
        foreach (var gitRef in refs.Where(gitRef => gitRef.Kind == RefKind.Tag).OrderByDescending(gitRef => gitRef.CommitDate))
            Tags.Add(new BranchItemViewModel { Ref = gitRef, Owner = this });

        Stashes.Clear();
        foreach (var stash in await repo.GetStashesAsync()) Stashes.Add(new StashItemViewModel { Stash = stash, Owner = this });

        var head = refs.FirstOrDefault(gitRef => gitRef.IsHead);
        HeadText = head != null
            ? $"{head.Name}{(head.Upstream != null ? $"  ⇄ {head.Upstream}" : "")}{(head.Ahead > 0 ? $"  ↑{head.Ahead}" : "")}{(head.Behind > 0 ? $"  ↓{head.Behind}" : "")}"
            : headSha != null ? $"detached HEAD @ {headSha[..8]}" : "no commits yet";
    }

    public async Task RefreshStatusAsync()
    {
        if (Repo == null) return;
        RepositoryStatus status;
        try { status = await Repo.GetStatusAsync(); }
        catch { return; }

        var selUnstaged = SelectedUnstaged.Select(file => file.Path).ToHashSet();
        var selStaged = SelectedStaged.Select(file => file.Path).ToHashSet();

        Sync(UnstagedFiles, status.Files.Where(file => file.HasUnstaged && !file.IsConflict)
            .Select(file => new FileItemViewModel { Status = file, IsStagedSide = false, Owner = this }).ToList());
        Sync(StagedFiles, status.Files.Where(file => file.HasStaged)
            .Select(file => new FileItemViewModel { Status = file, IsStagedSide = true, Owner = this }).ToList());
        Sync(ConflictFiles, status.Files.Where(file => file.IsConflict)
            .Select(file => new FileItemViewModel { Status = file, Owner = this }).ToList());
        HasConflicts = ConflictFiles.Count > 0;

        var total = UnstagedFiles.Count + StagedFiles.Count + ConflictFiles.Count;
        ChangesHeader = total == 0 ? "Changes" : $"Changes ({total})";

        // Keep the open diff in sync with disk if it is a working-tree diff.
        if (Diff is { Source: DiffSource.Unstaged or DiffSource.Staged } workingDiff && workingDiff.File != null)
        {
            var still = (workingDiff.Source == DiffSource.Unstaged ? UnstagedFiles : StagedFiles).FirstOrDefault(file => file.Path == workingDiff.File.Path);
            if (still == null) Diff = null;
            else await ShowWorkingDiffAsync(still, workingDiff.Source == DiffSource.Staged, keepIfSame: true);
        }
        _ = selUnstaged; _ = selStaged;
    }

    /// <summary>Replaces list contents only when they changed (keeps selection stable during polling).</summary>
    private static void Sync(ObservableCollection<FileItemViewModel> target, List<FileItemViewModel> items)
    {
        static string Key(FileItemViewModel fileItem) => $"{fileItem.Path}|{fileItem.Letter}|{fileItem.OldPath}";
        if (target.Count == items.Count && target.Select(Key).SequenceEqual(items.Select(Key))) return;
        target.Clear();
        foreach (var item in items) target.Add(item);
    }

    private async Task RefreshWorktreesAsync()
    {
        if (Repo == null) return;
        var list = await Repo.GetWorktreesAsync();
        Worktrees.Clear();
        var viewModels = list.Select(worktree => new WorktreeItemViewModel { Info = worktree, Owner = this }).ToList();
        foreach (var vm in viewModels) Worktrees.Add(vm);
        foreach (var vm in viewModels)
        {
            try { vm.Status = await Repo.GetWorktreeStatusAsync(vm.Info); }
            catch { }
        }
    }

    private void UpdateOperationState()
    {
        if (Repo == null) { IsOperationInProgress = false; return; }
        var state = Repo.GetOperationState();
        // Bisect has its own banner with Good / Bad / Skip.
        IsOperationInProgress = state.Operation is not (RepositoryOperation.None or RepositoryOperation.Bisecting);
        CanEditTodo = state.Operation == RepositoryOperation.Rebasing && state.IsInteractiveRebase;
        CanSkip = state.Operation is RepositoryOperation.Rebasing or RepositoryOperation.CherryPicking or RepositoryOperation.Reverting;
        if (!IsOperationInProgress) { OperationText = ""; return; }

        var text = state.Describe();
        if (state.Operation == RepositoryOperation.Rebasing)
        {
            if (HasConflicts) text += $" — stopped on conflicts in {ConflictFiles.Count} file(s). Resolve them, then Continue.";
            else if (state.StoppedForEdit) text += $" — stopped to edit {Short(state.StoppedSha)}. Amend or split the commit, then Continue.";
            else if (state.TodoLines.Count > 0) text += $" — paused. {state.TodoLines.Count} step(s) left.";
        }
        else if (HasConflicts) text += $" — {ConflictFiles.Count} conflicted file(s).";
        else text += " — all conflicts resolved, press Continue to commit.";
        OperationText = text;
    }

    private static string Short(string? sha) => sha is { Length: > 8 } ? sha[..8] : sha ?? "";

    partial void OnSearchTextChanged(string value) => _searchDebounce();

    private CancellationTokenSource? _searchCts;
    private async void _searchDebounce()
    {
        _searchCts?.Cancel();
        var cancellation = _searchCts = new CancellationTokenSource();
        try { await Task.Delay(400, cancellation.Token); } catch { return; }
        if (!cancellation.IsCancellationRequested) await RefreshAllAsync();
    }

    // ---- selection → details/diff ----------------------------------------------------------

    partial void OnSelectedCommitChanged(CommitRowViewModel? value)
    {
        _ = LoadCommitDetailsAsync(value);
    }

    private async Task LoadCommitDetailsAsync(CommitRowViewModel? row)
    {
        if (Repo == null || row == null) return;
        try
        {
            var details = await Repo.GetCommitDetailsAsync(row.Commit.Sha);
            if (SelectedCommit != row) return;
            Details = details;
            DetailsText =
                $"{details.Message}\n\n" +
                $"Commit:    {details.Sha}\n" +
                $"Parents:   {string.Join(", ", details.Parents.Select(parent => parent[..Math.Min(10, parent.Length)]))}\n" +
                $"Author:    {details.AuthorName} <{details.AuthorEmail}>  {details.AuthorDate:yyyy-MM-dd HH:mm:ss zzz}\n" +
                $"Committer: {details.CommitterName} <{details.CommitterEmail}>  {details.CommitDate:yyyy-MM-dd HH:mm:ss zzz}";
            CommitFiles.Clear();
            foreach (var file in details.Files) CommitFiles.Add(new FileItemViewModel { Changed = file, Owner = this });
            BottomTabIndex = 1;
            SelectedCommitFile = CommitFiles.FirstOrDefault();
            _ = AppendSignatureAsync(row);
        }
        catch (Exception ex)
        {
            DetailsText = ex.Message;
        }
    }

    partial void OnSelectedCommitFileChanged(FileItemViewModel? value)
    {
        _ = ShowCommitFileDiffAsync(value);
    }

    private async Task ShowCommitFileDiffAsync(FileItemViewModel? file)
    {
        if (Repo == null || file?.Changed == null || Details == null) return;
        try
        {
            var diff = await Repo.GetCommitFileDiffAsync(Details.Sha, file.Changed, Details.Parents, DiffSettings.Instance.ContextLines);
            Diff = DiffViewModel.Create($"{file.Path} @ {Details.Sha[..8]}", diff, DiffSource.Commit, file);
        }
        catch (Exception ex)
        {
            Diff = new DiffViewModel { Title = file.Path, Source = DiffSource.Commit, Message = ex.Message };
        }
    }

    private async Task ReloadDiffAsync()
    {
        var current = Diff;
        if (current?.File == null) return;
        if (current.Source == DiffSource.Commit) await ShowCommitFileDiffAsync(current.File);
        else if (current.Source is DiffSource.Unstaged or DiffSource.Staged) await ShowWorkingDiffAsync(current.File, current.Source == DiffSource.Staged);
    }

    public async Task ShowWorkingDiffAsync(FileItemViewModel file, bool staged, bool keepIfSame = false)
    {
        if (Repo == null || file.Status == null) return;
        try
        {
            var diff = await Repo.GetWorkingDiffAsync(file.Status, staged, DiffSettings.Instance.ContextLines);
            var vm = DiffViewModel.Create(file.Path + (staged ? "  (staged)" : "  (working tree)"), diff,
                staged ? DiffSource.Staged : DiffSource.Unstaged, file);
            if (keepIfSame && Diff != null && Diff.Title == vm.Title &&
                Diff.Lines.Select(line => line.Marker + line.Text).SequenceEqual(vm.Lines.Select(line => line.Marker + line.Text)))
                return;
            Diff = vm;
        }
        catch (Exception ex)
        {
            Diff = new DiffViewModel { Title = file.Path, Source = DiffSource.Unstaged, Message = ex.Message };
        }
    }

    // ---- error helpers -------------------------------------------------------------------------

    public async Task ShowErrorAsync(string title, Exception ex)
    {
        var details = ex is GitException gitError ? $"{gitError.Message}\n\n$ {gitError.Result.CommandLine}" : ex.Message;
        if (ex is not GitException) ErrorLog.Write(title, ex); // git failures are already logged with their command
        StatusText = $"{title} failed";
        if (Owner != null) await Dialogs.ShowMessageAsync(Owner, title + " failed", details, isError: true);
    }

    /// <summary>Runs a repository action with busy state, error reporting and a refresh afterwards.</summary>
    private async Task<bool> RunAsync(string description, Func<Repository, Task> action, bool refresh = true)
    {
        if (Repo == null) return false;
        IsBusy = true;
        StatusText = description + "…";
        try
        {
            await action(Repo);
            StatusText = description + " — done";
            return true;
        }
        catch (Exception ex)
        {
            IsBusy = false;
            await ShowErrorAsync(description, ex);
            return false;
        }
        finally
        {
            IsBusy = false;
            if (refresh) await RefreshAllAsync();
        }
    }
}
