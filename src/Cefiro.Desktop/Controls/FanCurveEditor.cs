using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Cefiro.Ipc.Contracts;

namespace Cefiro.Desktop.Controls;

/// <summary>
/// Editor de curva de ventilador: arrastra los puntos (temperatura → %), doble clic para añadir uno y clic
/// derecho para quitarlo. Muestra la temperatura actual y el mínimo de seguridad (bomba, radiador, GPU).
/// La curva siempre sube: el servicio la vuelve a validar de todos modos.
/// </summary>
public sealed class FanCurveEditor : Control
{
    public static readonly StyledProperty<IReadOnlyList<CurvePointDto>?> PointsProperty =
        AvaloniaProperty.Register<FanCurveEditor, IReadOnlyList<CurvePointDto>?>(nameof(Points), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double?> CurrentTemperatureProperty =
        AvaloniaProperty.Register<FanCurveEditor, double?>(nameof(CurrentTemperature));

    public static readonly StyledProperty<double> FloorPercentProperty =
        AvaloniaProperty.Register<FanCurveEditor, double>(nameof(FloorPercent));

    private const double MinTemp = 20, MaxTemp = 100;
    private const double Left = 40, Right = 12, Top = 10, Bottom = 26;

    private List<CurvePointDto> _editing = [];
    private int _dragIndex = -1;

    static FanCurveEditor()
    {
        AffectsRender<FanCurveEditor>(PointsProperty, CurrentTemperatureProperty, FloorPercentProperty);
        FocusableProperty.OverrideDefaultValue<FanCurveEditor>(true);
    }

    public IReadOnlyList<CurvePointDto>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public double? CurrentTemperature { get => GetValue(CurrentTemperatureProperty); set => SetValue(CurrentTemperatureProperty, value); }
    public double FloorPercent { get => GetValue(FloorPercentProperty); set => SetValue(FloorPercentProperty, value); }

    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), 1);
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromRgb(0x5D, 0x68, 0x80));
    private static readonly IBrush FloorBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0x3D, 0x5A));
    private static readonly IPen CurvePen = new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)), 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen MarkerPen = new Pen(new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xB3, 0x00)), 1.5, new DashStyle([3, 3], 0));
    private static readonly IBrush PointBrush = new SolidColorBrush(Color.FromRgb(0x04, 0x12, 0x1A));
    private static readonly IPen PointPen = new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)), 2.5);
    private static readonly Typeface Regular = new(FontFamily.Default);

    private Rect Plot => new(Left, Top, Math.Max(1, Bounds.Width - Left - Right), Math.Max(1, Bounds.Height - Top - Bottom));

    private Point ToScreen(CurvePointDto p)
    {
        var r = Plot;
        return new Point(r.X + (p.Temperature - MinTemp) / (MaxTemp - MinTemp) * r.Width, r.Y + (1 - p.Percent / 100.0) * r.Height);
    }

    private (double Temp, double Percent) FromScreen(Point p)
    {
        var r = Plot;
        return (MinTemp + (p.X - r.X) / r.Width * (MaxTemp - MinTemp), (1 - (p.Y - r.Y) / r.Height) * 100);
    }

    private List<CurvePointDto> Current => _dragIndex >= 0 ? _editing : (Points ?? []).OrderBy(p => p.Temperature).ToList();

    public override void Render(DrawingContext context)
    {
        var r = Plot;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // para recibir el ratón en toda el área

        for (var t = 20; t <= 100; t += 10)
        {
            var x = r.X + (t - MinTemp) / (MaxTemp - MinTemp) * r.Width;
            context.DrawLine(GridPen, new Point(x, r.Y), new Point(x, r.Bottom));
            var label = Text($"{t}°", 11);
            context.DrawText(label, new Point(x - label.Width / 2, r.Bottom + 6));
        }

        for (var pct = 0; pct <= 100; pct += 25)
        {
            var y = r.Y + (1 - pct / 100.0) * r.Height;
            context.DrawLine(GridPen, new Point(r.X, y), new Point(r.Right, y));
            var label = Text($"{pct}%", 11);
            context.DrawText(label, new Point(r.X - label.Width - 6, y - label.Height / 2));
        }

        if (FloorPercent > 0)
        {
            var y = r.Y + (1 - FloorPercent / 100.0) * r.Height;
            context.FillRectangle(FloorBrush, new Rect(r.X, y, r.Width, r.Bottom - y));
        }

        var points = Current;
        if (points.Count > 0)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(r.X, ToScreen(points[0]).Y), false);
                foreach (var p in points)
                    ctx.LineTo(ToScreen(p));
                ctx.LineTo(new Point(r.Right, ToScreen(points[^1]).Y));
                ctx.EndFigure(false);
            }

            context.DrawGeometry(null, CurvePen, geometry);
            foreach (var p in points)
                context.DrawEllipse(PointBrush, PointPen, ToScreen(p), 6, 6);
        }

        if (CurrentTemperature is { } temp && temp is >= MinTemp and <= MaxTemp)
        {
            var x = r.X + (temp - MinTemp) / (MaxTemp - MinTemp) * r.Width;
            context.DrawLine(MarkerPen, new Point(x, r.Y), new Point(x, r.Bottom));
            var label = Text($"{temp:0} °C", 11.5, Color.FromRgb(0xFF, 0xB3, 0x00));
            context.DrawText(label, new Point(Math.Min(x + 4, r.Right - label.Width), r.Y + 2));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var position = e.GetPosition(this);
        var points = Current;
        var nearest = Nearest(points, position);
        var properties = e.GetCurrentPoint(this).Properties;

        if (properties.IsRightButtonPressed)
        {
            if (nearest >= 0 && points.Count > 2)
            {
                points.RemoveAt(nearest);
                Commit(points);
            }

            return;
        }

        if (e.ClickCount == 2 && nearest < 0)
        {
            var (temp, pct) = FromScreen(position);
            points.Add(new CurvePointDto((float)Math.Round(Math.Clamp(temp, MinTemp, MaxTemp)), (float)Math.Round(Math.Clamp(pct, 0, 100))));
            Commit(points.OrderBy(p => p.Temperature).ToList());
            return;
        }

        if (nearest >= 0)
        {
            _editing = points;
            _dragIndex = nearest;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragIndex < 0)
            return;

        var (temp, pct) = FromScreen(e.GetPosition(this));
        var lowT = _dragIndex > 0 ? _editing[_dragIndex - 1].Temperature + 1 : MinTemp;
        var highT = _dragIndex < _editing.Count - 1 ? _editing[_dragIndex + 1].Temperature - 1 : MaxTemp;
        var lowP = _dragIndex > 0 ? _editing[_dragIndex - 1].Percent : 0;
        var highP = _dragIndex < _editing.Count - 1 ? _editing[_dragIndex + 1].Percent : 100;

        _editing[_dragIndex] = new CurvePointDto(
            (float)Math.Round(Math.Clamp(temp, lowT, Math.Max(lowT, highT))),
            (float)Math.Round(Math.Clamp(pct, lowP, Math.Max(lowP, highP))));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragIndex < 0)
            return;

        _dragIndex = -1;
        e.Pointer.Capture(null);
        Commit(_editing);
    }

    private void Commit(List<CurvePointDto> points)
    {
        Points = points.ToList();
        InvalidateVisual();
    }

    private int Nearest(List<CurvePointDto> points, Point position)
    {
        var best = -1;
        var bestDistance = 14.0;
        for (var i = 0; i < points.Count; i++)
        {
            var p = ToScreen(points[i]);
            var d = Math.Sqrt(Math.Pow(p.X - position.X, 2) + Math.Pow(p.Y - position.Y, 2));
            if (d < bestDistance)
            {
                best = i;
                bestDistance = d;
            }
        }

        return best;
    }

    private static FormattedText Text(string text, double size, Color? color = null) =>
        new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, size,
            color is { } c ? new SolidColorBrush(c) : LabelBrush);
}
