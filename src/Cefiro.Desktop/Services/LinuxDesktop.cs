using System.Diagnostics;

namespace Cefiro.Desktop.Services;

/// <summary>Avisos del escritorio (notify-send, que usa org.freedesktop.Notifications: KDE, GNOME…).</summary>
public static class Notifier
{
    private static DateTime _last = DateTime.MinValue;

    public static void Show(string title, string message, bool urgent = false)
    {
        // Como mucho un aviso cada 2 s para no inundar el escritorio.
        if (DateTime.UtcNow - _last < TimeSpan.FromSeconds(2))
            return;
        _last = DateTime.UtcNow;

        try
        {
            var start = new ProcessStartInfo("notify-send")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("--app-name=Céfiro");
            start.ArgumentList.Add("--icon=cefiro");
            start.ArgumentList.Add($"--urgency={(urgent ? "critical" : "normal")}");
            start.ArgumentList.Add(title);
            start.ArgumentList.Add(message);
            using var process = Process.Start(start);
        }
        catch
        {
            // Sin notify-send (paquete libnotify): no hay avisos, pero todo lo demás funciona.
        }
    }
}

/// <summary>Arranque al iniciar sesión: ~/.config/autostart/cefiro.desktop (estándar de freedesktop).</summary>
public static class Autostart
{
    private static string FilePath { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "cefiro.desktop");

    /// <summary>El instalador pone también una entrada para todos los usuarios en /etc/xdg/autostart.</summary>
    private const string SystemEntry = "/etc/xdg/autostart/cefiro-bandeja.desktop";

    public static bool IsEnabled
    {
        get
        {
            if (File.Exists(FilePath))
                return !File.ReadAllText(FilePath).Contains("Hidden=true", StringComparison.Ordinal);
            return File.Exists(SystemEntry);
        }
    }

    public static void Set(bool enabled)
    {
        var executable = Environment.ProcessPath ?? "cefiro";
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

        // Para desactivar la entrada del sistema hay que taparla con una propia oculta (Hidden=true).
        // Se escribe con "\n" explícitos: el archivo .desktop no puede llevar retornos de carro (y el código fuente sí).
        string[] lines =
        [
            "[Desktop Entry]",
            "Type=Application",
            "Name=Céfiro (bandeja)",
            "Comment=Ventiladores e iluminación RGB",
            $"Exec=\"{executable}\" --tray",
            "Icon=cefiro",
            "Terminal=false",
            $"X-GNOME-Autostart-enabled={(enabled ? "true" : "false")}",
            $"Hidden={(enabled ? "false" : "true")}",
        ];
        File.WriteAllText(FilePath, string.Join('\n', lines) + "\n");
    }
}
