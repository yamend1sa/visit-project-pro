using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

public enum Tool
{
    Select, Camera, Cabinet, Switch, Socket, AccessPoint, Reader, DoorPhone, FireDetector, MotionDetector, Speaker, Phone, PowerPoint,
    Recorder, Server, Ups, PatchPanel, Organizer, OpticalCross, Pdu, Fan, Shelf, RadioBridge, PoeExtender,
    Line, Auto, Tray, Shaft, Wall, Door, Window, Column, Stairs, Room, Forbidden, Passage, Obstacle, Zone, WifiPoint, Calibrate, Check, Ruler, Perspective,
}

public enum SelectionKind { None, Device, Node, Segment, Line, Check, PlanObject, Group }

public readonly record struct Selection(SelectionKind Kind, Guid Id);

public sealed record Choice<T>(T Value, string Text);

public sealed record LineRow(LineResult R, string System, System.Windows.Media.Brush CableBrush, string FromPort, string ToPort, string Limit)
{
    public Guid Id => R.Line.Id;
    public double Slack => R.Total - R.Net;
    public string Note => Tr.Text(R.Warning) ?? (R.Preliminary ? Tr.T("Предварительно: проверьте масштаб") : "");
    public bool HasWarning => R.Warning is not null;
}

public sealed record TrayRow(TrayResult R)
{
    public int Count => R.Cables.Count;
    public string Cables => string.Join(", ", R.Cables);
    public string TypeName => R.Type?.Name ?? Tr.T("не задан");
    public string Required => R is { Required: { } q } ? $"{q:0}" + (R.Overfilled ? R.Suggested is { } s ? $" — {s.Name}" : Tr.T(" — нет в справочнике") : "") : "";
    public string Height => Math.Abs(R.HeightA - R.HeightB) < 0.0005 ? $"{R.HeightA:0.##}" : $"{R.HeightA:0.##} → {R.HeightB:0.##}";
}

public sealed record CutRow(string Cable, string Source, double Length, string Lines, double? Used, double? Remainder, double? Cost, bool Failed);

/// <summary>Слой плана. Видимость не влияет на расчёты.</summary>
public sealed partial class Layer(SystemKind kind, Action changed) : ObservableObject
{
    public SystemKind Kind => kind;
    public string Name => Tr.Text(Systems.Name(kind));
    public System.Windows.Media.Brush Brush => Glyphs.Of(kind);
    public void Repaint() => OnPropertyChanged(nameof(Brush));
    [ObservableProperty] public partial bool Visible { get; set; } = true;
    partial void OnVisibleChanged(bool value) => changed();
}

