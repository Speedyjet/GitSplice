using GitSplice.Core.Parsing;

namespace GitSplice.Core.Tests;

public static class WorkingTreeTests
{
    [Test]
    public static async Task Status_Stage_Unstage_Commit()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "1\n", "init");
        testRepo.Write("a.txt", "1\n2\n");
        testRepo.Write("dir/new file.txt", "hello\n");

        var status = await testRepo.Repo.GetStatusAsync();
        Assert.Equal("main", status.BranchHead);
        Assert.Equal(2, status.Unstaged.Count());

        await testRepo.Repo.StageAsync(new[] { "a.txt", "dir/new file.txt" });
        status = await testRepo.Repo.GetStatusAsync();
        Assert.Equal(2, status.Staged.Count());
        Assert.Equal(0, status.Unstaged.Count());

        await testRepo.Repo.UnstageAsync(new[] { "dir/new file.txt" });
        status = await testRepo.Repo.GetStatusAsync();
        Assert.Equal(1, status.Staged.Count());
        Assert.True(status.Files.Single(file => file.Path == "dir/new file.txt").IsUntracked);

        await testRepo.Repo.CommitAsync("second\n\nbody");
        Assert.Equal("second", (await testRepo.Subjects())[0]);
        Assert.Equal("second\n\nbody", await testRepo.Repo.GetCommitMessageAsync("HEAD"));
    }

    [Test]
    public static async Task StageLines_OnlySelectedChangeIsStaged()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("f.txt", "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n", "init");
        testRepo.Write("f.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\n");
        var file = (await testRepo.Repo.GetStatusAsync()).Files.Single();
        var diff = (await testRepo.Repo.GetWorkingDiffAsync(file, staged: false, context: 1))!;
        Assert.Equal(2, diff.Hunks.Count);

        await testRepo.Repo.StageLinesAsync(file, diff, PatchBuilder.SelectHunk(diff, 1));
        var staged = await testRepo.Git("diff", "--cached");
        Assert.Contains("+EIGHT", staged);
        Assert.False(staged.Contains("+TWO"));
        var unstaged = await testRepo.Git("diff");
        Assert.Contains("+TWO", unstaged);

        // Now unstage it again line-wise.
        file = (await testRepo.Repo.GetStatusAsync()).Files.Single();
        var sdiff = (await testRepo.Repo.GetWorkingDiffAsync(file, staged: true))!;
        var selection = sdiff.AllLines.Where(line => line.IsChange).Select(line => (line.HunkIndex, line.LineIndex)).ToHashSet();
        await testRepo.Repo.UnstageLinesAsync(sdiff, selection);
        Assert.Equal("", await testRepo.Git("diff", "--cached"));
    }

    [Test]
    public static async Task StageLines_PairedReplacementKeepsPosition()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("e.cs", "physics\nfix\nfriction = 0.82;\ngrip = 1.1;\n", "init");
        testRepo.Write("e.cs", "physics\nfix\nfriction = 0.85;\ngrip = 1.25;\ndrift = true;\n");
        var file = (await testRepo.Repo.GetStatusAsync()).Files.Single();
        var diff = (await testRepo.Repo.GetWorkingDiffAsync(file, false))!;
        var lines = diff.Hunks[0].Lines;
        // select only the friction replacement (first removed + first added line)
        var removedLine = lines.First(line => line.Kind == DiffLineKind.Removed);
        var addedLine = lines.First(line => line.Kind == DiffLineKind.Added);
        await testRepo.Repo.StageLinesAsync(file, diff, new HashSet<(int, int)> { (0, removedLine.LineIndex), (0, addedLine.LineIndex) });
        Assert.Equal("physics\nfix\nfriction = 0.85;\ngrip = 1.1;", await testRepo.Git("show", ":e.cs"));

        // now only the grip replacement from the remaining diff
        file = (await testRepo.Repo.GetStatusAsync()).Files.Single();
        diff = (await testRepo.Repo.GetWorkingDiffAsync(file, false))!;
        lines = diff.Hunks[0].Lines;
        removedLine = lines.First(line => line.Kind == DiffLineKind.Removed);
        addedLine = lines.First(line => line.Kind == DiffLineKind.Added);
        await testRepo.Repo.StageLinesAsync(file, diff, new HashSet<(int, int)> { (0, removedLine.LineIndex), (0, addedLine.LineIndex) });
        Assert.Equal("physics\nfix\nfriction = 0.85;\ngrip = 1.25;", await testRepo.Git("show", ":e.cs"));

        // unstage just the friction change again
        file = (await testRepo.Repo.GetStatusAsync()).Files.Single();
        var sdiff = (await testRepo.Repo.GetWorkingDiffAsync(file, true))!;
        lines = sdiff.Hunks[0].Lines;
        removedLine = lines.First(line => line.Kind == DiffLineKind.Removed);
        addedLine = lines.First(line => line.Kind == DiffLineKind.Added);
        await testRepo.Repo.UnstageLinesAsync(sdiff, new HashSet<(int, int)> { (0, removedLine.LineIndex), (0, addedLine.LineIndex) });
        Assert.Equal("physics\nfix\nfriction = 0.82;\ngrip = 1.25;", await testRepo.Git("show", ":e.cs"));
    }

    [Test]
    public static async Task StageLines_PartOfUntrackedFile()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "a\n", "init");
        testRepo.Write("n.txt", "l1\nl2\nl3\n");
        var file = (await testRepo.Repo.GetStatusAsync()).Files.Single(entry => entry.Path == "n.txt");
        var diff = (await testRepo.Repo.GetWorkingDiffAsync(file, false))!;
        var first = diff.AllLines.First(line => line.IsChange);
        await testRepo.Repo.StageLinesAsync(file, diff, new HashSet<(int, int)> { (first.HunkIndex, first.LineIndex) });
        Assert.Equal("l1\n", await testRepo.Git("show", ":n.txt") + "\n");
    }

    [Test]
    public static async Task DiscardLines_RevertsOnlySelection()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("f.txt", "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n", "init");
        testRepo.Write("f.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\n");
        var file = (await testRepo.Repo.GetStatusAsync()).Files.Single();
        var diff = (await testRepo.Repo.GetWorkingDiffAsync(file, false, 1))!;
        await testRepo.Repo.DiscardLinesAsync(diff, PatchBuilder.SelectHunk(diff, 0));
        Assert.Equal("one\ntwo\nthree\nfour\nfive\nsix\nseven\nEIGHT\n", testRepo.Read("f.txt"));
    }

    [Test]
    public static async Task Discard_RestoresAndDeletesUntracked()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "a\n", "init");
        testRepo.Write("a.txt", "changed\n");
        testRepo.Write("u.txt", "u\n");
        testRepo.Write("added.txt", "x\n");
        await testRepo.Git("add", "added.txt");
        var status = await testRepo.Repo.GetStatusAsync();
        await testRepo.Repo.DiscardAsync(status.Files.ToList());
        Assert.Equal("a\n", testRepo.Read("a.txt"));
        Assert.False(File.Exists(Path.Combine(testRepo.Dir, "u.txt")));
        Assert.False(File.Exists(Path.Combine(testRepo.Dir, "added.txt")));
        Assert.Equal(0, (await testRepo.Repo.GetStatusAsync()).Files.Count);
    }

    [Test]
    public static async Task Log_Refs_And_Details()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var firstCommit = await testRepo.CommitFile("a.txt", "a\n", "first");
        await testRepo.Repo.CreateBranchAsync("feature", "HEAD", checkout: true);
        await testRepo.CommitFile("b.txt", "b\n", "on feature");
        await testRepo.Repo.CheckoutAsync("main");
        await testRepo.CommitFile("c.txt", "c\n", "on main");
        await testRepo.Repo.CreateTagAsync("v1", "HEAD", "release 1");

        var log = await testRepo.Repo.GetLogAsync();
        Assert.Equal(3, log.Count);
        var rows = GraphLayout.Compute(log);
        Assert.Equal(3, rows.Count);

        var refs = await testRepo.Repo.GetRefsAsync();
        Assert.True(refs.Single(gitRef => gitRef.Name == "main").IsHead);
        Assert.Equal(RefKind.Tag, refs.Single(gitRef => gitRef.Name == "v1").Kind);
        Assert.Equal(refs.Single(gitRef => gitRef.Name == "main").Sha, refs.Single(gitRef => gitRef.Name == "v1").Sha, "annotated tag is peeled");

        var details = await testRepo.Repo.GetCommitDetailsAsync(firstCommit);
        Assert.Equal("first", details.Message);
        Assert.Equal(1, details.Files.Count);
        Assert.Equal(ChangeKind.Added, details.Files[0].Kind);
        var fileDiff = await testRepo.Repo.GetCommitFileDiffAsync(firstCommit, details.Files[0], details.Parents);
        Assert.NotNull(fileDiff);
        Assert.Equal(DiffLineKind.Added, fileDiff!.AllLines.First().Kind);
    }

    [Test]
    public static async Task Identity_RepositoryScope()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.Repo.SetIdentityAsync("Oleh K", "oleh@k.dev", thisRepositoryOnly: true);
        var (name, email, local) = await testRepo.Repo.GetIdentityAsync();
        Assert.Equal("Oleh K", name);
        Assert.Equal("oleh@k.dev", email);
        Assert.True(local);
        await testRepo.CommitFile("a.txt", "a", "by new identity");
        Assert.Equal("Oleh K <oleh@k.dev>", await testRepo.Git("log", "-1", "--format=%an <%ae>"));
    }

    [Test]
    public static async Task Stash_PushAndPop()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "a\n", "init");
        testRepo.Write("a.txt", "b\n");
        await testRepo.Repo.StashPushAsync("wip", includeUntracked: true, keepIndex: false);
        Assert.Equal("a\n", testRepo.Read("a.txt"));
        var stashes = await testRepo.Repo.GetStashesAsync();
        Assert.Equal(1, stashes.Count);
        Assert.Contains("wip", stashes[0].Message);
        Assert.True(await testRepo.Repo.StashApplyAsync(stashes[0].Name, pop: true));
        Assert.Equal("b\n", testRepo.Read("a.txt"));
        Assert.Equal(0, (await testRepo.Repo.GetStashesAsync()).Count);
    }

    [Test]
    public static async Task Merge_Conflict_ResolveWithParser()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("f.txt", "x\nmiddle\ny\n", "base");
        await testRepo.Repo.CreateBranchAsync("other", "HEAD", checkout: true);
        await testRepo.CommitFile("f.txt", "x\nTHEIRS\ny\n", "theirs");
        await testRepo.Repo.CheckoutAsync("main");
        await testRepo.CommitFile("f.txt", "x\nOURS\ny\n", "ours");

        var ok = await testRepo.Repo.MergeAsync("other");
        Assert.False(ok);
        Assert.Equal(RepositoryOperation.Merging, testRepo.Repo.GetOperationState().Operation);
        var conflict = (await testRepo.Repo.GetStatusAsync()).Conflicts.Single();
        var versions = await testRepo.Repo.GetConflictVersionsAsync(conflict.Path);
        Assert.Equal("x\nOURS\ny\n", versions.Ours);
        Assert.Equal("x\nTHEIRS\ny\n", versions.Theirs);

        var segs = ConflictParser.Parse(versions.WorkingCopy!);
        foreach (var block in segs.OfType<ConflictBlock>()) block.Choice = ConflictChoice.OursThenTheirs;
        await testRepo.Repo.SaveResolutionAsync(conflict.Path, ConflictParser.Compose(segs));
        Assert.True(await testRepo.Repo.ContinueOperationAsync());
        Assert.Equal(RepositoryOperation.None, testRepo.Repo.GetOperationState().Operation);
        Assert.Equal("x\nOURS\nTHEIRS\ny\n", testRepo.Read("f.txt"));
    }
}

