using Avalonia.Headless;
using Avalonia.Threading;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Desktop.ViewModels;
using Cefiro.Desktop.Views;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cefiro.Desktop;

/// <summary>
/// «--capture DIR»: abre la interfaz sin pantalla (Skia en memoria), recorre las páginas y guarda una imagen
/// de cada una. Sirve para revisar el diseño sin abrir la ventana (como en la interfaz de Windows).
/// </summary>
internal static class Capture
{
    public static int Run(StartupOptions options)
    {
        var directory = Path.GetFullPath(options.CaptureDirectory!);
        Directory.CreateDirectory(directory);

        Program.BuildHeadlessApp().SetupWithoutStarting();

        var exitCode = 1;
        using var done = new CancellationTokenSource();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                exitCode = await CaptureAllAsync(options, directory);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error en la captura: {ex}");
            }
            finally
            {
                done.Cancel();
            }
        });

        Dispatcher.UIThread.MainLoop(done.Token);
        return exitCode;
    }

    private static async Task<int> CaptureAllAsync(StartupOptions options, string directory)
    {
        await using var session = await CefiroSession.CreateAsync(options.Demo, options.PipeName);
        var main = new MainViewModel(session);
        var window = new MainWindow { DataContext = main, Width = 1440, Height = 1500 };
        window.Show();

        // Datos de unos segundos (historial, vista previa de los LEDs, ventiladores).
        await Task.Delay(TimeSpan.FromSeconds(6));

        var pages = new (string File, ObservableObject Page)[]
        {
            ("panel", main.Dashboard),
            ("ventiladores", main.Fans),
            ("iluminacion", main.Lighting),
            ("sensores", main.Sensors),
            ("perfiles", main.Profiles),
            ("ajustes", main.Settings),
        };

        foreach (var (file, page) in pages)
        {
            main.Navigate(page);
            if (page is FansViewModel fans)
            {
                // Una curva abierta, para ver el editor.
                if (fans.Channels.FirstOrDefault(c => c.IsCurve) is { } curve)
                    curve.Expanded = true;
            }

            await Task.Delay(TimeSpan.FromSeconds(1.5));
            var frame = window.CaptureRenderedFrame();
            if (frame is null)
            {
                Console.Error.WriteLine($"No se pudo capturar {file}");
                continue;
            }

            var path = Path.Combine(directory, $"{file}.png");
            frame.Save(path);
            Console.WriteLine(path);
        }

        window.Close();
        return 0;
    }
}
