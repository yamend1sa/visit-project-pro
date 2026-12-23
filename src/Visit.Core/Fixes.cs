namespace Visit.Core;

/// <summary>Предлагаемое исправление. Проект меняется только после подтверждения инженера.</summary>
/// <param name="Effect">Что изменится в проекте.</param>
/// <param name="Model">Модель из каталога, которая попадёт в проект; null — новая модель не нужна.</param>
public sealed record Fix(string Title, string Effect, EquipmentModel? Model, Func<ProjectState, ProjectState> Apply);

public static class Fixes
{
    private const int Shown = 6;

    public static IReadOnlyList<Fix> For(ProjectState s, Issue issue, IReadOnlyCollection<EquipmentModel> catalog)
    {
        if (issue.Target == IssueTarget.Estimate) return EstimateCheck.Fixes(s, issue);
        // Снимки проекта важнее карточек каталога с тем же идентификатором.
        var models = s.Models.Values.Concat(catalog.Where(m => !s.Models.ContainsKey(m.Id))).ToList();
        if (issue.Target != IssueTarget.Device || !s.Devices.TryGetValue(issue.Id, out var d)) return [];
        return issue.Code switch
        {
            IssueCode.PoeBudget or IssueCode.PortPower => Switches(s, d, models, 0),
            IssueCode.PortDeficit => Ports(s, d, models),
            IssueCode.DuplicateIp => [new("Назначить свободный адрес", $"Адрес {d.Info.Ip} заменяется первым свободным в сети «{NetworkMap.NetworkOf(s, d)?.Name}».", null,
                x => NetworkMap.PlanAddresses(Change(x, d.Id, i => i with { Ip = null }), NetworkMap.NetworkOf(x, d)!.Id))],
            IssueCode.ArchiveShort => Storage(s, d, models),
            IssueCode.UpsShort => Power(s, d, models),
            IssueCode.RackShort => Cabinets(s, d, models),
            _ => [],
        };
    }

