using System.Runtime.InteropServices;
using System.Text;

namespace Cefiro.Hardware.Linux;

/// <summary>Error de NVML con su código.</summary>
internal sealed class NvmlException(string function, int code, string message)
    : Exception($"{function}: {message} (código {code})")
{
    public int Code { get; } = code;
    public bool IsPermissionError => Code == Nvml.ErrorNoPermission;
}

/// <summary>
/// NVML (libnvidia-ml.so.1, viene con el driver propietario de NVIDIA): temperaturas, uso, consumo,
/// relojes, memoria y ventiladores de la gráfica. Leer no necesita permisos; cambiar los ventiladores sí (root).
/// Las funciones se cargan una a una: si el driver no tiene alguna (p. ej. las RPM en drivers antiguos),
/// solo falta ese dato.
/// </summary>
internal sealed unsafe class Nvml : IDisposable
{
    public const int Success = 0;
    public const int ErrorNotSupported = 3;
    public const int ErrorNoPermission = 4;

    /// <summary>Política de ventilador: 0 = automática (curva del driver), 1 = manual.</summary>
    public const uint FanPolicyManual = 1;

    private readonly nint _library;

    private readonly delegate* unmanaged<int> _init;
    private readonly delegate* unmanaged<int> _shutdown;
    private readonly delegate* unmanaged<int, nint> _errorString;
    private readonly delegate* unmanaged<uint*, int> _getCount;
    private readonly delegate* unmanaged<uint, nint*, int> _getHandle;
    private readonly delegate* unmanaged<nint, byte*, uint, int> _getName;
    private readonly delegate* unmanaged<nint, int, uint*, int> _getTemperature;
    private readonly delegate* unmanaged<nint, UtilizationRates*, int> _getUtilization;
    private readonly delegate* unmanaged<nint, uint*, int> _getPower;
    private readonly delegate* unmanaged<nint, int, uint*, int> _getClock;
    private readonly delegate* unmanaged<nint, MemoryRecord*, int> _getMemory;
    private readonly delegate* unmanaged<nint, uint*, int> _getNumFans;
    private readonly delegate* unmanaged<nint, uint, uint*, int> _getFanSpeed;
    private readonly delegate* unmanaged<nint, uint*, uint*, int> _getMinMaxFan;
    private readonly delegate* unmanaged<nint, uint, uint*, int> _getFanPolicy;
    private readonly delegate* unmanaged<nint, uint, uint, int> _setFanSpeed;
    private readonly delegate* unmanaged<nint, uint, int> _setDefaultFanSpeed;
    private readonly delegate* unmanaged<nint, FanSpeedInfo*, int> _getFanRpm;

    [StructLayout(LayoutKind.Sequential)]
    private struct UtilizationRates
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryRecord
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FanSpeedInfo
    {
        public uint Version;
        public uint Fan;
        public uint Speed;
    }

    private Nvml(nint library)
    {
        _library = library;
        _init = (delegate* unmanaged<int>)Required("nvmlInit_v2");
        _shutdown = (delegate* unmanaged<int>)Required("nvmlShutdown");
        _errorString = (delegate* unmanaged<int, nint>)Optional("nvmlErrorString");
        _getCount = (delegate* unmanaged<uint*, int>)Required("nvmlDeviceGetCount_v2");
        _getHandle = (delegate* unmanaged<uint, nint*, int>)Required("nvmlDeviceGetHandleByIndex_v2");
        _getName = (delegate* unmanaged<nint, byte*, uint, int>)Optional("nvmlDeviceGetName");
        _getTemperature = (delegate* unmanaged<nint, int, uint*, int>)Optional("nvmlDeviceGetTemperature");
        _getUtilization = (delegate* unmanaged<nint, UtilizationRates*, int>)Optional("nvmlDeviceGetUtilizationRates");
        _getPower = (delegate* unmanaged<nint, uint*, int>)Optional("nvmlDeviceGetPowerUsage");
        _getClock = (delegate* unmanaged<nint, int, uint*, int>)Optional("nvmlDeviceGetClockInfo");
        _getMemory = (delegate* unmanaged<nint, MemoryRecord*, int>)Optional("nvmlDeviceGetMemoryInfo");
        _getNumFans = (delegate* unmanaged<nint, uint*, int>)Optional("nvmlDeviceGetNumFans");
        _getFanSpeed = (delegate* unmanaged<nint, uint, uint*, int>)Optional("nvmlDeviceGetFanSpeed_v2");
        _getMinMaxFan = (delegate* unmanaged<nint, uint*, uint*, int>)Optional("nvmlDeviceGetMinMaxFanSpeed");
        _getFanPolicy = (delegate* unmanaged<nint, uint, uint*, int>)Optional("nvmlDeviceGetFanControlPolicy_v2");
        _setFanSpeed = (delegate* unmanaged<nint, uint, uint, int>)Optional("nvmlDeviceSetFanSpeed_v2");
        _setDefaultFanSpeed = (delegate* unmanaged<nint, uint, int>)Optional("nvmlDeviceSetDefaultFanSpeed_v2");
        _getFanRpm = (delegate* unmanaged<nint, FanSpeedInfo*, int>)Optional("nvmlDeviceGetFanSpeedRPM");
    }

