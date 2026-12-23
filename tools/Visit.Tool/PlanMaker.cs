using Visit.Application;
using Visit.Application.Assist;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tool;

public enum WallStyle { Solid, Double, Single }

/// <summary>Чертит вымышленные планы и записывает правильные ответы: стены, проёмы, помещения и размеры.</summary>
public sealed class PlanMaker(int seed, WallStyle style)
{
    private const double Margin = 3.2;
    private readonly Random _random = new(seed);
    private readonly List<SheetItem> _items = [];
    private readonly List<WallLabel> _walls = [];
    private readonly List<OpeningLabel> _openings = [];
    private readonly List<RoomLabel> _rooms = [];
    private readonly List<SizeLabel> _sizes = [];
    private double _w, _h;
    private const string Ink = "#111111";

    // На листе 1 м равен 10 мм; координаты с полями.
    private static Point2 P(double x, double y) => new((x + Margin) * 10, (y + Margin) * 10);
    private void Line(double width, params Point2[] p) => _items.Add(new SheetPath("0", p, false, Ink, width));
    private void Box(double x0, double y0, double x1, double y1, double width, string? fill = null) => _items.Add(new SheetPath("0", [P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)], true, Ink, width, fill));

    /// <summary>Стена по оси с дверями и окнами. Положение проёма — от начала стены.</summary>
    private void Wall(double x0, double y0, double x1, double y1, double t, params (PlanObjectKind Kind, double At, double Width, int Side)[] holes)
    {
        bool h = y0 == y1;
        double length = h ? x1 - x0 : y1 - y0;
        _walls.Add(new(x0 + Margin, y0 + Margin, x1 + Margin, y1 + Margin));
        void Piece(double a, double b, double c0, double c1, double width, string? fill) { if (h) Box(x0 + a, y0 + c0, x0 + b, y0 + c1, width, fill); else Box(x0 + c0, y0 + a, x0 + c1, y0 + b, width, fill); }
        void Along(double a, double b, double c, double width) => Line(width, h ? P(x0 + a, y0 + c) : P(x0 + c, y0 + a), h ? P(x0 + b, y0 + c) : P(x0 + c, y0 + b));
        double from = -t / 2;
        foreach (var o in holes.OrderBy(o => o.At).Append((Kind: PlanObjectKind.Wall, At: length + t / 2, Width: 0, Side: 0)))
        {
            switch (style)
            {
                case WallStyle.Solid: Piece(from, o.At, -t / 2, t / 2, 0.05, Ink); break;
                case WallStyle.Double:
                    // Линии примыкающих стен не пересекают друг друга: концы внутри стены не чертятся.
                    double a = from < 0 ? t / 2 : from, b = o.At > length ? length - t / 2 : o.At;
                    Along(a, b, -t / 2, 0.25); Along(a, b, t / 2, 0.25);
                    if (from >= 0) Piece(from, from, -t / 2, t / 2, 0.25, null);
                    if (o.At <= length) Piece(o.At, o.At, -t / 2, t / 2, 0.25, null);
                    break;
                default: Along(Math.Max(from, 0), Math.Min(o.At, length), 0, 0.35); break;
            }
            if (o.Kind == PlanObjectKind.Wall) break;
            double end = o.At + o.Width, mid = o.At + o.Width / 2;
            _openings.Add(new(o.Kind, (h ? x0 + mid : x0) + Margin, (h ? y0 : y0 + mid) + Margin, o.Width));
            if (o.Kind == PlanObjectKind.Window)
            {
                double f = style == WallStyle.Single ? 0.12 : t / 2;
                Along(o.At, end, -f, 0.18); Along(o.At, end, 0, 0.18); Along(o.At, end, f, 0.18);
            }
            else
            {
                // Полотно и дуга открывания.
                double r = o.Width;
                var arc = new List<Point2>();
                for (int i = 0; i <= 24; i++)
                {
                    double g = i / 24.0 * Math.PI / 2, u = o.At + r * Math.Cos(g), v = o.Side * r * Math.Sin(g);
                    arc.Add(h ? P(x0 + u, y0 + v) : P(x0 + v, y0 + u));
                }
                Line(0.15, [.. arc]);
                Line(0.3, h ? P(x0 + o.At, y0) : P(x0, y0 + o.At), arc[^1]);
            }
            from = end;
        }
    }

    private void Room(string name, double x0, double y0, double x1, double y1, double outerLeft, double outerTop, double outerRight, double outerBottom, bool area)
    {
        double a = (x1 - outerRight - x0 - outerLeft) * (y1 - outerBottom - y0 - outerTop), cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
        _rooms.Add(new(name, cx + Margin, cy + Margin, Math.Round(a, 2)));
        _items.Add(new SheetText("0", P(cx, cy), name, 2.5, Ink, TextSide.Center));
        if (area) _items.Add(new SheetText("0", P(cx, cy + 0.5), $"{a:0.0} м²", 2, Ink, TextSide.Center));
    }

    /// <summary>Цепочка размеров: по горизонтали под или над зданием, по вертикали — слева.</summary>
    private void Sizes(bool vertical, double at, bool metric, params double[] marks)
    {
        Point2 Q(double u, double v) => vertical ? P(v, u) : P(u, v);
        Line(0.13, Q(marks[0] - 0.2, at), Q(marks[^1] + 0.2, at));
        foreach (double m in marks) { Line(0.13, Q(m, at - 0.25), Q(m, at + 0.25)); var c = Q(m, at); Line(0.3, new(c.X - 1.2, c.Y + 1.2), new(c.X + 1.2, c.Y - 1.2)); }
        for (int i = 0; i + 1 < marks.Length; i++)
        {
            double a = marks[i], b = marks[i + 1], v = Math.Round(b - a, 3);
            Point2 t = Q((a + b) / 2, at);
            string text = metric ? $"{v:0.00} м" : (v * 1000).ToString("#,0").Replace('\u00A0', ' ').Replace('\u202F', ' ');
            _items.Add(vertical ? new SheetText("0", new(t.X - 1, t.Y), text, 2.3, Ink, TextSide.Center, -90) : new SheetText("0", new(t.X, t.Y - 1), text, 2.3, Ink, TextSide.Center));
            if (vertical) _sizes.Add(new(at + Margin, a + Margin, at + Margin, b + Margin, v)); else _sizes.Add(new(a + Margin, at + Margin, b + Margin, at + Margin, v));
        }
    }

    private void Furniture(double x0, double y0, double x1, double y1)
    {
        double w = 1.4, d = 0.7;
        Box(x0 + 0.5, y0 + 0.5, x0 + 0.5 + w, y0 + 0.5 + d, 0.15);
        _items.Add(new SheetCircle("0", P(x0 + 0.5 + w / 2, y0 + 1.6), 2.2, Ink, 0.15));
        if (x1 - x0 > 4) Box(x1 - 1.0, y0 + 0.5, x1 - 0.5, y0 + 2.2, 0.15);
    }

    private static readonly string[] Names = ["Кабинет", "Переговорная", "Склад", "Серверная", "Архив", "Бухгалтерия", "Приёмная", "Комната охраны", "Касса", "Кладовая"];

    /// <summary>Здание с коридором посередине и помещениями по обе стороны.</summary>
    /// <param name="cut">Доля ширины, после которой верхнего ряда нет: здание буквой «Г»; 1 — прямоугольное.</param>
    public (Sheet Sheet, PlanLabel Label) Corridor(string file, string kind, double w, double h, double corridor, int top, int bottom, double cut, bool metric, bool furniture, bool areas, bool chain)
    {
        (_w, _h) = (w, h);
        double outer = style == WallStyle.Single ? 0.3 : 0.4, inner = 0.15;
        static double R(double v) => Math.Round(v * 20) / 20;
        double y1 = R((h - corridor) / 2), y2 = R(y1 + corridor), cutX = cut < 1 ? R(w * cut) : w;
        double[] Split(double width, int n)
        {
            var list = new List<double> { 0 };
            for (int i = 1; i < n; i++) list.Add(R(width * i / n + (_random.NextDouble() - 0.5) * width / n * 0.35));
            return [.. list, width];
        }
        double[] a = Split(cutX, top), b = Split(w, bottom);
        (PlanObjectKind, double, double, int) Window(double x0, double x1) { double size = R(Math.Min(1.8, (x1 - x0) * 0.45)); return (PlanObjectKind.Window, R((x0 + x1 - size) / 2), size, 0); }
        (PlanObjectKind, double, double, int) Door(double x0, double x1, int side) => (PlanObjectKind.Door, R(x0 + 0.5 + _random.NextDouble() * Math.Max(0, x1 - x0 - 2)), 0.9, side);

        Wall(0, 0, cutX, 0, outer, [.. Enumerable.Range(0, top).Select(i => Window(a[i], a[i + 1]))]);
        Wall(0, h, w, h, outer, [.. Enumerable.Range(0, bottom).Select(i => Window(b[i], b[i + 1]))]);
        Wall(0, 0, 0, h, outer);
        if (cut < 1) { Wall(cutX, 0, cutX, y1, outer); Wall(cutX, y1, w, y1, outer); Wall(w, y1, w, h, outer, (PlanObjectKind.Door, R((y2 - y1) / 2 - 0.5), 1, -1)); }
        else Wall(w, 0, w, h, outer, (PlanObjectKind.Door, R((y1 + y2) / 2 - 0.5), 1, -1));
        Wall(0, y1, cutX, y1, inner, [.. Enumerable.Range(0, top).Select(i => Door(a[i], a[i + 1], -1))]);
        Wall(0, y2, w, y2, inner, [.. Enumerable.Range(0, bottom).Select(i => Door(b[i], b[i + 1], 1))]);
        foreach (double x in a.Skip(1).SkipLast(1)) Wall(x, 0, x, y1, inner);
        foreach (double x in b.Skip(1).SkipLast(1)) Wall(x, y2, x, h, inner);

        // В однолинейном плане грань помещения совпадает с осью стены.
        double o2 = style == WallStyle.Single ? 0 : outer / 2, i2 = style == WallStyle.Single ? 0 : inner / 2;
        var pool = Names.OrderBy(_ => _random.Next()).ToList();
        string Name(int i) => pool[i % pool.Count] is "Кабинет" ? $"Кабинет {101 + i}" : i < pool.Count ? pool[i] : $"{pool[i % pool.Count]} {i / pool.Count + 1}";
        for (int i = 0; i < top; i++) { Room(Name(i), a[i], 0, a[i + 1], y1, i == 0 ? o2 : i2, o2, i == top - 1 ? o2 : i2, i2, areas); if (furniture) Furniture(a[i] + 0.2, 0.2, a[i + 1] - 0.2, y1); }
        for (int i = 0; i < bottom; i++) { Room(Name(top + i), b[i], y2, b[i + 1], h, i == 0 ? o2 : i2, i2, i == bottom - 1 ? o2 : i2, o2, areas); }
        // Коридор за пределами верхнего ряда ограничен наружной стеной.
        double extra = cut < 1 ? (w - cutX - o2 - o2) * (o2 - i2) : 0;
        Room("Коридор", 0, y1, w, y2, o2, i2, o2, i2, areas);
        if (cut < 1) _rooms[^1] = _rooms[^1] with { Area = Math.Round(_rooms[^1].Area - extra, 2) };

        Sizes(false, h + 2.2, metric, 0, w);
        Sizes(true, -2.2, metric, 0, h);
        if (chain) { Sizes(false, h + 1.2, metric, b); Sizes(true, -1.2, metric, 0, y1, y2, h); }
        _items.Add(new SheetText("0", P(0, -2.2), "План этажа. Вымышленный объект", 3, Ink));
        return Finish(file, kind);
    }

    /// <summary>Участок для проверки Д37: два размера по 10 м, на втором ошибочно написано 11.</summary>
    public (Sheet Sheet, PlanLabel Label) TwoSizes(string file)
    {
        (_w, _h) = (16, 10);
        Wall(0, 0, 16, 0, 0.4, (PlanObjectKind.Window, 3, 1.8, 0), (PlanObjectKind.Window, 11, 1.8, 0));
        Wall(0, 10, 16, 10, 0.4); Wall(0, 0, 0, 10, 0.4); Wall(16, 0, 16, 10, 0.4, (PlanObjectKind.Door, 7, 1, -1));
        Wall(10, 0, 10, 10, 0.15, (PlanObjectKind.Door, 6, 0.9, 1));
        Room("Торговый зал", 0, 0, 10, 10, 0.2, 0.2, 0.075, 0.2, false);
        Room("Склад", 10, 0, 16, 10, 0.075, 0.2, 0.2, 0.2, false);
        Sizes(false, 12, false, 0, 10);
        Sizes(true, -1.8, false, 0, 10);
        int at = _items.FindLastIndex(i => i is SheetText);
        _items[at] = (SheetText)_items[at] with { Text = "11 000" };
        return Finish(file, "PDF с текстом");
    }

    private (Sheet, PlanLabel) Finish(string file, string kind)
    {
        double w = _w + 2 * Margin, h = _h + 2 * Margin;
        return (new Sheet("План", SheetFormat.A3, w * 10, h * 10, 100, _items), new(file, file.EndsWith(".pdf") ? PlanKind.Pdf : PlanKind.Image, kind, w, _walls, _openings, _rooms, _sizes));
    }

    /// <summary>Растр листа: чистый или похожий на скан — наклон, размытие, шум, неравномерный фон и пятна.</summary>
    public static byte[] Raster(Sheet sheet, double dpi, double skewDeg, double noise, int seed)
    {
        using var pdf = new PdfDocument(DrawingFiles.Pdf(sheet.Name, [sheet]));
        var page = pdf.Render(0, dpi / 72, 8000);
        var g = GrayImage.FromBgra(page.Width, page.Height, page.Bgra);
        if (skewDeg == 0 && noise == 0) return Crops.Png(g);
        var random = new Random(seed);
        double a = skewDeg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a), cx = g.Width / 2.0, cy = g.Height / 2.0;
        var p = new byte[g.Pixels.Length];
        double At(double x, double y)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double V(int i, int j) => i < 0 || j < 0 || i >= g.Width || j >= g.Height ? 255 : g.Pixels[j * g.Width + i];
            double u = x - x0, v = y - y0;
            return (V(x0, y0) * (1 - u) + V(x0 + 1, y0) * u) * (1 - v) + (V(x0, y0 + 1) * (1 - u) + V(x0 + 1, y0 + 1) * u) * v;
        }
        for (int y = 0; y < g.Height; y++)
            for (int x = 0; x < g.Width; x++)
            {
                double sx = cx + (x - cx) * c + (y - cy) * s, sy = cy - (x - cx) * s + (y - cy) * c;
                double v = (At(sx, sy) * 2 + At(sx - 0.7, sy) + At(sx + 0.7, sy) + At(sx, sy - 0.7) + At(sx, sy + 0.7)) / 6;
                double paper = 235 - 25.0 * x / g.Width - 10.0 * y / g.Height, normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                v = 40 + v / 255 * (paper - 40) + normal * noise;
                if (random.NextDouble() < 0.0004) v = 60;
                p[y * g.Width + x] = (byte)(Math.Clamp((int)(v / 12), 0, 21) * 12);
            }
        return Crops.Png(new(g.Width, g.Height, p));
    }
}
