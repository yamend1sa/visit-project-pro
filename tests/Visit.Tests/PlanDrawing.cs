using Visit.Core;

namespace Visit.Tests;

public enum WallStyle { Solid, Grey, Lines, Hatched, Single }

/// <summary>Вымышленный план этажа с известными стенами, дверями и окнами: по нему измеряется точность поиска.</summary>
public sealed class PlanDrawing
{
    public sealed record Wall(double X0, double Y0, double X1, double Y1, double Thick)
    {
        public Point2 A => new(X0, Y0);
        public Point2 B => new(X1, Y1);
        public Point2 At(double s) { double l = A.DistanceTo(B); return new(X0 + (X1 - X0) * s / l, Y0 + (Y1 - Y0) * s / l); }
    }
    /// <param name="From">Начало проёма от начала стены, м.</param>
    /// <param name="Turn">Куда открывается дверь: знак — сторона, 1 — петля в начале, 2 — в конце, 3 — две створки, 0 — без полотна.</param>
    public sealed record Opening(PlanObjectKind Kind, int Wall, double From, double To, int Turn = 0);

    /// <summary>Поле вокруг здания, м: размеры, оси и штамп.</summary>
    public const double Margin = 5;
    public const double BuildingWidth = 24, BuildingHeight = 14;

    private static readonly Wall[] House =
    [
        new(0.2, 0.2, 23.8, 0.2, 0.4), new(0.2, 13.8, 23.8, 13.8, 0.4), new(0.2, 0.2, 0.2, 13.8, 0.4), new(23.8, 0.2, 23.8, 13.8, 0.4),
        new(0.2, 6.2, 23.8, 6.2, 0.2), new(0.2, 8.2, 23.8, 8.2, 0.2),
        new(5, 0.2, 5, 6.2, 0.12), new(10, 0.2, 10, 6.2, 0.2), new(15.5, 0.2, 15.5, 6.2, 0.12), new(19.5, 0.2, 19.5, 6.2, 0.12),
        new(4, 8.2, 4, 13.8, 0.12), new(9.5, 8.2, 9.5, 13.8, 0.2), new(14, 8.2, 14, 13.8, 0.12), new(19, 8.2, 19, 13.8, 0.12),
        new(19, 11, 23.8, 11, 0.1), new(12.5, 0.2, 12.5, 1.9, 0.12),
    ];

    private static readonly Opening[] Holes =
    [
        new(PlanObjectKind.Window, 0, 1.3, 3.3), new(PlanObjectKind.Window, 0, 6.3, 8.3), new(PlanObjectKind.Window, 0, 13.1, 14.9), new(PlanObjectKind.Window, 0, 16.3, 18.1), new(PlanObjectKind.Window, 0, 20.4, 22.2),
        new(PlanObjectKind.Window, 1, 1.0, 2.6), new(PlanObjectKind.Window, 1, 5.3, 7.7), new(PlanObjectKind.Window, 1, 10.6, 12.4), new(PlanObjectKind.Window, 1, 15.3, 17.3),
        new(PlanObjectKind.Window, 2, 2.2, 4.0), new(PlanObjectKind.Window, 3, 9.2, 10.0),
        new(PlanObjectKind.Door, 2, 6.5, 7.5, 1), new(PlanObjectKind.Door, 3, 6.3, 7.7, 3),
        new(PlanObjectKind.Door, 4, 3.4, 4.3, -2), new(PlanObjectKind.Door, 4, 5.8, 6.7, -1), new(PlanObjectKind.Door, 4, 10.8, 11.7, -1), new(PlanObjectKind.Door, 4, 16.0, 16.9, 2), new(PlanObjectKind.Door, 4, 22.1, 23.0, -2),
        new(PlanObjectKind.Door, 5, 2.4, 3.3, 2), new(PlanObjectKind.Door, 5, 4.8, 5.7, 1), new(PlanObjectKind.Door, 5, 10.0, 10.9, 1), new(PlanObjectKind.Door, 5, 14.2, 15.1, 1), new(PlanObjectKind.Door, 5, 19.8, 20.6, 1),
        new(PlanObjectKind.Door, 5, 7.3, 8.4), new(PlanObjectKind.Door, 14, 0.3, 1.0, 1),
    ];

    public Wall[] Walls { get; } = House;
    public Opening[] Openings { get; } = Holes;

    private readonly double _px, _turn;
    private readonly float[] _ink;
    public int Width { get; }
    public int Height { get; }

