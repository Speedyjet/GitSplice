using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitSplice.Core;

namespace GitSplice.App.ViewModels;

public sealed class BlameRowViewModel
{
    public required BlameLine Line { get; init; }
    public required bool FirstOfBlock { get; init; }
    public required IBrush AgeBrush { get; init; }

    public string ShortSha => FirstOfBlock ? (Line.IsUncommitted ? "local" : Line.ShortSha) : "";
    public string Author => FirstOfBlock ? (Line.IsUncommitted ? "you (not committed)" : Line.Author) : "";
    public string Date => FirstOfBlock && !Line.IsUncommitted ? Line.AuthorTime.ToString("yyyy-MM-dd") : "";
    public string Number => Line.LineNumber.ToString();
    public string Text => Line.Text.Replace("\t", "    ");
    public string ToolTip => Line.IsUncommitted ? "Not committed yet" : $"{Line.Sha}\n{Line.Author}, {Line.AuthorTime:F}\n\n{Line.Summary}";
}

public sealed class HistoryRowViewModel
{
    public required CommitInfo Commit { get; init; }
    public string ShortSha => Commit.ShortSha;
    public string Subject => Commit.Subject;
    public string Author => Commit.AuthorName;
    public string Date => Commit.AuthorDate.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>History of one file with per-commit diff and blame.</summary>
public sealed partial class FileHistoryViewModel : ObservableObject
{
    private readonly Repository _repo;
    private string _blameRev = "";

    public FileHistoryViewModel(Repository repo, string path)
    {
        _repo = repo;
        Path = path;
    }

    public string Path { get; }
    public string Title => $"History & blame — {Path}";
    public ObservableCollection<HistoryRowViewModel> Commits { get; } = new();
    public ObservableCollection<BlameRowViewModel> Blame { get; } = new();

    [ObservableProperty] private HistoryRowViewModel? _selected;
    [ObservableProperty] private DiffViewModel? _diff;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _blameTitle = "";
    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private bool _blameWorkingCopy = true;

    /// <summary>Raised when the user wants to jump to a commit in the main graph.</summary>
    public event Action<string>? ShowInGraphRequested;

    public async Task LoadAsync()
    {
        try
        {
            var list = await _repo.GetFileHistoryAsync(Path);
            Commits.Clear();
            foreach (var c in list) Commits.Add(new HistoryRowViewModel { Commit = c });
            Status = list.Count == 0 ? "This file has no committed history yet." : $"{list.Count} commit(s) changed this file (renames followed).";
            await LoadBlameAsync(null);
            Selected = Commits.FirstOrDefault();
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    partial void OnSelectedChanged(HistoryRowViewModel? value) => _ = LoadSelectedAsync(value);

    private async Task LoadSelectedAsync(HistoryRowViewModel? row)
    {
        if (row == null) return;
        try
        {
            var c = row.Commit;
            var pathThen = await _repo.GetPathAtCommitAsync(Path, c.Sha);
            var details = await _repo.GetCommitDetailsAsync(c.Sha);
            var file = details.Files.FirstOrDefault(f => f.Path == pathThen) ?? details.Files.FirstOrDefault(f => f.Path == Path)
                       ?? new ChangedFile(ChangeKind.Modified, pathThen, null);
            var d = await _repo.GetCommitFileDiffAsync(c.Sha, file, details.Parents, DiffSettings.Instance.ContextLines);
            if (Selected != row) return;
            Diff = DiffViewModel.Create($"{file.Path} @ {c.ShortSha} — {c.Subject}", d, DiffSource.Commit, null);
            if (!BlameWorkingCopy) await LoadBlameAsync(c.Sha, pathThen);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    partial void OnBlameWorkingCopyChanged(bool value)
        => _ = value ? LoadBlameAsync(null) : (Selected != null ? LoadBlameAsync(Selected.Commit.Sha) : Task.CompletedTask);

    private async Task LoadBlameAsync(string? rev, string? pathAtRev = null)
    {
        try
        {
            var path = rev == null ? Path : pathAtRev ?? await _repo.GetPathAtCommitAsync(Path, rev);
            var key = (rev ?? "WC") + path;
            if (key == _blameRev) return;
            _blameRev = key;
            List<BlameLine> lines;
            try { lines = await _repo.BlameAsync(path, rev); }
            catch when (rev == null)
            {
                // Deleted or never committed in the working copy: fall back to HEAD.
                lines = await _repo.BlameAsync(path, "HEAD");
                rev = "HEAD";
            }
            Blame.Clear();
            var times = lines.Where(l => !l.IsUncommitted).Select(l => l.AuthorTime).ToList();
            var min = times.Count > 0 ? times.Min() : default;
            var max = times.Count > 0 ? times.Max() : default;
            string? prev = null;
            foreach (var l in lines)
            {
                Blame.Add(new BlameRowViewModel
                {
                    Line = l,
                    FirstOfBlock = l.Sha != prev,
                    AgeBrush = AgeBrush(l, min, max),
                });
                prev = l.Sha;
            }
            BlameTitle = rev == null ? $"Blame of the working copy ({lines.Count} lines)" : $"Blame at {rev[..Math.Min(8, rev.Length)]} ({lines.Count} lines)";
        }
        catch (Exception ex) { BlameTitle = "Blame failed: " + ex.Message; Blame.Clear(); }
    }

    private static IBrush AgeBrush(BlameLine l, DateTimeOffset min, DateTimeOffset max)
    {
        if (l.IsUncommitted) return Palette.StatusModified;
        double t = max > min ? (l.AuthorTime - min).TotalSeconds / (max - min).TotalSeconds : 1;
        // Old = muted blue, recent = orange (darker shades in the light theme).
        var (r0, g0, b0, r1, g1, b1) = Palette.IsLight ? (0x5A, 0x78, 0xA0, 0xC4, 0x4A, 0x10) : (0x3A, 0x5A, 0x8A, 0xF4, 0x87, 0x71);
        byte r = (byte)(r0 + t * (r1 - r0));
        byte g = (byte)(g0 + t * (g1 - g0));
        byte b = (byte)(b0 + t * (b1 - b0));
        return new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(r, g, b));
    }

    /// <summary>Selects the commit that last changed a blame line.</summary>
    public void SelectCommitOfLine(BlameRowViewModel? row)
    {
        if (row == null || row.Line.IsUncommitted) return;
        var c = Commits.FirstOrDefault(x => x.Commit.Sha == row.Line.Sha);
        if (c != null) { Selected = c; TabIndex = 0; }
    }

    [RelayCommand]
    private async Task BlamePreviousAsync(BlameRowViewModel? row)
    {
        if (row?.Line.PreviousSha == null) { Status = "This line has no earlier version (it was added in that commit)."; return; }
        BlameWorkingCopy = false;
        await LoadBlameAsync(row.Line.PreviousSha, row.Line.PreviousPath);
    }

    [RelayCommand]
    private void ShowInGraph(HistoryRowViewModel? row)
    {
        var sha = row?.Commit.Sha ?? Selected?.Commit.Sha;
        if (sha != null) ShowInGraphRequested?.Invoke(sha);
    }
}
