using System.Text;

namespace GitSplice.Core.Parsing;

public enum DiffLineKind { Context, Added, Removed, NoNewline }

public sealed class DiffLine
{
    public DiffLineKind Kind { get; init; }
    /// <summary>Line text without the leading +/-/space marker, including any trailing '\r'.</summary>
    public string Text { get; init; } = "";
    public int? OldNumber { get; init; }
    public int? NewNumber { get; init; }
    public int HunkIndex { get; init; }
    public int LineIndex { get; init; }
    public bool IsChange => Kind is DiffLineKind.Added or DiffLineKind.Removed;

    public char Marker => Kind switch
    {
        DiffLineKind.Added => '+',
        DiffLineKind.Removed => '-',
        DiffLineKind.NoNewline => '\\',
        _ => ' ',
    };
}

public sealed class DiffHunk
{
    public int Index { get; init; }
    public int OldStart { get; init; }
    public int OldCount { get; init; }
    public int NewStart { get; init; }
    public int NewCount { get; init; }
    public string Header { get; init; } = "";
    public List<DiffLine> Lines { get; } = new();
}

public sealed class FileDiff
{
    public string? OldPath { get; set; }
    public string? NewPath { get; set; }
    public bool IsBinary { get; set; }
    public bool IsNewFile { get; set; }
    public bool IsDeletedFile { get; set; }
    public List<string> HeaderLines { get; } = new();
    public List<DiffHunk> Hunks { get; } = new();
    public bool IsEmpty => Hunks.Count == 0 && !IsBinary;
    public string Path => NewPath ?? OldPath ?? "";

    public IEnumerable<DiffLine> AllLines => Hunks.SelectMany(hunk => hunk.Lines);
}

public static class DiffParser
{

    /// <summary>Parses unified diff output (possibly several files).</summary>
    public static List<FileDiff> Parse(string text)
    {
        var files = new List<FileDiff>();
        FileDiff? file = null;
        DiffHunk? hunk = null;
        int oldNo = 0, newNo = 0;

        // Split on \n only so CRLF content keeps its '\r'.
        var lines = text.Split('\n');
        int count = lines.Length;
        if (count > 0 && lines[^1].Length == 0) count--;

        for (int i = 0; i < count; i++)
        {
            var line = lines[i];
            if (line.StartsWith("diff --git ") || line.StartsWith("diff --cc ") || line.StartsWith("diff --combined "))
            {
                file = new FileDiff();
                files.Add(file);
                file.HeaderLines.Add(line);
                hunk = null;
                if (TextParsing.TryParseDiffGitHeader(line, out var headerOldPath, out var headerNewPath))
                {
                    file.OldPath = headerOldPath;
                    file.NewPath = headerNewPath;
                }
                continue;
            }
            if (file == null)
            {
                // Diff without a "diff --git" header (shouldn't happen with git, but be lenient).
                if (line.StartsWith("--- ") || line.StartsWith("@@ "))
                {
                    file = new FileDiff();
                    files.Add(file);
                }
                else continue;
            }

            if (hunk == null || !(line.Length > 0 && (line[0] is ' ' or '+' or '-' or '\\')) || line.StartsWith("@@ "))
            {
                if (line.StartsWith("@@ "))
                {
                    if (!TextParsing.TryParseHunkHeader(line.TrimEnd('\r'), out var oldRange, out var newRange)) continue;
                    hunk = new DiffHunk
                    {
                        Index = file.Hunks.Count,
                        OldStart = oldRange.Start,
                        OldCount = oldRange.Count,
                        NewStart = newRange.Start,
                        NewCount = newRange.Count,
                        Header = line.TrimEnd('\r'),
                    };
                    file.Hunks.Add(hunk);
                    oldNo = hunk.OldStart;
                    newNo = hunk.NewStart;
                    continue;
                }

                // File header lines.
                file.HeaderLines.Add(line);
                if (line.StartsWith("new file mode")) file.IsNewFile = true;
                else if (line.StartsWith("deleted file mode")) file.IsDeletedFile = true;
                else if (line.StartsWith("Binary files ") || line.StartsWith("GIT binary patch")) file.IsBinary = true;
                else if (line.StartsWith("--- "))
                {
                    var headerPath = line[4..].TrimEnd('\r');
                    file.OldPath = headerPath == "/dev/null" ? null : StripPrefix(headerPath);
                    if (headerPath == "/dev/null") file.IsNewFile = true;
                }
                else if (line.StartsWith("+++ "))
                {
                    var headerPath = line[4..].TrimEnd('\r');
                    file.NewPath = headerPath == "/dev/null" ? null : StripPrefix(headerPath);
                    if (headerPath == "/dev/null") file.IsDeletedFile = true;
                }
                else if (line.StartsWith("rename from ")) file.OldPath = line[12..].TrimEnd('\r');
                else if (line.StartsWith("rename to ")) file.NewPath = line[10..].TrimEnd('\r');
                continue;
            }

            var kind = line[0] switch
            {
                '+' => DiffLineKind.Added,
                '-' => DiffLineKind.Removed,
                '\\' => DiffLineKind.NoNewline,
                _ => DiffLineKind.Context,
            };
            var diffLine = new DiffLine
            {
                Kind = kind,
                Text = line.Length > 1 ? line[1..] : "",
                OldNumber = kind is DiffLineKind.Context or DiffLineKind.Removed ? oldNo : null,
                NewNumber = kind is DiffLineKind.Context or DiffLineKind.Added ? newNo : null,
                HunkIndex = hunk.Index,
                LineIndex = hunk.Lines.Count,
            };
            if (kind == DiffLineKind.Context) { oldNo++; newNo++; }
            else if (kind == DiffLineKind.Removed) oldNo++;
            else if (kind == DiffLineKind.Added) newNo++;
            hunk.Lines.Add(diffLine);
        }

        return files;
    }

