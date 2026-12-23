using System.Numerics;

namespace Visit.Core;

/// <summary>Уровни DORI по возрастанию плотности пикселей.</summary>
public enum ViewLevel { None, Detection, Observation, Recognition, Identification }

/// <summary>Камера как точка съёмки: положение, направление и объектив при выбранном фокусе.</summary>
/// <param name="Vfov">Угол по вертикали; null — неизвестен, ограничение снизу и сверху не учитывается.</param>
/// <param name="ResolutionX">Пикселей по ширине; null — плотность неизвестна.</param>
public sealed record CameraView(Guid Id, Point2 At, double Z, double RotationDeg, double TiltDeg, double Hfov, double? Vfov, double? ResolutionX, double? IrRange)
{
    /// <summary>Плотность на полосе известной ширины, пикс./м.</summary>
    public static double Density(double pixels, double stripMeters) => pixels / stripMeters;

    /// <summary>Ширина полосы обзора на расстоянии вдоль оси, м.</summary>
    public static double Strip(double hfovDeg, double distance) => 2 * distance * Math.Tan(hfovDeg * Math.PI / 360);

    /// <summary>Плотность в точке; NaN — точка в кадре, но разрешение неизвестно; null — точка вне кадра. Преграды не учитываются.</summary>
    public double? Frame(Point2 p, double height) => new Optics(this).Frame(p, height);
}

/// <summary>Камера с готовыми синусами и тангенсами: кадр проверяется для тысяч точек подряд.</summary>
public sealed class Optics(CameraView view)
{
    private readonly (double Sin, double Cos) _yaw = Math.SinCos(view.RotationDeg * Math.PI / 180), _tilt = Math.SinCos(view.TiltDeg * Math.PI / 180);
    private readonly double _side = Math.Tan(view.Hfov * Math.PI / 360);
    private readonly double? _up = view.Vfov is { } v ? Math.Tan(v * Math.PI / 360) : null;

    public CameraView View => view;

    /// <inheritdoc cref="CameraView.Frame"/>
    public double? Frame(Point2 p, double height)
    {
        double dx = p.X - view.At.X, dy = p.Y - view.At.Y, dz = height - view.Z;
        double along = dx * _yaw.Cos + dy * _yaw.Sin, side = dy * _yaw.Cos - dx * _yaw.Sin;
        double depth = along * _tilt.Cos - dz * _tilt.Sin, up = along * _tilt.Sin + dz * _tilt.Cos;
        if (depth <= 1e-6 || Math.Abs(side) > depth * _side + 1e-9) return null;
        if (_up is { } limit && Math.Abs(up) > depth * limit + 1e-9) return null;
        return view.ResolutionX is { } n ? CameraView.Density(n, 2 * depth * _side) : double.NaN;
    }

    /// <summary>Плотность в точке с учётом освещения, но не преград; null — точка не видна.</summary>
    /// <param name="least">Плотность, ниже которой точка считается невидимой.</param>
    public double? Bright(Point2 p, double height, bool dark, double least)
    {
        if (Frame(p, height) is not { } density || density < least - 1e-9) return null;
        return dark && !(view.IrRange is { } ir && Math.Sqrt(Math.Pow(view.At.DistanceTo(p), 2) + Math.Pow(view.Z - height, 2)) <= ir + 1e-9) ? null : density;
    }

    /// <summary>То же с учётом преград.</summary>
    public double? See(IReadOnlyList<Barrier> barriers, Point2 p, double height, bool dark, double least) =>
        Bright(p, height, dark, least) is { } density && !Coverage.Hidden(barriers, view.At, view.Z, p, height) ? density : null;
}

/// <summary>Преграда обзору: отрезок стены или контур.</summary>
public sealed record Barrier(IReadOnlyList<Point2> Points, bool IsLine, double Height, double Size);

