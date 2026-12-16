using System.Globalization;
using System.Text;
using Cefiro.Ipc.Contracts;

namespace Cefiro.Core.Lighting;

/// <summary>
/// Un efecto traducido a un modo propio de un dispositivo, listo para aplicarlo o guardarlo en su memoria.
/// </summary>
/// <param name="Mode">Nombre del modo del dispositivo ("Static", "Rainbow wave", "Custom"…).</param>
/// <param name="ModeColors">Colores del modo (para modos con colores propios, p. ej. «Color Pulse» de la RAM).</param>
/// <param name="LedColors">Un color por LED (para modos con color por LED; la placa usa el primero de cada zona).</param>
/// <param name="RandomColors">Colores aleatorios/arcoíris del propio dispositivo.</param>
/// <param name="Speed01">Velocidad de 0 (lenta) a 1 (rápida).</param>
/// <param name="Brightness01">Brillo de 0 a 1 (si el modo no tiene brillo propio, ya va aplicado a los colores).</param>
/// <param name="Exact">El dispositivo reproduce el efecto de Céfiro; si no, es una aproximación (p. ej. Música → su primer color).</param>
/// <param name="Description">Qué se guarda, en español.</param>
public sealed record HardwarePlan(
    string Mode,
    IReadOnlyList<Rgb> ModeColors,
    Rgb[] LedColors,
    bool RandomColors,
    double Speed01,
    double Brightness01,
    bool Exact,
    string Description)
{
    /// <summary>Huella para saber si dos planes producen lo mismo en el dispositivo.</summary>
    public string Signature
    {
        get
        {
            var sb = new StringBuilder(Mode.Length + LedColors.Length * 6 + 64);
            sb.Append(Mode).Append('|').Append(RandomColors ? '1' : '0').Append('|')
              .Append(Speed01.ToString("0.00", CultureInfo.InvariantCulture)).Append('|')
              .Append(Brightness01.ToString("0.00", CultureInfo.InvariantCulture)).Append('|');
            foreach (var c in ModeColors)
                sb.Append(c.ToHex());
            sb.Append('|');
            foreach (var c in LedColors)
                sb.Append(c.R.ToString("X2", CultureInfo.InvariantCulture)).Append(c.G.ToString("X2", CultureInfo.InvariantCulture)).Append(c.B.ToString("X2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}

/// <summary>
/// Traduce la configuración de iluminación de Céfiro a un modo propio de cada dispositivo que se pueda
/// guardar en su memoria. Es lo que hace que las luces se vean igual en la BIOS, al arrancar y en
/// cualquier sistema, aunque Céfiro no esté en marcha.
/// </summary>
public static class HardwareLightingPlanner
{
    private static readonly EffectDto OffEffect = new() { Kind = EffectKind.Static, Colors = ["#000000"], Brightness = 100 };

    /// <summary>Modos del dispositivo que sirven para cada efecto, por orden de preferencia.</summary>
    internal static IReadOnlyList<string> Candidates(EffectKind kind) => kind switch
    {
        EffectKind.Off or EffectKind.Static => ["Static", "Custom"],
        EffectKind.Breathing => ["Breathing", "Color Pulse", "Pulse"],
        EffectKind.Rainbow => ["Rainbow wave", "Rainbow", "Spectrum Cycle", "Color shift"],
        EffectKind.Wave => ["Color wave", "Wave", "Visor", "Marquee", "Rainbow wave"],
        EffectKind.ColorCycle => ["Color shift", "Spectrum Cycle", "Color cycle", "Rainbow"],
        EffectKind.Comet => ["Meteor", "Comet", "Marquee", "Visor", "Rain"],
        _ => [],
    };

    /// <summary>
    /// Plan para un dispositivo, o null si no tiene nada que guardar (sin efecto asignado o sin modos que se
    /// puedan guardar).
    /// </summary>
    /// <param name="nightFactor">Brillo del modo noche (1 = sin modo noche). Lo que se guarda va siempre sin él.</param>
    public static HardwarePlan? Plan(LightDevice device, LightingSettingsDto settings, double nightFactor = 1)
    {
        if (!device.CanSaveToHardware)
            return null;

        // 1) Qué efecto tiene el dispositivo entero y cada zona ("la última capa gana").
        EffectDto? whole;
        var zoneEffects = new Dictionary<int, EffectDto>();
        var exact = true;
        var uncoveredZonesOff = false;

        if (!settings.Enabled || nightFactor <= 0)
        {
            whole = OffEffect;
        }
        else if (settings.SyncAll)
        {
            whole = settings.SyncEffect;
        }
        else
        {
            var layers = settings.Layers.Where(l => l.Target.DeviceKey == device.Key).ToList();
            if (layers.Count == 0)
                return null; // este dispositivo no tiene efecto asignado: no se toca

            whole = null;
            foreach (var layer in layers)
            {
                if (layer.Target.LedIndex is { } led)
                {
                    // Un LED suelto: el hardware solo admite un color por zona.
                    exact = false;
                    if (ZoneOfLed(device, led) is { } z)
                        zoneEffects[z] = layer.Effect;
                }
                else if (layer.Target.ZoneIndex is { } zone)
                {
                    zoneEffects[zone] = layer.Effect;
                }
                else
                {
                    whole = layer.Effect;
                    zoneEffects.Clear();
                }
            }

            if (whole is null)
            {
                // Solo capas por zona: las zonas sin capa quedan apagadas, como hace Céfiro.
                whole = zoneEffects.Values.First();
                uncoveredZonesOff = true;
            }
        }

        // 2) Un solo modo para todo el dispositivo (los dispositivos no mezclan modos por zona).
        var mainKind = Normalize(whole.Kind);
        var kinds = zoneEffects.Values.Select(e => Normalize(e.Kind)).Append(mainKind).Distinct().ToList();
        if (kinds.Count > 1)
            exact = false;
        if (uncoveredZonesOff && mainKind != EffectKind.Static)
            exact = false; // un efecto animado se vería también en las zonas sin capa

        var (mode, modeExact) = ChooseMode(device, whole);
        if (mode is null)
            return null;
        exact &= modeExact;

        // 3) Brillo, velocidad y colores.
        var brightness = whole.Brightness / 100.0 * settings.Brightness / 100.0 * Math.Clamp(nightFactor, 0, 1);
        var hasBrightness = mode.Has(LightModeCaps.Brightness);

        Rgb ZoneColor(EffectDto effect)
        {
            var color = effect.Kind == EffectKind.Off ? Rgb.Black : Rgb.FromHex(effect.Colors.FirstOrDefault(), Rgb.White);
            var effectBrightness = effect.Brightness / 100.0 * settings.Brightness / 100.0 * Math.Clamp(nightFactor, 0, 1);
            // Con brillo propio del modo, el color va a tope y lo atenúa el dispositivo (relativo al brillo general del modo).
            var factor = hasBrightness ? (brightness > 0 ? effectBrightness / brightness : 0) : effectBrightness;
            return color.Scale(factor);
        }

        var ledColors = new Rgb[Math.Max(0, device.LedCount)];
        var baseColor = ZoneColor(whole);
        if (device.Zones.Count == 0)
        {
            Array.Fill(ledColors, baseColor);
        }
        else
        {
            foreach (var zone in device.Zones)
            {
                var color = zoneEffects.TryGetValue(zone.Index, out var ze) ? ZoneColor(ze)
                    : uncoveredZonesOff ? Rgb.Black
                    : baseColor;
                var start = Math.Clamp(zone.StartLed, 0, ledColors.Length);
                var count = Math.Clamp(zone.LedCount, 0, ledColors.Length - start);
                ledColors.AsSpan(start, count).Fill(color);
            }
        }

        var modeColors = whole.Kind == EffectKind.Off
            ? new List<Rgb> { Rgb.Black }
            : whole.Colors.Select(h => Rgb.FromHex(h, Rgb.White).Scale(hasBrightness ? 1 : brightness)).ToList();
        if (mode.ColorsMax > 0 && modeColors.Count > mode.ColorsMax)
            modeColors = modeColors.Take(mode.ColorsMax).ToList();
        while (mode.ColorsMin > 0 && modeColors.Count < mode.ColorsMin)
            modeColors.Add(modeColors.Count > 0 ? modeColors[0] : Rgb.White);

        var random = whole.Kind is EffectKind.Rainbow or EffectKind.ColorCycle
                     || !(mode.Has(LightModeCaps.PerLedColor) || mode.Has(LightModeCaps.ModeSpecificColor));

        return new HardwarePlan(
            mode.Name,
            modeColors,
            ledColors,
            random && mode.Has(LightModeCaps.RandomColor),
            LightingEngine.SpeedToUnit(whole.Speed * settings.SpeedMultiplier),
            hasBrightness ? brightness : 1,
            exact,
            Describe(whole, mode, ledColors, device, exact));
    }

    /// <summary>Elige el modo del dispositivo. Devuelve si reproduce el efecto (true) o es una aproximación.</summary>
    internal static (LightModeInfo? Mode, bool Exact) ChooseMode(LightDevice device, EffectDto effect)
    {
        var savable = device.HardwareModes.Where(m => m.CanSave).ToList();
        if (savable.Count == 0)
            return (null, false);

        if (effect.Kind == EffectKind.DeviceMode)
        {
            var native = Find(savable, effect.NativeMode is { } n ? new[] { n } : Array.Empty<string>());
            if (native is not null)
                return (native, true);

            // No tiene ese modo: el equivalente por software, también en hardware si existe.
            var equivalent = LightingEngine.SoftwareEquivalent(effect.NativeMode);
            var fallback = Find(savable, Candidates(equivalent));
            return fallback is not null ? (fallback, equivalent != EffectKind.Static) : (Find(savable, Candidates(EffectKind.Static)), false);
        }

        var candidates = Candidates(effect.Kind);
        if (candidates.Count > 0 && Find(savable, candidates) is { } mode)
            return (mode, true);

        // Música, Temperatura o un efecto que el dispositivo no tiene: color fijo con su primer color.
        return (Find(savable, Candidates(EffectKind.Static)), false);
    }

    private static LightModeInfo? Find(IReadOnlyList<LightModeInfo> modes, IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            if (modes.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact)
                return exact;
        }

        foreach (var name in names)
        {
            if (modes.FirstOrDefault(m => m.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) is { } partial)
                return partial;
        }

        return null;
    }

    private static EffectKind Normalize(EffectKind kind) => kind == EffectKind.Off ? EffectKind.Static : kind;

    private static int? ZoneOfLed(LightDevice device, int led) =>
        device.Zones.FirstOrDefault(z => led >= z.StartLed && led < z.StartLed + z.LedCount)?.Index;

    private static string Describe(EffectDto effect, LightModeInfo mode, Rgb[] ledColors, LightDevice device, bool exact)
    {
        var what = effect.Kind switch
        {
            EffectKind.Off => "Apagado",
            EffectKind.Static when effect.Colors.Count > 0 && Rgb.FromHex(effect.Colors[0], Rgb.White) == Rgb.Black => "Apagado",
            EffectKind.Static => DistinctZoneColors(device, ledColors) is { Count: 1 } one ? $"Estático {one[0].ToHex()}" : "Estático (un color por zona)",
            EffectKind.Breathing => "Respiración",
            EffectKind.Rainbow => "Arcoíris",
            EffectKind.Wave => "Ola",
            EffectKind.ColorCycle => "Ciclo de color",
            EffectKind.Comet => "Cometa",
            EffectKind.Temperature => $"Color fijo {Rgb.FromHex(effect.Colors.FirstOrDefault(), Rgb.White).ToHex()} (Temperatura solo funciona con Céfiro en marcha)",
            EffectKind.Music => $"Color fijo {Rgb.FromHex(effect.Colors.FirstOrDefault(), Rgb.White).ToHex()} (Música solo funciona con Céfiro en marcha)",
            EffectKind.DeviceMode => $"Modo «{mode.Name}»",
            _ => effect.Kind.ToString(),
        };

        return exact || effect.Kind is EffectKind.Temperature or EffectKind.Music ? what : what + " (aproximado)";
    }

    private static List<Rgb> DistinctZoneColors(LightDevice device, Rgb[] ledColors)
    {
        if (device.Zones.Count == 0)
            return ledColors.Distinct().ToList();

        return device.Zones
            .Where(z => z.LedCount > 0 && z.StartLed < ledColors.Length)
            .Select(z => ledColors[z.StartLed])
            .Distinct()
            .ToList();
    }
}
