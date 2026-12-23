namespace Visit.Core;

/// <summary>
/// Стены, начерченные двумя тонкими линиями. Полоса между соседними параллельными линиями — возможная стена. Размерные
/// цепочки, осевые линии, лестницы, плитка, рамы окон и мебель отсеиваются по своим признакам.
/// </summary>
internal sealed class PlanPairs
{
    /// <summary>Полоса между двумя линиями: вдоль — U, поперёк — V, в точках картинки.</summary>
    internal sealed class Strip
    {
        public required Frame Frame;
        public double From, To, V0, V1, Band;
        public required Line Low, High;
        public bool Series, Window, Dropped;
        public double Thick => V1 - V0;
        public double Length => To - From;
        public Stroke Bar => new(Frame.At(From, (V0 + V1) / 2), Frame.At(To, (V0 + V1) / 2), Thick);
        public double Shared(Strip s) => Math.Min(To, s.To) - Math.Max(From, s.From);
        public bool SameBand(Strip s) => Math.Abs(V0 - s.V0) < 2.5 && Math.Abs(V1 - s.V1) < 2.5;
    }

    /// <summary>Поворот осей к одному из направлений чертежа.</summary>
    internal sealed record Frame(double Angle)
    {
        private readonly double _c = Math.Cos(Angle), _s = Math.Sin(Angle);
        public bool Main => Math.Abs(_c * _s) < 0.01;
        public Point2 At(double u, double v) => new(u * _c - v * _s, u * _s + v * _c);
        public (double U, double V) Of(Point2 p) => (p.X * _c + p.Y * _s, p.Y * _c - p.X * _s);
    }

    internal sealed class Line
    {
        public double From, To, V, K, Thick;
        /// <summary>Линия взята не со слоя стен.</summary>
        public bool Other;
        /// <summary>Места засечек размеров на линии.</summary>
        public readonly List<double> Marks = [];
        /// <summary>Места, где линия встречает поперечные линии без засечек.</summary>
        public readonly List<(double At, Line With)> Meets = [];
        public double Length => To - From;
        public double At(double u) => V + K * (u - (From + To) / 2);
        public bool Marked(double end, double reach) => Marks.Any(m => Math.Abs(m - end) < reach);
    }

    private readonly double _px;
    private readonly Func<Point2, bool> _drawn;
    private readonly List<(Frame Frame, List<Line> Lines)> _frames = [];

    /// <param name="perMeter">Точек картинки в одном метре.</param>
    /// <param name="drawn">Есть ли в точке линия, с запасом в одну точку.</param>
    /// <param name="strokes">Тонкие линии чертежа.</param>
    /// <param name="others">Линии прочих слоёв, если <paramref name="strokes"/> взяты со слоя стен.</param>
    public PlanPairs(double perMeter, Func<Point2, bool> drawn, List<Stroke> strokes, List<Stroke>? others = null)
    {
        (_px, _drawn) = (perMeter, drawn);
        foreach (var frame in Frames(strokes))
        {
            var lines = Lines(frame, strokes);
            if (others is not null) { var more = Lines(frame, others); more.ForEach(l => l.Other = true); lines = [.. lines.Concat(more).OrderBy(l => l.V)]; }
            _frames.Add((frame, lines));
        }
        MarkSizes();
        foreach (var (_, lines) in _frames) lines.RemoveAll(l => Size(l) || !Trim(l));
    }

    /// <summary>Линии без размеров и осей: из них состоит план, начерченный в одну линию.</summary>
    public List<Stroke> Clean => [.. _frames.SelectMany(f => f.Lines.Where(l => !l.Other && !Extension(l)).Select(l => new Stroke(f.Frame.At(l.From, l.At(l.From)), f.Frame.At(l.To, l.At(l.To)), l.Thick)))];

    /// <summary>Полосы, похожие на стены. Участки окон между ними остаются незакрашенными.</summary>
    /// <param name="sure">Линии взяты со слоя стен: вид полосы проверяется мягче.</param>
    public List<Strip> Find(bool sure)
    {
        var all = new List<Strip>();
        foreach (var (frame, lines) in _frames) all.AddRange(InFrame(frame, lines, sure));
        Choose(all, sure);
        if (sure)
        {
            // Вторая грань стены бывает на соседнем слое: контур здания, облицовка.
            var half = new List<Strip>();
            foreach (var (frame, lines) in _frames) half.AddRange(Halves(frame, lines, all));
            Choose(half, false);
            all.AddRange(half);
        }
        return [.. all.Where(s => !s.Dropped)];
    }

