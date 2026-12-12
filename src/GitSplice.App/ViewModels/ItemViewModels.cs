using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using GitSplice.Core;
using GitSplice.Core.Parsing;

namespace GitSplice.App.ViewModels;

public static class Palette
{
    public static readonly IBrush[] Lanes =
    {
        Brush("#4FC1FF"), Brush("#F48771"), Brush("#89D185"), Brush("#D7BA7D"),
        Brush("#C586C0"), Brush("#4EC9B0"), Brush("#CE9178"), Brush("#9CDCFE"),
    };

    public static readonly IBrush LocalBranch = Brush("#2E7D32");
    public static readonly IBrush HeadBranch = Brush("#43A047");
    public static readonly IBrush RemoteBranch = Brush("#37474F");
    public static readonly IBrush Tag = Brush("#8D6E00");
    public static readonly IBrush Worktree = Brush("#6A1B9A");
    public static readonly IBrush Stash = Brush("#5D4037");
    public static readonly IBrush White = Brushes.White;

    public static readonly IBrush Added = Brush("#3089D185");
    public static readonly IBrush Removed = Brush("#30F48771");
    public static readonly IBrush HunkHeader = Brush("#204FC1FF");
    public static readonly IBrush Transparent = Brushes.Transparent;

    public static readonly IBrush StatusAdded = Brush("#89D185");
    public static readonly IBrush StatusModified = Brush("#D7BA7D");
    public static readonly IBrush StatusDeleted = Brush("#F48771");
    public static readonly IBrush StatusRenamed = Brush("#4FC1FF");
    public static readonly IBrush StatusConflict = Brush("#FF5252");
    public static readonly IBrush StatusUntracked = Brush("#9E9E9E");

    public static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}

public sealed class RefBadge
{
    public string Text { get; init; } = "";
    public IBrush Background { get; init; } = Palette.LocalBranch;
    public FontWeight Weight { get; init; } = FontWeight.Normal;
    public string? ToolTip { get; init; }
}

public sealed class CommitRowViewModel
{
    public required CommitInfo Commit { get; init; }
    public required GraphRow Graph { get; init; }
    public required MainViewModel Owner { get; init; }
    public List<RefBadge> Badges { get; init; } = new();
    public bool IsHead { get; init; }
    public double GraphWidth { get; set; }

    public string Subject => Commit.Subject;
    public string Author => Commit.AuthorName;
    public string Date => Commit.AuthorDate.ToString("yyyy-MM-dd HH:mm");
    public string ShortSha => Commit.ShortSha;
    public FontWeight SubjectWeight => IsHead ? FontWeight.SemiBold : FontWeight.Normal;
    public string ToolTip => $"{Commit.Sha}\n{Commit.AuthorName} <{Commit.AuthorEmail}>\n{Commit.AuthorDate:F}\n\n{Commit.Subject}";
}

public sealed class FileItemViewModel
{
    public FileStatusEntry? Status { get; init; }
    public ChangedFile? Changed { get; init; }
    public bool IsStagedSide { get; init; }
    public required MainViewModel Owner { get; init; }

    public string Path => Status?.Path ?? Changed?.Path ?? "";
    public string? OldPath => Status?.OrigPath ?? Changed?.OldPath;
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') ?? "";
    public string Display => OldPath != null ? $"{FileName}  ← {System.IO.Path.GetFileName(OldPath)}" : FileName;

    public string Letter
    {
        get
        {
            if (Changed != null) return Changed.KindLetter;
            var s = Status!;
            if (s.IsConflict) return "!";
            if (s.IsUntracked) return "?";
            var c = IsStagedSide ? s.Index : s.WorkTree;
            return c == '.' ? " " : c.ToString();
        }
    }

    public IBrush LetterBrush => Letter switch
    {
        "A" => Palette.StatusAdded,
        "M" or "T" => Palette.StatusModified,
        "D" => Palette.StatusDeleted,
        "R" or "C" => Palette.StatusRenamed,
        "!" or "U" => Palette.StatusConflict,
        _ => Palette.StatusUntracked,
    };

    public string ToolTip => Status?.IsConflict == true ? $"{Path}\nConflict: {Status.ConflictDescription}" : Path;
}

public sealed class DiffLineViewModel
{
    public DiffLine? Line { get; init; }
    public DiffHunk? Hunk { get; init; }
    public bool IsHunkHeader => Line == null;
    public string OldNo => Line?.OldNumber?.ToString() ?? "";
    public string NewNo => Line?.NewNumber?.ToString() ?? "";
    public string Marker => Line == null ? "" : Line.Kind == DiffLineKind.Context ? " " : Line.Marker.ToString();
    public string Text => Line == null ? Hunk?.Header ?? "" : Line.Text.TrimEnd('\r').Replace("\t", "    ");
    public IBrush Background => Line?.Kind switch
    {
        null => Palette.HunkHeader,
        DiffLineKind.Added => Palette.Added,
        DiffLineKind.Removed => Palette.Removed,
        _ => Palette.Transparent,
    };
    public double TextOpacity => Line?.Kind == DiffLineKind.NoNewline ? 0.5 : 1;
}

