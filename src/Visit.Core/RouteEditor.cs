using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Точка, указанная инженером при рисовании трассы.</summary>
public abstract record RouteTarget
{
    public sealed record AtDevice(Guid DeviceId) : RouteTarget;
    public sealed record AtNode(Guid NodeId) : RouteTarget;
    public sealed record OnSegment(Guid SegmentId, Point2 Point) : RouteTarget;
    public sealed record Free(Point2 Point, double Z, Guid? FloorId = null) : RouteTarget;
}

/// <summary>Операции над графом трасс. Каждая возвращает новое состояние либо сообщает причину отказа.</summary>
public static class RouteEditor
{
    private const double Tolerance = 1e-6;

    // ---------- Построение ----------

    public static (ProjectState State, Guid LineId) AddLine(
        ProjectState s, Guid floorId, IReadOnlyList<RouteTarget> targets, Guid cableTypeId, double routeZ, bool followExisting = true, bool straightOnly = false)
    {
        if (targets.Count < 2 || targets[0] is not RouteTarget.AtDevice first || targets[^1] is not RouteTarget.AtDevice last)
            throw new DomainException("Линия должна начинаться и заканчиваться на устройстве.");
        if (first.DeviceId == last.DeviceId) throw new DomainException("Начало и конец линии совпадают.");

        var (state, path) = Build(s, floorId, targets, SegmentKind.Cable, routeZ, followExisting, straightOnly);
        int number = state.Lines.IsEmpty ? 1 : state.Lines.Values.Max(l => l.Number) + 1;
        var line = new CableLine(Guid.NewGuid(), number, $"Л{number}", first.DeviceId, last.DeviceId, cableTypeId, path);
        return (state with { Lines = state.Lines.Add(line.Id, line) }, line.Id);
    }

    public static ProjectState AddTray(ProjectState s, Guid floorId, IReadOnlyList<RouteTarget> targets, double routeZ, Guid? trayTypeId = null)
    {
        if (targets.Count < 2) throw new DomainException("Укажите не менее двух точек лотка.");
        // Лоток физический: новый участок строится, даже если рядом уже есть путь.
        var (state, path) = Build(s, floorId, targets, SegmentKind.Tray, routeZ, followExisting: false);
        if (path.IsEmpty) throw new DomainException("Длина лотка равна нулю.");
        var segments = state.Segments.ToBuilder();
        foreach (var p in path) segments[p.SegmentId] = segments[p.SegmentId] with { Kind = SegmentKind.Tray, TrayTypeId = segments[p.SegmentId].TrayTypeId ?? trayTypeId };
        return state with { Segments = segments.ToImmutable() };
    }

    private static (ProjectState, ImmutableArray<LinePass>) Build(
        ProjectState s, Guid floorId, IReadOnlyList<RouteTarget> targets, SegmentKind kind, double routeZ, bool followExisting, bool straightOnly = false)
    {
        var original = s.Segments;
        var ids = new List<Guid>();
        foreach (var t in targets)
        {
            var target = t;
            // Участок мог быть уже разделён предыдущей точкой этой же трассы: берём его ближайшую часть.
            if (t is RouteTarget.OnSegment o && !s.Segments.ContainsKey(o.SegmentId))
                target = o with { SegmentId = s.Segments.Values.Where(x => !original.ContainsKey(x.Id)).MinBy(x => Distance(s, x, o.Point))!.Id };
            (s, var id) = Resolve(s, floorId, target);
            if (ids.Count == 0 || ids[^1] != id) ids.Add(id);
        }

        var path = ImmutableArray.CreateBuilder<LinePass>();
        var connected = s.Segments.Values.SelectMany(x => new[] { x.NodeA, x.NodeB }).ToHashSet();
        var existing = ids.Select(connected.Contains).ToArray();
        for (int i = 1; i < ids.Count; i++)
        {
            if (OtherFloor(s, ids[i - 1], ids[i]))
            {
                // Между этажами кабель идёт только по заданному инженером переходу.
                var shaft = s.Segments.Values.FirstOrDefault(x => x.NodeA == ids[i - 1] && x.NodeB == ids[i] || x.NodeA == ids[i] && x.NodeB == ids[i - 1]);
                if (shaft is not null) { path.Add(new(shaft.Id, shaft.NodeA == ids[i - 1])); continue; }
                if (FindPath(s, ids[i - 1], ids[i]) is { } through) { path.AddRange(through); continue; }
                throw new DomainException("Устройства на разных этажах не связаны. Сначала задайте переход между этажами (P).");
            }
            if (followExisting && existing[i - 1] && existing[i] && FindPath(s, ids[i - 1], ids[i]) is { } found
                && (!straightOnly || found.Sum(p => Calculator.SegmentLength(s, s.Segments[p.SegmentId])) <= Straight(s, ids[i - 1], ids[i]) + 1e-6))
            {
                path.AddRange(found);
                continue;
            }
            s = Hop(s, ids[i - 1], ids[i], kind, routeZ, path);
        }
        return (s, path.ToImmutable());
    }

