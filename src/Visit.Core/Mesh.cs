namespace Visit.Core;

/// <summary>Точка объёмной сцены, м. X — вправо по плану, Y — вверх по плану (на плане ось направлена вниз), Z — отметка.</summary>
public readonly record struct Point3(double X, double Y, double Z)
{
    public static Point3 operator +(Point3 a, Point3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3 operator -(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3 operator *(Point3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Dot(Point3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Point3 Cross(Point3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    // Готовый вывод записи печатал бы Unit внутри Unit без конца.
    public override string ToString() => $"({X:0.###}; {Y:0.###}; {Z:0.###})";
    public Point3 Unit => Length < 1e-12 ? new(0, 0, 1) : this * (1 / Length);
}

/// <summary>Треугольники одного цвета. Лицевая сторона — против часовой стрелки.</summary>
/// <param name="Color">Цвет #RRGGBB или #AARRGGBB.</param>
public sealed record Mesh(string Color, Point3[] Points, int[] Triangles)
{
    /// <summary>Полупрозрачная заливка: видна с обеих сторон и не мешает выбору предметов.</summary>
    public bool IsClear => Color.Length == 9;

    /// <summary>Объём замкнутой фигуры; положительный, если грани обращены наружу.</summary>
    public double Volume()
    {
        double sum = 0;
        for (int i = 0; i < Triangles.Length; i += 3) sum += Points[Triangles[i]].Dot(Points[Triangles[i + 1]].Cross(Points[Triangles[i + 2]]));
        return sum / 6;
    }

    /// <summary>Расстояние до ближайшей лицевой грани вдоль луча; null — луч не попал.</summary>
    public double? Hit(Point3 from, Point3 direction)
    {
        double best = double.PositiveInfinity;
        for (int i = 0; i < Triangles.Length; i += 3)
        {
            Point3 a = Points[Triangles[i]], u = Points[Triangles[i + 1]] - a, v = Points[Triangles[i + 2]] - a, p = direction.Cross(v);
            double det = u.Dot(p);
            if (det < 1e-14) continue;
            var t = from - a;
            double x = t.Dot(p) / det;
            if (x is < -1e-9 or > 1 + 1e-9) continue;
            var q = t.Cross(u);
            double y = direction.Dot(q) / det;
            if (y < -1e-9 || x + y > 1 + 1e-9) continue;
            double d = v.Dot(q) / det;
            if (d > 1e-6 && d < best) best = d;
        }
        return double.IsInfinity(best) ? null : best;
    }
}

/// <summary>Собирает фигуры сцены: призмы, бруски, трубки.</summary>
public sealed class MeshBuilder(string color)
{
    private readonly List<Point3> _p = [];
    private readonly List<int> _t = [];

    public bool IsEmpty => _t.Count == 0;
    public Mesh Build() => new(color, [.. _p], [.. _t]);

    public MeshBuilder Quad(Point3 a, Point3 b, Point3 c, Point3 d)
    {
        int n = _p.Count;
        _p.AddRange([a, b, c, d]);
        _t.AddRange([n, n + 1, n + 2, n, n + 2, n + 3]);
        return this;
    }

    public MeshBuilder Triangle(Point3 a, Point3 b, Point3 c)
    {
        int n = _p.Count;
        _p.AddRange([a, b, c]);
        _t.AddRange([n, n + 1, n + 2]);
        return this;
    }

    /// <summary>Брусок по середине и трём взаимно перпендикулярным полуосям.</summary>
    public MeshBuilder Box(Point3 c, Point3 u, Point3 v, Point3 w)
    {
        if (u.Cross(v).Dot(w) < 0) w *= -1;
        foreach (var (a, b, n) in new[] { (u, v, w), (v, w, u), (w, u, v) })
        {
            Quad(c + n - a - b, c + n + a - b, c + n + a + b, c + n - a + b);
            Quad(c - n - a - b, c - n - a + b, c - n + a + b, c - n + a - b);
        }
        return this;
    }

    /// <summary>Вертикальная призма по контуру плана.</summary>
    public MeshBuilder Prism(IReadOnlyList<Point2> outline, double bottom, double top)
    {
        var ring = Ring(outline);
        for (int i = 0; i < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            Quad(new(a.X, a.Y, bottom), new(b.X, b.Y, bottom), new(b.X, b.Y, top), new(a.X, a.Y, top));
        }
        foreach (var (a, b, c) in Ears(ring))
        {
            Triangle(new(a.X, a.Y, top), new(b.X, b.Y, top), new(c.X, c.Y, top));
            Triangle(new(a.X, a.Y, bottom), new(c.X, c.Y, bottom), new(b.X, b.Y, bottom));
        }
        return this;
    }

    /// <summary>Горизонтальная площадка по контуру плана лицом вверх.</summary>
    public MeshBuilder Area(IReadOnlyList<Point2> outline, double z)
    {
        foreach (var (a, b, c) in Ears(Ring(outline))) Triangle(new(a.X, a.Y, z), new(b.X, b.Y, z), new(c.X, c.Y, z));
        return this;
    }

    /// <summary>Полоса контура: видимая граница помещения или зоны.</summary>
    public MeshBuilder Border(IReadOnlyList<Point2> outline, double z, double width, double height)
    {
        for (int i = 0; i < outline.Count; i++)
        {
            Point3 a = new(outline[i].X, -outline[i].Y, z), b = new(outline[(i + 1) % outline.Count].X, -outline[(i + 1) % outline.Count].Y, z);
            Bar(a, b, width, height);
        }
        return this;
    }

    /// <summary>Горизонтальный или наклонный брусок между точками.</summary>
    public MeshBuilder Bar(Point3 a, Point3 b, double width, double height)
    {
        var axis = b - a;
        if (axis.Length < 1e-9) return this;
        var (side, up) = Across(axis.Unit);
        return Box((a + b) * 0.5, axis * 0.5, side * (width / 2), up * (height / 2));
    }

    /// <summary>Трубка между точками с торцами.</summary>
    public MeshBuilder Tube(Point3 a, Point3 b, double radius, int sides)
    {
        var axis = b - a;
        if (axis.Length < 1e-9) return this;
        var d = axis.Unit;
        var (e1, up) = Across(d);
        var e2 = d.Cross(e1);
        Point3 At(int i) { var (sin, cos) = Math.SinCos(2 * Math.PI * i / sides); return (e1 * cos + e2 * sin) * radius; }
        for (int i = 0; i < sides; i++)
        {
            Point3 p = At(i), q = At((i + 1) % sides);
            Quad(a + p, a + q, b + q, b + p);
            Triangle(b, b + p, b + q);
            Triangle(a, a + q, a + p);
        }
        return this;
    }

    /// <summary>Поперечные оси направления: горизонтальная и та, что смотрит вверх.</summary>
    private static (Point3 Side, Point3 Up) Across(Point3 d)
    {
        var side = Math.Abs(d.Z) > 1 - 1e-9 ? new Point3(1, 0, 0) : new Point3(0, 0, 1).Cross(d).Unit;
        return (side, d.Cross(side));
    }

    /// <summary>Контур в осях сцены, против часовой стрелки.</summary>
    private static List<Point2> Ring(IReadOnlyList<Point2> outline)
    {
        var ring = outline.Select(p => new Point2(p.X, -p.Y)).ToList();
        double area = 0;
        for (int i = 0; i < ring.Count; i++) { var (a, b) = (ring[i], ring[(i + 1) % ring.Count]); area += a.X * b.Y - b.X * a.Y; }
        if (area < 0) ring.Reverse();
        return ring;
    }

    private static double Turn(Point2 a, Point2 b, Point2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    /// <summary>Разбивает многоугольник на треугольники отсечением выступов.</summary>
    private static IEnumerable<(Point2 A, Point2 B, Point2 C)> Ears(List<Point2> ring)
    {
        var left = ring.ToList();
        while (left.Count > 3)
        {
            int ear = Enumerable.Range(0, left.Count).FirstOrDefault(i =>
            {
                Point2 a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                return Turn(a, b, c) > 1e-12 && !left.Any(p => p != a && p != b && p != c && Turn(a, b, p) >= 0 && Turn(b, c, p) >= 0 && Turn(c, a, p) >= 0);
            }, -1);
            // Контур с самопересечением: лишняя вершина отбрасывается, площадка остаётся видимой.
            if (ear < 0) { left.RemoveAt(left.Count - 1); continue; }
            yield return (left[(ear + left.Count - 1) % left.Count], left[ear], left[(ear + 1) % left.Count]);
            left.RemoveAt(ear);
        }
        if (left.Count == 3 && Turn(left[0], left[1], left[2]) > 1e-12) yield return (left[0], left[1], left[2]);
    }
}