    private static string StripPrefix(string path)
    {
        if (path.Length > 2 && (path.StartsWith("a/") || path.StartsWith("b/"))) return path[2..];
        return path;
    }
}

/// <summary>Builds partial patches for line/hunk staging, unstaging and discarding.</summary>
public static class PatchBuilder
{
    public enum Mode
    {
        /// <summary>Apply selected changes forward (stage lines from a worktree diff).</summary>
        Forward,
        /// <summary>Build a patch to be applied in reverse (unstage from a --cached diff, or discard from a worktree diff).</summary>
        Reverse,
    }

    /// <summary>
    /// Creates a patch containing only the selected changed lines.
    /// selected contains (hunkIndex, lineIndex) pairs. Returns null when nothing applicable is selected.
    /// </summary>
    public static string? Build(FileDiff diff, ISet<(int Hunk, int Line)> selected, Mode mode)
    {
        if (diff.IsBinary) return null;
        var oldPath = diff.OldPath ?? diff.NewPath!;
        var newPath = diff.NewPath ?? diff.OldPath!;

        var changeLines = diff.Hunks.SelectMany(hunk => hunk.Lines.Where(line => line.IsChange).Select(line => (hunk.Index, line.LineIndex))).ToList();
        bool allSelected = changeLines.All(selected.Contains);

        // A partial selection of a whole-file add/delete becomes a plain modification on that side.
        bool oldIsNull = diff.IsNewFile && (allSelected || mode == Mode.Forward);
        bool newIsNull = diff.IsDeletedFile && (allSelected || mode == Mode.Reverse);

        var sb = new StringBuilder();
        sb.Append("diff --git a/").Append(oldPath).Append(" b/").Append(newPath).Append('\n');
        foreach (var headerLine in diff.HeaderLines)
        {
            var bare = headerLine.TrimEnd('\r');
            if (bare.StartsWith("old mode ") || bare.StartsWith("new mode ")) sb.Append(bare).Append('\n');
            else if (bare.StartsWith("new file mode ") && oldIsNull) sb.Append(bare).Append('\n');
            else if (bare.StartsWith("deleted file mode ") && newIsNull) sb.Append(bare).Append('\n');
        }
        sb.Append("--- ").Append(oldIsNull ? "/dev/null" : "a/" + oldPath).Append('\n');
        sb.Append("+++ ").Append(newIsNull ? "/dev/null" : "b/" + newPath).Append('\n');

        int delta = 0;
        bool anyEmitted = false;
        foreach (var hunk in diff.Hunks)
        {
            if (!hunk.Lines.Any(line => line.IsChange && selected.Contains((hunk.Index, line.LineIndex)))) continue;

            var body = new List<string>();
            int oldCount = 0, newCount = 0;
            var lines = hunk.Lines;

            // Emits a line plus its "\ No newline at end of file" marker, if it has one.
            void Emit(DiffLine line, char marker)
            {
                body.Add(marker + line.Text);
                if (marker != '+') oldCount++;
                if (marker != '-') newCount++;
                var next = line.LineIndex + 1;
                if (next < lines.Count && lines[next].Kind == DiffLineKind.NoNewline) body.Add("\\" + lines[next].Text);
            }

            int lineIndex = 0;
            while (lineIndex < lines.Count)
            {
                var diffLine = lines[lineIndex];
                if (diffLine.Kind == DiffLineKind.Context) { Emit(diffLine, ' '); lineIndex++; continue; }
                if (diffLine.Kind == DiffLineKind.NoNewline) { lineIndex++; continue; }

                // A change block: removed lines followed by added lines. Pair them by position so that
                // a selected replacement lands where the original line was (not after the whole block).
                var removed = new List<DiffLine>();
                var added = new List<DiffLine>();
                while (lineIndex < lines.Count && lines[lineIndex].Kind != DiffLineKind.Context)
                {
                    if (lines[lineIndex].Kind == DiffLineKind.Removed)
                    {
                        if (added.Count > 0) break; // a new block starts
                        removed.Add(lines[lineIndex]);
                    }
                    else if (lines[lineIndex].Kind == DiffLineKind.Added) added.Add(lines[lineIndex]);
                    lineIndex++;
                }
                for (int k = 0; k < Math.Max(removed.Count, added.Count); k++)
                {
                    if (k < removed.Count)
                    {
                        var removedLine = removed[k];
                        if (selected.Contains((hunk.Index, removedLine.LineIndex))) Emit(removedLine, '-');
                        else if (mode == Mode.Forward) Emit(removedLine, ' ');
                    }
                    if (k < added.Count)
                    {
                        var addedLine = added[k];
                        if (selected.Contains((hunk.Index, addedLine.LineIndex))) Emit(addedLine, '+');
                        else if (mode == Mode.Reverse) Emit(addedLine, ' ');
                    }
                }
            }

            int oldStart = hunk.OldStart;
            int newStart;
            if (newCount == 0) newStart = Math.Max(0, oldStart + delta - 1);
            else if (oldCount == 0) newStart = oldStart + delta + 1;
            else newStart = oldStart + delta;
            sb.Append("@@ -").Append(oldStart).Append(',').Append(oldCount)
              .Append(" +").Append(newStart).Append(',').Append(newCount).Append(" @@\n");
            foreach (var bodyLine in body) sb.Append(bodyLine).Append('\n');
            delta += newCount - oldCount;
            anyEmitted = true;
        }

        return anyEmitted ? sb.ToString() : null;
    }

    /// <summary>Selection covering all changed lines of one hunk.</summary>
    public static HashSet<(int, int)> SelectHunk(FileDiff diff, int hunkIndex)
        => diff.Hunks[hunkIndex].Lines.Where(line => line.IsChange).Select(line => (hunkIndex, line.LineIndex)).ToHashSet();
}
