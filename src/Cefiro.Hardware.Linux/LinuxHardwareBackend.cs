using System.Globalization;
using System.Text.RegularExpressions;
using Cefiro.Core.Hardware;
using Cefiro.Core.Sensors;
using Cefiro.Ipc;
using Cefiro.Ipc.Contracts;
using Microsoft.Extensions.Logging;

namespace Cefiro.Hardware.Linux;

/// <summary>
/// Backend real en Linux. Lee lo mismo que LibreHardwareMonitor en Windows y con los mismos nombres
/// originales, para que el núcleo (sensores clave, roles de ventilador, seguridad) funcione igual:
///  - CPU: temperatura (k10temp/zenpower/coretemp), uso (/proc/stat), frecuencia (cpufreq), consumo (RAPL).
///  - Placa: el chip Super I/O por hwmon (nct6687 en placas MSI): temperaturas, voltajes, RPM y salidas PWM.
///  - RAM: uso (/proc/meminfo) y temperatura de cada módulo DDR5 (spd5118) o DDR4 (jc42).
///  - GPU NVIDIA por NVML (temperatura, uso, consumo, relojes, VRAM y ventiladores); AMD por hwmon (solo lectura).
///
/// Control de ventiladores (solo como root):
///  - Placa: únicamente con el driver nct6687 (nct6687d-dkms), que guarda y restaura la curva de la BIOS.
///    Mientras Céfiro manda en algún conector se mantiene armado su «fan_control_watchdog»: si el
///    servicio muere o se cuelga, el propio driver devuelve todo a la BIOS en <see cref="WatchdogSeconds"/> s.
///  - GPU NVIDIA: NVML (la «BIOS» es la curva automática del driver).
/// </summary>
public sealed partial class LinuxHardwareBackend : IHardwareBackend
{
    /// <summary>Los sensores lentos (temperatura de la RAM por SMBus) se leen cada N ciclos.</summary>
    private const int SlowEvery = 5;

    /// <summary>Plazo del watchdog del nct6687: si Céfiro deja de renovarlo, el driver devuelve los ventiladores a la BIOS.</summary>
    public const int WatchdogSeconds = 15;

    /// <summary>Drivers de placa cuyo control de ventiladores se usa (devuelven la curva de la BIOS al escribir 2).</summary>
    internal static readonly string[] ControllableDrivers = ["nct6687", "nct6686"];

    private static readonly string[] SuperIoPrefixes = ["nct6", "it8", "f71", "w83", "asus"];

    private readonly ILogger _logger;
    private readonly string _root;
    private readonly List<SensorEntry> _sensors = [];
    private readonly List<SensorDescriptor> _descriptors = [];
    private readonly List<IFanOutput> _fanOutputs = [];
    private readonly List<HwmonFanOutput> _hwmonOutputs = [];
    private readonly List<string> _watchdogPaths = [];
    private readonly List<IDisposable> _disposables = [];
    private readonly List<NvmlGpu> _gpus = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private CpuLoadSource? _cpuLoad;
    private CpuClockSource? _cpuClock;
    private RaplSource? _rapl;
    private MemorySource? _memory;
    private Nvml? _nvml;
    private float?[] _cache = [];
    private long _updates;
    private bool _opened;
    private bool _watchdogArmed;
    private bool _watchdogErrorLogged;
    private BackendInfoDto _info = new("Linux", false, false, null, null, null, null, [], "Linux");

    private sealed record SensorEntry(SensorDescriptor Descriptor, Func<float?> Sample, bool Slow);

    public LinuxHardwareBackend(ILogger<LinuxHardwareBackend> logger) : this(logger, "/")
    {
    }

    /// <param name="root">Raíz del sistema de archivos (las pruebas usan una copia falsa de /sys y /proc).</param>
    internal LinuxHardwareBackend(ILogger logger, string root)
    {
        _logger = logger;
        _root = root;
    }

    public string Name => _nvml is null ? "Linux (hwmon)" : "Linux (hwmon + NVML)";
    public IReadOnlyList<SensorDescriptor> Sensors => _descriptors;
    public IReadOnlyList<IFanOutput> FanOutputs => _fanOutputs;
    public BackendInfoDto Info => _info;