    /// <param name="cell">Метров в точке изображения.</param>
    /// <param name="turn">Поворот чертежа на листе, градусы.</param>
    /// <param name="thin">Толщина тонкой линии на листе, м в масштабе плана.</param>
    /// <param name="loggia">Наружные стены не толще внутренних, а к одной из комнат пристроена остеклённая лоджия с балконной дверью.</param>
    public PlanDrawing(WallStyle style, double cell, double turn = 0, double thin = 0.02, bool extras = true, bool loggia = false)
    {
        if (loggia)
        {
            Walls = [.. House.Select((w, i) => i < 4 ? w with { Thick = 0.2 } : w), new(9.5, 13.8, 9.5, 15.3, 0.2), new(14, 13.8, 14, 15.3, 0.2), new(9.5, 15.3, 14, 15.3, 0.2)];
            Openings = [.. Holes, new(PlanObjectKind.Window, House.Length + 2, 0.1, 4.4), new(PlanObjectKind.Door, 1, 12.8, 13.6, 2)];
        }
        (_px, _turn) = (1 / cell, turn * Math.PI / 180);
        (Width, Height) = ((int)((BuildingWidth + 2 * Margin) * _px), (int)((BuildingHeight + 2 * Margin) * _px));
        _ink = new float[Width * Height];
        DrawWalls(style, thin);
        foreach (var o in Openings) Draw(o, style, thin);
        if (extras) Extras(style, thin);
    }

    /// <summary>Чертёж как изображение: белая бумага или цвет, шум сканера, тень.</summary>
    public uint[] Pixels(uint ink = 0x000000, uint paper = 0xFFFFFF, double noise = 0, double shade = 0)
    {
        var random = new Random(7);
        var pixels = new uint[_ink.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            double k = Math.Min(1, _ink[i]), light = 1 - shade * (i % Width) / Width, grain = noise == 0 ? 0 : (random.NextDouble() + random.NextDouble() - 1) * noise;
            uint p = 0xFF;
            for (int c = 16; c >= 0; c -= 8) p = p << 8 | (uint)Math.Clamp(((paper >> c & 255) * (1 - k) + (ink >> c & 255) * k) * light + grain, 0, 255);
            pixels[i] = p;
        }
        return pixels;
    }

    /// <summary>Точка здания на листе, м от левого верхнего угла листа.</summary>
    public Point2 OnSheet(Point2 p)
    {
        double x = p.X - BuildingWidth / 2, y = p.Y - BuildingHeight / 2, cos = Math.Cos(_turn), sin = Math.Sin(_turn);
        return new(x * cos - y * sin + BuildingWidth / 2 + Margin, x * sin + y * cos + BuildingHeight / 2 + Margin);
    }

    /// <summary>Доля найденного: стены — по длине, проёмы — по числу. Точность — сколько найденных стен и проёмов есть на самом деле.</summary>
    public (double Walls, double WallsRight, double Doors, double Windows, double OpeningsRight) Compare(IEnumerable<FoundObject> found)
    {
        var all = found.ToList();
        var walls = all.Where(f => f.Kind == PlanObjectKind.Wall).ToList();
        double truth = 0, hit = 0, length = 0, right = 0;
        for (int w = 0; w < Walls.Length; w++)
            for (double s = 0.05; s < Walls[w].A.DistanceTo(Walls[w].B); s += 0.1)
            {
                truth++;
                if (walls.Any(f => Along(f, Walls[w]) && Shapes.DistanceTo(OnSheet(Walls[w].At(s)), f.A, f.B) < Walls[w].Thick / 2 + 0.03)) hit++;
            }
        foreach (var f in walls) (length, right) = (length + f.Length, right + f.Length * Right(f));
        double Found(PlanObjectKind kind) => (double)Openings.Count(o => o.Kind == kind && all.Any(f => Match(f, o))) / Openings.Count(o => o.Kind == kind);
        var holes = all.Where(f => f.Kind != PlanObjectKind.Wall).ToList();
        return (hit / truth, length == 0 ? 0 : right / length, Found(PlanObjectKind.Door), Found(PlanObjectKind.Window), holes.Count == 0 ? 0 : (double)holes.Count(f => Openings.Any(o => Match(f, o))) / holes.Count);
    }

