using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tests;

/// <summary>Точность поиска стен, дверей и окон на вымышленном плане, для которого верный ответ известен.</summary>
public sealed class PlanAccuracyTests
{
    [Theory]
    [InlineData(WallStyle.Solid, 0.0125, 0, 0, false, 0.99, 1, 1)]
    [InlineData(WallStyle.Solid, 0.017, 1.3, 30, false, 0.99, 1, 1)]
    [InlineData(WallStyle.Grey, 0.0125, 0, 0, false, 0.99, 1, 1)]
    [InlineData(WallStyle.Lines, 0.0125, 0, 0, false, 0.99, 1, 1)]
    [InlineData(WallStyle.Lines, 0.0125, 30, 0, false, 0.99, 1, 1)]
    [InlineData(WallStyle.Lines, 0.017, 1.3, 30, false, 0.95, 0.9, 0.95)]
    [InlineData(WallStyle.Hatched, 0.0125, 0, 0, false, 0.95, 0.9, 0.9)]
    [InlineData(WallStyle.Single, 0.0125, 0, 0, false, 0.95, 0.9, 0.95)]
    [InlineData(WallStyle.Lines, 0.0125, 0, 0, true, 0.99, 1, 0.9)]
    [InlineData(WallStyle.Solid, 0.0125, 0, 0, true, 0.99, 1, 1)]
    public void Finds_what_is_drawn(WallStyle style, double cell, double turn, double noise, bool loggia, double walls, double doors, double windows)
    {
        var d = new PlanDrawing(style, cell, turn, loggia: loggia);
        var found = WallFinder.Find(PlanPicture.FromImage(d.Pixels(noise: noise, shade: noise / 200), d.Width, d.Height, cell)).Where(f => f.Trust >= FoundPlan.Usual).ToList();
        var r = d.Compare(found);
        Assert.True(r.Walls >= walls && r.WallsRight >= walls && r.Doors >= doors && r.Windows >= windows && r.OpeningsRight >= 0.95, $"{r}: {d.Differences(found)}");
    }

    [Fact]
    public void Text_furniture_and_empty_sheet_give_no_walls()
    {
        Assert.Empty(WallFinder.Find(PlanPicture.FromImage([.. Enumerable.Repeat(0xFFFFFFFFu, 400 * 300)], 400, 300, 0.02)));
    }
}

/// <summary>Поиск на подложке проекта и добавление найденного на план.</summary>
public sealed class PlanSearchTests
{
    private static readonly PlanDrawing Sheet = new(WallStyle.Solid, 0.0125);
    private static readonly uint[] Points = Sheet.Pixels();

    private static (ProjectState S, Plan P) Project(double turn = 0)
    {
        var s = ProjectState.CreateNew("Поиск");
        s = ProjectCommands.SetPlan(s, s.Floors.Keys.Single(), new Attachment(Guid.NewGuid(), "план.png", "x"), PlanKind.Image, 0, Sheet.Width, Sheet.Height, 0.0125);
        var p = s.Plans.Values.Single();
        if (turn != 0) s = PlanGeometry.Rotate(s, p.Id, turn);
        return (s, s.Plans[p.Id]);
    }

    private static FoundPlan Search(ProjectState s, Plan p)
    {
        var (objects, turn) = PlanSearch.Find(p, [1], _ => (Points, Sheet.Width, Sheet.Height));
        return new(s, p, objects, turn);
    }

    [Fact]
    public void Found_objects_lie_on_the_turned_underlay()
    {
        var (s, p) = Project(90);
        var f = Search(s, p);
        var back = f.Items.Select(i => i.Found).Select(o => o with { A = Metres(o.A), B = Metres(o.B) }).ToList();
        Point2 Metres(Point2 w) { var q = p.ToPlan(w); return new(q.X * p.MetersPerUnit, q.Y * p.MetersPerUnit); }
        Assert.Equal((1.0, 1.0), (Math.Round(Sheet.Compare(back).Walls, 2), Math.Round(Sheet.Compare(back).Doors, 2)));
        Assert.Equal(0, f.TurnDeg);
    }

