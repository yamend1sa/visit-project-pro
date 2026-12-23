namespace Visit.Core;

public enum Severity { Critical, Warning, Advice, NotChecked }
public enum IssueTarget { None, Device, Segment, Line, PlanObject, Plan, Estimate }

/// <summary>Вид замечания, для которого программа предлагает исправление.</summary>
public enum IssueCode { None, PoeBudget, PortPower, PortDeficit, DuplicateIp, ArchiveShort, UpsShort, RackShort, NoModel, EstimateMissing, EstimateQuantity, EstimateDuplicate, EstimateStale, EstimatePrice, EstimateRule }

/// <summary>Замечание с фактом, пределом и источником правила.</summary>
public sealed record Issue(Severity Severity, string Object, string Reason, string Fact, string Limit, string Source, IssueTarget Target, Guid Id, Guid? FloorId, IssueCode Code = IssueCode.None)
{
    /// <summary>Порт устройства, к которому относится замечание.</summary>
    public int? Port { get; init; }
    /// <summary>Строка сметы, к которой относится замечание. Id — вариант сметы.</summary>
    public string? RowKey { get; init; }
    /// <summary>Проверка не обязательна для выпуска: достаточно решения инженера.</summary>
    public bool Optional { get; init; }
    /// <summary>Записанное решение инженера.</summary>
    public string Decision { get; init; } = "";
    /// <summary>Узнаёт замечание после пересчёта. Новый факт или предел требует нового решения.</summary>
    public string Key => $"{Severity}|{Object}|{Reason}|{Fact}|{Limit}";
    public string SeverityName => Severity switch { Severity.Critical => "Критическая ошибка", Severity.Warning => "Предупреждение", Severity.Advice => "Рекомендация", _ => "Проверка не выполнена" };
}

