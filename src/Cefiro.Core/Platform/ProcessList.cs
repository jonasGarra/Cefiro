using System.Diagnostics;
using System.Text;

namespace Cefiro.Core.Platform;

/// <summary>Programas en marcha, con su nombre completo, en Windows y en Linux.</summary>
public static class ProcessList
{
    /// <param name="Name">Nombre del programa ("steam", "cs2", "Cyberpunk2077.exe"…).</param>
    /// <param name="UserSession">Es de un usuario con sesión (no del sistema ni de un servicio).</param>
    /// <param name="CommandLine">Línea de órdenes (solo en Linux; vacía si no se puede leer).</param>
    public readonly record struct Entry(int Pid, string Name, bool UserSession, string CommandLine);

    public static List<Entry> Snapshot() => OperatingSystem.IsWindows() ? SnapshotWindows() : SnapshotLinux("/proc");

    private static List<Entry> SnapshotWindows()
    {
        var list = new List<Entry>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                list.Add(new Entry(process.Id, process.ProcessName, process.SessionId != 0, ""));
            }
            catch
            {
                // El proceso ha terminado mientras se leía.
            }
            finally
            {
                process.Dispose();
            }
        }

        return list;
    }

    /// <summary>
    /// Lee /proc. El nombre corto del núcleo (comm) se corta a 15 caracteres: si el primer argumento de la
    /// línea de órdenes empieza igual, se usa ese nombre completo. Así salen bien los juegos de Wine/Proton,
    /// cuyo primer argumento es una ruta de Windows ("Z:\…\Cyberpunk2077.exe").
    /// </summary>
    internal static List<Entry> SnapshotLinux(string procRoot)
    {
        var list = new List<Entry>();
        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(procRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return list;
        }

        foreach (var directory in directories)
        {
            var pidText = Path.GetFileName(directory);
            if (!int.TryParse(pidText, out var pid))
                continue;

            try
            {
                var comm = File.ReadAllText(Path.Combine(directory, "comm")).TrimEnd('\n');
                var (first, commandLine) = ReadCommandLine(Path.Combine(directory, "cmdline"));
                var name = FullName(comm, first);
                var uid = ReadUid(Path.Combine(directory, "status"));
                list.Add(new Entry(pid, name, uid is >= 1000 and < 65534, commandLine));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // El proceso ha terminado o no se puede leer: se ignora.
            }
        }

        return list;
    }

    /// <summary>Nombre completo a partir de comm y del primer argumento (argv[0]).</summary>
    internal static string FullName(string comm, string firstArgument)
    {
        if (firstArgument.Length == 0)
            return comm;

        var slash = firstArgument.LastIndexOfAny(['/', '\\']);
        var baseName = slash >= 0 ? firstArgument[(slash + 1)..] : firstArgument;

        if (baseName.Length > comm.Length && baseName.StartsWith(comm, StringComparison.Ordinal))
            return baseName;

        return comm;
    }

    /// <summary>Primer argumento (puede llevar espacios, p. ej. una ruta de Windows) y la l\u00EDnea completa.</summary>
    private static (string First, string CommandLine) ReadCommandLine(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0)
            return ("", "");

        // Los argumentos van separados por \0.
        var text = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        var firstEnd = text.IndexOf('\0');
        var first = firstEnd < 0 ? text : text[..firstEnd];
        return (first, text.Replace('\0', ' '));
    }

    private static uint? ReadUid(string statusPath)
    {
        foreach (var line in File.ReadLines(statusPath))
        {
            if (!line.StartsWith("Uid:", StringComparison.Ordinal))
                continue;

            var parts = line[4..].Split((char[])['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 && uint.TryParse(parts[0], out var uid) ? uid : null;
        }

        return null;
    }
}
