using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed partial class RebaseItemViewModel : ObservableObject
{
    public RebasePlanItem Source { get; }

    public RebaseItemViewModel(RebasePlanItem source)
    {
        Source = source;
        _action = source.Action;
        _newMessage = source.NewMessage;
        _command = source.Command;
    }

    public static IReadOnlyList<RebaseAction> CommitActions { get; } = new[]
    {
        RebaseAction.Pick, RebaseAction.Reword, RebaseAction.Edit, RebaseAction.Squash, RebaseAction.Fixup, RebaseAction.Drop,
    };

    public IReadOnlyList<RebaseAction> Actions => CommitActions;

    [ObservableProperty] private RebaseAction _action;
    [ObservableProperty] private string? _newMessage;
    [ObservableProperty] private string? _command;
    [ObservableProperty] private bool _isGroupHead;
    [ObservableProperty] private string _groupInfo = "";
    [ObservableProperty] private bool _isDragTarget;

    public string Sha => Source.Sha;
    public string ShortSha => Source.ShortSha;
    public string Subject => Source.Subject;
    public string Author => Source.Author;
    public string Date => Source.Date == default ? "" : Source.Date.ToString("yyyy-MM-dd");
    public bool IsCommit => Source.IsCommit;
    public bool IsStep => !Source.IsCommit;
    public string BranchesText => Source.Branches.Count == 0 ? "" : string.Join(", ", Source.Branches);
    public bool HasBranches => Source.Branches.Count > 0;
    public string StepText => Source.Action switch
    {
        RebaseAction.Exec => "exec " + Command,
        RebaseAction.Break => "break (pause here)",
        _ => Source.Command ?? "",
    };

    public string DisplaySubject => Action == RebaseAction.Reword && !string.IsNullOrWhiteSpace(NewMessage)
        ? NewMessage!.Split('\n')[0] + "  (was: " + Subject + ")"
        : Subject;

    public IBrush ActionBrush => Action switch
    {
        RebaseAction.Pick => Palette.StatusAdded,
        RebaseAction.Reword => Palette.StatusRenamed,
        RebaseAction.Edit => Palette.StatusModified,
        RebaseAction.Squash or RebaseAction.Fixup => Palette.Pink,
        RebaseAction.Drop => Palette.StatusDeleted,
        _ => Palette.StatusUntracked,
    };

    public double RowOpacity => Action == RebaseAction.Drop ? 0.45 : 1.0;
    public TextDecorationCollection? Strike => Action == RebaseAction.Drop ? TextDecorations.Strikethrough : null;
    public Avalonia.Thickness Indent => Action is RebaseAction.Squash or RebaseAction.Fixup ? new Avalonia.Thickness(22, 0, 0, 0) : new Avalonia.Thickness(0);

    partial void OnActionChanged(RebaseAction value)
    {
        OnPropertyChanged(nameof(ActionBrush));
        OnPropertyChanged(nameof(RowOpacity));
        OnPropertyChanged(nameof(Strike));
        OnPropertyChanged(nameof(Indent));
        OnPropertyChanged(nameof(DisplaySubject));
    }

    partial void OnNewMessageChanged(string? value) => OnPropertyChanged(nameof(DisplaySubject));

    public RebasePlanItem ToPlanItem()
    {
        var item = Source.Clone();
        item.Action = Action;
        item.NewMessage = NewMessage;
        item.Command = Command;
        return item;
    }
}

public sealed partial class RebaseDialogViewModel : ObservableObject
{
    private readonly Repository _repo;
    private readonly RebasePlan _plan;
    private readonly Dictionary<string, string> _messageCache = new();

    public RebaseDialogViewModel(Repository repo, RebasePlan plan, string title, bool editingRunningRebase)
    {
        _repo = repo;
        _plan = plan;
        Title = title;
        IsEditingRunningRebase = editingRunningRebase;
        foreach (var item in plan.Items) Items.Add(Hook(new RebaseItemViewModel(item.Clone())));
        Selected = Items.FirstOrDefault(item => item.IsCommit);
        Revalidate();
    }

