using System.Buffers.Text;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cefiro.Hardware.Linux;

/// <summary>
/// Un fichero de /sys o /proc que se lee muchas veces. Se queda abierto y se relee con pread en la
/// posición 0 (el núcleo vuelve a generar el contenido en cada lectura desde el principio), así que
/// cada lectura es una sola llamada al sistema y no crea basura.
/// </summary>
internal sealed class SysfsFile : IDisposable
{
    private readonly byte[] _buffer;
    private SafeFileHandle? _handle;
    private bool _failed;

    public SysfsFile(string path, int bufferSize = 64)
    {
        Path = path;
        _buffer = new byte[bufferSize];
    }

    public string Path { get; }

    /// <summary>Lee el contenido (hasta el tamaño del búfer). Devuelve los bytes leídos o un tramo vacío si falla.</summary>
    public ReadOnlySpan<byte> Read()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                _handle ??= File.OpenHandle(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var n = RandomAccess.Read(_handle, _buffer, 0);
                _failed = false;
                return _buffer.AsSpan(0, n);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // El dispositivo puede haber desaparecido y vuelto (p. ej. al recargar el driver): se reabre una vez.
                _handle?.Dispose();
                _handle = null;
                if (attempt == 1)
                    _failed = true;
            }
        }

        return [];
    }

    public bool LastReadFailed => _failed;

    public bool TryReadLong(out long value)
    {
        var span = Read();
        return Sysfs.TryParseLong(span, out value);
    }

    public string? ReadText()
    {
        var span = Read();
        return span.IsEmpty && _failed ? null : Encoding.UTF8.GetString(span).Trim();
    }

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
    }
}

/// <summary>Utilidades para leer y escribir atributos de /sys.</summary>
internal static class Sysfs
{
    public static bool TryParseLong(ReadOnlySpan<byte> span, out long value)
    {
        // Saltar espacios iniciales.
        var start = 0;
        while (start < span.Length && span[start] is (byte)' ' or (byte)'\t')
            start++;

        return Utf8Parser.TryParse(span[start..], out value, out var consumed) && consumed > 0;
    }

    public static string? ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static long? ReadLong(string path) =>
        ReadText(path) is { } text && long.TryParse(text, out var v) ? v : null;

    /// <summary>
    /// Escribe un valor en un atributo de /sys (sin crear: los atributos ya existen).
    /// Lanza la excepción del sistema si el driver lo rechaza, para que quien llama lo trate como un fallo.
    /// </summary>
    public static void Write(string path, string value)
    {
        // O_TRUNC como hace «echo 1 > atributo»: /sys lo ignora y en un fichero normal (pruebas) no deja restos.
        using var handle = File.OpenHandle(path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite);
        RandomAccess.Write(handle, Encoding.ASCII.GetBytes(value), 0);
    }

    /// <summary>¿Se puede escribir en el atributo? (permisos del fichero y del proceso).</summary>
    public static bool CanWrite(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Nombre del dispositivo al que apunta un hwmon ("nct6687.2592", "6-0051", "0000:00:18.3").</summary>
    public static string DeviceName(string hwmonDirectory)
    {
        try
        {
            var device = new DirectoryInfo(System.IO.Path.Combine(hwmonDirectory, "device"));
            if (device.LinkTarget is { } target)
                return System.IO.Path.GetFileName(target.TrimEnd('/'));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return System.IO.Path.GetFileName(hwmonDirectory);
    }
}