    [Fact]
    public void Accepted_objects_are_added_in_one_step_and_not_offered_again()
    {
        var (s, p) = Project();
        var e = new ProjectEditor(s);
        var f = Search(s, p);
        f.WallHeight = 2.7;
        int walls = f.Count(PlanObjectKind.Wall).Taken, openings = f.Count(PlanObjectKind.Door).Taken + f.Count(PlanObjectKind.Window).Taken;
        Assert.True(walls > 10 && openings > 20);
        // Проект не меняется, пока инженер не подтвердил найденное.
        Assert.Empty(e.State.PlanObjects);
        e.Execute("Стены", x => f.Apply(x).State);
        Assert.Equal(walls + openings, e.State.PlanObjects.Count);
        Assert.All(e.State.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Wall), o => Assert.Equal(2.7, o.Height));
        // Каждый проём лежит на одной из стен.
        foreach (var o in e.State.PlanObjects.Values.Where(o => o.Kind != PlanObjectKind.Wall))
            Assert.Contains(e.State.PlanObjects.Values, w => w.Kind == PlanObjectKind.Wall && o.Points.All(q => Shapes.DistanceTo(q, w.Points[0], w.Points[1]) < 0.02));
        Assert.False(Search(e.State, p).Any);
        e.Undo();
        Assert.Empty(e.State.PlanObjects);
    }

    [Fact]
    public void Engineer_can_exclude_return_and_retype()
    {
        var (s, p) = Project();
        var f = Search(s, p);
        var wall = f.Items.First(i => i.Kind == PlanObjectKind.Wall && f.Items.Any(o => o.Wall == i));
        var openings = f.Items.Where(i => i.Wall == wall).ToList();
        f.Choose([wall], false);
        Assert.DoesNotContain(openings, f.Taken);
        // Возвращённый проём возвращает и свою стену.
        f.Choose([openings[0]], true);
        Assert.True(f.Taken(wall));
        var kind = openings[0].Kind;
        f.Switch(openings[0]);
        Assert.NotEqual(kind, openings[0].Kind);
        f.Doors = f.Windows = false;
        Assert.All(f.Apply(s).State.PlanObjects.Values, o => Assert.Equal(PlanObjectKind.Wall, o.Kind));
        f.Walls = false;
        Assert.Throws<DomainException>(() => f.Apply(s));
    }

    [Fact]
    public void Moved_underlay_and_bad_height_are_refused()
    {
        var (s, p) = Project();
        var f = Search(s, p);
        Assert.True(f.Fits(s));
        var moved = s with { Plans = s.Plans.SetItem(p.Id, p with { OffsetX = 1 }) };
        Assert.False(f.Fits(moved));
        Assert.Throws<DomainException>(() => f.Apply(moved));
        f.WallHeight = double.NaN;
        Assert.Throws<DomainException>(() => f.Apply(s));
    }

    [Fact]
    public void Crooked_scan_is_straightened_together_with_the_underlay()
    {
        var (s, p) = Project(2);
        var f = Search(s, p);
        Assert.InRange(Math.Abs(f.TurnDeg), 1.7, 2.3);
        Assert.True(f.Straighten);
        var r = f.Apply(s).State;
        Assert.All(r.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Wall), o => Assert.True(Math.Min(Math.Abs(o.Points[0].X - o.Points[1].X), Math.Abs(o.Points[0].Y - o.Points[1].Y)) < 0.05));
        // Подложка повёрнута вместе со стенами: углы плана остались на своих местах.
        Assert.InRange(Math.Abs(r.Plans[p.Id].RotationDeg % 90), 0, 0.3);
    }

    [Fact]
    public void Pdf_page_is_searched_in_its_own_scale()
    {
        // Дом 12 × 8 м на листе PDF в масштабе 1:100: четыре наружные стены, перегородка с проёмом 0,9 м, окно 1,5 м.
        const double k = 72 / 25.4 * 10;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        string Bar(double x, double y, double w, double h) => string.Create(c, $"{(x + 2) * k:0.###} {(y + 2) * k:0.###} {w * k:0.###} {h * k:0.###} re f\n");
        string Line(double y) => string.Create(c, $"{6 * k:0.###} {(y + 2) * k:0.###} m {7.5 * k:0.###} {(y + 2) * k:0.###} l S\n");
        string body = "0 g 0 G 0.4 w\n" + Bar(0, 0, 12, 0.4) + Bar(0, 7.6, 4, 0.4) + Bar(5.5, 7.6, 6.5, 0.4) + Bar(0, 0, 0.4, 8) + Bar(11.6, 0, 0.4, 8) + Bar(6, 0.4, 0.2, 2.6) + Bar(6, 3.9, 0.2, 3.7) + Line(7.6) + Line(7.8) + Line(8);
        string pdf = string.Create(c, $"%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 {16 * k:0.###} {12 * k:0.###}]/Contents 4 0 R>>endobj\n4 0 obj<</Length {body.Length}>>stream\n{body}endstream endobj\ntrailer<</Root 1 0 R>>\n%%EOF");
        var plan = new Plan(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), PlanKind.Pdf, 0, 16 * k, 12 * k, 1 / k, 0, 0, 0, null);
        var found = PlanSearch.Find(plan, System.Text.Encoding.ASCII.GetBytes(pdf), _ => throw new InvalidOperationException()).Objects.Where(f => f.Trust >= 0.45).ToList();
        Assert.Equal(5, found.Count(f => f.Kind == PlanObjectKind.Wall));
        var window = Assert.Single(found, f => f.Kind == PlanObjectKind.Window);
        var door = Assert.Single(found, f => f.Kind == PlanObjectKind.Door);
        Assert.Equal((1.5, 0.9), (window.Length, door.Length), (x, y) => Math.Abs(x.Item1 - y.Item1) < 0.1 && Math.Abs(x.Item2 - y.Item2) < 0.1);
        Assert.Equal(6.75, (window.A.X + window.B.X) / 2, 0.1);
        Assert.Equal(12 - 2 - 7.8, window.A.Y, 0.1);
        Assert.Equal((8.1, 12 - 2 - 3.45), (door.A.X, (door.A.Y + door.B.Y) / 2), (x, y) => Math.Abs(x.Item1 - y.Item1) < 0.1 && Math.Abs(x.Item2 - y.Item2) < 0.1);
    }

    [Fact]
    public void Cad_layers_and_blocks_name_the_openings()
    {
        var doc = new CadDocument(ACadVersion.AC1032);
        doc.Header.InsUnits = UnitsType.Millimeters;
        Layer walls = new("Стены"), doors = new("Двери"), windows = new("Окна"), furniture = new("Мебель");
        foreach (var l in new[] { walls, doors, windows, furniture }) doc.Layers.Add(l);
        void Line(Layer l, double x0, double y0, double x1, double y1) => doc.Entities.Add(new Line { StartPoint = new XYZ(x0 * 1000, y0 * 1000, 0), EndPoint = new XYZ(x1 * 1000, y1 * 1000, 0), Layer = l });
        // Комната 8×6 м со стенами 0,3 м: внизу дверь 0,9 м, вверху окно 1,6 м.
        foreach (var (y, from, to, at, inner) in new[] { (0.0, 3.0, 3.9, 0.0, 0.3), (6.0, 2.0, 3.6, 5.7, 6.0) })
        {
            foreach (double r in new[] { at, at + 0.3 }) { bool face = r == inner; Line(walls, face ? 0.3 : 0, r, from, r); Line(walls, to, r, face ? 7.7 : 8, r); }
            foreach (double x in new[] { from, to }) Line(walls, x, at, x, at + 0.3);
        }
        foreach (var (outer, inside) in new[] { (0.0, 0.3), (8.0, 7.7) }) { Line(walls, outer, 0, outer, 6); Line(walls, inside, 0.3, inside, 5.7); }
        foreach (double r in new[] { 5.7, 5.8, 5.9, 6.0 }) Line(windows, 2, r, 3.6, r);
        doc.Entities.Add(new Arc { Center = new XYZ(3000, 300, 0), Radius = 900, StartAngle = 0, EndAngle = Math.PI / 2, Layer = doors });
        Line(doors, 3, 0.3, 3, 1.2);
        for (int i = 0; i < 6; i++) Line(furniture, 5, 1 + 0.3 * i, 7, 1 + 0.3 * i);
        using var ms = new MemoryStream();
        DxfWriter.Write(ms, doc, false, new DxfWriterConfiguration { CloseStream = false });

        var d = CadImport.Read(ms.ToArray());
        var found = WallFinder.Find(PlanPicture.FromLines(PlanSearch.Lines(d)));
        Assert.Equal(4, found.Count(f => f.Kind == PlanObjectKind.Wall));
        Assert.Equal(0.9, Assert.Single(found, f => f.Kind == PlanObjectKind.Door).Length, 0.05);
        Assert.Equal(1.6, Assert.Single(found, f => f.Kind == PlanObjectKind.Window).Length, 0.05);
        Assert.Equal((LineRole.Wall, LineRole.Door, LineRole.Window), (PlanPicture.RoleOf("Стены"), PlanPicture.RoleOf("A-DOOR"), PlanPicture.RoleOf("Окна")));
        Assert.Null(PlanPicture.RoleOf("Мебель"));
    }
}
