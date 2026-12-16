namespace Cefiro.Core.Lighting;

public sealed record LightZone(int Index, string Name, string Type, int LedCount, int MinLeds, int MaxLeds, int StartLed)
{
    public bool Resizable => MinLeds != MaxLeds;
}

/// <summary>Qué admite un modo propio de un dispositivo.</summary>
[Flags]
public enum LightModeCaps
{
    None = 0,
    Speed = 1 << 0,
    Brightness = 1 << 1,
    PerLedColor = 1 << 2,
    ModeSpecificColor = 1 << 3,
    RandomColor = 1 << 4,

    /// <summary>Se puede guardar en la memoria del dispositivo con una orden explícita (placas MSI).</summary>
    ManualSave = 1 << 5,

    /// <summary>El dispositivo lo guarda solo al aplicarlo (RAM Corsair).</summary>
    AutomaticSave = 1 << 6,
}

/// <summary>Un modo propio (de hardware) de un dispositivo: lo ejecuta su firmware, sin gastar CPU.</summary>
public sealed record LightModeInfo(string Name, LightModeCaps Caps, int ColorsMin = 0, int ColorsMax = 0)
{
    public bool Has(LightModeCaps caps) => (Caps & caps) == caps;
    public bool CanSave => (Caps & (LightModeCaps.ManualSave | LightModeCaps.AutomaticSave)) != 0;
}

/// <summary>Dispositivo RGB tal y como lo ve el motor de iluminación.</summary>
public sealed class LightDevice
{
    /// <summary>Clave estable entre redetecciones: nombre + ubicación (USB/SMBus).</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }
    public string Vendor { get; init; } = "";

    /// <summary>Tipo (Motherboard, Dram, Gpu…).</summary>
    public string Kind { get; init; } = "";

    public string Location { get; init; } = "";
    public required IReadOnlyList<LightZone> Zones { get; init; }
    public int LedCount { get; init; }
    public IReadOnlyList<string> NativeModes { get; init; } = [];
    public IReadOnlyList<string> LedNames { get; init; } = [];

    /// <summary>Todos los modos de hardware (sin el modo directo), con lo que admite cada uno.</summary>
    public IReadOnlyList<LightModeInfo> HardwareModes { get; init; } = [];

    /// <summary>¿Puede guardar algún efecto en su propia memoria?</summary>
    public bool CanSaveToHardware => HardwareModes.Any(m => m.CanSave);

    /// <summary>Datos propios del backend (p. ej. el OpenRgbDevice).</summary>
    public object? Handle { get; init; }

    /// <summary>La RAM por SMBus es lenta: menos fotogramas por segundo.</summary>
    public int MaxFps => Kind == "Dram" ? 15 : 60;
}

/// <summary>Resultado de aplicar un modo de hardware.</summary>
public enum HardwareApplyOutcome
{
    /// <summary>Aplicado, sin guardar en la memoria.</summary>
    Applied,

    /// <summary>Aplicado y guardado con la orden de guardar del dispositivo.</summary>
    Saved,

    /// <summary>Aplicado; el dispositivo lo guarda solo.</summary>
    SavedAutomatically,

    /// <summary>Aplicado, pero el dispositivo no puede guardarlo.</summary>
    NotSavable,
}

/// <summary>Origen y destino de la iluminación (OpenRGB real o simulado en modo demo).</summary>
public interface ILightingBackend : IAsyncDisposable
{
    bool IsConnected { get; }
    string? ServerName { get; }
    int ProtocolVersion { get; }

    /// <summary>La lista de dispositivos ha cambiado en el servidor (o se ha perdido la conexión).</summary>
    event EventHandler? DevicesChanged;

    Task ConnectAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<LightDevice>> GetDevicesAsync(CancellationToken cancellationToken);

    /// <summary>Pone el dispositivo en su modo de control LED a LED.</summary>
    Task SetDirectModeAsync(LightDevice device, CancellationToken cancellationToken);

    /// <summary>Activa un modo propio del dispositivo.</summary>
    Task SetNativeModeAsync(LightDevice device, string mode, IReadOnlyList<Rgb> colors, double speed01, double brightness01, CancellationToken cancellationToken);

    /// <summary>
    /// Activa un modo de hardware tal y como lo describe el plan y, si <paramref name="save"/>, lo guarda en la
    /// memoria del dispositivo (que lo repetirá en cada arranque y en cualquier sistema). Espera a que el
    /// dispositivo haya recibido el modo antes de pedir que se guarde.
    /// </summary>
    Task<HardwareApplyOutcome> ApplyHardwareModeAsync(LightDevice device, HardwarePlan plan, bool save, CancellationToken cancellationToken);

    /// <summary>Envía el color de todos los LEDs del dispositivo.</summary>
    ValueTask SendColorsAsync(LightDevice device, ReadOnlyMemory<Rgb> colors, CancellationToken cancellationToken);

    Task ResizeZoneAsync(LightDevice device, int zoneIndex, int ledCount, CancellationToken cancellationToken);

    /// <summary>
    /// Pide al servidor que vuelva a detectar los dispositivos (reabre sus conexiones USB/SMBus). Hace falta
    /// tras salir de suspensión o de hibernación: el controlador USB de la placa se reinicia y el servidor se
    /// queda hablando con un dispositivo que ya no existe. Al terminar llega <see cref="DevicesChanged"/>.
    /// </summary>
    Task RescanAsync(CancellationToken cancellationToken);

    /// <summary>Envíos todavía sin confirmar (para no saturar dispositivos lentos).</summary>
    int PendingUpdates(LightDevice device);
}
