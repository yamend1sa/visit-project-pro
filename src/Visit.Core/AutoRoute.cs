using System.Collections.Immutable;

namespace Visit.Core;

public enum RouteMode { Shortest, AlongWalls, ExistingTrays, Cheapest }

/// <param name="State">Состояние проекта с построенной линией; применяется целиком после выбора инженера.</param>
/// <param name="NewLength">Длина вне существующих лотков, м.</param>
/// <param name="Cost">Кабель, новый лоток и проходы, ₸.</param>
public sealed record RouteVariant(RouteMode Mode, ProjectState State, Guid LineId, double Length, double NewLength, double Cost,
    int Walls, int Slabs, IReadOnlyList<string> Notes, IReadOnlyList<(Guid Floor, Point2 At)> Points);

/// <param name="Obstacles">Препятствия, из-за которых пути нет.</param>
public sealed record RouteSearch(IReadOnlyList<RouteVariant> Variants, IReadOnlyList<PlanObject> Obstacles, string Prices);

/// <summary>Автоматическое построение трассы в четырёх режимах с учётом запретных зон, колонн, лотков и переходов.</summary>
public static class AutoRoute
{
    /// <summary>Тестовые цены этапа 2: действуют, пока в справочниках не заданы свои.</summary>
    public const double TestCablePrice = 100, TestTrayPrice = 200;
    private const double Clearance = 0.15, WallReach = 0.6, TurnCost = 0.5;

    public static string ModeName(RouteMode m) => m switch
    {
        RouteMode.Shortest => "Кратчайший", RouteMode.AlongWalls => "Вдоль стен, прямые углы", RouteMode.ExistingTrays => "По существующим лоткам", _ => "Минимум стоимости",
    };

    private readonly record struct Edge(int To, double Length, Guid? Tray, bool Shaft);

    private sealed class Graph
    {
        public readonly List<(Guid Floor, Point2 At, Guid? Node)> Nodes = [];
        public readonly List<List<Edge>> Links = [];
        private readonly Dictionary<(Guid, long, long), int> _index = [];

        public int Add(Guid floor, Point2 p, Guid? node = null)
        {
            var key = (floor, (long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5));
            if (_index.TryGetValue(key, out int i)) { if (node is not null && Nodes[i].Node is null) Nodes[i] = Nodes[i] with { Node = node }; return i; }
            _index[key] = Nodes.Count;
            Nodes.Add((floor, p, node));
            Links.Add([]);
            return Nodes.Count - 1;
        }

        public void Link(int a, int b, double length, Guid? tray = null, bool shaft = false)
        {
            if (a == b) return;
            Links[a].Add(new(b, length, tray, shaft));
            Links[b].Add(new(a, length, tray, shaft));
        }
    }

    /// <param name="newTray">Тип лотка для новых участков; null — кабель прокладывается без лотка, но его цена всё равно входит в сравнение.</param>
    public static RouteSearch Find(ProjectState s, Guid fromDevice, Guid toDevice, Guid cableTypeId, double routeZ, Guid? newTray)
    {
        if (fromDevice == toDevice) throw new DomainException("Начало и конец линии совпадают.");
        double cable = s.CableTypes[cableTypeId].Price ?? TestCablePrice;
        double tray = (newTray is { } t ? s.TrayTypes[t].Price : null) ?? TestTrayPrice;
        // Со сметой сравнение учитывает и работы: прокладку и монтаж нового лотка по ставкам первого варианта.
        string works = "Работы не учтены.";
        double laying = 0, mounting = 0;
        if (s.Estimates.Values.MinBy(e => e.Order) is { } estimate)
        {
            double Rate(WorkBasis b, CableMedium? m) => (double)(estimate.Rates.Where(r => r.Basis == b && (r.Medium is null || r.Medium == m)).OrderByDescending(r => r.Medium is not null).FirstOrDefault()?.Rate ?? 0);
            (laying, mounting) = (Rate(WorkBasis.CableMeter, s.CableTypes[cableTypeId].Medium), Rate(WorkBasis.TrayMeter, null));
            works = $"Работы по смете «{estimate.Name}»: прокладка {laying:0.##} ₸/м, монтаж лотка {mounting:0.##} ₸/м, без надбавок.";
        }
        string prices = $"Кабель {cable:0.##} ₸/м{(s.CableTypes[cableTypeId].Price is null ? " (тестовая)" : "")}, новый лоток {tray:0.##} ₸/м{(newTray is { } n && s.TrayTypes[n].Price is not null ? "" : " (тестовая)")}, "
            + $"проход стены {s.Costs.Wall:0.##} ₸, перекрытия {s.Costs.Slab:0.##} ₸. {works}";
        (cable, tray) = (cable + laying, tray + mounting);

        var variants = new List<RouteVariant>();
        foreach (var mode in Enum.GetValues<RouteMode>())
        {
            var graph = Build(s, fromDevice, toDevice, cableTypeId, routeZ, mode, ignoreObstacles: false, out int start, out int end);
            if (Search(s, graph, start, end, mode, routeZ, cable, tray) is not { } path) continue;
            var v = Apply(s, graph, path, mode, fromDevice, toDevice, cableTypeId, routeZ, newTray, cable, tray);
            if (variants.FirstOrDefault(o => SamePath(o.Points, v.Points)) is { } twin)
                v = v with { Notes = [.. v.Notes, $"Совпадает с режимом «{ModeName(twin.Mode)}»: другого более выгодного пути нет."] };
            variants.Add(v);
        }
        if (variants.Count > 0) return new(variants, [], prices);

        // Пути нет: ищем его без запретов и называем то, что он пересекает.
        var open = Build(s, fromDevice, toDevice, cableTypeId, routeZ, RouteMode.Shortest, ignoreObstacles: true, out int a, out int b);
        if (Search(s, open, a, b, RouteMode.Shortest, routeZ, cable, tray) is not { } blocked)
            throw new DomainException("Устройства на разных этажах не связаны. Сначала задайте переход между этажами (P).");
        var hit = new List<PlanObject>();
        for (int i = 1; i < blocked.Count; i++)
        {
            var (p, q) = (open.Nodes[blocked[i - 1].Node], open.Nodes[blocked[i].Node]);
            if (p.Floor == q.Floor) hit.AddRange(Obstacles(s, p.Floor).Where(o => Shapes.Crosses(o.Points, p.At, q.At)));
        }
        return new([], [.. hit.Distinct()], prices);
    }

