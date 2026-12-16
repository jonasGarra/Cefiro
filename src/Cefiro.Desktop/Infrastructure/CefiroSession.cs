using Avalonia.Threading;
using Cefiro.Core.Runtime;
using Cefiro.Demo;
using Cefiro.Ipc;
using Cefiro.Ipc.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cefiro.Desktop.Infrastructure;

/// <summary>
/// Sesión con el núcleo de Céfiro (la misma idea que en la interfaz de Windows). Guarda una copia de todo lo
/// que la interfaz necesita y traslada los eventos al hilo de la interfaz. Al reconectar (p. ej. tras
/// reiniciar el servicio) lo recarga todo.
/// </summary>
public sealed partial class CefiroSession : ObservableObject, IAsyncDisposable
{
    private readonly CefiroRuntime? _demoRuntime;
    private Dictionary<string, int> _index = new(StringComparer.Ordinal);

    private CefiroSession(CefiroApi api, CefiroRuntime? demoRuntime)
    {
        Api = api;
        _demoRuntime = demoRuntime;
        IsDemo = demoRuntime is not null;

        api.Connection.ConnectionChanged += (_, connected) => Post(() => OnConnectionChanged(connected));
        api.SensorFrame += (_, frame) => Post(() => OnSensorFrame(frame));
        api.FanFrame += (_, frame) => Post(() => { FanFrame = frame; FansUpdated?.Invoke(); });
        api.StatusChanged += (_, status) => Post(() => Status = status);
        api.Alert += (_, alert) => Post(() => AlertReceived?.Invoke(alert));
        api.CalibrationChanged += (_, status) => Post(() => CalibrationUpdated?.Invoke(status));
        api.OtherEvent += (_, e) =>
        {
            if (e.Name == Events.Lighting && CefiroJson.FromElement<LightingFrameDto>(e.Payload) is { } frame)
                Post(() => { LightingFrame = frame; LightingFrameUpdated?.Invoke(); });
            else if (e.Name == Events.LightingState && CefiroJson.FromElement<LightingStateDto>(e.Payload) is { } state)
                Post(() => { Lighting = state; LightingChanged?.Invoke(); });
            else if (e.Name == Events.Profiles && CefiroJson.FromElement<ProfilesStateDto>(e.Payload) is { } profiles)
                Post(() => OnProfiles(profiles));
        };
    }

    public static string DemoDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cefiro", "demo-interfaz");

    public static async Task<CefiroSession> CreateAsync(bool demo, string? pipeName)
    {
        if (demo)
        {
            var options = new RuntimeOptions { DemoMode = true, DataDirectory = DemoDataDirectory };
            var runtime = new CefiroRuntime(new DemoHardwareBackend(), new DemoLightingBackend(), options, NullLogger<CefiroRuntime>.Instance);
            var api = new CefiroApi(new InProcessConnection(runtime, runtime));
            var session = new CefiroSession(api, runtime);
            await api.StartAsync();
            await runtime.StartAsync();
            return session;
        }

        var connection = new PipeConnection(pipeName ?? IpcConstants.PipeName);
        var real = new CefiroSession(new CefiroApi(connection), null);
        await real.Api.StartAsync();
        return real;
    }

    public CefiroApi Api { get; }
    public bool IsDemo { get; }

    [ObservableProperty] public partial bool IsConnected { get; private set; }
    [ObservableProperty] public partial bool IsLoaded { get; private set; }
    [ObservableProperty] public partial StatusDto? Status { get; private set; }
    [ObservableProperty] public partial string? ServiceVersion { get; private set; }

    /// <summary>Por qué no hay conexión (p. ej. sin permiso), si se sabe.</summary>
    public string? ConnectionError => (Api.Connection as PipeConnection)?.LastError;

    public CatalogDto? Catalog { get; private set; }
    public float?[] Values { get; private set; } = [];
    public FanSettingsDto? FanSettings { get; private set; }
    public FanFrameDto? FanFrame { get; private set; }
    public LightingStateDto? Lighting { get; private set; }
    public LightingFrameDto? LightingFrame { get; private set; }
    public ProfilesStateDto? Profiles { get; private set; }
    public ServiceSettingsDto? ServiceSettings { get; private set; }

    public event Action? ProfilesChanged;
    public event Action? Loaded;
    public event Action? SensorsUpdated;
    public event Action? FansUpdated;
    public event Action? FanSettingsChanged;
    public event Action? LightingChanged;
    public event Action? LightingFrameUpdated;
    public event Action<AlertDto>? AlertReceived;
    public event Action<CalibrationStatusDto>? CalibrationUpdated;

    public float? Value(string? sensorId) =>
        sensorId is not null && _index.TryGetValue(sensorId, out var i) && i < Values.Length ? Values[i] : null;

    public SensorDto? Sensor(string? id) => id is null ? null : Catalog?.Sensors.FirstOrDefault(s => s.Id == id);

