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
    private void OpenFile(FileItemViewModel? file)
    {
        if (Repo == null || file == null) return;
        var full = Path.Combine(Repo.WorkTree, file.Path);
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
        string? currentName = null, currentEmail = null;
        bool repoOverride = false;
        if (Repo != null)
        {
            try { (currentName, currentEmail, repoOverride) = await Repo.GetIdentityAsync(); } catch { }
        }
        else
        {
            var nameResult = await _runner.RunAsync(Environment.CurrentDirectory, new[] { "config", "--global", "--get", "user.name" }, new GitCallOptions { Quiet = true });
            var emailResult = await _runner.RunAsync(Environment.CurrentDirectory, new[] { "config", "--global", "--get", "user.email" }, new GitCallOptions { Quiet = true });
            currentName = nameResult.Success ? nameResult.StdOut.Trim() : null;
            currentEmail = emailResult.Success ? emailResult.StdOut.Trim() : null;
        }
        const string scopeAll = "All repositories (git config --global)";
        const string scopeRepo = "Only this repository";
        var name = new Dialogs.Field { Label = "Your name (author of new commits)", Value = currentName ?? "", Hint = "Oleh ..." };
        var email = new Dialogs.Field { Label = "Your e-mail (use your GitHub e-mail or the no-reply one to link commits to your account)", Value = currentEmail ?? "", Hint = "you@example.com" };
        var scope = new Dialogs.Field
        {
            Label = "Apply to",
            Choices = Repo != null ? new[] { scopeAll, scopeRepo } : new[] { scopeAll },
            Value = repoOverride ? scopeRepo : scopeAll,
        };
        var sizes = UiScale.Steps.Select(step => $"{step:P0}".Replace(" ", "")).ToList();
        var size = new Dialogs.Field { Label = "Interface size (also Ctrl+ / Ctrl- / Ctrl+0)", Choices = sizes, Value = $"{UiScale.Value:P0}".Replace(" ", "") };
        var theme = new Dialogs.Field { Label = "Theme", Choices = new[] { "Dark", "Light" }, Value = _settings.DarkTheme ? "Dark" : "Light" };
        var git = new Dialogs.Field { Label = "Git executable (empty = auto-detect)", Value = _settings.GitPath ?? "", Hint = _runner.GitExecutable };
        var limit = new Dialogs.Field { Label = "Commits shown in the graph", Value = _settings.LogLimit.ToString() };
        var pull = new Dialogs.Field { Label = "Pull with rebase (instead of merge)", IsCheckbox = true, Checked = _settings.PullRebase };
        var stash = new Dialogs.Field { Label = "Autostash local changes when rebasing", IsCheckbox = true, Checked = _settings.RebaseAutostash };
        var refs = new Dialogs.Field { Label = "Rebase: also move stacked branches (--update-refs)", IsCheckbox = true, Checked = _settings.RebaseUpdateRefs };
        var updates = new Dialogs.Field { Label = "Check for new versions on startup", IsCheckbox = true, Checked = _settings.CheckForUpdates };

        // Commit signing is git config, so it needs a repository to read the effective values from.
        var signingFormats = new[] { "SSH key", "GPG (OpenPGP) key", "X.509 certificate" };
        var signingFormatValues = new[] { SigningFormat.Ssh, SigningFormat.OpenPgp, SigningFormat.X509 };
        SigningSettings? currentSigning = Repo != null ? await Repo.GetSigningSettingsAsync() : null;
        var signCommits = new Dialogs.Field { Label = "Sign commits (uses the scope chosen in \"Apply to\")", IsCheckbox = true, Checked = currentSigning?.SignCommits ?? false };
        var signingFormat = new Dialogs.Field
        {
            Label = "Signing key type",
            Choices = signingFormats,
            Value = signingFormats[Array.IndexOf(signingFormatValues, currentSigning?.Format ?? SigningFormat.Ssh)],
        };
        var signingKey = new Dialogs.Field
        {
            Label = "Signing key (SSH: path to the .pub file or the key itself; GPG: key ID; empty = git default)",
            Value = currentSigning?.Key ?? "",
            Hint = @"C:\Users\you\.ssh\id_ed25519.pub",
        };
        var fields = new List<Dialogs.Field> { name, email, scope, size, theme, git, limit, pull, stash, refs, updates };
        if (currentSigning != null) fields.AddRange(new[] { signCommits, signingFormat, signingKey });

        if (!await Dialogs.FormAsync(Owner, "Settings", null, fields, "Save",
                () => (name.Value.Trim().Length == 0) == (email.Value.Trim().Length == 0) && (email.Value.Trim().Length == 0 || email.Value.Contains('@')))) return;

        if (name.Value.Trim() != (currentName ?? "") || email.Value.Trim() != (currentEmail ?? "") || (scope.Value == scopeRepo) != repoOverride)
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
        if (Repo != null && currentSigning != null)
        {
            var newSigning = new SigningSettings(
                signCommits.Checked,
                signingFormatValues[Math.Max(0, Array.IndexOf(signingFormats, signingFormat.Value))],
                string.IsNullOrWhiteSpace(signingKey.Value) ? null : signingKey.Value.Trim(),
                scope.Value == scopeRepo);
            if (newSigning != currentSigning)
            {
                try
                {
                    await Repo.SetSigningSettingsAsync(newSigning);
                    if (newSigning.SignCommits) StatusText = "New commits will be signed.";
                }
                catch (Exception ex) { await ShowErrorAsync("Save signing settings", ex); }
            }
        }
        var sizeIndex = sizes.IndexOf(size.Value);
        if (sizeIndex >= 0) UiScale.Value = UiScale.Steps[sizeIndex];
        if ((theme.Value == "Dark") != _settings.DarkTheme) await ApplyThemeAsync(theme.Value == "Dark");
        _settings.GitPath = string.IsNullOrWhiteSpace(git.Value) ? null : git.Value.Trim();
        if (int.TryParse(limit.Value, out var limitValue) && limitValue > 0) _settings.LogLimit = limitValue;
        _settings.PullRebase = pull.Checked;
        _settings.RebaseAutostash = stash.Checked;
        _settings.RebaseUpdateRefs = refs.Checked;
        _settings.CheckForUpdates = updates.Checked;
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
            var diff = await Repo.GetWorkingDiffAsync(file.Status, false, DiffSettings.Instance.ContextLines);
            Diff = DiffViewModel.Create(file.Path + "  (conflict: " + file.Status.ConflictDescription + ")", diff, DiffSource.Conflict, file);
        }
        catch { }
    }

    [RelayCommand]
    private Task StageSelectedAsync()
    {
        var paths = SelectedUnstaged.Select(file => file.Path).ToList();
        return paths.Count == 0 ? Task.CompletedTask : RunAsync("Stage", repo => repo.StageAsync(paths));
    }

    [RelayCommand]
    private Task StageFileAsync(FileItemViewModel? file)
        => file == null ? Task.CompletedTask : RunAsync("Stage", repo => repo.StageAsync(new[] { file.Path }));

    [RelayCommand]
    private Task StageAllAsync() => RunAsync("Stage all", repo => repo.StageAllAsync());

    [RelayCommand]
    private Task UnstageSelectedAsync()
    {
        var paths = SelectedStaged.SelectMany(file => file.OldPath != null ? new[] { file.Path, file.OldPath } : new[] { file.Path }).ToList();
        return paths.Count == 0 ? Task.CompletedTask : RunAsync("Unstage", repo => repo.UnstageAsync(paths));
    }

    [RelayCommand]
    private Task UnstageFileAsync(FileItemViewModel? file)
        => file == null ? Task.CompletedTask : RunAsync("Unstage", repo => repo.UnstageAsync(file.OldPath != null ? new[] { file.Path, file.OldPath } : new[] { file.Path }));

    [RelayCommand]
    private Task UnstageAllAsync() => RunAsync("Unstage all", repo => repo.UnstageAllAsync());

    [RelayCommand]
    private async Task DiscardSelectedAsync()
    {
        if (Owner == null || SelectedUnstaged.Count == 0) return;
        var files = SelectedUnstaged.Where(file => file.Status != null).Select(file => file.Status!).ToList();
        var untracked = files.Count(file => file.IsUntracked);
        var question = $"Discard changes in {files.Count} file(s)?" + (untracked > 0 ? $"\n{untracked} untracked file(s) will be deleted." : "") + "\nThis cannot be undone.";
        if (!await Dialogs.ConfirmAsync(Owner, "Discard changes", question, "Discard", destructive: true)) return;
        await RunAsync("Discard", async repo =>
        {
            var tracked = files.Where(file => !file.IsUntracked).Select(file => file.Path).ToList();
            if (tracked.Count > 0) await repo.DiscardUnstagedAsync(tracked);
            var untr = files.Where(file => file.IsUntracked).ToList();
            if (untr.Count > 0) await repo.DiscardAsync(untr);
        });
    }

    [RelayCommand]
    private async Task DiscardAllAsync()
    {
        if (Owner == null || Repo == null) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Discard all changes",
                "Discard ALL staged and unstaged changes and delete untracked files?\nThis cannot be undone.", "Discard all", destructive: true)) return;
        await RunAsync("Discard all", async repo =>
        {
            var status = await repo.GetStatusAsync();
            await repo.DiscardAsync(status.Files.Where(file => !file.IsConflict).ToList());
        });
    }

    // Line / hunk staging from the diff view
    private HashSet<(int, int)> SelectedChangeLines()
        => SelectedDiffLines.Where(line => line.Line is { IsChange: true }).Select(line => (line.Line!.HunkIndex, line.Line.LineIndex)).ToHashSet();

    private HashSet<(int, int)> SelectedOrHunkLines()
    {
        var selection = SelectedChangeLines();
        if (selection.Count > 0) return selection;
        // A selected hunk header selects the whole hunk.
        var hunks = SelectedDiffLines.Where(line => line.IsHunkHeader && line.Hunk != null).Select(line => line.Hunk!).ToList();
        foreach (var hunk in hunks)
            foreach (var changeLine in hunk.Lines.Where(candidate => candidate.IsChange)) selection.Add((hunk.Index, changeLine.LineIndex));
        return selection;
    }

    [RelayCommand]
    private Task StageLinesAsync()
    {
        var diffView = Diff;
        var selection = SelectedOrHunkLines();
        if (diffView?.Diff == null || diffView.File?.Status == null || selection.Count == 0) { StatusText = "Select lines or a hunk header in the diff first."; return Task.CompletedTask; }
        return RunAsync("Stage lines", repo => repo.StageLinesAsync(diffView.File.Status, diffView.Diff, selection));
    }

    [RelayCommand]
    private Task UnstageLinesAsync()
    {
        var diffView = Diff;
        var selection = SelectedOrHunkLines();
        if (diffView?.Diff == null || selection.Count == 0) { StatusText = "Select lines or a hunk header in the diff first."; return Task.CompletedTask; }
        return RunAsync("Unstage lines", repo => repo.UnstageLinesAsync(diffView.Diff, selection));
    }

    [RelayCommand]
    private async Task DiscardLinesAsync()
    {
        var diffView = Diff;
        var selection = SelectedOrHunkLines();
        if (Owner == null || diffView?.Diff == null || selection.Count == 0) { StatusText = "Select lines or a hunk header in the diff first."; return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Discard lines", $"Discard {selection.Count} changed line(s) from the working tree?", "Discard", true)) return;
        await RunAsync("Discard lines", repo => repo.DiscardLinesAsync(diffView.Diff, selection));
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
            if (!await RunAsync("Stage all", repo => repo.StageAllAsync(), refresh: false)) return;
        }
        var commitMessage = CommitMessage;
        var amend = Amend;
        if (await RunAsync(amend ? "Amend commit" : "Commit", repo => repo.CommitAsync(commitMessage, new Repository.CommitOptions { Amend = amend })))
        {
            CommitMessage = "";
            Amend = false;
        }
    }

    // ---- conflicts ---------------------------------------------------------------------------

    [RelayCommand]
    private async Task TakeOursAsync(FileItemViewModel? file)
    {
        if (file?.Status == null || Repo == null || Owner == null) return;
        if (Repo.OursDiscardsYourCommit)
        {
            var (ours, theirs) = await Repo.GetConflictSideLabelsAsync();
            if (!await Dialogs.ConfirmAsync(Owner, "Keep the other branch's version?",
                    $"\"Ours\" here means {ours}.\nThe change from {theirs} in {file.Path} will be thrown away; if it was the commit's only change, the commit disappears.",
                    "Keep it anyway", destructive: true)) return;
        }
        await RunAsync("Resolve (ours)", repo => repo.ResolveWithSideAsync(file.Status, ours: true));
    }

    [RelayCommand]
    private Task TakeTheirsAsync(FileItemViewModel? file)
        => file?.Status == null ? Task.CompletedTask : RunAsync("Resolve (theirs)", repo => repo.ResolveWithSideAsync(file.Status, ours: false));

    [RelayCommand]
    private Task MarkResolvedAsync(FileItemViewModel? file)
        => file == null ? Task.CompletedTask : RunAsync("Mark resolved", repo => repo.MarkResolvedAsync(new[] { file.Path }));

    [RelayCommand]
    private Task ExternalMergeToolAsync(FileItemViewModel? file)
        => file == null ? Task.CompletedTask : RunAsync("Merge tool", repo => repo.RunMergeToolAsync(file.Path));

    [RelayCommand]
    private async Task ResolveConflictAsync(FileItemViewModel? file)
    {
        if (Repo == null || Owner == null || file?.Status == null) return;
        var vm = new ConflictViewModel(Repo, file.Status);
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
        var unstagedTracked = UnstagedFiles.Count(file => file.Status?.IsUntracked == false);
        if (unstagedTracked > 0 && Owner != null)
        {
            var choice = await Dialogs.ChooseAsync(Owner, "Continue",
                $"{unstagedTracked} file(s) have unstaged changes. Git requires a clean working tree to continue.",
                "Stage them and continue", "Continue anyway");
            if (choice < 0) return;
            if (choice == 0 && !await RunAsync("Stage", repo => repo.StageAsync(UnstagedFiles.Where(file => file.Status?.IsUntracked == false).Select(file => file.Path).ToList()), false)) return;
        }
        if (Repo.GetOperationState().Operation == RepositoryOperation.Rebasing)
        {
            await RunRebaseAsync("Continue rebase", repo => repo.RebaseContinueWithResultAsync());
            return;
        }
        bool finished = false;
        await RunAsync("Continue", async repo => finished = await repo.ContinueOperationAsync());
        StatusText = finished ? "Operation completed" : "Stopped again — see the banner";
    }

    [RelayCommand]
    private async Task SkipOperationAsync()
    {
        if (Owner == null) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Skip", "Skip the current commit? Its changes will be dropped from the result.", "Skip commit", true)) return;
        if (Repo?.GetOperationState().Operation == RepositoryOperation.Rebasing)
        {
            await RunRebaseAsync("Skip commit", repo => repo.RebaseSkipWithResultAsync());
            return;
        }
        await RunAsync("Skip", repo => repo.SkipOperationAsync());
    }

    [RelayCommand]
    private async Task AbortOperationAsync()
    {
        if (Owner == null || Repo == null) return;
        var operationDescription = Repo.GetOperationState().Describe();
        if (!await Dialogs.ConfirmAsync(Owner, "Abort", $"{operationDescription}.\nAbort and return to the state before it started?", "Abort", true)) return;
        await RunAsync("Abort", repo => repo.AbortOperationAsync());
    }

    // ---- remotes -------------------------------------------------------------------------------

    [RelayCommand]
    private Task FetchAsync() => RunAsync("Fetch all", repo => repo.FetchAsync());

    [RelayCommand]
    private async Task PullAsync()
    {
        var rebase = _settings.PullRebase;
        await RunAsync(rebase ? "Pull (rebase)" : "Pull (merge)", repo => repo.PullAsync(rebase));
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
            var head = refs.First(gitRef => gitRef.IsHead);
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
                Choices = remotes.Select(candidate => candidate.Name).ToList(),
                Value = remotes.Any(candidate => candidate.Name == "origin") ? "origin" : remotes[0].Name,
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
        await RunAsync("Add remote", repo => repo.AddRemoteAsync(name.Value.Trim(), url.Value.Trim()));
        await FetchAsync();
    }

    // ---- branches ------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task CheckoutBranchAsync(BranchItemViewModel? branch)
    {
        if (branch == null || Repo == null || Owner == null) return;
        if (branch.Ref.IsHead) return;
        if (branch.Ref.IsCheckedOutElsewhere)
        {
            var choice = await Dialogs.ChooseAsync(Owner, "Branch is checked out in another worktree",
                $"'{branch.Name}' is checked out in\n{branch.Ref.WorktreePath}\n\nGit does not allow the same branch in two worktrees.",
                "Switch to that worktree", "Check out detached here");
            if (choice == 0) await OpenRepositoryAsync(branch.Ref.WorktreePath!);
            else if (choice == 1) await RunAsync("Checkout (detached)", repo => repo.CheckoutDetachedAsync(branch.Ref.Sha));
            return;
        }
        if (branch.IsRemote)
        {
            var local = branch.Ref.BranchNameOnRemote;
            var existing = LocalBranches.FirstOrDefault(localBranch => localBranch.Name == local);
            if (existing != null)
            {
                await CheckoutBranchAsync(existing);
                return;
            }
            await RunAsync($"Checkout {branch.Name} as {local}", repo => repo.CheckoutRemoteBranchAsync(branch.Name, local));
            return;
        }
        if (branch.IsTag)
        {
            await RunAsync("Checkout tag (detached)", repo => repo.CheckoutDetachedAsync(branch.Ref.FullName));
            return;
        }
        await RunAsync($"Checkout {branch.Name}", repo => repo.CheckoutAsync(branch.Name));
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
        await RunAsync("Create branch", repo => repo.CreateBranchAsync(name.Value.Trim(), start.Value.Trim(), checkout.Checked));
    }

    [RelayCommand]
    private Task NewBranchFromAsync(BranchItemViewModel? branch) => NewBranchAsync(branch?.Name);

    [RelayCommand]
    private async Task RenameBranchAsync(BranchItemViewModel? branch)
    {
        if (branch == null || Owner == null) return;
        var name = await Dialogs.PromptAsync(Owner, "Rename branch", $"New name for '{branch.Name}':", branch.Name);
        if (string.IsNullOrWhiteSpace(name) || name == branch.Name) return;
        await RunAsync("Rename branch", repo => repo.RenameBranchAsync(branch.Name, name.Trim()));
    }

    [RelayCommand]
    private async Task DeleteBranchAsync(BranchItemViewModel? branch)
    {
        if (branch == null || Owner == null || Repo == null) return;
        if (branch.IsRemote)
        {
            if (!await Dialogs.ConfirmAsync(Owner, "Delete remote branch", $"Delete '{branch.Ref.BranchNameOnRemote}' on remote '{branch.Ref.RemoteName}'?", "Delete", true)) return;
            await RunAsync("Delete remote branch", repo => repo.DeleteRemoteBranchAsync(branch.Ref.RemoteName!, branch.Ref.BranchNameOnRemote));
            return;
        }
        if (branch.IsTag)
        {
            if (!await Dialogs.ConfirmAsync(Owner, "Delete tag", $"Delete tag '{branch.Name}' (locally)?", "Delete", true)) return;
            await RunAsync("Delete tag", repo => repo.DeleteTagAsync(branch.Name));
            return;
        }
        if (branch.Ref.IsHead) { await Dialogs.ShowMessageAsync(Owner, "Delete branch", "You cannot delete the branch that is checked out."); return; }
        if (branch.Ref.IsCheckedOutElsewhere) { await Dialogs.ShowMessageAsync(Owner, "Delete branch", $"'{branch.Name}' is checked out in worktree\n{branch.Ref.WorktreePath}\nRemove that worktree first."); return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Delete branch", $"Delete local branch '{branch.Name}'?", "Delete", true)) return;
        try
        {
            await Repo.DeleteBranchAsync(branch.Name, force: false);
            await RefreshAllAsync();
        }
        catch (GitException ex) when (ex.Message.Contains("not fully merged"))
        {
            if (await Dialogs.ConfirmAsync(Owner, "Branch not merged", $"'{branch.Name}' has commits that are not merged anywhere. Delete anyway? Those commits will only be reachable via the reflog.", "Force delete", true))
                await RunAsync("Delete branch", repo => repo.DeleteBranchAsync(branch.Name, force: true));
        }
        catch (Exception ex) { await ShowErrorAsync("Delete branch", ex); }
    }

    [RelayCommand]
    private async Task MergeIntoCurrentAsync(object? target)
    {
        var revision = RevOf(target);
        if (revision == null || Owner == null) return;
        var mode = new Dialogs.Field { Label = "Mode", Choices = new[] { "Fast-forward if possible", "Always create merge commit (--no-ff)", "Fast-forward only", "Squash (stage changes only)" }, Value = "Fast-forward if possible" };
        if (!await Dialogs.FormAsync(Owner, "Merge", $"Merge '{LabelOf(target)}' into the current branch ({HeadText}).", new[] { mode }, "Merge")) return;
        var mergeMode = mode.Value switch
        {
            var choice when choice.StartsWith("Always") => Repository.MergeMode.NoFastForward,
            var choice when choice.StartsWith("Fast-forward only") => Repository.MergeMode.FastForwardOnly,
            var choice when choice.StartsWith("Squash") => Repository.MergeMode.Squash,
            _ => Repository.MergeMode.Default,
        };
        bool ok = true;
        await RunAsync("Merge", async repo => ok = await repo.MergeAsync(revision, mergeMode));
        if (!ok) StatusText = "Merge stopped with conflicts — resolve them and Continue.";
    }

    [RelayCommand]
    private async Task PushBranchItemAsync(BranchItemViewModel? branch)
    {
        if (branch?.IsLocal == true) await PushBranchAsync(branch.Ref);
        else if (branch?.IsTag == true && Repo != null && Owner != null)
        {
            var remotes = await Repo.GetRemotesAsync();
            var remote = remotes.FirstOrDefault(candidate => candidate.Name == "origin") ?? remotes.FirstOrDefault();
            if (remote == null) return;
            await RunAsync("Push tag", repo => repo.PushTagAsync(remote.Name, branch.Name));
        }
    }

    [RelayCommand]
    private async Task SetUpstreamAsync(BranchItemViewModel? branch)
    {
        if (branch == null || Owner == null) return;
        var choices = RemoteBranches.Select(remoteBranch => remoteBranch.Name).ToList();
        if (choices.Count == 0) { await Dialogs.ShowMessageAsync(Owner, "Set upstream", "No remote branches. Fetch first."); return; }
        var field = new Dialogs.Field { Label = "Upstream", Choices = choices, Value = branch.Ref.Upstream ?? choices.FirstOrDefault(choice => choice.EndsWith("/" + branch.Name)) ?? choices[0] };
        if (!await Dialogs.FormAsync(Owner, "Set upstream", $"Tracking branch for '{branch.Name}'", new[] { field }, "Set")) return;
        await RunAsync("Set upstream", repo => repo.SetUpstreamAsync(branch.Name, field.Value));
    }

    // ---- stash ----------------------------------------------------------------------------------

    [RelayCommand]
    private async Task StashAsync()
    {
        if (Owner == null) return;
        var messageField = new Dialogs.Field { Label = "Message (optional)" };
        var untracked = new Dialogs.Field { Label = "Include untracked files", IsCheckbox = true, Checked = true };
        var keep = new Dialogs.Field { Label = "Keep staged changes in the index (--keep-index)", IsCheckbox = true };
        if (!await Dialogs.FormAsync(Owner, "Stash changes", null, new[] { messageField, untracked, keep }, "Stash")) return;
        await RunAsync("Stash", repo => repo.StashPushAsync(messageField.Value, untracked.Checked, keep.Checked));
    }

    [RelayCommand]
    private async Task StashApplyAsync(StashItemViewModel? stash)
    {
        if (stash == null) return;
        bool ok = true;
        await RunAsync("Apply stash", async repo => ok = await repo.StashApplyAsync(stash.Stash.Name, pop: false));
        if (!ok) StatusText = "Stash applied with conflicts.";
    }

    [RelayCommand]
    private async Task StashPopAsync(StashItemViewModel? stash)
    {
        if (stash == null) return;
        bool ok = true;
        await RunAsync("Pop stash", async repo => ok = await repo.StashApplyAsync(stash.Stash.Name, pop: true));
        if (!ok) StatusText = "Stash applied with conflicts and was kept.";
    }

    [RelayCommand]
    private async Task StashDropAsync(StashItemViewModel? stash)
    {
        if (stash == null || Owner == null) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Drop stash", $"Delete {stash.Display}?", "Drop", true)) return;
        await RunAsync("Drop stash", repo => repo.StashDropAsync(stash.Stash.Name));
    }

    [RelayCommand]
    private async Task StashBranchAsync(StashItemViewModel? stash)
    {
        if (stash == null || Owner == null) return;
        var name = await Dialogs.PromptAsync(Owner, "Branch from stash", "New branch name:");
        if (string.IsNullOrWhiteSpace(name)) return;
        await RunAsync("Branch from stash", repo => repo.StashBranchAsync(name.Trim(), stash.Stash.Name));
    }

    // ---- commit context actions --------------------------------------------------------------------

    private static string? RevOf(object? target) => target switch
    {
        CommitRowViewModel row => row.Commit.Sha,
        BranchItemViewModel branch => branch.IsTag ? branch.Ref.FullName : branch.Name,
        string revision => revision,
        _ => null,
    };

    private static string LabelOf(object? target) => target switch
    {
        CommitRowViewModel row => $"{row.ShortSha} {row.Subject}",
        BranchItemViewModel branch => branch.Name,
        _ => target?.ToString() ?? "",
    };

    [RelayCommand]
    private Task CheckoutCommitAsync(CommitRowViewModel? row)
        => row == null ? Task.CompletedTask : RunAsync("Checkout (detached)", repo => repo.CheckoutDetachedAsync(row.Commit.Sha));

    [RelayCommand]
    private Task BranchHereAsync(CommitRowViewModel? row) => NewBranchAsync(row?.Commit.Sha);

    [RelayCommand]
    private async Task TagHereAsync(CommitRowViewModel? row)
    {
        if (row == null || Owner == null) return;
        var name = new Dialogs.Field { Label = "Tag name" };
        var messageField = new Dialogs.Field { Label = "Message (makes an annotated tag; empty = lightweight)", Multiline = true };
        if (!await Dialogs.FormAsync(Owner, "Create tag", $"At {row.ShortSha} {row.Subject}", new[] { name, messageField }, "Create",
                () => name.Value.Trim().Length > 0)) return;
        await RunAsync("Create tag", repo => repo.CreateTagAsync(name.Value.Trim(), row.Commit.Sha, messageField.Value));
    }

    [RelayCommand]
    private async Task CherryPickAsync(CommitRowViewModel? row)
    {
        var shas = SelectedCommits.Count > 1
            ? SelectedCommits.OrderByDescending(selectedRow => Commits.IndexOf(selectedRow)).Select(selectedRow => selectedRow.Commit.Sha).ToList() // oldest first
            : row != null ? new List<string> { row.Commit.Sha } : new List<string>();
        if (shas.Count == 0) return;
        bool ok = true;
        await RunAsync($"Cherry-pick {shas.Count} commit(s)", async repo => ok = await repo.CherryPickAsync(shas));
        if (!ok) StatusText = "Cherry-pick stopped with conflicts.";
    }

    [RelayCommand]
    private async Task RevertCommitAsync(CommitRowViewModel? row)
    {
        if (row == null) return;
        bool ok = true;
        await RunAsync("Revert", async repo => ok = await repo.RevertAsync(row.Commit.Sha, row.Commit.IsMerge ? 1 : null));
        if (!ok) StatusText = "Revert stopped with conflicts.";
    }

    [RelayCommand]
    private Task ResetSoftAsync(CommitRowViewModel? row) => ResetToAsync(row, ResetMode.Soft);
    [RelayCommand]
    private Task ResetMixedAsync(CommitRowViewModel? row) => ResetToAsync(row, ResetMode.Mixed);
    [RelayCommand]
    private Task ResetHardAsync(CommitRowViewModel? row) => ResetToAsync(row, ResetMode.Hard);

    private async Task ResetToAsync(CommitRowViewModel? row, ResetMode mode)
    {
        if (row == null || Owner == null) return;
        var what = mode switch
        {
            ResetMode.Soft => "Keep all changes staged.",
            ResetMode.Mixed => "Keep all changes in the working tree (unstaged).",
            _ => "DISCARD all uncommitted changes and commits after this one.",
        };
        if (!await Dialogs.ConfirmAsync(Owner, $"Reset ({mode.ToString().ToLowerInvariant()})",
                $"Move the current branch to {row.ShortSha} \"{row.Subject}\".\n{what}", "Reset", mode == ResetMode.Hard)) return;
        await RunAsync("Reset", repo => repo.ResetAsync(row.Commit.Sha, mode));
    }

    [RelayCommand]
    private async Task CopyShaAsync(CommitRowViewModel? row)
    {
        if (row == null || Owner?.Clipboard == null) return;
        await Owner.Clipboard.SetTextAsync(row.Commit.Sha);
        StatusText = "Copied " + row.Commit.Sha;
    }

    [RelayCommand]
    private async Task CopyMessageAsync(CommitRowViewModel? row)
    {
        if (row == null || Owner?.Clipboard == null || Repo == null) return;
        await Owner.Clipboard.SetTextAsync(await Repo.GetCommitMessageAsync(row.Commit.Sha));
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
            var result = await Repo.RunRawAsync(args);
            foreach (var outputLine in (result.StdOut + result.StdErr).Replace("\r", "").Split('\n').Take(400))
                if (outputLine.Length > 0) OutputLines.Add("    " + outputLine);
        }
        catch (Exception ex) { OutputLines.Add("    " + ex.Message); }
        finally
        {
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    internal static List<string> SplitArgs(string commandLine)
    {
        var list = new List<string>();
        var currentArgument = new System.Text.StringBuilder();
        char? quote = null;
        bool hasQuotedArgument = false;
        foreach (var character in commandLine)
        {
            if (quote != null)
            {
                if (character == quote) quote = null; else currentArgument.Append(character);
            }
            else if (character is '"' or '\'') { quote = character; hasQuotedArgument = true; }
            else if (char.IsWhiteSpace(character))
            {
                if (currentArgument.Length > 0 || hasQuotedArgument) { list.Add(currentArgument.ToString()); currentArgument.Clear(); hasQuotedArgument = false; }
            }
            else currentArgument.Append(character);
        }
        if (currentArgument.Length > 0 || hasQuotedArgument) list.Add(currentArgument.ToString());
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
        var version = typeof(MainViewModel).Assembly.GetName().Version?.ToString(3);
        string gitVersion;
        try { gitVersion = (await _runner.GetVersionAsync()).ToString(); } catch { gitVersion = "not found"; }
        await Dialogs.ShowMessageAsync(Owner, "About GitSplice",
            $"GitSplice {version}\nGit client focused on interactive rebase and worktrees.\n\n" +
            $"git: {_runner.GitExecutable} ({gitVersion})\n.NET: {Environment.Version}\nOS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n\n" +
            $"Error log: {ErrorLog.FilePath}\nSource: https://github.com/Speedyjet/GitSplice");
    }
}
