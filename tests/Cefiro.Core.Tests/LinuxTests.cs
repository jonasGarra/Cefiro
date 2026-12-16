using Cefiro.Core.Platform;
using Cefiro.Core.Sensors;
using Cefiro.Hardware.Linux;
using Cefiro.Ipc;
using Cefiro.Ipc.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cefiro.Core.Tests;

/// <summary>
/// Copia falsa de /sys y /proc con la forma del PC de referencia en Linux (MSI X670E con nct6687, Ryzen 7700X
/// con k10temp, DDR5 con spd5118). Permite probar el backend de Linux sin hardware y sin root.
/// </summary>
internal sealed class FakeLinux : IDisposable
{
    private int _hwmon;

    public string Root { get; } = Directory.CreateTempSubdirectory("cefiro-linux-").FullName;

    public FakeLinux Write(string relative, string content)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return this;
    }

    public string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative)).Trim();

    /// <summary>Un chip hwmon con su enlace "device" (que da el nombre estable del dispositivo).</summary>
    public string Hwmon(string name, string device, params (string Attribute, string Value)[] attributes)
    {
        // Los enlaces simbólicos de /sys no se pueden imitar bien en Windows: allí estas pruebas no aplican.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Prueba del backend de Linux (necesita enlaces simbólicos como los de /sys).");
        var dir = $"sys/class/hwmon/hwmon{_hwmon++}";
        Write($"{dir}/name", name + "\n");
        var target = Path.Combine(Root, "sys/devices/fake", device);
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(Path.Combine(Root, dir, "device"), target);
        foreach (var (attribute, value) in attributes)
            Write($"{dir}/{attribute}", value + "\n");
        return dir;
    }

    /// <summary>El PC de referencia.</summary>
    public static FakeLinux ReferencePc(string superIoDriver = "nct6687")
    {
        var fake = new FakeLinux();
        fake.Write("sys/class/dmi/id/board_vendor", "Micro-Star International Co., Ltd.\n")
            .Write("sys/class/dmi/id/board_name", "X670E GAMING PLUS WIFI (MS-7E16)\n")
            .Write("proc/cpuinfo", "processor\t: 0\nmodel name\t: AMD Ryzen 7 7700X 8-Core Processor\n")
            .Write("proc/stat", "cpu  100 0 100 800 0 0 0 0 0 0\ncpu0 50 0 50 400 0 0 0 0 0 0\ncpu1 50 0 50 400 0 0 0 0 0 0\nintr 1 2 3\nctxt 4\n")
            .Write("proc/meminfo", "MemTotal:       32000000 kB\nMemFree:         1000000 kB\nMemAvailable:   24000000 kB\n")
            .Write("sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq", "4800000\n")
            .Write("sys/devices/system/cpu/cpu0/topology/core_id", "0\n")
            .Write("sys/devices/system/cpu/cpu0/topology/physical_package_id", "0\n")
            .Write("sys/devices/system/cpu/cpu1/cpufreq/scaling_cur_freq", "4700000\n")
            .Write("sys/devices/system/cpu/cpu1/topology/core_id", "0\n")
            .Write("sys/devices/system/cpu/cpu1/topology/physical_package_id", "0\n");

        fake.Hwmon("k10temp", "0000:00:18.3",
            ("temp1_label", "Tctl"), ("temp1_input", "45250"),
            ("temp3_label", "Tccd1"), ("temp3_input", "40125"));

        fake.Hwmon(superIoDriver, $"{superIoDriver}.2592",
            ("temp1_label", "CPU"), ("temp1_input", "46000"),
            ("temp2_label", "System"), ("temp2_input", "33000"),
            ("temp3_label", "VRM MOS"), ("temp3_input", "38000"),
            ("temp7_label", "M2_1"), ("temp7_input", "0"),
            ("in0_label", "+12V"), ("in0_input", "12170"),
            ("fan1_label", "CPU Fan"), ("fan1_input", "2521"),
            ("fan2_label", "Pump Fan"), ("fan2_input", "1102"),
            ("fan6_label", "System Fan #4"), ("fan6_input", "743"),
            ("pwm1", "138"), ("pwm1_enable", "2"),
            ("pwm2", "135"), ("pwm2_enable", "2"),
            ("pwm6", "130"), ("pwm6_enable", "2"),
            ("fan_control_watchdog", "0"));

        fake.Hwmon("spd5118", "6-0051", ("temp1_input", "29500"));
        fake.Hwmon("spd5118", "6-0053", ("temp1_input", "29250"));
        return fake;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }
}

