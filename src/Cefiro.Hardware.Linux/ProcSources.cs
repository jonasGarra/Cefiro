using System.Buffers.Text;
using System.Diagnostics;

namespace Cefiro.Hardware.Linux;

/// <summary>Uso de la CPU (total y por hilo) a partir de /proc/stat.</summary>
internal sealed class CpuLoadSource : IDisposable
{
    private readonly SysfsFile _stat;
    private ulong[] _lastTotal = [];
    private ulong[] _lastIdle = [];

    public CpuLoadSource(string root)
    {
        // Las líneas "cpu" van al principio; con 8 KB entran de sobra (la línea "intr", larga, va después).
        _stat = new SysfsFile(Path.Combine(root, "proc/stat"), 8192);
        Update(); // primera lectura: base para la siguiente
    }

    /// <summary>Índice 0 = total; 1..n = cada hilo (cpu0..cpuN-1).</summary>
    public float?[] Loads { get; private set; } = [];

    public int ThreadCount => Math.Max(0, Loads.Length - 1);

    public void Update()
    {
        if (!Sample(out var totals, out var idles))
            return;

        if (_lastTotal.Length != totals.Length)
        {
            _lastTotal = totals;
            _lastIdle = idles;
            Loads = new float?[totals.Length];
            return;
        }

        var loads = Loads.Length == totals.Length ? Loads : new float?[totals.Length];
        for (var i = 0; i < totals.Length; i++)
        {
            var dTotal = totals[i] - _lastTotal[i];
            var dIdle = idles[i] - _lastIdle[i];
            loads[i] = dTotal == 0 ? loads[i] : Math.Clamp((float)(dTotal - Math.Min(dIdle, dTotal)) / dTotal * 100f, 0, 100);
        }

        Loads = loads;
        _lastTotal = totals;
        _lastIdle = idles;
    }

    private bool Sample(out ulong[] totals, out ulong[] idles)
    {
        var data = _stat.Read();
        var totalList = new List<ulong>(32);
        var idleList = new List<ulong>(32);

        while (!data.IsEmpty)
        {
            var end = data.IndexOf((byte)'\n');
            var line = end < 0 ? data : data[..end];
            data = end < 0 ? [] : data[(end + 1)..];

            if (line.Length < 4 || line[0] != 'c' || line[1] != 'p' || line[2] != 'u')
            {
                if (totalList.Count > 0)
                    break; // ya han pasado las líneas de CPU
                continue;
            }

            // Saltar "cpu" o "cpuN".
            var pos = 3;
            while (pos < line.Length && line[pos] != ' ')
                pos++;

            // user nice system idle iowait irq softirq steal (guest y guest_nice ya están dentro de user/nice)
            ulong total = 0, idle = 0;
            for (var field = 0; field < 8 && pos < line.Length; field++)
            {
                while (pos < line.Length && line[pos] == ' ')
                    pos++;
                if (!Utf8Parser.TryParse(line[pos..], out ulong value, out var consumed))
                    break;
                pos += consumed;
                total += value;
                if (field is 3 or 4)
                    idle += value;
            }

            totalList.Add(total);
            idleList.Add(idle);
        }

        totals = [.. totalList];
        idles = [.. idleList];
        return totals.Length > 0;
    }

    public void Dispose() => _stat.Dispose();
}

/// <summary>Frecuencia de la CPU (media y por núcleo físico) a partir de cpufreq.</summary>
internal sealed class CpuClockSource : IDisposable
{
    private readonly SysfsFile[] _threads;
    private readonly int[][] _cores; // por núcleo físico, los hilos que lo forman

    public CpuClockSource(string root)
    {
        var cpuRoot = Path.Combine(root, "sys/devices/system/cpu");
        var threads = new List<(int Cpu, string Path, string Core)>();
        if (Directory.Exists(cpuRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(cpuRoot, "cpu*"))
            {
                var name = Path.GetFileName(dir);
                if (!int.TryParse(name.AsSpan(3), out var cpu))
                    continue;

                var freq = Path.Combine(dir, "cpufreq/scaling_cur_freq");
                if (!File.Exists(freq))
                    continue;

                var core = $"{Sysfs.ReadText(Path.Combine(dir, "topology/physical_package_id"))}:{Sysfs.ReadText(Path.Combine(dir, "topology/core_id"))}";
                threads.Add((cpu, freq, core));
            }
        }

        threads.Sort((a, b) => a.Cpu.CompareTo(b.Cpu));
        _threads = threads.Select(t => new SysfsFile(t.Path)).ToArray();
        _cores = threads
            .Select((t, i) => (t.Core, i))
            .GroupBy(x => x.Core)
            .OrderBy(g => g.Min(x => x.i))
            .Select(g => g.Select(x => x.i).ToArray())
            .ToArray();
        Cores = new float?[_cores.Length];
    }

