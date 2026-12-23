namespace Visit.Core;

/// <summary>Найденное на чертеже. Точки — в метрах от левого верхнего угла чертежа, проём лежит на оси своей стены.</summary>
/// <param name="Size">Толщина стены, м; у проёма — толщина стены, в которой он находится.</param>
/// <param name="Trust">Уверенность от 0 до 1.</param>
/// <param name="Wall">Номер стены в списке найденного; у самой стены — её собственный.</param>
public sealed record FoundObject(PlanObjectKind Kind, Point2 A, Point2 B, double Size, double Trust, int Wall)
{
    public double Length => A.DistanceTo(B);
}

/// <summary>
/// Поиск стен, дверей и окон по чертежу. Стены — полосы краски или пары тонких линий, связанные в сеть. Вдоль каждой оси
/// просматривается разрыв за разрывом: линии вдоль стены означают окно, дуга или полотно у края — дверь.
/// </summary>
public sealed class WallFinder
{
    private readonly PlanPicture _p;
    private readonly int _w, _h;
    private readonly double _cell;
    private readonly byte[] _ink;
    private bool[] _solid;
    private bool _single, _lined;
    /// <summary>Линии чертежа, утолщённые на точку: по ним ищутся рамы и откосы.</summary>
    private readonly bool[] _drawn;
    /// <summary>Те же линии вместе с бледными: по ним ищутся дуги и полотна дверей.</summary>
    private readonly bool[] _pale;
    private readonly int _dark;
    private List<Stroke> _bars = [];


    private WallFinder(PlanPicture p)
    {
        (_p, _w, _h, _cell, _ink) = (p, p.Width, p.Height, p.Cell, p.Ink);
        _dark = p.Dark;
        _solid = Letterless(_dark);
        var light = Mask(Light);
        _drawn = Wider(light);
        // Бледная линия темнее бумаги по обе стороны от себя, даже если сама светлее порога: так на сканах выглядят дуги дверей.
        int over = p.Faint, side = (int)Math.Ceiling(1.5 + 1.2 * p.Blur), slant = (int)Math.Round(side * 0.7);
        if (p.Roles is null) Parallel.For(side, _h - side, y =>
        {
            for (int i = y * _w + side; i < (y + 1) * _w - side; i++)
            {
                if (light[i] || _ink[i] < over) continue;
                int v = _ink[i] - over;
                foreach (int d in new[] { side, side * _w, slant * _w + slant, slant * _w - slant }) if (_ink[i - d] <= v && _ink[i + d] <= v) { light[i] = true; break; }
            }
        });
        _pale = p.Roles is null ? Wider(light) : _drawn;
    }

    /// <summary>Линии, утолщённые на точку в каждую сторону.</summary>
    private bool[] Wider(bool[] mask)
    {
        var wide = new bool[mask.Length];
        Parallel.For(1, _h - 1, y =>
        {
            for (int i = y * _w + 1; i < (y + 1) * _w - 1; i++) wide[i] = mask[i] || mask[i - 1] || mask[i + 1] || mask[i - _w] || mask[i + _w];
        });
        return wide;
    }

    public static IReadOnlyList<FoundObject> Find(PlanPicture p) => new WallFinder(p).Run();

    private double Px(double meters) => meters / _cell;
    private int Light => _p.Light;

    private bool[] Mask(int level)
    {
        var mask = new bool[_ink.Length];
        Parallel.For(0, _h, y => { for (int i = y * _w; i < (y + 1) * _w; i++) mask[i] = _ink[i] >= level; });
        return mask;
    }

    private bool[] Letterless(int level)
    {
        var mask = Mask(level);
        if (_p.Roles is null) new PlanSpots(mask, _w, _h).EraseLetters(mask, 1 / _cell, Px(0.045));
        return mask;
    }

    private bool At(bool[] mask, Point2 p)
    {
        int u = (int)Math.Round(p.X), v = (int)Math.Round(p.Y);
        return (uint)u < (uint)_w && (uint)v < (uint)_h && mask[v * _w + u];
    }

    private int Ink(double x, double y)
    {
        int u = (int)Math.Round(x), v = (int)Math.Round(y);
        return (uint)u < (uint)_w && (uint)v < (uint)_h ? _ink[v * _w + u] : 0;
    }

    private IReadOnlyList<FoundObject> Run()
    {
        var strokes = PlanStrokes.Trace(_solid, _w, _h, (int)Px(1.1), Px(0.1));
        // Обычная линия чертежа: сплошная стена должна быть заметно толще неё.
        var thin = strokes.Where(s => s.Thick * _cell < 0.06 && s.Length > 6 * s.Thick).OrderBy(s => s.Thick).ToList();
        double half = thin.Sum(s => s.Length) / 2, line = 1.5;
        foreach (var s in thin) { line = s.Thick; if ((half -= s.Length) <= 0) break; }
        double least = Px(Math.Clamp(2.5 * line * _cell, 0.045, 0.075)), outline = Px(0.095);

        List<Stroke> Solid(List<Stroke> strokes) => [.. strokes.Where(s => s.Thick >= least && s.Length >= Math.Max(0.9 * s.Thick, Px(0.12)) && (Math.Abs(Off(s)) < 5 || s.Length > Math.Max(2 * s.Thick, Px(0.35))))];
        var solid = Solid(strokes);
        // Серая заливка светлее линий: на светлом уровне такие стены сплошные.
        double Weight(List<Stroke> bars) => bars.Where(b => b.Thick > Px(0.08) && b.Thick < Px(0.8) && b.Length > 2 * b.Thick).Sum(b => b.Length);
        var pale = Letterless(Light);
        var palest = PlanStrokes.Trace(pale, _w, _h, (int)Px(1.1), Px(0.1));
        var grey = Network(Straight(Solid(palest)), []);
        if (Weight(grey) > Px(8) && Weight(grey) > 1.5 * Weight(solid)) (_solid, strokes, solid) = (pale, palest, Solid(palest));
        solid = Framed(solid);
        // Без сплошных стен толстые линии — это контуры, между которыми и находится стена.
        bool contours = solid.Where(s => s.Thick > outline && s.Length > 1.5 * s.Thick).Sum(s => s.Length) < 0.35 * solid.Where(s => s.Thick <= outline && s.Length > Px(0.5)).Sum(s => s.Length);
        double most = contours ? outline : least;
        var (pairs, lines) = Pairs(_solid, strokes, most);
        solid = Network(Straight(solid), []);
        double drawn = pairs.Sum(s => s.Length), filled = solid.Sum(s => s.Length), all = lines.Where(l => l.Length > Px(1)).Sum(l => l.Length);
        // На плане со сплошными стенами двойные линии — рамы, перила и мебель, если не продолжают сеть стен.
        if (filled > Px(8) && filled > 0.4 * drawn && Area(solid) > 0.6 * Area([.. solid, .. pairs.Select(p => p.Bar)]))
            pairs = [.. pairs.Where(p => p.Length > Px(1.2) && Tied(p.Bar.A, solid) && Tied(p.Bar.B, solid) && !solid.Any(s => Continues(p.Bar, s)) && pairs.Where(q => Math.Abs(q.Thick - p.Thick) < Px(0.02)).Sum(q => q.Length) > Px(4))];
        foreach (var p in pairs) solid.RemoveAll(s => p.Bar.Thick < Px(0.6) && Inside(s, p.Bar));
        _bars = Network(solid, [.. pairs.Select(p => p.Bar)]);
        double found = _bars.Sum(b => b.Length);
        _lined = pairs.Where(p => _bars.Contains(p.Bar)).Sum(p => p.Length) > 0.3 * found;
        Fill([.. pairs.Where(p => _bars.Contains(p.Bar))]);
        var walls = Join([.. Axes(_bars).SelectMany(Walk)]);
        if (Corners(walls) is { Count: > 0 } more) walls = Join([.. walls, .. more]);
        if (Piers(strokes, walls) is { Count: > 0 } blocks) walls = Join([.. walls, .. blocks]);
        // Эскиз в одну линию: как двойные стены он почти не читается, а помещения замыкаются одиночными линиями.
        bool faint = pairs.Count == 0 && _bars.Where(b => b.Thick < 2.2 * line).Sum(b => b.Length) > 0.6 * found;
        if (faint || filled < 0.3 * found && 2 * drawn < 0.5 * all || found < Px(5))
        {
            var (mask, bars) = (_solid, _bars);
            Single(line);
            var single = Join([.. Axes(_bars).SelectMany(Walk)]);
            single.ForEach(Panes);
            double rooms = Rooms(walls), sketch = Rooms(single);
            if (rooms < (faint ? 1.1 : 0.6) * sketch) walls = single;
            else (_solid, _bars, _single) = (mask, bars, false);
        }
        return Report(walls);
    }

    /// <summary>Площадь, отгороженная стенами от внешнего пространства, м².</summary>
    private double Rooms(List<Wall> walls)
    {
        var outside = Outside(walls);
        double step = Px(0.2), n = 0;
        for (double y = 0; y < _h; y += step) for (double x = 0; x < _w; x += step) if (!outside(new(x, y))) n++;
        return n * 0.04;
    }

    /// <summary>Стены начерчены одной линией, как на эскизе: берутся длинные линии, связанные между собой.</summary>
    private void Single(double line)
    {
        _single = true;
        _solid = Letterless(Light);
        double edge = 0.05 * Math.Min(_w, _h);
        // Рамка листа тоже длинная и замкнутая.
        bool Frame(Stroke s) => s.Length > 0.8 * (Math.Abs(s.A.X - s.B.X) > Math.Abs(s.A.Y - s.B.Y) ? _w : _h)
            && (Math.Max(s.A.X, s.B.X) < edge || Math.Min(s.A.X, s.B.X) > _w - edge || Math.Max(s.A.Y, s.B.Y) < edge || Math.Min(s.A.Y, s.B.Y) > _h - edge);
        var lines = Pairs(_solid, PlanStrokes.Trace(_solid, _w, _h, (int)Px(0.3), Px(0.3)), Px(0.15)).Lines.Where(s => s.Length > Math.Max(Px(0.4), 4 * s.Thick) && !Frame(s)).ToList();
        // Если стены выделены более толстой линией, остальное — мебель и приборы.
        var thick = Network([], [.. lines.Where(s => s.Thick > 1.5 * line)]);
        var any = Network([], lines);
        _bars = thick.Sum(s => s.Length) > Px(10) && Area(thick) > 0.5 * Area(any) ? thick : any;
    }