public class LinuxBackendTests
{
    private static LinuxHardwareBackend Open(FakeLinux fake, bool root)
    {
        var backend = new LinuxHardwareBackend(NullLogger.Instance, fake.Root) { SimulateRoot = root, WarmupDelay = TimeSpan.Zero };
        backend.Open();
        return backend;
    }

    private static float? ValueOf(LinuxHardwareBackend backend, string rawName, SensorKind kind)
    {
        var values = new float?[backend.Sensors.Count];
        backend.ReadValues(values);
        var index = backend.Sensors.ToList().FindIndex(s => s.RawName == rawName && s.Kind == kind);
        return index >= 0 ? values[index] : null;
    }

    [Fact]
    public void Reads_the_reference_pc_with_the_same_names_as_on_windows()
    {
        using var fake = FakeLinux.ReferencePc();
        using var backend = Open(fake, root: false);

        Assert.Equal(45.25f, ValueOf(backend, "Core (Tctl/Tdie)", SensorKind.Temperature));
        Assert.Equal(40.125f, ValueOf(backend, "CCD1 (Tdie)", SensorKind.Temperature));
        Assert.Equal(38f, ValueOf(backend, "VRM MOS", SensorKind.Temperature));
        Assert.Equal(2521f, ValueOf(backend, "CPU Fan", SensorKind.Fan));
        Assert.Equal(12.17f, ValueOf(backend, "+12V", SensorKind.Voltage)!.Value, 3);
        Assert.Equal(25f, ValueOf(backend, "Memory", SensorKind.Load));
        Assert.Equal(24_000_000f * 1024, ValueOf(backend, "Memory Available", SensorKind.Data));
        Assert.Equal(29.5f, ValueOf(backend, "DIMM #2", SensorKind.Temperature));
        Assert.Equal(29.25f, ValueOf(backend, "DIMM #4", SensorKind.Temperature));
        Assert.Equal(4750f, ValueOf(backend, "Cores (Average)", SensorKind.Clock));
        Assert.Equal(4800f, ValueOf(backend, "Core #1", SensorKind.Clock)); // un núcleo físico: el hilo más rápido
        Assert.Equal(130f / 255f * 100f, ValueOf(backend, "System Fan #4", SensorKind.Control)!.Value, 3);

        // Sondas que no existen (0 °C) no se enseñan.
        Assert.DoesNotContain(backend.Sensors, s => s.RawName == "M2_1");

        // Nombres en español y sensores clave, igual que con LibreHardwareMonitor.
        Assert.Contains(backend.Sensors, s => s.Name == "Temperatura CPU (Tctl/Tdie)" && s.Device == "AMD Ryzen 7 7700X");
        Assert.Contains(backend.Sensors, s => s.Name == "SYS_FAN4" && s.Device == "MSI X670E GAMING PLUS WIFI (MS-7E16)");
        var keys = KeySensorResolver.Resolve(backend.Sensors);
        Assert.Equal(backend.Sensors.Single(s => s.RawName == "Core (Tctl/Tdie)").Id, keys.CpuTemperature);
        Assert.Equal("/cpu/load/total", keys.CpuLoad);
        Assert.NotNull(keys.VrmTemperature);
        Assert.NotNull(keys.BoardTemperature);
        Assert.NotNull(keys.RamTemperature);
        Assert.Equal("/memory/load", keys.RamLoad);

        var info = backend.Info;
        Assert.Equal("Linux", info.Platform);
        Assert.Equal("nct6687", info.BoardDriver);
        Assert.Equal("Nuvoton NCT6687D", info.SuperIoChip);
        Assert.Equal("MSI X670E GAMING PLUS WIFI (MS-7E16)", info.Motherboard);
        Assert.True(info.PawnIoInstalled);
    }

