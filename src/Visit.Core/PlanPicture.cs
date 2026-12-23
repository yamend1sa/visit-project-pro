namespace Visit.Core;

/// <summary>Что говорит о линии название её слоя.</summary>
public enum LineRole : byte { Any, Wall, Door, Window, Opening }

/// <summary>
/// Чертёж для поиска стен: насколько каждая точка темнее бумаги, 0…255. Сканы, фото и цветные планы приводятся
/// к одному виду, а размер точки — к сантиметру на объекте, поэтому дальше важны только метры.
/// </summary>
public sealed class PlanPicture
{
    /// <summary>Желаемая сторона точки, м: тонкая перегородка 5 см занимает четыре точки.</summary>
    public const double Target = 0.0125;
    private const double MaxPoints = 64e6;

    public int Width { get; }
    public int Height { get; }
    public byte[] Ink { get; }
    /// <summary>Сторона точки, м.</summary>
    public double Cell { get; }
    /// <summary>У векторного чертежа — <see cref="LineRole"/> каждой точки, у изображения null.</summary>
    public byte[]? Roles { get; }
    /// <summary>Порог, который лучше всего делит краску на бледную и тёмную.</summary>
    public int Dark { get; }
    /// <summary>Порог, выше которого точка — уже не бумага и не зерно сканера.</summary>
    public int Light { get; }
    /// <summary>Перепад, с которого бледная линия заметна на фоне зерна.</summary>
    public int Faint { get; }
    /// <summary>Сколько точек картинки занимает одна точка исходного изображения: в увеличенном скане линии толще.</summary>
    public double Blur { get; }

    /// <summary>Наклон стен на чертеже, градусы: лист отсканирован неровно или здание стоит под углом.</summary>
    public double TurnDeg => Math.Atan2(_sin, _cos) * 180 / Math.PI;

    // Картинка повёрнута так, чтобы стены шли вдоль строк и столбцов: на сканах и фото лист лежит неровно.
    private readonly double _cos = 1, _sin;
    private readonly Point2 _shift, _center;

    private PlanPicture(int width, int height, byte[] ink, double cell, double turn, Point2 shift, Point2 center, byte[]? roles = null, double blur = 1)
    {
        Blur = blur;
        (Width, Height, Ink, Cell, Roles, _shift, _center) = (width, height, ink, cell, roles, shift, center);
        (_cos, _sin) = (Math.Cos(turn), Math.Sin(turn));
        var n = new long[256];
        for (int i = 0; i < ink.Length; i += 3) n[ink[i]]++;
        // Зерно оценивается по трём четвертям бумаги: края линий и бледная мебель в эту долю не попадают.
        int grain = 0;
        for (long left = (long)(0.75 * n[..60].Sum()); grain < 20 && (left -= n[grain]) > 0;) grain++;
        grain *= 3;
        Array.Clear(n, 0, grain + 1);
        Dark = Math.Clamp(Otsu(n), Math.Max(64, 3 * grain), 170);
        Light = Math.Clamp(Math.Max((int)(Dark * 0.45), 2 * grain), 36, 80);
        Faint = Math.Max(Math.Max(16, Light / 3), grain);
    }

    /// <summary>Место точки картинки на чертеже, м от его левого верхнего угла.</summary>
    public Point2 ToMeters(Point2 p)
    {
        double x = p.X - _center.X, y = p.Y - _center.Y;
        return new((x * _cos - y * _sin + _shift.X) * Cell, (x * _sin + y * _cos + _shift.Y) * Cell);
    }

