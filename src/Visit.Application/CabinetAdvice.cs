using Visit.Core;

namespace Visit.Application;

/// <summary>Коммутаторы и регистратор, которых не хватает подключённым устройствам. Модели только из каталога инженера; решает он же.</summary>
/// <param name="Cabinet">Шкаф, в который ставится оборудование.</param>
public sealed record CabinetAdvice(Device? Cabinet, IReadOnlyList<CabinetAdvice.Item> Items, IReadOnlyList<string> Notes)
{
    /// <param name="Why">Основание: что посчитано.</param>
    public sealed record Item(DeviceType Type, EquipmentModel Model, string Title, string Why);

    public static CabinetAdvice For(ProjectState s, IReadOnlyCollection<EquipmentModel> models)
    {
        var items = new List<Item>();
        var notes = new List<string>();
        var active = s.Devices.Values.Where(d => d.IsActive()).ToList();
        var ends = active.Where(d => d.Type is DeviceType.Camera or DeviceType.AccessPoint or DeviceType.DoorPhone or DeviceType.Phone).OrderBy(d => d.Number).ToList();
        var cabinet = active.Where(d => d.Type == DeviceType.Cabinet).OrderBy(d => d.Number).FirstOrDefault();
        if (ends.Count == 0) return new(cabinet, [], ["В проекте нет камер, точек доступа и другой нагрузки: подбирать нечего."]);
        if (cabinet is null) return new(null, [], ["Поставьте на план шкаф: в него предлагается оборудование. Место шкафа выбирает инженер."]);

        int Number(DeviceType t) => active.Where(d => d.Type == t).Select(d => d.Number).DefaultIfEmpty().Max() + items.Count(i => i.Type == t) + 1;
        void Add(DeviceType t, EquipmentModel m, string why) => items.Add(new(t, m, $"{EquipmentEditor.TypeName(t)} {Number(t)}: {m.Title}", $"{why} Место — {cabinet.Name}."));

        // Порты и PoE: имеющиеся коммутаторы вычитаются.
        var switches = active.Where(d => d.Type == DeviceType.Switch).ToList();
        var noModel = switches.Where(d => s.ModelOf(d) is null).ToList();
        if (noModel.Count > 0) notes.Add($"Без модели: {string.Join(", ", noModel.Select(d => d.Name))}. Их порты не учтены.");
        bool Poe(Device d) => NetworkMap.UsesPoe(s, d) ?? d.Type is DeviceType.Camera or DeviceType.AccessPoint;
        var unknown = ends.Where(d => Poe(d) && NetworkMap.Demand(s, d) is null).ToList();
        if (unknown.Count > 0) notes.Add($"Мощность неизвестна: {string.Join(", ", unknown.Take(6).Select(d => d.Name))}{(unknown.Count > 6 ? $" и ещё {unknown.Count - 6}" : "")}. Бюджет PoE по ним не проверен, выберите модели.");
        double watts = ends.Where(Poe).Sum(d => NetworkMap.Demand(s, d) ?? 0), top = ends.Where(Poe).Select(d => NetworkMap.Demand(s, d) ?? 0).DefaultIfEmpty().Max();
        double reserve = watts > 0 ? watts * (s.Get(RuleKey.PoeReservePercent) ?? 0) / 100 + (s.Get(RuleKey.PoeReserveW) ?? 0) : 0;
        double have = switches.Sum(d => s.ModelOf(d)?[Param.Ports] ?? 0), haveW = switches.Sum(d => s.ModelOf(d)?[Param.PoeBudgetW] ?? 0);
        // Регистратору и видеосерверу тоже нужен порт.
        int stores = Math.Max(active.Count(d => d.Type is DeviceType.Recorder or DeviceType.Server), ends.Any(d => d.Type == DeviceType.Camera) ? 1 : 0);
        int ports = (int)Math.Max(0, ends.Count + stores - have);
        double need = Math.Max(0, watts + reserve - haveW);
        if (ports > 0 || need > 1e-9)
        {
            // Дополнительный порт — соединение коммутаторов между собой.
            var options = models.Where(m => m.Type == DeviceType.Switch && m[Param.PoePorts] > 1 && m[Param.PoeBudgetW] > 0 && (m[Param.PoePerPortW] ?? 0) >= top - 1e-9)
                .Select(m =>
                {
                    int n = 1, old = switches.Count;
                    double all = m[Param.Ports] ?? m[Param.PoePorts]!.Value, fed = Math.Min(all, m[Param.PoePorts]!.Value);
                    // Каждый коммутатор сверх первого занимает по порту с двух сторон соединения.
                    while (n < 100 && (n * all - 2 * (n + (old > 0 ? 1 : 0) - 1) < ports || n * fed < ports - stores || n * m[Param.PoeBudgetW]!.Value < need - 1e-9)) n++;
                    return (Model: m, Count: n, Cost: m[Param.PurchasePrice] * n);
                }).Where(x => x.Count < 100).OrderBy(x => x.Cost ?? double.MaxValue).ThenBy(x => x.Count).ThenBy(x => x.Model[Param.Ports]).ThenBy(x => x.Model[Param.PoeBudgetW]).ThenBy(x => x.Model.Title, StringComparer.CurrentCulture).ToList();
            if (options.Count == 0) notes.Add($"В каталоге нет коммутатора PoE с заполненными характеристиками для {ends.Count} устройств и {watts:0.#} Вт.");
            else
            {
                var (m, n, cost) = options[0];
                string why = $"Нагрузок {ends.Count}, портов нужно {ends.Count + stores}{(stores > 0 ? " вместе с регистратором" : "")}, у имеющихся коммутаторов {have:0}. PoE: {watts:0.#} Вт{(reserve > 0 ? $" и резерв {reserve:0.#} Вт" : "")}, у имеющихся {haveW:0.#} Вт. Нужно {n} шт: {n * m[Param.PoePorts]:0} портов PoE, {n * m[Param.PoeBudgetW]:0.#} Вт{(cost is { } c ? $", закупка {c:#,0.##} ₸" : ", цена не задана")}.";
                for (int k = 0; k < n; k++) Add(DeviceType.Switch, m, why);
                if (options.Count > 1) notes.Add($"Другие варианты: {string.Join("; ", options.Skip(1).Take(3).Select(o => $"{o.Model.Title} × {o.Count}{(o.Cost is { } x ? $", {x:#,0.##} ₸" : ", без цены")}"))}.");
            }
        }
        else notes.Add($"Портов и PoE хватает: нужно {ends.Count + stores}, есть {have:0}; {watts:0.#} Вт из {haveW:0.#} Вт.");

        var cameras = ends.Where(d => d.Type == DeviceType.Camera).ToList();
        if (cameras.Count > 0 && Archive.Recorders(s).Count == 0)
        {
            double? stream = cameras.Any(d => s.ModelOf(d)?[Param.BitrateMbps] is null) ? null : cameras.Sum(d => s.ModelOf(d)![Param.BitrateMbps]!.Value);
            if (stream is null) notes.Add("Битрейт части камер неизвестен: входящий поток регистратора не проверен.");
            var found = models.Where(m => m.Type == DeviceType.Recorder && m[Param.Channels] >= cameras.Count && (stream is null || m[Param.InputMbps] is not { } limit || limit >= stream - 1e-9))
                .OrderBy(m => m[Param.PurchasePrice] ?? double.MaxValue).ThenBy(m => m[Param.Channels]).ToList();
            if (found.Count == 0) notes.Add($"В каталоге нет регистратора на {cameras.Count} каналов.");
            else Add(DeviceType.Recorder, found[0], $"Камер {cameras.Count}, каналов {found[0][Param.Channels]:0}{(stream is { } x ? $"; поток {x:0.#} Мбит/с{(found[0][Param.InputMbps] is { } l ? $" из {l:0.#}" : ", предел неизвестен")}" : "")}.");
        }
        return new(cabinet, items, notes);
    }

    /// <summary>Проект с выбранным оборудованием в шкафу.</summary>
    public ProjectState Apply(ProjectState s, IEnumerable<Item> chosen)
    {
        foreach (var i in chosen)
        {
            (s, var id) = ProjectCommands.AddDevice(s, i.Type, Cabinet!.FloorId, new(Cabinet.X, Cabinet.Y), Cabinet.Z);
            s = EquipmentEditor.SetModel(s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { CabinetId = Cabinet.Id }) }, id, i.Model);
        }
        return s;
    }
}
