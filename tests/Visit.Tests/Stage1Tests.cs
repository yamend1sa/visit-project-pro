using System.IO.Compression;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using static Visit.Core.RouteTarget;

namespace Visit.Tests;

/// <summary>Проверки этапа 1 по ТЗ 1.1. Имя теста начинается с кода проверки.</summary>
public sealed class Stage1Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s1-").FullName;
    private string File1 => Path.Combine(_dir, "П15.visit");
    public void Dispose() => Directory.Delete(_dir, true);

    private const double Eps = 1e-9;
    private static double[] R(IEnumerable<double> v) => [.. v.Select(x => Math.Round(x, 6))];
    private static double[] Net(ProjectResult r) => R(r.Lines.Select(l => l.Net));
    private static double[] Total(ProjectResult r) => R(r.Lines.Select(l => l.Total));
    private static void Valid(ProjectState s) => Assert.Empty(RouteEditor.CheckIntegrity(s));

    /// <summary>Геометрия из ТЗ: шкаф (0, 25, 0), развилка (20, 25, 0), камеры (20, 32, 3) и (20, 8, 3).</summary>
    private static ProjectState P15()
    {
        var s = Tool.Samples.Blank("П15", RouteTests.Pdf, page: 1);
        s = PlanGeometry.Rotate(s, s.Plans.Keys.Single(), 90);
        var floor = s.Floors.Keys.Single();
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, new(0, 25), 0);
        (s, var k1) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(20, 32), 3);
        (s, var k2) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(20, 8), 3);
        s = RouteEditor.AddTray(s, floor, [new AtDevice(cab), new Free(new(20, 25), 0)], 0);
        var fork = s.Nodes.Values.Single(n => n.DeviceId is null).Id;
        var utp = s.CableTypes.Values.MinBy(c => c.Order)!.Id;
        foreach (var k in new[] { k1, k2 })
            s = RouteEditor.AddLine(s, floor, [new AtDevice(k), new AtNode(fork), new AtDevice(cab)], utp, 0).State;
        Valid(s);
        return s;
    }

    private static Device Dev(ProjectState s, string name) => s.Devices.Values.Single(d => d.Name == name);
    private static RouteSegment Tray(ProjectState s) => s.Segments.Values.Single(x => x.Kind == SegmentKind.Tray);
    private static RouteSegment Branch(ProjectState s, double length) =>
        s.Segments.Values.Single(x => x.Kind == SegmentKind.Cable && Math.Abs(Calculator.PlanLength(s, x) - length) < 1e-6);

    [Fact]
    public void P15_edit_undo_redo_save_reopen()
    {
        var e = new ProjectEditor(P15());
        Assert.Equal([30, 40], Net(e.Result));
        Assert.Equal([37, 48], Total(e.Result));
        Assert.Equal(85, e.Result.Total, Eps);

        e.Execute("Ветвь", s => RouteEditor.MoveDevice(s, Dev(s, "Камера 2").Id, new(20, 3)));
        Assert.Equal([30, 45], Net(e.Result));
        Assert.Equal([37, 53.5], Total(e.Result));
        Assert.Equal(20, e.Result.TrayLength, Eps);
        e.Undo();
        Assert.Equal(85, e.Result.Total, Eps);
        e.Redo();
        Assert.Equal(90.5, e.Result.Total, Eps);

        VisitFile.Save(File1, e.State);
        var s = VisitFile.Load(File1).State;
        Assert.Equal(VisitFile.Canonical(e.State), VisitFile.Canonical(s));
        Assert.Equal(90.5, Calculator.Calculate(s).Total, Eps);
        var plan = s.Plans.Values.Single();
        Assert.Equal((1, 90d, 40d), (plan.PageIndex, plan.RotationDeg, plan.Calibration!.LengthMeters));
    }

    [Fact]
    public void P01_tray_report_has_one_row_with_thirty_cables()
    {
        var r = Calculator.Calculate(Tool.Samples.Scenario1(RouteTests.Pdf));
        var tray = Assert.Single(r.Trays);
        Assert.Equal(20, tray.Length, 6);
        Assert.Equal(30, tray.Cables.Count);
        Assert.Equal(600, r.Net, 6);
    }

    [Fact]
    public void D01_scale_and_wrong_input()
    {
        var s = ProjectState.CreateNew("Д01");
        s = ProjectCommands.SetPlan(s, s.Floors.Keys.Single(), new Attachment(Guid.NewGuid(), "a.png", "x"), PlanKind.Image, 0, 1000, 800);
        var id = s.Plans.Keys.Single();
        Assert.False(s.Plans[id].ScaleConfirmed);
        s = PlanGeometry.Calibrate(s, id, new(100, 100), new(400, 500), 10); // 3-4-5: 500 пикселей
        double Measure(ProjectState p) => p.Plans[id].ToWorld(new(10, 20)).DistanceTo(p.Plans[id].ToWorld(new(210, 20)));
        Assert.Equal(4, Measure(s), Eps);
        Assert.Equal(4, Measure(PlanGeometry.Rotate(s, id, 90)), Eps);
        foreach (var bad in new[] { 0, -5, double.NaN }) Assert.Throws<DomainException>(() => PlanGeometry.Calibrate(s, id, new(0, 0), new(9, 0), bad));
        Assert.Contains("совпадают", Assert.Throws<DomainException>(() => PlanGeometry.Calibrate(s, id, new(5, 5), new(5, 5), 10)).Message);
        Assert.Equal(4, Measure(s), Eps);
    }

    [Fact]
    public void D16_tolerance_boundary_on_one_plan_only()
    {
        // Два этажа с одинаковыми планами; масштаб 1 ед. = 0,01 м задан по 1000 ед. = 10 м.
        var s = P15();
        var other = s.Plans.Values.Single();
        (s, var floor) = ProjectCommands.AddFloor(s, "Этаж 2", 3);
        s = ProjectCommands.SetPlan(s, floor, s.Attachments.Values.Single(), PlanKind.Pdf, 0, 2000, 1000);
        var id = s.PlanOf(floor)!.Id;
        Assert.Contains("масштаб", Assert.Throws<DomainException>(() => PlanGeometry.AddCheck(s, id, new(0, 0), new(1010, 0), 10)).Message);
        s = PlanGeometry.Calibrate(s, id, new(0, 0), new(1000, 0), 10);
        var utp = s.CableTypes.Values.MinBy(c => c.Order)!.Id;
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(0, 5), 0);
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, new(8, 5), 0);
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 0).State;

        var e = new ProjectEditor(s);
        foreach (var bad in new[] { 0, -1, double.NaN }) Assert.Throws<DomainException>(() => PlanGeometry.AddCheck(s, id, new(0, 0), new(9, 0), bad));
        e.Execute("10,10 м", x => PlanGeometry.AddCheck(x, id, new(0, 0), new(1010, 0), 10).State);
        Assert.Equal(1, e.State.Plans[id].Deviation(e.State.Plans[id].Checks[0]), 9);
        Assert.True(e.State.Plans[id].ScaleConfirmed);
        Assert.False(e.Result.Preliminary);

        e.Execute("10,11 м", x => PlanGeometry.AddCheck(x, id, new(0, 100), new(1011, 100), 10).State);
        Assert.Equal(1.1, e.State.Plans[id].Deviation(e.State.Plans[id].Checks[1]), 9);
        Assert.False(e.State.Plans[id].ScaleConfirmed);
        Assert.Equal([false, false, true], e.Result.Lines.Select(l => l.Preliminary));
        Assert.Equal(other, e.State.Plans[other.Id]);

        // Проверка переживает поворот и запись; уточнение размера снимает предварительный статус.
        var before = VisitFile.Canonical(e.State);
        VisitFile.Save(File1, e.State);
        Assert.Equal(before, VisitFile.Canonical(VisitFile.Load(File1).State));
        Assert.Equal(1.1, PlanGeometry.Rotate(e.State, id, 90).Plans[id].Deviation(e.State.Plans[id].Checks[1]), 9);
        e.Execute("Уточнение", x => PlanGeometry.SetCheckLength(x, id, x.Plans[id].Checks[1].Id, 10.1));
        Assert.False(e.Result.Preliminary);
        e.Undo();

        // Замена калибровки и её отмена.
        double net = e.Result.Net;
        e.Execute("Калибровка", x => PlanGeometry.Calibrate(x, id, new(0, 0), new(1000, 0), 9.9), movesPins: true);
        Assert.True(e.State.Plans[id].ScaleConfirmed);
        Assert.NotEqual(net, e.Result.Net, 3);
        Assert.Equal(other, e.State.Plans[other.Id]);
        e.Undo();
        Assert.Equal(before, VisitFile.Canonical(e.State));
        Assert.Equal(net, e.Result.Net, Eps);
    }

    [Fact]
    public void D42_format_1_opens_and_is_kept_before_upgrade()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "format-1.visit"), File1);
        var old = File.ReadAllBytes(File1);
        string backups = Path.Combine(_dir, "backups");
        var s = VisitFile.Load(File1).State;
        Assert.Equal(85, Calculator.Calculate(s).Total, 6);
        Assert.Equal(old, File.ReadAllBytes(File1)); // открытие файл не меняет

        // Пока копию создать нельзя, файл прежней версии не обновляется.
        File.WriteAllText(backups, "");
        Assert.Throws<VisitFileException>(() => VisitFile.Save(File1, s, backups));
        Assert.Equal(old, File.ReadAllBytes(File1));
        File.Delete(backups);

        for (int i = 0; i < 12; i++) VisitFile.Save(File1, s, backups);
        string dir = Path.Combine(backups, s.Id.ToString("D"));
        Assert.Equal(old, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(dir, "BeforeUpgrade")))));
        Assert.Equal(10, Directory.GetFiles(dir, "*.visit").Length);
        Assert.Equal(85, Calculator.Calculate(VisitFile.Load(File1).State).Total, 6);
    }

    [Fact]
    public void D02_slope_and_end_rule()
    {
        var s = ProjectState.CreateNew("Д02");
        var floor = s.Floors.Keys.Single();
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(0, 0), 3);
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, new(50, 0), 3);
        (s, var sw) = ProjectCommands.AddDevice(s, DeviceType.Switch, floor, new(50, 0), 3);
        var utp = s.CableTypes.Values.MinBy(c => c.Order)!.Id;
        s = s with { Devices = s.Devices.SetItem(sw, s.Devices[sw] with { CabinetId = cab, SwitchRule = SwitchSlackRule.AsSwitch }) };
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(sw)], utp, 3).State;
        Assert.Equal(58, Calculator.Calculate(s).Total, Eps);
        s = s with { Devices = s.Devices.SetItem(sw, s.Devices[sw] with { SwitchRule = SwitchSlackRule.AsCabinet }) };
        Assert.Equal(59, Calculator.Calculate(s).Total, Eps);

        // Проекция 4 м и подъём 3 м: наклон — 5 м, ломаная — 7 м.
        var t = ProjectState.CreateNew("Наклон");
        floor = t.Floors.Keys.Single();
        (t, cam) = ProjectCommands.AddDevice(t, DeviceType.Camera, floor, new(0, 0), 0);
        (t, cab) = ProjectCommands.AddDevice(t, DeviceType.Cabinet, floor, new(4, 0), 3);
        utp = t.CableTypes.Values.MinBy(c => c.Order)!.Id;
        var broken = RouteEditor.AddLine(t, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 0).State;
        Assert.Equal(7, Calculator.Calculate(broken).Net, Eps);
        var level = RouteEditor.AddLine(t with { Devices = t.Devices.SetItem(cab, t.Devices[cab] with { Z = 0 }) }, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 0).State;
        var slope = level with { Devices = t.Devices };
        Assert.Equal(5, Calculator.Calculate(slope).Net, Eps);
    }

    [Fact]
    public void D03_common_segment_changes_all_lines_and_reports_values()
    {
        var e = new ProjectEditor(P15());
        e.Execute("Общий участок", s => RouteEditor.SetSegmentPlanLength(s, Tray(s).Id, 22));
        Valid(e.State);
        Assert.Equal([32, 42], Net(e.Result));
        Assert.Equal([39.2, 50.2], Total(e.Result));
        Assert.Equal(89.4, e.Result.Total, Eps);
        Assert.Equal(22, e.Result.TrayLength, Eps);
        Assert.Equal(["Л1, чистая длина", "Л1, с запасом", "Л2, чистая длина", "Л2, с запасом", "Лотки, всего", "Кабель, чистая длина", "Кабель, с запасом"], e.LastValues.Select(v => v.Name));
        Assert.Equal((85d, 89.4), (Math.Round(e.LastValues[^1].Before!.Value, 6), Math.Round(e.LastValues[^1].After!.Value, 6)));
        e.Undo();
        Assert.Equal(20, e.Result.TrayLength, Eps);
        Assert.Equal(85, e.Result.Total, Eps);
    }

    [Fact]
    public void D04_import_can_be_undone()
    {
        var e = new ProjectEditor(P15());
        var before = VisitFile.Canonical(e.State);
        var other = new Attachment(Guid.NewGuid(), "другой.png", "y") { Data = [1] };
        e.Execute("План", s => ProjectCommands.SetPlan(s, s.Floors.Keys.Single(), other, PlanKind.Image, 0, 100, 100));
        Assert.False(e.State.Plans.Values.Single().ScaleConfirmed);
        e.Undo();
        Assert.Equal(before, VisitFile.Canonical(e.State));
        Assert.NotNull(e.State.Attachments.Values.Single().Data);
    }

    [Fact]
    public void D05_missing_attachment_is_named()
    {
        VisitFile.Save(File1, P15());
        using (var zip = ZipFile.Open(File1, ZipArchiveMode.Update)) zip.Entries.Single(x => x.FullName.StartsWith("attachments/")).Delete();
        var (s, warnings) = VisitFile.Load(File1);
        Assert.Contains("plan.pdf", Assert.Single(warnings));
        Assert.Equal(85, Calculator.Calculate(s).Total, Eps);
    }

    [Fact]
    public void D05_newer_format_is_not_overwritten()
    {
        using (var zip = ZipFile.Open(File1, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            w.Write("""{"Format":"VISIT Project","FormatVersion":99,"DatabaseSha256":""}""");
        var bytes = File.ReadAllBytes(File1);
        Assert.Contains("более новой", Assert.Throws<VisitFileException>(() => VisitFile.Save(File1, P15())).Message);
        Assert.Equal(bytes, File.ReadAllBytes(File1));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void D05_failure_just_before_replacing_keeps_previous_file()
    {
        var s = P15();
        VisitFile.Save(File1, s);
        var bytes = File.ReadAllBytes(File1);
        // Временный файл уже записан и проверен; замена отменяется последней проверкой.
        Assert.Throws<VisitFileConflictException>(() => VisitFile.Save(File1, s with { Name = "Новое" }, null, expectedStamp: "другой"));
        Assert.Equal(bytes, File.ReadAllBytes(File1));
        Assert.Single(Directory.GetFiles(_dir));
        Assert.Equal(85, Calculator.Calculate(VisitFile.Load(File1).State).Total, Eps);
    }

    [Fact]
    public void D05_abandoned_temporary_files_are_removed_later()
    {
        string Temp(string name) => Path.Combine(_dir, $".{name}.{Guid.NewGuid():N}.tmp");
        string stale = Temp("П15.visit"), fresh = Temp("П15.visit"), foreign = Temp("Другой.visit"), user = Path.Combine(_dir, ".П15.visit.мой.tmp");
        foreach (var f in new[] { stale, fresh, foreign, user }) File.WriteAllText(f, "");
        foreach (var f in new[] { stale, foreign, user }) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-2));
        VisitFile.Save(File1, P15());
        Assert.Equal([false, true, true, true], new[] { stale, fresh, foreign, user }.Select(File.Exists));
    }

    [Fact]
    public void D06_two_editors_do_not_overwrite_each_other()
    {
        var s = P15();
        VisitFile.Save(File1, s);
        string stamp = VisitFile.Stamp(File1);
        using (var first = ProjectLock.Acquire(File1))
        {
            Assert.False(first.IsReadOnly);
            using var second = ProjectLock.Acquire(File1);
            Assert.True(second.IsReadOnly);
        }
        using (var third = ProjectLock.Acquire(File1)) Assert.False(third.IsReadOnly);

        VisitFile.Save(File1, s with { Name = "Чужая правка" }, null, stamp);
        Assert.Throws<VisitFileConflictException>(() => VisitFile.Save(File1, s with { Name = "Моя правка" }, null, stamp));
        Assert.Equal("Чужая правка", VisitFile.Load(File1).State.Name);
    }

    [Fact]
    public void D07_pinned_segment_conflict_is_reported_before_change()
    {
        var e = new ProjectEditor(P15());
        e.Execute("Закрепить", s => RouteEditor.SetPinned(s, Branch(s, 17).Id, true));
        var pinned = e.State;
        var cam = Dev(e.State, "Камера 2");
        var x = Assert.Throws<PinConflictException>(() => e.Execute("Сдвиг", s => RouteEditor.MoveDevice(s, cam.Id, new(25, 8))));
        Assert.Equal(17, Calculator.SegmentLength(pinned, Assert.Single(x.Segments)), 6);
        Assert.Same(pinned, e.State);

        // Исправление с сохранением участка: 20 + 17 + новое ответвление 5 + подъём 3.
        e.Execute("Сдвиг с ответвлением", s => RouteEditor.MoveDeviceKeepingRoute(s, cam.Id, new(25, 8), 0));
        Valid(e.State);
        Assert.Equal([30, 45], Net(e.Result));
        Assert.Equal([20, 17, 5], R(e.State.Lines.Values.Single(l => l.Name == "Л2").Path.Reverse().Select(p => Calculator.PlanLength(e.State, e.State.Segments[p.SegmentId])).Where(l => l > 0)));
        e.Undo();
        Assert.Same(pinned, e.State);
        Assert.Equal(85, e.Result.Total, Eps);
    }

    [Fact]
    public void D07_agreed_unpinning_is_one_undoable_edit()
    {
        var e = new ProjectEditor(P15());
        e.Execute("Закрепить", s => RouteEditor.SetPinned(s, Branch(s, 17).Id, true));
        var pinned = e.State;
        ProjectState Move(ProjectState s) => RouteEditor.MoveDevice(s, Dev(s, "Камера 2").Id, new(20, 3));
        var conflict = Assert.Throws<PinConflictException>(() => e.Execute("Сдвиг", Move));
        e.ExecuteUnpinning("Сдвиг", Move, conflict);
        Assert.Equal(90.5, e.Result.Total, Eps);
        Assert.DoesNotContain(e.State.Segments.Values, x => x.Pinned);
        e.Undo();
        Assert.Same(pinned, e.State);
    }

    [Fact]
    public void D07_deleting_used_branch_leaves_neighbour_and_undoes_at_once()
    {
        var e = new ProjectEditor(P15());
        var before = VisitFile.Canonical(e.State);
        e.Execute("Удаление ветви", s => RouteEditor.DeleteSegmentWithLines(s, Branch(s, 17).Id));
        Valid(e.State);
        Assert.Equal([30], Net(e.Result));
        Assert.Equal(20, e.Result.TrayLength, Eps);
        e.Undo();
        Assert.Equal(before, VisitFile.Canonical(e.State));
    }

    [Fact]
    public void Pinned_segment_can_be_joined_but_not_deleted_or_raised()
    {
        var e = new ProjectEditor(P15());
        e.Execute("Закрепить", s => RouteEditor.SetPinned(s, Tray(s).Id, true));
        var floor = e.State.Floors.Keys.Single();
        e.Execute("Подключение к середине", s =>
        {
            (s, var k3) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(10, 30), 0);
            return RouteEditor.AddLine(s, floor, [new AtDevice(k3), new OnSegment(Tray(s).Id, new(10, 25)), new AtDevice(Dev(s, "Шкаф 1").Id)], s.CableTypes.Keys.First(), 0).State;
        });
        Assert.Equal(20, e.Result.TrayLength, Eps);
        Assert.Equal(2, e.State.Segments.Values.Count(x => x.Pinned));
        Assert.Throws<PinConflictException>(() => e.Execute("Высота", s => RouteEditor.SetSegmentHeight(s, s.Segments.Values.First(x => x.Pinned).Id, 2)));
        // Калибровка и поворот меняют координаты всего плана сразу.
        e.Execute("Поворот", s => PlanGeometry.Rotate(s, s.Plans.Keys.Single(), 90), movesPins: true);
        Assert.Equal(20, e.Result.TrayLength, Eps);
        // Удаление линии не удаляет закреплённую трассу.
        e.Execute("Удаление камеры", s => RouteEditor.DeleteDevice(s, Dev(s, "Камера 1").Id));
        Valid(e.State);
    }

    [Fact]
    public void Moving_device_with_riser_does_not_leave_cable_loop()
    {
        var s = P15();
        s = RouteEditor.SetPinned(s, Branch(s, 7).Id, true);
        s = RouteEditor.MoveDeviceKeepingRoute(s, Dev(s, "Камера 1").Id, new(26, 40), 0);
        Valid(s);
        Assert.Equal(20 + 7 + 10 + 3, Calculator.Calculate(s).Lines[0].Net, 6);
        Assert.Equal(s.Segments.Count, s.Lines.Values.SelectMany(l => l.Path).Select(p => p.SegmentId).Distinct().Count());
        // Шкаф — общий конец двух линий.
        s = RouteEditor.SetPinned(s, Tray(s).Id, true);
        s = RouteEditor.MoveDeviceKeepingRoute(s, Dev(s, "Шкаф 1").Id, new(-4, 25), 0);
        Valid(s);
        Assert.Equal([44, 44], Net(Calculator.Calculate(s)));
    }
}
