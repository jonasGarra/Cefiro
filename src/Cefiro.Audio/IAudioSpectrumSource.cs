namespace Cefiro.Audio;

/// <summary>Escucha lo que suena por la salida de audio predeterminada y emite el espectro a ritmo fijo.</summary>
public interface IAudioSpectrumSource : IDisposable
{
    /// <summary>Bandas (16, de 0 a 1) y nivel global. Se lanza en un hilo de audio.</summary>
    event Action<float[], float>? SpectrumReady;

    event Action<string>? Error;

    bool IsRunning { get; }

    /// <summary>Datos de diagnóstico de la captura.</summary>
    string Diagnostics { get; }

    void Start();

    void Stop();
}

/// <summary>La captura adecuada para cada sistema.</summary>
public static class AudioSpectrumSources
{
    /// <summary>Windows: WASAPI loopback. Linux: monitor de la salida predeterminada de PipeWire/PulseAudio.</summary>
    public static IAudioSpectrumSource Create(int framesPerSecond = 30) =>
        OperatingSystem.IsWindows()
            ? new AudioSpectrumCapture(framesPerSecond)
            : new PulseAudioSpectrumCapture(framesPerSecond);

    /// <summary>Nombre de la salida que se escucha (para mostrarlo en la interfaz).</summary>
    public static string? DefaultOutputName() =>
        OperatingSystem.IsWindows() ? AudioSpectrumCapture.DefaultOutputName() : PulseAudioSpectrumCapture.DefaultOutputName();
}
