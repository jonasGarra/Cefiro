using System.Collections.ObjectModel;
using Avalonia.Threading;
using Cefiro.Core.Fans;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Ipc.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cefiro.Desktop.ViewModels;

/// <summary>Una fuente de temperatura para la curva.</summary>
public sealed record SourceOption(string Name, TemperatureSourceDto Source);

/// <summary>Una salida de ventilador: modo, % fijo, curva y su estado en directo.</summary>
public sealed partial class FanChannelViewModel : ObservableObject
{
    private readonly FansViewModel _owner;
    private bool _loading;

    public FanChannelViewModel(FansViewModel owner, FanChannelDto info)
    {
        _owner = owner;
        Info = info;
        Header = info.Header;
        Floor = SafetyGuard.FloorFor(info.DetectedRole, info.HardwareMinimumPercent);
    }

    public FanChannelDto Info { get; }
    public string Header { get; }

    /// <summary>Mínimo de seguridad (bomba 60 %, radiador 30 %, GPU el de la tarjeta).</summary>
    public float Floor { get; }

    public FanChannelSettingsDto? Settings { get; private set; }

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string RoleText { get; set; } = "";
    [ObservableProperty] public partial FanMode Mode { get; set; }
    [ObservableProperty] public partial double FixedPercent { get; set; } = 50;
    [ObservableProperty] public partial IReadOnlyList<CurvePointDto>? Curve { get; set; }
    [ObservableProperty] public partial SourceOption? Source { get; set; }
    [ObservableProperty] public partial bool Expanded { get; set; }

    [ObservableProperty] public partial string RpmText { get; set; } = "—";
    [ObservableProperty] public partial string OutputText { get; set; } = "—";
    [ObservableProperty] public partial double OutputPercent { get; set; }
    [ObservableProperty] public partial string? Note { get; set; }
    [ObservableProperty] public partial double? SourceTemperature { get; set; }

    public bool IsBios { get => Mode == FanMode.Bios; set { if (value) Mode = FanMode.Bios; } }
    public bool IsFixed { get => Mode == FanMode.Fixed; set { if (value) Mode = FanMode.Fixed; } }
    public bool IsCurve { get => Mode == FanMode.Curve; set { if (value) Mode = FanMode.Curve; } }

    public string FloorText => Floor > 0 ? $"Mínimo de seguridad: {Floor:0} %" : "Puede pararse (0 RPM) si la curva lo pide";

    public IReadOnlyList<SourceOption> Sources => _owner.Sources;

    public void Load(FanChannelSettingsDto settings)
    {
        _loading = true;
        Settings = settings;
        Name = settings.Name;
        RoleText = settings.Role switch
        {
            FanRole.Pump => "Bomba",
            FanRole.Radiator => "Radiador",
            FanRole.Gpu => "Gráfica",
            _ => "Caja",
        };
        Mode = settings.Mode;
        FixedPercent = settings.FixedPercent;
        Curve = settings.Curve.Count > 0 ? settings.Curve : FanDefaults.Curve(settings.Role, FanPreset.Balanced);
        Source = _owner.Sources.FirstOrDefault(s => SameSource(s.Source, settings.Source)) ?? _owner.Sources.FirstOrDefault();
        _loading = false;
    }

    private static bool SameSource(TemperatureSourceDto a, TemperatureSourceDto b) =>
        a.Aggregation == b.Aggregation && a.SensorIds.SequenceEqual(b.SensorIds);

    public FanChannelSettingsDto? ToSettings() => Settings is null
        ? null
        : Settings with
        {
            Name = string.IsNullOrWhiteSpace(Name) ? Settings.Name : Name.Trim(),
            Mode = Mode,
            FixedPercent = (float)Math.Round(FixedPercent),
            Curve = Curve ?? Settings.Curve,
            Source = Source?.Source ?? Settings.Source,
        };

    partial void OnModeChanged(FanMode value)
    {
        OnPropertyChanged(nameof(IsBios));
        OnPropertyChanged(nameof(IsFixed));
        OnPropertyChanged(nameof(IsCurve));
        if (value == FanMode.Curve)
            Expanded = true;
        Changed();
    }

    partial void OnFixedPercentChanged(double value) => Changed();
    partial void OnCurveChanged(IReadOnlyList<CurvePointDto>? value) => Changed();
    partial void OnSourceChanged(SourceOption? value) => Changed();
    partial void OnNameChanged(string value) => Changed();

    private void Changed()
    {
        if (!_loading)
            _owner.ScheduleSave();
    }

    [RelayCommand]
    private void ToggleExpanded() => Expanded = !Expanded;

