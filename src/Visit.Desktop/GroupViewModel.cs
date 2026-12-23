using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Вид проекта, к которому возвращается его вкладка.</summary>
public sealed record ViewState(Guid FloorId, CenterView View, bool WholeBuilding, Guid? CameraId, double RouteHeight, Guid CableTypeId, Guid TrayTypeId, bool Underlay, bool Building, bool Coverage, bool Status,
    Phase Phase, bool[] Layers, Guid EditionId, Selection Selection, Group Group, IReadOnlySet<Guid> Conflicts, CheckReport? Report, Dictionary<DeviceType, EquipmentModel> Models, FoundPlan? Found);

/// <summary>Выделенная группа, буфер обмена и смена открытого проекта.</summary>
public sealed partial class MainViewModel
{
    private int _pastes;

    /// <summary>Группа из двух и более предметов; пусто, если выделен один или ничего.</summary>
    public Group Group { get; private set; } = Group.Empty;
    /// <summary>Скопированное. Общее для всех открытых проектов.</summary>
    public Clip? Clip { get; private set; }

    /// <summary>Выделенные устройства и объекты плана, даже если предмет один.</summary>
    public Group Picked => Selection.Kind switch
    {
        SelectionKind.Group => Group,
        SelectionKind.Device => new([Selection.Id], []),
        SelectionKind.PlanObject => new([], [Selection.Id]),
        _ => Group.Empty,
    };

    public bool IsSelected(SelectionKind kind, Guid id) => Selection == new Selection(kind, id)
        || Selection.Kind == SelectionKind.Group && (kind == SelectionKind.Device ? Group.Devices.Contains(id) : kind == SelectionKind.PlanObject && Group.Objects.Contains(id));

    /// <summary>Выделяет группу; один предмет выделяется обычным образом.</summary>
    public void Pick(Group g)
    {
        g = g.In(State);
        if (g.Count == 0) { Selection = default; return; }
        if (g.Count == 1) { Selection = g.Devices.Count == 1 ? new(SelectionKind.Device, g.Devices.First()) : new(SelectionKind.PlanObject, g.Objects.First()); return; }
        Group = g;
        Selection = new(SelectionKind.Group, Guid.NewGuid());
    }

    /// <summary>Добавляет предмет к выделению или убирает из него.</summary>
    public void Toggle(Selection x)
    {
        var g = Picked;
        if (x.Kind == SelectionKind.Device) Pick(g with { Devices = g.Devices.Contains(x.Id) ? g.Devices.Remove(x.Id) : g.Devices.Add(x.Id) });
        else if (x.Kind == SelectionKind.PlanObject) Pick(g with { Objects = g.Objects.Contains(x.Id) ? g.Objects.Remove(x.Id) : g.Objects.Add(x.Id) });
    }

    /// <summary>Всё видимое на текущем этаже.</summary>
    public void SelectAll()
    {
        Pick(Group.OfFloor(State, FloorId, d => IsVisible(d) && Where(d) is not null, _ => ShowBuilding));
        Status = Selection.Kind == SelectionKind.None ? Tr.T("На этаже нечего выделять.") : Tr.F($"Выделено: {Picked.Count}.");
    }

    // После отмены или удаления в группе остаётся только то, что есть в проекте.
    private bool KeepGroup()
    {
        var left = Group.In(State);
        if (left.Count != Group.Count) Pick(left);
        return true;
    }

    private bool DeleteGroup(Group g, string title) => Try(title, s => GroupCommands.Delete(s, g));

    // ---------- Буфер ----------

    public bool Copy()
    {
        if (Picked.Count == 0) { Status = Tr.T("Выделите устройства или объекты плана, чтобы скопировать их."); return false; }
        Clip = new(State, Picked);
        _pastes = 0;
        Status = Tr.F($"Скопировано: {Clip.Count}. Вставить — Ctrl+V, в том числе в другом открытом проекте.");
        return true;
    }

