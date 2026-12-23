using System.Collections.Immutable;
using System.Windows;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Таблицы этапа 3: потоки, хранилища, сети, соединения и профиль правил.</summary>
public static partial class TableDialog
{
    /// <summary>Различимые подписи: повторяющиеся названия дополняются номером.</summary>
    private static Dictionary<string, Guid> Names(IEnumerable<(Guid Id, string Name)> items)
    {
        var names = new Dictionary<string, Guid>();
        foreach (var (id, name) in items)
        {
            string text = name;
            for (int n = 2; !names.TryAdd(text, id); n++) text = $"{name} ({n})";
        }
        return names;
    }

    private static string Of(Dictionary<string, Guid> names, Guid? id, string none) => names.Where(n => n.Value == id).Select(n => n.Key).FirstOrDefault(none);
    private static double? Number(EditRow r, int i, string what, double min = 0) =>
        string.IsNullOrWhiteSpace(r.Cells[i]) ? null : NumberConverter.TryParse(r.Cells[i], out var v) && v >= min ? v : throw new DomainException(Tr.F($"«{r.Cells[0]}»: {what} — нужно число не меньше {min:0.##}."));

    public static ProjectState? Streams(Window owner, ProjectState s)
    {
        var cameras = Names(s.Devices.Values.Where(d => d.Type == DeviceType.Camera && d.IsActive()).OrderBy(d => d.Number).Select(d => (d.Id, d.Name)));
        var recorders = Names(Archive.Recorders(s).Select(d => (d.Id, d.Name)));
        var codecs = Enum.GetValues<Codec>().ToDictionary(x => Tr.Text(Archive.CodecName(x)));
        if (cameras.Count == 0) throw new DomainException(Tr.T("В проекте нет камер."));
        string none = Tr.T("не назначен");
        return Ask(owner, Tr.T("Потоки записи"), Tr.T("Пустой битрейт означает «неизвестно»: такой поток не считается нулевым. Расписание: «пн-пт 08:00-20:00; сб,вс 10:00-14:00», пусто — круглосуточно. Активность действует только при записи по движению."),
            [new(Tr.T("Камера"), 150, [.. cameras.Keys]), new(Tr.T("Поток"), 110), new(Tr.T("Битрейт, Мбит/с"), 105), new(Tr.T("Ширина"), 60), new(Tr.T("Высота"), 60), new(Tr.T("К/с"), 45), new(Tr.T("Кодек"), 75, [.. codecs.Keys]), new(Tr.T("Запись"), 105, [Tr.T("постоянно"), Tr.T("по движению")]), new(Tr.T("Активность, %"), 95), new(Tr.T("Расписание"), 215), new(Tr.T("Регистратор"), 150, [none, .. recorders.Keys])],
            s.Streams.Values.Where(v => cameras.ContainsValue(v.CameraId)).OrderBy(v => s.Devices[v.CameraId].Number).ThenBy(v => v.Name).Select(v => new EditRow(v.Id, [Of(cameras, v.CameraId, ""), v.Name, F(v.BitsPerSecond / 1e6), F(v.Width), F(v.Height), F(v.Fps), Tr.Text(Archive.CodecName(v.Codec)),
                v.OnMotion ? Tr.T("по движению") : Tr.T("постоянно"), F(v.ActivityPercent), Schedule.Show(v.Windows), Of(recorders, v.RecorderId, none)])),
            [cameras.Keys.First(), "Основной", "", "", "", "25", "H.265", Tr.T("постоянно"), "100", "", recorders.Keys.FirstOrDefault() ?? none], rows =>
            {
                var next = rows.Select(r =>
                {
                    double activity = Number(r, 8, Tr.T("активность")) ?? 100;
                    if (activity is <= 0 or > 100) throw new DomainException(Tr.F($"«{r.Cells[0]}»: активность — от 0 до 100 %."));
                    return new VideoStream(r.Id ?? Guid.NewGuid(), cameras[r.Cells[0]], r.Cells[1].Trim(), Number(r, 2, Tr.T("битрейт")) * 1e6, (int?)Number(r, 3, Tr.T("ширина"), 1), (int?)Number(r, 4, Tr.T("высота"), 1), Number(r, 5, Tr.T("частота кадров")),
                        codecs[r.Cells[6]], r.Cells[7] == Tr.T("по движению"), activity, recorders.TryGetValue(r.Cells[10], out var id) ? id : null) { Windows = Schedule.Parse(r.Cells[9]) };
                }).ToImmutableDictionary(v => v.Id);
                return s with { Streams = s.Streams.RemoveRange(s.Streams.Values.Where(v => cameras.ContainsValue(v.CameraId)).Select(v => v.Id)).AddRange(next) };
            });
    }

