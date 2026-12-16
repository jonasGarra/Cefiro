using Cefiro.Audio;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Ipc.Contracts;

namespace Cefiro.Desktop.Services;

/// <summary>
/// Efecto Música: el servicio corre como root y no oye el sonido de tu sesión, así que lo escucha la
/// interfaz (monitor de la salida de PipeWire/PulseAudio) y le envía el espectro, solo mientras haya
/// algún efecto Música activo.
/// </summary>
public sealed class AudioBridge : IDisposable
{
    private readonly CefiroSession _session;
    private IAudioSpectrumSource? _capture;

    public AudioBridge(CefiroSession session)
    {
        _session = session;
        session.LightingChanged += Update;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CefiroSession.IsConnected))
                Update();
        };
        Update();
    }

    private void Update()
    {
        var settings = _session.Lighting?.Settings;
        var wanted = _session.IsConnected && settings is { Enabled: true }
                     && (settings.SyncAll ? settings.SyncEffect.Kind == EffectKind.Music : settings.Layers.Any(l => l.Effect.Kind == EffectKind.Music));

        if (wanted && _capture is null)
        {
            var capture = AudioSpectrumSources.Create(30);
            capture.SpectrumReady += (bands, level) =>
            {
                if (_session.IsConnected)
                    _ = Send(new AudioSpectrumDto(bands, level));
            };
            capture.Start();
            _capture = capture;
        }
        else if (!wanted && _capture is not null)
        {
            _capture.Dispose();
            _capture = null;
        }
    }

    private async Task Send(AudioSpectrumDto spectrum)
    {
        try
        {
            await _session.Api.CallAsync(Methods.AudioSpectrum, spectrum);
        }
        catch
        {
            // Se ha perdido la conexión: el siguiente espectro lo reintentará.
        }
    }

    public void Dispose()
    {
        _session.LightingChanged -= Update;
        _capture?.Dispose();
        _capture = null;
    }
}
