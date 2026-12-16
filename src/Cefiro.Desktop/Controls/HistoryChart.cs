using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Cefiro.Desktop.Controls;

/// <summary>Una serie del historial: valores (null = sin dato), color y si va discontinua.</summary>
public sealed record ChartSeries(IReadOnlyList<float?> Values, Color Color, bool Dashed = false);

/// <summary>Gráfica del historial (0-100) con líneas de guía, ligera (sin librerías de gráficas).</summary>
public sealed class HistoryChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartSeries>?> SeriesProperty =
        AvaloniaProperty.Register<HistoryChart, IReadOnlyList<ChartSeries>?>(nameof(Series));

    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<HistoryChart, double>(nameof(Maximum), 100);

    static HistoryChart()
    {
        AffectsRender<HistoryChart>(SeriesProperty, MaximumProperty);
    }

    public IReadOnlyList<ChartSeries>? Series { get => GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), 1);
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromRgb(0x5D, 0x68, 0x80));
    private static readonly Typeface Regular = new(FontFamily.Default);

    public override void Render(DrawingContext context)
    {
        const double left = 34, bottom = 8, top = 8;
        var width = Bounds.Width - left - 6;
        var height = Bounds.Height - top - bottom;
        if (width <= 10 || height <= 10)
            return;

        for (var i = 0; i <= 4; i++)
        {
            var y = top + height * i / 4;
            context.DrawLine(GridPen, new Point(left, y), new Point(left + width, y));
            var label = new FormattedText(((int)(Maximum * (4 - i) / 4)).ToString(), System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Regular, 11, LabelBrush);
            context.DrawText(label, new Point(left - label.Width - 6, y - label.Height / 2));
        }

        if (Series is null)
            return;

        foreach (var series in Series)
        {
            var values = series.Values;
            if (values.Count < 2)
                continue;

            var pen = new Pen(new SolidColorBrush(series.Color), 2, series.Dashed ? new DashStyle([4, 3], 0) : null, PenLineCap.Round, PenLineJoin.Round);
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var open = false;
                for (var i = 0; i < values.Count; i++)
                {
                    if (values[i] is not { } v)
                    {
                        if (open)
                            ctx.EndFigure(false);
                        open = false;
                        continue;
                    }

                    var point = new Point(left + width * i / (values.Count - 1), top + height * (1 - Math.Clamp(v / Maximum, 0, 1)));
                    if (!open)
                    {
                        ctx.BeginFigure(point, false);
                        open = true;
                    }
                    else
                    {
                        ctx.LineTo(point);
                    }
                }

                if (open)
                    ctx.EndFigure(false);
            }

            context.DrawGeometry(null, pen, geometry);
        }
    }
}