    private static bool OtherFloor(ProjectState s, Guid a, Guid b) => s.Nodes[a].FloorId != s.Nodes[b].FloorId;

    /// <summary>Длина прямого хода: по плану и по высоте.</summary>
    private static double Straight(ProjectState s, Guid a, Guid b)
    {
        var (p, z) = s.Position(a);
        var (q, w) = s.Position(b);
        return p.DistanceTo(q) + Math.Abs(z - w);
    }

    /// <summary>Переход между этажами или корпусами. Длина — по отметкам либо заданная.</summary>
    public static (ProjectState State, Guid SegmentId) AddShaft(ProjectState s, Guid floorA, Point2 a, Guid floorB, Point2 b, double z, double? length)
    {
        if (floorA == floorB) throw new DomainException("Переход связывает разные этажи или корпуса.");
        if (length is { } l && !(double.IsFinite(l) && l > 0)) throw new DomainException("Длина перехода должна быть больше нуля.");
        // Переход присоединяется к узлу трассы, если он уже есть в этой точке.
        RouteNode End(Guid floor, Point2 p) => s.Nodes.Values.FirstOrDefault(n => n.DeviceId is null && n.FloorId == floor && Math.Abs(n.Z - z) < 1e-6 && new Point2(n.X, n.Y).DistanceTo(p) < 1e-6)
            ?? new RouteNode(Guid.NewGuid(), floor, p.X, p.Y, z);
        RouteNode na = End(floorA, a), nb = End(floorB, b);
        if (s.Segments.Values.Any(x => x.NodeA == na.Id && x.NodeB == nb.Id || x.NodeA == nb.Id && x.NodeB == na.Id)) throw new DomainException("Такой переход уже есть.");
        var seg = new RouteSegment(Guid.NewGuid(), na.Id, nb.Id, SegmentKind.Shaft) { FixedLength = length };
        s = s with { Nodes = s.Nodes.SetItem(na.Id, na).SetItem(nb.Id, nb), Segments = s.Segments.Add(seg.Id, seg) };
        if (Calculator.SegmentLength(s, seg) < 1e-6) throw new DomainException("Отметки этажей совпадают. Укажите длину перехода.");
        return (s, seg.Id);
    }

    /// <summary>Соединяет два узла: подъём или спуск в начале, горизонтальный участок, подъём или спуск в конце.</summary>
    private static ProjectState Hop(ProjectState s, Guid a, Guid b, SegmentKind kind, double routeZ, ImmutableArray<LinePass>.Builder path)
    {
        RouteNode na = s.Nodes[a], nb = s.Nodes[b];
        var (pa, _) = s.Position(na);
        var (pb, zb) = s.Position(nb);
        double z = nb.DeviceId is null ? zb : na.DeviceId is null ? s.Position(na).Z : routeZ;
        bool samePoint = pa.DistanceTo(pb) < Tolerance;

        var chain = new List<Guid> { a };
        if (!samePoint)
        {
            (s, var up) = NodeAt(s, na.FloorId, pa, z, a);
            (s, var down) = NodeAt(s, na.FloorId, pb, z, b);
            chain.Add(up);
            chain.Add(down);
        }
        chain.Add(b);
        for (int i = 1; i < chain.Count; i++)
        {
            if (chain[i - 1] == chain[i]) continue;
            (s, var pass) = Connect(s, chain[i - 1], chain[i], kind);
            path.Add(pass);
        }
        return s;
    }