    /// <summary>Направления, по которым начерчено больше всего линий.</summary>
    private List<Frame> Frames(List<Stroke> strokes)
    {
        const int N = 720;
        var weight = new double[N];
        double total = 0;
        foreach (var s in strokes.Where(s => s.Length > 0.4 * _px))
        {
            double a = Math.Atan2(s.B.Y - s.A.Y, s.B.X - s.A.X) / Math.PI;
            weight[(int)Math.Round((a - Math.Floor(a)) * N) % N] += s.Length;
            total += s.Length;
        }
        double Near(int i) { double v = 0; for (int k = -4; k <= 4; k++) v += weight[(i + k + N) % N]; return v; }
        var frames = new List<Frame>();
        for (int turn = 0; turn < 10; turn++)
        {
            int best = Enumerable.Range(0, N).MaxBy(Near);
            double sum = Near(best), shift = 0;
            if (sum < Math.Max(3 * _px, 0.03 * total)) break;
            for (int k = -4; k <= 4; k++) { shift += k * weight[(best + k + N) % N]; }
            for (int k = -8; k <= 8; k++) weight[(best + k + N) % N] = 0;
            frames.Add(new((best + shift / sum) * Math.PI / N));
        }
        return frames;
    }

    private List<Strip> InFrame(Frame f, List<Line> lines, bool sure)
    {
        double most = 0.72 * _px, least = (sure ? 0.03 : 0.055) * _px;
        var strips = new List<Strip>();
        for (int i = 0; i < lines.Count; i++)
        {
            var a = lines[i];
            if (sure && a.Other) continue;
            // Части линии, против которых ещё не нашлось соседней.
            var open = new List<(double From, double To)> { (a.From, a.To) };
            for (int j = i + 1; j < lines.Count && open.Count > 0 && lines[j].V - a.V <= most + 3; j++)
            {
                var b = lines[j];
                if (sure && b.Other || b.To <= a.From || b.From >= a.To) continue;
                for (int k = open.Count - 1; k >= 0; k--)
                {
                    var (from, to) = open[k];
                    double x0 = Math.Max(from, b.From), x1 = Math.Min(to, b.To), mid = (x0 + x1) / 2, d = b.At(mid) - a.At(mid);
                    if (x1 - x0 < 2 || d < 1.6) continue;
                    if (d >= least && d <= most && x1 - x0 >= 0.1 * _px && !(Extension(a) && Extension(b))) strips.Add(new() { Frame = f, From = x0, To = x1, V0 = a.At(mid), V1 = b.At(mid), Low = a, High = b });
                    open.RemoveAt(k);
                    if (x0 - from > 2) open.Add((from, x0));
                    if (to - x1 > 2) open.Add((x1, to));
                }
            }
        }
        MarkSeries(strips);
        MarkWindows(strips);
        if (!sure) strips.RemoveAll(Crossed);
        strips = Layers(strips);
        if (!sure) strips.RemoveAll(Crossed);
        return strips;
    }

    /// <summary>Полосы между линией стены, оставшейся без пары, и ближайшей линией другого слоя.</summary>
    private List<Strip> Halves(Frame f, List<Line> lines, List<Strip> found)
    {
        var strips = new List<Strip>();
        foreach (var a in lines.Where(l => !l.Other))
        {
            var free = new List<(double From, double To)> { (a.From, a.To) };
            void Take(List<(double From, double To)> open, double x0, double x1)
            {
                for (int k = open.Count - 1; k >= 0; k--)
                {
                    var (from, to) = open[k];
                    if (x1 <= from || x0 >= to) continue;
                    open.RemoveAt(k);
                    if (x0 - from > 2) open.Add((from, x0));
                    if (to - x1 > 2) open.Add((x1, to));
                }
            }
            foreach (var s in found) if (!s.Dropped && (s.Low == a || s.High == a)) Take(free, s.From, s.To);
            free.RemoveAll(x => x.To - x.From < 0.4 * _px);
            foreach (int way in new[] { 1, -1 })
            {
                var open = free.ToList();
                foreach (var b in lines.Where(b => b.Other && way * (b.V - a.V) > 0 && way * (b.V - a.V) < 0.6 * _px).OrderBy(b => way * (b.V - a.V)))
                    foreach (var (from, to) in open.ToList())
                    {
                        double x0 = Math.Max(from, b.From), x1 = Math.Min(to, b.To), mid = (x0 + x1) / 2, d = way * (b.At(mid) - a.At(mid));
                        if (x1 - x0 < 0.1 * _px || d < 1.6) continue;
                        if (d > 0.055 * _px) strips.Add(new() { Frame = f, From = x0, To = x1, V0 = Math.Min(a.At(mid), b.At(mid)), V1 = Math.Max(a.At(mid), b.At(mid)), Low = way > 0 ? a : b, High = way > 0 ? b : a });
                        Take(open, x0, x1);
                    }
            }
        }
        strips.RemoveAll(Crossed);
        return strips;
    }

