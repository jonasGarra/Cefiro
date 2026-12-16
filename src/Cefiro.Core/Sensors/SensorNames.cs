using System.Text.RegularExpressions;
using Cefiro.Ipc.Contracts;

namespace Cefiro.Core.Sensors;

/// <summary>
/// Traducción al español de los nombres originales de los sensores. Es común a los dos backends:
/// LibreHardwareMonitor (Windows) y el de Linux, que usa a propósito los mismos nombres originales
/// ("Core (Tctl/Tdie)", "CPU Total", "System Fan #4"…) para que todo lo demás funcione igual.
/// </summary>
/// <remarks><paramref name="hardwareType"/> es el tipo de LibreHardwareMonitor: Cpu, GpuNvidia, GpuAmd, GpuIntel, Memory, SuperIO.</remarks>
public static partial class SensorNames
{
    public static string Translate(string hardwareType, SensorKind kind, string n)
    {
        switch (hardwareType)
        {
            case "Cpu":
                switch (kind)
                {
                    case SensorKind.Temperature:
                        if (n == "Core (Tctl/Tdie)") return "Temperatura CPU (Tctl/Tdie)";
                        if (CcdRegex().Match(n) is { Success: true } ccd) return $"Temperatura CCD{ccd.Groups[1].Value}";
                        if (n is "Package" or "CPU Package") return "Temperatura CPU (paquete)";
                        if (n == "Core Max") return "Núcleo más caliente";
                        if (n == "Core Average") return "Temperatura media de núcleos";
                        if (CoreRegex().Match(n) is { Success: true } ct) return $"Temperatura núcleo {ct.Groups[1].Value}";
                        break;
                    case SensorKind.Load:
                        if (n == "CPU Total") return "Uso de CPU";
                        if (n == "CPU Core Max") return "Hilo más cargado";
                        if (CpuThreadRegex().Match(n) is { Success: true } t) return $"Uso hilo {t.Groups[1].Value}";
                        break;
                    case SensorKind.Clock:
                        if (n == "Bus Speed") return "Frecuencia del bus";
                        if (n == "Cores (Average)") return "Frecuencia media";
                        if (n == "Cores (Average Effective)") return "Frecuencia efectiva media";
                        if (CoreRegex().Match(n) is { Success: true } c) return $"Frecuencia núcleo {c.Groups[1].Value}";
                        break;
                    case SensorKind.Power:
                        if (n is "Package" or "CPU Package") return "Consumo de la CPU";
                        if (CoreSmuRegex().Match(n) is { Success: true } p) return $"Consumo núcleo {p.Groups[1].Value}";
                        if (n == "SoC") return "Consumo SoC";
                        break;
                    case SensorKind.Voltage:
                        if (n.StartsWith("Core (SVI", StringComparison.Ordinal)) return "Voltaje de núcleos";
                        if (n.StartsWith("SoC (SVI", StringComparison.Ordinal)) return "Voltaje SoC";
                        break;
                }

                break;

            case "GpuNvidia" or "GpuAmd" or "GpuIntel":
                switch (kind)
                {
                    case SensorKind.Temperature:
                        if (n == "GPU Core") return "Temperatura GPU";
                        if (n == "GPU Hot Spot") return "Punto más caliente";
                        if (n == "GPU Memory Junction") return "Unión de memoria";
                        if (HotSpotRegex().Match(n) is { Success: true } hs) return $"Punto caliente {hs.Groups[1].Value}";
                        if (GpuMemRegex().Match(n) is { Success: true } gm) return $"Memoria GPU {gm.Groups[1].Value}";
                        break;
                    case SensorKind.Load:
                        if (n == "GPU Core") return "Uso de GPU";
                        if (n == "GPU Memory Controller") return "Controlador de memoria";
                        if (n == "GPU Video Engine") return "Motor de vídeo";
                        if (n == "GPU Bus") return "Bus PCIe";
                        if (n == "GPU Memory") return "VRAM ocupada";
                        if (n == "GPU Power") return "Límite de consumo usado";
                        if (n == "GPU Board Power") return "Consumo de la tarjeta (%)";
                        break;
                    case SensorKind.Clock:
                        if (n == "GPU Core") return "Frecuencia GPU";
                        if (n == "GPU Memory") return "Frecuencia de memoria";
                        break;
                    case SensorKind.Power:
                        if (n == "GPU Package") return "Consumo de la GPU";
                        break;
                    case SensorKind.Voltage:
                        if (n == "GPU Core Voltage") return "Voltaje GPU";
                        break;
                    case SensorKind.Data:
                        if (n == "GPU Memory Used") return "VRAM usada";
                        if (n == "GPU Memory Free") return "VRAM libre";
                        if (n == "GPU Memory Total") return "VRAM total";
                        break;
                    case SensorKind.Fan:
                        if (GpuFanRegex().Match(n) is { Success: true } f) return $"Ventilador GPU {f.Groups[1].Value}";
                        break;
                    case SensorKind.Control:
                        if (GpuFanRegex().Match(n) is { Success: true } fc) return $"Salida ventilador GPU {fc.Groups[1].Value}";
                        break;
                }

                break;

            case "Memory":
                if (kind == SensorKind.Load && n == "Memory") return "Uso de RAM";
                if (n == "Memory Used") return "RAM usada";
                if (n == "Memory Available") return "RAM libre";
                if (kind == SensorKind.Temperature && DimmRegex().Match(n) is { Success: true } d) return $"Temperatura RAM (ranura {d.Groups[1].Value})";
                break;

            case "SuperIO":
                switch (kind)
                {
                    case SensorKind.Temperature:
                        return n switch
                        {
                            "CPU" => "CPU (sensor de la placa)",
                            "System" => "Placa base",
                            "VRM MOS" => "VRM",
                            "PCH" => "Chipset",
                            "CPU Socket" => "Zócalo de la CPU",
                            "PCIe x1" => "Zona PCIe x1",
                            "M2_1" => "M.2 n.º 1",
                            _ => n.Replace("M2 #", "M.2 n.º ", StringComparison.Ordinal),
                        };
                    case SensorKind.Voltage:
                        return n switch
                        {
                            "+12V" => "+12 V",
                            "+5V" => "+5 V",
                            "+3.3V" => "+3,3 V",
                            "DIMM" or "DRAM" => "Voltaje de la RAM",
                            "CPU Vcore" => "Voltaje de núcleos (placa)",
                            "CPU Soc" => "Voltaje SoC (placa)",
                            "Chipset" => "Voltaje del chipset",
                            "CPU Termination" => "Terminación CPU",
                            "VSB" => "3,3 V en reposo",
                            "CMOS Battery" => "Pila CMOS",
                            _ => n.Replace("Voltage #", "Voltaje ", StringComparison.Ordinal),
                        };
                    case SensorKind.Fan:
                        return HeaderName(n);
                    case SensorKind.Control:
                        return $"{HeaderName(n)} (salida)";
                }

                break;
        }

        return n;
    }

