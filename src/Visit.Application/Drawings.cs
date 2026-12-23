using Visit.Core;

namespace Visit.Application;

/// <summary>Подложка этажа для чертежа. Точки и размеры — в единицах плана.</summary>
/// <param name="Image">PNG или JPEG на весь план; null — план векторный.</param>
public sealed record Underlay(byte[]? Image, IReadOnlyList<IReadOnlyList<Point2>> Paths, IReadOnlyList<(Point2 At, double Height, double Rotation, string Text)> Texts);

public enum FloorDrawing { Plan, Routes, AsBuilt }

/// <summary>Узел структурной схемы: регистратор, сервер или коммутатор с подключёнными устройствами.</summary>
public sealed class NetworkNode(Device device)
{
    public Device Device => device;
    public List<(NetworkNode Node, string Port, string Speed, bool Over)> Children { get; } = [];
    public List<(string Port, Device D, bool Bad)> Leaves { get; } = [];
}

/// <summary>Дерево сети. Одно и то же строит окно «Схема сети» и чертёж.</summary>
public sealed record NetworkTree(IReadOnlyList<NetworkNode> Roots, IReadOnlyList<Device> Lonely)
{
    public static NetworkTree Create(ProjectState s, NetworkMap net)
    {
        static bool Hub(Device d) => NetworkMap.IsForwarder(d.Type) || d.Type is DeviceType.Recorder or DeviceType.Server;
        var hubs = s.Devices.Values.Where(d => d.IsActive() && Hub(d)).OrderBy(d => d.Type is DeviceType.Recorder or DeviceType.Server ? 0 : 1).ThenByDescending(d => net.Channels(d.Id).Count).ThenBy(d => d.Number).ToList();
        var loads = new Dictionary<Guid, TrunkLoad>();
        foreach (var t in net.Traffic().Trunks) foreach (var h in t.Channel.Hops) loads[h.Id] = t;
        var seen = new HashSet<Guid>();
        var roots = new List<NetworkNode>();
        foreach (var root in hubs)
        {
            if (!seen.Add(root.Id)) continue;
            var queue = new Queue<NetworkNode>([new(root)]);
            roots.Add(queue.Peek());
            while (queue.TryDequeue(out var n))
                foreach (var c in net.Channels(n.Device.Id).OrderBy(c => c.A.Number))
                {
                    if (c.B is not { } b || !s.Devices.TryGetValue(b.DeviceId, out var far) || !far.IsActive() || !seen.Add(far.Id)) continue;
                    var load = c.Hops.Select(h => loads.GetValueOrDefault(h.Id)).FirstOrDefault(t => t is not null);
                    bool over = c.Hops.Any(h => loads.GetValueOrDefault(h.Id)?.Exceeded == true);
                    string speed = c.Mbps is { } v ? $"{(load is null ? "" : $"{load.LoadMbps:0.#} из ")}{v:0} Мбит/с{(over ? " — перегрузка" : "")}" : "скорость неизвестна";
                    if (!Hub(far)) { n.Leaves.Add(($"{c.A.Number}", far, over)); continue; }
                    var child = new NetworkNode(far);
                    n.Children.Add((child, $"порт {c.A.Number} → порт {b.Number}", speed, over));
                    queue.Enqueue(child);
                }
        }
        return new(roots, [.. s.Devices.Values.Where(d => d.IsActive() && NetworkMap.NeedsPort(d.Type) && d.Type != DeviceType.Socket && !seen.Contains(d.Id)).OrderBy(d => d.Type).ThenBy(d => d.Number)]);
    }

    public IEnumerable<NetworkNode> Nodes() { var q = new Queue<NetworkNode>(Roots); while (q.TryDequeue(out var n)) { yield return n; foreach (var c in n.Children) q.Enqueue(c.Node); } }
}

/// <summary>Условные обозначения устройств для чертежа, миллиметры.</summary>
public static class Symbols
{
    /// <summary>Полуразмеры обозначения.</summary>
    public static (double W, double H) Half(DeviceType t) => t switch { DeviceType.Camera => (3, 2), DeviceType.Cabinet => (3, 3), _ => (2.8, 2.5) };