    /// <summary>Убирает рамы окон: на скане их линии сливаются в полосу, но по обе стороны от неё идут грани стены.</summary>
    private List<Stroke> Framed(List<Stroke> bars)
    {
        bool Frame(Stroke s)
        {
            if (s.Thick > Px(0.14) || s.Length < Px(0.4)) return false;
            var a = Fit([s]);
            bool Faced(int side)
            {
                bool light = false;
                for (double r = s.Thick / 2; r < Px(0.3); r += 0.7)
                {
                    int hit = 0, n = 0;
                    for (double u = a.From + 2; u < a.To - 2; u++, n++) if (At(_solid, a.At(u, side * r))) hit++;
                    if (light && hit > 0.75 * n) return true;
                    light |= hit < 0.35 * n;
                }
                return false;
            }
            return Faced(1) && Faced(-1);
        }
        var frames = bars.Where(Frame).ToList();
        foreach (var s in frames)
        {
            var a = Fit([s]);
            for (double u = a.From - 2; u <= a.To + 2; u += 0.7)
                for (double r = -s.Thick / 2 - 1; r <= s.Thick / 2 + 1; r += 0.7)
                {
                    var p = a.At(u, r);
                    int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
                    if ((uint)x < (uint)_w && (uint)y < (uint)_h) _solid[y * _w + x] = false;
                }
        }
        return [.. bars.Except(frames)];
    }

    // ---------- Отбор ----------

    /// <summary>Двойные стены и очищенные от размеров и осей линии.</summary>
    private (List<PlanPairs.Strip> Pairs, List<Stroke> Lines) Pairs(bool[] mask, List<Stroke> strokes, double most)
    {
        List<Stroke> Thin(bool[] mask, List<Stroke> strokes) => [.. PlanStrokes.Long(mask, _w, _h, most, Px(0.12)), .. strokes.Where(s => s.Thick < most && Math.Abs(Off(s)) > 3)];
        PlanPairs Search(List<Stroke> lines, List<Stroke>? others = null) => new(1 / _cell, p => At(_drawn, p), lines, others);
        if (_p.Roles is { } roles)
        {
            // Слой стен назван — ищем по нему, прочие слои дают только недостающую грань.
            bool[] walls = new bool[roles.Length], rest = new bool[roles.Length];
            for (int i = 0; i < roles.Length; i++) { walls[i] = roles[i] == (byte)LineRole.Wall; rest[i] = mask[i] && roles[i] == (byte)LineRole.Any; }
            var named = PlanStrokes.Trace(walls, _w, _h, (int)Px(1.1), Px(0.1));
            if (named.Sum(s => s.Length) > Px(8)) { var sure = Search(Thin(walls, named), Thin(rest, PlanStrokes.Trace(rest, _w, _h, (int)Px(1.1), Px(0.1)))); return (sure.Find(true), sure.Clean); }
        }
        var search = Search(Thin(mask, strokes));
        return (search.Find(false), search.Clean);
    }

    /// <summary>Полоса лежит на продолжении сплошной стены: это рама окна между простенками.</summary>
    private bool Continues(Stroke p, Stroke wall)
    {
        if (!Alongside(p, wall, 0.05)) return false;
        var (u0, v0) = Of(wall, p.A);
        var (u1, v1) = Of(wall, p.B);
        return Math.Abs(v0 + v1) / 2 < wall.Thick / 2 && Math.Max(Math.Min(u0, u1) - wall.Length, -Math.Max(u0, u1)) < Px(0.3);
    }

