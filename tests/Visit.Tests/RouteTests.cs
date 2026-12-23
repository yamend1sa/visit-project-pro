using Visit.Application;
using Visit.Core;
using Visit.Tool;
using static Visit.Core.RouteTarget;

namespace Visit.Tests;

public class RouteTests
{
    internal static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "plan.pdf"));
    private const double Eps = 1e-6;

    private static LineResult Line(ProjectState s, string name) => Calculator.Calculate(s).Lines.Single(l => l.Line.Name == name);
    private static void Valid(ProjectState s) => Assert.Empty(RouteEditor.CheckIntegrity(s));

    [Fact]
    public void Scenario1_common_tray_counted_once_cables_counted_each()
    {
        var r = Calculator.Calculate(Samples.Scenario1(Pdf));
        Assert.Equal(30, r.Lines.Count);
        Assert.Equal(20, r.TrayLength, Eps);
        Assert.Equal(600, r.Net, Eps);
    }

    [Fact]
    public void Scenario2_fifty_metres_gives_fifty_nine()
    {
        var l = Line(Samples.Scenario2(Pdf), "Л1");
        Assert.Equal(50, l.Net, Eps);
        Assert.Equal(5, l.PercentSlack, Eps);
        Assert.Equal((1d, 3d), (l.EndA, l.EndB));
        Assert.Equal(59, l.Total, Eps);
    }

    [Fact]
    public void Scenario15_two_lines_and_extended_branch()
    {
        var s = Samples.Scenario15(Pdf);
        Valid(s);
        var r = Calculator.Calculate(s);
        Assert.Equal([30, 40], r.Lines.Select(l => Math.Round(l.Net, 6)));
        Assert.Equal([37, 48], r.Lines.Select(l => Math.Round(l.Total, 6)));
        Assert.Equal(85, r.Total, Eps);
        Assert.Equal(20, r.TrayLength, Eps);
        Assert.False(r.Preliminary);

        var end = s.Nodes.Values.Single(n => n.DeviceId is null && Math.Abs(n.X - 26) < Eps && Math.Abs(n.Y - 14.5) < Eps).Id;
        var branch = s.Segments.Values.Single(x => x.Kind == SegmentKind.Cable && (x.NodeA == end || x.NodeB == end) && Math.Abs(Calculator.PlanLength(s, x) - 10) < Eps);
        var longer = RouteEditor.SetSegmentPlanLength(s, branch.Id, 15);
        Valid(longer);
        var r2 = Calculator.Calculate(longer);
        Assert.Equal([37, 53.5], r2.Lines.Select(l => Math.Round(l.Total, 6)));
        Assert.Equal(90.5, r2.Total, Eps);
        Assert.Equal(20, r2.TrayLength, Eps);
    }

    private static (ProjectState S, Guid Floor, Guid Cam, Guid Cab, Guid Utp) Pair(double camZ = 3, double cabZ = 1)
    {
        var s = ProjectState.CreateNew("Тест");
        var floor = s.Floors.Keys.Single();
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(0, 0), camZ);
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, new(10, 0), cabZ);
        return (s, floor, cam, cab, s.CableTypes.Values.MinBy(c => c.Order)!.Id);
    }

    [Fact]
    public void Drops_are_added_at_both_ends_and_heights_edit_without_doubling()
    {
        var (s, floor, cam, cab, utp) = Pair();
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 5).State;
        Assert.Equal((10d, 6d), (Line(s, "Л1").Run, Line(s, "Л1").Vertical));
        var run = s.Segments.Values.Single(x => !Calculator.IsVertical(s, x)).Id;
        s = RouteEditor.SetSegmentHeight(s, run, 4);
        Valid(s);
        Assert.Equal(4, Line(s, "Л1").Vertical, Eps); // 1 + 3, а не подъём до 5 м и возврат
        s = RouteEditor.SetSegmentHeight(s, run, 3);
        Assert.Equal(2, Line(s, "Л1").Vertical, Eps);
    }

    [Fact]
    public void Vertical_transition_inside_segment()
    {
        var (s, floor, cam, cab, utp) = Pair(3, 3);
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 3).State;
        s = RouteEditor.AddVerticalTransition(s, s.Segments.Keys.Single(), new(4, 0), 5);
        Valid(s);
        Assert.Equal((10d, 4d), (Line(s, "Л1").Run, Line(s, "Л1").Vertical));
    }

    [Fact]
    public void Sloped_segment_counts_height_once()
    {
        var (s, floor, cam, cab, utp) = Pair(3, 3);
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 3).State;
        s = s with { Devices = s.Devices.SetItem(cab, s.Devices[cab] with { X = 4, Z = 0 }) };
        Assert.Equal(5, Line(s, "Л1").Net, Eps);
        Assert.Equal(0, Line(s, "Л1").Vertical);
    }

    [Fact]
    public void Second_line_joining_middle_of_first_shares_the_rest()
    {
        var (s, floor, cam, cab, utp) = Pair(3, 3);
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 3).State;
        (s, var cam2) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(6, 5), 3);
        var first = s.Segments.Keys.Single();
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam2), new OnSegment(first, new(6, 0.1)), new AtDevice(cab)], utp, 3).State;
        Valid(s);
        Assert.Equal(10, Line(s, "Л1").Net, Eps);
        Assert.Equal(9, Line(s, "Л2").Net, Eps);
        var shared = s.Segments.Values.Single(x => RouteEditor.LinesThrough(s, x.Id).Count == 2);
        Assert.Equal(4, Calculator.SegmentLength(s, shared), Eps);
    }

    [Fact]
    public void Two_points_on_one_segment_in_single_route()
    {
        var (s, floor, cam, cab, utp) = Pair(3, 3);
        s = RouteEditor.AddTray(s, floor, [new Free(new(0, 5), 3), new Free(new(10, 5), 3)], 3);
        var tray = s.Segments.Keys.Single();
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new OnSegment(tray, new(2, 5)), new OnSegment(tray, new(8, 5)), new AtDevice(cab)], utp, 3).State;
        Valid(s);
        Assert.Equal(6 + 2 * Math.Sqrt(29), Line(s, "Л1").Net, Eps);
        Assert.Equal(10, Calculator.Calculate(s).TrayLength, Eps);
    }

    [Fact]
    public void Moving_device_moves_its_riser()
    {
        var (s, floor, cam, cab, utp) = Pair();
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 5).State;
        s = RouteEditor.MoveDevice(s, cam, new(-5, 0));
        Valid(s);
        Assert.Equal((15d, 6d), (Line(s, "Л1").Run, Line(s, "Л1").Vertical));
    }

    [Fact]
    public void Bends_can_be_added_and_removed()
    {
        var (s, floor, cam, cab, utp) = Pair(3, 3);
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 3).State;
        (s, var node) = RouteEditor.Split(s, s.Segments.Keys.Single(), new(5, 0));
        Assert.Equal(10, Line(s, "Л1").Net, Eps);
        s = RouteEditor.MoveNode(s, node, new(5, 12));
        Assert.Equal(26, Line(s, "Л1").Net, Eps);
        s = RouteEditor.DeleteBend(s, node);
        Valid(s);
        Assert.Equal(10, Line(s, "Л1").Net, Eps);
    }

    [Fact]
    public void Deleting_line_keeps_tray_and_shared_segments()
    {
        var s = Samples.Scenario15(Pdf);
        s = RouteEditor.DeleteLine(s, s.Lines.Values.Single(l => l.Number == 1).Id);
        Valid(s);
        Assert.Equal(48, Calculator.Calculate(s).Total, Eps);
        Assert.Equal(20, Calculator.Calculate(s).TrayLength, Eps);
        s = RouteEditor.DeleteDevice(s, s.Devices.Values.Single(d => d.Type == DeviceType.Cabinet).Id);
        Valid(s);
        Assert.Empty(s.Lines);
        Assert.Equal(20, Calculator.Calculate(s).TrayLength, Eps);
        Assert.Single(s.Segments);
        Assert.Equal(2, s.Nodes.Count);
    }

    [Fact]
    public void Segment_in_use_is_not_deleted()
    {
        var s = Samples.Scenario15(Pdf);
        var tray = s.Segments.Values.Single(x => x.Kind == SegmentKind.Tray).Id;
        Assert.Contains("Л1, Л2", Assert.Throws<DomainException>(() => RouteEditor.DeleteSegment(s, tray)).Message);
    }

    [Theory]
    [InlineData(SlackMode.Combined, 59)]
    [InlineData(SlackMode.Percent, 55)]
    [InlineData(SlackMode.Fixed, 54)]
    [InlineData(SlackMode.Individual, 57)]
    public void Slack_modes(SlackMode mode, double total)
    {
        var s = Samples.Scenario2(Pdf);
        var l = s.Lines.Values.Single();
        s = s with { Lines = s.Lines.SetItem(l.Id, l with { Mode = mode, IndividualSlack = 7 }) };
        Assert.Equal(total, Calculator.Calculate(s).Total, Eps);
    }

    [Fact]
    public void Switch_in_cabinet_uses_one_rule()
    {
        var (s, floor, _, cab, _) = Pair();
        (s, var sw) = ProjectCommands.AddDevice(s, DeviceType.Switch, floor, new(10, 0), 1);
        var d = s.Devices[sw];
        Assert.Equal(2, Calculator.EndSlack(s, d));
        Assert.Equal(3, Calculator.EndSlack(s, d with { CabinetId = cab }));
        Assert.Equal(2, Calculator.EndSlack(s, d with { CabinetId = cab, SwitchRule = SwitchSlackRule.AsSwitch }));
    }

    [Fact]
    public void Length_limit_reports_reason()
    {
        var (s, floor, cam, cab, utp) = Pair(3, 3);
        s = RouteEditor.MoveDevice(s, cab, new(96, 0));
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 3).State;
        Assert.Null(Line(s, "Л1").Warning); // ровно 100 м
        s = RouteEditor.MoveDevice(s, cab, new(96.5, 0));
        Assert.Contains("ISO/IEC 11801", Line(s, "Л1").Warning);
    }

    [Fact]
    public void Calibration_keeps_objects_on_the_drawing_and_confirms_scale()
    {
        var s = Samples.Scenario15(Pdf);
        var plan = s.Plans.Values.Single();
        var cam = s.Devices.Values.First(d => d.Type == DeviceType.Camera);
        var before = plan.ToPlan(new(cam.X, cam.Y));
        s = PlanGeometry.Calibrate(s, plan.Id, new(0, 0), new(100, 0), 2 * 100 * plan.MetersPerUnit);
        var after = s.Plans[plan.Id].ToPlan(new(s.Devices[cam.Id].X, s.Devices[cam.Id].Y));
        Assert.Equal(before.X, after.X, Eps);
        Assert.Equal(before.Y, after.Y, Eps);
        Assert.Equal(27 + 27 + 3 + 0, Line(s, "Л1").Net, Eps); // план удвоился, высоты прежние
        Assert.Equal(cam.Z, s.Devices[cam.Id].Z);
    }

    [Fact]
    public void Uncalibrated_plan_marks_lengths_preliminary()
    {
        var (s, floor, cam, cab, utp) = Pair();
        s = RouteEditor.AddLine(s, floor, [new AtDevice(cam), new AtDevice(cab)], utp, 3).State;
        Assert.True(Line(s, "Л1").Preliminary);
    }

    [Fact]
    public void Rotation_keeps_lengths_and_returns_exactly()
    {
        var s = Samples.Scenario15(Pdf);
        var id = s.Plans.Keys.Single();
        var r = PlanGeometry.Rotate(s, id, 90);
        Assert.Equal(85, Calculator.Calculate(r).Total, Eps);
        for (int i = 0; i < 3; i++) r = PlanGeometry.Rotate(r, id, 90);
        foreach (var d in s.Devices.Values) Assert.True(new Point2(d.X, d.Y).DistanceTo(new(r.Devices[d.Id].X, r.Devices[d.Id].Y)) < 1e-9);
    }

    [Fact]
    public void Undo_redo_and_drag_preview()
    {
        var e = new ProjectEditor(Samples.Scenario15(Pdf));
        var start = e.State;
        var cam = start.Devices.Values.First(d => d.Name == "Камера 2");
        e.Preview(s => RouteEditor.MoveDevice(s, cam.Id, new(cam.X, cam.Y + 1)));
        e.Preview(s => RouteEditor.MoveDevice(s, cam.Id, new(cam.X, cam.Y + 5)));
        e.CommitPreview("Перемещение");
        Assert.Equal(90.5, e.Result.Total, Eps);
        Assert.Contains("85 → 90", e.LastChange);
        e.Undo();
        Assert.Same(start, e.State);
        Assert.False(e.IsDirty);
        e.Redo();
        Assert.Equal(90.5, e.Result.Total, Eps);
        Assert.Throws<DomainException>(() => e.Execute("Ошибка", _ => throw new DomainException("x")));
        Assert.Equal(90.5, e.Result.Total, Eps);
    }
}