    private static (ProjectState, Guid) Resolve(ProjectState s, Guid floorId, RouteTarget target)
    {
        switch (target)
        {
            case RouteTarget.AtDevice d: return DeviceNode(s, d.DeviceId);
            case RouteTarget.AtNode n: return (s, n.NodeId);
            case RouteTarget.OnSegment o: return Split(s, o.SegmentId, o.Point);
            case RouteTarget.Free f:
                var node = new RouteNode(Guid.NewGuid(), f.FloorId ?? floorId, f.Point.X, f.Point.Y, f.Z);
                return (s with { Nodes = s.Nodes.Add(node.Id, node) }, node.Id);
            default: throw new ArgumentOutOfRangeException(nameof(target));
        }
    }

    private static (ProjectState, Guid) DeviceNode(ProjectState s, Guid deviceId)
    {
        if (s.NodeOf(deviceId) is { } n) return (s, n.Id);
        var d = s.Devices[deviceId];
        var node = new RouteNode(Guid.NewGuid(), d.FloorId, d.X, d.Y, d.Z, d.Id);
        return (s with { Nodes = s.Nodes.Add(node.Id, node) }, node.Id);
    }

    /// <summary>Узел над или под опорным: сам опорный, уже соединённый с ним стояком либо новый.</summary>
    private static (ProjectState, Guid) NodeAt(ProjectState s, Guid floorId, Point2 p, double z, Guid anchor)
    {
        if (Math.Abs(s.Position(anchor).Z - z) < Tolerance) return (s, anchor);
        foreach (var id in Stack(s, anchor))
            if (s.Nodes[id].DeviceId is null && Math.Abs(s.Position(id).Z - z) < Tolerance) return (s, id);
        var node = new RouteNode(Guid.NewGuid(), floorId, p.X, p.Y, z);
        return (s with { Nodes = s.Nodes.Add(node.Id, node) }, node.Id);
    }

    private static (ProjectState, LinePass) Connect(ProjectState s, Guid a, Guid b, SegmentKind kind)
    {
        foreach (var x in s.Segments.Values)
        {
            if (x.NodeA == a && x.NodeB == b) return (s, new(x.Id, true));
            if (x.NodeA == b && x.NodeB == a) return (s, new(x.Id, false));
        }
        var seg = new RouteSegment(Guid.NewGuid(), a, b, kind);
        return (s with { Segments = s.Segments.Add(seg.Id, seg) }, new(seg.Id, true));
    }

    /// <summary>Кратчайший путь по уже проложенным участкам; null, если узлы не связаны.</summary>
    public static ImmutableArray<LinePass>? FindPath(ProjectState s, Guid from, Guid to)
    {
        if (from == to) return ImmutableArray<LinePass>.Empty;
        var links = Adjacency(s);
        var best = new Dictionary<Guid, double> { [from] = 0 };
        var via = new Dictionary<Guid, (Guid Prev, LinePass Pass)>();
        var queue = new PriorityQueue<Guid, double>();
        queue.Enqueue(from, 0);
        while (queue.TryDequeue(out var n, out var dist))
        {
            if (n == to) break;
            if (dist > best[n]) continue;
            // Чужое устройство — не проход: кабель не идёт транзитом через корпус камеры или шкафа.
            if (n != from && s.Nodes[n].DeviceId is not null) continue;
            foreach (var seg in links[n])
            {
                bool forward = seg.NodeA == n;
                var next = forward ? seg.NodeB : seg.NodeA;
                double d = dist + Calculator.SegmentLength(s, seg);
                if (best.TryGetValue(next, out var known) && known <= d) continue;
                best[next] = d;
                via[next] = (n, new(seg.Id, forward));
                queue.Enqueue(next, d);
            }
        }
        if (!via.ContainsKey(to)) return null;
        var path = new List<LinePass>();
        for (var n = to; n != from; n = via[n].Prev) path.Add(via[n].Pass);
        path.Reverse();
        return [.. path];
    }

    // ---------- Изменение участков ----------

