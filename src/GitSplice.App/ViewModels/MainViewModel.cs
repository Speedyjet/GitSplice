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
        foreach (var r in settings.RecentRepositories) RecentRepositories.Add(r);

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

    private void OnCommandExecuted(GitResult r)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {r.CommandLine}  ({(r.Success ? "ok" : "exit " + r.ExitCode)}, {r.Duration.TotalMilliseconds:0} ms)";
            OutputLines.Add(line);
            if (!r.Success && !string.IsNullOrWhiteSpace(r.Message))
                foreach (var l in r.Message.Split('\n').Take(12)) OutputLines.Add("    " + l.TrimEnd('\r'));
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
            foreach (var r in _settings.RecentRepositories) RecentRepositories.Add(r);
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
            FileSystemEventHandler h = (_, e) =>
            {
                var rel = e.FullPath.Length > dir.Length ? e.FullPath[dir.Length..].TrimStart('/', '\\') : "";
                if (rel.StartsWith(".git", StringComparison.OrdinalIgnoreCase)) return; // handled by fingerprint polling
                Dispatcher.UIThread.Post(() => { _watchDebounce.Stop(); _watchDebounce.Start(); });
            };
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.Deleted += h;
            _watcher.Renamed += (s, e) => h(s, e);
        }
        catch
        {
            _watcher = null;
        }
    }

    private async Task PollAsync()
    {
        if (Repo == null || IsBusy || _refreshing) return;
        string fp;
        try { fp = Repo.GetStateFingerprint(); } catch { return; }
        if (fp != _fingerprint)
        {
            _fingerprint = fp;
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
        });
        var graph = GraphLayout.Compute(log);
        var headSha = await repo.ResolveAsync("HEAD");

        // Badges by commit
        var badges = new Dictionary<string, List<RefBadge>>();
        void Add(string sha, RefBadge b)
        {
            if (!badges.TryGetValue(sha, out var list)) badges[sha] = list = new List<RefBadge>();
            list.Add(b);
        }
        foreach (var r in refs.OrderBy(r => r.Kind).ThenByDescending(r => r.IsHead))
        {
            switch (r.Kind)
            {
                case RefKind.LocalBranch:
                    Add(r.Sha, new RefBadge
                    {
                        Text = r.IsHead ? "HEAD → " + r.Name : r.Name,
                        Background = r.IsHead ? Palette.HeadBranch : Palette.LocalBranch,
                        Weight = r.IsHead ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal,
                        ToolTip = r.Upstream != null ? $"tracks {r.Upstream}" : null,
                    });
                    break;
                case RefKind.RemoteBranch:
                    Add(r.Sha, new RefBadge { Text = r.Name, Background = Palette.RemoteBranch });
                    break;
                case RefKind.Tag:
                    Add(r.Sha, new RefBadge { Text = "◆ " + r.Name, Background = Palette.Tag });
                    break;
            }
        }
        foreach (var wt in worktrees.Where(w => w.HeadSha != null && !w.IsBare))
        {
            if (wt.IsCurrent && wt.Branch != null) continue; // shown as HEAD → branch
            Add(wt.HeadSha!, new RefBadge
            {
                Text = "⎇ " + wt.DisplayName + (wt.Branch == null ? " (detached)" : ""),
                Background = Palette.Worktree,
                ToolTip = wt.Path,
            });
        }
        if (headSha != null && refs.All(r => !r.IsHead))
            Add(headSha, new RefBadge { Text = "HEAD (detached)", Background = Palette.HeadBranch, Weight = Avalonia.Media.FontWeight.Bold });

        int maxLanes = graph.Count == 0 ? 1 : Math.Min(graph.Max(g => g.LaneCount), 24);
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
                Badges = badges.TryGetValue(log[i].Sha, out var b) ? b : new List<RefBadge>(),
                IsHead = log[i].Sha == headSha,
                GraphWidth = GraphColumnWidth,
            });
        }
        if (selectedSha != null)
            SelectedCommit = Commits.FirstOrDefault(c => c.Commit.Sha == selectedSha);

        LocalBranches.Clear();
        RemoteBranches.Clear();
        Tags.Clear();
        foreach (var r in refs.Where(r => r.Kind == RefKind.LocalBranch).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            LocalBranches.Add(new BranchItemViewModel { Ref = r, Owner = this });
        foreach (var r in refs.Where(r => r.Kind == RefKind.RemoteBranch).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            RemoteBranches.Add(new BranchItemViewModel { Ref = r, Owner = this });
        foreach (var r in refs.Where(r => r.Kind == RefKind.Tag).OrderByDescending(r => r.CommitDate))
            Tags.Add(new BranchItemViewModel { Ref = r, Owner = this });

        Stashes.Clear();
        foreach (var s in await repo.GetStashesAsync()) Stashes.Add(new StashItemViewModel { Stash = s, Owner = this });

        var head = refs.FirstOrDefault(r => r.IsHead);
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

        var selUnstaged = SelectedUnstaged.Select(f => f.Path).ToHashSet();
        var selStaged = SelectedStaged.Select(f => f.Path).ToHashSet();

        Sync(UnstagedFiles, status.Files.Where(f => f.HasUnstaged && !f.IsConflict)
            .Select(f => new FileItemViewModel { Status = f, IsStagedSide = false, Owner = this }).ToList());
        Sync(StagedFiles, status.Files.Where(f => f.HasStaged)
            .Select(f => new FileItemViewModel { Status = f, IsStagedSide = true, Owner = this }).ToList());
        Sync(ConflictFiles, status.Files.Where(f => f.IsConflict)
            .Select(f => new FileItemViewModel { Status = f, Owner = this }).ToList());
        HasConflicts = ConflictFiles.Count > 0;

        var total = UnstagedFiles.Count + StagedFiles.Count + ConflictFiles.Count;
        ChangesHeader = total == 0 ? "Changes" : $"Changes ({total})";

        // Keep the open diff in sync with disk if it is a working-tree diff.
        if (Diff is { Source: DiffSource.Unstaged or DiffSource.Staged } d && d.File != null)
        {
            var still = (d.Source == DiffSource.Unstaged ? UnstagedFiles : StagedFiles).FirstOrDefault(f => f.Path == d.File.Path);
            if (still == null) Diff = null;
            else await ShowWorkingDiffAsync(still, d.Source == DiffSource.Staged, keepIfSame: true);
        }
        _ = selUnstaged; _ = selStaged;
    }

    /// <summary>Replaces list contents only when they changed (keeps selection stable during polling).</summary>
    private static void Sync(ObservableCollection<FileItemViewModel> target, List<FileItemViewModel> items)
    {
        static string Key(FileItemViewModel f) => $"{f.Path}|{f.Letter}|{f.OldPath}";
        if (target.Count == items.Count && target.Select(Key).SequenceEqual(items.Select(Key))) return;
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    private async Task RefreshWorktreesAsync()
    {
        if (Repo == null) return;
        var list = await Repo.GetWorktreesAsync();
        Worktrees.Clear();
        var vms = list.Select(w => new WorktreeItemViewModel { Info = w, Owner = this }).ToList();
        foreach (var vm in vms) Worktrees.Add(vm);
        foreach (var vm in vms)
        {
            try { vm.Status = await Repo.GetWorktreeStatusAsync(vm.Info); }
            catch { }
        }
    }

    private void UpdateOperationState()
    {
        if (Repo == null) { IsOperationInProgress = false; return; }
        var st = Repo.GetOperationState();
        IsOperationInProgress = st.Operation != RepositoryOperation.None;
        CanEditTodo = st.Operation == RepositoryOperation.Rebasing && st.IsInteractiveRebase;
        CanSkip = st.Operation is RepositoryOperation.Rebasing or RepositoryOperation.CherryPicking or RepositoryOperation.Reverting;
        if (!IsOperationInProgress) { OperationText = ""; return; }

        var text = st.Describe();
        if (st.Operation == RepositoryOperation.Rebasing)
        {
            if (HasConflicts) text += $" — stopped on conflicts in {ConflictFiles.Count} file(s). Resolve them, then Continue.";
            else if (st.StoppedForEdit) text += $" — stopped to edit {Short(st.StoppedSha)}. Amend or split the commit, then Continue.";
            else if (st.TodoLines.Count > 0) text += $" — paused. {st.TodoLines.Count} step(s) left.";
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
        var cts = _searchCts = new CancellationTokenSource();
        try { await Task.Delay(400, cts.Token); } catch { return; }
        if (!cts.IsCancellationRequested) await RefreshAllAsync();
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
            var d = await Repo.GetCommitDetailsAsync(row.Commit.Sha);
            if (SelectedCommit != row) return;
            Details = d;
            DetailsText =
                $"{d.Message}\n\n" +
                $"Commit:    {d.Sha}\n" +
                $"Parents:   {string.Join(", ", d.Parents.Select(p => p[..Math.Min(10, p.Length)]))}\n" +
                $"Author:    {d.AuthorName} <{d.AuthorEmail}>  {d.AuthorDate:yyyy-MM-dd HH:mm:ss zzz}\n" +
                $"Committer: {d.CommitterName} <{d.CommitterEmail}>  {d.CommitDate:yyyy-MM-dd HH:mm:ss zzz}";
            CommitFiles.Clear();
            foreach (var f in d.Files) CommitFiles.Add(new FileItemViewModel { Changed = f, Owner = this });
            BottomTabIndex = 1;
            SelectedCommitFile = CommitFiles.FirstOrDefault();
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
            var d = await Repo.GetCommitFileDiffAsync(Details.Sha, file.Changed, Details.Parents, DiffSettings.Instance.ContextLines);
            Diff = DiffViewModel.Create($"{file.Path} @ {Details.Sha[..8]}", d, DiffSource.Commit, file);
        }
        catch (Exception ex)
        {
            Diff = new DiffViewModel { Title = file.Path, Source = DiffSource.Commit, Message = ex.Message };
        }
    }

    private async Task ReloadDiffAsync()
    {
        var d = Diff;
        if (d?.File == null) return;
        if (d.Source == DiffSource.Commit) await ShowCommitFileDiffAsync(d.File);
        else if (d.Source is DiffSource.Unstaged or DiffSource.Staged) await ShowWorkingDiffAsync(d.File, d.Source == DiffSource.Staged);
    }

    public async Task ShowWorkingDiffAsync(FileItemViewModel file, bool staged, bool keepIfSame = false)
    {
        if (Repo == null || file.Status == null) return;
        try
        {
            var d = await Repo.GetWorkingDiffAsync(file.Status, staged, DiffSettings.Instance.ContextLines);
            var vm = DiffViewModel.Create(file.Path + (staged ? "  (staged)" : "  (working tree)"), d,
                staged ? DiffSource.Staged : DiffSource.Unstaged, file);
            if (keepIfSame && Diff != null && Diff.Title == vm.Title &&
                Diff.Lines.Select(l => l.Marker + l.Text).SequenceEqual(vm.Lines.Select(l => l.Marker + l.Text)))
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
        var msg = ex is GitException ge ? $"{ge.Message}\n\n$ {ge.Result.CommandLine}" : ex.Message;
        if (ex is not GitException) ErrorLog.Write(title, ex); // git failures are already logged with their command
        StatusText = $"{title} failed";
        if (Owner != null) await Dialogs.ShowMessageAsync(Owner, title + " failed", msg, isError: true);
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
