using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Строка потребности в оборудовании.</summary>
/// <param name="Price">Закупочная цена снимка модели; null — не задана.</param>
public sealed record EquipmentRow(string Type, string Model, int Total, int Existing, int Customer, int Contractor, int Buy, int Removed, double? Price)
{
    public double? Cost => Price * Buy;
}

/// <summary>Модели, замена и потребность в оборудовании.</summary>
public static class EquipmentEditor
{
    public const string NoModel = "модель не выбрана";

    public static string TypeName(DeviceType t) => t switch
    {
        DeviceType.Camera => "Камера", DeviceType.Switch => "Коммутатор", DeviceType.Cabinet => "Шкаф", DeviceType.Socket => "Розетка", DeviceType.AccessPoint => "Точка доступа",
        DeviceType.Reader => "Считыватель", DeviceType.DoorPhone => "Вызывная панель", DeviceType.FireDetector => "Извещатель пожарный", DeviceType.MotionDetector => "Извещатель охранный",
        DeviceType.Speaker => "Оповещатель", DeviceType.Phone => "Телефон", DeviceType.PowerPoint => "Электроточка", DeviceType.Recorder => "Регистратор", DeviceType.Server => "Видеосервер",
        DeviceType.Ups => "ИБП", DeviceType.PatchPanel => "Патч-панель", DeviceType.Organizer => "Органайзер", DeviceType.OpticalCross => "Оптический кросс", DeviceType.Pdu => "Блок розеток",
        DeviceType.Fan => "Вентиляторы", DeviceType.Shelf => "Полка", DeviceType.RadioBridge => "Радиомост", DeviceType.PoeExtender => "Удлинитель PoE", DeviceType.Disk => "Диск",
        DeviceType.Battery => "Аккумулятор", _ => "SFP-модуль",
    };

    /// <summary>Только в каталоге, на план не ставится.</summary>
    public static bool IsPart(DeviceType t) => t is DeviceType.Disk or DeviceType.Battery or DeviceType.Sfp;

    /// <summary>Добавляет снимок модели. Снимок, уже выбранный в проекте, не меняется.</summary>
    public static ProjectState AddModel(ProjectState s, EquipmentModel m, Attachment? photo = null)
    {
        if (s.Models.ContainsKey(m.Id)) return s;
        if (photo is not null)
        {
            if (s.Attachments.Values.FirstOrDefault(a => a.Sha256 == photo.Sha256 && a.Data is not null) is { } same) photo = same;
            s = s with { Attachments = s.Attachments.SetItem(photo.Id, photo) };
            m = m with { PhotoId = photo.Id };
        }
        return s with { Models = s.Models.Add(m.Id, m with { PhotoFile = null }) };
    }

    public static ProjectState SetModel(ProjectState s, Guid deviceId, EquipmentModel? m, Attachment? photo = null)
    {
        var d = s.Devices[deviceId];
        if (m is not null && m.Type != d.Type) throw new DomainException($"«{m.Title}» — {TypeName(m.Type).ToLowerInvariant()}, а устройство — {TypeName(d.Type).ToLowerInvariant()}.");
        if (m is not null) s = AddModel(s, m, photo);
        double? focal = m?[Param.FocalMin] is { } a && d.Info.FocalMm is { } f ? Math.Clamp(f, a, Math.Max(a, m[Param.FocalMax] ?? a)) : null;
        return Prune(s with { Devices = s.Devices.SetItem(deviceId, d with { Info = d.Info with { ModelId = m?.Id, FocalMm = focal } }) });
    }

    /// <summary>Убирает снимки моделей, на которые ничто не ссылается.</summary>
    public static ProjectState Prune(ProjectState s)
    {
        var used = s.Devices.Values.SelectMany(d => new[] { d.Info.ModelId, d.Info.BatteryModelId }).Concat(s.Lines.Values.Select(l => l.SfpModelId)).Concat(s.Storages.Values.Select(x => x.DiskModelId)).OfType<Guid>().ToHashSet();
        return s.Models.Keys.All(used.Contains) ? s : (s with { Models = s.Models.RemoveRange(s.Models.Keys.Where(k => !used.Contains(k))) }).WithoutUnusedFiles();
    }

