using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

/// <summary>
/// git bisect: binary search for the commit that broke something. The user tests the commit
/// git checks out and answers Good / Bad / Skip until one commit is left.
/// </summary>
public sealed partial class MainViewModel
{
    private BisectState _bisectState = BisectState.Inactive;

    [ObservableProperty] private bool _isBisecting;
    [ObservableProperty] private bool _isBisectWaitingForAnswer;
    [ObservableProperty] private bool _isBisectFinished;
    [ObservableProperty] private string _bisectText = "";

    private void ApplyBisectState(BisectState state)
    {
        _bisectState = state;
        IsBisecting = state.IsActive;
        IsBisectFinished = state.IsFinished;
        IsBisectWaitingForAnswer = state.IsActive && !state.IsFinished && !state.OnlySkippedCommitsLeft;
        BisectText = DescribeBisect(state);
    }

    private string DescribeBisect(BisectState state)
    {
        if (!state.IsActive) return "";
        if (state.IsFinished)
        {
            var subject = Commits.FirstOrDefault(row => row.Commit.Sha == state.FirstBadSha)?.Subject;
            return $"Bisect found it: {Short(state.FirstBadSha)}{(subject != null ? $" \"{subject}\"" : "")} is the first bad commit.";
        }
        if (state.OnlySkippedCommitsLeft)
            return $"Bisect cannot narrow it down further: only skipped commits are left. The first bad commit is one of {state.SkippedShas.Count + 1}.";
        if (state.NeedsBothEnds)
            return "Bisect started: mark one commit Good and one Bad (right-click a commit) to begin.";
        return $"Bisect: test commit {Short(state.CurrentSha)} (checked out), then answer. " +
               $"{state.CandidatesLeft} candidate(s) left, about {state.StepsLeft} more step(s).";
    }

    private static IEnumerable<(string Sha, RefBadge Badge)> BisectBadges(BisectState state)
    {
        if (!state.IsActive) yield break;
        if (state.BadSha != null && state.BadSha != state.FirstBadSha)
            yield return (state.BadSha, new RefBadge { Text = "✗ bad", Background = Palette.StatusConflict, ToolTip = "bisect: marked bad (broken)" });
        foreach (var good in state.GoodShas)
            yield return (good, new RefBadge { Text = "✓ good", Background = Palette.Res("GsGreen", "#3C8A3C"), ToolTip = "bisect: marked good (works)" });
        foreach (var skipped in state.SkippedShas)
            yield return (skipped, new RefBadge { Text = "skipped", Background = Palette.StatusUntracked, ToolTip = "bisect: skipped (cannot be tested)" });
        if (state.FirstBadSha != null)
            yield return (state.FirstBadSha, new RefBadge { Text = "first bad commit", Background = Palette.StatusConflict, Weight = Avalonia.Media.FontWeight.Bold });
        else if (state.CurrentSha != null)
            yield return (state.CurrentSha, new RefBadge { Text = "▶ testing", Background = Palette.StatusRenamed, Weight = Avalonia.Media.FontWeight.Bold });
    }

    /// <summary>Repository menu: asks for a broken and a working revision.</summary>
    [RelayCommand]
    private async Task StartBisectDialogAsync()
    {
        if (Repo == null || Owner == null) return;
        var tagNames = Tags.Select(tag => tag.Name).ToList();
        var bad = new Dialogs.Field { Label = "Broken (bad) revision", Value = "HEAD" };
        var good = new Dialogs.Field
        {
            Label = "Last revision that worked (good): a tag, branch or SHA",
            Value = tagNames.FirstOrDefault() ?? "",
            Hint = "v1.0, main~20, 5c49510f…",
        };
        if (!await Dialogs.FormAsync(Owner, "Find the commit that broke something (bisect)",
                "Git checks out commits between the two for you to test. Answer Good or Bad for each; it halves the range every time.",
                new[] { bad, good }, "Start bisect",
                () => bad.Value.Trim().Length > 0 && good.Value.Trim().Length > 0)) return;
        await StartBisectAsync(bad.Value.Trim(), good.Value.Trim());
    }

    /// <summary>Commit menu: two selected commits = newer is bad, older is good; one = this is good, HEAD is bad.</summary>
    [RelayCommand]
    private async Task StartBisectFromCommitAsync(CommitRowViewModel? row)
    {
        if (Repo == null || Owner == null) return;
        string badRevision, goodRevision, explanation;
        if (SelectedCommits.Count == 2)
        {
            var ordered = SelectedCommits.OrderByDescending(selectedRow => Commits.IndexOf(selectedRow)).ToList(); // oldest first
            goodRevision = ordered[0].Commit.Sha;
            badRevision = ordered[1].Commit.Sha;
            explanation = $"Good (works): {ordered[0].ShortSha} {ordered[0].Subject}\nBad (broken): {ordered[1].ShortSha} {ordered[1].Subject}";
        }
        else if (row != null)
        {
            goodRevision = row.Commit.Sha;
            badRevision = "HEAD";
            explanation = $"Good (works): {row.ShortSha} {row.Subject}\nBad (broken): HEAD";
        }
        else return;

        if (!await Dialogs.ConfirmAsync(Owner, "Start bisect",
                explanation + "\n\nGit will check out commits in between (detached HEAD) for you to test. " +
                "Commit or stash your changes first. Stop bisect returns you to your branch.",
                "Start bisect")) return;
        await StartBisectAsync(badRevision, goodRevision);
    }

    private async Task StartBisectAsync(string badRevision, string goodRevision)
    {
        if (Repo == null) return;
        try
        {
            IsBusy = true;
            await Repo.BisectStartAsync(badRevision, goodRevision);
        }
        catch (Exception ex) { await ShowErrorAsync("Start bisect", ex); }
        finally { IsBusy = false; }
        await RefreshAllAsync();
    }

    [RelayCommand] private Task BisectGoodAsync() => MarkBisectAsync(BisectMark.Good);
    [RelayCommand] private Task BisectBadAsync() => MarkBisectAsync(BisectMark.Bad);
    [RelayCommand] private Task BisectSkipAsync() => MarkBisectAsync(BisectMark.Skip);

    /// <summary>Marks a specific commit from the graph (for example to add a second good commit).</summary>
    [RelayCommand] private Task MarkCommitGoodAsync(CommitRowViewModel? row) => MarkBisectAsync(BisectMark.Good, row?.Commit.Sha);
    [RelayCommand] private Task MarkCommitBadAsync(CommitRowViewModel? row) => MarkBisectAsync(BisectMark.Bad, row?.Commit.Sha);

    private async Task MarkBisectAsync(BisectMark mark, string? revision = null)
    {
        if (Repo == null) return;
        try
        {
            IsBusy = true;
            await Repo.BisectMarkAsync(mark, revision);
        }
        catch (Exception ex) { await ShowErrorAsync("Bisect", ex); }
        finally { IsBusy = false; }
        await RefreshAllAsync();
        if (_bisectState.FirstBadSha != null) SelectCommitBySha(_bisectState.FirstBadSha);
    }

    [RelayCommand]
    private void ShowFirstBadCommit()
    {
        if (_bisectState.FirstBadSha != null) SelectCommitBySha(_bisectState.FirstBadSha);
    }

    [RelayCommand]
    private async Task StopBisectAsync()
    {
        if (Repo == null) return;
        try
        {
            IsBusy = true;
            await Repo.BisectResetAsync();
            StatusText = "Bisect stopped; back on your branch.";
        }
        catch (Exception ex) { await ShowErrorAsync("Stop bisect", ex); }
        finally { IsBusy = false; }
        await RefreshAllAsync();
    }
}
