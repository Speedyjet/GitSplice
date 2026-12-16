using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.Core;
using GitSplice.Core.Parsing;

namespace GitSplice.App.ViewModels;

public sealed partial class ConflictBlockViewModel : ObservableObject
{
    public ConflictBlock Block { get; }
    private readonly Action _changed;

    public ConflictBlockViewModel(ConflictBlock block, Action changed)
    {
        Block = block;
        _changed = changed;
    }

    public string Title => $"Conflict {Block.Index + 1}";
    public string Ours => Block.Ours.TrimEnd('\n', '\r');
    public string Theirs => Block.Theirs.TrimEnd('\n', '\r');
    public string? Base => Block.Base?.TrimEnd('\n', '\r');
    public bool HasBase => Block.Base != null;

    [ObservableProperty] private ConflictChoice _choice = ConflictChoice.Unresolved;

    public string ChoiceText => Choice switch
    {
        ConflictChoice.Unresolved => "unresolved",
        ConflictChoice.Ours => "✓ left",
        ConflictChoice.Theirs => "✓ right",
        ConflictChoice.OursThenTheirs => "✓ left + right",
        ConflictChoice.TheirsThenOurs => "✓ right + left",
        ConflictChoice.Base => "✓ base",
        _ => "✓ edited",
    };

    partial void OnChoiceChanged(ConflictChoice value)
    {
        Block.Choice = value;
        OnPropertyChanged(nameof(ChoiceText));
        _changed();
    }

    [RelayCommand] private void TakeOurs() => Choice = ConflictChoice.Ours;
    [RelayCommand] private void TakeTheirs() => Choice = ConflictChoice.Theirs;
    [RelayCommand] private void TakeBoth() => Choice = ConflictChoice.OursThenTheirs;
    [RelayCommand] private void TakeBothReversed() => Choice = ConflictChoice.TheirsThenOurs;
    [RelayCommand] private void TakeBase() => Choice = ConflictChoice.Base;
}

/// <summary>Built-in 3-way conflict resolver for one file.</summary>
public sealed partial class ConflictViewModel : ObservableObject
{
    private readonly Repository _repo;
    private readonly FileStatusEntry _file;
    private List<ConflictSegment> _segments = new();
    private bool _updatingResult;

    public ConflictViewModel(Repository repo, FileStatusEntry file)
    {
        _repo = repo;
        _file = file;
    }

    public string FilePath => _file.Path;
    public string Kind => _file.ConflictDescription;
    [ObservableProperty] private string _oursLabel = "Ours";
    [ObservableProperty] private string _theirsLabel = "Theirs";
    [ObservableProperty] private string _warning = "";
    [ObservableProperty] private bool _hasWarning;
    public ObservableCollection<ConflictBlockViewModel> Blocks { get; } = new();

    [ObservableProperty] private string _result = "";
    [ObservableProperty] private string _info = "";
    [ObservableProperty] private bool _canSave;
    [ObservableProperty] private bool _hasTextConflicts;
    [ObservableProperty] private bool _resultEdited;

    public bool Saved { get; private set; }

    public async Task LoadAsync()
    {
        var versions = await _repo.GetConflictVersionsAsync(_file.Path);
        OursLabel = versions.OursLabel;
        TheirsLabel = versions.TheirsLabel;
        if (versions.WorkingCopy == null || versions.Ours == null || versions.Theirs == null)
        {
            HasTextConflicts = false;
            Info = $"This is a '{Kind}' conflict: one side deleted the file. Choose which side to keep.";
            return;
        }
        _segments = ConflictParser.Parse(versions.WorkingCopy);
        foreach (var block in _segments.OfType<ConflictBlock>())
            Blocks.Add(new ConflictBlockViewModel(block, Recompute));
        HasTextConflicts = Blocks.Count > 0;
        Info = HasTextConflicts
            ? $"{Blocks.Count} conflicting region(s). Pick a side for each, or edit the result directly."
            : "No conflict markers left in the file. You can mark it as resolved.";
        Recompute();
    }

