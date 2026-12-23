using System.Globalization;
using System.Text.RegularExpressions;
using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Изображение плана в оттенках серого; 0 — чёрный.</summary>
public sealed record GrayImage(int Width, int Height, byte[] Pixels)
{
    public static GrayImage FromBgra(int width, int height, ReadOnlySpan<byte> bgra)
    {
        var g = new byte[width * height];
        for (int i = 0; i < g.Length; i++)
        {
            int a = bgra[i * 4 + 3], v = (bgra[i * 4] * 29 + bgra[i * 4 + 1] * 150 + bgra[i * 4 + 2] * 77) >> 8;
            g[i] = (byte)Math.Min(255, v + 255 - a);
        }
        return new(width, height, g);
    }
}

/// <summary>Надпись на плане: прямоугольник в пикселях изображения.</summary>
public sealed record TextMark(string Text, double X, double Y, double W, double H)
{
    public Point2 Center => new(X + W / 2, Y + H / 2);
}

/// <summary>Размерная линия между засечками. Текст может остаться непрочитанным.</summary>
public sealed record ReadDimension(Point2 A, Point2 B, string? Text, double? Meters)
{
    public double Length => A.DistanceTo(B);
    /// <summary>Где искать надпись, если её ещё не прочли.</summary>
    public required (int X, int Y, int W, int H) TextArea { get; init; }
    public bool Vertical => Math.Abs(A.X - B.X) < Math.Abs(A.Y - B.Y);
}

public sealed record ReadWall(Point2 A, Point2 B, double Thickness);
public sealed record ReadOpening(PlanObjectKind Kind, Point2 A, Point2 B);
public sealed record ReadRoom(IReadOnlyList<Point2> Points, string Name, double? PrintedArea);

/// <summary>Черновик плана в пикселях изображения.</summary>
/// <param name="MetersPerPixel">Масштаб по согласованным размерам; null — не найден.</param>
public sealed record PlanDraft(IReadOnlyList<ReadWall> Walls, IReadOnlyList<ReadOpening> Openings, IReadOnlyList<ReadRoom> Rooms, IReadOnlyList<IReadOnlyList<Point2>> Stairs,
    IReadOnlyList<ReadDimension> Dimensions, double? MetersPerPixel, double SkewDeg, IReadOnlyList<string> Notes);

/// <summary>
/// Находит на изображении плана стены, проёмы, помещения и размерные линии. Работает без нейросети:
/// ей остаётся чтение надписей на растре. Распознаются стены вдоль двух перпендикулярных направлений.
/// </summary>
public static partial class PlanReader
{
    /// <summary>Отрезок вдоль оси: положение поперёк, толщина, начало и конец.</summary>
    private readonly record struct Bar(double C, double T, double A, double B) { public double Length => B - A; }

