using System.Text;

namespace GitSplice.Core;

public enum RebaseAction { Pick, Reword, Edit, Squash, Fixup, Drop, Exec, Break, Raw }

/// <summary>One line of an interactive rebase plan, in the order commits will be applied (oldest first).</summary>
public sealed class RebasePlanItem
{
    public RebaseAction Action { get; set; } = RebaseAction.Pick;
    public string Sha { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Author { get; init; } = "";
    public DateTimeOffset Date { get; init; }
    /// <summary>
    /// New full message. For Reword: the commit's new message. For the first commit of a squash/fixup
    /// group: the message of the combined commit (null keeps git's default).
    /// </summary>
    public string? NewMessage { get; set; }
    /// <summary>Command for Exec items; the verbatim line for Raw items.</summary>
    public string? Command { get; set; }
    /// <summary>Local branches pointing at this commit (shown in the UI, used for update-refs).</summary>
    public List<string> Branches { get; init; } = new();

    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
    public bool IsCommit => Action is not (RebaseAction.Exec or RebaseAction.Break or RebaseAction.Raw);

    public RebasePlanItem Clone() => new()
    {
        Action = Action, Sha = Sha, Subject = Subject, Author = Author, Date = Date,
        NewMessage = NewMessage, Command = Command, Branches = new List<string>(Branches),
    };

    public override string ToString() => $"{Action.ToString().ToLowerInvariant()} {ShortSha} {Subject}";
}

public sealed class RebasePlan
{
    /// <summary>Commit the plan is replayed onto (exclusive upstream); null for --root.</summary>
    public string? BaseSha { get; init; }
    public string? CurrentBranch { get; init; }
    public List<RebasePlanItem> Items { get; init; } = new();
    /// <summary>Merge commits in the range; they are flattened (dropped) by a plain interactive rebase.</summary>
    public int MergeCount { get; init; }
}

public sealed class RebaseOptions
{
    public bool Autostash { get; init; } = true;
    /// <summary>Also move other local branches that point into the rewritten range (git 2.38+).</summary>
    public bool UpdateRefs { get; init; }
    public bool CommitterDateIsAuthorDate { get; init; }
    /// <summary>Non-interactive only: preserve merge commits.</summary>
    public bool RebaseMerges { get; init; }
    /// <summary>Non-interactive only: apply fixup!/squash! commits automatically.</summary>
    public bool Autosquash { get; init; }
}

public enum RebaseOutcome { Completed, StoppedConflicts, StoppedForEdit, StoppedOther }

public sealed record RebaseResult(RebaseOutcome Outcome, string Output)
{
    public bool IsComplete => Outcome == RebaseOutcome.Completed;
    /// <summary>
    /// Commits of the original branch that did not make it into the result although nobody asked to
    /// drop them — typically because a conflict was resolved by keeping only the base version, which
    /// leaves the commit empty, and git silently drops empty commits.
    /// </summary>
    public IReadOnlyList<DroppedCommit> UnexpectedlyDropped { get; init; } = Array.Empty<DroppedCommit>();
    /// <summary>The branch tip before the rebase started (to undo it).</summary>
    public string? OriginalHead { get; init; }
}

public sealed record DroppedCommit(string Sha, string Subject)
{
    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
}

public sealed partial class Repository
{
    private string RebaseScratchDir => Path.Combine(GitDir, "gitsplice", "rebase");

    // ---- planning -----------------------------------------------------------------------

    /// <summary>
    /// Builds an interactive rebase plan for HEAD. baseRev is the exclusive upstream (commits after it
    /// are rewritten); null rewrites the whole history (--root).
    /// </summary>
    public async Task<RebasePlan> PrepareInteractiveRebaseAsync(string? baseRev)
    {
        string? baseSha = null;
        if (baseRev != null)
        {
            baseSha = await ResolveAsync(baseRev).ConfigureAwait(false)
                      ?? throw new InvalidOperationException($"Unknown revision '{baseRev}'.");
        }
        var range = baseSha == null ? "HEAD" : $"{baseSha}..HEAD";

        var r = await QueryAsync("log", "--reverse", "--topo-order", "--no-merges",
            "--format=%H%x1f%an%x1f%at%x1f%s%x1e", range, "--").ConfigureAwait(false);
        var merges = await QueryAsync("rev-list", "--merges", "--count", range, "--").ConfigureAwait(false);

        var refs = await GetRefsAsync().ConfigureAwait(false);
        var bySha = refs.Where(x => x.Kind == RefKind.LocalBranch)
                        .GroupBy(x => x.Sha)
                        .ToDictionary(g => g.Key, g => g.Select(x => x.Name).ToList());

        var items = new List<RebasePlanItem>();
        foreach (var raw in r.StdOut.Split('\x1e'))
        {
            var rec = raw.Trim('\n', '\r');
            if (rec.Length == 0) continue;
            var f = rec.Split('\x1f');
            if (f.Length < 4) continue;
            items.Add(new RebasePlanItem
            {
                Sha = f[0],
                Author = f[1],
                Date = Parsing.LogParser.FromUnix(f[2]),
                Subject = f[3],
                Branches = bySha.TryGetValue(f[0], out var b) ? b : new List<string>(),
            });
        }

        return new RebasePlan
        {
            BaseSha = baseSha,
            CurrentBranch = await GetCurrentBranchAsync().ConfigureAwait(false),
            Items = items,
            MergeCount = int.TryParse(merges.StdOut.Trim(), out var m) ? m : 0,
        };
    }

