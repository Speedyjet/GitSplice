using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.Core;
using GitSplice.Core.GitHub;
using GitSplice.Core.Parsing;

namespace GitSplice.App.ViewModels;

public sealed class PullRequestItemViewModel
{
    public required PullRequest Pr { get; init; }
    public required MainViewModel Owner { get; init; }
    public string Title => $"#{Pr.Number} {Pr.Title}";
    public string Branches => $"{Pr.Head.Label.Split(':').Last()} → {Pr.Base.Ref}";
    public string Meta => $"{Pr.User?.Login} · updated {Pr.UpdatedAt.ToLocalTime():yyyy-MM-dd}{(Pr.Draft ? " · draft" : "")}";
    public IBrush StateBrush => Pr.Draft ? Palette.StatusUntracked : Palette.StatusAdded;
    public string ToolTip => $"{Pr.Title}\n{Pr.Head.Label} → {Pr.Base.Label}\n{Pr.HtmlUrl}";
}

public sealed class PrFileViewModel
{
    public required PullRequestFile File { get; init; }
    public string Name => System.IO.Path.GetFileName(File.FileName);
    public string Directory => System.IO.Path.GetDirectoryName(File.FileName)?.Replace('\\', '/') ?? "";
    public string Stats => $"+{File.Additions} −{File.Deletions}";
    public string Letter => File.Status switch
    {
        "added" => "A",
        "removed" => "D",
        "renamed" => "R",
        "copied" => "C",
        _ => "M",
    };
    public IBrush LetterBrush => Letter switch
    {
        "A" => Palette.StatusAdded,
        "D" => Palette.StatusDeleted,
        "R" or "C" => Palette.StatusRenamed,
        _ => Palette.StatusModified,
    };
}

public sealed class PrCommentViewModel
{
    public required PullRequestComment Comment { get; init; }
    public string Header => $"{Comment.User?.Login} · {Comment.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}" +
                            (Comment.Path != null ? $" · {Comment.Path}{(Comment.Line != null ? ":" + Comment.Line : "")}" : "");
    public string Body => Comment.Body;
    public bool IsCodeComment => Comment.Path != null;
}

