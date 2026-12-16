using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cefiro.Ipc;
using Cefiro.Ipc.Contracts;
using Microsoft.Extensions.Logging;

namespace Cefiro.Core.Lighting;

/// <summary>De dónde viene un cambio de configuración (decide si se guarda en la memoria de los dispositivos).</summary>
public enum LightingChange
{
    /// <summary>La configuración guardada al arrancar el servicio: no se escribe nada en los dispositivos.</summary>
    Startup,

    /// <summary>Un cambio tuyo (interfaz, consola o perfil elegido a mano): con «Guardar en la placa» se escribe en su memoria.</summary>
    User,

    /// <summary>Un cambio pasajero (perfil automático al abrir un programa y su vuelta atrás): se ve, pero no se guarda.</summary>
    Temporary,
}

/// <summary>
/// Motor de iluminación. Bucle propio (asíncrono) que:
///  - mantiene la conexión con el backend (OpenRGB) y se reconecta solo;
///  - ajusta el tamaño de los cabezales ARGB;
///  - pinta los efectos y solo envía lo que cambia (los efectos estáticos no gastan CPU);
///  - respeta un máximo de fotogramas por dispositivo y no satura los lentos (RAM);
///  - con «Guardar en la placa», usa los modos propios de cada dispositivo y escribe en su memoria cada
///    cambio tuyo, para que se vea igual en la BIOS, al arrancar y en cualquier sistema (ver <see cref="HardwareLightingPlanner"/>).
/// Todo acceso al backend ocurre en este bucle.
/// </summary>
public sealed class LightingEngine : IAsyncDisposable
{
    private const double ReconnectSeconds = 5;
    private const double KeepAliveSeconds = 10;
    private const double PreviewInterval = 0.1;

