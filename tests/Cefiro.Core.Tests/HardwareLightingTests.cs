using Cefiro.Core.Lighting;
using Cefiro.Demo;
using Cefiro.Ipc.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cefiro.Core.Tests;

/// <summary>Qué modo de cada dispositivo se elige para guardar un efecto en su memoria.</summary>
public class HardwareLightingPlannerTests
{
    private const string Board = "MSI X670E GAMING PLUS WIFI (MS-7E16) · DEMO|HID: demo";
    private const string Ram1 = "Corsair Vengeance RGB DDR5|I2C: demo 0x19";
    private const string Ram2 = "Corsair Vengeance RGB DDR5|I2C: demo 0x1B";

    private static async Task<Dictionary<string, LightDevice>> DevicesAsync()
    {
        var backend = new DemoLightingBackend();
        await backend.ConnectAsync(TestContext.Current.CancellationToken);
        return (await backend.GetDevicesAsync(TestContext.Current.CancellationToken)).ToDictionary(d => d.Key);
    }

    private static LightingSettingsDto Sync(EffectKind kind, params string[] colors) =>
        new() { SyncAll = true, SyncEffect = new EffectDto { Kind = kind, Colors = colors.Length > 0 ? colors : ["#00E5FF"] } };

    [Fact]
    public async Task Static_goes_to_the_static_mode_of_the_board_and_the_custom_mode_of_the_ram()
    {
        var devices = await DevicesAsync();
        var settings = Sync(EffectKind.Static, "#00E5FF");

        var board = HardwareLightingPlanner.Plan(devices[Board], settings)!;
        Assert.Equal("Static", board.Mode);
        Assert.True(board.Exact);
        Assert.Equal("Estático #00E5FF", board.Description);
        Assert.All(board.LedColors, c => Assert.Equal(new Rgb(0, 0xE5, 0xFF), c));

        var ram = HardwareLightingPlanner.Plan(devices[Ram1], settings)!;
        Assert.Equal("Custom", ram.Mode);
        Assert.All(ram.LedColors, c => Assert.Equal(new Rgb(0, 0xE5, 0xFF), c));
    }

    [Fact]
    public async Task Brightness_uses_the_mode_brightness_or_dims_the_colors()
    {
        var devices = await DevicesAsync();
        var settings = Sync(EffectKind.Static, "#C8C8C8") with { Brightness = 50 };

        // La placa tiene brillo propio en «Static»: color a tope y brillo del modo al 50 %.
        var board = HardwareLightingPlanner.Plan(devices[Board], settings)!;
        Assert.Equal(0.5, board.Brightness01, 3);
        Assert.Equal(new Rgb(200, 200, 200), board.LedColors[0]);

        // «Custom» de la RAM no tiene brillo: se atenúa el color.
        var ram = HardwareLightingPlanner.Plan(devices[Ram1], settings)!;
        Assert.Equal(new Rgb(100, 100, 100), ram.LedColors[0]);
    }

