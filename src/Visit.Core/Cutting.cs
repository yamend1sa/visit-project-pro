namespace Visit.Core;

public sealed record CutLine(string Name, double Length)
{
    public Guid LineId { get; init; }
}

/// <param name="Limit">Сколько таких источников доступно; null — без ограничения.</param>
public sealed record CutStock(string Name, double Length, bool IsNew, double Price, int? Limit)
{
    public bool Customer { get; init; }
}

/// <param name="Remainder">Остаток после отрезания всех назначенных линий, м.</param>
public sealed record CutSource(string Name, double Length, bool IsNew, IReadOnlyList<CutLine> Lines, double Remainder, double Price)
{
    public bool Customer { get; init; }
    public double RemainderCost => Length > 0 ? Price * Remainder / Length : 0;
}

/// <param name="Proven">Минимум доказан полным перебором; иначе это лучший найденный раскрой.</param>
public sealed record CutPlan(IReadOnlyList<CutSource> Sources, IReadOnlyList<(CutLine Line, string Reason)> Unplaced, bool Proven)
{
    public double Bought => Sources.Where(x => x.IsNew).Sum(x => x.Length);
    public double Used => Sources.Sum(x => x.Lines.Sum(l => l.Length));
    public double Remainder => Sources.Sum(x => x.Remainder);
}

/// <summary>
/// Раскрой без соединений: каждая линия отрезается целиком. Критерий Р05 (предложение ТЗ, ещё не согласовано):
/// минимум новой длины, затем стоимости, затем числа бухт.
/// </summary>
public static class Cutting
{
    /// <summary>Р02: шаг резки, м. Линия округляется вверх, источник — вниз.</summary>
    public const double Step = 0.01;
    private const int SearchLimit = 400_000;

    private static long Up(double v) => (long)Math.Ceiling(v / Step - 1e-7);
    private static long Down(double v) => (long)Math.Floor(v / Step + 1e-7);

    private readonly record struct Score(int Missing, long Bought, double Cost, int Count) : IComparable<Score>
    {
        public int CompareTo(Score o)
        {
            int c = Missing.CompareTo(o.Missing);
            if (c == 0) c = Bought.CompareTo(o.Bought);
            if (c == 0) c = Math.Abs(Cost - o.Cost) < 1e-6 ? 0 : Cost.CompareTo(o.Cost);
            return c == 0 ? Count.CompareTo(o.Count) : c;
        }
    }

