using Avalonia.Data.Converters;

namespace Cefiro.Desktop.ViewModels;

/// <summary>Conversores pequeños que usan las vistas.</summary>
public static class Converters
{
    public static readonly IValueConverter ExpandText = new FuncValueConverter<bool, string>(e => e ? "Ocultar curva" : "Editar curva");
}