    private RebaseItemViewModel Hook(RebaseItemViewModel vm)
    {
        vm.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName is nameof(RebaseItemViewModel.Action) or nameof(RebaseItemViewModel.NewMessage) or nameof(RebaseItemViewModel.Command))
                Revalidate();
            if (e.PropertyName == nameof(RebaseItemViewModel.Action) && ReferenceEquals(sender, Selected))
                _ = UpdateMessageEditorAsync();
        };
        return vm;
    }

    public string Title { get; }
    public bool IsEditingRunningRebase { get; }
    public bool ShowOptions => !IsEditingRunningRebase;
    public string OkText => IsEditingRunningRebase ? "Save steps" : "Start rebase";
    public string Subtitle => IsEditingRunningRebase
        ? "These steps run after the current one. Commits are applied from top to bottom."
        : $"{Items.Count(item => item.IsCommit)} commit(s){(_plan.CurrentBranch != null ? " on " + _plan.CurrentBranch : "")}, " +
          $"replayed onto {(_plan.BaseSha == null ? "an empty root" : _plan.BaseSha[..8])}. Applied from top (oldest) to bottom (newest).";
    public bool HasMergeWarning => _plan.MergeCount > 0;
    public string MergeWarning => $"⚠ {_plan.MergeCount} merge commit(s) in this range will be flattened (their changes are kept, the merge commits are dropped).";

    public ObservableCollection<RebaseItemViewModel> Items { get; } = new();
    public IReadOnlyList<RebaseAction> Actions => RebaseItemViewModel.CommitActions;

    [ObservableProperty] private RebaseItemViewModel? _selected;
    [ObservableProperty] private string _validation = "";
    [ObservableProperty] private bool _isValid = true;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _autostash = true;
    [ObservableProperty] private bool _updateRefs = true;
    [ObservableProperty] private bool _keepDates;

    // Message editor for the selected row
    [ObservableProperty] private bool _showMessageEditor;
    [ObservableProperty] private string _messageEditorLabel = "";
    [ObservableProperty] private string _messageEditorText = "";
    private RebaseItemViewModel? _messageTarget;
    private bool _loadingMessage;

    partial void OnSelectedChanged(RebaseItemViewModel? value) => _ = UpdateMessageEditorAsync();

    partial void OnMessageEditorTextChanged(string value)
    {
        if (_loadingMessage || _messageTarget == null) return;
        _messageTarget.NewMessage = value;
    }

    private async Task<string> GetMessageAsync(string sha)
    {
        if (_messageCache.TryGetValue(sha, out var cached)) return cached;
        try { cached = await _repo.GetCommitMessageAsync(sha); }
        catch { cached = ""; }
        _messageCache[sha] = cached;
        return cached;
    }

    /// <summary>Index of the commit a squash/fixup row folds into (the nearest earlier non-dropped commit).</summary>
    private int GroupHeadIndex(int index)
    {
        for (int i = index; i >= 0; i--)
        {
            var action = Items[i].Action;
            if (action is RebaseAction.Pick or RebaseAction.Reword or RebaseAction.Edit) return i;
            if (!Items[i].IsCommit) return -1;
        }
        return -1;
    }

    private async Task UpdateMessageEditorAsync()
    {
        var selected = Selected;
        _messageTarget = null;
        ShowMessageEditor = false;
        if (selected == null || !selected.IsCommit) return;

        var index = Items.IndexOf(selected);
        RebaseItemViewModel? target = null;
        string label = "";
        string defaultText = "";

        if (selected.Action == RebaseAction.Reword)
        {
            target = selected;
            label = $"New message for {selected.ShortSha}";
            defaultText = await GetMessageAsync(selected.Sha);
        }
        else if (selected.Action is RebaseAction.Squash or RebaseAction.Fixup or RebaseAction.Pick or RebaseAction.Edit)
        {
            var headIdx = selected.Action is RebaseAction.Squash or RebaseAction.Fixup ? GroupHeadIndex(index) : index;
            if (headIdx < 0) return;
            var members = GroupMembers(headIdx);
            if (members.Count == 0) return; // plain pick without squashes: nothing to edit
            target = Items[headIdx];
            var squashes = members.Where(item => item.Action == RebaseAction.Squash).ToList();
            label = $"Message of the combined commit ({1 + members.Count} commits → 1)";
            var parts = new List<string> { await GetMessageAsync(target.Sha) };
            foreach (var squashed in squashes) parts.Add(await GetMessageAsync(squashed.Sha));
            defaultText = string.Join("\n\n", parts);
        }

        if (target == null || Selected != selected) return;
        _messageTarget = target;
        _loadingMessage = true;
        MessageEditorLabel = label;
        MessageEditorText = target.NewMessage ?? defaultText;
        _loadingMessage = false;
        ShowMessageEditor = true;
    }

    private List<RebaseItemViewModel> GroupMembers(int headIdx)
    {
        var list = new List<RebaseItemViewModel>();
        for (int i = headIdx + 1; i < Items.Count; i++)
        {
            var action = Items[i].Action;
            if (action is RebaseAction.Squash or RebaseAction.Fixup) list.Add(Items[i]);
            else if (action == RebaseAction.Drop) continue;
            else break;
        }
        return list;
    }

    private void Revalidate()
    {
        var errors = Repository.ValidatePlan(Items.Select(item => item.ToPlanItem()).ToList());
        IsValid = errors.Count == 0;
        Validation = string.Join("\n", errors);

        // Group info for display
        for (int i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            if (item.Action is RebaseAction.Squash or RebaseAction.Fixup)
            {
                var headIndex = GroupHeadIndex(i);
                item.GroupInfo = headIndex >= 0 ? $"→ into {Items[headIndex].ShortSha}" : "→ nothing to combine with";
            }
            else item.GroupInfo = "";
        }

        int picks = Items.Count(item => item.Action is RebaseAction.Pick or RebaseAction.Reword or RebaseAction.Edit);
        int drops = Items.Count(item => item.Action == RebaseAction.Drop);
        int folds = Items.Count(item => item.Action is RebaseAction.Squash or RebaseAction.Fixup);
        int rewords = Items.Count(item => item.Action == RebaseAction.Reword || (item.NewMessage != null && item.Action != RebaseAction.Drop));
        int stops = Items.Count(item => item.Action is RebaseAction.Edit or RebaseAction.Break);
        var moved = !Items.Where(item => item.IsCommit).Select(item => item.Sha).SequenceEqual(_plan.Items.Where(item => item.IsCommit).Select(item => item.Sha));
        Summary = $"Result: {picks} commit(s)" +
                  (folds > 0 ? $", {folds} folded in" : "") +
                  (drops > 0 ? $", {drops} dropped" : "") +
                  (rewords > 0 ? $", {rewords} new message(s)" : "") +
                  (moved ? ", reordered" : "") +
                  (stops > 0 ? $", will stop {stops} time(s)" : "");
    }

    // ---- editing commands ----------------------------------------------------------------------

    [RelayCommand]
    private void SetAction(string? action)
    {
        if (Selected == null || !Selected.IsCommit || action == null) return;
        if (Enum.TryParse<RebaseAction>(action, true, out var parsedAction))
        {
            Selected.Action = parsedAction;
            _ = UpdateMessageEditorAsync();
        }
    }

    [RelayCommand]
    private void MoveUp() => Move(-1);

    [RelayCommand]
    private void MoveDown() => Move(1);

    private void Move(int delta)
    {
        if (Selected == null) return;
        var fromIndex = Items.IndexOf(Selected);
        var toIndex = fromIndex + delta;
        if (toIndex < 0 || toIndex >= Items.Count) return;
        var selected = Selected;
        Items.Move(fromIndex, toIndex);
        Selected = selected;
        Revalidate();
    }

    public void MoveItem(RebaseItemViewModel item, RebaseItemViewModel target)
    {
        var from = Items.IndexOf(item);
        var to = Items.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        Items.Move(from, to);
        Selected = item;
        Revalidate();
    }

    [RelayCommand]
    private void AddExec()
    {
        var insertAt = Selected == null ? Items.Count : Items.IndexOf(Selected) + 1;
        var item = Hook(new RebaseItemViewModel(new RebasePlanItem { Action = RebaseAction.Exec, Command = "dotnet build" }));
        Items.Insert(insertAt, item);
        Selected = item;
        Revalidate();
    }

    [RelayCommand]
    private void AddBreak()
    {
        var insertAt = Selected == null ? Items.Count : Items.IndexOf(Selected) + 1;
        var item = new RebaseItemViewModel(new RebasePlanItem { Action = RebaseAction.Break });
        Items.Insert(insertAt, item);
        Selected = item;
        Revalidate();
    }

    [RelayCommand]
    private void RemoveStep()
    {
        if (Selected == null || Selected.IsCommit) return;
        Items.Remove(Selected);
        Revalidate();
    }

    [RelayCommand]
    private void Reset()
    {
        Items.Clear();
        foreach (var item in _plan.Items) Items.Add(Hook(new RebaseItemViewModel(item.Clone())));
        Selected = Items.FirstOrDefault();
        Revalidate();
    }

    [RelayCommand]
    private void SquashAllIntoFirst()
    {
        var commits = Items.Where(item => item.IsCommit && item.Action != RebaseAction.Drop).ToList();
        if (commits.Count < 2) return;
        commits[0].Action = RebaseAction.Pick;
        foreach (var commit in commits.Skip(1)) commit.Action = RebaseAction.Squash;
        Selected = commits[0];
        _ = UpdateMessageEditorAsync();
    }

    public RebasePlan BuildPlan()
    {
        // Drop messages on rows where they no longer apply (e.g. a row changed from reword back to pick
        // keeps NewMessage only if it heads a squash group).
        var items = Items.Select(item => item.ToPlanItem()).ToList();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.NewMessage == null) continue;
            var headsGroup = item.Action is RebaseAction.Pick or RebaseAction.Reword or RebaseAction.Edit &&
                             GroupMembers(i).Count > 0;
            if (item.Action == RebaseAction.Reword || headsGroup) continue;
            item.NewMessage = null;
        }
        return new RebasePlan
        {
            BaseSha = _plan.BaseSha,
            CurrentBranch = _plan.CurrentBranch,
            MergeCount = _plan.MergeCount,
            Items = items,
        };
    }

    /// <summary>Keyboard shortcuts like git's todo editor (p, r, e, s, f, d).</summary>
    public bool HandleKey(string key)
    {
        string? actionName = key.ToLowerInvariant() switch
        {
            "p" => "Pick",
            "r" => "Reword",
            "e" => "Edit",
            "s" => "Squash",
            "f" => "Fixup",
            "d" => "Drop",
            _ => null,
        };
        if (actionName == null) return false;
        SetAction(actionName);
        return true;
    }
}
