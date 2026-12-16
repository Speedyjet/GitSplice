using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed partial class MainViewModel
{
    // ---- repository lifecycle -----------------------------------------------------------------

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (Owner == null) return;
        var path = await Dialogs.PickFolderAsync(Owner, "Open git repository or worktree");
        if (path != null) await OpenRepositoryAsync(path);
    }

    [RelayCommand]
    private Task OpenRecentAsync(string? path) => path == null ? Task.CompletedTask : OpenRepositoryAsync(path);

    [RelayCommand]
    private async Task CloneAsync()
    {
        if (Owner == null) return;
        var url = new Dialogs.Field { Label = "Repository URL", Hint = "https://github.com/user/repo.git" };
        var dir = new Dialogs.Field { Label = "Into folder (created)", Hint = @"C:\Projects\repo" };
        if (!await Dialogs.FormAsync(Owner, "Clone repository", null, new[] { url, dir }, "Clone",
                () => url.Value.Trim().Length > 0 && dir.Value.Trim().Length > 0)) return;
        IsBusy = true;
        StatusText = "Cloning… (credential prompts may appear)";
        try
        {
            var repo = await Repository.CloneAsync(url.Value.Trim(), dir.Value.Trim(), _runner);
            IsBusy = false;
            await OpenRepositoryAsync(repo.WorkTree);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            await ShowErrorAsync("Clone", ex);
        }
    }

    [RelayCommand]
    private async Task InitAsync()
    {
        if (Owner == null) return;
        var path = await Dialogs.PickFolderAsync(Owner, "Folder for the new repository");
        if (path == null) return;
        try
        {
            var repo = await Repository.InitAsync(path, "main", _runner);
            await OpenRepositoryAsync(repo.WorkTree);
        }
        catch (Exception ex) { await ShowErrorAsync("Init", ex); }
    }

    [RelayCommand]
    private void OpenInExplorer(string? path) => OpenFolder(path ?? Repo?.WorkTree);

    [RelayCommand]
    private void OpenTerminal(string? path)
    {
        var dir = path ?? Repo?.WorkTree;
        if (dir == null) return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{dir}\"") { UseShellExecute = true }); }
                catch { Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = dir, UseShellExecute = true }); }
            }
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", new[] { "-a", "Terminal", dir });
            else
                Process.Start(new ProcessStartInfo("x-terminal-emulator") { WorkingDirectory = dir, UseShellExecute = false });
        }
        catch (Exception ex) { StatusText = "Could not open terminal: " + ex.Message; }
    }

    private void OpenFolder(string? dir)
    {
        if (dir == null) return;
        try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText = "Could not open folder: " + ex.Message; }
    }

    [RelayCommand]
    private void OpenFile(FileItemViewModel? f)
    {
        if (Repo == null || f == null) return;
        var full = Path.Combine(Repo.WorkTree, f.Path);
        try { Process.Start(new ProcessStartInfo(full) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText = "Could not open file: " + ex.Message; }
    }

    [RelayCommand]
    private async Task ToggleThemeAsync() => await ApplyThemeAsync(!_settings.DarkTheme);

    private async Task ApplyThemeAsync(bool dark)
    {
        _settings.DarkTheme = dark;
        if (Avalonia.Application.Current != null)
            Avalonia.Application.Current.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        _settings.Save();
        // Colors of graph lanes, file states and diffs are picked per theme when rows are built.
        Commits.Clear();
        UnstagedFiles.Clear();
        StagedFiles.Clear();
        await RefreshAllAsync();
        await ReloadDiffAsync();
    }

    [RelayCommand] private void ZoomIn() { UiScale.ZoomIn(); StatusText = $"Interface size {UiScale.Value:P0}"; }
    [RelayCommand] private void ZoomOut() { UiScale.ZoomOut(); StatusText = $"Interface size {UiScale.Value:P0}"; }
    [RelayCommand] private void ZoomReset() { UiScale.Value = 1.0; StatusText = "Interface size 100%"; }

    [RelayCommand]
    private async Task SettingsAsync()
    {
        if (Owner == null) return;
        string? curName = null, curEmail = null;
        bool repoOverride = false;
        if (Repo != null)
        {
            try { (curName, curEmail, repoOverride) = await Repo.GetIdentityAsync(); } catch { }
        }
        else
        {
            var n = await _runner.RunAsync(Environment.CurrentDirectory, new[] { "config", "--global", "--get", "user.name" }, new GitCallOptions { Quiet = true });
            var e = await _runner.RunAsync(Environment.CurrentDirectory, new[] { "config", "--global", "--get", "user.email" }, new GitCallOptions { Quiet = true });
            curName = n.Success ? n.StdOut.Trim() : null;
            curEmail = e.Success ? e.StdOut.Trim() : null;
        }
        const string scopeAll = "All repositories (git config --global)";
        const string scopeRepo = "Only this repository";
        var name = new Dialogs.Field { Label = "Your name (author of new commits)", Value = curName ?? "", Hint = "Oleh ..." };
        var email = new Dialogs.Field { Label = "Your e-mail (use your GitHub e-mail or the no-reply one to link commits to your account)", Value = curEmail ?? "", Hint = "you@example.com" };
        var scope = new Dialogs.Field
        {
            Label = "Apply to",
            Choices = Repo != null ? new[] { scopeAll, scopeRepo } : new[] { scopeAll },
            Value = repoOverride ? scopeRepo : scopeAll,
        };
        var sizes = UiScale.Steps.Select(s => $"{s:P0}".Replace(" ", "")).ToList();
        var size = new Dialogs.Field { Label = "Interface size (also Ctrl+ / Ctrl- / Ctrl+0)", Choices = sizes, Value = $"{UiScale.Value:P0}".Replace(" ", "") };
        var theme = new Dialogs.Field { Label = "Theme", Choices = new[] { "Dark", "Light" }, Value = _settings.DarkTheme ? "Dark" : "Light" };
        var git = new Dialogs.Field { Label = "Git executable (empty = auto-detect)", Value = _settings.GitPath ?? "", Hint = _runner.GitExecutable };
        var limit = new Dialogs.Field { Label = "Commits shown in the graph", Value = _settings.LogLimit.ToString() };
        var pull = new Dialogs.Field { Label = "Pull with rebase (instead of merge)", IsCheckbox = true, Checked = _settings.PullRebase };
        var stash = new Dialogs.Field { Label = "Autostash local changes when rebasing", IsCheckbox = true, Checked = _settings.RebaseAutostash };
        var refs = new Dialogs.Field { Label = "Rebase: also move stacked branches (--update-refs)", IsCheckbox = true, Checked = _settings.RebaseUpdateRefs };
        if (!await Dialogs.FormAsync(Owner, "Settings", null, new[] { name, email, scope, size, theme, git, limit, pull, stash, refs }, "Save",
                () => (name.Value.Trim().Length == 0) == (email.Value.Trim().Length == 0) && (email.Value.Trim().Length == 0 || email.Value.Contains('@')))) return;

        if (name.Value.Trim() != (curName ?? "") || email.Value.Trim() != (curEmail ?? "") || (scope.Value == scopeRepo) != repoOverride)
        {
            if (name.Value.Trim().Length > 0)
            {
                try
                {
                    if (Repo != null) await Repo.SetIdentityAsync(name.Value.Trim(), email.Value.Trim(), scope.Value == scopeRepo);
                    else
                    {
                        await _runner.RunAsync(Environment.CurrentDirectory, new[] { "config", "--global", "user.name", name.Value.Trim() });
                        await _runner.RunAsync(Environment.CurrentDirectory, new[] { "config", "--global", "user.email", email.Value.Trim() });
                    }
                    StatusText = $"Commits will be authored as {name.Value.Trim()} <{email.Value.Trim()}>";
                }
                catch (Exception ex) { await ShowErrorAsync("Save name and e-mail", ex); }
            }
        }
        var idx = sizes.IndexOf(size.Value);
        if (idx >= 0) UiScale.Value = UiScale.Steps[idx];
        if ((theme.Value == "Dark") != _settings.DarkTheme) await ApplyThemeAsync(theme.Value == "Dark");
        _settings.GitPath = string.IsNullOrWhiteSpace(git.Value) ? null : git.Value.Trim();
        if (int.TryParse(limit.Value, out var l) && l > 0) _settings.LogLimit = l;
        _settings.PullRebase = pull.Checked;
        _settings.RebaseAutostash = stash.Checked;
        _settings.RebaseUpdateRefs = refs.Checked;
        _settings.Save();
        _runner = new GitRunner(_settings.GitPath);
        if (Repo != null) await OpenRepositoryAsync(Repo.WorkTree);
    }

    // ---- staging & commit ----------------------------------------------------------------------

    public async Task SelectUnstagedAsync(IList<FileItemViewModel> files)
    {
        SelectedUnstaged = files.ToList();
        if (files.Count == 1) await ShowWorkingDiffAsync(files[0], staged: false);
    }

    public async Task SelectStagedAsync(IList<FileItemViewModel> files)
    {
        SelectedStaged = files.ToList();
        if (files.Count == 1) await ShowWorkingDiffAsync(files[0], staged: true);
    }

    public async Task SelectConflictAsync(FileItemViewModel? file)
    {
        if (Repo == null || file?.Status == null) return;
        try
        {
            var d = await Repo.GetWorkingDiffAsync(file.Status, false, DiffSettings.Instance.ContextLines);
            Diff = DiffViewModel.Create(file.Path + "  (conflict: " + file.Status.ConflictDescription + ")", d, DiffSource.Conflict, file);
        }
        catch { }
    }

    [RelayCommand]
    private Task StageSelectedAsync()
    {
        var paths = SelectedUnstaged.Select(f => f.Path).ToList();
        return paths.Count == 0 ? Task.CompletedTask : RunAsync("Stage", r => r.StageAsync(paths));
    }

    [RelayCommand]
    private Task StageFileAsync(FileItemViewModel? f)
        => f == null ? Task.CompletedTask : RunAsync("Stage", r => r.StageAsync(new[] { f.Path }));

    [RelayCommand]
    private Task StageAllAsync() => RunAsync("Stage all", r => r.StageAllAsync());

    [RelayCommand]
    private Task UnstageSelectedAsync()
    {
        var paths = SelectedStaged.SelectMany(f => f.OldPath != null ? new[] { f.Path, f.OldPath } : new[] { f.Path }).ToList();
        return paths.Count == 0 ? Task.CompletedTask : RunAsync("Unstage", r => r.UnstageAsync(paths));
    }

    [RelayCommand]
    private Task UnstageFileAsync(FileItemViewModel? f)
        => f == null ? Task.CompletedTask : RunAsync("Unstage", r => r.UnstageAsync(f.OldPath != null ? new[] { f.Path, f.OldPath } : new[] { f.Path }));

    [RelayCommand]
    private Task UnstageAllAsync() => RunAsync("Unstage all", r => r.UnstageAllAsync());

    [RelayCommand]
    private async Task DiscardSelectedAsync()
    {
        if (Owner == null || SelectedUnstaged.Count == 0) return;
        var files = SelectedUnstaged.Where(f => f.Status != null).Select(f => f.Status!).ToList();
        var untracked = files.Count(f => f.IsUntracked);
        var msg = $"Discard changes in {files.Count} file(s)?" + (untracked > 0 ? $"\n{untracked} untracked file(s) will be deleted." : "") + "\nThis cannot be undone.";
        if (!await Dialogs.ConfirmAsync(Owner, "Discard changes", msg, "Discard", destructive: true)) return;
        await RunAsync("Discard", async r =>
        {
            var tracked = files.Where(f => !f.IsUntracked).Select(f => f.Path).ToList();
            if (tracked.Count > 0) await r.DiscardUnstagedAsync(tracked);
            var untr = files.Where(f => f.IsUntracked).ToList();
            if (untr.Count > 0) await r.DiscardAsync(untr);
        });
    }

    [RelayCommand]
    private async Task DiscardAllAsync()
    {
        if (Owner == null || Repo == null) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Discard all changes",
                "Discard ALL staged and unstaged changes and delete untracked files?\nThis cannot be undone.", "Discard all", destructive: true)) return;
        await RunAsync("Discard all", async r =>
        {
            var st = await r.GetStatusAsync();
            await r.DiscardAsync(st.Files.Where(f => !f.IsConflict).ToList());
        });
    }

    // Line / hunk staging from the diff view
    private HashSet<(int, int)> SelectedChangeLines()
        => SelectedDiffLines.Where(l => l.Line is { IsChange: true }).Select(l => (l.Line!.HunkIndex, l.Line.LineIndex)).ToHashSet();

    private HashSet<(int, int)> SelectedOrHunkLines()
    {
        var sel = SelectedChangeLines();
        if (sel.Count > 0) return sel;
        // A selected hunk header selects the whole hunk.
        var hunks = SelectedDiffLines.Where(l => l.IsHunkHeader && l.Hunk != null).Select(l => l.Hunk!).ToList();
        foreach (var h in hunks)
            foreach (var l in h.Lines.Where(l => l.IsChange)) sel.Add((h.Index, l.LineIndex));
        return sel;
    }

    [RelayCommand]
    private Task StageLinesAsync()
    {
        var d = Diff;
        var sel = SelectedOrHunkLines();
        if (d?.Diff == null || d.File?.Status == null || sel.Count == 0) { StatusText = "Select lines or a hunk header in the diff first."; return Task.CompletedTask; }
        return RunAsync("Stage lines", r => r.StageLinesAsync(d.File.Status, d.Diff, sel));
    }

    [RelayCommand]
    private Task UnstageLinesAsync()
    {
        var d = Diff;
        var sel = SelectedOrHunkLines();
        if (d?.Diff == null || sel.Count == 0) { StatusText = "Select lines or a hunk header in the diff first."; return Task.CompletedTask; }
        return RunAsync("Unstage lines", r => r.UnstageLinesAsync(d.Diff, sel));
    }

    [RelayCommand]
    private async Task DiscardLinesAsync()
    {
        var d = Diff;
        var sel = SelectedOrHunkLines();
        if (Owner == null || d?.Diff == null || sel.Count == 0) { StatusText = "Select lines or a hunk header in the diff first."; return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Discard lines", $"Discard {sel.Count} changed line(s) from the working tree?", "Discard", true)) return;
        await RunAsync("Discard lines", r => r.DiscardLinesAsync(d.Diff, sel));
    }

    partial void OnAmendChanged(bool value)
    {
        if (value && Repo != null && string.IsNullOrWhiteSpace(CommitMessage))
            _ = LoadHeadMessageAsync();
    }

    private async Task LoadHeadMessageAsync()
    {
        try { if (Repo != null) CommitMessage = await Repo.GetCommitMessageAsync("HEAD"); } catch { }
    }

    [RelayCommand]
    private async Task CommitAsync()
    {
        if (Repo == null || Owner == null) return;
        if (string.IsNullOrWhiteSpace(CommitMessage))
        {
            await Dialogs.ShowMessageAsync(Owner, "Commit", "Please enter a commit message.");
            return;
        }
        if (!Amend && StagedFiles.Count == 0)
        {
            if (UnstagedFiles.Count == 0)
            {
                await Dialogs.ShowMessageAsync(Owner, "Commit", "Nothing to commit.");
                return;
            }
            if (!await Dialogs.ConfirmAsync(Owner, "Commit", "Nothing is staged. Stage all changes and commit them?", "Stage all & commit")) return;
            if (!await RunAsync("Stage all", r => r.StageAllAsync(), refresh: false)) return;
        }
        var msg = CommitMessage;
        var amend = Amend;
        if (await RunAsync(amend ? "Amend commit" : "Commit", r => r.CommitAsync(msg, new Repository.CommitOptions { Amend = amend })))
        {
            CommitMessage = "";
            Amend = false;
        }
    }

    // ---- conflicts ---------------------------------------------------------------------------

    [RelayCommand]
    private async Task TakeOursAsync(FileItemViewModel? f)
    {
        if (f?.Status == null || Repo == null || Owner == null) return;
        if (Repo.OursDiscardsYourCommit)
        {
            var (ours, theirs) = await Repo.GetConflictSideLabelsAsync();
            if (!await Dialogs.ConfirmAsync(Owner, "Keep the other branch's version?",
                    $"\"Ours\" here means {ours}.\nThe change from {theirs} in {f.Path} will be thrown away; if it was the commit's only change, the commit disappears.",
                    "Keep it anyway", destructive: true)) return;
        }
        await RunAsync("Resolve (ours)", r => r.ResolveWithSideAsync(f.Status, ours: true));
    }

    [RelayCommand]
    private Task TakeTheirsAsync(FileItemViewModel? f)
        => f?.Status == null ? Task.CompletedTask : RunAsync("Resolve (theirs)", r => r.ResolveWithSideAsync(f.Status, ours: false));

    [RelayCommand]
    private Task MarkResolvedAsync(FileItemViewModel? f)
        => f == null ? Task.CompletedTask : RunAsync("Mark resolved", r => r.MarkResolvedAsync(new[] { f.Path }));

    [RelayCommand]
    private Task ExternalMergeToolAsync(FileItemViewModel? f)
        => f == null ? Task.CompletedTask : RunAsync("Merge tool", r => r.RunMergeToolAsync(f.Path));

    [RelayCommand]
    private async Task ResolveConflictAsync(FileItemViewModel? f)
    {
        if (Repo == null || Owner == null || f?.Status == null) return;
        var vm = new ConflictViewModel(Repo, f.Status);
        await vm.LoadAsync();
        var win = new Views.ConflictWindow { DataContext = vm };
        await win.ShowDialog(Owner);
        await RefreshAllAsync();
    }

    // ---- operations (continue / skip / abort) --------------------------------------------------------

    [RelayCommand]
    private async Task ContinueOperationAsync()
    {
        if (Repo == null) return;
        if (HasConflicts)
        {
            if (Owner != null) await Dialogs.ShowMessageAsync(Owner, "Continue", "Resolve all conflicts first (or mark them resolved).");
            return;
        }
        var unstagedTracked = UnstagedFiles.Count(f => f.Status?.IsUntracked == false);
        if (unstagedTracked > 0 && Owner != null)
        {
            var choice = await Dialogs.ChooseAsync(Owner, "Continue",
                $"{unstagedTracked} file(s) have unstaged changes. Git requires a clean working tree to continue.",
                "Stage them and continue", "Continue anyway");
            if (choice < 0) return;
            if (choice == 0 && !await RunAsync("Stage", r => r.StageAsync(UnstagedFiles.Where(f => f.Status?.IsUntracked == false).Select(f => f.Path).ToList()), false)) return;
        }
        if (Repo.GetOperationState().Operation == RepositoryOperation.Rebasing)
        {
            await RunRebaseAsync("Continue rebase", r => r.RebaseContinueWithResultAsync());
            return;
        }
        bool finished = false;
        await RunAsync("Continue", async r => finished = await r.ContinueOperationAsync());
        StatusText = finished ? "Operation completed" : "Stopped again — see the banner";
    }

    [RelayCommand]
    private async Task SkipOperationAsync()
    {
        if (Owner == null) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Skip", "Skip the current commit? Its changes will be dropped from the result.", "Skip commit", true)) return;
        if (Repo?.GetOperationState().Operation == RepositoryOperation.Rebasing)
        {
            await RunRebaseAsync("Skip commit", r => r.RebaseSkipWithResultAsync());
            return;
        }
        await RunAsync("Skip", r => r.SkipOperationAsync());
    }

    [RelayCommand]
    private async Task AbortOperationAsync()
    {
        if (Owner == null || Repo == null) return;
        var op = Repo.GetOperationState().Describe();
        if (!await Dialogs.ConfirmAsync(Owner, "Abort", $"{op}.\nAbort and return to the state before it started?", "Abort", true)) return;
        await RunAsync("Abort", r => r.AbortOperationAsync());
    }

    // ---- remotes -------------------------------------------------------------------------------

    [RelayCommand]
    private Task FetchAsync() => RunAsync("Fetch all", r => r.FetchAsync());

    [RelayCommand]
    private async Task PullAsync()
    {
        var rebase = _settings.PullRebase;
        await RunAsync(rebase ? "Pull (rebase)" : "Pull (merge)", r => r.PullAsync(rebase));
        if (IsOperationInProgress) StatusText = "Pull stopped with conflicts — resolve them and Continue.";
    }

    [RelayCommand]
    private async Task PushAsync()
    {
        if (Repo == null || Owner == null) return;
        try
        {
            var branch = await Repo.GetCurrentBranchAsync();
            if (branch == null) { await Dialogs.ShowMessageAsync(Owner, "Push", "HEAD is detached. Check out a branch to push."); return; }
            var refs = await Repo.GetRefsAsync();
            var head = refs.First(r => r.IsHead);
            await PushBranchAsync(head);
        }
        catch (Exception ex) { await ShowErrorAsync("Push", ex); }
    }

    private async Task PushBranchAsync(GitRef branch)
    {
        if (Repo == null || Owner == null) return;
        var remotes = await Repo.GetRemotesAsync();
        if (remotes.Count == 0) { await Dialogs.ShowMessageAsync(Owner, "Push", "This repository has no remotes. Add one first (Remote → Add remote)."); return; }

        string remote, remoteBranch;
        bool setUpstream = false;
        if (branch.Upstream != null && !branch.UpstreamGone && branch.Upstream.Contains('/'))
        {
            remote = branch.Upstream.Split('/', 2)[0];
            remoteBranch = branch.Upstream.Split('/', 2)[1];
        }
        else
        {
            var target = new Dialogs.Field
            {
                Label = "Remote",
                Choices = remotes.Select(r => r.Name).ToList(),
                Value = remotes.Any(r => r.Name == "origin") ? "origin" : remotes[0].Name,
            };
            var name = new Dialogs.Field { Label = "Remote branch name", Value = branch.Name };
            if (!await Dialogs.FormAsync(Owner, "Push new branch", $"'{branch.Name}' has no upstream yet. It will be pushed and tracked.", new[] { target, name }, "Push")) return;
            remote = target.Value;
            remoteBranch = name.Value.Trim();
            setUpstream = true;
        }

        IsBusy = true;
        StatusText = $"Pushing {branch.Name} → {remote}/{remoteBranch}…";
        try
        {
            await Repo.PushAsync(remote, branch.Name, remoteBranch, setUpstream);
            StatusText = "Push — done";
        }
        catch (GitException ex) when (ex.Message.Contains("rejected") || ex.Message.Contains("non-fast-forward") || ex.Message.Contains("fetch first"))
        {
            IsBusy = false;
            var forced = await Dialogs.ConfirmAsync(Owner, "Push rejected",
                $"The remote branch has commits you don't have, or you rewrote history (rebase).\n\n{ex.Message}\n\n" +
                "Force push with lease? This overwrites the remote branch, but only if nobody else pushed since your last fetch.",
                "Force push (with lease)", destructive: true);
            if (forced)
            {
                IsBusy = true;
                try { await Repo.PushAsync(remote, branch.Name, remoteBranch, setUpstream, forceWithLease: true); StatusText = "Force push — done"; }
                catch (Exception ex2) { IsBusy = false; await ShowErrorAsync("Force push", ex2); }
            }
        }
        catch (Exception ex)
        {
            IsBusy = false;
            await ShowErrorAsync("Push", ex);
        }
        finally
        {
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    [RelayCommand]
    private async Task AddRemoteAsync()
    {
        if (Owner == null) return;
        var name = new Dialogs.Field { Label = "Name", Value = RemoteBranches.Count == 0 ? "origin" : "" };
        var url = new Dialogs.Field { Label = "URL" };
        if (!await Dialogs.FormAsync(Owner, "Add remote", null, new[] { name, url }, "Add")) return;
        await RunAsync("Add remote", r => r.AddRemoteAsync(name.Value.Trim(), url.Value.Trim()));
        await FetchAsync();
    }

    // ---- branches ------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task CheckoutBranchAsync(BranchItemViewModel? b)
    {
        if (b == null || Repo == null || Owner == null) return;
        if (b.Ref.IsHead) return;
        if (b.Ref.IsCheckedOutElsewhere)
        {
            var choice = await Dialogs.ChooseAsync(Owner, "Branch is checked out in another worktree",
                $"'{b.Name}' is checked out in\n{b.Ref.WorktreePath}\n\nGit does not allow the same branch in two worktrees.",
                "Switch to that worktree", "Check out detached here");
            if (choice == 0) await OpenRepositoryAsync(b.Ref.WorktreePath!);
            else if (choice == 1) await RunAsync("Checkout (detached)", r => r.CheckoutDetachedAsync(b.Ref.Sha));
            return;
        }
        if (b.IsRemote)
        {
            var local = b.Ref.BranchNameOnRemote;
            var existing = LocalBranches.FirstOrDefault(l => l.Name == local);
            if (existing != null)
            {
                await CheckoutBranchAsync(existing);
                return;
            }
            await RunAsync($"Checkout {b.Name} as {local}", r => r.CheckoutRemoteBranchAsync(b.Name, local));
            return;
        }
        if (b.IsTag)
        {
            await RunAsync("Checkout tag (detached)", r => r.CheckoutDetachedAsync(b.Ref.FullName));
            return;
        }
        await RunAsync($"Checkout {b.Name}", r => r.CheckoutAsync(b.Name));
    }

    [RelayCommand]
    private async Task NewBranchAsync(string? startPoint)
    {
        if (Owner == null) return;
        var name = new Dialogs.Field { Label = "Branch name" };
        var start = new Dialogs.Field { Label = "Start point", Value = startPoint ?? "HEAD" };
        var checkout = new Dialogs.Field { Label = "Check out the new branch", IsCheckbox = true, Checked = true };
        if (!await Dialogs.FormAsync(Owner, "New branch", null, new[] { name, start, checkout }, "Create",
                () => name.Value.Trim().Length > 0)) return;
        await RunAsync("Create branch", r => r.CreateBranchAsync(name.Value.Trim(), start.Value.Trim(), checkout.Checked));
    }

    [RelayCommand]
    private Task NewBranchFromAsync(BranchItemViewModel? b) => NewBranchAsync(b?.Name);

    [RelayCommand]
    private async Task RenameBranchAsync(BranchItemViewModel? b)
    {
        if (b == null || Owner == null) return;
        var name = await Dialogs.PromptAsync(Owner, "Rename branch", $"New name for '{b.Name}':", b.Name);
        if (string.IsNullOrWhiteSpace(name) || name == b.Name) return;
        await RunAsync("Rename branch", r => r.RenameBranchAsync(b.Name, name.Trim()));
    }

    [RelayCommand]
    private async Task DeleteBranchAsync(BranchItemViewModel? b)
    {
        if (b == null || Owner == null || Repo == null) return;
        if (b.IsRemote)
        {
            if (!await Dialogs.ConfirmAsync(Owner, "Delete remote branch", $"Delete '{b.Ref.BranchNameOnRemote}' on remote '{b.Ref.RemoteName}'?", "Delete", true)) return;
            await RunAsync("Delete remote branch", r => r.DeleteRemoteBranchAsync(b.Ref.RemoteName!, b.Ref.BranchNameOnRemote));
            return;
        }
        if (b.IsTag)
        {
            if (!await Dialogs.ConfirmAsync(Owner, "Delete tag", $"Delete tag '{b.Name}' (locally)?", "Delete", true)) return;
            await RunAsync("Delete tag", r => r.DeleteTagAsync(b.Name));
            return;
        }
        if (b.Ref.IsHead) { await Dialogs.ShowMessageAsync(Owner, "Delete branch", "You cannot delete the branch that is checked out."); return; }
        if (b.Ref.IsCheckedOutElsewhere) { await Dialogs.ShowMessageAsync(Owner, "Delete branch", $"'{b.Name}' is checked out in worktree\n{b.Ref.WorktreePath}\nRemove that worktree first."); return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Delete branch", $"Delete local branch '{b.Name}'?", "Delete", true)) return;
        try
        {
            await Repo.DeleteBranchAsync(b.Name, force: false);
            await RefreshAllAsync();
        }
        catch (GitException ex) when (ex.Message.Contains("not fully merged"))
        {
            if (await Dialogs.ConfirmAsync(Owner, "Branch not merged", $"'{b.Name}' has commits that are not merged anywhere. Delete anyway? Those commits will only be reachable via the reflog.", "Force delete", true))
                await RunAsync("Delete branch", r => r.DeleteBranchAsync(b.Name, force: true));
        }
        catch (Exception ex) { await ShowErrorAsync("Delete branch", ex); }
    }

    [RelayCommand]
    private async Task MergeIntoCurrentAsync(object? target)
    {
        var rev = RevOf(target);
        if (rev == null || Owner == null) return;
        var mode = new Dialogs.Field { Label = "Mode", Choices = new[] { "Fast-forward if possible", "Always create merge commit (--no-ff)", "Fast-forward only", "Squash (stage changes only)" }, Value = "Fast-forward if possible" };
        if (!await Dialogs.FormAsync(Owner, "Merge", $"Merge '{LabelOf(target)}' into the current branch ({HeadText}).", new[] { mode }, "Merge")) return;
        var m = mode.Value switch
        {
            var s when s.StartsWith("Always") => Repository.MergeMode.NoFastForward,
            var s when s.StartsWith("Fast-forward only") => Repository.MergeMode.FastForwardOnly,
            var s when s.StartsWith("Squash") => Repository.MergeMode.Squash,
            _ => Repository.MergeMode.Default,
        };
        bool ok = true;
        await RunAsync("Merge", async r => ok = await r.MergeAsync(rev, m));
        if (!ok) StatusText = "Merge stopped with conflicts — resolve them and Continue.";
    }

    [RelayCommand]
    private async Task PushBranchItemAsync(BranchItemViewModel? b)
    {
        if (b?.IsLocal == true) await PushBranchAsync(b.Ref);
        else if (b?.IsTag == true && Repo != null && Owner != null)
        {
            var remotes = await Repo.GetRemotesAsync();
            var remote = remotes.FirstOrDefault(r => r.Name == "origin") ?? remotes.FirstOrDefault();
            if (remote == null) return;
            await RunAsync("Push tag", r => r.PushTagAsync(remote.Name, b.Name));
        }
    }

    [RelayCommand]
    private async Task SetUpstreamAsync(BranchItemViewModel? b)
    {
        if (b == null || Owner == null) return;
        var choices = RemoteBranches.Select(r => r.Name).ToList();
        if (choices.Count == 0) { await Dialogs.ShowMessageAsync(Owner, "Set upstream", "No remote branches. Fetch first."); return; }
        var f = new Dialogs.Field { Label = "Upstream", Choices = choices, Value = b.Ref.Upstream ?? choices.FirstOrDefault(c => c.EndsWith("/" + b.Name)) ?? choices[0] };
        if (!await Dialogs.FormAsync(Owner, "Set upstream", $"Tracking branch for '{b.Name}'", new[] { f }, "Set")) return;
        await RunAsync("Set upstream", r => r.SetUpstreamAsync(b.Name, f.Value));
    }

    // ---- stash ----------------------------------------------------------------------------------

    [RelayCommand]
    private async Task StashAsync()
    {
        if (Owner == null) return;
        var msg = new Dialogs.Field { Label = "Message (optional)" };
        var untracked = new Dialogs.Field { Label = "Include untracked files", IsCheckbox = true, Checked = true };
        var keep = new Dialogs.Field { Label = "Keep staged changes in the index (--keep-index)", IsCheckbox = true };
        if (!await Dialogs.FormAsync(Owner, "Stash changes", null, new[] { msg, untracked, keep }, "Stash")) return;
        await RunAsync("Stash", r => r.StashPushAsync(msg.Value, untracked.Checked, keep.Checked));
    }

    [RelayCommand]
    private async Task StashApplyAsync(StashItemViewModel? s)
    {
        if (s == null) return;
        bool ok = true;
        await RunAsync("Apply stash", async r => ok = await r.StashApplyAsync(s.Stash.Name, pop: false));
        if (!ok) StatusText = "Stash applied with conflicts.";
    }

    [RelayCommand]
    private async Task StashPopAsync(StashItemViewModel? s)
    {
        if (s == null) return;
        bool ok = true;
        await RunAsync("Pop stash", async r => ok = await r.StashApplyAsync(s.Stash.Name, pop: true));
        if (!ok) StatusText = "Stash applied with conflicts and was kept.";
    }

    [RelayCommand]
    private async Task StashDropAsync(StashItemViewModel? s)
    {
        if (s == null || Owner == null) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Drop stash", $"Delete {s.Display}?", "Drop", true)) return;
        await RunAsync("Drop stash", r => r.StashDropAsync(s.Stash.Name));
    }

    [RelayCommand]
    private async Task StashBranchAsync(StashItemViewModel? s)
    {
        if (s == null || Owner == null) return;
        var name = await Dialogs.PromptAsync(Owner, "Branch from stash", "New branch name:");
        if (string.IsNullOrWhiteSpace(name)) return;
        await RunAsync("Branch from stash", r => r.StashBranchAsync(name.Trim(), s.Stash.Name));
    }

    // ---- commit context actions --------------------------------------------------------------------

    private static string? RevOf(object? target) => target switch
    {
        CommitRowViewModel c => c.Commit.Sha,
        BranchItemViewModel b => b.IsTag ? b.Ref.FullName : b.Name,
        string s => s,
        _ => null,
    };

    private static string LabelOf(object? target) => target switch
    {
        CommitRowViewModel c => $"{c.ShortSha} {c.Subject}",
        BranchItemViewModel b => b.Name,
        _ => target?.ToString() ?? "",
    };

    [RelayCommand]
    private Task CheckoutCommitAsync(CommitRowViewModel? c)
        => c == null ? Task.CompletedTask : RunAsync("Checkout (detached)", r => r.CheckoutDetachedAsync(c.Commit.Sha));

    [RelayCommand]
    private Task BranchHereAsync(CommitRowViewModel? c) => NewBranchAsync(c?.Commit.Sha);

    [RelayCommand]
    private async Task TagHereAsync(CommitRowViewModel? c)
    {
        if (c == null || Owner == null) return;
        var name = new Dialogs.Field { Label = "Tag name" };
        var msg = new Dialogs.Field { Label = "Message (makes an annotated tag; empty = lightweight)", Multiline = true };
        if (!await Dialogs.FormAsync(Owner, "Create tag", $"At {c.ShortSha} {c.Subject}", new[] { name, msg }, "Create",
                () => name.Value.Trim().Length > 0)) return;
        await RunAsync("Create tag", r => r.CreateTagAsync(name.Value.Trim(), c.Commit.Sha, msg.Value));
    }

    [RelayCommand]
    private async Task CherryPickAsync(CommitRowViewModel? c)
    {
        var shas = SelectedCommits.Count > 1
            ? SelectedCommits.OrderByDescending(x => Commits.IndexOf(x)).Select(x => x.Commit.Sha).ToList() // oldest first
            : c != null ? new List<string> { c.Commit.Sha } : new List<string>();
        if (shas.Count == 0) return;
        bool ok = true;
        await RunAsync($"Cherry-pick {shas.Count} commit(s)", async r => ok = await r.CherryPickAsync(shas));
        if (!ok) StatusText = "Cherry-pick stopped with conflicts.";
    }

    [RelayCommand]
    private async Task RevertCommitAsync(CommitRowViewModel? c)
    {
        if (c == null) return;
        bool ok = true;
        await RunAsync("Revert", async r => ok = await r.RevertAsync(c.Commit.Sha, c.Commit.IsMerge ? 1 : null));
        if (!ok) StatusText = "Revert stopped with conflicts.";
    }

    [RelayCommand]
    private Task ResetSoftAsync(CommitRowViewModel? c) => ResetToAsync(c, ResetMode.Soft);
    [RelayCommand]
    private Task ResetMixedAsync(CommitRowViewModel? c) => ResetToAsync(c, ResetMode.Mixed);
    [RelayCommand]
    private Task ResetHardAsync(CommitRowViewModel? c) => ResetToAsync(c, ResetMode.Hard);

    private async Task ResetToAsync(CommitRowViewModel? c, ResetMode mode)
    {
        if (c == null || Owner == null) return;
        var what = mode switch
        {
            ResetMode.Soft => "Keep all changes staged.",
            ResetMode.Mixed => "Keep all changes in the working tree (unstaged).",
            _ => "DISCARD all uncommitted changes and commits after this one.",
        };
        if (!await Dialogs.ConfirmAsync(Owner, $"Reset ({mode.ToString().ToLowerInvariant()})",
                $"Move the current branch to {c.ShortSha} \"{c.Subject}\".\n{what}", "Reset", mode == ResetMode.Hard)) return;
        await RunAsync("Reset", r => r.ResetAsync(c.Commit.Sha, mode));
    }

    [RelayCommand]
    private async Task CopyShaAsync(CommitRowViewModel? c)
    {
        if (c == null || Owner?.Clipboard == null) return;
        await Owner.Clipboard.SetTextAsync(c.Commit.Sha);
        StatusText = "Copied " + c.Commit.Sha;
    }

    [RelayCommand]
    private async Task CopyMessageAsync(CommitRowViewModel? c)
    {
        if (c == null || Owner?.Clipboard == null || Repo == null) return;
        await Owner.Clipboard.SetTextAsync(await Repo.GetCommitMessageAsync(c.Commit.Sha));
    }

    // ---- raw git console ---------------------------------------------------------------------------

    [RelayCommand]
    private async Task RunCommandAsync()
    {
        if (Repo == null || string.IsNullOrWhiteSpace(CommandText)) return;
        var args = SplitArgs(CommandText.Trim());
        if (args.Count > 0 && args[0] == "git") args.RemoveAt(0);
        if (args.Count == 0) return;
        CommandText = "";
        IsBusy = true;
        try
        {
            var r = await Repo.RunRawAsync(args);
            foreach (var l in (r.StdOut + r.StdErr).Replace("\r", "").Split('\n').Take(400))
                if (l.Length > 0) OutputLines.Add("    " + l);
        }
        catch (Exception ex) { OutputLines.Add("    " + ex.Message); }
        finally
        {
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    internal static List<string> SplitArgs(string s)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        char? quote = null;
        bool any = false;
        foreach (var ch in s)
        {
            if (quote != null)
            {
                if (ch == quote) quote = null; else cur.Append(ch);
            }
            else if (ch is '"' or '\'') { quote = ch; any = true; }
            else if (char.IsWhiteSpace(ch))
            {
                if (cur.Length > 0 || any) { list.Add(cur.ToString()); cur.Clear(); any = false; }
            }
            else cur.Append(ch);
        }
        if (cur.Length > 0 || any) list.Add(cur.ToString());
        return list;
    }

    [RelayCommand]
    private void ClearOutput() => OutputLines.Clear();

    [RelayCommand]
    private void OpenLogFolder() => ErrorLog.OpenFolder();

    [RelayCommand]
    private async Task AboutAsync()
    {
        if (Owner == null) return;
        var v = typeof(MainViewModel).Assembly.GetName().Version?.ToString(3);
        string gitVersion;
        try { gitVersion = (await _runner.GetVersionAsync()).ToString(); } catch { gitVersion = "not found"; }
        await Dialogs.ShowMessageAsync(Owner, "About GitSplice",
            $"GitSplice {v}\nGit client focused on interactive rebase and worktrees.\n\n" +
            $"git: {_runner.GitExecutable} ({gitVersion})\n.NET: {Environment.Version}\nOS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n\n" +
            $"Error log: {ErrorLog.FilePath}\nSource: https://github.com/Speedyjet/GitSplice");
    }
}
