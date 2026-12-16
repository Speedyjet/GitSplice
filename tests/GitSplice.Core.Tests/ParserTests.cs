using GitSplice.Core.Parsing;

namespace GitSplice.Core.Tests;

public static class ParserTests
{
    [Test]
    public static void StatusV2_ParsesAllEntryKinds()
    {
        var output = string.Join('\0', new[]
        {
            "# branch.oid 1234567890abcdef1234567890abcdef12345678",
            "# branch.head feature/x",
            "# branch.upstream origin/feature/x",
            "# branch.ab +2 -3",
            "1 .M N... 100644 100644 100644 aaaa bbbb src/file with space.cs",
            "2 R. N... 100644 100644 100644 aaaa bbbb R100 new name.txt",
            "old name.txt",
            "u UU N... 100644 100644 100644 100644 a b c conflicted.txt",
            "? untracked.txt",
            "",
        });
        var status = StatusParser.Parse(output);
        Assert.Equal("feature/x", status.BranchHead);
        Assert.Equal("origin/feature/x", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(3, status.Behind);
        Assert.Equal(4, status.Files.Count);
        var renamed = status.Files.Single(entry => entry.Path == "new name.txt");
        Assert.Equal("old name.txt", renamed.OrigPath);
        Assert.True(renamed.HasStaged);
        Assert.False(renamed.HasUnstaged);
        var modified = status.Files.Single(entry => entry.Path == "src/file with space.cs");
        Assert.True(modified.HasUnstaged);
        Assert.False(modified.HasStaged);
        var conflict = status.Files.Single(entry => entry.IsConflict);
        Assert.Equal("UU", conflict.ConflictCode);
        Assert.False(conflict.HasStaged);
        Assert.True(status.Files.Single(entry => entry.Path == "untracked.txt").IsUntracked);
    }

    [Test]
    public static void Worktrees_ParseBothFormats()
    {
        var text = "worktree /repo\nHEAD 1111111111111111111111111111111111111111\nbranch refs/heads/main\n\n" +
                   "worktree /repo.worktrees/feat\nHEAD 2222222222222222222222222222222222222222\ndetached\nlocked on usb drive\n\n" +
                   "worktree /gone\nHEAD 3333333333333333333333333333333333333333\nbranch refs/heads/old\nprunable gitdir file points to non-existent location\n\n";
        var list = WorktreeParser.Parse(text, false);
        Assert.Equal(3, list.Count);
        Assert.True(list[0].IsMain);
        Assert.Equal("main", list[0].Branch);
        Assert.True(list[1].IsDetached);
        Assert.True(list[1].IsLocked);
        Assert.Equal("on usb drive", list[1].LockReason);
        Assert.True(list[2].IsPrunable);

        var nulSeparated = text.Replace('\n', '\0');
        var list2 = WorktreeParser.Parse(nulSeparated, true);
        Assert.Equal(3, list2.Count);
        Assert.Equal("old", list2[2].Branch);
    }

    [Test]
    public static void NameStatus_HandlesRenames()
    {
        var output = "M\0a.txt\0R087\0old.txt\0new.txt\0D\0gone.txt\0";
        var files = NameStatusParser.Parse(output);
        Assert.Equal(3, files.Count);
        Assert.Equal(ChangeKind.Renamed, files[1].Kind);
        Assert.Equal("old.txt", files[1].OldPath);
        Assert.Equal("new.txt", files[1].Path);
        Assert.Equal(87, files[1].Similarity);
    }

    private const string SampleDiff =
        "diff --git a/f.txt b/f.txt\n" +
        "index 1111111..2222222 100644\n" +
        "--- a/f.txt\n" +
        "+++ b/f.txt\n" +
        "@@ -1,4 +1,4 @@\n" +
        " one\n" +
        "-two\n" +
        "+TWO\n" +
        " three\n" +
        "-four\n" +
        "+FOUR\n";

    [Test]
    public static void Diff_ParsesHunksAndLineNumbers()
    {
        var diff = DiffParser.Parse(SampleDiff).Single();
        Assert.Equal("f.txt", diff.Path);
        Assert.Equal(1, diff.Hunks.Count);
        var lines = diff.Hunks[0].Lines;
        Assert.Equal(6, lines.Count);
        Assert.Equal(DiffLineKind.Removed, lines[1].Kind);
        Assert.Equal(2, lines[1].OldNumber);
        Assert.Equal(DiffLineKind.Added, lines[2].Kind);
        Assert.Equal(2, lines[2].NewNumber);
    }

    [Test]
    public static void PatchBuilder_ForwardSelectsSubset()
    {
        var diff = DiffParser.Parse(SampleDiff).Single();
        // select only the "two" -> "TWO" change
        var selection = new HashSet<(int, int)> { (0, 1), (0, 2) };
        var patch = PatchBuilder.Build(diff, selection, PatchBuilder.Mode.Forward)!;
        Assert.Contains("-two\n+TWO\n", patch);
        Assert.Contains(" four\n", patch); // unselected removal becomes context
        Assert.False(patch.Contains("+FOUR"), "unselected addition must be dropped");
        Assert.Contains("@@ -1,4 +1,4 @@", patch);
    }

    [Test]
    public static void PatchBuilder_ReverseSelectsSubset()
    {
        var diff = DiffParser.Parse(SampleDiff).Single();
        var selection = new HashSet<(int, int)> { (0, 4), (0, 5) };
        var patch = PatchBuilder.Build(diff, selection, PatchBuilder.Mode.Reverse)!;
        Assert.Contains(" TWO\n", patch); // unselected addition becomes context
        Assert.False(patch.Contains("-two"), "unselected removal must be dropped");
        Assert.Contains("-four\n+FOUR\n", patch);
    }

    [Test]
    public static void Conflicts_ParseAndCompose()
    {
        var text = "a\n<<<<<<< HEAD\nours1\nours2\n||||||| base\nbase\n=======\ntheirs\n>>>>>>> feature\nz\n";
        var segs = ConflictParser.Parse(text);
        Assert.Equal(3, segs.Count);
        var block = (ConflictBlock)segs[1];
        Assert.Equal("ours1\nours2\n", block.Ours);
        Assert.Equal("base\n", block.Base);
        Assert.Equal("theirs\n", block.Theirs);
        Assert.Equal("HEAD", block.OursLabel);
        Assert.Equal("feature", block.TheirsLabel);
        block.Choice = ConflictChoice.TheirsThenOurs;
        Assert.Equal("a\ntheirs\nours1\nours2\nz\n", ConflictParser.Compose(segs));
        Assert.True(ConflictParser.HasConflictMarkers(text));
    }

    [Test]
    public static void Conflicts_PreserveCrlf()
    {
        var text = "a\r\n<<<<<<< HEAD\r\nx\r\n=======\r\ny\r\n>>>>>>> b\r\nz\r\n";
        var segs = ConflictParser.Parse(text);
        ((ConflictBlock)segs[1]).Choice = ConflictChoice.Ours;
        Assert.Equal("a\r\nx\r\nz\r\n", ConflictParser.Compose(segs));
    }

    [Test]
    public static void Graph_LinearAndMerge()
    {
        CommitInfo C(string sha, params string[] parents) => new() { Sha = sha, Parents = parents };
        // m merges b into a-line:  m -> a2, b1 ; a2 -> a1 ; b1 -> a1 ; a1 root
        var commits = new List<CommitInfo> { C("m", "a2", "b1"), C("b1", "a1"), C("a2", "a1"), C("a1") };
        var rows = GraphLayout.Compute(commits);
        Assert.Equal(4, rows.Count);
        Assert.Equal(0, rows[0].NodeLane);
        Assert.True(rows[0].IsMerge);
        Assert.Equal(1, rows[1].NodeLane); // b1 in second lane
        Assert.Equal(0, rows[2].NodeLane); // a2 back in lane 0
        Assert.Equal(0, rows[3].NodeLane); // a1 stays in the leftmost lane
        Assert.True(rows[2].Segments.Any(segment => segment.Half == GraphSegmentHalf.Bottom && segment.FromLane == 1 && segment.ToLane == 0), "side lane joins lane 0");
    }

    [Test]
    public static void Todo_BuildsExecForMessagesAndUpdateRefs()
    {
        var items = new List<RebasePlanItem>
        {
            new() { Sha = "aaa", Subject = "A", Action = RebaseAction.Pick, NewMessage = "Combined" },
            new() { Sha = "bbb", Subject = "B", Action = RebaseAction.Squash, Branches = { "topic" } },
            new() { Sha = "ccc", Subject = "C", Action = RebaseAction.Reword, NewMessage = "C2" },
            new() { Sha = "ddd", Subject = "D", Action = RebaseAction.Drop },
        };
        Assert.Equal(0, Repository.ValidatePlan(items).Count);
        var dir = Path.Combine(Path.GetTempPath(), "gitsplice-todo-" + Guid.NewGuid().ToString("N")[..6]);
        var todo = Repository.BuildTodo(items, new HashSet<string> { "topic" }, dir);
        var lines = todo.Trim().Split('\n');
        Assert.Equal("pick aaa A", lines[0]);
        Assert.Equal("squash bbb B", lines[1]);
        Assert.True(lines[2].StartsWith("exec git commit --amend"), lines[2]);
        Assert.Equal("update-ref refs/heads/topic", lines[3]);
        Assert.Equal("pick ccc C", lines[4]);
        Assert.Equal("drop ddd D", lines[5]);
        Assert.True(lines[6].StartsWith("exec git commit --amend"), lines[6]);
        Directory.Delete(dir, true);
    }

    [Test]
    public static void Validate_RejectsLeadingSquash()
    {
        var items = new List<RebasePlanItem>
        {
            new() { Sha = "aaa", Subject = "A", Action = RebaseAction.Drop },
            new() { Sha = "bbb", Subject = "B", Action = RebaseAction.Fixup },
        };
        Assert.True(Repository.ValidatePlan(items).Count > 0);
    }

    [Test]
    public static void ShellQuote_HandlesQuotesAndBackslashes()
    {
        Assert.Equal("'C:/Users/it'\\''s/todo'", PathUtil.ShellQuote(@"C:\Users\it's\todo"));
    }
}