    /// <param name="pixels">Точки изображения по строкам: 0xAARRGGBB.</param>
    /// <param name="metersPerPixel">Масштаб плана: метров на объекте в одной точке изображения.</param>
    public static PlanPicture FromImage(uint[] pixels, int width, int height, double metersPerPixel)
    {
        var ink = InkOf(pixels, width, height);
        double k = Math.Min(metersPerPixel / Target, Math.Sqrt(MaxPoints / ((double)width * height)));
        k = Math.Min(k, 4);
        int w = width, h = height;
        if (k is not (> 0.8 and < 1.3))
        {
            (w, h) = (Math.Max(1, (int)Math.Round(width * k)), Math.Max(1, (int)Math.Round(height * k)));
            ink = Resize(ink, width, height, w, h);
        }
        ink = Calm(ink, w, h);
        Settle(ink);
        double cell = metersPerPixel * width / w;
        double blur = Math.Max(1, (double)w / width);
        var level = new PlanPicture(w, h, ink, cell, 0, new(0.5, 0.5), default, blur: blur);
        double turn = Slope(level);
        if (Math.Abs(turn) < 0.0035) return level;

        // Поворот вокруг середины: лист становится чуть больше, углы заполняются чистой бумагой.
        double cos = Math.Cos(turn), sin = Math.Sin(turn);
        int nw = (int)Math.Ceiling(w * Math.Abs(cos) + h * Math.Abs(sin)), nh = (int)Math.Ceiling(w * Math.Abs(sin) + h * Math.Abs(cos));
        var straight = new byte[nw * nh];
        Parallel.For(0, nh, y =>
        {
            for (int x = 0; x < nw; x++)
            {
                double dx = x - nw / 2.0, dy = y - nh / 2.0, u = dx * cos - dy * sin + w / 2.0, v = dx * sin + dy * cos + h / 2.0;
                int u0 = (int)Math.Floor(u), v0 = (int)Math.Floor(v);
                if (u0 < 0 || v0 < 0 || u0 >= w - 1 || v0 >= h - 1) continue;
                double tu = u - u0, tv = v - v0;
                int i = v0 * w + u0;
                straight[y * nw + x] = (byte)((ink[i] * (1 - tu) + ink[i + 1] * tu) * (1 - tv) + (ink[i + w] * (1 - tu) + ink[i + w + 1] * tu) * tv + 0.5);
            }
        });
        return new(nw, nh, straight, cell, turn, new(w / 2.0 + 0.5, h / 2.0 + 0.5), new(nw / 2.0, nh / 2.0), blur: blur);
    }

