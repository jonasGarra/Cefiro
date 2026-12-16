using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Cefiro.Desktop.Controls;

/// <summary>Vista previa de una tira de LEDs: un punto por LED con su color actual (y un halo si está encendido).</summary>
public sealed class LedStrip : Control
{
    public static readonly StyledProperty<IReadOnlyList<Color>?> ColorsProperty =
        AvaloniaProperty.Register<LedStrip, IReadOnlyList<Color>?>(nameof(Colors));

    static LedStrip()
    {
        AffectsRender<LedStrip>(ColorsProperty);
    }

    public IReadOnlyList<Color>? Colors { get => GetValue(ColorsProperty); set => SetValue(ColorsProperty, value); }

    private static readonly IBrush OffBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    protected override Size MeasureOverride(Size availableSize) => new(Math.Min(availableSize.Width, 320), 18);

    public override void Render(DrawingContext context)
    {
        var colors = Colors;
        if (colors is null || colors.Count == 0)
            return;

        var height = Bounds.Height;
        var step = Math.Min(20, Bounds.Width / colors.Count);
        var radius = Math.Max(1.5, Math.Min(height / 2 - 2, step / 2 - 1));
        var y = height / 2;

        for (var i = 0; i < colors.Count; i++)
        {
            var c = colors[i];
            var center = new Point(step * i + step / 2, y);
            var lit = c.R + c.G + c.B > 30;
            if (lit)
            {
                context.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x40, c.R, c.G, c.B)), null, center, radius + 2.5, radius + 2.5);
                context.DrawEllipse(new SolidColorBrush(c), null, center, radius, radius);
            }
            else
            {
                context.DrawEllipse(OffBrush, null, center, radius, radius);
            }
        }
    }
}
