namespace Visit.Core;

/// <summary>Подробность объёмной модели. Состав объектов и порты в обоих режимах одинаковы.</summary>
public enum SceneDetail { Normal, Light }

public enum SceneKind { Floor, PlanObject, Device, RackItem, Port, PatchCord, Segment }

/// <summary>Предмет сцены со ссылкой на объект проекта.</summary>
/// <param name="Id">Объект проекта: устройство, участок, объект плана, соединение или этаж.</param>
/// <param name="Anchor">Точка объекта из проекта, а не середина фигуры.</param>
/// <param name="Blocks">Закрывает обзор камер в расчёте.</param>
public sealed record SceneItem(SceneKind Kind, Guid Id, Guid FloorId, string Name, Point3 Anchor, IReadOnlyList<Mesh> Meshes, bool Blocks = false)
{
    public PortRef? Port { get; init; }
    /// <summary>Куда обращена лицевая сторона порта или шкафа.</summary>
    public Point3 Facing { get; init; }
    public Point3 Min { get; } = Corner(Meshes, Math.Min, double.PositiveInfinity);
    public Point3 Max { get; } = Corner(Meshes, Math.Max, double.NegativeInfinity);

    private static Point3 Corner(IReadOnlyList<Mesh> meshes, Func<double, double, double> pick, double start)
    {
        var r = new Point3(start, start, start);
        foreach (var m in meshes) foreach (var p in m.Points) r = new(pick(r.X, p.X), pick(r.Y, p.Y), pick(r.Z, p.Z));
        return r;
    }

    /// <summary>Расстояние до непрозрачной грани предмета вдоль луча.</summary>
    public double? Hit(Point3 from, Point3 d)
    {
        double near = 0, far = double.PositiveInfinity;
        foreach (var (o, v, a, b) in new[] { (from.X, d.X, Min.X, Max.X), (from.Y, d.Y, Min.Y, Max.Y), (from.Z, d.Z, Min.Z, Max.Z) })
        {
            if (Math.Abs(v) < 1e-12) { if (o < a - 1e-6 || o > b + 1e-6) return null; continue; }
            double p = (a - 1e-6 - o) / v, q = (b + 1e-6 - o) / v;
            (near, far) = (Math.Max(near, Math.Min(p, q)), Math.Min(far, Math.Max(p, q)));
            if (near > far) return null;
        }
        double? best = null;
        foreach (var m in Meshes) if (!m.IsClear && m.Hit(from, d) is { } t && !(t >= best)) best = t;
        return best;
    }
}

/// <summary>Что показать. Проект при построении сцены не меняется.</summary>
public sealed record SceneOptions(Guid FloorId, bool WholeBuilding = false, SceneDetail Detail = SceneDetail.Normal)
{
    /// <summary>Место устройства в показанном состоянии объекта; null — его там нет.</summary>
    public Func<Device, Placement?> Where { get; init; } = d => new(d.FloorId, d.X, d.Y, d.Z);
    public Func<SystemKind, bool> Layer { get; init; } = _ => true;
    /// <summary>Линии, которые есть в показанном состоянии объекта.</summary>
    public Func<CableLine, bool> Line { get; init; } = _ => true;
    /// <summary>Скрыть участки и лотки без линий: до работ их ещё нет.</summary>
    public bool OnlyUsed { get; init; }
    public bool ShowBuilding { get; init; } = true;
    /// <summary>Участки с превышенным заполнением.</summary>
    public IReadOnlySet<Guid> Alerts { get; init; } = new HashSet<Guid>();
}

/// <summary>Попадание луча в предмет.</summary>
public sealed record SceneHit(SceneItem Item, double Distance, Point3 At);