    /// <summary>¿Se pueden controlar los ventiladores? Hace falta ser root.</summary>
    private bool IsRoot => _root == "/" ? IpcEndpoint.IsRoot() : SimulateRoot;

    /// <summary>Solo para pruebas (con una raíz falsa): simula que el proceso es root.</summary>
    internal bool SimulateRoot { get; set; }

    /// <summary>Pausa entre las dos primeras lecturas al abrir (las pruebas la ponen a cero).</summary>
    internal TimeSpan WarmupDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    public void Open()
    {
        if (_opened)
            return;
        _opened = true;

        var warnings = new List<string>();
        var root = IsRoot;
        var board = MotherboardName();
        var cpuName = CpuName();
        var chips = HwmonChip.Discover(_root);

        AddCpu(chips, cpuName ?? "CPU");
        var gpuName = AddGpus(chips, root, warnings);
        AddMemory(chips);
        var (superIo, driver) = AddMotherboard(chips, board ?? "Placa base", root, warnings);

        _cache = new float?[_sensors.Count];

        // Dos lecturas para que los usos (que se calculan por diferencia) sean válidos antes del catálogo.
        Update();
        if (WarmupDelay > TimeSpan.Zero)
            Thread.Sleep(WarmupDelay);
        Update();

        // Si una ejecución anterior se cerró de golpe dejando algún conector en manual, vuelve a la BIOS.
        foreach (var output in _hwmonOutputs)
        {
            try
            {
                if (output.ResetToBiosAtStartup())
                    _logger.LogWarning("{Header} estaba en manual al arrancar: devuelto a la BIOS", output.Header);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo restablecer {Header} a la BIOS al arrancar", output.Header);
            }
        }

        if (!root)
            warnings.Insert(0, "Sin permisos de root: se leen los sensores, pero no se pueden controlar los ventiladores ni leer el consumo de la CPU.");

        _info = new BackendInfoDto(Name, root, superIo is not null, board, superIo, cpuName, gpuName, warnings, "Linux", driver);
        foreach (var w in warnings)
            _logger.LogWarning("{Warning}", w);
    }

    // ------------------------------------------------------------------ CPU

    private void AddCpu(List<HwmonChip> chips, string device)
    {
        // Temperatura: k10temp (AMD), zenpower (AMD, alternativo) o coretemp (Intel).
        var cpuChip = chips.FirstOrDefault(c => c.Name is "k10temp" or "zenpower") ?? chips.FirstOrDefault(c => c.Name == "coretemp");
        if (cpuChip is not null)
        {
            foreach (var ch in cpuChip.Channels.Where(c => c.Kind == HwmonKind.Temperature))
            {
                var raw = CpuTemperatureName(cpuChip.Name, ch.Label, ch.Index);
                if (raw is null || _index.ContainsKey($"{cpuChip.IdPrefix}/{ch.Attribute}"))
                    continue;
                AddHwmon(cpuChip, ch, raw, device, DeviceCategory.Cpu, SensorKind.Temperature, "Cpu", 0.001);
            }
        }

        _cpuLoad = Track(new CpuLoadSource(_root));
        if (_cpuLoad.ThreadCount > 0 || _cpuLoad.Loads.Length > 0)
        {
            var load = _cpuLoad;
            Add("/cpu/load/total", "CPU Total", device, DeviceCategory.Cpu, SensorKind.Load, "Cpu", () => At(load.Loads, 0));
            for (var t = 1; t <= Math.Max(0, load.Loads.Length - 1); t++)
            {
                var index = t;
                Add($"/cpu/load/{t}", $"CPU Core #{t}", device, DeviceCategory.Cpu, SensorKind.Load, "Cpu", () => At(load.Loads, index));
            }
        }

        _cpuClock = Track(new CpuClockSource(_root));
        if (_cpuClock.CoreCount > 0)
        {
            var clock = _cpuClock;
            Add("/cpu/clock/average", "Cores (Average)", device, DeviceCategory.Cpu, SensorKind.Clock, "Cpu", () => clock.Average);
            for (var c = 0; c < clock.CoreCount; c++)
            {
                var index = c;
                Add($"/cpu/clock/{c + 1}", $"Core #{c + 1}", device, DeviceCategory.Cpu, SensorKind.Clock, "Cpu", () => clock.Cores[index]);
            }
        }

        _rapl = RaplSource.TryCreate(_root);
        if (_rapl is not null)
        {
            Track(_rapl);
            var rapl = _rapl;
            Add("/cpu/power/package", "Package", device, DeviceCategory.Cpu, SensorKind.Power, "Cpu", () => rapl.Watts);
        }
    }