    // ---------- Линии ----------

    /// <summary>Линии одного направления: куски, продолжающие друг друга, соединены, пунктир и штрихпунктир убраны.</summary>
    private List<Line> Lines(Frame f, List<Stroke> strokes)
    {
        var parts = new List<Line>();
        foreach (var s in strokes)
        {
            if (s.Length < 0.12 * _px) continue;
            var (u0, v0) = f.Of(s.A);
            var (u1, v1) = f.Of(s.B);
            if (u0 > u1) (u0, v0, u1, v1) = (u1, v1, u0, v0);
            double k = (v1 - v0) / Math.Max(1e-9, u1 - u0);
            if (u1 - u0 < 0.12 * _px || Math.Abs(k) > (s.Length < 0.5 * _px ? 0.07 : 0.03)) continue;
            parts.Add(new() { From = u0, To = u1, V = (v0 + v1) / 2, K = k, Thick = s.Thick });
        }
        parts.Sort((a, b) => a.From.CompareTo(b.From));
        var done = new List<Line>();
        var live = new List<Line>();
        foreach (var p in parts)
        {
            live.RemoveAll(l => { if (l.To >= p.From - 0.06 * _px) return false; done.Add(l); return true; });
            var on = live.FirstOrDefault(l => { double at = Math.Min(l.To, p.To); return Math.Abs(l.At(at) - p.At(Math.Max(p.From, Math.Min(at, p.To)))) < 1.6; });
            if (on is null) { live.Add(p); continue; }
            if (p.To <= on.To) continue;
            double v0 = on.At(on.From), v1 = p.At(p.To), from = on.From;
            on.Thick = (on.Thick * on.Length + p.Thick * p.Length) / (on.Length + p.Length);
            (on.To, on.V, on.K) = (p.To, (v0 + v1) / 2, (v1 - v0) / (p.To - from));
        }
        done.AddRange(live);
        done.Sort((a, b) => a.V.CompareTo(b.V));
        // Короткий кусок остаётся, если продолжает длинную линию: так выглядит простенок у двери.
        var ends = done.Where(l => l.Length > 0.5 * _px).ToList();
        done.RemoveAll(l => l.Length < 0.25 * _px && !ends.Any(e => Math.Abs(e.At(Math.Clamp(l.From, e.From, e.To)) - l.V) < 1.3 && Math.Max(e.From - l.To, l.From - e.To) < 2 * _px));
        return Continuous(f, done);
    }

    /// <summary>Без осевых и невидимых линий. На прямой через линию ищутся одинаковые штрихи с одинаковым шагом.</summary>
    private List<Line> Continuous(Frame f, List<Line> lines)
    {
        bool Dash(Line l)
        {
            if (l.Length > 4 * _px) return false;
            // Штрихи без окружения стёрты вместе с буквами, поэтому прямая просматривается по самому чертежу.
            var runs = new List<(double From, double To)>();
            for (double u = l.From - 14 * _px, from = double.NaN; u <= l.To + 14 * _px; u++)
            {
                bool on = _drawn(f.At(u, l.At(u)));
                if (on && double.IsNaN(from)) from = u;
                else if (!on && !double.IsNaN(from)) { if (u - from > 0.12 * _px) runs.Add((from, u)); from = double.NaN; }
            }
            var steps = new List<(double Step, double From, double To)>();
            for (int i = 1; i < runs.Count; i++)
            {
                double length = runs[i - 1].To - runs[i - 1].From, gap = runs[i].From - runs[i - 1].To;
                if (length < 2.5 * _px && gap < Math.Min(0.6 * _px, 1.2 * length) && Math.Abs(runs[i].To - runs[i].From - length) < 0.15 * length + 1) steps.Add((runs[i].From - runs[i - 1].From, runs[i - 1].From, runs[i - 1].To));
            }
            if (steps.Count < 4) return false;
            var (step, start, end) = steps.OrderBy(s => s.Step).ElementAt(steps.Count / 2);
            if (steps.Count(s => Math.Abs(s.Step - step) < 0.06 * step + 1) < Math.Max(4, 0.6 * steps.Count) || l.Length > 2.2 * step) return false;
            // Штрих, слившийся с поперечной линией, хотя бы одним концом стоит на своём месте.
            bool Phase(double at) => at / step is var k && Math.Abs(k - Math.Round(k)) < 0.12;
            return Phase(l.From - start) || Phase(l.To - end);
        }
        return [.. lines.Where(l => !Dash(l))];
    }

