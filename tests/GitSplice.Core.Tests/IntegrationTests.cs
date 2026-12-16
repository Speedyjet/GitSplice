using GitSplice.Core.Parsing;

namespace GitSplice.Core.Tests;

public static class WorkingTreeTests
{
    [Test]
    public static async Task Status_Stage_Unstage_Commit()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("a.txt", "1\n", "init");
        t.Write("a.txt", "1\n2\n");
        t.Write("dir/new file.txt", "hello\n");

        var st = await t.Repo.GetStatusAsync();
        Assert.Equal("main", st.BranchHead);
        Assert.Equal(2, st.Unstaged.Count());

        await t.Repo.StageAsync(new[] { "a.txt", "dir/new file.txt" });
        st = await t.Repo.GetStatusAsync();
        Assert.Equal(2, st.Staged.Count());
        Assert.Equal(0, st.Unstaged.Count());

        await t.Repo.UnstageAsync(new[] { "dir/new file.txt" });
        st = await t.Repo.GetStatusAsync();
        Assert.Equal(1, st.Staged.Count());
        Assert.True(st.Files.Single(f => f.Path == "dir/new file.txt").IsUntracked);

        await t.Repo.CommitAsync("second\n\nbody");
        Assert.Equal("second", (await t.Subjects())[0]);
        Assert.Equal("second\n\nbody", await t.Repo.GetCommitMessageAsync("HEAD"));
    }

    [Test]
    public static async Task StageLines_OnlySelectedChangeIsStaged()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("f.txt", "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n", "init");
        t.Write("f.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\n");
        var file = (await t.Repo.GetStatusAsync()).Files.Single();
        var diff = (await t.Repo.GetWorkingDiffAsync(file, staged: false, context: 1))!;
        Assert.Equal(2, diff.Hunks.Count);

        await t.Repo.StageLinesAsync(file, diff, PatchBuilder.SelectHunk(diff, 1));
        var staged = await t.Git("diff", "--cached");
        Assert.Contains("+EIGHT", staged);
        Assert.False(staged.Contains("+TWO"));
        var unstaged = await t.Git("diff");
        Assert.Contains("+TWO", unstaged);

        // Now unstage it again line-wise.
        file = (await t.Repo.GetStatusAsync()).Files.Single();
        var sdiff = (await t.Repo.GetWorkingDiffAsync(file, staged: true))!;
        var sel = sdiff.AllLines.Where(l => l.IsChange).Select(l => (l.HunkIndex, l.LineIndex)).ToHashSet();
        await t.Repo.UnstageLinesAsync(sdiff, sel);
        Assert.Equal("", await t.Git("diff", "--cached"));
    }

    [Test]
    public static async Task StageLines_PairedReplacementKeepsPosition()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("e.cs", "physics\nfix\nfriction = 0.82;\ngrip = 1.1;\n", "init");
        t.Write("e.cs", "physics\nfix\nfriction = 0.85;\ngrip = 1.25;\ndrift = true;\n");
        var file = (await t.Repo.GetStatusAsync()).Files.Single();
        var diff = (await t.Repo.GetWorkingDiffAsync(file, false))!;
        var lines = diff.Hunks[0].Lines;
        // select only the friction replacement (first removed + first added line)
        var rem = lines.First(l => l.Kind == DiffLineKind.Removed);
        var add = lines.First(l => l.Kind == DiffLineKind.Added);
        await t.Repo.StageLinesAsync(file, diff, new HashSet<(int, int)> { (0, rem.LineIndex), (0, add.LineIndex) });
        Assert.Equal("physics\nfix\nfriction = 0.85;\ngrip = 1.1;", await t.Git("show", ":e.cs"));

        // now only the grip replacement from the remaining diff
        file = (await t.Repo.GetStatusAsync()).Files.Single();
        diff = (await t.Repo.GetWorkingDiffAsync(file, false))!;
        lines = diff.Hunks[0].Lines;
        rem = lines.First(l => l.Kind == DiffLineKind.Removed);
        add = lines.First(l => l.Kind == DiffLineKind.Added);
        await t.Repo.StageLinesAsync(file, diff, new HashSet<(int, int)> { (0, rem.LineIndex), (0, add.LineIndex) });
        Assert.Equal("physics\nfix\nfriction = 0.85;\ngrip = 1.25;", await t.Git("show", ":e.cs"));

        // unstage just the friction change again
        file = (await t.Repo.GetStatusAsync()).Files.Single();
        var sdiff = (await t.Repo.GetWorkingDiffAsync(file, true))!;
        lines = sdiff.Hunks[0].Lines;
        rem = lines.First(l => l.Kind == DiffLineKind.Removed);
        add = lines.First(l => l.Kind == DiffLineKind.Added);
        await t.Repo.UnstageLinesAsync(sdiff, new HashSet<(int, int)> { (0, rem.LineIndex), (0, add.LineIndex) });
        Assert.Equal("physics\nfix\nfriction = 0.82;\ngrip = 1.25;", await t.Git("show", ":e.cs"));
    }

    [Test]
    public static async Task StageLines_PartOfUntrackedFile()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("a.txt", "a\n", "init");
        t.Write("n.txt", "l1\nl2\nl3\n");
        var file = (await t.Repo.GetStatusAsync()).Files.Single(f => f.Path == "n.txt");
        var diff = (await t.Repo.GetWorkingDiffAsync(file, false))!;
        var first = diff.AllLines.First(l => l.IsChange);
        await t.Repo.StageLinesAsync(file, diff, new HashSet<(int, int)> { (first.HunkIndex, first.LineIndex) });
        Assert.Equal("l1\n", await t.Git("show", ":n.txt") + "\n");
    }

    [Test]
    public static async Task DiscardLines_RevertsOnlySelection()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("f.txt", "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n", "init");
        t.Write("f.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\n");
        var file = (await t.Repo.GetStatusAsync()).Files.Single();
        var diff = (await t.Repo.GetWorkingDiffAsync(file, false, 1))!;
        await t.Repo.DiscardLinesAsync(diff, PatchBuilder.SelectHunk(diff, 0));
        Assert.Equal("one\ntwo\nthree\nfour\nfive\nsix\nseven\nEIGHT\n", t.Read("f.txt"));
    }

    [Test]
    public static async Task Discard_RestoresAndDeletesUntracked()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("a.txt", "a\n", "init");
        t.Write("a.txt", "changed\n");
        t.Write("u.txt", "u\n");
        t.Write("added.txt", "x\n");
        await t.Git("add", "added.txt");
        var st = await t.Repo.GetStatusAsync();
        await t.Repo.DiscardAsync(st.Files.ToList());
        Assert.Equal("a\n", t.Read("a.txt"));
        Assert.False(File.Exists(Path.Combine(t.Dir, "u.txt")));
        Assert.False(File.Exists(Path.Combine(t.Dir, "added.txt")));
        Assert.Equal(0, (await t.Repo.GetStatusAsync()).Files.Count);
    }

    [Test]
    public static async Task Log_Refs_And_Details()
    {
        using var t = await TempRepo.CreateAsync();
        var c1 = await t.CommitFile("a.txt", "a\n", "first");
        await t.Repo.CreateBranchAsync("feature", "HEAD", checkout: true);
        await t.CommitFile("b.txt", "b\n", "on feature");
        await t.Repo.CheckoutAsync("main");
        await t.CommitFile("c.txt", "c\n", "on main");
        await t.Repo.CreateTagAsync("v1", "HEAD", "release 1");

        var log = await t.Repo.GetLogAsync();
        Assert.Equal(3, log.Count);
        var rows = GraphLayout.Compute(log);
        Assert.Equal(3, rows.Count);

        var refs = await t.Repo.GetRefsAsync();
        Assert.True(refs.Single(r => r.Name == "main").IsHead);
        Assert.Equal(RefKind.Tag, refs.Single(r => r.Name == "v1").Kind);
        Assert.Equal(refs.Single(r => r.Name == "main").Sha, refs.Single(r => r.Name == "v1").Sha, "annotated tag is peeled");

        var details = await t.Repo.GetCommitDetailsAsync(c1);
        Assert.Equal("first", details.Message);
        Assert.Equal(1, details.Files.Count);
        Assert.Equal(ChangeKind.Added, details.Files[0].Kind);
        var fd = await t.Repo.GetCommitFileDiffAsync(c1, details.Files[0], details.Parents);
        Assert.NotNull(fd);
        Assert.Equal(DiffLineKind.Added, fd!.AllLines.First().Kind);
    }

    [Test]
    public static async Task Identity_RepositoryScope()
    {
        using var t = await TempRepo.CreateAsync();
        await t.Repo.SetIdentityAsync("Oleh K", "oleh@k.dev", thisRepositoryOnly: true);
        var (name, email, local) = await t.Repo.GetIdentityAsync();
        Assert.Equal("Oleh K", name);
        Assert.Equal("oleh@k.dev", email);
        Assert.True(local);
        await t.CommitFile("a.txt", "a", "by new identity");
        Assert.Equal("Oleh K <oleh@k.dev>", await t.Git("log", "-1", "--format=%an <%ae>"));
    }

    [Test]
    public static async Task Stash_PushAndPop()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("a.txt", "a\n", "init");
        t.Write("a.txt", "b\n");
        await t.Repo.StashPushAsync("wip", includeUntracked: true, keepIndex: false);
        Assert.Equal("a\n", t.Read("a.txt"));
        var stashes = await t.Repo.GetStashesAsync();
        Assert.Equal(1, stashes.Count);
        Assert.Contains("wip", stashes[0].Message);
        Assert.True(await t.Repo.StashApplyAsync(stashes[0].Name, pop: true));
        Assert.Equal("b\n", t.Read("a.txt"));
        Assert.Equal(0, (await t.Repo.GetStashesAsync()).Count);
    }

    [Test]
    public static async Task Merge_Conflict_ResolveWithParser()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("f.txt", "x\nmiddle\ny\n", "base");
        await t.Repo.CreateBranchAsync("other", "HEAD", checkout: true);
        await t.CommitFile("f.txt", "x\nTHEIRS\ny\n", "theirs");
        await t.Repo.CheckoutAsync("main");
        await t.CommitFile("f.txt", "x\nOURS\ny\n", "ours");

        var ok = await t.Repo.MergeAsync("other");
        Assert.False(ok);
        Assert.Equal(RepositoryOperation.Merging, t.Repo.GetOperationState().Operation);
        var conflict = (await t.Repo.GetStatusAsync()).Conflicts.Single();
        var versions = await t.Repo.GetConflictVersionsAsync(conflict.Path);
        Assert.Equal("x\nOURS\ny\n", versions.Ours);
        Assert.Equal("x\nTHEIRS\ny\n", versions.Theirs);

        var segs = ConflictParser.Parse(versions.WorkingCopy!);
        foreach (var b in segs.OfType<ConflictBlock>()) b.Choice = ConflictChoice.OursThenTheirs;
        await t.Repo.SaveResolutionAsync(conflict.Path, ConflictParser.Compose(segs));
        Assert.True(await t.Repo.ContinueOperationAsync());
        Assert.Equal(RepositoryOperation.None, t.Repo.GetOperationState().Operation);
        Assert.Equal("x\nOURS\nTHEIRS\ny\n", t.Read("f.txt"));
    }
}