    [Fact]
    public void Without_root_fans_are_read_only()
    {
        using var fake = FakeLinux.ReferencePc();
        using var backend = Open(fake, root: false);

        Assert.Empty(backend.FanOutputs);
        Assert.Contains(backend.Info.Warnings, w => w.Contains("root", StringComparison.Ordinal));
    }

    [Fact]
    public void Controls_a_header_and_gives_it_back_to_the_bios_with_the_watchdog_armed_meanwhile()
    {
        using var fake = FakeLinux.ReferencePc();
        using var backend = Open(fake, root: true);
        var dir = "sys/class/hwmon/hwmon1";

        Assert.Equal(["CPU_FAN1", "PUMP_FAN1", "SYS_FAN4"], backend.FanOutputs.Select(o => o.Header).ToArray());
        var sys4 = backend.FanOutputs.Single(o => o.Header == "SYS_FAN4");
        Assert.Equal(743f, sys4.Rpm);
        Assert.False(sys4.IsSoftwareControlled);

        sys4.SetPercent(50);
        Assert.Equal("1", fake.Read($"{dir}/pwm6_enable"));
        Assert.Equal("128", fake.Read($"{dir}/pwm6"));
        Assert.Equal(LinuxHardwareBackend.WatchdogSeconds.ToString(), fake.Read($"{dir}/fan_control_watchdog"));

        backend.Update(); // en cada ciclo se renueva el plazo
        Assert.True(sys4.IsSoftwareControlled);
        Assert.Equal(LinuxHardwareBackend.WatchdogSeconds.ToString(), fake.Read($"{dir}/fan_control_watchdog"));

        backend.ReleaseAllFans();
        Assert.Equal("2", fake.Read($"{dir}/pwm6_enable"));
        Assert.Equal("0", fake.Read($"{dir}/fan_control_watchdog")); // desarmado al devolverlo todo
        Assert.False(sys4.IsSoftwareControlled);
    }

    [Fact]
    public void A_header_left_in_manual_by_a_crash_goes_back_to_the_bios_at_startup()
    {
        using var fake = FakeLinux.ReferencePc();
        fake.Write("sys/class/hwmon/hwmon1/pwm2_enable", "1\n");
        using var backend = Open(fake, root: true);

        Assert.Equal("2", fake.Read("sys/class/hwmon/hwmon1/pwm2_enable"));
    }

    [Fact]
    public void The_rescue_releases_every_manual_header_without_the_service()
    {
        using var fake = FakeLinux.ReferencePc();
        fake.Write("sys/class/hwmon/hwmon1/pwm1_enable", "1\n").Write("sys/class/hwmon/hwmon1/fan_control_watchdog", "15\n");

        var released = LinuxFanRescue.ReleaseAll(fake.Root);

        Assert.Single(released);
        Assert.Equal("2", fake.Read("sys/class/hwmon/hwmon1/pwm1_enable"));
        Assert.Equal("2", fake.Read("sys/class/hwmon/hwmon1/pwm6_enable"));
        Assert.Equal("0", fake.Read("sys/class/hwmon/hwmon1/fan_control_watchdog"));
    }

    [Fact]
    public void The_read_only_in_kernel_driver_is_reported_and_not_controlled()
    {
        using var fake = FakeLinux.ReferencePc(superIoDriver: "nct6683");
        using var backend = Open(fake, root: true);

        Assert.DoesNotContain(backend.FanOutputs, o => !o.IsGpu);
        Assert.Contains(backend.Info.Warnings, w => w.Contains("nct6683", StringComparison.Ordinal));
        Assert.Equal(2521f, ValueOf(backend, "CPU Fan", SensorKind.Fan)); // pero sí se lee
    }