/// <summary>
/// Объёмная модель, построенная из тех же координат, высот и углов, по которым считаются метраж и обзор.
/// Это представление для просмотра: обратно в проект из сцены ничего не записывается.
/// </summary>
/// <param name="Notes">Что показано условно или не показано.</param>
public sealed record Scene3D(SceneOptions Options, IReadOnlyList<SceneItem> Items, IReadOnlyList<string> Notes)
{
    public const string SelectedColor = "#D9480F";
    private const double Slab = 0.12, Door = 0.03;

    public int Triangles => Items.Sum(i => i.Meshes.Sum(m => m.Triangles.Length / 3));

    /// <summary>Перевод точки плана в оси сцены.</summary>
    public static Point3 At(Point2 p, double z) => new(p.X, -p.Y, z);
    public static Point2 ToPlan(Point3 p) => new(p.X, -p.Y);

    /// <summary>Горизонтальное направление устройства. Поворот на плане — по часовой стрелке от оси X.</summary>
    public static Point3 Direction(double rotationDeg, double tiltDeg = 0)
    {
        var (sin, cos) = Math.SinCos(rotationDeg * Math.PI / 180);
        var (down, along) = Math.SinCos(tiltDeg * Math.PI / 180);
        return new(cos * along, -sin * along, -down);
    }

    /// <summary>Границы предметов; null — сцена пуста.</summary>
    public (Point3 Min, Point3 Max)? Bounds(Func<SceneItem, bool>? of = null)
    {
        var list = Items.Where(i => i.Meshes.Count > 0 && (of is null || of(i))).ToList();
        return list.Count == 0 ? null : (new(list.Min(i => i.Min.X), list.Min(i => i.Min.Y), list.Min(i => i.Min.Z)), new(list.Max(i => i.Max.X), list.Max(i => i.Max.Y), list.Max(i => i.Max.Z)));
    }

    /// <summary>Ближайший предмет на луче.</summary>
    public SceneHit? Pick(Point3 from, Point3 direction, Func<SceneItem, bool>? of = null)
    {
        var d = direction.Unit;
        SceneHit? best = null;
        foreach (var i in Items) if ((of is null || of(i)) && i.Hit(from, d) is { } t && !(t >= best?.Distance)) best = new(i, t, from + d * t);
        return best;
    }

    /// <summary>
    /// Видимый объём камеры: лучи по краям кадра обрываются на полу, преградах и на высоте верха стен.
    /// Дальность — где плотность падает до порога обнаружения, не больше 40 м.
    /// </summary>
    public Mesh ViewVolume(ProjectState s, CameraView c)
    {
        const int steps = 24, rows = 12;
        double floor = s.Floors[Options.FloorId].Elevation, v = Math.Min(c.Vfov ?? 0, 178), h = Math.Min(c.Hfov, 178);
        double depth = c.ResolutionX is { } n && s.Threshold(ViewLevel.Detection) is > 0 and var least ? Math.Min(40, n / least / CameraView.Strip(h, 1)) : 10;
        var pose = ScenePose.Of(c with { Hfov = h }, floor);
        double ceiling = Math.Max(c.Z + 0.05, s.PlanObjects.Values.Where(x => x.FloorId == Options.FloorId && x.Kind is PlanObjectKind.Wall or PlanObjectKind.Column).Select(x => x.Height).DefaultIfEmpty(c.Z + 1).Max());
        var (from, axis, right, up) = (pose.Eye, pose.Look, pose.Right, pose.Up);
        Point3 End(double x, double y)
        {
            var d = axis + right * (x * Math.Tan(h * Math.PI / 360)) + up * (y * Math.Tan(v * Math.PI / 360));
            double reach = Pick(from, d, i => i.Blocks || i.Kind == SceneKind.Floor && i.Id == Options.FloorId)?.Distance ?? double.PositiveInfinity;
            // Пол считается бесконечным: вне контура плана луч обрывается на той же отметке.
            if (d.Z < -1e-9) reach = Math.Min(reach, c.Z / -d.Unit.Z);
            // Выше стен показывать нечего: луч обрывается у потолка, за который принят верх самой высокой преграды.
            if (d.Z > 1e-9) reach = Math.Min(reach, (ceiling - c.Z) / d.Unit.Z);
            // Граница чуть не доходит до поверхности, иначе они мерцали бы друг в друге.
            return from + d.Unit * (Math.Min(reach, depth * d.Length) * 0.996);
        }
        // Дальняя граница складывается из сетки лучей: у низкого потолка верхние обрываются рано, а средние идут дальше.
        var end = new Point3[steps + 1, rows + 1];
        for (int i = 0; i <= steps; i++) for (int j = 0; j <= rows; j++) end[i, j] = End(2.0 * i / steps - 1, 2.0 * j / rows - 1);
        var m = new MeshBuilder("#2E1F7A9C");
        for (int i = 0; i < steps; i++)
        {
            m.Triangle(from, end[i + 1, rows], end[i, rows]).Triangle(from, end[i, 0], end[i + 1, 0]);
            for (int j = 0; j < rows; j++) m.Quad(end[i, j], end[i, j + 1], end[i + 1, j + 1], end[i + 1, j]);
        }
        for (int j = 0; j < rows; j++) m.Triangle(from, end[0, j + 1], end[0, j]).Triangle(from, end[steps, j], end[steps, j + 1]);
        return m.Build();
    }

