using System.Collections.Immutable;
using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Кто предложил правку. Показывается инженеру рядом с предложением.</summary>
public enum Origin { Rules, Model }

public enum Verdict { Pending, Accepted, Rejected }

/// <summary>
/// Предложение помощника. Проект оно не меняет: правка появляется только после принятия инженером.
/// Идентификатор предложения становится идентификатором нового объекта, поэтому черновик и принятая правка совпадают.
/// </summary>
/// <param name="Why">Основание: что прочитано или посчитано.</param>
public abstract record Suggestion(string Title, string Why, Origin Origin)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Verdict Verdict { get; init; }
    /// <summary>Инженер исправил предложение перед решением.</summary>
    public bool Corrected { get; init; }
    /// <summary>Порядок применения: масштаб, стены, проёмы и помещения, оборудование.</summary>
    public virtual int Step => 3;
    public abstract ProjectState Apply(ProjectState s);

    protected static string M(double v) => $"{v:0.##}";
    protected static Plan PlanOf(ProjectState s, Guid floor) => s.PlanOf(floor) ?? throw new DomainException("У этажа нет плана.");
}

/// <summary>Размер, прочитанный на плане. Точки в единицах плана.</summary>
public sealed record ScaleSuggestion(Guid FloorId, Point2 A, Point2 B, double Meters, string Why, Origin Origin)
    : Suggestion($"Масштаб по размеру {M(Meters)} м", Why, Origin)
{
    public override int Step => 0;
    public override ProjectState Apply(ProjectState s) => PlanGeometry.Calibrate(s, PlanOf(s, FloorId).Id, A, B, Meters);

    public ScaleSuggestion WithMeters(double meters) => meters > 0 && double.IsFinite(meters)
        ? this with { Meters = meters, Title = $"Масштаб по размеру {M(meters)} м", Corrected = true }
        : throw new DomainException("Размер должен быть больше нуля.");
}

/// <summary>Ещё один прочитанный размер: проверяет масштаб, но не меняет его. Точки в единицах плана.</summary>
public sealed record CheckSuggestion(Guid FloorId, Point2 A, Point2 B, double Meters, string Why, Origin Origin)
    : Suggestion($"Контрольный размер {M(Meters)} м", Why, Origin)
{
    public override int Step => 1;
    public override ProjectState Apply(ProjectState s) => PlanGeometry.AddCheck(s, PlanOf(s, FloorId).Id, A, B, Meters).State;

    public CheckSuggestion WithMeters(double meters) => meters > 0 && double.IsFinite(meters)
        ? this with { Meters = meters, Title = $"Контрольный размер {M(meters)} м", Corrected = true }
        : throw new DomainException("Размер должен быть больше нуля.");
}

/// <summary>Стена, проём, колонна, лестница или помещение. Точки в единицах плана: смена масштаба их не сдвигает.</summary>
public sealed record ObjectSuggestion(PlanObjectKind Kind, Guid FloorId, ImmutableArray<Point2> Points, string Name, string Why, Origin Origin)
    : Suggestion(Name.Length > 0 ? $"{PlanObject.KindName(Kind)}: {Name}" : PlanObject.KindName(Kind), Why, Origin)
{
    /// <summary>Высота, м; null — обычная для этого вида.</summary>
    public double? Height { get; init; }
    /// <summary>Толщина линии на плане в его единицах; null — обычная.</summary>
    public double? Thickness { get; init; }
    public override int Step => Kind == PlanObjectKind.Wall ? 1 : 2;

    public override ProjectState Apply(ProjectState s)
    {
        var plan = PlanOf(s, FloorId);
        var (next, id) = ProjectCommands.AddObject(s, Kind, FloorId, [.. Points.Select(plan.ToWorld)]);
        var o = next.PlanObjects[id] with { Id = Id };
        if (Name.Length > 0) o = o with { Name = Name };
        if (Height is { } h) o = h > 0 ? o with { Height = h } : throw new DomainException("Высота должна быть больше нуля.");
        if (Kind == PlanObjectKind.Wall && Thickness is { } t) o = o with { Size = Math.Clamp(Math.Round(t * plan.MetersPerUnit, 2), 0.05, 1) };
        return next with { PlanObjects = next.PlanObjects.Remove(id).Add(Id, o) };
    }

    public ObjectSuggestion Rename(string name) => this with { Name = name.Trim(), Title = name.Trim().Length > 0 ? $"{PlanObject.KindName(Kind)}: {name.Trim()}" : PlanObject.KindName(Kind), Corrected = true };
}

