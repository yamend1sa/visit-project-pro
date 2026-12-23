using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Поиск стен, дверей и окон на подложке этажа. Работает без сети и ничего в проекте не меняет.</summary>
public static class PlanSearch
{
    private const int MaxSide = 9000;

    /// <param name="data">Файл подложки из проекта.</param>
    /// <param name="decode">Точки картинки 0xAARRGGBB: JPEG, PNG и другие снимки читает интерфейс.</param>
    /// <returns>Найденное в координатах этажа, м, и наклон стен к осям этажа, градусы.</returns>
    public static (IReadOnlyList<FoundObject> Objects, double TurnDeg) Find(Plan plan, byte[] data, Func<byte[], (uint[] Pixels, int Width, int Height)> decode)
    {
        var picture = Picture(plan, data, decode);
        double k = 1 / plan.MetersPerUnit;
        Point2 Floor(Point2 p) => plan.ToWorld(new(p.X * k, p.Y * k));
        return ([.. WallFinder.Find(picture).Select(f => f with { A = Floor(f.A), B = Floor(f.B) })], Lean(plan.RotationDeg + picture.TurnDeg));
    }

    private static double Lean(double deg) => ((deg + 45) % 90 + 90) % 90 - 45;

    private static PlanPicture Picture(Plan plan, byte[] data, Func<byte[], (uint[] Pixels, int Width, int Height)> decode)
    {
        double width = plan.Width * plan.MetersPerUnit;
        if (plan.Kind == PlanKind.Cad)
        {
            var d = CadImport.Read(data);
            // Масштаб плана мог быть исправлен после импорта.
            return PlanPicture.FromLines(Lines(d, width / d.Width));
        }
        if (plan.Kind == PlanKind.Pdf)
        {
            using var pdf = new PdfDocument(data);
            var page = pdf.Render(plan.PageIndex, Math.Max(1, plan.MetersPerUnit / PlanPicture.Target), MaxSide);
            var points = new uint[page.Width * page.Height];
            Buffer.BlockCopy(page.Bgra, 0, points, 0, page.Bgra.Length);
            for (int i = 0; i < points.Length; i++) points[i] |= 0xFF000000;
            return PlanPicture.FromImage(points, page.Width, page.Height, width / page.Width);
        }
        var (pixels, w, h) = decode(data);
        return PlanPicture.FromImage(pixels, w, h, width / w);
    }

    /// <summary>Линии чертежа с назначением; размеры, мебель и надписи пропущены.</summary>
    public static List<(LineRole Role, IReadOnlyList<Point2> Points)> Lines(CadDrawing d, double scale = 1)
    {
        var lines = new List<(LineRole, IReadOnlyList<Point2>)>();
        foreach (var p in d.Paths)
        {
            double size = Math.Max(p.Points.Max(q => q.X) - p.Points.Min(q => q.X), p.Points.Max(q => q.Y) - p.Points.Min(q => q.Y)) * scale;
            if (PlanPicture.RoleOf(p.Layer, p.Source, size) is { } role) lines.Add((role, scale == 1 ? p.Points : [.. p.Points.Select(q => new Point2(q.X * scale, q.Y * scale))]));
        }
        return lines;
    }
}
