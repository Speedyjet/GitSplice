using GitSplice.Core.Parsing;

namespace GitSplice.Core;

/// <summary>
/// What differs between two refs. "Only in target" is what merging target into base would bring
/// ("what goes into the release"); files are compared from their common ancestor, like a pull request.
/// </summary>
public sealed record RefComparison(
    string BaseRef,
    string TargetRef,
    string? MergeBase,
    IReadOnlyList<CommitInfo> OnlyInTarget,
    IReadOnlyList<CommitInfo> OnlyInBase,
    IReadOnlyList<ChangedFile> Files);

public sealed partial class Repository
{
    public async Task<RefComparison> CompareAsync(string baseRef, string targetRef, int maxCommits = 2000)
    {
        var baseSha = await ResolveAsync(baseRef).ConfigureAwait(false) ?? throw new InvalidOperationException($"'{baseRef}' is not a commit.");
        var targetSha = await ResolveAsync(targetRef).ConfigureAwait(false) ?? throw new InvalidOperationException($"'{targetRef}' is not a commit.");

        var mergeBaseResult = await TryQueryAsync("merge-base", baseSha, targetSha).ConfigureAwait(false);
        var mergeBase = mergeBaseResult.Success ? mergeBaseResult.StdOut.Trim() : null;

        var onlyInTarget = await LogRangeAsync($"{baseSha}..{targetSha}", maxCommits).ConfigureAwait(false);
        var onlyInBase = await LogRangeAsync($"{targetSha}..{baseSha}", maxCommits).ConfigureAwait(false);

        // Unrelated histories have no merge base: fall back to a straight two-tree diff.
        var diffFrom = mergeBase ?? baseSha;
        var filesResult = await QueryAsync("diff", "--name-status", "-z", "-M", diffFrom, targetSha, "--").ConfigureAwait(false);
        return new RefComparison(baseRef, targetRef, mergeBase, onlyInTarget, onlyInBase, NameStatusParser.Parse(filesResult.StdOut));
    }

    /// <summary>Diff of one file between the comparison's starting point and the target.</summary>
    public async Task<FileDiff?> GetComparisonFileDiffAsync(RefComparison comparison, ChangedFile file, int context = 3)
    {
        var from = comparison.MergeBase ?? comparison.BaseRef;
        var args = new List<string> { "diff", "--no-ext-diff", "-M", $"-U{context}", from, comparison.TargetRef, "--", file.Path };
        if (file.OldPath != null) args.Add(file.OldPath);
        var result = await RunAsync(args, new GitCallOptions { Quiet = true }).ConfigureAwait(false);
        return DiffParser.Parse(result.StdOut).FirstOrDefault();
    }

    private async Task<List<CommitInfo>> LogRangeAsync(string range, int maxCount)
    {
        var result = await QueryAsync("log", "--topo-order", "--format=" + LogParser.Format, "-n", maxCount.ToString(), range, "--").ConfigureAwait(false);
        return LogParser.Parse(result.StdOut);
    }
}
