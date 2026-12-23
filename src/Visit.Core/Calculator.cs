namespace Visit.Core;

/// <summary>Длины линии, м. Run — участки по плану и наклонные, Vertical — подъёмы и спуски.</summary>
public sealed record LineResult(
    CableLine Line, string From, string To, string Cable, Guid FloorId,
    double Run, double Vertical, double Percent, double PercentSlack, double EndA, double EndB, double Individual,
    bool Preliminary, string? Warning)
{
    public double Net => Run + Vertical;
    public double Ends => EndA + EndB;
    public double Total => Net + PercentSlack + Ends + Individual;
}

/// <summary>Физический участок лотка: одна строка независимо от числа кабелей.</summary>
/// <param name="Fill">Заполнение сечения, %; null, если не задан тип лотка или сечение кабеля.</param>
/// <param name="Required">Требуемое сечение с учётом предела заполнения, мм².</param>
public sealed record TrayResult(Guid SegmentId, string Name, string Floor, double Length, double HeightA, double HeightB, IReadOnlyList<string> Cables,
    TrayType? Type, double? Fill, double? Required, TrayType? Suggested)
{
    public bool Overfilled => Fill is { } f && f > Type!.FillLimit + 1e-9;
}

public sealed record ProjectResult(IReadOnlyList<LineResult> Lines, IReadOnlyList<TrayResult> Trays, IReadOnlyList<(string Floor, double Net)> Floors)
{
    public double TrayLength => Trays.Sum(t => t.Length);
    public double Net => Lines.Sum(l => l.Net);
    public double Total => Lines.Sum(l => l.Total);
    public bool Preliminary => Lines.Any(l => l.Preliminary);
}

public static class Calculator
{
    /// <summary>
    /// Версия правил расчёта длин, материалов и смет. Увеличить, если те же исходные данные дают другие итоги:
    /// тогда при открытии прежних файлов пользователь увидит «было → стало».
    /// </summary>
    public const int Version = 1;

    private const double VerticalTolerance = 1e-6;

    public static double SegmentLength(ProjectState s, RouteSegment seg)
    {
        if (seg.FixedLength is { } given) return given;
        var (a, za) = Absolute(s, seg.NodeA);
        var (b, zb) = Absolute(s, seg.NodeB);
        // У этажей свои системы координат плана, поэтому в межэтажном переходе считается только перепад отметок.
        double plan = IsShaft(s, seg) ? 0 : a.DistanceTo(b), dz = zb - za;
        // Наклонный участок: перепад высот входит в длину один раз, через гипотенузу.
        return Math.Sqrt(plan * plan + dz * dz);
    }

    public static double PlanLength(ProjectState s, RouteSegment seg) =>
        IsShaft(s, seg) ? 0 : s.Position(seg.NodeA).Xy.DistanceTo(s.Position(seg.NodeB).Xy);

    /// <summary>Участок соединяет разные этажи или корпуса.</summary>
    public static bool IsShaft(ProjectState s, RouteSegment seg) => s.Nodes[seg.NodeA].FloorId != s.Nodes[seg.NodeB].FloorId;

    public static bool IsVertical(ProjectState s, RouteSegment seg) =>  PlanLength(s, seg) < VerticalTolerance;

    public static double EndSlack(ProjectState s, Device d) => d.Type switch
    {
        DeviceType.Camera => s.Slack.Camera,
        DeviceType.Cabinet => s.Slack.Cabinet,
        DeviceType.Socket => s.Slack.Socket,
        DeviceType.AccessPoint => s.Slack.AccessPoint,
        // Коммутатор в шкафу: действует одно выбранное правило, запасы не складываются.
        DeviceType.Switch when d.CabinetId is not null && d.SwitchRule == SwitchSlackRule.AsCabinet => s.Slack.Cabinet,
        DeviceType.Switch => s.Slack.Switch,
        _ => s.Slack.Other,
    };

