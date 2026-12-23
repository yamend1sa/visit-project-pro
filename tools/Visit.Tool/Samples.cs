using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tool;

/// <summary>Демонстрационные проекты проверок 1, 2 и 15.</summary>
public static class Samples
{
    // Точка (0, 0) здания на листе A3 масштаба 1:100 — 1 м от левого и 2,5 м от верхнего края.
    private const double Ox = 1, Oy = 2.5, PointsPerMeter = 720 / 25.4;

    public static Point2 At(double x, double y) => new(x + Ox, y + Oy);

    public static ProjectState Blank(string name, byte[] pdf, int page = 0)
    {
        var s = ProjectState.CreateNew(name);
        var floor = s.Floors.Keys.Single();
        using var doc = new PdfDocument(pdf);
        var (w, h) = doc.PageSize(page);
        s = ProjectCommands.SetPlan(s, floor, new Attachment(Guid.NewGuid(), "plan.pdf", VisitFile.Hash(pdf), pdf.LongLength) { Data = pdf }, PlanKind.Pdf, page, w, h);
        Point2 a = new(Ox * PointsPerMeter, Oy * PointsPerMeter), b = a with { X = (Ox + 40) * PointsPerMeter };
        return PlanGeometry.Calibrate(s, s.Plans.Keys.Single(), a, b, 40);
    }

