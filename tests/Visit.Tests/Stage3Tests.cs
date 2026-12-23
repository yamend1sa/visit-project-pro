using System.Collections.Immutable;
using System.Text;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using static Visit.Core.RouteTarget;
using Barrier = Visit.Core.Barrier;

namespace Visit.Tests;

/// <summary>Проверки этапа 3 по ТЗ 1.1. Модели, пределы и резервы тестовые.</summary>
public sealed class Stage3Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s3-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const double Eps = 1e-6;
    private static Guid Floor(ProjectState s) => s.Floors.Values.MinBy(f => f.Order)!.Id;
    private static Guid Utp(ProjectState s) => s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
    private static ProjectState Empty() => ProjectState.CreateNew("Тест") with { Slack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0) };
    private static EquipmentModel M(DeviceType t, string name, params (Param, object)[] p) => EquipmentModel.Create(t, "Тест", name, "проверка", p);
    private static ProjectState Info(ProjectState s, Guid id, Func<DeviceInfo, DeviceInfo> f) => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = f(s.Devices[id].Info) }) };
    private static ProjectState Rule(ProjectState s, RuleKey k, double? v) { var r = s.Rules.Values.Single(r => r.Key == k); return s with { Rules = s.Rules.SetItem(r.Id, r with { Value = v }) }; }
    private static (ProjectState, Guid) Dev(ProjectState s, DeviceType t, double x, double y, EquipmentModel? m = null, Guid? cabinet = null, double z = 0)
    {
        (s, var id) = ProjectCommands.AddDevice(s, t, Floor(s), new(x, y), z);
        if (cabinet is not null) s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { CabinetId = cabinet }) };
        return (m is null ? s : EquipmentEditor.SetModel(s, id, m), id);
    }
    private static (ProjectState, Guid) Wire(ProjectState s, Guid a, Guid b, Guid? cable = null) => RouteEditor.AddLine(s, Floor(s), [new AtDevice(a), new AtDevice(b)], cable ?? Utp(s), 0);
    private static List<Issue> Issues(ProjectState s) => EngineeringCheck.Run(s);
    private ProjectState Reopen(ProjectState s, string name = "файл.visit")
    {
        var path = Path.Combine(_dir, name);
        VisitFile.Save(path, s);
        return VisitFile.Load(path).State;
    }

    private static EquipmentModel Camera(double watts) => M(DeviceType.Camera, $"Камера {watts} Вт", (Param.PoePortW, watts), (Param.ResolutionX, 1920), (Param.HfovWide, 90), (Param.VfovWide, 60), (Param.PortMbps, 100));
    private static EquipmentModel Switch(int ports, double budget, double each = 30, double speed = 1000) =>
        M(DeviceType.Switch, $"Коммутатор {ports}/{budget}", (Param.Ports, ports), (Param.PoePorts, ports), (Param.PoePerPortW, each), (Param.PoeBudgetW, budget), (Param.PortMbps, speed));

    // ---------- П04а ----------

    /// <summary>12 камер: 4 действующие, 2 от заказчика, 6 закупаются. В коммутаторе после действующих свободно 5 портов.</summary>
    private static (ProjectState State, Guid Cabinet, Guid Switch) P04()
    {
        var s = Empty();
        (s, var cab) = Dev(s, DeviceType.Cabinet, 0, 0);
        (s, var sw) = Dev(s, DeviceType.Switch, 0, 0, Switch(16, 300), cab);
        // Четыре порта у камер, семь — у оборудования, которого нет в проекте.
        s = Info(s, sw, i => i with { Supply = Supply.Existing, Condition = Condition.Working, Work = Work.None, BusyPorts = [10, 11, 12, 13, 14, 15, 16] });
        for (int n = 0; n < 12; n++)
        {
            (s, var c) = Dev(s, DeviceType.Camera, 10 + n, 5, Camera(6));
            (s, var line) = Wire(s, c, cab);
            if (n < 4)
            {
                s = Info(s, c, i => i with { Supply = Supply.Existing, Condition = Condition.Working, Work = Work.None });
                s = NetworkEditor.SetPort(s, line, false, new(sw, n + 1));
            }
            else if (n < 6) s = Info(s, c, i => i with { Supply = Supply.Customer });
        }
        return (s, cab, sw);
    }

    [Fact]
    public void P04a_port_deficit_is_three_and_existing_cameras_are_not_counted_twice()
    {
        var (s, cab, sw) = P04();
        var net = new NetworkMap(s);
        Assert.Equal(5, net.Table(s.Devices[sw]).Count(p => p.State == PortState.Free));
        var b = net.Balance(s.Devices[cab]);
        Assert.Equal((8, 5, 5, 3), (b.Need, b.Free, b.Assigned, b.Deficit));
        var issue = Issues(s).Single(i => i.Code == IssueCode.PortDeficit);
        Assert.Equal((Severity.Critical, cab, "нужно 8", "подходит 5"), (issue.Severity, issue.Id, issue.Fact, issue.Limit));
        Assert.Contains("Соединения между коммутаторами не учтены", issue.Reason);
        // PoE — отдельный результат: сейчас питаются только действующие камеры.
        Assert.Equal(24, net.Budget(s.Devices[sw])!.Known, Eps);
        Assert.DoesNotContain(Issues(s), i => i.Code == IssueCode.PoeBudget);

        var need = EquipmentEditor.Need(s).Single(r => r.Type == "Камера");
        Assert.Equal((12, 4, 2, 6), (need.Total, need.Existing, need.Customer, need.Buy));

        // Пять портов назначаются, три линии остаются с причиной.
        var after = NetworkMap.Assign(s, cab).State;
        Assert.All(after.Lines.Values.Where(l => l.Number <= 4), l => Assert.Equal(s.Lines[l.Id].ToPort, l.ToPort));
        Assert.Equal(3, new NetworkMap(after).Balance(after.Devices[cab]).Deficit);
        Assert.Contains("Коммутатор 1, порт 5", new NetworkMap(after).Trace(after.Devices.Values.Single(d => d.Name == "Камера 5").Id).Text);
        string csv = Encoding.UTF8.GetString(Tables.ToCsv(Tables.Journal(after, Calculator.Calculate(after), new(after))));
        Assert.Contains("Коммутатор 1, порт 5", csv);
        Assert.Contains(Tables.PortNotChosen, csv);
    }

    [Fact]
    public void P04a_adding_a_switch_closes_the_deficit_with_uplink_and_undo_returns_it()
    {
        var (s, cab, _) = P04();
        var e = new ProjectEditor(s);
        var fixes = Fixes.For(s, Issues(s).Single(i => i.Code == IssueCode.PortDeficit), [Switch(4, 60), Switch(8, 120), Switch(24, 400)]);
        Assert.DoesNotContain(fixes, f => f.Title.Contains("Добавить") && f.Title.Contains("4/60"));
        e.Execute("добавить", fixes.First(f => f.Title.StartsWith("Добавить коммутатор")).Apply);
        Assert.DoesNotContain(Issues(e.State), i => i.Code == IssueCode.PortDeficit);
        Assert.Single(e.State.Links);
        Assert.All(e.State.Lines.Values, l => Assert.NotNull(l.ToPort));
        Assert.Equal(12, e.State.Lines.Values.Select(l => l.ToPort).Distinct().Count());
        e.Undo();
        Assert.Equal(3, new NetworkMap(e.State).Balance(e.State.Devices[cab]).Deficit);

        // Замена установленного коммутатора оставляет старый в проекте.
        var swap = fixes.First(f => f.Title.StartsWith("Заменить")).Apply(s);
        Assert.Contains(swap.Devices.Values, d => d.Info.Work == Work.Replace && d.Type == DeviceType.Switch);
        Assert.DoesNotContain(Issues(swap), i => i.Code == IssueCode.PortDeficit);
    }

    // ---------- П11а ----------

    private static (ProjectState State, Guid Switch) P11()
    {
        var s = Empty();
        (s, var sw) = Dev(s, DeviceType.Switch, 0, 0, Switch(8, 120));
        for (int n = 0; n < 8; n++)
        {
            (s, var c) = Dev(s, DeviceType.Camera, 10, n, Camera(18));
            (s, var line) = Wire(s, c, sw);
            s = NetworkEditor.SetPort(s, line, false, new(sw, n + 1));
        }
        return (s, sw);
    }

    [Fact]
    public void P11a_poe_overload_replacement_and_undo()
    {
        var (s, sw) = P11();
        var e = new ProjectEditor(s);
        var old = s.Devices[sw].Info.ModelId;
        var b = new NetworkMap(s).Budget(s.Devices[sw])!;
        Assert.Equal((144.0, 120.0, -24.0), (b.Need, b.Budget!.Value, b.Remainder!.Value));
        var issue = Assert.Single(Issues(s), i => i.Severity == Severity.Critical);
        Assert.Equal((IssueTarget.Device, sw, "144 Вт", "120 Вт"), (issue.Target, issue.Id, issue.Fact, issue.Limit));
        Assert.Contains("не хватает 24 Вт", issue.Reason);

        // Слабые, малопортовые и неизвестные модели не предлагаются.
        var fixes = Fixes.For(s, issue, [Switch(8, 150), Switch(4, 200), Switch(8, 140), Switch(8, 200, each: 15.4), M(DeviceType.Switch, "без данных", (Param.Ports, 8))]);
        Assert.Contains("8/150", Assert.Single(fixes).Title);
        Assert.Contains("останется 6 Вт", fixes[0].Effect);
        Assert.Equal(old, e.State.Devices[sw].Info.ModelId);

        e.Execute(fixes[0].Title, fixes[0].Apply);
        Assert.Equal(6, new NetworkMap(e.State).Budget(e.State.Devices[sw])!.Remainder!.Value, Eps);
        Assert.DoesNotContain(Issues(e.State), i => i.Severity == Severity.Critical);
        e.Undo();
        Assert.Equal(old, e.State.Devices[sw].Info.ModelId);
        Assert.Equal(-24, new NetworkMap(e.State).Budget(e.State.Devices[sw])!.Remainder!.Value, Eps);
    }

    // ---------- Д17 ----------

    private static Func<Point2, double?> Rect(double x0, double y0, double x1, double y1) => p => p.X > x0 && p.X < x1 && p.Y > y0 && p.Y < y1 ? 200 : null;

    [Fact]
    public void Agreed_profile_is_used_until_edited_and_empty_wifi_threshold_stays_unchecked()
    {
        var s = Empty();
        Assert.Equal(new RuleProfile("Базовый", 1, true), s.Profile);
        Assert.Equal([25, 62.5, 125, 250], new[] { RuleKey.DoriDetection, RuleKey.DoriObservation, RuleKey.DoriRecognition, RuleKey.DoriIdentification }.Select(k => s.Get(k)!.Value));
        Assert.All(new[] { RuleKey.PoeReservePercent, RuleKey.PoeReserveW, RuleKey.ArchiveOverhead, RuleKey.ArchiveReserve, RuleKey.UpsReserve, RuleKey.RackReserve }, k => Assert.Equal(0, s.Get(k)));
        Assert.Null(s.Get(RuleKey.WifiThreshold));
        Assert.DoesNotContain("не согласован", s.SourceOf(RuleKey.PoeReserveW));
        // Профиль, сохранённый как несогласованный, программа сама не согласует.
        var draft = s with { Profile = new("Предварительный", 1, false) };
        Assert.False(Reopen(draft).Profile.Approved);
        Assert.Contains("не согласован", Reopen(draft).SourceOf(RuleKey.PoeReserveW));
    }

    [Fact]
    public void D17_union_overlap_density_and_levels()
    {
        var s = Empty();
        var map = Coverage.Map(s, [new(0, 0), new(10, 0), new(10, 10), new(0, 10)], [Rect(0, 0, 6, 10), Rect(4, 0, 9, 10)]);
        Assert.Equal((100.0, 90.0, 10.0, 20.0), (Math.Round(map.Area, 6), Math.Round(map.Covered, 6), Math.Round(map.Blind, 6), Math.Round(map.Overlap, 6)));
        Assert.Equal(90, map.Percent, 1e-6);

        double hfov = 2 * Math.Atan(6.0 / 10) * 180 / Math.PI;
        Assert.Equal(12, CameraView.Strip(hfov, 10), Eps);
        Assert.Equal(160, CameraView.Density(1920, 12), Eps);
        var view = new CameraView(default, new(0, 0), 1.5, 0, 0, hfov, 40, 1920, 30);
        Assert.Equal(160, view.Frame(new(10, 3), 1.5)!.Value, Eps);
        Assert.Equal(ViewLevel.Recognition, s.Level(160));
        Assert.Equal(ViewLevel.Observation, s.Level(124.9));
        Assert.Equal(ViewLevel.Identification, s.Level(250));
        Assert.Null(view.Frame(new(10, 6.1), 1.5));
        Assert.Null(view.Frame(new(-5, 0), 1.5));
        Assert.Contains("IEC 62676-4", s.SourceOf(RuleKey.DoriDetection));
    }

    [Fact]
    public void D17_barrier_above_the_sight_line_closes_the_point()
    {
        // Камера 3 м, точка 1 м на расстоянии 10 м: над серединой линия проходит на высоте 2 м.
        Barrier Wall(double h) => new([new(5, -5), new(5, 5)], true, h, 0.2);
        Assert.True(Coverage.Hidden([Wall(2.05)], new(0, 0), 3, new(10, 0), 1));
        Assert.False(Coverage.Hidden([Wall(1.95)], new(0, 0), 3, new(10, 0), 1));
        Barrier Column(double h) => new([new(4, -1), new(6, -1), new(6, 1), new(4, 1)], false, h, 0);
        Assert.False(Coverage.Hidden([Column(1.75)], new(0, 0), 3, new(10, 0), 1)); // у дальнего края линия на 1,8 м
        Assert.True(Coverage.Hidden([Column(1.85)], new(0, 0), 3, new(10, 0), 1));

        var s = Empty();
        (s, var cam) = Dev(s, DeviceType.Camera, 0.1, 5, Camera(6), z: 3);
        s = Info(s, cam, i => i with { TiltDeg = 20 });
        (s, var zone) = ProjectCommands.AddObject(s, PlanObjectKind.Zone, Floor(s), [new(0, 0), new(10, 10)]);
        double open = Coverage.Of(s, s.PlanObjects[zone]).Map.Covered;
        (s, var box) = ProjectCommands.AddObject(s, PlanObjectKind.Obstacle, Floor(s), [new(4, 3), new(5, 7)]);
        ProjectState Height(double h) => s with { PlanObjects = s.PlanObjects.SetItem(box, s.PlanObjects[box] with { Height = h }) };
        Assert.Equal(open, Coverage.Of(Height(1.4), s.PlanObjects[zone]).Map.Covered, 0.01);
        Assert.True(Coverage.Of(Height(2.5), s.PlanObjects[zone]).Map.Covered < open - 5);
        Assert.Contains(Issues(Height(2.5)), i => i.Target == IssueTarget.PlanObject && i.Reason.Contains("Слепая часть"));
    }

    [Fact]
    public void D17_lens_changes_angle_and_density()
    {
        var m = CatalogSeed.TestModels.Single(x => x.Name == "Камера 4 Мп, 2,8–12 мм");
        var wide = Coverage.View(m, default, default, 3, 0, 0, null).View!;
        var tele = Coverage.View(m, default, default, 3, 0, 0, 12).View!;
        Assert.Equal((102.0, 28.0), (Math.Round(wide.Hfov, 6), Math.Round(tele.Hfov, 6)));
        Assert.InRange(Coverage.View(m, default, default, 3, 0, 0, 6).View!.Hfov, 28, 102);
        Assert.True(tele.Frame(new(10, 0), 3) > 4 * wide.Frame(new(10, 0), 3));
    }

    [Fact]
    public void D17_model_choice_is_explained_and_unknown_is_not_zero()
    {
        var s = Empty();
        var blind = M(DeviceType.Camera, "без подсветки в карточке", (Param.ResolutionX, 3840), (Param.HfovWide, 90));
        var list = CameraPlanner.Evaluate(s, [.. CatalogSeed.TestModels, blind], ViewLevel.Recognition, 15, dark: true);
        var good = list.First();
        Assert.True(good.Fits);
        Assert.Contains("2,8–12", good.Model.Name);
        Assert.Contains(good.Reasons, r => r.Contains("Распознавание") && r.Contains("125"));
        Assert.Contains(good.Reasons, r => r.Contains("подсветка"));
        Assert.False(list.Single(v => v.Model.Name.StartsWith("Камера 2 Мп")).Fits);
        var unknown = list.Single(v => v.Model.Name.StartsWith("без"));
        Assert.Null(unknown.Fits);
        Assert.Equal(["дальность подсветки"], unknown.Missing);
    }

    [Fact]
    public void D17_manual_and_automatic_cameras_keep_numbers_model_and_source()
    {
        var own = EquipmentModel.Create(DeviceType.Camera, "Свой бренд", "К-1", "паспорт", (Param.ResolutionX, 2560), (Param.HfovWide, 90), (Param.VfovWide, 55), (Param.IrRange, 40), (Param.PurchasePrice, 1000));
        var s = Empty();
        (s, var manual) = Dev(s, DeviceType.Camera, 20, 20, own);
        (s, var zone) = ProjectCommands.AddObject(s, PlanObjectKind.Zone, Floor(s), [new(0, 0), new(8, 10)]);
        var v = CameraPlanner.Place(s, s.PlanObjects[zone], own, 3, 90, 8);
        Assert.True(v.EnoughPercent >= 88, $"{v.EnoughPercent}");
        Assert.Equal(1000 * v.Cameras.Count, v.Cost);
        s = ProjectCommands.AddCameras(s, Floor(s), v);
        var cameras = s.Devices.Values.Where(d => d.Type == DeviceType.Camera).ToList();
        Assert.Equal(v.Cameras.Count + 1, cameras.Select(c => c.Number).Distinct().Count());
        s = s with { Devices = s.Devices.SetItem(manual, s.Devices[manual] with { Name = "Вход" }) };
        s = Reopen(s);
        Assert.Equal("Вход", s.Devices[manual].Name);
        Assert.All(s.Devices.Values, d => Assert.Equal(("Свой бренд К-1", "паспорт", 2560.0), (s.ModelOf(d)!.Title, s.ModelOf(d)!.SourceOf(Param.ResolutionX), s.ModelOf(d)![Param.ResolutionX]!.Value)));
        Assert.True(Coverage.Of(s, s.PlanObjects[zone]).Map.Percent >= 88);
        // Правка карточки каталога не меняет снимок проекта.
        Assert.Equal(2560, EquipmentEditor.AddModel(s, own.With(Param.ResolutionX, 1, "x")).Models[own.Id][Param.ResolutionX]);
        // Без цены вариант остаётся без стоимости.
        Assert.Null(CameraPlanner.Place(s, s.PlanObjects[zone], own.With(Param.PurchasePrice, (double?)null, ""), 3, 90, 8).Cost);
    }

    // ---------- Д18 ----------

    [Fact]
    public void D18_archive_volume_schedule_and_activity()
    {
        const int all = 127;
        var day = new RecordWindow(all, 8 * 60, 20 * 60);
        double V(double share, params RecordWindow[] w) => Archive.Bytes(4e6, Archive.Seconds(w, 7), share) / Archive.Gb;
        Assert.Equal(302.4, V(1), Eps);
        Assert.Equal(151.2, V(1, day), Eps);
        Assert.Equal(75.6, V(0.5, day), Eps);
        Assert.Equal(151.2, V(1, day, day), Eps);
        Assert.Equal(151.2, V(1, new(all, 8 * 60, 15 * 60), new(all, 14 * 60, 20 * 60)), Eps);
        // Только рабочие дни: за любые 2 суток не больше двух дней записи.
        Assert.Equal(2 * 43200, Archive.Seconds([new(31, 480, 1200)], 2), Eps);

        var s = Empty();
        (s, var cam) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var rec) = Dev(s, DeviceType.Recorder, 5, 0);
        var stream = new VideoStream(Guid.NewGuid(), cam, "Поток", 4e6, 1920, 1080, 25, Codec.H264, true, 50, rec) { Windows = [day, day] };
        var disk = M(DeviceType.Disk, "75 ГБ", (Param.CapacityTb, 0.075));
        s = EquipmentEditor.AddModel(s with { Streams = s.Streams.Add(stream.Id, stream) }, disk);
        s = Archive.SetStorage(s, rec, x => x with { RetentionDays = 7, DiskModelId = disk.Id, DiskCount = 1 });
        var a = Archive.Calculate(s, s.Devices[rec]);
        Assert.Equal((75.6, 151.2, -0.6), (Math.Round(a.Need / 1e9, 6), Math.Round(a.Streams[0].Always!.Value / 1e9, 6), Math.Round(a.Remainder!.Value / 1e9, 6)));
        Assert.Contains(Issues(s), i => i.Code == IssueCode.ArchiveShort && i.Reason.Contains("0,6 ГБ") && i.Reason.Contains("по доле движения"));
        // Накладные 10 %, затем запас 20 %.
        s = Rule(Rule(s, RuleKey.ArchiveOverhead, 10), RuleKey.ArchiveReserve, 20);
        Assert.Equal(75.6 * 1.1 * 1.2, Archive.Calculate(s, s.Devices[rec]).Need / 1e9, Eps);
        // Неизвестный битрейт — пропуск, а не ноль.
        s = s with { Streams = s.Streams.SetItem(stream.Id, stream with { BitsPerSecond = null }) };
        Assert.Contains("битрейт потока «Поток»", Archive.Calculate(s, s.Devices[rec]).Missing);
        Assert.Null(Archive.Loads(s, s.Devices[rec]).Single(l => l.Name == "Входящий поток").Load);
    }

    [Fact]
    public void Schedule_text_round_trip()
    {
        Assert.Equal([new(31, 480, 1200), new(96, 600, 840)], Schedule.Parse("пн-пт 08:00–20:00; сб, вс 10:00 - 14:00").ToArray());
        Assert.Equal("пн-пт 08:00-20:00; сб,вс 10:00-14:00", Schedule.Show(Schedule.Parse("Пн-Пт 8:00-20:00; сб,вс 10:00-14:00")));
        Assert.Equal([new(64, 1320, 1440), new(1, 0, 360)], Schedule.Parse("вс 22:00-06:00").ToArray());
        Assert.Empty(Schedule.Parse(" "));
        foreach (var bad in new[] { "8-20", "пн", "xx 08:00-09:00", "08:00-25:00", "08:00-08:00" }) Assert.Throws<DomainException>(() => Schedule.Parse(bad));
    }

    // ---------- Д19 ----------

    private static (ProjectState State, Guid Switch, Guid[] Cameras) D19(double a, double b)
    {
        var s = Empty();
        (s, var sw) = Dev(s, DeviceType.Switch, 0, 0, Switch(2, 60));
        var ids = new List<Guid>();
        foreach (double w in new[] { a, b })
        {
            (s, var c) = Dev(s, DeviceType.Camera, 10, ids.Count * 3, Camera(w));
            (s, var line) = Wire(s, c, sw);
            ids.Add(c);
            s = NetworkEditor.SetPort(s, line, false, new(sw, ids.Count));
        }
        return (s, sw, [.. ids]);
    }

    [Fact]
    public void D19_port_and_total_limits_are_separate()
    {
        var (s, sw, _) = D19(30, 30);
        Assert.DoesNotContain(Issues(s), i => i.Severity == Severity.Critical);
        (s, sw, var cameras) = D19(31, 29);
        var issue = Assert.Single(Issues(s), i => i.Severity == Severity.Critical);
        Assert.Equal((IssueCode.PortPower, (int?)1, "31 Вт", "30 Вт"), (issue.Code, issue.Port, issue.Fact, issue.Limit));

        // Пропуск мощности: сумма неполна, известная часть видна.
        s = EquipmentEditor.SetModel(s, cameras[1], M(DeviceType.Camera, "без мощности", (Param.PowerType, "PoE"), (Param.ResolutionX, 1920), (Param.HfovWide, 90)));
        var b = new NetworkMap(s).Budget(s.Devices[sw])!;
        Assert.False(b.Complete);
        Assert.Equal(31, b.Known);
        Assert.Contains(Issues(s), i => i.Severity == Severity.NotChecked && i.Id == sw && i.Reason.Contains("Суммарный PoE") && i.Reason.Contains("мощность PoE"));

        (s, sw, _) = D19(30, 30);
        b = new NetworkMap(Rule(s, RuleKey.PoeReservePercent, 10)).Budget(s.Devices[sw])!;
        Assert.Equal((66.0, -6.0), (Math.Round(b.Need, 6), Math.Round(b.Remainder!.Value, 6)));
        // Фиксированный резерв прибавляется один раз на коммутатор.
        Assert.Equal(65, new NetworkMap(Rule(s, RuleKey.PoeReserveW, 5)).Budget(s.Devices[sw])!.Need, Eps);
    }

    [Fact]
    public void D19_proven_overload_is_shown_with_incomplete_data()
    {
        var (s, sw) = P11();
        var cam = s.Devices.Values.First(d => d.Type == DeviceType.Camera).Id;
        s = EquipmentEditor.SetModel(s, cam, null);
        var issues = Issues(s);
        Assert.Contains(issues, i => i.Code == IssueCode.PoeBudget && i.Fact == "126 Вт" && i.Reason.Contains("Данные неполные"));
        Assert.Contains(issues, i => i.Severity == Severity.NotChecked && i.Id == sw);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(100.01, true)]
    public void D19_length_limit_shows_base_limit_and_reason(double length, bool wrong)
    {
        var s = Empty();
        (s, var a) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var b) = Dev(s, DeviceType.Switch, length, 0);
        (s, _) = Wire(s, a, b);
        var found = ProjectCheck.Run(s, Calculator.Calculate(s), [], []).Where(i => i.Reason.StartsWith("Длина подключения")).ToList();
        Assert.Equal(wrong, found.Count == 1);
        if (!wrong) return;
        Assert.Equal(("100,01 м", "100 м"), (found[0].Fact, found[0].Limit));
        Assert.Contains("трасса и концы", found[0].Reason);
        Assert.Contains("Ethernet", found[0].Source);
    }

    [Fact]
    public void D19_measuring_point_and_extender_load()
    {
        var s = Empty();
        (s, var sw) = Dev(s, DeviceType.Switch, 0, 0, Switch(4, 60));
        (s, var ext) = Dev(s, DeviceType.PoeExtender, 50, 0, M(DeviceType.PoeExtender, "Удлинитель", (Param.Ports, 2), (Param.PoePortW, 3), (Param.PoePerPortW, 25)));
        (s, var cam) = Dev(s, DeviceType.Camera, 100, 0, M(DeviceType.Camera, "вход", (Param.PoeInputW, 12.6), (Param.ResolutionX, 1), (Param.HfovWide, 90)));
        (s, var l1) = Wire(s, ext, sw);
        (s, var l2) = Wire(s, cam, ext);
        s = NetworkEditor.SetPort(NetworkEditor.SetPort(NetworkEditor.SetPort(s, l1, true, new(ext, 1)), l1, false, new(sw, 1)), l2, false, new(ext, 2));
        // 12,6 Вт на входе при потерях 16 % — это 15 Вт на порту.
        Assert.Equal(18, new NetworkMap(s).Budget(s.Devices[sw])!.Known, Eps);
        Assert.Equal(["Камера 1", "Удлинитель PoE 1", "Коммутатор 1"], new[] { cam, ext, sw }.Select(i => s.Devices[i].Name));
        Assert.NotNull(new NetworkMap(s).Path(cam, sw));
    }

    [Fact]
    public void Busy_and_incompatible_ports_are_refused()
    {
        var (s, sw, cameras) = D19(5, 5);
        (s, var third) = Dev(s, DeviceType.Camera, 10, 9, Camera(5));
        (s, var line) = Wire(s, third, sw);
        Assert.Contains("занят", Assert.Throws<DomainException>(() => NetworkEditor.SetPort(s, line, false, new(sw, 1))).Message);
        Assert.Throws<DomainException>(() => NetworkEditor.SetPort(s, line, false, new(sw, 3)));
        var fiber = s.CableTypes.Values.Single(c => c.Name == "Оптический").Id;
        s = RouteEditor.DeleteDevice(s, cameras[0]);
        s = s with { Lines = s.Lines.SetItem(line, s.Lines[line] with { CableTypeId = fiber }) };
        Assert.Contains("не подходит", Assert.Throws<DomainException>(() => NetworkEditor.SetPort(s, line, false, new(sw, 1))).Message);
    }

    // ---------- Д20 ----------

    private static EquipmentModel Unit(int u, double depth = 300, double? mass = 5) => M(DeviceType.Recorder, $"{u}U/{depth}/{mass}", (Param.HeightU, u), (Param.DepthMm, depth), (Param.MainsW, 10), (Param.HeatW, 10)).With(Param.MassKg, mass, "проверка");

    private static (ProjectState State, Guid Cabinet) Cabinet6()
    {
        var s = Empty();
        return Dev(s, DeviceType.Cabinet, 0, 0, M(DeviceType.Cabinet, "6U", (Param.Units, 6), (Param.DepthMm, 400), (Param.MaxLoadKg, 40), (Param.CoolingW, 100), (Param.SupplyW, 100)));
    }

    [Fact]
    public void D20_units_free_and_lacking()
    {
        var (s, cab) = Cabinet6();
        (s, var a) = Dev(s, DeviceType.Recorder, 0, 0, Unit(2), cab);
        (s, var b) = Dev(s, DeviceType.Recorder, 0, 0, Unit(3), cab);
        s = Info(Info(s, a, i => i with { RackU = 1 }), b, i => i with { RackU = 3 });
        var r = Rack.Report(s, s.Devices[cab]);
        Assert.Equal((5, 1, 0), (r.Used, r.Free, r.Lack));
        (s, var c) = Dev(s, DeviceType.Recorder, 0, 0, Unit(2), cab);
        r = Rack.Report(s, s.Devices[cab]);
        Assert.Equal((1, 1), (r.Free, r.Lack));
        Assert.Contains(Issues(s), i => i.Code == IssueCode.RackShort && i.Reason == "В шкафу не хватает 1U");
        Assert.Null(Rack.Arrange(s, cab, false).Devices[c].Info.RackU);
        var bigger = Fixes.For(s, Issues(s).First(i => i.Code == IssueCode.RackShort), CatalogSeed.TestModels);
        var after = bigger[0].Apply(s);
        Assert.Equal(0, Rack.Report(after, after.Devices[cab]).Lack);
        Assert.NotNull(after.Devices[c].Info.RackU);
    }

    [Fact]
    public void D20_overlap_depth_and_unknown_mass_are_separate_and_both_views_share_layout()
    {
        var (s, cab) = Cabinet6();
        (s, var a) = Dev(s, DeviceType.Recorder, 0, 0, Unit(2), cab);
        (s, var b) = Dev(s, DeviceType.Recorder, 0, 0, Unit(2, 500, null), cab);
        s = Info(Info(s, a, i => i with { RackU = 1 }), b, i => i with { RackU = 2 });
        var r = Rack.Report(s, s.Devices[cab]);
        Assert.Equal(2, Assert.Single(r.Overlaps).U);
        Assert.Equal(b, Assert.Single(r.TooDeep).Item.Device.Id);
        Assert.False(r.Mass.Complete);
        Assert.Equal((5.0, b), (r.Mass.Known, r.Mass.Missing.Single().Id));
        var issues = Issues(s);
        Assert.Contains(issues, i => i.Reason.Contains("Юнит 2 заняли сразу"));
        Assert.Contains(issues, i => i.Reason.Contains("Глубже шкафа"));
        Assert.Contains(issues, i => i.Severity == Severity.NotChecked && i.Reason.Contains("Масса шкафа"));
        // Спереди и сзади одни и те же юниты; короткие устройства с разных сторон не мешают друг другу.
        s = EquipmentEditor.SetModel(Info(s, b, i => i with { RackRear = true, RackU = 1 }), b, Unit(2, 90));
        Assert.Empty(Rack.Report(s, s.Devices[cab]).Overlaps);
        Assert.Equal([(1, false), (1, true)], Rack.Items(s, cab).Select(x => (x.From!.Value, x.Rear)).Order());
    }

    [Fact]
    public void Cabinet_moves_with_contents_and_cords_are_measured()
    {
        var (s, cab) = Cabinet6();
        (s, var sw) = Dev(s, DeviceType.Switch, 0, 0, Switch(8, 60), cab);
        (s, var panel) = Dev(s, DeviceType.PatchPanel, 0, 0, M(DeviceType.PatchPanel, "ПП", (Param.Ports, 24), (Param.HeightU, 1)), cab);
        (s, var cam) = Dev(s, DeviceType.Camera, 10, 0, Camera(6));
        (s, var line) = Wire(s, cam, cab);
        s = NetworkMap.Assign(Info(Info(s, sw, i => i with { RackU = 1 }), panel, i => i with { RackU = 6 }), cab).State;
        Assert.Equal(panel, s.Lines[line].ToPort!.Value.DeviceId);
        var cord = Assert.Single(s.Links.Values);
        Assert.Equal(1, Rack.CordLength(s, cord)); // 5 юнитов = 0,22 м + 0,3 м запаса → 1 м? ближайший размер не меньше 0,52 м
        Assert.Contains("Патч-панель 1, порт 1 → патч-корд → Коммутатор 1, порт 1", new NetworkMap(s).Trace(cam).Text);
        Assert.Contains(Materials.Calculate(s, Calculator.Calculate(s)), m => m.Name == "Патч-корд 1 м" && m.Total == 1);
        var e = new ProjectEditor(s);
        e.Execute("перенос", x => RouteEditor.MoveDevice(x, cab, new(3, 4)));
        Assert.Equal((3.0, 4.0), (e.State.Devices[sw].X, e.State.Devices[sw].Y));
        // Удаление коммутатора освобождает патч-корды, линия остаётся.
        var less = RouteEditor.DeleteDevice(s, sw);
        Assert.Empty(less.Links);
        Assert.Single(less.Lines);
    }

    [Fact]
    public void Putting_in_a_cabinet_moves_equipment_but_not_a_routed_device()
    {
        var (s, cab) = Cabinet6();
        (s, var a) = Dev(s, DeviceType.Switch, 5, 5);
        s = EquipmentEditor.PutInCabinet(s, a, cab);
        Assert.True(EquipmentEditor.InsideOf(s.Devices[a], s.Devices[cab]));
        Assert.False(EquipmentEditor.InsideOf(EquipmentEditor.PutInCabinet(s, a, null).Devices[a], s.Devices[cab]));
        (s, var b) = Dev(s, DeviceType.Switch, 8, 8);
        (s, var cam) = Dev(s, DeviceType.Camera, 9, 9);
        (s, _) = Wire(s, cam, b);
        Assert.Equal(8, EquipmentEditor.PutInCabinet(s, b, cab).Devices[b].X);
        Assert.Throws<DomainException>(() => EquipmentEditor.PutInCabinet(s, a, b));
    }

    // ---------- Д21 ----------

    private static readonly string[] Head = ["Идентификатор", "Тип", "Бренд", "Модель", "Место", "Источник поставки", "Состояние", "Работа", "Разрешение по ширине"];
    private static IReadOnlyList<ImportRow> Sheet(params object?[][] rows) => EquipmentImport.Parse(Xlsx.Read(Xlsx.Write("Лист1", Head, rows)), "файл заказчика");
    private static ProjectState Import(ProjectState s, IReadOnlyList<ImportRow> rows, Func<ImportMatch, (ImportAction, Guid?)>? choose = null) =>
        EquipmentImport.Apply(s, [.. EquipmentImport.Match(s, rows).Select(m => EquipmentImport.Default(m.State) is { } a ? new ImportDecision(m, a, null) : choose!(m) is var (x, id) ? new ImportDecision(m, x, id) : null!)], Floor(s), []);

    [Fact]
    public void D21_repeated_import_keeps_one_record_and_change_needs_a_choice()
    {
        object?[] row = ["A-17", "Камера", "Свой", "К-2", "Склад", "Поставка заказчика", "Исправно", "Перенос", 1920];
        var s = Import(Empty(), Sheet(row));
        s = Import(s, Sheet(row));
        var d = Assert.Single(s.Devices.Values);
        Assert.Equal((Supply.Customer, Condition.Working, Work.Move, "A-17", "Склад"), (d.Info.Supply, d.Info.Condition, d.Info.Work, d.Info.ExternalId, d.Info.Place));
        Assert.Equal(["Поставка заказчика", "Перенос"], Statuses.Marks(d.Info).Select(m => m.Text));
        Assert.Equal((1920.0, "файл заказчика"), (s.ModelOf(d)![Param.ResolutionX]!.Value, s.ModelOf(d)!.SourceOf(Param.ResolutionX)));
        Assert.Contains("угол по горизонтали, широкий", EquipmentEditor.Missing(s, d));
        Assert.Contains("мощность PoE", EquipmentEditor.Missing(s, d));

        row[3] = "К-3";
        var match = Assert.Single(EquipmentImport.Match(s, Sheet(row)));
        Assert.Equal(ImportState.Changed, match.State);
        Assert.Null(EquipmentImport.Default(match.State));
        Assert.Contains(match.Differences, x => x.Contains("К-2") && x.Contains("К-3"));
        var updated = Import(s, Sheet(row), _ => (ImportAction.Update, d.Id));
        Assert.Equal("Свой К-3", updated.ModelOf(Assert.Single(updated.Devices.Values))!.Title);

        // Оформление замены: старая запись остаётся и связана с новой.
        var replaced = Import(s, Sheet(row), _ => (ImportAction.Replace, d.Id));
        Assert.Equal(2, replaced.Devices.Count);
        var fresh = replaced.Devices.Values.Single(x => x.Id != d.Id);
        Assert.Equal((d.Id, Work.Replace), (fresh.Info.ReplacesId, replaced.Devices[d.Id].Info.Work));
        Assert.Equal(d.Id, Reopen(replaced).Devices[fresh.Id].Info.ReplacesId);
    }

    [Fact]
    public void D21_ambiguous_match_waits_for_the_engineer()
    {
        object?[] A(string? id) => [id, "Камера", "Свой", "К-2", "Холл", "Уже на объекте", "Исправно", "Не требуется", null];
        var s = Import(Empty(), Sheet(A("1"), A("2")));
        Assert.Equal(2, s.Devices.Count);
        object?[] changed = [null, "Камера", "Свой", "К-2", "Холл", "Уже на объекте", "Неисправно", "Замена", null];
        var m = Assert.Single(EquipmentImport.Match(s, Sheet(changed)));
        Assert.Equal((ImportState.Ambiguous, 2), (m.State, m.Candidates.Count));
        Assert.Throws<DomainException>(() => EquipmentImport.Apply(s, [new(m, ImportAction.Update, null)], Floor(s), []));
        // Одинаковые строки без идентификатора при повторе не задваиваются.
        var twin = Import(Empty(), Sheet(A(null), A(null)));
        Assert.Equal(2, twin.Devices.Count);
        Assert.Equal(2, Import(twin, Sheet(A(null), A(null))).Devices.Count);
        // Нет ни идентификатора, ни места: запись узнаётся по модели, отличия решает инженер.
        object?[] bare = [null, "Камера", "Свой", "К-2", "", "Поставка заказчика", "Новое", "Монтаж", null];
        var once = Import(Empty(), Sheet(bare));
        Assert.Equal(ImportState.Same, Assert.Single(EquipmentImport.Match(once, Sheet(bare))).State);
        bare[6] = "Неисправно";
        Assert.Equal(ImportState.Ambiguous, Assert.Single(EquipmentImport.Match(once, Sheet(bare))).State);
        Assert.Throws<DomainException>(() => Sheet(["1", "Камера", "", "К", "", "Бог весть", "", "", null]));
        Assert.Throws<DomainException>(() => Sheet(A("7"), A("7")));
    }

    [Fact]
    public void Replacement_moves_line_port_and_stream_to_the_new_device()
    {
        var (s, sw, cameras) = D19(10, 10);
        var line = s.Lines.Values.Single(l => l.FromDeviceId == cameras[0]);
        (s, var nvr) = Dev(s, DeviceType.Recorder, 3, 3);
        s = Archive.AddStreams(s, nvr);
        (s, var fresh) = EquipmentEditor.Replace(s, cameras[0], Camera(12));
        Assert.Empty(RouteEditor.CheckIntegrity(s));
        Assert.DoesNotContain(s.Streams.Values, v => v.CameraId == cameras[0]);
        Assert.Equal(s.Devices[fresh].Name, s.Streams.Values.Single(v => v.CameraId == fresh).Name);
        Assert.Equal(fresh, s.Lines[line.Id].FromDeviceId);
        Assert.Equal(22, new NetworkMap(s).Budget(s.Devices[sw])!.Known, Eps);
        Assert.Equal(["Закупка"], Statuses.Marks(s.Devices[fresh].Info).Select(m => m.Text));
        var row = EquipmentEditor.Need(s).Single(r => r.Model == "Тест Камера 12 Вт");
        Assert.Equal((1, 1), (row.Total, row.Buy));
        Assert.Equal((1, 1), EquipmentEditor.Need(s).Where(r => r.Model == "Тест Камера 10 Вт").Select(r => (r.Total, r.Removed)).Aggregate((a, b) => (a.Total + b.Total, a.Removed + b.Removed)));
    }

    // ---------- Д22 ----------

    [Fact]
    public void D22_mirror_capacity_and_shortage()
    {
        Assert.Equal(2e12, Archive.Usable(2, 2, RaidLevel.Mirror));
        Assert.Equal((6e12, 4e12, 4e12), (Archive.Usable(2, 4, RaidLevel.Raid5), Archive.Usable(2, 4, RaidLevel.Raid6), Archive.Usable(2, 4, RaidLevel.Raid10)));
        Assert.Throws<DomainException>(() => Archive.Usable(2, 3, RaidLevel.Raid10));
        var s = Empty();
        (s, var cam) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var rec) = Dev(s, DeviceType.Server, 5, 0, M(DeviceType.Server, "без данных"));
        // 2,1 ТБ за 7 суток.
        var v = new VideoStream(Guid.NewGuid(), cam, "П", 2.1e12 * 8 / 604800, null, null, null, Codec.H265, false, 100, rec);
        var disk = M(DeviceType.Disk, "2 ТБ", (Param.CapacityTb, 2));
        s = EquipmentEditor.AddModel(s with { Streams = s.Streams.Add(v.Id, v) }, disk);
        s = Archive.SetStorage(s, rec, x => x with { RetentionDays = 7, DiskModelId = disk.Id, DiskCount = 2, Raid = RaidLevel.Mirror });
        Assert.Equal(-0.1, Archive.Calculate(s, s.Devices[rec]).Remainder!.Value / 1e12, Eps);
        var issue = Issues(s).Single(i => i.Code == IssueCode.ArchiveShort);
        var fixes = Fixes.For(s, issue, CatalogSeed.TestModels);
        var after = fixes.First(f => f.Title.Contains("4 ТБ")).Apply(s);
        Assert.DoesNotContain(Issues(after), i => i.Code == IssueCode.ArchiveShort);
        Assert.Contains(fixes, f => f.Title.Contains("6 сут."));
        // Неизвестные параметры сервера перечислены и не равны нулю.
        var loads = Archive.Loads(s, s.Devices[rec]);
        Assert.Null(loads.Single(l => l.Name == "Процессор").Load);
        Assert.Null(loads.Single(l => l.Name == "Память").Load);
        Assert.Contains(Issues(s), i => i.Severity == Severity.NotChecked && i.Reason.StartsWith("Память"));
        Assert.Equal("дисков 9, мест 8", Archive.Mismatch(CatalogSeed.TestModels.Single(m => m.Name.Contains("32 канала")), disk, 9, RaidLevel.Raid5));
    }

    [Fact]
    public void D22_ups_runtime()
    {
        var s = Empty();
        (s, var ups) = Dev(s, DeviceType.Ups, 0, 0, M(DeviceType.Ups, "200", (Param.EnergyWh, 200), (Param.OutputW, 500)));
        s = Info(s, ups, i => i with { OtherLoadW = 100, TargetHours = 3 });
        var u = Ups.Calculate(s, new(s), s.Devices[ups]);
        Assert.Equal((2.0, 1.0), (u.Hours, u.Shortage));
        var issue = Issues(s).Single(i => i.Code == IssueCode.UpsShort);
        var fixes = Fixes.For(s, issue, CatalogSeed.TestModels);
        Assert.All(fixes, f => Assert.Null(Ups.Calculate(f.Apply(s), new(f.Apply(s)), f.Apply(s).Devices[ups]).Shortage));
        Assert.Contains(fixes, f => f.Title.StartsWith("Добавить аккумуляторы"));
        // Потребитель без мощности не считается нулевым.
        (s, var rec) = Dev(s, DeviceType.Recorder, 1, 0);
        s = Info(s, rec, i => i with { UpsId = ups });
        Assert.Contains("потребление «Регистратор 1»", Ups.Calculate(s, new(s), s.Devices[ups]).Missing);
    }

    [Fact]
    public void D22_wifi_threshold_and_estimate()
    {
        var s = Empty();
        Guid Point(double? dbm, double x) { (s, var id) = ProjectCommands.AddObject(s, PlanObjectKind.WifiPoint, Floor(s), [new(x, 0)]); s = s with { PlanObjects = s.PlanObjects.SetItem(id, s.PlanObjects[id] with { MeasuredDbm = dbm }) }; return id; }
        Guid a = Point(-60, 0), b = Point(-75, 1), c = Point(null, 11);
        Assert.Null(Wifi.At(s, s.PlanObjects[a]).Ok); // без порога проверка не выполнена
        s = Rule(s, RuleKey.WifiThreshold, -67);
        Assert.True(Wifi.At(s, s.PlanObjects[a]).Ok);
        Assert.False(Wifi.At(s, s.PlanObjects[b]).Ok);
        Assert.Contains("точка доступа на этаже", Wifi.At(s, s.PlanObjects[c]).Missing);
        (s, _) = Dev(s, DeviceType.AccessPoint, 1, 0, CatalogSeed.TestModels.Single(m => m.Type == DeviceType.AccessPoint), z: 1.2);
        double open = Wifi.At(s, s.PlanObjects[c]).Dbm!.Value;
        Assert.Equal(23 - (20 * Math.Log10(5200) - 27.55) - 30, open, Eps);
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, Floor(s), [new(6, -5), new(6, 5)]);
        Assert.Equal(open - 5, Wifi.At(s, s.PlanObjects[c]).Dbm!.Value, Eps);
        Assert.Equal(-60, Reopen(s).PlanObjects[a].MeasuredDbm);
    }

    // ---------- Д23 ----------

    [Fact]
    public void D23_duplicate_ip_only_inside_one_network_and_plan_fills_gaps()
    {
        var s = Empty();
        (s, var a) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var b) = Dev(s, DeviceType.Camera, 1, 0);
        (s, var c) = Dev(s, DeviceType.Recorder, 2, 0);
        s = Info(Info(s, a, i => i with { Ip = "192.168.1.10" }), b, i => i with { Ip = " 192.168.1.10" });
        Assert.Equal(new[] { a, b }.Order(), Issues(s).Where(i => i.Code == IssueCode.DuplicateIp).Select(i => i.Id).Order());
        var isolated = new IpNetwork(Guid.NewGuid(), "Изолированная", "192.168.1.0/24", "", 2);
        s = Info(s with { Networks = s.Networks.Add(isolated.Id, isolated) }, b, i => i with { NetworkId = isolated.Id });
        Assert.DoesNotContain(Issues(s), i => i.Code == IssueCode.DuplicateIp);
        var first = s.Networks.Values.Single(n => n.Order == 1);
        var planned = NetworkMap.PlanAddresses(s, first.Id);
        Assert.Equal(("192.168.1.10", " 192.168.1.10", "192.168.1.2"), (planned.Devices[a].Info.Ip, planned.Devices[b].Info.Ip, planned.Devices[c].Info.Ip));
        s = Info(s, b, i => i with { NetworkId = null });
        var fix = Fixes.For(s, Issues(s).First(i => i.Id == b && i.Code == IssueCode.DuplicateIp), []).Single();
        Assert.DoesNotContain(Issues(fix.Apply(s)), i => i.Code == IssueCode.DuplicateIp);
    }

    [Fact]
    public void D23_trunk_load_and_unconnected_device_navigate_to_source()
    {
        var s = Empty();
        (s, var one) = Dev(s, DeviceType.Switch, 0, 0, Switch(8, 60, speed: 100));
        (s, var two) = Dev(s, DeviceType.Switch, 50, 0, Switch(8, 60, speed: 100));
        (s, var rec) = Dev(s, DeviceType.Recorder, 55, 0, M(DeviceType.Recorder, "Р", (Param.Ports, 1), (Param.PortMbps, 1000), (Param.Channels, 8), (Param.InputMbps, 500), (Param.DiskBays, 1)));
        (s, var trunk) = Wire(s, one, two);
        (s, var tail) = Wire(s, two, rec);
        s = NetworkEditor.SetPort(NetworkEditor.SetPort(s, trunk, true, new(one, 8)), trunk, false, new(two, 8));
        s = NetworkEditor.SetPort(NetworkEditor.SetPort(s, tail, true, new(two, 7)), tail, false, new(rec, 1));
        for (int n = 0; n < 3; n++)
        {
            (s, var c) = Dev(s, DeviceType.Camera, -10, n, Camera(5));
            (s, var line) = Wire(s, c, one);
            s = NetworkEditor.SetPort(s, line, false, new(one, n + 1));
            var v = new VideoStream(Guid.NewGuid(), c, $"К{n + 1}", 40e6, null, null, null, Codec.H264, false, 100, rec);
            s = s with { Streams = s.Streams.Add(v.Id, v) };
        }
        (s, var lonely) = Dev(s, DeviceType.Camera, 99, 9);
        var (trunks, lost) = new NetworkMap(s).Traffic();
        Assert.Empty(lost);
        var t = trunks.Single(x => x.Channel.Hops.Any(h => h.Id == trunk));
        Assert.Equal((120.0, 100.0, true), (t.LoadMbps, t.LimitMbps!.Value, t.Exceeded));
        var issues = ProjectCheck.Run(s, Calculator.Calculate(s), [], []);
        var over = issues.Single(i => i.Id == trunk && i.Severity == Severity.Critical);
        Assert.Contains("на 20 Мбит/с", over.Reason);
        Assert.Equal(IssueTarget.Line, over.Target);
        Assert.Contains(issues, i => i.Id == lonely && i.Reason.Contains("не подключено"));
        Assert.All(issues, i => Assert.True(i.Target switch { IssueTarget.Device => s.Devices.ContainsKey(i.Id), IssueTarget.Line => s.Lines.ContainsKey(i.Id), IssueTarget.PlanObject => s.PlanObjects.ContainsKey(i.Id), IssueTarget.Plan => true, _ => false }, i.Reason));
    }

    // ---------- Файл ----------

    [Fact]
    public void Format_3_file_opens_with_profile_and_media()
    {
        var (s, warnings) = VisitFile.Load(Path.Combine(AppContext.BaseDirectory, "format-3.visit"));
        Assert.Empty(warnings);
        Assert.Equal(Enum.GetValues<RuleKey>().Length, s.Rules.Count);
        Assert.Single(s.Networks);
        Assert.Equal(CableMedium.Twisted, s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Medium);
        Assert.Equal(CableMedium.Fiber, s.CableTypes.Values.Single(c => c.Name == "Оптический наружный").Medium);
        Assert.Equal(CableMedium.Coax, s.CableTypes.Values.Single(c => c.Name == "Коаксиальный").Medium);
        Assert.Equal(CableMedium.Other, s.CableTypes.Values.Single(c => c.Name == "Силовой").Medium);
        Assert.Equal(8, s.Lines.Count);
        Assert.Equal(Calculator.Calculate(s).Total, Calculator.Calculate(Reopen(s)).Total, Eps);
        Assert.Empty(Reopen(s with { Networks = s.Networks.Clear() }).Networks);
    }

    [Fact]
    public void Everything_from_stage_3_survives_reopening()
    {
        var (s, sw, cameras) = D19(30, 30);
        var photo = new Attachment(Guid.NewGuid(), "k.jpg", VisitFile.Hash([1, 2, 3]), 3) { Data = [1, 2, 3] };
        s = EquipmentEditor.SetModel(s, cameras[0], CatalogSeed.TestModels[2], photo);
        s = Info(s, cameras[0], i => i with { FocalMm = 6, TiltDeg = 33, Ip = "10.0.0.5", BusyPorts = [2, 3], Place = "Холл", TargetHours = 1.5, OtherLoadW = 7 });
        s = EquipmentEditor.SetWork(s, cameras[1], Work.Move);
        var v = new VideoStream(Guid.NewGuid(), cameras[0], "П", null, 1, 2, 3, Codec.H265Plus, true, 40, null) { Windows = [new(3, 10, 20)] };
        s = s with { Streams = s.Streams.Add(v.Id, v), Profile = new("Объект", 4, true) };
        (s, var zone) = ProjectCommands.AddObject(s, PlanObjectKind.Zone, Floor(s), [new(0, 0), new(5, 5)]);
        s = s with { PlanObjects = s.PlanObjects.SetItem(zone, s.PlanObjects[zone] with { Dark = true, Purpose = ViewLevel.Identification }) };
        var t = Reopen(s);
        Assert.Equal(s.Devices[cameras[0]].Info with { BusyPorts = default }, t.Devices[cameras[0]].Info with { BusyPorts = default });
        Assert.Equal([2, 3], t.Devices[cameras[0]].Info.BusyPorts.ToArray());
        Assert.Equal(s.Devices[cameras[1]].Info.MovedFrom, t.Devices[cameras[1]].Info.MovedFrom);
        Assert.Equal(s.Models[CatalogSeed.TestModels[2].Id].Specs.AsEnumerable(), t.Models[CatalogSeed.TestModels[2].Id].Specs.AsEnumerable());
        Assert.Equal([1, 2, 3], t.Attachments[t.ModelOf(t.Devices[cameras[0]])!.PhotoId!.Value].Data!);
        Assert.Equal([new RecordWindow(3, 10, 20)], t.Streams[v.Id].Windows.ToArray());
        Assert.Null(t.Streams[v.Id].BitsPerSecond);
        Assert.Equal((s.Profile, true, ViewLevel.Identification), (t.Profile, t.PlanObjects[zone].Dark, t.PlanObjects[zone].Purpose));
        Assert.Equal(s.Lines.Values.Select(l => l.ToPort).Order(Comparer<PortRef?>.Create((a, b) => a!.Value.Number - b!.Value.Number)), t.Lines.Values.Select(l => l.ToPort).Order(Comparer<PortRef?>.Create((a, b) => a!.Value.Number - b!.Value.Number)));
        Assert.Equal(s.Rules.OrderBy(r => r.Key), t.Rules.OrderBy(r => r.Key));
        // Фотография исчезает вместе с последней ссылкой на модель.
        Assert.Empty(EquipmentEditor.SetModel(s, cameras[0], null).Attachments);
    }

    [Fact]
    public void Catalog_is_saved_apart_from_projects_and_survives_damage()
    {
        var dir = Path.Combine(_dir, "каталог");
        var c = new CatalogStore(dir);
        Assert.Null(c.Load());
        Assert.Equal(CatalogSeed.TestModels.Count, c.Models.Select(m => m.Id).Distinct().Count());
        Assert.All(c.Models, m => Assert.Equal(CatalogSeed.TestBrand, m.Brand));
        var own = EquipmentModel.Create(DeviceType.Camera, "Axis", "Своя", "паспорт", (Param.ResolutionX, 100), (Param.PowerType, "PoE"));
        c.Save([.. c.Models, own]);
        var again = new CatalogStore(dir);
        Assert.Null(again.Load());
        Assert.Equal(own.Specs.AsEnumerable(), again.Models.Single(m => m.Brand == "Axis").Specs.AsEnumerable());
        File.WriteAllText(Path.Combine(dir, "catalog.json"), "{");
        Assert.Contains("сохранён", again.Load());
        Assert.Single(Directory.GetFiles(dir, "*.bad-*"));
    }

    [Fact]
    public void Excel_reader_rejects_other_files() =>
        Assert.All(new byte[][] { [1, 2, 3], [0xD0, 0xCF, 0x11, 0xE0, 1], Encoding.UTF8.GetBytes("a;b") }, b => Assert.Throws<VisitFileException>(() => Xlsx.Read(b)));

    /// <summary>Подбор коммутатора и регистратора: порты, мощность и каналы; добавление — одна правка проекта.</summary>
    [Fact]
    public void Cabinet_equipment_is_chosen_by_ports_power_and_channels()
    {
        var s = Empty();
        Assert.Empty(CabinetAdvice.For(s, CatalogSeed.TestModels).Items);
        var model = CatalogSeed.TestModels.Single(m => m.Name == "Камера 4 Мп, 4 мм");
        for (int i = 0; i < 8; i++) (s, _) = Dev(s, DeviceType.Camera, 3 + i, 5, model);
        // Без шкафа ставить некуда.
        var none = CabinetAdvice.For(s, CatalogSeed.TestModels);
        Assert.Empty(none.Items);
        Assert.Contains("шкаф", Assert.Single(none.Notes));
        (s, var cabinet) = Dev(s, DeviceType.Cabinet, 1, 1);
        var advice = CabinetAdvice.For(s, CatalogSeed.TestModels);
        // 8 камер и регистратор — 9 портов: восьмипортового коммутатора мало.
        Assert.Equal(["Коммутатор 16 портов, PoE 230 Вт", "Регистратор 16 каналов"], advice.Items.Select(i => i.Model.Name));
        var editor = new ProjectEditor(s);
        editor.Execute("Оборудование шкафа", x => advice.Apply(x, advice.Items));
        var added = editor.State.Devices.Values.Where(d => d.Type is DeviceType.Switch or DeviceType.Recorder).ToList();
        Assert.Equal(2, added.Count);
        Assert.All(added, d => Assert.Equal(cabinet, d.CabinetId));
        Assert.Empty(CabinetAdvice.For(editor.State, CatalogSeed.TestModels).Items);
        // Можно взять только часть предложенного.
        Assert.Equal(DeviceType.Recorder, advice.Apply(s, advice.Items.Skip(1)).Devices.Values.Single(d => d.CabinetId == cabinet).Type);
        editor.Undo();
        Assert.Equal(VisitFile.Fingerprint(s), VisitFile.Fingerprint(editor.State));
    }
}
