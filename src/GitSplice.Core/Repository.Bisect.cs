namespace GitSplice.Core;

public enum BisectMark { Good, Bad, Skip }

/// <summary>Where a `git bisect` session stands, read from the worktree's git dir and refs/bisect.</summary>
public sealed record BisectState(
    bool IsActive,
    string? BadSha,
    IReadOnlyList<string> GoodShas,
    IReadOnlyList<string> SkippedShas,
    string? CurrentSha,
    int CandidatesLeft,
    string? FirstBadSha,
    bool OnlySkippedCommitsLeft = false)
{
    public static readonly BisectState Inactive = new(false, null, Array.Empty<string>(), Array.Empty<string>(), null, 0, null);

    /// <summary>Roughly how many more Good/Bad answers are needed (each one halves the candidates).</summary>
    public int StepsLeft => CandidatesLeft <= 1 ? 0 : (int)Math.Ceiling(Math.Log2(CandidatesLeft));

    public bool IsFinished => FirstBadSha != null;

    /// <summary>Bisect needs one good and one bad commit before it can pick commits to test.</summary>
    public bool NeedsBothEnds => IsActive && (BadSha == null || GoodShas.Count == 0);
}

public sealed partial class Repository
{
    /// <summary>
    /// Starts bisecting between a commit known to be broken and one known to work.
    /// Git checks out the commit in the middle (detached HEAD) for you to test.
    /// </summary>
    public async Task BisectStartAsync(string badRevision, string goodRevision)
    {
        await RunAsync("bisect", "start", badRevision, goodRevision, "--").ConfigureAwait(false);
    }

    /// <summary>Marks a commit (default: the one being tested) and lets git check out the next one.</summary>
    public async Task BisectMarkAsync(BisectMark mark, string? revision = null)
    {
        var verb = mark switch
        {
            BisectMark.Good => "good",
            BisectMark.Bad => "bad",
            _ => "skip",
        };
        var result = revision == null
            ? await TryRunAsync("bisect", verb).ConfigureAwait(false)
            : await TryRunAsync("bisect", verb, revision).ConfigureAwait(false);
        // When every remaining commit is skipped git stops with an error, but that is a normal
        // end state: GetBisectStateAsync reports it as OnlySkippedCommitsLeft.
        if (!result.Success && !result.StdOut.Contains("only 'skip'ped commits left") && !result.StdErr.Contains("only 'skip'ped commits left"))
            throw new GitException(result);
    }

    /// <summary>Ends bisecting and returns to the branch that was checked out before it started.</summary>
    public async Task BisectResetAsync()
    {
        await RunAsync("bisect", "reset").ConfigureAwait(false);
    }

    public async Task<BisectState> GetBisectStateAsync()
    {
        if (!File.Exists(Path.Combine(GitDir, "BISECT_START"))) return BisectState.Inactive;

        string? badSha = null;
        var goodShas = new List<string>();
        var skippedShas = new List<string>();
        var refsResult = await TryQueryAsync("for-each-ref", "--format=%(refname)%1f%(objectname)", "refs/bisect/").ConfigureAwait(false);
        if (refsResult.Success)
        {
            foreach (var line in refsResult.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split('\x1f');
                if (fields.Length < 2) continue;
                var refName = fields[0];
                var sha = fields[1];
                if (refName == "refs/bisect/bad") badSha = sha;
                else if (refName.StartsWith("refs/bisect/good-", StringComparison.Ordinal)) goodShas.Add(sha);
                else if (refName.StartsWith("refs/bisect/skip-", StringComparison.Ordinal)) skippedShas.Add(sha);
            }
        }

        var currentSha = await ResolveAsync("HEAD").ConfigureAwait(false);
        var candidatesLeft = 0;
        string? firstBadSha = null;
        var onlySkippedCommitsLeft = false;
        if (badSha != null && goodShas.Count > 0)
        {
            // Candidates = commits reachable from the bad one but not from any good one.
            var args = new List<string> { "rev-list", badSha, "--not" };
            args.AddRange(goodShas);
            args.Add("--");
            var candidatesResult = await TryQueryAsync(args.ToArray()).ConfigureAwait(false);
            if (candidatesResult.Success)
            {
                var candidates = candidatesResult.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var testable = candidates.Where(candidate => !skippedShas.Contains(candidate)).ToList();
                candidatesLeft = testable.Count;
                // Only the bad commit itself is left: it is the first bad one.
                if (candidates.Length == 1 && candidates[0] == badSha) firstBadSha = badSha;
                // The rest are all skipped: any of them could be the first bad commit, git cannot tell.
                onlySkippedCommitsLeft = candidates.Length > 1 && testable.All(candidate => candidate == badSha);
            }
        }

        return new BisectState(true, badSha, goodShas, skippedShas, currentSha, candidatesLeft, firstBadSha, onlySkippedCommitsLeft);
    }
}
