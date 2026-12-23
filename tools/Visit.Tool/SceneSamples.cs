using Visit.Application;
using Visit.Core;
using static Visit.Tool.Samples;

namespace Visit.Tool;

/// <summary>Проекты этапа 6: сцена для проверок 10 и 36 и нагрузочные наборы.</summary>
public static class SceneSamples
{
    private static EquipmentModel Model(string name) => CatalogSeed.TestModels.Single(m => m.Name == name);

    /// <summary>Два этажа, стойка в серверной, препятствия и камеры. На втором этаже — «Камера 4» с известным положением.</summary>
    public static ProjectState Stage6(byte[] pdf)
    {
        const double h = 2.8;
        var s = Blank("Пример этапа 6", pdf);
        var f1 = s.Floors.Keys.Single();
        (s, var f2) = ProjectCommands.AddFloor(s, "Этаж 2", 3.3);
        var first = s.PlanOf(f1)!;
        s = ProjectCommands.SetPlan(s, f2, s.Attachments.Values.Single(), PlanKind.Pdf, 0, first.Width, first.Height);
        s = PlanGeometry.Calibrate(s, s.PlanOf(f2)!.Id, first.Calibration!.A, first.Calibration.B, first.Calibration.LengthMeters);
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        var tray = s.TrayTypes.Values.Single(t => t.Name == "Лоток 100×50").Id;
        Guid Object(PlanObjectKind k, Guid floor, string name, double? height, params Point2[] p)
        {
            (s, var id) = ProjectCommands.AddObject(s, k, floor, p);
            s = s with { PlanObjects = s.PlanObjects.SetItem(id, s.PlanObjects[id] with { Name = name, Height = height ?? s.PlanObjects[id].Height }) };
            return id;
        }
        Guid Device(DeviceType t, Guid floor, double x, double y, double z, string model, double rotation = 0)
        {
            (s, var id) = ProjectCommands.AddDevice(s, t, floor, At(x, y), z);
            s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { RotationDeg = rotation }) };
            s = EquipmentEditor.SetModel(s, id, Model(model));
            return id;
        }
        foreach (var f in new[] { f1, f2 })
        {
            foreach (var (a, b) in new[] { (At(0, 0), At(40, 0)), (At(40, 0), At(40, 24)), (At(40, 24), At(0, 24)), (At(0, 24), At(0, 0)), (At(0, 9), At(40, 9)), (At(8, 0), At(8, 9)) }) Object(PlanObjectKind.Wall, f, "Стена", null, a, b);
            Object(PlanObjectKind.Door, f, "Дверь", null, At(3, 9), At(4, 9));
            foreach (int x in new[] { 12, 20, 28 }) Object(PlanObjectKind.Window, f, "Окно", null, At(x, 0), At(x + 3, 0));
            Object(PlanObjectKind.Stairs, f, "Лестница", null, At(34, 1), At(39, 4));
        }
        Object(PlanObjectKind.Room, f1, "Серверная", null, At(0, 0), At(8, 9));
        Object(PlanObjectKind.Forbidden, f1, "Электрощитовая", null, At(34, 19), At(40, 24));
        Object(PlanObjectKind.Column, f1, "Колонна", null, At(20, 16), At(20.6, 16.6));
        Object(PlanObjectKind.Obstacle, f1, "Стеллаж", 2, At(28, 12), At(29, 18));
        Object(PlanObjectKind.Zone, f2, "Холл", null, At(10, 11), At(26, 22));
        Object(PlanObjectKind.Obstacle, f2, "Перегородка", 1.6, At(18, 15), At(18.3, 20));
        Object(PlanObjectKind.Obstacle, f2, "Стеллаж высокий", 2.6, At(29, 12), At(30, 18));

        var cab = Device(DeviceType.Cabinet, f1, 2, 3, 1.5, "Шкаф настенный 12U");
        Guid Inside(DeviceType t, string model, int unit, bool rear = false)
        {
            var id = Device(t, f1, 2, 3, 1.5, model);
            s = EquipmentEditor.PutInCabinet(s, id, cab);
            s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = s.Devices[id].Info with { RackU = unit, RackRear = rear } }) };
            return id;
        }
        var panel = Inside(DeviceType.PatchPanel, "Патч-панель 24 порта", 12);
        Inside(DeviceType.Organizer, "Органайзер 1U", 11);
        var sw = Inside(DeviceType.Switch, "Коммутатор 16 портов, PoE 230 Вт", 10);
        var nvr = Inside(DeviceType.Recorder, "Регистратор 16 каналов", 7);
        Inside(DeviceType.Ups, "ИБП 1 кВА, 200 Вт·ч", 1);
        Inside(DeviceType.Organizer, "Органайзер 1U", 12, true);

        (s, var shaft) = RouteEditor.AddShaft(s, f1, At(4, 10), f2, At(4, 10), h, null);
        var (low, high) = (s.Segments[shaft].NodeA, s.Segments[shaft].NodeB);
        s = RouteEditor.AddTray(s, f1, [new RouteTarget.AtNode(low), new RouteTarget.Free(At(26, 10), h)], h, tray);
        var far = s.Nodes.Values.Single(n => n.FloorId == f1 && n.DeviceId is null && new Point2(n.X, n.Y).DistanceTo(At(26, 10)) < 0.01).Id;

        (Guid Floor, double X, double Y, double Z, double Rotation, string Model)[] cameras =
        [
            (f1, 9, 23.5, h, 315, "Камера 4 Мп, 4 мм"), (f1, 26, 22, h, 300, "Камера 4 Мп, 2,8–12 мм"), (f1, 38, 10, h, 135, "Камера 4 Мп, 4 мм"),
            (f2, 11, 21, h, 315, "Камера 4 Мп, 4 мм"), (f2, 39, 10, h, 150, "Камера 2 Мп, 2,8 мм"), (f2, 27, 10, h, 120, "Камера 4 Мп, 2,8–12 мм"),
        ];
        for (int i = 0; i < cameras.Length; i++)
        {
            var c = cameras[i];
            var id = Device(DeviceType.Camera, c.Floor, c.X, c.Y, c.Z, c.Model, c.Rotation);
            // Первый этаж: дальние камеры идут в общий лоток, ближняя — вдоль него. Второй этаж — через стояк.
            var path = new List<RouteTarget> { new RouteTarget.AtDevice(id) };
            double y = i == 0 ? 10.4 : 10;
            if (c.Y != y) path.Add(new RouteTarget.Free(At(c.X, y), h));
            if (i == 0) path.Add(new RouteTarget.Free(At(4, y), h));
            else path.Add(new RouteTarget.AtNode(c.Floor == f1 ? far : high));
            (s, var line) = RouteEditor.AddLine(s, c.Floor, [.. path, new RouteTarget.AtNode(low), new RouteTarget.AtDevice(cab)], utp, h);
            s = NetworkEditor.SetPort(s, line, false, new(panel, i + 1));
            s = NetworkEditor.Connect(s, LinkKind.Patch, new(panel, i + 1), new(sw, i + 1)).State;
        }
        s = NetworkEditor.Connect(s, LinkKind.Patch, new(sw, 16), new(nvr, 1)).State;
        (s, _) = ProjectCommands.AddDevice(s, DeviceType.AccessPoint, f2, At(20, 12), h);
        return ProjectCommands.MarkLines(s);
    }

    public const int PerFloor = 100;

    /// <summary>
    /// Нагрузочный набор: до 100 камер на этаже 100 × 50 м, на каждую камеру — одна линия через общий лоток к стойке своего этажа.
    /// Один и тот же план повторяется на всех этажах.
    /// </summary>
    public static ProjectState Load(byte[] pdf, int cameras)
    {
        const double h = 3;
        var s = Blank($"Нагрузка, камер: {cameras}", pdf);
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        var tray = s.TrayTypes.Values.MaxBy(t => t.Section)!.Id;
        var plan = s.Plans.Values.Single();
        s = PlanGeometry.Calibrate(s, plan.Id, plan.Calibration!.A, plan.Calibration.B, 100);
        plan = s.Plans.Values.Single();
        // Модели добавляются один раз, иначе в проекте были бы тысячи одинаковых снимков.
        var models = new[] { "Камера 4 Мп, 4 мм", "Шкаф напольный 42U", "Патч-панель 24 порта", "Коммутатор 24 портов, PoE 370 Вт" }.Select(n => Model(n)).ToArray();
        Point2 origin = plan.ToWorld(plan.Calibration!.A);
        Point2 P(double x, double y) => new(origin.X + x, origin.Y + y);
        int done = 0;
        for (int n = 1; done < cameras; n++)
        {
            Guid f;
            if (n == 1) f = s.Floors.Keys.Single();
            else
            {
                (s, f) = ProjectCommands.AddFloor(s, $"Этаж {n}", (n - 1) * 3.6);
                s = ProjectCommands.SetPlan(s, f, s.Attachments.Values.Single(), PlanKind.Pdf, 0, plan.Width, plan.Height);
                s = PlanGeometry.Calibrate(s, s.PlanOf(f)!.Id, plan.Calibration.A, plan.Calibration.B, plan.Calibration.LengthMeters);
            }
            foreach (var (a, b) in new[] { (P(0, 0), P(100, 0)), (P(100, 0), P(100, 50)), (P(100, 50), P(0, 50)), (P(0, 50), P(0, 0)), (P(6, 22), P(100, 22)), (P(6, 28), P(100, 28)) })
                (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, f, [a, b]);
            for (int x = 10; x < 100; x += 10)
                foreach (var (a, b) in new[] { (P(x, 0), P(x, 22)), (P(x, 28), P(x, 50)) }) (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, f, [a, b]);
            int here = Math.Min(PerFloor, cameras - done);
            Guid Device(DeviceType t, Point2 p, double z, EquipmentModel m)
            {
                (s, var id) = ProjectCommands.AddDevice(s, t, f, p, z);
                s = EquipmentEditor.SetModel(s, id, m);
                return id;
            }
            var cab = Device(DeviceType.Cabinet, P(49.8, 25), 2, models[1]);
            var panels = new List<Guid>();
            var switches = new List<Guid>();
            for (int i = 0; i < (here + 23) / 24; i++)
            {
                foreach (var (t, m, u) in new[] { (DeviceType.PatchPanel, models[2], 42 - 2 * i), (DeviceType.Switch, models[3], 41 - 2 * i) })
                {
                    var id = Device(t, P(49.8, 25), 2, m);
                    s = EquipmentEditor.PutInCabinet(s, id, cab);
                    s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = s.Devices[id].Info with { RackU = u } }) };
                    (t == DeviceType.PatchPanel ? panels : switches).Add(id);
                }
            }
            // Лоток с узлами через 4 м: к узлу подходят камеры с обеих сторон коридора.
            s = RouteEditor.AddTray(s, f, [.. Enumerable.Range(0, 25).Select(i => (RouteTarget)new RouteTarget.Free(P(3 + i * 3.9, 25), h))], h, tray);
            var nodes = s.Nodes.Values.Where(x => x.FloorId == f && x.DeviceId is null).OrderBy(x => x.X).Select(x => x.Id).ToArray();
            // Стойка стоит посередине коридора, у узла 12.
            IEnumerable<int> Along(int from) => from <= 12 ? Enumerable.Range(from, 13 - from) : Enumerable.Range(12, from - 11).Reverse();
            for (int i = 0; i < here; i++)
            {
                int column = i % 25, row = i / 25;
                double x = 3 + column * 3.9, y = new[] { 8.0, 42, 16, 34 }[row];
                var id = Device(DeviceType.Camera, P(x, y), h, models[0]);
                s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { RotationDeg = i * 37 % 360 }) };
                (s, var line) = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(id), .. Along(column).Select(k => (RouteTarget)new RouteTarget.AtNode(nodes[k])), new RouteTarget.AtDevice(cab)], utp, h);
                // Порты заведомо свободны, поэтому назначаются сразу: проверка каждого заняла бы минуты на 2000 линий.
                PortRef port = new(panels[i / 24], i % 24 + 1);
                var cord = new Link(Guid.NewGuid(), LinkKind.Patch, port, port with { DeviceId = switches[i / 24] }, null, "");
                s = s with { Lines = s.Lines.SetItem(line, s.Lines[line] with { ToPort = port }), Links = s.Links.Add(cord.Id, cord) };
            }
            done += here;
        }
        return s;
    }
}