    /// <summary>Убирает ссылки на удалённое устройство.</summary>
    public static ProjectState Forget(ProjectState s, Guid id)
    {
        bool Has(PortRef? p) => p?.DeviceId == id;
        var lines = s.Lines.Values.Where(l => Has(l.FromPort) || Has(l.ToPort)).Select(l => KeyValuePair.Create(l.Id, l with { FromPort = Has(l.FromPort) ? null : l.FromPort, ToPort = Has(l.ToPort) ? null : l.ToPort })).ToList();
        var devices = s.Devices.Values.Where(d => d.Id != id && (d.Info.UpsId == id || d.Info.ReplacesId == id || d.CabinetId == id))
            .Select(d => KeyValuePair.Create(d.Id, d with { CabinetId = d.CabinetId == id ? null : d.CabinetId, Info = d.Info with
            {
                UpsId = d.Info.UpsId == id ? null : d.Info.UpsId, ReplacesId = d.Info.ReplacesId == id ? null : d.Info.ReplacesId, RackU = d.CabinetId == id ? null : d.Info.RackU,
            } })).ToList();
        return Prune(s with
        {
            Lines = s.Lines.SetItems(lines), Devices = s.Devices.SetItems(devices),
            Links = s.Links.RemoveRange(s.Links.Values.Where(k => k.A.DeviceId == id || k.B.DeviceId == id).Select(k => k.Id)),
            Streams = s.Streams.RemoveRange(s.Streams.Values.Where(v => v.CameraId == id).Select(v => v.Id)).SetItems(s.Streams.Values.Where(v => v.CameraId != id && v.RecorderId == id).Select(v => KeyValuePair.Create(v.Id, v with { RecorderId = null }))),
            Storages = s.Storages.RemoveRange(s.Storages.Values.Where(x => x.RecorderId == id).Select(x => x.Id)),
        });
    }

    /// <summary>
    /// Оформляет замену: новое устройство занимает место, линии, порты и назначения старого, старое получает работу «Замена» и остаётся в проекте.
    /// </summary>
    public static (ProjectState State, Guid NewId) Replace(ProjectState s, Guid oldId, EquipmentModel? model, Supply supply = Supply.Purchase)
    {
        var old = s.Devices[oldId];
        if (!old.IsActive()) throw new DomainException($"«{old.Name}» уже отмечено к снятию.");
        int number = s.Devices.Values.Where(d => d.Type == old.Type).Max(d => d.Number) + 1;
        var fresh = old with
        {
            Id = Guid.NewGuid(), Number = number, Name = $"{TypeName(old.Type)} {number}",
            Info = old.Info with { ModelId = null, FocalMm = null, Supply = supply, Condition = Condition.New, Work = Work.Install, ExternalId = null, ReplacesId = oldId, MovedFrom = null, BusyPorts = old.Info.BusyPorts },
        };
        PortRef Port(PortRef p) => p.DeviceId == oldId ? p with { DeviceId = fresh.Id } : p;
        Guid Ref(Guid id) => id == oldId ? fresh.Id : id;
        var devices = s.Devices.Values.Where(d => d.CabinetId == oldId || d.Info.UpsId == oldId)
            .Select(d => KeyValuePair.Create(d.Id, d with { CabinetId = d.CabinetId == oldId ? fresh.Id : d.CabinetId, Info = d.Info with { UpsId = d.Info.UpsId == oldId ? fresh.Id : d.Info.UpsId } })).ToList();
        s = s with
        {
            Devices = s.Devices.SetItems(devices).SetItem(oldId, old with { Info = old.Info with { Work = Work.Replace, RackU = null } }).Add(fresh.Id, fresh),
            Nodes = s.NodeOf(oldId) is { } n ? s.Nodes.SetItem(n.Id, n with { DeviceId = fresh.Id }) : s.Nodes,
            Lines = s.Lines.SetItems(s.Lines.Values.Where(l => l.FromDeviceId == oldId || l.ToDeviceId == oldId || l.FromPort?.DeviceId == oldId || l.ToPort?.DeviceId == oldId).Select(l => KeyValuePair.Create(l.Id, l with
            {
                FromDeviceId = Ref(l.FromDeviceId), ToDeviceId = Ref(l.ToDeviceId), FromPort = l.FromPort is { } a ? Port(a) : null, ToPort = l.ToPort is { } b ? Port(b) : null,
            }))),
            Links = s.Links.SetItems(s.Links.Values.Where(k => k.A.DeviceId == oldId || k.B.DeviceId == oldId).Select(k => KeyValuePair.Create(k.Id, k with { A = Port(k.A), B = Port(k.B) }))),
            Streams = s.Streams.SetItems(s.Streams.Values.Where(v => v.CameraId == oldId || v.RecorderId == oldId).Select(v => KeyValuePair.Create(v.Id, v with { CameraId = Ref(v.CameraId), Name = v.Name == s.Devices[oldId].Name && v.CameraId == oldId ? fresh.Name : v.Name, RecorderId = v.RecorderId is { } r ? Ref(r) : null }))),
            Storages = s.Storages.SetItems(s.Storages.Values.Where(x => x.RecorderId == oldId).Select(x => KeyValuePair.Create(x.Id, x with { RecorderId = fresh.Id }))),
        };
        return (model is null ? s : SetModel(s, fresh.Id, model), fresh.Id);
    }