    // ---------- Построение ----------

    public static Scene3D Build(ProjectState s, NetworkMap net, SceneOptions o)
    {
        var items = new List<SceneItem>();
        var notes = new List<string>();
        bool light = o.Detail == SceneDetail.Light;
        var building = s.Floors[o.FloorId].BuildingId;
        var floors = s.Floors.Values.Where(f => o.WholeBuilding ? f.BuildingId == building : f.Id == o.FloorId).OrderBy(f => f.Elevation).ThenBy(f => f.Order).ToList();
        var shown = floors.Select(f => f.Id).ToHashSet();
        double Base(Guid floor) => s.Floors[floor].Elevation;

        if (floors.Count > 1 && floors.GroupBy(f => Math.Round(f.Elevation, 3)).Any(g => g.Count() > 1)) notes.Add("У этажей одинаковые отметки, они показаны один в другом. Задайте отметки в свойствах этажа.");
        foreach (var f in floors) AddFloor(f);
        if (o.ShowBuilding) foreach (var x in s.PlanObjects.Values.Where(x => shown.Contains(x.FloorId))) AddObject(x);
        AddDevices();
        AddSegments();
        return new(o, items, notes);

        void Add(SceneKind kind, Guid id, Guid floor, string name, Point3 anchor, bool blocks, params MeshBuilder[] parts) =>
            items.Add(new(kind, id, floor, name, anchor, [.. parts.Where(p => !p.IsEmpty).Select(p => p.Build())], blocks));

        void AddFloor(Floor f)
        {
            List<Point2> outline;
            if (s.PlanOf(f.Id) is { } p) outline = [p.ToWorld(new(0, 0)), p.ToWorld(new(p.Width, 0)), p.ToWorld(new(p.Width, p.Height)), p.ToWorld(new(0, p.Height))];
            else
            {
                var all = s.PlanObjects.Values.Where(x => x.FloorId == f.Id).SelectMany(x => x.Points).Concat(s.Devices.Values.Where(d => d.FloorId == f.Id).Select(d => new Point2(d.X, d.Y)))
                    .Concat(s.Nodes.Values.Where(n => n.FloorId == f.Id).Select(n => s.Position(n).Xy)).DefaultIfEmpty(new(5, 5)).ToList();
                double x0 = all.Min(q => q.X) - 2, x1 = all.Max(q => q.X) + 2, y0 = all.Min(q => q.Y) - 2, y1 = all.Max(q => q.Y) + 2;
                outline = [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
            }
            // Перекрытия над нижним этажом прозрачны, чтобы не закрывать то, что под ними; в облегчённом режиме от них остаётся контур.
            bool solid = f == floors[0];
            Add(SceneKind.Floor, f.Id, f.Id, s.FloorTitle(f.Id), At(outline[0], f.Elevation), false,
                solid ? new MeshBuilder("#E9EDF0").Prism(outline, f.Elevation - Slab, f.Elevation) : light ? new MeshBuilder("#30B9C4CC") : new MeshBuilder("#30B9C4CC").Area(outline, f.Elevation),
                new MeshBuilder("#9AA7B1").Border(outline, f.Elevation - Slab / 2, 0.05, Slab));
        }

        void AddObject(PlanObject x)
        {
            double z = Base(x.FloorId), top = z + Math.Max(x.Height, 0.05);
            var at = At(x.Points[0], z);
            MeshBuilder Panel(string color, double thick, double from, double to)
            {
                Point3 a = At(x.Points[0], (from + to) / 2), b = At(x.Points[1], (from + to) / 2);
                return new MeshBuilder(color).Bar(a, b, thick, to - from);
            }
            double Wall() => s.PlanObjects.Values.Where(w => w.Kind == PlanObjectKind.Wall && w.FloorId == x.FloorId).OrderBy(w => Shapes.DistanceTo(x.Points[0], w.Points[0], w.Points[1])).FirstOrDefault()?.Size ?? 0.2;
            switch (x.Kind)
            {
                case PlanObjectKind.Wall: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, true, Panel("#D5CDC2", Math.Max(x.Size, 0.02), z, top)); break;
                // Проёмы в расчёте обзора закрыты, поэтому и здесь это полотна на стене, а не отверстия.
                case PlanObjectKind.Door: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, Panel("#9C6B3F", Wall() + Door, z, top)); break;
                case PlanObjectKind.Window: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, Panel("#8FC1DD", Wall() + Door, Math.Max(z, top - 1.5), top)); break;
                case PlanObjectKind.Column: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, true, new MeshBuilder("#B9AFA2").Prism(x.Points, z, top)); break;
                case PlanObjectKind.Obstacle: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, true, new MeshBuilder("#C08A4E").Prism(x.Points, z, top)); break;
                case PlanObjectKind.Stairs: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, Stairs(x, z, top)); break;
                case PlanObjectKind.Room: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, new MeshBuilder("#5B7F95").Border(x.Points, z + 0.02, 0.08, 0.04)); break;
                case PlanObjectKind.Passage: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, Panel("#2E8B57", Math.Max(x.Size, 0.05), z, z + 0.05)); break;
                case PlanObjectKind.WifiPoint: Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, new MeshBuilder("#2B9FD9").Tube(at, at + new Point3(0, 0, 0.3), 0.08, light ? 4 : 10)); break;
                default:
                    bool zone = x.Kind == PlanObjectKind.Zone;
                    string color = zone ? "#1F6FEB" : "#C62828", clear = zone ? "#221F6FEB" : "#26C62828";
                    var border = new MeshBuilder(color).Border(x.Points, z + 0.03, 0.08, 0.05);
                    if (light) { Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, border); break; }
                    // Зона наблюдения — плоскость на высоте наблюдения; запретная зона — объём.
                    Add(SceneKind.PlanObject, x.Id, x.FloorId, x.Name, at, false, border, zone ? new MeshBuilder(clear).Area(x.Points, top) : new MeshBuilder(clear).Prism(x.Points, z, top));
                    break;
            }
        }

        MeshBuilder Stairs(PlanObject x, double z, double top)
        {
            var m = new MeshBuilder("#A9B4BC");
            // Форма маршей в проекте не задана: ступени условны, габарит настоящий.
            if (light || x.Points.Length != 4) return m.Prism(x.Points, z, z + Math.Min(0.2, top - z));
            var (a, b, c, d) = (x.Points[0], x.Points[1], x.Points[2], x.Points[3]);
            if (a.DistanceTo(b) < b.DistanceTo(c)) (a, b, c, d) = (b, c, d, a);
            static Point2 Mix(Point2 p, Point2 q, double t) => new(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t);
            int n = Math.Clamp((int)(a.DistanceTo(b) / 0.3), 2, 20);
            for (int i = 0; i < n; i++) m.Prism([Mix(a, b, (double)i / n), Mix(a, b, (i + 1.0) / n), Mix(d, c, (i + 1.0) / n), Mix(d, c, (double)i / n)], z, z + (top - z) * (i + 1) / n);
            return m;
        }

        void AddDevices()
        {
            foreach (var d in s.Devices.Values)
            {
                if (o.Where(d) is not { } at || !shown.Contains(at.FloorId)) continue;
                if (d.CabinetId is { } c && s.Devices.TryGetValue(c, out var home) && EquipmentEditor.InsideOf(d, home) && o.Where(home) is not null) continue;
                if (!o.Layer(d.System)) continue;
                if (d.Type == DeviceType.Cabinet) AddCabinet(d, at); else AddDevice(d, at);
            }
        }

        void AddDevice(Device d, Placement at)
        {
            var p = At(new(at.X, at.Y), Base(at.FloorId) + at.Z);
            bool gone = !d.IsActive() && o.Where(d) is not null && !o.OnlyUsed;
            var body = new MeshBuilder(gone ? "#A7B0B7" : Systems.Color(d.System));
            var dark = new MeshBuilder("#20272D");
            var white = new MeshBuilder("#F4F6F7");
            Point3 f = Direction(d.RotationDeg), up = new(0, 0, 1), r = f.Cross(up);
            int sides = light ? 6 : 16;
            void Panel(MeshBuilder m, double width, double height, double depth, double shift = 0) => m.Box(p + f * shift, r * (width / 2), up * (height / 2), f * (depth / 2));
            switch (d.Type)
            {
                case DeviceType.Camera:
                    var axis = Direction(d.RotationDeg, d.Info.TiltDeg);
                    var top = r.Cross(axis);
                    body.Box(p - axis * 0.03, axis * 0.11, r * 0.045, top * 0.045);
                    dark.Tube(p + axis * 0.08, p + axis * 0.14, 0.032, sides);
                    white.Box(p - axis * 0.05 + new Point3(0, 0, 0.075), f * 0.02, r * 0.02, up * 0.035);
                    break;
                case DeviceType.Socket or DeviceType.PowerPoint: Panel(body, 0.085, 0.085, 0.03); Panel(white, 0.05, 0.03, 0.01, 0.017); break;
                case DeviceType.AccessPoint or DeviceType.FireDetector: body.Tube(p - up * 0.025, p + up * 0.025, 0.1, sides); white.Tube(p - up * 0.035, p - up * 0.025, 0.045, sides); break;
                case DeviceType.MotionDetector: Panel(body, 0.06, 0.11, 0.05); Panel(white, 0.04, 0.04, 0.01, 0.026); break;
                case DeviceType.Reader or DeviceType.DoorPhone: Panel(body, 0.08, 0.15, 0.03); Panel(dark, 0.05, 0.05, 0.01, 0.016); break;
                case DeviceType.Speaker: Panel(body, 0.2, 0.28, 0.12); Panel(dark, 0.14, 0.2, 0.01, 0.061); break;
                case DeviceType.Phone: Panel(body, 0.2, 0.08, 0.2); Panel(dark, 0.05, 0.03, 0.18); break;
                case DeviceType.RadioBridge: Panel(body, 0.26, 0.26, 0.06); Panel(white, 0.2, 0.2, 0.01, 0.031); break;
                case DeviceType.PoeExtender: Panel(body, 0.1, 0.04, 0.08); break;
                default:
                    // Стоечное оборудование вне шкафа: размеры по модели, если они известны.
                    var model = s.ModelOf(d);
                    double height = Math.Max(1, model?[Param.HeightU] ?? 1) * Rack.UnitMm / 1000, depth = Math.Clamp(model?[Param.DepthMm] ?? 250, 40, 1200) / 1000;
                    Panel(body, 0.44, height, depth);
                    Panel(dark, 0.4, height * 0.5, 0.01, depth / 2);
                    break;
            }
            items.Add(new(SceneKind.Device, d.Id, at.FloorId, d.Name, p, [.. new[] { body, dark, white }.Where(m => !m.IsEmpty).Select(m => m.Build())]) { Facing = f });
        }

        void AddCabinet(Device d, Placement at)
        {
            const double k = 0.001, side = 0.03;
            var model = s.ModelOf(d);
            var rack = Rack.Items(s, d.Id).Where(x => o.Where(x.Device) is not null).ToList();
            int units = Rack.ShownUnits(s, d);
            double depth = Math.Clamp(model?[Param.DepthMm] ?? 450, 100, 1500) * k, inner = units * Rack.UnitMm * k, height = inner + 2 * side, width = Rack.FaceMm * k + 2 * side;
            if (model?[Param.DepthMm] is null || model?[Param.Units] is null) notes.Add($"{d.Name}: размер показан условно, в карточке модели нет высоты или глубины.");
            double floor = Base(at.FloorId);
            // Точка установки — место ввода кабеля. Напольный шкаф стоит на полу, настенный висит серединой на этой высоте.
            double bottom = model?.Text(Param.Mounting)?.Contains("наполь", StringComparison.OrdinalIgnoreCase) == true ? floor : Math.Max(floor, floor + at.Z - height / 2);
            Point3 f = Direction(d.RotationDeg), up = new(0, 0, 1), r = up.Cross(f), c = At(new(at.X, at.Y), bottom + height / 2);
            var shell = new MeshBuilder("#4A565F");
            foreach (int q in new[] { -1, 1 })
            {
                shell.Box(c + r * (q * (width - side) / 2), r * (side / 2), f * (depth / 2), up * (height / 2));
                shell.Box(c + up * (q * (height - side) / 2), r * (width / 2 - side), f * (depth / 2), up * (side / 2));
            }
            items.Add(new(SceneKind.Device, d.Id, at.FloorId, d.Name, At(new(at.X, at.Y), floor + at.Z), [shell.Build()]) { Facing = f });

            var ends = new Dictionary<PortRef, (Point3 At, Point3 Out)>();
            foreach (var x in rack)
            {
                if (x.From is not { } u) { notes.Add($"{d.Name}: {x.Device.Name} не размещён на юните и не показан."); continue; }
                // Виды спереди и сзади: лицо устройства обращено к своей стороне шкафа.
                Point3 face = x.Rear ? f * -1 : f, right = up.Cross(face);
                double low = bottom + side + (u - 1) * Rack.UnitMm * k, h = (x.Units ?? 1) * Rack.UnitMm * k;
                double own = Math.Min((x.Model?[Param.DepthMm] ?? 0) is > 0 and var given ? given * k : depth * 0.4, depth - 0.03), front = depth / 2 - 0.02;
                if (x.Device.Type is DeviceType.PatchPanel or DeviceType.Organizer or DeviceType.OpticalCross) own = Math.Min(own, Math.Max(0.05, (x.Model?[Param.DepthMm] ?? 50) * k));
                Point3 Face(double mmX, double mmY, double outward) => At(new(at.X, at.Y), 0) + right * ((mmX - Rack.FaceMm / 2) * k) + up * (low + mmY * k) + face * (front + outward);
                var middle = Face(Rack.FaceMm / 2, h / k / 2, -own / 2);
                string color = x.Device.Type switch { DeviceType.PatchPanel or DeviceType.Organizer or DeviceType.OpticalCross => "#2B3238", DeviceType.Shelf => "#9AA5AD", DeviceType.Ups => "#3A3F45", _ => "#DDE3E7" };
                items.Add(new(SceneKind.RackItem, x.Device.Id, at.FloorId, x.Device.Name, Face(Rack.FaceMm / 2, h / k / 2, 0),
                    [new MeshBuilder(color).Box(middle, right * (Rack.FaceMm * k / 2 - 0.001), up * (h / 2 - 0.0008), face * (own / 2)).Build()]) { Facing = face });
                var ports = net.Table(x.Device);
                if (ports.Count > Rack.MaxDrawnPorts) notes.Add($"{x.Device.Name}: портов больше {Rack.MaxDrawnPorts}, на панели они не показаны.");
                if (ports.Count is 0 or > Rack.MaxDrawnPorts) continue;
                for (int i = 0; i < ports.Count; i++)
                {
                    var (column, row, columns, rows) = Rack.PortCell(i, ports.Count);
                    double w = Math.Min(15, Rack.FaceMm * 0.58 / columns), px = Rack.FaceMm - 12 - (columns - column - 0.5) * w;
                    double py = Rack.UnitMm / 2 + (rows == 2 ? (0.5 - row) * Rack.UnitMm * 0.45 : 0), ph = Math.Min(w * 0.85, Rack.UnitMm / rows * 0.75);
                    var centre = Face(px, py, 0.002);
                    items.Add(new(SceneKind.Port, x.Device.Id, at.FloorId, $"{x.Device.Name}, порт {ports[i].Port.Ref.Number}: {(ports[i].State == PortState.Free ? "свободен" : ports[i].With)}", centre,
                        [new MeshBuilder(LinkColors.Of(ports[i].State)).Box(centre, right * (w * 0.42 * k), up * (ph / 2 * k), face * 0.002).Build()]) { Port = ports[i].Port.Ref, Facing = face });
                    ends[ports[i].Port.Ref] = (centre, face);
                }
            }
            foreach (var link in s.Links.Values.Where(x => x.Kind == LinkKind.Patch))
            {
                if (!ends.TryGetValue(link.A, out var a) || !ends.TryGetValue(link.B, out var b)) continue;
                var m = new MeshBuilder(LinkColors.Of(link));
                int n = light ? 4 : 10;
                double bulge = 0.04 + (a.At - b.At).Length * 0.25;
                Point3 p1 = a.At + a.Out * bulge, p2 = b.At + b.Out * bulge, last = a.At;
                for (int i = 1; i <= n; i++)
                {
                    double t = (double)i / n, q = 1 - t;
                    var next = a.At * (q * q * q) + p1 * (3 * q * q * t) + p2 * (3 * q * t * t) + b.At * (t * t * t);
                    m.Tube(last, next, 0.0028, light ? 3 : 6);
                    last = next;
                }
                items.Add(new(SceneKind.PatchCord, link.Id, at.FloorId, $"Патч-корд: {s.Devices[link.A.DeviceId].Name}, порт {link.A.Number} — {s.Devices[link.B.DeviceId].Name}, порт {link.B.Number}", a.At, [m.Build()]));
            }
        }

        void AddSegments()
        {
            var lines = s.Lines.Values.Where(o.Line).SelectMany(l => l.Path.Select(p => p.SegmentId).Distinct().Select(id => (id, l))).ToLookup(x => x.id, x => x.l);
            bool skewed = false, outside = false;
            foreach (var x in s.Segments.Values)
            {
                Guid fa = s.Nodes[x.NodeA].FloorId, fb = s.Nodes[x.NodeB].FloorId;
                if (!shown.Contains(fa) && !shown.Contains(fb)) continue;
                var own = lines[x.Id].ToList();
                if (o.OnlyUsed && own.Count == 0 || x.Kind == SegmentKind.Cable && own.Count > 0 && !own.Any(l => o.Layer(Systems.Of(s, l)))) continue;
                var (a, za) = s.Position(x.NodeA);
                var (b, zb) = s.Position(x.NodeB);
                Point3 p = At(a, Base(fa) + za), q = At(b, Base(fb) + zb);
                string name = "Участок трассы";
                if (fa != fb)
                {
                    name = $"Переход: {s.FloorTitle(fa)} — {s.FloorTitle(fb)}";
                    if (s.Floors[fa].BuildingId != s.Floors[fb].BuildingId)
                    {
                        // Взаимное положение корпусов в проекте не задано: показан только выход из здания.
                        outside = true;
                        if (!shown.Contains(fa)) (p, q) = (q, p);
                        q = p + new Point3(0, 0, 1);
                    }
                    else skewed |= a.DistanceTo(b) > 0.05;
                }
                var types = own.Where(l => o.Layer(Systems.Of(s, l))).Select(l => l.CableTypeId).Distinct().ToList();
                string color = o.Alerts.Contains(x.Id) ? "#B42318" : types.Count == 1 ? s.CableTypes[types[0]].Color : types.Count == 0 ? "#7A8691" : "#1D2830";
                var parts = new List<MeshBuilder>();
                if (x.Kind == SegmentKind.Tray && fa == fb)
                {
                    var type = x.TrayTypeId is { } id ? s.TrayTypes.GetValueOrDefault(id) : null;
                    name = type?.Name ?? "Лоток";
                    parts.Add(Tray(p, q, type, light));
                }
                // Толщина кабеля и пучка условна: настоящие 5–6 мм на модели здания не видны.
                if (x.Kind != SegmentKind.Tray || own.Count > 0) parts.Add(new MeshBuilder(color).Tube(p, q, Math.Min(0.022 + 0.002 * Math.Max(0, own.Count - 1), 0.04), light ? 3 : 6));
                Add(SceneKind.Segment, x.Id, shown.Contains(fa) ? fa : fb, name + (own.Count > 0 ? $": {(own.Count <= 4 ? string.Join(", ", own.OrderBy(l => l.Number).Select(l => l.Name)) : $"{own.Count} каб.")}" : ""), p, false, [.. parts]);
            }
            if (skewed) notes.Add("Планы этажей не совмещены: переход между ними показан наклонно. На длину это не влияет, она считается по высоте.");
            if (outside) notes.Add("Взаимное положение корпусов в проекте не задано: линия в другой корпус показана выходом вверх.");
        }
    }

    /// <summary>Лоток и канал — открытый профиль, гофра и труба — трубка. Ширина и высота выведены из полезного сечения 2 : 1.</summary>
    private static MeshBuilder Tray(Point3 a, Point3 b, TrayType? type, bool light)
    {
        var m = new MeshBuilder("#8D99A3");
        double section = Math.Max(type?.Section ?? 2500, 50), radius = Math.Sqrt(section / Math.PI) / 1000;
        if (type?.Kind is TrayKind.Corrugated or TrayKind.PndPipe or TrayKind.PvcPipe) return m.Tube(a, b, radius + 0.002, light ? 6 : 12);
        double w = Math.Sqrt(section * 2) / 1000, h = Math.Sqrt(section / 2) / 1000;
        var axis = b - a;
        if (axis.Length < 1e-9) return m;
        var d = axis.Unit;
        var side = Math.Abs(d.Z) > 1 - 1e-9 ? new Point3(1, 0, 0) : new Point3(0, 0, 1).Cross(d).Unit;
        var up = d.Cross(side);
        // Кабель идёт по оси участка, дно лотка — под ним.
        m.Bar(a - up * (h / 2), b - up * (h / 2), w, 0.004);
        foreach (int q in new[] { -1, 1 }) m.Bar(a + side * (q * w / 2), b + side * (q * w / 2), 0.004, h);
        return m;
    }
}
