using Cefiro.Ipc.Contracts;
using LibreHardwareMonitor.Hardware;

namespace Cefiro.Hardware.Lhm;

/// <summary>Filtra y traduce al español los sensores de LibreHardwareMonitor.</summary>
internal static class SensorNaming
{
    /// <summary>Nombre del componente tal y como se enseña (los genéricos de LHM, en español).</summary>
    public static string DeviceName(string lhmName) => lhmName switch
    {
        "Total Memory" or "Generic Memory" => "Memoria del sistema",
        "Virtual Memory" => "Memoria virtual",
        _ => lhmName,
    };

    public static DeviceCategory Category(HardwareType type) => type switch
    {
        HardwareType.Cpu => DeviceCategory.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => DeviceCategory.Gpu,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => DeviceCategory.Motherboard,
        HardwareType.Memory => DeviceCategory.Memory,
        _ => DeviceCategory.Other,
    };

    public static SensorKind? Kind(SensorType type) => type switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Power => SensorKind.Power,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Control => SensorKind.Control,
        SensorType.Data => SensorKind.Data,
        _ => null,
    };

    public static string Unit(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "°C",
        SensorKind.Load => "%",
        SensorKind.Clock => "MHz",
        SensorKind.Power => "W",
        SensorKind.Voltage => "V",
        SensorKind.Fan => "RPM",
        SensorKind.Control => "%",
        SensorKind.Data => "B",
        _ => "",
    };

    /// <summary>¿Merece la pena mostrar y guardar este sensor?</summary>
    public static bool Include(IHardware hardware, ISensor sensor)
    {
        if (Kind(sensor.SensorType) is null)
            return false;

        var name = sensor.Name;
        var id = hardware.Identifier.ToString();

        if (name.StartsWith("D3D ", StringComparison.Ordinal))
            return false;

        if (hardware.HardwareType == HardwareType.Memory)
        {
            if (id.StartsWith("/vram", StringComparison.Ordinal))
                return false; // memoria virtual: no aporta

            if (id.StartsWith("/memory/dimm", StringComparison.Ordinal))
                return sensor.SensorType == SensorType.Temperature && name.StartsWith("DIMM", StringComparison.Ordinal);
        }

        if (hardware.HardwareType == HardwareType.Cpu)
        {
            if (sensor.SensorType == SensorType.Voltage && name.EndsWith(" VID", StringComparison.Ordinal))
                return false;
            if (sensor.SensorType == SensorType.Clock && name.StartsWith("Core #", StringComparison.Ordinal) && name.EndsWith("(Effective)", StringComparison.Ordinal))
                return false;
        }

        if (hardware.HardwareType == HardwareType.SuperIO && sensor.SensorType == SensorType.Voltage && name == "VRef")
            return false;

        return true;
    }

    /// <summary>Descarta sensores que no existen físicamente (la placa los expone a 0).</summary>
    public static bool HasPlausibleValue(ISensor sensor) => sensor.SensorType switch
    {
        SensorType.Temperature => sensor.Value is > 0,
        SensorType.Voltage => sensor.Value is > 0,
        _ => true,
    };

    /// <summary>Nombre en español (la tabla es común con el backend de Linux: <see cref="Cefiro.Core.Sensors.SensorNames"/>).</summary>
    public static string Translate(IHardware hardware, ISensor sensor) =>
        Cefiro.Core.Sensors.SensorNames.Translate(hardware.HardwareType.ToString(), Kind(sensor.SensorType) ?? SensorKind.Other, sensor.Name);

    /// <summary>Nombre del conector físico a partir del nombre de LHM (NCT6687D de MSI).</summary>
    public static string HeaderName(string lhmName) => Cefiro.Core.Sensors.SensorNames.HeaderName(lhmName);
}