    public static void Draw(List<SheetItem> to, string layer, DeviceType type, Point2 at, double rotation, string color, double k = 1)
    {
        var (sin, cos) = Math.SinCos(rotation * Math.PI / 180);
        Point2 P(double x, double y) => new(at.X + (x * cos - y * sin) * k, at.Y + (x * sin + y * cos) * k);
        void Poly(bool closed, params (double X, double Y)[] p) => to.Add(new SheetPath(layer, [.. p.Select(q => P(q.X, q.Y))], closed, color, 0.3, closed ? "#FFFFFF" : null));
        void Box(double w, double h) => Poly(true, (-w, -h), (w, -h), (w, h), (-w, h));
        void Ring(double x, double y, double r, bool solid = false) => to.Add(new SheetCircle(layer, P(x, y), r * k, color, 0.3, solid ? color : "#FFFFFF"));
        switch (type)
        {
            case DeviceType.Camera: Poly(true, (-2.6, -1.7), (1.2, -1.7), (1.2, 1.7), (-2.6, 1.7)); Poly(true, (1.2, -0.6), (3, -1.7), (3, 1.7), (1.2, 0.6)); break;
            case DeviceType.Cabinet: Box(3, 3); Poly(false, (-2, -1.4), (2, -1.4)); Poly(false, (-2, 0), (2, 0)); Poly(false, (-2, 1.4), (2, 1.4)); break;
            case DeviceType.Switch: Box(3, 1.7); for (int i = 0; i < 4; i++) { double x = -2.2 + i * 1.2; Poly(true, (x, -0.4), (x + 0.8, -0.4), (x + 0.8, 0.5), (x, 0.5)); } break;
            case DeviceType.Socket: Ring(0, 0, 2.1); Poly(true, (-0.9, -0.6), (0.9, -0.6), (0.9, 0.7), (-0.9, 0.7)); break;
            case DeviceType.AccessPoint: Ring(0, 0, 2.4); Ring(0, 0, 1.4); Ring(0, 0, 0.4, true); break;
            case DeviceType.Reader: Box(1.8, 2.6); Poly(false, (-1, 0), (1, 0)); break;
            case DeviceType.DoorPhone: Box(2, 2.7); Ring(0, -1, 0.7); Poly(false, (-0.8, 1.2), (0.8, 1.2)); break;
            case DeviceType.FireDetector: Ring(0, 0, 2.4); Poly(true, (0, -1.4), (1.1, 1), (-1.1, 1)); break;
            case DeviceType.MotionDetector: Poly(true, (0, -2.6), (2.6, 2), (-2.6, 2)); Ring(0, 0.6, 0.6); break;
            case DeviceType.Speaker: Poly(true, (-2.4, -1), (-0.6, -1), (1.8, -2.6), (1.8, 2.6), (-0.6, 1), (-2.4, 1)); break;
            case DeviceType.Phone: Box(2.4, 2.4); for (int i = 0; i < 9; i++) Ring(-1.2 + i % 3 * 1.2, -1.2 + i / 3 * 1.2, 0.2, true); break;
            case DeviceType.Recorder: Box(3, 1.8); Poly(false, (-2.2, 0.6), (0.6, 0.6)); Ring(2, 0.6, 0.45); break;
            case DeviceType.Server: Box(3, 2.5); Poly(false, (-3, 0), (3, 0)); Ring(2, -1.2, 0.45); Ring(2, 1.3, 0.45); break;
            case DeviceType.Ups or DeviceType.Battery: Box(2.4, 2.5); Poly(false, (0.3, -1.7), (-0.9, 0.2), (0.9, -0.2), (-0.3, 1.8)); break;
            case DeviceType.PatchPanel: Box(3.2, 1.5); for (int i = 0; i < 5; i++) { double x = -2.6 + i * 1.1; Poly(true, (x, -0.4), (x + 0.7, -0.4), (x + 0.7, 0.4), (x, 0.4)); } break;
            case DeviceType.OpticalCross: Box(3.2, 1.5); for (int i = 0; i < 5; i++) Ring(-2.2 + i * 1.1, 0, 0.4); break;
            case DeviceType.RadioBridge: Box(2.2, 2.4); Poly(false, (-1, 1.2), (0, -1.2), (1, 1.2)); break;
            case DeviceType.PoeExtender: Box(2.6, 1.6); Poly(false, (-1.6, 0), (1.6, 0)); Poly(false, (0.8, -0.8), (1.6, 0), (0.8, 0.8)); break;
            case DeviceType.PowerPoint: Ring(0, 0, 2.4); Poly(false, (0.3, -1.5), (-0.9, 0.2), (0.9, -0.2), (-0.3, 1.5)); break;
            default: Box(3, 1.7); Poly(false, (-2, 0), (2, 0)); break;
        }
    }
}

/// <summary>Чертежи проекта. Каждый метод возвращает готовые листы без привязки к формату файла.</summary>
public static class Drawings
{
    private const string Red = "#C62828", Grey = "#7A8691", Green = "#1F7A4D";

    // ---------- Этаж ----------

