using GitSplice.Core.Parsing;

namespace GitSplice.Core;

public sealed partial class Repository
{
    public async Task<RepositoryStatus> GetStatusAsync()
    {
        var result = await QueryAsync("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all").ConfigureAwait(false);
        return StatusParser.Parse(result.StdOut);
    }

    // Large path lists are passed through stdin to avoid command-line length limits on Windows.
    private Task<GitResult> RunWithPathspecAsync(IEnumerable<string> baseArgs, IReadOnlyCollection<string> paths)
    {
        var args = baseArgs.ToList();
        args.Add("--pathspec-from-file=-");
        args.Add("--pathspec-file-nul");
        return RunAsync(args, new GitCallOptions { StdIn = string.Join('\0', paths) + "\0" });
    }

    public async Task StageAsync(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        await RunWithPathspecAsync(new[] { "add", "-A" }, paths).ConfigureAwait(false);
    }

    public Task StageAllAsync() => RunAsync("add", "-A");

    public async Task UnstageAsync(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        var status = await GetStatusAsync().ConfigureAwait(false);
        if (status.IsInitial)
            await RunWithPathspecAsync(new[] { "rm", "--cached", "-r", "-q", "--ignore-unmatch" }, paths).ConfigureAwait(false);
        else
            await RunWithPathspecAsync(new[] { "restore", "--staged" }, paths).ConfigureAwait(false);
    }

    public async Task UnstageAllAsync()
    {
        var status = await GetStatusAsync().ConfigureAwait(false);
        if (status.IsInitial) await RunAsync("rm", "--cached", "-r", "-q", ".").ConfigureAwait(false);
        else await RunAsync("reset", "-q").ConfigureAwait(false);
    }

    /// <summary>Discards working tree changes. Untracked files are deleted.</summary>
    public async Task DiscardAsync(IReadOnlyCollection<FileStatusEntry> files)
    {
        var untracked = files.Where(file => file.IsUntracked).Select(file => file.Path).ToList();
        var tracked = files.Where(file => !file.IsUntracked && !file.IsIgnored).ToList();

        // Newly added files (staged add) have nothing to restore to: remove them from index and disk.
        var added = tracked.Where(file => file.Index == 'A').Select(file => file.Path).ToList();
        var restore = tracked.Where(file => file.Index != 'A').Select(file => file.Path).ToList();

        if (restore.Count > 0)
            await RunWithPathspecAsync(new[] { "restore", "--staged", "--worktree", "--source=HEAD" }, restore).ConfigureAwait(false);
        if (added.Count > 0)
        {
            await RunWithPathspecAsync(new[] { "rm", "--cached", "-q", "--ignore-unmatch" }, added).ConfigureAwait(false);
            untracked.AddRange(added);
        }
        foreach (var relativePath in untracked) DeleteWorkingFile(relativePath);
    }

    private void DeleteWorkingFile(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(WorkTree, relativePath));
        // Never touch anything outside the working tree.
        if (!full.StartsWith(WorkTree, GitRunner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
        if (File.Exists(full))
        {
            File.SetAttributes(full, FileAttributes.Normal);
            File.Delete(full);
        }
        else if (Directory.Exists(full))
        {
            Directory.Delete(full, true);
        }
        // Remove directories left empty by the deletion (up to the worktree root).
        var dir = Path.GetDirectoryName(full);
        while (dir != null && dir.Length > WorkTree.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir);
        }
    }

    /// <summary>Discards only unstaged changes (keeps what is staged).</summary>
    public async Task DiscardUnstagedAsync(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        await RunWithPathspecAsync(new[] { "restore", "--worktree" }, paths).ConfigureAwait(false);
    }

