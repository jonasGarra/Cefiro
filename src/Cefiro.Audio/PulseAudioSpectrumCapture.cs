using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cefiro.Audio;

/// <summary>
/// Linux: escucha el «monitor» de la salida predeterminada de PulseAudio o PipeWire (lo que suena, sin
/// micrófono) con libpulse-simple, y emite el espectro unas 30 veces por segundo. Si el servidor de audio
/// se reinicia o se cambia de salida, se reengancha solo.
/// </summary>
public sealed unsafe class PulseAudioSpectrumCapture : IAudioSpectrumSource
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int PaStreamRecord = 2;
    private const int PaSampleFloat32Le = 5;

    private readonly object _gate = new();
    private readonly object _analyzerGate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double _interval;
    private readonly SpectrumAnalyzer _analyzer = new(SampleRate);
    private Thread? _reader;
    private Timer? _emitTimer;
    private volatile bool _running;
    private nint _stream;
    private double _lastEmit;
    private long _blocks;
    private long _frames;
    private string? _lastError;

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr
    {
        public uint MaxLength;
        public uint TLength;
        public uint Prebuf;
        public uint MinReq;
        public uint FragSize;
    }

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_new")]
    private static extern nint PaSimpleNew(nint server, byte* name, int direction, byte* device, byte* streamName,
        SampleSpec* spec, nint channelMap, BufferAttr* attr, int* error);

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_read")]
    private static extern int PaSimpleRead(nint stream, void* data, nuint bytes, int* error);

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_free")]
    private static extern void PaSimpleFree(nint stream);

    [DllImport("libpulse.so.0", EntryPoint = "pa_strerror")]
    private static extern nint PaStrError(int error);

    public PulseAudioSpectrumCapture(int framesPerSecond = 30)
    {
        _interval = 1.0 / Math.Clamp(framesPerSecond, 5, 60);
    }

    public event Action<float[], float>? SpectrumReady;
    public event Action<string>? Error;

    public bool IsRunning => _running;

    public string Diagnostics =>
        $"{_blocks} bloques de audio, {_frames} muestras, {SampleRate} Hz estéreo (monitor de la salida predeterminada)" +
        (_lastError is null ? "" : $"; último error: {_lastError}");

    public void Start()
    {
        lock (_gate)
        {
            if (_running)
                return;

            _running = true;
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "Céfiro · audio (PulseAudio)" };
            _reader.Start();
            var period = TimeSpan.FromSeconds(_interval);
            _emitTimer = new Timer(OnEmitTimer, null, period, period);
        }
    }

    private void ReadLoop()
    {
        // Bloques de ~1/60 s: suficiente para 30 espectros por segundo con poco retraso.
        const int framesPerBlock = SampleRate / 60;
        var buffer = new float[framesPerBlock * Channels];
        var mono = new float[framesPerBlock];

        while (_running)
        {
            if (!Open())
            {
                // Sin servidor de audio (p. ej. aún no ha arrancado la sesión): se reintenta.
                for (var i = 0; i < 20 && _running; i++)
                    Thread.Sleep(100);
                continue;
            }

            while (_running)
            {
                int error;
                int result;
                fixed (float* data = buffer)
                    result = PaSimpleRead(_stream, data, (nuint)(buffer.Length * sizeof(float)), &error);

                if (result < 0)
                {
                    Report($"Se ha perdido el audio del sistema: {ErrorText(error)}");
                    break;
                }

                for (var f = 0; f < framesPerBlock; f++)
                    mono[f] = (buffer[f * 2] + buffer[f * 2 + 1]) * 0.5f;

                lock (_analyzerGate)
                    _analyzer.Push(mono);

                _blocks++;
                _frames += framesPerBlock;
            }

            Close();
        }

        Close();
    }

    private bool Open()
    {
        var spec = new SampleSpec { Format = PaSampleFloat32Le, Rate = SampleRate, Channels = Channels };
        var bytesPerBlock = (uint)(SampleRate / 60 * Channels * sizeof(float));
        var attr = new BufferAttr
        {
            MaxLength = uint.MaxValue,
            TLength = uint.MaxValue,
            Prebuf = uint.MaxValue,
            MinReq = uint.MaxValue,
            FragSize = bytesPerBlock,
        };

        int error;
        nint stream;
        try
        {
            fixed (byte* name = "Céfiro\0"u8)
            fixed (byte* device = "@DEFAULT_MONITOR@\0"u8)
            fixed (byte* streamName = "Espectro para las luces\0"u8)
                stream = PaSimpleNew(0, name, PaStreamRecord, device, streamName, &spec, 0, &attr, &error);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Report("No está libpulse (paquete libpulse): sin él no se puede escuchar el audio del sistema.");
            _running = false;
            return false;
        }

        if (stream == 0)
        {
            Report($"No se puede escuchar el audio del sistema: {ErrorText(error)}");
            return false;
        }

        _stream = stream;
        _lastError = null;
        return true;
    }

    private void Close()
    {
        var stream = Interlocked.Exchange(ref _stream, 0);
        if (stream != 0)
            PaSimpleFree(stream);
    }

    private void OnEmitTimer(object? state)
    {
        if (!_running)
            return;

        float[] bands;
        float level;
        lock (_analyzerGate)
        {
            var now = _clock.Elapsed.TotalSeconds;
            var dt = _lastEmit > 0 ? now - _lastEmit : _interval;
            _lastEmit = now;
            (bands, level) = _analyzer.Compute(Math.Min(dt, 0.5));
        }

        try { SpectrumReady?.Invoke(bands, level); }
        catch { /* un consumidor que falla no para la captura */ }
    }

    private void Report(string message)
    {
        if (message == _lastError)
            return;
        _lastError = message;
        Error?.Invoke(message);
    }

    private static string ErrorText(int error)
    {
        try
        {
            return Marshal.PtrToStringUTF8(PaStrError(error)) ?? $"error {error}";
        }
        catch
        {
            return $"error {error}";
        }
    }

    public void Stop()
    {
        Thread? reader;
        lock (_gate)
        {
            if (!_running)
                return;

            _running = false;
            _emitTimer?.Dispose();
            _emitTimer = null;
            reader = _reader;
            _reader = null;
        }

        // pa_simple_read devuelve en ~1/60 s: el hilo termina enseguida y cierra la conexión.
        reader?.Join(TimeSpan.FromSeconds(2));
    }

    public void Dispose() => Stop();

    /// <summary>Nombre de la salida predeterminada según PipeWire/PulseAudio (pactl), si se puede saber.</summary>
    public static string? DefaultOutputName()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("pactl", "get-default-sink")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null)
                return null;

            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(2000);
            return string.IsNullOrEmpty(output) ? null : output;
        }
        catch
        {
            return null;
        }
    }
}