    /// <summary>Returns human-readable problems with a plan; empty when it can be started.</summary>
    public static List<string> ValidatePlan(IReadOnlyList<RebasePlanItem> items)
    {
        var errors = new List<string>();
        bool hasTarget = false;
        foreach (var it in items)
        {
            switch (it.Action)
            {
                case RebaseAction.Squash:
                case RebaseAction.Fixup:
                    if (!hasTarget)
                        errors.Add($"'{it.ShortSha} {it.Subject}' cannot be {it.Action.ToString().ToLowerInvariant()}ed: there is no earlier commit to combine it with.");
                    break;
                case RebaseAction.Pick:
                case RebaseAction.Reword:
                case RebaseAction.Edit:
                    hasTarget = true;
                    break;
                case RebaseAction.Exec:
                    if (string.IsNullOrWhiteSpace(it.Command)) errors.Add("An exec step has no command.");
                    break;
            }
            if (it.Action == RebaseAction.Reword && it.NewMessage != null && string.IsNullOrWhiteSpace(it.NewMessage))
                errors.Add($"'{it.ShortSha}' has an empty commit message.");
        }
        if (items.Count > 0 && items.All(i => i.Action == RebaseAction.Drop))
            errors.Add("All commits are dropped. Use Reset instead if that is what you want.");
        return errors;
    }

    /// <summary>
    /// Converts a plan to a git-rebase-todo file. Custom messages become "exec git commit --amend -F file"
    /// steps so the whole rebase runs without opening an editor.
    /// </summary>
    internal static string BuildTodo(IReadOnlyList<RebasePlanItem> items, ISet<string>? updatableBranches, string messageDir)
    {
        var sb = new StringBuilder();
        string? groupMessage = null;
        var groupRefs = new List<string>();
        bool groupOpen = false;
        int msgCounter = 0;

        void Flush()
        {
            if (!groupOpen) return;
            if (groupMessage != null)
            {
                Directory.CreateDirectory(messageDir);
                var file = Path.Combine(messageDir, $"msg-{++msgCounter}.txt");
                File.WriteAllText(file, groupMessage.TrimEnd() + "\n", new UTF8Encoding(false));
                sb.Append("exec git commit --amend --allow-empty --no-verify --cleanup=strip -F ")
                  .Append(Parsing.PathUtil.ShellQuote(file)).Append('\n');
            }
            foreach (var b in groupRefs) sb.Append("update-ref refs/heads/").Append(b).Append('\n');
            groupMessage = null;
            groupRefs.Clear();
            groupOpen = false;
        }

        IEnumerable<string> RefsOf(RebasePlanItem it)
            => updatableBranches == null ? Enumerable.Empty<string>() : it.Branches.Where(updatableBranches.Contains);

        foreach (var it in items)
        {
            var subject = it.Subject.Replace('\n', ' ').Replace('\r', ' ');
            switch (it.Action)
            {
                case RebaseAction.Pick:
                case RebaseAction.Reword:
                case RebaseAction.Edit:
                    Flush();
                    sb.Append(it.Action == RebaseAction.Edit ? "edit " : "pick ").Append(it.Sha).Append(' ').Append(subject).Append('\n');
                    groupOpen = true;
                    groupMessage = it.Action == RebaseAction.Pick && it.NewMessage == null ? null : it.NewMessage;
                    groupRefs.AddRange(RefsOf(it));
                    break;
                case RebaseAction.Squash:
                case RebaseAction.Fixup:
                    sb.Append(it.Action == RebaseAction.Squash ? "squash " : "fixup ").Append(it.Sha).Append(' ').Append(subject).Append('\n');
                    groupRefs.AddRange(RefsOf(it));
                    break;
                case RebaseAction.Drop:
                    sb.Append("drop ").Append(it.Sha).Append(' ').Append(subject).Append('\n');
                    if (groupOpen) groupRefs.AddRange(RefsOf(it));
                    else foreach (var b in RefsOf(it)) sb.Append("update-ref refs/heads/").Append(b).Append('\n');
                    break;
                case RebaseAction.Exec:
                    Flush();
                    sb.Append("exec ").Append(it.Command?.Replace('\n', ' ')).Append('\n');
                    break;
                case RebaseAction.Break:
                    Flush();
                    sb.Append("break\n");
                    break;
                case RebaseAction.Raw:
                    Flush();
                    sb.Append(it.Command).Append('\n');
                    break;
            }
        }
        Flush();
        return sb.ToString();
    }