public static class WorktreeTests
{
    [Test]
    public static async Task Worktree_Add_List_Status_Lock_Remove()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("a.txt", "a\n", "init");
        var path = t.Repo.SuggestWorktreePath("feat/x");
        Assert.True(path.EndsWith(Path.Combine("repo.worktrees", "feat-x")), path);

        await t.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, NewBranch = "feat/x", CommitIsh = "main" });
        var list = await t.Repo.GetWorktreesAsync();
        Assert.Equal(2, list.Count);
        Assert.True(list[0].IsMain && list[0].IsCurrent);
        var wt = list[1];
        Assert.Equal("feat/x", wt.Branch);

        // Branch is reported as checked out in the other worktree.
        var refs = await t.Repo.GetRefsAsync();
        Assert.True(refs.Single(r => r.Name == "feat/x").IsCheckedOutElsewhere);

        File.WriteAllText(Path.Combine(path, "a.txt"), "dirty\n");
        File.WriteAllText(Path.Combine(path, "new.txt"), "n\n");
        var st = await t.Repo.GetWorktreeStatusAsync(wt);
        Assert.Equal(1, st.Unstaged);
        Assert.Equal(1, st.Untracked);

        // Opening the linked worktree as a repository works and shares the common dir.
        var linked = await t.Repo.OpenWorktreeAsync(path);
        Assert.True(linked.IsLinkedWorktree);
        Assert.True(PathUtil.Same(linked.CommonDir, t.Repo.CommonDir));
        Assert.True((await linked.GetWorktreesAsync()).Single(w => w.IsCurrent).Branch == "feat/x");

        await t.Repo.LockWorktreeAsync(path, "testing");
        Assert.True((await t.Repo.GetWorktreesAsync())[1].IsLocked);
        await t.Repo.UnlockWorktreeAsync(path);

        await Assert.ThrowsAsync<GitException>(() => t.Repo.RemoveWorktreeAsync(path, force: false));
        await t.Repo.RemoveWorktreeAsync(path, force: true);
        Assert.Equal(1, (await t.Repo.GetWorktreesAsync()).Count);
    }

    [Test]
    public static async Task Worktree_DetachedAndPrune()
    {
        using var t = await TempRepo.CreateAsync();
        var c1 = await t.CommitFile("a.txt", "a\n", "init");
        var path = Path.Combine(t.Root, "detached-wt");
        await t.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, CommitIsh = c1, Detach = true });
        var wt = (await t.Repo.GetWorktreesAsync())[1];
        Assert.True(wt.IsDetached);
        Assert.Equal(c1, wt.HeadSha);

        Directory.Delete(path, true);
        var dry = await t.Repo.PruneWorktreesAsync(dryRun: true);
        Assert.True(dry.Length > 0, "dry run should report the missing worktree");
        await t.Repo.PruneWorktreesAsync(dryRun: false);
        Assert.Equal(1, (await t.Repo.GetWorktreesAsync()).Count);
    }

    [Test]
    public static async Task Log_IncludesDetachedHeadsOfOtherWorktrees()
    {
        using var t = await TempRepo.CreateAsync();
        var c1 = await t.CommitFile("a.txt", "a\n", "init");
        var path = Path.Combine(t.Root, "wt2");
        await t.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, CommitIsh = c1, Detach = true });
        var linked = await t.Repo.OpenWorktreeAsync(path);
        File.WriteAllText(Path.Combine(path, "x.txt"), "x");
        await linked.StageAllAsync();
        await linked.CommitAsync("only in detached worktree");
        var log = await t.Repo.GetLogAsync();
        Assert.True(log.Any(c => c.Subject == "only in detached worktree"));
    }
}