    private static bool SamePath(IReadOnlyList<(Guid Floor, Point2 At)> a, IReadOnlyList<(Guid Floor, Point2 At)> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Floor == p.Second.Floor && p.First.At.DistanceTo(p.Second.At) < 1e-4);

    public static IEnumerable<PlanObject> Obstacles(ProjectState s, Guid floor) =>
        s.PlanObjects.Values.Where(o => o.FloorId == floor && o.Kind is PlanObjectKind.Forbidden or PlanObjectKind.Column);

    /// <summary>Пересекает ли отрезок запрет вне разрешённого прохода.</summary>
    public static bool Blocked(ProjectState s, Guid floor, Point2 a, Point2 b) => FirstObstacle(s, floor, a, b) is not null;

    /// <summary>Препятствие, внутри которого часть отрезка не покрыта ни одним проходом.</summary>
    public static PlanObject? FirstObstacle(ProjectState s, Guid floor, Point2 a, Point2 b)
    {
        foreach (var o in Obstacles(s, floor))
            foreach (var (p, q) in Shapes.Inside(o.Points, a, b))
                if (!s.PlanObjects.Values.Any(w => w.FloorId == floor && w.Kind == PlanObjectKind.Passage && Within(w, p) && Within(w, q))) return o;
        return null;
        // Полоса прохода выпуклая: если в ней оба конца, в ней и весь отрезок.
        static bool Within(PlanObject w, Point2 p) => Shapes.DistanceTo(p, w.Points[0], w.Points[1]) <= Math.Max(w.Size / 2, 1e-6);
    }

    private static int WallCrossings(ProjectState s, Guid floor, Point2 a, Point2 b, double z) => CrossedWalls(s, floor, a, b, z).Count();

