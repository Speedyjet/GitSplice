using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);

        var commits = this.FindControl<ListBox>("CommitList")!;
        commits.SelectionChanged += (_, _) =>
        {
            if (Vm is { } vm) vm.SelectedCommits = commits.SelectedItems?.OfType<CommitRowViewModel>().ToList() ?? new();
        };

        var unstaged = this.FindControl<ListBox>("UnstagedList")!;
        unstaged.SelectionChanged += async (_, _) =>
        {
            if (Vm is { } vm) await vm.SelectUnstagedAsync(unstaged.SelectedItems?.OfType<FileItemViewModel>().ToList() ?? new());
        };
        unstaged.DoubleTapped += (_, _) => Vm?.StageSelectedCommand.Execute(null);
        unstaged.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) { Vm?.StageSelectedCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Delete) { Vm?.DiscardSelectedCommand.Execute(null); e.Handled = true; }
        };

        var staged = this.FindControl<ListBox>("StagedList")!;
        staged.SelectionChanged += async (_, _) =>
        {
            if (Vm is { } vm) await vm.SelectStagedAsync(staged.SelectedItems?.OfType<FileItemViewModel>().ToList() ?? new());
        };
        staged.DoubleTapped += (_, _) => Vm?.UnstageSelectedCommand.Execute(null);
        staged.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space or Key.Delete) { Vm?.UnstageSelectedCommand.Execute(null); e.Handled = true; }
        };

        var conflicts = this.FindControl<ListBox>("ConflictList")!;
        conflicts.SelectionChanged += async (_, _) =>
        {
            if (Vm is { } vm) await vm.SelectConflictAsync(conflicts.SelectedItem as FileItemViewModel);
        };
        conflicts.DoubleTapped += (_, _) =>
        {
            if (conflicts.SelectedItem is FileItemViewModel file) Vm?.ResolveConflictCommand.Execute(file);
        };

        var worktrees = this.FindControl<ListBox>("WorktreeList")!;
        worktrees.DoubleTapped += (_, _) =>
        {
            if (worktrees.SelectedItem is WorktreeItemViewModel worktree) Vm?.SwitchWorktreeCommand.Execute(worktree);
        };

        var branches = this.FindControl<ListBox>("LocalBranchList")!;
        branches.DoubleTapped += (_, _) =>
        {
            if (branches.SelectedItem is BranchItemViewModel branch) Vm?.CheckoutBranchCommand.Execute(branch);
        };
        branches.SelectionChanged += (_, _) =>
        {
            if (branches.SelectedItem is BranchItemViewModel branch) ScrollToCommit(commits, branch.Ref.Sha);
        };

        var remotes = this.FindControl<ListBox>("RemoteBranchList")!;
        remotes.SelectionChanged += (_, _) =>
        {
            if (remotes.SelectedItem is BranchItemViewModel branch) ScrollToCommit(commits, branch.Ref.Sha);
        };

        var prs = this.FindControl<ListBox>("PullRequestList")!;
        prs.DoubleTapped += (_, _) =>
        {
            if (prs.SelectedItem is PullRequestItemViewModel pullRequest) Vm?.OpenPullRequestCommand.Execute(pullRequest);
        };

        var recent = this.FindControl<ListBox>("RecentList")!;
        recent.DoubleTapped += (_, _) =>
        {
            if (recent.SelectedItem is string path) Vm?.OpenRecentCommand.Execute(path);
        };

        var commitBox = this.FindControl<TextBox>("CommitMessageBox")!;
        // TextBox handles Enter itself (AcceptsReturn), so listen in the tunnel phase.
        commitBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                Vm?.CommitCommand.Execute(null);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var commandBox = this.FindControl<TextBox>("CommandBox")!;
        commandBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Vm?.RunCommandCommand.Execute(null); e.Handled = true; }
        };

        var output = this.FindControl<ListBox>("OutputList")!;
        if (output.Items is System.Collections.Specialized.INotifyCollectionChanged incc)
        {
            incc.CollectionChanged += (_, _) =>
            {
                var count = output.ItemCount;
                if (count > 0) output.ScrollIntoView(count - 1);
            };
        }

        Activated += async (_, _) => { if (Vm is { } vm) await vm.OnWindowActivatedAsync(); };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void ScrollToCommit(ListBox commits, string sha)
    {
        if (Vm is not { } vm) return;
        var row = vm.Commits.FirstOrDefault(candidate => candidate.Commit.Sha == sha);
        if (row == null) return;
        vm.SelectedCommit = row;
        commits.ScrollIntoView(row);
    }
}
