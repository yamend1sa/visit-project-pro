using System.Windows;
using Visit.Application.Assist;

namespace Visit.Desktop;

public partial class MainWindow
{
    private readonly AssistantHost _ai = new();
    private AssistantWindow? _assistant;

    private AssistantWindow OpenAssistant()
    {
        if (_assistant is null)
        {
            _assistant = new(this, _vm, _ai, ShowFor, editor => _tabs.FirstOrDefault(t => t.Project.Editor == editor)?.Name ?? editor.State.Name);
            _assistant.Closed += (_, _) => _assistant = null;
            _assistant.Show();
        }
        _assistant.Activate();
        return _assistant;
    }

    private void OnAssistant(object sender, RoutedEventArgs e) => OpenAssistant();
    private void OnRecognizePlan(object sender, RoutedEventArgs e) => OpenAssistant().RecognizePlan();
    private void OnBrief(object sender, RoutedEventArgs e) => OpenAssistant().ReadBrief();
    private void OnAdvice(object sender, RoutedEventArgs e) => OpenAssistant().Equipment();
    private void OnAiModels(object sender, RoutedEventArgs e) => AiDialog.Show(this, _ai, _vm);

    /// <summary>Показ по просьбе из помощника: данные проекта не меняются.</summary>
    private void ShowFor(Command.Show c)
    {
        var s = _vm.State;
        switch (c.What)
        {
            case ShowWhat.Floor: _vm.FloorId = c.Id; FitView(); break;
            case ShowWhat.Plan: _vm.View = CenterView.Plan; break;
            case ShowWhat.Model: _vm.WholeBuilding = false; _vm.View = CenterView.Model; break;
            case ShowWhat.Building: _vm.WholeBuilding = true; _vm.View = CenterView.Model; break;
            case ShowWhat.Camera: _vm.CameraId = c.Id; _vm.View = CenterView.Camera; break;
            case ShowWhat.Check: OnCheckProject(this, new()); break;
            case ShowWhat.Select:
                if (s.Devices.TryGetValue(c.Id, out var d)) { _vm.FloorId = d.FloorId; _vm.Selection = new(SelectionKind.Device, c.Id); }
                else if (s.PlanObjects.TryGetValue(c.Id, out var o)) { _vm.FloorId = o.FloorId; _vm.Selection = new(SelectionKind.PlanObject, c.Id); }
                else if (s.Lines.TryGetValue(c.Id, out var l)) { _vm.FloorId = s.Devices[l.FromDeviceId].FloorId; _vm.Selection = new(SelectionKind.Line, c.Id); }
                break;
        }
    }
}
