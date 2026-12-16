using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.App.Views;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed partial class MainViewModel
{
    private RebaseOptions DefaultRebaseOptions() => new()
    {
        Autostash = _settings.RebaseAutostash,
        UpdateRefs = _settings.RebaseUpdateRefs,
    };

    private async Task HandleRebaseResultAsync(RebaseResult result)
    {
        await RefreshAllAsync();
        switch (result.Outcome)
        {
            case RebaseOutcome.Completed:
                StatusText = "Rebase completed";
                if (result.UnexpectedlyDropped.Count > 0 && Owner != null && Repo != null)
                {
                    var list = string.Join("\n", result.UnexpectedlyDropped.Select(dropped => $"  • {dropped.ShortSha}  {dropped.Subject}"));
                    StatusText = $"Rebase completed — {result.UnexpectedlyDropped.Count} commit(s) were dropped";
                    var choice = await Dialogs.ChooseAsync(Owner, "Commits were dropped",
                        $"The rebase finished, but these commits are no longer on your branch:\n\n{list}\n\n" +
                        "Usually this means a conflict was resolved by keeping only the other branch's version, " +
                        "so the commit had no changes left and git dropped it.\n\n" +
                        "You can undo the whole rebase and try again, or keep the result (the commits stay reachable in the Reflog).",
                        "Undo the rebase", "Keep the result");
                    if (choice == 0 && result.OriginalHead != null)
                        await RunAsync("Undo rebase", repo => repo.ResetAsync(result.OriginalHead, ResetMode.Keep));
                }
                break;
            case RebaseOutcome.StoppedConflicts:
                StatusText = "Rebase stopped on conflicts";
                BottomTabIndex = 0;
                if (Owner != null)
                    await Dialogs.ShowMessageAsync(Owner, "Rebase stopped: conflicts",
                        "Some changes could not be applied automatically.\n\n" +
                        "1. Open each file in the Conflicts list (double-click) and resolve it.\n" +
                        "2. Press Continue in the yellow banner.\n\n" +
                        "Note: during a rebase \"ours\" is the base you rebase onto and \"theirs\" is your commit being replayed.");
                break;
            case RebaseOutcome.StoppedForEdit:
                StatusText = "Rebase stopped for editing";
                BottomTabIndex = 0;
                if (Owner != null)
                    await Dialogs.ShowMessageAsync(Owner, "Rebase stopped: edit",
                        "The rebase stopped at the commit you marked for editing.\n\n" +
                        "• To change it: edit files, stage them, tick 'Amend' and Commit.\n" +
                        "• To split it: use 'Undo commit (keep changes)' on the HEAD commit, then make several commits.\n\n" +
                        "Press Continue when done.");
                break;
            default:
                StatusText = "Rebase paused";
                if (Owner != null && !string.IsNullOrWhiteSpace(result.Output))
                    await Dialogs.ShowMessageAsync(Owner, "Rebase paused", result.Output, isError: true);
                break;
        }
    }

    private async Task RunRebaseAsync(string description, Func<Repository, Task<RebaseResult>> action)
    {
        if (Repo == null) return;
        IsBusy = true;
        StatusText = description + "…";
        RebaseResult? result = null;
        try
        {
            result = await action(Repo);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            await ShowErrorAsync(description, ex);
            await RefreshAllAsync();
            return;
        }
        finally { IsBusy = false; }
        await HandleRebaseResultAsync(result!);
    }

    // ---- interactive rebase dialog ----------------------------------------------------------------

    private async Task OpenRebaseDialogAsync(string? baseRev, string title, Action<RebaseDialogViewModel>? customize = null)
    {
        if (Repo == null || Owner == null) return;
        if (Repo.GetOperationState().Operation != RepositoryOperation.None)
        {
            await Dialogs.ShowMessageAsync(Owner, "Interactive rebase", "Another operation is in progress in this worktree. Finish or abort it first.");
            return;
        }
        RebasePlan plan;
        try { plan = await Repo.PrepareInteractiveRebaseAsync(baseRev); }
        catch (Exception ex) { await ShowErrorAsync("Interactive rebase", ex); return; }
        if (plan.Items.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Owner, "Interactive rebase", "There are no commits to rebase in this range.");
            return;
        }

        var vm = new RebaseDialogViewModel(Repo, plan, title, editingRunningRebase: false)
        {
            Autostash = _settings.RebaseAutostash,
            UpdateRefs = _settings.RebaseUpdateRefs,
        };
        customize?.Invoke(vm);
        var dialog = new RebaseDialog { DataContext = vm };
        var ok = await dialog.ShowDialog<bool>(Owner);
        if (!ok) return;

        _settings.RebaseAutostash = vm.Autostash;
        _settings.RebaseUpdateRefs = vm.UpdateRefs;
        _settings.Save();
        var finalPlan = vm.BuildPlan();
        var options = new RebaseOptions
        {
            Autostash = vm.Autostash,
            UpdateRefs = vm.UpdateRefs,
            CommitterDateIsAuthorDate = vm.KeepDates,
        };
        await RunRebaseAsync("Interactive rebase", repo => repo.StartInteractiveRebaseAsync(finalPlan, options));
    }

    /// <summary>Interactive rebase starting at (and including) the selected commit.</summary>
    [RelayCommand]
    private async Task InteractiveRebaseFromAsync(CommitRowViewModel? row)
    {
        if (row == null || Repo == null) return;
        if (!await EnsureOnCurrentBranchAsync(row)) return;
        var baseRev = row.Commit.IsRoot ? null : row.Commit.Parents[0];
        await OpenRebaseDialogAsync(baseRev, $"Interactive rebase: commits from {row.ShortSha} to HEAD");
    }

    /// <summary>
    /// History edits only work on the checked-out branch. If the commit is elsewhere, offer to switch
    /// to a branch that contains it (or to the worktree where that branch is checked out).
    /// </summary>
    private async Task<bool> EnsureOnCurrentBranchAsync(CommitRowViewModel row)
    {
        if (Repo == null || Owner == null) return false;
        var head = await Repo.ResolveAsync("HEAD");
        if (head != null && await Repo.IsAncestorAsync(row.Commit.Sha, head)) return true;

        var branches = await Repo.GetBranchesContainingAsync(row.Commit.Sha);
        var current = await Repo.GetCurrentBranchAsync() ?? "detached HEAD";
        if (branches.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Owner, "Not on the current branch",
                $"{row.ShortSha} \"{row.Subject}\" is not part of '{current}', and no local branch contains it.\nCreate a branch at it first (right-click → New branch here).");
            return false;
        }
        // Prefer the branch whose tip is closest to the commit.
        var rows = Commits.ToList();
        var target = LocalBranches.Where(branch => branches.Contains(branch.Name))
                         // The branch reaching furthest (its tip newest in the graph): stacked branches
                         // below it are carried along by --update-refs.
                         .OrderBy(branch => rows.FindIndex(candidate => candidate.Commit.Sha == branch.Ref.Sha) is var tipIndex && tipIndex >= 0 ? tipIndex : int.MaxValue)
                         .FirstOrDefault()
                     ?? LocalBranches.FirstOrDefault(branch => branch.Name == branches[0]);
        if (target == null) return false;
        var where = target.Ref.IsCheckedOutElsewhere ? $"switch to the worktree where '{target.Name}' is checked out" : $"check out '{target.Name}'";
        if (!await Dialogs.ConfirmAsync(Owner, "Not on the current branch",
                $"{row.ShortSha} \"{row.Subject}\" is not part of '{current}'.\nHistory can only be rewritten on the checked-out branch.\n\n{char.ToUpper(where[0]) + where[1..]} and continue?",
                "Switch and continue")) return false;
        if (target.Ref.IsCheckedOutElsewhere)
        {
            await OpenRepositoryAsync(target.Ref.WorktreePath!);
            StatusText = $"Switched to worktree of '{target.Name}'. Right-click the commit again to continue.";
            return false; // rows belong to the previous repository; let the user pick again
        }
        if (!await RunAsync($"Checkout {target.Name}", repo => repo.CheckoutAsync(target.Name))) return false;
        return true;
    }

    /// <summary>Interactive rebase of the current branch onto a branch/commit.</summary>
    [RelayCommand]
    private Task InteractiveRebaseOntoAsync(object? target)
    {
        var revision = RevOf(target);
        return revision == null ? Task.CompletedTask : OpenRebaseDialogAsync(revision, $"Interactive rebase of current branch onto {LabelOf(target)}");
    }

    [RelayCommand]
    private async Task RebaseOntoAsync(object? target)
    {
        var revision = RevOf(target);
        if (revision == null || Owner == null) return;
        var merges = new Dialogs.Field { Label = "Preserve merge commits (--rebase-merges)", IsCheckbox = true };
        var refs = new Dialogs.Field { Label = "Move stacked branches too (--update-refs)", IsCheckbox = true, Checked = _settings.RebaseUpdateRefs };
        var stash = new Dialogs.Field { Label = "Autostash local changes", IsCheckbox = true, Checked = _settings.RebaseAutostash };
        if (!await Dialogs.FormAsync(Owner, "Rebase", $"Replay the current branch ({HeadText}) on top of '{LabelOf(target)}'.",
                new[] { merges, refs, stash }, "Rebase")) return;
        var opts = new RebaseOptions { RebaseMerges = merges.Checked, UpdateRefs = refs.Checked, Autostash = stash.Checked };
        await RunRebaseAsync("Rebase", repo => repo.RebaseAsync(revision, null, opts));
    }

    /// <summary>Toolbar "Rebase…": choose upstream and mode.</summary>
    [RelayCommand]
    private async Task RebaseDialogAsync()
    {
        if (Repo == null || Owner == null) return;
        var candidates = LocalBranches.Where(branch => !branch.Ref.IsHead).Select(branch => branch.Name)
            .Concat(RemoteBranches.Select(branch => branch.Name)).ToList();
        var head = LocalBranches.FirstOrDefault(branch => branch.Ref.IsHead);
        var defaultTarget = head?.Ref.Upstream ?? candidates.FirstOrDefault(candidate => candidate is "main" or "master" or "origin/main" or "origin/master") ?? candidates.FirstOrDefault() ?? "";
        candidates.Insert(0, "(only rewrite my commits — choose a commit in the graph instead)");
        var onto = new Dialogs.Field { Label = "Rebase current branch onto", Choices = candidates, Value = defaultTarget };
        var interactive = new Dialogs.Field { Label = "Interactive (reorder, squash, reword, drop…)", IsCheckbox = true, Checked = true };
        if (!await Dialogs.FormAsync(Owner, "Rebase", null, new[] { onto, interactive }, "Next")) return;
        if (onto.Value.StartsWith("(only"))
        {
            await Dialogs.ShowMessageAsync(Owner, "Rebase", "Right-click a commit in the graph and choose \"Interactive rebase from here…\".");
            return;
        }
        if (interactive.Checked) await InteractiveRebaseOntoAsync(onto.Value);
        else await RebaseOntoAsync(onto.Value);
    }

    [RelayCommand]
    private async Task EditTodoAsync()
    {
        if (Repo == null || Owner == null) return;
        var items = Repo.GetRemainingTodo();
        var plan = new RebasePlan { Items = items };
        var vm = new RebaseDialogViewModel(Repo, plan, "Edit remaining rebase steps", editingRunningRebase: true);
        var dialog = new RebaseDialog { DataContext = vm };
        if (!await dialog.ShowDialog<bool>(Owner)) return;
        try
        {
            Repo.SetRemainingTodo(vm.BuildPlan().Items);
            StatusText = "Remaining steps updated — press Continue";
        }
        catch (Exception ex) { await ShowErrorAsync("Edit rebase steps", ex); }
        await RefreshAllAsync();
    }

    // ---- one-click history edits ----------------------------------------------------------------

    [RelayCommand]
    private async Task RewordAsync(CommitRowViewModel? row)
    {
        if (row == null || Repo == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(row)) return;
        var current = await Repo.GetCommitMessageAsync(row.Commit.Sha);
        var newMessage = await Dialogs.PromptAsync(Owner, "Reword commit", $"New message for {row.ShortSha}:", current, multiline: true, okText: "Reword");
        if (newMessage == null || newMessage.Trim() == current.Trim()) return;
        if (string.IsNullOrWhiteSpace(newMessage)) { await Dialogs.ShowMessageAsync(Owner, "Reword", "The message cannot be empty."); return; }
        await RunRebaseAsync("Reword", repo => repo.RewordCommitAsync(row.Commit.Sha, newMessage, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task SquashIntoParentAsync(CommitRowViewModel? row)
    {
        if (row == null || Repo == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(row)) return;
        if (row.Commit.IsRoot || row.Commit.IsMerge) { await Dialogs.ShowMessageAsync(Owner, "Squash", "Root and merge commits cannot be squashed into a parent."); return; }
        var parentMsg = await Repo.GetCommitMessageAsync(row.Commit.Parents[0]);
        var ownMsg = await Repo.GetCommitMessageAsync(row.Commit.Sha);
        var combinedMessage = await Dialogs.PromptAsync(Owner, "Squash into parent", "Message of the combined commit:", parentMsg + "\n\n" + ownMsg, multiline: true, okText: "Squash");
        if (combinedMessage == null) return;
        await RunRebaseAsync("Squash", repo => repo.SquashIntoParentAsync(row.Commit.Sha, fixup: false, combinedMessage, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task FixupIntoParentAsync(CommitRowViewModel? row)
    {
        if (row == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(row)) return;
        if (row.Commit.IsRoot || row.Commit.IsMerge) { await Dialogs.ShowMessageAsync(Owner, "Fixup", "Root and merge commits cannot be folded into a parent."); return; }
        await RunRebaseAsync("Fixup", repo => repo.SquashIntoParentAsync(row.Commit.Sha, fixup: true, null, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task DropCommitAsync(CommitRowViewModel? row)
    {
        if (row == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(row)) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Drop commit", $"Remove {row.ShortSha} \"{row.Subject}\" from the history of the current branch?", "Drop", true)) return;
        await RunRebaseAsync("Drop commit", repo => repo.DropCommitAsync(row.Commit.Sha, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task MoveCommitUpAsync(CommitRowViewModel? row)
    {
        if (row == null || !await EnsureOnCurrentBranchAsync(row)) return;
        await RunRebaseAsync("Move commit up", repo => repo.MoveCommitAsync(row.Commit.Sha, later: true, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task MoveCommitDownAsync(CommitRowViewModel? row)
    {
        if (row == null || !await EnsureOnCurrentBranchAsync(row)) return;
        await RunRebaseAsync("Move commit down", repo => repo.MoveCommitAsync(row.Commit.Sha, later: false, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task EditCommitAsync(CommitRowViewModel? row)
    {
        if (row == null || !await EnsureOnCurrentBranchAsync(row)) return;
        await RunRebaseAsync("Edit commit", repo => repo.EditCommitAsync(row.Commit.Sha, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task FixupCommitForAsync(CommitRowViewModel? row)
    {
        if (row == null || Owner == null || Repo == null) return;
        if (StagedFiles.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Owner, "Create fixup! commit", "Stage the changes that belong to this commit first.");
            return;
        }
        if (!await RunAsync("Create fixup! commit", repo => repo.CommitFixupAsync(row.Commit.Sha))) return;
        if (await Dialogs.ConfirmAsync(Owner, "Autosquash", $"Fold the fixup into {row.ShortSha} now (rebase --autosquash)?", "Autosquash"))
        {
            var baseRev = row.Commit.IsRoot ? null : row.Commit.Parents[0];
            if (baseRev == null) { await Dialogs.ShowMessageAsync(Owner, "Autosquash", "Use the interactive rebase dialog for the root commit."); return; }
            await RunRebaseAsync("Autosquash", repo => repo.AutosquashAsync(baseRev, DefaultRebaseOptions()));
        }
    }

    /// <summary>Squashes all selected (contiguous) commits into the oldest of them.</summary>
    [RelayCommand]
    private async Task SquashSelectedAsync()
    {
        if (Repo == null || Owner == null) return;
        var selectedRows = SelectedCommits.OrderBy(row => Commits.IndexOf(row)).ToList(); // newest first
        if (selectedRows.Count < 2) { await Dialogs.ShowMessageAsync(Owner, "Squash commits", "Select two or more consecutive commits (Ctrl/Shift+click)."); return; }
        var oldest = selectedRows[^1];
        await OpenRebaseDialogAsync(oldest.Commit.IsRoot ? null : oldest.Commit.Parents[0], $"Squash {selectedRows.Count} commits", vm =>
        {
            var shas = selectedRows.Select(row => row.Commit.Sha).ToHashSet();
            var items = vm.Items.Where(item => shas.Contains(item.Sha)).ToList();
            foreach (var item in items.Skip(1)) item.Action = RebaseAction.Squash;
            vm.Selected = items.FirstOrDefault();
        });
    }

    [RelayCommand]
    private async Task UndoCommitAsync(CommitRowViewModel? row)
    {
        if (Repo == null || Owner == null) return;
        var headRow = Commits.FirstOrDefault(candidate => candidate.IsHead);
        if (headRow == null || headRow.Commit.IsRoot) { await Dialogs.ShowMessageAsync(Owner, "Undo commit", "There is no parent commit to go back to."); return; }
        if (row != null && row != headRow) { await Dialogs.ShowMessageAsync(Owner, "Undo commit", "Only the HEAD commit can be undone this way. Use Reset for older commits."); return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Undo commit", $"Undo \"{headRow.Subject}\" and keep its changes in the working tree?", "Undo commit")) return;
        await RunAsync("Undo commit", repo => repo.ResetAsync("HEAD~1", ResetMode.Mixed));
    }

    // ---- worktrees ---------------------------------------------------------------------------------

    [RelayCommand]
    private Task AddWorktreeAsync() => AddWorktreeForAsync(null);

    [RelayCommand]
    private Task AddWorktreeFromBranchAsync(BranchItemViewModel? branch) => AddWorktreeForAsync(branch);

    [RelayCommand]
    private Task AddWorktreeFromCommitAsync(CommitRowViewModel? row) => AddWorktreeForAsync(row);

    private async Task AddWorktreeForAsync(object? source)
    {
        if (Repo == null || Owner == null) return;
        var vm = new WorktreeAddViewModel(Repo,
            LocalBranches.Select(branch => branch.Ref).ToList(),
            RemoteBranches.Select(branch => branch.Ref).ToList(),
            source switch
            {
                BranchItemViewModel branch => branch.Ref,
                _ => null,
            },
            source is CommitRowViewModel row ? row.Commit.Sha : null);
        var dialog = new WorktreeAddDialog { DataContext = vm };
        if (!await dialog.ShowDialog<bool>(Owner)) return;
        var options = vm.BuildOptions();
        if (!await RunAsync("Add worktree", repo => repo.AddWorktreeAsync(options))) return;
        if (vm.OpenAfterCreate) await OpenRepositoryAsync(options.Path);
    }

    [RelayCommand]
    private async Task SwitchWorktreeAsync(WorktreeItemViewModel? worktree)
    {
        if (worktree == null || worktree.Info.IsCurrent) return;
        if (worktree.Info.IsBare || !Directory.Exists(worktree.Info.Path))
        {
            if (Owner != null) await Dialogs.ShowMessageAsync(Owner, "Worktree", "This worktree folder does not exist (or is bare). Use Prune to clean it up.");
            return;
        }
        await OpenRepositoryAsync(worktree.Info.Path);
    }

    [RelayCommand]
    private void OpenWorktreeFolder(WorktreeItemViewModel? worktree) => OpenFolder(worktree?.Info.Path);

    [RelayCommand]
    private void OpenWorktreeTerminal(WorktreeItemViewModel? worktree) => OpenTerminal(worktree?.Info.Path);

    [RelayCommand]
    private async Task RemoveWorktreeAsync(WorktreeItemViewModel? worktree)
    {
        if (worktree == null || Repo == null || Owner == null) return;
        if (worktree.Info.IsMain) { await Dialogs.ShowMessageAsync(Owner, "Remove worktree", "The main worktree cannot be removed."); return; }
        if (worktree.Info.IsCurrent) { await Dialogs.ShowMessageAsync(Owner, "Remove worktree", "Switch to another worktree before removing this one."); return; }
        var dirty = worktree.Status is { IsClean: false };
        var question = $"Remove worktree\n{worktree.Info.Path}\n({worktree.Head})?\n\nThe folder is deleted; the branch is kept.";
        if (dirty) question += "\n\nWARNING: it has uncommitted changes, which will be lost.";
        if (worktree.Info.IsLocked) question += "\n\nIt is locked" + (string.IsNullOrEmpty(worktree.Info.LockReason) ? "." : $": {worktree.Info.LockReason}");
        if (!await Dialogs.ConfirmAsync(Owner, "Remove worktree", question, dirty || worktree.Info.IsLocked ? "Force remove" : "Remove", true)) return;
        await RunAsync("Remove worktree", repo => repo.RemoveWorktreeAsync(worktree.Info.Path, force: dirty || worktree.Info.IsLocked, forceLocked: worktree.Info.IsLocked));
    }

    [RelayCommand]
    private async Task LockWorktreeAsync(WorktreeItemViewModel? worktree)
    {
        if (worktree == null || Owner == null) return;
        if (worktree.Info.IsLocked) { await RunAsync("Unlock worktree", repo => repo.UnlockWorktreeAsync(worktree.Info.Path)); return; }
        var reason = await Dialogs.PromptAsync(Owner, "Lock worktree", "Reason (optional) — locked worktrees are never pruned, e.g. on removable drives:");
        if (reason == null) return;
        await RunAsync("Lock worktree", repo => repo.LockWorktreeAsync(worktree.Info.Path, reason));
    }

    [RelayCommand]
    private async Task MoveWorktreeAsync(WorktreeItemViewModel? worktree)
    {
        if (worktree == null || Owner == null) return;
        if (worktree.Info.IsMain) { await Dialogs.ShowMessageAsync(Owner, "Move worktree", "The main worktree cannot be moved with git worktree move."); return; }
        var target = await Dialogs.PromptAsync(Owner, "Move worktree", "New folder path:", worktree.Info.Path);
        if (string.IsNullOrWhiteSpace(target) || target == worktree.Info.Path) return;
        var wasCurrent = worktree.Info.IsCurrent;
        if (wasCurrent) { await Dialogs.ShowMessageAsync(Owner, "Move worktree", "Switch to another worktree before moving this one."); return; }
        await RunAsync("Move worktree", repo => repo.MoveWorktreeAsync(worktree.Info.Path, target.Trim()));
    }

    [RelayCommand]
    private async Task PruneWorktreesAsync()
    {
        if (Repo == null || Owner == null) return;
        string preview;
        try { preview = await Repo.PruneWorktreesAsync(dryRun: true); }
        catch (Exception ex) { await ShowErrorAsync("Prune worktrees", ex); return; }
        if (string.IsNullOrWhiteSpace(preview)) { await Dialogs.ShowMessageAsync(Owner, "Prune worktrees", "Nothing to prune — all registered worktrees exist."); return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Prune worktrees", "Git will remove these stale entries:\n\n" + preview, "Prune")) return;
        await RunAsync("Prune worktrees", repo => repo.PruneWorktreesAsync(dryRun: false));
    }

    [RelayCommand]
    private Task RepairWorktreesAsync() => RunAsync("Repair worktrees", repo => repo.RepairWorktreesAsync());
}
