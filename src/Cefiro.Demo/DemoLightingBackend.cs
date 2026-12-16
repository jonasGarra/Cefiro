using Cefiro.Core.Lighting;

namespace Cefiro.Demo;

/// <summary>
/// Dispositivos RGB simulados con la forma de los tuyos: placa MSI (JRGB1, JRGB2, JRAINBOW1, JRAINBOW2)
/// y dos módulos Vengeance RGB DDR5. Guarda los colores en memoria; no toca nada real.
/// </summary>
public sealed class DemoLightingBackend : ILightingBackend
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Rgb[]> _colors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _modes = new(StringComparer.Ordinal);
    private int _jrainbow1 = 32;
    private int _jrainbow2 = 48;
    private bool _connected;

    public bool IsConnected => _connected;
    public string? ServerName => _connected ? "OpenRGB (simulado)" : null;
    public int ProtocolVersion => 6;

    public event EventHandler? DevicesChanged;

    /// <summary>Número de envíos de colores recibidos (para los tests).</summary>
    public int SendCount { get; private set; }

    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        _connected = true;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<LightDevice>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var board = Device("MSI X670E GAMING PLUS WIFI (MS-7E16) · DEMO|HID: demo", "MSI X670E GAMING PLUS WIFI (MS-7E16) · DEMO", "MSI", "Motherboard",
                [("JRGB1", 1, 1, 1), ("JRGB2", 1, 1, 1), ("JRAINBOW1", _jrainbow1, 0, 200), ("JRAINBOW2", _jrainbow2, 0, 240)],
                MsiModes);
            var ram1 = Device("Corsair Vengeance RGB DDR5|I2C: demo 0x19", "Corsair Vengeance RGB DDR5", "Corsair", "Dram",
                [("Corsair DRAM", 10, 10, 10)], CorsairModes);
            var ram2 = Device("Corsair Vengeance RGB DDR5|I2C: demo 0x1B", "Corsair Vengeance RGB DDR5", "Corsair", "Dram",
                [("Corsair DRAM", 10, 10, 10)], CorsairModes);
            return Task.FromResult<IReadOnlyList<LightDevice>>([board, ram1, ram2]);
        }
    }

    // Los modos y lo que admiten son los que da OpenRGB 1.1 para tus dispositivos: la placa MSI (Mystic Light de
    // 185 bytes) guarda con una orden explícita y la RAM Corsair guarda sola cada cambio.
    private const LightModeCaps MsiPerLed = LightModeCaps.Brightness | LightModeCaps.Speed | LightModeCaps.PerLedColor | LightModeCaps.ManualSave;
    private const LightModeCaps MsiRandom = LightModeCaps.Brightness | LightModeCaps.Speed | LightModeCaps.RandomColor | LightModeCaps.ManualSave;

    private static readonly LightModeInfo[] MsiModes =
    [
        new("Static", LightModeCaps.Brightness | LightModeCaps.PerLedColor | LightModeCaps.ManualSave),
        new("Breathing", MsiPerLed),
        new("Flashing", MsiRandom | LightModeCaps.PerLedColor),
        new("Meteor", MsiRandom | LightModeCaps.PerLedColor),
        new("Color shift", MsiRandom),
        new("Color wave", MsiRandom | LightModeCaps.PerLedColor),
        new("Marquee", MsiPerLed),
        new("Rainbow wave", MsiRandom),
        new("Fire", MsiRandom),
    ];

    private const LightModeCaps CorsairEffect = LightModeCaps.Speed | LightModeCaps.ModeSpecificColor | LightModeCaps.RandomColor | LightModeCaps.Brightness | LightModeCaps.AutomaticSave;

    private static readonly LightModeInfo[] CorsairModes =
    [
        new("Custom", LightModeCaps.PerLedColor | LightModeCaps.AutomaticSave),
        new("Color Shift", CorsairEffect, 2, 2),
        new("Color Pulse", CorsairEffect, 2, 2),
        new("Rainbow Wave", LightModeCaps.Speed | LightModeCaps.AutomaticSave),
        new("Color Wave", CorsairEffect, 2, 2),
        new("Rainbow", LightModeCaps.Speed | LightModeCaps.AutomaticSave),
    ];

    private LightDevice Device(string key, string name, string vendor, string kind, (string Name, int Leds, int Min, int Max)[] zones, LightModeInfo[] modes)
    {
        var list = new List<LightZone>();
        var start = 0;
        for (var i = 0; i < zones.Length; i++)
        {
            var z = zones[i];
            list.Add(new LightZone(i, z.Name, z.Leds == 1 && z.Max == 1 ? "Single" : "Linear", z.Leds, z.Min, z.Max, start));
            start += z.Leds;
        }

        if (!_colors.TryGetValue(key, out var colors) || colors.Length != start)
            _colors[key] = new Rgb[start];

        return new LightDevice
        {
            Key = key,
            Name = name,
            Vendor = vendor,
            Kind = kind,
            Location = key.Split('|')[1],
            Zones = list,
            LedCount = start,
            NativeModes = modes.Where(m => m.Name != "Custom").Select(m => m.Name).ToList(),
            HardwareModes = modes,
            LedNames = Enumerable.Range(1, start).Select(i => $"LED {i}").ToList(),
        };
    }

    public Task SetDirectModeAsync(LightDevice device, CancellationToken cancellationToken)
    {
        lock (_gate)
            _modes[device.Key] = "Direct";
        return Task.CompletedTask;
    }

    public Task SetNativeModeAsync(LightDevice device, string mode, IReadOnlyList<Rgb> colors, double speed01, double brightness01, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _modes[device.Key] = mode;
            if (_colors.TryGetValue(device.Key, out var buffer) && colors.Count > 0)
                Array.Fill(buffer, colors[0].Scale(brightness01));
        }

        return Task.CompletedTask;
    }

    /// <summary>Lo guardado en la «memoria» de cada dispositivo simulado (para las pruebas).</summary>
    public IReadOnlyDictionary<string, HardwarePlan> SavedPlans
    {
        get
        {
            lock (_gate)
                return new Dictionary<string, HardwarePlan>(_saved, StringComparer.Ordinal);
        }
    }

    /// <summary>Veces que se ha escrito en la memoria de algún dispositivo (para las pruebas).</summary>
    public int SaveCount { get; private set; }

    /// <summary>Veces que se ha aplicado un modo de hardware sin guardarlo (para las pruebas).</summary>
    public int HardwareApplyCount { get; private set; }

    private readonly Dictionary<string, HardwarePlan> _saved = new(StringComparer.Ordinal);

    public Task<HardwareApplyOutcome> ApplyHardwareModeAsync(LightDevice device, HardwarePlan plan, bool save, CancellationToken cancellationToken)
    {
        var mode = device.HardwareModes.FirstOrDefault(m => m.Name.Equals(plan.Mode, StringComparison.OrdinalIgnoreCase))
                   ?? throw new ArgumentException($"El dispositivo no tiene el modo \"{plan.Mode}\".");

        lock (_gate)
        {
            _modes[device.Key] = mode.Name;
            if (_colors.TryGetValue(device.Key, out var buffer))
            {
                for (var i = 0; i < buffer.Length; i++)
                    buffer[i] = i < plan.LedColors.Length ? plan.LedColors[i] : Rgb.Black;
            }

            if (!save)
            {
                HardwareApplyCount++;
                return Task.FromResult(HardwareApplyOutcome.Applied);
            }

            if (!mode.CanSave)
                return Task.FromResult(HardwareApplyOutcome.NotSavable);

            _saved[device.Key] = plan;
            SaveCount++;
            return Task.FromResult(mode.Has(LightModeCaps.ManualSave) ? HardwareApplyOutcome.Saved : HardwareApplyOutcome.SavedAutomatically);
        }
    }

    public ValueTask SendColorsAsync(LightDevice device, ReadOnlyMemory<Rgb> colors, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_colors.TryGetValue(device.Key, out var buffer) && buffer.Length == colors.Length)
                colors.Span.CopyTo(buffer);
            SendCount++;
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Veces que se ha pedido volver a detectar (para las pruebas).</summary>
    public int RescanCount { get; private set; }

    public Task RescanAsync(CancellationToken cancellationToken)
    {
        RescanCount++;
        DevicesChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task ResizeZoneAsync(LightDevice device, int zoneIndex, int ledCount, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (zoneIndex == 2) _jrainbow1 = ledCount;
            if (zoneIndex == 3) _jrainbow2 = ledCount;
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public int PendingUpdates(LightDevice device) => 0;

    /// <summary>Colores actuales de un dispositivo (para los tests).</summary>
    public Rgb[] ColorsOf(string key)
    {
        lock (_gate)
            return _colors.TryGetValue(key, out var c) ? (Rgb[])c.Clone() : [];
    }

    public string? ModeOf(string key)
    {
        lock (_gate)
            return _modes.GetValueOrDefault(key);
    }

    public ValueTask DisposeAsync()
    {
        _connected = false;
        return ValueTask.CompletedTask;
    }
}