    private async Task<HashSet<string>?> GetUpdatableBranchesAsync(RebaseOptions options)
    {
        if (!options.UpdateRefs) return null;
        var version = await Runner.GetVersionAsync().ConfigureAwait(false);
        if (version < new Version(2, 38)) return null;
        var refs = await GetRefsAsync().ConfigureAwait(false);
        // The current branch is moved by the rebase itself; branches checked out in other worktrees cannot be moved.
        return refs.Where(r => r.Kind == RefKind.LocalBranch && r.WorktreePath == null && !r.IsHead)
                   .Select(r => r.Name).ToHashSet();
    }

    // ---- running ------------------------------------------------------------------------

    public async Task<RebaseResult> StartInteractiveRebaseAsync(RebasePlan plan, RebaseOptions? options = null)
    {
        options ??= new RebaseOptions();
        var errors = ValidatePlan(plan.Items);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
        if (GetOperationState().Operation != RepositoryOperation.None)
            throw new InvalidOperationException("Another operation (rebase/merge/cherry-pick) is already in progress in this worktree.");

        CleanRebaseScratch();
        var updatable = await GetUpdatableBranchesAsync(options).ConfigureAwait(false);
        var todo = BuildTodo(plan.Items, updatable, Path.Combine(RebaseScratchDir, "messages"));
        Directory.CreateDirectory(RebaseScratchDir);
        // Commits whose disappearance or new subject is expected (drop, squash, fixup, reword, edit, new message).
        File.WriteAllLines(Path.Combine(RebaseScratchDir, "expected-changes"),
            plan.Items.Where(i => i.IsCommit && (i.Action != RebaseAction.Pick || i.NewMessage != null)).Select(i => i.Sha));
        var todoFile = Path.Combine(RebaseScratchDir, "todo");
        File.WriteAllText(todoFile, todo, new UTF8Encoding(false));

        var args = new List<string> { "rebase", "-i", "--no-autosquash" };
        if (options.Autostash) args.Add("--autostash");
        if (options.CommitterDateIsAuthorDate) args.Add("--committer-date-is-author-date");
        if (plan.BaseSha == null) args.Add("--root");
        else args.Add(plan.BaseSha);

        return await RunRebaseCommandAsync(args, new Dictionary<string, string?>
        {
            ["GIT_SEQUENCE_EDITOR"] = "cp " + Parsing.PathUtil.ShellQuote(todoFile),
        }).ConfigureAwait(false);
    }

    /// <summary>Plain (non-interactive) rebase of the current branch onto upstream, optionally --onto another base.</summary>
    public async Task<RebaseResult> RebaseAsync(string upstream, string? onto = null, RebaseOptions? options = null)
    {
        options ??= new RebaseOptions();
        var args = new List<string> { "rebase" };
        if (options.Autostash) args.Add("--autostash");
        if (options.RebaseMerges) args.Add("--rebase-merges");
        if (options.CommitterDateIsAuthorDate) args.Add("--committer-date-is-author-date");
        if (options.UpdateRefs && await Runner.GetVersionAsync().ConfigureAwait(false) >= new Version(2, 38)) args.Add("--update-refs");
        Dictionary<string, string?>? env = null;
        if (options.Autosquash)
        {
            args.Add("-i");
            args.Add("--autosquash");
            env = new() { ["GIT_SEQUENCE_EDITOR"] = "true" };
        }
        if (onto != null) { args.Add("--onto"); args.Add(onto); }
        args.Add(upstream);
        return await RunRebaseCommandAsync(args, env).ConfigureAwait(false);
    }