    /// <summary>Nombre original (el de LHM) de una temperatura de CPU, o null si no interesa.</summary>
    internal static string? CpuTemperatureName(string driver, string? label, int index)
    {
        if (driver is "k10temp" or "zenpower")
        {
            if (label is "Tctl" or "Tdie")
                return "Core (Tctl/Tdie)";
            if (label is not null && TccdRegex().Match(label) is { Success: true } m)
                return $"CCD{m.Groups[1].Value} (Tdie)";
            return null; // Tsensor y similares: no aportan
        }

        if (label is null)
            return index == 1 ? "CPU Package" : null;
        if (label.StartsWith("Package id", StringComparison.Ordinal))
            return "CPU Package";
        if (CoreLabelRegex().Match(label) is { Success: true } core)
            return $"Core #{int.Parse(core.Groups[1].Value, CultureInfo.InvariantCulture) + 1}";
        return null;
    }

    // ------------------------------------------------------------------ GPU

    private string? AddGpus(List<HwmonChip> chips, bool root, List<string> warnings)
    {
        string? gpuName = null;

        // Con una raíz falsa (pruebas) no se toca la gráfica real del PC.
        string? nvmlError = null;
        _nvml = _root == "/" ? Nvml.TryOpen(out nvmlError) : null;
        if (_nvml is not null)
        {
            try
            {
                var count = _nvml.DeviceCount();
                for (uint i = 0; i < count; i++)
                {
                    var gpu = new NvmlGpu(_nvml, i);
                    _gpus.Add(gpu);
                    gpuName ??= gpu.Name;
                    AddNvidiaSensors(gpu);

                    if (root && _nvml.CanSetFans)
                    {
                        for (uint f = 0; f < gpu.FanCount; f++)
                            _fanOutputs.Add(new NvmlFanOutput(gpu, f));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error leyendo las gráficas NVIDIA por NVML");
                warnings.Add($"No se pudo leer la gráfica NVIDIA: {ex.Message}");
            }
        }
        else
        {
            _logger.LogDebug("NVML no disponible: {Error}", nvmlError);
        }

        // AMD por hwmon (solo lectura). Las integradas se ignoran si hay una dedicada.
        var amd = chips.Where(c => c.Name == "amdgpu").ToList();
        var discreteAmd = amd.Where(c => c.Find(HwmonKind.Fan, 1) is not null).ToList();
        var hasDiscrete = _gpus.Count > 0 || discreteAmd.Count > 0;
        foreach (var chip in amd)
        {
            var integrated = chip.Find(HwmonKind.Fan, 1) is null;
            if (integrated && hasDiscrete)
                continue;

            var name = integrated ? "AMD Radeon (integrada)" : "AMD Radeon";
            gpuName ??= name;
            AddAmdSensors(chip, name);
        }

        return gpuName;
    }

    private void AddNvidiaSensors(NvmlGpu gpu)
    {
        var p = gpu.IdPrefix;
        var d = gpu.Name;
        Add($"{p}/temperature/core", "GPU Core", d, DeviceCategory.Gpu, SensorKind.Temperature, "GpuNvidia", () => gpu.Temperature);
        Add($"{p}/load/core", "GPU Core", d, DeviceCategory.Gpu, SensorKind.Load, "GpuNvidia", () => gpu.CoreLoad);
        Add($"{p}/load/memory-controller", "GPU Memory Controller", d, DeviceCategory.Gpu, SensorKind.Load, "GpuNvidia", () => gpu.MemoryControllerLoad);
        Add($"{p}/clock/core", "GPU Core", d, DeviceCategory.Gpu, SensorKind.Clock, "GpuNvidia", () => gpu.CoreClock);
        Add($"{p}/clock/memory", "GPU Memory", d, DeviceCategory.Gpu, SensorKind.Clock, "GpuNvidia", () => gpu.MemoryClock);
        Add($"{p}/power/package", "GPU Package", d, DeviceCategory.Gpu, SensorKind.Power, "GpuNvidia", () => gpu.PowerWatts);
        Add($"{p}/data/memory-used", "GPU Memory Used", d, DeviceCategory.Gpu, SensorKind.Data, "GpuNvidia", () => gpu.MemoryUsedBytes);
        Add($"{p}/data/memory-total", "GPU Memory Total", d, DeviceCategory.Gpu, SensorKind.Data, "GpuNvidia", () => gpu.MemoryTotalBytes);

        for (uint f = 0; f < gpu.FanCount; f++)
        {
            var fan = f;
            if (gpu.HasFanRpm)
                Add($"{p}/fan/{f}", $"GPU Fan {f + 1}", d, DeviceCategory.Gpu, SensorKind.Fan, "GpuNvidia", () => gpu.FanRpm[fan]);
            Add($"{p}/control/{f}", $"GPU Fan {f + 1}", d, DeviceCategory.Gpu, SensorKind.Control, "GpuNvidia", () => gpu.FanPercent[fan]);
        }
    }

    private void AddAmdSensors(HwmonChip chip, string device)
    {
        foreach (var ch in chip.Channels)
        {
            var (raw, kind, scale) = (ch.Kind, ch.Label) switch
            {
                (HwmonKind.Temperature, "edge" or null) => ("GPU Core", SensorKind.Temperature, 0.001),
                (HwmonKind.Temperature, "junction") => ("GPU Hot Spot", SensorKind.Temperature, 0.001),
                (HwmonKind.Temperature, "mem") => ("GPU Memory Junction", SensorKind.Temperature, 0.001),
                (HwmonKind.Power, _) => ("GPU Package", SensorKind.Power, 1e-6),
                (HwmonKind.Frequency, "sclk") => ("GPU Core", SensorKind.Clock, 1e-6),
                (HwmonKind.Frequency, "mclk") => ("GPU Memory", SensorKind.Clock, 1e-6),
                (HwmonKind.Fan, _) => ($"GPU Fan {ch.Index}", SensorKind.Fan, 1.0),
                _ => ((string?)null, SensorKind.Other, 1.0),
            };

            if (raw is not null && !_index.ContainsKey($"{chip.IdPrefix}/{ch.Attribute}"))
                AddHwmon(chip, ch, raw, device, DeviceCategory.Gpu, kind, "GpuAmd", scale);
        }
    }

    // ------------------------------------------------------------------ RAM

    private void AddMemory(List<HwmonChip> chips)
    {
        const string device = "Memoria del sistema";
        _memory = Track(new MemorySource(_root));
        var memory = _memory;
        Add("/memory/load", "Memory", device, DeviceCategory.Memory, SensorKind.Load, "Memory", () => memory.LoadPercent);
        Add("/memory/used", "Memory Used", device, DeviceCategory.Memory, SensorKind.Data, "Memory", () => memory.UsedBytes);
        Add("/memory/available", "Memory Available", device, DeviceCategory.Memory, SensorKind.Data, "Memory", () => memory.AvailableBytes);

        // Temperatura de cada módulo: DDR5 (spd5118) o DDR4 (jc42). La ranura sale de la dirección del SPD (0x50 + ranura).
        foreach (var chip in chips.Where(c => c.Name is "spd5118" or "jc42").OrderBy(c => c.DeviceName, StringComparer.Ordinal))
        {
            if (chip.Find(HwmonKind.Temperature, 1) is not { } ch)
                continue;

            var slot = DimmSlot(chip.DeviceName);
            var label = slot is { } s ? $"DIMM #{s}" : $"DIMM {chip.DeviceName}";
            AddHwmon(chip, ch, label, slot is { } s2 ? $"Memoria (ranura {s2})" : "Memoria", DeviceCategory.Memory,
                SensorKind.Temperature, "Memory", 0.001, slow: true);
        }
    }

    /// <summary>"6-0051" → ranura 2 (dirección 0x51 = 0x50 + 1, contando desde 1).</summary>
    internal static int? DimmSlot(string i2cDevice)
    {
        var dash = i2cDevice.LastIndexOf('-');
        if (dash < 0 || !int.TryParse(i2cDevice.AsSpan(dash + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address))
            return null;

        return address is >= 0x50 and <= 0x57 ? address - 0x50 + 1 : null;
    }

    // ------------------------------------------------------------------ placa base

    private (string? Chip, string? Driver) AddMotherboard(List<HwmonChip> chips, string board, bool root, List<string> warnings)
    {
        var superIo = chips.FirstOrDefault(c => SuperIoPrefixes.Any(p => c.Name.StartsWith(p, StringComparison.Ordinal)) && c.Name != "nct7802");
        var isMsi = (Sysfs.ReadText(Path.Combine(_root, "sys/class/dmi/id/board_vendor")) ?? "").Contains("Micro-Star", StringComparison.OrdinalIgnoreCase);

        if (superIo is null)
        {
            warnings.Add(isMsi
                ? "No está cargado el driver de la placa (nct6687): sin él no se ven ni se controlan sus ventiladores. Instala nct6687d-dkms-git y ejecuta «sudo modprobe nct6687»."
                : "No se ha encontrado el chip de sensores de la placa base (hwmon). Prueba «sudo sensors-detect».");
            return (null, null);
        }

        if (superIo.Name == "nct6683" && isMsi)
        {
            warnings.Add("Está cargado el driver nct6683, que en placas MSI solo lee. Para controlar los ventiladores usa nct6687: " +
                         "«sudo rmmod nct6683 && sudo modprobe nct6687» (el instalador de Céfiro lo deja así para siempre).");
        }

        foreach (var ch in superIo.Channels)
        {
            switch (ch.Kind)
            {
                case HwmonKind.Temperature:
                    // Sondas que no existen: el chip las da a 0 °C o a valores imposibles.
                    if (ReadScaled(ch.InputPath, 0.001) is not (> 0 and < 125))
                        continue;
                    AddHwmon(superIo, ch, ch.Label ?? $"Temperature #{ch.Index}", board, DeviceCategory.Motherboard, SensorKind.Temperature, "SuperIO", 0.001);
                    break;
                case HwmonKind.Voltage:
                    if (ReadScaled(ch.InputPath, 0.001) is not > 0)
                        continue;
                    AddHwmon(superIo, ch, ch.Label ?? $"Voltage #{ch.Index}", board, DeviceCategory.Motherboard, SensorKind.Voltage, "SuperIO", 0.001);
                    break;
                case HwmonKind.Fan:
                    AddHwmon(superIo, ch, ch.Label ?? $"Fan #{ch.Index}", board, DeviceCategory.Motherboard, SensorKind.Fan, "SuperIO", 1.0);
                    break;
                case HwmonKind.Pwm:
                    AddHwmon(superIo, ch, ch.Label ?? $"Fan #{ch.Index}", board, DeviceCategory.Motherboard, SensorKind.Control, "SuperIO", 100.0 / 255.0);
                    break;
            }
        }

        // Salidas controlables.
        var controllable = ControllableDrivers.Contains(superIo.Name);
        var pwms = superIo.Channels.Where(c => c.Kind == HwmonKind.Pwm).ToList();
        if (pwms.Count > 0 && !controllable)
        {
            warnings.Add($"El driver {superIo.Name} se usa solo para leer: Céfiro controla los ventiladores de la placa con el driver nct6687.");
        }
        else if (controllable && root)
        {
            foreach (var pwm in pwms)
            {
                if (!Sysfs.CanWrite(pwm.InputPath) || !Sysfs.CanWrite(superIo.PathOf($"pwm{pwm.Index}_enable")))
                    continue;

                var rpmId = superIo.Find(HwmonKind.Fan, pwm.Index) is { } fan ? $"{superIo.IdPrefix}/{fan.Attribute}" : null;
                var pwmId = $"{superIo.IdPrefix}/{pwm.Attribute}";
                var output = new HwmonFanOutput(superIo, pwm.Index, pwm.Label, board, biosMode: 2,
                    rpmId, () => rpmId is null ? null : Value(rpmId), () => Value(pwmId) is { } pct ? pct * 255f / 100f : null, OnManualControl);
                _hwmonOutputs.Add(output);
                _fanOutputs.Add(output);
                _disposables.Add(output);
            }

            var watchdog = superIo.PathOf("fan_control_watchdog");
            if (File.Exists(watchdog))
                _watchdogPaths.Add(watchdog);
            else
                _logger.LogWarning("El driver {Driver} no tiene fan_control_watchdog: actualiza nct6687d-dkms-git para que la BIOS recupere los ventiladores si Céfiro se cuelga", superIo.Name);
        }

        var chipName = superIo.Name switch
        {
            "nct6687" => "Nuvoton NCT6687D",
            "nct6686" => "Nuvoton NCT6686D",
            "nct6683" => "Nuvoton NCT6683D",
            var n => n.ToUpperInvariant(),
        };
        return (chipName, superIo.Name);
    }

    // ------------------------------------------------------------------ ciclo

    public void Update()
    {
        if (!_opened)
            return;

        _cpuLoad?.Update();
        _cpuClock?.Update();
        _rapl?.Update();
        _memory?.Update();

        foreach (var gpu in _gpus)
        {
            try
            {
                gpu.Update();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error leyendo {Gpu}", gpu.Name);
            }
        }

        var slow = _updates % SlowEvery == 0;
        for (var i = 0; i < _sensors.Count && i < _cache.Length; i++)
        {
            var sensor = _sensors[i];
            if (sensor.Slow && !slow)
                continue;

            var value = sensor.Sample();
            _cache[i] = value is { } f && float.IsFinite(f) ? f : null;
        }

        foreach (var output in _hwmonOutputs)
            output.RefreshMode();

        RefreshWatchdog();
        _updates++;
    }

    public void ReadValues(Span<float?> destination)
    {
        var count = Math.Min(destination.Length, _cache.Length);
        _cache.AsSpan(0, count).CopyTo(destination);
    }

    private float? Value(string id) => _index.TryGetValue(id, out var i) && i < _cache.Length ? _cache[i] : null;

    // ------------------------------------------------------------------ watchdog del nct6687

    private void OnManualControl() => RefreshWatchdog();

    /// <summary>
    /// Mientras algún conector esté en manual se renueva el plazo; cuando todos han vuelto a la BIOS se
    /// desarma (como pide la documentación del driver).
    /// </summary>
    private void RefreshWatchdog()
    {
        if (_watchdogPaths.Count == 0)
            return;

        var anyManual = _hwmonOutputs.Any(o => o.IsSoftwareControlled);
        if (!anyManual && !_watchdogArmed)
            return;

        var value = anyManual ? WatchdogSeconds.ToString(CultureInfo.InvariantCulture) : "0";
        foreach (var path in _watchdogPaths)
        {
            try
            {
                Sysfs.Write(path, value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!_watchdogErrorLogged)
                {
                    _watchdogErrorLogged = true;
                    _logger.LogWarning(ex, "No se pudo renovar el watchdog de ventiladores ({Path})", path);
                }
            }
        }

        _watchdogArmed = anyManual;
    }

    public void ReleaseAllFans()
    {
        foreach (var output in _fanOutputs)
        {
            try
            {
                output.ReleaseToBios();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo devolver {Header} a la BIOS", output.Header);
            }
        }

        RefreshWatchdog();
    }

    public void Dispose()
    {
        if (!_opened)
            return;

        ReleaseAllFans();
        foreach (var d in _disposables)
        {
            try { d.Dispose(); }
            catch { /* cierre */ }
        }

        _disposables.Clear();
        _nvml?.Dispose();
        _nvml = null;
        _opened = false;
    }

    // ------------------------------------------------------------------ ayudas

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private void Add(string id, string raw, string device, DeviceCategory category, SensorKind kind, string hardwareType, Func<float?> sample, bool slow = false)
    {
        if (_index.ContainsKey(id))
            return;

        var descriptor = new SensorDescriptor(id, SensorNames.Translate(hardwareType, kind, raw), raw, device, category, kind, Unit(kind), hardwareType);
        _index[id] = _sensors.Count;
        _sensors.Add(new SensorEntry(descriptor, sample, slow));
        _descriptors.Add(descriptor);
    }

    /// <param name="scale">Factor del driver a la unidad de Céfiro (0,001 para m°C y mV). Se calcula en double para
    /// que 45250 m°C sean 45,25 °C exactos y no 45,2500038.</param>
    private void AddHwmon(HwmonChip chip, HwmonChannel channel, string raw, string device, DeviceCategory category, SensorKind kind, string hardwareType, double scale, bool slow = false)
    {
        var file = Track(new SysfsFile(channel.InputPath));
        Add($"{chip.IdPrefix}/{channel.Attribute}", raw, device, category, kind, hardwareType,
            () => file.TryReadLong(out var v) ? (float)(v * scale) : null, slow);
    }

    private static float? ReadScaled(string path, double scale) => Sysfs.ReadLong(path) is { } v ? (float)(v * scale) : null;

    private static float? At(float?[] values, int index) => index < values.Length ? values[index] : null;

    private static string Unit(SensorKind kind) => kind switch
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

    /// <summary>"MSI X670E GAMING PLUS WIFI (MS-7E16)" a partir de la DMI.</summary>
    private string? MotherboardName()
    {
        var vendor = Sysfs.ReadText(Path.Combine(_root, "sys/class/dmi/id/board_vendor"));
        var name = Sysfs.ReadText(Path.Combine(_root, "sys/class/dmi/id/board_name"));
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var shortVendor = vendor switch
        {
            null or "" => null,
            var v when v.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) => "MSI",
            var v when v.Contains("ASUSTeK", StringComparison.OrdinalIgnoreCase) => "ASUS",
            var v when v.Contains("Gigabyte", StringComparison.OrdinalIgnoreCase) => "Gigabyte",
            var v when v.Contains("ASRock", StringComparison.OrdinalIgnoreCase) => "ASRock",
            var v => v.Split(' ')[0],
        };

        return shortVendor is null || name.StartsWith(shortVendor, StringComparison.OrdinalIgnoreCase) ? name : $"{shortVendor} {name}";
    }

    /// <summary>"AMD Ryzen 7 7700X 8-Core Processor" → "AMD Ryzen 7 7700X".</summary>
    private string? CpuName()
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(_root, "proc/cpuinfo")))
            {
                if (!line.StartsWith("model name", StringComparison.Ordinal))
                    continue;

                var name = line[(line.IndexOf(':') + 1)..].Trim();
                return CleanCpuName(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    internal static string CleanCpuName(string name)
    {
        name = name.Replace("(R)", "", StringComparison.Ordinal).Replace("(TM)", "", StringComparison.Ordinal);
        name = CpuSuffixRegex().Replace(name, "");
        return MultiSpaceRegex().Replace(name, " ").Trim();
    }

    [GeneratedRegex(@"^Tccd(\d+)$")] private static partial Regex TccdRegex();
    [GeneratedRegex(@"^Core (\d+)$")] private static partial Regex CoreLabelRegex();
    [GeneratedRegex(@"\s+(\d+-Core\s+)?Processor\s*$|\s+CPU\s+@.*$", RegexOptions.IgnoreCase)] private static partial Regex CpuSuffixRegex();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex MultiSpaceRegex();
}
