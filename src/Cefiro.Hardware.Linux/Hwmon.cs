using System.Text.RegularExpressions;

namespace Cefiro.Hardware.Linux;

/// <summary>Tipo de canal de hwmon.</summary>
internal enum HwmonKind
{
    Temperature, // tempN_input, milésimas de °C
    Fan,         // fanN_input, RPM
    Pwm,         // pwmN, 0-255
    Voltage,     // inN_input, mV
    Power,       // powerN_average / powerN_input, µW
    Frequency,   // freqN_input, Hz
}

/// <summary>Un canal de un chip hwmon (p. ej. temp3 = "VRM MOS" en el nct6687).</summary>
internal sealed record HwmonChannel(HwmonKind Kind, int Index, string? Label, string InputPath)
{
    public string Attribute => Kind switch
    {
        HwmonKind.Temperature => $"temp{Index}",
        HwmonKind.Fan => $"fan{Index}",
        HwmonKind.Pwm => $"pwm{Index}",
        HwmonKind.Voltage => $"in{Index}",
        HwmonKind.Power => $"power{Index}",
        HwmonKind.Frequency => $"freq{Index}",
        _ => $"x{Index}",
    };
}

/// <summary>Un chip de /sys/class/hwmon (nct6687, k10temp, spd5118, amdgpu, nvme…).</summary>
internal sealed partial class HwmonChip
{
    private HwmonChip(string directory, string name, string deviceName, IReadOnlyList<HwmonChannel> channels)
    {
        Directory = directory;
        Name = name;
        DeviceName = deviceName;
        Channels = channels;
    }

    /// <summary>/sys/class/hwmon/hwmonN (el número puede cambiar entre arranques: no se usa como ID).</summary>
    public string Directory { get; }

    /// <summary>Nombre del driver ("nct6687", "k10temp"…).</summary>
    public string Name { get; }

    /// <summary>Dispositivo ("nct6687.2592", "6-0051"…): junto con el nombre, identifica el chip de forma estable.</summary>
    public string DeviceName { get; }

    public IReadOnlyList<HwmonChannel> Channels { get; }

    /// <summary>Prefijo estable de los IDs de sus sensores: "/hwmon/nct6687@nct6687.2592".</summary>
    public string IdPrefix => $"/hwmon/{Name}@{DeviceName}";

    public string PathOf(string attribute) => Path.Combine(Directory, attribute);

    public HwmonChannel? Find(HwmonKind kind, int index) =>
        Channels.FirstOrDefault(c => c.Kind == kind && c.Index == index);

    public HwmonChannel? FindByLabel(HwmonKind kind, string label) =>
        Channels.FirstOrDefault(c => c.Kind == kind && string.Equals(c.Label, label, StringComparison.OrdinalIgnoreCase));

    /// <summary>Todos los chips del sistema (en <paramref name="root"/>/sys/class/hwmon).</summary>
    public static List<HwmonChip> Discover(string root)
    {
        var chips = new List<HwmonChip>();
        var classDirectory = Path.Combine(root, "sys/class/hwmon");
        if (!System.IO.Directory.Exists(classDirectory))
            return chips;

        foreach (var directory in System.IO.Directory.EnumerateDirectories(classDirectory).Order(StringComparer.Ordinal))
        {
            var name = Sysfs.ReadText(Path.Combine(directory, "name"));
            if (string.IsNullOrEmpty(name))
                continue;

            chips.Add(new HwmonChip(directory, name, Sysfs.DeviceName(directory), ReadChannels(directory)));
        }

        return chips;
    }

    private static List<HwmonChannel> ReadChannels(string directory)
    {
        var channels = new List<HwmonChannel>();
        string[] files;
        try
        {
            files = System.IO.Directory.GetFiles(directory).Select(Path.GetFileName).OfType<string>().ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return channels;
        }

        var set = files.ToHashSet(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var m = InputRegex().Match(file);
            if (!m.Success)
                continue;

            var prefix = m.Groups[1].Value;
            var index = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            var suffix = m.Groups[3].Value;

            HwmonKind? kind = (prefix, suffix) switch
            {
                ("temp", "input") => HwmonKind.Temperature,
                ("fan", "input") => HwmonKind.Fan,
                ("in", "input") => HwmonKind.Voltage,
                ("power", "average") => HwmonKind.Power,
                ("power", "input") when !set.Contains($"power{index}_average") => HwmonKind.Power,
                ("freq", "input") => HwmonKind.Frequency,
                _ => null,
            };

            if (kind is null)
                continue;

            var label = set.Contains($"{prefix}{index}_label") ? Sysfs.ReadText(Path.Combine(directory, $"{prefix}{index}_label")) : null;
            channels.Add(new HwmonChannel(kind.Value, index, string.IsNullOrWhiteSpace(label) ? null : label, Path.Combine(directory, file)));
        }

        // Salidas PWM: el fichero se llama "pwmN" (sin sufijo).
        foreach (var file in files)
        {
            var m = PwmRegex().Match(file);
            if (!m.Success)
                continue;

            var index = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            // La etiqueta del PWM es la del ventilador del mismo número (el nct6687 no tiene pwmN_label).
            var label = set.Contains($"fan{index}_label") ? Sysfs.ReadText(Path.Combine(directory, $"fan{index}_label")) : null;
            channels.Add(new HwmonChannel(HwmonKind.Pwm, index, string.IsNullOrWhiteSpace(label) ? null : label, Path.Combine(directory, file)));
        }

        return channels.OrderBy(c => c.Kind).ThenBy(c => c.Index).ToList();
    }

    [GeneratedRegex(@"^(temp|fan|in|power|freq)(\d+)_(input|average)$")] private static partial Regex InputRegex();
    [GeneratedRegex(@"^pwm(\d+)$")] private static partial Regex PwmRegex();
}
