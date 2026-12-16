using Avalonia.Media;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Desktop.Services;
using Cefiro.Ipc;
using Cefiro.Ipc.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cefiro.Desktop.ViewModels;

/// <summary>Una entrada de la barra lateral.</summary>
public sealed record NavItem(string Title, string Icon, ObservableObject Page);

/// <summary>Ventana principal: navegación, estado de la conexión y avisos.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private string? _bannerKey;

    public MainViewModel(CefiroSession session)
    {
        Session = session;
        Ui = UiSettings.Load();
        Format.Fahrenheit = Ui.Fahrenheit;

        Dashboard = new DashboardViewModel(session);
        Fans = new FansViewModel(session);
        Lighting = new LightingViewModel(session);
        Sensors = new SensorsViewModel(session);
        Profiles = new ProfilesViewModel(session);
        Settings = new SettingsViewModel(session, this);

        Nav =
        [
            new NavItem("Panel", "IconPanel", Dashboard),
            new NavItem("Ventiladores", "IconFan", Fans),
            new NavItem("Iluminación", "IconBulb", Lighting),
            new NavItem("Sensores", "IconPulse", Sensors),
            new NavItem("Perfiles", "IconLayers", Profiles),
        ];
        SettingsNav = [new NavItem("Ajustes", "IconGear", Settings)];
        SelectedNav = Nav[0];

        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CefiroSession.IsConnected) or nameof(CefiroSession.IsLoaded) or nameof(CefiroSession.Status))
                Refresh();
        };
        session.Loaded += Refresh;
        session.AlertReceived += OnAlert;
        Refresh();
    }

    public CefiroSession Session { get; }
    public UiSettings Ui { get; private set; }

    public DashboardViewModel Dashboard { get; }
    public FansViewModel Fans { get; }
    public LightingViewModel Lighting { get; }
    public SensorsViewModel Sensors { get; }
    public ProfilesViewModel Profiles { get; }
    public SettingsViewModel Settings { get; }

    public IReadOnlyList<NavItem> Nav { get; }
    public IReadOnlyList<NavItem> SettingsNav { get; }

    [ObservableProperty] public partial NavItem? SelectedNav { get; set; }
    [ObservableProperty] public partial NavItem? SelectedSettingsNav { get; set; }
    [ObservableProperty] public partial ObservableObject? CurrentPage { get; set; }
    [ObservableProperty] public partial string ConnectionText { get; set; } = "Conectando…";
    [ObservableProperty] public partial IBrush ConnectionBrush { get; set; } = Brushes.Orange;
    [ObservableProperty] public partial bool BannerVisible { get; set; }
    [ObservableProperty] public partial bool BannerDismissable { get; set; }
    [ObservableProperty] public partial string BannerTitle { get; set; } = "";
    [ObservableProperty] public partial string BannerText { get; set; } = "";
    [ObservableProperty] public partial bool IsDemo { get; set; }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null)
            return;
        SelectedSettingsNav = null;
        CurrentPage = value.Page;
    }

    partial void OnSelectedSettingsNavChanged(NavItem? value)
    {
        if (value is null)
            return;
        SelectedNav = null;
        CurrentPage = value.Page;
    }

    /// <summary>Va a una página (p. ej. desde la captura de pantallas).</summary>
    public void Navigate(ObservableObject page)
    {
        if (Nav.FirstOrDefault(n => n.Page == page) is { } item)
            SelectedNav = item;
        else if (SettingsNav.FirstOrDefault(n => n.Page == page) is { } settings)
            SelectedSettingsNav = settings;
    }

    private void Refresh()
    {
        IsDemo = Session.IsDemo;
        if (Session.IsDemo)
        {
            ConnectionText = "Modo demo";
            ConnectionBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x00));
        }
        else if (Session.IsConnected && Session.IsLoaded)
        {
            ConnectionText = "Conectado";
            ConnectionBrush = new SolidColorBrush(Color.FromRgb(0x00, 0xE6, 0x76));
        }
        else if (Session.IsConnected)
        {
            ConnectionText = "Cargando…";
            ConnectionBrush = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF));
        }
        else
        {
            ConnectionText = "Sin servicio";
            ConnectionBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x5A));
        }

        // Aviso principal: sin servicio > emergencia > programas que interfieren > avisos del hardware.
        (string Key, string Title, string Text)? banner = null;
        if (!Session.IsDemo && !Session.IsConnected)
        {
            banner = ("noservice", "No se puede hablar con el servicio de Céfiro",
                Session.ConnectionError ?? $"Comprueba que está en marcha con «systemctl status cefiro» (se busca en {IpcEndpoint.Describe(IpcConstants.PipeName)}).");
        }
        else if (Session.Status is { EmergencyActive: true } s)
        {
            banner = ("emergency", "Modo de emergencia: todos los ventiladores al 100 %", s.EmergencyReason ?? "Temperatura crítica.");
        }
        else if (Session.Status?.Conflicts.FirstOrDefault(c => !_dismissed.Contains(c.Id)) is { } conflict)
        {
            banner = (conflict.Id, $"{conflict.Name} puede interferir con Céfiro", conflict.Detail);
        }
        else if (Session.Catalog?.Backend.Warnings.FirstOrDefault(w => !_dismissed.Contains(w)) is { } warning)
        {
            banner = (warning, "Aviso del hardware", warning);
        }

        _bannerKey = banner?.Key;
        BannerVisible = banner is not null;
        BannerDismissable = banner?.Key is not ("noservice" or "emergency");
        BannerTitle = banner?.Title ?? "";
        BannerText = banner?.Text ?? "";
    }

    [RelayCommand]
    private void DismissBanner()
    {
        if (_bannerKey is not null && _bannerKey is not ("noservice" or "emergency"))
            _dismissed.Add(_bannerKey);
        Refresh();
    }

    private void OnAlert(AlertDto alert)
    {
        if (Ui.Notifications)
            Notifier.Show(alert.Title, alert.Message, alert.Kind is AlertKind.Emergency or AlertKind.FanStopped);
        Refresh();
    }

    public void SaveUi(UiSettings settings)
    {
        Ui = settings;
        Format.Fahrenheit = settings.Fahrenheit;
        settings.Save();
    }
}

/// <summary>Icono de la bandeja: abrir, modos rápidos de ventiladores y salir.</summary>
public sealed partial class AppTrayViewModel(Action show, Action exit) : ObservableObject
{
    public CefiroSession? Session { get; set; }

    public string ToolTip => "Céfiro · ventiladores e iluminación";

    [RelayCommand]
    private void Show() => show();

    [RelayCommand]
    private void Exit() => exit();

    [RelayCommand]
    private async Task Preset(string preset)
    {
        if (Session is not { IsConnected: true } session || !Enum.TryParse<FanPreset>(preset, out var value))
            return;

        try
        {
            await session.ApplyPresetAsync(value);
            Notifier.Show("Ventiladores", value switch
            {
                FanPreset.Silent => "Modo Silencioso",
                FanPreset.Balanced => "Modo Equilibrado",
                FanPreset.Performance => "Modo Rendimiento",
                _ => "Modo Máximo",
            });
        }
        catch (Exception ex)
        {
            Notifier.Show("No se pudo cambiar el modo", ex.Message);
        }
    }
}
