namespace Visit.Core;

/// <summary>Прямой штрих чертежа: ось и толщина в точках картинки.</summary>
public readonly record struct Stroke(Point2 A, Point2 B, double Thick)
{
    public double Length => A.DistanceTo(B);
}

/// <summary>
/// Разбор краски на прямые штрихи. В каждой строке краска образует отрезки; отрезки соседних строк с близкой серединой
/// и толщиной — один штрих. Проход по строкам даёт штрихи ближе к вертикали, проход по столбцам — ближе к горизонтали.
/// </summary>
public static class PlanStrokes
{
    /// <summary>Сколько строк штрих может пропустить: его пересекла тонкая линия или в скане пробел.</summary>
    private const int Skip = 4;

    private sealed class Chain
    {
        public readonly List<(int Row, float Mid, float Thick)> Runs = [];
        public int Last;
        public double Mid, Thick;
        public (int Run, double Cost) Claim;
    }

    /// <param name="mask">Точки с краской.</param>
    /// <param name="maxThick">Более широкие пятна штрихами не считаются.</param>
    public static List<Stroke> Trace(bool[] mask, int w, int h, int maxThick, double minLength)
    {
        var turned = new bool[mask.Length];
        Parallel.For(0, w, x => { for (int y = 0; y < h; y++) turned[x * h + y] = mask[y * w + x]; });
        List<Stroke> down = [], across = [];
        Parallel.Invoke(() => down = Pass(mask, w, h, maxThick, minLength), () => across = Pass(turned, h, w, maxThick, minLength));
        down.AddRange(across.Select(s => new Stroke(new(s.A.Y, s.A.X), new(s.B.Y, s.B.X), s.Thick)));
        return down;
    }

    /// <summary>
    /// Тонкие линии вдоль строк и столбцов. Ищутся по длине, а не по толщине, поэтому штриховка, плитка и другие
    /// линии, которые их касаются, такую линию не рвут.
    /// </summary>
    public static List<Stroke> Long(bool[] mask, int w, int h, double maxThick, double minLength)
    {
        var turned = new bool[mask.Length];
        Parallel.For(0, w, x => { for (int y = 0; y < h; y++) turned[x * h + y] = mask[y * w + x]; });
        List<Stroke> across = [], down = [];
        Parallel.Invoke(() => across = Rows(mask, w, h, maxThick, minLength), () => down = Rows(turned, h, w, maxThick, minLength));
        across.AddRange(down.Select(s => new Stroke(new(s.A.Y, s.A.X), new(s.B.Y, s.B.X), s.Thick)));
        return across;
    }

