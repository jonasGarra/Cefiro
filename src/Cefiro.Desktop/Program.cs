using Avalonia;
using Avalonia.Headless;

namespace Cefiro.Desktop;

/// <summary>
/// Céfiro para Linux. Uso:
///   Cefiro                       → abre la ventana (se conecta al servicio por /run/cefiro/cefiro.sock)
///   Cefiro --tray                → arranca en la bandeja (lo usa el inicio de sesión)
///   Cefiro --demo                → hardware simulado, sin servicio
///   Cefiro --demo --capture DIR  → guarda una imagen de cada página en DIR y sale (para revisar el diseño)
///   Cefiro --pipe NOMBRE|RUTA    → otro servicio (p. ej. uno de pruebas)
/// </summary>
internal static class Program
{
    public static StartupOptions Options { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        Options = StartupOptions.Parse(args);

        if (Options.CaptureDirectory is not null)
            return Capture.Run(Options);

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>Sin pantalla: dibuja con Skia en memoria (para las capturas).</summary>
    public static AppBuilder BuildHeadlessApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}

/// <summary>Opciones de la línea de órdenes.</summary>
public sealed record StartupOptions
{
    public bool Demo { get; init; }
    public bool StartInTray { get; init; }
    public string? PipeName { get; init; }
    public string? CaptureDirectory { get; init; }

    public static StartupOptions Parse(string[] args)
    {
        string? Arg(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        return new StartupOptions
        {
            Demo = args.Contains("--demo"),
            StartInTray = args.Contains("--tray"),
            PipeName = Arg("--pipe"),
            CaptureDirectory = Arg("--capture"),
        };
    }
}
