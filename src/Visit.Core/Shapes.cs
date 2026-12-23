namespace Visit.Core;

/// <summary>Плоская геометрия для помещений, препятствий и трасс.</summary>
public static class Shapes
{
    private const double Eps = 1e-9;

    public static double Area(IReadOnlyList<Point2> p)
    {
        double sum = 0;
        for (int i = 0; i < p.Count; i++) { var (a, b) = (p[i], p[(i + 1) % p.Count]); sum += a.X * b.Y - b.X * a.Y; }
        return Math.Abs(sum) / 2;
    }

    public static bool Contains(IReadOnlyList<Point2> poly, Point2 p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (a, b) = (poly[i], poly[j]);
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    public static double DistanceTo(Point2 p, Point2 a, Point2 b)
    {
        return p.DistanceTo(Project(p, a, b));
    }

    /// <summary>Ближайшая к p точка отрезка ab.</summary>
    public static Point2 Project(Point2 p, Point2 a, Point2 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
        double t = len2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        return new(a.X + t * dx, a.Y + t * dy);
    }

    /// <summary>Параметр точки пересечения на отрезке ab; null, если отрезки не пересекаются или параллельны.</summary>
    public static double? Intersect(Point2 a, Point2 b, Point2 c, Point2 d)
    {
        double rx = b.X - a.X, ry = b.Y - a.Y, sx = d.X - c.X, sy = d.Y - c.Y, den = rx * sy - ry * sx;
        if (Math.Abs(den) < 1e-12) return null;
        double t = ((c.X - a.X) * sy - (c.Y - a.Y) * sx) / den, u = ((c.X - a.X) * ry - (c.Y - a.Y) * rx) / den;
        return t is >= -Eps and <= 1 + Eps && u is >= -Eps and <= 1 + Eps ? t : null;
    }

    /// <summary>Проходит ли отрезок через внутренность многоугольника. Касание границы допустимо.</summary>
    public static bool Crosses(IReadOnlyList<Point2> poly, Point2 a, Point2 b) => Inside(poly, a, b).Any();

    /// <summary>Части отрезка внутри многоугольника.</summary>
    public static IEnumerable<(Point2 From, Point2 To)> Inside(IReadOnlyList<Point2> poly, Point2 a, Point2 b)
    {
        var cuts = new List<double> { 0, 1 };
        for (int i = 0; i < poly.Count; i++) if (Intersect(a, b, poly[i], poly[(i + 1) % poly.Count]) is { } t) cuts.Add(Math.Clamp(t, 0, 1));
        cuts.Sort();
        double len = a.DistanceTo(b);
        for (int i = 1; i < cuts.Count; i++)
        {
            if ((cuts[i] - cuts[i - 1]) * len < 1e-6) continue;
            Point2 mid = On((cuts[i] + cuts[i - 1]) / 2);
            if (Contains(poly, mid) && !OnBorder(poly, mid)) yield return (On(cuts[i - 1]), On(cuts[i]));
        }
        Point2 On(double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    private static bool OnBorder(IReadOnlyList<Point2> poly, Point2 p)
    {
        for (int i = 0; i < poly.Count; i++) if (DistanceTo(p, poly[i], poly[(i + 1) % poly.Count]) < 1e-6) return true;
        return false;
    }

    /// <summary>
    /// Коэффициенты проективного преобразования, переводящего прямоугольник w × h в четыре точки фото
    /// (левый верх, правый верх, правый низ, левый низ).
    /// </summary>
    public static double[] Homography(double w, double h, IReadOnlyList<Point2> to)
    {
        Point2[] from = [new(0, 0), new(w, 0), new(w, h), new(0, h)];
        var m = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            var (x, y, u, v) = (from[i].X, from[i].Y, to[i].X, to[i].Y);
            double[] r1 = [x, y, 1, 0, 0, 0, -u * x, -u * y, u], r2 = [0, 0, 0, x, y, 1, -v * x, -v * y, v];
            for (int k = 0; k < 9; k++) { m[2 * i, k] = r1[k]; m[2 * i + 1, k] = r2[k]; }
        }
        for (int c = 0; c < 8; c++)
        {
            int best = c;
            for (int r = c + 1; r < 8; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[best, c])) best = r;
            if (Math.Abs(m[best, c]) < 1e-9) throw new DomainException("Четыре точки не образуют четырёхугольник. Отметьте углы прямоугольника по порядку.");
            for (int k = 0; k < 9; k++) (m[c, k], m[best, k]) = (m[best, k], m[c, k]);
            for (int r = 0; r < 8; r++)
            {
                if (r == c) continue;
                double f = m[r, c] / m[c, c];
                for (int k = c; k < 9; k++) m[r, k] -= f * m[c, k];
            }
        }
        return [.. Enumerable.Range(0, 8).Select(i => m[i, 8] / m[i, i]), 1];
    }

    public static Point2 Apply(double[] h, Point2 p)
    {
        double w = h[6] * p.X + h[7] * p.Y + h[8];
        return new((h[0] * p.X + h[1] * p.Y + h[2]) / w, (h[3] * p.X + h[4] * p.Y + h[5]) / w);
    }

    /// <summary>Выпрямляет прямоугольник фото. Пиксели — BGRA, 4 байта, без выравнивания строк.</summary>
    public static byte[] Rectify(byte[] bgra, int width, int height, double[] h, int outWidth, int outHeight)
    {
        var result = new byte[outWidth * outHeight * 4];
        for (int y = 0; y < outHeight; y++)
            for (int x = 0; x < outWidth; x++)
            {
                var p = Apply(h, new(x + 0.5, y + 0.5));
                double u = p.X - 0.5, v = p.Y - 0.5;
                int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v), o = (y * outWidth + x) * 4;
                double fx = u - x0, fy = v - y0;
                for (int c = 0; c < 3; c++)
                    result[o + c] = (byte)Math.Round((At(x0, y0, c) * (1 - fx) + At(x0 + 1, y0, c) * fx) * (1 - fy) + (At(x0, y0 + 1, c) * (1 - fx) + At(x0 + 1, y0 + 1, c) * fx) * fy);
                result[o + 3] = 255;
            }
        return result;
        double At(int x, int y, int c) => bgra[(Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)) * 4 + c];
    }
}
