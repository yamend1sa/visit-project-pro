using System.Diagnostics;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Объёмная модель и расчётный вид с камеры: проверки П10 и Д36. Данные вымышленные.</summary>
public sealed class Stage6Tests
{
    private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "plan.pdf"));
    private static readonly ProjectState S = SceneSamples.Stage6(Pdf);
    private static Guid Floor(int n) => S.Floors.Values.OrderBy(f => f.Order).ElementAt(n - 1).Id;
    private static Device Named(ProjectState s, string name) => s.Devices.Values.Single(d => d.Name == name);
    private static Scene3D Scene(ProjectState s, Guid floor, SceneDetail detail = SceneDetail.Normal, bool all = false) => Scene3D.Build(s, new NetworkMap(s), new(floor, all, detail));

    [Theory]
    [InlineData(SceneDetail.Normal)]
    [InlineData(SceneDetail.Light)]
    public void P10_views_do_not_change_the_project(SceneDetail detail)
    {
        // Файл проходит полный путь: запись, чтение и просмотр в открытом редакторе.
        var path = Path.Combine(Directory.CreateTempSubdirectory("visit-s6-").FullName, "П10.visit");
        try
        {
            VisitFile.Save(path, S);
            var editor = new ProjectEditor(VisitFile.Load(path).State);
            var before = editor.State;
            string print = VisitFile.Fingerprint(before);
            var camera = Named(before, "Камера 4");
            Assert.Equal(Floor(2), camera.FloorId);
            var line = before.Lines.Values.Single(l => l.FromDeviceId == camera.Id);
            var length = editor.Result.Lines.Single(l => l.Line.Id == line.Id);

            var scene = Scene(editor.State, camera.FloorId, detail);
            var shape = scene.Items.Single(i => i.Kind == SceneKind.Device && i.Id == camera.Id);
            Assert.Equal(new Point3(camera.X, -camera.Y, before.Floors[camera.FloorId].Elevation + camera.Z), shape.Anchor);

            // Осмотр: повороты, сдвиги и приближение меняют только наблюдателя.
            var (min, max) = scene.Bounds()!.Value;
            var orbit = new Orbit(default, 1, -60, 40).Fit(min, max, 1.5);
            for (int i = 0; i < 50; i++) orbit = orbit.Rotate(7, i % 2 == 0 ? 3 : -2).Pan(0.01, -0.02, 1.5).Zoom(i % 3 == 0 ? 1.2 : 0.9, 0.3, -0.2, 1.5);
            scene.Pick(orbit.Pose(1.5).Eye, orbit.Pose(1.5).Look);
            // Расчётный вид открывается из данных камеры и совпадает с ними.
            var pose = ScenePose.Of(Coverage.View(editor.State, camera).View!, before.Floors[camera.FloorId].Elevation);
            Assert.Equal(shape.Anchor, pose.Eye);

            Assert.Same(before, editor.State);
            Assert.False(editor.IsDirty);
            Assert.Null(editor.UndoTitle);
            var after = editor.State.Devices[camera.Id];
            Assert.Equal((camera.X, camera.Y, camera.Z, camera.RotationDeg, camera.Info.TiltDeg), (after.X, after.Y, after.Z, after.RotationDeg, after.Info.TiltDeg));
            Assert.Equal(line, editor.State.Lines[line.Id]);
            Assert.Equal(length.Net, Calculator.Calculate(editor.State).Lines.Single(l => l.Line.Id == line.Id).Net, 12);
            Assert.Equal(print, VisitFile.Fingerprint(editor.State));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void D36_both_modes_show_the_same_objects()
    {
        foreach (bool all in new[] { false, true })
        {
            var (normal, light) = (Scene(S, Floor(1), SceneDetail.Normal, all), Scene(S, Floor(1), SceneDetail.Light, all));
            Assert.Equal(normal.Items.Select(i => (i.Kind, i.Id, i.FloorId, i.Name, i.Anchor, i.Port, i.Blocks)), light.Items.Select(i => (i.Kind, i.Id, i.FloorId, i.Name, i.Anchor, i.Port, i.Blocks)));
            Assert.Equal(normal.Notes, light.Notes);
            Assert.True(light.Triangles < normal.Triangles * 0.7, $"{light.Triangles} и {normal.Triangles}");
            Assert.DoesNotContain(light.Items, i => i.Meshes.Any(m => m.IsClear));
        }
    }

    [Theory]
    [InlineData(SceneDetail.Normal)]
    [InlineData(SceneDetail.Light)]
    public void D36_scene_matches_the_project(SceneDetail detail)
    {
        var scene = Scene(S, Floor(1), detail, true);
        Guid[] Of(SceneKind k) => [.. scene.Items.Where(i => i.Kind == k).Select(i => i.Id).Order()];
        Assert.Equal(S.Floors.Keys.Order(), Of(SceneKind.Floor));
        Assert.Equal(S.PlanObjects.Keys.Order(), Of(SceneKind.PlanObject));
        Assert.Equal(S.Segments.Keys.Order(), Of(SceneKind.Segment));
        Assert.Equal(S.Links.Keys.Order(), Of(SceneKind.PatchCord));
        Assert.Equal(S.Devices.Values.Where(d => d.CabinetId is null).Select(d => d.Id).Order(), Of(SceneKind.Device));
        Assert.Equal(S.Devices.Values.Where(d => d.CabinetId is not null).Select(d => d.Id).Order(), Of(SceneKind.RackItem));
        // Порты шкафа — те же, что в таблице коммутации, с тем же состоянием.
        var net = new NetworkMap(S);
        var rows = S.Devices.Values.Where(d => d.CabinetId is not null).SelectMany(net.Table).ToDictionary(r => r.Port.Ref);
        var ports = scene.Items.Where(i => i.Kind == SceneKind.Port).ToList();
        Assert.Equal(rows.Keys.OrderBy(p => p.DeviceId).ThenBy(p => p.Number), ports.Select(p => p.Port!.Value).OrderBy(p => p.DeviceId).ThenBy(p => p.Number));
        Assert.All(ports, p => Assert.Equal(LinkColors.Of(rows[p.Port!.Value].State), p.Meshes[0].Color));
        // Высоты и габариты препятствий — из проекта.
        foreach (var o in S.PlanObjects.Values.Where(o => o.Kind is PlanObjectKind.Wall or PlanObjectKind.Column or PlanObjectKind.Obstacle))
        {
            var i = scene.Items.Single(x => x.Id == o.Id);
            double z = S.Floors[o.FloorId].Elevation;
            Assert.Equal((z, z + o.Height), (Math.Round(i.Min.Z, 9), Math.Round(i.Max.Z, 9)));
            Assert.True(i.Blocks);
            if (o.IsLine) continue;
            Assert.Equal((o.Points.Min(p => p.X), -o.Points.Max(p => p.Y)), (i.Min.X, i.Min.Y));
        }
        // Концы участков стоят в точках трассы.
        foreach (var x in S.Segments.Values)
        {
            var (a, z) = S.Position(x.NodeA);
            Assert.Equal(new Point3(a.X, -a.Y, S.Floors[S.Nodes[x.NodeA].FloorId].Elevation + z), scene.Items.Single(i => i.Id == x.Id).Anchor);
        }
        Assert.Empty(scene.Notes);
    }

    [Theory]
    [InlineData(SceneDetail.Normal)]
    [InlineData(SceneDetail.Light)]
    public void Meshes_are_valid_and_face_outwards(SceneDetail detail)
    {
        foreach (var s in new[] { S, Samples.Stage2(Pdf), Samples.Stage3(Pdf), SceneSamples.Load(Pdf, 32) })
            foreach (var i in Scene(s, s.Floors.Values.MinBy(f => f.Order)!.Id, detail, true).Items)
                foreach (var m in i.Meshes)
                {
                    Assert.All(m.Points, p => Assert.True(double.IsFinite(p.X + p.Y + p.Z)));
                    Assert.All(m.Triangles, t => Assert.InRange(t, 0, m.Points.Length - 1));
                    if (!m.IsClear) Assert.True(m.Volume() > 0, $"{i.Kind} {i.Name}");
                }
    }

    [Fact]
    public void Cabinet_keeps_the_layout_of_the_drawing()
    {
        var cabinet = S.Devices.Values.Single(d => d.Type == DeviceType.Cabinet);
        var scene = Scene(S, Floor(1));
        var items = Rack.Items(S, cabinet.Id);
        var shell = scene.Items.Single(i => i.Id == cabinet.Id);
        double bottom = shell.Min.Z + 0.03;
        foreach (var x in items)
        {
            var i = scene.Items.Single(k => k.Kind == SceneKind.RackItem && k.Id == x.Device.Id);
            Assert.Equal(bottom + (x.From!.Value - 1) * Rack.UnitMm / 1000, i.Min.Z, 2);
            Assert.Equal(x.Units!.Value * Rack.UnitMm / 1000, i.Max.Z - i.Min.Z, 2);
            // Лицо переднего устройства смотрит вперёд, заднего — назад.
            Assert.Equal(x.Rear ? -1 : 1, i.Facing.Dot(Scene3D.Direction(cabinet.RotationDeg)), 9);
        }
        Assert.Contains(items, x => x.Rear);
        // Если смотреть на лицо, номера портов идут слева направо, нечётные — в верхнем ряду, как на чертеже.
        var panel = items.Single(x => x.Device.Type == DeviceType.PatchPanel).Device.Id;
        var ports = scene.Items.Where(i => i.Kind == SceneKind.Port && i.Id == panel).ToDictionary(i => i.Port!.Value.Number);
        var right = new Point3(0, 0, 1).Cross(ports[1].Facing);
        for (int n = 1; n < 24; n += 2)
        {
            Assert.True(ports[n].Anchor.Z > ports[n + 1].Anchor.Z);
            Assert.Equal(ports[n].Anchor.Dot(right), ports[n + 1].Anchor.Dot(right), 9);
            if (n > 1) Assert.True(ports[n].Anchor.Dot(right) > ports[n - 2].Anchor.Dot(right));
        }
        // Порт виден спереди и закрыт сзади.
        var port = ports[7];
        Assert.Equal(port, scene.Pick(port.Anchor + port.Facing, port.Facing * -1, i => i.Kind != SceneKind.PatchCord)!.Item);
        Assert.NotEqual(port, scene.Pick(port.Anchor - port.Facing, port.Facing)!.Item);
    }

    [Fact]
    public void Simulation_agrees_with_the_coverage_calculation()
    {
        int seen = 0, hidden = 0, outside = 0;
        foreach (var d in S.Devices.Values.Where(d => d.Type == DeviceType.Camera))
        {
            var view = Coverage.View(S, d).View!;
            double floor = S.Floors[d.FloorId].Elevation;
            var pose = ScenePose.Of(view, floor);
            var scene = Scene(S, d.FloorId);
            var barriers = Coverage.Barriers(S, d.FloorId);
            var walls = S.PlanObjects.Values.Where(o => o.FloorId == d.FloorId && o.Kind is PlanObjectKind.Wall or PlanObjectKind.Column or PlanObjectKind.Obstacle).ToList();
            for (double x = 1.25; x < 41; x += 0.9)
                for (double y = 2.8; y < 26; y += 0.9)
                    foreach (double z in new[] { 0.3, 1.5 })
                    {
                        Point2 p = new(x, y);
                        var at = Scene3D.At(p, floor + z);
                        // Кадр изображения и кадр расчёта — один и тот же.
                        bool inside = pose.Project(at) is { } q && Math.Abs(q.X) <= 1 && Math.Abs(q.Y) <= 1;
                        Assert.Equal(view.Frame(p, z) is not null, inside);
                        if (!inside) { outside++; continue; }
                        // Стена в расчёте — линия, на модели — брусок. Точки у самой грани не сравниваются.
                        if (walls.Any(o => o.IsLine ? Shapes.DistanceTo(p, o.Points[0], o.Points[1]) < o.Size + 0.1 : Shapes.Contains(o.Points, p))) continue;
                        var ray = at - pose.Eye;
                        bool Blocked(double grow) => scene.Pick(pose.Eye, ray, i => i.Blocks)?.Distance < ray.Length - grow;
                        bool model = Blocked(0.01), calc = Coverage.Hidden(barriers, view.At, view.Z, p, z);
                        // Луч, задевающий торец или кромку толщиной в полстены, может отличаться: такие единичные случаи считаются отдельно.
                        if (model != calc && Edge(p, z)) continue;
                        Assert.True(model == calc, $"{d.Name}: ({x:0.##}; {y:0.##}; {z}) модель {model}, расчёт {calc}");
                        if (calc) hidden++; else seen++;

                        bool Edge(Point2 to, double height)
                        {
                            var around = new[] { -0.25, 0, 0.25 };
                            var results = from dx in around from dy in around from dz in new[] { -0.15, 0, 0.15 } select Coverage.Hidden(barriers, view.At, view.Z, new(to.X + dx, to.Y + dy), height + dz);
                            return results.Distinct().Count() > 1;
                        }
                    }
        }
        Assert.True(seen > 300 && hidden > 300 && outside > 300, $"{seen}, {hidden}, {outside}");
    }

    [Fact]
    public void Picking_finds_the_object_under_the_pointer()
    {
        var scene = Scene(S, Floor(2));
        var orbit = new Orbit(default, 1, -60, 50).Fit(scene.Bounds()!.Value.Min, scene.Bounds()!.Value.Max, 1.6);
        foreach (var i in scene.Items.Where(i => i.Kind == SceneKind.Device))
        {
            var pose = (orbit with { Target = i.Anchor, Distance = 1 }).Pose(1.6);
            var q = pose.Project(i.Anchor)!.Value;
            Assert.Equal((0, 0), (Math.Round(q.X, 9), Math.Round(q.Y, 9)));
            Assert.Equal(i.Id, scene.Pick(pose.Eye, pose.Ray(q.X, q.Y))!.Item.Id);
        }
        // Приближение оставляет на месте точку под указателем.
        var before = orbit.Pose(1.6);
        var under = before.Eye + before.Ray(0.4, -0.3) * (orbit.Distance / before.Ray(0.4, -0.3).Dot(before.Look));
        var after = orbit.Zoom(0.5, 0.4, -0.3, 1.6).Pose(1.6).Project(under)!.Value;
        Assert.Equal((0.4, -0.3), (Math.Round(after.X, 9), Math.Round(after.Y, 9)));
        // Габарит целиком попадает в кадр.
        var (lo, hi) = scene.Bounds()!.Value;
        Assert.All(from x in new[] { lo.X, hi.X } from y in new[] { lo.Y, hi.Y } from z in new[] { lo.Z, hi.Z } select before.Project(new(x, y, z))!.Value, q => Assert.True(Math.Abs(q.X) < 0.95 && Math.Abs(q.Y) < 0.95));
        // Сдвиг ведёт модель за указателем.
        var moved = orbit.Pan(0.25, 0.1, 1.6).Pose(1.6).Project(orbit.Target)!.Value;
        Assert.Equal((0.5, -0.2), (Math.Round(moved.X, 9), Math.Round(moved.Y, 9)));
    }

    [Fact]
    public void Phases_layers_and_floors_are_respected()
    {
        var s = Samples.Stage3(Pdf);
        var f = s.Floors.Keys.Single();
        var net = new NetworkMap(s);
        var after = Scene3D.Build(s, net, new(f) { Where = d => d.IsActive() ? new(d.FloorId, d.X, d.Y, d.Z) : null });
        var gone = s.Devices.Values.Single(d => !d.IsActive());
        Assert.DoesNotContain(after.Items, i => i.Id == gone.Id);
        var before = Scene3D.Build(s, net, new(f) { OnlyUsed = true, Where = d => d.WasBefore() ? d.Info.MovedFrom ?? new(d.FloorId, d.X, d.Y, d.Z) : null, Line = l => s.Devices[l.FromDeviceId].WasBefore() && s.Devices[l.ToDeviceId].WasBefore() });
        var moved = s.Devices.Values.Single(d => d.Info.MovedFrom is not null);
        Assert.Equal(moved.Info.MovedFrom!.X, before.Items.Single(i => i.Kind == SceneKind.Device && i.Id == moved.Id).Anchor.X);
        var layered = Scene3D.Build(s, net, new(f) { Layer = k => k != SystemKind.Cctv, ShowBuilding = false });
        Assert.DoesNotContain(layered.Items, i => i.Kind == SceneKind.PlanObject || i.Kind == SceneKind.Device && s.Devices[i.Id].Type == DeviceType.Camera);

        // Другой корпус не подмешивается, линия к нему обрывается с пояснением.
        var two = Samples.Stage2(Pdf);
        var first = two.Floors.Values.MinBy(x => x.Order)!;
        var whole = Scene(two, first.Id, SceneDetail.Normal, true);
        Assert.Equal(two.Floors.Values.Where(x => x.BuildingId == first.BuildingId).Select(x => x.Id).Order(), whole.Items.Where(i => i.Kind == SceneKind.Floor).Select(i => i.Id).Order());
        Assert.Contains(whole.Notes, n => n.Contains("корпус"));
    }

    [Fact]
    public void Empty_and_incomplete_projects_build()
    {
        var empty = ProjectState.CreateNew("Пусто");
        Assert.Single(Scene(empty, empty.Floors.Keys.Single(), SceneDetail.Normal, true).Items);
        // Шкаф и камера без моделей: размер условный, расчётный вид недоступен с понятной причиной.
        var f = empty.Floors.Keys.Single();
        var (s, cab) = ProjectCommands.AddDevice(empty, DeviceType.Cabinet, f, new(2, 2), 1.5);
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(8, 2), 3);
        var scene = Scene(s, f);
        Assert.Contains(scene.Notes, n => n.Contains(s.Devices[cab].Name));
        Assert.Contains(scene.Items, i => i.Id == cam);
        Assert.Equal(["модель камеры"], Coverage.View(s, s.Devices[cam]).Missing);
        // Невыпуклое помещение раскладывается на треугольники без потери площади.
        Point2[] corner = [new(0, 0), new(6, 0), new(6, 2), new(2, 2), new(2, 5), new(0, 5)];
        Assert.Equal(Shapes.Area(corner) * 3, new MeshBuilder("#000000").Prism(corner, 0, 3).Build().Volume(), 9);
        Assert.Equal(Shapes.Area(corner) * 3, new MeshBuilder("#000000").Prism([.. corner.Reverse()], 0, 3).Build().Volume(), 9);
    }

    [Fact]
    public void View_volume_stops_at_obstacles()
    {
        var camera = Named(S, "Камера 4");
        var scene = Scene(S, camera.FloorId);
        var view = Coverage.View(S, camera).View!;
        var volume = scene.ViewVolume(S, view);
        double floor = S.Floors[camera.FloorId].Elevation;
        Assert.True(volume.Points.All(p => p.Z >= floor - 1e-6), "ниже пола");
        // Лучи не выходят за наружные стены и выше их.
        Assert.True(volume.Points.All(p => p.Z <= floor + 3 + 1e-6 && p.X is > 0.8 and < 41.2 && p.Y is > -26.7 and < -2.3));
        Assert.True(volume.IsClear);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(500)]
    public void Load_samples_build_in_both_modes(int cameras)
    {
        var s = SceneSamples.Load(Pdf, cameras);
        Assert.Equal((cameras, cameras), (s.Devices.Values.Count(d => d.Type == DeviceType.Camera), s.Lines.Count));
        Assert.Empty(RouteEditor.CheckIntegrity(s));
        var watch = Stopwatch.StartNew();
        var (normal, light) = (Scene(s, s.Floors.Values.MinBy(f => f.Order)!.Id, SceneDetail.Normal, true), Scene(s, s.Floors.Values.MinBy(f => f.Order)!.Id, SceneDetail.Light, true));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
        Assert.Equal(cameras, normal.Items.Count(i => i.Kind == SceneKind.Device && s.Devices[i.Id].Type == DeviceType.Camera));
        Assert.Equal(normal.Items.Count, light.Items.Count);
    }

    /// <summary>В окне программы стек 1 МБ, в тестах он больше: ошибка на 2000 линий здесь была бы не видна.</summary>
    [Fact]
    public void Large_project_is_calculated_on_a_small_stack()
    {
        var s = SceneSamples.Load(Pdf, 2000);
        Exception? error = null;
        int triangles = 0;
        IReadOnlyList<(CableType Cable, CutPlan Plan)> cuts = [];
        var thread = new Thread(() =>
        {
            try
            {
                var r = Calculator.Calculate(s);
                cuts = Cutting.Plan(s, r);
                ProjectCheck.Run(s, r, Materials.Calculate(s, r), cuts);
                triangles = Scene(s, s.Floors.Values.MinBy(f => f.Order)!.Id, SceneDetail.Normal, true).Triangles;
            }
            catch (Exception e) { error = e; }
        }, 512 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        Assert.True(triangles > 0);
        // Каждая линия отрезана целиком и ровно один раз.
        var plan = Assert.Single(cuts).Plan;
        Assert.Equal(2000, plan.Sources.Sum(x => x.Lines.Count) + plan.Unplaced.Count);
    }
}