    /// <summary>Проверка 15: общий лоток 20 м, ветви 7 и 17 м по плану, подъём к камерам 3 м.</summary>
    public static ProjectState Scenario15(byte[] pdf)
    {
        const double tray = 0.3, camera = 3.3;
        var s = Blank("Проверка 15", pdf);
        var floor = s.Floors.Keys.Single();
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, At(5, 12), tray);
        (s, var k1) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, At(25, 5), camera);
        (s, var k2) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, At(35, 19), camera);
        s = RouteEditor.AddTray(s, floor, [new RouteTarget.AtDevice(cab), new RouteTarget.Free(At(25, 12), tray)], tray);
        var end = s.Nodes.Values.Single(n => n.DeviceId is null).Id;
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        s = RouteEditor.AddLine(s, floor, [new RouteTarget.AtDevice(k1), new RouteTarget.AtNode(end), new RouteTarget.AtDevice(cab)], utp, tray).State;
        s = RouteEditor.AddLine(s, floor, [new RouteTarget.AtDevice(k2), new RouteTarget.Free(At(35, 12), tray), new RouteTarget.AtNode(end), new RouteTarget.AtDevice(cab)], utp, tray).State;
        return s;
    }

    /// <summary>Проверка 1: 30 кабелей по общему участку 20 м. Камеры стоят в конце участка.</summary>
    public static ProjectState Scenario1(byte[] pdf)
    {
        var s = Blank("Проверка 1", pdf);
        var floor = s.Floors.Keys.Single();
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, At(5, 12), 3);
        s = RouteEditor.AddTray(s, floor, [new RouteTarget.AtDevice(cab), new RouteTarget.Free(At(25, 12), 3)], 3);
        var end = s.Nodes.Values.Single(n => n.DeviceId is null).Id;
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        for (int i = 0; i < 30; i++)
        {
            (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, At(25, 12), 3);
            s = RouteEditor.AddLine(s, floor, [new RouteTarget.AtDevice(cam), new RouteTarget.AtNode(end), new RouteTarget.AtDevice(cab)], utp, 3).State;
        }
        return s;
    }

    /// <summary>Проверка 2: одна трасса 50 м от камеры до шкафа.</summary>
    public static ProjectState Scenario2(byte[] pdf)
    {
        var s = Blank("Проверка 2", pdf);
        var floor = s.Floors.Keys.Single();
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, At(2, 2), 3);
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, At(37, 17), 3);
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        return RouteEditor.AddLine(s, floor, [new RouteTarget.AtDevice(cam), new RouteTarget.Free(At(37, 2), 3), new RouteTarget.AtDevice(cab)], utp, 3).State;
    }

    /// <summary>Пример этапа 2: два этажа и корпус, стены, запретная зона, общий лоток четырёх систем и переходы.</summary>
    public static ProjectState Stage2(byte[] pdf)
    {
        const double h = 3;
        var s = Blank("Пример этапа 2", pdf);
        var f1 = s.Floors.Keys.Single();
        var tray = s.TrayTypes.Values.Single(t => t.Name == "Лоток 100×50").Id;
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        var fire = s.CableTypes.Values.Single(c => c.Name == "Силовой").Id;
        (s, var f2) = ProjectCommands.AddFloor(s, "Этаж 2", 3.5);
        (s, var other) = ProjectCommands.AddBuilding(s, "Корпус Б", "Этаж 1", 0);
        s = ProjectCommands.SetPlan(s, f2, s.Attachments.Values.Single(), PlanKind.Pdf, 0, s.PlanOf(f1)!.Width, s.PlanOf(f1)!.Height);
        s = PlanGeometry.Calibrate(s, s.PlanOf(f2)!.Id, new(Ox * PointsPerMeter, Oy * PointsPerMeter), new((Ox + 40) * PointsPerMeter, Oy * PointsPerMeter), 40);
        void Object(PlanObjectKind k, Guid floor, string name, params Point2[] p)
        {
            (s, var id) = ProjectCommands.AddObject(s, k, floor, p);
            s = s with { PlanObjects = s.PlanObjects.SetItem(id, s.PlanObjects[id] with { Name = name }) };
        }
        Guid Device(DeviceType t, Guid floor, double x, double y, double z = h) { (s, var id) = ProjectCommands.AddDevice(s, t, floor, At(x, y), z); return id; }
        foreach (var (a, b) in new[] { (At(0, 0), At(40, 0)), (At(40, 0), At(40, 24)), (At(40, 24), At(0, 24)), (At(0, 24), At(0, 0)), (At(0, 10), At(40, 10)) }) Object(PlanObjectKind.Wall, f1, "Стена", a, b);
        Object(PlanObjectKind.Door, f1, "Дверь", At(18, 10), At(19, 10));
        Object(PlanObjectKind.Room, f1, "Серверная", At(0, 0), At(8, 10));
        Object(PlanObjectKind.Column, f1, "Колонна", At(20, 16), At(20.6, 16.6));
        Object(PlanObjectKind.Forbidden, f1, "Электрощитовая", At(28, 12), At(35, 18));

        var cabinet = Device(DeviceType.Cabinet, f1, 4, 5, 1.5);
        s = RouteEditor.AddTray(s, f1, [new RouteTarget.Free(At(4, 12), h), new RouteTarget.Free(At(26, 12), h)], h, tray);
        (s, _) = RouteEditor.AddShaft(s, f1, At(26, 12), f2, At(26, 12), h, null);
        Guid[] ends = [Device(DeviceType.Camera, f1, 12, 20), Device(DeviceType.Camera, f1, 24, 20), Device(DeviceType.Reader, f1, 19.5, 11, 1.2), Device(DeviceType.AccessPoint, f1, 16, 5),
            Device(DeviceType.FireDetector, f1, 30, 21), Device(DeviceType.Camera, f2, 34, 8), Device(DeviceType.Speaker, f2, 12, 8)];
        foreach (var d in ends)
        {
            var type = s.Devices[d].Type is DeviceType.FireDetector or DeviceType.Speaker ? fire : utp;
            s = AutoRoute.Find(s, d, cabinet, type, h, null).Variants.Single(v => v.Mode == RouteMode.Cheapest).State;
        }
        var far = Device(DeviceType.Switch, other, 5, 5, 1.5);
        (s, var link) = RouteEditor.AddShaft(s, f1, At(0, 5), other, At(0, 5), h, 45);
        var fiber = s.CableTypes.Values.Single(c => c.Name == "Оптический наружный").Id;
        s = RouteEditor.AddLine(s, f1, [new RouteTarget.AtDevice(cabinet), new RouteTarget.AtNode(s.Segments[link].NodeA), new RouteTarget.AtNode(s.Segments[link].NodeB), new RouteTarget.AtDevice(far)], fiber, h).State;
        var last = s.Lines.Values.MaxBy(l => l.Number)!;
        return ProjectCommands.MarkLines(s with { Lines = s.Lines.SetItem(last.Id, last with { OwnSystem = SystemKind.Fiber }) });
    }

    // ---------- Этап 3: модели берутся из тестового каталога ----------

    private static EquipmentModel Model(string name) => CatalogSeed.TestModels.Single(m => m.Name == name);
    private static ProjectState Info(ProjectState s, Guid id, Func<DeviceInfo, DeviceInfo> f) => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = f(s.Devices[id].Info) }) };
    private static DeviceInfo Present(DeviceInfo i) => i with { Supply = Supply.Existing, Condition = Condition.Working, Work = Work.None };

    /// <summary>Проверка 4а: 12 камер, 4 действующие, 2 от заказчика, 6 закупаются; для восьми новых линий свободно 5 портов.</summary>
    public static ProjectState Scenario4a(byte[] pdf)
    {
        var s = Blank("Проверка 4а", pdf);
        var f = s.Floors.Keys.Single();
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, At(3, 12), 1.5);
        s = EquipmentEditor.SetModel(s, cab, Model("Шкаф настенный 9U"));
        (s, var sw) = ProjectCommands.AddDevice(s, DeviceType.Switch, f, At(3, 12), 1.5);
        s = EquipmentEditor.PutInCabinet(EquipmentEditor.SetModel(s, sw, Model("Коммутатор 16 портов, PoE 230 Вт")), sw, cab);
        // Четыре порта у действующих камер, семь — у оборудования, которого нет в проекте.
        s = Info(s, sw, i => Present(i) with { BusyPorts = [10, 11, 12, 13, 14, 15, 16] });
        for (int n = 0; n < 12; n++)
        {
            (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, At(9 + n % 6 * 5.5, n < 6 ? 5 : 19), 3);
            s = EquipmentEditor.SetModel(s, cam, Model("Камера 2 Мп, 2,8 мм"));
            (s, var line) = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(cam), new RouteTarget.Free(At(9 + n % 6 * 5.5, 12), 3), new RouteTarget.AtDevice(cab)], utp, 3);
            if (n < 4) s = NetworkEditor.SetPort(Info(s, cam, Present), line, false, new(sw, n + 1));
            else if (n < 6) s = Info(s, cam, i => i with { Supply = Supply.Customer });
        }
        return Rack.Arrange(s, cab, true);
    }

    /// <summary>Проверка 11а: восемь камер по 18 Вт на коммутаторе с бюджетом 120 Вт.</summary>
    public static ProjectState Scenario11a(byte[] pdf)
    {
        var s = Blank("Проверка 11а", pdf);
        var f = s.Floors.Keys.Single();
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        (s, var sw) = ProjectCommands.AddDevice(s, DeviceType.Switch, f, At(4, 12), 1.5);
        s = EquipmentEditor.SetModel(s, sw, Model("Коммутатор 8 портов, PoE 120 Вт"));
        for (int n = 0; n < 8; n++)
        {
            (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, At(12 + n % 4 * 7, n < 4 ? 5 : 19), 3);
            s = EquipmentEditor.SetModel(s, cam, Model("Камера с подогревом, 18 Вт"));
            (s, var line) = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(cam), new RouteTarget.Free(At(12 + n % 4 * 7, 12), 3), new RouteTarget.AtDevice(sw)], utp, 3);
            s = NetworkEditor.SetPort(s, line, false, new(sw, n + 1));
        }
        return s;
    }

    /// <summary>Пример этапа 3: зоны обзора, шкаф, сеть, архив, ИБП, Wi-Fi и модернизация.</summary>
    public static ProjectState Stage3(byte[] pdf)
    {
        const double h = 3;
        var s = Blank("Пример этапа 3", pdf);
        var f = s.Floors.Keys.Single();
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        Guid Object(PlanObjectKind k, string name, params Point2[] p) { (s, var id) = ProjectCommands.AddObject(s, k, f, p); s = s with { PlanObjects = s.PlanObjects.SetItem(id, s.PlanObjects[id] with { Name = name }) }; return id; }
        Guid Device(DeviceType t, double x, double y, double z, string? model, double rotation = 0)
        {
            (s, var id) = ProjectCommands.AddDevice(s, t, f, At(x, y), z);
            s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { RotationDeg = rotation }) };
            if (model is not null) s = EquipmentEditor.SetModel(s, id, Model(model));
            return id;
        }
        foreach (var (a, b) in new[] { (At(0, 0), At(40, 0)), (At(40, 0), At(40, 24)), (At(40, 24), At(0, 24)), (At(0, 24), At(0, 0)), (At(0, 8), At(40, 8)) }) Object(PlanObjectKind.Wall, "Стена", a, b);
        Object(PlanObjectKind.Room, "Серверная", At(0, 0), At(6, 8));
        var hall = Object(PlanObjectKind.Zone, "Холл", At(2, 10), At(18, 22));
        s = s with { PlanObjects = s.PlanObjects.SetItem(hall, s.PlanObjects[hall] with { Purpose = ViewLevel.Observation }) };
        Object(PlanObjectKind.Zone, "Склад", At(24, 10), At(38, 22));
        Object(PlanObjectKind.Obstacle, "Стеллаж", At(30, 13), At(31, 19));

        var cab = Device(DeviceType.Cabinet, 3, 4, 1.5, "Шкаф настенный 12U");
        Guid Inside(DeviceType t, string model) { var id = Device(t, 3, 4, 1.5, model); s = EquipmentEditor.PutInCabinet(s, id, cab); return id; }
        var panel = Inside(DeviceType.PatchPanel, "Патч-панель 24 порта");
        Inside(DeviceType.Organizer, "Органайзер 1U");
        var sw = Inside(DeviceType.Switch, "Коммутатор 16 портов, PoE 230 Вт");
        var nvr = Inside(DeviceType.Recorder, "Регистратор 16 каналов");
        var ups = Inside(DeviceType.Ups, "ИБП 1 кВА, 200 Вт·ч");
        s = Info(s, ups, i => i with { TargetHours = 1 });
        foreach (var id in new[] { sw, nvr }) s = Info(s, id, i => i with { UpsId = ups });

        Guid[] ends =
        [
            Device(DeviceType.Camera, 2.2, 10.2, h, "Камера 4 Мп, 4 мм", 45), Device(DeviceType.Camera, 17.8, 21.8, h, "Камера 4 Мп, 4 мм", 225),
            Device(DeviceType.Camera, 24.2, 10.2, h, "Камера 4 Мп, 2,8–12 мм", 45), Device(DeviceType.Camera, 37.8, 21.8, h, "Камера 4 Мп, 2,8–12 мм", 225),
            Device(DeviceType.Camera, 21, 23.5, h, "Камера 2 Мп, 2,8 мм", 270), Device(DeviceType.AccessPoint, 20, 9, h, "Точка доступа 5 ГГц"),
        ];
        for (int n = 0; n < ends.Length; n++)
        {
            var d = s.Devices[ends[n]];
            (s, var line) = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(d.Id), new RouteTarget.Free(new(d.X, At(0, 9).Y), h), new RouteTarget.Free(At(3, 9), h), new RouteTarget.AtDevice(cab)], utp, h);
            s = NetworkEditor.SetPort(s, line, false, new(panel, n + 1));
            s = NetworkEditor.Connect(s, LinkKind.Patch, new(panel, n + 1), new(sw, n + 1)).State;
        }
        s = NetworkEditor.Connect(s, LinkKind.Patch, new(sw, 16), new(nvr, 1)).State;
        s = Rack.Arrange(s, cab, true);
        // Модернизация: одна камера остаётся, одна переносится, одна неисправная меняется на новую.
        s = Info(s, ends[0], Present);
        var moved = s.Devices[ends[1]];
        s = Info(s, moved.Id, i => Present(i) with { Work = Work.Move, MovedFrom = new(f, At(12, 21.8).X, At(12, 21.8).Y, h) });
        s = Info(s, ends[4], i => Present(i) with { Condition = Condition.Faulty });
        (s, _) = EquipmentEditor.Replace(s, ends[4], Model("Камера 4 Мп, 4 мм"));

        s = Archive.AddStreams(s, nvr);
        var disk = Model("Диск 8 ТБ");
        s = Archive.SetStorage(EquipmentEditor.AddModel(s, disk, null), nvr, x => x with { DiskModelId = disk.Id, DiskCount = 2, RetentionDays = 30 });
        foreach (var n in s.Networks.Keys) s = NetworkMap.PlanAddresses(s, n);
        Object(PlanObjectKind.WifiPoint, "Точка в холле", At(12, 16));
        return s;
    }

    /// <summary>Проект без цен, смет, редакций и реквизитов: такой образец ставится вместе с программой.</summary>
    public static ProjectState Neutral(ProjectState s) => s with
    {
        Models = s.Models.SetItems(s.Models.Values.Select(m => KeyValuePair.Create(m.Id, m.With(Param.PurchasePrice, (double?)null, "").With(Param.SalePrice, (double?)null, "")))),
        CableTypes = s.CableTypes.SetItems(s.CableTypes.Values.Select(c => KeyValuePair.Create(c.Id, c with { Price = null }))),
        TrayTypes = s.TrayTypes.SetItems(s.TrayTypes.Values.Select(t => KeyValuePair.Create(t.Id, t with { Price = null }))),
        Costs = new(), Estimates = s.Estimates.Clear(), Revisions = s.Revisions.Clear(), Releases = s.Releases.Clear(), Proposal = null,
    };
}
