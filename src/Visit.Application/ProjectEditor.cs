using System.Collections.Immutable;
using Visit.Core;

namespace Visit.Application;

/// <summary>Значение до и после правки, м; null — строки не было или она удалена.</summary>
public sealed record ValueChange(string Name, double? Before, double? After)
{
    public double Delta => (After ?? 0) - (Before ?? 0);
}

/// <summary>Правка затрагивает закреплённые участки. Состояние проекта не изменено.</summary>
public sealed class PinConflictException(IReadOnlyList<RouteSegment> segments) : Exception("Правка меняет закреплённые участки.")
{
    public IReadOnlyList<RouteSegment> Segments => segments;
}

/// <summary>Правки проекта с отменой, повтором и описанием пересчитанных величин.</summary>
public sealed class ProjectEditor
{
    private const int HistoryLimit = 500;
    private readonly List<(string Title, ProjectState State)> _undo = [];
    private readonly Stack<(string Title, ProjectState State)> _redo = new();
    private ProjectState _saved;
    private ProjectState? _previewBase;

    public ProjectEditor(ProjectState state, bool dirty = false)
    {
        State = state;
        _saved = dirty ? state with { } : state;
        Result = Calculator.Calculate(state);
    }

    public ProjectState State { get; private set; }
    public ProjectResult Result { get; private set; }
    public string LastChange { get; private set; } = "";

    /// <summary>Величины, изменённые последней правкой, отменой или повтором.</summary>
    public IReadOnlyList<ValueChange> LastValues { get; private set; } = [];

    public bool IsPreview => _previewBase is not null;
    public bool IsDirty => !ReferenceEquals(State, _saved);
    public string? UndoTitle => _undo.Count > 0 ? _undo[^1].Title : null;
    public string? RedoTitle => _redo.TryPeek(out var r) ? r.Title : null;

    public event Action? Changed;

    /// <param name="movesPins">Правка меняет координаты всего плана (калибровка, поворот) и не проверяется на сдвиг закреплённых участков.</param>
    /// <exception cref="PinConflictException">Правка сдвинула бы закреплённый участок. Проект не изменён.</exception>
    public void Execute(string title, Func<ProjectState, ProjectState> change, bool movesPins = false)
    {
        CancelPreview();
        Execute(title, State, change, movesPins);
    }

    /// <summary>Повторяет правку после согласия инженера: открепляет участки из конфликта одной операцией с самой правкой.</summary>
    public void ExecuteUnpinning(string title, Func<ProjectState, ProjectState> change, PinConflictException conflict)
    {
        CancelPreview();
        Execute(title, conflict.Segments.Aggregate(State, (s, x) => RouteEditor.SetPinned(s, x.Id, false)), change, movesPins: false);
    }

    private void Execute(string title, ProjectState from, Func<ProjectState, ProjectState> change, bool movesPins)
    {
        // Оборудование внутри шкафа перемещается вместе с ним.
        var next = EquipmentEditor.FollowCabinet(from, change(from));
        if (!movesPins && RouteEditor.BrokenPins(from, next) is { Count: > 0 } broken) throw new PinConflictException(broken);
        if (ReferenceEquals(next, State)) return;
        var before = State;
        Push(title, before);
        Apply(next, before, title);
    }

    /// <summary>Показывает незавершённую правку (перетаскивание) без записи в историю.</summary>
    public void Preview(Func<ProjectState, ProjectState> change)
    {
        _previewBase ??= State;
        Apply(EquipmentEditor.FollowCabinet(_previewBase, change(_previewBase)), _previewBase, "");
    }

    public void CommitPreview(string title)
    {
        if (_previewBase is not { } before) return;
        _previewBase = null;
        if (ReferenceEquals(before, State)) return;
        Push(title, before);
        Apply(State, before, title);
    }

    public void CancelPreview()
    {
        if (_previewBase is not { } before) return;
        _previewBase = null;
        Apply(before, before, "");
    }

    public void Undo()
    {
        CancelPreview();
        if (_undo.Count == 0) return;
        var (title, state) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push((title, State));
        Apply(WithRecords(state), State, $"Отменено: {title}");
    }

    public void Redo()
    {
        CancelPreview();
        if (!_redo.TryPop(out var r)) return;
        _undo.Add((r.Title, State));
        Apply(WithRecords(r.State), State, $"Повторено: {r.Title}");
    }