/// <summary>Новое устройство. Координаты в метрах.</summary>
public sealed record DeviceSuggestion(DeviceType Type, Guid FloorId, Point2 At, double Z, double RotationDeg, EquipmentModel? Model, string Title, string Why, Origin Origin)
    : Suggestion(Title, Why, Origin)
{
    public double TiltDeg { get; init; }
    public double? FocalMm { get; init; }
    public Guid? CabinetId { get; init; }

    public override ProjectState Apply(ProjectState s)
    {
        if (!s.Floors.ContainsKey(FloorId)) throw new DomainException("Этаж предложения удалён.");
        var (next, id) = ProjectCommands.AddDevice(s, Type, FloorId, At, Z);
        var d = next.Devices[id];
        d = d with { Id = Id, RotationDeg = RotationDeg, CabinetId = CabinetId is { } c && s.Devices.ContainsKey(c) ? c : null, Info = d.Info with { TiltDeg = TiltDeg, FocalMm = FocalMm } };
        next = next with { Devices = next.Devices.Remove(id).Add(Id, d) };
        if (Model is null) return next;
        next = EquipmentEditor.SetModel(next, Id, Model);
        // Выбор модели задаёт её обычный объектив; расчётный объектив предложения важнее.
        return FocalMm is null ? next : next with { Devices = next.Devices.SetItem(Id, next.Devices[Id] with { Info = next.Devices[Id].Info with { FocalMm = FocalMm } }) };
    }
}

/// <summary>Правка существующих данных: перенос, поворот, срок архива и другие команды.</summary>
public sealed record ChangeSuggestion(string Title, string Why, Origin Origin, Func<ProjectState, ProjectState> Change) : Suggestion(Title, Why, Origin)
{
    public override int Step => 4;
    public override ProjectState Apply(ProjectState s) => Change(s);
}

/// <summary>Набор предложений и решения инженера по каждому.</summary>
public sealed record SuggestionSet(string Title, ImmutableArray<Suggestion> Items, ImmutableArray<string> Notes)
{
    public int Pending => Items.Count(i => i.Verdict == Verdict.Pending);
    public IReadOnlyList<Suggestion> Accepted => [.. Items.Where(i => i.Verdict == Verdict.Accepted)];

    public SuggestionSet With(Suggestion s) => this with { Items = [.. Items.Select(i => i.Id == s.Id ? s : i)] };
    public SuggestionSet Decide(Guid id, Verdict v) => With(Items.Single(i => i.Id == id) with { Verdict = v });

    /// <summary>Состояние проекта с выбранными предложениями и причины, по которым остальные не подошли.</summary>
    /// <param name="strict">Не подошедшее предложение отменяет всю правку: проект не должен измениться наполовину.</param>
    public static (ProjectState State, IReadOnlyList<(Suggestion Item, string Reason)> Failed) Apply(ProjectState s, IEnumerable<Suggestion> items, bool strict = false)
    {
        var failed = new List<(Suggestion, string)>();
        var scaled = new HashSet<Guid>();
        foreach (var i in items.OrderBy(i => i.Step))
            // Масштаб этажа задаёт первый принятый размер, остальные его проверяют.
            try { s = i is ScaleSuggestion m && !scaled.Add(m.FloorId) ? new CheckSuggestion(m.FloorId, m.A, m.B, m.Meters, m.Why, m.Origin).Apply(s) : i.Apply(s); }
            catch (DomainException e) when (!strict) { failed.Add((i, e.Message)); }
            catch (DomainException e) { throw new DomainException($"{i.Title}: {e.Message}"); }
        return (s, failed);
    }

    /// <summary>Записывает принятые предложения одной правкой, которую можно отменить.</summary>
    public void Commit(ProjectEditor editor)
    {
        var items = Accepted;
        if (items.Count == 0) return;
        // Калибровка меняет координаты всего плана, поэтому сдвиг закреплённых участков при ней не считается правкой трассы.
        editor.Execute(items.Count == 1 ? $"Принято предложение: {items[0].Title}" : $"Принято предложений: {items.Count}",
            s => Apply(s, items, strict: true).State, movesPins: items.Any(i => i is ScaleSuggestion));
    }
}
