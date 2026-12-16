using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Cefiro.Desktop.Controls;

/// <summary>Indicador circular (270°) con el valor grande en el centro, como el del panel de Windows.</summary>
public sealed class RingGauge : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Value));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Maximum), 100);
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<RingGauge, string>(nameof(Text), "—");
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<RingGauge, string>(nameof(Unit), "");
    public static readonly StyledProperty<string> CaptionProperty = AvaloniaProperty.Register<RingGauge, string>(nameof(Caption), "");
    public static readonly StyledProperty<Color> ColorProperty = AvaloniaProperty.Register<RingGauge, Color>(nameof(Color), Color.FromRgb(0x00, 0xE5, 0xFF));

    static RingGauge()
    {
        AffectsRender<RingGauge>(ValueProperty, MaximumProperty, TextProperty, UnitProperty, CaptionProperty, ColorProperty);
    }

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string Caption { get => GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public Color Color { get => GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    private static readonly Typeface Light = new(FontFamily.Default, FontStyle.Normal, FontWeight.Light);
    private static readonly Typeface Regular = new(FontFamily.Default);
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF6, 0xFF));
    private static readonly IBrush SecondaryBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0xA6, 0xC0));
    private static readonly IPen TrackPen = new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), 12, lineCap: PenLineCap.Round);

    protected override Size MeasureOverride(Size availableSize) => new(200, 200);

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = size / 2 - 10;
        if (radius <= 0)
            return;

        const double start = 135, sweep = 270;
        context.DrawGeometry(null, TrackPen, Arc(center, radius, start, sweep));

        var fraction = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;
        if (fraction > 0.002)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color, 0),
                    new GradientStop(Color.FromArgb(0xFF, (byte)Math.Min(255, Color.R + 60), (byte)Math.Min(255, Color.G + 20), 0xFF), 1),
                },
            };
            context.DrawGeometry(null, new Pen(brush, 12, lineCap: PenLineCap.Round), Arc(center, radius, start, sweep * fraction));

            // Punto brillante al final del arco.
            var end = PointAt(center, radius, start + sweep * fraction);
            context.DrawEllipse(Brushes.White, null, end, 4, 4);
        }

        var big = new FormattedText(Text, Format.Es, FlowDirection.LeftToRight, Light, size * 0.24, TextBrush);
        var unit = new FormattedText(Unit, Format.Es, FlowDirection.LeftToRight, Regular, size * 0.09, SecondaryBrush);
        var total = big.Width + unit.Width + 2;
        var y = center.Y - big.Height / 2 - size * 0.02;
        context.DrawText(big, new Point(center.X - total / 2, y));
        context.DrawText(unit, new Point(center.X - total / 2 + big.Width + 2, y + big.Height - unit.Height - size * 0.03));

        if (!string.IsNullOrEmpty(Caption))
        {
            var caption = new FormattedText(Caption, Format.Es, FlowDirection.LeftToRight, Regular, 12.5, SecondaryBrush);
            context.DrawText(caption, new Point(center.X - caption.Width / 2, center.Y + radius * 0.62));
        }
    }

    private static Point PointAt(Point center, double radius, double degrees)
    {
        var rad = degrees * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
    }

    private static StreamGeometry Arc(Point center, double radius, double startDegrees, double sweepDegrees)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.BeginFigure(PointAt(center, radius, startDegrees), false);
        ctx.ArcTo(PointAt(center, radius, startDegrees + sweepDegrees), new Size(radius, radius), 0, sweepDegrees > 180, SweepDirection.Clockwise);
        ctx.EndFigure(false);
        return geometry;
    }

    private static class Format
    {
        public static readonly System.Globalization.CultureInfo Es = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
    }
}