    /// <summary>Находит засечки под 45° на пересечениях: по ним узнаются размерные и выносные линии.</summary>
    private void MarkSizes()
    {
        var across = _frames.Where(f => f.Frame.Main && Math.Abs(Math.Cos(f.Frame.Angle)) > 0.7).ToList();
        var down = _frames.Where(f => f.Frame.Main && Math.Abs(Math.Cos(f.Frame.Angle)) < 0.7).ToList();
        int reach = (int)Math.Max(8, 0.2 * _px);
        bool Tick(Point2 p)
        {
            foreach (int turn in new[] { 1, -1 })
            {
                int on = 0, off = 0;
                for (int r = 5; r <= 8; r++)
                {
                    double d = r * 0.7071;
                    if (_drawn(new(p.X + d, p.Y - turn * d))) on++;
                    if (_drawn(new(p.X - d, p.Y + turn * d))) on++;
                }
                // Рядом с засечкой пусто, а у штриховки проходит следующая черта.
                for (int r = 5; on >= 7 && r <= reach; r++)
                {
                    double d = r * 0.7071;
                    if (_drawn(new(p.X + d, p.Y + turn * d))) off++;
                    if (_drawn(new(p.X - d, p.Y - turn * d))) off++;
                }
                if (on < 7 || off > 2) continue;
                // Длинная косая линия через угол — не засечка.
                bool Goes(int way) { for (int r = 8; r < 0.45 * _px; r++) if (!_drawn(new(p.X + way * r * 0.7071, p.Y - way * turn * r * 0.7071))) return false; return true; }
                if (!Goes(1) && !Goes(-1)) return true;
            }
            return false;
        }
        foreach (var (f, rows) in across)
            foreach (var (g, columns) in down)
                foreach (var a in rows)
                    foreach (var b in columns)
                    {
                        var p = f.At((a.From + a.To) / 2, a.V);
                        // Точка встречи линий, перпендикулярных друг другу.
                        var (along, _) = g.Of(p);
                        var q = g.At(along, b.V);
                        var (u, _) = f.Of(q);
                        if (u < a.From - 3 || u > a.To + 3 || along < b.From - 3 || along > b.To + 3) continue;
                        if (Tick(q)) { a.Marks.Add(u); b.Marks.Add(along); }
                        else { a.Meets.Add((u, b)); b.Meets.Add((along, a)); }
                    }
    }

    private bool Size(Line l) => l.Marks.Count >= 2 && (l.Marked(l.From, 0.35 * _px) && l.Marked(l.To, 0.35 * _px) || l.Marks.Count >= 3 && Extension(l));
    /// <summary>Выносная линия кончается у первой поперечной: дальше на той же прямой может идти грань стены.</summary>
    private bool Trim(Line l)
    {
        if (l.Marks.Count == 0) return true;
        var meets = l.Meets.Where(m => !Size(m.With)).Select(m => m.At).ToList();
        if (meets.Count == 0) return false;
        double from = l.Marks.Min() < meets.Min() ? meets.Min() - 1 : l.From, to = l.Marks.Max() > meets.Max() ? meets.Max() + 1 : l.To;
        (l.V, l.From, l.To) = (l.At((from + to) / 2), from, to);
        return l.Length > 0.12 * _px;
    }
    private bool Extension(Line l) => l.Marked(l.From, 0.35 * _px) || l.Marked(l.To, 0.35 * _px);

    // ---------- Полосы ----------

