using System.Globalization;
using Avalonia.Media;

namespace Cefiro.Desktop.Infrastructure;

/// <summary>Formato de los valores, en español (coma decimal), como en la interfaz de Windows.</summary>
public static class Format
{
    public static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Unidades de temperatura elegidas en Ajustes.</summary>
    public static bool Fahrenheit { get; set; }

    public static string Temperature(float? celsius) => celsius is { } c
        ? Fahrenheit ? (c * 9 / 5 + 32).ToString("0.0", Es) + " °F" : c.ToString("0.0", Es) + " °C"
        : "—";

    public static string TemperatureShort(float? celsius) => celsius is { } c
        ? (Fahrenheit ? c * 9 / 5 + 32 : c).ToString("0", Es)
        : "—";

    public static string TemperatureUnit => Fahrenheit ? "°F" : "°C";

    public static string Percent(float? value) => value is { } v ? v.ToString("0", Es) + " %" : "—";

    public static string Rpm(float? value) => value is { } v ? v.ToString("#,0", Es) + " RPM" : "—";

    public static string Mhz(float? value) => value is { } v
        ? v >= 1000 ? (v / 1000).ToString("0.00", Es) + " GHz" : v.ToString("0", Es) + " MHz"
        : "—";

    public static string Watts(float? value) => value is { } v ? v.ToString("0", Es) + " W" : "—";

    public static string Volts(float? value) => value is { } v ? v.ToString("0.000", Es) + " V" : "—";

    public static string Gigabytes(float? bytes) =>
        bytes is { } b ? (b / 1_073_741_824.0).ToString("0.0", Es) + " GB" : "—";

    public static string Megabytes(long bytes) => (bytes / 1_048_576.0).ToString("0", Es) + " MB";

    public static string Value(float? value, string unit) => unit switch
    {
        "°C" => Temperature(value),
        "%" => Percent(value),
        "RPM" => Rpm(value),
        "MHz" => Mhz(value),
        "W" => Watts(value),
        "V" => Volts(value),
        "B" => Gigabytes(value),
        _ => value is { } x ? x.ToString("0.##", Es) + " " + unit : "—",
    };

    /// <summary>Color de una temperatura: frío (acento) → templado (ámbar) → caliente (rosa neón).</summary>
    public static Color TemperatureColor(float? celsius, float warm = 65, float hot = 85)
    {
        if (celsius is not { } c)
            return Color.FromRgb(0x5D, 0x68, 0x80);

        var cool = Color.FromRgb(0x00, 0xE5, 0xFF);
        var amber = Color.FromRgb(0xFF, 0xB3, 0x00);
        var pink = Color.FromRgb(0xFF, 0x2E, 0x88);
        if (c <= warm - 15)
            return cool;
        if (c <= warm)
            return Lerp(cool, amber, (c - (warm - 15)) / 15);
        return Lerp(amber, pink, Math.Clamp((c - warm) / (hot - warm), 0, 1));
    }

    public static Color Lerp(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    public static Color FromHex(string? hex, Color fallback) =>
        Cefiro.Core.Lighting.Rgb.TryParseHex(hex, out var c) ? Color.FromRgb(c.R, c.G, c.B) : fallback;

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
