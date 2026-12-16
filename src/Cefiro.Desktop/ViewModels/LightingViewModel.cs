using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Ipc.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cefiro.Desktop.ViewModels;

public sealed record EffectOption(EffectKind Kind, string Name, string Hint);

/// <summary>Un dispositivo RGB con su vista previa y lo que tiene guardado en su memoria.</summary>
public sealed partial class LightDeviceViewModel(LightingDeviceDto device) : ObservableObject
{
    public LightingDeviceDto Device { get; private set; } = device;
    public string Key => Device.Key;
    public string Name => Device.Name;

    public string Detail => $"{Device.Kind switch
    {
        "Motherboard" => "Placa base",
        "Dram" => "Memoria RAM",
        "Gpu" => "Gráfica",
        _ => Device.Kind,
    }} · {Device.LedCount} LEDs · {Device.Vendor}";

    [ObservableProperty] public partial IReadOnlyList<Color>? Colors { get; set; }
    [ObservableProperty] public partial string SaveText { get; set; } = "";
    [ObservableProperty] public partial IBrush SaveBrush { get; set; } = Brushes.Gray;
    [ObservableProperty] public partial string EffectText { get; set; } = "";

    public void Update(LightingDeviceDto device) => Device = device;
}

/// <summary>Página de iluminación.</summary>
public sealed partial class LightingViewModel : ObservableObject
{
    private readonly CefiroSession _session;
    private readonly DispatcherTimer _saveTimer;
    private bool _loading;

    public LightingViewModel(CefiroSession session)
    {
        _session = session;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await SaveAsync();
        };

