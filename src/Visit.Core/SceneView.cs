namespace Visit.Core;

/// <summary>Точка и направление взгляда на сцену.</summary>
/// <param name="Look">Единичный вектор вдоль оси взгляда.</param>
/// <param name="Hfov">Полный угол по горизонтали, °.</param>
/// <param name="Aspect">Ширина кадра к высоте.</param>
public sealed record ScenePose(Point3 Eye, Point3 Look, Point3 Up, double Hfov, double Aspect)
{
    public Point3 Right => Look.Cross(Up);

    /// <summary>Положение точки в кадре: от −1 до 1 слева направо и снизу вверх, и глубина вдоль оси; null — точка позади.</summary>
    public (double X, double Y, double Depth)? Project(Point3 p)
    {
        var v = p - Eye;
        double depth = v.Dot(Look), half = Math.Tan(Hfov * Math.PI / 360);
        return depth < 1e-6 ? null : (v.Dot(Right) / depth / half, v.Dot(Up) / depth / half * Aspect, depth);
    }

    /// <summary>Луч через точку кадра.</summary>
    public Point3 Ray(double x, double y)
    {
        double half = Math.Tan(Hfov * Math.PI / 360);
        return (Look + Right * (x * half) + Up * (y * half / Aspect)).Unit;
    }

    /// <summary>
    /// Расчётный вид с камеры: те же положение, поворот, наклон и углы, что и в расчёте обзора.
    /// Наблюдатель стоит в точке камеры, прогулки нет.
    /// </summary>
    public static ScenePose Of(CameraView c, double floorElevation)
    {
        var look = Scene3D.Direction(c.RotationDeg, c.TiltDeg);
        var right = look.Cross(new(0, 0, 1)) is { Length: > 1e-9 } r ? r.Unit : Scene3D.Direction(c.RotationDeg + 90);
        // Без вертикального угла кадр показывается 16 : 9, об этом сообщает подпись.
        double aspect = c.Vfov is { } v ? Math.Tan(c.Hfov * Math.PI / 360) / Math.Tan(v * Math.PI / 360) : 16.0 / 9;
        return new(Scene3D.At(c.At, floorElevation + c.Z), look, right.Cross(look), c.Hfov, aspect);
    }
}

/// <summary>Осмотр модели снаружи: поворот вокруг точки, сдвиг и приближение. С проектом не связан.</summary>
/// <param name="YawDeg">Направление на наблюдателя в плане, ° против часовой стрелки.</param>
/// <param name="PitchDeg">Высота наблюдателя над горизонтом, °.</param>
public sealed record Orbit(Point3 Target, double Distance, double YawDeg, double PitchDeg)
{
    public const double Hfov = 50;

    public ScenePose Pose(double aspect)
    {
        var (sy, cy) = Math.SinCos(YawDeg * Math.PI / 180);
        var (sp, cp) = Math.SinCos(PitchDeg * Math.PI / 180);
        Point3 back = new(cy * cp, sy * cp, sp), right = new(-sy, cy, 0);
        return new(Target + back * Distance, back * -1, back.Cross(right), Hfov, aspect);
    }

    public Orbit Rotate(double yaw, double pitch) => this with { YawDeg = (YawDeg + yaw) % 360, PitchDeg = Math.Clamp(PitchDeg + pitch, -89, 89) };

    /// <summary>Сдвиг модели вслед за указателем: доли ширины и высоты кадра, вниз — положительные.</summary>
    public Orbit Pan(double dx, double dy, double aspect)
    {
        var p = Pose(aspect);
        double width = 2 * Distance * Math.Tan(Hfov * Math.PI / 360);
        return this with { Target = Target - p.Right * (dx * width) + p.Up * (dy * width / aspect) };
    }

    /// <summary>Приближение к точке под указателем: она остаётся на месте.</summary>
    public Orbit Zoom(double factor, double x, double y, double aspect)
    {
        double next = Math.Clamp(Distance * factor, 0.2, 5000), k = 1 - next / Distance;
        var p = Pose(aspect);
        double half = Distance * Math.Tan(Hfov * Math.PI / 360);
        return this with { Distance = next, Target = Target + (p.Right * (x * half) + p.Up * (y * half / aspect)) * k };
    }

    /// <summary>Показать область целиком с прежнего направления.</summary>
    public Orbit Fit(Point3 min, Point3 max, double aspect)
    {
        double radius = Math.Max((max - min).Length / 2, 0.2), half = Hfov * Math.PI / 360;
        if (aspect > 1) half = Math.Atan(Math.Tan(half) / aspect);
        var o = this with { Target = (min + max) * 0.5, Distance = radius / Math.Sin(half) };
        // Шар вокруг плоского здания велик: расстояние уточняется по углам габарита.
        var corners = (from x in new[] { min.X, max.X } from y in new[] { min.Y, max.Y } from z in new[] { min.Z, max.Z } select new Point3(x, y, z)).ToList();
        for (int i = 0; i < 12; i++)
        {
            var pose = o.Pose(aspect);
            double size = corners.Max(p => pose.Project(p) is { } q ? Math.Max(Math.Abs(q.X), Math.Abs(q.Y)) : 2);
            o = o with { Distance = Math.Max(0.2, o.Distance * Math.Clamp(size / 0.9, 0.7, 1.3)) };
        }
        return o;
    }
}