    /// <summary>Пропущенные и лишние проёмы и лишние стены словами — для сообщения о непройденной проверке.</summary>
    public string Differences(IEnumerable<FoundObject> found)
    {
        var all = found.ToList();
        var holes = all.Where(f => f.Kind != PlanObjectKind.Wall).ToList();
        var missed = Openings.Where(o => !holes.Any(f => Match(f, o))).Select(o => { var a = OnSheet(Walls[o.Wall].At(o.From)); return $"нет {o.Kind} {o.To - o.From:0.00} м у {a.X:0.0};{a.Y:0.0}"; });
        var extra = holes.Where(f => !Openings.Any(o => Match(f, o))).Select(f => $"лишнее {f.Kind} {f.Length:0.00} м у {f.A.X:0.0};{f.A.Y:0.0} ({f.Trust:0.00})");
        var wrong = all.Where(f => f.Kind == PlanObjectKind.Wall && Right(f) < 0.7).Select(f => $"лишняя стена {f.Length:0.00} м у {f.A.X:0.0};{f.A.Y:0.0} — {f.B.X:0.0};{f.B.Y:0.0} ({f.Trust:0.00})");
        return string.Join(", ", missed.Concat(extra).Concat(wrong));
    }

    /// <summary>Какая часть найденной стены есть на самом деле.</summary>
    private double Right(FoundObject f)
    {
        int n = 0, right = 0;
        for (double s = 0.05; s < f.Length; s += 0.1, n++)
        {
            var p = new Point2(f.A.X + (f.B.X - f.A.X) * s / f.Length, f.A.Y + (f.B.Y - f.A.Y) * s / f.Length);
            if (Walls.Any(w => Along(f, w) && Shapes.DistanceTo(p, OnSheet(w.A), OnSheet(w.B)) < w.Thick / 2 + 0.03)) right++;
        }
        return n == 0 ? 1 : (double)right / n;
    }

    private bool Match(FoundObject f, Opening o)
    {
        Point2 a = OnSheet(Walls[o.Wall].At(o.From)), b = OnSheet(Walls[o.Wall].At(o.To)), m = new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        return f.Kind == o.Kind && new Point2((f.A.X + f.B.X) / 2, (f.A.Y + f.B.Y) / 2).DistanceTo(m) < 0.25 && Math.Abs(f.Length - (o.To - o.From)) < 0.3;
    }

    private bool Along(FoundObject f, Wall w)
    {
        Point2 a = OnSheet(w.A), b = OnSheet(w.B);
        return Math.Abs((f.B.X - f.A.X) * (b.Y - a.Y) - (f.B.Y - f.A.Y) * (b.X - a.X)) < 0.05 * f.Length * a.DistanceTo(b);
    }

    // ---------- Рисование ----------

    private void Line(double x0, double y0, double x1, double y1, double thick, double dark = 1)
    {
        Point2 a = OnSheet(new(x0, y0)), b = OnSheet(new(x1, y1));
        a = new(a.X * _px, a.Y * _px); b = new(b.X * _px, b.Y * _px);
        double r = Math.Max(thick * _px, 0.9) / 2;
        for (int y = Math.Max(0, (int)(Math.Min(a.Y, b.Y) - r - 1)); y <= Math.Min(Height - 1, Math.Max(a.Y, b.Y) + r + 1); y++)
            for (int x = Math.Max(0, (int)(Math.Min(a.X, b.X) - r - 1)); x <= Math.Min(Width - 1, Math.Max(a.X, b.X) + r + 1); x++)
            {
                double k = Math.Clamp(r + 0.5 - Shapes.DistanceTo(new(x + .5, y + .5), a, b), 0, 1);
                if (k > 0) { ref float p = ref _ink[y * Width + x]; p = Math.Max(p, (float)(k * dark)); }
            }
    }

    private void Path(double thick, params (double X, double Y)[] p) { for (int i = 1; i < p.Length; i++) Line(p[i - 1].X, p[i - 1].Y, p[i].X, p[i].Y, thick); }
    private void Box(double x, double y, double w, double h, double thick) => Path(thick, (x, y), (x + w, y), (x + w, y + h), (x, y + h), (x, y));
    private void Arc(double x, double y, double r, double from, double to, double thick)
    {
        int n = Math.Max(8, (int)(Math.Abs(to - from) / 6));
        Path(thick, [.. Enumerable.Range(0, n + 1).Select(i => (from + (to - from) * i / n) * Math.PI / 180).Select(a => (x + r * Math.Cos(a), y + r * Math.Sin(a)))]);
    }

