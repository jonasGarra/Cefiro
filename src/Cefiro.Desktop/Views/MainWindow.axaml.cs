using Avalonia.Controls;
using Cefiro.Desktop.ViewModels;

namespace Cefiro.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Al cerrar la ventana, Céfiro se queda en la bandeja (si así se ha elegido en Ajustes).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!e.IsProgrammatic && DataContext is MainViewModel { Ui.CloseToTray: true })
        {
            e.Cancel = true;
            Hide();
        }
        else if (!e.IsProgrammatic)
        {
            (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }

        base.OnClosing(e);
    }
}