public static class WorktreeTests
{
    [Test]
    public static async Task Worktree_Add_List_Status_Lock_Remove()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("a.txt", "a\n", "init");
        var path = testRepo.Repo.SuggestWorktreePath("feat/x");
        Assert.True(path.EndsWith(Path.Combine("repo.worktrees", "feat-x")), path);

        await testRepo.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, NewBranch = "feat/x", CommitIsh = "main" });
        var list = await testRepo.Repo.GetWorktreesAsync();
        Assert.Equal(2, list.Count);
        Assert.True(list[0].IsMain && list[0].IsCurrent);
        var linkedWorktree = list[1];
        Assert.Equal("feat/x", linkedWorktree.Branch);

        // Branch is reported as checked out in the other worktree.
        var refs = await testRepo.Repo.GetRefsAsync();
        Assert.True(refs.Single(gitRef => gitRef.Name == "feat/x").IsCheckedOutElsewhere);

        File.WriteAllText(Path.Combine(path, "a.txt"), "dirty\n");
        File.WriteAllText(Path.Combine(path, "new.txt"), "n\n");
        var status = await testRepo.Repo.GetWorktreeStatusAsync(linkedWorktree);
        Assert.Equal(1, status.Unstaged);
        Assert.Equal(1, status.Untracked);

        // Opening the linked worktree as a repository works and shares the common dir.
        var linked = await testRepo.Repo.OpenWorktreeAsync(path);
        Assert.True(linked.IsLinkedWorktree);
        Assert.True(PathUtil.Same(linked.CommonDir, testRepo.Repo.CommonDir));
        Assert.True((await linked.GetWorktreesAsync()).Single(worktree => worktree.IsCurrent).Branch == "feat/x");

        await testRepo.Repo.LockWorktreeAsync(path, "testing");
        Assert.True((await testRepo.Repo.GetWorktreesAsync())[1].IsLocked);
        await testRepo.Repo.UnlockWorktreeAsync(path);

        await Assert.ThrowsAsync<GitException>(() => testRepo.Repo.RemoveWorktreeAsync(path, force: false));
        await testRepo.Repo.RemoveWorktreeAsync(path, force: true);
        Assert.Equal(1, (await testRepo.Repo.GetWorktreesAsync()).Count);
    }

    [Test]
    public static async Task Worktree_DetachedAndPrune()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var firstCommit = await testRepo.CommitFile("a.txt", "a\n", "init");
        var path = Path.Combine(testRepo.Root, "detached-wt");
        await testRepo.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, CommitIsh = firstCommit, Detach = true });
        var worktree = (await testRepo.Repo.GetWorktreesAsync())[1];
        Assert.True(worktree.IsDetached);
        Assert.Equal(firstCommit, worktree.HeadSha);

        Directory.Delete(path, true);
        var dryRunReport = await testRepo.Repo.PruneWorktreesAsync(dryRun: true);
        Assert.True(dryRunReport.Length > 0, "dry run should report the missing worktree");
        await testRepo.Repo.PruneWorktreesAsync(dryRun: false);
        Assert.Equal(1, (await testRepo.Repo.GetWorktreesAsync()).Count);
    }

    [Test]
    public static async Task Log_IncludesDetachedHeadsOfOtherWorktrees()
    {
        using var testRepo = await TempRepo.CreateAsync();
        var firstCommit = await testRepo.CommitFile("a.txt", "a\n", "init");
        var path = Path.Combine(testRepo.Root, "wt2");
        await testRepo.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, CommitIsh = firstCommit, Detach = true });
        var linked = await testRepo.Repo.OpenWorktreeAsync(path);
        File.WriteAllText(Path.Combine(path, "x.txt"), "x");
        await linked.StageAllAsync();
        await linked.CommitAsync("only in detached worktree");
        var log = await testRepo.Repo.GetLogAsync();
        Assert.True(log.Any(commit => commit.Subject == "only in detached worktree"));
    }
}