public enum DiffSource { Unstaged, Staged, Commit, Conflict }

public sealed class DiffViewModel
{
    public required string Title { get; init; }
    public FileDiff? Diff { get; init; }
    public required DiffSource Source { get; init; }
    public FileItemViewModel? File { get; init; }
    public List<DiffLineViewModel> Lines { get; } = new();
    public string? Message { get; init; }
    private List<SideRowViewModel>? _sideRows;
    /// <summary>Rows for the side-by-side view (built on first use).</summary>
    public List<SideRowViewModel> SideRows => _sideRows ??= BuildSideRows();

    private List<SideRowViewModel> BuildSideRows()
    {
        if (Diff == null) return new();
        var byLine = Lines.Where(l => l.Line != null).ToDictionary(l => l.Line!);
        var headers = Lines.Where(l => l.IsHunkHeader).ToDictionary(l => l.Hunk!);
        return SideBySide.Build(Diff).Select(r => new SideRowViewModel(r,
            r.IsHunkHeader ? new[] { headers[r.Hunk!] } :
            new[] { r.Left?.Source, r.Right?.Source }.Where(x => x != null).Distinct().Select(x => byLine[x!]).ToArray())).ToList();
    }

    public bool CanStage => Source == DiffSource.Unstaged && Diff is { IsBinary: false };
    public bool CanUnstage => Source == DiffSource.Staged && Diff is { IsBinary: false };
    public bool CanDiscard => Source == DiffSource.Unstaged && Diff is { IsBinary: false } && File?.Status?.IsUntracked != true;
    public bool HasLines => Lines.Count > 0;

    public static DiffViewModel Create(string title, FileDiff? diff, DiffSource source, FileItemViewModel? file)
    {
        string? message = null;
        if (diff == null) message = "No changes.";
        else if (diff.IsBinary) message = "Binary file — no text diff.";
        else if (diff.Hunks.Count == 0) message = "No content changes (mode or rename only).";
        var vm = new DiffViewModel { Title = title, Diff = diff, Source = source, File = file, Message = message };
        if (diff != null)
        {
            foreach (var h in diff.Hunks)
            {
                vm.Lines.Add(new DiffLineViewModel { Hunk = h });
                foreach (var l in h.Lines) vm.Lines.Add(new DiffLineViewModel { Line = l, Hunk = h });
            }
        }
        return vm;
    }
}

public sealed class SideRowViewModel
{
    private static readonly IBrush WordRemoved = Palette.Brush("#70F48771");
    private static readonly IBrush WordAdded = Palette.Brush("#7089D185");
    private static readonly IBrush Empty = Palette.Brush("#14808080");

    public SideBySideRow Row { get; }
    /// <summary>The inline diff lines this row stands for (used for line staging from the side-by-side view).</summary>
    public IReadOnlyList<DiffLineViewModel> InlineLines { get; }

    public SideRowViewModel(SideBySideRow row, IReadOnlyList<DiffLineViewModel> inline)
    {
        Row = row;
        InlineLines = inline;
    }

    public bool IsHeader => Row.IsHunkHeader;
    public bool IsLine => !Row.IsHunkHeader;
    public string Header => Row.Hunk?.Header ?? "";

    public string LeftNo => Row.Left?.Number?.ToString() ?? "";
    public string RightNo => Row.Right?.Number?.ToString() ?? "";
    public string LeftPre => Split(Row.Left).pre;
    public string LeftMid => Split(Row.Left).mid;
    public string LeftPost => Split(Row.Left).post;
    public string RightPre => Split(Row.Right).pre;
    public string RightMid => Split(Row.Right).mid;
    public string RightPost => Split(Row.Right).post;
    public IBrush LeftBg => Bg(Row.Left);
    public IBrush RightBg => Bg(Row.Right);
    public IBrush LeftWordBg => WordRemoved;
    public IBrush RightWordBg => WordAdded;

    private static (string pre, string mid, string post) Split(SideCell? c)
    {
        if (c == null) return ("", "", "");
        if (c.ChangeLength <= 0 || c.Kind == DiffLineKind.Context) return (c.Text, "", "");
        var start = Math.Min(c.ChangeStart, c.Text.Length);
        var len = Math.Min(c.ChangeLength, c.Text.Length - start);
        return (c.Text[..start], c.Text.Substring(start, len), c.Text[(start + len)..]);
    }

    private static IBrush Bg(SideCell? c) => c == null ? Empty : c.Kind switch
    {
        DiffLineKind.Added => Palette.Added,
        DiffLineKind.Removed => Palette.Removed,
        _ => Palette.Transparent,
    };
}

