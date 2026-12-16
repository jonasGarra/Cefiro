using System.Collections.ObjectModel;
using Avalonia.Media;
using Cefiro.Desktop.Controls;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Ipc.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cefiro.Desktop.ViewModels;

/// <summary>Un ventilador en el panel (RPM y salida en directo).</summary>
public sealed partial class FanRowViewModel(string id, string header, string name) : ObservableObject
{
    public string Id { get; } = id;
    public string Header { get; } = header;
    [ObservableProperty] public partial string Name { get; set; } = name;
    [ObservableProperty] public partial string RpmText { get; set; } = "—";
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial string ModeText { get; set; } = "";
}

/// <summary>Panel: CPU, gráfica, memoria y placa, historial y ventiladores.</summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    private const int FineSamples = 60;
    private readonly CefiroSession _session;
    private readonly Queue<float?>[] _fine = [new(), new(), new(), new()];
    private DateTime _lastHistoryFetch = DateTime.MinValue;

    public DashboardViewModel(CefiroSession session)
    {
        _session = session;
        session.SensorsUpdated += OnSensors;
        session.FansUpdated += OnFans;
        session.Loaded += OnLoaded;
        session.FanSettingsChanged += OnLoaded;
    }

    [ObservableProperty] public partial string Subtitle { get; set; } = "Conectando con el servicio…";

    [ObservableProperty] public partial double CpuGauge { get; set; }
    [ObservableProperty] public partial string CpuTemp { get; set; } = "—";
    [ObservableProperty] public partial Color CpuColor { get; set; } = Color.FromRgb(0x00, 0xE5, 0xFF);
    [ObservableProperty] public partial string CpuLoad { get; set; } = "—";
    [ObservableProperty] public partial string CpuClock { get; set; } = "—";
    [ObservableProperty] public partial string CpuPower { get; set; } = "—";

    [ObservableProperty] public partial double GpuGauge { get; set; }
    [ObservableProperty] public partial string GpuTemp { get; set; } = "—";
    [ObservableProperty] public partial Color GpuColor { get; set; } = Color.FromRgb(0x00, 0xE5, 0xFF);
    [ObservableProperty] public partial string GpuLoad { get; set; } = "—";
    [ObservableProperty] public partial string GpuClock { get; set; } = "—";
    [ObservableProperty] public partial string GpuPower { get; set; } = "—";

    [ObservableProperty] public partial double RamGauge { get; set; }
    [ObservableProperty] public partial string RamLoad { get; set; } = "—";
    [ObservableProperty] public partial string RamUsed { get; set; } = "—";
    [ObservableProperty] public partial string RamTemp { get; set; } = "—";
    [ObservableProperty] public partial string Vram { get; set; } = "—";

    [ObservableProperty] public partial double BoardGauge { get; set; }
    [ObservableProperty] public partial string BoardMain { get; set; } = "—";
    [ObservableProperty] public partial string BoardCaption { get; set; } = "VRM";
    [ObservableProperty] public partial Color BoardColor { get; set; } = Color.FromRgb(0x00, 0xE5, 0xFF);
    [ObservableProperty] public partial string Vrm { get; set; } = "—";
    [ObservableProperty] public partial string Chipset { get; set; } = "—";
    [ObservableProperty] public partial string BoardTemp { get; set; } = "—";

    [ObservableProperty] public partial string TemperatureUnit { get; set; } = "°C";
    [ObservableProperty] public partial IReadOnlyList<ChartSeries>? History { get; set; }

    /// <summary>0 = 60 s, 1 = 10 min, 2 = 1 h.</summary>
    [ObservableProperty] public partial int HistoryRange { get; set; }

    public bool Range60 { get => HistoryRange == 0; set { if (value) HistoryRange = 0; } }
    public bool Range10 { get => HistoryRange == 1; set { if (value) HistoryRange = 1; } }
    public bool Range60m { get => HistoryRange == 2; set { if (value) HistoryRange = 2; } }

    public ObservableCollection<FanRowViewModel> Fans { get; } = [];

    [ObservableProperty] public partial bool HasFans { get; set; }

    partial void OnHistoryRangeChanged(int value)
    {
        OnPropertyChanged(nameof(Range60));
        OnPropertyChanged(nameof(Range10));
        OnPropertyChanged(nameof(Range60m));
        _lastHistoryFetch = DateTime.MinValue;
        UpdateHistory();
    }

    private void OnLoaded()
    {
        var b = _session.Catalog?.Backend;
        Subtitle = b is null ? "Conectando con el servicio…" : string.Join(" · ", new[] { b.Cpu, b.Gpu, b.Motherboard }.Where(x => !string.IsNullOrEmpty(x)));

        var catalog = _session.Catalog;
        var settings = _session.FanSettings;
        Fans.Clear();
        if (catalog is not null)
        {
            foreach (var channel in catalog.FanChannels)
            {
                var name = settings?.Channels.FirstOrDefault(c => c.ChannelId == channel.Id)?.Name ?? channel.DefaultName;
                Fans.Add(new FanRowViewModel(channel.Id, channel.Header, name));
            }
        }

        HasFans = Fans.Count > 0;
        foreach (var q in _fine)
            q.Clear();
    }

    private void OnSensors()
    {
        var k = _session.Catalog?.Keys;
        if (k is null)
            return;

        TemperatureUnit = Format.TemperatureUnit;
        var cpuT = _session.Value(k.CpuTemperature);
        CpuGauge = cpuT ?? 0;
        CpuTemp = Format.TemperatureShort(cpuT);
        CpuColor = Format.TemperatureColor(cpuT, 70, 88);
        CpuLoad = Format.Percent(_session.Value(k.CpuLoad));
        CpuClock = Format.Mhz(_session.Value(k.CpuClock));
        CpuPower = Format.Watts(_session.Value(k.CpuPower));

        var gpuT = _session.Value(k.GpuTemperature);
        GpuGauge = gpuT ?? 0;
        GpuTemp = Format.TemperatureShort(gpuT);
        GpuColor = Format.TemperatureColor(gpuT, 68, 82);
        GpuLoad = Format.Percent(_session.Value(k.GpuLoad));
        GpuClock = Format.Mhz(_session.Value(k.GpuClock));
        GpuPower = Format.Watts(_session.Value(k.GpuPower));

        var ram = _session.Value(k.RamLoad);
        RamGauge = ram ?? 0;
        RamLoad = ram is { } r ? r.ToString("0", Format.Es) : "—";
        var used = _session.Value(k.RamUsed);
        var free = _session.Value(k.RamAvailable);
        RamUsed = used is { } u && free is { } f ? $"{Format.Gigabytes(u)} de {Format.Gigabytes(u + f)}" : Format.Gigabytes(used);
        RamTemp = Format.Temperature(_session.Value(k.RamTemperature));
        Vram = _session.Value(k.GpuMemoryUsed) is { } vu
            ? $"{Format.Gigabytes(vu)} / {Format.Gigabytes(_session.Value(k.GpuMemoryTotal))}"
            : "—";

        // La placa enseña el VRM; si el driver de la placa no está, la temperatura de la RAM.
        var vrm = _session.Value(k.VrmTemperature);
        var boardMain = vrm ?? _session.Value(k.BoardTemperature) ?? _session.Value(k.RamTemperature);
        BoardGauge = boardMain ?? 0;
        BoardMain = Format.TemperatureShort(boardMain);
        BoardCaption = vrm is not null ? "VRM" : _session.Value(k.BoardTemperature) is not null ? "placa" : "RAM";
        BoardColor = Format.TemperatureColor(boardMain, 65, 85);
        Vrm = Format.Temperature(vrm);
        Chipset = Format.Temperature(_session.Value(k.ChipsetTemperature));
        BoardTemp = Format.Temperature(_session.Value(k.BoardTemperature));

        Push(0, cpuT);
        Push(1, gpuT);
        Push(2, _session.Value(k.CpuLoad));
        Push(3, _session.Value(k.GpuLoad));
        UpdateHistory();
    }

    private void Push(int series, float? value)
    {
        var q = _fine[series];
        q.Enqueue(value);
        while (q.Count > FineSamples)
            q.Dequeue();
    }

    private void UpdateHistory()
    {
        var cyan = Color.FromRgb(0x00, 0xE5, 0xFF);
        var pink = Color.FromRgb(0xFF, 0x2E, 0x88);
        if (HistoryRange == 0)
        {
            History =
            [
                new ChartSeries(_fine[0].ToArray(), cyan),
                new ChartSeries(_fine[1].ToArray(), pink),
                new ChartSeries(_fine[2].ToArray(), cyan, Dashed: true),
                new ChartSeries(_fine[3].ToArray(), pink, Dashed: true),
            ];
            return;
        }

        if (DateTime.UtcNow - _lastHistoryFetch < TimeSpan.FromSeconds(10))
            return;
        _lastHistoryFetch = DateTime.UtcNow;
        _ = FetchHistoryAsync(HistoryRange == 1 ? Cefiro.Ipc.Contracts.HistoryRange.Last10Minutes : Cefiro.Ipc.Contracts.HistoryRange.LastHour, cyan, pink);
    }

    private async Task FetchHistoryAsync(Cefiro.Ipc.Contracts.HistoryRange range, Color cyan, Color pink)
    {
        var k = _session.Catalog?.Keys;
        if (k is null)
            return;

        var ids = new[] { k.CpuTemperature, k.GpuTemperature, k.CpuLoad, k.GpuLoad };
        try
        {
            var response = await _session.Api.GetHistoryAsync(new HistoryRequest(ids.OfType<string>().ToList(), range));
            IReadOnlyList<float?> Series(string? id) => response.Series.FirstOrDefault(s => s.SensorId == id)?.Values ?? [];
            History =
            [
                new ChartSeries(Series(k.CpuTemperature), cyan),
                new ChartSeries(Series(k.GpuTemperature), pink),
                new ChartSeries(Series(k.CpuLoad), cyan, Dashed: true),
                new ChartSeries(Series(k.GpuLoad), pink, Dashed: true),
            ];
        }
        catch (Exception)
        {
            // Sin conexión: se reintenta en la próxima trama.
        }
    }

    private void OnFans()
    {
        var frame = _session.FanFrame;
        if (frame is null)
            return;

        foreach (var row in Fans)
        {
            var state = frame.Channels.FirstOrDefault(c => c.ChannelId == row.Id);
            if (state is null)
                continue;
            row.RpmText = Format.Rpm(state.Rpm);
            row.Percent = state.OutputPercent ?? 0;
            row.ModeText = state.EffectiveMode switch
            {
                FanMode.Fixed => $"Fijo · {Format.Percent(state.OutputPercent)}",
                FanMode.Curve => $"Curva · {Format.Percent(state.OutputPercent)}",
                _ => $"BIOS · {Format.Percent(state.OutputPercent)}",
            };
        }
    }
}