    /// <summary>Четыре и больше линии через равные промежутки — ступени, плитка, полки, штриховка.</summary>
    private static void MarkSeries(List<Strip> strips)
    {
        var above = strips.ToLookup(s => s.Low);
        var below = strips.ToLookup(s => s.High);
        static bool Same(Strip a, Strip b) => Math.Abs(a.Thick - b.Thick) <= 0.14 * a.Thick + 1 && a.Shared(b) > 0.5 * Math.Min(a.Length, b.Length);
        foreach (var s in strips)
        {
            int n = 1;
            for (var t = s; n < 4 && above[t.High].FirstOrDefault(x => Same(t, x)) is { } next; t = next) n++;
            for (var t = s; n < 4 && below[t.Low].FirstOrDefault(x => Same(t, x)) is { } next; t = next) n++;
            s.Series = n >= 3;
        }
    }

    /// <summary>Полосу много раз пересекают поперечные линии: это плитка, полки или размерная цепочка.</summary>
    private bool Crossed(Strip s)
    {
        int count = 0;
        foreach (var (frame, lines) in _frames)
        {
            if (Math.Abs(Math.Cos(frame.Angle - s.Frame.Angle)) > 0.05) continue;
            foreach (var l in lines)
            {
                var (along, across) = s.Frame.Of(frame.At((l.From + l.To) / 2, l.V));
                double low = across - l.Length / 2, high = across + l.Length / 2, near = 0.08 * _px;
                if (along < s.From + near || along > s.To - near || low > s.V0 + 2 || high < s.V1 - 2) continue;
                // Линии плитки, упирающиеся в перегородку с одной стороны, её не пересекают.
                if (low < s.V0 - near == high > s.V1 + near) count++;
            }
        }
        return count >= 2 && count > 0.7 * s.Length / _px;
    }

    /// <summary>Есть ли поперечная черта, закрывающая полосу.</summary>
    private bool Closed(Frame f, double u, double v0, double v1)
    {
        double reach = 0.05 * _px;
        for (double x = u - reach; x <= u + reach; x++)
        {
            int hit = 0, n = 0;
            for (double v = v0 + 1; v <= v1 - 1; v++, n++) if (_drawn(f.At(x, v))) hit++;
            if (n > 0 && hit >= 0.8 * n) return true;
        }
        return false;
    }

    /// <summary>Линии внутри толщины стены: между откосами это окно, без откосов — посторонняя линия, стена продолжается.</summary>
    private void MarkWindows(List<Strip> strips)
    {
        double near = 0.13 * _px;
        foreach (var s in strips)
        {
            Strip? left = null, right = null;
            foreach (var t in strips)
            {
                if (t.Thick < 1.25 * s.Thick || t.V0 > s.V0 + 2 || t.V1 < s.V1 - 2 || t.Series) continue;
                if (Math.Abs(t.To - s.From) < near && (left is null || t.Length > left.Length)) left = t;
                if (Math.Abs(t.From - s.To) < near && (right is null || t.Length > right.Length)) right = t;
            }
            var wall = left ?? right;
            if (wall is null) continue;
            bool beside = strips.Any(t => t != s && t.V0 >= wall.V0 - 2 && t.V1 <= wall.V1 + 2 && t.Shared(s) > 0.7 * s.Length);
            if ((left is null || right is null) && !beside) continue;
            s.Window = true;
            bool framed = Closed(s.Frame, s.From, wall.V0, wall.V1) || Closed(s.Frame, s.To, wall.V0, wall.V1) || Closed(s.Frame, s.From, s.V0, s.V1) || Closed(s.Frame, s.To, s.V0, s.V1);
            if (!framed) (s.V0, s.V1, s.Window, s.Series) = (wall.V0, wall.V1, false, false);
        }
    }

