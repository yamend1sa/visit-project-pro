namespace Visit.Core;

/// <param name="Key">Постоянный ключ строки для ручной поправки.</param>
/// <param name="System">Система либо «Общие», если физический элемент используют несколько систем.</param>
/// <param name="Basis">Исходное количество и норма, как их проверить вручную.</param>
public sealed record MaterialRow(string Key, string System, string Name, string Unit, string Basis, double Calculated, double Adjustment, bool NeedsReview, string Note)
{
    public double Total => Math.Max(0, Calculated + Adjustment);
}

/// <summary>Ведомость материалов. Физический элемент считается один раз, кабель — по каждому проходу.</summary>
public static class Materials
{
    public const string Shared = "Общие", Unassigned = "Без кабелей";

    /// <summary>Креплений на прямом участке: шаг не превышается, оба конца закреплены.</summary>
    public static int Supports(double length, double step) => length < 1e-9 ? 0 : (int)Math.Ceiling(length / step - 1e-9) + 1;

    public static IReadOnlyList<MaterialRow> Calculate(ProjectState s, ProjectResult result)
    {
        var rows = new List<(string Key, string System, string Name, string Unit, string Basis, double Quantity, int Order)>();
        var systems = s.Lines.Values.SelectMany(l => l.Path.Select(p => (p.SegmentId, System: Systems.Of(s, l)))).ToLookup(p => p.SegmentId, p => p.System);
        string Owner(IEnumerable<SystemKind> kinds) => kinds.Distinct().ToList() switch { [] => Unassigned, [var one] => Systems.Name(one), _ => Shared };

        foreach (var g in result.Lines.GroupBy(l => (System: Systems.Name(Systems.Of(s, l.Line)), l.Line.CableTypeId)))
            rows.Add(($"cable|{g.Key.System}|{g.Key.CableTypeId}", g.Key.System, $"Кабель {s.CableTypes[g.Key.CableTypeId].Name}", "м",
                $"чистая {g.Sum(l => l.Net):0.##} м + запас {g.Sum(l => l.Total - l.Net):0.##} м", g.Sum(l => l.Total), 0));

        // Прямые участки лотка одного типа между углами и ответвлениями образуют один пролёт для креплений.
        var trays = s.Segments.Values.Where(x => x.Kind == SegmentKind.Tray && !x.Existing).ToList();
        var counts = new Dictionary<(string System, NormBasis Basis), double>();
        void Count(string system, NormBasis basis, double n) => counts[(system, basis)] = counts.GetValueOrDefault((system, basis)) + n;
        var noType = 0.0;
        var runs = Runs(s, trays, out var fittings);
        var lengths = new Dictionary<(string System, Guid Type), double>();
        foreach (var run in runs)
        {
            string owner = Owner(run.SelectMany(x => systems[x.Id]));
            foreach (var x in run)
            {
                double l = Calculator.SegmentLength(s, x);
                string own = Owner(systems[x.Id]);
                Count(own, NormBasis.TrayMeter, l);
                if (x.TrayTypeId is { } id && s.TrayTypes.ContainsKey(id)) lengths[(own, id)] = lengths.GetValueOrDefault((own, id)) + l;
                else { noType += l; lengths[(own, Guid.Empty)] = lengths.GetValueOrDefault((own, Guid.Empty)) + l; }
            }
            if (run[0].TrayTypeId is not { } t || !s.TrayTypes.TryGetValue(t, out var type)) continue;
            double total = run.Sum(x => Calculator.SegmentLength(s, x));
            Count(owner, NormBasis.Support, Supports(total, type.SupportStep));
            Count(owner, NormBasis.Joint, Math.Max(0, Math.Ceiling(total / type.PieceLength - 1e-9) - 1));
        }
        foreach (var (kind, near) in fittings) Count(Owner(near.SelectMany(x => systems[x.Id])), kind, 1);
        foreach (var ((system, id), l) in lengths)
            rows.Add(($"tray|{system}|{id}", system, id == Guid.Empty ? "Лоток, тип не задан" : s.TrayTypes[id].Name, "м", "по физическим участкам", l, 1));

        foreach (var l in result.Lines)
        {
            string system = Systems.Name(Systems.Of(s, l.Line));
            Count(system, NormBasis.CableMeter, l.Net);
            Count(system, NormBasis.Line, 1);
            if (s.CableTypes[l.Line.CableTypeId].Twisted) Count(system, NormBasis.TwistedEnd, 2);
        }
        foreach (var n in s.Norms.Values.Where(n => n.Rate > 0))
        {
            var found = n.Basis == NormBasis.Device
                ? s.Devices.Values.Where(d => n.Device is null || d.Type == n.Device).GroupBy(d => Systems.Name(d.System)).Select(g => (System: g.Key, Quantity: (double)g.Count()))
                : counts.Where(c => c.Key.Basis == n.Basis).Select(c => (c.Key.System, Quantity: c.Value));
            foreach (var (system, quantity) in found.Where(f => f.Quantity > 0))
                rows.Add(($"norm|{system}|{n.Id}", system, n.Name, n.Unit, $"{MaterialNorm.BasisName(n.Basis)}: {quantity:0.##} × {n.Rate:0.###}", Math.Ceiling(quantity * n.Rate - 1e-9), 1 + n.Order));
        }

        foreach (var g in s.Links.Values.Where(k => k.Kind == LinkKind.Patch).GroupBy(k => Rack.CordLength(s, k)).OrderBy(g => g.Key ?? 0))
            rows.Add(($"cord|{g.Key:0.###}", Shared, g.Key is { } m ? $"Патч-корд {m:0.##} м" : "Патч-корд, длина не определена", "шт", $"соединений портов: {g.Count()}", g.Count(), 2));

        var fixes = s.Adjustments.Values.ToDictionary(a => a.Key);
        var result2 = rows.OrderBy(r => r.System == Unassigned).ThenBy(r => r.System == Shared).ThenBy(r => r.System, StringComparer.CurrentCulture).ThenBy(r => r.Order).ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .Select(r => fixes.Remove(r.Key, out var a)
                ? new MaterialRow(r.Key, r.System, r.Name, r.Unit, r.Basis, r.Quantity, a.Delta, Math.Abs(a.Basis - r.Quantity) > 1e-6, a.Note)
                : new MaterialRow(r.Key, r.System, r.Name, r.Unit, r.Basis, r.Quantity, 0, false, "")).ToList();
        // Поправка к исчезнувшей строке не теряется молча.
        result2.AddRange(fixes.Values.Select(a => new MaterialRow(a.Key, "Проверить", "Поправка к удалённой позиции", "", "основание исчезло", 0, a.Delta, true, a.Note)));
        return result2;
    }