    public void Cut() { var g = Picked; if (Copy() && DeleteGroup(g, Tr.T("Вырезано"))) { _pastes = -1; Status = Tr.F($"Вырезано: {g.Count}. Вставить — Ctrl+V."); } }

    /// <summary>Копия рядом с исходной группой. Содержимое буфера не меняется.</summary>
    public void Duplicate()
    {
        if (Picked.Count == 0) { Status = Tr.T("Выделите устройства или объекты плана, чтобы повторить их."); return; }
        Insert(new(State, Picked), 1, 1, Tr.T("Копия группы"));
    }

    /// <summary>Вставляет скопированное: на том же этаже — рядом, на другом этаже или в другом проекте — в те же координаты.</summary>
    /// <param name="center">Куда поставить середину группы; null — по правилу выше.</param>
    public void Paste(Point2? center = null)
    {
        if (Clip is not { } c) { Status = Tr.T("Буфер пуст. Выделите устройства и нажмите Ctrl+C."); return; }
        if (center is { } at) { Insert(c, at.X - c.Center.X, at.Y - c.Center.Y, Tr.T("Вставка")); return; }
        double shift = c.ProjectId == State.Id && c.FloorId == FloorId ? ++_pastes : 0;
        Insert(c, shift, shift, Tr.T("Вставка"));
    }

    private void Insert(Clip c, double dx, double dy, string title)
    {
        Pasted? p = null;
        if (!Try(title, s => (p = c.Paste(s, FloorId, dx, dy)).State) || p is null) return;
        Tool = Tool.Select;
        Pick(p.Group);
        Status = string.Join(" ", Tr.Text(p.Notes).Prepend(Tr.F($"Вставлено: {p.Group.Count}{(p.Lines > 0 ? Tr.F($", линий: {p.Lines}") : "")}.")));
    }

    // ---------- Смена проекта ----------

    public ViewState Capture() => new(FloorId, View, WholeBuilding, CameraId, RouteHeight, CableTypeId, TrayTypeId, ShowUnderlay, ShowBuilding, ShowCoverage, ShowStatus,
        Phase, [.. Layers.Select(l => l.Visible)], EditionId, Selection, Group, Conflicts, Report, new(LastModels), Found);

    /// <summary>Показывает открытый проект таким, каким его оставили. Вид 3D включается последним: сцена строится один раз.</summary>
    public void Open(ProjectEditor editor, string? path, bool readOnly, ViewState? v)
    {
        View = CenterView.Plan;
        Report = null;
        EditionId = default;
        LastModels.Clear();
        Attach(editor, path);
        ReadOnly = readOnly;
        (WholeBuilding, RouteHeight, ShowUnderlay, ShowBuilding, ShowCoverage, ShowStatus, Phase) = v is null ? (false, 3, true, true, true, true, default)
            : (v.WholeBuilding, v.RouteHeight, v.Underlay, v.Building, v.Coverage, v.Status, v.Phase);
        for (int i = 0; i < Layers.Count; i++) Layers[i].Visible = v?.Layers[i] ?? true;
        if (v is null) return;
        if (State.Floors.ContainsKey(v.FloorId)) FloorId = v.FloorId;
        if (State.CableTypes.ContainsKey(v.CableTypeId)) CableTypeId = v.CableTypeId;
        if (v.TrayTypeId == default || State.TrayTypes.ContainsKey(v.TrayTypeId)) TrayTypeId = v.TrayTypeId;
        if (Editions.Any(x => x.Value == v.EditionId)) EditionId = v.EditionId;
        (Conflicts, Report) = (v.Conflicts, v.Report);
        foreach (var (type, m) in v.Models) LastModels[type] = m;
        if (v.Selection.Kind == SelectionKind.Group) Pick(v.Group); else Selection = v.Selection;
        CameraId = v.CameraId;
        Found = v.Found;
    }
}