/// <summary>Растр покрытия. Площади приведены к точной площади зоны.</summary>
/// <param name="Levels">Лучший уровень в ячейке; 255 — вне зоны, 254 — видно, но плотность неизвестна.</param>
/// <param name="Counts">Число камер, видящих ячейку.</param>
public sealed record CoverageMap(Point2 Origin, double Cell, int Columns, int Rows, byte[] Levels, byte[] Counts, double Area)
{
    public const byte Outside = 255, Unknown = 254;
    private double Share(Func<int, bool> test)
    {
        int all = 0, hit = 0;
        for (int i = 0; i < Levels.Length; i++) if (Levels[i] != Outside) { all++; if (test(i)) hit++; }
        return all == 0 ? 0 : (double)hit / all;
    }
    /// <summary>Объединение видимых частей, м².</summary>
    public double Covered => Area * Share(i => Counts[i] > 0);
    /// <summary>Часть, видимая двум и более камерам, м².</summary>
    public double Overlap => Area * Share(i => Counts[i] > 1);
    public double Blind => Area - Covered;
    public double Percent => Area > 0 ? 100 * Covered / Area : 0;
    /// <summary>Площадь, где достигнут уровень, м².</summary>
    public double AtLeast(ViewLevel l) => Area * Share(i => Levels[i] != Unknown && Levels[i] >= (byte)l && Counts[i] > 0);
}

/// <param name="Missing">Недостающие характеристики по камерам.</param>
public sealed record ZoneCoverage(PlanObject Zone, CoverageMap Map, IReadOnlyList<Device> Cameras, IReadOnlyList<(Device Camera, string What)> Missing);

public static class Coverage
{
    public static string LevelName(ViewLevel l) => l switch
    {
        ViewLevel.Detection => "Обнаружение", ViewLevel.Observation => "Наблюдение", ViewLevel.Recognition => "Распознавание", ViewLevel.Identification => "Идентификация", _ => "Ниже обнаружения",
    };

    public static double? Threshold(this ProjectState s, ViewLevel l) => l switch
    {
        ViewLevel.Detection => s.Get(RuleKey.DoriDetection), ViewLevel.Observation => s.Get(RuleKey.DoriObservation),
        ViewLevel.Recognition => s.Get(RuleKey.DoriRecognition), ViewLevel.Identification => s.Get(RuleKey.DoriIdentification), _ => 0,
    };

    /// <summary>Уровень по шкале профиля: старший из достигнутых порогов.</summary>
    public static ViewLevel Level(this ProjectState s, double density)
    {
        for (var l = ViewLevel.Identification; l > ViewLevel.None; l--) if (s.Threshold(l) is { } t && density >= t - 1e-9) return l;
        return ViewLevel.None;
    }

    /// <summary>Угол обзора при фокусе f: tg(угол/2)·f интерполируется между крайними положениями объектива.</summary>
    public static double? Angle(double? wide, double? tele, double? min, double? max, double? focal)
    {
        if (wide is not { } w) return null;
        if (min is not { } a || focal is not { } f || f <= a) return w;
        double Tan(double deg) => Math.Tan(deg * Math.PI / 360);
        double k = Tan(w) * a;
        if (tele is { } t && max is { } b && b > a) k += (Tan(t) * b - k) * Math.Clamp((f - a) / (b - a), 0, 1);
        return Math.Atan(k / f) * 360 / Math.PI;
    }

    public static (CameraView? View, IReadOnlyList<string> Missing) View(ProjectState s, Device d) => View(s.ModelOf(d), d.Id, new(d.X, d.Y), d.Z, d.RotationDeg, d.Info.TiltDeg, d.Info.FocalMm);

    public static (CameraView? View, IReadOnlyList<string> Missing) View(EquipmentModel? m, Guid id, Point2 at, double z, double rotation, double tilt, double? focal)
    {
        if (m is null) return (null, ["модель камеры"]);
        var missing = new List<string>();
        double? h = Angle(m[Param.HfovWide], m[Param.HfovTele], m[Param.FocalMin], m[Param.FocalMax], focal), v = Angle(m[Param.VfovWide], m[Param.VfovTele], m[Param.FocalMin], m[Param.FocalMax], focal);
        if (m[Param.ResolutionX] is null) missing.Add("разрешение");
        if (h is null) { missing.Add("угол обзора по горизонтали"); return (null, missing); }
        if (v is null && m[Param.ResolutionX] is { } rx && m[Param.ResolutionY] is { } ry) v = Math.Atan(Math.Tan(h.Value * Math.PI / 360) * ry / rx) * 360 / Math.PI;
        if (v is null) missing.Add("угол обзора по вертикали");
        return (new(id, at, z, rotation, tilt, h.Value, v, m[Param.ResolutionX], m[Param.IrRange]), missing);
    }