    /// <param name="underlay">Подложка плана; null — плана нет или он не читается.</param>
    /// <param name="number">Номер листа и всего листов.</param>
    public static Sheet Floor(ProjectState s, ProjectResult r, Guid floorId, FloorDrawing kind, Underlay? underlay, SheetSettings settings, int number, int count)
    {
        var floor = s.Floors[floorId];
        string name = kind switch { FloorDrawing.Plan => "План расположения оборудования", FloorDrawing.Routes => "Схема оборудования и кабельных трасс", _ => "Исполнительная схема" } + $". {s.FloorTitle(floorId)}";
        var plan = s.PlanOf(floorId);
        var facts = AsBuilt.Devices(s).ToDictionary(f => f.Device.Id, f => f.Fact);
        var lineFacts = AsBuilt.Lines(s, r).ToDictionary(f => f.Line.Id);
        // Оборудование внутри шкафа показывает лист шкафа, на плане его место занимает сам шкаф.
        bool Inside(Device d) => d.CabinetId is { } c && s.Devices.TryGetValue(c, out var home) && EquipmentEditor.InsideOf(d, home);
        var devices = s.Devices.Values.Where(d => d.FloorId == floorId && d.IsActive() && !Inside(d)).OrderBy(d => d.Type).ThenBy(d => d.Number).ToList();
        // В исполнительной схеме остаётся только подтверждённое: проектное место факт не заменяет.
        if (kind == FloorDrawing.AsBuilt) devices = [.. devices.Where(d => facts[d.Id]?.Installed == true)];
        var lines = s.Lines.Values.Where(l => kind != FloorDrawing.AsBuilt || lineFacts[l.Id].Fact is not null).ToList();
        var onSegment = lines.SelectMany(l => l.Path.Select(p => (p.SegmentId, l))).ToLookup(x => x.SegmentId, x => x.l);
        var segments = kind == FloorDrawing.Plan ? [] : s.Segments.Values.Where(x => s.Nodes[x.NodeA].FloorId == floorId && !Calculator.IsShaft(s, x) && (onSegment[x.Id].Any() || x.Kind == SegmentKind.Tray && kind == FloorDrawing.Routes)).OrderBy(x => x.Id).ToList();
        var objects = s.PlanObjects.Values.Where(o => o.FloorId == floorId && o.Kind is not (PlanObjectKind.WifiPoint or PlanObjectKind.Forbidden or PlanObjectKind.Passage or PlanObjectKind.Zone)).OrderBy(o => o.Id).ToList();

        var points = new List<Point2>();
        if (plan is not null) { var (lo, hi) = plan.Bounds(); points.AddRange([lo, hi]); }
        points.AddRange(devices.Select(d => new Point2(d.X, d.Y)));
        points.AddRange(objects.SelectMany(o => o.Points));
        points.AddRange(segments.SelectMany(x => new[] { s.Position(x.NodeA).Xy, s.Position(x.NodeB).Xy }));
        if (points.Count == 0) points.AddRange([new(0, 0), new(1, 1)]);
        double x0 = points.Min(p => p.X), x1 = points.Max(p => p.X), y0 = points.Min(p => p.Y), y1 = points.Max(p => p.Y);

        var legend = new List<LegendEntry>();
        foreach (var g in devices.GroupBy(d => (d.Type, d.System)).OrderBy(g => g.Key.Type)) legend.Add(new($"{EquipmentEditor.TypeName(g.Key.Type)}, {g.Count()} шт", (to, at) => Symbols.Draw(to, Layers.Legend, g.Key.Type, at, 0, Systems.Color(g.Key.System), 0.85)));
        void LegendLine(string text, string color, double width) => legend.Add(new(text, (to, at) => to.Add(new SheetPath(Layers.Legend, [new(at.X - 3.5, at.Y), new(at.X + 3.5, at.Y)], false, color, width))));
        foreach (var c in segments.SelectMany(x => onSegment[x.Id]).Select(l => l.CableTypeId).Distinct().Select(id => s.CableTypes[id]).OrderBy(c => c.Order)) LegendLine(c.Name, c.Color, 0.5);
        if (segments.Any(x => onSegment[x.Id].Select(l => l.CableTypeId).Distinct().Count() > 1)) LegendLine("Кабели разных типов", SheetText.Ink, 0.5);
        if (segments.Any(x => x.Kind == SegmentKind.Tray)) LegendLine("Лоток, канал, труба", "#B9C1C7", 1.6);
        if (objects.Any(o => o.Kind == PlanObjectKind.Door)) LegendLine("Дверь", "#A15C1B", 0.35);
        if (objects.Any(o => o.Kind == PlanObjectKind.Window)) LegendLine("Окно", "#2B9FD9", 0.35);

        // Поле в 8 мм по краям занимают обозначения и подписи крайних устройств.
        const double margin = 8;
        double needW = (x1 - x0) * 1000, needH = (y1 - y0) * 1000;
        var (format, scale) = Choose(name, needW, needH, margin, legend.Count, settings, SheetLayout.Scales);
        var area = SheetLayout.Area(format, legend.Count);
        double k = 1000 / scale;
        Point2 At(Point2 p) => new(area.Centre.X + (p.X - (x0 + x1) / 2) * k, area.Centre.Y + (p.Y - (y0 + y1) / 2) * k);

        var items = new List<SheetItem>();
        if (plan is not null && underlay is not null)
        {
            Point2 Map(Point2 u) => At(plan.ToWorld(u));
            var corner = Map(new(0, 0));
            double unit = plan.MetersPerUnit * k;
            if (underlay.Image is { } image) items.Add(new SheetImage(Layers.Underlay, s.Attachments[plan.AttachmentId].FileName, image, corner, plan.Width * unit, plan.Height * unit, plan.RotationDeg, 0.45));
            foreach (var p in underlay.Paths) items.Add(new SheetPath(Layers.Underlay, [.. p.Select(Map)], false, "#A7B0B7", 0.13));
            foreach (var t in underlay.Texts) if (t.Height * unit >= 0.6) items.Add(new SheetText(Layers.Underlay, Map(t.At), t.Text, t.Height * unit, "#8A949C", TextSide.Left, t.Rotation + plan.RotationDeg));
        }
        var labels = new LabelPlacer(area);
        foreach (var o in objects) Building(items, o, objects, At, k, labels);

        foreach (var d in devices) { var p = At(new(d.X, d.Y)); var (w, h) = Symbols.Half(d.Type); labels.Block(p.X - w, p.Y - h, 2 * w, 2 * h); }
        foreach (var x in segments.Where(x => x.Kind == SegmentKind.Tray)) items.Add(new SheetPath(Layers.Trays, [At(s.Position(x.NodeA).Xy), At(s.Position(x.NodeB).Xy)], false, "#B9C1C7", 1.6));
        var marks = new List<(Point2 At, string Text)>();
        foreach (var x in segments)
        {
            var ((a, za), (b, zb)) = (s.Position(x.NodeA), s.Position(x.NodeB));
            var types = onSegment[x.Id].GroupBy(l => l.CableTypeId).Select(g => s.CableTypes[g.Key]).ToList();
            Point2 p = At(a), q = At(b);
            if (Calculator.IsVertical(s, x)) { if (Math.Abs(za - zb) >= 0.005) marks.Add((p, $"верт. {Math.Abs(za - zb):0.##} м")); continue; }
            if (types.Count > 0) items.Add(new SheetPath(Layers.Cables, [p, q], false, types.Count == 1 ? types[0].Color : SheetText.Ink, 0.4));
            int cables = onSegment[x.Id].Count();
            if (p.DistanceTo(q) < 14) continue;
            string text = kind == FloorDrawing.AsBuilt ? $"{cables} каб." : $"{Calculator.SegmentLength(s, x):0.##} м{(cables > 0 ? $", {cables} каб." : "")}";
            marks.Add((new((p.X + q.X) / 2, (p.Y + q.Y) / 2), text));
        }
        if (kind != FloorDrawing.Plan)
            foreach (var x in s.Segments.Values.Where(x => Calculator.IsShaft(s, x) && onSegment[x.Id].Any()).OrderBy(x => x.Id))
                foreach (var (node, other) in new[] { (x.NodeA, x.NodeB), (x.NodeB, x.NodeA) })
                    if (s.Nodes[node].FloorId == floorId)
                    {
                        var p = At(s.Position(node).Xy);
                        items.Add(SheetLayout.Rect(Layers.Cables, p.X - 1.6, p.Y - 1.6, 3.2, 3.2, SheetText.Ink, 0.35, "#FFFFFF"));
                        items.Add(new SheetPath(Layers.Cables, [new(p.X, p.Y - 1), new(p.X, p.Y + 1)], false, SheetText.Ink, 0.35));
                        labels.Put(items, Layers.Labels, p, 2, [($"на {s.FloorTitle(s.Nodes[other].FloorId)}, {Calculator.SegmentLength(s, x):0.##} м, {onSegment[x.Id].Count()} каб.", 1.8, SheetText.Ink, false)]);
                    }
        foreach (var d in devices) Symbols.Draw(items, Layers.Devices, d.Type, At(new(d.X, d.Y)), d.RotationDeg, Systems.Color(d.System));
        foreach (var d in devices)
        {
            var text = new List<(string, double, string, bool)> { (d.Name, 2, SheetText.Ink, true) };
            // Маркировку каждой линии несут оба её конца; у шкафа их слишком много, они есть в кабельном журнале.
            var own = kind == FloorDrawing.Plan || d.Type == DeviceType.Cabinet ? [] : lines.Where(l => l.FromDeviceId == d.Id || l.ToDeviceId == d.Id).OrderBy(l => l.Number).ToList();
            if (own.Count is > 0 and <= 3) text.AddRange(own.Select(l => (kind == FloorDrawing.AsBuilt ? $"{l.Name}: факт {lineFacts[l.Id].Fact!.Length:0.##} м" : l.Name, 1.8, kind == FloorDrawing.AsBuilt ? Green : s.CableTypes[l.CableTypeId].Color, false)));
            else if (own.Count > 3) text.Add(($"линий {own.Count}", 1.8, SheetText.Ink, false));
            if (kind == FloorDrawing.Plan) text.Add(($"h = {d.Z:0.##} м", 1.8, SheetText.Ink, false));
            if (kind == FloorDrawing.AsBuilt && facts[d.Id] is { } f) text.Add(($"{(f.Serial.Length > 0 ? $"№ {f.Serial}, " : "")}{f.Date:dd.MM.yyyy}", 1.8, Green, false));
            labels.Put(items, Layers.Labels, At(new(d.X, d.Y)), 3.2, text);
        }
        if (kind == FloorDrawing.AsBuilt)
        {
            // Длина линии подтверждена, а её устройство ещё нет: подпись ставится у конца линии без обозначения устройства.
            var shown = devices.Select(d => d.Id).ToHashSet();
            foreach (var l in lines.OrderBy(l => l.Number))
                if (!new[] { l.FromDeviceId, l.ToDeviceId }.Any(id => shown.Contains(id) && s.Devices[id].Type != DeviceType.Cabinet) && s.Devices[l.FromDeviceId] is { } end && end.FloorId == floorId)
                    labels.Put(items, Layers.Labels, At(new(end.X, end.Y)), 1.5, [($"{l.Name}: факт {lineFacts[l.Id].Fact!.Length:0.##} м, {lineFacts[l.Id].Fact!.Date:dd.MM.yyyy}", 1.8, Green, false)]);
            items.Add(new SheetText(Layers.Labels, new(area.X, area.Y + 2.5), "Показано только подтверждённое. Длины и состав — по факту, положение трасс и устройств — по проекту.", 2.2, Green, Max: area.Width));
        }
        foreach (var m in marks.DistinctBy(m => (Math.Round(m.At.X), Math.Round(m.At.Y), m.Text))) labels.Put(items, Layers.Labels, m.At, 1, [(m.Text, 1.7, "#44546A", false)]);
        if (plan is not null && !plan.ScaleConfirmed && !settings.Mark.StartsWith("ЧЕРНОВИК", StringComparison.Ordinal)) settings = settings with { Mark = "Масштаб плана не сверен" };
        return SheetLayout.Build(name, format, scale, settings, legend, items, number, count);
    }