    private sealed class Mask(int w, int h, bool[] d)
    {
        public readonly int W = w, H = h;
        public readonly bool[] D = d;
        public bool this[int x, int y] => x >= 0 && y >= 0 && x < W && y < H && D[y * W + x];
        public Mask Transposed()
        {
            var t = new bool[D.Length];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) t[x * H + y] = D[y * W + x];
            return new(H, W, t);
        }
        public bool Near(double x, double y, int r)
        {
            int cx = (int)Math.Round(x), cy = (int)Math.Round(y);
            for (int j = -r; j <= r; j++) for (int i = -r; i <= r; i++) if (this[cx + i, cy + j]) return true;
            return false;
        }
    }

    /// <param name="metersPerPixel">Подтверждённый масштаб; null — определить по размерам.</param>
    public static PlanDraft Read(GrayImage image, IReadOnlyList<TextMark> texts, double? metersPerPixel = null, CancellationToken stop = default)
    {
        var notes = new List<string>();
        double skew = Skew(Binarize(image));
        if (Math.Abs(skew) >= 0.15) image = Rotate(image, skew); else skew = 0;
        var dark = Binarize(image);
        Point2 cc = new(dark.W / 2.0, dark.H / 2.0);
        Point2 Turn(Point2 p, double deg)
        {
            double a = deg * Math.PI / 180, x = p.X - cc.X, y = p.Y - cc.Y;
            return new(cc.X + x * Math.Cos(a) - y * Math.Sin(a), cc.Y + x * Math.Sin(a) + y * Math.Cos(a));
        }
        Point2 Back(Point2 p) => skew == 0 ? p : Turn(p, skew);
        if (skew != 0) texts = [.. texts.Select(t => { var c = Turn(t.Center, -skew); return t with { X = c.X - t.W / 2, Y = c.Y - t.H / 2 }; })];
        stop.ThrowIfCancellationRequested();

        var turned = dark.Transposed();
        int extent = Extent(dark);
        if (extent < 50) return new([], [], [], [], [], metersPerPixel, skew, ["Изображение пустое: линий не найдено."]);
        // Тонкие линии скана светлее стен: они ищутся по отличию от фона, а вдоль линии шум усредняется.
        var (soft, thinH, thinV, trim) = Lines(image);
        var softTurned = soft.Transposed();
        int least = Math.Max(12, extent / 80);
        List<Bar> h = Bars(thinH, least, trim), v = Bars(thinV, least, trim);
        stop.ThrowIfCancellationRequested();

        // Размеры: сначала они дают масштаб, по нему уточняются толщина стен и ширина проёмов.
        var flipped = texts.Select(t => new TextMark(t.Text, t.Y, t.X, t.H, t.W)).ToList();
        var dimensions = Dimensions(soft, h, texts, extent).Concat(Dimensions(softTurned, v, flipped, extent).Select(d => d with
        {
            A = new(d.A.Y, d.A.X), B = new(d.B.Y, d.B.X), TextArea = (d.TextArea.Y, d.TextArea.X, d.TextArea.H, d.TextArea.W),
        })).ToList();
        double? scale = metersPerPixel ?? Consensus(dimensions);
        if (scale is null) notes.Add(dimensions.Count == 0 ? "Размерных линий не найдено. Задайте масштаб вручную." : "Масштаб по размерам не определён: надписи не прочитаны или расходятся. Задайте размер вручную.");
        // Без масштаба ширина проёмов оценивается по обычному зданию шириной 30 м.
        double k = scale ?? 30.0 / extent;
        double M(double meters) => meters / k;

        var (hw, vw, style) = Walls(dark, turned, thinH, thinV, trim, h, v, dimensions, M, extent);
        stop.ThrowIfCancellationRequested();
        var walls = new List<ReadWall>();
        var openings = new List<ReadOpening>();
        var rects = new List<(double X0, double Y0, double X1, double Y1)>();
        var gaps = new List<(Bar Bar, bool IsV)>();
        foreach (var (bars, mask, light, raw, isV) in new[] { (hw, dark, soft, h, false), (vw, turned, softTurned, v, true) })
        {
            var (lines, holes, open) = Join(bars, mask, light, style, raw, M);
            Point2 P(double along, double c) => isV ? new(c, along) : new(along, c);
            foreach (var b in lines)
            {
                walls.Add(new(P(b.A, b.C), P(b.B, b.C), b.T));
                Add(b);
            }
            gaps.AddRange(open.Select(b => (b, isV)));
            foreach (var (kind, a, b, c) in holes) openings.Add(new(kind, P(a, c), P(b, c)));
            void Add(Bar b) => rects.Add(Rect(b, isV));
        }
        static (double, double, double, double) Rect(Bar b, bool isV) { double t = Math.Max(b.T, 1) / 2; return isV ? (b.C - t, b.A, b.C + t, b.B) : (b.A, b.C - t, b.B, b.C + t); }
        // Стены по разные стороны коридора лежат на одной прямой, но разрыв между ними — не проём: его концы упираются в поперечные стены.
        bool Across(Bar b, bool isV) => new[] { b.A, b.B }.Any(e => walls.Any(w => Math.Abs(w.A.X - w.B.X) < 1e-6 != isV && Math.Abs((isV ? w.A.Y : w.A.X) - e) < w.Thickness / 2 + M(0.15) && (isV ? w.A.X : w.A.Y) < b.C - M(0.2) && (isV ? w.B.X : w.B.Y) > b.C + M(0.2)));
        gaps.RemoveAll(g => Across(g.Bar, g.IsV));
        rects.AddRange(gaps.Select(g => Rect(g.Bar, g.IsV)));
        int unknown = gaps.Count;
        Extend(walls, rects, M(style == Style.Single ? 0.25 : 0.45));
        if (walls.Count == 0) notes.Add("Стены не найдены. Распознаются стены, параллельные сторонам здания, на контрастном плане.");
        if (unknown > 0) notes.Add($"Проёмов без понятной двери или окна: {unknown}. Стена в этих местах прервана, проверьте их.");
        stop.ThrowIfCancellationRequested();
        var rooms = Rooms(rects, texts, M);
        if (scale is null && walls.Count > 0) notes.Add("Двери, окна и помещения найдены при условной ширине здания 30 м. После задания масштаба распознайте план ещё раз.");

        return new([.. walls.Select(w => w with { A = Back(w.A), B = Back(w.B) })], [.. openings.Select(o => o with { A = Back(o.A), B = Back(o.B) })],
            [.. rooms.Select(r => r with { Points = [.. r.Points.Select(Back)] })], [.. Stairs(h, false, M).Concat(Stairs(v, true, M)).Select(p => (IReadOnlyList<Point2>)[.. p.Select(Back)])],
            [.. dimensions.Select(d => d with { A = Back(d.A), B = Back(d.B) })], scale, skew, notes);
    }

    // ---------- Изображение ----------

    private static Mask Binarize(GrayImage g)
    {
        var hist = new long[256];
        foreach (byte b in g.Pixels) hist[b]++;
        double total = g.Pixels.Length, sum = 0, sumB = 0, wB = 0, best = -1;
        for (int i = 0; i < 256; i++) sum += i * (double)hist[i];
        int threshold = 128;
        for (int i = 0; i < 256; i++)
        {
            wB += hist[i];
            if (wB == 0) continue;
            double wF = total - wB;
            if (wF == 0) break;
            sumB += i * (double)hist[i];
            double d = sumB / wB - (sum - sumB) / wF, between = wB * wF * d * d;
            if (between > best) (best, threshold) = (between, i);
        }
        threshold = Math.Clamp(threshold, 60, 210);
        var m = new bool[g.Pixels.Length];
        for (int i = 0; i < m.Length; i++) m[i] = g.Pixels[i] <= threshold;
        return new(g.Width, g.Height, m);
    }

    private static int Extent(Mask m)
    {
        // Крайние 0,5 % тёмных точек отбрасываются: пятна на полях скана не должны менять размер здания.
        var (cols, rows) = (new int[m.W], new int[m.H]);
        for (int y = 0; y < m.H; y++) for (int x = 0; x < m.W; x++) if (m.D[y * m.W + x]) { cols[x]++; rows[y]++; }
        static int Span(int[] c)
        {
            long all = c.Sum(x => (long)x), cut = all / 200, s = 0;
            int a = 0, b = c.Length - 1;
            while (a < b && (s += c[a]) <= cut) a++;
            s = 0;
            while (b > a && (s += c[b]) <= cut) b--;
            return b - a;
        }
        return Math.Max(Span(cols), Span(rows));
    }

    /// <summary>Наклон скана, при котором линии чётче всего ложатся на строки, в пределах 4°.</summary>
    private static double Skew(Mask m)
    {
        var points = new List<(float X, float Y)>();
        int count = m.D.Count(x => x), step = Math.Max(1, count / 120_000), n = 0;
        for (int y = 0; y < m.H; y++) for (int x = 0; x < m.W; x++) if (m.D[y * m.W + x] && n++ % step == 0) points.Add((x - m.W / 2f, y - m.H / 2f));
        if (points.Count < 100) return 0;
        int size = m.W + m.H;
        double Score(double deg)
        {
            float s = (float)Math.Sin(deg * Math.PI / 180), c = (float)Math.Cos(deg * Math.PI / 180);
            var (rows, cols) = (new int[size], new int[size]);
            foreach (var (x, y) in points)
            {
                rows[Math.Clamp((int)(-x * s + y * c + size / 2f), 0, size - 1)]++;
                cols[Math.Clamp((int)(x * c + y * s + size / 2f), 0, size - 1)]++;
            }
            return rows.Sum(r => (double)r * r) + cols.Sum(r => (double)r * r);
        }
        double best = Enumerable.Range(-16, 33).Select(i => i * 0.25).MaxBy(Score);
        best = Enumerable.Range(-5, 11).Select(i => best + i * 0.05).MaxBy(Score);
        return Score(best) > 1.05 * Score(0) ? best : 0;
    }

    private static GrayImage Rotate(GrayImage m, double deg)
    {
        double s = Math.Sin(deg * Math.PI / 180), c = Math.Cos(deg * Math.PI / 180), cx = m.Width / 2.0, cy = m.Height / 2.0;
        var r = new byte[m.Pixels.Length];
        Parallel.For(0, m.Height, y =>
        {
            for (int x = 0; x < m.Width; x++)
            {
                double u = cx + (x - cx) * c - (y - cy) * s, v = cy + (x - cx) * s + (y - cy) * c;
                int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v);
                if (x0 < 0 || y0 < 0 || x0 + 1 >= m.Width || y0 + 1 >= m.Height) { r[y * m.Width + x] = m.Pixels[Math.Clamp(y0, 0, m.Height - 1) * m.Width + Math.Clamp(x0, 0, m.Width - 1)]; continue; }
                int i = y0 * m.Width + x0;
                u -= x0; v -= y0;
                r[y * m.Width + x] = (byte)((m.Pixels[i] * (1 - u) + m.Pixels[i + 1] * u) * (1 - v) + (m.Pixels[i + m.Width] * (1 - u) + m.Pixels[i + m.Width + 1] * u) * v + 0.5);
            }
        });
        return new(m.Width, m.Height, r);
    }

    /// <summary>Точки темнее местного фона: без направления, вдоль строк и вдоль столбцов (последняя — повёрнутая).</summary>
    private static (Mask Soft, Mask Rows, Mask Columns, int Trim) Lines(GrayImage g)
    {
        int w = g.Width, h = g.Height;
        // Суммы по прямоугольникам: всех точек и только светлых.
        var all = new long[(w + 1) * (h + 1)];
        var light = new long[(w + 1) * (h + 1)];
        var count = new int[(w + 1) * (h + 1)];
        var diff = new int[256];
        double mean = g.Pixels.Average(p => (double)p);
        for (int y = 0; y < h; y++)
        {
            long a = 0, l = 0;
            int n = 0;
            for (int x = 0; x < w; x++)
            {
                int v = g.Pixels[y * w + x], i = (y + 1) * (w + 1) + x + 1;
                a += v;
                if (v >= mean - 25) { l += v; n++; if (x > 0) diff[Math.Abs(v - g.Pixels[y * w + x - 1])]++; }
                (all[i], light[i], count[i]) = (all[i - w - 1] + a, light[i - w - 1] + l, count[i - w - 1] + n);
            }
        }
        // Шум бумаги: половина соседних точек отличается не больше чем на 0,95 его размаха.
        int median = 0;
        for (long seen = 0, half = diff.Sum(x => (long)x) / 2; median < 255 && (seen += diff[median]) < half; median++) { }
        double noise = median / 0.95;
        bool noisy = noise >= 3;
        static long Sum(long[] s, int w, int x0, int y0, int x1, int y1) => s[y1 * (w + 1) + x1] - s[y0 * (w + 1) + x1] - s[y1 * (w + 1) + x0] + s[y0 * (w + 1) + x0];
        Mask Make(int rx, int ry)
        {
            double delta = Math.Max(18, 3.3 * noise / Math.Sqrt((2 * rx + 1) * (2 * ry + 1)));
            var d = new bool[w * h];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int x0 = Math.Max(0, x - 30), x1 = Math.Min(w, x + 31), y0 = Math.Max(0, y - 30), y1 = Math.Min(h, y + 31);
                    long n = count[y1 * (w + 1) + x1] - (long)count[y0 * (w + 1) + x1] - count[y1 * (w + 1) + x0] + count[y0 * (w + 1) + x0];
                    double paper = n > 40 ? (double)Sum(light, w, x0, y0, x1, y1) / n : 230;
                    int a = Math.Max(0, x - rx), b = Math.Min(w, x + rx + 1), c = Math.Max(0, y - ry), e = Math.Min(h, y + ry + 1);
                    d[y * w + x] = paper - (double)Sum(all, w, a, c, b, e) / ((b - a) * (e - c)) > delta;
                }
            });
            return new(w, h, d);
        }
        if (!noisy) { var m = Make(0, 0); return (m, m, m.Transposed(), 0); }
        return (Make(1, 1), Make(5, 0), Make(0, 5).Transposed(), 3);
    }

    // ---------- Отрезки ----------

    /// <summary>Горизонтальные отрезки длиной не меньше <paramref name="least"/>; разрывы до 2 точек от шума закрываются.</summary>
    /// <param name="trim">Насколько усреднение вдоль линии удлинило её с каждого конца.</param>
    private static List<Bar> Bars(Mask m, int least, int trim = 0)
    {
        var done = new List<(int Y, int A, int B, int Root)>();
        var parent = new List<int>();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        int from = 0, to = 0;
        for (int y = 0; y < m.H; y++)
        {
            int next = done.Count, start = -1, last = -9;
            void End()
            {
                if (start < 0 || last - start + 1 < least) return;
                int id = parent.Count;
                parent.Add(id);
                for (int i = from; i < to; i++) if (done[i].A <= last && done[i].B >= start) parent[Find(id)] = Find(done[i].Root);
                done.Add((y, start, last, id));
            }
            for (int x = 0; x < m.W; x++)
            {
                if (!m.D[y * m.W + x]) continue;
                if (x - last > 3) { End(); start = x; }
                last = x;
            }
            End();
            (from, to) = (next, done.Count);
        }
        var bars = new List<Bar>();
        foreach (var g in done.GroupBy(r => Find(r.Root)))
        {
            double area = g.Sum(r => r.B - r.A + 1.0), center = g.Sum(r => (r.B - r.A + 1.0) * r.Y) / area;
            int a = g.Min(r => r.A), b = g.Max(r => r.B);
            // Края берутся по строкам, где отрезок почти полный: одиночная зазубрина их не сдвигает.
            double t = area / (b - a + 1);
            if (t > 0.7 * (b - a + 1)) continue;
            if (b + 1 - a > 4 * trim) bars.Add(new(center + 0.5, Math.Max(1, t), a + trim, b + 1 - trim));
        }
        return bars;
    }

    // ---------- Размеры ----------

    [GeneratedRegex(@"^\s*[≈~±]?\s*(\d{1,3}(?:[ \u00A0\u202F']\d{3})+|\d+)(?:[.,](\d+))?\s*(мм|см|м|mm|cm|m)?\.?\s*$", RegexOptions.IgnoreCase)] private static partial Regex Size();
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(?:м²|м2|кв\.?\s*м|m²|m2)", RegexOptions.IgnoreCase)] private static partial Regex AreaText();

    /// <summary>Размер в метрах. Число без единицы: дробное — метры, целое от 100 — миллиметры, меньше — метры.</summary>
    public static double? ParseMeters(string? text)
    {
        if (text is null || Size().Match(text) is not { Success: true } m) return null;
        double v = double.Parse(Regex.Replace(m.Groups[1].Value, @"\D", "") + (m.Groups[2].Success ? "." + m.Groups[2].Value : ""), CultureInfo.InvariantCulture);
        v = m.Groups[3].Value.ToLowerInvariant() switch { "мм" or "mm" => v / 1000, "см" or "cm" => v / 100, "м" or "m" => v, _ => m.Groups[2].Success || v < 100 ? v : v / 1000 };
        return v is > 0.05 and < 2000 ? v : null;
    }

    private static List<ReadDimension> Dimensions(Mask m, List<Bar> bars, IReadOnlyList<TextMark> texts, int extent)
    {
        var list = new List<ReadDimension>();
        double thin = bars.Count == 0 ? 1 : bars.Select(b => b.T).Order().ElementAt(bars.Count / 4);
        foreach (var bar in bars.Where(b => b.T <= Math.Max(3, thin * 1.6) && b.Length >= extent / 60.0))
        {
            var ticks = Ticks(m, bar, extent);
            if (ticks.Count < 2) continue;
            // Размерная линия — тонкая, с засечками на обоих концах и без примыкающих длинных линий посередине.
            if (ticks[0] - bar.A > extent * 0.02 || bar.B - ticks[^1] > extent * 0.02) continue;
            for (int i = 0; i + 1 < ticks.Count; i++)
            {
                double a = ticks[i], b = ticks[i + 1], mid = (a + b) / 2;
                if (b - a < extent / 45.0) continue;
                double reach = Math.Max(10, extent * 0.018);
                var near = texts.Where(t => ParseMeters(t.Text) is not null && !AreaText().IsMatch(t.Text) && t.Center.X > a && t.Center.X < b && Math.Abs(t.Center.X - mid) < Math.Max(t.W, (b - a) * 0.2)
                    && Math.Abs(t.Center.Y - bar.C) < Math.Max(reach, t.H * 1.6)).OrderBy(t => Math.Abs(t.Center.Y - bar.C)).FirstOrDefault();
                // Без надписи в файле нужен хотя бы её след: иначе за размер примется стена между двумя другими.
                if (near is null && (texts.Count > 0 || !Label(m, bar, a, b, extent))) continue;
                int half = (int)Math.Min((b - a) / 2, extent * 0.05), up = (int)(extent * 0.026);
                list.Add(new(new(a, bar.C), new(b, bar.C), near?.Text.Trim(), ParseMeters(near?.Text)) { TextArea = ((int)mid - half, (int)(bar.C - up), half * 2, (int)(up * 1.25)) });
            }
        }
        return list;
    }

    // Небольшое плотное пятно над серединой линии, отделённое от неё просветом.
    private static bool Label(Mask m, Bar bar, double a, double b, int extent)
    {
        double mid = (a + b) / 2, reach = Math.Min((b - a) * 0.35, extent * 0.04);
        int top = (int)(bar.C - extent * 0.024), low = (int)(bar.C - bar.T / 2) - 2, x0 = int.MaxValue, x1 = 0, y0 = int.MaxValue, y1 = 0, n = 0;
        for (int y = top; y < low; y++)
            for (int x = (int)(mid - reach); x <= mid + reach; x++)
                if (m[x, y] && (m[x + 1, y] || m[x - 1, y] || m[x, y + 1] || m[x, y - 1])) { n++; (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y)); }
        if (n == 0) return false;
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        return w >= extent * 0.006 && h >= extent * 0.004 && h <= extent * 0.022 && y0 > top && x0 > (int)(mid - reach) + 1 && x1 < (int)(mid + reach) - 1 && (double)n / (w * h) is > 0.12 and < 0.8 && Math.Abs((x0 + x1) / 2.0 - mid) < Math.Max(4, (b - a) * 0.15);
    }

    // Засечка, стрелка или выносная линия: тёмные точки и над линией, и под ней.
    private static List<double> Ticks(Mask m, Bar bar, int extent)
    {
        int r = Math.Clamp(extent / 180, 4, 14), half = (int)Math.Ceiling(bar.T / 2) + 1, x0 = (int)bar.A - r, x1 = (int)bar.B + r, n = x1 - x0 + 1, y = (int)Math.Round(bar.C);
        var up = new int[n];
        var down = new int[n];
        for (int i = 0; i < n; i++)
            for (int k = half; k <= half + r; k++) { if (m[x0 + i, y - k]) up[i]++; if (m[x0 + i, y + k]) down[i]++; }
        var hits = new List<(int A, int B)>();
        for (int i = 0; i < n; i++)
        {
            // Диагональная засечка проходит над линией с одной стороны и под ней — с другой.
            int u = 0, d = 0;
            for (int k = Math.Max(0, i - r); k <= Math.Min(n - 1, i + r); k++) { u += up[k]; d += down[k]; }
            if (u < r * 0.6 || d < r * 0.6 || up[i] + down[i] == 0) continue;
            if (hits.Count > 0 && i - hits[^1].B <= 2) hits[^1] = (hits[^1].A, i); else hits.Add((i, i));
        }
        var list = new List<double>();
        foreach (var (a, b) in hits)
        {
            if (b - a > 3 * r + 4) continue;
            int top = Enumerable.Range(a, b - a + 1).Max(i => up[i] + down[i]);
            var peak = Enumerable.Range(a, b - a + 1).Where(i => up[i] + down[i] >= (top >= r * 1.4 ? top * 0.8 : 1)).ToList();
            double at = x0 + (peak[0] + peak[^1]) / 2.0 + 0.5;
            if (list.Count == 0 || at - list[^1] > r) list.Add(at);
        }
        return list;
    }

    /// <summary>Масштаб, с которым согласны большинство прочитанных размеров; погрешность чтения — 2 %.</summary>
    private static double? Consensus(IReadOnlyList<ReadDimension> all)
    {
        var read = all.Where(d => d.Meters is not null).ToList();
        if (read.Count == 0) return null;
        var best = read.Select(d => (D: d, Scale: d.Meters!.Value / d.Length)).Select(x => (x.D, x.Scale, Votes: read.Where(o => Agrees(o, x.Scale)).ToList())).OrderByDescending(x => x.Votes.Count).ThenByDescending(x => x.D.Length).First();
        if (best.Votes.Count * 2 <= read.Count && read.Count > 1) return null;
        return best.Votes.Sum(d => d.Meters!.Value) / best.Votes.Sum(d => d.Length);
    }

    public static bool Agrees(ReadDimension d, double metersPerPixel) => d.Meters is { } m && Math.Abs(d.Length * metersPerPixel - m) <= Math.Max(0.02 * m, 3 * metersPerPixel);

    // ---------- Стены ----------

    private enum Style { Solid, Double, Single }

    private static (List<Bar> H, List<Bar> V, Style Style) Walls(Mask dark, Mask turned, Mask thinH, Mask thinV, int trim, List<Bar> h, List<Bar> v, IReadOnlyList<ReadDimension> dims, Func<double, double> m, int extent)
    {
        var all = h.Concat(v).ToList();
        if (all.Count == 0) return ([], [], Style.Single);
        double total = all.Sum(b => b.Length), run = 0;
        double thin = all.OrderBy(b => b.T).First(b => (run += b.Length) >= total * 0.1).T;
        double limit = Math.Max(Math.Max(thin * 2.2, thin + 2), m(0.05));
        // Сплошные стены: толстые отрезки. Длина поиска больше толщины, иначе стена попадёт в поперечные.
        bool Thick(Bar b) => b.T >= limit && b.T <= m(1.0) && b.Length > 1.5 * b.T;
        double T(IEnumerable<Bar> x) => x.Where(b => Thick(b) && b.Length > m(1.5)).Select(b => b.T).DefaultIfEmpty(0).Max();
        int first = (int)Math.Max(Math.Max(12, extent / 80), 1.35 * Stroke(dark, limit, Math.Min(m(1.0), extent / 12.0)));
        List<Bar> dh = Bars(dark, first), dv = Bars(turned, first);
        double thick = Math.Max(T(dh), T(dv));
        if (dh.Concat(dv).Where(Thick).Sum(b => b.Length) > extent * 0.8)
        {
            int least = (int)Math.Max(m(0.45), 1.35 * thick);
            return ([.. Bars(dark, least).Where(Thick)], [.. Bars(turned, least).Where(Thick)], Style.Solid);
        }

        bool Dimension(Bar b, bool isV) => dims.Any(d => d.Vertical == isV && Math.Abs((isV ? d.A.X : d.A.Y) - b.C) < 3 && (isV ? Math.Min(d.A.Y, d.B.Y) : Math.Min(d.A.X, d.B.X)) < b.B && (isV ? Math.Max(d.A.Y, d.B.Y) : Math.Max(d.A.X, d.B.X)) > b.A);
        // Засечки и выносные линии проходят через концы размеров.
        bool Tick(Bar b, bool isV) => b.Length < m(2.5) && dims.Any(d => d.Vertical != isV && new[] { d.A, d.B }.Any(q => Math.Abs((isV ? q.X : q.Y) - b.C) < 4 && (isV ? q.Y : q.X) > b.A - 4 && (isV ? q.Y : q.X) < b.B + 4));
        int small = (int)Math.Max(10, m(0.35));
        List<Bar> lh = [.. Bars(thinH, small, trim).Where(b => !Dimension(b, false) && !Tick(b, false))], lv = [.. Bars(thinV, small, trim).Where(b => !Dimension(b, true) && !Tick(b, true))];
        // Полотно двери: короткая линия, один конец которой ни к чему не примыкает. Линия без обоих примыканий — надпись или мебель.
        static double Wide(Bar b) => b.T < 4 ? 0 : b.T / 2 + 2;
        bool Loose(Bar b, List<Bar> own, List<Bar> cross)
        {
            int tied = new[] { b.A, b.B }.Count(e => cross.Any(o => Math.Abs(o.C - e) < m(0.12) + Wide(o) && o.A < b.C + m(0.12) + Wide(b) && o.B > b.C - m(0.12) - Wide(b)) || own.Any(o => o != b && Math.Abs(o.C - b.C) <= 3 + Wide(b) / 2 && Math.Min(Math.Abs(o.A - e), Math.Abs(o.B - e)) < (b.Length < m(0.6) ? m(0.3) : m(1.3))));
            return tied == 0 || tied == 1 && b.Length < m(1.4);
        }
        List<Bar> ph = Pairs(lh, m), pv = Pairs(lv, m);
        for (int i = 0; i < 4; i++) { ph = [.. ph.Where(b => !Loose(b, ph, pv))]; pv = [.. pv.Where(b => !Loose(b, pv, ph))]; }
        if (ph.Concat(pv).Sum(b => b.Length) > extent * 1.5) return (ph, pv, Style.Double);

        // Однолинейный план: стены — самая большая связная сеть линий. Короткие линии рядом с длинной — остекление окна.
        List<Bar> NoGlass(List<Bar> x) => [.. x.Where(b => b.Length > m(4.2) || !x.Any(o => o.Length > b.Length * 1.3 && Math.Abs(o.C - b.C) > 2 && Math.Abs(o.C - b.C) < m(0.3) && o.A < b.A + 3 && o.B > b.B - 3))];
        (lh, lv) = (NoGlass(lh), NoGlass(lv));
        for (int i = 0; i < 4; i++) { lh = [.. lh.Where(b => !Loose(b, lh, lv))]; lv = [.. lv.Where(b => !Loose(b, lv, lh))]; }
        var nodes = lh.Select(b => (Bar: b, V: false)).Concat(lv.Select(b => (Bar: b, V: true))).ToList();
        var group = Enumerable.Range(0, nodes.Count).ToArray();
        int Find(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        double near = Math.Max(4, m(0.12));
        for (int i = 0; i < nodes.Count; i++)
            for (int j = i + 1; j < nodes.Count; j++)
            {
                var (a, b) = (nodes[i].Bar, nodes[j].Bar);
                bool touch = nodes[i].V != nodes[j].V ? b.C > a.A - near && b.C < a.B + near && a.C > b.A - near && a.C < b.B + near
                    : Math.Abs(a.C - b.C) <= 3 && Math.Max(a.A, b.A) - Math.Min(a.B, b.B) < m(1.3);
                if (touch) group[Find(i)] = Find(j);
            }
        if (nodes.Count == 0) return ([], [], Style.Single);
        int main = Enumerable.Range(0, nodes.Count).GroupBy(Find).MaxBy(g => g.Sum(i => nodes[i].Bar.Length))!.Key;
        List<Bar> Pick(bool isV) => [.. Enumerable.Range(0, nodes.Count).Where(i => Find(i) == main && nodes[i].V == isV && nodes[i].Bar.Length >= m(0.5)).Select(i => nodes[i].Bar)];
        return (Pick(false), Pick(true), Style.Single);
    }

    /// <summary>
    /// Толщина самых толстых линий: у каждой тёмной точки берётся меньший из отрезков по строке и по столбцу.
    /// 0 — сплошных стен нет. Без этой оценки на крупном плане поперечная стена попадает в продольную.
    /// </summary>
    private static double Stroke(Mask m, double from, double to)
    {
        var row = new int[m.D.Length];
        for (int y = 0; y < m.H; y++)
            for (int x = 0; x < m.W; x++)
            {
                int s = x;
                while (x < m.W && m.D[y * m.W + x]) x++;
                for (int i = s; i < x; i++) row[y * m.W + i] = x - s;
            }
        var count = new int[(int)Math.Max(to, 0) + 1];
        for (int x = 0; x < m.W; x++)
            for (int y = 0; y < m.H; y++)
            {
                int s = y;
                while (y < m.H && m.D[y * m.W + x]) y++;
                for (int i = s; i < y; i++)
                    if (Math.Min(row[i * m.W + x], y - s) is var t && t >= from && t < count.Length) count[t]++;
            }
        int total = count.Sum(), run = 0;
        for (int t = 0; t < count.Length; t++) if (total > 0 && (run += count[t]) >= total * 0.95) return t;
        return 0;
    }

    /// <summary>Стены, начерченные двумя параллельными линиями.</summary>
    private static List<Bar> Pairs(List<Bar> lines, Func<double, double> m)
    {
        var found = new List<Bar>();
        lines = [.. lines.OrderBy(b => b.C)];
        for (int i = 0; i < lines.Count; i++)
            for (int j = i + 1; j < lines.Count; j++)
            {
                var (a, b) = (lines[i], lines[j]);
                double d = b.C - a.C, x0 = Math.Max(a.A, b.A), x1 = Math.Min(a.B, b.B);
                if (d > m(0.65)) break;
                if (d < m(0.07) || x1 - x0 < Math.Max(m(0.5), 1.4 * d)) continue;
                found.Add(new((a.C + b.C) / 2, d + (a.T + b.T) / 2, x0, x1));
            }
        // Линии остекления лежат между гранями стены: пары внутри более толстой пары отбрасываются.
        return [.. found.Where(p => !found.Any(o => o.T > p.T * 1.25 && Math.Abs(o.C - p.C) < o.T / 2 && Math.Min(o.B, p.B) - Math.Max(o.A, p.A) > 0.8 * p.Length))];
    }

    /// <summary>Соединяет части одной стены через двери и окна.</summary>
    private static (List<Bar> Lines, List<(PlanObjectKind Kind, double A, double B, double C)> Holes, List<Bar> Open) Join(List<Bar> bars, Mask dark, Mask light, Style style, List<Bar> raw, Func<double, double> m)
    {
        var lines = new List<Bar>();
        var holes = new List<(PlanObjectKind, double, double, double)>();
        var open = new List<Bar>();
        var left = (style == Style.Solid ? bars.SelectMany(b => Split(dark, b, m)) : bars).OrderBy(b => b.A).ToList();
        while (left.Count > 0)
        {
            var first = left[0];
            left.RemoveAt(0);
            var parts = new List<Bar> { first };
            double c = first.C, t = first.T;
            for (int i = 0; i < left.Count; i++)
            {
                var b = left[i];
                if (Math.Abs(b.C - c) > Math.Max(3, Math.Min(t, b.T) * 0.4) || Math.Max(b.T, t) > 1.7 * Math.Min(b.T, t) + 2 || b.A - parts[^1].B > m(4.2)) continue;
                parts.Add(b);
                left.RemoveAt(i--);
                double sum = parts.Sum(p => p.Length);
                (c, t) = (parts.Sum(p => p.C * p.Length) / sum, parts.Sum(p => p.T * p.Length) / sum);
            }
            // Линии остекления касаются торцов стены и попадают в тот же отрезок, поэтому толщина и проёмы ищутся по всей длине.
            if (style == Style.Solid) (c, t) = Profile(dark, parts, c, m);
            double end = parts.Max(p => p.B), from = parts[0].A, to = from;
            void Close() { if (to - from >= m(0.3)) lines.Add(new(c, t, from, to)); }
            foreach (var (a, b) in style == Style.Solid ? Gaps(dark, c, t, from, end) : Between(parts))
            {
                double w = b - a;
                if (w <= Math.Max(m(0.3), 4)) continue;
                to = a;
                PlanObjectKind? kind = w < m(4.2) && style == Style.Solid && Glazed(light, c, t, a, b) ? PlanObjectKind.Window : w > m(0.5) && w < m(2.6) && Swing(light, c, t, a, b, m(0.02)) ? PlanObjectKind.Door : null;
                if (kind is { } found) { holes.Add((found, a, b, c)); continue; }
                Close();
                if (w < m(2.6) && b < end - 2) open.Add(new(c, t, a, b));
                from = to = b;
            }
            to = end;
            Close();
            // В двухлинейной стене окно — ещё одна линия между её гранями.
            if (style == Style.Single)
                foreach (var g in raw.Where(g => c - g.C > 2 && c - g.C < m(0.3) && g.A > parts[0].A - 3 && g.B < end + 3 && g.Length > m(0.4) && g.Length < m(4.2) && raw.Any(o => Math.Abs(o.C - c - (c - g.C)) < 3 && Math.Abs(o.A - g.A) < 6 && Math.Abs(o.B - g.B) < 6)))
                    if (!holes.Any(o => o.Item4 == c && o.Item2 < g.B && o.Item3 > g.A)) holes.Add((PlanObjectKind.Window, g.A, g.B, c));
            if (style == Style.Double)
                foreach (var g in raw.Where(g => Math.Abs(g.C - c) < t * 0.3 && g.A > parts[0].A - 3 && g.B < end + 3 && g.Length > m(0.4) && g.Length < m(4.2)).OrderBy(g => g.A))
                    if (!holes.Any(o => o.Item4 == c && o.Item2 < g.B && o.Item3 > g.A)) holes.Add((PlanObjectKind.Window, g.A, g.B, c));
        }
        return (lines, holes, open);
    }

    /// <summary>Середина и толщина стены по поперечным срезам: тонкие линии окон на них не влияют.</summary>
    private static (double C, double T) Profile(Mask dark, List<Bar> parts, double c, Func<double, double> m)
    {
        var cuts = new List<(double C, double T)>();
        int reach = (int)Math.Ceiling(m(0.6)), step = Math.Max(1, (int)(parts.Sum(p => p.Length) / 400));
        foreach (var p in parts)
            for (int x = (int)p.A; x < p.B; x += step)
            {
                int best = 0, at = 0, run = 0;
                for (int y = (int)c - reach; y <= c + reach; y++) { run = dark[x, y] ? run + 1 : 0; if (run > best) (best, at) = (run, y); }
                if (best >= m(0.05) && best <= m(1)) cuts.Add((at - best / 2.0 + 1, best));
            }
        // Пересечения с поперечными стенами длиннее; среди остальных берётся середина.
        return cuts.Count == 0 ? (c, parts.Average(p => p.T)) : (cuts.Select(x => x.C).Order().ElementAt(cuts.Count / 2), cuts.Select(x => x.T).Order().ElementAt(cuts.Count / 2));
    }

    /// <summary>Делит отрезок там, где наружная стена переходит в перегородку на той же прямой.</summary>
    private static IEnumerable<Bar> Split(Mask dark, Bar b, Func<double, double> m)
    {
        int reach = (int)Math.Ceiling(Math.Max(b.T, m(0.5)));
        var cut = new List<(int X, int T)>();
        for (int x = (int)b.A; x < b.B; x++)
        {
            int best = 0, run = 0;
            for (int y = (int)b.C - reach; y <= b.C + reach; y++) { run = dark[x, y] ? run + 1 : 0; best = Math.Max(best, run); }
            if (best >= m(0.05) && best <= m(0.8)) cut.Add((x, best));
        }
        double from = b.A;
        int start = 0;
        double long0 = m(0.8);
        for (int i = 0; i < cut.Count; i++)
        {
            // Новый участок считается, если другая толщина держится не меньше 0,8 м подряд.
            int k = i;
            while (k < cut.Count && cut[k].X - cut[i].X == k - i && cut[k].X - cut[i].X < long0 && Differs(cut[k].T, cut[i].T, 1.25) == false) k++;
            if (k - i < long0) continue;
            double before = i - start < long0 * 0.5 ? cut[i].T : cut[start..i].Select(c => c.T).Order().ElementAt((i - start) / 2);
            if (Differs(cut[i].T, before, 1.6) && cut[i].X - from > long0) { yield return b with { T = before, A = from, B = cut[i].X }; from = cut[i].X; start = i; }
            i = k - 1;
        }
        yield return b with { A = from };
        static bool Differs(double a, double b, double k) => Math.Max(a, b) > k * Math.Min(a, b) + 1;
    }

    private static List<(double A, double B)> Between(List<Bar> parts)
    {
        var list = new List<(double, double)>();
        double to = parts[0].B;
        foreach (var p in parts.Skip(1)) { if (p.A > to) list.Add((to, p.A)); to = Math.Max(to, p.B); }
        return list;
    }

    /// <summary>Участки, где сплошной стены нет. Короткие простенки между проёмами сохраняются.</summary>
    private static List<(double A, double B)> Gaps(Mask dark, double c, double t, double from, double to)
    {
        var list = new List<(double, double)>();
        // Сплошной участок может быть смещён на долю толщины: части одной стены чертят не строго в линию.
        int y0 = (int)Math.Round(c - t * 0.9), y1 = (int)Math.Round(c + t * 0.9), start = -1, x1 = (int)to;
        for (int x = (int)from; x <= x1; x++)
        {
            int best = 0, run = 0;
            for (int y = y0; y <= y1; y++) { run = dark[x, y] ? run + 1 : 0; best = Math.Max(best, run); }
            bool full = best >= 0.65 * t;
            if (!full && start < 0) start = x;
            if ((full || x == x1) && start >= 0) { if (x - start > 2) list.Add((start, x)); start = -1; }
        }
        return list;
    }

    private static bool Glazed(Mask dark, double c, double t, double a, double b)
    {
        int lines = 0, n = Math.Max(1, (int)(b - a) - 2);
        for (int y = (int)Math.Floor(c - t / 2) - 1; y <= Math.Ceiling(c + t / 2) + 1; y++)
        {
            int hit = 0;
            for (int i = 1; i <= n; i++) if (dark[(int)a + i, y] || dark[(int)a + i, y + 1]) hit++;
            if (hit >= 0.85 * n) lines++;
        }
        return lines >= 1;
    }

    /// <summary>Дуга открывания двери: четверть окружности от одного края проёма к другому.</summary>
    private static bool Swing(Mask dark, double c, double t, double a, double b, double blur)
    {
        double w = b - a;
        int near = Math.Clamp((int)Math.Round(blur), 1, 3);
        foreach (double r0 in (double[])[w, w / 2])
        {
            int found = 0;
            foreach (var (x, dir) in new[] { (a, 1), (b, -1) })
            {
                bool arc = false;
                foreach (int side in (int[])[-1, 1])
                    foreach (double y in (double[])[c, c - t / 2, c + t / 2])
                        foreach (double k in (double[])[0.94, 1, 1.06])
                        {
                            if (arc) break;
                            int hit = 0, inside = 0;
                            for (int i = 0; i < 15; i++)
                            {
                                double g = (12 + i * 4.7) * Math.PI / 180, r = r0 * k;
                                if (dark.Near(x + dir * r * Math.Cos(g), y + side * r * Math.Sin(g), near)) hit++;
                                if (dark.Near(x + dir * r * 0.7 * Math.Cos(g), y + side * r * 0.7 * Math.Sin(g), 0)) inside++;
                            }
                            arc = hit >= 12 && inside <= 5;
                        }
                if (arc) found++;
            }
            // Однопольной двери хватает одной дуги, двупольной нужны обе.
            if (found >= (r0 == w ? 1 : 2)) return true;
        }
        return false;
    }

    /// <summary>Концы стен дотягиваются до перпендикулярной стены: чертёж редко сходится точно.</summary>
    private static void Extend(List<ReadWall> walls, List<(double X0, double Y0, double X1, double Y1)> rects, double reach)
    {
        for (int i = 0; i < walls.Count; i++)
        {
            var w = walls[i];
            bool h = Math.Abs(w.A.Y - w.B.Y) < 1e-6;
            double c = h ? w.A.Y : w.A.X, a = h ? w.A.X : w.A.Y, b = h ? w.B.X : w.B.Y, a1 = a, b1 = b;
            foreach (var o in walls)
            {
                if (Math.Abs(o.A.Y - o.B.Y) < 1e-6 == h) continue;
                double oc = h ? o.A.X : o.A.Y, o0 = h ? o.A.Y : o.A.X, o1 = h ? o.B.Y : o.B.X;
                if (c < o0 - reach || c > o1 + reach) continue;
                if (Math.Abs(oc - a) <= reach + o.Thickness / 2) a1 = Math.Min(a1, oc);
                if (Math.Abs(oc - b) <= reach + o.Thickness / 2) b1 = Math.Max(b1, oc);
            }
            // Ось стены проводится до оси соседней: лишняя половина толщины на концах убирается.
            foreach (var o in walls)
            {
                if (Math.Abs(o.A.Y - o.B.Y) < 1e-6 == h) continue;
                double oc = h ? o.A.X : o.A.Y, o0 = h ? o.A.Y : o.A.X, o1 = h ? o.B.Y : o.B.X;
                if (c < o0 - reach || c > o1 + reach) continue;
                if (oc > a1 && oc - a1 <= o.Thickness * 0.75) a1 = oc;
                if (oc < b1 && b1 - oc <= o.Thickness * 0.75) b1 = oc;
            }
            if (b1 - a1 < 1) continue;
            walls[i] = h ? w with { A = new(a1, c), B = new(b1, c) } : w with { A = new(c, a1), B = new(c, b1) };
            double t = Math.Max(w.Thickness, 1) / 2, x0 = Math.Min(a, a1), x1 = Math.Max(b, b1);
            rects.Add(h ? (x0, c - t, x1, c + t) : (c - t, x0, c + t, x1));
        }
    }

    // ---------- Помещения ----------

    /// <summary>Замкнутые стенами области. Границы — внутренние грани стен.</summary>
    private static List<ReadRoom> Rooms(List<(double X0, double Y0, double X1, double Y1)> rects, IReadOnlyList<TextMark> texts, Func<double, double> m)
    {
        if (rects.Count < 4) return [];
        rects = [.. rects.Select(r => (r.X1 - r.X0 < 4, r.Y1 - r.Y0 < 4) switch { (true, _) => ((r.X0 + r.X1) / 2 - 2, r.Y0, (r.X0 + r.X1) / 2 + 2, r.Y1), (_, true) => (r.X0, (r.Y0 + r.Y1) / 2 - 2, r.X1, (r.Y0 + r.Y1) / 2 + 2), _ => r })];
        // Координаты ближе 2 точек считаются одной: иначе грань делится на ступеньки.
        static double[] Cuts(IEnumerable<double> v)
        {
            var list = new List<double>();
            foreach (double x in v.Order()) if (list.Count == 0 || x - list[^1] > 2) list.Add(x);
            return [double.NegativeInfinity, .. list, double.PositiveInfinity];
        }
        double[] xs = Cuts(rects.SelectMany(r => new[] { r.X0, r.X1 })), ys = Cuts(rects.SelectMany(r => new[] { r.Y0, r.Y1 }));
        static int At(double[] c, double v) { int best = 1; for (int i = 2; i < c.Length - 1; i++) if (Math.Abs(c[i] - v) < Math.Abs(c[best] - v)) best = i; return best; }
        // Тонкая стена не должна занять соседнюю широкую ячейку, если её грани слились в одну координату.
        static (int, int) Cells(double[] c, double a, double b)
        {
            int i = At(c, a), j = At(c, b);
            return j > i ? (i, j) : c[i + 1] - c[i] < c[i] - c[i - 1] ? (i, i + 1) : (i - 1, i);
        }
        int w = xs.Length - 1, h = ys.Length - 1;
        var wall = new bool[w, h];
        foreach (var r in rects)
        {
            var (x0, x1) = Cells(xs, r.X0, r.X1);
            var (y0, y1) = Cells(ys, r.Y0, r.Y1);
            for (int x = x0; x < x1 && x < w; x++) for (int y = y0; y < y1 && y < h; y++) wall[x, y] = true;
        }
        var region = new int[w, h];
        var rooms = new List<ReadRoom>();
        int id = 0;
        for (int sy = 0; sy < h; sy++)
            for (int sx = 0; sx < w; sx++)
            {
                if (wall[sx, sy] || region[sx, sy] != 0) continue;
                id++;
                var cells = new List<(int X, int Y)>();
                var queue = new Queue<(int, int)>([(sx, sy)]);
                region[sx, sy] = id;
                bool outside = false;
                while (queue.TryDequeue(out var q))
                {
                    var (x, y) = q;
                    cells.Add(q);
                    if (x == 0 || y == 0 || x == w - 1 || y == h - 1) outside = true;
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < w && ny < h && !wall[nx, ny] && region[nx, ny] == 0) { region[nx, ny] = id; queue.Enqueue((nx, ny)); }
                }
                if (outside) continue;
                double area = cells.Sum(c => (xs[c.X + 1] - xs[c.X]) * (ys[c.Y + 1] - ys[c.Y]));
                double wide = cells.Max(c => xs[c.X + 1]) - cells.Min(c => xs[c.X]), tall = cells.Max(c => ys[c.Y + 1]) - cells.Min(c => ys[c.Y]);
                if (area < m(1) * m(1) * 1.2 || Math.Min(wide, tall) < m(0.6)) continue;
                var outline = Trace(region, id, sx, sy, xs, ys);
                var inside = texts.Where(t => Shapes.Contains(outline, t.Center)).OrderBy(t => t.Y).ToList();
                double? printed = inside.Select(t => AreaText().Match(t.Text)).Where(x => x.Success).Select(x => (double?)double.Parse(x.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture)).FirstOrDefault();
                var name = string.Join(' ', inside.Select(t => AreaText().Replace(t.Text, "").Trim(' ', ',', ';', '\u2014', '-')).Where(x => x.Any(char.IsLetter) && ParseMeters(x) is null));
                rooms.Add(new(outline, name.Length <= 60 ? name : name[..60], printed));
            }
        return rooms;
    }

    /// <summary>Внешний контур области из ячеек; область слева по ходу обхода остаётся справа.</summary>
    private static List<Point2> Trace(int[,] region, int id, int sx, int sy, double[] xs, double[] ys)
    {
        bool In(int x, int y) => x >= 0 && y >= 0 && x < region.GetLength(0) && y < region.GetLength(1) && region[x, y] == id;
        var points = new List<Point2>();
        // Начало — левый верхний угол первой ячейки, движение вправо по верхней грани.
        int x = sx, y = sy, dx = 1, dy = 0;
        do
        {
            points.Add(new(xs[x], ys[y]));
            while (true)
            {
                x += dx; y += dy;
                // Ячейки впереди: справа и слева от направления движения.
                (int X, int Y) right = (x + (dx - dy - 1) / 2, y + (dy + dx - 1) / 2), left = (x + (dx + dy - 1) / 2, y + (dy - dx - 1) / 2);
                if (In(left.X, left.Y)) { (dx, dy) = (dy, -dx); break; }
                if (!In(right.X, right.Y)) { (dx, dy) = (-dy, dx); break; }
            }
        } while ((x, y) != (sx, sy) && points.Count < 4000);
        return points;
    }

    /// <summary>Лестница: не меньше пяти одинаковых линий с равным шагом проступи.</summary>
    private static List<List<Point2>> Stairs(List<Bar> bars, bool isV, Func<double, double> m)
    {
        var found = new List<List<Point2>>();
        var left = bars.Where(b => b.Length > m(0.7) && b.Length < m(4)).OrderBy(b => b.C).ToList();
        while (left.Count > 0)
        {
            var run = new List<Bar> { left[0] };
            left.RemoveAt(0);
            for (int i = 0; i < left.Count; i++)
            {
                var b = left[i];
                double step = b.C - run[^1].C;
                if (step > m(0.42)) break;
                if (Math.Abs(b.A - run[0].A) > 4 || Math.Abs(b.B - run[0].B) > 4 || step < m(0.2) || run.Count > 1 && Math.Abs(step - (run[1].C - run[0].C)) > Math.Max(2.5, m(0.03))) continue;
                run.Add(b);
                left.RemoveAt(i--);
            }
            if (run.Count < 5) continue;
            Point2 a = new(run[0].A, run[0].C), z = new(run[0].B, run[^1].C);
            found.Add(isV ? [new(a.Y, a.X), new(z.Y, z.X)] : [a, z]);
        }
        return found;
    }

    // ---------- Предложения ----------

    /// <summary>Превращает черновик в предложения. Объекты, которые на этаже уже есть, повторно не предлагаются.</summary>
    /// <param name="unitsPerPixel">Единиц плана в одном пикселе изображения.</param>
    /// <param name="read">Кто прочитал надписи.</param>
    public static SuggestionSet Suggest(ProjectState s, Guid floor, PlanDraft d, double unitsPerPixel, Origin read)
    {
        var plan = s.PlanOf(floor) ?? throw new DomainException("У этажа нет плана.");
        Point2 U(Point2 p) => new(Math.Clamp(p.X * unitsPerPixel, 0, plan.Width), Math.Clamp(p.Y * unitsPerPixel, 0, plan.Height));
        var items = new List<Suggestion>();
        var notes = new List<string>(d.Notes);
        double metersPerUnit = d.MetersPerPixel is { } k ? k / unitsPerPixel : plan.MetersPerUnit;

        var dims = d.Dimensions.Where(x => x.Meters is not null).OrderByDescending(x => x.Length).ToList();
        var good = d.MetersPerPixel is { } mpp ? dims.Where(x => Agrees(x, mpp)).ToList() : [];
        if (d.MetersPerPixel is null) foreach (var x in dims.Take(4)) items.Add(new ScaleSuggestion(floor, U(x.A), U(x.B), x.Meters!.Value, $"Прочитано «{x.Text}». Размеры расходятся, примите только верный.", read));
        else
        {
            if (plan.Calibration is null && good.Count > 0) items.Add(new ScaleSuggestion(floor, U(good[0].A), U(good[0].B), good[0].Meters!.Value, $"Прочитано «{good[0].Text}». Согласуется размеров: {good.Count} из {dims.Count}.", read));
            foreach (var x in good.Skip(plan.Calibration is null ? 1 : 0).Take(2)) items.Add(new CheckSuggestion(floor, U(x.A), U(x.B), x.Meters!.Value, $"Прочитано «{x.Text}».", read));
            foreach (var x in dims.Except(good).Take(6))
                items.Add(new CheckSuggestion(floor, U(x.A), U(x.B), x.Meters!.Value, $"Прочитано «{x.Text}», а по масштабу {x.Length * d.MetersPerPixel.Value:0.##} м. Возможна ошибка чтения: исправьте или отклоните.", read));
        }
        int unread = d.Dimensions.Count(x => x.Meters is null);
        if (unread > 0) notes.Add($"Размерных линий без прочитанного числа: {unread}.");

        // Сравнение с имеющимися объектами — в метрах по текущему масштабу плана.
        double near = 0.35 / plan.MetersPerUnit;
        var have = s.PlanObjects.Values.Where(o => o.FloorId == floor).Select(o => (o.Kind, Points: o.Points.Select(p => plan.ToPlan(p)).ToList())).ToList();
        bool Known(PlanObjectKind kind, IReadOnlyList<Point2> p)
        {
            if (kind == PlanObjectKind.Room) { var c = CommandParser.Center(p); return have.Any(o => o.Kind == kind && Shapes.Contains(o.Points.Count == 2 ? Box(o.Points) : o.Points, c)); }
            var mid = new Point2(p.Average(q => q.X), p.Average(q => q.Y));
            return have.Any(o => o.Kind == kind && (kind == PlanObjectKind.Stairs ? Shapes.Contains(Box(o.Points), mid)
                : Enumerable.Range(0, o.Points.Count - 1).Any(i => new[] { p[0], mid, p[^1] }.Count(q => Shapes.DistanceTo(q, o.Points[i], o.Points[i + 1]) < near) >= 2)));
        }
        static List<Point2> Box(List<Point2> p) { double x0 = p.Min(q => q.X), x1 = p.Max(q => q.X), y0 = p.Min(q => q.Y), y1 = p.Max(q => q.Y); return [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)]; }
        int known = 0;
        void Object(PlanObjectKind kind, IReadOnlyList<Point2> p, string name, string why, double? thickness = null, Origin by = Origin.Rules)
        {
            var points = p.Select(U).ToList();
            if (Known(kind, points)) { known++; return; }
            items.Add(new ObjectSuggestion(kind, floor, [.. points], name, why, by) { Thickness = thickness });
        }
        string L(double px) => $"{px * unitsPerPixel * metersPerUnit:0.##} м";
        foreach (var w in d.Walls) Object(PlanObjectKind.Wall, [w.A, w.B], "", $"Длина {L(w.A.DistanceTo(w.B))}, толщина {L(w.Thickness)}.", w.Thickness * unitsPerPixel);
        foreach (var o in d.Openings) Object(o.Kind, [o.A, o.B], "", $"Ширина {L(o.A.DistanceTo(o.B))}. {(o.Kind == PlanObjectKind.Door ? "Найдена дуга открывания." : "Найдены линии остекления.")}");
        foreach (var p in d.Stairs) Object(PlanObjectKind.Stairs, p, "", "Найдены равные ступени.");
        int number = 0;
        foreach (var r in d.Rooms)
        {
            double area = Shapes.Area(r.Points) * Math.Pow(unitsPerPixel * metersPerUnit, 2);
            string why = $"Площадь {area:0.#} м²" + (r.PrintedArea is { } a ? Math.Abs(a - area) <= Math.Max(0.5, a * 0.05) ? $", на плане написано {a:0.#}." : $", а на плане написано {a:0.#}: проверьте границы и масштаб." : ".");
            Object(PlanObjectKind.Room, r.Points, r.Name.Length > 0 ? r.Name : $"Помещение {++number}", r.Name.Length > 0 ? why : $"{why} Название не прочитано.", by: r.Name.Length > 0 ? read : Origin.Rules);
        }
        if (known > 0) notes.Add($"Уже есть на плане и не предлагаются: {known}.");
        if (items.Count == 0) notes.Add("Новых предложений нет.");
        return new("Распознавание плана", [.. items], [.. notes]);
    }
}
