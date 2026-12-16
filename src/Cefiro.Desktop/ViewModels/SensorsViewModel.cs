using System.Collections.ObjectModel;
using Cefiro.Desktop.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cefiro.Desktop.ViewModels;

public sealed partial class SensorRowViewModel(string id, string name, string unit) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Unit { get; } = unit;
    [ObservableProperty] public partial string Value { get; set; } = "—";
}

public sealed record SensorGroupViewModel(string Device, ObservableCollection<SensorRowViewModel> Rows);

/// <summary>Todos los sensores, agrupados por componente.</summary>
public sealed partial class SensorsViewModel : ObservableObject
{
    private readonly CefiroSession _session;

    public SensorsViewModel(CefiroSession session)
    {
        _session = session;
        session.Loaded += Rebuild;
        session.SensorsUpdated += Update;
    }

    public ObservableCollection<SensorGroupViewModel> Groups { get; } = [];

    [ObservableProperty] public partial string Subtitle { get; set; } = "";

    private void Rebuild()
    {
        Groups.Clear();
        var catalog = _session.Catalog;
        if (catalog is null)
            return;

        foreach (var group in catalog.Sensors.GroupBy(s => s.Device))
            Groups.Add(new SensorGroupViewModel(group.Key, new ObservableCollection<SensorRowViewModel>(group.Select(s => new SensorRowViewModel(s.Id, s.Name, s.Unit)))));

        Subtitle = $"{catalog.Sensors.Count} sensores · {catalog.Backend.Name}";
        Update();
    }

    private void Update()
    {
        foreach (var group in Groups)
        {
            foreach (var row in group.Rows)
                row.Value = Format.Value(_session.Value(row.Id), row.Unit);
        }
    }
}