    /// <summary>Подбирает формат и масштаб. Содержимое не обрезается: если места не хватает, возвращается объяснение.</summary>
    /// <param name="margin">Поле вокруг плана, мм бумаги.</param>
    private static (SheetFormat, double) Choose(string name, double w, double h, double margin, int legend, SheetSettings s, IReadOnlyList<double> scales)
    {
        var formats = s.Format is { } f0 ? [f0] : new[] { SheetFormat.A3, SheetFormat.A2, SheetFormat.A1, SheetFormat.A0 };
        bool Fits(SheetFormat f, double x) => SheetLayout.Area(f, legend) is var a && w / x + 2 * margin <= a.Width + 1e-6 && h / x + 2 * margin <= a.Height + 1e-6;
        double[] list = s.Scale is { } only ? [only] : [.. scales];
        foreach (var f in formats) foreach (double x in list.Where(x => s.Scale is not null || x <= 100)) if (Fits(f, x)) return (f, x);
        foreach (var f in formats.Reverse()) foreach (double x in list) if (Fits(f, x)) return (f, x);
        double top = list[^1];
        var bigger = Enum.GetValues<SheetFormat>().Where(f => Fits(f, top)).Select(f => (SheetFormat?)f).FirstOrDefault();
        throw new DomainException($"«{name}»: {w / 1000:0.#} × {h / 1000:0.#} м в масштабе 1:{top:0.##} не помещается на {formats[^1]}. {(bigger is { } b ? $"Выберите {b} или масштаб мельче." : "Выберите масштаб мельче.")}");
    }

