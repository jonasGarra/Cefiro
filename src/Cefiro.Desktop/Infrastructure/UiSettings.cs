using System.Text.Json;
using Cefiro.Ipc;

namespace Cefiro.Desktop.Infrastructure;

/// <summary>Preferencias de la interfaz (no del hardware): ~/.config/cefiro/interfaz.json.</summary>
public sealed record UiSettings
{
    public bool Fahrenheit { get; init; }
    public bool CloseToTray { get; init; } = true;
    public bool Notifications { get; init; } = true;

    private static string FilePath { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "cefiro", "interfaz.json");

    public static UiSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(FilePath), CefiroJson.Options) ?? new UiSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new UiSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, CefiroJson.Indented));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