    public async Task<bool> RebaseContinueAsync()
        => (await RunRebaseCommandAsync(new[] { "rebase", "--continue" }, null).ConfigureAwait(false)).IsComplete;

    public async Task<bool> RebaseSkipAsync() => (await RebaseSkipWithResultAsync().ConfigureAwait(false)).IsComplete;

    public async Task<RebaseResult> RebaseSkipWithResultAsync()
    {
        // The skipped commit is left out on purpose: do not report it as dropped later.
        var st = GetOperationState();
        var current = st.StoppedSha ?? st.DoneLines.LastOrDefault()?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
        if (current != null)
        {
            var full = await ResolveAsync(current).ConfigureAwait(false) ?? current;
            Directory.CreateDirectory(RebaseScratchDir);
            File.AppendAllLines(Path.Combine(RebaseScratchDir, "expected-changes"), new[] { full });
        }
        return await RunRebaseCommandAsync(new[] { "rebase", "--skip" }, null).ConfigureAwait(false);
    }

    public async Task<RebaseResult> RebaseContinueWithResultAsync()
        => await RunRebaseCommandAsync(new[] { "rebase", "--continue" }, null).ConfigureAwait(false);

    public async Task RebaseAbortAsync()
    {
        await RunAsync("rebase", "--abort").ConfigureAwait(false);
        CleanRebaseScratch();
    }

    private async Task<RebaseResult> RunRebaseCommandAsync(IEnumerable<string> args, IReadOnlyDictionary<string, string?>? env)
    {
        var r = await Runner.RunAsync(WorkTree, args, new GitCallOptions { Environment = env }).ConfigureAwait(false);
        var output = (r.StdOut + "\n" + r.StdErr).Trim();
        var state = GetOperationState();
        if (state.Operation != RepositoryOperation.Rebasing)
        {
            if (!r.Success) throw new GitException(r);
            var (dropped, orig) = await FindUnexpectedlyDroppedAsync().ConfigureAwait(false);
            CleanRebaseScratch();
            return new RebaseResult(RebaseOutcome.Completed, output) { UnexpectedlyDropped = dropped, OriginalHead = orig };
        }

        var status = await GetStatusAsync().ConfigureAwait(false);
        if (status.Conflicts.Any()) return new RebaseResult(RebaseOutcome.StoppedConflicts, output);
        if (state.StoppedForEdit) return new RebaseResult(RebaseOutcome.StoppedForEdit, output);
        return new RebaseResult(RebaseOutcome.StoppedOther, output);
    }

    /// <summary>
    /// Compares the commits of the original branch with what the just-finished rebase applied
    /// (from the HEAD reflog of this worktree) and reports commits that vanished unexpectedly.
    /// </summary>
    internal async Task<(List<DroppedCommit> Dropped, string? OriginalHead)> FindUnexpectedlyDroppedAsync()
    {
        var result = new List<DroppedCommit>();
        try
        {
            var logFile = Path.Combine(GitDir, "logs", "HEAD");
            if (!File.Exists(logFile)) return (result, null);
            var lines = File.ReadAllLines(logFile);

            // Walk back to the last "(start)" of a rebase.
            int start = -1;
            for (int i = lines.Length - 1; i >= 0 && i >= lines.Length - 2000; i--)
            {
                var msg = lines[i].Split('\t', 2).ElementAtOrDefault(1) ?? "";
                if (msg.Contains("(start)") && msg.Contains("rebase")) { start = i; break; }
            }
            if (start < 0) return (result, null);

            var head = lines[start].Split('\t', 2)[0].Split(' ');
            if (head.Length < 2) return (result, null);
            var origTip = head[0];
            var onto = head[1];

            var applied = new HashSet<string>();
            bool finished = false;
            for (int i = start + 1; i < lines.Length; i++)
            {
                var msg = lines[i].Split('\t', 2).ElementAtOrDefault(1) ?? "";
                if (!msg.Contains("rebase")) continue;
                if (msg.Contains("(finish)")) { finished = true; break; }
                var colon = msg.IndexOf("): ", StringComparison.Ordinal);
                if (colon > 0) applied.Add(msg[(colon + 3)..].Trim());
            }
            if (!finished) return (result, origTip);

            var expectedFile = Path.Combine(RebaseScratchDir, "expected-changes");
            var expected = File.Exists(expectedFile) ? File.ReadAllLines(expectedFile).ToHashSet() : new HashSet<string>();

            // Commits of the original branch that were not already upstream (git skips those on purpose).
            var r = await TryQueryAsync("log", "--reverse", "--no-merges", "--right-only", "--cherry-pick",
                "--format=%H%x1f%s", $"{onto}...{origTip}", "--").ConfigureAwait(false);
            if (!r.Success) return (result, origTip);
            foreach (var rec in r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = rec.Split('\x1f');
                if (f.Length < 2 || expected.Contains(f[0])) continue;
                if (!applied.Contains(f[1].Trim())) result.Add(new DroppedCommit(f[0], f[1]));
            }
            return (result, origTip);
        }
        catch
        {
            return (result, null);
        }
    }