    /// <summary>Nombre del conector físico a partir del nombre original (NCT6687D de MSI y GPU).</summary>
    public static string HeaderName(string rawName)
    {
        if (rawName == "CPU Fan") return "CPU_FAN1";
        if (rawName is "Pump Fan" or "Pump Fan #1" or "CPU Pump Fan") return "PUMP_FAN1";
        if (rawName == "Pump Fan #2") return "PUMP_FAN2";
        if (SystemFanRegex().Match(rawName) is { Success: true } m) return $"SYS_FAN{m.Groups[1].Value}";
        if (GpuFanRegex().Match(rawName) is { Success: true } g) return $"GPU {g.Groups[1].Value}";
        return rawName;
    }

    [GeneratedRegex(@"^CCD(\d+) \(Tdie\)$")] private static partial Regex CcdRegex();
    [GeneratedRegex(@"^CPU Core #(\d+)$")] private static partial Regex CpuThreadRegex();
    [GeneratedRegex(@"^Core #(\d+)$")] private static partial Regex CoreRegex();
    [GeneratedRegex(@"^Core #(\d+) \(SMU\)$")] private static partial Regex CoreSmuRegex();
    [GeneratedRegex(@"^GPU Hot Spot #(\d+)$")] private static partial Regex HotSpotRegex();
    [GeneratedRegex(@"^GPU Memory #(\d+)$")] private static partial Regex GpuMemRegex();
    [GeneratedRegex(@"^GPU Fan (\d+)$")] private static partial Regex GpuFanRegex();
    [GeneratedRegex(@"^DIMM #(\d+)$")] private static partial Regex DimmRegex();
    [GeneratedRegex(@"^System Fan #(\d+)$")] private static partial Regex SystemFanRegex();
}
