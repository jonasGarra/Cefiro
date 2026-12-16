using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Channels;

namespace Cefiro.Ipc;

/// <summary>
/// Servidor IPC del servicio. Acepta varios clientes a la vez; cada uno tiene su propia cola de salida
/// para que un cliente lento no frene a los demás ni al núcleo.
///  - Windows: named pipe. Permisos: SYSTEM y Administradores (control total), usuarios interactivos y el
///    usuario actual (lectura/escritura).
///  - Linux: socket Unix (ver <see cref="IpcEndpoint"/>). El núcleo dice quién se conecta (SO_PEERCRED) y
///    <see cref="UnixPeerAuthorizer"/> decide: root, grupo «cefiro» o usuario con sesión local.
/// </summary>
public sealed class PipeServer : IAsyncDisposable
{
    private const int EventQueueCapacity = 256;

    /// <summary>Evento que recibe un cliente rechazado justo antes de que se cierre su conexión.</summary>
    public const string DeniedEvent = "ipc.denied";

    private readonly string _pipeName;
    private readonly IRequestHandler _handler;
    private readonly Action<string>? _log;
    private readonly Action<Exception, string>? _logError;
    private readonly UnixPeerAuthorizer _authorizer;
    private readonly ConcurrentDictionary<int, ClientSession> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private int _nextClientId;
    private Task? _acceptLoop;
    private string? _socketPath;

    public PipeServer(string pipeName, IRequestHandler handler, Action<string>? log = null, Action<Exception, string>? logError = null,
        UnixPeerAuthorizer? authorizer = null)
    {
        _pipeName = pipeName;
        _handler = handler;
        _log = log;
        _logError = logError;
        _authorizer = authorizer ?? new UnixPeerAuthorizer();
    }

    public int ClientCount => _clients.Count;

    /// <summary>Ruta del socket en Linux (null en Windows o antes de arrancar).</summary>
    public string? SocketPath => _socketPath;

    public void Start()
    {
        if (_acceptLoop is not null)
            return;

        if (IpcEndpoint.UsesUnixSocket)
        {
            // El socket se crea ya aquí: si otro servicio lo está usando, el error sale al arrancar.
            var listener = UnixSocketListener.Bind(IpcEndpoint.ServerSocketPath(_pipeName));
            _socketPath = listener.Path;
            _log?.Invoke($"Escuchando en {listener.Path}");
            _acceptLoop = Task.Run(() => UnixAcceptLoopAsync(listener, _cts.Token));
        }
        else
        {
            _acceptLoop = Task.Run(() => PipeAcceptLoopAsync(_cts.Token));
        }
    }

    /// <summary>Envía un evento a todos los clientes. Si la cola de un cliente está llena, se descarta para él.</summary>
    public void Publish(IpcEvent evt)
    {
        if (_clients.IsEmpty)
            return;

        var frame = Framing.Serialize(new Envelope { Kind = EnvelopeKind.Event, Name = evt.Name, Payload = evt.Payload });
        foreach (var client in _clients.Values)
            client.TryQueueEvent(frame);
    }

    // ------------------------------------------------------------------ Windows: named pipe