    public static ProjectState? Storages(Window owner, ProjectState s, IReadOnlyList<EquipmentModel> catalog)
    {
        var recorders = Archive.Recorders(s);
        if (recorders.Count == 0) throw new DomainException(Tr.T("В проекте нет регистратора или видеосервера."));
        var disks = s.Models.Values.Concat(catalog).Where(m => m.Type == DeviceType.Disk).DistinctBy(m => m.Id).OrderBy(m => m[Param.CapacityTb]).ToList();
        var names = Names(disks.Select(m => (m.Id, m.Title)));
        var raids = Enum.GetValues<RaidLevel>().ToDictionary(x => Tr.Text(Archive.RaidName(x)));
        string none = Tr.T("не выбран");
        return Ask(owner, Tr.T("Хранилище"), Tr.T("Срок хранения — 7, 14, 30, 60, 90 суток или своё число. Полезная ёмкость считается по выбранному RAID, 1 ТБ = 10¹² байт."),
            [new(Tr.T("Регистратор"), 170, null, true), new(Tr.T("Срок, сут."), 80), new(Tr.T("Диск"), 230, [none, .. names.Keys]), new(Tr.T("Дисков"), 70), new("RAID", 140, [.. raids.Keys])],
            recorders.Select(d => (d, x: s.Storages.Values.FirstOrDefault(x => x.RecorderId == d.Id))).Select(p => new EditRow(p.d.Id, [p.d.Name, F(p.x?.RetentionDays ?? 30), Of(names, p.x?.DiskModelId, none), F(p.x?.DiskCount ?? 1), Tr.Text(Archive.RaidName(p.x?.Raid ?? RaidLevel.None))])),
            null, rows =>
            {
                var next = s;
                foreach (var r in rows)
                {
                    int count = (int)(Number(r, 3, Tr.T("число дисков")) ?? 0);
                    var raid = raids[r.Cells[4]];
                    Guid? disk = names.TryGetValue(r.Cells[2], out var id) ? id : null;
                    if (disk is not null)
                    {
                        var m = disks.First(m => m.Id == disk);
                        try { Archive.Usable(m[Param.CapacityTb] ?? 1, count, raid); } catch (DomainException e) { throw new DomainException($"«{r.Cells[0]}»: {Tr.Text(e.Message)}"); }
                        next = EquipmentEditor.AddModel(next, m);
                    }
                    next = Archive.SetStorage(next, r.Id!.Value, x => x with { RetentionDays = Number(r, 1, Tr.T("срок"), 1) ?? 0, DiskModelId = disk, DiskCount = count, Raid = raid });
                }
                return EquipmentEditor.Prune(next);
            });
    }

    public static ProjectState? Networks(Window owner, ProjectState s) => Ask(owner, Tr.T("Сети"), Tr.T("Адреса сравниваются только внутри одной сети. Одинаковые подсети в изолированных сетях допустимы."),
        [new(Tr.T("Сеть"), 200), new(Tr.T("Подсеть"), 170), new(Tr.T("Шлюз"), 150)], s.Networks.Values.OrderBy(n => n.Order).Select(n => new EditRow(n.Id, [n.Name, n.Subnet, n.Gateway])), ["", "192.168.2.0/24", ""], rows =>
        {
            var used = new HashSet<string>();
            var next = rows.Select((r, i) =>
            {
                string name = Name(r, used), subnet = r.Cells[1].Trim(), gateway = r.Cells[2].Trim();
                if (NetworkMap.Range(subnet) is not { } range) throw new DomainException(Tr.F($"«{name}»: подсеть записывается как 192.168.1.0/24."));
                if (gateway.Length > 0 && !(NetworkMap.Address(gateway) is { } ip && ip > range.First && ip < range.Last)) throw new DomainException(Tr.F($"«{name}»: шлюз должен быть адресом внутри подсети."));
                return new IpNetwork(r.Id ?? Guid.NewGuid(), name, subnet, gateway, i + 1);
            }).ToImmutableDictionary(n => n.Id);
            if (next.IsEmpty) throw new DomainException(Tr.T("Нужна хотя бы одна сеть."));
            if (s.Devices.Values.FirstOrDefault(d => d.Info.NetworkId is { } n && !next.ContainsKey(n)) is { } d) throw new DomainException(Tr.F($"Сеть используется устройством «{d.Name}»."));
            return s with { Networks = next };
        });