    /// <summary>Слоистая стена: облицовка, утеплитель и кладка начерчены соседними полосами одной длины, или по стене проходит ось.</summary>
    private List<Strip> Layers(List<Strip> strips)
    {
        for (bool joined = true; joined;)
        {
            joined = false;
            var above = strips.Where(s => !s.Series && !s.Window && !s.Dropped).ToLookup(s => s.Low);
            foreach (var s in strips)
            {
                if (s.Series || s.Window || s.Dropped || s.Length < 0.5 * _px) continue;
                var t = above[s.High].FirstOrDefault(t => t != s && !t.Dropped && t.Low != s.Low && s.Shared(t) > 0.8 * Math.Max(s.Length, t.Length));
                if (t is null || t.V1 - s.V0 > 0.62 * _px || Math.Max(s.Thick, t.Thick) > 0.45 * _px) continue;
                bool axis = s.High.From < Math.Min(s.From, t.From) - _px || s.High.To > Math.Max(s.To, t.To) + _px;
                if (!axis && (s.Length < _px || Math.Min(s.Thick, t.Thick) > 0.16 * _px)) continue;
                (s.V1, s.High, t.Dropped) = (t.V1, t.High, true);
                joined = true;
            }
        }
        // Остекление от стены до стены: две узкие полосы одной длины, между ними стекло.
        foreach (var s in strips)
        {
            if (s.Dropped || s.Series || s.Window || s.Thick > 0.16 * _px || s.Length < _px) continue;
            var t = strips.FirstOrDefault(t => !t.Dropped && !t.Series && !t.Window && t.V0 > s.V1 && t.V0 - s.V1 < 0.12 * _px && t.Thick < 0.16 * _px && Math.Abs(t.From - s.From) < 0.1 * _px && Math.Abs(t.To - s.To) < 0.1 * _px);
            if (t is not null) (s.V1, s.High, t.Dropped) = (t.V1, t.High, true);
        }
        strips.RemoveAll(s => s.Dropped || s.Series || s.Window);
        return strips;
    }

    /// <summary>Из полос с общей линией остаётся одна: толщины стен на чертеже повторяются, а глубина мебели — нет.</summary>
    private void Choose(List<Strip> strips, bool sure)
    {
        double[] common = new double[120];
        int Bin(double thick) => Math.Clamp((int)Math.Round(thick / _px * 100), 0, common.Length - 1);
        foreach (var s in strips) common[Bin(s.Thick)] += s.Length * Math.Min(1, s.Length / (2 * _px));
        double Common(Strip s) { double v = 0; for (int k = Math.Max(0, Bin(s.Thick) - 1); k <= Math.Min(common.Length - 1, Bin(s.Thick) + 1); k++) v += common[k]; return v; }
        double top = strips.Count == 0 ? 1 : Math.Max(1, strips.Max(Common));
        double Score(Strip s) => (0.15 + Common(s) / top) * (0.4 + Math.Min(2, s.Band / (3 * _px))) * (s.Thick > 0.56 * _px ? 0.4 : 1);

        foreach (var group in strips.GroupBy(s => s.Frame))
        {
            // Простенки одной стены поддерживают друг друга.
            var rows = group.ToLookup(s => (int)Math.Round(s.V0 / 4));
            foreach (var s in group) { int row = (int)Math.Round(s.V0 / 4); s.Band = Enumerable.Range(row - 1, 3).Sum(r => rows[r].Where(s.SameBand).Sum(t => t.Length)); }
            var order = group.OrderByDescending(Score).ToList();
            foreach (var s in order)
            {
                if (s.Dropped) continue;
                foreach (var t in order)
                {
                    if (t == s || t.Dropped || (t.Low != s.High && t.High != s.Low && t.Low != s.Low && t.High != s.High)) continue;
                    if (t.V0 < s.V1 + 1 && t.V1 > s.V0 - 1 && s.Shared(t) > 0.3 * Math.Min(s.Length, t.Length) && s.Shared(t) > 0.15 * _px) t.Dropped = true;
                }
            }
        }
        // Две стены почти вплотную не ставят: короткая рядом с длинной — край мебели.
        foreach (var s in strips)
            if (!s.Dropped && s.Length < 2.5 * _px && strips.Any(t => t != s && !t.Dropped && t.Frame == s.Frame && t.Band > 2 * s.Band && Math.Max(t.V0 - s.V1, s.V0 - t.V1) is var gap && gap > -1 && gap < 0.3 * _px
                && strips.Where(q => q.Frame == t.Frame && !q.Dropped && q.SameBand(t)).Sum(q => Math.Max(0, q.Shared(s))) > 0.4 * s.Length)) s.Dropped = true;
        if (sure) return;
        // Короткая полоса редкой толщины — скорее деталь мебели или прибора, короткая косая — штриховка.
        foreach (var s in strips)
            if (!s.Frame.Main && s.Length < Math.Max(0.8 * _px, 3 * s.Thick) || s.Band < 0.7 * s.Thick || s.Band < 0.5 * _px && Common(s) < 0.06 * top || s.Thick > 0.45 * _px && s.Band < 2.5 * s.Thick) s.Dropped = true;
    }
}