    public void UpdateLive(FanStateDto state)
    {
        RpmText = Format.Rpm(state.Rpm);
        OutputPercent = state.OutputPercent ?? 0;
        OutputText = Format.Percent(state.OutputPercent);
        Note = state.Note;
        SourceTemperature = state.SourceTemperature;
    }
}

/// <summary>Página de ventiladores: modos rápidos y cada salida.</summary>
public sealed partial class FansViewModel : ObservableObject
{
    private readonly CefiroSession _session;
    private readonly DispatcherTimer _saveTimer;

    public FansViewModel(CefiroSession session)
    {
        _session = session;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await SaveAsync();
        };

        session.Loaded += Rebuild;
        session.FanSettingsChanged += ApplySettings;
        session.FansUpdated += OnFrame;
    }

    public ObservableCollection<FanChannelViewModel> Channels { get; } = [];
    public IReadOnlyList<SourceOption> Sources { get; private set; } = [];

    [ObservableProperty] public partial bool HasChannels { get; set; }
    [ObservableProperty] public partial bool Emergency { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string EmptyText { get; set; } = "Conectando con el servicio…";

    private void Rebuild()
    {
        var catalog = _session.Catalog;
        Channels.Clear();
        if (catalog is null)
            return;

        var k = catalog.Keys;
        var sources = new List<SourceOption>();
        void AddSource(string name, TemperatureAggregation aggregation, params string?[] ids)
        {
            var list = ids.OfType<string>().ToList();
            if (list.Count == ids.Length)
                sources.Add(new SourceOption(name, new TemperatureSourceDto(aggregation, list)));
        }

        AddSource("CPU", TemperatureAggregation.Single, k.CpuTemperature);
        AddSource("Gráfica", TemperatureAggregation.Single, k.GpuTemperature);
        AddSource("La más alta (CPU y gráfica)", TemperatureAggregation.Maximum, k.CpuTemperature, k.GpuTemperature);
        AddSource("Media (CPU y gráfica)", TemperatureAggregation.Average, k.CpuTemperature, k.GpuTemperature);
        AddSource("VRM", TemperatureAggregation.Single, k.VrmTemperature);
        AddSource("Interior de la caja", TemperatureAggregation.Single, k.BoardTemperature);
        Sources = sources;

        foreach (var channel in catalog.FanChannels)
            Channels.Add(new FanChannelViewModel(this, channel));

        HasChannels = Channels.Count > 0;
        EmptyText = catalog.Backend.Platform == "Linux"
            ? catalog.Backend.IsAdministrator
                ? "No hay salidas de ventilador controlables. Instala el driver nct6687 (nct6687d-dkms-git) para los de la placa."
                : "El servicio no tiene permisos de root: arráncalo con systemd («sudo systemctl start cefiro»)."
            : "No hay salidas de ventilador controlables. Revisa PawnIO en Ajustes.";
        ApplySettings();
    }

    private void ApplySettings()
    {
        var settings = _session.FanSettings;
        if (settings is null)
            return;

        foreach (var vm in Channels)
        {
            if (settings.Channels.FirstOrDefault(c => c.ChannelId == vm.Info.Id) is { } s)
                vm.Load(s);
        }
    }

    private void OnFrame()
    {
        var frame = _session.FanFrame;
        if (frame is null)
            return;

        Emergency = frame.EmergencyActive;
        foreach (var vm in Channels)
        {
            if (frame.Channels.FirstOrDefault(c => c.ChannelId == vm.Info.Id) is { } state)
                vm.UpdateLive(state);
        }
    }

    public void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async Task SaveAsync()
    {
        if (_session.FanSettings is not { } current)
            return;

        var channels = current.Channels
            .Select(c => Channels.FirstOrDefault(v => v.Info.Id == c.ChannelId)?.ToSettings() ?? c)
            .ToList();

        try
        {
            await _session.SaveFanSettingsAsync(current with { Channels = channels });
            Status = "Guardado";
        }
        catch (Exception ex)
        {
            Status = $"No se pudo guardar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Preset(string name)
    {
        try
        {
            if (name == "Bios")
            {
                if (_session.FanSettings is { } s)
                    await _session.SaveFanSettingsAsync(s with { Channels = s.Channels.Select(c => c with { Mode = FanMode.Bios }).ToList() });
                Status = "Todos los ventiladores en manos de la BIOS";
                return;
            }

            var preset = Enum.Parse<FanPreset>(name);
            await _session.ApplyPresetAsync(preset);
            Status = preset switch
            {
                FanPreset.Silent => "Modo Silencioso",
                FanPreset.Balanced => "Modo Equilibrado",
                FanPreset.Performance => "Modo Rendimiento",
                _ => "Modo Máximo",
            };
        }
        catch (Exception ex)
        {
            Status = $"No se pudo aplicar: {ex.Message}";
        }
    }
}