    /// <summary>Назначает работу. Для переноса запоминается место, где устройство стоит сейчас.</summary>
    public static ProjectState SetWork(ProjectState s, Guid id, Work work)
    {
        var d = s.Devices[id];
        var from = work == Work.Move ? d.Info.MovedFrom ?? new Placement(d.FloorId, d.X, d.Y, d.Z) : null;
        return s with { Devices = s.Devices.SetItem(id, d with { Info = d.Info with { Work = work, MovedFrom = from, RackU = work is Work.Dismantle or Work.Replace ? null : d.Info.RackU } }) };
    }

    /// <summary>Перемещает устройство вместе с оборудованием, которое стоит в нём.</summary>
    public static ProjectState FollowCabinet(ProjectState before, ProjectState after)
    {
        var moved = new List<KeyValuePair<Guid, Device>>();
        foreach (var d in after.Devices.Values)
        {
            if (d.CabinetId is not { } c || !after.Devices.TryGetValue(c, out var now) || !before.Devices.TryGetValue(c, out var old) || !before.Devices.TryGetValue(d.Id, out var was)) continue;
            if ((now.X, now.Y, now.Z, now.FloorId) == (old.X, old.Y, old.Z, old.FloorId) || (d.X, d.Y) != (was.X, was.Y) || !InsideOf(was, old) || after.NodeOf(d.Id) is not null) continue;
            moved.Add(KeyValuePair.Create(d.Id, d with { X = now.X, Y = now.Y, Z = now.Z, FloorId = now.FloorId }));
        }
        return moved.Count == 0 ? after : after with { Devices = after.Devices.SetItems(moved) };
    }

    /// <summary>Ставит оборудование в шкаф или вынимает его. Устройство с собственной трассой остаётся на месте.</summary>
    public static ProjectState PutInCabinet(ProjectState s, Guid id, Guid? cabinetId)
    {
        var d = s.Devices[id];
        if (cabinetId == id || cabinetId is { } x && s.Devices[x].Type != DeviceType.Cabinet) throw new DomainException("Выберите шкаф.");
        var home = cabinetId is { } c ? s.Devices[c] : d.CabinetId is { } old && s.Devices.TryGetValue(old, out var o) && InsideOf(d, o) ? o : null;
        if (home is not null && s.NodeOf(id) is null) d = d with { FloorId = home.FloorId, X = cabinetId is null ? home.X + 1.5 : home.X, Y = home.Y, Z = home.Z };
        return s with { Devices = s.Devices.SetItem(id, d with { CabinetId = cabinetId, Info = d.Info with { RackU = cabinetId == d.CabinetId ? d.Info.RackU : null } }) };
    }

    /// <summary>Устройство показано внутри значка шкафа, а не отдельно.</summary>
    public static bool InsideOf(Device d, Device cabinet) => d.CabinetId == cabinet.Id && Math.Abs(d.X - cabinet.X) < 1e-6 && Math.Abs(d.Y - cabinet.Y) < 1e-6;