    public static LineResult Calculate(ProjectState s, CableLine line)
    {
        double run = 0, vertical = 0;
        bool preliminary = false;
        foreach (var pass in line.Path)
        {
            var seg = s.Segments[pass.SegmentId];
            // Заданная инженером длина перехода — это путь, а не перепад высот.
            if (seg.FixedLength is { } given) run += given;
            else if (IsVertical(s, seg)) vertical += SegmentLength(s, seg);
            else
            {
                run += SegmentLength(s, seg);
                preliminary |= s.PlanOf(s.Nodes[seg.NodeA].FloorId) is not { ScaleConfirmed: true };
            }
        }

        Device from = s.Devices[line.FromDeviceId], to = s.Devices[line.ToDeviceId];
        var cable = s.CableTypes[line.CableTypeId];
        double net = run + vertical;
        double endA = line.EndA ?? EndSlack(s, from), endB = line.EndB ?? EndSlack(s, to);
        double percent = line.Percent ?? cable.Percent ?? s.Slack.Percent;
        double individual = 0;
        switch (line.Mode ?? s.Slack.Mode)
        {
            case SlackMode.Percent: endA = endB = 0; break;
            case SlackMode.Fixed: percent = 0; break;
            case SlackMode.Individual: endA = endB = 0; percent = line.Percent ?? 0; individual = line.IndividualSlack; break;
        }

        // С пределом подключения сравнивается прокладываемый кабель; процентный запас закупается, но не прокладывается.
        double laid = net + endA + endB;
        string? warning = cable.MaxLength is { } max && laid > max + 1e-9
            ? $"{laid:0.##} м (трасса и концы) больше {max:0.##} м: {cable.LimitSource ?? cable.Name}"
            : null;

        return new(line, from.Name, to.Name, cable.Name, from.FloorId, run, vertical, percent, net * percent / 100,
            endA, endB, individual, preliminary, warning);
    }

    public static ProjectResult Calculate(ProjectState s) => new(
        [.. s.Lines.Values.OrderBy(l => l.Number).Select(l => Calculate(s, l))],
        Trays(s),
        [.. s.Lines.Values.SelectMany(l => l.Path).Select(p => s.Segments[p.SegmentId])
            .GroupBy(x => IsShaft(s, x) ? "Переходы" : s.FloorTitle(s.Nodes[x.NodeA].FloorId)).OrderBy(g => g.Key == "Переходы").ThenBy(g => g.Key, StringComparer.CurrentCulture)
            .Select(g => (g.Key, g.Sum(x => SegmentLength(s, x))))]);

    private static List<TrayResult> Trays(ProjectState s)
    {
        var cables = s.Lines.Values.OrderBy(l => l.Number)
            .SelectMany(l => l.Path.Select(p => p.SegmentId).Distinct().Select(id => (id, l.Name))).ToLookup(p => p.id, p => p.Name);
        var passes = s.Lines.Values.SelectMany(l => l.Path.Select(p => (p.SegmentId, l.CableTypeId))).ToLookup(p => p.SegmentId, p => p.CableTypeId);
        return [.. s.Segments.Values.Where(x => x.Kind == SegmentKind.Tray)
            .Select(x => (Seg: x, Floor: s.Floors[s.Nodes[x.NodeA].FloorId], At: s.Position(x.NodeA).Xy))
            .OrderBy(t => t.Floor.Order).ThenBy(t => t.At.X).ThenBy(t => t.At.Y).ThenBy(t => t.Seg.Id)
            .Select((t, i) =>
            {
                var (type, fill, required, suggested) = Fill(s, t.Seg, passes[t.Seg.Id]);
                return new TrayResult(t.Seg.Id, $"Лоток {i + 1}", s.FloorTitle(t.Floor.Id), SegmentLength(s, t.Seg),
                    s.Position(t.Seg.NodeA).Z, s.Position(t.Seg.NodeB).Z, [.. cables[t.Seg.Id]], type, fill, required, suggested);
            })];
    }

    /// <summary>Заполнение лотка по проходам кабелей. Каждый проход занимает место отдельно.</summary>
    public static (TrayType? Type, double? Fill, double? Required, TrayType? Suggested) Fill(ProjectState s, RouteSegment seg, IEnumerable<Guid> cableTypes)
    {
        if (seg.TrayTypeId is not { } id || !s.TrayTypes.TryGetValue(id, out var type)) return default;
        double area = 0;
        foreach (var c in cableTypes)
        {
            if (s.CableTypes[c].Area is not { } a) return (type, null, null, null);
            area += a;
        }
        double required = area * 100 / type.FillLimit;
        var suggested = s.TrayTypes.Values.Where(t => t.Kind == type.Kind && t.Section * t.FillLimit / 100 >= area - 1e-9).OrderBy(t => t.Section).FirstOrDefault();
        return (type, area * 100 / type.Section, required, suggested);
    }

    private static (Point2 Xy, double Z) Absolute(ProjectState s, Guid nodeId)
    {
        var node = s.Nodes[nodeId];
        var (xy, z) = s.Position(node);
        return (xy, z + s.Floors[node.FloorId].Elevation);
    }
}
