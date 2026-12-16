using System.Runtime.InteropServices;

namespace Cefiro.Ipc;

/// <summary>
/// Dónde escucha el servicio.
///  - Windows: named pipe <c>\\.\pipe\{nombre}</c>.
///  - Linux: socket Unix. El servicio del sistema (root) usa <c>/run/cefiro/{nombre}.sock</c>; uno de usuario
///    (p. ej. el modo demo sin root) usa <c>$XDG_RUNTIME_DIR/cefiro/{nombre}.sock</c>.
/// Un nombre que contiene "/" se toma tal cual como ruta del socket.
/// </summary>
public static class IpcEndpoint
{
    public const string SystemSocketDirectory = "/run/cefiro";

    /// <summary>En Linux (y cualquier sistema que no sea Windows) se usa un socket Unix.</summary>
    public static bool UsesUnixSocket => !OperatingSystem.IsWindows();

    /// <summary>Ruta del socket en la que escucha un servicio con este nombre.</summary>
    public static string ServerSocketPath(string name)
    {
        if (IsPath(name))
            return name;

        // systemd crea /run/cefiro (RuntimeDirectory=cefiro) y pasa la ruta en RUNTIME_DIRECTORY.
        var runtime = Environment.GetEnvironmentVariable("RUNTIME_DIRECTORY");
        if (IsRoot())
            return Path.Combine(string.IsNullOrEmpty(runtime) ? SystemSocketDirectory : runtime.Split(':')[0], name + ".sock");

        return Path.Combine(UserRuntimeDirectory(), name + ".sock");
    }

    /// <summary>Rutas que prueba un cliente, en orden: primero el servicio del sistema, después el del usuario.</summary>
    public static IReadOnlyList<string> ClientSocketCandidates(string name)
    {
        if (IsPath(name))
            return [name];

        var system = Path.Combine(SystemSocketDirectory, name + ".sock");
        var user = Path.Combine(UserRuntimeDirectory(), name + ".sock");
        return string.Equals(system, user, StringComparison.Ordinal) ? [system] : [system, user];
    }

    /// <summary>Texto para los mensajes: dónde se busca el servicio.</summary>
    public static string Describe(string name) =>
        UsesUnixSocket ? string.Join(" o ", ClientSocketCandidates(name)) : $@"\\.\pipe\{name}";

    /// <summary>$XDG_RUNTIME_DIR/cefiro (o /tmp/cefiro-UID/cefiro si no existe).</summary>
    public static string UserRuntimeDirectory()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var baseDirectory = !string.IsNullOrEmpty(xdg) && Directory.Exists(xdg)
            ? xdg
            : Path.Combine(Path.GetTempPath(), $"cefiro-{CurrentUid()}");
        return Path.Combine(baseDirectory, "cefiro");
    }

    public static bool IsRoot() => !OperatingSystem.IsWindows() && CurrentUid() == 0;

    /// <summary>UID efectivo del proceso (0 en Windows).</summary>
    public static uint CurrentUid() => OperatingSystem.IsWindows() ? 0 : Native.geteuid();

    private static bool IsPath(string name) => name.Contains('/', StringComparison.Ordinal);

    private static class Native
    {
        [DllImport("libc", EntryPoint = "geteuid")]
        internal static extern uint geteuid();
    }
}
