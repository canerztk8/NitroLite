using Avalonia;
using Avalonia.Media;

namespace NitroLite.Desktop.Controls;

/// <summary>The drawing the line charts share, so a trace looks the same on every page that shows one.</summary>
internal static class ChartPainter
{
    /// <summary>
    /// Writes <paramref name="values"/> into <paramref name="points"/>, spread evenly over the width and scaled from
    /// <paramref name="low"/> to <paramref name="high"/>. Needs at least two values and a range that is not empty.
    /// </summary>
    public static void Plot(IReadOnlyList<double> values, Point[] points, double width, double inset,
        double plotHeight, double low, double high)
    {
        int count = values.Count;
        for (int i = 0; i < count; i++)
        {
            double x = i / (double)(count - 1) * width;
            double ratio = Math.Clamp((values[i] - low) / (high - low), 0, 1);
            points[i] = new Point(x, inset + (1 - ratio) * plotHeight);
        }
    }

    /// <summary>
    /// Draws the first <paramref name="count"/> points as a line, over a wash that reaches down to
    /// <paramref name="height"/> when <paramref name="fill"/> is set.
    /// </summary>
    public static void DrawSeries(DrawingContext context, Point[] points, int count, double height,
        IBrush? fill, IBrush? stroke, double strokeThickness)
    {
        if (fill != null)
        {
            var area = new StreamGeometry();
            using (var sink = area.Open())
            {
                sink.BeginFigure(new Point(points[0].X, height), true);
                for (int i = 0; i < count; i++) sink.LineTo(points[i]);
                sink.LineTo(new Point(points[count - 1].X, height));
                sink.EndFigure(true);
            }

            context.DrawGeometry(fill, null, area);
        }

        var line = new StreamGeometry();
        using (var sink = line.Open())
        {
            sink.BeginFigure(points[0], false);
            for (int i = 1; i < count; i++) sink.LineTo(points[i]);
            sink.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(stroke ?? Brushes.White, strokeThickness), line);
    }

    /// <summary>A dashed rule across the middle of the control; nothing when there is no brush for it.</summary>
    public static void DrawDashedRule(DrawingContext context, IBrush? brush, double width, double height)
    {
        if (brush == null) return;

        double y = Math.Round(height / 2) + 0.5;
        var pen = new Pen(brush, 1, new DashStyle(new double[] { 3, 3 }, 0));
        context.DrawLine(pen, new Point(0, y), new Point(width, y));
    }
}