    /// <summary>Векторный чертёж: линии проводятся толщиной в одну точку.</summary>
    /// <param name="paths">Ломаные в метрах от левого верхнего угла чертежа.</param>
    public static PlanPicture FromLines(IReadOnlyCollection<(LineRole Role, IReadOnlyList<Point2> Points)> paths)
    {
        var parts = paths.SelectMany(p => p.Points.Zip(p.Points.Skip(1), (a, b) => (a, b, p.Role))).ToList();
        double turn = Main(parts.Where(s => s.Role is LineRole.Any or LineRole.Wall).Select(s => (s.b.X - s.a.X, s.b.Y - s.a.Y)));
        if (Math.Abs(turn) < 1e-4) turn = 0;
        double cos = Math.Cos(turn), sin = Math.Sin(turn);
        Point2 Level(Point2 p) => new(p.X * cos + p.Y * sin, p.Y * cos - p.X * sin);
        // Чертёж с названным слоем стен просматривается только вокруг них: участок и рамка листа отняли бы точность.
        var walls = parts.Where(s => s.Role == LineRole.Wall).ToList();
        var seen = (walls.Sum(s => s.a.DistanceTo(s.b)) > 8 ? walls : parts).SelectMany(s => new[] { Level(s.a), Level(s.b) }).DefaultIfEmpty().ToList();
        const double field = 2;
        double x0 = seen.Min(p => p.X) - field, y0 = seen.Min(p => p.Y) - field, nw = seen.Max(p => p.X) + field - x0, nh = seen.Max(p => p.Y) + field - y0;
        double cell = Math.Max(0.01, Math.Sqrt(nw * nh / MaxPoints));
        int w = (int)(nw / cell) + 1, h = (int)(nh / cell) + 1;
        byte[] ink = new byte[w * h], roles = new byte[w * h];
        foreach (var (from, to, role) in parts)
        {
            Point2 a = Level(from), b = Level(to);
            double ax = (a.X - x0) / cell, ay = (a.Y - y0) / cell, dx = (b.X - a.X) / cell, dy = (b.Y - a.Y) / cell, start = 0, end = 1;
            // За краем картинки линия не проводится: у чертежей бывают объекты в километрах от плана.
            void Cut(double at, double step, double most)
            {
                if (Math.Abs(step) < 1e-9) { if (at < 0 || at > most) end = -1; return; }
                double t0 = -at / step, t1 = (most - at) / step;
                (start, end) = (Math.Max(start, Math.Min(t0, t1)), Math.Min(end, Math.Max(t0, t1)));
            }
            Cut(ax, dx, w - 1);
            Cut(ay, dy, h - 1);
            if (end < start) continue;
            int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) * (end - start)));
            for (int j = 0; j <= n; j++)
            {
                double s = start + (end - start) * j / n;
                int px = (int)Math.Round(ax + dx * s), py = (int)Math.Round(ay + dy * s);
                if ((uint)px >= (uint)w || (uint)py >= (uint)h) continue;
                ink[py * w + px] = 255;
                ref byte r = ref roles[py * w + px];
                if (r != (byte)LineRole.Wall && role != LineRole.Any) r = (byte)role;
            }
        }
        return new(w, h, ink, cell, turn, default, new(-x0 / cell, -y0 / cell), roles);
    }

    /// <summary>Зернистая бумага темнее своих самых светлых точек: её обычный уровень принимается за ноль.</summary>
    private static void Settle(byte[] ink)
    {
        var n = new long[256];
        for (int i = 0; i < ink.Length; i += 3) n[ink[i]]++;
        int paper = Enumerable.Range(2, 88).MaxBy(i => n[i - 2] + n[i - 1] + n[i] + n[i + 1] + n[i + 2]);
        if (paper < 8) return;
        Parallel.For(0, 256, k => { for (int i = (int)((long)ink.Length * k / 256); i < (long)ink.Length * (k + 1) / 256; i++) ink[i] = (byte)(Math.Max(0, ink[i] - paper) * 255 / (255 - paper)); });
    }

    /// <summary>Наклон листа, радианы: главное направление линий, −45…45°.</summary>
    private static double Slope(PlanPicture p)
    {
        var mask = new bool[p.Ink.Length];
        Parallel.For(0, p.Height, y => { for (int i = y * p.Width; i < (y + 1) * p.Width; i++) mask[i] = p.Ink[i] >= p.Dark; });
        return Main(PlanStrokes.Trace(mask, p.Width, p.Height, (int)(1.1 / p.Cell), 0.5 / p.Cell).Where(s => s.Length > 3 * s.Thick).Select(s => (s.B.X - s.A.X, s.B.Y - s.A.Y)));
    }

    private static double Main(IEnumerable<(double X, double Y)> along)
    {
        const int N = 900;
        var weight = new double[N];
        var all = new List<(double Angle, double Length)>();
        foreach (var (x, y) in along)
        {
            double length = Math.Sqrt(x * x + y * y), a = Math.Atan2(y, x) / (Math.PI / 2);
            if (length == 0) continue;
            a -= Math.Floor(a);
            all.Add((a, length));
            weight[(int)(a * N) % N] += length;
        }
        if (all.Count == 0) return 0;
        int best = Enumerable.Range(0, N).MaxBy(i => Enumerable.Range(-5, 11).Sum(k => weight[(i + k + N) % N]));
        double at = (best + 0.5) / N, sum = 0, shift = 0;
        foreach (var (a, l) in all) { double d = a - at; d -= Math.Round(d); if (Math.Abs(d) < 0.009) { sum += l; shift += l * d; } }
        at += sum > 0 ? shift / sum : 0;
        return (at - Math.Round(at)) * Math.PI / 2;
    }

    private static int Otsu(long[] n)
    {
        double total = n.Sum(), sum = 0, all = 0, seen = 0, best = -1;
        for (int i = 0; i < 256; i++) all += i * (double)n[i];
        int at = 128;
        for (int i = 0; i < 256; i++)
        {
            seen += n[i];
            sum += i * (double)n[i];
            if (seen == 0 || seen == total) continue;
            double a = sum / seen, b = (all - sum) / (total - seen), split = seen * (total - seen) * (a - b) * (a - b);
            if (split > best) (best, at) = (split, i);
        }
        return at;
    }

    /// <summary>Зерно сканера и камеры сглаживается; чистый чертёж не меняется, чтобы не бледнели тонкие линии.</summary>
    private static byte[] Calm(byte[] ink, int w, int h)
    {
        long grain = 0, paper = 0;
        for (int i = w; i < ink.Length - 1; i += 5) if (ink[i] < 70 && ink[i - 1] < 70 && ink[i + 1] < 70) { paper++; if (ink[i] > 0) grain++; }
        if (paper == 0 || grain < 0.12 * paper) return ink;
        var calm = new byte[ink.Length];
        Parallel.For(1, h - 1, y =>
        {
            for (int i = y * w + 1; i < (y + 1) * w - 1; i++)
                calm[i] = (byte)((4 * ink[i] + 2 * (ink[i - 1] + ink[i + 1] + ink[i - w] + ink[i + w]) + ink[i - w - 1] + ink[i - w + 1] + ink[i + w - 1] + ink[i + w + 1]) / 16);
        });
        return calm;
    }

    /// <summary>Назначение линии по названиям слоя и блока; null — размер, текст, мебель и прочее, в чём стен не ищут.</summary>
    /// <param name="blocks">Имена блоков от внешнего к внутреннему через «/».</param>
    /// <param name="size">Наибольшая сторона линии, м: имя блока с целым планом ничего не говорит о его линиях.</param>
    public static LineRole? RoleOf(string layer, string? blocks = null, double size = 0)
    {
        if (blocks is not null && size < 3.5)
            foreach (string block in blocks.Split('/').Reverse())
            {
                if (block.StartsWith("*р")) return null;
                var role = Role(block, true);
                if (role != LineRole.Any) return role;
            }
        return Role(layer, false);
    }

    private static LineRole? Role(string name, bool block)
    {
        string s = name.ToLowerInvariant();
        bool Has(params ReadOnlySpan<string> words) { foreach (string w in words) if (s.Contains(w)) return true; return false; }
        if (Has("dim", "разм", "text", "текст", "надпис", "anno", "осев", "оси", "axis", "axes", "grid", "сетка", "furn", "мебел", "сантех", "plumb", "hatch", "patt", "штрих", "defpoints", "viewport", "рамк", "штамп", "title", "озелен", "tree", "stem", "footing", "footer", "fndn", "foundation", "фундам", "slab", "beam", "балка", "балки", "roof", "кровл", "крыш", "ceil", "потол", "hvac", "вентил", "elec", "электр", "light", "освещ", "розет", "plant", "topogr", "топогр", "рельеф", "landsc", "ландш", "благоустр", "equip", "оборуд", "projection", "проекц", "casework", "texture", "revis", "leader", "вынос")) return null;
        bool door = Has("door", "двер", "есік", "есик", "tür", "tuer", "porte", "puerta"), window = Has("window", "окн", "окон", "терезе", "fenster", "fenêtre", "fenetre", "ventana", "glaz", "остекл", "витраж");
        // Марки проёмов по ГОСТ: Д-1, ДГ21-9, ОК-2, ОП В2.
        if (block && !door && !window) (door, window) = (Mark(s, "дверь", "дг", "до", "дн", "дв", "д"), Mark(s, "ок", "ор", "оп", "ос"));
        if (door || window) return door && window ? LineRole.Opening : door ? LineRole.Door : LineRole.Window;
        if (Has("opening", "проем", "проём")) return LineRole.Opening;
        if (Has("wall", "стен", "перегор", "қабырға", "кабырга", "mauer", "wand", "pared", "muro", "partition", "кладк")) return LineRole.Wall;
        return block && Has("fixt", "toilet", "sink", "bath", "wash", "shower", "lavat", "sofa", "chair", "desk", "table", "унитаз", "раков", "умыв", "ванн", "душ", "мойк", "плита", "стол", "стул", "кресл", "диван", "кроват", "шкаф", "холодил", "засеч", "tick") ? null : LineRole.Any;
        static bool Mark(string s, params ReadOnlySpan<string> marks)
        {
            foreach (string m in marks) if (s.StartsWith(m) && s.Length > m.Length && (char.IsDigit(s[m.Length]) || s[m.Length] is '-' or ' ' or '_' && s.Any(char.IsDigit))) return true;
            return false;
        }
    }

    // ---------- Чернила ----------

    private static byte[] InkOf(uint[] pixels, int w, int h)
    {
        int cell = Math.Clamp(Math.Max(w, h) / 48, 16, 160), columns = (w + cell - 1) / cell, rows = (h + cell - 1) / cell, step = Math.Max(1, cell / 24);
        var all = new int[3, 256];
        for (int y = 0; y < h; y += 7) for (int x = 0; x < w; x += 7) { uint p = Over(pixels[y * w + x]); for (int c = 0; c < 3; c++) all[c, p >> 8 * c & 255]++; }
        // Белые линии на синем или чёрном поле читаются как негатив.
        uint flip = Level(all, 0, .5) + Level(all, 1, .5) + Level(all, 2, .5) < 3 * 100 ? 0x00FFFFFFu : 0;
        double[] top = [.. Enumerable.Range(0, 3).Select(c => (double)(flip == 0 ? Level(all, c, .95) : 255 - Level(all, c, .05)))];

        // Бумага в каждой клетке своя: тень, желтизна и заливка комнат чернилами не считаются.
        var paper = new double[3, rows * columns];
        Parallel.For(0, rows, r =>
        {
            for (int q = 0; q < columns; q++)
            {
                var seen = new int[3, 256];
                for (int y = r * cell; y < Math.Min(h, (r + 1) * cell); y += step)
                    for (int x = q * cell; x < Math.Min(w, (q + 1) * cell); x += step) { uint p = Over(pixels[y * w + x]) ^ flip; for (int c = 0; c < 3; c++) seen[c, p >> 8 * c & 255]++; }
                for (int c = 0; c < 3; c++) paper[c, r * columns + q] = Level(seen, c, .9);
            }
        });
        var smooth = new float[3][];
        for (int c = 0; c < 3; c++)
        {
            double[] a = [.. Enumerable.Range(0, rows * columns).Select(i => paper[c, i])];
            a = Around(a, columns, rows, v => v.Max());
            a = Around(a, columns, rows, v => v.Average());
            smooth[c] = [.. a.Select(v => (float)(255 / Math.Max(v, Math.Max(40, top[c] * 0.55))))];
        }

        var ink = new byte[w * h];
        Parallel.For(0, h, y =>
        {
            double fy = Math.Clamp((y + .5) / cell - .5, 0, rows - 1);
            int y0 = (int)fy, y1 = Math.Min(rows - 1, y0 + 1);
            float ty = (float)(fy - y0);
            for (int x = 0; x < w; x++)
            {
                double fx = Math.Clamp((x + .5) / cell - .5, 0, columns - 1);
                int x0 = (int)fx, x1 = Math.Min(columns - 1, x0 + 1);
                float tx = (float)(fx - x0), most = 0;
                uint p = Over(pixels[y * w + x]) ^ flip;
                for (int c = 0; c < 3; c++)
                {
                    var s = smooth[c];
                    float k = (s[y0 * columns + x0] * (1 - tx) + s[y0 * columns + x1] * tx) * (1 - ty) + (s[y1 * columns + x0] * (1 - tx) + s[y1 * columns + x1] * tx) * ty;
                    most = Math.Max(most, 255 - (p >> 8 * c & 255) * k);
                }
                ink[y * w + x] = most < 12 ? (byte)0 : (byte)Math.Min(255, most);
            }
        });
        return ink;
    }

    /// <summary>Прозрачная точка лежит на белом листе.</summary>
    private static uint Over(uint p)
    {
        uint a = p >> 24;
        if (a == 255) return p & 0x00FFFFFF;
        uint r = 0;
        for (int c = 0; c < 24; c += 8) r |= ((p >> c & 255) * a + 255 * (255 - a)) / 255 << c;
        return r;
    }

    private static uint Level(int[,] histogram, int channel, double share)
    {
        long total = 0, sum = 0;
        for (int i = 0; i < 256; i++) total += histogram[channel, i];
        for (int i = 0; i < 256; i++) if ((sum += histogram[channel, i]) >= total * share) return (uint)i;
        return 255;
    }

    private static double[] Around(double[] a, int w, int h, Func<IEnumerable<double>, double> join)
    {
        var r = new double[a.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var near = new List<double>(9);
                for (int v = Math.Max(0, y - 1); v <= Math.Min(h - 1, y + 1); v++) for (int u = Math.Max(0, x - 1); u <= Math.Min(w - 1, x + 1); u++) near.Add(a[v * w + u]);
                r[y * w + x] = join(near);
            }
        return r;
    }

    /// <summary>Уменьшение — среднее по площади, увеличение — плавный переход между точками.</summary>
    private static byte[] Resize(byte[] from, int w, int h, int nw, int nh)
    {
        // Вклад исходных точек в каждую новую: по одной оси, затем по другой.
        static (int First, float[] Share)[] Shares(int n, int m)
        {
            double k = (double)n / m, reach = Math.Max(1, k);
            return [.. Enumerable.Range(0, m).Select(i =>
            {
                double at = (i + .5) * k - .5;
                int a = Math.Max(0, (int)Math.Ceiling(at - reach)), b = Math.Min(n - 1, (int)Math.Floor(at + reach));
                double[] s = [.. Enumerable.Range(a, b - a + 1).Select(j => k > 1 ? Math.Max(0, Math.Min(j + .5, at + k / 2) - Math.Max(j - .5, at - k / 2)) : Math.Max(0, 1 - Math.Abs(j - at)))];
                double sum = Math.Max(1e-9, s.Sum());
                return (a, s.Select(v => (float)(v / sum)).ToArray());
            })];
        }
        var (sx, sy) = (Shares(w, nw), Shares(h, nh));
        var middle = new float[nw * h];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < nw; x++)
            {
                var (a, s) = sx[x];
                float v = 0;
                for (int i = 0; i < s.Length; i++) v += from[y * w + a + i] * s[i];
                middle[y * nw + x] = v;
            }
        });
        var to = new byte[nw * nh];
        Parallel.For(0, nh, y =>
        {
            var (a, s) = sy[y];
            for (int x = 0; x < nw; x++)
            {
                float v = 0;
                for (int i = 0; i < s.Length; i++) v += middle[(a + i) * nw + x] * s[i];
                to[y * nw + x] = (byte)(v + .5f);
            }
        });
        return to;
    }
}