    private static void Building(List<SheetItem> items, PlanObject o, List<PlanObject> all, Func<Point2, Point2> at, double k, LabelPlacer labels)
    {
        switch (o.Kind)
        {
            case PlanObjectKind.Wall:
                Point2 a = o.Points[0], b = o.Points[1];
                double length = a.DistanceTo(b);
                if (length < 1e-6) return;
                // Двери и окна вырезаются из стены: в DWG нет белой заливки, которая бы их показала.
                var holes = all.Where(x => x.Kind is PlanObjectKind.Door or PlanObjectKind.Window && x.Points.All(p => Shapes.DistanceTo(p, a, b) < Math.Max(0.15, o.Size)))
                    .Select(x => x.Points.Select(p => ((p.X - a.X) * (b.X - a.X) + (p.Y - a.Y) * (b.Y - a.Y)) / length).Order().ToArray()).OrderBy(x => x[0]).ToList();
                double from = 0;
                Point2 n = new(-(b.Y - a.Y) / length * o.Size / 2, (b.X - a.X) / length * o.Size / 2);
                Point2 On(double t, int side) => at(new(a.X + (b.X - a.X) * t / length + n.X * side, a.Y + (b.Y - a.Y) * t / length + n.Y * side));
                foreach (var h in holes.Append([length, length]))
                {
                    double to = Math.Clamp(h[0], 0, length);
                    if (to - from > 0.01)
                        items.Add(o.Size * k < 0.3 ? new SheetPath(Layers.Walls, [On(from, 0), On(to, 0)], false, "#59636C", 0.4) : new SheetPath(Layers.Walls, [On(from, -1), On(to, -1), On(to, 1), On(from, 1)], true, "#59636C", 0.25, "#D5DADE"));
                    from = Math.Max(from, Math.Min(h[1], length));
                }
                break;
            case PlanObjectKind.Door or PlanObjectKind.Window:
                items.Add(new SheetPath(Layers.Walls, [at(o.Points[0]), at(o.Points[1])], false, o.Kind == PlanObjectKind.Door ? "#A15C1B" : "#2B9FD9", 0.35));
                break;
            default:
                bool room = o.Kind == PlanObjectKind.Room;
                var shape = o.Points.Select(at).ToList();
                items.Add(new SheetPath(room ? Layers.Rooms : Layers.Walls, shape, true, room ? "#9DB4C2" : "#59636C", 0.2, room ? null : "#E3E7EA"));
                double w = shape.Max(p => p.X) - shape.Min(p => p.X);
                if (w > 12 && o.Kind != PlanObjectKind.Column)
                {
                    var corner = new Point2(shape.Min(p => p.X) + 1.2, shape.Min(p => p.Y) + 3.2);
                    string text = room ? $"{o.Name}, {o.Area:0.##} м²" : o.Name;
                    double own = Math.Min(w - 2.4, SheetLayout.TextWidth(text, 1.9));
                    items.Add(new SheetText(Layers.Rooms, corner, text, 1.9, "#4B6474", Max: w - 2.4, Halo: true));
                    labels.Block(corner.X, corner.Y - 2, own, 2.6);
                }
                break;
        }
    }

    // ---------- Структурная схема ----------

