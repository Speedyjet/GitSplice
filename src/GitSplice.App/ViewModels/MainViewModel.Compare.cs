using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.App.Views;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed partial class MainViewModel
{
    // ---- history search ------------------------------------------------------------------------

    public IReadOnlyList<string> SearchModes { get; } = new[] { "Message", "Author", "Added/removed text" };

    /// <summary>Index into <see cref="SearchModes"/>, same order as <see cref="LogSearchMode"/>.</summary>
    [ObservableProperty] private int _searchModeIndex;

    public string SearchWatermark => (LogSearchMode)SearchModeIndex switch
    {
        LogSearchMode.Author => "Author name or e-mail…",
        LogSearchMode.ChangedText => "Text added or removed by a commit (e.g. a function name)…",
        _ => "Search commit messages…",
    };

    partial void OnSearchModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SearchWatermark));
        if (!string.IsNullOrWhiteSpace(SearchText)) _searchDebounce();
    }

    private LogSearchMode CurrentSearchMode => (LogSearchMode)Math.Clamp(SearchModeIndex, 0, SearchModes.Count - 1);

    // ---- compare -------------------------------------------------------------------------------

    [RelayCommand]
    private async Task CompareBranchesAsync()
    {
        if (Repo == null || Owner == null) return;
        var refNames = LocalBranches.Select(branch => branch.Name)
            .Concat(RemoteBranches.Select(branch => branch.Name))
            .Concat(Tags.Select(tag => tag.Name))
            .Distinct()
            .ToList();
        if (refNames.Count < 2) { StatusText = "Need at least two branches or tags to compare."; return; }

        var currentBranch = await Repo.GetCurrentBranchAsync();
        var defaultBase = new[] { "main", "master", "origin/main", "origin/master" }.FirstOrDefault(refNames.Contains) ?? refNames[0];
        var defaultTarget = currentBranch != null && currentBranch != defaultBase ? currentBranch : refNames.First(name => name != defaultBase);

        var baseField = new Dialogs.Field { Label = "Base (where the changes would go, e.g. main)", Choices = refNames, Value = defaultBase };
        var targetField = new Dialogs.Field { Label = "Compare with (e.g. a feature or release branch)", Choices = refNames, Value = defaultTarget };
        if (!await Dialogs.FormAsync(Owner, "Compare branches", null, new[] { baseField, targetField }, "Compare",
                () => baseField.Value != targetField.Value)) return;
        await OpenCompareWindowAsync(baseField.Value, targetField.Value);
    }

    [RelayCommand]
    private async Task CompareWithCurrentAsync(BranchItemViewModel? branch)
    {
        if (branch == null || Repo == null) return;
        var current = await Repo.GetCurrentBranchAsync() ?? "HEAD";
        await OpenCompareWindowAsync(current, branch.Name);
    }

    /// <summary>Two selected commits: older → newer. One commit: that commit → HEAD.</summary>
    [RelayCommand]
    private async Task CompareCommitsAsync(CommitRowViewModel? row)
    {
        if (Repo == null) return;
        if (SelectedCommits.Count == 2)
        {
            var ordered = SelectedCommits.OrderByDescending(selectedRow => Commits.IndexOf(selectedRow)).ToList(); // oldest first
            await OpenCompareWindowAsync(ordered[0].Commit.Sha, ordered[1].Commit.Sha, ordered[0].ShortSha, ordered[1].ShortSha);
        }
        else if (row != null)
        {
            await OpenCompareWindowAsync(row.Commit.Sha, "HEAD", row.ShortSha, "HEAD");
        }
    }

    private async Task OpenCompareWindowAsync(string baseRef, string targetRef, string? baseLabel = null, string? targetLabel = null)
    {
        if (Repo == null || Owner == null) return;
        var compareViewModel = new CompareViewModel(Repo, baseRef, targetRef, baseLabel, targetLabel);
        compareViewModel.ShowInGraphRequested += SelectCommitBySha;
        var compareWindow = new CompareWindow { DataContext = compareViewModel };
        compareWindow.Show(Owner);
        await compareViewModel.LoadAsync();
    }

    // ---- signatures ----------------------------------------------------------------------------

    /// <summary>Adds the signature line to the commit details once verification finishes.</summary>
    private async Task AppendSignatureAsync(CommitRowViewModel row)
    {
        if (Repo == null) return;
        try
        {
            var signature = await Repo.GetSignatureAsync(row.Commit.Sha);
            if (SelectedCommit != row) return;
            var signer = signature.IsSigned && signature.Signer.Length > 0 ? $" — {signature.Signer}" : "";
            var key = signature.IsSigned && signature.Key.Length > 0 ? $" (key {signature.Key})" : "";
            DetailsText += $"\nSignature: {signature.Description}{signer}{key}";
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Signature check failed", ex);
        }
    }
}