    /// <summary>Diff of an unstaged (worktree vs index) or staged (index vs HEAD) file.</summary>
    public async Task<FileDiff?> GetWorkingDiffAsync(FileStatusEntry file, bool staged, int context = 3)
    {
        if (file.IsUntracked && !staged)
        {
            var untrackedDiff = await RunAsync(new[] { "diff", "--no-ext-diff", "--no-index", $"-U{context}", "--", "/dev/null", file.Path },
                new GitCallOptions { Quiet = true, AcceptedExitCodes = new[] { 1 } }).ConfigureAwait(false);
            var diff = DiffParser.Parse(untrackedDiff.StdOut).FirstOrDefault();
            if (diff != null) { diff.NewPath = file.Path; diff.OldPath = null; diff.IsNewFile = true; }
            return diff;
        }

        var args = new List<string> { "diff", "--no-ext-diff", "--no-renames", $"-U{context}" };
        if (staged) args.Add("--cached");
        args.Add("--");
        args.Add(file.Path);
        if (staged && file.OrigPath != null) args.Add(file.OrigPath);
        var result = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        var diffs = DiffParser.Parse(result.StdOut);
        return diffs.FirstOrDefault(diff => diff.Path == file.Path) ?? diffs.FirstOrDefault();
    }

    /// <summary>Stages the selected lines of an unstaged diff.</summary>
    public async Task StageLinesAsync(FileStatusEntry file, FileDiff unstagedDiff, ISet<(int Hunk, int Line)> selected)
    {
        if (file.IsUntracked)
        {
            // Make the file known to the index (intent-to-add) so a normal partial patch applies.
            await RunAsync("add", "-N", "--", file.Path).ConfigureAwait(false);
            var fresh = await GetWorkingDiffAsync(new FileStatusEntry { Path = file.Path, Index = 'A', WorkTree = 'M' }, false, 3).ConfigureAwait(false);
            if (fresh == null) return;
            unstagedDiff = fresh;
            // Untracked diff and i-t-a diff have identical hunks (all added lines), so indices still match.
        }
        var patch = PatchBuilder.Build(unstagedDiff, selected, PatchBuilder.Mode.Forward);
        if (patch == null) return;
        await ApplyPatchAsync(patch, cached: true, reverse: false).ConfigureAwait(false);
    }

    /// <summary>Removes the selected lines of a staged diff from the index.</summary>
    public async Task UnstageLinesAsync(FileDiff stagedDiff, ISet<(int Hunk, int Line)> selected)
    {
        var patch = PatchBuilder.Build(stagedDiff, selected, PatchBuilder.Mode.Reverse);
        if (patch == null) return;
        await ApplyPatchAsync(patch, cached: true, reverse: true).ConfigureAwait(false);
    }

    /// <summary>Discards the selected lines of an unstaged diff from the working tree.</summary>
    public async Task DiscardLinesAsync(FileDiff unstagedDiff, ISet<(int Hunk, int Line)> selected)
    {
        var patch = PatchBuilder.Build(unstagedDiff, selected, PatchBuilder.Mode.Reverse);
        if (patch == null) return;
        await ApplyPatchAsync(patch, cached: false, reverse: true).ConfigureAwait(false);
    }

    public async Task ApplyPatchAsync(string patch, bool cached, bool reverse)
    {
        var args = new List<string> { "apply", "--recount", "--whitespace=nowarn" };
        if (cached) args.Add("--cached");
        if (reverse) args.Add("--reverse");
        args.Add("-");
        await RunAsync(args, new GitCallOptions { StdIn = patch }).ConfigureAwait(false);
    }

    // ---- commit -----------------------------------------------------------------------

    public sealed class CommitOptions
    {
        public bool Amend { get; init; }
        public bool AllowEmpty { get; init; }
        public bool NoVerify { get; init; }
        public bool SignOff { get; init; }
        /// <summary>Amend only the message, ignoring staged changes.</summary>
        public bool MessageOnly { get; init; }
        public string? Author { get; init; }
        public string? FixupOf { get; init; }
    }

    public async Task<GitResult> CommitAsync(string message, CommitOptions? options = null)
    {
        options ??= new CommitOptions();
        var args = new List<string> { "commit", "--cleanup=strip" };
        if (options.FixupOf != null)
        {
            args.Add("--fixup=" + options.FixupOf);
        }
        else
        {
            args.Add("-F");
            args.Add("-");
        }
        if (options.Amend) args.Add("--amend");
        if (options.MessageOnly) args.Add("--only");
        if (options.AllowEmpty) args.Add("--allow-empty");
        if (options.NoVerify) args.Add("--no-verify");
        if (options.SignOff) args.Add("--signoff");
        if (options.Author != null) args.Add("--author=" + options.Author);
        return await RunAsync(args, new GitCallOptions { StdIn = options.FixupOf != null ? null : message }).ConfigureAwait(false);
    }
}