    private void CleanRebaseScratch()
    {
        try { if (Directory.Exists(RebaseScratchDir)) Directory.Delete(RebaseScratchDir, true); } catch { }
    }

    // ---- editing the todo of a running rebase ------------------------------------------------

    /// <summary>Parses the remaining steps of the running interactive rebase.</summary>
    public List<RebasePlanItem> GetRemainingTodo() => ParseTodoLines(GetOperationState().TodoLines);

    public static List<RebasePlanItem> ParseTodoLines(IEnumerable<string> lines)
    {
        var list = new List<RebasePlanItem>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            var verb = parts[0];
            RebaseAction? action = verb switch
            {
                "p" or "pick" => RebaseAction.Pick,
                "r" or "reword" => RebaseAction.Reword,
                "e" or "edit" => RebaseAction.Edit,
                "s" or "squash" => RebaseAction.Squash,
                "f" or "fixup" => RebaseAction.Fixup,
                "d" or "drop" => RebaseAction.Drop,
                "x" or "exec" => RebaseAction.Exec,
                "b" or "break" => RebaseAction.Break,
                _ => null,
            };
            if (action == RebaseAction.Exec)
                list.Add(new RebasePlanItem { Action = RebaseAction.Exec, Command = line.Length > verb.Length ? line[(verb.Length + 1)..] : "" });
            else if (action == RebaseAction.Break)
                list.Add(new RebasePlanItem { Action = RebaseAction.Break });
            else if (action != null && parts.Length >= 2 && !parts[1].StartsWith('-'))
                list.Add(new RebasePlanItem { Action = action.Value, Sha = parts[1], Subject = parts.Length > 2 ? parts[2] : "" });
            else
                list.Add(new RebasePlanItem { Action = RebaseAction.Raw, Command = line, Subject = line });
        }
        return list;
    }

    /// <summary>Replaces the remaining steps of the running interactive rebase.</summary>
    public void SetRemainingTodo(IReadOnlyList<RebasePlanItem> items)
    {
        var state = GetOperationState();
        if (state.Operation != RepositoryOperation.Rebasing || !state.IsInteractiveRebase)
            throw new InvalidOperationException("No interactive rebase is in progress.");
        var todo = BuildTodo(items, null, Path.Combine(RebaseScratchDir, "messages-" + DateTime.UtcNow.Ticks));
        File.WriteAllText(Path.Combine(GitDir, "rebase-merge", "git-rebase-todo"), todo, new UTF8Encoding(false));
    }

    // ---- one-click history edits -------------------------------------------------------------

    private async Task<RebasePlan> PlanFromAsync(string sha, int depth)
    {
        var head = await ResolveAsync("HEAD").ConfigureAwait(false) ?? throw new InvalidOperationException("No commits yet.");
        var full = await ResolveAsync(sha).ConfigureAwait(false) ?? throw new InvalidOperationException($"Unknown commit {sha}.");
        if (!await IsAncestorAsync(full, head).ConfigureAwait(false))
            throw new InvalidOperationException("The commit is not part of the current branch (HEAD). Check out its branch first.");

        // Walk `depth` first-parents back to find the exclusive base.
        string? baseSha = full;
        for (int i = 0; i < depth && baseSha != null; i++)
            baseSha = await ResolveAsync(baseSha + "^").ConfigureAwait(false);

        var plan = await PrepareInteractiveRebaseAsync(baseSha).ConfigureAwait(false);
        if (plan.MergeCount > 0)
            throw new InvalidOperationException(
                $"There are {plan.MergeCount} merge commit(s) between this commit and HEAD. Rewriting would flatten them; use the interactive rebase dialog instead.");
        return plan;
    }

