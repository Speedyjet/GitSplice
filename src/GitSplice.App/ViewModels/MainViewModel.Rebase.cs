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

    private async Task HandleRebaseResultAsync(RebaseResult r)
    {
        await RefreshAllAsync();
        switch (r.Outcome)
        {
            case RebaseOutcome.Completed:
                StatusText = "Rebase completed";
                if (r.UnexpectedlyDropped.Count > 0 && Owner != null && Repo != null)
                {
                    var list = string.Join("\n", r.UnexpectedlyDropped.Select(d => $"  • {d.ShortSha}  {d.Subject}"));
                    StatusText = $"Rebase completed — {r.UnexpectedlyDropped.Count} commit(s) were dropped";
                    var choice = await Dialogs.ChooseAsync(Owner, "Commits were dropped",
                        $"The rebase finished, but these commits are no longer on your branch:\n\n{list}\n\n" +
                        "Usually this means a conflict was resolved by keeping only the other branch's version, " +
                        "so the commit had no changes left and git dropped it.\n\n" +
                        "You can undo the whole rebase and try again, or keep the result (the commits stay reachable in the Reflog).",
                        "Undo the rebase", "Keep the result");
                    if (choice == 0 && r.OriginalHead != null)
                        await RunAsync("Undo rebase", repo => repo.ResetAsync(r.OriginalHead, ResetMode.Keep));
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
                if (Owner != null && !string.IsNullOrWhiteSpace(r.Output))
                    await Dialogs.ShowMessageAsync(Owner, "Rebase paused", r.Output, isError: true);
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
        await RunRebaseAsync("Interactive rebase", r => r.StartInteractiveRebaseAsync(finalPlan, options));
    }

    /// <summary>Interactive rebase starting at (and including) the selected commit.</summary>
    [RelayCommand]
    private async Task InteractiveRebaseFromAsync(CommitRowViewModel? c)
    {
        if (c == null || Repo == null) return;
        if (!await EnsureOnCurrentBranchAsync(c)) return;
        var baseRev = c.Commit.IsRoot ? null : c.Commit.Parents[0];
        await OpenRebaseDialogAsync(baseRev, $"Interactive rebase: commits from {c.ShortSha} to HEAD");
    }

    /// <summary>
    /// History edits only work on the checked-out branch. If the commit is elsewhere, offer to switch
    /// to a branch that contains it (or to the worktree where that branch is checked out).
    /// </summary>
    private async Task<bool> EnsureOnCurrentBranchAsync(CommitRowViewModel c)
    {
        if (Repo == null || Owner == null) return false;
        var head = await Repo.ResolveAsync("HEAD");
        if (head != null && await Repo.IsAncestorAsync(c.Commit.Sha, head)) return true;

        var branches = await Repo.GetBranchesContainingAsync(c.Commit.Sha);
        var current = await Repo.GetCurrentBranchAsync() ?? "detached HEAD";
        if (branches.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Owner, "Not on the current branch",
                $"{c.ShortSha} \"{c.Subject}\" is not part of '{current}', and no local branch contains it.\nCreate a branch at it first (right-click → New branch here).");
            return false;
        }
        // Prefer the branch whose tip is closest to the commit.
        var rows = Commits.ToList();
        var target = LocalBranches.Where(b => branches.Contains(b.Name))
                         // The branch reaching furthest (its tip newest in the graph): stacked branches
                         // below it are carried along by --update-refs.
                         .OrderBy(b => rows.FindIndex(x => x.Commit.Sha == b.Ref.Sha) is var i && i >= 0 ? i : int.MaxValue)
                         .FirstOrDefault()
                     ?? LocalBranches.FirstOrDefault(b => b.Name == branches[0]);
        if (target == null) return false;
        var where = target.Ref.IsCheckedOutElsewhere ? $"switch to the worktree where '{target.Name}' is checked out" : $"check out '{target.Name}'";
        if (!await Dialogs.ConfirmAsync(Owner, "Not on the current branch",
                $"{c.ShortSha} \"{c.Subject}\" is not part of '{current}'.\nHistory can only be rewritten on the checked-out branch.\n\n{char.ToUpper(where[0]) + where[1..]} and continue?",
                "Switch and continue")) return false;
        if (target.Ref.IsCheckedOutElsewhere)
        {
            await OpenRepositoryAsync(target.Ref.WorktreePath!);
            StatusText = $"Switched to worktree of '{target.Name}'. Right-click the commit again to continue.";
            return false; // rows belong to the previous repository; let the user pick again
        }
        if (!await RunAsync($"Checkout {target.Name}", r => r.CheckoutAsync(target.Name))) return false;
        return true;
    }

    /// <summary>Interactive rebase of the current branch onto a branch/commit.</summary>
    [RelayCommand]
    private Task InteractiveRebaseOntoAsync(object? target)
    {
        var rev = RevOf(target);
        return rev == null ? Task.CompletedTask : OpenRebaseDialogAsync(rev, $"Interactive rebase of current branch onto {LabelOf(target)}");
    }

    [RelayCommand]
    private async Task RebaseOntoAsync(object? target)
    {
        var rev = RevOf(target);
        if (rev == null || Owner == null) return;
        var merges = new Dialogs.Field { Label = "Preserve merge commits (--rebase-merges)", IsCheckbox = true };
        var refs = new Dialogs.Field { Label = "Move stacked branches too (--update-refs)", IsCheckbox = true, Checked = _settings.RebaseUpdateRefs };
        var stash = new Dialogs.Field { Label = "Autostash local changes", IsCheckbox = true, Checked = _settings.RebaseAutostash };
        if (!await Dialogs.FormAsync(Owner, "Rebase", $"Replay the current branch ({HeadText}) on top of '{LabelOf(target)}'.",
                new[] { merges, refs, stash }, "Rebase")) return;
        var opts = new RebaseOptions { RebaseMerges = merges.Checked, UpdateRefs = refs.Checked, Autostash = stash.Checked };
        await RunRebaseAsync("Rebase", r => r.RebaseAsync(rev, null, opts));
    }

    /// <summary>Toolbar "Rebase…": choose upstream and mode.</summary>
    [RelayCommand]
    private async Task RebaseDialogAsync()
    {
        if (Repo == null || Owner == null) return;
        var candidates = LocalBranches.Where(b => !b.Ref.IsHead).Select(b => b.Name)
            .Concat(RemoteBranches.Select(b => b.Name)).ToList();
        var head = LocalBranches.FirstOrDefault(b => b.Ref.IsHead);
        var defaultTarget = head?.Ref.Upstream ?? candidates.FirstOrDefault(c => c is "main" or "master" or "origin/main" or "origin/master") ?? candidates.FirstOrDefault() ?? "";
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
    private async Task RewordAsync(CommitRowViewModel? c)
    {
        if (c == null || Repo == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(c)) return;
        var current = await Repo.GetCommitMessageAsync(c.Commit.Sha);
        var msg = await Dialogs.PromptAsync(Owner, "Reword commit", $"New message for {c.ShortSha}:", current, multiline: true, okText: "Reword");
        if (msg == null || msg.Trim() == current.Trim()) return;
        if (string.IsNullOrWhiteSpace(msg)) { await Dialogs.ShowMessageAsync(Owner, "Reword", "The message cannot be empty."); return; }
        await RunRebaseAsync("Reword", r => r.RewordCommitAsync(c.Commit.Sha, msg, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task SquashIntoParentAsync(CommitRowViewModel? c)
    {
        if (c == null || Repo == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(c)) return;
        if (c.Commit.IsRoot || c.Commit.IsMerge) { await Dialogs.ShowMessageAsync(Owner, "Squash", "Root and merge commits cannot be squashed into a parent."); return; }
        var parentMsg = await Repo.GetCommitMessageAsync(c.Commit.Parents[0]);
        var ownMsg = await Repo.GetCommitMessageAsync(c.Commit.Sha);
        var msg = await Dialogs.PromptAsync(Owner, "Squash into parent", "Message of the combined commit:", parentMsg + "\n\n" + ownMsg, multiline: true, okText: "Squash");
        if (msg == null) return;
        await RunRebaseAsync("Squash", r => r.SquashIntoParentAsync(c.Commit.Sha, fixup: false, msg, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task FixupIntoParentAsync(CommitRowViewModel? c)
    {
        if (c == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(c)) return;
        if (c.Commit.IsRoot || c.Commit.IsMerge) { await Dialogs.ShowMessageAsync(Owner, "Fixup", "Root and merge commits cannot be folded into a parent."); return; }
        await RunRebaseAsync("Fixup", r => r.SquashIntoParentAsync(c.Commit.Sha, fixup: true, null, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task DropCommitAsync(CommitRowViewModel? c)
    {
        if (c == null || Owner == null) return;
        if (!await EnsureOnCurrentBranchAsync(c)) return;
        if (!await Dialogs.ConfirmAsync(Owner, "Drop commit", $"Remove {c.ShortSha} \"{c.Subject}\" from the history of the current branch?", "Drop", true)) return;
        await RunRebaseAsync("Drop commit", r => r.DropCommitAsync(c.Commit.Sha, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task MoveCommitUpAsync(CommitRowViewModel? c)
    {
        if (c == null || !await EnsureOnCurrentBranchAsync(c)) return;
        await RunRebaseAsync("Move commit up", r => r.MoveCommitAsync(c.Commit.Sha, later: true, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task MoveCommitDownAsync(CommitRowViewModel? c)
    {
        if (c == null || !await EnsureOnCurrentBranchAsync(c)) return;
        await RunRebaseAsync("Move commit down", r => r.MoveCommitAsync(c.Commit.Sha, later: false, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task EditCommitAsync(CommitRowViewModel? c)
    {
        if (c == null || !await EnsureOnCurrentBranchAsync(c)) return;
        await RunRebaseAsync("Edit commit", r => r.EditCommitAsync(c.Commit.Sha, DefaultRebaseOptions()));
    }

    [RelayCommand]
    private async Task FixupCommitForAsync(CommitRowViewModel? c)
    {
        if (c == null || Owner == null || Repo == null) return;
        if (StagedFiles.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Owner, "Create fixup! commit", "Stage the changes that belong to this commit first.");
            return;
        }
        if (!await RunAsync("Create fixup! commit", r => r.CommitFixupAsync(c.Commit.Sha))) return;
        if (await Dialogs.ConfirmAsync(Owner, "Autosquash", $"Fold the fixup into {c.ShortSha} now (rebase --autosquash)?", "Autosquash"))
        {
            var baseRev = c.Commit.IsRoot ? null : c.Commit.Parents[0];
            if (baseRev == null) { await Dialogs.ShowMessageAsync(Owner, "Autosquash", "Use the interactive rebase dialog for the root commit."); return; }
            await RunRebaseAsync("Autosquash", r => r.AutosquashAsync(baseRev, DefaultRebaseOptions()));
        }
    }

    /// <summary>Squashes all selected (contiguous) commits into the oldest of them.</summary>
    [RelayCommand]
    private async Task SquashSelectedAsync()
    {
        if (Repo == null || Owner == null) return;
        var sel = SelectedCommits.OrderBy(c => Commits.IndexOf(c)).ToList(); // newest first
        if (sel.Count < 2) { await Dialogs.ShowMessageAsync(Owner, "Squash commits", "Select two or more consecutive commits (Ctrl/Shift+click)."); return; }
        var oldest = sel[^1];
        await OpenRebaseDialogAsync(oldest.Commit.IsRoot ? null : oldest.Commit.Parents[0], $"Squash {sel.Count} commits", vm =>
        {
            var shas = sel.Select(s => s.Commit.Sha).ToHashSet();
            var items = vm.Items.Where(i => shas.Contains(i.Sha)).ToList();
            foreach (var i in items.Skip(1)) i.Action = RebaseAction.Squash;
            vm.Selected = items.FirstOrDefault();
        });
    }

    [RelayCommand]
    private async Task UndoCommitAsync(CommitRowViewModel? c)
    {
        if (Repo == null || Owner == null) return;
        var headRow = Commits.FirstOrDefault(x => x.IsHead);
        if (headRow == null || headRow.Commit.IsRoot) { await Dialogs.ShowMessageAsync(Owner, "Undo commit", "There is no parent commit to go back to."); return; }
        if (c != null && c != headRow) { await Dialogs.ShowMessageAsync(Owner, "Undo commit", "Only the HEAD commit can be undone this way. Use Reset for older commits."); return; }
        if (!await Dialogs.ConfirmAsync(Owner, "Undo commit", $"Undo \"{headRow.Subject}\" and keep its changes in the working tree?", "Undo commit")) return;
        await RunAsync("Undo commit", r => r.ResetAsync("HEAD~1", ResetMode.Mixed));
    }

    // ---- worktrees ---------------------------------------------------------------------------------

    [RelayCommand]
    private Task AddWorktreeAsync() => AddWorktreeForAsync(null);

    [RelayCommand]
    private Task AddWorktreeFromBranchAsync(BranchItemViewModel? b) => AddWorktreeForAsync(b);

    [RelayCommand]
    private Task AddWorktreeFromCommitAsync(CommitRowViewModel? c) => AddWorktreeForAsync(c);

    private async Task AddWorktreeForAsync(object? source)
    {
        if (Repo == null || Owner == null) return;
        var vm = new WorktreeAddViewModel(Repo,
            LocalBranches.Select(b => b.Ref).ToList(),
            RemoteBranches.Select(b => b.Ref).ToList(),
            source switch
            {
                BranchItemViewModel b => b.Ref,
                _ => null,
            },
            source is CommitRowViewModel c ? c.Commit.Sha : null);
        var dialog = new WorktreeAddDialog { DataContext = vm };
        if (!await dialog.ShowDialog<bool>(Owner)) return;
        var options = vm.BuildOptions();
        if (!await RunAsync("Add worktree", r => r.AddWorktreeAsync(options))) return;
        if (vm.OpenAfterCreate) await OpenRepositoryAsync(options.Path);
    }

    [RelayCommand]
    private async Task SwitchWorktreeAsync(WorktreeItemViewModel? w)
    {
        if (w == null || w.Info.IsCurrent) return;
        if (w.Info.IsBare || !Directory.Exists(w.Info.Path))
        {
            if (Owner != null) await Dialogs.ShowMessageAsync(Owner, "Worktree", "This worktree folder does not exist (or is bare). Use Prune to clean it up.");
            return;
        }
        await OpenRepositoryAsync(w.Info.Path);
    }

    [RelayCommand]
    private void OpenWorktreeFolder(WorktreeItemViewModel? w) => OpenFolder(w?.Info.Path);

    [RelayCommand]
    private void OpenWorktreeTerminal(WorktreeItemViewModel? w) => OpenTerminal(w?.Info.Path);

    [RelayCommand]
    private async Task RemoveWorktreeAsync(WorktreeItemViewModel? w)
    {
        if (w == null || Repo == null || Owner == null) return;
        if (w.Info.IsMain) { await Dialogs.ShowMessageAsync(Owner, "Remove worktree", "The main worktree cannot be removed."); return; }
        if (w.Info.IsCurrent) { await Dialogs.ShowMessageAsync(Owner, "Remove worktree", "Switch to another worktree before removing this one."); return; }
        var dirty = w.Status is { IsClean: false };
        var msg = $"Remove worktree\n{w.Info.Path}\n({w.Head})?\n\nThe folder is deleted; the branch is kept.";
        if (dirty) msg += "\n\nWARNING: it has uncommitted changes, which will be lost.";
        if (w.Info.IsLocked) msg += "\n\nIt is locked" + (string.IsNullOrEmpty(w.Info.LockReason) ? "." : $": {w.Info.LockReason}");
        if (!await Dialogs.ConfirmAsync(Owner, "Remove worktree", msg, dirty || w.Info.IsLocked ? "Force remove" : "Remove", true)) return;
        await RunAsync("Remove worktree", r => r.RemoveWorktreeAsync(w.Info.Path, force: dirty || w.Info.IsLocked, forceLocked: w.Info.IsLocked));
    }

    [RelayCommand]
    private async Task LockWorktreeAsync(WorktreeItemViewModel? w)
    {
        if (w == null || Owner == null) return;
        if (w.Info.IsLocked) { await RunAsync("Unlock worktree", r => r.UnlockWorktreeAsync(w.Info.Path)); return; }
        var reason = await Dialogs.PromptAsync(Owner, "Lock worktree", "Reason (optional) — locked worktrees are never pruned, e.g. on removable drives:");
        if (reason == null) return;
        await RunAsync("Lock worktree", r => r.LockWorktreeAsync(w.Info.Path, reason));
    }

    [RelayCommand]
    private async Task MoveWorktreeAsync(WorktreeItemViewModel? w)
    {
        if (w == null || Owner == null) return;
        if (w.Info.IsMain) { await Dialogs.ShowMessageAsync(Owner, "Move worktree", "The main worktree cannot be moved with git worktree move."); return; }
        var target = await Dialogs.PromptAsync(Owner, "Move worktree", "New folder path:", w.Info.Path);
        if (string.IsNullOrWhiteSpace(target) || target == w.Info.Path) return;
        var wasCurrent = w.Info.IsCurrent;
        if (wasCurrent) { await Dialogs.ShowMessageAsync(Owner, "Move worktree", "Switch to another worktree before moving this one."); return; }
        await RunAsync("Move worktree", r => r.MoveWorktreeAsync(w.Info.Path, target.Trim()));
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
        await RunAsync("Prune worktrees", r => r.PruneWorktreesAsync(dryRun: false));
    }

    [RelayCommand]
    private Task RepairWorktreesAsync() => RunAsync("Repair worktrees", r => r.RepairWorktreesAsync());
}
