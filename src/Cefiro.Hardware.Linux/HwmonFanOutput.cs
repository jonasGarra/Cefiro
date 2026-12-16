using System.Globalization;
using Cefiro.Core.Hardware;
using Cefiro.Core.Sensors;

namespace Cefiro.Hardware.Linux;

/// <summary>
/// Salida PWM de un chip hwmon (un conector de ventilador de la placa).
///
/// Con el driver nct6687 (placas MSI): <c>pwmN_enable</c> = 1 es control manual y 2 es la curva de la BIOS.
/// Antes del primer cambio el driver guarda el estado de la BIOS y lo restaura al escribir 2, al
/// descargarse o si caduca el «fan_control_watchdog» (ver <see cref="LinuxHardwareBackend"/>).
/// Con otros drivers se devuelve el valor de <c>pwmN_enable</c> que había al arrancar.
///
/// No valida nada: eso lo hace siempre el SafetyGuard antes de llamar.
/// </summary>
internal sealed class HwmonFanOutput : IFanOutput, IDisposable
{
    public const long ManualMode = 1;

    private readonly string _pwmPath;
    private readonly string _enablePath;
    private readonly SysfsFile _enableFile;
    private readonly long _biosMode;
    private readonly Func<float?> _readRpm;
    private readonly Func<float?> _readPwm;
    private readonly Action _onManual;
    private int? _lastRaw;
    private long? _enable;

    public HwmonFanOutput(
        HwmonChip chip, int index, string? label, string device, long biosMode,
        string? rpmSensorId, Func<float?> readRpm, Func<float?> readPwm, Action onManual)
    {
        _pwmPath = chip.PathOf($"pwm{index}");
        _enablePath = chip.PathOf($"pwm{index}_enable");
        _enableFile = new SysfsFile(_enablePath);
        _biosMode = biosMode;
        _readRpm = readRpm;
        _readPwm = readPwm;
        _onManual = onManual;

        Id = $"{chip.IdPrefix}/pwm{index}";
        ControlSensorId = Id;
        RpmSensorId = rpmSensorId;
        Header = label is null ? $"FAN{index}" : SensorNames.HeaderName(label);
        Device = device;
        DefaultName = Header;
    }

    public string Id { get; }
    public string Header { get; }
    public string Device { get; }
    public string DefaultName { get; }
    public bool IsGpu => false;
    public string? RpmSensorId { get; }
    public string ControlSensorId { get; }
    public float HardwareMinimumPercent => 0;
    public float HardwareMaximumPercent => 100;

    public float? Rpm => _readRpm();

    /// <summary>Salida actual en % (el driver da 0-255).</summary>
    public float? OutputPercent => _readPwm() is { } raw ? raw / 255f * 100f : null;

    public bool IsSoftwareControlled => _enable == ManualMode;

    /// <summary>Lo llama el backend en cada ciclo con el valor de pwmN_enable.</summary>
    internal void RefreshMode()
    {
        _enable = _enableFile.TryReadLong(out var mode) ? mode : null;
    }

    public void SetPercent(float percent)
    {
        var raw = (int)Math.Clamp(MathF.Round(percent / 100f * 255f), 0, 255);

        // Solo se escribe si cambia algo (menos tráfico con el chip).
        if (_enable == ManualMode && _lastRaw == raw)
            return;

        if (_enable != ManualMode)
        {
            Sysfs.Write(_enablePath, ManualMode.ToString(CultureInfo.InvariantCulture));
            _enable = ManualMode;
            _onManual();
        }

        Sysfs.Write(_pwmPath, raw.ToString(CultureInfo.InvariantCulture));
        _lastRaw = raw;
    }

    public void ReleaseToBios()
    {
        Sysfs.Write(_enablePath, _biosMode.ToString(CultureInfo.InvariantCulture));
        _enable = _biosMode;
        _lastRaw = null;
    }

    /// <summary>
    /// Al arrancar: si una ejecución anterior se cerró de golpe dejando el conector en manual (y el driver
    /// todavía no lo había devuelto), se devuelve ya a la BIOS.
    /// </summary>
    internal bool ResetToBiosAtStartup()
    {
        RefreshMode();
        if (_enable != ManualMode)
            return false;

        ReleaseToBios();
        return true;
    }

    public void Dispose() => _enableFile.Dispose();
}
