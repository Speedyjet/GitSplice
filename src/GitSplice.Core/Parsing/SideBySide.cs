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
                int n = Math.Max(removed.Count, added.Count);
                for (int i = 0; i < n; i++)
                {
                    var l = i < removed.Count ? removed[i] : null;
                    var r = i < added.Count ? added[i] : null;
                    int start = 0, lenL = 0, lenR = 0;
                    if (l != null && r != null) (start, lenL, lenR) = ChangedSpan(Clean(l.Text), Clean(r.Text));
                    rows.Add(new SideBySideRow
                    {
                        Hunk = hunk,
                        Left = l == null ? null : new SideCell
                        {
                            Number = l.OldNumber, Text = Clean(l.Text), Kind = DiffLineKind.Removed, Source = l,
                            ChangeStart = start, ChangeLength = r == null ? 0 : lenL,
                        },
                        Right = r == null ? null : new SideCell
                        {
                            Number = r.NewNumber, Text = Clean(r.Text), Kind = DiffLineKind.Added, Source = r,
                            ChangeStart = start, ChangeLength = l == null ? 0 : lenR,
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
                        var t = Clean(line.Text);
                        rows.Add(new SideBySideRow
                        {
                            Hunk = hunk,
                            Left = new SideCell { Number = line.OldNumber, Text = t, Kind = DiffLineKind.Context, Source = line },
                            Right = new SideCell { Number = line.NewNumber, Text = t, Kind = DiffLineKind.Context, Source = line },
                        });
                        break;
                }
            }
            Flush();
        }
        return rows;
    }

    private static string Clean(string s) => s.TrimEnd('\r').Replace("\t", "    ");

    /// <summary>Common prefix/suffix trimming: returns the start and the length of the differing middle on each side.</summary>
    public static (int Start, int LeftLength, int RightLength) ChangedSpan(string a, string b)
    {
        int prefix = 0;
        int max = Math.Min(a.Length, b.Length);
        while (prefix < max && a[prefix] == b[prefix]) prefix++;
        int suffix = 0;
        while (suffix < max - prefix && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;
        // Snap to word boundaries so highlights read naturally.
        while (prefix > 0 && char.IsLetterOrDigit(a[prefix - 1]) && prefix < a.Length && char.IsLetterOrDigit(a[prefix])) prefix--;
        while (suffix > 0 && a.Length - suffix - 1 >= prefix && char.IsLetterOrDigit(a[a.Length - suffix]) && char.IsLetterOrDigit(a[a.Length - suffix - 1])) suffix--;
        return (prefix, Math.Max(0, a.Length - prefix - suffix), Math.Max(0, b.Length - prefix - suffix));
    }
}