    /// <summary>Стены, колонны и препятствия этажа. Двери и окна считаются закрытыми.</summary>
    public static List<Barrier> Barriers(ProjectState s, Guid floor) =>
        [.. s.PlanObjects.Values.Where(o => o.FloorId == floor && o.Kind is PlanObjectKind.Wall or PlanObjectKind.Column or PlanObjectKind.Obstacle)
            .Select(o => new Barrier(o.Points, o.IsLine, o.Height, o.Size))];

    /// <summary>Закрыта ли точка: линия визирования проходит через преграду ниже её верха.</summary>
    public static bool Hidden(IReadOnlyList<Barrier> barriers, Point2 from, double z, Point2 to, double height)
    {
        double length = from.DistanceTo(to);
        if (length < 1e-9) return false;
        double At(double t) => z + (height - z) * t;
        foreach (var b in barriers)
        {
            if (Math.Min(z, height) >= b.Height - 1e-9) continue;
            if (b.IsLine)
            {
                // Камера, закреплённая на самой стене, ею не закрывается.
                if (Shapes.Intersect(from, to, b.Points[0], b.Points[1]) is { } t && t * length > b.Size / 2 + 0.02 && At(t) < b.Height - 1e-9) return true;
                continue;
            }
            foreach (var (p, q) in Shapes.Inside(b.Points, from, to))
                if (Math.Min(At(from.DistanceTo(p) / length), At(from.DistanceTo(q) / length)) < b.Height - 1e-9) return true;
        }
        return false;
    }