public enum PinDecision { Cancel, Unpin, KeepWithBranch }

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel()
    {
        Layers = [.. Systems.All.Select(k => new Layer(k, PlanChanged))];
        Attach(new ProjectEditor(ProjectState.CreateNew("Новый проект")));
    }

    public ProjectEditor Editor { get; private set; } = null!;
    public ProjectState State => Editor.State;

    /// <summary>Изменилось содержимое плана: проект, выделение, этаж или инструмент.</summary>
    public event Action? Redraw;

    [ObservableProperty] public partial string? FilePath { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial Tool Tool { get; set; }
    [ObservableProperty] public partial Selection Selection { get; set; }
    [ObservableProperty] public partial double RouteHeight { get; set; } = 3;
    [ObservableProperty] public partial Guid FloorId { get; set; }
    [ObservableProperty] public partial Guid CableTypeId { get; set; }
    /// <summary>Тип новых лотков; пусто — не задан.</summary>
    [ObservableProperty] public partial Guid TrayTypeId { get; set; }
    [ObservableProperty] public partial IReadOnlyList<Choice<Guid>> TrayTypes { get; private set; } = [];
    [ObservableProperty] public partial bool ShowUnderlay { get; set; } = true;
    [ObservableProperty] public partial bool ShowBuilding { get; set; } = true;
    public IReadOnlyList<Layer> Layers { get; }
    /// <summary>Препятствия, из-за которых трасса не построена.</summary>
    public IReadOnlySet<Guid> Conflicts { get; set; } = new HashSet<Guid>();

    [ObservableProperty] public partial object? Properties { get; private set; }
    [ObservableProperty] public partial ObservableCollection<LineRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Choice<Guid>> Floors { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Choice<Guid>> CableTypes { get; private set; } = [];

    [ObservableProperty] public partial bool ReadOnly { get; set; }
    [ObservableProperty] public partial ObservableCollection<TrayRow> Trays { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ValueChange> Changes { get; private set; } = [];

    // Ведомости считаются, только когда их таблица открыта, см. RefreshTable.
    private (ProjectState State, IReadOnlyList<MaterialRow> Rows)? _materials;
    private (ProjectState State, IReadOnlyList<(CableType Cable, CutPlan Plan)> Plans)? _cuts;
    public IReadOnlyList<MaterialRow> Materials
    {
        get
        {
            if (_materials is not { } m || !ReferenceEquals(m.State, State) && !Editor.IsPreview) _materials = m = (State, Core.Materials.Calculate(State, Editor.Result));
            return m.Rows;
        }
    }
    public IReadOnlyList<(CableType Cable, CutPlan Plan)> Cuts
    {
        get
        {
            if (_cuts is not { } c || !ReferenceEquals(c.State, State) && !Editor.IsPreview) _cuts = c = (State, Cutting.Plan(State, Editor.Result));
            return c.Plans;
        }
    }
    public IReadOnlyList<CutRow> CutRows => [.. Cuts.SelectMany(c => c.Plan.Unplaced.Select(u => new CutRow(c.Cable.Name, Tr.T("НЕ РАЗМЕЩЕНА"), u.Line.Length, $"{u.Line.Name}: {Tr.Text(u.Reason)}", null, null, null, true))
        .Concat(c.Plan.Sources.Select(x => new CutRow(c.Cable.Name, x.Name, x.Length, string.Join(", ", x.Lines.Select(l => $"{l.Name} ({l.Length:0.00})")),
            x.Lines.Sum(l => l.Length), x.Remainder, x.Price > 0 ? x.RemainderCost : null, false))))];
    public string CutSummary => Cuts.Count == 0 ? Tr.T("Линий нет.") : string.Join("\n", Cuts.Select(c =>
        Tr.F($"{c.Cable.Name}: новых бухт {c.Plan.Sources.Count(x => x.IsNew)}, закупить {c.Plan.Bought:0.##} м; расход {c.Plan.Used:0.##} м; остаток {c.Plan.Remainder:0.##} м. ")
        + (c.Plan.Proven ? Tr.T("Минимум доказан полным перебором.") : Tr.T("Приближённый подбор: лучший найденный результат, минимум не доказан."))))
        + Tr.T("\nКритерий: меньше новой длины, затем дешевле, затем меньше бухт (Р05 не согласовано).");

    public string IssueSummary
    {
        get
        {
            var all = Issues;
            int N(Severity v) => all.Count(i => i.Severity == v);
            return all.Count == 0 ? Tr.T("Замечаний нет. Проверены длины, лотки, раскрой, порты, PoE, адреса, магистрали, архив, ИБП, шкафы, обзор и Wi-Fi.")
                : Tr.F($"Критических: {N(Severity.Critical)}, предупреждений: {N(Severity.Warning)}, рекомендаций: {N(Severity.Advice)}, не проверено: {N(Severity.NotChecked)}. Щёлкните строку, чтобы показать объект.");
        }
    }

    private Issue? _issue;
    public bool CanFix => SelectedIssue is { Code: not (IssueCode.None or IssueCode.EstimatePrice or IssueCode.EstimateRule) };
    public bool CanDecide => SelectedIssue is { } i && ReleasePolicy.NeedsDecision(i);
    public bool IsEstimateIssue => SelectedIssue?.Target == IssueTarget.Estimate;
    public Issue? SelectedIssue
    {
        // Замечание сравнивается по содержанию: после правки выделение остаётся, если причина не исчезла.
        get => _issue is { } x && Issues.Contains(x) ? x : null;
        set
        {
            if (value is null && _issue is not null && Issues.Contains(_issue)) return;
            _issue = value;
            foreach (var name in new[] { nameof(CanFix), nameof(CanDecide), nameof(IsEstimateIssue) }) OnPropertyChanged(name);
            if (value is not { } i) return;
            if (i.Target == IssueTarget.Estimate) { ShowRow(i); return; }
            var (kind, floor) = i.Target switch
            {
                IssueTarget.Device => (SelectionKind.Device, i.FloorId),
                IssueTarget.PlanObject => (SelectionKind.PlanObject, i.FloorId),
                IssueTarget.Segment => (SelectionKind.Segment, i.FloorId),
                IssueTarget.Line when State.Lines.TryGetValue(i.Id, out var l) => (SelectionKind.Line, i.FloorId ?? State.Devices[l.FromDeviceId].FloorId),
                _ => (SelectionKind.None, i.FloorId),
            };
            if (floor is { } f && State.Floors.ContainsKey(f)) FloorId = f;
            Selection = kind == SelectionKind.None ? default : new(kind, i.Id);
        }
    }

    public TrayRow? SelectedTray
    {
        get => Selection.Kind == SelectionKind.Segment && !_following ? Trays.FirstOrDefault(t => t.R.SegmentId == Selection.Id) : null;
        set
        {
            if (value is null) return;
            FloorId = State.Nodes[State.Segments[value.R.SegmentId].NodeA].FloorId;
            Selection = new(SelectionKind.Segment, value.R.SegmentId);
        }
    }

    public bool IsVisible(SystemKind k) => Layers[(int)k].Visible;
    public bool IsVisible(Device d) => IsVisible(d.System);
    /// <summary>Участок скрыт, если по нему идут только линии скрытых слоёв. Лоток и свободная трасса видны всегда.</summary>
    public bool IsVisible(RouteSegment x, ILookup<Guid, CableLine> lines) => x.Kind != SegmentKind.Cable || !lines[x.Id].Any() || lines[x.Id].Any(l => IsVisible(Systems.Of(State, l)));

    /// <summary>Вопрос о закреплённых участках: описание конфликта и признак того, что можно достроить ответвление.</summary>
    public Func<string, bool, PinDecision> AskPin { get; set; } = (_, _) => PinDecision.Cancel;
    public Func<string, bool> Confirm { get; set; } = _ => false;

    public string Title => $"{(Editor.IsDirty ? "● " : "")}{(FilePath is null ? State.Name : System.IO.Path.GetFileNameWithoutExtension(FilePath))}{(ReadOnly ? Tr.T(" (только чтение)") : "")} — {App.ProductName}";
    public Plan? Plan => State.PlanOf(FloorId);

    public string ScaleText => Plan switch
    {
        null => Tr.T("План не загружен"),
        { Calibration: { } c } p when p.ScaleConfirmed => (p.Kind == PlanKind.Cad && c.LengthMeters == p.Width ? Tr.T("Масштаб взят из единиц чертежа\n") : Tr.F($"Масштаб задан по размеру {c.LengthMeters:0.###} м\n"))
            + (p.Checks.IsEmpty ? Tr.T("Сверьте его другим известным размером (C)") : Tr.F($"Контрольных размеров: {p.Checks.Length}, расхождение до {p.Checks.Max(p.Deviation):0.##} %")),
        { Calibration: not null } p => string.Join("\n", p.Checks.Where(p.IsOutOfTolerance).Select(c => Tr.F($"Размер {c.LengthMeters:0.###} м по плану равен {p.Measured(c):0.##} м ({p.Deviation(c):0.##} %)")))
            + Tr.F($"\nДопуск {PlanGeometry.ScaleTolerancePercent:0.##} %. Уточните размер или задайте масштаб заново. Метраж предварительный."),
        _ => Tr.T("Масштаб не подтверждён — метраж предварительный"),
    };
    public bool ScaleMissing => Plan is { ScaleConfirmed: false };

    public string Totals
    {
        get
        {
            var r = Editor.Result;
            return Tr.F($"Линий: {r.Lines.Count}    Чистая длина: {r.Net:0.##} м    С запасом: {r.Total:0.##} м    Лотки: {r.TrayLength:0.##} м")
                + Tr.F($"    Оборудование: {State.Devices.Count}") + (r.Preliminary ? Tr.T("    (предварительно)") : "")
                + (r.Floors.Count > 1 ? Tr.F($"    По этажам: {string.Join(", ", r.Floors.Select(f => Tr.F($"{Shown.Floor(f.Floor)} — {f.Net:0.##} м")))}") : "")
                + $"    {CostText}";
        }
    }

    public string Equipment => State.Devices.IsEmpty ? Tr.T("Оборудования нет")
        : string.Join("\n", State.Devices.Values.GroupBy(d => d.Type).OrderBy(g => g.Key).Select(g => $"{Tr.Text(ProjectCommands.TypeName(g.Key))}: {g.Count()}"));

    /// <summary>Смета, по которой считается стоимость: показанный вариант, а у показанной редакции — вариант, из которого она выпущена.</summary>
    private EstimateVariant? Working => Variant ?? (Revision is { } r ? State.Estimates.GetValueOrDefault(r.VariantId) : null) ?? State.Estimates.Values.MinBy(v => v.Order);

    private (ProjectState State, EstimateVariant? Variant, string Text)? _cost;
    private bool _costRunning, _costLate;
    private string CostText => _cost is not { } c || c.State.Id != State.Id ? Tr.T("Стоимость: считается…") : _costLate ? Tr.F($"{c.Text} (пересчёт…)") : c.Text;

    /// <summary>Считает стоимость в стороне от окна: на больших проектах раскрой и смета занимают около секунды.</summary>
    private async void RefreshCost()
    {
        if (_costRunning) return;
        _costRunning = true;
        try
        {
            while (!Editor.IsPreview && !(_cost is { } c && ReferenceEquals(c.State, State) && ReferenceEquals(c.Variant, Working)))
            {
                var (s, r, v) = (State, Editor.Result, Working);
                var work = Task.Run(() => { try { return Tr.Text(ProjectCost.Of(s, r, v).Text); } catch (DomainException e) { return Tr.F($"Стоимость не рассчитана: {Tr.Text(e.Message)}"); } });
                if (await Task.WhenAny(work, Task.Delay(300)) != work) { _costLate = true; OnPropertyChanged(nameof(Totals)); }
                _cost = (s, v, await work);
                _costLate = false;
                OnPropertyChanged(nameof(Totals));
            }
        }
        finally { _costRunning = false; }
    }

    public LineRow? SelectedRow
    {
        get => Selection.Kind == SelectionKind.Line && !_following ? Rows.FirstOrDefault(r => r.Id == Selection.Id) : null;
        set { if (value is not null) Selection = new(SelectionKind.Line, value.Id); }
    }

    public void Attach(ProjectEditor editor, string? path = null)
    {
        if (Editor is not null) Editor.Changed -= Refresh;
        Editor = editor;
        Editor.Changed += Refresh;
        FilePath = path;
        Selection = default;
        Tool = Tool.Select;
        CameraId = null;
        Found = null;
        FloorId = State.Floors.Values.MinBy(f => f.Order)!.Id;
        CableTypeId = State.CableTypes.Values.MinBy(c => c.Order)!.Id;
        TrayTypeId = State.TrayTypes.Values.OrderBy(t => t.Order).Select(t => t.Id).FirstOrDefault();
        Conflicts = new HashSet<Guid>();
        Refresh();
    }

    /// <summary>Выполняет правку; причину отказа показывает в строке состояния.</summary>
    public bool Try(string title, Func<ProjectState, ProjectState> change, bool movesPins = false)
    {
        try
        {
            try { Editor.Execute(title, change, movesPins); }
            catch (PinConflictException e)
            {
                if (AskPin(Describe(e), false) != PinDecision.Unpin) return Declined();
                Editor.ExecuteUnpinning(title + Tr.T(" с откреплением"), change, e);
            }
            return true;
        }
        catch (DomainException e)
        {
            Refresh();
            Status = Tr.Text(e.Message);
            return false;
        }
    }

    /// <summary>Перемещает устройство. Если сдвинулся бы закреплённый участок, инженер выбирает исправление.</summary>
    public bool MoveDevice(Guid id, Point2 to)
    {
        string title = Tr.T("Перемещение устройства");
        ProjectState Move(ProjectState s) => RouteEditor.MoveDevice(s, id, to);
        try { Editor.Execute(title, Move); }
        catch (PinConflictException e)
        {
            switch (AskPin(Describe(e), true))
            {
                case PinDecision.KeepWithBranch: return Try(title, s => RouteEditor.MoveDeviceKeepingRoute(s, id, to, RouteHeight));
                case PinDecision.Unpin: Editor.ExecuteUnpinning(title + Tr.T(" с откреплением"), Move, e); break;
                default: return Declined();
            }
        }
        return true;
    }

    private bool Declined()
    {
        Refresh();
        Status = Tr.T("Правка отменена: закреплённый участок не изменён.");
        return false;
    }

    private string Describe(PinConflictException e) => string.Join("\n", e.Segments.Select(x =>
    {
        var lines = RouteEditor.LinesThrough(State, x.Id);
        return Tr.F($"• {(x.Kind == SegmentKind.Tray ? Tr.T("лоток") : Tr.T("участок"))} {Calculator.SegmentLength(State, x):0.##} м") + (lines.Count > 0 ? Tr.F($" (линии {string.Join(", ", lines.Select(l => l.Name))})") : "");
    }));

    /// <summary>План текущего этажа с этим контрольным размером.</summary>
    public (Plan Plan, ScaleCheck Check)? FindCheck(Guid id) => Plan is { } p && p.Checks.FirstOrDefault(c => c.Id == id) is { } check ? (p, check) : null;

    public void DeleteSelected()
    {
        var id = Selection.Id;
        switch (Selection.Kind)
        {
            case SelectionKind.Group: DeleteGroup(Group, Tr.T("Удаление группы")); break;
            case SelectionKind.Device: Try(Tr.T("Удаление устройства"), s => RouteEditor.DeleteDevice(s, id)); break;
            case SelectionKind.PlanObject: Try(Tr.T("Удаление объекта плана"), s => s with { PlanObjects = s.PlanObjects.Remove(id) }); break;
            case SelectionKind.Node when State.Segments.Values.FirstOrDefault(x => (x.NodeA == id || x.NodeB == id) && Calculator.IsShaft(State, x)) is { } shaft:
                Selection = new(SelectionKind.Segment, shaft.Id);
                DeleteSelected();
                break;
            case SelectionKind.Node: Try(Tr.T("Удаление излома"), s => RouteEditor.DeleteBend(s, id)); break;
            case SelectionKind.Segment:
                var lines = RouteEditor.LinesThrough(State, id);
                if (lines.Count > 0 && !Confirm(Tr.F($"По участку проходят линии: {string.Join(", ", lines.Select(l => l.Name))}.\n\nУдалить участок вместе с ними? Остальные линии сохранятся."))) break;
                Try(Tr.T("Удаление участка"), s => RouteEditor.DeleteSegmentWithLines(s, id));
                break;
            case SelectionKind.Check when FindCheck(id) is { } x: Try(Tr.T("Удаление контрольного размера"), s => PlanGeometry.DeleteCheck(s, x.Plan.Id, id)); break;
            case SelectionKind.Line: Try(Tr.T("Удаление линии"), s => RouteEditor.DeleteLine(s, id)); break;
        }
    }

    /// <summary>Строит строки таблиц и рисунок заново, например после смены темы.</summary>
    public void Repaint()
    {
        _equipment = null;
        foreach (var x in Layers) x.Repaint();
        Refresh();
    }

    private void Refresh()
    {
        if (!State.Floors.ContainsKey(FloorId)) FloorId = State.Floors.Values.MinBy(f => f.Order)!.Id;
        bool exists = Selection.Kind switch
        {
            SelectionKind.Device => State.Devices.ContainsKey(Selection.Id),
            SelectionKind.Node => State.Nodes.ContainsKey(Selection.Id),
            SelectionKind.Segment => State.Segments.ContainsKey(Selection.Id),
            SelectionKind.Line => State.Lines.ContainsKey(Selection.Id),
            SelectionKind.Check => FindCheck(Selection.Id) is not null,
            SelectionKind.PlanObject => State.PlanObjects.ContainsKey(Selection.Id),
            SelectionKind.Group => KeepGroup(),
            _ => true,
        };
        if (!exists) Selection = default;
        // Списки заменяются только при изменении, чтобы ComboBox не сбрасывал выбранное значение.
        // После замены уведомление посылается явно: значение прежнее, но ComboBox должен найти его в новом списке.
        var floors = State.Floors.Values.OrderBy(f => State.Buildings[f.BuildingId].Order).ThenBy(f => f.Order).Select(f => new Choice<Guid>(f.Id, State.FloorTitle(f.Id))).ToList();
        if (!floors.SequenceEqual(Floors)) { var id = FloorId; Floors = floors; FloorId = id; OnPropertyChanged(nameof(FloorId)); }
        var cables = State.CableTypes.Values.OrderBy(c => c.Order).Select(c => new Choice<Guid>(c.Id, c.Name)).ToList();
        if (!cables.SequenceEqual(CableTypes)) { var id = CableTypeId; CableTypes = cables; CableTypeId = id; OnPropertyChanged(nameof(CableTypeId)); }
        if (TrayTypeId != default && !State.TrayTypes.ContainsKey(TrayTypeId)) TrayTypeId = default;
        List<Choice<Guid>> trays = [new(default, Tr.T("Тип не задан")), .. State.TrayTypes.Values.OrderBy(t => t.Order).Select(t => new Choice<Guid>(t.Id, t.Name))];
        if (!trays.SequenceEqual(TrayTypes)) { var id = TrayTypeId; TrayTypes = trays; TrayTypeId = id; OnPropertyChanged(nameof(TrayTypeId)); }
        var net = Net;
        // Пока строки заменяются, таблица считает, что ничего не выделено: иначе новая строка останется без подсветки.
        _following = true;
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(SelectedTray));
        Rows = Follow(Rows, [.. Editor.Result.Lines.Select(l => new LineRow(l, Tr.Text(Systems.Name(Systems.Of(State, l.Line))), Glyphs.Row(State.CableTypes[l.Line.CableTypeId].Color), Tr.Text(Tables.PortText(State, net, l.Line, true)), Tr.Text(Tables.PortText(State, net, l.Line, false)), Tr.Text(Tables.LimitText(State, l))))]);
        Trays = Follow(Trays, [.. Editor.Result.Trays.Select(t => new TrayRow(t))]);
        _following = false;
        Changes = Editor.LastValues;
        if (Editor.LastChange.Length > 0) Status = Tr.Text(Editor.LastChange);
        (Properties as PropertiesBase)?.Refresh();
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(SelectedTray));
        if (!Editor.IsPreview)
        {
            RefreshTable();
            RefreshEstimate();
            FollowFound();
        }
        RefreshCameras();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Totals));
        OnPropertyChanged(nameof(Equipment));
        PlanChanged();
    }

    private bool _following;

    /// <summary>Меняет в таблице только те строки, где изменились значения: построить все строки заново в несколько раз дольше.</summary>
    private static ObservableCollection<T> Follow<T>(ObservableCollection<T> rows, List<T> next)
    {
        const int few = 12;
        if (rows.Count != next.Count) return new(next);
        var changed = Enumerable.Range(0, next.Count).Where(i => !Equals(rows[i], next[i])).Take(few + 1).ToList();
        if (changed.Count > few) return new(next);
        foreach (int i in changed) rows[i] = next[i];
        return rows;
    }

    /// <summary>Открытая таблица внизу окна. Остальные обновляются, когда их откроют: на 2 000 камер все вместе занимают секунды.</summary>
    [ObservableProperty] public partial string Table { get; set; } = "lines";
    partial void OnTableChanged(string value) => RefreshTable();

    private void RefreshTable()
    {
        string[] names = Table switch
        {
            "materials" => [nameof(Materials)],
            "cuts" => [nameof(CutRows), nameof(CutSummary)],
            "equipment" => [nameof(EquipmentRows), nameof(NeedSummary), nameof(SelectedEquipment)],
            "ports" => [nameof(PortRows), nameof(PortSummary)],
            "archive" => [nameof(ArchiveRows), nameof(ArchiveSummary)],
            "estimate" => [nameof(EstimateRows), nameof(EstimateSummary)],
            "purchase" => [nameof(PurchaseRows), nameof(PurchaseSummary)],
            "issues" => [nameof(Issues), nameof(IssueSummary), nameof(SelectedIssue), nameof(CanFix), nameof(CanDecide), nameof(IsEstimateIssue)],
            _ => [],
        };
        foreach (var name in names) OnPropertyChanged(name);
    }

    private void PlanChanged()
    {
        RefreshOutline();
        OnPropertyChanged(nameof(Plan));
        OnPropertyChanged(nameof(ScaleText));
        OnPropertyChanged(nameof(ScaleMissing));
        Redraw?.Invoke();
    }

    partial void OnShowUnderlayChanged(bool value) => Redraw?.Invoke();
    partial void OnShowBuildingChanged(bool value) => Redraw?.Invoke();

    partial void OnFilePathChanged(string? value) => OnPropertyChanged(nameof(Title));

    partial void OnReadOnlyChanged(bool value) => OnPropertyChanged(nameof(Title));

    partial void OnFloorIdChanged(Guid value)
    {
        // Выделенным остаётся только то, что видно на новом этаже: иначе Delete удалил бы невидимый объект.
        // Линия может проходить через несколько этажей и остаётся выделенной.
        bool here = Selection.Kind switch
        {
            SelectionKind.Device => State.Devices.TryGetValue(Selection.Id, out var d) && (d.FloorId == value || d.Info.MovedFrom?.FloorId == value),
            SelectionKind.Node => State.Nodes.TryGetValue(Selection.Id, out var n) && n.FloorId == value,
            SelectionKind.Segment => State.Segments.TryGetValue(Selection.Id, out var x) && (State.Nodes[x.NodeA].FloorId == value || State.Nodes[x.NodeB].FloorId == value),
            SelectionKind.PlanObject => State.PlanObjects.TryGetValue(Selection.Id, out var o) && o.FloorId == value,
            SelectionKind.Line => State.Lines.ContainsKey(Selection.Id),
            SelectionKind.Group => Group.Devices.All(d => State.Devices.GetValueOrDefault(d)?.FloorId == value) && Group.Objects.All(o => State.PlanObjects.GetValueOrDefault(o)?.FloorId == value),
            _ => false,
        };
        if (!here) Selection = default;
        if (Found is not null) FoundMoved();
        PlanChanged();
    }

    partial void OnSelectionChanged(Selection value)
    {
        if (value.Kind != SelectionKind.Group) Group = Group.Empty;
        Properties = value.Kind switch
        {
            SelectionKind.Device => new DeviceProperties(this, value.Id),
            SelectionKind.Node => new NodeProperties(this, value.Id),
            SelectionKind.Segment => new SegmentProperties(this, value.Id),
            SelectionKind.Line => new LineProperties(this, value.Id),
            SelectionKind.Check => new CheckProperties(this, value.Id),
            SelectionKind.PlanObject => new PlanObjectProperties(this, value.Id),
            SelectionKind.Group => new GroupProperties(this),
            _ => null,
        };
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(SelectedTray));
        OnPropertyChanged(nameof(SelectedOutline));
        if (Table == "equipment") OnPropertyChanged(nameof(SelectedEquipment));
        FollowCamera();
        Redraw?.Invoke();
    }

    partial void OnToolChanged(Tool value)
    {
        // Рисуют и измеряют только на плане.
        if (value != Tool.Select) View = CenterView.Plan;
        Status = value switch
        {
            Tool.Line => Tr.T("Линия: щёлкните первое устройство, точки поворота и последнее устройство. Щелчок по лотку или трассе — общий участок. Shift — прямой угол, Backspace — убрать точку."),
            Tool.Auto => Tr.T("Автотрасса: щёлкните два устройства. Программа покажет варианты с длиной и ценой."),
            Tool.Shaft => Tr.T("Переход: щёлкните точку на этом этаже, выберите другой этаж вверху и щёлкните точку там."),
            Tool.Wall => Tr.T("Стена: щёлкайте точки углов. Shift — прямой угол, Esc — закончить."),
            Tool.Door or Tool.Window => Tr.T("Проём: щёлкните два края на стене."),
            Tool.Passage => Tr.T("Проход: щёлкните начало и конец. Внутри полосы кабель может пересечь запретную зону или колонну."),
            Tool.WifiPoint => Tr.T("Контрольная точка Wi-Fi: щёлкните место. Уровень можно измерить и ввести справа или оценить расчётом."),
            Tool.Recorder or Tool.Server or Tool.Ups or Tool.PatchPanel or Tool.Organizer or Tool.OpticalCross or Tool.Pdu or Tool.Fan or Tool.Shelf or Tool.Switch => Tr.T("Щёлкните по шкафу, чтобы поставить оборудование внутрь, или по плану. Esc — закончить."),
            Tool.Room or Tool.Forbidden or Tool.Column or Tool.Stairs or Tool.Obstacle or Tool.Zone => Tr.T("Прямоугольник — два щелчка по диагонали. С клавишей Ctrl ставьте любые углы, затем Enter."),
            Tool.Perspective => Tr.T("Перспектива: щёлкните углы известного прямоугольника на фото: левый верхний, правый верхний, правый нижний, левый нижний."),
            Tool.Tray => Tr.T("Лоток: укажите точки, завершите клавишей Enter или двойным щелчком. Shift — прямой угол."),
            Tool.Calibrate => Plan is null ? Tr.T("Сначала загрузите план.") : Tr.T("Масштаб: щёлкните два конца известного размера."),
            Tool.Check => Tr.T("Контрольный размер: щёлкните два конца известного размера, по которому масштаб не задавался."),
            Tool.Ruler => Tr.T("Рулетка: щёлкните две точки."),
            Tool.Select => Tr.Text(Editor.LastChange),
            _ => Tr.T("Щёлкните место установки. Esc — закончить."),
        };
        Redraw?.Invoke();
    }
}
