using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.App.Services;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed class ReflogRowViewModel
{
    public required ReflogEntry Entry { get; init; }
    public required bool Reachable { get; init; }
    public string Selector => Entry.Selector;
    public string Date => Entry.Date == default ? "" : Entry.Date.ToString("yyyy-MM-dd HH:mm:ss");
    public string Action => Entry.Action;
    public string Subject => Entry.Subject;
    public string ShortSha => Entry.ShortSha;
    public string Kind => Entry.Kind;
    public string LostMark => Reachable ? "" : "not on any branch";

    public IBrush KindBrush => Entry.Kind switch
    {
        "commit" => Palette.Brush("#89D185"),
        "rebase" => Palette.Brush("#C586C0"),
        "reset" => Palette.Brush("#F48771"),
        "checkout" => Palette.Brush("#4FC1FF"),
        "merge" or "pull" => Palette.Brush("#D7BA7D"),
        "cherry-pick" => Palette.Brush("#4EC9B0"),
        _ => Palette.Brush("#9E9E9E"),
    };
}

/// <summary>Reflog browser: find and restore commits lost by reset, rebase or branch deletion.</summary>
public sealed partial class ReflogViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Repository _repo;

    public ReflogViewModel(MainViewModel main, Repository repo)
    {
        _main = main;
        _repo = repo;
    }

    public Window? Window { get; set; }
    public ObservableCollection<ReflogRowViewModel> Entries { get; } = new();
    public ObservableCollection<string> Refs { get; } = new();

    [ObservableProperty] private string _refName = "HEAD";
    [ObservableProperty] private ReflogRowViewModel? _selected;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _onlyLost;

    public async Task LoadAsync()
    {
        if (Refs.Count == 0)
        {
            Refs.Add("HEAD");
            foreach (var r in (await _repo.GetRefsAsync()).Where(r => r.Kind == RefKind.LocalBranch))
                Refs.Add(r.FullName);
            OnPropertyChanged(nameof(RefName)); // let the combo box pick up the selection now that it has items
        }
        await ReloadAsync();
    }

    partial void OnRefNameChanged(string value) => _ = ReloadAsync();
    partial void OnOnlyLostChanged(bool value) => _ = ReloadAsync();

    private async Task ReloadAsync()
    {
        try
        {
            var entries = await _repo.GetReflogAsync(RefName);
            // Commits not reachable from any branch, tag or remote are the ones you might want back.
            var reachable = await ReachableAsync(entries.Select(e => e.Sha).Distinct().ToList());
            Entries.Clear();
            foreach (var e in entries)
            {
                var row = new ReflogRowViewModel { Entry = e, Reachable = reachable.Contains(e.Sha) };
                if (OnlyLost && row.Reachable) continue;
                Entries.Add(row);
            }
            var lost = entries.Select(e => e.Sha).Distinct().Count(s => !reachable.Contains(s));
            Status = $"{entries.Count} entries · {lost} commit(s) not on any branch. Right-click an entry to restore it.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task<HashSet<string>> ReachableAsync(List<string> shas)
    {
        var set = new HashSet<string>();
        if (shas.Count == 0) return set;
        // Everything reachable from refs (not from the reflog) among the candidates.
        var r = await _repo.RunRawAsync(new[] { "rev-list", "--branches", "--tags", "--remotes", "--max-count=20000" });
        var all = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        foreach (var s in shas) if (all.Contains(s)) set.Add(s);
        return set;
    }

    private async Task RunAsync(string what, Func<Task> action)
    {
        try
        {
            await action();
            Status = what + " — done";
            await _main.RefreshAllAsync();
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            if (Window != null) await Dialogs.ShowMessageAsync(Window, what + " failed", ex.Message, isError: true);
        }
    }

    [RelayCommand]
    private async Task NewBranchAsync(ReflogRowViewModel? row)
    {
        row ??= Selected;
        if (row == null || Window == null) return;
        var name = new Dialogs.Field { Label = "Branch name", Value = "restored-" + row.ShortSha };
        var checkout = new Dialogs.Field { Label = "Check out the new branch", IsCheckbox = true };
        if (!await Dialogs.FormAsync(Window, "Restore as new branch", $"{row.Selector}: {row.Action}\n{row.Subject}", new[] { name, checkout }, "Create",
                () => name.Value.Trim().Length > 0)) return;
        await RunAsync("Create branch", () => _repo.CreateBranchAsync(name.Value.Trim(), row.Entry.Sha, checkout.Checked));
    }

    [RelayCommand]
    private async Task ResetHereAsync(ReflogRowViewModel? row)
    {
        row ??= Selected;
        if (row == null || Window == null) return;
        var branch = await _repo.GetCurrentBranchAsync() ?? "detached HEAD";
        var mode = new Dialogs.Field
        {
            Label = "Mode",
            Choices = new[] { "Keep my uncommitted changes (--keep)", "Hard: discard uncommitted changes (--hard)", "Soft: keep everything staged (--soft)" },
            Value = "Keep my uncommitted changes (--keep)",
        };
        if (!await Dialogs.FormAsync(Window, "Undo to this point",
                $"Move '{branch}' back to {row.Selector} ({row.ShortSha}):\n{row.Action}\n\nUse this to undo a rebase, reset or merge.", new[] { mode }, "Reset")) return;
        var m = mode.Value.StartsWith("Hard") ? ResetMode.Hard : mode.Value.StartsWith("Soft") ? ResetMode.Soft : ResetMode.Keep;
        await RunAsync("Reset", () => _repo.ResetAsync(row.Entry.Sha, m));
    }

    [RelayCommand]
    private Task CheckoutAsync(ReflogRowViewModel? row)
    {
        row ??= Selected;
        return row == null ? Task.CompletedTask : RunAsync("Checkout", () => _repo.CheckoutDetachedAsync(row.Entry.Sha));
    }

    [RelayCommand]
    private async Task CherryPickAsync(ReflogRowViewModel? row)
    {
        row ??= Selected;
        if (row == null) return;
        await RunAsync("Cherry-pick", async () => await _repo.CherryPickAsync(new[] { row.Entry.Sha }));
    }

    [RelayCommand]
    private void ShowInGraph(ReflogRowViewModel? row)
    {
        row ??= Selected;
        if (row != null) _main.SelectCommitBySha(row.Entry.Sha);
    }

    [RelayCommand]
    private async Task CopyShaAsync(ReflogRowViewModel? row)
    {
        row ??= Selected;
        if (row == null || Window?.Clipboard == null) return;
        await Window.Clipboard.SetTextAsync(row.Entry.Sha);
        Status = "Copied " + row.Entry.Sha;
    }
}