    /// <summary>Делит участок в точке, ближайшей к указанной. Состав и длина линий сохраняются.</summary>
    public static (ProjectState State, Guid NodeId) Split(ProjectState s, Guid segmentId, Point2 near)
    {
        var seg = s.Segments[segmentId];
        var (a, za) = s.Position(seg.NodeA);
        var (b, zb) = s.Position(seg.NodeB);
        double len = a.DistanceTo(b);
        if (len < Tolerance) return (s, seg.NodeA);
        double t = ((near.X - a.X) * (b.X - a.X) + (near.Y - a.Y) * (b.Y - a.Y)) / (len * len);
        if (t * len < 0.01) return (s, seg.NodeA);
        if ((1 - t) * len < 0.01) return (s, seg.NodeB);
        var node = new RouteNode(Guid.NewGuid(), s.Nodes[seg.NodeA].FloorId, a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, za + (zb - za) * t);
        s = s with { Nodes = s.Nodes.Add(node.Id, node) };
        return (Replace(s, seg, [seg.NodeA, node.Id, seg.NodeB]), node.Id);
    }

    /// <summary>Меняет высоту прокладки участка, добавляя на концах недостающие подъёмы и спуски.</summary>
    public static ProjectState SetSegmentHeight(ProjectState s, Guid segmentId, double z)
    {
        CheckHeight(z);
        var seg = s.Segments[segmentId];
        if (Calculator.IsVertical(s, seg)) throw new DomainException("Это вертикальный участок. Измените высоту соседнего участка или устройства.");
        (s, var a) = Lift(s, seg, seg.NodeA, z);
        (s, var b) = Lift(s, seg, seg.NodeB, z);
        return Replace(s, seg, [seg.NodeA, a, b, seg.NodeB]);
    }

    private static (ProjectState, Guid) Lift(ProjectState s, RouteSegment seg, Guid nodeId, double z)
    {
        var node = s.Nodes[nodeId];
        bool ownRiser = node.DeviceId is null
            && s.Segments.Values.Where(x => x.Id != seg.Id && (x.NodeA == nodeId || x.NodeB == nodeId)).All(x => Calculator.IsVertical(s, x));
        if (ownRiser) return (s with { Nodes = s.Nodes.SetItem(nodeId, node with { Z = z }) }, nodeId);
        return NodeAt(s, node.FloorId, s.Position(node).Xy, z, nodeId);
    }

    /// <summary>Вертикальный переход в точке участка: дальняя от точки часть (к NodeB) идёт на новой высоте.</summary>
    public static ProjectState AddVerticalTransition(ProjectState s, Guid segmentId, Point2 at, double z)
    {
        CheckHeight(z);
        var end = s.Segments[segmentId].NodeB;
        (s, var node) = Split(s, segmentId, at);
        var far = s.Segments.Values.FirstOrDefault(x => x.NodeA == node && x.NodeB == end)
            ?? throw new DomainException("Укажите точку внутри участка, не на его конце.");
        return SetSegmentHeight(s, far.Id, z);
    }

    public static ProjectState SetSegmentKind(ProjectState s, Guid segmentId, SegmentKind kind, Guid? trayTypeId = null) =>
        s with { Segments = s.Segments.SetItem(segmentId, s.Segments[segmentId] with { Kind = kind, TrayTypeId = kind == SegmentKind.Tray ? trayTypeId : null }) };

    public static ProjectState SetPinned(ProjectState s, Guid segmentId, bool pinned) =>
        s with { Segments = s.Segments.SetItem(segmentId, s.Segments[segmentId] with { Pinned = pinned }) };

    /// <summary>Закреплённые участки, которые правка сдвинула бы или удалила. Деление участка без сдвига допустимо.</summary>
    public static IReadOnlyList<RouteSegment> BrokenPins(ProjectState before, ProjectState after)
    {
        var broken = new List<RouteSegment>();
        foreach (var x in before.Segments.Values.Where(x => x.Pinned))
        {
            bool ends = Same(x.NodeA) && Same(x.NodeB);
            double length = Calculator.SegmentLength(before, x);
            bool kept = ends && (after.Segments.ContainsKey(x.Id)
                || FindPath(after with { Segments = after.Segments.RemoveRange(after.Segments.Values.Where(y => !y.Pinned).Select(y => y.Id)) }, x.NodeA, x.NodeB) is { } path
                    && Math.Abs(path.Sum(p => Calculator.SegmentLength(after, after.Segments[p.SegmentId])) - length) < 1e-6);
            if (!kept) broken.Add(x);
        }
        return broken;

        bool Same(Guid node)
        {
            if (!after.Nodes.ContainsKey(node)) return false;
            var (p, z) = before.Position(node);
            var (q, w) = after.Position(node);
            return p.DistanceTo(q) < Tolerance && Math.Abs(z - w) < Tolerance;
        }
    }

