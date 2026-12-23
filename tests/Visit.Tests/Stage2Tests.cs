using System.Collections.Immutable;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using static Visit.Core.RouteTarget;

namespace Visit.Tests;

/// <summary>Проверки этапа 2 по ТЗ 1.1. Цены и сечения здесь тестовые.</summary>
public sealed class Stage2Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s2-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const double Eps = 1e-6;
    private static readonly SlackSettings NoSlack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0);
    private static void Valid(ProjectState s) => Assert.Empty(RouteEditor.CheckIntegrity(s));
    private static Guid Floor(ProjectState s) => s.Floors.Values.MinBy(f => f.Order)!.Id;
    private static Guid Utp(ProjectState s) => s.CableTypes.Values.MinBy(c => c.Order)!.Id;
    private static (ProjectState, Guid) Dev(ProjectState s, DeviceType t, double x, double y, Guid? floor = null, double z = 0) =>
        ProjectCommands.AddDevice(s, t, floor ?? Floor(s), new(x, y), z);
    private static ProjectState Cable(ProjectState s, Func<CableType, CableType> f) => s with { CableTypes = s.CableTypes.SetItem(Utp(s), f(s.CableTypes[Utp(s)])) };
    private static ProjectState Empty() => ProjectState.CreateNew("Тест") with { Slack = NoSlack };
    private static ProjectState OnlyStock(ProjectState s, params CableStock[] stock) => s with { Stock = stock.ToImmutableDictionary(x => x.Id) };
    private static CableStock Reel(double length) => new(Guid.NewGuid(), true, null, length, null, "");
    private static CableStock Piece(double length) => new(Guid.NewGuid(), false, null, length, 1, "");
    private ProjectState Reopen(ProjectState s, string name = "файл.visit")
    {
        var path = Path.Combine(_dir, name);
        VisitFile.Save(path, s);
        return VisitFile.Load(path).State;
    }

    private static ProjectState P03()
    {
        var s = Empty();
        for (int i = 0; i < 3; i++)
        {
            (s, var a) = Dev(s, DeviceType.Socket, 0, i * 5);
            (s, var b) = Dev(s, DeviceType.Socket, 160, i * 5);
            s = RouteEditor.AddLine(s, Floor(s), [new AtDevice(a), new AtDevice(b)], Utp(s), 0).State;
        }
        return OnlyStock(s, Reel(305));
    }
    private static CutPlan Cut(ProjectState s) => Cutting.Plan(s, Calculator.Calculate(s)).Single().Plan;

    [Fact]
    public void P03_three_reels_of_305()
    {
        var p = Cut(P03());
        Assert.Equal(3, p.Sources.Count);
        Assert.Equal((915, 480, 435), (p.Bought, Math.Round(p.Used, 6), Math.Round(p.Remainder, 6)));
        Assert.All(p.Sources, x => Assert.Equal(145, x.Remainder));
        Assert.True(p.Proven);
        Assert.Empty(p.Unplaced);
    }

    [Fact]
    public void P09_own_piece_belongs_to_one_project()
    {
        ProjectState a = P03(), b = P03();
        var piece = Piece(170);
        a = Reopen(a with { Stock = a.Stock.Add(piece.Id, piece) }, "А.visit");
        b = Reopen(b, "Б.visit");
        CutPlan pa = Cut(a), pb = Cut(b);
        Assert.Equal([10, 145, 145], pa.Sources.Select(x => x.Remainder).Order());
        Assert.Equal((2, 610.0), (pa.Sources.Count(x => x.IsNew), pa.Bought));
        Assert.Equal((3, 0), (pb.Sources.Count(x => x.IsNew), pb.Sources.Count(x => !x.IsNew)));
    }

    [Fact]
    public void D12_cutting_limits()
    {
        var one = Cut(OnlyStock(P03(), Reel(500)));
        Assert.Equal(20, Assert.Single(one.Sources).Remainder);

        var none = Cutting.Plan([new("Л1", 160)], [new("Отрезок", 159.99, false, 0, 2)]);
        Assert.Empty(none.Sources);
        Assert.Equal("Л1", Assert.Single(none.Unplaced).Line.Name);

        var exact = Assert.Single(Cutting.Plan([new("Л1", 159.991)], [new("Отрезок", 160, false, 0, 1)]).Sources);
        Assert.Equal((160.0, 0.0), (exact.Lines[0].Length, exact.Remainder));
    }

    [Theory]
    [InlineData(SlackMode.Percent, 10, 2, 1, 11)]
    [InlineData(SlackMode.Fixed, 10, 2, 1, 12)]
    [InlineData(SlackMode.Individual, 5, 2, 1, 11.5)]
    [InlineData(SlackMode.Combined, 10, 2, 1, 13)]
    public void D12_slack_modes(SlackMode mode, double percent, double end, double extra, double expected)
    {
        var s = Empty();
        (s, var a) = Dev(s, DeviceType.Socket, 0, 0);
        (s, var b) = Dev(s, DeviceType.Socket, 10, 0);
        (s, var id) = RouteEditor.AddLine(s, Floor(s), [new AtDevice(a), new AtDevice(b)], Utp(s), 0);
        s = s with { Lines = s.Lines.SetItem(id, s.Lines[id] with { Mode = mode, Percent = percent, EndA = end, IndividualSlack = extra }) };
        Assert.Equal(expected, Calculator.Calculate(s).Total, Eps);
    }

    /// <summary>Сравнение с независимым полным перебором на случайных малых наборах.</summary>
    [Fact]
    public void Cutting_matches_brute_force()
    {
        var rnd = new Random(20260719);
        for (int n = 0; n < 200; n++)
        {
            double[] lines = [.. Enumerable.Range(0, rnd.Next(1, 7)).Select(_ => (double)rnd.Next(10, 101))];
            int[] reels = [100, 150];
            var plan = Cutting.Plan([.. lines.Select((l, i) => new CutLine($"Л{i}", l))], [.. reels.Select(r => new CutStock($"{r}", r, true, 0, null))]);
            Assert.Equal(lines.Sum(), plan.Used, Eps);
            Assert.All(plan.Sources, x => Assert.Equal(x.Length, x.Remainder + x.Lines.Sum(l => l.Length), Eps));
            Assert.Equal(Brute([.. lines], [], 0), plan.Bought, Eps);

            double Brute(List<double> rest, List<double> free, double bought)
            {
                if (rest.Count == 0) return bought;
                double need = rest[0], best = double.MaxValue;
                var next = rest.Skip(1).ToList();
                for (int i = 0; i < free.Count; i++) if (free[i] >= need) { var f = free.ToList(); f[i] -= need; best = Math.Min(best, Brute(next, f, bought)); }
                foreach (var r in reels) best = Math.Min(best, Brute(next, [.. free, r - need], bought + r));
                return best;
            }
        }
    }

    [Fact]
    public void Large_cutting_is_marked_as_not_proven_but_balanced()
    {
        var rnd = new Random(1);
        CutLine[] lines = [.. Enumerable.Range(0, 200).Select(i => new CutLine($"Л{i}", 10 + rnd.NextDouble() * 80))];
        var plan = Cutting.Plan(lines, [new("305", 305, true, 0, null), new("100", 100, true, 0, null)]);
        Assert.Equal(200, plan.Sources.Sum(x => x.Lines.Count));
        Assert.All(plan.Sources, x => Assert.True(x.Remainder >= 0));
        Assert.True(plan.Bought < lines.Sum(l => l.Length) * 1.1);
    }

    private static ProjectState WithPlan(ProjectState s, Guid floor, double w, double h) =>
        ProjectCommands.SetPlan(s, floor, new Attachment(Guid.NewGuid(), $"{w}.png", $"{w}x{h}", 1) { Data = [(byte)w] }, PlanKind.Image, 0, w, h);

    [Fact]
    public void D08_floors_keep_own_scale_and_room_has_area()
    {
        var s = Empty();
        Guid f1 = Floor(s);
        (s, var f2) = ProjectCommands.AddFloor(s, "Этаж 2", 3);
        s = WithPlan(WithPlan(s, f1, 200, 100), f2, 250, 100);
        s = PlanGeometry.Calibrate(s, s.PlanOf(f1)!.Id, new(0, 0), new(100, 0), 2);
        s = PlanGeometry.Calibrate(s, s.PlanOf(f2)!.Id, new(0, 0), new(100, 0), 5);
        (s, var room) = ProjectCommands.AddObject(s, PlanObjectKind.Room, f1, [new(0, 0), new(3, 4)]);
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, f1, [new(0, 0), new(3, 0)]);
        (s, var door) = ProjectCommands.AddObject(s, PlanObjectKind.Door, f1, [new(1, 0.1), new(1.9, 0.1)]);
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Stairs, f1, [new(4, 0), new(6, 3)]);
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Column, f1, [new(7, 0), new(7.4, 0.4)]);
        s = Reopen(s);
        double Hundred(Guid f) { var p = s.PlanOf(f)!; return PlanGeometry.ToWorld(p, new(0, 0)).DistanceTo(PlanGeometry.ToWorld(p, new(100, 0))); }
        Assert.Equal(2, Hundred(f1), Eps);
        Assert.Equal(5, Hundred(f2), Eps);
        Assert.Equal(12, s.PlanObjects[room].Area, Eps);
        Assert.Equal(0.9, s.PlanObjects[door].Length, Eps);
        Assert.Equal(0, s.PlanObjects[door].Points[0].Y, Eps);
        Assert.Equal(5, s.PlanObjects.Count);
        // Лист A3 (420 мм) масштаба 1:50: вся ширина — 21 м, независимый размер 210 мм — 10,5 м.
        s = PlanGeometry.SetDrawingScale(s, s.PlanOf(f1)!.Id, 50, 420);
        var plan = s.PlanOf(f1)!;
        Assert.Equal(10.5, PlanGeometry.ToWorld(plan, new(0, 0)).DistanceTo(PlanGeometry.ToWorld(plan, new(100, 0))), Eps);
        // Геометрия закреплена за точками плана, поэтому площадь изменилась вместе с масштабом.
        Assert.Equal(12 * Math.Pow(21 / 4.0, 2), s.PlanObjects[room].Area, 4);
    }

    [Fact]
    public void D08_perspective_is_corrected()
    {
        // Лист 400 × 300 снят под углом; независимая точка листа (100, 75) должна вернуться на своё место.
        Point2[] photo = [new(60, 40), new(520, 80), new(560, 420), new(20, 380)];
        var h = Shapes.Homography(400, 300, photo);
        for (int i = 0; i < 4; i++)
        {
            Point2[] sheet = [new(0, 0), new(400, 0), new(400, 300), new(0, 300)];
            Assert.True(Shapes.Apply(h, sheet[i]).DistanceTo(photo[i]) < 1e-9);
        }
        var source = new byte[600 * 460 * 4];
        var mark = Shapes.Apply(h, new(100, 75));
        for (int y = 0; y < 460; y++) for (int x = 0; x < 600; x++) if (new Point2(x + 0.5, y + 0.5).DistanceTo(mark) < 4) source[(y * 600 + x) * 4 + 1] = 255;
        var flat = Shapes.Rectify(source, 600, 460, h, 400, 300);
        double sx = 0, sy = 0, n = 0;
        for (int y = 0; y < 300; y++) for (int x = 0; x < 400; x++) { double v = flat[(y * 400 + x) * 4 + 1]; sx += v * (x + 0.5); sy += v * (y + 0.5); n += v; }
        Assert.Equal(100, sx / n, 0.5);
        Assert.Equal(75, sy / n, 0.5);
        Assert.Throws<DomainException>(() => Shapes.Homography(4, 3, [new(0, 0), new(1, 0), new(2, 0), new(3, 0)]));
    }

    private static byte[] Drawing(bool dwg, UnitsType units, double k)
    {
        var doc = new CadDocument(ACadVersion.AC1032);
        doc.Header.InsUnits = units;
        Layer walls = new("Стены"), notes = new("Подписи"), off = new("Скрытый") { IsOn = false };
        doc.Layers.Add(walls); doc.Layers.Add(notes); doc.Layers.Add(off);
        doc.Entities.Add(new Line { StartPoint = new XYZ(5 * k, 5 * k, 0), EndPoint = new XYZ(15 * k, 5 * k, 0), Layer = walls });
        doc.Entities.Add(new Line { StartPoint = new XYZ(5 * k, 5 * k, 0), EndPoint = new XYZ(5 * k, 11 * k, 0), Layer = walls });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(99 * k, 0, 0), Layer = off });
        doc.Entities.Add(new TextEntity { Value = "Серверная №1", Height = 0.3 * k, InsertPoint = new XYZ(6 * k, 8 * k, 0), Layer = notes });
        doc.Entities.Add(new Ray { StartPoint = new XYZ(0, 0, 0), Direction = new XYZ(1, 0, 0), Layer = walls });
        var block = new BlockRecord("Дверь");
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        doc.BlockRecords.Add(block);
        doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(10 * k, 7 * k, 0), XScale = 2 * k, YScale = 2 * k, ZScale = 2 * k, Rotation = Math.PI / 2, Layer = walls });
        using var ms = new MemoryStream();
        if (dwg) DwgWriter.Write(ms, doc, new DwgWriterConfiguration { CloseStream = false });
        else DxfWriter.Write(ms, doc, false, new DxfWriterConfiguration { CloseStream = false });
        return ms.ToArray();
    }

    [Theory]
    [InlineData(false, UnitsType.Millimeters, 1000)]
    [InlineData(true, UnitsType.Millimeters, 1000)]
    [InlineData(false, UnitsType.Meters, 1)]
    [InlineData(true, UnitsType.Meters, 1)]
    public void D09_cad_length_layers_text_and_losses(bool dwg, UnitsType units, double k)
    {
        var d = CadImport.Read(Drawing(dwg, units, k));
        Assert.Contains(d.Paths, p => p.Layer == "Стены" && Math.Abs(p.Points[0].DistanceTo(p.Points[1]) - 10) < Eps);
        Assert.Equal(10, d.Width, Eps);
        Assert.Equal(6, d.Height, Eps);
        // Блок повёрнут на 90° и увеличен вдвое: вертикальная линия 2 м на слое вставки.
        Assert.Contains(d.Paths, p => p.Layer == "Стены" && Math.Abs(p.Points[0].X - 5) < Eps && Math.Abs(p.Points[1].X - 5) < Eps && Math.Abs(p.Points[0].Y - p.Points[1].Y) - 2 is < Eps and > -Eps);
        var text = Assert.Single(d.Texts);
        Assert.Equal(("Подписи", "Серверная №1"), (text.Layer, text.Value));
        Assert.Equal(0.3, text.Height, Eps);
        Assert.Contains(d.Losses, l => l.What == "RAY" && l.Count == 1);
        Assert.Contains(d.Losses, l => l.What.Contains("Скрытый"));
    }

    [Fact]
    public void Csv_is_readable_by_excel_and_neutralizes_formulas()
    {
        var s = D11(11);
        var d = s.Devices.Values.First();
        s = s with { Devices = s.Devices.SetItem(d.Id, d with { Name = "=1+1;\"а\"" }) };
        var r = Calculator.Calculate(s);
        string csv = System.Text.Encoding.UTF8.GetString(Tables.ToCsv(Tables.Journal(s, r, new(s))));
        Assert.StartsWith("\uFEFFЛиния;Система;", csv);
        Assert.Contains("\"'=1+1;\"\"а\"\"\"", csv);
        Assert.Equal(12, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("не выбран", csv);
        Assert.Contains(";44;40;1100;", System.Text.Encoding.UTF8.GetString(Tables.ToCsv(Tables.Trays(r))));
        // Необязательная выгрузка чертежей для ручной проверки окна импорта.
        if (Environment.GetEnvironmentVariable("VISIT_CAD_DIR") is { } dir)
            foreach (bool dwg in new[] { false, true }) File.WriteAllBytes(Path.Combine(dir, dwg ? "plan.dwg" : "plan.dxf"), Drawing(dwg, UnitsType.Millimeters, 1000));
    }

    [Fact]
    public void D09_broken_drawing_is_reported()
    {
        Assert.Throws<VisitFileException>(() => CadImport.Read("это не чертёж"u8.ToArray()));
        Assert.Throws<VisitFileException>(() => CadImport.Read([.. "AC1032"u8, 1, 2, 3, 4]));
    }

    // ---------- Трассы ----------

    /// <summary>Прямой путь 10 м и обход 14 м (2 + 10 + 2) по существующему лотку.</summary>
    private static (ProjectState S, Guid A, Guid B, Guid Type) D10()
    {
        var s = Empty();
        var type = s.TrayTypes.Values.MinBy(t => t.Order)!;
        s = s with { TrayTypes = s.TrayTypes.SetItem(type.Id, type with { Price = 200 }) };
        s = Cable(s, c => c with { Price = 100 });
        (s, var a) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var b) = Dev(s, DeviceType.Cabinet, 10, 0);
        s = RouteEditor.AddTray(s, Floor(s), [new AtDevice(a), new Free(new(0, 2), 0), new Free(new(10, 2), 0), new AtDevice(b)], 0, type.Id);
        return (s, a, b, type.Id);
    }

    [Fact]
    public void D10_four_modes_on_test_prices()
    {
        var (s, a, b, type) = D10();
        var found = AutoRoute.Find(s, a, b, Utp(s), 0, type);
        Assert.Equal(4, found.Variants.Count);
        RouteVariant V(RouteMode m) => found.Variants.Single(v => v.Mode == m);
        Assert.Equal((10.0, 3000.0, 10.0), (V(RouteMode.Shortest).Length, V(RouteMode.Shortest).Cost, V(RouteMode.Shortest).NewLength));
        Assert.Equal((14.0, 1400.0, 0.0), (V(RouteMode.Cheapest).Length, V(RouteMode.Cheapest).Cost, V(RouteMode.Cheapest).NewLength));
        Assert.Equal(14, V(RouteMode.ExistingTrays).Length, Eps);
        Assert.Contains(V(RouteMode.Cheapest).Notes, n => n.Contains("Совпадает"));
        // Все проходы — по лотку; длина варианта совпадает с расчётом линии.
        var best = V(RouteMode.Cheapest);
        Assert.All(best.State.Lines[best.LineId].Path, p => Assert.Equal(SegmentKind.Tray, best.State.Segments[p.SegmentId].Kind));
        foreach (var v in found.Variants)
        {
            Valid(v.State);
            Assert.Equal(v.Length, Calculator.Calculate(v.State).Net, Eps);
        }
        // Лоток короче не стал и не удвоился.
        Assert.Equal(14, Calculator.Calculate(best.State).TrayLength, Eps);
        Assert.Equal(24, Calculator.Calculate(V(RouteMode.Shortest).State).TrayLength, Eps);
    }

    [Fact]
    public void D10_walls_mode_uses_right_angles()
    {
        var s = Empty();
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, Floor(s), [new(0, 0), new(12, 0)]);
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, Floor(s), [new(12, 0), new(12, 8)]);
        (s, var a) = Dev(s, DeviceType.Camera, 1, 1);
        (s, var b) = Dev(s, DeviceType.Cabinet, 11, 7);
        var v = AutoRoute.Find(s, a, b, Utp(s), 0, null).Variants.Single(x => x.Mode == RouteMode.AlongWalls);
        Assert.All(v.Points.Zip(v.Points.Skip(1)), p => Assert.True(Math.Abs(p.First.At.X - p.Second.At.X) < Eps || Math.Abs(p.First.At.Y - p.Second.At.Y) < Eps));
        // Основная часть пути идёт у стен (0,25 м от оси), а не через середину помещения.
        double near = v.Points.Zip(v.Points.Skip(1)).Where(p => p.First.At.Y == p.Second.At.Y && p.First.At.Y < 0.6 || p.First.At.X == p.Second.At.X && p.First.At.X > 11.4).Sum(p => p.First.At.DistanceTo(p.Second.At));
        Assert.True(near > 15, $"у стен {near}");
    }

    [Fact]
    public void Full_tray_is_not_offered()
    {
        var (s, a, b, type) = D10();
        s = s with { TrayTypes = s.TrayTypes.SetItem(type, s.TrayTypes[type] with { Section = 30 }) };
        var cheap = AutoRoute.Find(s, a, b, Utp(s), 0, type).Variants.Single(v => v.Mode == RouteMode.Cheapest);
        Assert.Equal(10, cheap.Length, Eps);
    }

    [Fact]
    public void D15_blocked_then_allowed_passage()
    {
        var s = Empty();
        (s, var a) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var b) = Dev(s, DeviceType.Cabinet, 20, 0);
        // Кольцо вокруг шкафа из четырёх зон.
        foreach (var (p, q) in new (Point2, Point2)[] { (new(14, -6), new(16, 6)), (new(24, -6), new(26, 6)), (new(14, -6), new(26, -4)), (new(14, 4), new(26, 6)) })
            (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Forbidden, Floor(s), [p, q]);
        s = RouteEditor.AddTray(s, Floor(s), [new Free(new(0, -10), 0), new Free(new(5, -10), 0)], 0);
        s = RouteEditor.SetPinned(s, s.Segments.Keys.Single(), true);
        var blocked = AutoRoute.Find(s, a, b, Utp(s), 0, null);
        Assert.Empty(blocked.Variants);
        Assert.NotEmpty(blocked.Obstacles);
        Assert.Empty(s.Lines);

        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Passage, Floor(s), [new(13.5, 3), new(16.5, 3)]);
        var found = AutoRoute.Find(s, a, b, Utp(s), 0, null);
        Assert.Equal(4, found.Variants.Count);
        foreach (var v in found.Variants)
        {
            Valid(v.State);
            // Западная зона пересекается только внутри полосы прохода шириной 0,5 м.
            var cross = v.Points.Zip(v.Points.Skip(1)).Select(p => Shapes.Intersect(p.First.At, p.Second.At, new(15, -6), new(15, 6)) is { } t ? p.First.At.Y + (p.Second.At.Y - p.First.At.Y) * t : double.NaN).Where(double.IsFinite);
            Assert.All(cross, y => Assert.InRange(y, 2.75, 3.25));
            Assert.NotEmpty(cross);
            Assert.True(v.State.Segments.Values.Single(x => x.Pinned).Kind == SegmentKind.Tray);
            var r = Calculator.Calculate(v.State);
            Assert.DoesNotContain(ProjectCheck.Run(v.State, r, [], []), i => i.Reason.Contains("препятствие"));
        }
        // Прямая линия через зону — замечание проверки проекта.
        s = RouteEditor.AddLine(s, Floor(s), [new AtDevice(a), new AtDevice(b)], Utp(s), 0).State;
        Assert.Contains(ProjectCheck.Run(s, Calculator.Calculate(s), [], []), i => i.Severity == Severity.Critical && i.Reason.Contains("препятствие"));
    }

    // ---------- Лотки, материалы, слои ----------

    private static ProjectState D11(int lines)
    {
        var s = Empty();
        var type = s.TrayTypes.Values.MinBy(t => t.Order)! with { Name = "Тест", Section = 1000, FillLimit = 40, SupportStep = 2 };
        s = Cable(s with { TrayTypes = s.TrayTypes.SetItem(type.Id, type) }, c => c with { Area = 40 });
        s = RouteEditor.AddTray(s, Floor(s), [new Free(new(0, 0), 0), new Free(new(10, 0), 0)], 0, type.Id);
        Guid n0 = s.Segments.Values.Single().NodeA, n1 = s.Segments.Values.Single().NodeB;
        for (int i = 0; i < lines; i++)
        {
            (s, var a) = Dev(s, DeviceType.Camera, -1, i);
            (s, var b) = Dev(s, DeviceType.Cabinet, 11, i);
            s = RouteEditor.AddLine(s, Floor(s), [new AtDevice(a), new AtNode(n0), new AtNode(n1), new AtDevice(b)], Utp(s), 0).State;
        }
        return s;
    }

    [Fact]
    public void D11_fill_limit()
    {
        var ok = Calculator.Calculate(D11(10)).Trays.Single();
        Assert.Equal((40.0, false), (ok.Fill, ok.Overfilled));
        var s = D11(11);
        var r = Calculator.Calculate(s);
        var over = r.Trays.Single();
        Assert.Equal(44, over.Fill!.Value, Eps);
        Assert.True(over.Overfilled);
        Assert.Equal(1100, over.Required!.Value, Eps);
        Assert.NotNull(over.Suggested);
        var issue = ProjectCheck.Run(s, r, [], []).First(i => i.Object.StartsWith("Лоток"));
        Assert.Equal((Severity.Critical, "44 %", "40 %"), (issue.Severity, issue.Fact, issue.Limit));
    }

    [Fact]
    public void D11_supports_norm_and_manual_adjustment()
    {
        Assert.Equal([6, 6, 2, 0], new[] { (10, 2.0), (9.5, 2.0), (1.0, 2.0), (0.0, 2.0) }.Select(x => Materials.Supports(x.Item1, x.Item2)));
        var s = D11(1);
        MaterialRow Support(ProjectState x) => Materials.Calculate(x, Calculator.Calculate(x)).Single(m => m.Name.StartsWith("Крепление"));
        Assert.Equal(6, Support(s).Total);
        s = ProjectCommands.SetAdjustment(s, Support(s), 2, "по месту");
        Assert.Equal((6.0, 2.0, 8.0, false), (Support(s).Calculated, Support(s).Adjustment, Support(s).Total, Support(s).NeedsReview));
        var norm = s.Norms.Values.Single(n => n.Name.StartsWith("Крепление"));
        s = Reopen(s with { Norms = s.Norms.SetItem(norm.Id, norm with { Rate = 2 }) });
        var row = Support(s);
        Assert.Equal((12.0, 2.0, 14.0, true, "по месту"), (row.Calculated, row.Adjustment, row.Total, row.NeedsReview, row.Note));
    }

    [Fact]
    public void Splitting_a_tray_does_not_add_supports()
    {
        var s = D11(1);
        (s, var d) = Dev(s, DeviceType.Camera, 5, 3);
        var tray = s.Segments.Values.Single(x => x.Kind == SegmentKind.Tray);
        s = RouteEditor.AddLine(s, Floor(s), [new AtDevice(d), new OnSegment(tray.Id, new(5, 0)), new AtDevice(s.Devices.Values.First(x => x.Type == DeviceType.Cabinet).Id)], Utp(s), 0).State;
        Assert.Equal(2, s.Segments.Values.Count(x => x.Kind == SegmentKind.Tray));
        Assert.All(s.Segments.Values.Where(x => x.Kind == SegmentKind.Tray), x => Assert.NotNull(x.TrayTypeId));
        Assert.Equal(6, Materials.Calculate(s, Calculator.Calculate(s)).Single(m => m.Name.StartsWith("Крепление")).Total);
    }

    [Fact]
    public void D13_shared_tray_counts_once()
    {
        var s = Empty();
        s = RouteEditor.AddTray(s, Floor(s), [new Free(new(0, 0), 0), new Free(new(20, 0), 0)], 0);
        Guid n0 = s.Segments.Values.Single().NodeA, n1 = s.Segments.Values.Single().NodeB;
        // Нулевые концы: устройства стоят в узлах лотка.
        (s, var cam) = Dev(s, DeviceType.Camera, 0, 0);
        (s, var reader) = Dev(s, DeviceType.Reader, 0, 0);
        (s, var cab) = Dev(s, DeviceType.Cabinet, 20, 0);
        foreach (var d in new[] { cam, reader }) s = RouteEditor.AddLine(s, Floor(s), [new AtDevice(d), new AtNode(n0), new AtNode(n1), new AtDevice(cab)], Utp(s), 0).State;
        var r = Calculator.Calculate(s);
        Assert.Equal((20.0, 40.0), (r.TrayLength, r.Net));
        var m = Materials.Calculate(s, r);
        Assert.Equal([20, 20], m.Where(x => x.Name.StartsWith("Кабель")).Select(x => x.Total));
        Assert.Equal((Materials.Shared, 20.0), (m.Single(x => x.Name.StartsWith("Лоток")).System, m.Single(x => x.Name.StartsWith("Лоток")).Total));
        Assert.Equal(["Видеонаблюдение", "СКУД"], s.Lines.Values.Select(l => Systems.Name(Systems.Of(s, l))).Order());
        s = RouteEditor.AddTray(s, Floor(s), [new Free(new(0, 1), 0), new Free(new(20, 1), 0)], 0);
        Assert.Equal(40, Calculator.Calculate(s).TrayLength, Eps);
        Assert.Equal(13, Systems.All.Select(Systems.Name).Distinct().Count());
        Assert.Equal(13, Systems.All.Select(Systems.Code).Distinct().Count());
    }

    [Fact]
    public void D14_interfloor_and_interbuilding_lines()
    {
        var s = Empty();
        Guid f1 = Floor(s);
        (s, var f2) = ProjectCommands.AddFloor(s, "Этаж 2", 3);
        (s, var g) = ProjectCommands.AddBuilding(s, "Корпус Б", "Этаж 1", 0);
        (s, var cam) = Dev(s, DeviceType.Camera, 0, 0, f1);
        (s, var cab) = Dev(s, DeviceType.Cabinet, 52, 50, f2);
        // Планы этажей имеют разные начала координат: в длину входит только перепад отметок.
        (s, var shaft) = RouteEditor.AddShaft(s, f1, new(10, 0), f2, new(40, 50), 0, null);
        Assert.Equal(3, Calculator.SegmentLength(s, s.Segments[shaft]), Eps);
        (s, var line) = RouteEditor.AddLine(s, f1, [new AtDevice(cam), new AtNode(s.Segments[shaft].NodeA), new AtNode(s.Segments[shaft].NodeB), new AtDevice(cab)], Utp(s), 0);
        Assert.Equal(25, Calculator.Calculate(s).Net, Eps);

        (s, var c1) = Dev(s, DeviceType.Switch, 0, 30, f1);
        (s, var c2) = Dev(s, DeviceType.Switch, 0, 0, g);
        (s, var link) = RouteEditor.AddShaft(s, f1, new(0, 30), g, new(0, 0), 0, 15);
        s = RouteEditor.AddLine(s, f1, [new AtDevice(c1), new AtNode(s.Segments[link].NodeA), new AtNode(s.Segments[link].NodeB), new AtDevice(c2)], Utp(s), 0).State;
        s = Reopen(ProjectCommands.MarkLines(s));
        Valid(s);
        var r = Calculator.Calculate(s);
        Assert.Equal([25, 15], r.Lines.Select(l => Math.Round(l.Net, 6)));
        Assert.Equal(40, r.Net, Eps);
        Assert.Equal(["ВН-1.1-001", "СКС-2.1-001"], r.Lines.Select(l => l.Line.Name).Order());
        // Переход остаётся после удаления линии.
        s = RouteEditor.DeleteLine(s, line);
        Assert.True(s.Segments.ContainsKey(shaft));

        // Второй переход из той же точки использует существующий узел.
        var twice = RouteEditor.AddShaft(s, f1, new(10, 0), g, new(3, 3), 0, 7).State;
        Assert.Equal(s.Nodes.Count + 1, twice.Nodes.Count);
        Assert.Equal((15.0, 0.0), (Math.Round(r.Lines[1].Run, 6), Math.Round(r.Lines[1].Vertical, 6)));

        // Автоматическая трасса находит переход сама.
        var auto = AutoRoute.Find(s, cam, cab, Utp(s), 0, null).Variants;
        Assert.All(auto, v => { Assert.Equal(1, v.Slabs); Valid(v.State); });
        Assert.Equal(25, auto[0].Length, Eps);
        s = RouteEditor.DeleteSegmentWithLines(s, shaft);
        Assert.Throws<DomainException>(() => AutoRoute.Find(s, cam, cab, Utp(s), 0, null));
        Assert.Throws<DomainException>(() => RouteEditor.AddLine(s, f1, [new AtDevice(cam), new AtDevice(cab)], Utp(s), 0));
    }

    [Fact]
    public void D16_undo_of_recalibration_restores_length_and_area()
    {
        var s = Empty();
        Guid f1 = Floor(s);
        s = WithPlan(s, f1, 1000, 500);
        s = PlanGeometry.Calibrate(s, s.PlanOf(f1)!.Id, new(0, 0), new(100, 0), 10);
        (s, var room) = ProjectCommands.AddObject(s, PlanObjectKind.Room, f1, [new(0, 0), new(3, 4)]);
        var e = new ProjectEditor(s);
        e.Execute("Калибровка", x => PlanGeometry.Calibrate(x, x.PlanOf(f1)!.Id, new(0, 0), new(100, 0), 20));
        Assert.Equal(48, e.State.PlanObjects[room].Area, Eps);
        e.Undo();
        Assert.Equal(12, e.State.PlanObjects[room].Area, Eps);
    }

    [Fact]
    public void Format_2_file_opens_with_catalogs_and_same_totals()
    {
        var (s, warnings) = VisitFile.Load(Path.Combine(AppContext.BaseDirectory, "format-2.visit"));
        Assert.Empty(warnings);
        Assert.Equal(16, s.CableTypes.Count);
        Assert.NotEmpty(s.TrayTypes);
        Assert.Equal([100.0, 305, 500], s.Stock.Values.Select(x => x.Length).Order());
        var r = Calculator.Calculate(s);
        Assert.Equal((2, 20.0), (r.Lines.Count, Math.Round(r.TrayLength, 6)));
        var again = Reopen(s);
        Assert.Equal(r.Total, Calculator.Calculate(again).Total, Eps);
        // Удалённый инженером справочник не появляется снова.
        Assert.Empty(Reopen(s with { Stock = s.Stock.Clear() }, "2.visit").Stock);
    }

    [Fact]
    public void All_entities_survive_reopening()
    {
        var s = D11(1);
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Forbidden, Floor(s), [new(30, 0), new(35, 5), new(30, 8)]);
        s = ProjectCommands.SetAdjustment(s, Materials.Calculate(s, Calculator.Calculate(s))[0], 5, "запас");
        s = s with { Costs = new(500, 900), Slack = s.Slack with { Other = 1.5 } };
        var d = s.Devices.Values.First();
        s = s with { Devices = s.Devices.SetItem(d.Id, d with { OwnSystem = SystemKind.Paging }) };
        var t = Reopen(s);
        Assert.Equal(s.Costs, t.Costs);
        Assert.Equal(s.Slack, t.Slack);
        Assert.Equal(SystemKind.Paging, t.Devices[d.Id].System);
        Assert.Equal(s.PlanObjects.Values.Single().Points.ToArray(), t.PlanObjects.Values.Single().Points.ToArray());
        Assert.Equal(s.Adjustments.Values.Single(), t.Adjustments.Values.Single());
        Assert.Equal(s.TrayTypes.OrderBy(x => x.Key), t.TrayTypes.OrderBy(x => x.Key));
        Assert.Equal(s.Norms.OrderBy(x => x.Key), t.Norms.OrderBy(x => x.Key));
        Assert.Equal(s.CableTypes.OrderBy(x => x.Key), t.CableTypes.OrderBy(x => x.Key));
        Assert.Equal(s.Segments.OrderBy(x => x.Key), t.Segments.OrderBy(x => x.Key));
    }
}
