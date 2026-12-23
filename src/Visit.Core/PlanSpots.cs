namespace Visit.Core;

/// <summary>Связные пятна краски: отрезки строк, соединённые с отрезками соседних строк.</summary>
internal sealed class PlanSpots
{
    private readonly List<(int Y, int From, int To)> _runs = [];
    private readonly List<int> _up = [];
    private readonly int[] _row;
    private readonly int _w, _h;

    public PlanSpots(bool[] mask, int w, int h)
    {
        (_w, _h, _row) = (w, h, new int[h + 1]);
        for (int y = 0; y < h; y++)
        {
            int row = y * w, old = y > 0 ? _row[y - 1] : 0, start = _row[y] = _runs.Count;
            for (int x = 0; x < w; x++)
            {
                if (!mask[row + x]) continue;
                int from = x;
                while (x < w && mask[row + x]) x++;
                int me = _runs.Count;
                _runs.Add((y, from, x));
                _up.Add(me);
                while (old < start && _runs[old].To < from) old++;
                for (int j = old; j < start && _runs[j].From <= x; j++) _up[Root(me)] = Root(j);
            }
        }
        _row[h] = _runs.Count;
    }

    private int Root(int i) { while (_up[i] != i) i = _up[i] = _up[_up[i]]; return i; }

    /// <summary>Номер пятна в точке; −1, если краски нет.</summary>
    public int At(Point2 p)
    {
        int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
        if ((uint)x >= (uint)_w || (uint)y >= (uint)_h) return -1;
        int a = _row[y], b = _row[y + 1];
        while (a < b) { int m = (a + b) / 2; if (_runs[m].To <= x) a = m + 1; else b = m; }
        return a < _row[y + 1] && _runs[a].From <= x ? Root(a) : -1;
    }

    /// <summary>Стирает пятна, похожие на буквы, цифры, слова и мелкие значки: они собраны из тех же штрихов, что и стены.</summary>
    /// <param name="perMeter">Точек картинки в одном метре.</param>
    /// <param name="least">Наименьшая толщина стены, точек.</param>
    public void EraseLetters(bool[] mask, double perMeter, double least)
    {
        var spots = new (int X0, int X1, int Y0, int Y1, long Area, int Across, int Down)[_runs.Count];
        for (int i = 0; i < _runs.Count; i++)
        {
            var (y, from, to) = _runs[i];
            ref var s = ref spots[Root(i)];
            if (s.Area == 0) (s.X0, s.X1, s.Y0) = (from, to, y);
            (s.X0, s.X1, s.Y1) = (Math.Min(s.X0, from), Math.Max(s.X1, to), y + 1);
            s.Area += to - from;
            s.Across++;
            for (int x = from; x < to; x++) if (y == 0 || !mask[(y - 1) * _w + x]) s.Down++;
        }

        bool Letter(in (int X0, int X1, int Y0, int Y1, long Area, int Across, int Down) s)
        {
            double a = s.X1 - s.X0, b = s.Y1 - s.Y0, large = Math.Max(a, b), small = Math.Min(a, b), stroke = (double)s.Area / (s.Across + s.Down);
            if (large < 0.12 * perMeter) return true;
            // У буквы штрих тонкий по сравнению с высотой; простенок уголком толще.
            if (large <= 0.9 * perMeter) return !(s.Area > 0.75 * a * b && small >= least) && (stroke < least || stroke < 0.15 * large || stroke < Math.Min(0.09 * perMeter, 0.3 * large));
            // Слово из слипшихся букв: поперёк строки краска прерывается много раз.
            double breaks = a > b ? s.Across / b : s.Down / a;
            return small <= 0.7 * perMeter && large <= 6 * perMeter && breaks >= 3 && stroke < 0.25 * small;
        }
        var letters = new bool[_runs.Count];
        for (int i = 0; i < _runs.Count; i++) letters[i] = Root(i) == i && Letter(spots[i]);
        // Крупная буква стоит в строке рядом с такими же; одиночное толстое пятно — простенок уголком.
        static double Large((int X0, int X1, int Y0, int Y1, long Area, int Across, int Down) s) => Math.Max(s.X1 - s.X0, s.Y1 - s.Y0);
        var big = Enumerable.Range(0, _runs.Count).Where(i => letters[i] && Large(spots[i]) is var large && large > 0.4 * perMeter && large <= 0.9 * perMeter).ToList();
        foreach (int i in big)
        {
            var s = spots[i];
            double large = Large(s);
            if ((double)s.Area / (s.Across + s.Down) < Math.Max(least, 0.11 * perMeter)) continue;
            letters[i] = big.Any(j =>
            {
                var o = spots[j];
                double dx = Math.Max(o.X0 - s.X1, s.X0 - o.X1), dy = Math.Max(o.Y0 - s.Y1, s.Y0 - o.Y1);
                return j != i && Math.Max(dx, dy) < 0.8 * large && Math.Min(dx, dy) < 0 && Large(o) > 0.6 * large && Large(o) < 1.6 * large;
            });
        }
        for (int i = 0; i < _runs.Count; i++)
        {
            if (!letters[Root(i)]) continue;
            var (y, from, to) = _runs[i];
            Array.Clear(mask, y * _w + from, to - from);
        }
    }
}