    public static CutPlan Plan(IReadOnlyList<CutLine> lines, IReadOnlyList<CutStock> stock)
    {
        // Имеющиеся отрезки дешевле новых бухт; среди равных — короче.
        var kinds = stock.Where(k => Down(k.Length) > 0).OrderBy(k => k.IsNew).ThenBy(k => k.Length).ToArray();
        long[] size = [.. kinds.Select(k => Down(k.Length))];
        var unplaced = new List<(CutLine, string)>();
        var work = new List<(CutLine Line, long Need)>();
        foreach (var l in lines.OrderByDescending(l => l.Length).ThenBy(l => l.Name, StringComparer.Ordinal))
        {
            long need = Up(l.Length);
            if (need <= 0) continue;
            if (kinds.Length == 0) unplaced.Add((l, "Нет ни бухт, ни отрезков для этого кабеля."));
            else if (need > size.Max()) unplaced.Add((l, $"Нужно {need * Step:0.00} м, самый длинный источник {size.Max() * Step:0.00} м. Соединять отрезки нельзя."));
            else work.Add((l, need));
        }

        var used = new int[kinds.Length];
        var open = new List<(int Kind, long Free, List<int> Lines)>();
        List<(int Kind, long Free, List<int> Lines)> bestPlan = [];
        List<int> bestMissing = [];
        var best = new Score(int.MaxValue, 0, 0, 0);
        long[] rest = new long[work.Count + 1];
        for (int i = work.Count - 1; i >= 0; i--) rest[i] = rest[i + 1] + work[i].Need;
        int steps = 0;
        var missing = new List<int>();
        // Перебор начинается с лучшего из простых решений: по одному на каждый размер новой бухты.
        for (int k = 0; k < kinds.Length; k++) Greedy(k);
        if (kinds.Length == 0) best = new(0, 0, 0, 0);
        // Глубина перебора равна числу линий: на тысячах линий стек окна (1 МБ) переполнялся и программа закрывалась.
        if (work.Count < 200) Try(0, new(0, 0, 0, 0));
        else
        {
            var deep = new Thread(() => Try(0, new(0, 0, 0, 0)), 1024 * 1024 + work.Count * 4096) { IsBackground = true };
            deep.Start();
            deep.Join();
        }

        var sources = bestPlan.Select(o => new CutSource(kinds[o.Kind].Name, size[o.Kind] * Step, kinds[o.Kind].IsNew,
            [.. o.Lines.Select(i => work[i].Line with { Length = Math.Round(work[i].Need * Step, 2) })], Math.Round(o.Free * Step, 2), kinds[o.Kind].Price) { Customer = kinds[o.Kind].Customer }).ToList();
        unplaced.AddRange(bestMissing.Select(i => (work[i].Line, $"Нужно {work[i].Need * Step:0.00} м, доступные бухты и отрезки уже заняты.")));
        return new(sources, unplaced, steps <= SearchLimit);

        // Первое решение: каждая линия в самый тесный открытый источник. Оно же ограничивает перебор.
        void Greedy(int preferred)
        {
            var score = new Score(0, 0, 0, 0);
            for (int i = 0; i < work.Count; i++)
            {
                int fit = -1;
                for (int k = 0; k < open.Count; k++) if (open[k].Free >= work[i].Need && (fit < 0 || open[k].Free < open[fit].Free)) fit = k;
                if (fit < 0)
                {
                    bool Fits(int k) => size[k] >= work[i].Need && (kinds[k].Limit is not { } lim || used[k] < lim);
                    int kind = Array.FindIndex(kinds, k => !k.IsNew && Fits(Array.IndexOf(kinds, k)));
                    if (kind < 0) kind = Fits(preferred) ? preferred : Enumerable.Range(0, kinds.Length).FirstOrDefault(Fits, -1);
                    if (kind < 0) { missing.Add(i); score = score with { Missing = score.Missing + 1 }; continue; }
                    used[kind]++;
                    open.Add((kind, size[kind], []));
                    fit = open.Count - 1;
                    if (kinds[kind].IsNew) score = new(score.Missing, score.Bought + size[kind], score.Cost + kinds[kind].Price, score.Count + 1);
                }
                open[fit] = (open[fit].Kind, open[fit].Free - work[i].Need, [.. open[fit].Lines, i]);
            }
            if (score.CompareTo(best) < 0) Keep(score);
            open.Clear(); missing.Clear(); Array.Clear(used);
        }

        void Keep(Score score) { best = score; bestPlan = [.. open.Select(o => (o.Kind, o.Free, o.Lines.ToList()))]; bestMissing = [.. missing]; }

        void Try(int i, Score score)
        {
            if (++steps > SearchLimit) return;
            if (i == work.Count) { if (score.CompareTo(best) < 0) Keep(score); return; }
            // Нижняя граница: непокрытый остаток линий придётся купить или взять из отрезков.
            long offcuts = 0;
            for (int k = 0; k < kinds.Length; k++) if (!kinds[k].IsNew) offcuts += kinds[k].Limit is { } lim ? (lim - used[k]) * size[k] : rest[i];
            long bound = score.Bought + Math.Max(0, rest[i] - open.Sum(o => o.Free) - offcuts);
            if (score.Missing > best.Missing || score.Missing == best.Missing && bound > best.Bought) return;
            if (score.Missing == best.Missing && bound == best.Bought && score.Bought == best.Bought && score.CompareTo(best) >= 0) return;

            long need = work[i].Need;
            var tried = new HashSet<(int, long)>();
            for (int k = 0; k < open.Count; k++)
            {
                var o = open[k];
                if (o.Free < need || !tried.Add((o.Kind, o.Free))) continue;
                o.Lines.Add(i);
                open[k] = (o.Kind, o.Free - need, o.Lines);
                Try(i + 1, score);
                o.Lines.RemoveAt(o.Lines.Count - 1);
                open[k] = o;
            }
            for (int k = 0; k < kinds.Length; k++)
            {
                if (size[k] < need || kinds[k].Limit is { } lim && used[k] >= lim) continue;
                used[k]++;
                open.Add((k, size[k] - need, [i]));
                Try(i + 1, kinds[k].IsNew ? new(score.Missing, score.Bought + size[k], score.Cost + kinds[k].Price, score.Count + 1) : score);
                open.RemoveAt(open.Count - 1);
                used[k]--;
            }
            missing.Add(i);
            Try(i + 1, score with { Missing = score.Missing + 1 });
            missing.RemoveAt(missing.Count - 1);
        }
    }

    /// <summary>Раскрой проекта по типам кабеля. Без введённых отрезков закупается весь объём.</summary>
    public static IReadOnlyList<(CableType Cable, CutPlan Plan)> Plan(ProjectState s, ProjectResult result) =>
        [.. result.Lines.GroupBy(l => l.Line.CableTypeId).Select(g => (s.CableTypes[g.Key], g)).OrderBy(p => p.Item1.Order).Select(p => (p.Item1,
            Plan([.. p.g.Select(l => new CutLine(l.Line.Name, l.Total) { LineId = l.Line.Id })],
                [.. s.Stock.Values.Where(k => k.CableTypeId is null || k.CableTypeId == p.Item1.Id).OrderBy(k => k.Length).ThenBy(k => k.Id).Select(k => new CutStock(
                    k.IsNew ? $"Бухта {k.Length:0.##} м" : $"Отрезок {k.Length:0.##} м{(k.Note.Length > 0 ? $" ({k.Note})" : "")}",
                    k.Length, k.IsNew, k.IsNew ? k.Length * (p.Item1.Price ?? 0) : 0, k.IsNew ? k.Quantity : k.Quantity ?? 1) { Customer = k.Customer })])))];
}
