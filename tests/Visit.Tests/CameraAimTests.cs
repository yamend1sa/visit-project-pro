using Visit.Application;
using Visit.Core;

namespace Visit.Tests;

/// <summary>Наведение камеры ручками на плане.</summary>
public sealed class CameraAimTests
{
    private static (ProjectState S, Guid Camera, Guid Other) Project(double z = 3)
    {
        var s = ProjectState.CreateNew("Камеры");
        var floor = s.Floors.Keys.Single();
        (s, var camera) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(10, 10), z);
        (s, var other) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(20, 10), z);
        return (s, camera, other);
    }

    [Theory]
    [InlineData(15, 10, 0)]
    [InlineData(10, 15, 90)]
    [InlineData(5, 10, 180)]
    [InlineData(10, 5, 270)]
    [InlineData(13, 13, 45)]
    public void Turning_points_the_axis_at_the_cursor_and_keeps_tilt_and_place(double x, double y, double angle)
    {
        var (s, id, other) = Project();
        var next = CameraAim.Turn(s, id, new(x, y));
        Assert.Equal(angle, next.Devices[id].RotationDeg, 6);
        Assert.Equal(s.Devices[id] with { RotationDeg = next.Devices[id].RotationDeg }, next.Devices[id]);
        Assert.Same(s.Devices[other], next.Devices[other]);
    }

    [Fact]
    public void Turning_with_shift_goes_in_steps_and_never_leaves_the_circle()
    {
        var (s, id, _) = Project();
        Assert.Equal(30, CameraAim.Turn(s, id, new(15, 13), 15).Devices[id].RotationDeg);
        Assert.Equal(0, CameraAim.Turn(s, id, new(15, 9.99)).Devices[id].RotationDeg);
        Assert.Same(s, CameraAim.Turn(s, id, new(10, 10)));
    }

    [Theory]
    [InlineData(3, 4, 0, 36.9)]
    [InlineData(3, 0, 3, 45)]
    [InlineData(2.5, -20, 0, 7.1)]
    public void Aiming_puts_the_chosen_floor_point_in_the_middle_of_the_frame(double z, double dx, double dy, double tilt)
    {
        var (s, id, _) = Project(z);
        Point2 to = new(10 + dx, 10 + dy);
        var d = CameraAim.LookAt(s, id, to).Devices[id];
        Assert.Equal(tilt, d.Info.TiltDeg, 6);
        Assert.Equal(new Point2(10, 10).DistanceTo(to), CameraAim.Reach(d.Z, d.Info.TiltDeg)!.Value, 0.15);
        // Та же точка в расчёте обзора лежит на оси камеры.
        double yaw = d.RotationDeg * Math.PI / 180;
        Assert.Equal(0, dy * Math.Cos(yaw) - dx * Math.Sin(yaw), 0.05);
        Assert.NotNull(new CameraView(id, new(d.X, d.Y), d.Z, d.RotationDeg, d.Info.TiltDeg, 4, 3, 1920, null).Frame(to, 0));
    }

    [Fact]
    public void Aiming_under_the_camera_looks_straight_down()
    {
        var (s, id, _) = Project();
        s = CameraAim.Turn(s, id, new(10, 20));
        var d = CameraAim.LookAt(s, id, new(10, 10)).Devices[id];
        Assert.Equal((90, 90), (d.RotationDeg, d.Info.TiltDeg));
        Assert.Equal(0, CameraAim.Reach(d.Z, d.Info.TiltDeg));
    }

    [Theory]
    [InlineData(3, 0)]
    [InlineData(3, -10)]
    [InlineData(0, 20)]
    [InlineData(3, 0.5)]
    public void No_floor_point_for_horizon_and_beyond(double z, double tilt) => Assert.Null(CameraAim.Reach(z, tilt));

    [Fact]
    public void Lifting_changes_height_cable_and_nothing_else()
    {
        var (s, id, _) = Project();
        Assert.Equal(2.7, CameraAim.Lift(s, id, 2.68).Devices[id].Z);
        Assert.Equal(2.68, CameraAim.Lift(s, id, 2.681, 0.01).Devices[id].Z);
        Assert.Equal(0, CameraAim.Lift(s, id, -4).Devices[id].Z);
        Assert.Equal(CameraAim.Highest, CameraAim.Lift(s, id, 900).Devices[id].Z);
        Assert.Same(s, CameraAim.Lift(s, id, 3.02));
        var d = CameraAim.Lift(s, id, 4).Devices[id];
        Assert.Equal(s.Devices[id] with { Z = 4 }, d);
    }

    [Fact]
    public void Dragging_is_one_undo_step_and_can_be_cancelled()
    {
        var (s, id, _) = Project();
        var e = new ProjectEditor(s);
        for (int i = 1; i <= 5; i++) { double x = i; e.Preview(q => CameraAim.LookAt(q, id, new(10 + x, 12))); }
        e.CancelPreview();
        Assert.Equal(s.Devices[id], e.State.Devices[id]);
        for (int i = 1; i <= 5; i++) { double x = i; e.Preview(q => CameraAim.LookAt(q, id, new(10 + x, 12))); }
        e.CommitPreview("Наведение камеры");
        Assert.NotEqual(s.Devices[id], e.State.Devices[id]);
        e.Undo();
        Assert.Equal(s.Devices[id], e.State.Devices[id]);
        Assert.Null(e.UndoTitle);
    }
}