    [Fact]
    public void Without_the_board_driver_it_says_what_to_install()
    {
        using var fake = new FakeLinux();
        fake.Write("sys/class/dmi/id/board_vendor", "Micro-Star International Co., Ltd.\n")
            .Write("sys/class/dmi/id/board_name", "X670E GAMING PLUS WIFI (MS-7E16)\n")
            .Write("proc/stat", "cpu  1 0 1 8 0 0 0 0 0 0\n")
            .Write("proc/meminfo", "MemTotal: 1000 kB\nMemAvailable: 500 kB\n");
        using var backend = Open(fake, root: true);

        Assert.Contains(backend.Info.Warnings, w => w.Contains("nct6687d-dkms-git", StringComparison.Ordinal));
        Assert.False(backend.Info.PawnIoInstalled);
    }

    [Theory]
    [InlineData("6-0050", 1)]
    [InlineData("6-0051", 2)]
    [InlineData("6-0053", 4)]
    [InlineData("6-0019", null)]
    [InlineData("nada", null)]
    public void Dimm_slot_comes_from_the_spd_address(string device, int? slot) =>
        Assert.Equal(slot, LinuxHardwareBackend.DimmSlot(device));

    [Theory]
    [InlineData("AMD Ryzen 7 7700X 8-Core Processor", "AMD Ryzen 7 7700X")]
    [InlineData("Intel(R) Core(TM) i7-12700K", "Intel Core i7-12700K")]
    [InlineData("Intel(R) Core(TM) i5-8400 CPU @ 2.80GHz", "Intel Core i5-8400")]
    public void Cpu_names_are_cleaned(string raw, string expected) =>
        Assert.Equal(expected, LinuxHardwareBackend.CleanCpuName(raw));

    [Theory]
    [InlineData("k10temp", "Tctl", 1, "Core (Tctl/Tdie)")]
    [InlineData("k10temp", "Tccd2", 4, "CCD2 (Tdie)")]
    [InlineData("k10temp", "Tsensor", 2, null)]
    [InlineData("coretemp", "Package id 0", 1, "CPU Package")]
    [InlineData("coretemp", "Core 3", 5, "Core #4")]
    public void Cpu_temperatures_get_the_original_names(string driver, string label, int index, string? expected) =>
        Assert.Equal(expected, LinuxHardwareBackend.CpuTemperatureName(driver, label, index));
}