    [Fact]
    public async Task Animated_effects_use_the_device_effects()
    {
        var devices = await DevicesAsync();

        var rainbow = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Rainbow))!;
        Assert.Equal("Rainbow wave", rainbow.Mode);
        Assert.True(rainbow.RandomColors);
        Assert.True(rainbow.Exact);
        Assert.Equal("Rainbow Wave", HardwareLightingPlanner.Plan(devices[Ram1], Sync(EffectKind.Rainbow))!.Mode);

        Assert.Equal("Breathing", HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Breathing))!.Mode);
        var pulse = HardwareLightingPlanner.Plan(devices[Ram1], Sync(EffectKind.Breathing, "#FF0000", "#0000FF"))!;
        Assert.Equal("Color Pulse", pulse.Mode);
        Assert.Equal([new Rgb(255, 0, 0), new Rgb(0, 0, 255)], pulse.ModeColors);
    }

    [Fact]
    public async Task Music_and_temperature_leave_their_first_color_and_say_so()
    {
        var devices = await DevicesAsync();
        var plan = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Music, "#FF2E88"))!;

        Assert.Equal("Static", plan.Mode);
        Assert.False(plan.Exact);
        Assert.Equal(new Rgb(0xFF, 0x2E, 0x88), plan.LedColors[0]);
        Assert.Contains("Música", plan.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lighting_off_and_night_off_save_black()
    {
        var devices = await DevicesAsync();
        var off = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Rainbow) with { Enabled = false })!;
        Assert.Equal("Static", off.Mode);
        Assert.Equal("Apagado", off.Description);
        Assert.All(off.LedColors, c => Assert.Equal(Rgb.Black, c));

        var night = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Static, "#FFFFFF"), nightFactor: 0)!;
        Assert.All(night.LedColors, c => Assert.Equal(Rgb.Black, c));
    }

    [Fact]
    public async Task Zone_layers_become_one_color_per_zone_and_untouched_devices_are_left_alone()
    {
        var devices = await DevicesAsync();
        var board = devices[Board];
        var jrainbow1 = board.Zones.Single(z => z.Name == "JRAINBOW1");
        var settings = new LightingSettingsDto
        {
            SyncAll = false,
            Layers =
            [
                new LightingLayerDto(new LightingTargetDto(Board, jrainbow1.Index), new EffectDto { Kind = EffectKind.Static, Colors = ["#00FF00"] }),
                new LightingLayerDto(new LightingTargetDto(Ram1), new EffectDto { Kind = EffectKind.Static, Colors = ["#FF0000"] }),
            ],
        };

        var plan = HardwareLightingPlanner.Plan(board, settings)!;
        Assert.True(plan.Exact);
        Assert.All(plan.LedColors.Skip(jrainbow1.StartLed).Take(jrainbow1.LedCount), c => Assert.Equal(new Rgb(0, 255, 0), c));
        Assert.Equal(Rgb.Black, plan.LedColors[0]); // JRGB1 no tiene capa: apagado, como hace Céfiro
        Assert.Equal("Estático (un color por zona)", plan.Description);

        Assert.NotNull(HardwareLightingPlanner.Plan(devices[Ram1], settings));
        Assert.Null(HardwareLightingPlanner.Plan(devices[Ram2], settings));
    }

    [Fact]
    public async Task Single_led_layers_are_only_an_approximation()
    {
        var devices = await DevicesAsync();
        var settings = new LightingSettingsDto
        {
            SyncAll = false,
            Layers = [new LightingLayerDto(new LightingTargetDto(Board, null, 5), new EffectDto { Kind = EffectKind.Static, Colors = ["#FFFFFF"] })],
        };

        Assert.False(HardwareLightingPlanner.Plan(devices[Board], settings)!.Exact);
    }

    [Fact]
    public async Task Device_modes_are_kept_and_missing_ones_fall_back()
    {
        var devices = await DevicesAsync();
        var fire = Sync(EffectKind.DeviceMode) with { SyncEffect = new EffectDto { Kind = EffectKind.DeviceMode, NativeMode = "Fire" } };

        var board = HardwareLightingPlanner.Plan(devices[Board], fire)!;
        Assert.Equal("Fire", board.Mode);
        Assert.True(board.Exact);

        var ram = HardwareLightingPlanner.Plan(devices[Ram1], fire)!; // la RAM no tiene «Fire»
        Assert.Equal("Custom", ram.Mode);
        Assert.False(ram.Exact);
    }

    [Fact]
    public async Task Devices_without_savable_modes_have_no_plan()
    {
        var device = new LightDevice
        {
            Key = "x",
            Name = "Sin memoria",
            Zones = [],
            LedCount = 4,
            HardwareModes = [new LightModeInfo("Static", LightModeCaps.PerLedColor)],
        };

        Assert.Null(HardwareLightingPlanner.Plan(device, Sync(EffectKind.Static)));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Signature_changes_only_when_the_result_changes()
    {
        var devices = await DevicesAsync();
        var a = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Static, "#00E5FF"))!;
        var b = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Static, "#00E5FF") with { Favorites = ["#123456"] })!;
        var c = HardwareLightingPlanner.Plan(devices[Board], Sync(EffectKind.Static, "#FF0000"))!;

        Assert.Equal(a.Signature, b.Signature);
        Assert.NotEqual(a.Signature, c.Signature);
    }
}