    /// <summary>Потребность: пригодное оборудование объекта, поставка заказчика и наличие исполнителя не входят в закупку.</summary>
    public static IReadOnlyList<EquipmentRow> Need(ProjectState s)
    {
        var rows = s.Devices.Values.GroupBy(d => (d.Type, Model: s.ModelOf(d) is { } m ? m.Title : NoModel)).OrderBy(g => g.Key.Type).ThenBy(g => g.Key.Model, StringComparer.CurrentCulture).Select(g =>
        {
            var on = g.Where(d => d.IsActive()).ToList();
            int N(Supply x) => on.Count(d => d.Info.Supply == x);
            return new EquipmentRow(TypeName(g.Key.Type), g.Key.Model, on.Count, N(Supply.Existing), N(Supply.Customer), N(Supply.Contractor), N(Supply.Purchase), g.Count(d => !d.IsActive()), s.ModelOf(g.First())?[Param.PurchasePrice]);
        }).ToList();
        void Part(DeviceType t, IEnumerable<(Guid? Model, int Count)> parts)
        {
            foreach (var g in parts.Where(p => p.Count > 0 && p.Model is not null).GroupBy(p => p.Model!.Value))
                if (s.Models.TryGetValue(g.Key, out var m)) rows.Add(new(TypeName(t), m.Title, g.Sum(p => p.Count), 0, 0, 0, g.Sum(p => p.Count), 0, m[Param.PurchasePrice]));
        }
        Part(DeviceType.Disk, s.Storages.Values.Select(x => (x.DiskModelId, x.DiskCount)));
        Part(DeviceType.Battery, s.Devices.Values.Where(d => d.IsActive()).Select(d => (d.Info.BatteryModelId, d.Info.BatteryCount)));
        Part(DeviceType.Sfp, s.Lines.Values.Select(l => (l.SfpModelId, 2)));
        return rows;
    }

    /// <summary>Характеристики, без которых проверки этого типа устройств неполны.</summary>
    public static IReadOnlyList<Param> Required(DeviceType t) => t switch
    {
        DeviceType.Camera => [Param.ResolutionX, Param.HfovWide],
        DeviceType.Switch => [Param.Ports, Param.PoePorts, Param.PortMbps],
        DeviceType.Recorder => [Param.Ports, Param.Channels, Param.InputMbps, Param.DiskBays],
        DeviceType.Server => [Param.Ports, Param.InputMbps, Param.DiskBays, Param.CpuPerStream, Param.RamGb, Param.RamBaseGb, Param.RamPerStreamGb],
        DeviceType.Cabinet => [Param.Units, Param.DepthMm, Param.MaxLoadKg],
        DeviceType.Ups => [Param.EnergyWh, Param.OutputW],
        DeviceType.PatchPanel or DeviceType.OpticalCross => [Param.Ports],
        DeviceType.AccessPoint => [Param.TxPowerDbm, Param.GainDbi, Param.FrequencyMhz],
        _ => [],
    };

    /// <summary>Недостающие характеристики выбранной модели словами.</summary>
    public static IReadOnlyList<string> Missing(ProjectState s, Device d)
    {
        if (s.ModelOf(d) is not { } m) return Required(d.Type).Count == 0 ? [] : ["модель"];
        var list = Required(d.Type).Where(p => m[p] is null).Select(p => Params.Name(p).ToLowerInvariant()).ToList();
        if (NetworkMap.UsesPoe(s, d) == null || NetworkMap.UsesPoe(s, d) == true && NetworkMap.Demand(s, d) is null) list.Add("мощность PoE");
        if (d.Type == DeviceType.Switch && m[Param.PoePorts] is null or > 0)
        {
            if (m[Param.PoePerPortW] is null) list.Add("предел PoE на порт");
            if (m[Param.PoeBudgetW] is null) list.Add("общий бюджет PoE");
        }
        return list;
    }
}

/// <summary>Строка файла заказчика.</summary>
public sealed record ImportRow(int Number, string? ExternalId, DeviceType Type, string Brand, string Model, string Name, string Place, Supply Supply, Condition Condition, Work Work, ImmutableSortedDictionary<Param, Spec> Specs)
{
    public string Title => $"{Brand} {Model}".Trim();
}

public enum ImportState { New, Same, Changed, Ambiguous }
public enum ImportAction { Skip, Create, Update, Replace }

/// <param name="Candidates">Возможные записи проекта.</param>
/// <param name="Differences">Что изменится при обновлении первой из них.</param>
public sealed record ImportMatch(ImportRow Row, ImportState State, IReadOnlyList<Device> Candidates, IReadOnlyList<string> Differences);

