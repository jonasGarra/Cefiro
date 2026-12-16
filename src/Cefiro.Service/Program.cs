using Cefiro.Core.Hardware;
using Cefiro.Core.Platform;
using Cefiro.Core.Runtime;
using Cefiro.Demo;
using Cefiro.Hardware.Linux;
using Cefiro.Hardware.Lhm;
using Cefiro.Service;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;

// Uso:
//   Cefiro.Service                 → como servicio: servicio de Windows (lo instala el instalador) o unidad de systemd en Linux
//   Cefiro.Service --console       → en una consola (desarrollo; para el hardware real, como administrador / root)
//   Cefiro.Service --demo          → hardware simulado, sin tocar nada real
//   Cefiro.Service --release-fans  → (Linux) devuelve a la BIOS todo ventilador que se haya quedado en manual y sale.
//                                    systemd lo ejecuta siempre que el servicio se para, también si muere de golpe.
// Opciones: --pipe <nombre o ruta del socket>, --data <carpeta>, --logs <carpeta>
if (args.Contains("--release-fans"))
{
    if (OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("--release-fans solo se usa en Linux (en Windows lo hace el propio servicio al arrancar).");
        return 1;
    }

    var released = LinuxFanRescue.ReleaseAll();
    Console.WriteLine(released.Count == 0
        ? "Céfiro: ningún ventilador estaba en manual."
        : $"Céfiro: devueltos a la BIOS: {string.Join(", ", released)}");
    return 0;
}

// En Linux la unidad de systemd quita ICU para gastar menos memoria (DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1).
// Los avisos que llegan a la interfaz siguen escribiendo los números a la española (45,3).
if (Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") is "1" or "true")
{
    var spanishNumbers = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
    spanishNumbers.NumberFormat.NumberDecimalSeparator = ",";
    spanishNumbers.NumberFormat.NumberGroupSeparator = ".";
    spanishNumbers.NumberFormat.PercentDecimalSeparator = ",";
    spanishNumbers.NumberFormat.PercentGroupSeparator = ".";
    System.Globalization.CultureInfo.DefaultThreadCurrentCulture = spanishNumbers;
    System.Globalization.CultureInfo.CurrentCulture = spanishNumbers;
}

var demo = args.Contains("--demo");
var pipeName = GetArg(args, "--pipe") ?? Cefiro.Ipc.Contracts.IpcConstants.PipeName;
var dataDirectory = GetArg(args, "--data") ?? CefiroPaths.ServiceDataDirectory(demo);
var logDirectory = GetArg(args, "--logs") ?? CefiroPaths.ServiceLogDirectory(dataDirectory, demo);
Directory.CreateDirectory(dataDirectory);
Directory.CreateDirectory(logDirectory);

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.File(
        Path.Combine(logDirectory, "servicio-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        fileSizeLimitBytes: 10 * 1024 * 1024,
        rollOnFileSizeLimit: true,
        encoding: new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: OperatingSystem.IsWindows()),
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

CefiroRuntime? runtimeForCrash = null;

AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    // Pase lo que pase, los ventiladores vuelven a la BIOS antes de que el proceso muera.
    runtimeForCrash?.EmergencyRelease();
    Log.Fatal(e.ExceptionObject as Exception, "Excepción no controlada: el servicio se cierra");
    Log.CloseAndFlush();
};

TaskScheduler.UnobservedTaskException += (_, e) =>
{
    Log.Error(e.Exception, "Excepción no observada en una tarea");
    e.SetObserved();
};

try
{
    // La carpeta raíz del host es la del programa, y sin vigilar cambios de configuración: systemd arranca los
    // servicios en "/" y .NET vigilaría entonces TODO el disco (/, /proc, /sys…) con inotify, gastando CPU y
    // gigas de memoria del núcleo. (En Windows, AddWindowsService ya pone la carpeta del programa.)
    var settings = new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
        Configuration = new ConfigurationManager(),
    };
    settings.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["hostBuilder:reloadConfigOnChange"] = "false" });
    var builder = Host.CreateApplicationBuilder(settings);
    builder.Logging.AddSerilog(Log.Logger, dispose: false);

    // Cada una solo actúa en su sistema: servicio de Windows o unidad de systemd (Type=notify, registros para journald).
    builder.Services.AddWindowsService(options => options.ServiceName = "Cefiro");
    builder.Services.AddSystemd();
    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(20));

    builder.Services.AddSingleton(new RuntimeOptions { DemoMode = demo, DataDirectory = dataDirectory });
    builder.Services.AddSingleton(new PipeSettings(pipeName));
    builder.Services.AddSingleton<IHardwareBackend>(sp => demo
        ? new DemoHardwareBackend()
        : OperatingSystem.IsWindows()
            ? new LhmHardwareBackend(sp.GetRequiredService<ILogger<LhmHardwareBackend>>())
            : new LinuxHardwareBackend(sp.GetRequiredService<ILogger<LinuxHardwareBackend>>()));
    builder.Services.AddSingleton<Cefiro.Core.Lighting.ILightingBackend>(sp => demo
        ? new DemoLightingBackend()
        : new Cefiro.Hardware.Lighting.OpenRgbLightingBackend(sp.GetRequiredService<ILogger<Cefiro.Hardware.Lighting.OpenRgbLightingBackend>>()));
    builder.Services.AddSingleton<CefiroRuntime>();
    builder.Services.AddHostedService<CefiroHostedService>();

    var host = builder.Build();
    runtimeForCrash = host.Services.GetRequiredService<CefiroRuntime>();

    Log.Information("Céfiro {Version} arrancando en {Os} (demo: {Demo}, IPC: {Pipe}, datos: {Data}, registros: {Logs})",
        runtimeForCrash.Options.ServiceVersion, OperatingSystem.IsWindows() ? "Windows" : "Linux", demo,
        Cefiro.Ipc.IpcEndpoint.UsesUnixSocket ? Cefiro.Ipc.IpcEndpoint.ServerSocketPath(pipeName) : pipeName, dataDirectory, logDirectory);

    await host.RunAsync();
    return 0;
}
catch (Exception ex)
{
    runtimeForCrash?.EmergencyRelease();
    Log.Fatal(ex, "El servicio no pudo arrancar");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

static string? GetArg(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