/// <summary>Cuándo escribe el motor en la memoria de los dispositivos (y cuándo no).</summary>
public class HardwareLightingEngineTests
{
    private const string Board = "MSI X670E GAMING PLUS WIFI (MS-7E16) · DEMO|HID: demo";
    private const string Ram1 = "Corsair Vengeance RGB DDR5|I2C: demo 0x19";

    private static readonly LightingSettingsDto Cyan = new()
    {
        SaveToHardware = true,
        SyncEffect = new EffectDto { Kind = EffectKind.Static, Colors = ["#00E5FF"] },
    };

    private static (LightingEngine Engine, DemoLightingBackend Backend) Create()
    {
        var backend = new DemoLightingBackend();
        var engine = new LightingEngine(backend, NullLogger.Instance, _ => null, () => null) { SaveDelay = TimeSpan.FromMilliseconds(100) };
        return (engine, backend);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(20, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_change_of_yours_is_written_to_every_device_once_you_stop_touching()
    {
        var (engine, backend) = Create();
        await using var _ = engine;
        engine.Configure(Cyan with { SaveToHardware = false }, LightingChange.Startup);
        engine.Start();

        engine.Configure(Cyan, LightingChange.User);
        await WaitUntil(() => backend.SaveCount >= 3);

        Assert.Equal(3, backend.SaveCount);
        Assert.Equal("Static", backend.SavedPlans[Board].Mode);
        Assert.Equal("Custom", backend.SavedPlans[Ram1].Mode);
        Assert.Contains(engine.HardwareResults, r => r.DeviceKey == Board && r.Status == HardwareSaveStatus.Saved);
        Assert.Contains(engine.HardwareResults, r => r.DeviceKey == Ram1 && r.Status == HardwareSaveStatus.SavedAutomatically);

        // Mientras tanto se usa el modo del propio dispositivo, sin enviar colores por software.
        Assert.Equal("Static", backend.ModeOf(Board));
    }

    [Fact]
    public async Task Several_quick_changes_are_written_only_once()
    {
        var (engine, backend) = Create();
        await using var _ = engine;
        engine.SaveDelay = TimeSpan.FromMilliseconds(300);
        engine.Configure(Cyan with { SaveToHardware = false }, LightingChange.Startup);
        engine.Start();

        foreach (var color in new[] { "#FF0000", "#00FF00", "#0000FF" })
        {
            engine.Configure(Cyan with { SyncEffect = new EffectDto { Kind = EffectKind.Static, Colors = [color] } }, LightingChange.User);
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        await WaitUntil(() => backend.SaveCount >= 3);
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.Equal(3, backend.SaveCount); // una escritura por dispositivo
        Assert.Equal(new Rgb(0, 0, 255), backend.SavedPlans[Board].LedColors[0]);
    }

    [Fact]
    public async Task Temporary_changes_are_shown_but_never_written()
    {
        var (engine, backend) = Create();
        await using var _ = engine;
        engine.SetPersistedSettings(Cyan);
        engine.Configure(Cyan, LightingChange.Startup);
        engine.Start();

        engine.Configure(Cyan with { SyncEffect = new EffectDto { Kind = EffectKind.Rainbow } }, LightingChange.Temporary);
        await WaitUntil(() => backend.ModeOf(Board) == "Rainbow wave");
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Equal("Rainbow wave", backend.ModeOf(Board));
        Assert.Equal(0, backend.SaveCount);
    }

    [Fact]
    public async Task At_startup_what_the_devices_have_saved_is_respected()
    {
        var (engine, backend) = Create();
        await using var _ = engine;
        engine.SetPersistedSettings(Cyan);
        engine.Configure(Cyan, LightingChange.Startup);
        engine.Start();

        await WaitUntil(() => engine.Devices.Count == 3);
        await Task.Delay(400, TestContext.Current.CancellationToken);

        // Ni se escribe ni se aplica nada: puede que el último cambio se hiciera desde otro sistema.
        Assert.Equal(0, backend.SaveCount);
        Assert.Equal(0, backend.HardwareApplyCount);
        Assert.Equal(0, backend.SendCount);
    }

    [Fact]
    public async Task What_was_never_saved_here_is_saved_at_startup()
    {
        var (engine, backend) = Create();
        await using var _ = engine;
        engine.Configure(Cyan, LightingChange.Startup); // nada guardado todavía en este sistema
        engine.Start();

        await WaitUntil(() => backend.SaveCount >= 3);
        Assert.Equal(3, backend.SaveCount);
    }

    [Fact]
    public async Task Save_now_works_even_when_automatic_saving_is_off_and_then_software_resumes()
    {
        var (engine, backend) = Create();
        await using var _ = engine;
        var rainbow = new LightingSettingsDto { SyncEffect = new EffectDto { Kind = EffectKind.Rainbow } };
        engine.Configure(rainbow, LightingChange.Startup);
        engine.Start();
        await WaitUntil(() => backend.ModeOf(Ram1) == "Direct");

        var results = await engine.SaveToHardwareNowAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(3, results.Count(r => r.Status is HardwareSaveStatus.Saved or HardwareSaveStatus.SavedAutomatically));
        Assert.Equal("Rainbow wave", backend.SavedPlans[Board].Mode);
        await WaitUntil(() => backend.ModeOf(Ram1) == "Direct"); // vuelve el efecto de Céfiro
        Assert.Equal("Direct", backend.ModeOf(Ram1));
    }

    [Fact]
    public async Task Software_effects_render_live_and_hand_back_the_saved_effect_on_close()
    {
        var (engine, backend) = Create();
        engine.SetPersistedSettings(Cyan);
        engine.Configure(Cyan, LightingChange.Startup);
        engine.Start();

        // Música no existe en el hardware: la anima Céfiro mientras está en marcha…
        engine.Configure(Cyan with { SyncEffect = new EffectDto { Kind = EffectKind.Music, Colors = ["#FF2E88"] } }, LightingChange.Temporary);
        await WaitUntil(() => backend.ModeOf(Board) == "Direct");
        Assert.Equal("Direct", backend.ModeOf(Board));

        // …y al cerrar, los dispositivos vuelven a lo guardado para que lo sigan haciendo solos.
        await engine.DisposeAsync();
        Assert.Equal("Static", backend.ModeOf(Board));
        Assert.Equal(new Rgb(0, 0xE5, 0xFF), backend.ColorsOf(Board)[0]);
        Assert.Equal(0, backend.SaveCount);
    }

    [Fact]
    public async Task A_pending_change_is_written_before_closing()
    {
        var (engine, backend) = Create();
        engine.SaveDelay = TimeSpan.FromSeconds(30);
        engine.SetPersistedSettings(Cyan);
        engine.Configure(Cyan, LightingChange.Startup);
        engine.Start();
        await WaitUntil(() => engine.Devices.Count == 3);

        engine.Configure(Cyan with { SyncEffect = new EffectDto { Kind = EffectKind.Static, Colors = ["#FF0000"] } }, LightingChange.User);
        Assert.True(engine.SavePending);
        await engine.DisposeAsync();

        Assert.Equal(3, backend.SaveCount);
        Assert.Equal(new Rgb(255, 0, 0), backend.SavedPlans[Board].LedColors[0]);
    }

    [Fact]
    public void Same_look_ignores_favorites_sizes_and_night_mode()
    {
        var a = Cyan;
        var b = Cyan with { Favorites = ["#123456"], ZoneSizes = [new ZoneSizeDto("k", 2, 8)], Night = new NightModeDto { Enabled = true } };
        var c = Cyan with { Brightness = 40 };

        Assert.True(LightingEngine.SameLook(a, b));
        Assert.False(LightingEngine.SameLook(a, c));
    }
}