    /// <summary>
    /// Переносит устройство, оставляя подключённую трассу на месте: от прежней точки до устройства
    /// строится новое ответвление на высоте routeZ, и линии устройства продлеваются по нему.
    /// </summary>
    public static ProjectState MoveDeviceKeepingRoute(ProjectState s, Guid deviceId, Point2 to, double routeZ)
    {
        if (s.NodeOf(deviceId) is not { } old) return MoveDevice(s, deviceId, to);
        var d = s.Devices[deviceId];
        if (to.DistanceTo(new(d.X, d.Y)) < Tolerance) return s;
        // Высота ответвления — как у трассы, приходящей в точку; иначе заданная.
        double z = Stack(s, old.Id).SelectMany(id => s.Segments.Values.Where(x => !Calculator.IsVertical(s, x) && (x.NodeA == id || x.NodeB == id)).Select(_ => s.Position(id).Z))
            .DefaultIfEmpty(routeZ).First();
        s = s with
        {
            Nodes = s.Nodes.SetItem(old.Id, old with { X = d.X, Y = d.Y, Z = d.Z, DeviceId = null }),
            Devices = s.Devices.SetItem(deviceId, d with { X = to.X, Y = to.Y }),
        };
        (s, var fresh) = DeviceNode(s, deviceId);
        // Начинаем с узла стояка на высоте трассы, чтобы кабель не спускался к прежнему месту устройства и обратно.
        (s, var start) = NodeAt(s, old.FloorId, new(d.X, d.Y), z, old.Id);
        var leg = ImmutableArray.CreateBuilder<LinePass>();
        s = Hop(s, start, fresh, SegmentKind.Cable, z, leg);
        var toDevice = leg.ToImmutable();
        var riser = start == old.Id ? [] : FindPath(s, start, old.Id) ?? [];

        var lines = s.Lines.ToBuilder();
        foreach (var l in s.Lines.Values)
        {
            var path = l.Path;
            if (l.ToDeviceId == deviceId) path = Extend(path);
            if (l.FromDeviceId == deviceId) path = Reverse(Extend(Reverse(path)));
            lines[l.Id] = l with { Path = path };
        }
        s = s with { Lines = lines.ToImmutable() };
        // Неиспользуемый незакреплённый спуск к прежнему месту убирается.
        var used = s.Lines.Values.SelectMany(l => l.Path).Select(p => p.SegmentId).ToHashSet();
        return RemoveOrphans(s with { Segments = s.Segments.RemoveRange(riser.Select(p => p.SegmentId).Where(id => !used.Contains(id) && s.Segments[id] is { Kind: SegmentKind.Cable, Pinned: false })) });

        ImmutableArray<LinePass> Extend(ImmutableArray<LinePass> path)
        {
            int cut = riser.Length;
            bool endsWithRiser = cut > 0 && path.Length >= cut && path.TakeLast(cut).SequenceEqual(riser);
            if (endsWithRiser) return [.. path.Take(path.Length - cut), .. toDevice];
            // Линия пришла в прежнюю точку иначе: от неё поднимаемся к началу ответвления.
            return [.. path, .. Reverse(riser), .. toDevice];
        }
    }

    private static ImmutableArray<LinePass> Reverse(ImmutableArray<LinePass> path) =>
        [.. path.Reverse().Select(p => p with { Forward = !p.Forward })];