    /// <param name="addresses">Показывать IP-адреса; для заказчика не выводятся.</param>
    public static Sheet Network(ProjectState s, NetworkMap net, bool addresses, SheetSettings settings, int number, int count)
    {
        const double box = 56, head = 10.5, row = 4.6, gapX = 7, gapY = 15;
        const string name = "Структурная схема сети";
        var tree = NetworkTree.Create(s, net);
        double Width(NetworkNode n) => Math.Max(box, n.Children.Sum(c => Width(c.Node)) + Math.Max(0, n.Children.Count - 1) * gapX);
        double Height(NetworkNode n) => head + n.Leaves.Count * row + (n.Children.Count == 0 ? 0 : gapY + n.Children.Max(c => Height(c.Node)));
        var groups = tree.Roots.Select(r => (Root: (NetworkNode?)r, W: Width(r), H: Height(r))).ToList();
        if (tree.Lonely.Count > 0) groups.Add((null, box, head + tree.Lonely.Count * row));
        if (groups.Count == 0) throw new DomainException("В проекте нет сетевого оборудования: структурную схему строить не из чего.");

        // Деревья раскладываются рядами по ширине листа; при нехватке места схема уменьшается, но текст остаётся читаемым.
        (double W, double H, List<(NetworkNode? Root, double X, double Y)> At) Flow(double limit)
        {
            var at = new List<(NetworkNode?, double, double)>();
            double x = 0, y = 0, high = 0, wide = 0;
            foreach (var g in groups)
            {
                if (x > 0 && x + g.W > limit) { y += high + gapY; x = high = 0; }
                at.Add((g.Root, x, y));
                x += g.W + gapX; high = Math.Max(high, g.H); wide = Math.Max(wide, x - gapX);
            }
            return (wide, y + high, at);
        }
        const double smallest = 0.75;
        foreach (var f in settings.Format is { } only ? [only] : new[] { SheetFormat.A3, SheetFormat.A2, SheetFormat.A1, SheetFormat.A0 })
        {
            var area = SheetLayout.Area(f, 0);
            foreach (double k in new[] { 1, 0.9, 0.8, smallest })
            {
                var (w, h, at) = Flow(area.Width / k);
                if (w * k > area.Width || h * k > area.Height) continue;
                var items = new List<SheetItem>();
                double left = area.X + (area.Width - w * k) / 2, top = area.Y + 2;
                Point2 P(double x, double y) => new(left + x * k, top + y * k);
                foreach (var g in at)
                    if (g.Root is { } root) Place(root, g.X, g.Y);
                    else Card(g.X, g.Y, "Не подключены", "порт не назначен", Red, [.. tree.Lonely.Select(d => ("—", d, true))]);
                return SheetLayout.Build(name, f, null, settings, [], items, number, count);

                void Text(double x, double y, string t, double size, double max, string color = SheetText.Ink, bool bold = false) => items.Add(new SheetText(Layers.Network, P(x, y), t, size * k, color, Max: max * k, Bold: bold));
                void Card(double x, double y, string title, string note, string color, IReadOnlyList<(string Port, Device D, bool Bad)> leaves)
                {
                    Point2 a = P(x, y), b = P(x + box, y + head + leaves.Count * row);
                    items.Add(SheetLayout.Rect(Layers.Network, a.X, a.Y, b.X - a.X, b.Y - a.Y, color, 0.4, "#FFFFFF"));
                    Text(x + 1.5, y + 4, title, 2.4, box - 3, color, true);
                    Text(x + 1.5, y + 8, note, 1.9, box - 3);
                    for (int i = 0; i < leaves.Count; i++)
                    {
                        double line = y + head + i * row;
                        items.Add(new SheetPath(Layers.Network, [P(x, line), P(x + box, line)], false, "#CFD6DC", 0.18));
                        Text(x + 1.5, line + 3.2, leaves[i].Port, 2, 5.5, leaves[i].Bad ? Red : color, true);
                        Text(x + 8, line + 3.2, leaves[i].D.Name + (addresses && leaves[i].D.Info.Ip is { Length: > 0 } ip ? $" · {ip}" : ""), 2, box - 9.5, leaves[i].Bad ? Red : SheetText.Ink);
                    }
                }
                void Place(NetworkNode n, double x, double y)
                {
                    var d = n.Device;
                    double own = x + (Width(n) - box) / 2, bottom = y + head + n.Leaves.Count * row;
                    string note = (s.ModelOf(d)?.Title ?? "модель не выбрана") + (d.CabinetId is { } c && s.Devices.TryGetValue(c, out var cabinet) ? $", {cabinet.Name}" : "");
                    Card(own, y, d.Name + (addresses && d.Info.Ip is { Length: > 0 } ip ? $" · {ip}" : ""), note, Systems.Color(d.System), n.Leaves);
                    double at2 = x, next = bottom + gapY;
                    foreach (var (child, port, speed, over) in n.Children)
                    {
                        double cw = Width(child), cx = at2 + cw / 2, mid = next - 9;
                        items.Add(new SheetPath(Layers.Network, [P(own + box / 2, bottom), P(own + box / 2, mid), P(cx, mid), P(cx, next)], false, over ? Red : "#0F5C8C", over ? 0.7 : 0.45));
                        Text(cx + 1, mid + 3.2, port, 1.8, cw / 2 - 2, over ? Red : SheetText.Ink);
                        Text(cx + 1, mid + 6.4, speed, 1.8, cw / 2 - 2, over ? Red : SheetText.Ink);
                        Place(child, at2, next);
                        at2 += cw + gapX;
                    }
                }
            }
        }
        throw new DomainException($"«{name}» не помещается на {settings.Format ?? SheetFormat.A0} читаемым текстом. Выберите формат больше.");
    }

    // ---------- Шкаф ----------

    /// <summary>Патч-корды шкафа с постоянной нумерацией: сверху вниз по юниту, затем по номеру порта.</summary>
    public static IReadOnlyList<(int Number, Link Link, PortRef From, PortRef To)> Cords(ProjectState s, Guid cabinet)
    {
        int Unit(PortRef p) => s.Devices[p.DeviceId].Info.RackU ?? 0;
        return [.. s.Links.Values.Where(k => k.Kind == LinkKind.Patch && new[] { k.A, k.B }.All(p => s.Devices.TryGetValue(p.DeviceId, out var d) && d.CabinetId == cabinet))
            .Select(k => Unit(k.A) >= Unit(k.B) ? (k, From: k.A, To: k.B) : (k, From: k.B, To: k.A))
            .OrderByDescending(x => Unit(x.From)).ThenBy(x => s.Devices[x.From.DeviceId].Number).ThenBy(x => x.From.Number).Select((x, i) => (i + 1, x.k, x.From, x.To))];
    }

