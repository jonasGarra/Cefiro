namespace Cefiro.Hardware.Linux;

/// <summary>
/// Devuelve a la BIOS todo ventilador que se haya quedado en manual, sin necesitar el servicio en marcha.
/// systemd lo ejecuta siempre que el servicio se para, también si muere de golpe
/// (<c>ExecStopPost=Cefiro.Service --release-fans</c>). Es la segunda red de seguridad; la primera es el
/// watchdog del driver nct6687.
/// </summary>
public static class LinuxFanRescue
{
    /// <returns>Lo que se ha devuelto a la BIOS (para el registro).</returns>
    public static IReadOnlyList<string> ReleaseAll() => ReleaseAll("/");

    internal static IReadOnlyList<string> ReleaseAll(string root)
    {
        var released = new List<string>();

        foreach (var chip in HwmonChip.Discover(root).Where(c => LinuxHardwareBackend.ControllableDrivers.Contains(c.Name)))
        {
            foreach (var pwm in chip.Channels.Where(c => c.Kind == HwmonKind.Pwm))
            {
                var enable = chip.PathOf($"pwm{pwm.Index}_enable");
                if (Sysfs.ReadLong(enable) != HwmonFanOutput.ManualMode)
                    continue;

                try
                {
                    Sysfs.Write(enable, "2");
                    released.Add($"{chip.Name} pwm{pwm.Index} ({pwm.Label ?? "sin nombre"})");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    released.Add($"{chip.Name} pwm{pwm.Index}: ERROR {ex.Message}");
                }
            }

            var watchdog = chip.PathOf("fan_control_watchdog");
            if (File.Exists(watchdog))
            {
                try { Sysfs.Write(watchdog, "0"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        if (root == "/")
            ReleaseNvidia(released);

        return released;
    }

    private static void ReleaseNvidia(List<string> released)
    {
        using var nvml = Nvml.TryOpen(out _);
        if (nvml is null || !nvml.CanSetFans)
            return;

        try
        {
            var count = nvml.DeviceCount();
            for (uint i = 0; i < count; i++)
            {
                var device = nvml.Device(i);
                var fans = nvml.FanCount(device);
                for (uint f = 0; f < fans; f++)
                {
                    if (nvml.FanPolicy(device, f) != Nvml.FanPolicyManual)
                        continue;

                    try
                    {
                        nvml.SetFanAutomatic(device, f);
                        released.Add($"GPU {i} ventilador {f + 1}");
                    }
                    catch (Exception ex)
                    {
                        released.Add($"GPU {i} ventilador {f + 1}: ERROR {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            released.Add($"NVIDIA: ERROR {ex.Message}");
        }
    }
}
