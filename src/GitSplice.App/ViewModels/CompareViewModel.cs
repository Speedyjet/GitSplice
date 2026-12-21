using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed class ComparedFileViewModel
{
    public required ChangedFile File { get; init; }
    public string KindLetter => File.KindLetter;
    public string Path => File.OldPath != null ? $"{File.OldPath} → {File.Path}" : File.Path;
}

/// <summary>Two refs side by side: the commits only one of them has, and the files that differ.</summary>
public sealed partial class CompareViewModel : ObservableObject
{
    private readonly Repository _repository;
    private RefComparison? _comparison;

    private readonly string _baseRefForGit;
    private readonly string _targetRefForGit;

    /// <param name="baseLabel">Shown instead of <paramref name="baseRef"/>, e.g. a short SHA.</param>
    public CompareViewModel(Repository repository, string baseRef, string targetRef, string? baseLabel = null, string? targetLabel = null)
    {
        _repository = repository;
        _baseRefForGit = baseRef;
        _targetRefForGit = targetRef;
        BaseRef = baseLabel ?? baseRef;
        TargetRef = targetLabel ?? targetRef;
    }

    /// <summary>Display names.</summary>
    public string BaseRef { get; }
    public string TargetRef { get; }
    public string Title => $"Compare {BaseRef} ↔ {TargetRef}";

    public ObservableCollection<HistoryRowViewModel> OnlyInTarget { get; } = new();
    public ObservableCollection<HistoryRowViewModel> OnlyInBase { get; } = new();
    public ObservableCollection<ComparedFileViewModel> Files { get; } = new();

    [ObservableProperty] private string _summary = "Comparing…";
    [ObservableProperty] private string _onlyInTargetHeader = "";
    [ObservableProperty] private string _onlyInBaseHeader = "";
    [ObservableProperty] private string _filesHeader = "Files";
    [ObservableProperty] private ComparedFileViewModel? _selectedFile;
    [ObservableProperty] private DiffViewModel? _diff;

    /// <summary>Raised when the user wants to jump to a commit in the main graph.</summary>
    public event Action<string>? ShowInGraphRequested;

    public async Task LoadAsync()
    {
        try
        {
            var comparison = await _repository.CompareAsync(_baseRefForGit, _targetRefForGit);
            _comparison = comparison;

            OnlyInTarget.Clear();
            foreach (var commit in comparison.OnlyInTarget) OnlyInTarget.Add(new HistoryRowViewModel { Commit = commit });
            OnlyInBase.Clear();
            foreach (var commit in comparison.OnlyInBase) OnlyInBase.Add(new HistoryRowViewModel { Commit = commit });
            Files.Clear();
            foreach (var file in comparison.Files) Files.Add(new ComparedFileViewModel { File = file });

            OnlyInTargetHeader = $"Only in {TargetRef} ({OnlyInTarget.Count})";
            OnlyInBaseHeader = $"Only in {BaseRef} ({OnlyInBase.Count})";
            FilesHeader = $"Changed files ({Files.Count})";
            Summary = comparison.MergeBase == null
                ? $"{BaseRef} and {TargetRef} have no common history. Files are compared directly."
                : $"{TargetRef} has {OnlyInTarget.Count} commit(s) that {BaseRef} does not, and is missing {OnlyInBase.Count}. " +
                  $"Files show what {TargetRef} changed since the two split (like a pull request into {BaseRef}).";
            SelectedFile = Files.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Summary = ex.Message;
        }
    }

    partial void OnSelectedFileChanged(ComparedFileViewModel? value) => _ = LoadDiffAsync(value);

    private async Task LoadDiffAsync(ComparedFileViewModel? fileRow)
    {
        if (fileRow == null || _comparison == null) return;
        try
        {
            var diff = await _repository.GetComparisonFileDiffAsync(_comparison, fileRow.File, DiffSettings.Instance.ContextLines);
            if (SelectedFile != fileRow) return;
            Diff = DiffViewModel.Create($"{fileRow.Path}  ({BaseRef} → {TargetRef})", diff, DiffSource.Commit, null);
        }
        catch (Exception ex)
        {
            Summary = ex.Message;
        }
    }

    [RelayCommand]
    private void ShowInGraph(HistoryRowViewModel? row)
    {
        if (row != null) ShowInGraphRequested?.Invoke(row.Commit.Sha);
    }
}