    /// <summary>Внутри ли точка толщины стен с вырезанными проёмами.</summary>
    private bool Masonry(double x, double y)
    {
        bool wall = false;
        for (int i = 0; i < Walls.Length; i++)
        {
            var w = Walls[i];
            bool across = w.Y0 == w.Y1;
            double s = across ? x - w.X0 : y - w.Y0, r = across ? y - w.Y0 : x - w.X0, l = across ? w.X1 - w.X0 : w.Y1 - w.Y0, more = i < 4 || i >= House.Length ? w.Thick / 2 : 0;
            if (Math.Abs(r) > w.Thick / 2 || s < -more || s > l + more) continue;
            if (Openings.Any(o => o.Wall == i && s > o.From && s < o.To)) return false;
            wall = true;
        }
        return wall;
    }

    private void DrawWalls(WallStyle style, double thin)
    {
        if (style == WallStyle.Single)
        {
            for (int i = 0; i < Walls.Length; i++)
            {
                double at = 0, end = Walls[i].A.DistanceTo(Walls[i].B);
                foreach (var o in Openings.Where(o => o.Wall == i).OrderBy(o => o.From).Append(new(PlanObjectKind.Door, i, end, end))) { Point2 a = Walls[i].At(at), b = Walls[i].At(o.From); Line(a.X, a.Y, b.X, b.Y, 0.04); at = o.To; }
            }
            return;
        }
        double pen = Math.Max(0.03, 1.5 / _px), cos = Math.Cos(-_turn), sin = Math.Sin(-_turn);
        for (int j = 0; j < Height; j++)
            for (int i = 0; i < Width; i++)
            {
                // Сглаживание: четыре пробы на точку.
                double v = 0;
                for (int k = 0; k < 4; k++)
                {
                    double sx = (i + .25 + .5 * (k & 1)) / _px - Margin - BuildingWidth / 2, sy = (j + .25 + .5 * (k >> 1)) / _px - Margin - BuildingHeight / 2;
                    double x = sx * cos - sy * sin + BuildingWidth / 2, y = sx * sin + sy * cos + BuildingHeight / 2;
                    if (x < -1 || y < -1 || x > BuildingWidth + 1 || y > BuildingHeight + 2 || !Masonry(x, y)) continue;
                    if (style == WallStyle.Solid) { v += 1; continue; }
                    bool edge = !Masonry(x - pen, y) || !Masonry(x + pen, y) || !Masonry(x, y - pen) || !Masonry(x, y + pen);
                    double hatch = (x + y) / 0.15;
                    v += edge ? 1 : style == WallStyle.Grey ? 0.3 : style == WallStyle.Hatched && (hatch - Math.Floor(hatch)) * 0.15 < thin * 1.41 ? 1 : 0;
                }
                if (v > 0) { ref float p = ref _ink[j * Width + i]; p = Math.Max(p, (float)(v / 4)); }
            }
    }

    private void Draw(Opening o, WallStyle style, double thin)
    {
        var w = Walls[o.Wall];
        double l = w.A.DistanceTo(w.B), ux = (w.X1 - w.X0) / l, uy = (w.Y1 - w.Y0) / l, t = style == WallStyle.Single ? 0.12 : w.Thick;
        (double X, double Y) At(double s, double r) => (w.X0 + ux * s - uy * r, w.Y0 + uy * s + ux * r);
        if (o.Kind == PlanObjectKind.Window)
        {
            foreach (double r in new[] { -t / 2, -t * 0.12, t * 0.12, t / 2 }) Path(thin, At(o.From, r), At(o.To, r));
            return;
        }
        if (o.Turn == 0) return;
        double side = Math.Sign(o.Turn), g = o.To - o.From, start = Math.Atan2(uy, ux) * 180 / Math.PI;
        void Leaf(bool first, double radius)
        {
            var hinge = At(first ? o.From : o.To, side * t / 2);
            var end = At(first ? o.From : o.To, side * (t / 2 + radius));
            Path(thin, hinge, end);
            double along = first ? start : start + 180, up = start + side * 90;
            Arc(hinge.X, hinge.Y, radius, along, first ? along + side * 90 : along - side * 90, thin);
        }
        int turn = Math.Abs(o.Turn);
        if (turn == 3) { Leaf(true, g / 2); Leaf(false, g / 2); } else Leaf(turn == 1, g);
    }