/// <summary>Details of one pull request: description, changed files with diffs, conversation, actions.</summary>
public sealed partial class PullRequestViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Repository _repo;
    private readonly GitHubClient _gitHub;
    private readonly GitHubRepoRef _target;

    public PullRequestViewModel(MainViewModel main, Repository repo, GitHubClient gitHub, GitHubRepoRef target, int number)
    {
        _main = main;
        _repo = repo;
        _gitHub = gitHub;
        _target = target;
        Number = number;
    }

    public Window? Window { get; set; }
    public int Number { get; }
    public ObservableCollection<PrFileViewModel> Files { get; } = new();
    public ObservableCollection<PrCommentViewModel> Comments { get; } = new();
    public IReadOnlyList<string> MergeMethods { get; } = new[] { "merge", "squash", "rebase" };

    [ObservableProperty] private PullRequest? _pr;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _body = "";
    [ObservableProperty] private PrFileViewModel? _selectedFile;
    [ObservableProperty] private DiffViewModel? _diff;
    [ObservableProperty] private string _newComment = "";
    [ObservableProperty] private string _status = "Loading…";
    [ObservableProperty] private string _mergeMethod = "merge";
    [ObservableProperty] private bool _canMerge;
    [ObservableProperty] private bool _isBusy;

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var pr = await _gitHub.GetPullRequestAsync(_target, Number);
            Pr = pr;
            Title = $"#{pr.Number} {pr.Title}";
            var state = pr.Merged ? "merged" : pr.State == "closed" ? "closed" : pr.Draft ? "draft" : "open";
            var mergeable = pr.Mergeable switch { true => "can be merged", false => "has conflicts", null => "mergeability being checked" };
            Summary = $"{state} · {pr.User?.Login} wants to merge {pr.Commits} commit(s) from {pr.Head.Label} into {pr.Base.Label} · " +
                      $"{pr.ChangedFiles} file(s), +{pr.Additions} −{pr.Deletions} · {mergeable}";
            Body = string.IsNullOrWhiteSpace(pr.Body) ? "(no description)" : pr.Body!;
            CanMerge = pr.State == "open" && !pr.Merged && !pr.Draft;

            var files = await _gitHub.GetPullRequestFilesAsync(_target, Number);
            Files.Clear();
            foreach (var file in files) Files.Add(new PrFileViewModel { File = file });
            SelectedFile = Files.FirstOrDefault();

            await LoadCommentsAsync();
            Status = $"Loaded from {_target.FullName}";
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { IsBusy = false; }
    }

    private async Task LoadCommentsAsync()
    {
        var comments = await _gitHub.GetAllCommentsAsync(_target, Number);
        Comments.Clear();
        foreach (var comment in comments) Comments.Add(new PrCommentViewModel { Comment = comment });
    }

    partial void OnSelectedFileChanged(PrFileViewModel? value)
    {
        if (value == null) { Diff = null; return; }
        var file = value.File;
        if (file.Patch == null)
        {
            Diff = new DiffViewModel { Title = file.FileName, Source = DiffSource.Commit, Message = "GitHub does not provide a diff for this file (binary or too large)." };
            return;
        }
        var oldPath = file.PreviousFileName ?? file.FileName;
        var text = $"diff --git a/{oldPath} b/{file.FileName}\n--- {(file.Status == "added" ? "/dev/null" : "a/" + oldPath)}\n+++ {(file.Status == "removed" ? "/dev/null" : "b/" + file.FileName)}\n{file.Patch}\n";
        var diff = DiffParser.Parse(text).FirstOrDefault();
        Diff = DiffViewModel.Create($"{file.FileName}  ({value.Stats})", diff, DiffSource.Commit, null);
    }

    [RelayCommand]
    private async Task RefreshAsync() => await LoadAsync();

    [RelayCommand]
    private async Task AddCommentAsync()
    {
        if (string.IsNullOrWhiteSpace(NewComment)) return;
        IsBusy = true;
        try
        {
            await _gitHub.AddCommentAsync(_target, Number, NewComment.Trim());
            NewComment = "";
            await LoadCommentsAsync();
            Status = "Comment posted";
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CheckoutAsync()
    {
        try
        {
            IsBusy = true;
            await _repo.CheckoutPullRequestAsync(_target.RemoteName, Number);
            Status = $"Checked out as pr/{Number}";
            await _main.RefreshAllAsync();
        }
        catch (Exception ex) { await ShowError("Check out PR", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CheckoutInWorktreeAsync()
    {
        if (Window == null) return;
        var path = await Dialogs.PromptAsync(Window, "Open PR in a new worktree", "Folder for the worktree:", _repo.SuggestWorktreePath($"pr-{Number}"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            IsBusy = true;
            await _repo.CheckoutPullRequestInWorktreeAsync(_target.RemoteName, Number, path.Trim());
            Status = $"Worktree created at {path}";
            if (await Dialogs.ConfirmAsync(Window, "Worktree created", $"PR #{Number} is checked out in\n{path}\n\nSwitch GitSplice to it?", "Switch"))
            {
                Window.Close();
                await _main.OpenRepositoryAsync(path.Trim());
            }
            else await _main.RefreshAllAsync();
        }
        catch (Exception ex) { await ShowError("Open PR in worktree", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task MergeAsync()
    {
        if (Window == null || Pr == null) return;
        if (!await Dialogs.ConfirmAsync(Window, "Merge pull request",
                $"Merge #{Number} \"{Pr.Title}\" into {Pr.Base.Ref} on GitHub using '{MergeMethod}'?", "Merge", destructive: true)) return;
        try
        {
            IsBusy = true;
            await _gitHub.MergePullRequestAsync(_target, Number, MergeMethod);
            Status = "Merged on GitHub — fetching";
            await _repo.FetchAsync(_target.RemoteName);
            await LoadAsync();
            await _main.RefreshAllAsync();
            await _main.RefreshPullRequestsAsync();
        }
        catch (Exception ex) { await ShowError("Merge", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenInBrowser()
    {
        if (Pr == null) return;
        try { Process.Start(new ProcessStartInfo(Pr.HtmlUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task ShowError(string what, Exception ex)
    {
        Status = $"{what} failed";
        if (Window != null) await Dialogs.ShowMessageAsync(Window, what + " failed", ex.Message, isError: true);
    }
}
