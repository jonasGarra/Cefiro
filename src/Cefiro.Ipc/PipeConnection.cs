using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;

namespace Cefiro.Ipc;

/// <summary>
/// Cliente IPC con reconexión automática: si el servicio se reinicia, la interfaz vuelve a conectarse sola.
/// Windows: named pipe. Linux: socket Unix (ver <see cref="IpcEndpoint"/>).
/// </summary>
public sealed class PipeConnection : ICefiroConnection
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly string _pipeName;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<Envelope>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Stream? _stream;
    private Task? _loop;
    private long _nextId;
    private volatile bool _connected;
    private volatile string? _lastError;

    public PipeConnection(string pipeName = Contracts.IpcConstants.PipeName)
    {
        _pipeName = pipeName;
    }

    public bool IsConnected => _connected;

    /// <summary>Último motivo por el que no se pudo hablar con el servicio (p. ej. sin permiso en Linux).</summary>
    public string? LastError => _lastError;

    /// <summary>Dónde se busca el servicio (para los mensajes de error).</summary>
    public string Endpoint => IpcEndpoint.Describe(_pipeName);

    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<IpcEvent>? EventReceived;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        _loop ??= Task.Run(() => ConnectLoopAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>Espera a que haya conexión (o vence el plazo).</summary>
    public async Task<bool> WaitForConnectionAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!_connected && DateTime.UtcNow < deadline)
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        return _connected;
    }

    public async Task<JsonElement?> InvokeAsync(string method, JsonElement? payload, CancellationToken cancellationToken = default)
    {
        var stream = _stream;
        if (!_connected || stream is null)
            throw new InvalidOperationException(_lastError ?? "No hay conexión con el servicio de Céfiro.");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Framing.WriteAsync(stream, new Envelope
                {
                    Kind = EnvelopeKind.Request,
                    Id = id,
                    Name = method,
                    Payload = payload,
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            var response = await tcs.Task.WaitAsync(RequestTimeout, cancellationToken).ConfigureAwait(false);
            if (response.Error is not null)
                throw new IpcRemoteException(method, response.Error);

            return response.Payload;
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"El servicio no respondió a \"{method}\".");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ConnectLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Stream? stream = null;
            try
            {
                stream = IpcEndpoint.UsesUnixSocket
                    ? await ConnectUnixAsync(cancellationToken).ConfigureAwait(false)
                    : await ConnectPipeAsync(cancellationToken).ConfigureAwait(false);

                _stream = stream;
                SetConnected(true);
                await ReadLoopAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // Servicio no disponible: se reintenta.
            }
            finally
            {
                SetConnected(false);
                _stream = null;
                FailPending();
                if (stream is not null)
                    await stream.DisposeAsync().ConfigureAwait(false);
            }

            try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<Stream> ConnectPipeAsync(CancellationToken cancellationToken)
    {
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(2000, cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<Stream> ConnectUnixAsync(CancellationToken cancellationToken)
    {
        Exception? last = null;
        foreach (var path in IpcEndpoint.ClientSocketCandidates(_pipeName))
        {
            if (!File.Exists(path))
                continue;

            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
                if (ex is SocketException { SocketErrorCode: SocketError.AccessDenied })
                    _lastError = $"Sin permiso para abrir {path}.";
            }
        }

        throw last ?? new IOException($"No hay ningún servicio de Céfiro en {Endpoint}.");
    }

    private async Task ReadLoopAsync(Stream stream, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var envelope = await Framing.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
            if (envelope is null)
                return;

            switch (envelope.Kind)
            {
                case EnvelopeKind.Response:
                    _lastError = null;
                    if (_pending.TryGetValue(envelope.Id, out var tcs))
                        tcs.TrySetResult(envelope);
                    break;

                case EnvelopeKind.Event when envelope.Name == PipeServer.DeniedEvent:
                    // El servicio nos ha rechazado (Linux): se guarda el motivo y se corta.
                    _lastError = CefiroJson.FromElement<string>(envelope.Payload) ?? "El servicio ha rechazado la conexión.";
                    return;

                case EnvelopeKind.Event when envelope.Name is not null:
                    try { EventReceived?.Invoke(this, new IpcEvent(envelope.Name, envelope.Payload)); }
                    catch { /* un manejador no debe cortar la conexión */ }
                    break;
            }
        }
    }

    private void SetConnected(bool value)
    {
        if (_connected == value)
            return;

        _connected = value;
        try { ConnectionChanged?.Invoke(this, value); }
        catch { /* ignorado */ }
    }

    private void FailPending()
    {
        foreach (var (id, tcs) in _pending)
        {
            tcs.TrySetException(new InvalidOperationException(_lastError ?? "Se perdió la conexión con el servicio de Céfiro."));
            _pending.TryRemove(id, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_stream is { } stream)
            await stream.DisposeAsync().ConfigureAwait(false);

        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch { /* cierre */ }
        }

        _cts.Dispose();
        _writeLock.Dispose();
    }
}
