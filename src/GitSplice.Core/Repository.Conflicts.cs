using System.Text;

namespace GitSplice.Core;

public sealed class ConflictVersions
{
    public string? Base { get; init; }
    public string? Ours { get; init; }
    public string? Theirs { get; init; }
    public string? WorkingCopy { get; init; }
    public string OursLabel { get; init; } = "Ours";
    public string TheirsLabel { get; init; } = "Theirs";
}

public sealed partial class Repository
{
    /// <summary>
    /// Labels for the two sides of a conflict. During a rebase "ours" is the branch being rebased onto
    /// and "theirs" is the commit being replayed — the opposite of what most people expect.
    /// </summary>
    public (string Ours, string Theirs) GetConflictSideLabels()
    {
        var st = GetOperationState();
        return st.Operation switch
        {
            RepositoryOperation.Rebasing => ($"Base ({(st.Onto is { Length: > 8 } o ? o[..8] : "onto")})",
                                             $"Your commit ({(st.StoppedSha is { Length: > 8 } s ? s[..8] : "being replayed")})"),
            RepositoryOperation.Merging => ("Current branch (HEAD)", "Merged branch"),
            RepositoryOperation.CherryPicking => ("Current branch (HEAD)", "Cherry-picked commit"),
            RepositoryOperation.Reverting => ("Current branch (HEAD)", "Reverted change"),
            _ => ("Ours (HEAD)", "Theirs"),
        };
    }

    public async Task<ConflictVersions> GetConflictVersionsAsync(string path)
    {
        async Task<string?> Stage(int n)
        {
            var r = await TryQueryAsync("show", $":{n}:{path}").ConfigureAwait(false);
            return r.Success ? r.StdOut : null;
        }
        var full = Path.Combine(WorkTree, path);
        string? working = null;
        try { if (File.Exists(full)) working = await File.ReadAllTextAsync(full).ConfigureAwait(false); } catch { }
        var (ol, tl) = GetConflictSideLabels();
        return new ConflictVersions
        {
            Base = await Stage(1).ConfigureAwait(false),
            Ours = await Stage(2).ConfigureAwait(false),
            Theirs = await Stage(3).ConfigureAwait(false),
            WorkingCopy = working,
            OursLabel = ol,
            TheirsLabel = tl,
        };
    }

    /// <summary>Resolves a conflict by taking one side completely (handles delete/modify conflicts).</summary>
    public async Task ResolveWithSideAsync(FileStatusEntry file, bool ours)
    {
        var stage = ours ? 2 : 3;
        var exists = (await TryQueryAsync("cat-file", "-e", $":{stage}:{file.Path}").ConfigureAwait(false)).Success;
        if (!exists)
        {
            await RunAsync("rm", "-q", "--ignore-unmatch", "--", file.Path).ConfigureAwait(false);
            return;
        }
        await RunAsync("checkout", ours ? "--ours" : "--theirs", "--", file.Path).ConfigureAwait(false);
        await RunAsync("add", "--", file.Path).ConfigureAwait(false);
    }

    /// <summary>Writes the merged content and marks the file resolved.</summary>
    public async Task SaveResolutionAsync(string path, string content)
    {
        var full = Path.Combine(WorkTree, path);
        await File.WriteAllTextAsync(full, content, new UTF8Encoding(false)).ConfigureAwait(false);
        await RunAsync("add", "--", path).ConfigureAwait(false);
    }

    /// <summary>Marks files as resolved (stages them, or removes them if deleted on disk).</summary>
    public async Task MarkResolvedAsync(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (File.Exists(Path.Combine(WorkTree, p)) || Directory.Exists(Path.Combine(WorkTree, p)))
                await RunAsync("add", "--", p).ConfigureAwait(false);
            else
                await RunAsync("rm", "-q", "--ignore-unmatch", "--", p).ConfigureAwait(false);
        }
    }

    /// <summary>Opens the configured external merge tool for one file (blocks until it is closed).</summary>
    public Task<GitResult> RunMergeToolAsync(string path)
        => Runner.RunAsync(WorkTree, new[] { "mergetool", "--no-prompt", "--", path });
}
