using System.Collections.ObjectModel;
using Avalonia.Threading;
using Cefiro.Core.Platform;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cefiro.Desktop.ViewModels;

/// <summary>Ajustes: interfaz, seguridad, servicio, hardware y consumo de Céfiro.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly CefiroSession _session;
    private readonly MainViewModel _main;
    private readonly ProcessStats _ui = new();
    private bool _loading;

    public SettingsViewModel(CefiroSession session, MainViewModel main)
    {
        _session = session;
        _main = main;

        _loading = true;
        var ui = UiSettings.Load();
        Fahrenheit = ui.Fahrenheit;
        CloseToTray = ui.CloseToTray;
        Notifications = ui.Notifications;
        StartWithSession = Autostart.IsEnabled;
        _loading = false;

        session.Loaded += Load;
        session.FanSettingsChanged += LoadSafety;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CefiroSession.Status) or nameof(CefiroSession.IsConnected))
                UpdateStatus();
        };

        // El consumo de la propia interfaz se mide cada 5 s (como el del servicio).
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => UpdateUiUsage();
        timer.Start();
    }

    // Interfaz
    [ObservableProperty] public partial bool Fahrenheit { get; set; }
    [ObservableProperty] public partial bool CloseToTray { get; set; } = true;
    [ObservableProperty] public partial bool Notifications { get; set; } = true;
    [ObservableProperty] public partial bool StartWithSession { get; set; }

    // Seguridad
    [ObservableProperty] public partial double CpuCritical { get; set; } = 90;
    [ObservableProperty] public partial double GpuCritical { get; set; } = 85;

    // Servicio y hardware
    [ObservableProperty] public partial string ServiceState { get; set; } = "—";
    [ObservableProperty] public partial string ServiceUsage { get; set; } = "—";
    [ObservableProperty] public partial string UiUsage { get; set; } = "—";
    [ObservableProperty] public partial string Platform { get; set; } = "—";
    [ObservableProperty] public partial string Hardware { get; set; } = "—";
    [ObservableProperty] public partial string Driver { get; set; } = "—";
    [ObservableProperty] public partial string Lights { get; set; } = "—";

    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<string> Conflicts { get; } = [];

    public string CpuCriticalText => $"{CpuCritical:0} °C";
    public string GpuCriticalText => $"{GpuCritical:0} °C";

    private void Load()
    {
        var b = _session.Catalog?.Backend;
        if (b is not null)
        {
            Platform = $"{b.Platform} · {b.Name}";
            Hardware = string.Join(" · ", new[] { b.Cpu, b.Gpu, b.Motherboard, b.SuperIoChip }.Where(x => !string.IsNullOrEmpty(x)));
            Driver = b.Platform == "Linux"
                ? $"{(b.IsAdministrator ? "Servicio como root" : "Servicio SIN root")} · driver de la placa {(b.PawnIoInstalled ? $"{b.BoardDriver} cargado" : "nct6687 NO cargado")}"
                : $"{(b.IsAdministrator ? "Servicio como administrador" : "Sin administrador")} · PawnIO {(b.PawnIoInstalled ? "instalado" : "NO instalado")}";

            Warnings.Clear();
            foreach (var w in b.Warnings)
                Warnings.Add(w);
        }

        LoadSafety();
        UpdateStatus();
    }

    private void LoadSafety()
    {
        if (_session.FanSettings?.Safety is not { } safety)
            return;

        _loading = true;
        CpuCritical = safety.CpuCriticalCelsius;
        GpuCritical = safety.GpuCriticalCelsius;
        _loading = false;
    }

    private void UpdateStatus()
    {
        var s = _session.Status;
        ServiceState = !_session.IsConnected && !_session.IsDemo
            ? "Sin conexión con el servicio"
            : $"{(_session.IsDemo ? "Modo demo" : "En marcha")} · versión {_session.ServiceVersion ?? "?"}" +
              (s is null ? "" : $" · activo {Uptime(s.UptimeSeconds)}");
        ServiceUsage = s is null
            ? "—"
            : $"{s.ServiceCpuPercent.ToString("0.00", Format.Es)} % de CPU · {Format.Megabytes(s.ServiceMemoryBytes)} de memoria · lectura de sensores {s.LastUpdateMilliseconds.ToString("0.0", Format.Es)} ms";
        Lights = s is null ? "—" : s.OpenRgbConnected ? "OpenRGB conectado" : "OpenRGB no responde (¿está en marcha «openrgb.service»?)";

        Conflicts.Clear();
        foreach (var c in s?.Conflicts ?? [])
            Conflicts.Add($"{c.Name}: {c.Detail}");
    }

    private static string Uptime(long seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours:00}:{t.Minutes:00}" : $"{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private void UpdateUiUsage() =>
        UiUsage = $"{_ui.SampleCpuPercent().ToString("0.00", Format.Es)} % de CPU · {Format.Megabytes(_ui.WorkingSetBytes)} de memoria";

    partial void OnFahrenheitChanged(bool value) => SaveUi();
    partial void OnCloseToTrayChanged(bool value) => SaveUi();
    partial void OnNotificationsChanged(bool value) => SaveUi();

    partial void OnStartWithSessionChanged(bool value)
    {
        if (_loading)
            return;
        try { Autostart.Set(value); }
        catch (Exception) { /* sin permiso en ~/.config: no se cambia */ }
    }

    partial void OnCpuCriticalChanged(double value)
    {
        OnPropertyChanged(nameof(CpuCriticalText));
        SaveSafety();
    }

    partial void OnGpuCriticalChanged(double value)
    {
        OnPropertyChanged(nameof(GpuCriticalText));
        SaveSafety();
    }

    private void SaveUi()
    {
        if (_loading)
            return;
        _main.SaveUi(new UiSettings { Fahrenheit = Fahrenheit, CloseToTray = CloseToTray, Notifications = Notifications });
    }

    private void SaveSafety()
    {
        if (_loading || _session.FanSettings is not { } current)
            return;
        _ = _session.SaveFanSettingsAsync(current with
        {
            Safety = current.Safety with { CpuCriticalCelsius = (float)Math.Round(CpuCritical), GpuCriticalCelsius = (float)Math.Round(GpuCritical) },
        });
    }

    [RelayCommand]
    private Task Reconnect() => _session.ReloadAsync();
}