    private static bool Inside(Stroke s, Stroke band)
    {
        double dx = (band.B.X - band.A.X) / band.Length, dy = (band.B.Y - band.A.Y) / band.Length;
        foreach (var p in new[] { s.A, s.B, new((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2) })
        {
            double u = (p.X - band.A.X) * dx + (p.Y - band.A.Y) * dy, v = (p.Y - band.A.Y) * dx - (p.X - band.A.X) * dy;
            if (u < -band.Thick || u > band.Length + band.Thick || Math.Abs(v) > band.Thick / 2 + s.Thick) return false;
        }
        return true;
    }

    private bool Tied(Point2 end, IEnumerable<Stroke> to) => to.Any(s => Shapes.DistanceTo(end, s.A, s.B) < s.Thick / 2 + Px(0.2));

    private static double Area(List<Stroke> bars) => bars.Count == 0 ? 0 :
        (bars.Max(b => Math.Max(b.A.X, b.B.X)) - bars.Min(b => Math.Min(b.A.X, b.B.X))) * (bars.Max(b => Math.Max(b.A.Y, b.B.Y)) - bars.Min(b => Math.Min(b.A.Y, b.B.Y)));

    /// <summary>Убирает полотна дверей, начерченные толстой линией под углом к стенам, и утолщения стен.</summary>
    private List<Stroke> Straight(List<Stroke> bars)
    {
        var rest = bars.Where(b => b.Thick > Px(0.095) || b.Length > Px(1.4) || Math.Abs(Off(b)) < 4).ToList();
        foreach (var b in bars.Except(rest).ToList()) if (b.Length > Px(0.6) && Tied(b.A, rest) && Tied(b.B, rest)) rest.Add(b);

        bool Swelling(Stroke b)
        {
            double along = 0;
            bool touch = false;
            foreach (var w in rest)
            {
                if (w.Thick > 0.62 * b.Thick || !Alongside(b, w, 0.05)) continue;
                var (u0, v0) = Of(b, w.A);
                var (u1, v1) = Of(b, w.B);
                if (Math.Abs((v0 + v1) / 2) + w.Thick / 2 > b.Thick / 2 + 2.5) continue;
                along += w.Length;
                double gap = Math.Max(Math.Min(u0, u1) - b.Length, -Math.Max(u0, u1));
                if (gap < Px(0.2)) touch = true;
            }
            return touch && b.Length < Math.Max(2.5 * b.Thick, 0.9 * along);
        }
        return [.. rest.Where(b => !Swelling(b))];
    }

    private static (double U, double V) Of(Stroke s, Point2 p)
    {
        double dx = (s.B.X - s.A.X) / s.Length, dy = (s.B.Y - s.A.Y) / s.Length;
        return ((p.X - s.A.X) * dx + (p.Y - s.A.Y) * dy, (p.Y - s.A.Y) * dx - (p.X - s.A.X) * dy);
    }

    private static bool Alongside(Stroke a, Stroke b, double sin) =>
        Math.Abs((a.B.X - a.A.X) * (b.B.Y - b.A.Y) - (a.B.Y - a.A.Y) * (b.B.X - b.A.X)) < sin * a.Length * b.Length;

    private static double Degrees(Point2 along) => Math.Atan2(along.Y, along.X) * 180 / Math.PI;

    /// <summary>Отклонение от главного направления стен, −45…45°.</summary>
    private static double Off(Stroke s) => Turn(Degrees(new(s.B.X - s.A.X, s.B.Y - s.A.Y)), 90);

    private static double Turn(double degrees, double period) => degrees - period * Math.Round(degrees / period);

    /// <summary>Стены опираются друг на друга: отдельно стоящие значки, стрелки и рамки таблиц не остаются.</summary>
    private List<Stroke> Network(List<Stroke> solid, List<Stroke> lined)
    {
        List<Stroke> bars = [.. solid, .. lined];
        int[] up = [.. Enumerable.Range(0, bars.Count)];
        int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        bool Near(Stroke a, Stroke b)
        {
            double reach = Px(3.6);
            if (Math.Min(a.A.X, a.B.X) - reach > Math.Max(b.A.X, b.B.X) || Math.Min(b.A.X, b.B.X) - reach > Math.Max(a.A.X, a.B.X)
                || Math.Min(a.A.Y, a.B.Y) - reach > Math.Max(b.A.Y, b.B.Y) || Math.Min(b.A.Y, b.B.Y) - reach > Math.Max(a.A.Y, a.B.Y)) return false;
            if (Alongside(a, b, 0.1))
            {
                if (a.Length < b.Length) (a, b) = (b, a);
                var (u0, v0) = Of(a, b.A);
                var (u1, v1) = Of(a, b.B);
                double gap = Math.Max(Math.Min(u0, u1) - a.Length, -Math.Max(u0, u1)), side = Math.Abs(v0 + v1) / 2;
                return side < Math.Max(a.Thick, b.Thick) / 2 + Px(0.05) ? gap < reach : gap < Px(0.12) && side < (a.Thick + b.Thick) / 2 + Px(0.03);
            }
            if (Shapes.Intersect(a.A, a.B, b.A, b.B) is not null) return true;
            // Конец одной стены упирается в грань другой.
            double onB = Math.Min(Shapes.DistanceTo(a.A, b.A, b.B), Shapes.DistanceTo(a.B, b.A, b.B)) - b.Thick / 2, onA = Math.Min(Shapes.DistanceTo(b.A, a.A, a.B), Shapes.DistanceTo(b.B, a.A, a.B)) - a.Thick / 2;
            return Math.Min(onA, onB) < Px(0.12);
        }
        for (int i = 0; i < bars.Count; i++) for (int j = i + 1; j < bars.Count; j++) if (Root(i) != Root(j) && Near(bars[i], bars[j])) up[Root(j)] = Root(i);
        // Простенки между окнами связаны с остальными стенами только линиями рам.
        var spots = new PlanSpots(_drawn, _w, _h);
        var seen = new Dictionary<int, int>();
        for (int i = 0; i < solid.Count; i++)
        {
            var (a, b) = (solid[i].A, solid[i].B);
            int spot = new[] { 0.5, 0.25, 0.75 }.Select(k => spots.At(new(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k))).FirstOrDefault(s => s >= 0, -1);
            if (spot >= 0 && !seen.TryAdd(spot, i)) up[Root(i)] = Root(seen[spot]);
        }
        var weight = new double[bars.Count];
        for (int i = 0; i < bars.Count; i++) weight[Root(i)] += bars[i].Length;
        double least = Math.Max(Px(3), 0.1 * weight.DefaultIfEmpty().Max());
        return [.. bars.Where((_, i) => weight[Root(i)] >= least)];
    }

    /// <summary>Закрашивает промежуток между линиями двойных стен: дальше все стены просматриваются одинаково.</summary>
    private void Fill(List<PlanPairs.Strip> pairs)
    {
        // Окно, начерченное между непрерывными гранями: от откоса до откоса вдоль середины полосы идёт рама.
        List<(double From, double To)> Panes(PlanPairs.Strip s)
        {
            var panes = new List<(double, double)>();
            double mid = (s.V0 + s.V1) / 2, half = Math.Min(0.25 * s.Thick, s.Thick / 2 - 4);
            if (s.Thick < 6) return panes;
            double last = double.NaN;
            var axis = new Axis(s.Frame.At(0, mid), new(Math.Cos(s.Frame.Angle), Math.Sin(s.Frame.Angle)), s.Thick);
            for (double u = s.From - 2; u <= s.To + 2; u++)
            {
                int hit = 0, n = 0;
                for (double v = s.V0 + 1; v < s.V1; v++, n++) if (At(_drawn, s.Frame.At(u, v))) hit++;
                if (hit < 0.9 * n) continue;
                double from = last;
                last = u;
                if (!((u - from) * _cell is > 0.45 and < 6)) continue;
                // Линии граней проходят и через дверь: её выдаёт дуга между откосами.
                if ((u - from) * _cell is > 0.55 and < 1.75 && Swing(axis, from, u) > 0.75) { panes.Add((from, u)); continue; }
                double best = 0;
                if (s.Thick < Px(0.11) || half < 1) continue;
                for (double v = mid - half; v <= mid + half; v++) { int on = 0; for (double q = from + 1; q < u; q++) if (At(_drawn, s.Frame.At(q, v))) on++; best = Math.Max(best, on / (u - from - 1)); }
                if (best > 0.93) panes.Add((from, u));
            }
            return panes;
        }
        void Paint(PlanPairs.Strip s, double from, double to)
        {
            foreach (var (a, b) in Panes(s)) { Brush(s, from, a); from = b; }
            Brush(s, from, to);
        }
        void Brush(PlanPairs.Strip s, double from, double to)
        {
            for (double u = from; u <= to; u += 0.7)
                for (double v = s.V0; v <= s.V1; v += 0.7)
                {
                    var p = s.Frame.At(u, v);
                    int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
                    if ((uint)x < (uint)_w && (uint)y < (uint)_h) _solid[y * _w + x] = true;
                }
        }
        bool Jamb(PlanPairs.Strip s, double u)
        {
            for (double x = u - Px(0.04); x <= u + Px(0.04); x++)
            {
                int hit = 0, n = 0;
                for (double v = s.V0 + 1; v < s.V1; v++, n++) if (At(_drawn, s.Frame.At(x, v))) hit++;
                if (n > 0 && hit >= 0.8 * n) return true;
            }
            return false;
        }
        foreach (var s in pairs)
        {
            double from = s.From, to = s.To;
            var bar = s.Bar;
            foreach (var b in _bars)
            {
                // Стена доходит до дальней грани той, в которую упирается.
                if (Alongside(bar, b, 0.3)) continue;
                double sin = Math.Abs((bar.B.X - bar.A.X) * (b.B.Y - b.A.Y) - (bar.B.Y - bar.A.Y) * (b.B.X - b.A.X)) / bar.Length / b.Length, half = b.Thick / 2 / sin;
                double t = Cross(bar, b, out double q);
                if (q < -b.Thick - Px(0.15) || q > b.Length + b.Thick + Px(0.15)) continue;
                double at = s.From + t;
                if (at < s.From + 1 && s.From - at < half + Px(0.15) + s.Thick) from = Math.Min(from, at - half);
                if (at > s.To - 1 && at - s.To < half + Px(0.15) + s.Thick) to = Math.Max(to, at + half);
            }
            foreach (var t in pairs)
            {
                double gap = t.From - s.To;
                if (t.Frame == s.Frame && gap is > 0 && gap < Px(0.75) && Math.Abs(t.V0 - s.V0) < 3 && Math.Abs(t.V1 - s.V1) < 3 && !Jamb(s, s.To) && !Jamb(t, t.From)) to = Math.Max(to, t.From);
            }
            Paint(s, from, to);
        }
    }

    /// <summary>Место встречи осей: от начала первой, в точках картинки.</summary>
    private static double Cross(Stroke a, Stroke b, out double onB)
    {
        double ax = (a.B.X - a.A.X) / a.Length, ay = (a.B.Y - a.A.Y) / a.Length, bx = (b.B.X - b.A.X) / b.Length, by = (b.B.Y - b.A.Y) / b.Length;
        double sin = ax * by - ay * bx, dx = b.A.X - a.A.X, dy = b.A.Y - a.A.Y;
        onB = (dx * ay - dy * ax) / sin;
        return (dx * by - dy * bx) / sin;
    }

    // ---------- Ось стены ----------

    /// <summary>Прямая, на которой лежат куски одной стены. S — вдоль, R — поперёк, в точках картинки.</summary>
    private sealed class Axis(Point2 origin, Point2 along, double thick)
    {
        public readonly Point2 O = origin, U = along;
        public readonly double Thick = thick;
        public double From, To;
        /// <summary>Полосы краски, по которым найдена ось.</summary>
        public List<(double From, double To)> Parts = [];
        public Point2 At(double s, double r) => new(O.X + U.X * s - U.Y * r, O.Y + U.Y * s + U.X * r);
        public (double S, double R) Of(Point2 p) => ((p.X - O.X) * U.X + (p.Y - O.Y) * U.Y, (p.Y - O.Y) * U.X - (p.X - O.X) * U.Y);
    }

    private sealed record Opening(PlanObjectKind Kind, double From, double To, double Trust, bool Inner = false, bool Empty = false);

    private sealed class Wall(Axis axis, double from, double to)
    {
        public readonly Axis Axis = axis;
        public double From = from, To = to;
        public readonly List<Opening> Openings = [];
        public bool TiedFrom, TiedTo;
        /// <summary>Стена найдена только благодаря своему проёму.</summary>
        public bool Guess;
        public double Length => To - From;
        public Point2 A => Axis.At(From, 0);
        public Point2 B => Axis.At(To, 0);
    }

    /// <summary>Собирает полосы краски, лежащие на одной прямой.</summary>
    private List<Axis> Axes(List<Stroke> bars)
    {
        var axes = new List<Axis>();
        var left = bars.OrderByDescending(b => b.Length).ToList();
        while (left.Count > 0)
        {
            var first = left[0];
            left.RemoveAt(0);
            var group = new List<Stroke> { first };
            var axis = Fit(group);
            // Направление короткого простенка неточно: он стоит вдоль главных осей здания, если близок к ним.
            double direction = Degrees(axis.U), off = Off(first);
            if (first.Length < Px(1.5) && Math.Abs(off) < 5) { direction -= off; axis = Fit(group, direction); }
            for (bool grown = true; grown;)
            {
                grown = false;
                for (int i = 0; i < left.Count; i++)
                {
                    var b = left[i];
                    if (b.Thick < 0.6 * axis.Thick || b.Thick > 1.67 * axis.Thick) continue;
                    var (s0, r0) = axis.Of(b.A);
                    var (s1, r1) = axis.Of(b.B);
                    double aside = 0.3 * Math.Min(b.Thick, axis.Thick) + 1.5;
                    if (Math.Abs(r0 + r1) / 2 > aside || Math.Abs(r0 - r1) > Math.Max(2.5, 0.06 * b.Length) + 0.1 * b.Thick) continue;
                    if (Math.Min(s0, s1) > axis.To + Px(9) || Math.Max(s0, s1) < axis.From - Px(9)) continue;
                    group.Add(b);
                    var next = Fit(group);
                    // Два смещённых простенка не должны превратиться в косую стену.
                    if (Math.Abs(Turn(Degrees(next.U) - direction, 180)) > 1.2) { group.RemoveAt(group.Count - 1); continue; }
                    left.RemoveAt(i--);
                    axis = next;
                    grown = true;
                }
            }
            // Почти прямая стена стоит ровно: отклонение в доли градуса — погрешность скана и толщины линий.
            double lean = Turn(Degrees(axis.U), 90);
            if (Math.Abs(lean) < 1.5 && (axis.To - axis.From) / 2 * Math.Abs(lean) * Math.PI / 180 < Px(0.04)) axis = Fit(group, Degrees(axis.U) - lean);
            axes.Add(axis);
        }
        return axes;
    }

    /// <summary>Общая ось полос: положение и толщина — средние по длине, направление — по всем концам, если не задано.</summary>
    private static Axis Fit(List<Stroke> bars, double? degrees = null)
    {
        double sum = bars.Sum(b => b.Length), x = bars.Sum(b => b.Length * (b.A.X + b.B.X) / 2) / sum, y = bars.Sum(b => b.Length * (b.A.Y + b.B.Y) / 2) / sum;
        double xx = 0, xy = 0, yy = 0;
        foreach (var b in bars)
            foreach (var p in new[] { b.A, b.B }) { double dx = p.X - x, dy = p.Y - y; xx += b.Length * dx * dx; xy += b.Length * dx * dy; yy += b.Length * dy * dy; }
        double angle = degrees * Math.PI / 180 ?? Math.Atan2(2 * xy, xx - yy) / 2;
        var axis = new Axis(new(x, y), new(Math.Cos(angle), Math.Sin(angle)), bars.Sum(b => b.Length * b.Thick) / sum);
        axis.Parts = [.. bars.Select(b => (axis.Of(b.A).S, axis.Of(b.B).S)).Select(p => (Math.Min(p.Item1, p.Item2), Math.Max(p.Item1, p.Item2)))];
        (axis.From, axis.To) = (axis.Parts.Min(p => p.From), axis.Parts.Max(p => p.To));
        return axis;
    }

    // ---------- Проход вдоль оси ----------

    /// <param name="Aside">Кусок лежит за пределами найденных полос стены.</param>
    private readonly record struct Piece(double From, double To, bool Own, bool Aside = false);

    private IEnumerable<Wall> Walk(Axis a)
    {
        double reach = Px(3.2), t = a.Thick, side = t / 2 + Math.Max(3, Px(0.06)), off = Math.Abs(Turn(Degrees(a.U), 90));
        // У короткого куска под случайным углом направление ненадёжно: проёмы вдоль него не ищутся.
        bool vague = off is > 5 and < 42 && a.To - a.From < Px(1.2);
        // За краем найденной полосы стена может продолжаться простенками между окнами: ось просматривается до края чертежа.
        double first = a.From - reach, last = a.To + reach;
        foreach (var corner in new Point2[] { new(0, 0), new(_w, 0), new(0, _h), new(_w, _h) }) { double s = a.Of(corner).S; (first, last) = (Math.Min(first, s), Math.Max(last, s)); }
        int from = (int)Math.Floor(first), n = (int)Math.Ceiling(last) - from + 1;
        var solid = new bool[n];
        var own = new bool[n];
        var free = new bool[n];
        for (int i = 0; i < n; i++)
        {
            int hits = 0;
            for (int k = -4; k <= 4; k++) if (At(_solid, a.At(from + i, k * 0.35 / 4 * t))) hits++;
            solid[i] = hits >= 6;
            // С обеих сторон тоже краска — здесь проходит чужая стена.
            bool left = At(_solid, a.At(from + i, side)), right = At(_solid, a.At(from + i, -side));
            (own[i], free[i]) = (solid[i] && !(left && right), solid[i] && !left && !right);
        }
        // Поперечная стена может кончаться у грани этой: проём рядом с ней всё равно опирается на её торец.
        var ends = new bool[n];
        foreach (var b in _single ? [] : _bars)
        {
            double sin = Math.Abs((b.B.X - b.A.X) * a.U.Y - (b.B.Y - b.A.Y) * a.U.X) / b.Length;
            if (sin < 0.5) continue;
            var (s0, r0) = a.Of(b.A);
            var (s1, r1) = a.Of(b.B);
            double edge = Math.Min(Math.Abs(r0), Math.Abs(r1));
            if (r0 * r1 <= 0 || edge > t / 2 + Px(0.2)) continue;
            double s = s0 - r0 * (s1 - s0) / (r1 - r0), half = b.Thick / 2 / sin;
            int x0 = (int)Math.Ceiling(s - half) - from, x1 = (int)Math.Floor(s + half) - from;
            if (x0 < 0 || x1 >= n || x1 <= x0) continue;
            // Рама окна проходит мимо торца не прерываясь.
            bool Along(double r) { for (int i = x0; i <= x1; i++) if (!At(_drawn, a.At(from + i, r)) && !At(_drawn, a.At(from + i, r + 1)) && !At(_drawn, a.At(from + i, r - 1))) return false; return true; }
            if (Along(t / 2) && Along(-t / 2)) continue;
            for (int i = x0; i <= x1; i++) solid[i] = ends[i] = true;
        }
        var pieces = new List<Piece>();
        double small = Math.Max(2, Px(0.05));
        for (int i = 0; i < n; i++)
        {
            if (!solid[i]) continue;
            int start = i, mine = 0, pier = 0;
            for (int gap = 0; i < n && gap <= small; i++) { if (solid[i]) { gap = 0; if (own[i]) mine++; if (free[i]) pier++; } else gap++; }
            int end = i - 1;
            while (!solid[end]) end--;
            double x0 = from + start - .5, x1 = from + end + .5;
            // Простенок между окнами короче своей толщины, но продолжает ту же стену.
            bool ours = mine >= Math.Max(3, Px(0.1)) && (x1 > a.From - 2 && x0 < a.To + 2 || pier > 0.7 * (end - start + 1));
            // Жирная точка на длинной тонкой линии — пересечение линий плитки, а не перегородка.
            if (t < Px(0.07) && !_single && x1 - x0 > Px(1) && a.Parts.Sum(q => Math.Max(0, Math.Min(q.To, x1) - Math.Max(q.From, x0))) < 0.35 * (x1 - x0)) ours = false;
            // Тонкая поперечная черта опорой для проёма не служит.
            if (ours || end - start + 1 >= Px(0.1) || ends[(start + end) / 2] || _bars.Any(b => Shapes.DistanceTo(a.At((x0 + x1) / 2, 0), b.A, b.B) < b.Thick / 2 + 2)) pieces.Add(new(x0, x1, ours, x1 < a.From + 2 || x0 > a.To - 2));
        }

        // Откос, отделённый от закрашенной части светлой щелью, — край той же стены.
        for (int i = 0; i < pieces.Count; i++)
        {
            var (x0, x1, ours, _) = pieces[i];
            if (ours || x1 - x0 > Px(0.1)) continue;
            if (i > 0 && pieces[i - 1] is { Own: true } before && x0 - before.To < Px(0.15)) pieces[i - 1] = before with { To = x1 };
            else if (i + 1 < pieces.Count && pieces[i + 1] is { Own: true } after && after.From - x1 < Px(0.15)) pieces[i + 1] = after with { From = x0 };
            else continue;
            pieces.RemoveAt(i--);
        }
        Wall? wall = null;
        for (int i = 0; i < pieces.Count; i++)
        {
            var p = pieces[i];
            var next = i + 1 < pieces.Count ? pieces[i + 1] : default(Piece?);
            if (wall is null)
            {
                if (p.Own) wall = new(a, p.From, p.To);
                // Проём у самого угла: стена начинается от чужой, а стойка окна проём не прерывает.
                else
                {
                    var openings = new List<Opening>();
                    int j = i;
                    for (; j + 1 < pieces.Count && (j == i || pieces[j].To - pieces[j].From < Px(0.15)) && Gap(a, pieces[j].To, pieces[j + 1].From) is { Openings.Count: > 0 } g; j++)
                    {
                        openings.AddRange(g.Openings);
                        if (!pieces[j + 1].Own) { if (g.Trust < 0.85 || g.Openings.Any(o => o.Kind != PlanObjectKind.Window)) break; continue; }
                        if (!Enough(g, pieces[j + 1])) break;
                        wall = new(a, p.From, pieces[j + 1].To);
                        wall.Openings.AddRange(openings);
                        i = j + 1;
                        p = pieces[i];
                        next = i + 1 < pieces.Count ? pieces[i + 1] : null;
                        break;
                    }
                }
                if (wall is null) continue;
            }
            if (next is { } r && (!r.Aside && !p.Aside || r.From - wall.To < reach) && Gap(a, wall.To, r.From) is { } gap && (r.Own ? !r.Aside || gap.Trust >= 0.6 : p.Own && Enough(gap, p)))
            {
                wall.Openings.AddRange(gap.Openings);
                wall.To = r.To;
                continue;
            }
            if (wall.To > a.From - reach && wall.From < a.To + reach) { Unite(wall); yield return wall; }
            wall = null;
        }
        // Створки одного окна разделяет только стойка.
        void Unite(Wall w)
        {
            for (int i = 1; i < w.Openings.Count; i++)
                if (w.Openings[i - 1] is { Kind: PlanObjectKind.Window } one && w.Openings[i] is { Kind: PlanObjectKind.Window } two && two.From - one.To < Px(0.12)) { w.Openings[i - 1] = one with { To = two.To, Inner = one.Inner || two.Inner, Trust = Math.Max(one.Trust, two.Trust) }; w.Openings.RemoveAt(i--); }
        }
        Break? Gap(Axis a, double from, double to) => vague ? null : this.Gap(a, from, to);
        bool Enough(Break g, Piece own) => g.Trust >= 0.6 && (own.To - own.From > Px(0.25) || g.Trust > 0.8);
    }

    /// <summary>Проём в этом месте уже найден или это полотно найденной двери: четверть круга одинаково подходит к проёму и к открытому полотну.</summary>
    private bool Known(Axis a, Opening o, IEnumerable<Wall> walls)
    {
        Point2 from = a.At(o.From, 0), to = a.At(o.To, 0), mid = a.At((o.From + o.To) / 2, 0);
        return walls.Any(w => w.Openings.Any(p =>
        {
            Point2 x = w.Axis.At(p.From, 0), y = w.Axis.At(p.To, 0);
            if (Math.Min(Shapes.DistanceTo(mid, x, y), Shapes.DistanceTo(w.Axis.At((p.From + p.To) / 2, 0), from, to)) < Px(0.35)) return true;
            double reach = Px(0.2) + Math.Max(w.Axis.Thick, a.Thick) / 2, near = Math.Min(Math.Min(from.DistanceTo(x), from.DistanceTo(y)), Math.Min(to.DistanceTo(x), to.DistanceTo(y)));
            return p.Kind == PlanObjectKind.Door && near < reach && Math.Abs(a.U.X * w.Axis.U.X + a.U.Y * w.Axis.U.Y) < 0.5 && Math.Abs((o.To - o.From) - (p.To - p.From)) < 0.3 * (p.To - p.From);
        }));
    }

    /// <summary>Окна и двери между массивными простенками: длина простенка не больше его толщины, поэтому полосой стены он не считается.</summary>
    private List<Wall> Piers(List<Stroke> strokes, List<Wall> walls)
    {
        var found = new List<Wall>();
        foreach (var s in strokes.OrderByDescending(s => s.Thick * s.Length))
        {
            if (s.Thick < Math.Max(Px(0.25), 0.95 * s.Length) || s.Thick > Px(1.6) || s.Length < Px(0.12) || Math.Abs(Off(s)) > 8) continue;
            double ux = (s.B.X - s.A.X) / s.Length, uy = (s.B.Y - s.A.Y) / s.Length;
            var axis = new Axis(new((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2), new(-uy, ux), s.Length) { From = -s.Thick / 2, To = s.Thick / 2 };
            foreach (var v in Walk(axis))
                if (v.Openings.Any(o => o.Trust >= 0.85 && Math.Min(Math.Abs(o.From - axis.To), Math.Abs(o.To - axis.From)) < Px(0.3)) && !v.Openings.Any(o => Known(axis, o, walls.Concat(found)))) { v.Guess = true; found.Add(v); }
        }
        return found;
    }

    /// <summary>Двери, у которых соосной стены нет: проём идёт от торца стены или короткого простенка до поперечной стены напротив.</summary>
    private List<Wall> Corners(List<Wall> walls)
    {
        var found = new List<Wall>();
        void Try(Wall w, double at, double thick, int side)
        {
            double half = w.Axis.Thick / 2;
            var axis = new Axis(w.Axis.At(at, 0), new(-w.Axis.U.Y * side, w.Axis.U.X * side), thick) { From = -half, To = half };
            foreach (var v in Walk(axis)) if (v.Openings.Any(o => o is { Kind: PlanObjectKind.Door, Trust: > 0.84 } && o.From > 0 && o.From < Px(0.8) && !Known(axis, o, walls.Concat(found)))) { v.Guess = true; found.Add(v); }
        }
        foreach (var w in walls.ToList())
        {
            double half = w.Axis.Thick / 2;
            // Своя стена поперёк уже просмотрена.
            bool Crossed(double from, double to) => walls.Any(v =>
            {
                if (v == w || Math.Abs(w.Axis.U.X * v.Axis.U.Y - w.Axis.U.Y * v.Axis.U.X) < 0.7) return false;
                var (s0, r0) = w.Axis.Of(v.A);
                var (s1, r1) = w.Axis.Of(v.B);
                double at = s0 - r0 * (s1 - s0) / (r1 - r0);
                return at > from - Px(0.05) && at < to + Px(0.05) && Math.Min(Math.Abs(r0), Math.Abs(r1)) < half + Px(0.2);
            });
            foreach (int side in new[] { -1, 1 })
            {
                double start = double.NaN;
                for (double s = w.From - 3; s <= w.To + 4; s++)
                {
                    bool on = s <= w.To + 3 && At(_solid, w.Axis.At(s, side * (half + Math.Max(2.5, Px(0.04)))));
                    if (on) { if (double.IsNaN(start)) start = s; continue; }
                    if (!double.IsNaN(start) && s - start >= Px(0.04) && s - start < Px(0.6) && !Crossed(start, s)) Try(w, (start + s - 1) / 2, s - start, side);
                    start = double.NaN;
                }
                // Без простенка проём начинается прямо от торца стены.
                double thick = Math.Clamp(w.Axis.Thick, Px(0.08), Px(0.4));
                if (!w.TiedFrom) Try(w, w.From + thick / 2, thick, side);
                if (!w.TiedTo) Try(w, w.To - thick / 2, thick, side);
            }
        }
        return found;
    }

    /// <summary>Проёмы в разрыве стены; пустой список — стена продолжается.</summary>
    private sealed record Break(List<Opening> Openings, double Trust);

    /// <summary>Что находится в разрыве стены; null — ничего похожего на окно или дверь.</summary>
    private Break? Gap(Axis a, double from, double to)
    {
        double g = (to - from) * _cell;
        if (g < 0.3) return null;
        bool faces = g < 3 && !Closed(a, from) && !Closed(a, to) && Faces(a, from, to);
        var whole = faces ? null : Opened(a, from, to);
        if (g > 0.7 && whole is not { Kind: PlanObjectKind.Door, Trust: > 0.9 } && Parts(a, from, to, whole) is { Count: > 0 } parts) return new(parts, parts.Max(p => p.Trust));
        if (faces) return new([], 1);
        if (whole is { Kind: PlanObjectKind.Window, Trust: < 0.95 })
        {
            // В чертеже CAD разрыв между линиями слоя стен — всегда проём.
            if (_lined && _p.Roles is null && !whole.Inner && (Hatched(a, from, to) || !Closed(a, from) || !Closed(a, to)))
                return Lines(a, from, to) is { } faced && faced.Any(r => r > 0.3 * a.Thick) && faced.Any(r => r < -0.3 * a.Thick) ? new([], 1) : null;
            whole = Trim(a, whole);
        }
        return whole is null ? null : new([whole], whole.Trust);
    }

    /// <summary>Между гранями штриховка — короткие косые черты: это простенок, а не окно. Створки раздвижной двери и рамы идут вдоль стены.</summary>
    private bool Hatched(Axis a, double from, double to, double inner = 0, double outer = 0.3, double least = 0.15)
    {
        int hit = 0, n = 0, longest = 0;
        for (double r = inner * a.Thick; r <= outer * a.Thick; r += 1.5)
            foreach (int side in new[] { 1, -1 })
            {
                int run = 0;
                for (double s = from + 3; s < to - 3; s++, n++) { if (At(_drawn, a.At(s, side * r))) { hit++; longest = Math.Max(longest, ++run); } else run = 0; }
            }
        return hit > least * n && longest < Math.Max(Px(0.25), 0.25 * (to - from));
    }

    /// <summary>Окно заканчивается у откоса, за которым рамы уже нет: вместо двух её линий там разве что осевая.</summary>
    private Opening Trim(Axis a, Opening o)
    {
        if (!o.Inner || a.Thick < 8) return o;
        List<double> at = [o.From, .. Jambs(a, o.From, o.To), o.To];
        int Frames(int i) => Lines(a, at[i - 1], at[i])?.Count(r => Math.Abs(r) < 0.3 * a.Thick) ?? 9;
        // Между рамой и гранью окна пусто, а в простенке там штриховка.
        bool Filled(int i) => Hatched(a, at[i - 1], at[i], 0.2, 0.36, 0.08);
        var wide = Enumerable.Range(1, at.Count - 1).Where(i => at[i] - at[i - 1] > Px(0.35)).ToList();
        if (wide.Count == 0) return o;
        int least = wide.Max(Frames), first = 1, last = at.Count - 1;
        bool plain = wide.Any(i => !Filled(i));
        bool Beyond(int i) => at[i] - at[i - 1] < Px(1) && (Frames(i) < least || plain && Filled(i));
        while (first < last && Beyond(first)) first++;
        while (last > first && Beyond(last)) last--;
        return at[last] - at[first - 1] > Px(0.35) ? o with { From = at[first - 1], To = at[last] } : o;
    }

    /// <summary>Откосы внутри разрыва стены: линии через всю её толщину.</summary>
    private List<double> Jambs(Axis a, double from, double to)
    {
        var at = new List<double>();
        double half = a.Thick / 2 - 1.5, run = double.NaN;
        for (double s = from + Px(0.06); s <= to - Px(0.06); s++)
        {
            int hit = 0, n = 0;
            for (double r = -half; r <= half; r++, n++) if (At(_drawn, a.At(s, r))) hit++;
            if (hit >= 0.9 * n) { if (double.IsNaN(run)) run = s; }
            else if (!double.IsNaN(run)) { if (s - run < Px(0.12)) at.Add((run + s - 1) / 2); run = double.NaN; }
        }
        return at;
    }

    private Opening? Opened(Axis a, double from, double to)
    {
        double g = (to - from) * _cell;
        if (Lines(a, from, to) is not { } lines) return null;
        if (Named(a, from, to) is { } named) return new(named, from, to, 0.95);
        double door = g is > 0.45 and < 3.2 ? Swing(a, from, to) : 0;
        // Линия в стороне от стены к проёму не относится.
        lines.RemoveAll(r => Math.Abs(r) > a.Thick / 2 + Math.Max(1.5, Px(0.02)));
        bool inner = lines.Any(r => Math.Abs(r) < 0.3 * a.Thick);
        if (door >= 0.62 && (!inner || door > 0.8)) return new(PlanObjectKind.Door, from, to, 0.55 + 0.4 * door);
        if (lines.Count >= 2 && g < 9) return new(PlanObjectKind.Window, from, to, 0.9, inner);
        if (lines.Count == 1 && g < 6) return g < 1.3 ? new(PlanObjectKind.Door, from, to, 0.5) : new(PlanObjectKind.Window, from, to, 0.55, inner);
        return g is > 0.55 and < 1.4 ? new(PlanObjectKind.Door, from, to, 0.5, Empty: true) : null;
    }

    /// <summary>Дверь рядом с окном или простенком: откосы внутри разрыва делят его на части.</summary>
    private List<Opening> Parts(Axis a, double from, double to, Opening? whole)
    {
        if (_single || a.Thick < 6) return [];
        List<double> at = [from, .. Jambs(a, from, to), to];
        if (at.Count is 2 or > 12) return [];
        var doors = new List<Opening>();
        for (int i = 0; i < at.Count; i++)
            for (int j = i + 1; j < at.Count; j++)
                if ((at[j] - at[i]) * _cell is > 0.55 and < 1.75 && !(i == 0 && j == at.Count - 1) && Swing(a, at[i], at[j]) is >= 0.7 and var door) doors.Add(new(PlanObjectKind.Door, at[i], at[j], 0.55 + 0.4 * door));
        var parts = new List<Opening>();
        foreach (var d in doors.OrderByDescending(d => d.Trust)) if (!parts.Any(o => o.From < d.To - 1 && o.To > d.From + 1)) parts.Add(d);
        if (parts.Count == 0) return parts;
        // Остальное — окно, если внутри толщины стены идёт рама, либо простенок.
        for (int i = 0; i + 1 < at.Count; i++)
        {
            double x0 = at[i], x1 = at[i + 1], g = (x1 - x0) * _cell;
            if (g < 0.25 || parts.Any(o => o.From < x1 - 1 && o.To > x0 + 1) || Lines(a, x0, x1) is not { } lines) continue;
            lines.RemoveAll(r => Math.Abs(r) > a.Thick / 2 + Math.Max(1.5, Px(0.02)));
            bool inner = lines.Any(r => Math.Abs(r) < 0.3 * a.Thick);
            if (inner || g > 0.5 && lines.Count >= 2 && whole is { Kind: PlanObjectKind.Window }) parts.Add(new(PlanObjectKind.Window, x0, x1, 0.8, inner));
            else if (!Pier(a, x0, x1)) return [];
        }
        parts.Sort((x, y) => x.From.CompareTo(y.From));
        for (int i = 1; i < parts.Count; i++)
            if (parts[i - 1].Kind == PlanObjectKind.Window && parts[i].Kind == PlanObjectKind.Window && parts[i].From - parts[i - 1].To < Px(0.12)) { parts[i - 1] = parts[i - 1] with { To = parts[i].To, Inner = parts[i - 1].Inner || parts[i].Inner }; parts.RemoveAt(i--); }
        return parts;
    }

    /// <summary>Кусок стены закрашен, а на плане с двойными стенами — обведён с обеих сторон.</summary>
    private bool Pier(Axis a, double from, double to)
    {
        int n = 0, solid = 0, faced = 0;
        for (double s = from + 1; s < to - 1; s++, n++)
        {
            bool Near(double r) { for (int k = -2; k <= 2; k++) if (At(_drawn, a.At(s, r + k))) return true; return false; }
            if (At(_solid, a.At(s, 0))) solid++;
            if (_lined && Near(a.Thick / 2) && Near(-a.Thick / 2)) faced++;
        }
        return Math.Max(solid, faced) > 0.6 * n;
    }

    /// <summary>На плане в одну линию окно — это линии с обеих сторон от линии стены.</summary>
    private void Panes(Wall w)
    {
        double least = w.Axis.Thick / 2 + 1.5, most = Px(0.2);
        int n = (int)w.Length;
        var best = new List<(double From, double To)>();
        for (double r = least; r < most; r++)
        {
            var runs = new List<(double From, double To)>();
            for (int i = 0, from = -1, miss = 0; i <= n; i++)
            {
                bool on = i < n && At(_drawn, w.Axis.At(w.From + i, r)) && At(_drawn, w.Axis.At(w.From + i, -r));
                if (on) { if (from < 0) from = i; miss = 0; }
                else if (from >= 0 && (++miss > 2 || i == n)) { if ((i - miss - from) * _cell is > 0.4 and < 6) runs.Add((w.From + from, w.From + i - miss)); from = -1; }
            }
            if (runs.Sum(x => x.To - x.From) > best.Sum(x => x.To - x.From)) best = runs;
        }
        foreach (var (from, to) in best) if (!w.Openings.Any(o => o.From < to && o.To > from)) w.Openings.Add(new(PlanObjectKind.Window, from, to, 0.9));
    }

    /// <summary>Вид проёма по слою или блоку чертежа CAD.</summary>
    private PlanObjectKind? Named(Axis a, double from, double to)
    {
        if (_p.Roles is null) return null;
        double t = a.Thick / 2 + 3, g = to - from;
        int n = 0, window = 0, door = 0;
        for (double s = from + 1; s < to - 1; s += 2, n++)
        {
            if (Across(a, s, t, LineRole.Window)) window++;
            if (Across(a, s, t + 1.1 * g, LineRole.Door)) door++;
        }
        return window > 0.7 * n ? PlanObjectKind.Window : door > 0.7 * n && g * _cell < 6.5 ? PlanObjectKind.Door : null;
    }

    private bool Across(Axis a, double s, double reach, LineRole role)
    {
        for (double r = -reach; r <= reach; r++)
        {
            var p = a.At(s, r);
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
            if ((uint)x < (uint)_w && (uint)y < (uint)_h && _p.Roles![y * _w + x] == (byte)role) return true;
        }
        return false;
    }

    /// <summary>Двери и окна чертежа CAD, вставленные поверх неразорванной стены.</summary>
    private void Inserted(Wall w)
    {
        if (_p.Roles is null) return;
        double t = w.Axis.Thick / 2 + 3;
        foreach (var (kind, role, reach, most) in new[] { (PlanObjectKind.Window, LineRole.Window, t, 9.0), (PlanObjectKind.Door, LineRole.Door, t + Px(1.2), 2.6) })
        {
            double from = double.NaN, last = 0, near = double.NaN, far = 0;
            for (double s = w.From - 2; s <= w.To + 4; s++)
            {
                if (Across(w.Axis, s, reach, role))
                {
                    if (double.IsNaN(from)) from = s;
                    last = s;
                    if (Across(w.Axis, s, t, role)) { if (double.IsNaN(near)) near = s; far = s; }
                    continue;
                }
                if (double.IsNaN(from) || s - last < 3) continue;
                // Полотно с дугой касается стены у обоих откосов.
                double g = (last - from) * _cell, edge = Px(0.12);
                if (g > 0.45 && g < most && near - from < edge && last - far < edge && !w.Openings.Any(o => o.From < last && o.To > from)) w.Openings.Add(new(kind, from, last, 0.85));
                (from, near) = (double.NaN, double.NaN);
            }
        }
    }

    /// <summary>Есть ли у края разрыва откос — линия поперёк стены.</summary>
    private bool Closed(Axis a, double s)
    {
        double half = Math.Max(1, a.Thick / 2 - 1.5);
        for (double u = s - Px(0.05); u <= s + Px(0.05); u++)
        {
            int hit = 0, n = 0;
            for (double r = -half; r <= half; r++, n++) if (At(_drawn, a.At(u, r))) hit++;
            if (hit >= 0.8 * n) return true;
        }
        return false;
    }

    /// <summary>Обе грани стены видны в разрыве хотя бы наполовину, а между ними пусто: линия прервалась в скане.</summary>
    private bool Faces(Axis a, double from, double to)
    {
        if (a.Thick < 5) return false;
        int n = 0, one = 0, two = 0, inside = 0;
        for (double s = from + 1; s < to - 1; s++, n++)
        {
            bool Near(double r) { for (int k = -2; k <= 2; k++) if (At(_drawn, a.At(s, r + k))) return true; return false; }
            if (Near(a.Thick / 2)) one++;
            if (Near(-a.Thick / 2)) two++;
            if (a.Thick > 8 && At(_drawn, a.At(s, 0))) inside++;
        }
        return n > 0 && Math.Min(one, two) > 0.5 * n && inside < 0.3 * n;
    }

    /// <summary>Сплошные линии вдоль стены через весь разрыв: места поперёк оси. null — здесь продолжается более тонкая стена.</summary>
    private List<double>? Lines(Axis a, double from, double to)
    {
        double e = Math.Min(3, (to - from) * 0.1), over = a.Thick / 2 + Px(0.06);
        int n = (int)(to - from - 2 * e), m = (int)Math.Ceiling(over / 0.5);
        var found = new List<double>();
        if (n < 4) return found;
        var level = new int[2 * m + 1];
        var row = new int[n];
        int wide = 0, widest = 0, at = 0;
        for (int k = -m; k <= m; k++)
        {
            int full = 0;
            for (int i = 0; i < n; i++)
            {
                var p = a.At(from + e + i, k * 0.5);
                if (At(_solid, p)) full++;
                row[i] = Math.Max(Ink(p.X, p.Y), Math.Max(Ink(p.X - a.U.Y * .7, p.Y + a.U.X * .7), Ink(p.X + a.U.Y * .7, p.Y - a.U.X * .7)));
            }
            Array.Sort(row);
            level[k + m] = row[(int)(n * 0.22)];
            wide = full > 0.92 * n ? wide + 1 : 0;
            if (wide > widest) (widest, at) = (wide, k);
        }
        // Вершины профиля, разделённые заметным спадом.
        int peak = 0, low = 0, first = 0, last = 0;
        bool up = true;
        for (int i = 0; i <= level.Length; i++)
        {
            int v = i < level.Length ? level[i] : 0;
            if (up)
            {
                if (v > peak) (peak, first, last) = (v, i, i);
                else if (v == peak) last = i;
                else if (v < 0.72 * peak && peak >= 30) { found.Add(((first + last) / 2.0 - m) * 0.5); up = false; low = v; }
            }
            else if (v < low) low = v;
            else if (v > 1.35 * low + 8) { up = true; (peak, first, last) = (v, i, i); }
        }
        // Широкая полоса — продолжение стены, только более тонкой; между линиями по обеим граням это слившиеся рамы окна.
        double band = widest * 0.5, center = (at - (widest - 1) / 2.0) * 0.5;
        if (band > Math.Max(Px(0.045), 0.3 * a.Thick) && !(band < 0.45 * a.Thick && found.Any(r => r < center - band / 2 - 1) && found.Any(r => r > center + band / 2 + 1))) return null;
        return found;
    }

    private static readonly (double Cos, double Sin)[] Turns = [.. Enumerable.Range(0, 21).Select(i => (Math.Cos((12 + 3.5 * i) * Math.PI / 180), Math.Sin((12 + 3.5 * i) * Math.PI / 180)))];

    /// <summary>Дуга открывания или само полотно двери у края разрыва, 0…1.</summary>
    private double Swing(Axis a, double from, double to)
    {
        double g = to - from, best = 0, near = Math.Max(3, Px(0.07));
        var half = new double[4];
        for (int c = 0; c < 4; c++)
        {
            // Петля на одном из краёв, полотно открывается в одну из сторон.
            bool start = c < 2;
            double turn = c % 2 == 0 ? 1 : -1, way = start ? 1 : -1, corner = start ? from : to;
            int deep = (int)Math.Ceiling(a.Thick / 4);
            for (int d = -deep; d <= deep; d++)
                for (double shift = -2; shift <= Px(0.06); shift += 2)
                {
                    double r = d * a.Thick / 2 / deep, hinge = corner + way * shift;
                    bool On(double radius, double cos, double sin) => At(_pale, a.At(hinge + way * radius * cos, r + turn * radius * sin));
                    double Arc(double radius) { int hit = 0; foreach (var (cos, sin) in Turns) if (On(radius, cos, sin)) hit++; return hit / 21.0; }
                    double Clear(double radius)
                    {
                        // Быстрый отказ: большинство мест дугой не являются.
                        int rough = 0;
                        for (int i = 0; i < 21; i += 4) if (On(radius, Turns[i].Cos, Turns[i].Sin)) rough++;
                        return rough < 3 || Arc(radius) is var v && v < 0.5 ? 0 : v - 0.5 * (Arc(radius - near) + Arc(radius + near));
                    }
                    for (double k = 0.8; k <= 1.12; k += 0.75 / g) best = Math.Max(best, Clear(k * g));
                    if (g * _cell < 2.4) for (double k = 0.42; k <= 0.56; k += 0.75 / g) half[c] = Math.Max(half[c], Clear(k * g));

                    double Leaf(double degrees)
                    {
                        double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180);
                        int hit = 0, n = 0;
                        for (double q = Math.Max(4, 0.12 * g); q <= 0.8 * g; q += 1.5, n++) if (On(q, cos, sin)) hit++;
                        return (double)hit / n;
                    }
                    // Полотно без дуги засчитывается только приоткрытым: под прямым углом стоят и стены.
                    if (g * _cell < 1.4) for (double q = 22; q <= 68; q += 2) if (Leaf(q) is var v && v > 0.8) best = Math.Max(best, 0.95 * (v - 0.5 * (Leaf(q - 12) + Leaf(q + 12))));
                }
        }
        return Math.Max(best, Math.Max(Math.Min(half[0], Math.Max(half[2], half[3])), Math.Min(half[1], Math.Max(half[2], half[3]))));
    }

    // ---------- Соединения ----------

    /// <summary>Доводит концы стен до осей соседних и убирает повторы.</summary>
    private List<Wall> Join(List<Wall> walls)
    {
        Railings(walls);
        walls = [.. walls.OrderByDescending(w => w.Length)];
        for (int i = 0; i < walls.Count; i++)
            for (int j = walls.Count - 1; j > i; j--)
            {
                // Та же стена, найденная второй раз: лежит внутри более длинной.
                var (s0, r0) = walls[i].Axis.Of(walls[j].A);
                var (s1, r1) = walls[i].Axis.Of(walls[j].B);
                double over = Math.Min(Math.Max(s0, s1), walls[i].To) - Math.Max(Math.Min(s0, s1), walls[i].From), reach = walls[i].Axis.Thick / 2 + 1;
                bool within = Math.Min(s0, s1) > walls[i].From - reach && Math.Max(s0, s1) < walls[i].To + reach;
                if ((within || over > 0.6 * walls[j].Length) && Math.Abs(r0) < reach && Math.Abs(r1) < reach) walls.RemoveAt(j);
            }
        Overlaps(walls);
        foreach (var w in walls)
        {
            var (a, b) = (w.From, w.To);
            foreach (bool end in new[] { false, true })
            {
                double at = end ? b : a, best = double.MaxValue, to = at;
                foreach (var v in walls)
                {
                    if (v == w) continue;
                    double sin = w.Axis.U.X * v.Axis.U.Y - w.Axis.U.Y * v.Axis.U.X;
                    if (Math.Abs(sin) < 0.3) continue;
                    double dx = v.Axis.O.X - w.Axis.O.X, dy = v.Axis.O.Y - w.Axis.O.Y;
                    double s = (dx * v.Axis.U.Y - dy * v.Axis.U.X) / sin, q = (dx * w.Axis.U.Y - dy * w.Axis.U.X) / sin;
                    double slack = w.Axis.Thick / 2 + Px(0.12);
                    if (q < v.From - slack || q > v.To + slack) continue;
                    double d = Math.Abs(s - at);
                    if (d < v.Axis.Thick / 2 / Math.Abs(sin) + Px(0.2) && d < best && (end ? s > w.From + 1 : s < w.To - 1)) (best, to) = (d, s);
                }
                if (best == double.MaxValue) continue;
                if (end) (w.To, w.TiedTo) = (to, true); else (w.From, w.TiedFrom) = (to, true);
            }
        }
        walls.RemoveAll(w =>
        {
            double open = w.Openings.Sum(o => o.To - o.From), own = w.Length - open;
            // Стрелки и засечки размеров, прилипшие к стене.
            if (open == 0) return !(w.TiedFrom && w.TiedTo) && w.Length < Px(0.35) && (w.Axis.Thick < Px(0.1) || w.Length < w.Axis.Thick);
            // Тонкая черта, почти вся состоящая из «проёмов», — край мебели или прибора.
            return w.Axis.Thick < Px(0.085) && own < 0.5 * open && w.Openings.Max(o => o.Trust) < 0.85;
        });
        return walls;
    }

    // ---------- Итог ----------

    private List<FoundObject> Report(List<Wall> walls)
    {
        walls.ForEach(Inserted);
        walls = Buildings(Corridors(Doorways(walls)));
        walls.RemoveAll(w => w.Guess && w.Openings.Count == 0);
        // Полотно открытой двери — не стена: начинается у проёма и той же длины.
        walls.RemoveAll(w => w.Axis.Thick < Px(0.1) && walls.Any(v => v != w && v.Openings.Any(o => o.Kind == PlanObjectKind.Door && w.Length > 0.7 * (o.To - o.From) && w.Length < 1.3 * (o.To - o.From) + v.Axis.Thick
            && !(w.TiedFrom && w.TiedTo) && new[] { v.Axis.At(o.From, 0), v.Axis.At(o.To, 0) }.Any(e => Math.Min(e.DistanceTo(w.A), e.DistanceTo(w.B)) < v.Axis.Thick + Px(0.12)))));
        // Опоры считаются заново: часть стен по пути отброшена, а край, выходящий в чужую дверь, ни на что не опирается.
        bool Held(Wall w, Point2 end) => walls.Any(v =>
        {
            if (v == w || Math.Abs(w.Axis.U.X * v.Axis.U.Y - w.Axis.U.Y * v.Axis.U.X) < 0.3) return false;
            var (s, r) = v.Axis.Of(end);
            double reach = v.Axis.Thick / 2 + Px(0.2);
            return Math.Abs(r) < reach && s > v.From - reach && s < v.To + reach && !v.Openings.Any(o => o.Kind == PlanObjectKind.Door && s > o.From + Px(0.12) && s < o.To - Px(0.12));
        });
        foreach (var w in walls) (w.TiedFrom, w.TiedTo) = (Held(w, w.A), Held(w, w.B));
        var places = new Places(this, walls);
        var balconies = Balconies(walls, places);
        bool Beyond(Point2 p) => places.At(p) == 1;
        bool Open(Point2 p) => places.At(p) is var place && (place == 1 || balconies.Contains(place));
        // Проём на свободном конце стены, а вокруг улица: это выносные линии размеров, а не окно. У края снимка стена может быть просто обрезана.
        bool Loose(Point2 end) => Math.Min(Math.Min(end.X, _w - end.X), Math.Min(end.Y, _h - end.Y)) > Px(1);
        bool Street(Wall w, Opening o) => new[] { 0.2, 0.5, 0.8 }.All(k => new[] { -1, 1 }.All(side => Beyond(w.Axis.At(o.From + k * (o.To - o.From), side * (w.Axis.Thick / 2 + Px(0.45))))));
        foreach (var w in walls)
        {
            while (!w.TiedTo && Loose(w.B) && w.Openings.MaxBy(o => o.To) is { } o && w.To - o.To < Px(0.3) && Street(w, o)) { w.Openings.Remove(o); w.To = o.From; w.TiedTo = Held(w, w.B); }
            while (!w.TiedFrom && Loose(w.A) && w.Openings.MinBy(o => o.From) is { } o && o.From - w.From < Px(0.3) && Street(w, o)) { w.Openings.Remove(o); w.From = o.To; w.TiedFrom = Held(w, w.A); }
        }
        walls.RemoveAll(w => w.Length < Px(0.1));
        bool Outer(Wall w) => new[] { 0.2, 0.5, 0.8 }.Any(k => new[] { -1, 1 }.Any(side => Beyond(w.Axis.At(w.From + k * w.Length, side * (w.Axis.Thick / 2 + Px(0.45))))));
        double Usual(IEnumerable<Wall> some) { var list = some.OrderBy(w => w.Axis.Thick).ToList(); double half = list.Sum(w => w.Length) / 2; foreach (var w in list) if ((half -= w.Length) <= 0) return w.Axis.Thick; return 0; }
        // Наружные стены толще внутренних: окно в такой стене смотрит во внутренний двор или на балкон.
        double thick = Usual(walls.Where(Outer)), slim = Usual(walls.Where(w => !Outer(w))), facade = thick > 1.3 * slim && slim > 0 ? (thick + slim) / 2 : double.MaxValue;
        // Если у дверей начерчены дуги, пустой проём в наружной стене — это окно.
        bool swings = walls.Sum(w => w.Openings.Count(o => o is { Kind: PlanObjectKind.Door, Trust: > 0.84 })) > 1;
        var found = new List<FoundObject>();
        double Trust(Wall w) => (0.3 + (w.TiedFrom ? 0.2 : 0) + (w.TiedTo ? 0.2 : 0) + Math.Min(0.25, w.Length * _cell / 12)) * Math.Min(1, 0.4 + w.Length * _cell) + (w.Openings.Count > 0 ? 0.05 : 0);
        Point2 Out(Point2 p) => _p.ToMeters(p);
        foreach (var w in walls)
        {
            double trust = Math.Min(1, Trust(w)) * (_single ? 0.6 : 1), side = w.Axis.Thick / 2 + Px(0.45), size = _single ? 0.1 : w.Axis.Thick * _cell;
            int number = found.Count;
            found.Add(new(PlanObjectKind.Wall, Out(w.A), Out(w.B), size, trust, number));
            foreach (var o in w.Openings)
            {
                var (kind, sure) = (o.Kind, o.Trust);
                double mid = (o.From + o.To) / 2;
                // Линии во внутренней стене — это проём с перемычкой или раздвижная дверь, а не окно.
                if (kind == PlanObjectKind.Window && sure < 0.95 && w.Axis.Thick < facade && (o.To - o.From) * _cell < 2.4 && !Open(w.Axis.At(mid, side)) && !Open(w.Axis.At(mid, -side))) (kind, sure) = (PlanObjectKind.Door, o.Inner ? 0.6 : 0.7);
                else if (swings && kind == PlanObjectKind.Door && sure <= 0.5 && Beyond(w.Axis.At(mid, side)) != Beyond(w.Axis.At(mid, -side))) kind = PlanObjectKind.Window;
                found.Add(new(kind, Out(w.Axis.At(o.From, 0)), Out(w.Axis.At(o.To, 0)), size, Math.Min(trust + 0.2, 1) * sure, number));
            }
        }
        return found;
    }

    /// <summary>Сквозь дверь поперечная стена не проходит: там она разделяется, а «проём», начинающийся посреди чужой двери, отбрасывается.</summary>
    private List<Wall> Doorways(List<Wall> walls)
    {
        double? Pass(Wall w, Wall v, Opening door)
        {
            var (s0, r0) = w.Axis.Of(v.Axis.At(door.From, 0));
            var (s1, r1) = w.Axis.Of(v.Axis.At(door.To, 0));
            double part = r0 / (r0 - r1), edge = Px(0.15) + w.Axis.Thick / 2;
            return r0 * r1 < 0 && Math.Abs(s1 - s0) < 0.5 * Math.Abs(r1 - r0) && Math.Min(Math.Abs(r0), Math.Abs(r1)) > edge ? s0 + part * (s1 - s0) : null;
        }
        var result = new List<Wall>();
        foreach (var w in walls)
        {
            var left = w;
            var doors = walls.Where(v => v != w).SelectMany(v => v.Openings.Where(o => o is { Kind: PlanObjectKind.Door, Trust: >= 0.85 }).Select(o => (At: Pass(w, v, o), Reach: v.Axis.Thick / 2 + Px(0.12), o.Trust))).Where(d => d.At is not null).OrderBy(d => d.At);
            foreach (var (place, reach, trust) in doors)
            {
                double at = place!.Value;
                if (at < left.From - reach || at > left.To + reach || left.Openings.Any(o => o.From < at + reach && o.To > at - reach && o.Trust > trust)) continue;
                double stop = at, start = at;
                foreach (var o in left.Openings.Where(o => o.From < at + reach && o.To > at - reach)) (stop, start) = (Math.Min(stop, o.From), Math.Max(start, o.To));
                var right = new Wall(w.Axis, start, left.To) { TiedTo = left.TiedTo, Guess = w.Guess };
                right.Openings.AddRange(left.Openings.Where(o => o.From >= start - 1));
                left.Openings.RemoveAll(o => o.To > stop + 1);
                (left.To, left.TiedTo) = (stop, false);
                if (left.Length > Px(0.2)) result.Add(left);
                left = right;
            }
            if (left == w || left.Length > Px(0.2)) result.Add(left);
        }
        foreach (var w in result)
        {
            // Проём, за которым стены больше нет.
            while (!w.TiedFrom && w.Openings.MinBy(o => o.From) is { } o && o.From < w.From + 2) { w.Openings.Remove(o); w.From = o.To; }
            while (!w.TiedTo && w.Openings.MaxBy(o => o.To) is { } o && o.To > w.To - 2) { w.Openings.Remove(o); w.To = o.From; }
        }
        return result;
    }

    /// <summary>Тонкая стена, которая дальше становится толстой: внутри толстой она второй раз не нужна.</summary>
    private void Overlaps(List<Wall> walls)
    {
        foreach (var v in walls.ToList())
            foreach (var w in walls.ToList())
            {
                if (v == w || v.Axis.Thick > 0.8 * w.Axis.Thick || Math.Abs(v.Axis.U.X * w.Axis.U.Y - v.Axis.U.Y * w.Axis.U.X) > 0.05) continue;
                var (s0, r0) = v.Axis.Of(w.A);
                var (s1, r1) = v.Axis.Of(w.B);
                if (s0 > s1) (s0, r0, s1, r1) = (s1, r1, s0, r0);
                if (Math.Max(Math.Abs(r0), Math.Abs(r1)) + v.Axis.Thick / 2 > w.Axis.Thick / 2 + Px(0.05)) continue;
                double from = Math.Max(s0, v.From), to = Math.Min(s1, v.To);
                bool start = s0 < v.From + Px(0.3), end = s1 > v.To - Px(0.3);
                if (to - from < Math.Max(start || end ? Px(0.5) : Px(1.5), w.Axis.Thick)) continue;
                if (start && end) { walls.Remove(v); break; }
                if (!start && !end)
                {
                    var rest = new Wall(v.Axis, to, v.To) { Guess = v.Guess };
                    rest.Openings.AddRange(v.Openings.Where(o => o.From >= to - 1));
                    walls.Add(rest);
                }
                v.Openings.RemoveAll(o => start ? o.From < to - 1 : o.To > from + 1);
                if (start) v.From = to; else v.To = from;
            }
    }

    /// <summary>Перила балкона и тонкая стена на продолжении толстой похожи на окно в ней: они начерчены как стена и сами по себе.</summary>
    private void Railings(List<Wall> walls)
    {
        foreach (var w in walls)
            foreach (bool end in new[] { false, true })
            {
                if ((end ? w.Openings.MaxBy(o => o.To) : w.Openings.MinBy(o => o.From)) is not { Kind: PlanObjectKind.Window } o) continue;
                // За настоящим окном стоит простенок или такая же толстая стена.
                if ((end ? w.To - o.To : o.From - w.From) > 0.45 * w.Axis.Thick) continue;
                bool rail = walls.Any(v =>
                {
                    if (v == w || v.Axis.Thick > 0.5 * w.Axis.Thick || Math.Abs(v.Axis.U.X * w.Axis.U.Y - v.Axis.U.Y * w.Axis.U.X) > 0.05) return false;
                    var (s0, r0) = w.Axis.Of(v.A);
                    var (s1, r1) = w.Axis.Of(v.B);
                    return Math.Max(Math.Abs(r0), Math.Abs(r1)) < w.Axis.Thick / 2 + 1 && Math.Min(Math.Max(s0, s1), o.To) - Math.Max(Math.Min(s0, s1), o.From) > 0.8 * (o.To - o.From);
                });
                if (!rail) continue;
                w.Openings.Remove(o);
                if (end) w.To = o.From; else w.From = o.To;
            }
    }

    /// <summary>Пустой промежуток между двумя поперечными стенами — это ширина коридора, а не дверь: стена там разделяется.</summary>
    private List<Wall> Corridors(List<Wall> walls)
    {
        bool Passing(Wall w, double at) => walls.Any(v =>
        {
            if (v == w) return false;
            var (s0, r0) = w.Axis.Of(v.A);
            var (s1, r1) = w.Axis.Of(v.B);
            return Math.Max(r0, r1) > Px(0.4) && Math.Min(r0, r1) < -Px(0.4) && Math.Abs(s0 - s1) < 0.3 * v.Length && Math.Abs(s0 - r0 * (s1 - s0) / (r1 - r0) - at) < v.Axis.Thick / 2 + Px(0.15);
        });
        var result = new List<Wall>();
        foreach (var w in walls)
        {
            var left = w;
            foreach (var o in w.Openings.Where(o => o.Empty && Passing(w, o.From) && Passing(w, o.To)).OrderBy(o => o.From).ToList())
            {
                var right = new Wall(w.Axis, o.To, left.To) { TiedFrom = true, TiedTo = left.TiedTo, Guess = w.Guess };
                right.Openings.AddRange(left.Openings.Where(x => x.From >= o.To - 1));
                left.Openings.RemoveAll(x => x.From >= o.From - 1);
                (left.To, left.TiedTo) = (o.From, true);
                if (left.Length > Px(0.2)) result.Add(left);
                left = right;
            }
            if (left == w || left.Length > Px(0.2)) result.Add(left);
        }
        return result;
    }

    /// <summary>Рамка штампа и таблицы замкнуты, как комната, но стоят отдельно и проёмов в них нет.</summary>
    private List<Wall> Buildings(List<Wall> walls)
    {
        int[] up = [.. Enumerable.Range(0, walls.Count)];
        int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        for (int i = 0; i < walls.Count; i++)
            for (int j = i + 1; j < walls.Count; j++)
            {
                var (a, b) = (walls[i], walls[j]);
                double d = Math.Min(Math.Min(Shapes.DistanceTo(a.A, b.A, b.B), Shapes.DistanceTo(a.B, b.A, b.B)), Math.Min(Shapes.DistanceTo(b.A, a.A, a.B), Shapes.DistanceTo(b.B, a.A, a.B)));
                if (d < (a.Axis.Thick + b.Axis.Thick) / 2 + Px(0.3) || Shapes.Intersect(a.A, a.B, b.A, b.B) is not null) up[Root(j)] = Root(i);
            }
        var parts = walls.Select((w, i) => (w, Root: Root(i))).GroupBy(p => p.Root, p => p.w).Select(g => (Walls: g.ToList(), Doors: g.Sum(w => w.Openings.Count(o => o.Trust >= 0.5)), Length: g.Sum(w => w.Length))).ToList();
        if (parts.Count < 2) return walls;
        var most = parts.MaxBy(p => p.Doors * Px(2) + p.Length);
        // Отдельно стоящая перегородка или шахта внутри здания — тоже стена.
        var outside = Outside(most.Walls);
        bool Within(Wall w) => !outside(w.Axis.At((w.From + w.To) / 2, 0));
        return [.. parts.Where(p => p == most || most.Doors < 3 || p.Doors > 0 || p.Walls.Max(w => w.Axis.Thick) > Px(0.1) && (p.Length > 0.05 * most.Length || p.Walls.All(Within))).SelectMany(p => p.Walls)];
    }

    /// <summary>Снаружи здания — куда можно дойти от края листа, не проходя сквозь стены и проёмы.</summary>
    private Func<Point2, bool> Outside(List<Wall> walls) { var places = new Places(this, walls); return p => places.At(p) == 1; }

    /// <summary>Помещения между стенами: 0 — сама стена, 1 — снаружи здания, дальше — комнаты по порядку.</summary>
    private sealed class Places
    {
        private readonly double _step;
        private readonly int _w, _h;
        private readonly int[] _place;
        private readonly List<int> _cells = [0];

        public Places(WallFinder f, List<Wall> walls)
        {
            _step = f.Px(0.1);
            (_w, _h) = ((int)(f._w / _step) + 9, (int)(f._h / _step) + 9);
            _place = new int[_w * _h];
            Array.Fill(_place, -1);
            foreach (var v in walls)
                for (double s = v.From; s <= v.To; s += _step / 2)
                {
                    var (x, y) = Cell(v.Axis.At(s, 0));
                    // Запас в две клетки закрывает щели в углах.
                    for (int j = y - 2; j <= y + 2; j++) for (int i = x - 2; i <= x + 2; i++) if ((uint)i < (uint)_w && (uint)j < (uint)_h) _place[j * _w + i] = 0;
                }
            var queue = new Queue<int>();
            void Go(int x, int y, int name) { if ((uint)x < (uint)_w && (uint)y < (uint)_h && _place[y * _w + x] < 0) { _place[y * _w + x] = name; _cells[name]++; queue.Enqueue(y * _w + x); } }
            void Spread(int name) { while (queue.TryDequeue(out int i)) { int x = i % _w, y = i / _w; Go(x - 1, y, name); Go(x + 1, y, name); Go(x, y - 1, name); Go(x, y + 1, name); } }
            _cells.Add(0);
            for (int x = 0; x < _w; x++) { Go(x, 0, 1); Go(x, _h - 1, 1); }
            for (int y = 0; y < _h; y++) { Go(0, y, 1); Go(_w - 1, y, 1); }
            Spread(1);
            for (int i = 0; i < _place.Length; i++) if (_place[i] < 0) { _cells.Add(0); Go(i % _w, i / _w, _cells.Count - 1); Spread(_cells.Count - 1); }
        }

        private (int X, int Y) Cell(Point2 p) => ((int)(p.X / _step) + 4, (int)(p.Y / _step) + 4);
        public int At(Point2 p) => Cell(p) is var (x, y) && ((uint)x >= (uint)_w || (uint)y >= (uint)_h) ? 1 : _place[y * _w + x];
        /// <summary>Площадь помещения в квадратных метрах без полосы у стен.</summary>
        public double Area(int place) => _cells[place] * 0.01;
    }

    /// <summary>Балконы и лоджии: снаружи у них тонкое ограждение или остекление от стены до стены.</summary>
    private HashSet<int> Balconies(List<Wall> walls, Places places)
    {
        var found = new HashSet<int>();
        if (_single) return found;
        bool Corner(Wall w, double s) => walls.Any(v => v != w && Math.Abs(w.Axis.U.X * v.Axis.U.X + w.Axis.U.Y * v.Axis.U.Y) < 0.5 && Shapes.DistanceTo(w.Axis.At(s, 0), v.A, v.B) < v.Axis.Thick / 2 + Px(0.12));
        void Check(Wall w, double from, double to)
        {
            double side = w.Axis.Thick / 2 + Px(0.45);
            int a = places.At(w.Axis.At((from + to) / 2, side)), b = places.At(w.Axis.At((from + to) / 2, -side));
            // Глубокая комната с окном во всю стену балконом не считается.
            if (a != b && Math.Min(a, b) == 1 && places.Area(Math.Max(a, b)) < 2.3 * (to - from) * _cell) found.Add(Math.Max(a, b));
        }
        foreach (var w in walls)
        {
            if (w.Axis.Thick < Px(0.07) && w.Length > Px(1.2)) Check(w, w.From, w.To);
            foreach (var o in w.Openings) if (o.Kind == PlanObjectKind.Window && o.To - o.From > Px(1.2) && Corner(w, o.From) && Corner(w, o.To)) Check(w, o.From, o.To);
        }
        return found;
    }
}