    /// <summary>Стены, которые участок пробивает. Проход в двери стеной не считается.</summary>
    internal static IEnumerable<PlanObject> CrossedWalls(ProjectState s, Guid floor, Point2 a, Point2 b, double z)
    {
        var walls = s.PlanObjects.Values.Where(o => o.FloorId == floor && o.Kind == PlanObjectKind.Wall && o.Height >= z - 1e-9);
        var doors = s.PlanObjects.Values.Where(o => o.FloorId == floor && o.Kind == PlanObjectKind.Door && o.Height >= z - 1e-9).ToList();
        return walls.Where(w => Shapes.Intersect(a, b, w.Points[0], w.Points[1]) is { } t and > 1e-6 and < 1 - 1e-6
            && !doors.Any(d => Shapes.DistanceTo(new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), d.Points[0], d.Points[1]) < 0.05));
    }

    // ---------- Граф ----------

    private static Graph Build(ProjectState s, Guid fromDevice, Guid toDevice, Guid cableTypeId, double z, RouteMode mode, bool ignoreObstacles, out int start, out int end)
    {
        var g = new Graph();
        Device a = s.Devices[fromDevice], b = s.Devices[toDevice];
        start = g.Add(a.FloorId, new(a.X, a.Y));
        end = g.Add(b.FloorId, new(b.X, b.Y));
        var shafts = s.Segments.Values.Where(x => Calculator.IsShaft(s, x)).ToList();
        foreach (var x in shafts)
        {
            RouteNode na = s.Nodes[x.NodeA], nb = s.Nodes[x.NodeB];
            g.Link(g.Add(na.FloorId, s.Position(na).Xy, na.Id), g.Add(nb.FloorId, s.Position(nb).Xy, nb.Id), Calculator.SegmentLength(s, x), shaft: true);
        }
        foreach (var floor in g.Nodes.Select(n => n.Floor).Distinct().ToList())
        {
            bool Free(Point2 p, Point2 q) => ignoreObstacles || !Blocked(s, floor, p, q);
            // Углы препятствий с отступом, концы проходов.
            foreach (var o in Obstacles(s, floor)) foreach (var p in Offset(o.Points)) g.Add(floor, p);
            foreach (var o in s.PlanObjects.Values.Where(o => o.FloorId == floor && o.Kind == PlanObjectKind.Passage))
            {
                int p = g.Add(floor, o.Points[0]), q = g.Add(floor, o.Points[1]);
                g.Link(p, q, o.Length);
            }
            // Лотки: концы и ближайшие к опорным точкам места входа. Заполненный лоток не используется.
            var keys = g.Nodes.Where(n => n.Floor == floor).Select(n => n.At).ToList();
            var trays = s.Segments.Values.Where(x => x.Kind == SegmentKind.Tray && s.Nodes[x.NodeA].FloorId == floor && !Calculator.IsVertical(s, x)).ToList();
            foreach (var x in trays) { keys.Add(s.Position(x.NodeA).Xy); keys.Add(s.Position(x.NodeB).Xy); }
            var loads = s.Lines.Values.SelectMany(l => l.Path.Select(p => (p.SegmentId, l.CableTypeId))).ToLookup(p => p.SegmentId, p => p.CableTypeId);
            foreach (var x in trays)
            {
                Point2 p = s.Position(x.NodeA).Xy, q = s.Position(x.NodeB).Xy;
                if (Calculator.Fill(s, x, loads[x.Id].Append(cableTypeId)) is { Fill: { } fill, Type: { } type } && fill > type.FillLimit + 1e-9) continue;
                if (!Free(p, q)) continue;
                var on = keys.Select(k => Shapes.Project(k, p, q)).Append(p).Append(q).DistinctBy(k => (Math.Round(k.X, 5), Math.Round(k.Y, 5))).OrderBy(p.DistanceTo).ToList();
                var ids = on.Select(k => g.Add(floor, k, k.DistanceTo(p) < 1e-5 ? x.NodeA : k.DistanceTo(q) < 1e-5 ? x.NodeB : null)).ToList();
                double slope = Calculator.SegmentLength(s, x) / p.DistanceTo(q);
                for (int i = 1; i < ids.Count; i++) g.Link(ids[i - 1], ids[i], on[i - 1].DistanceTo(on[i]) * slope, x.Id);
            }
            var points = Enumerable.Range(0, g.Nodes.Count).Where(i => g.Nodes[i].Floor == floor).ToList();
            if (mode == RouteMode.AlongWalls) Grid(points);
            else
                for (int i = 0; i < points.Count; i++)
                    for (int j = i + 1; j < points.Count; j++)
                    {
                        Point2 p = g.Nodes[points[i]].At, q = g.Nodes[points[j]].At;
                        if (Free(p, q)) g.Link(points[i], points[j], p.DistanceTo(q));
                    }

            void Grid(List<int> keyPoints)
            {
                IEnumerable<double> xs = keyPoints.Select(i => g.Nodes[i].At.X), ys = keyPoints.Select(i => g.Nodes[i].At.Y);
                foreach (var w in s.PlanObjects.Values.Where(o => o.FloorId == floor && o.Kind == PlanObjectKind.Wall))
                {
                    double d = w.Size / 2 + Clearance;
                    if (Math.Abs(w.Points[0].X - w.Points[1].X) < 0.05) xs = xs.Concat([w.Points[0].X - d, w.Points[0].X + d]);
                    if (Math.Abs(w.Points[0].Y - w.Points[1].Y) < 0.05) ys = ys.Concat([w.Points[0].Y - d, w.Points[0].Y + d]);
                }
                double[] X = [.. xs.DistinctBy(v => Math.Round(v, 5)).Order()], Y = [.. ys.DistinctBy(v => Math.Round(v, 5)).Order()];
                if ((long)X.Length * Y.Length > 60_000) throw new DomainException("План слишком сложный для построения вдоль стен. Упростите стены этажа.");
                var grid = new int[X.Length, Y.Length];
                for (int i = 0; i < X.Length; i++) for (int j = 0; j < Y.Length; j++) grid[i, j] = g.Add(floor, new(X[i], Y[j]));
                for (int i = 0; i < X.Length; i++)
                    for (int j = 0; j < Y.Length; j++)
                    {
                        if (i > 0 && Free(new(X[i - 1], Y[j]), new(X[i], Y[j]))) g.Link(grid[i - 1, j], grid[i, j], X[i] - X[i - 1]);
                        if (j > 0 && Free(new(X[i], Y[j - 1]), new(X[i], Y[j]))) g.Link(grid[i, j - 1], grid[i, j], Y[j] - Y[j - 1]);
                    }
            }
        }
        return g;
    }

    private static IEnumerable<Point2> Offset(ImmutableArray<Point2> poly)
    {
        double cx = poly.Average(p => p.X), cy = poly.Average(p => p.Y);
        for (int i = 0; i < poly.Length; i++)
        {
            Point2 a = poly[(i + poly.Length - 1) % poly.Length], p = poly[i], b = poly[(i + 1) % poly.Length];
            var (ux, uy) = Unit(a, p); var (vx, vy) = Unit(b, p);
            double x = ux + vx, y = uy + vy, len = Math.Sqrt(x * x + y * y);
            if (len < 1e-6) continue;
            double k = Clearance * 1.5 / len;
            Point2 q = new(p.X + x * k, p.Y + y * k);
            yield return Shapes.Contains(poly, q) ? new(p.X - x * k, p.Y - y * k) : q;
        }
        static (double, double) Unit(Point2 from, Point2 to) { double d = Math.Max(from.DistanceTo(to), 1e-9); return ((to.X - from.X) / d, (to.Y - from.Y) / d); }
    }

    // ---------- Поиск ----------

    private static List<(int Node, Edge Via)>? Search(ProjectState s, Graph g, int start, int end, RouteMode mode, double z, double cable, double tray)
    {
        var walls = s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Wall).ToLookup(o => o.FloorId);
        bool turns = mode == RouteMode.AlongWalls;
        // Состояние — узел и направление прихода: без направления нельзя выбрать путь с меньшим числом углов.
        var best = new Dictionary<(int, int), double> { [(start, 0)] = 0 };
        var via = new Dictionary<(int, int), ((int, int) Prev, Edge Edge)>();
        var queue = new PriorityQueue<(int Node, int Dir), double>();
        queue.Enqueue((start, 0), 0);
        while (queue.TryDequeue(out var at, out double dist))
        {
            if (dist > best[at]) continue;
            if (at.Node == end)
            {
                var path = new List<(int, Edge)>();
                for (var n = at; n != (start, 0); n = via[n].Prev) path.Add((n.Node, via[n].Edge));
                path.Add((start, default));
                path.Reverse();
                return path;
            }
            foreach (var e in g.Links[at.Node])
            {
                var (p, q) = (g.Nodes[at.Node], g.Nodes[e.To]);
                int dir = !turns || e.Shaft ? 0 : Math.Abs(p.At.X - q.At.X) > Math.Abs(p.At.Y - q.At.Y) ? 1 : 2;
                double d = dist + Weight(p, q, e) + (turns && at.Dir != 0 && dir != 0 && dir != at.Dir ? TurnCost : 0);
                var key = (e.To, dir);
                if (best.TryGetValue(key, out double known) && known <= d + 1e-12) continue;
                best[key] = d;
                via[key] = (at, e);
                queue.Enqueue(key, d);
            }
        }
        return null;

        double Weight((Guid Floor, Point2 At, Guid? Node) p, (Guid Floor, Point2 At, Guid? Node) q, Edge e)
        {
            // Крошечная добавка за звено выбирает из равных путей тот, где меньше точек.
            double w = e.Length + 1e-7;
            switch (mode)
            {
                case RouteMode.ExistingTrays: return e.Tray is not null || e.Shaft ? w : w * 1000;
                case RouteMode.Cheapest:
                    return w * cable + (e.Shaft ? s.Costs.Slab : e.Tray is not null ? 0 : w * tray + WallCrossings(s, p.Floor, p.At, q.At, z) * s.Costs.Wall);
                case RouteMode.AlongWalls when e.Tray is null && !e.Shaft:
                    Point2 mid = new((p.At.X + q.At.X) / 2, (p.At.Y + q.At.Y) / 2);
                    return walls[p.Floor].Any(o => Shapes.DistanceTo(mid, o.Points[0], o.Points[1]) <= WallReach && Parallel(o, p.At, q.At)) ? w : w * 1.5;
                default: return w;
            }
        }

        static bool Parallel(PlanObject o, Point2 a, Point2 b)
        {
            double x = o.Points[1].X - o.Points[0].X, y = o.Points[1].Y - o.Points[0].Y, u = b.X - a.X, v = b.Y - a.Y;
            return Math.Abs(x * v - y * u) < 0.05 * Math.Sqrt((x * x + y * y) * (u * u + v * v));
        }
    }

    // ---------- Построение линии ----------

    private static RouteVariant Apply(ProjectState s, Graph g, List<(int Node, Edge Via)> path, RouteMode mode,
        Guid from, Guid to, Guid cableTypeId, double z, Guid? newTray, double cable, double tray)
    {
        // Лишние точки на прямой убираются, кроме смены «лоток — новый участок».
        var keep = new List<int> { 0 };
        for (int i = 1; i < path.Count - 1; i++)
        {
            var (a, b, c) = (g.Nodes[path[keep[^1]].Node], g.Nodes[path[i].Node], g.Nodes[path[i + 1].Node]);
            bool same = a.Floor == b.Floor && b.Floor == c.Floor && path[i].Via.Tray == path[i + 1].Via.Tray && !path[i].Via.Shaft && !path[i + 1].Via.Shaft;
            if (same && Shapes.DistanceTo(b.At, a.At, c.At) < 1e-6) continue;
            keep.Add(i);
        }
        keep.Add(path.Count - 1);

        var targets = new List<RouteTarget> { new RouteTarget.AtDevice(from) };
        for (int k = 1; k < keep.Count - 1; k++)
        {
            int i = keep[k];
            var n = g.Nodes[path[i].Node];
            var trayId = path[i].Via.Tray ?? path[i + 1].Via.Tray;
            if (n.Node is { } id) targets.Add(new RouteTarget.AtNode(id));
            else if (trayId is { } x) targets.Add(new RouteTarget.OnSegment(x, n.At));
            else if (s.Nodes.Values.FirstOrDefault(o => o.DeviceId is null && o.FloorId == n.Floor && Math.Abs(o.Z - z) < 1e-6 && new Point2(o.X, o.Y).DistanceTo(n.At) < 1e-4) is { } old)
                targets.Add(new RouteTarget.AtNode(old.Id));
            else targets.Add(new RouteTarget.Free(n.At, z, n.Floor));
        }
        targets.Add(new RouteTarget.AtDevice(to));
        var before = s.Segments;
        var (state, line) = RouteEditor.AddLine(s, s.Devices[from].FloorId, targets, cableTypeId, z, straightOnly: true);

        double length = 0, fresh = 0, cost = 0;
        int slabs = 0, crossings = 0;
        var trays = state.Segments.ToBuilder();
        foreach (var pass in state.Lines[line].Path)
        {
            var x = state.Segments[pass.SegmentId];
            double l = Calculator.SegmentLength(state, x);
            length += l;
            cost += l * cable;
            if (Calculator.IsShaft(state, x)) { slabs++; cost += s.Costs.Slab; continue; }
            bool vertical = Calculator.IsVertical(state, x);
            if (!vertical)
            {
                int c = WallCrossings(state, state.Nodes[x.NodeA].FloorId, state.Position(x.NodeA).Xy, state.Position(x.NodeB).Xy, z);
                crossings += c;
                if (x.Kind != SegmentKind.Tray) cost += c * s.Costs.Wall;
            }
            if (x.Kind == SegmentKind.Tray || vertical) continue;
            fresh += l;
            cost += l * tray;
            if (newTray is { } type && !before.ContainsKey(x.Id)) trays[x.Id] = x with { Kind = SegmentKind.Tray, TrayTypeId = type };
        }
        state = state with { Segments = trays.ToImmutable() };
        var result = Calculator.Calculate(state, state.Lines[line]);
        var notes = new List<string>();
        if (result.Warning is { } w) notes.Add(w);
        if (result.Preliminary) notes.Add("Масштаб не подтверждён, длина предварительная.");
        if (mode == RouteMode.ExistingTrays && fresh > length - 1e-6) notes.Add("Подходящих лотков нет.");
        return new(mode, state, line, length, fresh, cost, crossings, slabs, notes, [.. keep.Select(i => (g.Nodes[path[i].Node].Floor, g.Nodes[path[i].Node].At))]);
    }
}