    private static ProjectState Change(ProjectState s, Guid id, Func<DeviceInfo, DeviceInfo> f) => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = f(s.Devices[id].Info) }) };
    private static string Price(EquipmentModel m, int count = 1) => m[Param.PurchasePrice] is { } p ? $" Закупка {p * count:#,0.##} ₸." : " Цена не задана.";

    /// <summary>Установленное на объекте устройство заменяется новым, проектируемое получает другую модель.</summary>
    private static (string Note, Func<ProjectState, ProjectState> Apply) Swap(Device d, EquipmentModel m) => d.Info.Supply == Supply.Purchase
        ? ("", x => EquipmentEditor.SetModel(x, d.Id, m))
        : ($" Прежнее устройство «{d.Name}» останется в проекте с работой «Замена».", x => EquipmentEditor.Replace(x, d.Id, m).State);

    /// <summary>Коммутаторы, которых хватает по портам, пределу порта и общему бюджету.</summary>
    private static List<Fix> Switches(ProjectState s, Device d, List<EquipmentModel> models, int extraPorts)
    {
        var net = new NetworkMap(s);
        var budget = net.Budget(d);
        var rows = net.Table(d);
        var busy = rows.Where(r => r.State != PortState.Free).ToList();
        double top = busy.Max(r => r.DemandW) ?? 0, need = budget?.Need ?? 0;
        int last = busy.Where(r => r.Port.Kind == PortKind.Rj45).Select(r => r.Port.Ref.Number).DefaultIfEmpty().Max(), poe = busy.Where(r => r.DemandW > 0).Select(r => r.Port.Ref.Number).DefaultIfEmpty().Max();
        int sfp = busy.Count(r => r.Port.Kind == PortKind.Sfp), used = busy.Count(r => r.Port.Kind == PortKind.Rj45);
        var old = s.ModelOf(d);
        bool Fits(EquipmentModel m) => m.Type == d.Type && m.Id != old?.Id && m[Param.Ports] >= Math.Max(last, used + extraPorts) && (poe == 0 || (m[Param.PoePorts] ?? m[Param.Ports]) >= Math.Max(poe, extraPorts > 0 ? used + extraPorts : 0))
            && (need == 0 || m[Param.PoeBudgetW] >= need - 1e-9) && (top == 0 || m[Param.PoePerPortW] >= top - 1e-9)
            // Порты SFP нумеруются после RJ-45, поэтому их число должно совпасть, если оптика уже подключена.
            && (sfp == 0 || m[Param.SfpPorts] >= sfp && m[Param.Ports] == old?[Param.Ports]) && (d.Type != DeviceType.Recorder || !(m[Param.Channels] < old?[Param.Channels]));
        return [.. models.Where(Fits).OrderBy(m => m[Param.PurchasePrice] ?? double.MaxValue).ThenBy(m => m[Param.PoeBudgetW]).ThenBy(m => m[Param.Ports]).Take(Shown).Select(m =>
        {
            var (note, apply) = Swap(d, m);
            string power = budget is null ? "" : $"Бюджет PoE {budget.Budget:0.##} → {m[Param.PoeBudgetW]:0.##} Вт при нагрузке {need:0.##} Вт, останется {m[Param.PoeBudgetW] - need:0.##} Вт. ";
            return new Fix($"Заменить «{d.Name}» на {m.Title}", $"{power}Порты RJ-45: {old?[Param.Ports]:0} → {m[Param.Ports]:0}, занято {used}. Назначения портов сохраняются.{Price(m)}{note}", m,
                extraPorts > 0 ? x => NetworkEditor.AssignAll(apply(x)).State : apply);
        })];
    }

    private static List<Fix> Ports(ProjectState s, Device place, List<EquipmentModel> models)
    {
        var (_, b) = NetworkMap.Assign(s, place.Id);
        var list = new List<Fix>();
        if (b.Assigned > 0) list.Add(new($"Назначить свободные порты: {b.Assigned}", $"Линии получат порты по порядку{(b.Deficit > 0 ? $", без порта останется {b.Deficit}" : "")}. Заданные вручную порты не меняются.", null, x => NetworkMap.Assign(x, place.Id).State));
        if (b.Deficit == 0) return list;
        var inside = s.Devices.Values.Where(d => d.IsActive() && d.Type == DeviceType.Switch && (d.CabinetId == place.Id || d.Id == place.Id)).OrderBy(d => d.Number).ToList();
        if (place.Type == DeviceType.Cabinet)
        {
            // Новый коммутатор соединяется с имеющимся: по одному порту с каждой стороны.
            int uplink = inside.Count > 0 ? 1 : 0, need = b.Deficit + 2 * uplink;
            var far = b.Failed.Select(f => s.Devices[f.Line.FromDeviceId == place.Id ? f.Line.ToDeviceId : f.Line.FromDeviceId]).ToList();
            double power = far.Sum(d => NetworkMap.Demand(s, d) ?? 0), top = far.Max(d => NetworkMap.Demand(s, d) ?? 0);
            bool poe = far.Any(d => NetworkMap.UsesPoe(s, d) == true);
            foreach (var m in models.Where(m => m.Type == DeviceType.Switch && m[Param.Ports] >= need && (!poe || (m[Param.PoePorts] ?? 0) >= b.Deficit + uplink && m[Param.PoeBudgetW] >= power - 1e-9 && m[Param.PoePerPortW] >= top - 1e-9))
                .OrderBy(m => m[Param.PurchasePrice] ?? double.MaxValue).ThenBy(m => m[Param.Ports]).Take(Shown))
                list.Add(new($"Добавить коммутатор {m.Title}", $"Портов {m[Param.Ports]:0}: для {b.Deficit} линий{(uplink > 0 ? " и соединения с имеющимся коммутатором, которое займёт ещё по порту с каждой стороны" : "")}. Порты назначаются сразу.{Price(m)}", m, x => AddSwitch(x, place.Id, m)));
        }
        if (inside.Count == 1) list.AddRange(Switches(s, inside[0], models, b.Need));
        return list;
    }

    private static ProjectState AddSwitch(ProjectState s, Guid cabinet, EquipmentModel m)
    {
        var home = s.Devices[cabinet];
        int number = s.Devices.Values.Where(d => d.Type == DeviceType.Switch).Select(d => d.Number).DefaultIfEmpty().Max() + 1;
        var old = s.Devices.Values.Where(d => d.IsActive() && d.Type == DeviceType.Switch && d.CabinetId == cabinet).OrderBy(d => d.Number).ToList();
        var fresh = new Device(Guid.NewGuid(), DeviceType.Switch, number, $"{EquipmentEditor.TypeName(DeviceType.Switch)} {number}", home.FloorId, home.X, home.Y, home.Z, 0, cabinet);
        s = EquipmentEditor.SetModel(s with { Devices = s.Devices.Add(fresh.Id, fresh) }, fresh.Id, m);
        if (old.Count > 0)
        {
            var net = new NetworkMap(s);
            PortRef? Last(Guid id) => (net.Ports(id) ?? []).Where(p => p.Kind == PortKind.Rj45 && net.IsFree(p.Ref)).OrderBy(p => p.PoeW ?? 0).ThenByDescending(p => p.Ref.Number).Select(p => (PortRef?)p.Ref).FirstOrDefault();
            if (old.Select(d => Last(d.Id)).FirstOrDefault(p => p is not null) is not { } a || Last(fresh.Id) is not { } b) throw new DomainException("У имеющегося коммутатора нет свободного порта для соединения с новым. Замените его моделью с большим числом портов.");
            s = NetworkEditor.Connect(s, LinkKind.Patch, a, b).State;
        }
        return NetworkMap.Assign(s, cabinet).State;
    }

    private static List<Fix> Storage(ProjectState s, Device d, List<EquipmentModel> models)
    {
        var a = Archive.Calculate(s, d);
        var raid = a.Storage?.Raid ?? RaidLevel.None;
        var list = Archive.Options(s, d, models, raid).Where(o => o.Problem is null).Take(Shown).Select(o => new Fix($"Поставить {o.Count} × {o.Disk.Title}", $"{Archive.RaidName(raid)}: полезная ёмкость {Archive.Show(o.UsableBytes)} при потребности {Archive.Show(a.Need)}.{Price(o.Disk, o.Count)}", o.Disk,
            x => EquipmentEditor.Prune(Archive.SetStorage(EquipmentEditor.AddModel(x, o.Disk), d.Id, st => st with { DiskModelId = o.Disk.Id, DiskCount = o.Count })))).ToList();
        if (a.Short && a.Need > 0 && Math.Floor(a.Days * a.Usable!.Value / a.Need) is >= 1 and var days)
            list.Add(new($"Сократить срок хранения до {days:0} сут.", $"Сейчас {a.Days:0.##} сут. Диски не меняются.", null, x => Archive.SetStorage(x, d.Id, st => st with { RetentionDays = days })));
        return list;
    }

    private static List<Fix> Power(ProjectState s, Device d, List<EquipmentModel> models)
    {
        var u = Ups.Calculate(s, new(s), d);
        double energy = u.Need * (u.TargetHours ?? 0), have = s.ModelOf(d)?[Param.EnergyWh] ?? 0;
        var list = new List<Fix>();
        if (!u.Overloaded)
            foreach (var b in models.Where(m => m.Type == DeviceType.Battery && m[Param.EnergyWh] > 0).OrderBy(m => m[Param.PurchasePrice] ?? double.MaxValue).Take(3))
            {
                int count = Math.Max(1, (int)Math.Ceiling((energy - have) / b[Param.EnergyWh]!.Value - 1e-9));
                if (count <= 20) list.Add(new($"Добавить аккумуляторы {count} × {b.Title}", $"Энергия {have:0.##} → {have + count * b[Param.EnergyWh]:0.##} Вт·ч, работа {(have + count * b[Param.EnergyWh]) / u.Need:0.##} ч. Проверьте, что ИБП поддерживает эти модули.{Price(b, count)}", b,
                    x => EquipmentEditor.Prune(Change(EquipmentEditor.AddModel(x, b), d.Id, i => i with { BatteryModelId = b.Id, BatteryCount = count }))));
            }
        foreach (var m in models.Where(m => m.Type == DeviceType.Ups && m.Id != d.Info.ModelId && m[Param.EnergyWh] >= energy - 1e-9 && m[Param.OutputW] >= u.Need - 1e-9).OrderBy(m => m[Param.PurchasePrice] ?? double.MaxValue).ThenBy(m => m[Param.EnergyWh]).Take(Shown))
        {
            var (note, apply) = Swap(d, m);
            list.Add(new($"Заменить на {m.Title}", $"Энергия {m[Param.EnergyWh]:0.##} Вт·ч, работа {m[Param.EnergyWh] / Math.Max(u.Need, 1e-9):0.##} ч.{Price(m)}{note}", m, apply));
        }
        return list;
    }

    private static List<Fix> Cabinets(ProjectState s, Device d, List<EquipmentModel> models)
    {
        var r = Rack.Report(s, d);
        var list = new List<Fix>();
        if (r.Lack == 0 && (r.Waiting > 0 || r.Overlaps.Count > 0)) list.Add(new("Разложить оборудование по юнитам", r.Overlaps.Count > 0 ? "Все места в шкафу назначаются заново." : "Места получит только неразмещённое оборудование.", null, x => Rack.Arrange(x, d.Id, r.Overlaps.Count > 0)));
        foreach (var (m, _, missing) in Rack.Suggest(s, d, models).Where(x => x.Problem is null && x.Model.Id != d.Info.ModelId && x.Model[Param.Units] > r.Height).Take(Shown))
        {
            var (note, apply) = Swap(d, m);
            list.Add(new($"Заменить на {m.Title}", $"Высота {r.Height}U → {m[Param.Units]:0}U.{(missing.Count > 0 ? $" Не проверено: {string.Join(", ", missing)}." : "")}{Price(m)}{note}", m, x =>
            {
                x = apply(x);
                var home = x.Devices.Values.First(c => c.Id == d.Id && c.IsActive() || c.Info.ReplacesId == d.Id);
                return Rack.Arrange(x, home.Id, false);
            }));
        }
        return list;
    }
}
