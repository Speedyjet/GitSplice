namespace GitSplice.Core;

/// <summary>A line segment drawn in one row of the commit graph.</summary>
/// <param name="FromLane">Lane at the start of the segment.</param>
/// <param name="ToLane">Lane at the end of the segment.</param>
/// <param name="Half">Top: from row top to the node row center. Bottom: from center to row bottom. Full: straight through.</param>
/// <param name="Color">Color index.</param>
public readonly record struct GraphSegment(int FromLane, int ToLane, GraphSegmentHalf Half, int Color);

public enum GraphSegmentHalf { Top, Bottom, Full }

public sealed class GraphRow
{
    public int NodeLane { get; init; }
    public int NodeColor { get; init; }
    public bool IsMerge { get; init; }
    public IReadOnlyList<GraphSegment> Segments { get; init; } = Array.Empty<GraphSegment>();
    /// <summary>Number of lanes in use for this row (for width calculations).</summary>
    public int LaneCount { get; init; }
}

/// <summary>
/// Assigns commits (in topological order, children before parents) to lanes and produces
/// per-row drawing instructions.
/// </summary>
public static class GraphLayout
{
    public const int ColorCount = 8;

    public static List<GraphRow> Compute(IReadOnlyList<CommitInfo> commits)
    {
        var rows = new List<GraphRow>(commits.Count);
        // lanes[i] = sha expected next in that lane (null = free).
        var lanes = new List<string?>();
        var colors = new List<int>();
        int nextColor = 0;

        int Alloc(string sha)
        {
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] == null)
                {
                    lanes[i] = sha;
                    colors[i] = nextColor++ % ColorCount;
                    return i;
                }
            }
            lanes.Add(sha);
            colors.Add(nextColor++ % ColorCount);
            return lanes.Count - 1;
        }

        foreach (var commit in commits)
        {
            var segs = new List<GraphSegment>();

            // Find lanes expecting this commit.
            int node = -1;
            var incoming = new List<int>();
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] == commit.Sha)
                {
                    incoming.Add(i);
                    if (node < 0) node = i;
                }
            }
            bool hasIncoming = node >= 0;
            if (!hasIncoming) node = Alloc(commit.Sha);
            int nodeColor = colors[node];

            // Top half: lanes coming from above.
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] == null) continue;
                if (lanes[i] == commit.Sha)
                {
                    if (hasIncoming) segs.Add(new GraphSegment(i, node, GraphSegmentHalf.Top, colors[i]));
                }
                else
                {
                    segs.Add(new GraphSegment(i, i, GraphSegmentHalf.Top, colors[i]));
                }
            }

            // Free merged-in lanes (except the node lane).
            foreach (var mergedLane in incoming) if (mergedLane != node) lanes[mergedLane] = null;

            // Assign parents.
            var parentLanes = new List<(int lane, int color)>();
            if (commit.Parents.Count == 0)
            {
                lanes[node] = null;
            }
            else
            {
                // First parent continues in the node lane unless it already has a lane.
                var first = commit.Parents[0];
                int existing = lanes.IndexOf(first);
                if (existing >= 0 && existing < node)
                {
                    // Parent already continues in a lane further left: join it.
                    lanes[node] = null;
                    parentLanes.Add((existing, colors[existing]));
                }
                else if (existing > node)
                {
                    // Parent is awaited further right: pull that lane into ours so history stays left-aligned.
                    lanes[existing] = null;
                    lanes[node] = first;
                    parentLanes.Add((node, colors[node]));
                    segs.Add(new GraphSegment(existing, node, GraphSegmentHalf.Bottom, colors[existing]));
                }
                else
                {
                    lanes[node] = first;
                    parentLanes.Add((node, colors[node]));
                }

                for (int p = 1; p < commit.Parents.Count; p++)
                {
                    var parentSha = commit.Parents[p];
                    int lane = lanes.IndexOf(parentSha);
                    if (lane < 0) lane = Alloc(parentSha);
                    parentLanes.Add((lane, colors[lane]));
                }
            }

            // Bottom half: node to parents, other lanes straight down.
            var parentLaneSet = new HashSet<int>(parentLanes.Select(parent => parent.lane));
            foreach (var (lane, color) in parentLanes)
                segs.Add(new GraphSegment(node, lane, GraphSegmentHalf.Bottom, lane == node ? nodeColor : color));
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] == null || i == node || parentLaneSet.Contains(i)) continue;
                segs.Add(new GraphSegment(i, i, GraphSegmentHalf.Bottom, colors[i]));
            }
            // Parent lanes that existed before (not newly allocated) also continue from the top.
            foreach (var (lane, color) in parentLanes)
            {
                if (lane == node) continue;
                bool continuesFromTop = segs.Any(segment => segment.Half == GraphSegmentHalf.Top && segment.FromLane == lane && segment.ToLane == lane);
                if (continuesFromTop)
                    segs.Add(new GraphSegment(lane, lane, GraphSegmentHalf.Bottom, color));
            }

            // Trim trailing free lanes.
            while (lanes.Count > 0 && lanes[^1] == null)
            {
                lanes.RemoveAt(lanes.Count - 1);
                colors.RemoveAt(colors.Count - 1);
            }

            int maxLane = node;
            foreach (var segment in segs) maxLane = Math.Max(maxLane, Math.Max(segment.FromLane, segment.ToLane));

            rows.Add(new GraphRow
            {
                NodeLane = node,
                NodeColor = nodeColor,
                IsMerge = commit.Parents.Count > 1,
                Segments = segs,
                LaneCount = maxLane + 1,
            });
        }

        return rows;
    }
}
