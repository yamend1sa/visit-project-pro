using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Переключение плана, модели и расчётного вида. Этаж и выделение при этом общие.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] public partial CenterView View { get; set; }
    [ObservableProperty] public partial bool WholeBuilding { get; set; }
    [ObservableProperty] public partial bool LightScene { get; set; }
    /// <summary>Камера расчётного вида.</summary>
    [ObservableProperty] public partial Guid? CameraId { get; set; }
    [ObservableProperty] public partial IReadOnlyList<Choice<Guid?>> Cameras { get; private set; } = [];

    public bool IsPlan => View == CenterView.Plan;
    public bool IsModel => View == CenterView.Model;
    public bool IsCamera => View == CenterView.Camera;

    /// <summary>Вызывается перед первым открытием модели: проверяет компьютер и предлагает облегчённый режим.</summary>
    public Action? BeforeScene { get; set; }

    partial void OnViewChanging(CenterView value) { if (value != CenterView.Plan) { BeforeScene?.Invoke(); Tool = Tool.Select; } }

    partial void OnViewChanged(CenterView value)
    {
        foreach (var name in new[] { nameof(IsPlan), nameof(IsModel), nameof(IsCamera) }) OnPropertyChanged(name);
        RefreshCameras();
        Status = value switch
        {
            CenterView.Model => Tr.T("Модель построена по координатам и высотам проекта. Просмотр ничего в проекте не меняет."),
            CenterView.Camera => Tr.T("Расчётный вид с камеры: симуляция по данным проекта."),
            _ => Tr.Text(Editor.LastChange),
        };
        if (Found is not null) FoundMoved();
        Redraw?.Invoke();
    }

    partial void OnCameraIdChanged(Guid? value)
    {
        // Выбор в списке выделяет ту же камеру на плане и в модели.
        if (value is not { } id || Selection == new Selection(SelectionKind.Device, id) || !State.Devices.TryGetValue(id, out var d)) return;
        FloorId = Where(d)?.FloorId ?? d.FloorId;
        Selection = new(SelectionKind.Device, id);
    }

    private void FollowCamera()
    {
        if (Selection.Kind == SelectionKind.Device && State.Devices.TryGetValue(Selection.Id, out var d) && d.Type == DeviceType.Camera) CameraId = d.Id;
    }

    private void RefreshCameras()
    {
        if (View != CenterView.Camera) return;
        List<Choice<Guid?>> list = [.. State.Devices.Values.Where(d => d.Type == DeviceType.Camera).OrderBy(d => State.Floors[d.FloorId].Order).ThenBy(d => d.Number)
            .Select(d => new Choice<Guid?>(d.Id, State.Floors.Count > 1 ? $"{d.Name} — {State.FloorTitle(d.FloorId)}" : d.Name))];
        var id = CameraId is { } c && State.Devices.ContainsKey(c) ? CameraId : null;
        if (!list.SequenceEqual(Cameras)) Cameras = list;
        CameraId = id;
        OnPropertyChanged(nameof(CameraId));
    }
}
