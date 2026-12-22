using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The speeds of the last seconds as two lines, the newest at the end, each over a wash of its own colour; a still line where
// there is no connection.
internal sealed class SpeedChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>> DownProperty =
        AvaloniaProperty.Register<SpeedChart, IReadOnlyList<double>>(nameof(Down), []);

    public static readonly StyledProperty<IReadOnlyList<double>> UpProperty =
        AvaloniaProperty.Register<SpeedChart, IReadOnlyList<double>>(nameof(Up), []);

    public static readonly StyledProperty<IBrush?> DownBrushProperty =
        AvaloniaProperty.Register<SpeedChart, IBrush?>(nameof(DownBrush));

    public static readonly StyledProperty<IBrush?> UpBrushProperty =
        AvaloniaProperty.Register<SpeedChart, IBrush?>(nameof(UpBrush));

    public static readonly StyledProperty<IBrush?> RestBrushProperty =
        AvaloniaProperty.Register<SpeedChart, IBrush?>(nameof(RestBrush));

    // how many the chart is wide, and the least speed that its height stands for, so that a trickle draws no mountains
    private const int Places = 40;
    private const double LeastHeight = 2;
    private const double LineWidth = 2;

    public IReadOnlyList<double> Down {
        get => GetValue(DownProperty);
        set => SetValue(DownProperty, value);
    }

    public IReadOnlyList<double> Up {
        get => GetValue(UpProperty);
        set => SetValue(UpProperty, value);
    }

    public IBrush? DownBrush {
        get => GetValue(DownBrushProperty);
        set => SetValue(DownBrushProperty, value);
    }

    public IBrush? UpBrush {
        get => GetValue(UpBrushProperty);
        set => SetValue(UpBrushProperty, value);
    }

    public IBrush? RestBrush {
        get => GetValue(RestBrushProperty);
        set => SetValue(RestBrushProperty, value);
    }

    static SpeedChart()
    {
        AffectsRender<SpeedChart>(DownProperty, UpProperty, DownBrushProperty, UpBrushProperty, RestBrushProperty);
    }

    public SpeedChart()
    {
        ClipToBounds = true;
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= LineWidth)
            return;

        if (Down.Count < 2) {
            var y = size.Height - LineWidth;
            context.DrawLine(new Pen(RestBrush, LineWidth, lineCap: PenLineCap.Round), new Point(LineWidth, y), new Point(size.Width - LineWidth, y));
            return;
        }

        var highest = Math.Max(LeastHeight, Down.Concat(Up).Max()) * 1.1;
        Draw(context, size, Down, highest, DownBrush);
        Draw(context, size, Up, highest, UpBrush);
    }

    private static void Draw(DrawingContext context, Size size, IReadOnlyList<double> values, double highest, IBrush? brush)
    {
        var step = size.Width / (Places - 1);
        var left = size.Width - (values.Count - 1) * step;
        var points = values
            .Select((x, i) => new Point(left + i * step, size.Height - LineWidth - x / highest * (size.Height - 2 * LineWidth)))
            .ToArray();

        using (context.PushOpacity(0.16))
            context.DrawGeometry(brush, null, CreateShape(points, size.Height));

        context.DrawGeometry(null, new Pen(brush, LineWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), CreateShape(points, bottom: null));
    }

    // through every point, bent halfway between two; down to the bottom for the wash
    private static StreamGeometry CreateShape(IReadOnlyList<Point> points, double? bottom)
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        path.BeginFigure(points[0], bottom != null);
        for (var i = 1; i < points.Count; i++) {
            var middle = (points[i - 1].X + points[i].X) / 2;
            path.CubicBezierTo(new Point(middle, points[i - 1].Y), new Point(middle, points[i].Y), points[i]);
        }

        if (bottom is { } y) {
            path.LineTo(new Point(points[^1].X, y));
            path.LineTo(new Point(points[0].X, y));
        }

        path.EndFigure(bottom != null);
        return shape;
    }
}