    private static List<Stroke> Rows(bool[] mask, int w, int h, double maxThick, double minLength)
    {
        const int Break = 2;
        var done = new List<Stroke>();
        var live = new List<(int First, int Last, int From, int To, double Sum, double Mid)>();
        int limit = (int)Math.Ceiling(maxThick);
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int i = live.Count - 1; i >= 0; i--) if (live[i].Last < y - 1) { Close(live[i]); live.RemoveAt(i); }
            for (int x = 0; x < w; x++)
            {
                if (!mask[row + x]) continue;
                int from = x, to = x, miss = 0;
                for (; x < w && miss <= Break; x++) if (mask[row + x]) { to = x; miss = 0; } else miss++;
                x--;
                if (to - from + 1 < minLength || !Thin(from, to, y)) continue;
                int on = live.FindIndex(l => l.Last == y - 1 && y - l.First < limit + 1 && Math.Min(l.To, to) - Math.Max(l.From, from) > 0.5 * Math.Min(l.To - l.From, to - from));
                double n = to - from + 1;
                if (on < 0) live.Add((y, y, from, to, n, n * y));
                else { var l = live[on]; live[on] = (l.First, y, Math.Min(l.From, from), Math.Max(l.To, to), l.Sum + n, l.Mid + n * y); }
            }
        }
        foreach (var l in live) Close(l);
        return done;

        bool Thin(int from, int to, int y)
        {
            int step = Math.Max(1, (to - from) / 24), n = 0, thin = 0;
            for (int x = from + step / 2; x <= to; x += step)
            {
                if (!mask[y * w + x]) continue;
                int size = 1;
                for (int v = y - 1; v >= 0 && size <= limit && mask[v * w + x]; v--) size++;
                for (int v = y + 1; v < h && size <= limit && mask[v * w + x]; v++) size++;
                n++;
                if (size <= limit) thin++;
            }
            return thin >= 0.55 * n;
        }
        void Close((int First, int Last, int From, int To, double Sum, double Mid) l) => done.Add(new(new(l.From - .5, l.Mid / l.Sum), new(l.To + .5, l.Mid / l.Sum), l.Sum / (l.To - l.From + 1)));
    }

    private static List<Stroke> Pass(bool[] mask, int w, int h, int maxThick, double minLength)
    {
        var done = new List<Stroke>();
        var owner = new Chain?[w];
        var live = new List<Chain>();
        var runs = new List<(int From, int To, Chain? Best)>();
        for (int y = 0; y < h; y++)
        {
            runs.Clear();
            for (int x = 0, row = y * w; x < w; x++)
            {
                if (!mask[row + x]) continue;
                int from = x;
                while (x < w && mask[row + x]) x++;
                if (x - from <= maxThick) runs.Add((from, x, null));
            }
            for (int i = 0; i < runs.Count; i++)
            {
                var (a, b, _) = runs[i];
                double mid = (a + b - 1) / 2.0, thick = b - a, least = double.MaxValue;
                Chain? best = null, seen = null;
                for (int x = Math.Max(0, a - 1); x <= Math.Min(w - 1, b); x++)
                {
                    if (owner[x] is not { } c || c == seen) continue;
                    seen = c;
                    int gap = y - c.Last;
                    if (gap > Skip) continue;
                    double shift = Math.Abs(mid - c.Mid), change = Math.Abs(thick - c.Thick);
                    if (shift > 1.15 * gap + 0.6 || change > Math.Max(1.6, 0.3 * c.Thick)) continue;
                    if (shift + change < least) (least, best) = (shift + change, c);
                }
                if (best is null) continue;
                runs[i] = (a, b, best);
                if (best.Claim.Run < 0 || least < best.Claim.Cost) best.Claim = (i, least);
            }
            for (int i = 0; i < runs.Count; i++)
            {
                var (a, b, c) = runs[i];
                double mid = (a + b - 1) / 2.0, thick = b - a;
                if (c is null || c.Claim.Run != i) { c = new() { Thick = thick, Claim = (-1, 0) }; live.Add(c); }
                c.Runs.Add((y, (float)mid, (float)thick));
                (c.Last, c.Mid) = (y, mid);
                c.Thick += (thick - c.Thick) * 0.2;
                for (int x = a; x < b; x++) owner[x] = c;
            }
            foreach (var r in runs) if (r.Best is { } c) c.Claim = (-1, 0);
            if ((y & 63) == 63 || y == h - 1)
            {
                foreach (var c in live) if (y - c.Last > Skip || y == h - 1) Split(c.Runs, 0, c.Runs.Count - 1, minLength, done);
                live.RemoveAll(c => y - c.Last > Skip);
            }
        }
        return done;
    }

    /// <summary>Делит цепочку на прямые: изогнутая распадается на короткие отрезки.</summary>
    private static void Split(List<(int Row, float Mid, float Thick)> runs, int from, int to, double minLength, List<Stroke> done)
    {
        int n = to - from + 1;
        if (runs[to].Row - runs[from].Row + 1 < minLength || n < 2) return;
        double sr = 0, sm = 0, srr = 0, srm = 0, st = 0;
        for (int i = from; i <= to; i++) { var (r, m, t) = runs[i]; double q = r - runs[from].Row; sr += q; sm += m; srr += q * q; srm += q * m; st += t; }
        double d = n * srr - sr * sr, k = d > 0 ? (n * srm - sr * sm) / d : 0, o = (sm - k * sr) / n, thick = st / n;
        // Допуск растёт с толщиной: у толстой стены рваный край смещает середину сильнее.
        double worst = 0, chord = 0;
        int at = from;
        for (int i = from; i <= to; i++)
        {
            double q = runs[i].Row - runs[from].Row, off = Math.Abs(runs[i].Mid - o - k * q);
            worst = Math.Max(worst, off);
            double line = runs[from].Mid + (runs[to].Mid - runs[from].Mid) * q / Math.Max(1, runs[to].Row - runs[from].Row), from0 = Math.Abs(runs[i].Mid - line);
            if (from0 > chord) (chord, at) = (from0, i);
        }
        if (worst > 1.1 + 0.08 * thick && at > from && at < to)
        {
            Split(runs, from, at, minLength, done);
            Split(runs, at, to, minLength, done);
            return;
        }
        double length = runs[to].Row - runs[from].Row, cos = 1 / Math.Sqrt(1 + k * k);
        // Наклон больше 45° принадлежит другому проходу.
        if (Math.Abs(k) > 1.06) return;
        done.Add(new(new(o - k * .5, runs[from].Row - .5), new(o + k * (length + .5), runs[to].Row + .5), thick * cos));
    }
}