    private static void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
    }

    private void OnConnectionChanged(bool connected)
    {
        IsConnected = connected;
        OnPropertyChanged(nameof(ConnectionError));
        if (connected)
            _ = ReloadAsync();
        else
            IsLoaded = false;
    }

    public async Task ReloadAsync()
    {
        try
        {
            var hello = await Api.HelloAsync("Céfiro (Linux)");
            ServiceVersion = hello.ServiceVersion;

            // El servicio puede estar todavía abriendo el hardware: se reintenta unos segundos.
            CatalogDto? catalog = null;
            for (var attempt = 0; attempt < 40 && catalog is null; attempt++)
            {
                try { catalog = await Api.GetCatalogAsync(); }
                catch (IpcRemoteException) { await Task.Delay(500); }
            }

            if (catalog is null)
                return;

            Catalog = catalog;
            _index = catalog.Sensors.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
            Values = new float?[catalog.Sensors.Count];

            try { FanSettings = await Api.GetFanSettingsAsync(); } catch (IpcRemoteException) { }
            try { Lighting = await Api.CallAsync<LightingStateDto>(Methods.GetLighting, null); } catch (IpcRemoteException) { }
            try { Status = await Api.GetStatusAsync(); } catch (IpcRemoteException) { }
            try { Profiles = await Api.CallAsync<ProfilesStateDto>(Methods.GetProfiles, null); } catch (IpcRemoteException) { }
            try { ServiceSettings = await Api.CallAsync<ServiceSettingsDto>(Methods.GetSettings, null); } catch (IpcRemoteException) { }

            IsLoaded = true;
            Loaded?.Invoke();
            FanSettingsChanged?.Invoke();
            LightingChanged?.Invoke();
            ProfilesChanged?.Invoke();
        }
        catch (Exception)
        {
            // Se reintentará en la próxima reconexión.
        }
    }

    private void OnSensorFrame(SensorFrameDto frame)
    {
        if (Catalog is null)
            return;

        if (frame.CatalogVersion != Catalog.Version)
        {
            // El servicio ha rehecho el catálogo (p. ej. ha detectado la bomba): se recarga.
            _ = ReloadAsync();
            return;
        }

        Values = frame.Values;
        SensorsUpdated?.Invoke();
    }

    public async Task<FanSettingsDto> SaveFanSettingsAsync(FanSettingsDto settings)
    {
        var applied = await Api.SetFanSettingsAsync(settings);
        FanSettings = applied;
        FanSettingsChanged?.Invoke();
        return applied;
    }

    public async Task<FanSettingsDto> ApplyPresetAsync(FanPreset preset, IReadOnlyList<string>? channelIds = null)
    {
        var applied = await Api.ApplyFanPresetAsync(new ApplyPresetRequest(preset, channelIds));
        FanSettings = applied;
        FanSettingsChanged?.Invoke();
        return applied;
    }

    public async Task<LightingStateDto> SaveLightingAsync(LightingSettingsDto settings)
    {
        var state = await Api.CallAsync<LightingStateDto>(Methods.SetLighting, settings);
        Lighting = state;
        LightingChanged?.Invoke();
        return state;
    }

    public async Task<SaveToHardwareResponse> SaveLightingToHardwareAsync()
    {
        var result = await Api.CallAsync<SaveToHardwareResponse>(Methods.SaveLightingToHardware, null);
        await RefreshLightingAsync();
        return result;
    }

    public async Task RefreshLightingAsync()
    {
        Lighting = await Api.CallAsync<LightingStateDto>(Methods.GetLighting, null);
        LightingChanged?.Invoke();
    }

    private void OnProfiles(ProfilesStateDto state)
    {
        var activeChanged = state.ActiveProfileId != Profiles?.ActiveProfileId || state.ActivatedBy != Profiles?.ActivatedBy;
        Profiles = state;
        ProfilesChanged?.Invoke();

        if (activeChanged)
            _ = ReloadSettingsAsync();
    }

    private async Task ReloadSettingsAsync()
    {
        try
        {
            FanSettings = await Api.GetFanSettingsAsync();
            FanSettingsChanged?.Invoke();
            await RefreshLightingAsync();
        }
        catch (Exception ex) when (ex is IpcRemoteException or InvalidOperationException or IOException or OperationCanceledException)
        {
            // Se recargará en la próxima reconexión.
        }
    }

    private ProfilesStateDto Apply(ProfilesStateDto state)
    {
        OnProfiles(state);
        return state;
    }

    public async Task<ProfilesStateDto> SaveProfileAsync(ProfileDto profile, bool captureCurrent) =>
        Apply(await Api.CallAsync<ProfilesStateDto>(Methods.SaveProfile, new SaveProfileRequest(profile, captureCurrent)));

    public async Task<ProfilesStateDto> DeleteProfileAsync(string id) =>
        Apply(await Api.CallAsync<ProfilesStateDto>(Methods.DeleteProfile, new ProfileIdRequest(id)));

    public async Task<ProfilesStateDto> ActivateProfileAsync(string id) =>
        Apply(await Api.CallAsync<ProfilesStateDto>(Methods.ActivateProfile, new ProfileIdRequest(id)));

    public async Task<ServiceSettingsDto> SaveServiceSettingsAsync(ServiceSettingsDto settings)
    {
        ServiceSettings = await Api.CallAsync<ServiceSettingsDto>(Methods.SetSettings, settings);
        return ServiceSettings;
    }

    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync();
        if (_demoRuntime is not null)
            await _demoRuntime.DisposeAsync();
    }
}