    /// <summary>Монтажный чертёж шкафа: виды спереди и сзади, порты и пронумерованные патч-корды. Длинная таблица продолжается на следующих листах.</summary>
    public static IReadOnlyList<Func<int, int, Sheet>> Cabinet(ProjectState s, NetworkMap net, Device cabinet, SheetSettings settings)
    {
        const double unit = Rack.UnitMm, face = Rack.FaceMm, rail = 28;
        string name = $"Сборка шкафа: {cabinet.Name}";
        var model = s.ModelOf(cabinet);
        var items = Rack.Items(s, cabinet.Id);
        int height = Math.Clamp((int?)model?[Param.Units] ?? items.Max(x => x.To) ?? 0, 0, 60);
        if (height == 0) throw new DomainException($"{cabinet.Name}: выберите модель шкафа или разместите оборудование, чертёж строить не из чего.");
        var cords = Cords(s, cabinet.Id);
        double viewW = 2 * (face + 2 * rail) + 60, viewH = height * unit + 60;
        const double table = 108, rowH = 5;
        var formats = settings.Format is { } only ? [only] : new[] { SheetFormat.A3, SheetFormat.A2, SheetFormat.A1 };
        foreach (var f in formats)
        {
            var area = SheetLayout.Area(f, 0);
            // На А4 таблица уходит на отдельный лист.
            bool beside = f != SheetFormat.A4;
            double free = area.Width - (beside ? table + 6 : 0);
            double scale = new[] { 2, 2.5, 4, 5, 8, 10, 15, 20, 25 }.FirstOrDefault(x => viewW / x <= free && (viewH / x + 9) <= area.Height);
            if (scale == 0) continue;
            int perSheet = (int)((area.Height - 18) / rowH), first = beside ? Math.Min(cords.Count, perSheet) : 0;
            var pages = new List<Func<int, int, Sheet>> { (n, all) => SheetLayout.Build(name, f, scale, settings, [], View(area, scale, beside ? cords.Take(first).ToList() : null), n, all) };
            foreach (var part in cords.Skip(first).Chunk(perSheet))
                pages.Add((n, all) => { var to = new List<SheetItem>(); Table(to, area.X, area.Y + 2, Math.Min(area.Width, 180), part); return SheetLayout.Build($"{name}. Патч-корды", f, null, settings, [], to, n, all); });
            return pages;
        }
        throw new DomainException($"«{name}» не помещается на {formats[^1]}. Выберите формат больше.");

        List<SheetItem> View(SheetArea area, double scale, List<(int Number, Link Link, PortRef From, PortRef To)>? beside)
        {
            var to = new List<SheetItem>();
            double k = 1 / scale, left = area.X + 2, top = area.Y + 9;
            void Text(double x, double y, string t, double size, double max, string color = SheetText.Ink, bool bold = false, TextSide side = TextSide.Left) => to.Add(new SheetText(Layers.Racks, new(x, y), t, size, color, side, 0, max, bold));
            double Left(bool rear) => left + (rail + (rear ? face + 2 * rail + 60 : 0)) * k;
            double Y(int u) => top + (height - u) * unit * k;
            Text(left, area.Y + 3.5, $"{model?.Title ?? $"Модель шкафа не выбрана, показано {height}U"}{(model?[Param.DepthMm] is { } depth ? $", глубина {depth:0} мм" : "")}", 2.4, viewW * k - 2);
            double u1 = unit * k, small = Math.Clamp(u1 * 0.3, 1.2, 2.2);
            var ends = new Dictionary<PortRef, Point2>();
            foreach (bool rear in new[] { false, true })
            {
                double x0 = Left(rear);
                Text(x0, area.Y + 7.6, rear ? "Вид сзади" : "Вид спереди", 2.4, face * k, bold: true);
                to.Add(SheetLayout.Rect(Layers.Racks, x0 - rail * k, top - 0.8, (face + 2 * rail) * k, height * u1 + 1.6, SheetText.Ink, 0.5));
                to.Add(SheetLayout.Rect(Layers.Racks, x0, top, face * k, height * u1, Grey, 0.25));
                for (int u = 1; u <= height; u++)
                {
                    if (u > 1) to.Add(new SheetPath(Layers.Racks, [new(x0, Y(u - 1)), new(x0 + face * k, Y(u - 1))], false, "#CFD6DC", 0.13));
                    foreach (double x in new[] { x0 - rail * k / 2, x0 + (face + rail / 2) * k }) Text(x, Y(u) + u1 * 0.5 + small * 0.4, $"{u}", Math.Min(small, rail * k * 0.45), rail * k * 0.9, side: TextSide.Center);
                }
                foreach (var x in items.Where(x => x.From is not null).OrderBy(x => x.Rear == rear))
                {
                    bool front = x.Rear == rear;
                    double y = Y(x.To ?? 0), h = (x.Units ?? 1) * u1;
                    to.Add(SheetLayout.Rect(Layers.Racks, x0 + 0.2, y + 0.2, face * k - 0.4, h - 0.4, front ? SheetText.Ink : Grey, front ? 0.35 : 0.18, front ? "#FFFFFF" : "#EEF1F3"));
                    var rows = front ? net.Table(x.Device) : [];
                    bool ports = rows.Count is > 0 and <= Rack.MaxDrawnPorts;
                    int lines = Rack.PortCell(0, rows.Count).Rows, columns = ports ? Rack.PortCell(0, rows.Count).Columns : 0;
                    double pw = ports ? Math.Min(15 * k, face * k * 0.58 / columns) : 0, portsX = x0 + face * k - 1.2 - columns * pw;
                    double room = (ports ? portsX - x0 : face * k) - 2.5;
                    Text(x0 + 1.2, y + h / 2 + small * (x.Units > 1 && front ? -0.2 : 0.5), $"{x.Device.Name}{(front ? "" : rear ? " (крепление спереди)" : " (крепление сзади)")}", small, room, front ? SheetText.Ink : Grey, front);
                    if (front && x.Units > 1 && x.Model is { } m) Text(x0 + 1.2, y + h / 2 + small * 1.4, m.Title, small * 0.85, room);
                    double ph = Math.Min(pw * 0.85, (u1 - 1) / lines * 0.85);
                    for (int i = 0; ports && i < rows.Count; i++)
                    {
                        var (column, line, _, _) = Rack.PortCell(i, rows.Count);
                        double cx = portsX + (column + 0.5) * pw, cy = y + h - u1 / 2 + (lines == 2 ? (line - 0.5) * (u1 - 0.8) / 2 : 0);
                        var row = rows[i];
                        to.Add(SheetLayout.Rect(Layers.Racks, cx - pw * 0.42, cy - ph / 2, pw * 0.84, ph, row.State == PortState.Conflict ? Red : SheetText.Ink, 0.15, row.State == PortState.Free ? "#FFFFFF" : "#DCE8F2"));
                        // Мельче миллиметра номер не прочитать: он есть в таблице коммутации.
                        if (ph * 0.55 >= 0.8) Text(cx, cy + ph * 0.24, $"{row.Port.Ref.Number}", ph * 0.5, pw * 0.8, side: TextSide.Center);
                        ends[row.Port.Ref] = new(cx, cy);
                    }
                }
            }
            foreach (var c in Cords(s, cabinet.Id))
            {
                if (!ends.TryGetValue(c.From, out var a) || !ends.TryGetValue(c.To, out var b)) continue;
                string color = LinkColors.Of(c.Link);
                double bend = 3 + Math.Abs(a.Y - b.Y) * 0.12;
                Point2 p1 = new(a.X + bend, a.Y + 1.5), p2 = new(b.X + bend, b.Y - 1.5);
                Point2 Curve(double t) { double q = 1 - t; double Mix(double w0, double w1, double w2, double w3) => q * q * q * w0 + 3 * q * q * t * w1 + 3 * q * t * t * w2 + t * t * t * w3; return new(Mix(a.X, p1.X, p2.X, b.X), Mix(a.Y, p1.Y, p2.Y, b.Y)); }
                to.Add(new SheetPath(Layers.Patch, [.. Enumerable.Range(0, 13).Select(i => Curve(i / 12.0))], false, color, 0.45));
                // Номера соседних кордов смещены вдоль кривой, чтобы не накладывались.
                var at = Curve(0.3 + c.Number % 3 * 0.2);
                to.Add(new SheetCircle(Layers.Patch, at, 1.5, color, 0.2, "#FFFFFF"));
                to.Add(new SheetText(Layers.Patch, new(at.X, at.Y + 0.65), $"{c.Number}", 1.3, SheetText.Ink, TextSide.Center, Max: 2.6, Bold: true));
            }
            if (beside is not null) Table(to, area.X + area.Width - table, area.Y + 2, table, beside);
            return to;
        }

        void Table(List<SheetItem> to, double x, double y, double width, IReadOnlyList<(int Number, Link Link, PortRef From, PortRef To)> rows)
        {
            string At(PortRef p) => $"{s.Devices[p.DeviceId].Name}, порт {p.Number}";
            double[] w = [0.08 * width, 0.32 * width, 0.32 * width, 0.14 * width, 0.14 * width];
            string[] head = ["№", "Откуда", "Куда", "Цвет", "Длина, м"];
            to.Add(new SheetText(Layers.Patch, new(x, y + 2.5), rows.Count == 0 ? "Патч-кордов нет" : "Патч-корды", 2.4, Bold: true));
            if (rows.Count == 0) return;
            y += 5;
            for (int i = -1; i < rows.Count; i++)
            {
                string[] cells = i < 0 ? head : [$"{rows[i].Number}", At(rows[i].From), At(rows[i].To), rows[i].Link.Color.Length > 0 ? rows[i].Link.Color : "не задан", Rack.CordLength(s, rows[i].Link) is { } l ? $"{l:0.##}" : "нет данных"];
                double cx = x;
                for (int j = 0; j < w.Length; j++)
                {
                    to.Add(SheetLayout.Rect(Layers.Patch, cx, y, w[j], rowH, Grey, 0.18));
                    double text = cx + 1;
                    if (i >= 0 && j == 3 && rows[i].Link.Color.Length > 0) { to.Add(new SheetPath(Layers.Patch, [new(cx + 1, y + rowH / 2), new(cx + 3.5, y + rowH / 2)], false, LinkColors.Of(rows[i].Link), 0.8)); text += 3.5; }
                    to.Add(new SheetText(Layers.Patch, new(text, y + 3.3), cells[j], 1.8, Max: w[j] - 2 - (text - cx - 1), Bold: i < 0));
                    cx += w[j];
                }
                y += rowH;
            }
        }
    }
}
