namespace Visit.Core;

/// <summary>Оборудование шкафа. Передний и задний виды строятся по одному списку.</summary>
/// <param name="From">Нижний юнит; null — не размещено.</param>
/// <param name="Units">Высота; null — неизвестна.</param>
public sealed record RackItem(Device Device, EquipmentModel? Model, int? From, int? Units, bool Rear)
{
    public int? To => From + Units - 1;
    public bool Covers(int u) => From is { } a && To is { } b && u >= a && u <= b;
}

/// <summary>Сумма с перечнем устройств, у которых значение неизвестно.</summary>
public sealed record RackSum(double Known, double? Limit, IReadOnlyList<Device> Missing)
{
    public bool Exceeded => Limit is { } l && Known > l + 1e-9;
    public bool Complete => Missing.Count == 0 && Limit is not null;
}

public sealed record RackReport(
    Device Cabinet, int? Height, IReadOnlyList<RackItem> Items, int Used, int Waiting, int? Free,
    IReadOnlyList<(RackItem A, RackItem B, int U)> Overlaps, IReadOnlyList<RackItem> Outside, IReadOnlyList<(RackItem Item, double Depth)> TooDeep,
    IReadOnlyList<Device> NoHeight, IReadOnlyList<Device> NoDepth, RackSum Mass, RackSum Power, RackSum Heat, double? DepthMm, int? ReserveU)
{
    /// <summary>Сколько юнитов не хватает неразмещённому оборудованию.</summary>
    public int Lack => Free is { } f ? Math.Max(0, Waiting - f) : 0;
    /// <summary>Свободное место после размещения всего оборудования.</summary>
    public int? Left => Free - Waiting;
}

public static class Rack
{
    public const double UnitMm = 44.45;
    /// <summary>Ширина монтажного места, мм (19 дюймов).</summary>
    public const double FaceMm = 482.6;
    /// <summary>Больше портов на панели не рисуется: они есть в таблице коммутации.</summary>
    public const int MaxDrawnPorts = 60;

    /// <summary>Место порта на панели: до 12 портов — один ряд, больше — два, нечётные сверху. Одинаково на экране, чертеже и в объёме.</summary>
    public static (int Column, int Row, int Columns, int Rows) PortCell(int index, int count)
    {
        int rows = count > 12 ? 2 : 1;
        return (index / rows, index % rows, (count + rows - 1) / rows, rows);
    }

    /// <summary>Высота шкафа для показа, U: по модели, иначе по верхнему устройству.</summary>
    public static int ShownUnits(ProjectState s, Device cabinet) => Math.Clamp((int?)s.ModelOf(cabinet)?[Param.Units] ?? Items(s, cabinet.Id).Max(x => (int?)x.To) ?? 12, 1, 60);

    public static bool Fits(DeviceType t) => t is DeviceType.Switch or DeviceType.Recorder or DeviceType.Server or DeviceType.Ups or DeviceType.PatchPanel or DeviceType.Organizer
        or DeviceType.OpticalCross or DeviceType.Pdu or DeviceType.Fan or DeviceType.Shelf;

    public static IReadOnlyList<RackItem> Items(ProjectState s, Guid cabinet) =>
        [.. s.Devices.Values.Where(d => d.CabinetId == cabinet && Fits(d.Type) && d.IsActive()).OrderByDescending(d => d.Info.RackU ?? -1).ThenBy(d => d.Type).ThenBy(d => d.Number)
            .Select(d => { var m = s.ModelOf(d); return new RackItem(d, m, d.Info.RackU, (int?)m?[Param.HeightU], d.Info.RackRear); })];

    /// <summary>Мешают ли друг другу устройства на одних юнитах: с разных сторон они могут стоять, если хватает глубины.</summary>
    private static bool Clash(RackItem a, RackItem b, double? depth) =>
        a.Rear == b.Rear || a.Model?[Param.DepthMm] is not { } p || b.Model?[Param.DepthMm] is not { } q || depth is not { } d || p + q > d + 1e-9;

    public static RackReport Report(ProjectState s, Device cabinet)
    {
        var m = s.ModelOf(cabinet);
        var items = Items(s, cabinet.Id);
        int? height = (int?)m?[Param.Units];
        double? depth = m?[Param.DepthMm];
        var overlaps = new List<(RackItem, RackItem, int)>();
        for (int i = 0; i < items.Count; i++)
            for (int j = i + 1; j < items.Count; j++)
                if (items[i].From is { } a && items[j].From is { } b && items[i].Units > 0 && items[j].Units > 0 && Math.Max(a, b) is var u && items[i].Covers(u) && items[j].Covers(u) && Clash(items[i], items[j], depth))
                    overlaps.Add((items[i], items[j], u));
        int used = Enumerable.Range(1, height ?? items.Max(x => (int?)x.To) ?? 0).Count(u => items.Any(x => x.Covers(u)));
        int waiting = items.Where(x => x.From is null).Sum(x => x.Units ?? 0);
        RackSum Sum(Param p, double? limit) => new(items.Sum(x => x.Model?[p] ?? 0), limit, [.. items.Where(x => x.Model?[p] is null).Select(x => x.Device)]);
        double cooling = items.Where(x => x.Device.Type == DeviceType.Fan).Sum(x => x.Model?[Param.CoolingW] ?? 0);
        return new(cabinet, height, items, used, waiting, height - used, overlaps,
            [.. items.Where(x => x.From is { } f && (f < 1 || height is { } h && x.To > h))],
            [.. items.Where(x => depth is { } d && x.Model?[Param.DepthMm] is { } own && own > d + 1e-9).Select(x => (x, x.Model![Param.DepthMm]!.Value))],
            [.. items.Where(x => x.Units is null).Select(x => x.Device)], [.. items.Where(x => x.Model?[Param.DepthMm] is null).Select(x => x.Device)],
            Sum(Param.MassKg, m?[Param.MaxLoadKg]), Sum(Param.MainsW, m?[Param.SupplyW]), Sum(Param.HeatW, m?[Param.CoolingW] is { } c ? c + cooling : cooling > 0 ? cooling : null), depth,
            height is { } hh && s.Get(RuleKey.RackReserve) is { } r ? (int)Math.Ceiling(hh * r / 100 - 1e-9) : null);
    }