/// <summary>Проверка проекта целиком: все здания, этажи и системы независимо от того, что видно на экране.</summary>
public static class ProjectCheck
{
    public static IReadOnlyList<Issue> Run(ProjectState s, ProjectResult result, IReadOnlyList<MaterialRow> materials, IReadOnlyList<(CableType Cable, CutPlan Plan)> cutting)
    {
        var list = new List<Issue>();
        // По общему участку идут сотни линий: препятствие ищется один раз на участок и только там, где они есть.
        var guarded = s.Floors.Keys.Where(f => AutoRoute.Obstacles(s, f).Any()).ToHashSet();
        var crossed = new Dictionary<Guid, PlanObject?>();
        foreach (var l in result.Lines)
        {
            if (l.Warning is not null)
                list.Add(new(Severity.Critical, $"Линия {l.Line.Name}", "Длина подключения (трасса и концы, без процента закупки) больше допустимой", $"{l.Net + l.Ends:0.##} м", $"{s.CableTypes[l.Line.CableTypeId].MaxLength:0.##} м",
                    s.CableTypes[l.Line.CableTypeId].LimitSource ?? "справочник кабелей", IssueTarget.Line, l.Line.Id, l.FloorId));
            if (Zone(l.Line) is { } zone)
                list.Add(new(Severity.Critical, $"Линия {l.Line.Name}", $"Трасса проходит через препятствие «{zone.Name}»", "пересекает", "запрещено", "геометрия плана", IssueTarget.Line, l.Line.Id, zone.FloorId));
        }
        foreach (var t in result.Trays)
        {
            var floor = s.Nodes[s.Segments[t.SegmentId].NodeA].FloorId;
            if (t.Overfilled)
                list.Add(new(Severity.Critical, $"{t.Name} ({t.Type!.Name})", $"Лоток переполнен, нужно сечение {t.Required:0} мм²{(t.Suggested is { } g ? $", подходит «{g.Name}»" : ", в справочнике подходящего нет")}",
                    $"{t.Fill:0.##} %", $"{t.Type.FillLimit:0.##} %", "справочник лотков", IssueTarget.Segment, t.SegmentId, floor));
            else if (t.Fill is null && t.Cables.Count > 0)
                list.Add(new(Severity.NotChecked, t.Name, t.Type is null ? "Заполнение: не задан тип лотка" : "Заполнение: у кабеля не задано сечение", "нет данных", "", "", IssueTarget.Segment, t.SegmentId, floor));
        }
        foreach (var f in s.Floors.Values.Where(f => s.PlanOf(f.Id) is null && s.Segments.Values.Any(x => s.Nodes[x.NodeA].FloorId == f.Id && !Calculator.IsVertical(s, x))))
            list.Add(new(Severity.NotChecked, $"План: {s.FloorTitle(f.Id)}", "План не загружен, длины участков предварительные", "нет плана", "", "", IssueTarget.Plan, f.Id, f.Id));
        foreach (var p in s.Plans.Values)
        {
            if (p.Calibration is null) list.Add(new(Severity.NotChecked, $"План: {s.FloorTitle(p.FloorId)}", "Масштаб не подтверждён", "нет калибровки", "", "", IssueTarget.Plan, p.Id, p.FloorId));
            foreach (var c in p.Checks.Where(p.IsOutOfTolerance))
                list.Add(new(Severity.Critical, $"План: {s.FloorTitle(p.FloorId)}", $"Масштаб расходится с размером {c.LengthMeters:0.###} м", $"{p.Deviation(c):0.##} %", $"{PlanGeometry.ScaleTolerancePercent} %", "Р02", IssueTarget.Plan, p.Id, p.FloorId));
        }
        foreach (var (cable, plan) in cutting)
            foreach (var (line, reason) in plan.Unplaced)
                list.Add(new(Severity.Critical, $"Линия {line.Name}", $"Раскрой «{cable.Name}»: {reason}", $"{line.Length:0.##} м", "", "раскрой", IssueTarget.Line, result.Lines.First(l => l.Line.Name == line.Name).Line.Id, null));
        foreach (var m in materials.Where(m => m.NeedsReview))
            list.Add(new(Severity.Warning, m.Name, "Основание изменилось после ручной поправки", $"{m.Calculated:0.##} {m.Unit}", "", "ведомость материалов", IssueTarget.None, default, null));
        foreach (var g in s.Lines.Values.GroupBy(l => l.Name).Where(g => g.Count() > 1))
            list.Add(new(Severity.Warning, $"Маркировка {g.Key}", "Повторяется у нескольких линий", $"{g.Count()} линии", "1", "журнал", IssueTarget.Line, g.First().Id, null));
        list.AddRange(EngineeringCheck.Run(s));
        var connected = s.Lines.Values.SelectMany(l => new[] { l.FromDeviceId, l.ToDeviceId }).ToHashSet();
        var linked = s.Links.Values.SelectMany(k => new[] { k.A.DeviceId, k.B.DeviceId }).ToHashSet();
        foreach (var d in s.Devices.Values.Where(d => !connected.Contains(d.Id) && d.CabinetId is null && d.IsActive() && !linked.Contains(d.Id)).OrderBy(d => d.Name))
            list.Add(new(Severity.Advice, d.Name, "Устройство не подключено ни к одной линии", "0 линий", "", "", IssueTarget.Device, d.Id, d.FloorId));
        foreach (var v in s.Estimates.Values.OrderBy(v => v.Order)) list.AddRange(EstimateCheck.Run(s, v, Estimator.Calculate(s, result, materials, cutting, v)));
        return [.. list.OrderBy(i => i.Severity)];

        PlanObject? Zone(CableLine l)
        {
            foreach (var p in l.Path)
            {
                if (!crossed.TryGetValue(p.SegmentId, out var zone))
                {
                    var x = s.Segments[p.SegmentId];
                    var floor = s.Nodes[x.NodeA].FloorId;
                    zone = guarded.Contains(floor) && !Calculator.IsVertical(s, x) ? AutoRoute.FirstObstacle(s, floor, s.Position(x.NodeA).Xy, s.Position(x.NodeB).Xy) : null;
                    crossed.Add(p.SegmentId, zone);
                }
                if (zone is not null) return zone;
            }
            return null;
        }
    }
}