public static class RebaseTests
{
    private static async Task<(TempRepo t, List<string> shas)> FiveCommits()
    {
        var testRepo = await TempRepo.CreateAsync();
        var shas = new List<string>();
        for (int i = 1; i <= 5; i++) shas.Add(await testRepo.CommitFile($"f{i}.txt", $"{i}\n", $"c{i}"));
        return (testRepo, shas);
    }

    [Test]
    public static async Task Interactive_FullPlan()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var plan = await testRepo.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        Assert.SequenceEqual(new[] { "c2", "c3", "c4", "c5" }, plan.Items.Select(item => item.Subject));
        plan.Items[0].Action = RebaseAction.Reword; plan.Items[0].NewMessage = "c2 reworded\n\nwith body";
        plan.Items[1].Action = RebaseAction.Drop;
        plan.Items[3].Action = RebaseAction.Fixup;        // c5 into c4
        (plan.Items[2], plan.Items[0]) = (plan.Items[0], plan.Items[2]); // c4 first, then c3(drop), c2
        // order is now: c4, c3(drop), c2(reword), c5(fixup -> into c2)
        var result = await testRepo.Repo.StartInteractiveRebaseAsync(plan);
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c2 reworded", "c4", "c1" }, await testRepo.Subjects());
        Assert.Equal("c2 reworded\n\nwith body", await testRepo.Repo.GetCommitMessageAsync("HEAD"));
        Assert.False(File.Exists(Path.Combine(testRepo.Dir, "f3.txt")));
        Assert.True(File.Exists(Path.Combine(testRepo.Dir, "f5.txt")));
        Assert.Equal("main", await testRepo.Repo.GetCurrentBranchAsync());
    }

    [Test]
    public static async Task Squash_WithCustomMessage()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var result = await testRepo.Repo.SquashIntoParentAsync(shas[2], fixup: false, combinedMessage: "c2+c3");
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c5", "c4", "c2+c3", "c1" }, await testRepo.Subjects());
    }

    [Test]
    public static async Task QuickActions_Reword_Drop_Move()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        Assert.True((await testRepo.Repo.RewordCommitAsync(shas[4], "c5 head")).IsComplete); // HEAD: amend path
        Assert.True((await testRepo.Repo.RewordCommitAsync(shas[1], "c2 new")).IsComplete);
        Assert.SequenceEqual(new[] { "c5 head", "c4", "c3", "c2 new", "c1" }, await testRepo.Subjects());

        var thirdCommit = await testRepo.Git("rev-parse", "HEAD~2");
        Assert.True((await testRepo.Repo.DropCommitAsync(thirdCommit)).IsComplete);
        Assert.SequenceEqual(new[] { "c5 head", "c4", "c2 new", "c1" }, await testRepo.Subjects());

        var secondCommit = await testRepo.Git("rev-parse", "HEAD~2");
        Assert.True((await testRepo.Repo.MoveCommitAsync(secondCommit, later: true)).IsComplete);
        Assert.SequenceEqual(new[] { "c5 head", "c2 new", "c4", "c1" }, await testRepo.Subjects());
    }

    [Test]
    public static async Task Edit_StopsAndContinues()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var result = await testRepo.Repo.EditCommitAsync(shas[2]);
        Assert.Equal(RebaseOutcome.StoppedForEdit, result.Outcome);
        var state = testRepo.Repo.GetOperationState();
        Assert.Equal(RepositoryOperation.Rebasing, state.Operation);
        Assert.True(state.IsInteractiveRebase);
        Assert.Equal(2, state.TodoLines.Count);

        // amend the stopped commit with an extra file
        testRepo.Write("extra.txt", "e\n");
        await testRepo.Repo.StageAllAsync();
        await testRepo.Repo.CommitAsync("c3 amended", new Repository.CommitOptions { Amend = true });
        Assert.True(await testRepo.Repo.RebaseContinueAsync());
        Assert.SequenceEqual(new[] { "c5", "c4", "c3 amended", "c2", "c1" }, await testRepo.Subjects());
        Assert.Equal("c3 amended", (await testRepo.Git("log", "--format=%s", "-1", "--", "extra.txt")));
    }

    [Test]
    public static async Task EditTodo_WhileStopped()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var result = await testRepo.Repo.EditCommitAsync(shas[1]);
        Assert.Equal(RebaseOutcome.StoppedForEdit, result.Outcome);
        var todo = testRepo.Repo.GetRemainingTodo();
        Assert.SequenceEqual(new[] { "c3", "c4", "c5" }, todo.Select(item => item.Subject));
        todo[1].Action = RebaseAction.Drop;
        testRepo.Repo.SetRemainingTodo(todo);
        Assert.True(await testRepo.Repo.RebaseContinueAsync());
        Assert.SequenceEqual(new[] { "c5", "c3", "c2", "c1" }, await testRepo.Subjects());
    }

    [Test]
    public static async Task Conflict_StopResolveContinue()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("f.txt", "base\n", "base");
        await testRepo.Repo.CreateBranchAsync("topic", "HEAD", checkout: true);
        await testRepo.CommitFile("f.txt", "topic\n", "topic change");
        await testRepo.CommitFile("g.txt", "g\n", "topic second");
        await testRepo.Repo.CheckoutAsync("main");
        await testRepo.CommitFile("f.txt", "main\n", "main change");
        await testRepo.Repo.CheckoutAsync("topic");

        var result = await testRepo.Repo.RebaseAsync("main");
        Assert.Equal(RebaseOutcome.StoppedConflicts, result.Outcome);
        var conflict = (await testRepo.Repo.GetStatusAsync()).Conflicts.Single();
        var (ours, theirs) = await testRepo.Repo.GetConflictSideLabelsAsync();
        Assert.Contains("main — the branch you rebase onto", ours);
        Assert.Contains("your commit \"topic change\"", theirs);

        await testRepo.Repo.ResolveWithSideAsync(conflict, ours: false); // keep the topic version
        Assert.True(await testRepo.Repo.ContinueOperationAsync());
        Assert.SequenceEqual(new[] { "topic second", "topic change", "main change", "base" }, await testRepo.Subjects());
        Assert.Equal("topic\n", testRepo.Read("f.txt"));
    }

    [Test]
    public static async Task ResolvingWithBaseOnly_ReportsDroppedCommit()
    {
        using var testRepo = await TempRepo.CreateAsync();
        await testRepo.CommitFile("f.txt", "base\n", "base");
        await testRepo.Repo.CreateBranchAsync("topic", "HEAD", checkout: true);
        var lost = await testRepo.CommitFile("f.txt", "topic\n", "Sticky tyres");
        await testRepo.CommitFile("g.txt", "g\n", "topic second");
        await testRepo.Repo.CheckoutAsync("main");
        await testRepo.CommitFile("f.txt", "main\n", "main change");
        await testRepo.Repo.CheckoutAsync("topic");
        var before = await testRepo.Git("rev-parse", "HEAD");

        var result = await testRepo.Repo.RebaseAsync("main");
        Assert.Equal(RebaseOutcome.StoppedConflicts, result.Outcome);
        var conflict = (await testRepo.Repo.GetStatusAsync()).Conflicts.Single();
        await testRepo.Repo.ResolveWithSideAsync(conflict, ours: true); // keep main's version -> commit becomes empty
        var done = await testRepo.Repo.RebaseContinueWithResultAsync();
        Assert.True(done.IsComplete);
        Assert.Equal(1, done.UnexpectedlyDropped.Count);
        Assert.Equal(lost, done.UnexpectedlyDropped[0].Sha);
        Assert.Equal("Sticky tyres", done.UnexpectedlyDropped[0].Subject);
        Assert.Equal(before, done.OriginalHead);
    }

    [Test]
    public static async Task NormalAndIntentionalRebases_ReportNothingDropped()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var plan = await testRepo.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        plan.Items[0].Action = RebaseAction.Drop;
        plan.Items[1].Action = RebaseAction.Reword; plan.Items[1].NewMessage = "renamed";
        plan.Items[3].Action = RebaseAction.Fixup;
        var result = await testRepo.Repo.StartInteractiveRebaseAsync(plan);
        Assert.True(result.IsComplete);
        Assert.Equal(0, result.UnexpectedlyDropped.Count);

        // skipping a conflicting commit on purpose is not "unexpected" either
        await testRepo.Repo.CreateBranchAsync("other", shas[0], checkout: true);
        await testRepo.CommitFile("f4.txt", "other\n", "other side");
        await testRepo.Repo.CheckoutAsync("main");
        var rebaseResult = await testRepo.Repo.RebaseAsync("other");
        Assert.Equal(RebaseOutcome.StoppedConflicts, rebaseResult.Outcome);
        var skipped = await testRepo.Repo.RebaseSkipWithResultAsync();
        Assert.True(skipped.IsComplete, skipped.Output);
        Assert.Equal(0, skipped.UnexpectedlyDropped.Count);
    }

    [Test]
    public static async Task Abort_RestoresBranch()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var head = await testRepo.Git("rev-parse", "HEAD");
        await testRepo.Repo.EditCommitAsync(shas[1]);
        await testRepo.Repo.AbortOperationAsync();
        Assert.Equal(head, await testRepo.Git("rev-parse", "HEAD"));
        Assert.Equal(RepositoryOperation.None, testRepo.Repo.GetOperationState().Operation);
    }

    [Test]
    public static async Task UpdateRefs_MovesStackedBranch()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        await testRepo.Repo.CreateBranchAsync("stack-lower", shas[2], checkout: false); // points at c3
        var plan = await testRepo.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        Assert.SequenceEqual(new[] { "stack-lower" }, plan.Items.Single(item => item.Subject == "c3").Branches);
        plan.Items.Single(item => item.Subject == "c2").Action = RebaseAction.Drop;
        var result = await testRepo.Repo.StartInteractiveRebaseAsync(plan, new RebaseOptions { UpdateRefs = true });
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c3", "c1" }, await testRepo.Subjects("stack-lower"));
    }

    [Test]
    public static async Task UpdateRefs_SkipsBranchCheckedOutInOtherWorktree()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        await testRepo.Repo.CreateBranchAsync("busy", shas[2], checkout: false);
        await testRepo.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = Path.Combine(testRepo.Root, "busy-wt"), CommitIsh = "busy" });
        var plan = await testRepo.Repo.PrepareInteractiveRebaseAsync(shas[0]);
        plan.Items.Single(item => item.Subject == "c2").Action = RebaseAction.Drop;
        var result = await testRepo.Repo.StartInteractiveRebaseAsync(plan, new RebaseOptions { UpdateRefs = true });
        Assert.True(result.IsComplete, result.Output);
        Assert.Equal(shas[2], await testRepo.Git("rev-parse", "busy"), "branch in other worktree must not move");
    }

    [Test]
    public static async Task FixupCommit_Autosquash()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        testRepo.Write("f2.txt", "2 fixed\n");
        await testRepo.Repo.StageAllAsync();
        await testRepo.Repo.CommitFixupAsync(shas[1]);
        Assert.Equal("fixup! c2", (await testRepo.Subjects())[0]);
        var result = await testRepo.Repo.AutosquashAsync(shas[0]);
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c5", "c4", "c3", "c2", "c1" }, await testRepo.Subjects());
        Assert.Equal("2 fixed\n", await testRepo.Git("show", "HEAD~3:f2.txt") + "\n");
    }

    [Test]
    public static async Task RootRebase_SquashIntoRoot()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var result = await testRepo.Repo.SquashIntoParentAsync(shas[1], fixup: true);
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c5", "c4", "c3", "c1" }, await testRepo.Subjects());
    }

    [Test]
    public static async Task Autostash_KeepsDirtyChanges()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        testRepo.Write("f5.txt", "dirty\n");
        var result = await testRepo.Repo.DropCommitAsync(shas[2]);
        Assert.True(result.IsComplete, result.Output);
        Assert.Equal("dirty\n", testRepo.Read("f5.txt"));
    }

    [Test]
    public static async Task Rebase_InLinkedWorktree()
    {
        var (testRepo, shas) = await FiveCommits();
        using var _ = testRepo;
        var path = Path.Combine(testRepo.Root, "wt-rebase");
        await testRepo.Repo.AddWorktreeAsync(new WorktreeAddOptions { Path = path, NewBranch = "side", CommitIsh = "main" });
        var linkedRepo = await testRepo.Repo.OpenWorktreeAsync(path);
        var result = await linkedRepo.DropCommitAsync(shas[3]);
        Assert.True(result.IsComplete, result.Output);
        Assert.SequenceEqual(new[] { "c5", "c3", "c2", "c1" }, await testRepo.Subjects("side"));
        Assert.SequenceEqual(new[] { "c5", "c4", "c3", "c2", "c1" }, await testRepo.Subjects("main"));
        // While a linked worktree is mid-rebase, the main worktree reports no operation of its own.
        await linkedRepo.EditCommitAsync(await testRepo.Git("rev-parse", "side~1"));
        Assert.Equal(RepositoryOperation.Rebasing, linkedRepo.GetOperationState().Operation);
        Assert.Equal(RepositoryOperation.None, testRepo.Repo.GetOperationState().Operation);
        var worktrees = await testRepo.Repo.GetWorktreesAsync();
        var status = await testRepo.Repo.GetWorktreeStatusAsync(worktrees.Single(worktree => !worktree.IsMain));
        Assert.Equal(RepositoryOperation.Rebasing, status.Operation);
        await linkedRepo.RebaseAbortAsync();
    }
}