    /// <summary>Раскладывает зону на ячейки и для каждой находит лучший уровень и число камер.</summary>
    /// <param name="parts">Видимая часть каждой камеры: плотность в точке, NaN — неизвестна, null — не видно.</param>
    public static CoverageMap Map(ProjectState s, IReadOnlyList<Point2> zone, IReadOnlyList<Func<Point2, double?>> parts, double? cell = null)
    {
        double area = Shapes.Area(zone), size = cell ?? Math.Clamp(Math.Sqrt(area / 10000), 0.05, 5);
        double x0 = zone.Min(p => p.X), y0 = zone.Min(p => p.Y);
        int w = Math.Max(1, (int)Math.Ceiling((zone.Max(p => p.X) - x0) / size - 1e-9)), h = Math.Max(1, (int)Math.Ceiling((zone.Max(p => p.Y) - y0) / size - 1e-9));
        var levels = new byte[w * h];
        var counts = new byte[w * h];
        double?[] limits = [0, .. Enumerable.Range(1, 4).Select(i => s.Threshold((ViewLevel)i))];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                Point2 p = new(x0 + (x + 0.5) * size, y0 + (y + 0.5) * size);
                int i = y * w + x;
                if (!Shapes.Contains(zone, p)) { levels[i] = CoverageMap.Outside; continue; }
                double best = -1;
                bool unknown = false;
                foreach (var part in parts)
                {
                    if (part(p) is not { } d) continue;
                    if (counts[i] < 250) counts[i]++;
                    if (double.IsNaN(d)) unknown = true; else best = Math.Max(best, d);
                }
                if (best < 0) { levels[i] = unknown ? CoverageMap.Unknown : (byte)0; continue; }
                for (byte l = 4; l > 0; l--) if (limits[l] is { } t && best >= t - 1e-9) { levels[i] = l; break; }
            }
        });
        return new(new(x0, y0), size, w, h, levels, counts, area);
    }

    /// <summary>Покрытие зоны всеми действующими камерами этажа.</summary>
    public static ZoneCoverage Of(ProjectState s, PlanObject zone, double? cell = null)
    {
        var barriers = Barriers(s, zone.FloorId);
        var missing = new List<(Device, string)>();
        var used = new List<Device>();
        var parts = new List<Func<Point2, double?>>();
        foreach (var d in s.Devices.Values.Where(d => d.Type == DeviceType.Camera && d.FloorId == zone.FloorId && d.IsActive()).OrderBy(d => d.Number))
        {
            var (view, lack) = View(s, d);
            missing.AddRange(lack.Select(x => (d, x)));
            if (view is null) continue;
            if (zone.Dark && view.IrRange is null) missing.Add((d, "дальность подсветки"));
            used.Add(d);
            double least = s.Threshold(ViewLevel.Detection) ?? 0;
            var optics = new Optics(view);
            parts.Add(p => optics.See(barriers, p, zone.Height, zone.Dark, least));
        }
        return new(zone, Map(s, zone.Points, parts, cell), used, missing);
    }

    /// <summary>Сетка обзора этажа для показа на плане.</summary>
    public static CoverageMap? Floor(ProjectState s, Guid floor, double height, int maxCells, Guid? only = null)
    {
        var views = s.Devices.Values.Where(d => d.Type == DeviceType.Camera && d.FloorId == floor && d.IsActive() && (only is null || d.Id == only)).Select(d => View(s, d).View).OfType<CameraView>().ToList();
        if (views.Count == 0) return null;
        double least = s.Threshold(ViewLevel.Detection) ?? 25;
        double Reach(CameraView c) => c.ResolutionX is { } n ? Math.Min(200, n / least / CameraView.Strip(c.Hfov, 1) / Math.Max(0.2, Math.Cos(c.Hfov * Math.PI / 360))) : 20;
        double x0 = views.Min(c => c.At.X - Reach(c)), x1 = views.Max(c => c.At.X + Reach(c)), y0 = views.Min(c => c.At.Y - Reach(c)), y1 = views.Max(c => c.At.Y + Reach(c));
        // Обзор показывается в пределах начерченного объекта, если он есть.
        var drawn = s.PlanObjects.Values.Where(o => o.FloorId == floor).SelectMany(o => o.Points).ToList();
        if (s.PlanOf(floor) is { } plan) { var (a, b) = plan.Bounds(); drawn.Add(a); drawn.Add(b); }
        if (drawn.Count > 1) (x0, x1, y0, y1) = (Math.Max(x0, drawn.Min(p => p.X)), Math.Min(x1, drawn.Max(p => p.X)), Math.Max(y0, drawn.Min(p => p.Y)), Math.Min(y1, drawn.Max(p => p.Y)));
        if (x1 - x0 < 0.1 || y1 - y0 < 0.1) return null;
        var barriers = Barriers(s, floor);
        Point2[] box = [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
        return Map(s, box, [.. views.Select(c => new Optics(c)).Select<Optics, Func<Point2, double?>>(c => p => c.See(barriers, p, height, false, least))], Math.Max(0.1, Math.Sqrt((x1 - x0) * (y1 - y0) / maxCells)));
    }
}

/// <summary>Какие ячейки зоны открыты из каждой точки установки. От модели камеры это не зависит, поэтому для сравнения моделей считается один раз.</summary>
public sealed class ZoneSight
{
    internal List<Barrier> Barriers { get; }
    internal List<Point2> Cells { get; }
    internal List<Point2> Points { get; }
    internal int[][] Open { get; }

    public ZoneSight(ProjectState s, PlanObject zone, double height)
    {
        Barriers = Coverage.Barriers(s, zone.FloorId);
        Cells = CameraPlanner.Cells(zone.Points, Math.Max(0.1, Math.Sqrt(Shapes.Area(zone.Points) / 700)));
        Points = [.. CameraPlanner.Positions(zone.Points)];
        Open = new int[Points.Count][];
        Parallel.For(0, Points.Count, n => Open[n] = [.. Enumerable.Range(0, Cells.Count).Where(i => !Coverage.Hidden(Barriers, Points[n], height, Cells[i], zone.Height))]);
    }
}

public sealed record CameraPlace(Point2 At, double Z, double RotationDeg, double TiltDeg, double? FocalMm);