    private static PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));

        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } current)
        {
            security.AddAccessRule(new PipeAccessRule(current, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return security;
    }

    private async Task PipeAcceptLoopAsync(CancellationToken cancellationToken)
    {
        var security = CreateSecurity();
        var first = true;

        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                // FirstPipeInstance en la primera instancia: si otro proceso ya ha creado un pipe con
                // este nombre (para hacerse pasar por Céfiro), falla en vez de compartirlo.
                var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
                pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, options, 64 * 1024, 64 * 1024, security);
                first = false;

                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                StartSession(pipe);
                pipe = null; // ahora es de la sesión
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logError?.Invoke(ex, "Error aceptando clientes del pipe");
                try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    // ------------------------------------------------------------------ Linux: socket Unix

    private async Task UnixAcceptLoopAsync(UnixSocketListener listener, CancellationToken cancellationToken)
    {
        using (listener)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Socket? client = null;
                try
                {
                    client = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);

                    if (!UnixPeerCredentials.TryGet(client, out var peer))
                    {
                        _log?.Invoke("Conexión IPC rechazada: no se pudo saber quién se conectaba.");
                        continue;
                    }

                    if (!_authorizer.IsAllowed(peer, out var reason))
                    {
                        _log?.Invoke($"Conexión IPC rechazada (uid {peer.Uid}, pid {peer.Pid}): {reason}.");
                        await SendDeniedAsync(client, reason).ConfigureAwait(false);
                        continue;
                    }

                    StartSession(new NetworkStream(client, ownsSocket: true));
                    client = null; // ahora es de la sesión
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logError?.Invoke(ex, "Error aceptando clientes del socket");
                    try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
                finally
                {
                    client?.Dispose();
                }
            }
        }
    }

    /// <summary>Le dice al cliente rechazado por qué, para que lo pueda enseñar (en vez de reintentar a ciegas).</summary>
    private static async Task SendDeniedAsync(Socket client, string reason)
    {
        try
        {
            using var stream = new NetworkStream(client, ownsSocket: false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await Framing.WriteAsync(stream, new Envelope
            {
                Kind = EnvelopeKind.Event,
                Name = DeniedEvent,
                Payload = JsonSerializer.SerializeToElement(
                    $"Sin permiso para usar Céfiro: {reason}. Añade tu usuario al grupo «{UnixPeerAuthorizer.GroupName}» o abre una sesión local.",
                    CefiroJson.Options),
            }, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // El cliente ya se ha ido: da igual.
        }
    }

    // ------------------------------------------------------------------ común

    private void StartSession(Stream stream)
    {
        var id = Interlocked.Increment(ref _nextClientId);
        var session = new ClientSession(id, stream, this);
        _clients[id] = session;
        _log?.Invoke($"Cliente IPC {id} conectado ({_clients.Count} en total).");
        session.Start(_cts.Token);
    }

    private void Remove(ClientSession session)
    {
        if (_clients.TryRemove(session.Id, out _))
            _log?.Invoke($"Cliente IPC {session.Id} desconectado ({_clients.Count} en total).");
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        foreach (var client in _clients.Values)
            client.Close();

        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); }
            catch { /* ya registrado */ }
        }

        _cts.Dispose();
    }

    private sealed class ClientSession(int id, Stream stream, PipeServer server)
    {
        // Una sola cola de salida. Las respuestas siempre entran; los eventos se descartan si el
        // cliente acumula demasiado retraso (p. ej. la ventana está congelada).
        private readonly Channel<byte[]> _outbound = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        private readonly CancellationTokenSource _cts = new();
        private int _queued;

        public int Id { get; } = id;

        public void TryQueueEvent(byte[] frame)
        {
            if (Volatile.Read(ref _queued) >= EventQueueCapacity)
                return;

            if (_outbound.Writer.TryWrite(frame))
                Interlocked.Increment(ref _queued);
        }

        public void Start(CancellationToken serverToken)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(serverToken, _cts.Token);
            _ = Task.Run(async () =>
            {
                var writer = Task.Run(() => WriteLoopAsync(linked.Token));
                try
                {
                    await ReadLoopAsync(linked.Token).ConfigureAwait(false);
                }
                finally
                {
                    linked.Cancel();
                    try { await writer.ConfigureAwait(false); } catch { /* cierre */ }
                    linked.Dispose();
                    await stream.DisposeAsync().ConfigureAwait(false);
                    server.Remove(this);
                }
            });
        }

        public void Close()
        {
            try { _cts.Cancel(); } catch { /* ya cerrado */ }
        }

        private async Task ReadLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    // null = el cliente cerró la conexión.
                    var request = await Framing.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                    if (request is null)
                        break;

                    if (request.Kind != EnvelopeKind.Request || string.IsNullOrEmpty(request.Name))
                        continue;

                    // Cada petición se atiende sin bloquear la lectura de las siguientes.
                    _ = HandleAsync(request, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or EndOfStreamException or SocketException)
            {
            }
            catch (Exception ex)
            {
                server._logError?.Invoke(ex, $"Error leyendo del cliente IPC {Id}");
            }
        }

        private async Task HandleAsync(Envelope request, CancellationToken cancellationToken)
        {
            var response = new Envelope { Kind = EnvelopeKind.Response, Id = request.Id, Name = request.Name };
            try
            {
                response.Payload = await server._handler.HandleAsync(request.Name!, request.Payload, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                response.Error = ex.Message;
                if (ex is not (ArgumentException or InvalidOperationException or KeyNotFoundException or NotSupportedException))
                    server._logError?.Invoke(ex, $"Error en el método {request.Name}");
            }

            if (_outbound.Writer.TryWrite(Framing.Serialize(response)))
                Interlocked.Increment(ref _queued);
        }

        private async Task WriteLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var frame in _outbound.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    Interlocked.Decrement(ref _queued);
                    await Framing.WriteRawAsync(stream, frame, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
            }
        }
    }
}

/// <summary>Socket Unix en escucha. Borra el fichero al cerrarse.</summary>
internal sealed class UnixSocketListener : IDisposable
{
    private readonly Socket _socket;

    private UnixSocketListener(Socket socket, string path)
    {
        _socket = socket;
        Path = path;
    }

    public string Path { get; }

    /// <summary>
    /// Crea el socket. Si ya existe el fichero: si alguien responde en él, es otro servicio de Céfiro y se
    /// falla (como FirstPipeInstance en Windows); si no responde, es un resto de un cierre brusco y se borra.
    /// El fichero queda con permisos 0666: quién puede hablar lo decide <see cref="UnixPeerAuthorizer"/>.
    /// </summary>
    public static UnixSocketListener Bind(string path)
    {
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            try
            {
                File.SetUnixFileMode(directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Carpeta ajena (p. ej. creada por systemd con otros permisos): se respeta.
            }
        }

        if (File.Exists(path))
        {
            if (SomeoneListens(path))
                throw new InvalidOperationException($"Ya hay otro servicio de Céfiro escuchando en {path}.");
            File.Delete(path);
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
            socket.Listen(16);
            return new UnixSocketListener(socket, path);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool SomeoneListens(string path)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public ValueTask<Socket> AcceptAsync(CancellationToken cancellationToken) => _socket.AcceptAsync(cancellationToken);

    public void Dispose()
    {
        _socket.Dispose();
        try { File.Delete(Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