    // Сверху вниз: вентиляторы, кроссы и панели, активное оборудование, тяжёлое — внизу.
    private static int Order(DeviceType t) => t switch
    {
        DeviceType.Fan => 0, DeviceType.OpticalCross => 1, DeviceType.PatchPanel => 2, DeviceType.Organizer => 3, DeviceType.Switch => 4, DeviceType.Recorder => 5,
        DeviceType.Server => 6, DeviceType.Shelf => 7, DeviceType.Pdu => 8, _ => 9,
    };

    /// <summary>Предлагает места неразмещённому оборудованию. Занятые вручную места не меняются.</summary>
    /// <param name="all">Разложить всё заново.</param>
    public static ProjectState Arrange(ProjectState s, Guid cabinet, bool all)
    {
        if ((int?)s.ModelOf(s.Devices[cabinet])?[Param.Units] is not { } height) throw new DomainException("Сначала выберите модель шкафа с известной высотой.");
        if (all) s = s with { Devices = s.Devices.SetItems(Items(s, cabinet).Select(x => KeyValuePair.Create(x.Device.Id, x.Device with { Info = x.Device.Info with { RackU = null } }))) };
        double? depth = s.ModelOf(s.Devices[cabinet])?[Param.DepthMm];
        var items = Items(s, cabinet);
        var placed = items.Where(x => x.From is not null).ToList();
        foreach (var x in items.Where(x => x.From is null && x.Units > 0).OrderBy(x => x.Device.Type == DeviceType.Ups).ThenBy(x => Order(x.Device.Type)).ThenBy(x => x.Device.Number))
        {
            int n = x.Units!.Value;
            var starts = Enumerable.Range(1, Math.Max(0, height - n + 1));
            // ИБП ставится снизу, остальное — сверху.
            foreach (int from in x.Device.Type == DeviceType.Ups ? starts : starts.Reverse())
            {
                var at = x with { From = from };
                if (placed.Any(p => Enumerable.Range(from, n).Any(p.Covers) && Clash(p, at, depth))) continue;
                placed.Add(at);
                s = s with { Devices = s.Devices.SetItem(x.Device.Id, s.Devices[x.Device.Id] with { Info = s.Devices[x.Device.Id].Info with { RackU = from } }) };
                break;
            }
        }
        return s;
    }

    /// <summary>Шкафы каталога, в которые помещается оборудование вместе с резервом.</summary>
    public static IReadOnlyList<(EquipmentModel Model, string? Problem, IReadOnlyList<string> Missing)> Suggest(ProjectState s, Device cabinet, IEnumerable<EquipmentModel> models)
    {
        var r = Report(s, cabinet);
        int need = r.Items.Sum(x => x.Units ?? 0);
        double depth = r.Items.Max(x => x.Model?[Param.DepthMm]) ?? 0;
        return [.. models.Where(m => m.Type == DeviceType.Cabinet).Select(m =>
        {
            string[] missing = [.. new[] { Param.Units, Param.DepthMm, Param.MaxLoadKg }.Where(p => m[p] is null).Select(p => Params.Name(p).ToLowerInvariant())];
            int with = need + (int)Math.Ceiling((m[Param.Units] ?? 0) * (s.Get(RuleKey.RackReserve) ?? 0) / 100 - 1e-9);
            string? problem = m[Param.Units] < with ? $"нужно {with}U" : m[Param.DepthMm] < depth ? $"нужна глубина {depth:0} мм" : m[Param.MaxLoadKg] < r.Mass.Known ? $"масса {r.Mass.Known:0.#} кг" : null;
            return (m, problem, (IReadOnlyList<string>)missing);
        }).OrderBy(x => x.problem is not null).ThenBy(x => x.m[Param.Units] ?? 999)];
    }

    private static readonly double[] CordSizes = [0.25, 0.5, 1, 1.5, 2, 3, 5, 10, 15, 20];

    /// <summary>Длина патч-корда: по высоте между портами с запасом, до ближайшего размера; null — места в шкафу не заданы.</summary>
    public static double? CordLength(ProjectState s, Link k)
    {
        if (k.Length is { } own) return own;
        if (!s.Devices.TryGetValue(k.A.DeviceId, out var a) || !s.Devices.TryGetValue(k.B.DeviceId, out var b)) return null;
        if (a.CabinetId is null || a.CabinetId != b.CabinetId || a.Info.RackU is not { } u || b.Info.RackU is not { } v || s.Get(RuleKey.PatchSlack) is not { } slack) return null;
        double need = Math.Abs(u - v) * UnitMm / 1000 + slack;
        return CordSizes.Cast<double?>().FirstOrDefault(x => x >= need - 1e-9);
    }
}
