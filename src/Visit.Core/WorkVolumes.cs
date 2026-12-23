using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Объёмы работ из проекта, разбитые на части с одинаковыми условиями сложности.</summary>
public static class WorkVolumes
{
    private sealed class Part
    {
        public double Quantity;
        public readonly HashSet<Guid> Elements = [];
        public readonly HashSet<string> Skipped = [], Problems = [];
        public bool Conflict;
    }

    /// <summary>Строчная первая буква; сокращения вроде «ИБП» не меняются.</summary>
    private static string Lower(string t) => t.Length > 1 && char.IsUpper(t[1]) ? t : char.ToLower(t[0]) + t[1..];

    public static string BasisName(WorkBasis b) => b switch
    {
        WorkBasis.CableMeter => "м кабеля", WorkBasis.TrayMeter => "м нового лотка", WorkBasis.Install => "монтаж устройства", WorkBasis.Move => "перенос устройства", WorkBasis.Setup => "настройка устройства",
        WorkBasis.Dismantle => "демонтаж устройства", WorkBasis.WallPass => "проход стены", WorkBasis.SlabPass => "проход перекрытия", WorkBasis.Chase => "м скрытой прокладки", _ => "вручную",
    };

    /// <summary>Строки работ с базовой ставкой и произведением коэффициентов. Правки и скидки применяет смета.</summary>
    public static IEnumerable<EstimateRow> Calculate(ProjectState s, EstimateVariant v)
    {
        var parts = new Dictionary<(string System, WorkBasis Basis, WorkRate? Rate, string Name, string Conditions), Part>();
        var conditions = v.Conditions.ToDictionary(c => c.Id);
        var marks = s.Marks.Values.Where(m => conditions.ContainsKey(m.ConditionId)).ToLookup(m => m.ElementId, m => conditions[m.ConditionId]);
        var covered = v.Extras.Where(x => x.Covers is not null).Select(x => x.Covers!.Value).ToHashSet();
        var users = s.Lines.Values.SelectMany(l => l.Path.Select(p => (p.SegmentId, System: Systems.Of(s, l)))).ToLookup(p => p.SegmentId, p => p.System);
        string Owner(Guid segment) => users[segment].Distinct().ToList() switch { [] => Materials.Unassigned, [var one] => Systems.Name(one), _ => Materials.Shared };

        void Add(string system, WorkBasis basis, DeviceType? device, CableMedium? medium, double quantity, double? height, Guid element, Guid floor)
        {
            if (quantity < 1e-9) return;
            var fit = v.Rates.Where(r => r.Basis == basis && (r.Device is null || r.Device == device) && (r.Medium is null || r.Medium == medium)).ToList();
            // Точная расценка важнее общей.
            var best = fit.GroupBy(r => (r.Device is null ? 0 : 1) + (r.Medium is null ? 0 : 1)).OrderByDescending(g => g.Key).FirstOrDefault()?.ToList() ?? [];
            var rate = best.Count == 0 ? null : best[0];
            string name = rate?.Name ?? $"{char.ToUpper(BasisName(basis)[0])}{BasisName(basis)[1..]}";
            if (device is { } d && rate?.Device is null) name += $": {Lower(EquipmentEditor.TypeName(d))}";
            var problems = new List<string>();
            bool conflict = false;
            if (rate is null) problems.Add("нет расценки");
            if (best.Count > 1) { conflict = true; problems.Add($"подходят несколько расценок: {string.Join(", ", best.Select(r => $"«{r.Name}»"))}, оставьте одну"); }

            var rules = v.Conditions.Where(c => c.Bases.Contains(basis)).ToList();
            var chosen = new List<WorkCondition>();
            var skipped = new List<string>();
            foreach (var g in rules.GroupBy(c => c.Group))
            {
                // Отметка на объекте важнее отметки этажа, та — отметки проекта, ручная — условия по высоте.
                var picked = new[] { element, floor, s.Id }.Select(id => marks[id].Where(g.Contains).Distinct().ToList()).FirstOrDefault(l => l.Count > 0) ?? [];
                if (picked.Count > 1) { conflict = true; problems.Add($"взаимоисключающие условия «{g.Key}»: {string.Join(", ", picked.Select(c => c.Name))}, выберите одно"); continue; }
                var c = picked.FirstOrDefault() ?? (height is { } h ? g.Where(c => c.FromHeight <= h + 1e-9).MaxBy(c => c.FromHeight) : null);
                if (c is null) { if (g.Any(c => c.Ask && c.Factor != 1)) problems.Add($"не указано условие «{g.Key}»"); continue; }
                if (c.Factor == 1) continue;
                if (rate?.IncludedConditions.Contains(c.Id) == true) skipped.Add($"{c.Name} — учтено в ставке");
                else if (covered.Contains(c.Id)) skipped.Add($"{c.Name} — оплачено отдельной строкой");
                else chosen.Add(c);
            }
            string key = string.Join(',', chosen.OrderBy(c => c.Order).ThenBy(c => c.Id).Select(c => c.Id));
            // Часть без нужных данных показывается отдельно, чтобы было видно, что именно уточнить.
            if (problems.Count > 0) key += "!";
            if (!parts.TryGetValue((system, basis, rate, name, key), out var part)) parts[(system, basis, rate, name, key)] = part = new();
            part.Quantity += quantity;
            part.Elements.Add(element);
            part.Conflict |= conflict;
            part.Skipped.UnionWith(skipped);
            part.Problems.UnionWith(problems);
        }

        var heights = v.Conditions.Where(c => c.FromHeight is not null).Select(c => c.FromHeight!.Value).Distinct().Order().ToList();
        // Участок делится отметками высоты, чтобы надбавка касалась только своей части.
        IEnumerable<(double Length, double? Height)> Bands(RouteSegment x)
        {
            double length = Calculator.SegmentLength(s, x);
            if (Calculator.IsShaft(s, x)) return [(length, null)];
            double a = s.Position(x.NodeA).Z, b = s.Position(x.NodeB).Z, low = Math.Min(a, b), high = Math.Max(a, b);
            if (high - low < 1e-6) return [(length, low)];
            double[] cuts = [low, .. heights.Where(h => h > low && h < high), high];
            return cuts.Zip(cuts.Skip(1), (p, q) => (length * (q - p) / (high - low), (double?)p));
        }

        foreach (var l in s.Lines.Values)
            foreach (var p in l.Path)
                foreach (var (length, height) in Bands(s.Segments[p.SegmentId]))
                    Add(Systems.Name(Systems.Of(s, l)), WorkBasis.CableMeter, null, s.CableTypes[l.CableTypeId].Medium, length, height, p.SegmentId, s.Nodes[s.Segments[p.SegmentId].NodeA].FloorId);
        foreach (var x in s.Segments.Values)
        {
            var floor = s.Nodes[x.NodeA].FloorId;
            string system = Owner(x.Id);
            bool tray = x.Kind == SegmentKind.Tray;
            if (tray && !x.Existing) foreach (var (length, height) in Bands(x)) Add(system, WorkBasis.TrayMeter, null, null, length, height, x.Id, floor);
            if (!tray && !users[x.Id].Any() || tray && x.Existing) continue;
            if (!tray && new[] { x.Id, floor, s.Id }.Any(id => marks[id].Any(c => c.Hidden))) foreach (var (length, height) in Bands(x)) Add(system, WorkBasis.Chase, null, null, length, height, x.Id, floor);
            if (Calculator.IsShaft(s, x))
            {
                Floor a = s.Floors[floor], b = s.Floors[s.Nodes[x.NodeB].FloorId];
                if (a.BuildingId == b.BuildingId) Add(system, WorkBasis.SlabPass, null, null, s.Floors.Values.Count(f => f.BuildingId == a.BuildingId && f.Elevation > Math.Min(a.Elevation, b.Elevation) + 1e-9 && f.Elevation <= Math.Max(a.Elevation, b.Elevation) + 1e-9), null, x.Id, floor);
            }
            else
            {
                double z = Math.Min(s.Position(x.NodeA).Z, s.Position(x.NodeB).Z);
                foreach (var w in AutoRoute.CrossedWalls(s, floor, s.Position(x.NodeA).Xy, s.Position(x.NodeB).Xy, z)) Add(system, WorkBasis.WallPass, null, null, 1, z, w.Id, floor);
            }
        }
        foreach (var d in s.Devices.Values)
        {
            WorkBasis? basis = d.Info.Work switch { Work.Install => WorkBasis.Install, Work.Move => WorkBasis.Move, Work.Setup => WorkBasis.Setup, Work.Dismantle or Work.Replace => WorkBasis.Dismantle, _ => null };
            if (basis is { } b) Add(Systems.Name(d.System), b, d.Type, null, 1, d.Z, d.Id, d.FloorId);
        }

        foreach (var (k, part) in parts.OrderBy(p => p.Key.System, StringComparer.CurrentCulture).ThenBy(p => p.Key.Basis).ThenBy(p => p.Key.Rate?.Order).ThenBy(p => p.Key.Name, StringComparer.CurrentCulture).ThenBy(p => p.Key.Conditions.Length).ThenBy(p => p.Key.Conditions, StringComparer.Ordinal))
        {
            var used = k.Conditions.TrimEnd('!').Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => conditions[Guid.Parse(id)]).ToList();
            decimal quantity = Estimator.Q(part.Quantity);
            yield return new($"work|{k.System}|{k.Basis}|{k.Rate?.Id}|{k.Name}|{k.Conditions}", Section.Work, k.System, k.Name, k.Rate?.Unit ?? (k.Basis is WorkBasis.CableMeter or WorkBasis.TrayMeter or WorkBasis.Chase ? "м" : "шт"), quantity)
            {
                ProjectQuantity = quantity, Basis = k.Basis == WorkBasis.CableMeter ? "чистая длина кабелей, без запаса" : BasisName(k.Basis), BasePrice = k.Rate?.Rate, PriceSource = k.Rate?.Source ?? "",
                Factor = used.Aggregate(1m, (f, c) => f * c.Factor), Reasons = string.Join("; ", used.Select(c => $"{c.Name} × {c.Factor:0.###}").Concat(part.Skipped.Order())), Conditions = string.Join(", ", used.Select(c => c.Name.ToLowerInvariant())),
                LaborHours = (k.Rate?.LaborHours ?? 0) * quantity, Problem = part.Problems.Count > 0 ? string.Join("; ", part.Problems.Order()) : null, Conflict = part.Conflict, Elements = [.. part.Elements],
            };
        }
    }
}