    /// <summary>Записывает факт: утверждение, выпуск или решение инженера. Отмена правок его не убирает.</summary>
    public void Record(string title, Func<ProjectState, ProjectState> change)
    {
        CancelPreview();
        var next = change(State);
        State = next;
        LastChange = title;
        LastValues = [];
        Changed?.Invoke();
    }

    // Без новых записей возвращается то же состояние: иначе отмена до сохранённого вида считалась бы несохранённой правкой.
    private ProjectState WithRecords(ProjectState s) => ReferenceEquals(s.Revisions, State.Revisions) && ReferenceEquals(s.Releases, State.Releases) && ReferenceEquals(s.Decisions, State.Decisions) ? s : s with { Revisions = State.Revisions, Releases = State.Releases, Decisions = State.Decisions, Attachments = State.Revisions.Values.Select(r => r.Proposal.LogoId).OfType<Guid>().Where(State.Attachments.ContainsKey).Aggregate(s.Attachments, (a, id) => a.SetItem(id, State.Attachments[id])) };

    public void MarkSaved(ProjectState saved)
    {
        _saved = saved;
        Changed?.Invoke();
    }

    private void Push(string title, ProjectState before)
    {
        _undo.Add((title, before));
        if (_undo.Count > HistoryLimit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    private void Apply(ProjectState next, ProjectState before, string title)
    {
        var old = Calculator.Calculate(before);
        State = next;
        Result = Calculator.Calculate(next);
        LastChange = title.Length == 0 ? "" : Describe(title, old, Result);
        if (title.Length > 0) LastValues = Compare(old, Result);
        Changed?.Invoke();
    }

    private static List<ValueChange> Compare(ProjectResult old, ProjectResult now)
    {
        var rows = new List<ValueChange>();
        void Add(string name, double? a, double? b)
        {
            if (a is null != b is null || Math.Abs((a ?? 0) - (b ?? 0)) > 0.0005) rows.Add(new(name, a, b));
        }
        var before = old.Lines.ToDictionary(l => l.Line.Id);
        var after = now.Lines.ToDictionary(l => l.Line.Id);
        foreach (var l in now.Lines.Concat(old.Lines.Where(l => !after.ContainsKey(l.Line.Id))))
        {
            before.TryGetValue(l.Line.Id, out var a);
            after.TryGetValue(l.Line.Id, out var b);
            Add($"{l.Line.Name}, чистая длина", a?.Net, b?.Net);
            Add($"{l.Line.Name}, с запасом", a?.Total, b?.Total);
        }
        Add("Лотки, всего", old.TrayLength, now.TrayLength);
        Add("Кабель, чистая длина", old.Net, now.Net);
        Add("Кабель, с запасом", old.Total, now.Total);
        return rows;
    }

    private static string Describe(string title, ProjectResult old, ProjectResult now)
    {
        var before = old.Lines.ToDictionary(l => l.Line.Id);
        var changed = now.Lines
            .Where(l => before.TryGetValue(l.Line.Id, out var o) && Math.Abs(o.Total - l.Total) > 0.0005)
            .Select(l => $"{l.Line.Name}: {before[l.Line.Id].Total:0.##} → {l.Total:0.##} м").ToList();
        if (Math.Abs(old.Total - now.Total) <= 0.0005 && changed.Count == 0) return title;
        if (changed.Count > 4) changed = [.. changed.Take(4), $"и ещё {changed.Count - 4}"];
        changed.Add($"всего: {old.Total:0.##} → {now.Total:0.##} м");
        return $"{title}. Пересчитано — {string.Join("; ", changed)}";
    }
}

/// <summary>Куда поставить страницу PDF.</summary>
/// <param name="Page">Номер страницы с нуля.</param>
/// <param name="FloorId">Этаж проекта; null — новый этаж с этими названием и отметкой.</param>
public sealed record PageTarget(int Page, double Width, double Height, Guid? FloorId, string Name = "", double Elevation = 0);

/// <summary>Правки, не связанные с графом трасс.</summary>
public static class ProjectCommands
{
    public static string TypeName(DeviceType t) => EquipmentEditor.TypeName(t);

    public static (ProjectState State, Guid Id) AddDevice(ProjectState s, DeviceType type, Guid floorId, Point2 at, double z)
    {
        var same = s.Devices.Values.Where(d => d.Type == type).ToList();
        int number = same.Count == 0 ? 1 : same.Max(d => d.Number) + 1;
        var device = new Device(Guid.NewGuid(), type, number, $"{TypeName(type)} {number}", floorId, at.X, at.Y, z);
        return (s with { Devices = s.Devices.Add(device.Id, device) }, device.Id);
    }

    /// <summary>Ставит камеры выбранного варианта расстановки. Номера продолжают нумерацию проекта.</summary>
    public static ProjectState AddCameras(ProjectState s, Guid floorId, LayoutVariant v)
    {
        foreach (var p in v.Cameras)
        {
            (s, var id) = AddDevice(s, DeviceType.Camera, floorId, p.At, p.Z);
            s = EquipmentEditor.SetModel(s, id, v.Model);
            var d = s.Devices[id];
            s = s with { Devices = s.Devices.SetItem(id, d with { RotationDeg = p.RotationDeg, Info = d.Info with { TiltDeg = p.TiltDeg, FocalMm = p.FocalMm } }) };
        }
        return s;
    }

    public static (ProjectState State, Guid Id) AddFloor(ProjectState s, string name, double elevation, Guid? buildingId = null)
    {
        var building = buildingId is { } id ? s.Buildings[id] : s.Buildings.Values.MinBy(b => b.Order)!;
        var floor = new Floor(Guid.NewGuid(), building.Id, name, s.Floors.Values.Max(f => f.Order) + 1, elevation);
        return (s with { Floors = s.Floors.Add(floor.Id, floor) }, floor.Id);
    }

    /// <summary>Новое здание или территория вместе с первым этажом.</summary>
    public static (ProjectState State, Guid FloorId) AddBuilding(ProjectState s, string name, string floorName, double elevation)
    {
        var b = new Building(Guid.NewGuid(), name, s.Buildings.Values.Max(x => x.Order) + 1);
        return AddFloor(s with { Buildings = s.Buildings.Add(b.Id, b) }, floorName, elevation, b.Id);
    }

    /// <summary>Удаляет этаж, только если на нём ничего нет.</summary>
    public static ProjectState DeleteFloor(ProjectState s, Guid floorId)
    {
        if (s.Floors.Count == 1) throw new DomainException("В проекте должен остаться хотя бы один этаж.");
        if (s.Devices.Values.Any(d => d.FloorId == floorId) || s.Nodes.Values.Any(n => n.FloorId == floorId) || s.PlanObjects.Values.Any(o => o.FloorId == floorId))
            throw new DomainException("На этаже есть устройства, трассы или геометрия. Сначала удалите их.");
        var building = s.Floors[floorId].BuildingId;
        if (s.PlanOf(floorId) is { } plan) s = s with { Plans = s.Plans.Remove(plan.Id) };
        s = (s with { Floors = s.Floors.Remove(floorId) }).WithoutUnusedFiles();
        return s.Floors.Values.Any(f => f.BuildingId == building) ? s : s with { Buildings = s.Buildings.Remove(building) };
    }

    public static (ProjectState State, Guid Id) AddObject(ProjectState s, PlanObjectKind kind, Guid floorId, IReadOnlyList<Point2> points)
    {
        if (kind == PlanObjectKind.WifiPoint)
        {
            var point = new PlanObject(Guid.NewGuid(), floorId, kind, $"{PlanObject.KindName(kind)} {s.PlanObjects.Values.Count(o => o.Kind == kind) + 1}", [points[0]], 1.2, 0);
            return (s with { PlanObjects = s.PlanObjects.Add(point.Id, point) }, point.Id);
        }
        if (points.Count < 2 || points[0].DistanceTo(points[1]) < 0.01) throw new DomainException("Укажите две разные точки.");
        bool line = kind is PlanObjectKind.Wall or PlanObjectKind.Door or PlanObjectKind.Window or PlanObjectKind.Passage;
        if (!line && points.Count == 2)
        {
            // Две точки по диагонали задают прямоугольник.
            var (a, b) = (points[0], points[1]);
            points = [a, new(b.X, a.Y), b, new(a.X, b.Y)];
        }
        if (!line && Shapes.Area(points) < 1e-4) throw new DomainException("Площадь фигуры равна нулю.");
        if (kind is PlanObjectKind.Door or PlanObjectKind.Window)
        {
            var wall = s.PlanObjects.Values.Where(o => o.FloorId == floorId && o.Kind == PlanObjectKind.Wall).MinBy(o => Shapes.DistanceTo(points[0], o.Points[0], o.Points[1]));
            if (wall is null || Shapes.DistanceTo(points[0], wall.Points[0], wall.Points[1]) > 0.5) throw new DomainException("Проём ставится на стене. Сначала начертите стену или щёлкните ближе к ней.");
            points = [Shapes.Project(points[0], wall.Points[0], wall.Points[1]), Shapes.Project(points[1], wall.Points[0], wall.Points[1])];
            if (points[0].DistanceTo(points[1]) < 0.01) throw new DomainException("Укажите ширину проёма вдоль стены.");
        }
        var item = NewObject(kind, floorId, s.PlanObjects.Values.Count(o => o.Kind == kind) + 1, [.. points.Take(line ? 2 : points.Count)]);
        return (s with { PlanObjects = s.PlanObjects.Add(item.Id, item) }, item.Id);
    }

    /// <summary>Предмет плана с обычными размерами своего вида.</summary>
    internal static PlanObject NewObject(PlanObjectKind kind, Guid floorId, int number, ImmutableArray<Point2> points)
    {
        var (height, size) = kind switch
        {
            PlanObjectKind.Wall => (3.0, 0.2), PlanObjectKind.Door => (2.1, 0.0), PlanObjectKind.Window => (2.4, 0.0), PlanObjectKind.Passage => (3.0, 0.5), PlanObjectKind.Obstacle => (2.0, 0.0), PlanObjectKind.Zone => (1.5, 0.0), _ => (3.0, 0.0),
        };
        return new(Guid.NewGuid(), floorId, kind, $"{PlanObject.KindName(kind)} {number}", points, height, size);
    }

    /// <summary>Номер этажа внутри здания; при нескольких зданиях — с номером здания.</summary>
    public static string FloorCode(ProjectState s, Guid floorId)
    {
        var f = s.Floors[floorId];
        int floor = s.Floors.Values.Count(o => o.BuildingId == f.BuildingId && o.Order <= f.Order);
        return s.Buildings.Count == 1 ? $"{floor}" : $"{s.Buildings.Values.Count(b => b.Order <= s.Buildings[f.BuildingId].Order)}.{floor}";
    }

    /// <summary>Сдвигает объект плана целиком.</summary>
    public static ProjectState MoveObject(ProjectState s, Guid id, double dx, double dy)
    {
        var o = s.PlanObjects[id];
        return s with { PlanObjects = s.PlanObjects.SetItem(id, o with { Points = [.. o.Points.Select(p => new Point2(p.X + dx, p.Y + dy))] }) };
    }

    /// <summary>Длина стены или проёма либо ширина и глубина прямоугольника. Первая точка остаётся на месте.</summary>
    public static ProjectState ResizeObject(ProjectState s, Guid id, double width, double? depth)
    {
        if (!(double.IsFinite(width) && width > 0) || depth is { } d && !(double.IsFinite(d) && d > 0)) throw new DomainException("Размер должен быть больше нуля.");
        var o = s.PlanObjects[id];
        var a = o.Points[0];
        Point2 Along(Point2 to, double length) { double k = length / a.DistanceTo(to); return new(a.X + (to.X - a.X) * k, a.Y + (to.Y - a.Y) * k); }
        if (o.IsLine) return s with { PlanObjects = s.PlanObjects.SetItem(id, o with { Points = [a, Along(o.Points[1], width)] }) };
        if (!IsRectangle(o) || depth is null) throw new DomainException("Размеры задаются только для прямоугольника. Многоугольник начертите заново.");
        Point2 b = Along(o.Points[1], width), c = Along(o.Points[3], depth.Value);
        return s with { PlanObjects = s.PlanObjects.SetItem(id, o with { Points = [a, b, new(b.X + c.X - a.X, b.Y + c.Y - a.Y), c] }) };
    }

    public static bool IsRectangle(PlanObject o)
    {
        if (o.IsLine || o.Points.Length != 4) return false;
        var p = o.Points;
        double ux = p[1].X - p[0].X, uy = p[1].Y - p[0].Y, vx = p[3].X - p[0].X, vy = p[3].Y - p[0].Y;
        return Math.Abs(ux * vx + uy * vy) < 1e-6 * p[0].DistanceTo(p[1]) * p[0].DistanceTo(p[3]) + 1e-12 && p[2].DistanceTo(new(p[1].X + vx, p[1].Y + vy)) < 1e-6;
    }

    /// <summary>Маркировка «система-этаж-номер» для всех линий; номера идут по порядку внутри системы.</summary>
    public static ProjectState MarkLines(ProjectState s)
    {
        var next = new Dictionary<SystemKind, int>();
        var lines = s.Lines.ToBuilder();
        foreach (var l in s.Lines.Values.OrderBy(l => l.Number))
        {
            var k = Systems.Of(s, l);
            int n = next[k] = next.GetValueOrDefault(k) + 1;
            var end = s.Devices[l.FromDeviceId].Type is DeviceType.Cabinet or DeviceType.Switch ? l.ToDeviceId : l.FromDeviceId;
            lines[l.Id] = l with { Name = $"{Systems.Code(k)}-{FloorCode(s, s.Devices[end].FloorId)}-{n:000}" };
        }
        return s with { Lines = lines.ToImmutable() };
    }

    /// <summary>Ручная поправка к строке ведомости; ноль убирает поправку.</summary>
    public static ProjectState SetAdjustment(ProjectState s, MaterialRow row, double delta, string note)
    {
        var old = s.Adjustments.Values.FirstOrDefault(a => a.Key == row.Key);
        if (old is not null) s = s with { Adjustments = s.Adjustments.Remove(old.Id) };
        if (delta == 0) return s;
        var a = new MaterialAdjustment(old?.Id ?? Guid.NewGuid(), row.Key, delta, row.Calculated, note);
        return s with { Adjustments = s.Adjustments.Add(a.Id, a) };
    }

    /// <summary>
    /// Ставит подложку на этаж, заменяя прежнюю. До калибровки действует условный масштаб:
    /// для PDF — 1:100, для изображения — ширина 50 м.
    /// </summary>
    public static ProjectState SetPlan(ProjectState s, Guid floorId, Attachment file, PlanKind kind, int page, double width, double height, double? metersPerUnit = null)
    {
        if (s.PlanOf(floorId) is { } old) s = s with { Plans = s.Plans.Remove(old.Id) };
        if (s.Attachments.Values.FirstOrDefault(a => a.Sha256 == file.Sha256 && a.Data is not null) is { } same) file = same;
        double scale = kind == PlanKind.Pdf ? 0.0254 / 72 * 100 : 50 / width;
        var plan = new Plan(Guid.NewGuid(), floorId, file.Id, kind, page, width, height, scale, 0, 0, 0, null);
        // У чертежа единицы записаны в файле, поэтому масштаб известен сразу; его всё равно стоит сверить контрольным размером.
        if (metersPerUnit is { } unit) plan = plan with { MetersPerUnit = unit, Calibration = new(new(0, 0), new(width, 0), width * unit) };
        return (s with { Plans = s.Plans.Add(plan.Id, plan), Attachments = s.Attachments.SetItem(file.Id, file) }).WithoutUnusedFiles();
    }

    /// <summary>Ставит страницы одного PDF на этажи. Новые этажи добавляются в здание building.</summary>
    /// <returns>Этажи в порядке страниц.</returns>
    public static (ProjectState State, IReadOnlyList<Guid> Floors) SetPages(ProjectState s, Attachment file, Guid building, IReadOnlyList<PageTarget> pages)
    {
        if (pages.Count == 0) throw new DomainException("Не выбрана ни одна страница.");
        if (pages.Where(p => p.FloorId is not null).GroupBy(p => p.FloorId).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new DomainException($"На «{s.FloorTitle(twice.Key!.Value)}» выбрано несколько страниц: {string.Join(", ", twice.Select(p => p.Page + 1))}. На этаже может быть один план.");
        var floors = new List<Guid>();
        foreach (var p in pages)
        {
            if (p.FloorId is not { } floor)
            {
                if (string.IsNullOrWhiteSpace(p.Name)) throw new DomainException($"Страница {p.Page + 1}: укажите название нового этажа.");
                (s, floor) = AddFloor(s, p.Name.Trim(), p.Elevation, building);
            }
            s = SetPlan(s, floor, file, PlanKind.Pdf, p.Page, p.Width, p.Height);
            floors.Add(floor);
        }
        return (s, floors);
    }
}
