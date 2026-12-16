using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.App.Views;
using GitSplice.Core;
using GitSplice.Core.GitHub;

namespace GitSplice.App.ViewModels;

public sealed partial class MainViewModel
{
    private string? _gitHubToken;
    private bool _triedGitCredential;
    private List<GitHubRepoRef> _gitHubRemotes = new();

    public ObservableCollection<PullRequestItemViewModel> PullRequests { get; } = new();
    [ObservableProperty] private GitHubRepoRef? _gitHubRepo;
    [ObservableProperty] private bool _hasGitHub;
    [ObservableProperty] private string _pullRequestStatus = "";

    private async Task<GitHubClient> GetGitHubClientAsync(bool allowPrompt)
    {
        _gitHubToken ??= TokenStore.Unprotect(_settings.GitHubTokenProtected);
        if (_gitHubToken == null && Repo != null && (!_triedGitCredential || allowPrompt))
        {
            _triedGitCredential = true;
            try { _gitHubToken = await GitHubAuth.GetTokenFromGitAsync(_runner, Repo.WorkTree, allowPrompt); }
            catch { }
        }
        return new GitHubClient(_gitHubToken);
    }

    [RelayCommand]
    public async Task RefreshPullRequestsAsync()
    {
        if (Repo == null) return;
        try
        {
            _gitHubRemotes = await Repo.GetGitHubRemotesAsync();
            GitHubRepo = _gitHubRemotes.FirstOrDefault();
            HasGitHub = GitHubRepo != null;
            PullRequests.Clear();
            if (GitHubRepo == null) { PullRequestStatus = ""; return; }
            PullRequestStatus = "Loading…";
            var gitHub = await GetGitHubClientAsync(allowPrompt: false);
            var prs = await gitHub.ListPullRequestsAsync(GitHubRepo);
            foreach (var pr in prs) PullRequests.Add(new PullRequestItemViewModel { Pr = pr, Owner = this });
            PullRequestStatus = prs.Count == 0 ? $"No open pull requests in {GitHubRepo.FullName}" : $"{prs.Count} open in {GitHubRepo.FullName}";
        }
        catch (GitHubException ex) when (ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized)
        {
            PullRequestStatus = "Sign in to GitHub to see pull requests (click 🔑).";
        }
        catch (Exception ex)
        {
            PullRequestStatus = "GitHub: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task GitHubSignInAsync()
    {
        if (Owner == null || Repo == null) return;
        var token = new Dialogs.Field
        {
            Label = "Personal access token (leave empty to use your normal git sign-in via Git Credential Manager)",
            Hint = "github_pat_… or ghp_…",
        };
        if (!await Dialogs.FormAsync(Owner, "Sign in to GitHub",
                "GitSplice talks to the GitHub API for pull requests. A fine-grained token needs 'Pull requests: read and write' and 'Contents: read' on the repository. " +
                "The token is stored encrypted for your Windows user.", new[] { token }, "Sign in")) return;

        if (!string.IsNullOrWhiteSpace(token.Value))
        {
            _gitHubToken = token.Value.Trim();
            _settings.GitHubTokenProtected = TokenStore.Protect(_gitHubToken);
            _settings.Save();
        }
        else
        {
            _gitHubToken = null;
            _settings.GitHubTokenProtected = null;
            _settings.Save();
        }
        try
        {
            var gitHub = await GetGitHubClientAsync(allowPrompt: true);
            var user = await gitHub.GetCurrentUserAsync();
            StatusText = $"Signed in to GitHub as {user.Login}";
        }
        catch (Exception ex)
        {
            await ShowErrorAsync("GitHub sign-in", ex);
        }
        await RefreshPullRequestsAsync();
    }

    [RelayCommand]
    private async Task OpenPullRequestAsync(PullRequestItemViewModel? item)
    {
        if (item == null || Repo == null || Owner == null || GitHubRepo == null) return;
        var gitHub = await GetGitHubClientAsync(allowPrompt: false);
        var vm = new PullRequestViewModel(this, Repo, gitHub, GitHubRepo, item.Pr.Number);
        var win = new PullRequestWindow { DataContext = vm };
        vm.Window = win;
        win.Show(Owner);
        await vm.LoadAsync();
    }

    [RelayCommand]
    private async Task CreatePullRequestAsync()
    {
        if (Repo == null || Owner == null) return;
        if (GitHubRepo == null)
        {
            await Dialogs.ShowMessageAsync(Owner, "Create pull request", "None of this repository's remotes points to GitHub.");
            return;
        }
        try
        {
            var branch = await Repo.GetCurrentBranchAsync();
            if (branch == null) { await Dialogs.ShowMessageAsync(Owner, "Create pull request", "Check out the branch you want to propose first."); return; }
            var head = (await Repo.GetRefsAsync()).First(gitRef => gitRef.IsHead);

            // The branch must be on GitHub with all local commits pushed.
            if (head.Upstream == null || head.UpstreamGone || head.Ahead > 0)
            {
                var reason = head.Upstream == null || head.UpstreamGone
                    ? $"'{branch}' has not been pushed yet."
                    : $"'{branch}' has {head.Ahead} commit(s) that are not pushed.";
                if (!await Dialogs.ConfirmAsync(Owner, "Push first", reason + " Push it now?", "Push")) return;
                await PushBranchAsync(head);
                head = (await Repo.GetRefsAsync()).First(gitRef => gitRef.IsHead);
                if (head.Upstream == null || head.Ahead > 0) return;
            }

            var gitHub = await GetGitHubClientAsync(allowPrompt: true);
            var info = await gitHub.GetRepositoryAsync(GitHubRepo);
            var upstreamRemote = head.Upstream!.Split('/', 2)[0];
            var remoteBranch = head.Upstream.Split('/', 2)[1];
            var headRepo = _gitHubRemotes.FirstOrDefault(gitHubRepo => gitHubRepo.RemoteName == upstreamRemote);
            var headSpec = headRepo != null && headRepo.FullName != GitHubRepo.FullName ? $"{headRepo.Owner}:{remoteBranch}" : remoteBranch;

            var lastMessage = await Repo.GetCommitMessageAsync("HEAD");
            var title = new Dialogs.Field { Label = "Title", Value = lastMessage.Split('\n')[0] };
            var bases = RemoteBranches.Where(remoteBranchItem => remoteBranchItem.Ref.RemoteName == GitHubRepo.RemoteName).Select(remoteBranchItem => remoteBranchItem.Ref.BranchNameOnRemote)
                                      .Where(branchName => branchName != remoteBranch).Distinct().ToList();
            if (!bases.Contains(info.DefaultBranch)) bases.Insert(0, info.DefaultBranch);
            var @base = new Dialogs.Field { Label = "Base branch (merge into)", Choices = bases, Value = info.DefaultBranch };
            var body = new Dialogs.Field { Label = "Description", Multiline = true, Value = string.Join('\n', lastMessage.Split('\n').Skip(1)).Trim() };
            var draft = new Dialogs.Field { Label = "Create as draft", IsCheckbox = true };
            if (!await Dialogs.FormAsync(Owner, "Create pull request", $"{GitHubRepo.FullName}: {headSpec} → base",
                    new[] { title, @base, body, draft }, "Create pull request", () => title.Value.Trim().Length > 0)) return;

            IsBusy = true;
            var pr = await gitHub.CreatePullRequestAsync(GitHubRepo, title.Value.Trim(), headSpec, @base.Value, body.Value, draft.Checked);
            IsBusy = false;
            StatusText = $"Created pull request #{pr.Number}";
            await RefreshPullRequestsAsync();
            var item = PullRequests.FirstOrDefault(pullRequest => pullRequest.Pr.Number == pr.Number);
            if (item != null) await OpenPullRequestAsync(item);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            await ShowErrorAsync("Create pull request", ex);
        }
    }

    // ---- file history, blame, reflog ------------------------------------------------------------

    [RelayCommand]
    private async Task ShowFileHistoryAsync(FileItemViewModel? file)
    {
        if (file == null || Repo == null || Owner == null) return;
        var vm = new FileHistoryViewModel(Repo, file.Path);
        vm.ShowInGraphRequested += SelectCommitBySha;
        var win = new FileHistoryWindow { DataContext = vm };
        win.Show(Owner);
        await vm.LoadAsync();
    }

    [RelayCommand]
    private async Task ShowReflogAsync()
    {
        if (Repo == null || Owner == null) return;
        var vm = new ReflogViewModel(this, Repo);
        var win = new ReflogWindow { DataContext = vm };
        vm.Window = win;
        win.Show(Owner);
        await vm.LoadAsync();
    }

    /// <summary>Selects a commit in the graph (if it is loaded) and brings the main window forward.</summary>
    public void SelectCommitBySha(string sha)
    {
        var row = Commits.FirstOrDefault(candidate => candidate.Commit.Sha == sha);
        if (row == null)
        {
            StatusText = "That commit is not shown in the graph (not reachable from any branch, or beyond the commit limit).";
            return;
        }
        SelectedCommit = row;
        Owner?.Activate();
    }
}