    /// <summary>
    /// Задаёт точную длину участка по плану. Сдвигается часть трассы за дальним концом;
    /// шкаф остаётся на месте. Если концы связаны в кольцо, сдвигается только ближайший узел.
    /// </summary>
    public static ProjectState SetSegmentPlanLength(ProjectState s, Guid segmentId, double length)
    {
        if (!double.IsFinite(length) || length < 0.01) throw new DomainException("Длина участка должна быть не меньше 0,01 м.");
        var seg = s.Segments[segmentId];
        if (Calculator.IsVertical(s, seg)) throw new DomainException("Длина вертикального участка задаётся высотами.");
        HashSet<Guid> Side(Guid start) => Reach(s, start, x => x.Id != segmentId && !Calculator.IsShaft(s, x));
        HashSet<Guid> sideA = Side(seg.NodeA), sideB = Side(seg.NodeB);

        Guid fixedEnd = seg.NodeA, movedEnd = seg.NodeB;
        HashSet<Guid> moved;
        if (sideA.Contains(seg.NodeB)) moved = Stack(s, seg.NodeB);
        else
        {
            bool moveA = Weight(sideA).CompareTo(Weight(sideB)) < 0;
            moved = moveA ? sideA : sideB;
            if (moveA) (fixedEnd, movedEnd) = (movedEnd, fixedEnd);
        }
        Point2 f = s.Position(fixedEnd).Xy, m = s.Position(movedEnd).Xy;
        double k = length / f.DistanceTo(m) - 1;
        return MoveNodes(s, moved, (m.X - f.X) * k, (m.Y - f.Y) * k);

        // Неподвижной остаётся сторона со шкафом, затем с коммутатором, затем с большим числом узлов.
        (int, int, int) Weight(HashSet<Guid> side)
        {
            var types = side.Select(id => s.Nodes[id].DeviceId).OfType<Guid>().Select(id => s.Devices[id].Type).ToList();
            return (types.Count(t => t == DeviceType.Cabinet), types.Count(t => t == DeviceType.Switch), side.Count);
        }
    }

    /// <summary>Сдвигает узел вместе со всем стояком и устройством в этой точке.</summary>
    public static ProjectState MoveNode(ProjectState s, Guid nodeId, Point2 to)
    {
        var p = s.Position(nodeId).Xy;
        return MoveNodes(s, Stack(s, nodeId), to.X - p.X, to.Y - p.Y);
    }

    public static ProjectState MoveDevice(ProjectState s, Guid deviceId, Point2 to)
    {
        if (s.NodeOf(deviceId) is { } n) return MoveNode(s, n.Id, to);
        return s with { Devices = s.Devices.SetItem(deviceId, s.Devices[deviceId] with { X = to.X, Y = to.Y }) };
    }

    public static ProjectState MoveNodes(ProjectState s, IEnumerable<Guid> nodeIds, double dx, double dy)
    {
        var nodes = s.Nodes.ToBuilder();
        var devices = s.Devices.ToBuilder();
        foreach (var id in nodeIds)
        {
            var n = nodes[id];
            nodes[id] = n with { X = n.X + dx, Y = n.Y + dy };
            if (n.DeviceId is { } d) devices[d] = devices[d] with { X = devices[d].X + dx, Y = devices[d].Y + dy };
        }
        return s with { Nodes = nodes.ToImmutable(), Devices = devices.ToImmutable() };
    }

    // ---------- Удаление ----------

    public static ProjectState DeleteLine(ProjectState s, Guid lineId)
    {
        var used = s.Lines[lineId].Path.Select(p => p.SegmentId).ToHashSet();
        s = s with { Lines = s.Lines.Remove(lineId) };
        var stillUsed = s.Lines.Values.SelectMany(l => l.Path).Select(p => p.SegmentId).ToHashSet();
        var drop = used.Where(id => !stillUsed.Contains(id) && s.Segments[id] is { Kind: SegmentKind.Cable, Pinned: false });
        return RemoveOrphans(s with { Segments = s.Segments.RemoveRange(drop) });
    }

    public static ProjectState DeleteSegment(ProjectState s, Guid segmentId)
    {
        var lines = LinesThrough(s, segmentId);
        if (lines.Count > 0)
            throw new DomainException($"По участку проходят линии: {string.Join(", ", lines.Select(l => l.Name))}. Сначала удалите их.");
        return RemoveOrphans(s with { Segments = s.Segments.Remove(segmentId) });
    }

    /// <summary>Удаляет участок вместе с проходящими по нему линиями. Остальные линии не меняются.</summary>
    public static ProjectState DeleteSegmentWithLines(ProjectState s, Guid segmentId)
    {
        foreach (var l in LinesThrough(s, segmentId)) s = DeleteLine(s, l.Id);
        // Участок мог исчезнуть вместе с последней линией.
        return s.Segments.ContainsKey(segmentId) ? DeleteSegment(s, segmentId) : s;
    }