    /// <summary>Делит лотки на прямые пролёты и находит углы и тройники.</summary>
    private static List<List<RouteSegment>> Runs(ProjectState s, List<RouteSegment> trays, out List<(NormBasis Kind, List<RouteSegment> Near)> fittings)
    {
        fittings = [];
        var parent = trays.ToDictionary(x => x.Id, x => x.Id);
        Guid Root(Guid id) { while (parent[id] != id) id = parent[id] = parent[parent[id]]; return id; }
        foreach (var node in trays.SelectMany(x => new[] { (x.NodeA, x), (x.NodeB, x) }).GroupBy(p => p.Item1, p => p.x))
        {
            var near = node.ToList();
            if (near.Count > 2) { fittings.Add((NormBasis.Tee, near)); Merge(near); continue; }
            if (near.Count != 2) continue;
            if (Straight(node.Key, near[0], near[1])) { if (near[0].TrayTypeId == near[1].TrayTypeId) parent[Root(near[0].Id)] = Root(near[1].Id); }
            else fittings.Add((NormBasis.Elbow, near));

            // Через тройник прямая часть лотка продолжается.
            void Merge(List<RouteSegment> all)
            {
                for (int i = 0; i < all.Count; i++)
                    for (int j = i + 1; j < all.Count; j++)
                        if (all[i].TrayTypeId == all[j].TrayTypeId && Straight(node.Key, all[i], all[j])) { parent[Root(all[i].Id)] = Root(all[j].Id); return; }
            }
        }
        return [.. trays.GroupBy(x => Root(x.Id)).Select(g => g.ToList())];

        bool Straight(Guid at, RouteSegment a, RouteSegment b)
        {
            var (u, v) = (Direction(at, a), Direction(at, b));
            return u.X * v.X + u.Y * v.Y + u.Z * v.Z < -0.9999;
        }
        (double X, double Y, double Z) Direction(Guid at, RouteSegment x)
        {
            var (p, z) = s.Position(at);
            var (q, w) = s.Position(x.NodeA == at ? x.NodeB : x.NodeA);
            double dx = q.X - p.X, dy = q.Y - p.Y, dz = w - z, len = Math.Max(Math.Sqrt(dx * dx + dy * dy + dz * dz), 1e-9);
            return (dx / len, dy / len, dz / len);
        }
    }
}