/// <summary>Вариант расстановки одной модели в одной зоне.</summary>
/// <param name="Cost">Закупочная стоимость камер; null — цена модели не задана.</param>
public sealed record LayoutVariant(EquipmentModel Model, IReadOnlyList<CameraPlace> Cameras, CoverageMap Map, double EnoughPercent, double? Cost, IReadOnlyList<string> Missing);

/// <summary>Оценка модели для зоны с обоснованием.</summary>
/// <param name="Fits">null — данных не хватает.</param>
public sealed record ModelVerdict(EquipmentModel Model, bool? Fits, double? Density, double? FocalMm, IReadOnlyList<string> Reasons, IReadOnlyList<string> Missing);

/// <summary>Подбор и расстановка камер по правилам, без ИИ.</summary>
public static class CameraPlanner
{
    /// <summary>Проверяет модели по расстоянию, освещению и назначению зоны.</summary>
    public static IReadOnlyList<ModelVerdict> Evaluate(ProjectState s, IEnumerable<EquipmentModel> models, ViewLevel purpose, double distance, bool dark)
    {
        if (!(distance > 0)) throw new DomainException("Расстояние до объекта должно быть больше нуля.");
        return [.. models.Where(m => m.Type == DeviceType.Camera).Select(One).OrderBy(v => v.Fits switch { true => 0, null => 1, _ => 2 }).ThenBy(v => v.Model[Param.PurchasePrice] ?? double.MaxValue).ThenBy(v => v.Model.Title, StringComparer.CurrentCulture)];

        ModelVerdict One(EquipmentModel m)
        {
            var reasons = new List<string>();
            var missing = new List<string>();
            bool? fits = true;
            double? focal = m[Param.FocalMax] ?? m[Param.FocalMin], density = null;
            double? angle = Coverage.Angle(m[Param.HfovWide], m[Param.HfovTele], m[Param.FocalMin], m[Param.FocalMax], focal);
            if (m[Param.ResolutionX] is null) missing.Add("разрешение");
            if (angle is null) missing.Add("угол обзора");
            if (s.Threshold(purpose) is not { } need) missing.Add($"порог «{Coverage.LevelName(purpose)}» в профиле");
            else if (m[Param.ResolutionX] is { } pixels && angle is { } a)
            {
                density = CameraView.Density(pixels, CameraView.Strip(a, distance));
                bool ok = density >= need - 1e-9;
                reasons.Add($"{density:0} пикс./м на {distance:0.##} м{(focal is { } f ? $" при {f:0.##} мм" : "")}: для «{Coverage.LevelName(purpose)}» нужно {need:0.##}");
                if (!ok) fits = false;
            }
            if (dark)
            {
                if (m[Param.IrRange] is not { } ir) missing.Add("дальность подсветки");
                else { reasons.Add($"подсветка {ir:0.##} м {(ir >= distance ? "достаёт" : "не достаёт")} до {distance:0.##} м"); if (ir < distance) fits = false; }
            }
            else reasons.Add("зона освещена, подсветка не требуется");
            if (missing.Count > 0 && fits == true) fits = null;
            return new(m, fits, density, focal, reasons, missing);
        }
    }

    /// <summary>
    /// Самые дешёвые из камер с одинаковым обзором: расстановка у них совпадёт. В каталоге поставщика таких камер десятки, и перебирать все незачем.
    /// </summary>
    public static IEnumerable<EquipmentModel> Cheapest(IEnumerable<EquipmentModel> models) => models.Where(m => m.Type == DeviceType.Camera && m[Param.ResolutionX] is not null && m[Param.HfovWide] is not null)
        .GroupBy(m => (m[Param.ResolutionX], Near(m[Param.HfovWide]), Near(m[Param.HfovTele]), Near(m[Param.VfovWide]), m[Param.FocalMin], m[Param.FocalMax], m[Param.IrRange] is { } r ? Math.Floor(r / 20) : -1))
        .Select(g => g.MinBy(m => m[Param.PurchasePrice] ?? double.MaxValue)!);
    private static double? Near(double? angle) => angle is { } a ? Math.Round(a / 5) : null;

    /// <summary>
    /// Расставляет камеры по углам и сторонам зоны: каждый шаг добавляет положение с наибольшей новой площадью нужной плотности.
    /// </summary>
    /// <param name="goalPercent">Нужная доля зоны с плотностью по назначению.</param>
    /// <param name="sight">Готовая видимость для этой зоны и высоты, если сравнивается несколько моделей.</param>
    public static LayoutVariant Place(ProjectState s, PlanObject zone, EquipmentModel model, double height, double goalPercent, int maxCameras, ZoneSight? sight = null)
    {
        if (zone.Kind != PlanObjectKind.Zone) throw new DomainException("Выделите зону наблюдения.");
        double least = s.Threshold(ViewLevel.Detection) ?? 0;
        if (s.Threshold(zone.Purpose) is not { } need) throw new DomainException($"В профиле правил не задан порог «{Coverage.LevelName(zone.Purpose)}».");
        var (sample, missing) = Coverage.View(model, default, default, height, 0, 0, null);
        if (sample?.ResolutionX is null) throw new DomainException($"Для расстановки не хватает характеристик «{model.Title}»: {string.Join(", ", missing)}.");
        if (zone.Dark && sample.IrRange is null) throw new DomainException($"Зона без освещения: у «{model.Title}» не задана дальность подсветки.");
        sight ??= new ZoneSight(s, zone, height);
        double area = Shapes.Area(zone.Points);
        var (cells, points) = (sight.Cells, sight.Points);
        double[] tilts = [10, 20, 35, 50];
        double?[] lens = model[Param.FocalMax] is { } b && model[Param.FocalMin] is { } a && b > a ? [a, (a + b) / 2, b] : [model[Param.FocalMin]];
        var seen = new System.Collections.Concurrent.ConcurrentBag<(int Order, CameraPlace Place, ulong[] Sees)>();
        Parallel.For(0, points.Count * 24, n =>
        {
            var at = points[n / 24];
            double rotation = n % 24 * 15;
            for (int t = 0; t < tilts.Length; t++)
                for (int f = 0; f < lens.Length; f++)
                {
                    var view = new Optics(Coverage.View(model, default, at, height, rotation, tilts[t], lens[f]).View!);
                    ulong[]? sees = null;
                    foreach (int i in sight.Open[n / 24])
                        if (view.Bright(cells[i], zone.Height, zone.Dark, need) is not null) (sees ??= new ulong[(cells.Count + 63) / 64])[i / 64] |= 1UL << (i % 64);
                    if (sees is not null) seen.Add((n * 100 + t * 10 + f, new(at, height, rotation, tilts[t], lens[f]), sees));
                }
        });
        var candidates = seen.OrderBy(x => x.Order).Select(x => (x.Place, x.Sees)).ToList();

        var done = new ulong[(cells.Count + 63) / 64];
        int Gain(ulong[] sees) { int n = 0; for (int i = 0; i < sees.Length; i++) n += BitOperations.PopCount(sees[i] & ~done[i]); return n; }
        int covered = 0;
        var chosen = new List<CameraPlace>();
        while (chosen.Count < maxCameras && covered < cells.Count * goalPercent / 100 - 1e-9 && candidates.Count > 0)
        {
            var best = candidates.MaxBy(c => Gain(c.Sees));
            int gain = Gain(best.Sees);
            if (gain < Math.Max(1, cells.Count * 0.01)) break;
            for (int i = 0; i < done.Length; i++) done[i] |= best.Sees[i];
            covered += gain;
            chosen.Add(best.Place);
        }
        var views = chosen.Select(p => new Optics(Coverage.View(model, default, p.At, p.Z, p.RotationDeg, p.TiltDeg, p.FocalMm).View!)).ToList();
        var map = Coverage.Map(s, zone.Points, [.. views.Select<Optics, Func<Point2, double?>>(v => p => v.See(sight.Barriers, p, zone.Height, zone.Dark, least))]);
        return new(model, chosen, map, area > 0 ? 100 * map.AtLeast(zone.Purpose) / area : 0, model[Param.PurchasePrice] * chosen.Count, missing);
    }

    internal static List<Point2> Cells(IReadOnlyList<Point2> zone, double cell)
    {
        var list = new List<Point2>();
        for (double y = zone.Min(p => p.Y) + cell / 2; y < zone.Max(p => p.Y); y += cell)
            for (double x = zone.Min(p => p.X) + cell / 2; x < zone.Max(p => p.X); x += cell)
                if (Shapes.Contains(zone, new(x, y))) list.Add(new(x, y));
        return list;
    }

    // Углы и точки сторон с шагом не больше 6 м, отступ внутрь 0,1 м.
    internal static IEnumerable<Point2> Positions(IReadOnlyList<Point2> zone)
    {
        for (int i = 0; i < zone.Count; i++)
        {
            Point2 a = zone[i], b = zone[(i + 1) % zone.Count];
            double length = a.DistanceTo(b);
            int n = Math.Clamp((int)Math.Ceiling(length / 6), 1, 12);
            for (int k = 0; k < n; k++)
            {
                Point2 p = new(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n);
                foreach (var (dx, dy) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1), (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (Shapes.Contains(zone, new(p.X + dx * 0.1, p.Y + dy * 0.1))) { yield return new(p.X + dx * 0.1, p.Y + dy * 0.1); break; }
            }
        }
    }
}

/// <param name="Dbm">Уровень; null — оценить нельзя.</param>
/// <param name="Measured">Значение измерено или введено инженером, а не рассчитано.</param>
/// <param name="Ok">null — порог не задан или уровень неизвестен.</param>
public sealed record WifiResult(PlanObject Point, double? Dbm, bool Measured, bool? Ok, string? Source, IReadOnlyList<string> Missing);

/// <summary>Оценка покрытия Wi-Fi в контрольных точках.</summary>
public static class Wifi
{
    public static WifiResult At(ProjectState s, PlanObject point)
    {
        double? limit = s.Get(RuleKey.WifiThreshold);
        if (point.MeasuredDbm is { } m) return new(point, m, true, limit is { } t0 ? m >= t0 - 1e-9 : null, "измерение", limit is null ? ["порог сигнала в профиле"] : []);
        var missing = new List<string>();
        (double Dbm, string Name)? best = null;
        double? exponent = s.Get(RuleKey.WifiExponent), loss = s.Get(RuleKey.WifiWallLoss);
        if (exponent is null) missing.Add("показатель затухания");
        if (loss is null) missing.Add("затухание в стене");
        var points = s.Devices.Values.Where(d => d.Type == DeviceType.AccessPoint && d.FloorId == point.FloorId && d.IsActive()).ToList();
        if (points.Count == 0) missing.Add("точка доступа на этаже");
        foreach (var d in points)
        {
            var model = s.ModelOf(d);
            var lack = new[] { Param.TxPowerDbm, Param.GainDbi, Param.FrequencyMhz }.Where(p => model?[p] is null).Select(Params.Name).ToList();
            if (lack.Count > 0) { missing.Add($"{d.Name}: {string.Join(", ", lack).ToLowerInvariant()}"); continue; }
            if (exponent is not { } n || loss is not { } wall) continue;
            Point2 from = new(d.X, d.Y), to = point.Points[0];
            double distance = Math.Max(1, Math.Sqrt(Math.Pow(from.DistanceTo(to), 2) + Math.Pow(d.Z - point.Height, 2)));
            int walls = s.PlanObjects.Values.Count(o => o.FloorId == point.FloorId && o.Kind == PlanObjectKind.Wall && Shapes.Intersect(from, to, o.Points[0], o.Points[1]) is not null);
            double dbm = model![Param.TxPowerDbm]!.Value + model[Param.GainDbi]!.Value - (20 * Math.Log10(model[Param.FrequencyMhz]!.Value) - 27.55) - 10 * n * Math.Log10(distance) - walls * wall;
            if (best is null || dbm > best.Value.Dbm) best = (dbm, d.Name);
        }
        if (limit is null) missing.Add("порог сигнала в профиле");
        return new(point, best?.Dbm, false, best is { } b && limit is { } t ? b.Dbm >= t - 1e-9 : null, best is { } x ? $"оценка от «{x.Name}»" : null, missing);
    }
}