    public static ProjectState DeleteDevice(ProjectState s, Guid deviceId)
    {
        foreach (var l in s.Lines.Values.Where(l => l.FromDeviceId == deviceId || l.ToDeviceId == deviceId)) s = DeleteLine(s, l.Id);
        if (s.NodeOf(deviceId) is { } n)
        {
            var (p, z) = s.Position(n);
            s = s with { Nodes = s.Nodes.SetItem(n.Id, n with { X = p.X, Y = p.Y, Z = z, DeviceId = null }) };
        }
        return RemoveOrphans(EquipmentEditor.Forget(s with { Devices = s.Devices.Remove(deviceId) }, deviceId));
    }

    /// <summary>Убирает излом: два соседних участка заменяются одним прямым.</summary>
    public static ProjectState DeleteBend(ProjectState s, Guid nodeId)
    {
        var node = s.Nodes[nodeId];
        var near = s.Segments.Values.Where(x => x.NodeA == nodeId || x.NodeB == nodeId).ToList();
        if (node.DeviceId is not null || near.Count != 2 || near.Any(x => Calculator.IsVertical(s, x)))
            throw new DomainException("Убрать можно только излом между двумя участками без ответвлений и вертикальных переходов.");
        Guid a = Other(near[0]), b = Other(near[1]);
        if (a == b) throw new DomainException("Участки образуют петлю, излом нельзя убрать.");
        if (s.Segments.Values.Any(x => x.NodeA == a && x.NodeB == b || x.NodeA == b && x.NodeB == a))
            throw new DomainException("Соседние узлы уже соединены напрямую. Удалите лишний участок.");
        var kind = near.Any(x => x.Kind == SegmentKind.Tray) ? SegmentKind.Tray : SegmentKind.Cable;
        var merged = new RouteSegment(Guid.NewGuid(), a, b, kind, near.All(x => x.Pinned)) { TrayTypeId = near.Select(x => x.TrayTypeId).FirstOrDefault(t => t is not null) };
        var lines = s.Lines.ToBuilder();
        foreach (var l in s.Lines.Values)
        {
            var path = ImmutableArray.CreateBuilder<LinePass>();
            for (int i = 0; i < l.Path.Length; i++)
            {
                var id = l.Path[i].SegmentId;
                if (id != near[0].Id && id != near[1].Id) { path.Add(l.Path[i]); continue; }
                if (i + 1 >= l.Path.Length || l.Path[i + 1].SegmentId != (id == near[0].Id ? near[1].Id : near[0].Id))
                    throw new DomainException($"Линия {l.Name} разворачивается в этой точке, излом нельзя убрать.");
                path.Add(new(merged.Id, id == near[0].Id));
                i++;
            }
            lines[l.Id] = l with { Path = path.ToImmutable() };
        }
        return s with
        {
            Segments = s.Segments.Remove(near[0].Id).Remove(near[1].Id).Add(merged.Id, merged),
            Nodes = s.Nodes.Remove(nodeId), Lines = lines.ToImmutable(),
        };
        Guid Other(RouteSegment x) => x.NodeA == nodeId ? x.NodeB : x.NodeA;
    }

    // ---------- Запросы ----------

    /// <summary>Расстояние по плану от точки до участка, м.</summary>
    public static double Distance(ProjectState s, RouteSegment seg, Point2 p)
    {
        Point2 a = s.Position(seg.NodeA).Xy, b = s.Position(seg.NodeB).Xy;
        double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
        double t = len2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        return p.DistanceTo(new(a.X + t * dx, a.Y + t * dy));
    }

    public static IReadOnlyList<CableLine> LinesThrough(ProjectState s, Guid segmentId) =>
        [.. s.Lines.Values.Where(l => l.Path.Any(p => p.SegmentId == segmentId)).OrderBy(l => l.Number)];

    /// <summary>Узлы в одной точке плана, связанные вертикальными участками.</summary>
    public static HashSet<Guid> Stack(ProjectState s, Guid nodeId) => Reach(s, nodeId, x => Calculator.IsVertical(s, x) && !Calculator.IsShaft(s, x));