    private void Recompute()
    {
        var unresolved = Blocks.Count(block => block.Choice == ConflictChoice.Unresolved);
        if (unresolved == 0 && Blocks.Count > 0)
        {
            _updatingResult = true;
            Result = ConflictParser.Compose(_segments);
            _updatingResult = false;
            ResultEdited = false;
        }
        else if (!ResultEdited)
        {
            // Show the working copy with markers for unresolved regions.
            var preview = new System.Text.StringBuilder();
            foreach (var segment in _segments)
            {
                if (segment is CommonSegment common) preview.Append(common.Text);
                else if (segment is ConflictBlock block)
                {
                    if (block.Choice != ConflictChoice.Unresolved) preview.Append(block.Resolved);
                    else preview.Append("<<<<<<< ").Append(block.OursLabel).Append('\n').Append(block.Ours)
                                .Append("=======\n").Append(block.Theirs).Append(">>>>>>> ").Append(block.TheirsLabel).Append('\n');
                }
            }
            _updatingResult = true;
            Result = preview.ToString();
            _updatingResult = false;
        }
        CanSave = Blocks.Count == 0 || !ConflictParser.HasConflictMarkers(Result);
        UpdateWarning();
        Info = unresolved > 0 ? $"{unresolved} of {Blocks.Count} region(s) unresolved." : "All regions resolved — review the result and save.";
    }

    /// <summary>Warn when the resolution keeps nothing of the commit being replayed (git would then drop it).</summary>
    private void UpdateWarning()
    {
        var allOurs = Blocks.Count > 0 && Blocks.All(block => block.Choice is ConflictChoice.Ours or ConflictChoice.Base);
        HasWarning = allOurs && _repo.OursDiscardsYourCommit;
        Warning = HasWarning
            ? $"Every region keeps \"{OursLabel}\". Your commit's change to this file is thrown away — if this is its only change, git drops the whole commit."
            : "";
    }

    partial void OnResultChanged(string value)
    {
        if (_updatingResult) return;
        ResultEdited = true;
        CanSave = !ConflictParser.HasConflictMarkers(value);
    }

    [RelayCommand]
    private void AllOurs() { foreach (var block in Blocks) block.Choice = ConflictChoice.Ours; }

    [RelayCommand]
    private void AllTheirs() { foreach (var block in Blocks) block.Choice = ConflictChoice.Theirs; }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave) return;
        try
        {
            await _repo.SaveResolutionAsync(_file.Path, Result);
            Saved = true;
            CloseRequested?.Invoke();
        }
        catch (Exception ex) { Info = "Save failed: " + ex.Message; }
    }

    [RelayCommand]
    private async Task KeepWholeOursAsync()
    {
        if (_repo.OursDiscardsYourCommit && Window != null &&
            !await Services.Dialogs.ConfirmAsync(Window, "Keep the other branch's version?",
                $"This keeps \"{OursLabel}\" and throws away the change from {TheirsLabel} in this file.\n" +
                "If that was the commit's only change, the commit disappears from your branch.", "Keep it anyway", destructive: true))
            return;
        try
        {
            await _repo.ResolveWithSideAsync(_file, ours: true);
            Saved = true;
            CloseRequested?.Invoke();
        }
        catch (Exception ex) { Info = "Failed: " + ex.Message; }
    }

    [RelayCommand]
    private async Task KeepWholeTheirsAsync()
    {
        try
        {
            await _repo.ResolveWithSideAsync(_file, ours: false);
            Saved = true;
            CloseRequested?.Invoke();
        }
        catch (Exception ex) { Info = "Failed: " + ex.Message; }
    }

    [RelayCommand]
    private async Task MergeToolAsync()
    {
        Info = "Waiting for the external merge tool to close…";
        var result = await _repo.RunMergeToolAsync(_file.Path);
        Info = result.Success ? "Merge tool finished." : "Merge tool: " + result.Message;
        if (result.Success) { Saved = true; CloseRequested?.Invoke(); }
    }

    public event Action? CloseRequested;
    public Avalonia.Controls.Window? Window { get; set; }
}