/// <summary>Решение инженера. DeviceId нужен для обновления и замены.</summary>
public sealed record ImportDecision(ImportMatch Match, ImportAction Action, Guid? DeviceId);

/// <summary>Импорт оборудования объекта из таблицы с сопоставлением повторной загрузки.</summary>
public static class EquipmentImport
{
    public static readonly string[] Headers = ["Идентификатор", "Тип", "Бренд", "Модель", "Название", "Место", "Источник поставки", "Состояние", "Работа"];

    private static readonly (int Column, string[] Names)[] Synonyms =
    [
        (0, ["идентификатор", "id", "ид", "инв. номер", "инвентарный номер", "инв. №"]), (1, ["тип", "вид", "тип оборудования"]), (2, ["бренд", "производитель", "марка"]), (3, ["модель", "наименование модели"]),
        (4, ["название", "имя", "наименование"]), (5, ["место", "место установки", "расположение", "помещение"]), (6, ["источник поставки", "источник", "поставка", "принадлежность"]), (7, ["состояние", "текущее состояние", "статус"]), (8, ["работа", "требуемая работа", "действие"]),
    ];

    private static string Norm(string? t) => string.Join(' ', (t ?? "").Trim().ToLowerInvariant().Replace('ё', 'е').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Разбирает строки листа. Лишние столбцы с названиями характеристик попадают в снимок модели.</summary>
    public static IReadOnlyList<ImportRow> Parse(IReadOnlyList<IReadOnlyList<string>> sheet, string source)
    {
        int head = Enumerable.Range(0, Math.Min(20, sheet.Count)).FirstOrDefault(i => sheet[i].Any(c => Norm(c) == "модель"), -1);
        if (head < 0) throw new DomainException($"Не найдена строка заголовков со столбцом «Модель». Ожидаемые столбцы: {string.Join(", ", Headers)}.");
        var columns = new Dictionary<int, int>();
        var specs = new List<(int Column, ParamInfo Info)>();
        for (int c = 0; c < sheet[head].Count; c++)
        {
            string h = Norm(sheet[head][c]);
            if (h.Length == 0) continue;
            if (Synonyms.FirstOrDefault(x => x.Names.Contains(h)) is { Names: not null } known) columns.TryAdd(known.Column, c);
            else if (Params.All.FirstOrDefault(p => Norm(p.Name) == h || Norm($"{p.Name}, {p.Unit}") == h) is { } info) specs.Add((c, info));
        }
        var rows = new List<ImportRow>();
        var errors = new List<string>();
        for (int i = head + 1; i < sheet.Count; i++)
        {
            string Cell(int column) => columns.TryGetValue(column, out int c) && c < sheet[i].Count ? sheet[i][c].Trim() : "";
            if (sheet[i].All(string.IsNullOrWhiteSpace)) continue;
            T Choice<T>(int column, T empty, Func<T, string> name, params (string, T)[] more) where T : struct, Enum
            {
                string t = Norm(Cell(column));
                if (t.Length == 0) return empty;
                foreach (var v in Enum.GetValues<T>()) if (Norm(name(v)) == t) return v;
                foreach (var (alias, v) in more) if (alias == t) return v;
                errors.Add($"строка {i + 1}: «{Cell(column)}» в столбце «{Headers[column]}» не распознано");
                return empty;
            }
            var type = Choice(1, DeviceType.Camera, EquipmentEditor.TypeName, ("ip-камера", DeviceType.Camera), ("свитч", DeviceType.Switch), ("nvr", DeviceType.Recorder), ("dvr", DeviceType.Recorder), ("xvr", DeviceType.Recorder), ("сервер", DeviceType.Server));
            var supply = Choice(6, Supply.Existing, Statuses.Name, ("заказчик", Supply.Customer), ("заказчика", Supply.Customer), ("на объекте", Supply.Existing), ("существующее", Supply.Existing), ("исполнитель", Supply.Contractor), ("купить", Supply.Purchase));
            var state = Choice(7, Condition.Unknown, Statuses.Name, ("новая", Condition.New), ("рабочее", Condition.Working), ("работает", Condition.Working), ("исправна", Condition.Working), ("неисправна", Condition.Faulty));
            var work = Choice(8, supply == Supply.Existing ? Work.None : Work.Install, Statuses.Name, ("нет", Work.None), ("установить", Work.Install), ("перенести", Work.Move), ("настроить", Work.Setup), ("демонтировать", Work.Dismantle), ("заменить", Work.Replace));
            if (Cell(3).Length == 0) { errors.Add($"строка {i + 1}: не указана модель"); continue; }
            var values = ImmutableSortedDictionary.CreateBuilder<Param, Spec>();
            foreach (var (c, info) in specs)
            {
                string t = c < sheet[i].Count ? sheet[i][c].Trim() : "";
                if (t.Length == 0) continue;
                if (info.Text) values[info.Key] = new(null, t, source);
                else if (Numbers.TryParse(t, out double v)) values[info.Key] = new(v, null, source);
                else errors.Add($"строка {i + 1}: «{t}» в столбце «{info.Name}» — не число");
            }
            rows.Add(new(i + 1, Cell(0) is { Length: > 0 } id ? id : null, type, Cell(2), Cell(3), Cell(4), Cell(5), supply, state, work, values.ToImmutable()));
        }
        if (errors.Count > 0) throw new DomainException($"Файл не импортирован. {string.Join("; ", errors.Take(5))}{(errors.Count > 5 ? $" и ещё {errors.Count - 5}" : "")}.");
        if (rows.GroupBy(r => r.ExternalId).FirstOrDefault(g => g.Key is not null && g.Count() > 1) is { } twice) throw new DomainException($"Файл не импортирован. Идентификатор «{twice.Key}» повторяется в строках {string.Join(", ", twice.Select(r => r.Number))}.");
        return rows;
    }

    /// <summary>Сопоставляет строки с устройствами проекта. Проект не меняется.</summary>
    public static IReadOnlyList<ImportMatch> Match(ProjectState s, IReadOnlyList<ImportRow> rows)
    {
        var free = s.Devices.Values.OrderBy(d => d.Type).ThenBy(d => d.Number).ToList();
        string Title(Device d) => Norm(s.ModelOf(d)?.Title);
        var result = new List<ImportMatch>();
        foreach (var r in rows)
        {
            var found = r.ExternalId is { } id ? free.Where(d => Norm(d.Info.ExternalId) == Norm(id)).ToList() : [];
            bool exact = found.Count > 0;
            // Без идентификатора запись узнаётся по модели и месту, иначе — по типу и месту; без места — только по модели.
            if (!exact)
            {
                var open = free.Where(d => d.Type == r.Type && (r.ExternalId is null || d.Info.ExternalId is null)
                    && (r.Place.Length > 0 ? Norm(d.Info.Place) == Norm(r.Place) : r.ExternalId is null && Title(d) == Norm(r.Title))).ToList();
                found = open.Where(d => Title(d) == Norm(r.Title)).ToList();
                if (found.Count == 0) found = open;
                var same = found.FirstOrDefault(d => r.ExternalId is null && Differences(s, d, r).Count == 0);
                if (same is not null) (found, exact) = ([same], true);
            }
            if (found.Count == 0) { result.Add(new(r, ImportState.New, [], [])); continue; }
            var diff = Differences(s, found[0], r);
            var state = found.Count > 1 || !exact ? ImportState.Ambiguous : diff.Count == 0 ? ImportState.Same : ImportState.Changed;
            if (state is ImportState.Same or ImportState.Changed) free.Remove(found[0]);
            result.Add(new(r, state, found, diff));
        }
        return result;
    }

    public static IReadOnlyList<string> Differences(ProjectState s, Device d, ImportRow r)
    {
        var list = new List<string>();
        void Add(string what, string old, string now) { if (Norm(old) != Norm(now)) list.Add($"{what}: {(old.Length == 0 ? "—" : old)} → {(now.Length == 0 ? "—" : now)}"); }
        Add("модель", s.ModelOf(d)?.Title ?? "", r.Title);
        if (r.Name.Length > 0) Add("название", d.Name, r.Name);
        Add("место", d.Info.Place, r.Place);
        Add("источник", Statuses.Name(d.Info.Supply), Statuses.Name(r.Supply));
        Add("состояние", Statuses.Name(d.Info.Condition), Statuses.Name(r.Condition));
        Add("работа", Statuses.Name(d.Info.Work), Statuses.Name(r.Work));
        if (r.ExternalId is { } id) Add("идентификатор", d.Info.ExternalId ?? "", id);
        foreach (var (p, spec) in r.Specs) Add(Params.Name(p).ToLowerInvariant(), s.ModelOf(d)?.Text(p) ?? "", spec.Text ?? $"{spec.Value:0.###}");
        return list;
    }

    /// <summary>Решение по умолчанию; null — нужен выбор инженера.</summary>
    public static ImportAction? Default(ImportState x) => x switch { ImportState.New => ImportAction.Create, ImportState.Same => ImportAction.Skip, _ => null };

    /// <summary>Применяет решения одной правкой. Новые устройства ставятся слева от плана и переносятся мышью.</summary>
    /// <param name="catalog">Карточки каталога: характеристики найденной по названию модели копируются в проект.</param>
    public static ProjectState Apply(ProjectState s, IReadOnlyList<ImportDecision> decisions, Guid floorId, IReadOnlyCollection<EquipmentModel> catalog)
    {
        double left = (s.PlanOf(floorId) is { } plan ? plan.Bounds().Min.X : 0) - 2;
        int slot = 0;
        foreach (var x in decisions)
        {
            var r = x.Match.Row;
            switch (x.Action)
            {
                case ImportAction.Skip: continue;
                case ImportAction.Create:
                    Point2 at;
                    do at = new(left - slot / 12 * 5, 2.5 * (slot++ % 12) + 1); while (s.Devices.Values.Any(d => d.FloorId == floorId && new Point2(d.X, d.Y).DistanceTo(at) < 0.5));
                    int number = s.Devices.Values.Where(d => d.Type == r.Type).Select(d => d.Number).DefaultIfEmpty().Max() + 1;
                    var fresh = new Device(Guid.NewGuid(), r.Type, number, r.Name.Length > 0 ? r.Name : $"{EquipmentEditor.TypeName(r.Type)} {number}", floorId, at.X, at.Y, 3) { RotationDeg = 180 }; // до расстановки камера смотрит от плана и не влияет на обзор
                    s = Fill(s with { Devices = s.Devices.Add(fresh.Id, fresh) }, fresh.Id, r);
                    break;
                case ImportAction.Update:
                    s = Fill(s, Target(x), r);
                    break;
                case ImportAction.Replace:
                    (s, var id) = EquipmentEditor.Replace(s, Target(x), null, r.Supply);
                    s = Fill(s, id, r);
                    break;
            }
        }
        return EquipmentEditor.Prune(s);

        Guid Target(ImportDecision x) => x.DeviceId is { } id && s.Devices.ContainsKey(id) ? id : throw new DomainException($"Строка {x.Match.Row.Number}: выберите запись проекта.");

        ProjectState Fill(ProjectState s, Guid id, ImportRow r)
        {
            var d = s.Devices[id];
            if (d.Type != r.Type) throw new DomainException($"Строка {r.Number}: тип «{EquipmentEditor.TypeName(r.Type)}» не совпадает с записью «{d.Name}».");
            EquipmentModel? Same(IEnumerable<EquipmentModel> models) => models.FirstOrDefault(m => m.Type == r.Type && Norm(m.Title) == Norm(r.Title));
            var model = Same(s.Models.Values) ?? Same(catalog) ?? new EquipmentModel(Guid.NewGuid(), r.Type, r.Brand, r.Model, ImmutableSortedDictionary<Param, Spec>.Empty);
            // Характеристики из файла дополняют снимок; для отличающегося значения создаётся отдельный снимок.
            if (r.Specs.Any(p => model.Specs.GetValueOrDefault(p.Key) is not { } old || old.Value != p.Value.Value || old.Text != p.Value.Text)) model = model with { Id = Guid.NewGuid(), Specs = model.Specs.SetItems(r.Specs) };
            s = EquipmentEditor.SetModel(s, id, model);
            d = s.Devices[id];
            s = s with { Devices = s.Devices.SetItem(id, d with { Name = r.Name.Length > 0 ? r.Name : d.Name, Info = d.Info with { ExternalId = r.ExternalId ?? d.Info.ExternalId, Place = r.Place, Supply = r.Supply, Condition = r.Condition } }) };
            return EquipmentEditor.SetWork(s, id, r.Work);
        }
    }
}