    private readonly ILightingBackend _backend;
    private readonly ILogger _logger;
    private readonly Func<string, float?> _readSensor;
    private readonly Func<string?> _defaultTemperatureSensor;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConcurrentQueue<Func<CancellationToken, Task>> _actions = new();
    private readonly Dictionary<string, DeviceState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double Value, double Time)> _smoothedTemperatures = new(StringComparer.Ordinal);

    private volatile LightingSettingsDto _settings = new();
    private volatile IReadOnlyList<LightDevice> _devices = [];
    private volatile bool _devicesDirty = true;
    private volatile bool _settingsDirty = true;
    private volatile string? _lastError;
    private volatile bool _nightActive;
    private volatile AudioSpectrumDto? _audio;
    private double _audioTime = -100;
    private (IdentifyRequest Request, double Until)? _identify;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private DateTime _lastConnectError = DateTime.MinValue;

    // Guardar en la placa
    private readonly ConcurrentQueue<TaskCompletionSource<IReadOnlyList<HardwareSaveResultDto>>> _saveWaiters = new();
    private volatile LightingSettingsDto? _persistedSettings;
    private volatile IReadOnlyList<HardwareSaveResultDto> _hardwareResults = [];
    private volatile bool _startupPhase = true;
    private long _saveDueMs = long.MaxValue;

    /// <summary>Despierta el bucle en cuanto hay un cambio (si no, con efectos fijos dormiría hasta 1 s).</summary>
    private readonly SemaphoreSlim _wake = new(0, 1);

    public LightingEngine(ILightingBackend backend, ILogger logger, Func<string, float?> readSensor, Func<string?> defaultTemperatureSensor)
    {
        _backend = backend;
        _logger = logger;
        _readSensor = readSensor;
        _defaultTemperatureSensor = defaultTemperatureSensor;
        _backend.DevicesChanged += (_, _) => _devicesDirty = true;
    }

    /// <summary>Vista previa de los colores para la interfaz (~10 por segundo, solo si hay alguien escuchando).</summary>
    public event Action<LightingFrameDto>? Frame;

    public bool PreviewEnabled { get; set; }
    public bool Connected => _backend.IsConnected;
    public LightingSettingsDto Settings => _settings;
    public IReadOnlyList<LightDevice> Devices => _devices;

    /// <summary>Tras cambiar el tamaño de una zona (para que el núcleo lo guarde).</summary>
    public event Action<ZoneSizeDto>? ZoneResized;

    /// <summary>Se ha escrito una configuración en la memoria de los dispositivos (para que el núcleo la recuerde).</summary>
    public event Action<LightingSettingsDto, IReadOnlyList<HardwareSaveResultDto>>? HardwareSaved;

    /// <summary>Espera desde tu último cambio hasta escribir en la memoria (para no gastar la memoria flash con cada clic).</summary>
    public TimeSpan SaveDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Último guardado en cada dispositivo.</summary>
    public IReadOnlyList<HardwareSaveResultDto> HardwareResults => _hardwareResults;

    /// <summary>¿Hay un cambio esperando a escribirse en la memoria?</summary>
    public bool SavePending => Interlocked.Read(ref _saveDueMs) != long.MaxValue;

    /// <summary>
    /// Lo último que este sistema escribió en la memoria de los dispositivos (se carga al arrancar). Sirve para
    /// no volver a escribirlo y para devolver los dispositivos a ello al cerrar Céfiro.
    /// </summary>
    public void SetPersistedSettings(LightingSettingsDto? settings, IReadOnlyList<HardwareSaveResultDto>? results = null)
    {
        _persistedSettings = settings;
        if (results is not null)
            _hardwareResults = results;
    }

    public void Start()
    {
        if (_loop is not null)
            return;

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public void Configure(LightingSettingsDto settings, LightingChange change = LightingChange.User)
    {
        _settings = settings;
        _settingsDirty = true;

        if (change != LightingChange.Startup)
        {
            _startupPhase = false;
        }
        else if (settings.SaveToHardware && (_persistedSettings is not { } persisted || !SameLook(settings, persisted)))
        {
            // Lo último que se configuró aquí no llegó a guardarse (o nunca se ha guardado): se guarda ahora.
            _startupPhase = false;
            ScheduleSave();
        }

        if (change == LightingChange.User && settings.SaveToHardware)
            ScheduleSave();

        Wake();
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Ya estaba despierto.
        }
        catch (ObjectDisposedException)
        {
            // Motor cerrado.
        }
    }

    private void Enqueue(Func<CancellationToken, Task> action)
    {
        _actions.Enqueue(action);
        Wake();
    }

    /// <summary>
    /// Escribe ya en la memoria de cada dispositivo lo que se ve ahora (aunque «Guardar en la placa» esté
    /// apagado) y devuelve el resultado de cada uno.
    /// </summary>
    public Task<IReadOnlyList<HardwareSaveResultDto>> SaveToHardwareNowAsync()
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<HardwareSaveResultDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _saveWaiters.Enqueue(tcs);
        Enqueue(async ct =>
        {
            Interlocked.Exchange(ref _saveDueMs, long.MaxValue);
            await SaveAllAsync(_settings, ct).ConfigureAwait(false);
        });
        return tcs.Task;
    }

    private void ScheduleSave() =>
        Interlocked.Exchange(ref _saveDueMs, _clock.ElapsedMilliseconds + (long)SaveDelay.TotalMilliseconds);

    /// <summary>¿Las dos configuraciones se ven igual en los dispositivos? (sin contar favoritos, tamaños ni modo noche)</summary>
    internal static bool SameLook(LightingSettingsDto a, LightingSettingsDto b)
    {
        static string Key(LightingSettingsDto s) => JsonSerializer.Serialize(
            s with { Favorites = [], ZoneSizes = [], Night = new NightModeDto(), Fps = 30 }, CefiroJson.Options);
        return Key(a) == Key(b);
    }

    public void PushAudio(AudioSpectrumDto spectrum)
    {
        _audio = spectrum;
        Volatile.Write(ref _audioTime, _clock.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// Vuelve a detectar los dispositivos y reenvía todo (tras suspensión/hibernación o a petición).
    /// Si el servidor no responde a la redetección, al menos se rehace la lista y se reenvía el estado.
    /// </summary>
    public void RequestRescan(string reason) =>
        Enqueue(async ct =>
        {
            _logger.LogInformation("Volviendo a detectar los dispositivos RGB ({Reason})", reason);
            try
            {
                await _backend.RescanAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("El servidor RGB no ha podido redetectar: {Message}", ex.Message);
            }

            _devicesDirty = true;
        });

    public void Identify(IdentifyRequest request) =>
        Enqueue(_ =>
        {
            _identify = (request, _clock.Elapsed.TotalSeconds + Math.Clamp(request.DurationMs, 500, 15000) / 1000.0);
            return Task.CompletedTask;
        });

    /// <summary>Cambia el número de LEDs de una zona y espera a que se aplique.</summary>
    public Task ResizeZoneAsync(ResizeZoneRequest request)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(async ct =>
        {
            try
            {
                var device = _devices.FirstOrDefault(d => d.Key == request.DeviceKey)
                             ?? throw new ArgumentException("El dispositivo no está conectado.");
                var zone = device.Zones.FirstOrDefault(z => z.Index == request.ZoneIndex)
                           ?? throw new ArgumentException("La zona no existe.");
                if (!zone.Resizable)
                    throw new ArgumentException("Esta zona tiene un número fijo de LEDs.");

                var count = Math.Clamp(request.LedCount, zone.MinLeds, zone.MaxLeds);
                await _backend.ResizeZoneAsync(device, zone.Index, count, ct).ConfigureAwait(false);
                ZoneResized?.Invoke(new ZoneSizeDto(device.Key, zone.Index, count));

                // Se relee la lista antes de responder, para que quien pregunta vea ya el tamaño nuevo.
                await RefreshDevicesAsync(ct).ConfigureAwait(false);
                done.TrySetResult();
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task;
    }

    public LightingStateDto GetState() => new(
        _backend.IsConnected,
        _backend.ServerName,
        _backend.ProtocolVersion,
        _devices.Select(ToDto).ToList(),
        _settings,
        _nightActive,
        _lastError,
        HardwareStatus());

    public static LightingDeviceDto ToDto(LightDevice d) => new(
        d.Key, d.Name, d.Vendor, d.Kind, d.Location, d.LedCount,
        d.Zones.Select(z => new LightingZoneDto(z.Index, z.Name, z.Type, z.LedCount, z.MinLeds, z.MaxLeds, z.Resizable, z.StartLed)).ToList(),
        d.NativeModes,
        d.LedNames,
        d.CanSaveToHardware);

    private IReadOnlyList<HardwareSaveResultDto> HardwareStatus()
    {
        if (!SavePending)
            return _hardwareResults;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return _devices
            .Where(d => d.CanSaveToHardware)
            .Select(d => new HardwareSaveResultDto(d.Key, d.Name, HardwareSaveStatus.Pending, null,
                "Esperando a que termines de hacer cambios para guardarlos…", true, null, now))
            .ToList();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        double nextConnect = 0;
        double lastPreview = 0;
        double lastNightCheck = -10;

        while (!cancellationToken.IsCancellationRequested)
        {
            var now = _clock.Elapsed.TotalSeconds;
            try
            {
                if (!_backend.IsConnected)
                {
                    if (now >= nextConnect)
                    {
                        nextConnect = now + ReconnectSeconds;
                        await TryConnectAsync(cancellationToken).ConfigureAwait(false);
                    }

                    if (!_backend.IsConnected)
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                while (_actions.TryDequeue(out var action))
                    await action(cancellationToken).ConfigureAwait(false);

                if (_devicesDirty)
                    await RefreshDevicesAsync(cancellationToken).ConfigureAwait(false);

                // Guardar en la memoria de los dispositivos cuando hayas dejado de tocar.
                var due = Interlocked.Read(ref _saveDueMs);
                if (_clock.ElapsedMilliseconds >= due && Interlocked.CompareExchange(ref _saveDueMs, long.MaxValue, due) == due)
                    await SaveAllAsync(_settings, cancellationToken).ConfigureAwait(false);

                if (now - lastNightCheck >= 1)
                {
                    lastNightCheck = now;
                    var night = LightingValidator.IsNightActive(_settings.Night, DateTime.Now.TimeOfDay);
                    if (night != _nightActive)
                    {
                        _nightActive = night;
                        _settingsDirty = true;
                        _startupPhase = false; // el modo noche cambia lo que se ve: hay que tocar los dispositivos
                        _logger.LogInformation("Modo noche {State}", night ? "activado" : "desactivado");
                    }
                }

                var delay = await RenderAndSendAsync(now, cancellationToken).ConfigureAwait(false);

                if (PreviewEnabled && now - lastPreview >= PreviewInterval)
                {
                    lastPreview = now;
                    PublishPreview();
                }

                var dueMs = Interlocked.Read(ref _saveDueMs);
                if (dueMs != long.MaxValue)
                    delay = Math.Min(delay, Math.Max(0.01, (dueMs - _clock.ElapsedMilliseconds) / 1000.0));
                await _wake.WaitAsync(TimeSpan.FromSeconds(delay), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _logger.LogWarning(ex, "Error en el motor de iluminación; se reintenta");
                _devicesDirty = true;
                try { await Task.Delay(2000, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task TryConnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _backend.ConnectAsync(cancellationToken).ConfigureAwait(false);
            _lastError = null;
            _devicesDirty = true;
            _logger.LogInformation("Conectado con {Server} (protocolo {Protocol})", _backend.ServerName ?? "el servidor RGB", _backend.ProtocolVersion);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _lastError = "No se puede conectar con OpenRGB: ¿está en marcha su servicio?";
            if (DateTime.UtcNow - _lastConnectError > TimeSpan.FromMinutes(1))
            {
                _lastConnectError = DateTime.UtcNow;
                _logger.LogWarning("No se puede conectar con el servidor RGB: {Message}", ex.Message);
            }
        }
    }

    private async Task RefreshDevicesAsync(CancellationToken cancellationToken)
    {
        _devicesDirty = false;
        var devices = await _backend.GetDevicesAsync(cancellationToken).ConfigureAwait(false);

        // Cabezales ARGB: se ajustan al número de LEDs guardado (o a un valor inicial si están a 0).
        var resized = false;
        var sizes = _settings.ZoneSizes;
        foreach (var device in devices)
        {
            foreach (var zone in device.Zones.Where(z => z.Resizable))
            {
                var wanted = sizes.FirstOrDefault(s => s.DeviceKey == device.Key && s.ZoneIndex == zone.Index)?.LedCount
                             ?? (zone.LedCount == 0 ? DefaultResizableZoneSize(zone) : zone.LedCount);
                wanted = Math.Clamp(wanted, zone.MinLeds, zone.MaxLeds);
                if (wanted != zone.LedCount)
                {
                    _logger.LogInformation("{Device} · {Zone}: {Old} → {New} LEDs", device.Name, zone.Name, zone.LedCount, wanted);
                    await _backend.ResizeZoneAsync(device, zone.Index, wanted, cancellationToken).ConfigureAwait(false);
                    resized = true;
                }
            }
        }

        if (resized)
            devices = await _backend.GetDevicesAsync(cancellationToken).ConfigureAwait(false);

        // Se conserva el estado de los que siguen; los nuevos empiezan sin modo aplicado.
        var keys = devices.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _states.Keys.Where(k => !keys.Contains(k)).ToList())
            _states.Remove(gone);
        foreach (var d in devices)
        {
            if (!_states.TryGetValue(d.Key, out var st))
                continue;

            if (st.LedCount != d.LedCount)
            {
                _states.Remove(d.Key);
                continue;
            }

            // Tras una redetección (o un reinicio de OpenRGB) el dispositivo puede haber vuelto a su modo
            // por defecto: se vuelve a aplicar el modo y se reenvían los colores.
            st.Direct = false;
            st.NativeSignature = null;
            st.HardwareSignature = null;
            st.LastSent = null;
            st.RetryAfter = 0;
        }

        _devices = devices;
        _settingsDirty = true;
        _logger.LogInformation("Dispositivos RGB: {List}", string.Join(", ", devices.Select(d => $"{d.Name} ({d.LedCount} LEDs)")));
    }

    private static int DefaultResizableZoneSize(LightZone zone) =>
        Math.Clamp(LightingEngineDefaults.ResizableZoneLeds, zone.MinLeds, zone.MaxLeds);

    private async Task<double> RenderAndSendAsync(double now, CancellationToken cancellationToken)
    {
        var settings = _settings;
        var forceResend = _settingsDirty;
        _settingsDirty = false;

        var nightFactor = 1.0;
        var nightOff = false;
        if (_nightActive)
        {
            nightOff = settings.Night.Action == NightAction.TurnOff;
            nightFactor = nightOff ? 0 : settings.Night.DimBrightness / 100.0;
        }

        var identify = _identify;
        if (identify is { } id && now > id.Until)
        {
            _identify = identify = null;
            forceResend = true;
        }

        var anyAnimated = identify is not null;
        var anySlow = false;
        var fps = Math.Clamp(settings.Fps, 5, 60);

        if (!_startupPhase)
        {
            foreach (var st in _states.Values)
                st.Untouched = false;
        }

        foreach (var device in _devices)
        {
            var plan = Plan(device, settings);
            if (plan.Count == 0)
                continue; // dispositivo sin efecto asignado: no se toca

            var state = State(device);
            if (now < state.RetryAfter)
                continue;

            try
            {
                anyAnimated |= await RenderDeviceAsync(device, state, plan, settings, identify, now, nightOff, nightFactor, fps, forceResend, cancellationToken).ConfigureAwait(false);
                anySlow |= plan.Any(l => l.Effect.Kind == EffectKind.Temperature);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Un dispositivo que falla no debe bloquear a los demás: se reintenta en unos segundos.
                state.Direct = false;
                state.NativeSignature = null;
                state.HardwareSignature = null;
                state.RetryAfter = now + 5;
                if (now - state.LastErrorLog > 60)
                {
                    state.LastErrorLog = now;
                    _logger.LogWarning(ex, "Error enviando la iluminación a {Device}", device.Name);
                }
            }
        }

        if (anyAnimated)
            return 1.0 / fps;
        return anySlow ? 0.5 : 1.0;
    }

    /// <summary>Pinta y envía un dispositivo. Devuelve true si su efecto es animado.</summary>
    private async Task<bool> RenderDeviceAsync(
        LightDevice device, DeviceState state, List<PlannedLayer> plan, LightingSettingsDto settings,
        (IdentifyRequest Request, double Until)? identify, double now, bool nightOff, double nightFactor, int fps,
        bool forceResend, CancellationToken cancellationToken)
    {
        var identifying = identify?.Request.DeviceKey == device.Key;

        // Guardar en la placa: lo que el dispositivo sabe hacer solo, lo hace él (exactamente como se verá sin Céfiro).
        if (settings.SaveToHardware && !identifying)
        {
            var hardware = PlanFor(device, state, settings, nightOff ? 0 : nightFactor);
            if (hardware is { Exact: true })
            {
                // Al arrancar no se pisa lo que el dispositivo tiene guardado (puede venir de otro sistema).
                if (!state.Untouched && state.HardwareSignature != hardware.Signature)
                {
                    await _backend.ApplyHardwareModeAsync(device, hardware, save: false, cancellationToken).ConfigureAwait(false);
                    state.HardwareSignature = hardware.Signature;
                    state.Direct = false;
                    state.NativeSignature = null;
                }

                state.LastSent = null;
                if (!PreviewEnabled)
                    return false;

                // Vista previa para la interfaz: el efecto pintado por software, sin enviarlo.
                FillBuffer(device, state, plan, settings, now, nightOff, nightFactor, identify: null);
                return plan.Any(l => EffectRenderer.IsAnimated(l.Effect.Kind));
            }
        }

        state.HardwareSignature = null;

        // Efecto propio del dispositivo (sin modo noche "apagar" ni identificación en curso).
        if (plan is [{ Whole: true, Effect.Kind: EffectKind.DeviceMode } nativeLayer]
            && !nightOff
            && identify?.Request.DeviceKey != device.Key)
        {
            var effect = nativeLayer.Effect;
            var mode = ResolveNativeMode(device, effect.NativeMode);
            if (mode is not null)
            {
                var signature = $"{mode}|{string.Join(",", effect.Colors)}|{effect.Speed * settings.SpeedMultiplier}|{effect.Brightness}|{settings.Brightness}|{nightFactor}";
                if (state.NativeSignature != signature)
                {
                    var colors = effect.Colors.Select(h => Rgb.FromHex(h, Rgb.White)).ToList();
                    await _backend.SetNativeModeAsync(device, mode, colors,
                        SpeedToUnit(effect.Speed * settings.SpeedMultiplier),
                        effect.Brightness / 100.0 * settings.Brightness / 100.0 * nightFactor,
                        cancellationToken).ConfigureAwait(false);
                    state.NativeSignature = signature;
                    state.Direct = false;
                    state.LastSent = null;
                }

                return false;
            }

            // Este dispositivo no tiene un modo parecido: se imita por software.
            plan = [nativeLayer with { Effect = effect with { Kind = SoftwareEquivalent(effect.NativeMode) } }];
        }

        if (!state.Direct)
        {
            await _backend.SetDirectModeAsync(device, cancellationToken).ConfigureAwait(false);
            state.Direct = true;
            state.NativeSignature = null;
            state.LastSent = null;
        }

        var animated = identifying || plan.Any(l => EffectRenderer.IsAnimated(l.Effect.Kind));

        var deviceFps = Math.Min(fps, device.MaxFps);
        if (animated && now < state.NextFrame && !forceResend)
            return animated;
        state.NextFrame = now + 1.0 / deviceFps;

        FillBuffer(device, state, plan, settings, now, nightOff, nightFactor, identify);
        var buffer = state.Buffer;

        var changed = state.LastSent is null || !buffer.AsSpan().SequenceEqual(state.LastSent);
        if ((changed || forceResend || now - state.LastSendTime > KeepAliveSeconds) && _backend.PendingUpdates(device) < 2)
        {
            var copy = buffer.ToArray();
            await _backend.SendColorsAsync(device, copy, cancellationToken).ConfigureAwait(false);
            state.LastSent = copy;
            state.LastSendTime = now;
        }

        return animated;
    }

    /// <summary>Pinta el efecto en el búfer del dispositivo. Los LEDs que ninguna capa cubre quedan apagados.</summary>
    private void FillBuffer(LightDevice device, DeviceState state, List<PlannedLayer> plan, LightingSettingsDto settings,
        double now, bool nightOff, double nightFactor, (IdentifyRequest Request, double Until)? identify)
    {
        var buffer = state.Buffer;
        Array.Clear(buffer);
        foreach (var layer in plan)
            RenderLayer(device, layer, buffer, settings, now, nightOff ? 0 : nightFactor);

        if (identify is { } ident && ident.Request.DeviceKey == device.Key)
            Overlay(device, ident.Request, buffer, now);
    }

    /// <summary>Plan de hardware del dispositivo (se reutiliza mientras no cambien la configuración ni el modo noche).</summary>
    private static HardwarePlan? PlanFor(LightDevice device, DeviceState state, LightingSettingsDto settings, double nightFactor)
    {
        if (!ReferenceEquals(state.PlanSettings, settings) || !ReferenceEquals(state.PlanDevice, device) || state.PlanNight != nightFactor)
        {
            state.Plan = HardwareLightingPlanner.Plan(device, settings, nightFactor);
            state.PlanSettings = settings;
            state.PlanDevice = device;
            state.PlanNight = nightFactor;
        }

        return state.Plan;
    }

    /// <summary>
    /// Escribe la configuración en la memoria de cada dispositivo que pueda guardarla. Lo que se guarda va sin
    /// modo noche. Al terminar, el bucle vuelve a poner lo que toca ahora (modo noche o efecto por software).
    /// </summary>
    private async Task<IReadOnlyList<HardwareSaveResultDto>> SaveAllAsync(LightingSettingsDto settings, CancellationToken cancellationToken)
    {
        var results = new List<HardwareSaveResultDto>();
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var anySaved = false;

        foreach (var device in _devices)
        {
            if (!device.CanSaveToHardware)
            {
                results.Add(new HardwareSaveResultDto(device.Key, device.Name, HardwareSaveStatus.NotSupported, null,
                    "No tiene memoria para guardar efectos.", false, null, stamp));
                continue;
            }

            var hardware = HardwareLightingPlanner.Plan(device, settings);
            if (hardware is null)
            {
                results.Add(new HardwareSaveResultDto(device.Key, device.Name, HardwareSaveStatus.NothingToSave, null,
                    "No tiene ningún efecto asignado: no se toca.", false, null, stamp));
                continue;
            }

            var state = State(device);
            try
            {
                var outcome = await _backend.ApplyHardwareModeAsync(device, hardware, save: true, cancellationToken).ConfigureAwait(false);
                state.HardwareSignature = hardware.Signature;
                state.Direct = false;
                state.NativeSignature = null;
                state.LastSent = null;
                state.Untouched = false;

                var status = outcome switch
                {
                    HardwareApplyOutcome.Saved => HardwareSaveStatus.Saved,
                    HardwareApplyOutcome.SavedAutomatically => HardwareSaveStatus.SavedAutomatically,
                    _ => HardwareSaveStatus.NotSupported,
                };
                anySaved |= status is HardwareSaveStatus.Saved or HardwareSaveStatus.SavedAutomatically;
                results.Add(new HardwareSaveResultDto(device.Key, device.Name, status, hardware.Mode, hardware.Description, hardware.Exact, null, stamp));
                _logger.LogInformation("Guardado en la memoria de {Device}: {What} (modo «{Mode}»)", device.Name, hardware.Description, hardware.Mode);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                state.Direct = false;
                state.HardwareSignature = null;
                results.Add(new HardwareSaveResultDto(device.Key, device.Name, HardwareSaveStatus.Failed, hardware.Mode, hardware.Description,
                    hardware.Exact, ex.Message, stamp));
                _logger.LogWarning(ex, "No se pudo guardar la iluminación en la memoria de {Device}", device.Name);
            }
        }

        _hardwareResults = results;
        if (anySaved)
        {
            _persistedSettings = settings;
            try { HardwareSaved?.Invoke(settings, results); }
            catch (Exception ex) { _logger.LogWarning(ex, "Error recordando lo guardado en la placa"); }
        }

        _settingsDirty = true;
        while (_saveWaiters.TryDequeue(out var waiter))
            waiter.TrySetResult(results);

        return results;
    }

    /// <summary>
    /// Al cerrar Céfiro: si hay un cambio sin guardar, se guarda; y los dispositivos que estaba animando
    /// Céfiro vuelven a lo guardado en su memoria, para que lo sigan haciendo solos (reinicio, BIOS, otro sistema).
    /// </summary>
    private async Task HandBackAsync()
    {
        if (!_backend.IsConnected)
            return;

        var settings = _settings;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            if (SavePending)
            {
                Interlocked.Exchange(ref _saveDueMs, long.MaxValue);
                await SaveAllAsync(settings, timeout.Token).ConfigureAwait(false);
                return;
            }

            if (!settings.SaveToHardware || _persistedSettings is not { } persisted)
                return;

            var handedBack = 0;
            foreach (var device in _devices)
            {
                if (!_states.TryGetValue(device.Key, out var state) || state.Untouched)
                    continue;

                var hardware = HardwareLightingPlanner.Plan(device, persisted);
                if (hardware is null || state.HardwareSignature == hardware.Signature)
                    continue;

                await _backend.ApplyHardwareModeAsync(device, hardware, save: false, timeout.Token).ConfigureAwait(false);
                handedBack++;
            }

            if (handedBack > 0)
                _logger.LogInformation("Al cerrar, {Count} dispositivos vuelven a lo guardado en su memoria", handedBack);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudieron devolver las luces a lo guardado en la placa al cerrar");
        }
        finally
        {
            while (_saveWaiters.TryDequeue(out var waiter))
                waiter.TrySetCanceled();
        }
    }

    /// <summary>Busca el modo propio pedido: nombre exacto, o uno que lo contenga ("Rainbow" → "Rainbow wave").</summary>
    public static string? ResolveNativeMode(LightDevice device, string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested))
            return device.NativeModes.FirstOrDefault();

        return device.NativeModes.FirstOrDefault(m => m.Equals(requested, StringComparison.OrdinalIgnoreCase))
               ?? device.NativeModes.FirstOrDefault(m => m.Contains(requested, StringComparison.OrdinalIgnoreCase))
               ?? device.NativeModes.FirstOrDefault(m => requested.Contains(m, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Efecto por software parecido a un modo propio que el dispositivo no tiene.</summary>
    public static EffectKind SoftwareEquivalent(string? nativeMode)
    {
        var m = nativeMode?.ToLowerInvariant() ?? "";
        if (m.Contains("rainbow") || m.Contains("spectrum")) return EffectKind.Rainbow;
        if (m.Contains("breath") || m.Contains("pulse")) return EffectKind.Breathing;
        if (m.Contains("wave") || m.Contains("visor") || m.Contains("marquee")) return EffectKind.Wave;
        if (m.Contains("shift") || m.Contains("cycle")) return EffectKind.ColorCycle;
        if (m.Contains("meteor") || m.Contains("comet") || m.Contains("rain")) return EffectKind.Comet;
        return EffectKind.Static;
    }

    private readonly record struct PlannedLayer(bool Whole, int? Zone, int? Led, EffectDto Effect);

    private static List<PlannedLayer> Plan(LightDevice device, LightingSettingsDto settings)
    {
        if (!settings.Enabled)
            return [new PlannedLayer(true, null, null, new EffectDto { Kind = EffectKind.Off })];

        if (settings.SyncAll)
            return [new PlannedLayer(true, null, null, settings.SyncEffect)];

        return settings.Layers
            .Where(l => l.Target.DeviceKey == device.Key)
            .Select(l => new PlannedLayer(l.Target.ZoneIndex is null && l.Target.LedIndex is null, l.Target.ZoneIndex, l.Target.LedIndex, l.Effect))
            .ToList();
    }

    private void RenderLayer(LightDevice device, PlannedLayer layer, Rgb[] buffer, LightingSettingsDto settings, double now, double nightFactor)
    {
        var ctx = Context(layer.Effect, settings, now);
        var brightness = layer.Effect.Brightness / 100.0 * settings.Brightness / 100.0 * nightFactor;

        void Paint(int start, int count)
        {
            if (count <= 0 || start < 0 || start + count > buffer.Length)
                return;

            var span = buffer.AsSpan(start, count);
            EffectRenderer.Render(layer.Effect.Kind == EffectKind.DeviceMode ? SoftwareEquivalent(layer.Effect.NativeMode) : layer.Effect.Kind, span, ctx);
            if (brightness < 0.999)
            {
                for (var i = 0; i < span.Length; i++)
                    span[i] = span[i].Scale(brightness);
            }
        }

        if (layer.Led is { } led)
        {
            Paint(led, 1);
        }
        else if (layer.Zone is { } zoneIndex)
        {
            if (device.Zones.FirstOrDefault(z => z.Index == zoneIndex) is { } zone)
                Paint(zone.StartLed, zone.LedCount);
        }
        else if (device.Zones.Count > 0)
        {
            foreach (var zone in device.Zones)
                Paint(zone.StartLed, zone.LedCount);
        }
        else
        {
            Paint(0, buffer.Length);
        }
    }

    private EffectContext Context(EffectDto effect, LightingSettingsDto settings, double now)
    {
        var colors = effect.Colors.Select(h => Rgb.FromHex(h, Rgb.White)).ToList();

        double? temperature01 = null;
        if (effect.Kind == EffectKind.Temperature)
        {
            var sensor = effect.SensorId ?? _defaultTemperatureSensor();
            if (sensor is not null && _readSensor(sensor) is { } raw)
            {
                // Suavizado (~2 s) para que el color no tiemble con cada lectura.
                var smoothed = raw;
                if (_smoothedTemperatures.TryGetValue(sensor, out var prev))
                {
                    var alpha = Math.Clamp((now - prev.Time) / 2.0, 0, 1);
                    smoothed = (float)(prev.Value + (raw - prev.Value) * alpha);
                }

                _smoothedTemperatures[sensor] = (smoothed, now);
                temperature01 = Math.Clamp((smoothed - effect.MinTemperature) / Math.Max(1, effect.MaxTemperature - effect.MinTemperature), 0, 1);
            }
        }

        float[]? bands = null;
        float level = 0;
        if (effect.Kind == EffectKind.Music && now - Volatile.Read(ref _audioTime) < 0.5 && _audio is { } audio)
        {
            bands = audio.Bands;
            level = audio.Level;
        }

        return new EffectContext(now, effect.Speed * settings.SpeedMultiplier, colors, effect.Reverse, temperature01, bands, level, effect.Sensitivity);
    }

    private static void Overlay(LightDevice device, IdentifyRequest request, Rgb[] buffer, double now)
    {
        var on = (int)(now * 4) % 2 == 0;
        var color = on ? Rgb.White : Rgb.Black;

        if (request.LedIndex is { } led && led >= 0 && led < buffer.Length)
        {
            buffer[led] = color;
            return;
        }

        var (start, count) = request.ZoneIndex is { } z && device.Zones.FirstOrDefault(x => x.Index == z) is { } zone
            ? (zone.StartLed, zone.LedCount)
            : (0, buffer.Length);

        buffer.AsSpan(Math.Max(0, start), Math.Max(0, Math.Min(count, buffer.Length - start))).Fill(color);
    }

    /// <summary>Velocidad relativa (0,1-5, 1 = normal) a la escala 0-1 de los modos del dispositivo.</summary>
    public static double SpeedToUnit(double speed) =>
        Math.Clamp(Math.Log2(Math.Max(0.01, speed)) / 4 + 0.5, 0, 1);

    private void PublishPreview()
    {
        var handler = Frame;
        if (handler is null)
            return;

        var devices = new List<DeviceColorsDto>();
        foreach (var device in _devices)
        {
            if (!_states.TryGetValue(device.Key, out var st))
                continue;

            var source = st.LastSent ?? st.Buffer;
            var sb = new StringBuilder(source.Length * 6);
            foreach (var c in source)
                sb.Append(c.R.ToString("X2")).Append(c.G.ToString("X2")).Append(c.B.ToString("X2"));
            devices.Add(new DeviceColorsDto(device.Key, sb.ToString()));
        }

        handler(new LightingFrameDto(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), devices));
    }

    private DeviceState State(LightDevice device)
    {
        if (!_states.TryGetValue(device.Key, out var state))
        {
            _states[device.Key] = state = new DeviceState(device.LedCount)
            {
                // Al arrancar con «Guardar en la placa», lo que el dispositivo ya tiene guardado se respeta.
                Untouched = _startupPhase && _settings.SaveToHardware && _persistedSettings is not null,
            };
        }

        return state;
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            if (_loop is not null)
            {
                try { await _loop.ConfigureAwait(false); }
                catch { /* cierre */ }
            }

            _cts.Dispose();
        }

        // El bucle ya ha parado: se puede usar el backend desde aquí.
        await HandBackAsync().ConfigureAwait(false);
        await _backend.DisposeAsync().ConfigureAwait(false);
        _wake.Dispose();
    }

    private sealed class DeviceState(int ledCount)
    {
        public int LedCount { get; } = ledCount;
        public Rgb[] Buffer { get; } = new Rgb[ledCount];
        public Rgb[]? LastSent { get; set; }
        public double LastSendTime { get; set; } = -100;
        public double NextFrame { get; set; }
        public bool Direct { get; set; }
        public string? NativeSignature { get; set; }
        public double RetryAfter { get; set; }
        public double LastErrorLog { get; set; } = -1000;

        /// <summary>Modo de hardware aplicado ahora mismo (huella del plan), o null si lo anima Céfiro.</summary>
        public string? HardwareSignature { get; set; }

        /// <summary>Al arrancar con «Guardar en la placa»: se deja lo que el dispositivo tiene guardado.</summary>
        public bool Untouched { get; set; }

        public HardwarePlan? Plan { get; set; }
        public LightingSettingsDto? PlanSettings { get; set; }
        public LightDevice? PlanDevice { get; set; }
        public double PlanNight { get; set; } = -1;
    }
}

/// <summary>Valores por defecto ajustables del motor.</summary>
public static class LightingEngineDefaults
{
    /// <summary>
    /// LEDs que se asignan a un cabezal ARGB que está a 0 y nunca se ha configurado. En tu PC las dos
    /// cadenas (caja y líquida) están en paralelo y cada pieza repite 8 LEDs. Se ajusta desde la interfaz.
    /// </summary>
    public static int ResizableZoneLeds { get; set; } = LightingValidator.DefaultResizableZoneLeds;
}