public class LinuxPlatformTests
{
    [Theory]
    [InlineData("Cyberpunk2077.e", @"Z:\home\garra\Juegos\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "Cyberpunk2077.exe")]
    [InlineData("gwe", "/usr/bin/python3", "gwe")]
    [InlineData("steam", "/home/garra/.local/share/Steam/ubuntu12_32/steam", "steam")]
    [InlineData("kworker/0:1", "", "kworker/0:1")]
    public void Process_names_are_complete_also_for_wine_games(string comm, string first, string expected) =>
        Assert.Equal(expected, ProcessList.FullName(comm, first));

    [Fact]
    public void Reads_proc_with_full_names_and_user_sessions()
    {
        using var fake = new FakeLinux();
        fake.Write("proc/4242/comm", "Cyberpunk2077.e\n")
            .Write("proc/4242/cmdline", "C:\\Games\\Cyberpunk2077.exe\0--launcher-skip\0")
            .Write("proc/4242/status", "Name:\tCyberpunk2077.e\nUid:\t1000\t1000\t1000\t1000\n")
            .Write("proc/1/comm", "systemd\n")
            .Write("proc/1/cmdline", "/sbin/init\0")
            .Write("proc/1/status", "Uid:\t0\t0\t0\t0\n")
            .Write("proc/self/comm", "x\n");

        var list = ProcessList.SnapshotLinux(Path.Combine(fake.Root, "proc"));

        var game = Assert.Single(list, p => p.Pid == 4242);
        Assert.Equal("Cyberpunk2077.exe", game.Name);
        Assert.True(game.UserSession);
        Assert.Contains("--launcher-skip", game.CommandLine, StringComparison.Ordinal);
        Assert.False(list.Single(p => p.Pid == 1).UserSession);
        Assert.Equal("cyberpunk2077.exe", Runtime.CefiroRuntime.NormalizeProgram(game.Name));
        Assert.Equal("steam.exe", Runtime.CefiroRuntime.NormalizeProgram("/usr/bin/steam"));
    }

    [Fact]
    public void Linux_conflicts_detect_fan_daemons_and_a_second_openrgb()
    {
        var server = new ProcessList.Entry(10, "openrgb", false, "/usr/bin/openrgb --server --config /etc/openrgb");
        Assert.Empty(ConflictDetector.DetectLinux([server]));

        var found = ConflictDetector.DetectLinux(
        [
            server,
            new ProcessList.Entry(11, "openrgb", true, "openrgb"),
            new ProcessList.Entry(12, "fancontrol", false, "/bin/bash /usr/bin/fancontrol"),
            new ProcessList.Entry(13, "coolercontrold", false, "/usr/bin/coolercontrold"),
        ]);

        Assert.Equal(["fancontrol", "coolercontrol", "openrgbgui"], found.Select(c => c.Id).ToArray());
    }

    [Fact]
    public void Ipc_on_linux_allows_root_the_cefiro_group_and_local_sessions_only()
    {
        using var fake = new FakeLinux();
        fake.Write("etc/group", "wheel:x:998:garra\ncefiro:x:970:\n")
            .Write("proc/555/status", "Name:\tcefiro-cli\nGroups:\t998 970\n")
            .Write("proc/556/status", "Name:\tintruso\nGroups:\t998\n")
            .Write("run/systemd/sessions/3", "UID=2003\nUSER=ana\nREMOTE=0\nCLASS=user\nSTATE=active\n")
            .Write("run/systemd/sessions/4", "UID=2004\nUSER=remoto\nREMOTE=1\nCLASS=user\nSTATE=active\n")
            .Write("run/systemd/sessions/5", "UID=2005\nREMOTE=0\nCLASS=greeter\nSTATE=online\n");

        var auth = new UnixPeerAuthorizer(fake.Root);

        Assert.True(auth.IsAllowed(new UnixPeerCredentials(1, 0, 0), out _));             // root
        Assert.True(auth.IsAllowed(new UnixPeerCredentials(555, 2002, 2002), out var why)); // grupo cefiro
        Assert.Contains("cefiro", why, StringComparison.Ordinal);
        Assert.True(auth.IsAllowed(new UnixPeerCredentials(7, 2003, 2003), out _));        // sesión local
        Assert.False(auth.IsAllowed(new UnixPeerCredentials(556, 2006, 2006), out _));     // nada
        Assert.False(auth.IsAllowed(new UnixPeerCredentials(8, 2004, 2004), out _));       // solo SSH
        Assert.False(auth.IsAllowed(new UnixPeerCredentials(9, 2005, 2005), out _));       // pantalla de acceso
    }

    [Fact]
    public void Socket_paths_for_system_and_user_services()
    {
        Assert.Equal("/tmp/x.sock", IpcEndpoint.ServerSocketPath("/tmp/x.sock"));
        Assert.Equal(["/tmp/x.sock"], IpcEndpoint.ClientSocketCandidates("/tmp/x.sock"));

        if (OperatingSystem.IsWindows())
            return;

        var candidates = IpcEndpoint.ClientSocketCandidates(IpcConstants.PipeName);
        Assert.Equal("/run/cefiro/cefiro.sock", candidates[0]); // primero el servicio del sistema
        if (!IpcEndpoint.IsRoot())
            Assert.EndsWith("/cefiro/cefiro.sock", IpcEndpoint.ServerSocketPath(IpcConstants.PipeName), StringComparison.Ordinal);
    }
}