/// <summary>Diff display preferences shared by every diff view.</summary>
public sealed partial class DiffSettings : ObservableObject
{
    public static DiffSettings Instance { get; } = new();
    [ObservableProperty] private bool _sideBySide;
    [ObservableProperty] private bool _wholeFile;
    public int ContextLines => WholeFile ? 100000 : 3;
}

public sealed class BranchItemViewModel
{
    public required GitRef Ref { get; init; }
    public required MainViewModel Owner { get; init; }

    public string Name => Ref.Name;
    public FontWeight Weight => Ref.IsHead ? FontWeight.Bold : FontWeight.Normal;
    public bool IsLocal => Ref.Kind == RefKind.LocalBranch;
    public bool IsRemote => Ref.Kind == RefKind.RemoteBranch;
    public bool IsTag => Ref.Kind == RefKind.Tag;

    public string Tracking
    {
        get
        {
            if (Ref.UpstreamGone) return "gone";
            var parts = new List<string>();
            if (Ref.Ahead > 0) parts.Add($"↑{Ref.Ahead}");
            if (Ref.Behind > 0) parts.Add($"↓{Ref.Behind}");
            return string.Join(' ', parts);
        }
    }

    public string WorktreeMark => Ref.IsCheckedOutElsewhere ? "⎇ " + System.IO.Path.GetFileName(Ref.WorktreePath!) : "";
    public string Prefix => Ref.IsHead ? "● " : "";

    public string ToolTip
    {
        get
        {
            var s = $"{Ref.FullName}\n{Ref.Sha[..Math.Min(10, Ref.Sha.Length)]} {Ref.Subject}";
            if (Ref.Upstream != null) s += $"\nUpstream: {Ref.Upstream} {Tracking}";
            if (Ref.WorktreePath != null) s += $"\nChecked out in: {Ref.WorktreePath}";
            return s;
        }
    }
}

public sealed class StashItemViewModel
{
    public required StashEntry Stash { get; init; }
    public required MainViewModel Owner { get; init; }
    public string Display => $"{Stash.Name}: {Stash.Message}";
    public string Date => Stash.Date.ToString("yyyy-MM-dd HH:mm");
}

public sealed partial class WorktreeItemViewModel : ObservableObject
{
    public required WorktreeInfo Info { get; init; }
    public required MainViewModel Owner { get; init; }

    [ObservableProperty] private WorktreeStatus? _status;

    public string Name => Info.IsMain ? $"{Info.DisplayName} (main worktree)" : Info.DisplayName;
    public string Head => Info.HeadDisplay;
    public string Path => Info.Path;
    public FontWeight Weight => Info.IsCurrent ? FontWeight.Bold : FontWeight.Normal;
    public string Marker => Info.IsCurrent ? "▶" : "";
    public string LockMark => Info.IsLocked ? "🔒" : "";

    public string StatusText
    {
        get
        {
            if (Info.IsPrunable) return "missing (prunable)";
            if (Status == null) return "…";
            if (Status.Missing) return "missing";
            var parts = new List<string>();
            if (Status.Operation != RepositoryOperation.None) parts.Add(Status.Operation switch
            {
                RepositoryOperation.Rebasing => "REBASING",
                RepositoryOperation.Merging => "MERGING",
                RepositoryOperation.CherryPicking => "CHERRY-PICK",
                RepositoryOperation.Reverting => "REVERTING",
                _ => Status.Operation.ToString().ToUpperInvariant(),
            });
            if (Status.Conflicts > 0) parts.Add($"!{Status.Conflicts}");
            if (Status.Staged > 0) parts.Add($"+{Status.Staged}");
            if (Status.Unstaged > 0) parts.Add($"~{Status.Unstaged}");
            if (Status.Untracked > 0) parts.Add($"?{Status.Untracked}");
            if (Status.Ahead > 0) parts.Add($"↑{Status.Ahead}");
            if (Status.Behind > 0) parts.Add($"↓{Status.Behind}");
            return parts.Count == 0 ? "clean" : string.Join(' ', parts);
        }
    }

    public IBrush StatusBrush => Status switch
    {
        null => Palette.StatusUntracked,
        { Operation: not RepositoryOperation.None } or { Conflicts: > 0 } => Palette.StatusConflict,
        { IsClean: true } => Palette.StatusAdded,
        _ => Palette.StatusModified,
    };

    public string ToolTip
    {
        get
        {
            var s = $"{Info.Path}\nHEAD: {Info.HeadDisplay}";
            if (Info.IsLocked) s += $"\nLocked{(string.IsNullOrEmpty(Info.LockReason) ? "" : ": " + Info.LockReason)}";
            if (Status?.OperationProgress != null) s += "\n" + Status.OperationProgress;
            if (Status?.Upstream != null) s += $"\nUpstream: {Status.Upstream}";
            return s;
        }
    }

    partial void OnStatusChanged(WorktreeStatus? value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(ToolTip));
    }
}