    private void Extras(WallStyle style, double thin)
    {
        // Размерные цепочки снаружи: выносные линии, засечки, цифры.
        foreach (var (off, marks) in new[] { (1.0, new[] { 0, 1.5, 3.5, 6.5, 8.5, 13.3, 15.1, 16.5, 18.3, 20.6, 22.4, 24 }), (1.8, [0.2, 5, 10, 15.5, 19.5, 23.8]), (2.6, [0, 24]) })
        {
            Path(thin, (marks[0] - 0.2, -off), (marks[^1] + 0.2, -off));
            foreach (double x in marks) { Path(thin, (x, -off - 0.2), (x, -0.2)); Path(thin * 1.5, (x - 0.12, -off + 0.12), (x + 0.12, -off - 0.12)); }
            for (int i = 1; i < marks.Length; i++) Digits((marks[i] + marks[i - 1]) / 2 - 0.35, -off - 0.32, 4, thin);
        }
        foreach (var (off, marks) in new[] { (1.0, new[] { 0, 2.4, 4.2, 6.7, 7.7, 14 }), (1.8, [0.2, 6.2, 8.2, 13.8]) })
        {
            Path(thin, (-off, marks[0] - 0.2), (-off, marks[^1] + 0.2));
            foreach (double y in marks) { Path(thin, (-off - 0.2, y), (-0.2, y)); Path(thin * 1.5, (-off - 0.12, y + 0.12), (-off + 0.12, y - 0.12)); }
        }
        // Координационные оси проходят сквозь стены.
        foreach (double x in new[] { 0.2, 10, 23.8 })
        {
            for (double y = -3.2; y < 14.6; y += 0.9) { Path(thin, (x, y), (x, y + 0.6)); Path(thin, (x, y + 0.72), (x, y + 0.78)); }
            Arc(x, -3.6, 0.4, 0, 360, thin);
        }
        // Подписи и площади помещений.
        foreach (var (x, y) in new[] { (1.5, 5.0), (6.6, 4.0), (11.5, 3.6), (16.4, 3.2), (20.6, 2.4), (1.0, 10.2), (5.6, 11.6), (10.6, 10.4), (15.0, 11.6), (20.0, 9.8) }) { Digits(x, y, 6, thin); Digits(x + 0.3, y + 0.5, 4, thin); }
        // Мебель, сантехника, лестница и плитка.
        Box(0.5, 0.5, 1.4, 2.0, thin); Box(0.6, 0.55, 0.55, 0.4, thin); Box(1.25, 0.55, 0.55, 0.4, thin);
        Box(6.2, 1.6, 1.6, 0.8, thin); Box(8.4, 4.4, 0.6, 1.4, thin); Box(8.5, 0.5, 1.35, 0.6, thin);
        for (int i = 0; i < 3; i++) Arc(11.0 + 0.5 * i, 2.6, 0.18, 0, 360, thin);
        Box(20.8, 12.95, 1.7, 0.6, thin); Box(20.88, 13.03, 1.54, 0.44, thin); Arc(22.9, 11.5, 0.2, 0, 360, thin);
        for (int i = 0; i <= 11; i++) Path(thin, (14.5 + 0.3 * i, 9.2), (14.5 + 0.3 * i, 10.5));
        Path(thin, (14.5, 9.2), (17.8, 9.2)); Path(thin, (14.5, 10.5), (17.8, 10.5));
        for (double x = 19.3; x < 23.5; x += 0.3) Path(thin, (x, 11.05), (x, 13.6));
        for (double y = 11.3; y < 13.5; y += 0.3) Path(thin, (19.06, y), (23.6, y));
        // Штамп.
        Box(14, 15.6, 9.5, 2.6, thin * 2);
        for (int i = 1; i < 5; i++) Path(thin, (14, 15.6 + 0.5 * i), (19, 15.6 + 0.5 * i));
        for (int i = 0; i < 4; i++) { Path(thin, (15.2 + i * 1.2, 15.6), (15.2 + i * 1.2, 18.2)); Digits(19.6, 15.9 + i * 0.5, 9, thin); }
    }

    /// <summary>Надпись из палочек: искать в ней нужно не текст, а отсутствие стен.</summary>
    private void Digits(double x, double y, int count, double thin)
    {
        for (int i = 0; i < count; i++, x += 0.2)
        {
            int n = (i * 7 + (int)(x * 10)) % 5;
            if (n != 1) Path(thin, (x, y), (x + 0.13, y));
            Path(thin, (x + 0.13, y), (x + 0.13, y + 0.25));
            if (n > 1) Path(thin, (x, y + 0.12), (x + 0.13, y + 0.12));
            if (n is 0 or 3) Path(thin, (x, y), (x, y + 0.25));
            if (n is 0 or 2 or 4) Path(thin, (x, y + 0.25), (x + 0.13, y + 0.25));
        }
    }
}