        session.LightingChanged += Load;
        session.Loaded += Load;
        session.LightingFrameUpdated += OnFrame;
    }

    public IReadOnlyList<EffectOption> Effects { get; } =
    [
        new(EffectKind.Static, "Estático", "Un color fijo (o un degradado si eliges varios)."),
        new(EffectKind.Breathing, "Respiración", "Se enciende y se apaga suavemente."),
        new(EffectKind.Rainbow, "Arcoíris", "Todos los colores recorriendo los LEDs."),
        new(EffectKind.Wave, "Ola", "Tus colores se desplazan por los LEDs."),
        new(EffectKind.ColorCycle, "Ciclo de color", "Todo el conjunto pasa de un color a otro."),
        new(EffectKind.Comet, "Cometa", "Un punto de luz con estela."),
        new(EffectKind.Temperature, "Temperatura", "Del primer color (frío) al rojo según la CPU. Solo con Céfiro en marcha."),
        new(EffectKind.Music, "Música", "Reacciona al sonido del PC. Solo con Céfiro en marcha."),
        new(EffectKind.DeviceMode, "Modo del dispositivo", "Un efecto propio del firmware (no gasta CPU)."),
        new(EffectKind.Off, "Apagado", "LEDs apagados."),
    ];

    public ObservableCollection<LightDeviceViewModel> Devices { get; } = [];
    public ObservableCollection<string> Favorites { get; } = [];
    public ObservableCollection<string> NativeModes { get; } = [];

    [ObservableProperty] public partial string Subtitle { get; set; } = "Conectando…";
    [ObservableProperty] public partial bool Enabled { get; set; } = true;
    [ObservableProperty] public partial bool SyncAll { get; set; } = true;
    [ObservableProperty] public partial LightDeviceViewModel? SelectedDevice { get; set; }
    [ObservableProperty] public partial string TargetText { get; set; } = "Todos los dispositivos";
    [ObservableProperty] public partial EffectOption? Effect { get; set; }
    [ObservableProperty] public partial Color Color1 { get; set; } = Color.FromRgb(0x00, 0xE5, 0xFF);
    [ObservableProperty] public partial Color Color2 { get; set; } = Color.FromRgb(0x7C, 0x4D, 0xFF);
    [ObservableProperty] public partial bool UseSecondColor { get; set; }
    [ObservableProperty] public partial string Hex { get; set; } = "#00E5FF";
    [ObservableProperty] public partial double Speed { get; set; } = 1;
    [ObservableProperty] public partial double EffectBrightness { get; set; } = 100;
    [ObservableProperty] public partial double Brightness { get; set; } = 100;
    [ObservableProperty] public partial string? NativeMode { get; set; }

    [ObservableProperty] public partial bool SaveToHardware { get; set; }
    [ObservableProperty] public partial string HardwareNote { get; set; } = "";
    [ObservableProperty] public partial bool HardwareNoteWarning { get; set; }
    [ObservableProperty] public partial bool SavingNow { get; set; }
    [ObservableProperty] public partial string SaveNowResult { get; set; } = "";

    [ObservableProperty] public partial bool NightEnabled { get; set; }
    [ObservableProperty] public partial string NightStart { get; set; } = "23:30";
    [ObservableProperty] public partial string NightEnd { get; set; } = "07:30";
    [ObservableProperty] public partial bool NightTurnOff { get; set; }
    [ObservableProperty] public partial double NightBrightness { get; set; } = 15;
    [ObservableProperty] public partial string Status { get; set; } = "";

    public bool ShowColors => Effect?.Kind is not (EffectKind.Rainbow or EffectKind.Off or EffectKind.DeviceMode or null);
    public bool ShowNative => Effect?.Kind == EffectKind.DeviceMode;
    public bool ShowSpeed => Effect?.Kind is not (EffectKind.Static or EffectKind.Off or EffectKind.Temperature or null);
    public string SpeedText => Speed.ToString("0.0", Format.Es) + "×";

    private EffectDto CurrentEffect()
    {
        var settings = _session.Lighting?.Settings;
        if (settings is null)
            return new EffectDto();
        if (SyncAll || SelectedDevice is null)
            return settings.SyncEffect;
        return settings.Layers.LastOrDefault(l => l.Target.DeviceKey == SelectedDevice.Key && l.Target.ZoneIndex is null && l.Target.LedIndex is null)?.Effect
               ?? settings.Layers.LastOrDefault(l => l.Target.DeviceKey == SelectedDevice.Key)?.Effect
               ?? settings.SyncEffect;
    }

    private void Load()
    {
        var state = _session.Lighting;
        if (state is null)
            return;

        _loading = true;
        try
        {
            Subtitle = state.Connected
                ? $"{state.Devices.Count} dispositivos · {state.ServerName} · protocolo {state.ProtocolVersion}"
                : state.Error ?? "Sin conexión con OpenRGB";

            // Dispositivos (se conservan los objetos para no perder la selección).
            foreach (var gone in Devices.Where(d => state.Devices.All(x => x.Key != d.Key)).ToList())
                Devices.Remove(gone);
            foreach (var device in state.Devices)
            {
                if (Devices.FirstOrDefault(d => d.Key == device.Key) is { } existing)
                    existing.Update(device);
                else
                    Devices.Add(new LightDeviceViewModel(device));
            }

            NativeModes.Clear();
            foreach (var mode in state.Devices.SelectMany(d => d.NativeModes).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                NativeModes.Add(mode);

            var s = state.Settings;
            Enabled = s.Enabled;
            SyncAll = s.SyncAll;
            Brightness = s.Brightness;
            SaveToHardware = s.SaveToHardware;
            NightEnabled = s.Night.Enabled;
            NightStart = s.Night.Start;
            NightEnd = s.Night.End;
            NightTurnOff = s.Night.Action == NightAction.TurnOff;
            NightBrightness = s.Night.DimBrightness;

            Favorites.Clear();
            foreach (var f in s.Favorites)
                Favorites.Add(f);

            LoadEffect(CurrentEffect());
            UpdateHardware(state);
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadEffect(EffectDto e)
    {
        var was = _loading;
        _loading = true;
        Effect = Effects.FirstOrDefault(x => x.Kind == e.Kind) ?? Effects[0];
        Color1 = Format.FromHex(e.Colors.ElementAtOrDefault(0), Color.FromRgb(0x00, 0xE5, 0xFF));
        UseSecondColor = e.Colors.Count > 1;
        Color2 = Format.FromHex(e.Colors.ElementAtOrDefault(1), Color.FromRgb(0x7C, 0x4D, 0xFF));
        Hex = Format.ToHex(Color1);
        Speed = e.Speed;
        EffectBrightness = e.Brightness;
        NativeMode = e.NativeMode ?? NativeModes.FirstOrDefault();
        TargetText = SyncAll || SelectedDevice is null ? "Todos los dispositivos" : SelectedDevice.Name;
        _loading = was;
        UpdateHardwareNote();
    }

    private void UpdateHardware(LightingStateDto state)
    {
        var results = state.Hardware ?? [];
        foreach (var device in Devices)
        {
            var r = results.FirstOrDefault(x => x.DeviceKey == device.Key);
            (device.SaveText, device.SaveBrush) = r?.Status switch
            {
                HardwareSaveStatus.Saved or HardwareSaveStatus.SavedAutomatically =>
                    ($"Guardado en su memoria: {r.Description} · {DateTimeOffset.FromUnixTimeMilliseconds(r.Timestamp).LocalDateTime:dd/MM HH:mm}",
                        (IBrush)new SolidColorBrush(Color.FromRgb(0x00, 0xE6, 0x76))),
                HardwareSaveStatus.Pending => ("Guardando en cuanto termines de hacer cambios…", new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF))),
                HardwareSaveStatus.Failed => ($"No se pudo guardar: {r.Error}", new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x5A))),
                HardwareSaveStatus.NotSupported => ("Este dispositivo no tiene memoria para efectos", new SolidColorBrush(Color.FromRgb(0x5D, 0x68, 0x80))),
                HardwareSaveStatus.NothingToSave => ("Sin efecto asignado: no se toca", new SolidColorBrush(Color.FromRgb(0x5D, 0x68, 0x80))),
                _ => device.Device.CanSaveToHardware
                    ? ("Puede guardar efectos en su memoria", new SolidColorBrush(Color.FromRgb(0x9A, 0xA6, 0xC0)))
                    : ("No tiene memoria para efectos", new SolidColorBrush(Color.FromRgb(0x5D, 0x68, 0x80))),
            };

            var effect = state.Settings.SyncAll
                ? state.Settings.SyncEffect
                : state.Settings.Layers.LastOrDefault(l => l.Target.DeviceKey == device.Key)?.Effect;
            device.EffectText = effect is null ? "Sin efecto" : Effects.FirstOrDefault(x => x.Kind == effect.Kind)?.Name ?? effect.Kind.ToString();
        }
    }

    private void UpdateHardwareNote()
    {
        if (!SaveToHardware)
        {
            HardwareNote = "Apagado: los efectos los anima Céfiro mientras está en marcha. Sin Céfiro (BIOS, arranque u otro sistema) los dispositivos enseñan lo último que tengan guardado.";
            HardwareNoteWarning = false;
        }
        else if (Effect?.Kind is EffectKind.Music or EffectKind.Temperature)
        {
            HardwareNote = $"«{Effect.Name}» solo existe con Céfiro en marcha: en la memoria de la placa y la RAM se guardará su primer color.";
            HardwareNoteWarning = true;
        }
        else
        {
            HardwareNote = "Cada cambio se escribe en la memoria de la placa y la RAM (2 s después de que dejes de tocar). Se verá igual en la BIOS, al arrancar y en Windows o Linux aunque Céfiro no esté abierto.";
            HardwareNoteWarning = false;
        }
    }

    partial void OnEnabledChanged(bool value) => Changed();
    partial void OnBrightnessChanged(double value) => Changed();
    partial void OnSaveToHardwareChanged(bool value)
    {
        UpdateHardwareNote();
        Changed();
    }

    partial void OnSyncAllChanged(bool value)
    {
        if (_loading)
            return;
        if (!value && SelectedDevice is null)
            SelectedDevice = Devices.FirstOrDefault();
        LoadEffect(CurrentEffect());
        Changed();
    }

    partial void OnSelectedDeviceChanged(LightDeviceViewModel? value)
    {
        if (_loading || SyncAll)
            return;
        LoadEffect(CurrentEffect());
    }

    partial void OnEffectChanged(EffectOption? value)
    {
        OnPropertyChanged(nameof(ShowColors));
        OnPropertyChanged(nameof(ShowNative));
        OnPropertyChanged(nameof(ShowSpeed));
        UpdateHardwareNote();
        Changed();
    }

    partial void OnColor1Changed(Color value)
    {
        Hex = Format.ToHex(value);
        Changed();
    }

    partial void OnHexChanged(string value)
    {
        if (Cefiro.Core.Lighting.Rgb.TryParseHex(value, out var c))
        {
            var color = Color.FromRgb(c.R, c.G, c.B);
            if (color != Color1)
                Color1 = color;
        }
    }

    partial void OnColor2Changed(Color value) => Changed();
    partial void OnUseSecondColorChanged(bool value) => Changed();
    partial void OnSpeedChanged(double value)
    {
        OnPropertyChanged(nameof(SpeedText));
        Changed();
    }

    partial void OnEffectBrightnessChanged(double value) => Changed();
    partial void OnNativeModeChanged(string? value) => Changed();
    partial void OnNightEnabledChanged(bool value) => Changed();
    partial void OnNightStartChanged(string value) => Changed();
    partial void OnNightEndChanged(string value) => Changed();
    partial void OnNightTurnOffChanged(bool value) => Changed();
    partial void OnNightBrightnessChanged(double value) => Changed();

    private void Changed()
    {
        if (_loading)
            return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private EffectDto BuildEffect()
    {
        var colors = new List<string> { Format.ToHex(Color1) };
        if (UseSecondColor)
            colors.Add(Format.ToHex(Color2));

        var previous = CurrentEffect();
        return previous with
        {
            Kind = Effect?.Kind ?? EffectKind.Static,
            Colors = colors,
            Speed = (float)Math.Round(Speed, 2),
            Brightness = (float)Math.Round(EffectBrightness),
            NativeMode = Effect?.Kind == EffectKind.DeviceMode ? NativeMode : previous.NativeMode,
        };
    }

    private async Task SaveAsync()
    {
        if (_session.Lighting?.Settings is not { } current)
            return;

        var effect = BuildEffect();
        var settings = current with
        {
            Enabled = Enabled,
            Brightness = (float)Math.Round(Brightness),
            SyncAll = SyncAll,
            SaveToHardware = SaveToHardware,
            Night = current.Night with
            {
                Enabled = NightEnabled,
                Start = NightStart,
                End = NightEnd,
                Action = NightTurnOff ? NightAction.TurnOff : NightAction.Dim,
                DimBrightness = (float)Math.Round(NightBrightness),
            },
        };

        if (SyncAll || SelectedDevice is null)
        {
            settings = settings with { SyncEffect = effect };
        }
        else
        {
            // Este dispositivo pasa a tener un único efecto (las zonas y LEDs sueltos se ajustan desde la consola).
            var key = SelectedDevice.Key;
            settings = settings with
            {
                Layers = current.Layers.Where(l => l.Target.DeviceKey != key).Append(new LightingLayerDto(new LightingTargetDto(key), effect)).ToList(),
            };
        }

        try
        {
            await _session.SaveLightingAsync(settings);
            Status = SaveToHardware ? "Aplicado · se guardará en la placa en 2 s" : "Aplicado";
        }
        catch (Exception ex)
        {
            Status = $"No se pudo aplicar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveNow()
    {
        SavingNow = true;
        SaveNowResult = "Guardando en la memoria de los dispositivos…";
        try
        {
            var result = await _session.SaveLightingToHardwareAsync();
            var ok = result.Results.Count(r => r.Status is HardwareSaveStatus.Saved or HardwareSaveStatus.SavedAutomatically);
            var failed = result.Results.Where(r => r.Status == HardwareSaveStatus.Failed).ToList();
            SaveNowResult = failed.Count > 0
                ? $"Guardado en {ok}; falló en {string.Join(", ", failed.Select(f => f.DeviceName))}"
                : $"Guardado en {ok} {(ok == 1 ? "dispositivo" : "dispositivos")}. Ya se verá así aunque Céfiro no esté.";
        }
        catch (Exception ex)
        {
            SaveNowResult = $"No se pudo guardar: {ex.Message}";
        }
        finally
        {
            SavingNow = false;
        }
    }

    [RelayCommand]
    private void PickFavorite(string hex)
    {
        Color1 = Format.FromHex(hex, Color1);
    }

    [RelayCommand]
    private void AddFavorite()
    {
        var hex = Format.ToHex(Color1);
        if (_session.Lighting?.Settings is not { } current || current.Favorites.Contains(hex, StringComparer.OrdinalIgnoreCase))
            return;

        _ = _session.SaveLightingAsync(current with { Favorites = current.Favorites.Append(hex).TakeLast(24).ToList() });
    }

    private void OnFrame()
    {
        var frame = _session.LightingFrame;
        if (frame is null)
            return;

        foreach (var device in Devices)
        {
            var colors = frame.Devices.FirstOrDefault(d => d.DeviceKey == device.Key)?.Colors;
            if (colors is null)
                continue;

            var list = new Color[colors.Length / 6];
            for (var i = 0; i < list.Length; i++)
            {
                var span = colors.AsSpan(i * 6, 6);
                list[i] = Color.FromRgb(
                    byte.Parse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(span[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }

            device.Colors = list;
        }
    }
}
