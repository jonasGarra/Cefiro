using Cefiro.Core.Hardware;
using Cefiro.Core.Sensors;

namespace Cefiro.Hardware.Linux;

/// <summary>
/// Una gráfica NVIDIA leída por NVML. Se lee una vez por ciclo (unas pocas llamadas al driver) y los
/// sensores y las salidas de ventilador usan esa copia.
/// </summary>
internal sealed class NvmlGpu
{
    private readonly Nvml _nvml;
    private readonly nint _device;

    public NvmlGpu(Nvml nvml, uint index)
    {
        _nvml = nvml;
        Index = index;
        _device = nvml.Device(index);
        Name = nvml.Name(_device) is { Length: > 0 } n ? (n.StartsWith("NVIDIA", StringComparison.Ordinal) ? n : "NVIDIA " + n) : $"NVIDIA GPU {index}";
        FanCount = nvml.FanCount(_device);
        FanLimits = nvml.FanLimits(_device);
        FanPercent = new float?[FanCount];
        FanRpm = new float?[FanCount];
        FanPolicy = new uint?[FanCount];
        Update();
    }

    public uint Index { get; }
    public string Name { get; }
    public uint FanCount { get; }
    public (uint Min, uint Max)? FanLimits { get; }
    public string IdPrefix => $"/gpu/nvidia/{Index}";

    public float? Temperature { get; private set; }
    public float? CoreLoad { get; private set; }
    public float? MemoryControllerLoad { get; private set; }
    public float? PowerWatts { get; private set; }
    public float? CoreClock { get; private set; }
    public float? MemoryClock { get; private set; }
    public float? MemoryTotalBytes { get; private set; }
    public float? MemoryUsedBytes { get; private set; }
    public float?[] FanPercent { get; }
    public float?[] FanRpm { get; }
    public uint?[] FanPolicy { get; }

    public bool HasFanRpm => _nvml.HasFanRpm && FanRpm.Any(r => r is not null);

    public void Update()
    {
        Temperature = _nvml.Temperature(_device);
        if (_nvml.Utilization(_device) is { } u)
        {
            CoreLoad = u.Gpu;
            MemoryControllerLoad = u.Memory;
        }
        else
        {
            CoreLoad = MemoryControllerLoad = null;
        }

        PowerWatts = _nvml.PowerMilliwatts(_device) is { } mw ? mw / 1000f : null;
        CoreClock = _nvml.Clock(_device, 0);
        MemoryClock = _nvml.Clock(_device, 2);

        if (_nvml.MemoryInfo(_device) is { } m)
        {
            MemoryTotalBytes = m.Total;
            MemoryUsedBytes = m.Used;
        }

        for (uint f = 0; f < FanCount; f++)
        {
            FanPercent[f] = _nvml.FanPercent(_device, f);
            FanRpm[f] = _nvml.FanRpm(_device, f);
            FanPolicy[f] = _nvml.FanPolicy(_device, f);
        }
    }

    public void SetFan(uint fan, uint percent) => _nvml.SetFanPercent(_device, fan, percent);

    public void SetFanAutomatic(uint fan) => _nvml.SetFanAutomatic(_device, fan);
}

/// <summary>Un ventilador de la gráfica NVIDIA. «BIOS» aquí es la curva automática del driver.</summary>
internal sealed class NvmlFanOutput : IFanOutput
{
    private readonly NvmlGpu _gpu;
    private readonly uint _fan;
    private uint? _lastSet;

    public NvmlFanOutput(NvmlGpu gpu, uint fan)
    {
        _gpu = gpu;
        _fan = fan;
        Id = $"{gpu.IdPrefix}/control/{fan}";
        ControlSensorId = Id;
        RpmSensorId = gpu.HasFanRpm ? $"{gpu.IdPrefix}/fan/{fan}" : null;
        Header = SensorNames.HeaderName($"GPU Fan {fan + 1}");
        Device = gpu.Name;
        DefaultName = $"Ventiladores GPU ({fan + 1})";
    }

    public string Id { get; }
    public string Header { get; }
    public string Device { get; }
    public string DefaultName { get; }
    public bool IsGpu => true;
    public string? RpmSensorId { get; }
    public string ControlSensorId { get; }

    /// <summary>Mínimo que admite la tarjeta (30 % en una RTX 5070).</summary>
    public float HardwareMinimumPercent => _gpu.FanLimits?.Min ?? 30;

    public float HardwareMaximumPercent => _gpu.FanLimits?.Max ?? 100;

    public float? Rpm => _gpu.FanRpm[_fan];
    public float? OutputPercent => _gpu.FanPercent[_fan];
    public bool IsSoftwareControlled => _gpu.FanPolicy[_fan] == Nvml.FanPolicyManual;

    public void SetPercent(float percent)
    {
        var value = (uint)Math.Clamp(MathF.Round(percent), HardwareMinimumPercent, HardwareMaximumPercent);
        if (IsSoftwareControlled && _lastSet == value)
            return;

        _gpu.SetFan(_fan, value);
        _gpu.FanPolicy[_fan] = Nvml.FanPolicyManual;
        _lastSet = value;
    }

    public void ReleaseToBios()
    {
        _gpu.SetFanAutomatic(_fan);
        _gpu.FanPolicy[_fan] = 0;
        _lastSet = null;
    }
}
