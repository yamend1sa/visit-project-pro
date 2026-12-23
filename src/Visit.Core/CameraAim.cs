namespace Visit.Core;

/// <summary>Наведение камеры: поворот, наклон и высота. Меняется только выбранная камера.</summary>
public static class CameraAim
{
    /// <summary>Дальше этого места точка взгляда на полу не считается, м.</summary>
    public const double Far = 100;
    /// <summary>Наибольшая высота, на которую камеру поднимают ручкой, м.</summary>
    public const double Highest = 50;

    /// <summary>Расстояние по полу до точки, куда направлена середина кадра, м; null — камера смотрит в горизонт, вверх или стоит на полу.</summary>
    public static double? Reach(double z, double tiltDeg)
    {
        if (z <= 0 || tiltDeg <= 0) return null;
        double reach = tiltDeg >= 90 ? 0 : z / Math.Tan(tiltDeg * Math.PI / 180);
        return reach <= Far ? reach : null;
    }

    /// <summary>Поворачивает камеру к точке плана.</summary>
    /// <param name="step">Шаг угла, градусы.</param>
    public static ProjectState Turn(ProjectState s, Guid id, Point2 to, double step = 1)
    {
        var d = s.Devices[id];
        return Angle(d, to, step) is { } angle ? Change(s, d, d with { RotationDeg = angle }) : s;
    }

    /// <summary>Наводит камеру на точку пола: меняются поворот и наклон.</summary>
    public static ProjectState LookAt(ProjectState s, Guid id, Point2 to, double step = 0.1)
    {
        var d = s.Devices[id];
        // Прямо под камерой направление не определено: остаётся прежний поворот.
        double angle = Angle(d, to, step) ?? d.RotationDeg, tilt = d.Z <= 0 ? d.Info.TiltDeg : Math.Round(Math.Atan2(d.Z, new Point2(d.X, d.Y).DistanceTo(to)) * 180 / Math.PI, 1);
        return Change(s, d, d with { RotationDeg = angle, Info = d.Info with { TiltDeg = tilt } });
    }

    /// <summary>Поднимает или опускает камеру. Поворот и наклон остаются прежними.</summary>
    public static ProjectState Lift(ProjectState s, Guid id, double z, double step = 0.1)
    {
        var d = s.Devices[id];
        return Change(s, d, d with { Z = Math.Clamp(Math.Round(Math.Round(z / step) * step, 2), 0, Math.Max(Highest, d.Z)) });
    }

    private static double? Angle(Device d, Point2 to, double step)
    {
        double dx = to.X - d.X, dy = to.Y - d.Y;
        if (Math.Sqrt(dx * dx + dy * dy) < 0.01) return null;
        double angle = Math.Round(Math.Round(Math.Atan2(dy, dx) * 180 / Math.PI / step) * step, 1);
        return (angle % 360 + 360) % 360;
    }

    private static ProjectState Change(ProjectState s, Device was, Device now) => now == was ? s : s with { Devices = s.Devices.SetItem(now.Id, now) };
}
