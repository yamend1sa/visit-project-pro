using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Перевод координат плана в метры этажа, калибровка и поворот подложки.</summary>
public static class PlanGeometry
{
    public static Point2 ToWorld(this Plan p, Point2 u)
    {
        var (sin, cos) = SinCos(p.RotationDeg);
        double x = u.X * p.MetersPerUnit, y = u.Y * p.MetersPerUnit;
        return new(cos * x - sin * y + p.OffsetX, sin * x + cos * y + p.OffsetY);
    }

    public static Point2 ToPlan(this Plan p, Point2 w)
    {
        var (sin, cos) = SinCos(p.RotationDeg);
        double x = w.X - p.OffsetX, y = w.Y - p.OffsetY;
        return new((cos * x + sin * y) / p.MetersPerUnit, (cos * y - sin * x) / p.MetersPerUnit);
    }

    /// <summary>Габариты повёрнутой подложки в метрах.</summary>
    public static (Point2 Min, Point2 Max) Bounds(this Plan p)
    {
        Point2[] c = [p.ToWorld(new(0, 0)), p.ToWorld(new(p.Width, 0)), p.ToWorld(new(0, p.Height)), p.ToWorld(new(p.Width, p.Height))];
        return (new(c.Min(q => q.X), c.Min(q => q.Y)), new(c.Max(q => q.X), c.Max(q => q.Y)));
    }

    /// <summary>
    /// Задаёт масштаб по двум точкам. Устройства и трассы остаются на тех же местах чертежа,
    /// их метрические координаты пересчитываются; высоты не меняются.
    /// </summary>
    public static ProjectState Calibrate(ProjectState s, Guid planId, Point2 a, Point2 b, double meters)
    {
        ValidLength(meters);
        double units = a.DistanceTo(b);
        if (units < 1e-6) throw new DomainException("Точки калибровки совпадают. Укажите две разные точки.");
        var old = s.Plans[planId];
        return Remap(s, old, old with { MetersPerUnit = meters / units, Calibration = new(a, b, meters) });
    }

    /// <summary>Масштаб чертежа 1:N с известной шириной листа. Лист должен быть загружен целиком, без полей сканера.</summary>
    public static ProjectState SetDrawingScale(ProjectState s, Guid planId, double denominator, double sheetWidthMm)
    {
        if (!(double.IsFinite(denominator) && denominator > 0 && double.IsFinite(sheetWidthMm) && sheetWidthMm > 0))
            throw new DomainException("Масштаб и ширина листа должны быть больше нуля.");
        return Calibrate(s, planId, new(0, 0), new(s.Plans[planId].Width, 0), denominator * sheetWidthMm / 1000);
    }

    /// <summary>Р02: наибольшее допустимое расхождение по контрольному размеру, %. Ровно 1 % допустим.</summary>
    public const double ScaleTolerancePercent = 1;

    public static double Measured(this Plan p, ScaleCheck c) => c.A.DistanceTo(c.B) * p.MetersPerUnit;

    /// <summary>Расхождение в процентах от заданного размера, без округления.</summary>
    public static double Deviation(this Plan p, ScaleCheck c) => 100 * Math.Abs(p.Measured(c) - c.LengthMeters) / c.LengthMeters;

    // Поправка снимает только погрешность двоичных дробей: 10,10 м против 10 м — это ровно 1 %.
    public static bool IsOutOfTolerance(this Plan p, ScaleCheck c) => p.Deviation(c) > ScaleTolerancePercent + 1e-9;

    public static (ProjectState State, Guid CheckId) AddCheck(ProjectState s, Guid planId, Point2 a, Point2 b, double meters)
    {
        if (s.Plans[planId].Calibration is null) throw new DomainException("Сначала задайте масштаб, затем сверяйте его контрольными размерами.");
        if (a.DistanceTo(b) < 1e-6) throw new DomainException("Точки контрольного размера совпадают. Укажите две разные точки.");
        var check = new ScaleCheck(Guid.NewGuid(), a, b, ValidLength(meters));
        return (WithChecks(s, planId, c => c.Add(check)), check.Id);
    }

    public static ProjectState SetCheckLength(ProjectState s, Guid planId, Guid checkId, double meters) =>
        WithChecks(s, planId, checks => [.. checks.Select(c => c.Id == checkId ? c with { LengthMeters = ValidLength(meters) } : c)]);

    public static ProjectState DeleteCheck(ProjectState s, Guid planId, Guid checkId) =>
        WithChecks(s, planId, checks => checks.RemoveAll(c => c.Id == checkId));

    private static ProjectState WithChecks(ProjectState s, Guid planId, Func<ImmutableArray<ScaleCheck>, ImmutableArray<ScaleCheck>> change) =>
        s with { Plans = s.Plans.SetItem(planId, s.Plans[planId] with { Checks = change(s.Plans[planId].Checks) }) };

    private static double ValidLength(double meters) =>
        double.IsFinite(meters) && meters > 0 ? meters : throw new DomainException("Известный размер должен быть больше нуля.");

    /// <summary>Поворачивает подложку вместе с расставленными объектами. Длины не меняются.</summary>
    public static ProjectState Rotate(ProjectState s, Guid planId, double deltaDeg)
    {
        var old = s.Plans[planId];
        double angle = ((old.RotationDeg + deltaDeg) % 360 + 360) % 360;
        var turned = old with { RotationDeg = angle, OffsetX = 0, OffsetY = 0 };
        var min = turned.Bounds().Min;
        return Remap(s, old, turned with { OffsetX = -min.X, OffsetY = -min.Y });
    }

    private static ProjectState Remap(ProjectState s, Plan from, Plan to)
    {
        Point2 Map(double x, double y) => to.ToWorld(from.ToPlan(new(x, y)));
        double turn = to.RotationDeg - from.RotationDeg;

        var devices = s.Devices.ToBuilder();
        foreach (var d in s.Devices.Values.Where(d => d.FloorId == from.FloorId))
        {
            var p = Map(d.X, d.Y);
            devices[d.Id] = d with { X = p.X, Y = p.Y, RotationDeg = ((d.RotationDeg + turn) % 360 + 360) % 360 };
        }
        var nodes = s.Nodes.ToBuilder();
        foreach (var n in s.Nodes.Values.Where(n => n.FloorId == from.FloorId))
        {
            var p = Map(n.X, n.Y);
            nodes[n.Id] = n with { X = p.X, Y = p.Y };
        }
        var objects = s.PlanObjects.ToBuilder();
        foreach (var o in s.PlanObjects.Values.Where(o => o.FloorId == from.FloorId)) objects[o.Id] = o with { Points = [.. o.Points.Select(p => Map(p.X, p.Y))] };
        return s with { PlanObjects = objects.ToImmutable(), Plans = s.Plans.SetItem(to.Id, to), Devices = devices.ToImmutable(), Nodes = nodes.ToImmutable() };
    }

    // Для углов, кратных 90°, значения точные, чтобы повторные повороты не накапливали погрешность.
    private static (double Sin, double Cos) SinCos(double deg) => deg switch
    {
        0 => (0, 1), 90 => (1, 0), 180 => (0, -1), 270 => (-1, 0),
        _ => Math.SinCos(deg * Math.PI / 180),
    };
}
