namespace Cefiro.Core.Platform;

/// <summary>
/// Carpetas de Céfiro en cada sistema.
///  - Windows: datos en %ProgramData%\Cefiro (servicio) o %LOCALAPPDATA%\Cefiro\demo (demo).
///  - Linux, servicio del sistema (root): /var/lib/cefiro y registros en /var/log/cefiro. systemd las crea
///    (StateDirectory= y LogsDirectory=) y pasa sus rutas en STATE_DIRECTORY y LOGS_DIRECTORY.
///  - Linux sin root (demo o pruebas): ~/.local/share/cefiro.
/// </summary>
public static class CefiroPaths
{
    public static string ServiceDataDirectory(bool demo)
    {
        if (OperatingSystem.IsWindows())
        {
            return demo
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cefiro", "demo")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Cefiro");
        }

        if (!demo && FromSystemd("STATE_DIRECTORY") is { } state)
            return state;

        if (!demo && IsRoot())
            return "/var/lib/cefiro";

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local))
            local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

        return Path.Combine(local, "cefiro", demo ? "demo" : "servicio");
    }

    public static string ServiceLogDirectory(string dataDirectory, bool demo)
    {
        if (!OperatingSystem.IsWindows() && !demo)
        {
            if (FromSystemd("LOGS_DIRECTORY") is { } logs)
                return logs;
            if (IsRoot())
                return "/var/log/cefiro";
        }

        return Path.Combine(dataDirectory, "logs");
    }

    /// <summary>Las variables de systemd pueden traer varias rutas separadas por ":"; se usa la primera.</summary>
    private static string? FromSystemd(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) ? null : value.Split(':')[0];
    }

    private static bool IsRoot() => Cefiro.Ipc.IpcEndpoint.IsRoot();
}
