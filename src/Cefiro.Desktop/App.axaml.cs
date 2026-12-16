using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Desktop.Services;
using Cefiro.Desktop.ViewModels;
using Cefiro.Desktop.Views;

namespace Cefiro.Desktop;

public sealed class App : Application
{
    private CefiroSession? _session;
    private MainWindow? _window;
    private AudioBridge? _audio;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var tray = new AppTrayViewModel(ShowWindow, () => _ = ExitAsync(desktop));
            DataContext = tray;
            _ = StartAsync(desktop, tray);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop, AppTrayViewModel tray)
    {
        var options = Program.Options;
        _session = await CefiroSession.CreateAsync(options.Demo, options.PipeName);
        tray.Session = _session;

        var main = new MainViewModel(_session);
        _window = new MainWindow { DataContext = main };
        desktop.MainWindow = _window;

        // El efecto Música necesita el sonido del PC: lo escucha la interfaz y se lo pasa al servicio.
        _audio = new AudioBridge(_session);

        if (!options.StartInTray)
            ShowWindow();
    }

    private void ShowWindow()
    {
        if (_window is null)
            return;

        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private async Task ExitAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _audio?.Dispose();
        if (_session is not null)
            await _session.DisposeAsync();
        desktop.Shutdown();
    }
}
