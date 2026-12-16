namespace GitSplice.Core.Parsing;

/// <summary>One half (left = old, right = new) of a side-by-side diff row.</summary>
public sealed class SideCell
{
    public int? Number { get; init; }
    public string Text { get; init; } = "";
    public DiffLineKind Kind { get; init; }
    /// <summary>Changed span inside the line (word-level highlight), when the line is paired with its counterpart.</summary>
    public int ChangeStart { get; init; }
    public int ChangeLength { get; init; }
    public DiffLine? Source { get; init; }
}

public sealed class SideBySideRow
{
    public SideCell? Left { get; init; }
    public SideCell? Right { get; init; }
    public DiffHunk? Hunk { get; init; }
    public bool IsHunkHeader { get; init; }
}

public static class SideBySide
{
    public static List<SideBySideRow> Build(FileDiff diff)
    {
        var rows = new List<SideBySideRow>();
        foreach (var hunk in diff.Hunks)
        {
            rows.Add(new SideBySideRow { Hunk = hunk, IsHunkHeader = true });
            var removed = new List<DiffLine>();
            var added = new List<DiffLine>();

            void Flush()
            {
                int pairCount = Math.Max(removed.Count, added.Count);
                for (int i = 0; i < pairCount; i++)
                {
                    var removedLine = i < removed.Count ? removed[i] : null;
                    var addedLine = i < added.Count ? added[i] : null;
                    int start = 0, lenL = 0, lenR = 0;
                    if (removedLine != null && addedLine != null) (start, lenL, lenR) = ChangedSpan(Clean(removedLine.Text), Clean(addedLine.Text));
                    rows.Add(new SideBySideRow
                    {
                        Hunk = hunk,
                        Left = removedLine == null ? null : new SideCell
                        {
                            Number = removedLine.OldNumber, Text = Clean(removedLine.Text), Kind = DiffLineKind.Removed, Source = removedLine,
                            ChangeStart = start, ChangeLength = addedLine == null ? 0 : lenL,
                        },
                        Right = addedLine == null ? null : new SideCell
                        {
                            Number = addedLine.NewNumber, Text = Clean(addedLine.Text), Kind = DiffLineKind.Added, Source = addedLine,
                            ChangeStart = start, ChangeLength = removedLine == null ? 0 : lenR,
                        },
                    });
                }
                removed.Clear();
                added.Clear();
            }

            foreach (var line in hunk.Lines)
            {
                switch (line.Kind)
                {
                    case DiffLineKind.Removed:
                        if (added.Count > 0) Flush(); // "-" after "+" starts a new block
                        removed.Add(line);
                        break;
                    case DiffLineKind.Added:
                        added.Add(line);
                        break;
                    case DiffLineKind.Context:
                        Flush();
                        var text = Clean(line.Text);
                        rows.Add(new SideBySideRow
                        {
                            Hunk = hunk,
                            Left = new SideCell { Number = line.OldNumber, Text = text, Kind = DiffLineKind.Context, Source = line },
                            Right = new SideCell { Number = line.NewNumber, Text = text, Kind = DiffLineKind.Context, Source = line },
                        });
                        break;
                }
            }
            Flush();
        }
        return rows;
    }

    private static string Clean(string text) => text.TrimEnd('\r').Replace("\t", "    ");

    /// <summary>Common prefix/suffix trimming: returns the start and the length of the differing middle on each side.</summary>
    public static (int Start, int LeftLength, int RightLength) ChangedSpan(string oldText, string newText)
    {
        int prefix = 0;
        int max = Math.Min(oldText.Length, newText.Length);
        while (prefix < max && oldText[prefix] == newText[prefix]) prefix++;
        int suffix = 0;
        while (suffix < max - prefix && oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix]) suffix++;
        // Snap to word boundaries so highlights read naturally.
        while (prefix > 0 && char.IsLetterOrDigit(oldText[prefix - 1]) && prefix < oldText.Length && char.IsLetterOrDigit(oldText[prefix])) prefix--;
        while (suffix > 0 && oldText.Length - suffix - 1 >= prefix && char.IsLetterOrDigit(oldText[oldText.Length - suffix]) && char.IsLetterOrDigit(oldText[oldText.Length - suffix - 1])) suffix--;
        return (prefix, Math.Max(0, oldText.Length - prefix - suffix), Math.Max(0, newText.Length - prefix - suffix));
    }
}