    /// <summary>Проверяет ссылки и непрерывность линий. Пустой список — модель согласована.</summary>
    public static IReadOnlyList<string> CheckIntegrity(ProjectState s)
    {
        var errors = new List<string>();
        foreach (var n in s.Nodes.Values)
            if (!s.Floors.ContainsKey(n.FloorId) || n.DeviceId is { } d && !s.Devices.ContainsKey(d)) errors.Add($"Узел {n.Id}: неверная ссылка.");
        foreach (var x in s.Segments.Values)
            if (!s.Nodes.ContainsKey(x.NodeA) || !s.Nodes.ContainsKey(x.NodeB)) errors.Add($"Участок {x.Id}: нет узла.");
        if (errors.Count > 0) return errors;
        foreach (var l in s.Lines.Values)
        {
            Guid? at = s.NodeOf(l.FromDeviceId)?.Id;
            foreach (var p in l.Path)
            {
                if (at is null || !s.Segments.TryGetValue(p.SegmentId, out var seg)) { at = null; break; }
                at = at == (p.Forward ? seg.NodeA : seg.NodeB) ? (p.Forward ? seg.NodeB : seg.NodeA) : null;
            }
            if (at is null || at != s.NodeOf(l.ToDeviceId)?.Id) errors.Add($"Линия {l.Name}: трасса прерывается.");
        }
        return errors;
    }

    // ---------- Служебное ----------

    /// <summary>Заменяет участок цепочкой узлов во всех линиях с учётом направления прохода.</summary>
    private static ProjectState Replace(ProjectState s, RouteSegment seg, IReadOnlyList<Guid> chain)
    {
        var nodes = new List<Guid>();
        foreach (var id in chain) if (nodes.Count == 0 || nodes[^1] != id) nodes.Add(id);
        if (nodes.Count == 2) return s;
        s = s with { Segments = s.Segments.Remove(seg.Id) };
        var passes = new List<LinePass>();
        for (int i = 1; i < nodes.Count; i++)
        {
            (s, var pass) = Connect(s, nodes[i - 1], nodes[i], seg.Kind);
            // Части сохраняют закрепление и тип лотка исходного участка.
            var part = s.Segments[pass.SegmentId];
            s = s with { Segments = s.Segments.SetItem(part.Id, part with { Pinned = part.Pinned || seg.Pinned, TrayTypeId = part.TrayTypeId ?? seg.TrayTypeId }) };
            passes.Add(pass);
        }
        var back = passes.AsEnumerable().Reverse().Select(p => p with { Forward = !p.Forward }).ToList();
        var lines = s.Lines.ToBuilder();
        foreach (var l in s.Lines.Values)
            if (l.Path.Any(p => p.SegmentId == seg.Id))
                lines[l.Id] = l with { Path = [.. l.Path.SelectMany(p => p.SegmentId != seg.Id ? [p] : p.Forward ? passes : back)] };
        return s with { Lines = lines.ToImmutable() };
    }

    private static ProjectState RemoveOrphans(ProjectState s)
    {
        var used = s.Segments.Values.SelectMany(x => new[] { x.NodeA, x.NodeB }).ToHashSet();
        return s with { Nodes = s.Nodes.RemoveRange(s.Nodes.Keys.Where(id => !used.Contains(id))) };
    }

    private static ILookup<Guid, RouteSegment> Adjacency(ProjectState s) =>
        s.Segments.Values.SelectMany(x => new[] { (x.NodeA, x), (x.NodeB, x) }).ToLookup(p => p.Item1, p => p.x);

    private static HashSet<Guid> Reach(ProjectState s, Guid start, Func<RouteSegment, bool> through)
    {
        var links = Adjacency(s);
        var seen = new HashSet<Guid> { start };
        var queue = new Queue<Guid>(seen);
        while (queue.TryDequeue(out var n))
            foreach (var x in links[n].Where(through))
                if (seen.Add(x.NodeA == n ? x.NodeB : x.NodeA)) queue.Enqueue(x.NodeA == n ? x.NodeB : x.NodeA);
        return seen;
    }

    private static void CheckHeight(double z)
    {
        if (!double.IsFinite(z) || Math.Abs(z) > 1000) throw new DomainException("Недопустимая высота прокладки.");
    }
}