    /// <summary>Carga e inicia NVML. Devuelve null (con el motivo) si no hay driver de NVIDIA.</summary>
    public static Nvml? TryOpen(out string? error)
    {
        error = null;
        if (!NativeLibrary.TryLoad("libnvidia-ml.so.1", out var library) && !NativeLibrary.TryLoad("libnvidia-ml.so", out library))
        {
            error = "No está la biblioteca de NVIDIA (libnvidia-ml.so.1).";
            return null;
        }

        Nvml nvml;
        try
        {
            nvml = new Nvml(library);
        }
        catch (EntryPointNotFoundException ex)
        {
            NativeLibrary.Free(library);
            error = $"NVML incompleto: {ex.Message}";
            return null;
        }

        var code = nvml._init();
        if (code != Success)
        {
            error = $"NVML no se pudo iniciar: {nvml.ErrorText(code)} (código {code})";
            NativeLibrary.Free(library);
            return null;
        }

        return nvml;
    }

    public bool CanSetFans => _setFanSpeed != null && _setDefaultFanSpeed != null;
    public bool HasFanRpm => _getFanRpm != null;

    public uint DeviceCount()
    {
        uint count;
        Check(_getCount(&count), "nvmlDeviceGetCount_v2");
        return count;
    }

    public nint Device(uint index)
    {
        nint handle;
        Check(_getHandle(index, &handle), "nvmlDeviceGetHandleByIndex_v2");
        return handle;
    }

    public string? Name(nint device)
    {
        if (_getName == null)
            return null;

        var buffer = stackalloc byte[96];
        return _getName(device, buffer, 96) == Success ? Encoding.UTF8.GetString(buffer, IndexOfZero(buffer, 96)) : null;
    }

    /// <summary>Temperatura del núcleo en °C.</summary>
    public uint? Temperature(nint device)
    {
        uint value;
        return _getTemperature != null && _getTemperature(device, 0, &value) == Success ? value : null;
    }

    public (uint Gpu, uint Memory)? Utilization(nint device)
    {
        UtilizationRates value;
        return _getUtilization != null && _getUtilization(device, &value) == Success ? (value.Gpu, value.Memory) : null;
    }

    /// <summary>Consumo en milivatios.</summary>
    public uint? PowerMilliwatts(nint device)
    {
        uint value;
        return _getPower != null && _getPower(device, &value) == Success ? value : null;
    }

    /// <summary>Reloj en MHz. Tipo: 0 = gráficos, 2 = memoria.</summary>
    public uint? Clock(nint device, int type)
    {
        uint value;
        return _getClock != null && _getClock(device, type, &value) == Success ? value : null;
    }

    public (ulong Total, ulong Used)? MemoryInfo(nint device)
    {
        MemoryRecord value;
        return _getMemory != null && _getMemory(device, &value) == Success ? (value.Total, value.Used) : null;
    }

    public uint FanCount(nint device)
    {
        uint value;
        return _getNumFans != null && _getNumFans(device, &value) == Success ? value : 0;
    }

    /// <summary>Velocidad actual del ventilador en % (la que el driver le está pidiendo).</summary>
    public uint? FanPercent(nint device, uint fan)
    {
        uint value;
        return _getFanSpeed != null && _getFanSpeed(device, fan, &value) == Success ? value : null;
    }

    public (uint Min, uint Max)? FanLimits(nint device)
    {
        uint min, max;
        return _getMinMaxFan != null && _getMinMaxFan(device, &min, &max) == Success ? (min, max) : null;
    }

    public uint? FanPolicy(nint device, uint fan)
    {
        uint value;
        return _getFanPolicy != null && _getFanPolicy(device, fan, &value) == Success ? value : null;
    }

    public uint? FanRpm(nint device, uint fan)
    {
        if (_getFanRpm == null)
            return null;

        var info = new FanSpeedInfo { Version = (uint)sizeof(FanSpeedInfo) | (1u << 24), Fan = fan };
        return _getFanRpm(device, &info) == Success ? info.Speed : null;
    }

    public void SetFanPercent(nint device, uint fan, uint percent)
    {
        if (_setFanSpeed == null)
            throw new NotSupportedException("Este driver de NVIDIA no permite fijar la velocidad de los ventiladores.");
        Check(_setFanSpeed(device, fan, percent), "nvmlDeviceSetFanSpeed_v2");
    }

    /// <summary>Devuelve el ventilador a la curva automática del driver.</summary>
    public void SetFanAutomatic(nint device, uint fan)
    {
        if (_setDefaultFanSpeed == null)
            throw new NotSupportedException("Este driver de NVIDIA no permite devolver los ventiladores al modo automático.");
        Check(_setDefaultFanSpeed(device, fan), "nvmlDeviceSetDefaultFanSpeed_v2");
    }

    private void Check(int code, string function)
    {
        if (code != Success)
            throw new NvmlException(function, code, ErrorText(code));
    }

    private string ErrorText(int code)
    {
        if (_errorString != null && _errorString(code) is var p && p != 0)
            return Marshal.PtrToStringUTF8(p) ?? $"error {code}";
        return $"error {code}";
    }

    private void* Required(string name) => (void*)NativeLibrary.GetExport(_library, name);

    private void* Optional(string name) => NativeLibrary.TryGetExport(_library, name, out var address) ? (void*)address : null;

    private static int IndexOfZero(byte* buffer, int length)
    {
        for (var i = 0; i < length; i++)
        {
            if (buffer[i] == 0)
                return i;
        }

        return length;
    }

    public void Dispose()
    {
        try { _shutdown(); }
        catch { /* el proceso se cierra igual */ }
        NativeLibrary.Free(_library);
    }
}
