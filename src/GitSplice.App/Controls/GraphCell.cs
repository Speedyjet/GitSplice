using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GitSplice.App.ViewModels;
using GitSplice.Core;

namespace GitSplice.App.Controls;

/// <summary>Draws one row of the commit graph (lanes, merge/fork curves and the commit node).</summary>
public sealed class GraphCell : Control
{
    public const double LaneWidth = 14;

    public static readonly StyledProperty<GraphRow?> RowProperty =
        AvaloniaProperty.Register<GraphCell, GraphRow?>(nameof(Row));

    public static readonly StyledProperty<bool> IsHeadProperty =
        AvaloniaProperty.Register<GraphCell, bool>(nameof(IsHead));

    static GraphCell()
    {
        AffectsRender<GraphCell>(RowProperty, IsHeadProperty);
    }

    public GraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public bool IsHead
    {
        get => GetValue(IsHeadProperty);
        set => SetValue(IsHeadProperty, value);
    }

    private static double X(int lane) => lane * LaneWidth + LaneWidth / 2 + 2;

    public override void Render(DrawingContext ctx)
    {
        var row = Row;
        if (row == null) return;
        var height = Bounds.Height;
        var middleY = height / 2;

        foreach (var segment in row.Segments)
        {
            var pen = new Pen(Palette.Lanes[segment.Color % Palette.Lanes.Length], 2);
            double x1 = X(segment.FromLane), x2 = X(segment.ToLane);
            double y1, y2;
            switch (segment.Half)
            {
                case GraphSegmentHalf.Top: y1 = 0; y2 = middleY; break;
                case GraphSegmentHalf.Bottom: y1 = middleY; y2 = height; break;
                default: y1 = 0; y2 = height; break;
            }
            if (Math.Abs(x1 - x2) < 0.1)
            {
                ctx.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
            }
            else
            {
                var geo = new StreamGeometry();
                using (var context = geo.Open())
                {
                    context.BeginFigure(new Point(x1, y1), false);
                    var controlY = (y1 + y2) / 2;
                    context.CubicBezierTo(new Point(x1, controlY), new Point(x2, controlY), new Point(x2, y2));
                    context.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, geo);
            }
        }

        var brush = Palette.Lanes[row.NodeColor % Palette.Lanes.Length];
        var center = new Point(X(row.NodeLane), middleY);
        if (IsHead)
        {
            ctx.DrawEllipse(Brushes.White, new Pen(brush, 2.5), center, 5.5, 5.5);
        }
        else if (row.IsMerge)
        {
            ctx.DrawEllipse(Palette.IsLight ? Brushes.White : Brushes.Black, new Pen(brush, 2), center, 4, 4);
        }
        else
        {
            ctx.DrawEllipse(brush, null, center, 4.5, 4.5);
        }
    }
}