    private static RebasePlanItem Find(RebasePlan plan, string sha)
        => plan.Items.FirstOrDefault(i => i.Sha.StartsWith(sha, StringComparison.OrdinalIgnoreCase))
           ?? throw new InvalidOperationException("Commit not found in the rebase range.");

    public async Task<RebaseResult> RewordCommitAsync(string sha, string message, RebaseOptions? options = null)
    {
        var head = await ResolveAsync("HEAD").ConfigureAwait(false);
        var full = await ResolveAsync(sha).ConfigureAwait(false);
        if (full != null && full == head)
        {
            await CommitAsync(message, new CommitOptions { Amend = true, MessageOnly = true, AllowEmpty = true }).ConfigureAwait(false);
            return new RebaseResult(RebaseOutcome.Completed, "");
        }
        var plan = await PlanFromAsync(sha, 1).ConfigureAwait(false);
        var item = Find(plan, full ?? sha);
        item.Action = RebaseAction.Reword;
        item.NewMessage = message;
        return await StartInteractiveRebaseAsync(plan, options).ConfigureAwait(false);
    }

    /// <summary>Melds a commit into its parent. With squash, combinedMessage (or both messages) is used; fixup keeps the parent's message.</summary>
    public async Task<RebaseResult> SquashIntoParentAsync(string sha, bool fixup, string? combinedMessage = null, RebaseOptions? options = null)
    {
        var full = await ResolveAsync(sha).ConfigureAwait(false) ?? sha;
        var parent = await ResolveAsync(full + "^").ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The root commit has no parent to squash into.");
        var plan = await PlanFromAsync(full, 2).ConfigureAwait(false);
        var item = Find(plan, full);
        var parentItem = Find(plan, parent);
        item.Action = fixup ? RebaseAction.Fixup : RebaseAction.Squash;
        if (!fixup)
        {
            parentItem.NewMessage = combinedMessage ??
                (await GetCommitMessageAsync(parent).ConfigureAwait(false)) + "\n\n" + (await GetCommitMessageAsync(full).ConfigureAwait(false));
        }
        return await StartInteractiveRebaseAsync(plan, options).ConfigureAwait(false);
    }

    public async Task<RebaseResult> DropCommitAsync(string sha, RebaseOptions? options = null)
    {
        var full = await ResolveAsync(sha).ConfigureAwait(false) ?? sha;
        var plan = await PlanFromAsync(full, 1).ConfigureAwait(false);
        Find(plan, full).Action = RebaseAction.Drop;
        return await StartInteractiveRebaseAsync(plan, options).ConfigureAwait(false);
    }

    /// <summary>Stops the rebase at a commit so it can be amended or split.</summary>
    public async Task<RebaseResult> EditCommitAsync(string sha, RebaseOptions? options = null)
    {
        var full = await ResolveAsync(sha).ConfigureAwait(false) ?? sha;
        var plan = await PlanFromAsync(full, 1).ConfigureAwait(false);
        Find(plan, full).Action = RebaseAction.Edit;
        return await StartInteractiveRebaseAsync(plan, options).ConfigureAwait(false);
    }

    /// <summary>Moves a commit one position towards HEAD (later) or towards the root (earlier).</summary>
    public async Task<RebaseResult> MoveCommitAsync(string sha, bool later, RebaseOptions? options = null)
    {
        var full = await ResolveAsync(sha).ConfigureAwait(false) ?? sha;
        var plan = await PlanFromAsync(full, later ? 1 : 2).ConfigureAwait(false);
        var idx = plan.Items.FindIndex(i => i.Sha == full);
        var other = later ? idx + 1 : idx - 1;
        if (idx < 0 || other < 0 || other >= plan.Items.Count)
            throw new InvalidOperationException(later ? "This is already the newest commit." : "This is already the oldest commit that can be moved.");
        (plan.Items[idx], plan.Items[other]) = (plan.Items[other], plan.Items[idx]);
        return await StartInteractiveRebaseAsync(plan, options).ConfigureAwait(false);
    }

    /// <summary>Creates a fixup! commit for target from the staged changes.</summary>
    public Task<GitResult> CommitFixupAsync(string targetSha) => CommitAsync("", new CommitOptions { FixupOf = targetSha });

    /// <summary>Applies all fixup!/squash! commits above base.</summary>
    public Task<RebaseResult> AutosquashAsync(string baseRev, RebaseOptions? options = null)
        => RebaseAsync(baseRev, null, new RebaseOptions
        {
            Autosquash = true,
            Autostash = options?.Autostash ?? true,
            UpdateRefs = options?.UpdateRefs ?? false,
        });
}