    public int CoreCount => _cores.Length;
    public float? Average { get; private set; }

    /// <summary>MHz de cada núcleo físico (el hilo más rápido de los dos).</summary>
    public float?[] Cores { get; }

    public void Update()
    {
        if (_threads.Length == 0)
            return;

        var mhz = new float?[_threads.Length];
        double sum = 0;
        var count = 0;
        for (var i = 0; i < _threads.Length; i++)
        {
            if (_threads[i].TryReadLong(out var khz) && khz > 0)
            {
                mhz[i] = khz / 1000f;
                sum += khz / 1000.0;
                count++;
            }
        }

        Average = count > 0 ? (float)(sum / count) : null;
        for (var c = 0; c < _cores.Length; c++)
        {
            float? best = null;
            foreach (var t in _cores[c])
            {
                if (mhz[t] is { } v && (best is null || v > best))
                    best = v;
            }

            Cores[c] = best;
        }
    }

    public void Dispose()
    {
        foreach (var t in _threads)
            t.Dispose();
    }
}

/// <summary>
/// Consumo del paquete de la CPU por RAPL (/sys/class/powercap/intel-rapl:0, también en AMD Zen).
/// El contador solo lo puede leer root.
/// </summary>
internal sealed class RaplSource : IDisposable
{
    private readonly SysfsFile _energy;
    private readonly long _range;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastEnergy = -1;
    private double _lastTime;

    private RaplSource(string energyPath, long range)
    {
        _energy = new SysfsFile(energyPath);
        _range = range;
        Update();
    }

    public float? Watts { get; private set; }

    /// <summary>La zona del paquete ("package-0"), si se puede leer.</summary>
    public static RaplSource? TryCreate(string root)
    {
        var baseDir = Path.Combine(root, "sys/class/powercap");
        if (!Directory.Exists(baseDir))
            return null;

        foreach (var zone in Directory.EnumerateDirectories(baseDir, "*rapl:*").Order(StringComparer.Ordinal))
        {
            var name = Sysfs.ReadText(Path.Combine(zone, "name"));
            if (name is null || !name.StartsWith("package", StringComparison.Ordinal))
                continue;

            var energy = Path.Combine(zone, "energy_uj");
            if (Sysfs.ReadLong(energy) is null)
                return null; // existe pero sin permiso (no somos root)

            var range = Sysfs.ReadLong(Path.Combine(zone, "max_energy_range_uj")) ?? long.MaxValue;
            return new RaplSource(energy, range);
        }

        return null;
    }

    public void Update()
    {
        if (!_energy.TryReadLong(out var energy))
        {
            Watts = null;
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        if (_lastEnergy >= 0 && now > _lastTime)
        {
            var delta = energy - _lastEnergy;
            if (delta < 0)
                delta += _range; // el contador ha dado la vuelta
            var watts = delta / 1e6 / (now - _lastTime);
            Watts = watts is >= 0 and < 2000 ? (float)watts : Watts;
        }

        _lastEnergy = energy;
        _lastTime = now;
    }

    public void Dispose() => _energy.Dispose();
}

/// <summary>Memoria del sistema a partir de /proc/meminfo.</summary>
internal sealed class MemorySource : IDisposable
{
    private readonly SysfsFile _meminfo;

    public MemorySource(string root)
    {
        _meminfo = new SysfsFile(Path.Combine(root, "proc/meminfo"), 512);
        Update();
    }

    public float? LoadPercent { get; private set; }
    public float? UsedBytes { get; private set; }
    public float? AvailableBytes { get; private set; }

    public void Update()
    {
        long total = -1, available = -1;
        var data = _meminfo.Read();
        while (!data.IsEmpty && (total < 0 || available < 0))
        {
            var end = data.IndexOf((byte)'\n');
            var line = end < 0 ? data : data[..end];
            data = end < 0 ? [] : data[(end + 1)..];

            if (line.StartsWith("MemTotal:"u8))
                total = ParseKb(line[9..]);
            else if (line.StartsWith("MemAvailable:"u8))
                available = ParseKb(line[13..]);
        }

        if (total <= 0 || available < 0)
        {
            LoadPercent = UsedBytes = AvailableBytes = null;
            return;
        }

        var used = total - available;
        LoadPercent = (float)used / total * 100f;
        UsedBytes = used * 1024f;
        AvailableBytes = available * 1024f;
    }

    private static long ParseKb(ReadOnlySpan<byte> s)
    {
        var i = 0;
        while (i < s.Length && s[i] == ' ')
            i++;
        return Utf8Parser.TryParse(s[i..], out long kb, out _) ? kb : -1;
    }

    public void Dispose() => _meminfo.Dispose();
}