    public static ProjectState? Links(Window owner, ProjectState s)
    {
        var devices = Names(s.Devices.Values.Where(d => s.Links.Values.Any(k => k.A.DeviceId == d.Id || k.B.DeviceId == d.Id)).Select(d => (d.Id, d.Name)));
        string At(PortRef p) => $"{Of(devices, p.DeviceId, "?")}{(p.Number > 0 ? Tr.F($", порт {p.Number}") : "")}";
        return Ask(owner, Tr.T("Патч-корды и радиоканалы"), Tr.T("Пустая длина — расчёт по юнитам шкафа с запасом из профиля правил. Цвет или маркировка попадают на вид шкафа."),
            [new(Tr.T("Вид"), 100, null, true), new(Tr.T("Начало"), 230, null, true), new(Tr.T("Конец"), 230, null, true), new(Tr.T("По расчёту, м"), 95, null, true), new(Tr.T("Своя длина, м"), 100), new(Tr.T("Цвет"), 110, [.. Tr.Text(Colors.Keys)])],
            s.Links.Values.OrderBy(k => k.Kind).ThenBy(k => At(k.A), StringComparer.CurrentCulture).ThenBy(k => k.A.Number).Select(k => new EditRow(k.Id, [k.Kind == LinkKind.Patch ? Tr.T("патч-корд") : Tr.T("радиоканал"), At(k.A), At(k.B), F(Rack.CordLength(s, k with { Length = null })), F(k.Length), Colors.ContainsKey(k.Color) ? Tr.Text(k.Color) : ""])),
            null, rows => s with { Links = rows.Select(r => s.Links[r.Id!.Value] with { Length = Number(r, 4, Tr.T("длина"), 0.1), Color = Tr.Stored(r.Cells[5], Colors.Keys) }).ToImmutableDictionary(k => k.Id) });
    }

    /// <summary>Цвета патч-кордов. Пустое значение — цвет по умолчанию.</summary>
    private static Dictionary<string, string> Colors => LinkColors.All;

    public static ProjectState? Rules(Window owner, ProjectState s) => Ask(owner, Tr.T("Профиль правил"),
        Tr.F($"Профиль «{s.Profile.Name}», версия {s.Profile.Version}, {(s.Profile.Approved ? Tr.T("согласован") : Tr.T("не согласован"))}. Пустое значение отключает проверку: она остаётся невыполненной. Правка увеличивает версию и снимает согласование."),
        [new(Tr.T("Правило"), 220, null, true), new(Tr.T("Значение"), 80), new(Tr.T("Ед."), 65, null, true), new(Tr.T("База сравнения"), 240, null, true), new(Tr.T("Область"), 85, null, true), new(Tr.T("Источник"), 330)],
        s.Rules.Values.OrderBy(r => r.Key).Select(r => { var i = Core.Rules.Of(r.Key); return new EditRow(r.Id, [Tr.Text(i.Name), F(r.Value), Tr.Text(i.Unit), Tr.Text(i.Base), Tr.Text(i.Scope), r.Source]); }), null, rows =>
        {
            var next = rows.Select(r =>
            {
                var old = s.Rules[r.Id!.Value];
                double? v = Number(r, 1, Tr.T("значение"), old.Key == RuleKey.WifiThreshold ? -120 : 0);
                if (v is not null && r.Cells[5].Trim().Length == 0) throw new DomainException(Tr.F($"«{r.Cells[0]}»: укажите источник значения."));
                if (v >= 100 && old.Key == RuleKey.PoeCableLoss) throw new DomainException(Tr.T("Потери в кабеле должны быть меньше 100 %."));
                return old with { Value = v, Source = r.Cells[5].Trim() };
            }).ToImmutableDictionary(r => r.Id);
            double?[] dori = [.. new[] { RuleKey.DoriDetection, RuleKey.DoriObservation, RuleKey.DoriRecognition, RuleKey.DoriIdentification }.Select(k => next.Values.Single(r => r.Key == k).Value)];
            if (dori.OfType<double>().Zip(dori.OfType<double>().Skip(1)).Any(p => p.First >= p.Second)) throw new DomainException(Tr.T("Пороги DORI должны возрастать от обнаружения к идентификации."));
            return next.Values.All(r => s.Rules[r.Id] == r) ? s : s with { Rules = next, Profile = s.Profile with { Version = s.Profile.Version + 1, Approved = false } };
        });
}