public static class RebaseTests
{
    private static async Task<(TempRepo t, List<string> shas)> FiveCommits()
    {
        var t = await TempRepo.CreateAsync();
        var shas = new List<string>();
        for (int i = 1; i <= 5; i++) shas.Add(await t.CommitFile($"f{i}.txt", $"{i}\n", $"c{i}"));
        return (t, shas);
    }

    [Test]
    public static async Task Interactive_FullPlan()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var plan = await t.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        Assert.SequenceEqual(new[] { "c2", "c3", "c4", "c5" }, plan.Items.Select(i => i.Subject));
        plan.Items[0].Action = RebaseAction.Reword; plan.Items[0].NewMessage = "c2 reworded\n\nwith body";
        plan.Items[1].Action = RebaseAction.Drop;
        plan.Items[3].Action = RebaseAction.Fixup;        // c5 into c4
        (plan.Items[2], plan.Items[0]) = (plan.Items[0], plan.Items[2]); // c4 first, then c3(drop), c2
        // order is now: c4, c3(drop), c2(reword), c5(fixup -> into c2)
        var result = await t.Repo.StartInteractiveRebaseAsync(plan);
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c2 reworded", "c4", "c1" }, await t.Subjects());
        Assert.Equal("c2 reworded\n\nwith body", await t.Repo.GetCommitMessageAsync("HEAD"));
        Assert.False(File.Exists(Path.Combine(t.Dir, "f3.txt")));
        Assert.True(File.Exists(Path.Combine(t.Dir, "f5.txt")));
        Assert.Equal("main", await t.Repo.GetCurrentBranchAsync());
    }

    [Test]
    public static async Task Squash_WithCustomMessage()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var r = await t.Repo.SquashIntoParentAsync(shas[2], fixup: false, combinedMessage: "c2+c3");
        Assert.True(r.IsComplete, r.Output);
        Assert.SequenceEqual(new[] { "c5", "c4", "c2+c3", "c1" }, await t.Subjects());
    }

    [Test]
    public static async Task QuickActions_Reword_Drop_Move()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        Assert.True((await t.Repo.RewordCommitAsync(shas[4], "c5 head")).IsComplete); // HEAD: amend path
        Assert.True((await t.Repo.RewordCommitAsync(shas[1], "c2 new")).IsComplete);
        Assert.SequenceEqual(new[] { "c5 head", "c4", "c3", "c2 new", "c1" }, await t.Subjects());

        var c3 = await t.Git("rev-parse", "HEAD~2");
        Assert.True((await t.Repo.DropCommitAsync(c3)).IsComplete);
        Assert.SequenceEqual(new[] { "c5 head", "c4", "c2 new", "c1" }, await t.Subjects());

        var c2 = await t.Git("rev-parse", "HEAD~2");
        Assert.True((await t.Repo.MoveCommitAsync(c2, later: true)).IsComplete);
        Assert.SequenceEqual(new[] { "c5 head", "c2 new", "c4", "c1" }, await t.Subjects());
    }

    [Test]
    public static async Task Edit_StopsAndContinues()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var r = await t.Repo.EditCommitAsync(shas[2]);
        Assert.Equal(RebaseOutcome.StoppedForEdit, r.Outcome);
        var st = t.Repo.GetOperationState();
        Assert.Equal(RepositoryOperation.Rebasing, st.Operation);
        Assert.True(st.IsInteractiveRebase);
        Assert.Equal(2, st.TodoLines.Count);

        // amend the stopped commit with an extra file
        t.Write("extra.txt", "e\n");
        await t.Repo.StageAllAsync();
        await t.Repo.CommitAsync("c3 amended", new Repository.CommitOptions { Amend = true });
        Assert.True(await t.Repo.RebaseContinueAsync());
        Assert.SequenceEqual(new[] { "c5", "c4", "c3 amended", "c2", "c1" }, await t.Subjects());
        Assert.Equal("c3 amended", (await t.Git("log", "--format=%s", "-1", "--", "extra.txt")));
    }

    [Test]
    public static async Task EditTodo_WhileStopped()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var r = await t.Repo.EditCommitAsync(shas[1]);
        Assert.Equal(RebaseOutcome.StoppedForEdit, r.Outcome);
        var todo = t.Repo.GetRemainingTodo();
        Assert.SequenceEqual(new[] { "c3", "c4", "c5" }, todo.Select(i => i.Subject));
        todo[1].Action = RebaseAction.Drop;
        t.Repo.SetRemainingTodo(todo);
        Assert.True(await t.Repo.RebaseContinueAsync());
        Assert.SequenceEqual(new[] { "c5", "c3", "c2", "c1" }, await t.Subjects());
    }

    [Test]
    public static async Task Conflict_StopResolveContinue()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("f.txt", "base\n", "base");
        await t.Repo.CreateBranchAsync("topic", "HEAD", checkout: true);
        await t.CommitFile("f.txt", "topic\n", "topic change");
        await t.CommitFile("g.txt", "g\n", "topic second");
        await t.Repo.CheckoutAsync("main");
        await t.CommitFile("f.txt", "main\n", "main change");
        await t.Repo.CheckoutAsync("topic");

        var r = await t.Repo.RebaseAsync("main");
        Assert.Equal(RebaseOutcome.StoppedConflicts, r.Outcome);
        var conflict = (await t.Repo.GetStatusAsync()).Conflicts.Single();
        var (ours, theirs) = await t.Repo.GetConflictSideLabelsAsync();
        Assert.Contains("main — the branch you rebase onto", ours);
        Assert.Contains("your commit \"topic change\"", theirs);

        await t.Repo.ResolveWithSideAsync(conflict, ours: false); // keep the topic version
        Assert.True(await t.Repo.ContinueOperationAsync());
        Assert.SequenceEqual(new[] { "topic second", "topic change", "main change", "base" }, await t.Subjects());
        Assert.Equal("topic\n", t.Read("f.txt"));
    }

    [Test]
    public static async Task ResolvingWithBaseOnly_ReportsDroppedCommit()
    {
        using var t = await TempRepo.CreateAsync();
        await t.CommitFile("f.txt", "base\n", "base");
        await t.Repo.CreateBranchAsync("topic", "HEAD", checkout: true);
        var lost = await t.CommitFile("f.txt", "topic\n", "Sticky tyres");
        await t.CommitFile("g.txt", "g\n", "topic second");
        await t.Repo.CheckoutAsync("main");
        await t.CommitFile("f.txt", "main\n", "main change");
        await t.Repo.CheckoutAsync("topic");
        var before = await t.Git("rev-parse", "HEAD");

        var r = await t.Repo.RebaseAsync("main");
        Assert.Equal(RebaseOutcome.StoppedConflicts, r.Outcome);
        var conflict = (await t.Repo.GetStatusAsync()).Conflicts.Single();
        await t.Repo.ResolveWithSideAsync(conflict, ours: true); // keep main's version -> commit becomes empty
        var done = await t.Repo.RebaseContinueWithResultAsync();
        Assert.True(done.IsComplete);
        Assert.Equal(1, done.UnexpectedlyDropped.Count);
        Assert.Equal(lost, done.UnexpectedlyDropped[0].Sha);
        Assert.Equal("Sticky tyres", done.UnexpectedlyDropped[0].Subject);
        Assert.Equal(before, done.OriginalHead);
    }

    [Test]
    public static async Task NormalAndIntentionalRebases_ReportNothingDropped()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var plan = await t.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        plan.Items[0].Action = RebaseAction.Drop;
        plan.Items[1].Action = RebaseAction.Reword; plan.Items[1].NewMessage = "renamed";
        plan.Items[3].Action = RebaseAction.Fixup;
        var r = await t.Repo.StartInteractiveRebaseAsync(plan);
        Assert.True(r.IsComplete);
        Assert.Equal(0, r.UnexpectedlyDropped.Count);

        // skipping a conflicting commit on purpose is not "unexpected" either
        await t.Repo.CreateBranchAsync("other", shas[0], checkout: true);
        await t.CommitFile("f4.txt", "other\n", "other side");
        await t.Repo.CheckoutAsync("main");
        var rr = await t.Repo.RebaseAsync("other");
        Assert.Equal(RebaseOutcome.StoppedConflicts, rr.Outcome);
        var skipped = await t.Repo.RebaseSkipWithResultAsync();
        Assert.True(skipped.IsComplete, skipped.Output);
        Assert.Equal(0, skipped.UnexpectedlyDropped.Count);
    }

    [Test]
    public static async Task Abort_RestoresBranch()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var head = await t.Git("rev-parse", "HEAD");
        await t.Repo.EditCommitAsync(shas[1]);
        await t.Repo.AbortOperationAsync();
        Assert.Equal(head, await t.Git("rev-parse", "HEAD"));
        Assert.Equal(RepositoryOperation.None, t.Repo.GetOperationState().Operation);
    }

    [Test]
    public static async Task UpdateRefs_MovesStackedBranch()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        await t.Repo.CreateBranchAsync("stack-lower", shas[2], checkout: false); // points at c3
        var plan = await t.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        Assert.SequenceEqual(new[] { "stack-lower" }, plan.Items.Single(i => i.Subject == "c3").Branches);
        plan.Items.Single(i => i.Subject == "c2").Action = RebaseAction.Drop;
        var r = await t.Repo.StartInteractiveRebaseAsync(plan, new RebaseOptions { UpdateRefs = true });
        Assert.True(r.IsComplete, r.Output);
        Assert.SequenceEqual(new[] { "c3", "c1" }, await t.Subjects("stack-lower"));
    }

    [Test]
    public static async Task UpdateRefs_SkipsBranchCheckedOutInOtherWorktree()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        await t.Repo.CreateBranchAsync("busy", shas[2], checkout: false);
        await t.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = Path.Combine(t.Root, "busy-wt"), CommitIsh = "busy" });
        var plan = await t.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        plan.Items.Single(i => i.Subject == "c2").Action = RebaseAction.Drop;
        var r = await t.Repo.StartInteractiveRebaseAsync(plan, new RebaseOptions { UpdateRefs = true });
        Assert.True(r.IsComplete, r.Output);
        Assert.Equal(shas[2], await t.Git("rev-parse", "busy"), "branch in other worktree must not move");
    }

    [Test]
    public static async Task FixupCommit_Autosquash()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        t.Write("f2.txt", "2 fixed\n");
        await t.Repo.StageAllAsync();
        await t.Repo.CommitFixupAsync(shas[1]);
        Assert.Equal("fixup! c2", (await t.Subjects())[0]);
        var r = await t.Repo.AutosquashAsync(shas[0]);
        Assert.True(r.IsComplete, r.Output);
        Assert.SequenceEqual(new[] { "c5", "c4", "c3", "c2", "c1" }, await t.Subjects());
        Assert.Equal("2 fixed\n", await t.Git("show", "HEAD~3:f2.txt") + "\n");
    }

    [Test]
    public static async Task RootRebase_SquashIntoRoot()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var r = await t.Repo.SquashIntoParentAsync(shas[1], fixup: true);
        Assert.True(r.IsComplete, r.Output);
        Assert.SequenceEqual(new[] { "c5", "c4", "c3", "c1" }, await t.Subjects());
    }

    [Test]
    public static async Task Autostash_KeepsDirtyChanges()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        t.Write("f5.txt", "dirty\n");
        var r = await t.Repo.DropCommitAsync(shas[2]);
        Assert.True(r.IsComplete, r.Output);
        Assert.Equal("dirty\n", t.Read("f5.txt"));
    }

    [Test]
    public static async Task Rebase_InLinkedWorktree()
    {
        var (t, shas) = await FiveCommits();
        using var _ = t;
        var path = Path.Combine(t.Root, "wt-rebase");
        await t.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, NewBranch = "side", CommitIsh = "main" });
        var wt = await t.Repo.OpenWorktreeAsync(path);
        var r = await wt.DropCommitAsync(shas[3]);
        Assert.True(r.IsComplete, r.Output);
        Assert.SequenceEqual(new[] { "c5", "c3", "c2", "c1" }, await t.Subjects("side"));
        Assert.SequenceEqual(new[] { "c5", "c4", "c3", "c2", "c1" }, await t.Subjects("main"));
        // While a linked worktree is mid-rebase, the main worktree reports no operation of its own.
        await wt.EditCommitAsync(await t.Git("rev-parse", "side~1"));
        Assert.Equal(RepositoryOperation.Rebasing, wt.GetOperationState().Operation);
        Assert.Equal(RepositoryOperation.None, t.Repo.GetOperationState().Operation);
        var wts = await t.Repo.GetWorktreesAsync();
        var status = await t.Repo.GetWorktreeStatusAsync(wts.Single(w => !w.IsMain));
        Assert.Equal(RepositoryOperation.Rebasing, status.Operation);
        await wt.RebaseAbortAsync();
    }
}
