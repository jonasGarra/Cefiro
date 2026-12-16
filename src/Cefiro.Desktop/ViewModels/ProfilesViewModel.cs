using System.Collections.ObjectModel;
using Cefiro.Desktop.Infrastructure;
using Cefiro.Ipc.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cefiro.Desktop.ViewModels;

public sealed partial class ProfileItemViewModel(ProfileDto profile, bool active, string? activatedBy) : ObservableObject
{
    public ProfileDto Profile { get; } = profile;
    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public bool IsActive { get; } = active;

    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (Profile.Fans is not null)
                parts.Add("ventiladores");
            if (Profile.Lighting is not null)
                parts.Add("luces");
            var what = parts.Count > 0 ? string.Join(" y ", parts) : "vacío";
            var programs = Profile.Programs.Count > 0 ? $" · al abrir {string.Join(", ", Profile.Programs)}" : "";
            var by = IsActive && activatedBy is not null ? $" · activado por {activatedBy}" : "";
            return what + programs + by;
        }
    }
}

/// <summary>Perfiles: ventiladores y luces guardados juntos, y cambio automático por programa.</summary>
public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly CefiroSession _session;
    private bool _loading;

    public ProfilesViewModel(CefiroSession session)
    {
        _session = session;
        session.ProfilesChanged += Load;
        session.Loaded += Load;
    }

    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    [ObservableProperty] public partial bool AutoSwitch { get; set; } = true;
    [ObservableProperty] public partial string NewName { get; set; } = "";
    [ObservableProperty] public partial string NewPrograms { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool HasProfiles { get; set; }

    private void Load()
    {
        var state = _session.Profiles;
        if (state is null)
            return;

        _loading = true;
        Profiles.Clear();
        foreach (var p in state.Profiles)
            Profiles.Add(new ProfileItemViewModel(p, p.Id == state.ActiveProfileId, state.ActivatedBy));
        HasProfiles = Profiles.Count > 0;
        AutoSwitch = _session.ServiceSettings?.AutoSwitchProfiles ?? state.AutoSwitchEnabled;
        _loading = false;
    }

    partial void OnAutoSwitchChanged(bool value)
    {
        if (_loading)
            return;
        _ = _session.SaveServiceSettingsAsync(new ServiceSettingsDto { AutoSwitchProfiles = value });
    }

    [RelayCommand]
    private async Task Create()
    {
        var name = string.IsNullOrWhiteSpace(NewName) ? $"Perfil {Profiles.Count + 1}" : NewName.Trim();
        var programs = NewPrograms.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        try
        {
            await _session.SaveProfileAsync(new ProfileDto { Id = "", Name = name, Programs = programs }, captureCurrent: true);
            Status = $"Perfil «{name}» guardado con los ventiladores y las luces de ahora";
            NewName = "";
            NewPrograms = "";
        }
        catch (Exception ex)
        {
            Status = $"No se pudo guardar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Activate(ProfileItemViewModel item)
    {
        try
        {
            await _session.ActivateProfileAsync(item.Id);
            Status = $"Perfil «{item.Name}» activado";
        }
        catch (Exception ex)
        {
            Status = $"No se pudo activar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Delete(ProfileItemViewModel item)
    {
        try
        {
            await _session.DeleteProfileAsync(item.Id);
            Status = $"Perfil «{item.Name}» borrado";
        }
        catch (Exception ex)
        {
            Status = $"No se pudo borrar: {ex.Message}";
        }
    }
}
